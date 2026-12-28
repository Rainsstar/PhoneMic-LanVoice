using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace SetupHelper;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        string rootDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        if (!File.Exists(Path.Combine(rootDir, "LanVoiceInput.csproj")))
            rootDir = Directory.GetCurrentDirectory();
        string icoPath = Path.Combine(rootDir, "app_icon.ico");
        string androidIconDir = Path.Combine(rootDir, @"AndroidApp\app\src\main\res\mipmap-xxxhdpi");
        string androidIconPath = Path.Combine(androidIconDir, "ic_launcher.png");
        string androidDrawableDir = Path.Combine(rootDir, @"AndroidApp\app\src\main\res\drawable-nodpi");
        string androidDrawablePath = Path.Combine(androidDrawableDir, "ic_launcher_3d.png");
        string targetExe = Path.Combine(rootDir, @"app_v2\LanVoiceInput.exe");
        string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string lnkPath = Path.Combine(desktopDir, "局域网语音联动.lnk");
        string oldVbsPath = Path.Combine(desktopDir, "局域网语音联动.vbs");

        // 1. Render 3D icon at 512x512
        using var master = Render3DIcon(512);

        Directory.CreateDirectory(androidIconDir);
        master.Save(androidIconPath, ImageFormat.Png);
        Directory.CreateDirectory(androidDrawableDir);
        master.Save(androidDrawablePath, ImageFormat.Png);
        Console.WriteLine($"Saved Android 3D icon: {androidIconPath} & {androidDrawablePath}");

        SaveMultiSizeIco(master, icoPath, [16, 24, 32, 48, 64, 128, 256]);
        Console.WriteLine($"Saved Windows 3D ICO: {icoPath}");

        // 2. Create real Windows .lnk shortcut on Desktop with 3D icon
        CreateDesktopShortcut(lnkPath, targetExe, Path.GetDirectoryName(targetExe)!, icoPath, "局域网手机语音输入联动工具");
        Console.WriteLine($"Created Desktop shortcut: {lnkPath}");

        // 3. Remove old .vbs shortcut if present
        if (File.Exists(oldVbsPath))
        {
            File.Delete(oldVbsPath);
            Console.WriteLine($"Removed old VBS shortcut: {oldVbsPath}");
        }
    }

    private static void CreateDesktopShortcut(
        string shortcutPath,
        string targetPath,
        string workingDirectory,
        string iconPath,
        string description)
    {
        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null)
            throw new InvalidOperationException("WScript.Shell COM object not available.");

        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic shortcut = shell.CreateShortcut(shortcutPath);
            try
            {
                shortcut.TargetPath = targetPath;
                shortcut.WorkingDirectory = workingDirectory;
                shortcut.IconLocation = $"{iconPath},0";
                shortcut.Description = description;
                shortcut.Save();
            }
            finally
            {
                Marshal.FinalReleaseComObject(shortcut);
            }
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }

    private static Bitmap Render3DIcon(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        float s = size / 512f;
        g.ScaleTransform(s, s);

        // Soft drop shadow behind squircle
        using (var shadowPath = CreateRoundedRect(22, 30, 468, 468, 112))
        using (var shadowBrush = new SolidBrush(Color.FromArgb(48, 8, 20, 48)))
        {
            g.FillPath(shadowBrush, shadowPath);
        }

        // Main 3D glossy sapphire-to-cyan squircle body
        var bodyRect = new RectangleF(18, 18, 476, 476);
        using (var bodyPath = CreateRoundedRect(bodyRect.X, bodyRect.Y, bodyRect.Width, bodyRect.Height, 112))
        {
            using (var bgGrad = new LinearGradientBrush(
                new PointF(20, 20),
                new PointF(492, 492),
                Color.FromArgb(29, 78, 216),
                Color.FromArgb(6, 182, 212)))
            {
                var blend = new ColorBlend
                {
                    Colors =
                    [
                        Color.FromArgb(30, 64, 175),
                        Color.FromArgb(37, 99, 235),
                        Color.FromArgb(14, 165, 233),
                        Color.FromArgb(6, 182, 212)
                    ],
                    Positions = [0f, 0.35f, 0.72f, 1f]
                };
                bgGrad.InterpolationColors = blend;
                g.FillPath(bgGrad, bodyPath);
            }

            g.SetClip(bodyPath);

            // Top glossy glass specular dome
            using (var glossPath = new GraphicsPath())
            {
                glossPath.AddEllipse(-30, -140, 572, 330);
                using var glossBrush = new LinearGradientBrush(
                    new PointF(256, 18),
                    new PointF(256, 195),
                    Color.FromArgb(120, 255, 255, 255),
                    Color.FromArgb(0, 255, 255, 255));
                g.FillPath(glossBrush, glossPath);
            }

            // Bottom luminous cyan bounce glow
            using (var bouncePath = new GraphicsPath())
            {
                bouncePath.AddEllipse(40, 355, 432, 200);
                using var bounceBrush = new PathGradientBrush(bouncePath)
                {
                    CenterColor = Color.FromArgb(95, 165, 243, 252),
                    SurroundColors = [Color.FromArgb(0, 6, 182, 212)]
                };
                g.FillPath(bounceBrush, bouncePath);
            }

            // Inner 3D glass bevel border
            using (var innerPen = new Pen(Color.FromArgb(110, 255, 255, 255), 5f))
            {
                using var innerPath = CreateRoundedRect(22, 22, 468, 468, 108);
                g.DrawPath(innerPen, innerPath);
            }

            g.ResetClip();

            // Outer crisp edge
            using var outerPen = new Pen(Color.FromArgb(90, 12, 40, 95), 2.5f);
            g.DrawPath(outerPen, bodyPath);
        }

        // Glowing 3D cyan-white sound wave arcs on both sides
        DrawGlowArc(g, 146, 252, 62, 138, 42, -84);   // Left inner
        DrawGlowArc(g, 114, 252, 92, 196, 48, -96);   // Left outer
        DrawGlowArc(g, 366, 252, 62, 138, -42, 84);   // Right inner
        DrawGlowArc(g, 398, 252, 92, 196, -48, 96);   // Right outer

        // Soft shadow behind microphone
        using (var micShadow = new GraphicsPath())
        {
            micShadow.AddEllipse(178, 396, 164, 34);
            using var sb = new PathGradientBrush(micShadow)
            {
                CenterColor = Color.FromArgb(115, 8, 24, 62),
                SurroundColors = [Color.FromArgb(0, 8, 24, 62)]
            };
            g.FillPath(sb, micShadow);
        }

        // 3D Stand base (beveled metallic ellipse)
        using (var baseBottom = new LinearGradientBrush(
            new PointF(186, 390), new PointF(326, 390),
            Color.FromArgb(100, 116, 139), Color.FromArgb(148, 163, 184)))
        {
            baseBottom.InterpolationColors = MetallicBlend(dark: true);
            g.FillEllipse(baseBottom, 188, 386, 136, 32);
        }
        using (var baseTop = new LinearGradientBrush(
            new PointF(190, 382), new PointF(322, 382),
            Color.FromArgb(203, 213, 225), Color.FromArgb(248, 250, 252)))
        {
            baseTop.InterpolationColors = MetallicBlend(dark: false);
            g.FillEllipse(baseTop, 190, 380, 132, 26);
        }

        // Vertical stand stem
        using (var stemBrush = new LinearGradientBrush(
            new PointF(242, 336), new PointF(270, 336),
            Color.FromArgb(148, 163, 184), Color.FromArgb(241, 245, 249)))
        {
            stemBrush.InterpolationColors = MetallicBlend(dark: false);
            g.FillRectangle(stemBrush, 244, 336, 24, 52);
        }

        // 3D U-shaped cradle yoke
        using (var yokeShadowPen = new Pen(Color.FromArgb(75, 15, 23, 42), 18f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawArc(yokeShadowPen, 168, 182, 176, 164, 10, 160);
        }
        using (var yokeBrush = new LinearGradientBrush(
            new PointF(164, 260), new PointF(348, 260),
            Color.FromArgb(148, 163, 184), Color.FromArgb(248, 250, 252)))
        {
            yokeBrush.InterpolationColors = MetallicBlend(dark: false);
            using var yokePen = new Pen(yokeBrush, 14f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(yokePen, 168, 178, 176, 164, 8, 164);
        }

        // Side pivot knobs
        using (var knobBrush = new LinearGradientBrush(
            new PointF(156, 236), new PointF(156, 272),
            Color.FromArgb(248, 250, 252), Color.FromArgb(100, 116, 139)))
        {
            g.FillPath(knobBrush, CreateRoundedRect(156, 236, 20, 34, 8));
            g.FillPath(knobBrush, CreateRoundedRect(336, 236, 20, 34, 8));
        }

        // 3D Microphone Capsule Body
        var micRect = new RectangleF(192, 92, 128, 224);
        using (var micPath = CreateRoundedRect(micRect.X, micRect.Y, micRect.Width, micRect.Height, 64))
        {
            // Metallic cylinder base fill
            using (var micGrad = new LinearGradientBrush(
                new PointF(micRect.X, 0), new PointF(micRect.Right, 0),
                Color.FromArgb(148, 163, 184), Color.FromArgb(241, 245, 249)))
            {
                micGrad.InterpolationColors = MetallicBlend(dark: false);
                g.FillPath(micGrad, micPath);
            }

            g.SetClip(micPath);

            // Upper grille mesh area (darker metallic with woven cross-hatch)
            var grilleRect = new RectangleF(micRect.X, micRect.Y, micRect.Width, 122);
            using (var grilleGrad = new LinearGradientBrush(
                new PointF(micRect.X, 0), new PointF(micRect.Right, 0),
                Color.FromArgb(71, 85, 105), Color.FromArgb(226, 232, 240)))
            {
                grilleGrad.InterpolationColors = new ColorBlend
                {
                    Colors =
                    [
                        Color.FromArgb(71, 85, 105),
                        Color.FromArgb(148, 163, 184),
                        Color.FromArgb(241, 245, 249),
                        Color.FromArgb(148, 163, 184),
                        Color.FromArgb(51, 65, 85)
                    ],
                    Positions = [0f, 0.25f, 0.44f, 0.72f, 1f]
                };
                g.FillRectangle(grilleGrad, grilleRect);
            }

            // Crisp diagonal grille mesh lines
            using (var meshDark = new Pen(Color.FromArgb(115, 30, 41, 59), 2.6f))
            using (var meshLight = new Pen(Color.FromArgb(95, 255, 255, 255), 1.4f))
            {
                for (float offset = -140; offset <= 260; offset += 12)
                {
                    g.DrawLine(meshDark, micRect.X + offset, micRect.Y, micRect.X + offset + 125, micRect.Y + 125);
                    g.DrawLine(meshDark, micRect.X + offset + 125, micRect.Y, micRect.X + offset, micRect.Y + 125);
                    g.DrawLine(meshLight, micRect.X + offset + 2, micRect.Y, micRect.X + offset + 127, micRect.Y + 125);
                }
            }

            // Specular highlight strip down left-center of capsule
            using (var specBrush = new LinearGradientBrush(
                new PointF(214, 92), new PointF(252, 92),
                Color.FromArgb(0, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)))
            {
                specBrush.InterpolationColors = new ColorBlend
                {
                    Colors =
                    [
                        Color.FromArgb(0, 255, 255, 255),
                        Color.FromArgb(150, 255, 255, 255),
                        Color.FromArgb(0, 255, 255, 255)
                    ],
                    Positions = [0f, 0.5f, 1f]
                };
                g.FillRectangle(specBrush, 214, 92, 38, 224);
            }

            // Metallic center collar band
            using (var bandBrush = new LinearGradientBrush(
                new PointF(micRect.X, 0), new PointF(micRect.Right, 0),
                Color.FromArgb(100, 116, 139), Color.FromArgb(248, 250, 252)))
            {
                bandBrush.InterpolationColors = MetallicBlend(dark: false);
                g.FillRectangle(bandBrush, micRect.X, 206, micRect.Width, 24);
            }
            using (var bandLine = new Pen(Color.FromArgb(130, 30, 41, 59), 2.5f))
            {
                g.DrawLine(bandLine, micRect.X, 206, micRect.Right, 206);
                g.DrawLine(bandLine, micRect.X, 230, micRect.Right, 230);
            }

            g.ResetClip();

            // Subtle capsule rim
            using var rimPen = new Pen(Color.FromArgb(120, 255, 255, 255), 2.5f);
            g.DrawPath(rimPen, micPath);
        }

        return bmp;
    }

    private static void DrawGlowArc(Graphics g, float cx, float cy, float rx, float ry, float startAngle, float sweepAngle)
    {
        // Note: For left arcs cx is center of ellipse to the right; we draw using standard bounding box
        bool isLeft = sweepAngle < 0;
        float x = isLeft ? cx - rx * 0.5f : cx - rx * 0.5f;
        float y = cy - ry / 2f;
        var rect = new RectangleF(x, y, rx, ry);

        float sa = isLeft ? 180 - Math.Abs(startAngle) : startAngle;
        float sw = isLeft ? Math.Abs(sweepAngle) : sweepAngle;

        using (var glowPen = new Pen(Color.FromArgb(70, 125, 211, 252), 20f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(glowPen, rect, sa, sw);

        using (var bodyPen = new Pen(Color.FromArgb(215, 224, 242, 254), 11f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(bodyPen, rect, sa, sw);

        using (var corePen = new Pen(Color.FromArgb(240, 255, 255, 255), 4.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(corePen, rect, sa, sw);
    }

    private static ColorBlend MetallicBlend(bool dark) => new()
    {
        Colors = dark
            ? [
                Color.FromArgb(71, 85, 105),
                Color.FromArgb(148, 163, 184),
                Color.FromArgb(226, 232, 240),
                Color.FromArgb(100, 116, 139),
                Color.FromArgb(51, 65, 85)
              ]
            : [
                Color.FromArgb(120, 138, 162),
                Color.FromArgb(226, 232, 240),
                Color.FromArgb(255, 255, 255),
                Color.FromArgb(176, 192, 210),
                Color.FromArgb(95, 112, 136)
              ],
        Positions = [0f, 0.22f, 0.42f, 0.72f, 1f]
    };

    private static GraphicsPath CreateRoundedRect(float x, float y, float w, float h, float r)
    {
        float d = r * 2;
        var path = new GraphicsPath();
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static void SaveMultiSizeIco(Bitmap master, string icoPath, int[] sizes)
    {
        var pngBlobs = new List<byte[]>(sizes.Length);
        foreach (int sz in sizes)
        {
            using var resized = new Bitmap(sz, sz, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(resized))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(master, 0, 0, sz, sz);
            }
            using var ms = new MemoryStream();
            resized.Save(ms, ImageFormat.Png);
            pngBlobs.Add(ms.ToArray());
        }

        using var fs = File.Create(icoPath);
        using var bw = new BinaryWriter(fs);

        // ICONDIR header
        bw.Write((ushort)0); // reserved
        bw.Write((ushort)1); // type: ICO
        bw.Write((ushort)sizes.Length);

        int offset = 6 + sizes.Length * 16;
        for (int i = 0; i < sizes.Length; i++)
        {
            int sz = sizes[i];
            byte dim = sz >= 256 ? (byte)0 : (byte)sz;
            bw.Write(dim); // width
            bw.Write(dim); // height
            bw.Write((byte)0); // color count
            bw.Write((byte)0); // reserved
            bw.Write((ushort)1); // planes
            bw.Write((ushort)32); // bpp
            bw.Write(pngBlobs[i].Length);
            bw.Write(offset);
            offset += pngBlobs[i].Length;
        }

        foreach (var blob in pngBlobs)
            bw.Write(blob);
    }
}
