using System.Drawing.Drawing2D;
using System.Text;

namespace LanVoiceInput;

/// <summary>
/// Zero-dependency ISO/IEC 18004 QR Code generator (Byte mode, Error Correction Level M, Versions 1-10).
/// </summary>
public static class QrCodeGenerator
{
    private readonly record struct VersionSpec(
        int Version,
        int TotalCodewords,
        int EcPerBlock,
        int NumBlocks,
        int[] AlignmentCenters);

    // EC Level M specs for Versions 1..10
    private static readonly VersionSpec[] Specs =
    [
        new(1,  26,  10, 1, []),
        new(2,  44,  16, 1, [6, 18]),
        new(3,  70,  26, 1, [6, 22]),
        new(4,  100, 18, 2, [6, 26]),
        new(5,  134, 24, 2, [6, 30]),
        new(6,  172, 16, 4, [6, 34]),
        new(7,  196, 18, 4, [6, 22, 38]),
        new(8,  242, 22, 4, [6, 24, 42]),
        new(9,  292, 22, 5, [6, 26, 46]),
        new(10, 346, 26, 5, [6, 28, 50]),
    ];

    public static Bitmap RenderBitmap(string text, int pixelsPerModule = 8, int quietZoneModules = 4)
    {
        var matrix = Encode(text);
        int n = matrix.GetLength(0);
        int size = (n + quietZoneModules * 2) * pixelsPerModule;
        var bmp = new Bitmap(size, size);

        using var g = Graphics.FromImage(bmp);
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.Clear(Color.White);

        using var darkBrush = new SolidBrush(Color.FromArgb(20, 24, 33));
        for (int y = 0; y < n; y++)
        {
            for (int x = 0; x < n; x++)
            {
                if (matrix[y, x])
                {
                    g.FillRectangle(
                        darkBrush,
                        (x + quietZoneModules) * pixelsPerModule,
                        (y + quietZoneModules) * pixelsPerModule,
                        pixelsPerModule,
                        pixelsPerModule);
                }
            }
        }

        return bmp;
    }

    public static bool[,] Encode(string text)
    {
        byte[] payload = Encoding.UTF8.GetBytes(text);

        VersionSpec? chosen = null;
        foreach (var spec in Specs)
        {
            int dataCodewords = spec.TotalCodewords - spec.EcPerBlock * spec.NumBlocks;
            int headerBits = 4 + (spec.Version >= 10 ? 16 : 8);
            int maxBytes = (dataCodewords * 8 - headerBits) / 8;
            if (payload.Length <= maxBytes)
            {
                chosen = spec;
                break;
            }
        }

        if (chosen is null)
            throw new ArgumentException("QR payload exceeds Version 10-M capacity (213 bytes).");

        var v = chosen.Value;
        int dataCodewordsCount = v.TotalCodewords - v.EcPerBlock * v.NumBlocks;
        byte[] dataBytes = BuildDataCodewords(payload, v.Version, dataCodewordsCount);
        byte[] allCodewords = AddErrorCorrectionAndInterleave(dataBytes, v);

        int size = v.Version * 4 + 17;
        bool[,] modules = new bool[size, size];
        bool[,] isFunction = new bool[size, size];

        DrawFunctionPatterns(modules, isFunction, v);
        DrawCodewords(modules, isFunction, allCodewords);

        int bestMask = 0;
        int bestPenalty = int.MaxValue;
        for (int mask = 0; mask < 8; mask++)
        {
            ApplyMask(modules, isFunction, mask);
            DrawFormatBits(modules, isFunction, mask);
            int penalty = ComputePenalty(modules);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMask = mask;
            }
            ApplyMask(modules, isFunction, mask); // undo
        }

        ApplyMask(modules, isFunction, bestMask);
        DrawFormatBits(modules, isFunction, bestMask);
        return modules;
    }

    private static byte[] BuildDataCodewords(byte[] payload, int version, int dataCodewordsCount)
    {
        var bits = new List<bool>(dataCodewordsCount * 8);

        void AppendBits(int val, int len)
        {
            for (int i = len - 1; i >= 0; i--)
                bits.Add(((val >> i) & 1) != 0);
        }

        // Byte mode indicator: 0100
        AppendBits(0b0100, 4);
        // Character count indicator
        AppendBits(payload.Length, version >= 10 ? 16 : 8);
        foreach (byte b in payload)
            AppendBits(b, 8);

        int capacityBits = dataCodewordsCount * 8;
        int terminatorLen = Math.Min(4, capacityBits - bits.Count);
        AppendBits(0, terminatorLen);

        while (bits.Count % 8 != 0)
            bits.Add(false);

        byte[] result = new byte[dataCodewordsCount];
        int byteIdx = 0;
        for (int i = 0; i < bits.Count; i += 8)
        {
            byte val = 0;
            for (int j = 0; j < 8; j++)
                val = (byte)((val << 1) | (bits[i + j] ? 1 : 0));
            result[byteIdx++] = val;
        }

        byte[] padBytes = [0xEC, 0x11];
        int padIdx = 0;
        while (byteIdx < dataCodewordsCount)
        {
            result[byteIdx++] = padBytes[padIdx];
            padIdx ^= 1;
        }

        return result;
    }

    private static byte[] AddErrorCorrectionAndInterleave(byte[] data, VersionSpec v)
    {
        int numBlocks = v.NumBlocks;
        int numShortBlocks = numBlocks - (v.TotalCodewords % numBlocks);
        int shortBlockLen = v.TotalCodewords / numBlocks;
        int shortDataLen = shortBlockLen - v.EcPerBlock;

        byte[] rsDivisor = ComputeReedSolomonDivisor(v.EcPerBlock);
        var dataBlocks = new byte[numBlocks][];
        var ecBlocks = new byte[numBlocks][];

        int offset = 0;
        for (int b = 0; b < numBlocks; b++)
        {
            int len = shortDataLen + (b < numShortBlocks ? 0 : 1);
            byte[] block = new byte[len];
            Array.Copy(data, offset, block, 0, len);
            offset += len;

            dataBlocks[b] = block;
            ecBlocks[b] = ComputeReedSolomonRemainder(block, rsDivisor);
        }

        var result = new List<byte>(v.TotalCodewords);
        int maxDataLen = shortDataLen + (numShortBlocks < numBlocks ? 1 : 0);
        for (int i = 0; i < maxDataLen; i++)
        {
            for (int b = 0; b < numBlocks; b++)
            {
                if (i < dataBlocks[b].Length)
                    result.Add(dataBlocks[b][i]);
            }
        }

        for (int i = 0; i < v.EcPerBlock; i++)
        {
            for (int b = 0; b < numBlocks; b++)
                result.Add(ecBlocks[b][i]);
        }

        return result.ToArray();
    }

    private static byte[] ComputeReedSolomonDivisor(int degree)
    {
        byte[] result = new byte[degree];
        result[degree - 1] = 1;
        byte root = 1;
        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                result[j] = GfMultiply(result[j], root);
                if (j + 1 < degree)
                    result[j] ^= result[j + 1];
            }
            root = GfMultiply(root, 0x02);
        }
        return result;
    }

    private static byte[] ComputeReedSolomonRemainder(byte[] data, byte[] divisor)
    {
        byte[] result = new byte[divisor.Length];
        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ result[0]);
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (int i = 0; i < divisor.Length; i++)
                result[i] ^= GfMultiply(divisor[i], factor);
        }
        return result;
    }

    private static byte GfMultiply(byte x, byte y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return (byte)z;
    }

    private static void DrawFunctionPatterns(bool[,] modules, bool[,] isFunction, VersionSpec v)
    {
        int size = modules.GetLength(0);

        // Timing patterns
        for (int i = 0; i < size; i++)
        {
            SetFunc(modules, isFunction, 6, i, i % 2 == 0);
            SetFunc(modules, isFunction, i, 6, i % 2 == 0);
        }

        // Finder patterns + separators
        DrawFinder(modules, isFunction, 3, 3);
        DrawFinder(modules, isFunction, size - 4, 3);
        DrawFinder(modules, isFunction, 3, size - 4);

        // Alignment patterns
        int[] align = v.AlignmentCenters;
        for (int i = 0; i < align.Length; i++)
        {
            for (int j = 0; j < align.Length; j++)
            {
                if ((i == 0 && j == 0) ||
                    (i == 0 && j == align.Length - 1) ||
                    (i == align.Length - 1 && j == 0))
                    continue;
                DrawAlignment(modules, isFunction, align[i], align[j]);
            }
        }

        // Reserve format info areas (filled after masking)
        DrawFormatBits(modules, isFunction, 0);

        // Version info (V7+)
        if (v.Version >= 7)
            DrawVersionBits(modules, isFunction, v.Version);
    }

    private static void DrawFinder(bool[,] modules, bool[,] isFunction, int cx, int cy)
    {
        int size = modules.GetLength(0);
        for (int dy = -4; dy <= 4; dy++)
        {
            for (int dx = -4; dx <= 4; dx++)
            {
                int x = cx + dx, y = cy + dy;
                if (x < 0 || x >= size || y < 0 || y >= size) continue;
                int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                SetFunc(modules, isFunction, x, y, dist != 2 && dist != 4);
            }
        }
    }

    private static void DrawAlignment(bool[,] modules, bool[,] isFunction, int cx, int cy)
    {
        for (int dy = -2; dy <= 2; dy++)
        {
            for (int dx = -2; dx <= 2; dx++)
            {
                int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                SetFunc(modules, isFunction, cx + dx, cy + dy, dist != 1);
            }
        }
    }

    private static void DrawFormatBits(bool[,] modules, bool[,] isFunction, int mask)
    {
        int size = modules.GetLength(0);
        // EC Level M = 00
        int data = (0b00 << 3) | mask;
        int rem = data;
        for (int i = 0; i < 10; i++)
            rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        int bits = ((data << 10) | rem) ^ 0x5412;

        // First copy (around top-left finder)
        for (int i = 0; i <= 5; i++) SetFunc(modules, isFunction, 8, i, GetBit(bits, i));
        SetFunc(modules, isFunction, 8, 7, GetBit(bits, 6));
        SetFunc(modules, isFunction, 8, 8, GetBit(bits, 7));
        SetFunc(modules, isFunction, 7, 8, GetBit(bits, 8));
        for (int i = 9; i < 15; i++) SetFunc(modules, isFunction, 14 - i, 8, GetBit(bits, i));

        // Second copy (top-right and bottom-left)
        for (int i = 0; i < 8; i++) SetFunc(modules, isFunction, size - 1 - i, 8, GetBit(bits, i));
        for (int i = 8; i < 15; i++) SetFunc(modules, isFunction, 8, size - 15 + i, GetBit(bits, i));
        SetFunc(modules, isFunction, 8, size - 8, true); // Dark module
    }

    private static void DrawVersionBits(bool[,] modules, bool[,] isFunction, int version)
    {
        int size = modules.GetLength(0);
        int rem = version;
        for (int i = 0; i < 12; i++)
            rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
        int bits = (version << 12) | rem;

        for (int i = 0; i < 18; i++)
        {
            bool bit = GetBit(bits, i);
            int a = size - 11 + i % 3;
            int b = i / 3;
            SetFunc(modules, isFunction, a, b, bit);
            SetFunc(modules, isFunction, b, a, bit);
        }
    }

    private static void DrawCodewords(bool[,] modules, bool[,] isFunction, byte[] data)
    {
        int size = modules.GetLength(0);
        int bitIdx = 0;
        int totalBits = data.Length * 8;

        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int vert = 0; vert < size; vert++)
            {
                for (int j = 0; j < 2; j++)
                {
                    int x = right - j;
                    bool upward = ((right + 1) & 2) == 0;
                    int y = upward ? size - 1 - vert : vert;
                    if (!isFunction[y, x] && bitIdx < totalBits)
                    {
                        modules[y, x] = ((data[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1) != 0;
                        bitIdx++;
                    }
                }
            }
        }
    }

    private static void ApplyMask(bool[,] modules, bool[,] isFunction, int mask)
    {
        int size = modules.GetLength(0);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                if (isFunction[y, x]) continue;
                bool invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => x * y % 2 + x * y % 3 == 0,
                    6 => (x * y % 2 + x * y % 3) % 2 == 0,
                    7 => ((x + y) % 2 + x * y % 3) % 2 == 0,
                    _ => false
                };
                if (invert) modules[y, x] = !modules[y, x];
            }
        }
    }

    private static int ComputePenalty(bool[,] m)
    {
        int size = m.GetLength(0);
        int penalty = 0;

        // Rule 1: runs of 5+ same-color modules in rows/cols
        for (int y = 0; y < size; y++)
        {
            int runLen = 1;
            for (int x = 1; x < size; x++)
            {
                if (m[y, x] == m[y, x - 1]) runLen++;
                else { if (runLen >= 5) penalty += 3 + (runLen - 5); runLen = 1; }
            }
            if (runLen >= 5) penalty += 3 + (runLen - 5);
        }

        for (int x = 0; x < size; x++)
        {
            int runLen = 1;
            for (int y = 1; y < size; y++)
            {
                if (m[y, x] == m[y - 1, x]) runLen++;
                else { if (runLen >= 5) penalty += 3 + (runLen - 5); runLen = 1; }
            }
            if (runLen >= 5) penalty += 3 + (runLen - 5);
        }

        // Rule 2: 2x2 blocks of same color
        for (int y = 0; y < size - 1; y++)
        {
            for (int x = 0; x < size - 1; x++)
            {
                bool c = m[y, x];
                if (c == m[y, x + 1] && c == m[y + 1, x] && c == m[y + 1, x + 1])
                    penalty += 3;
            }
        }

        // Rule 4: dark ratio balance
        int dark = 0;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                if (m[y, x]) dark++;
        int total = size * size;
        int k = Math.Abs(dark * 20 - total * 10) / total;
        penalty += k * 10;

        return penalty;
    }

    private static void SetFunc(bool[,] modules, bool[,] isFunction, int x, int y, bool dark)
    {
        modules[y, x] = dark;
        isFunction[y, x] = true;
    }

    private static bool GetBit(int val, int index) => ((val >> index) & 1) != 0;
}
