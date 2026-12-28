using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace LanVoiceInput;

public sealed class UdpMicReceiver : IDisposable
{
    public sealed record AudioDeviceOption(int DeviceId, string Name, bool IsVirtual);
    public sealed record MicStatusSnapshot(
        bool IsStreaming,
        bool HasVirtualDevice,
        bool IsMuted,
        bool IsStandbySilence,
        int SampleRate,
        int AudioLevelPercent,
        long PacketsReceived,
        long PacketsLost,
        long PacketsDropped,
        string TargetDeviceName,
        string? LastError);

    private const int DefaultSampleRate = 48000;
    private const int EcoSampleRate = 16000;
    private const short Channels = 1;
    private const short BitsPerSample = 16;
    private const int BufferCount = 16;
    private const int MaxPacketPcmBytes = 3840; // up to 40ms @ 48kHz mono 16-bit
    private const int HeaderSize = 12;

    private readonly AppConfig _config;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _audioLock = new();

    private UdpClient? _udp;
    private Task? _recvTask;
    private Task? _idleWatchTask;

    private IntPtr _hWaveOut = IntPtr.Zero;
    private int _openedDeviceId = -2;
    private int _activeSampleRate = DefaultSampleRate;
    private string _activeDeviceName = "";
    private long _lastPacketTicks;
    private long _lastSleepEchoTicks;
    private volatile IPEndPoint? _lastPhoneEndPoint;
    private volatile bool _hostFocusActive = true;
    private volatile bool _isStreaming;
    private volatile bool _isMuted;
    private volatile bool _isStandbySilence;
    private volatile int _audioLevelPercent;
    private string? _lastError;
    private long _lastErrorLogTicks;

    private bool _hasLastSeq;
    private uint _lastSeq;
    private long _packetsReceived;
    private long _packetsLost;
    private long _packetsDropped;

    private readonly WaveSlot[] _slots = new WaveSlot[BufferCount];
    private int _nextSlot;

    public event Action<bool, string>? StreamingStateChanged;
    public event Action<string>? ActivityLogged;
    public event Action<byte[], int, int, int>? AudioFrameReceived;
    public event Action? StreamEnded;

    public int UdpPort => _config.Port + 1;
    public bool IsStreaming => _isStreaming;
    public string ActiveDeviceName => _activeDeviceName;
    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            _isMuted = value;
            if (value) _audioLevelPercent = 0;
            ActivityLogged?.Invoke(value ? "无线麦克风已静音" : "无线麦克风已取消静音");
        }
    }

    public UdpMicReceiver(AppConfig config)
    {
        _config = config;
        for (int i = 0; i < BufferCount; i++)
        {
            _slots[i] = new WaveSlot(MaxPacketPcmBytes);
        }
    }

    public static uint ComputeTokenHash(string token)
    {
        unchecked
        {
            uint hash = 2166136261u;
            foreach (byte b in Encoding.UTF8.GetBytes(token ?? ""))
            {
                hash ^= b;
                hash *= 16777619u;
            }
            return hash;
        }
    }

    public static List<AudioDeviceOption> ListOutputDevices()
    {
        var list = new List<AudioDeviceOption>();
        uint count = waveOutGetNumDevs();
        for (uint i = 0; i < count; i++)
        {
            var caps = new WAVEOUTCAPSW();
            if (waveOutGetDevCapsW((UIntPtr)i, ref caps, (uint)Marshal.SizeOf<WAVEOUTCAPSW>()) == 0)
            {
                var name = (caps.szPname ?? "").Trim();
                bool isVirtual = IsVirtualDeviceName(name);
                list.Add(new AudioDeviceOption((int)i, name, isVirtual));
            }
        }
        return list;
    }

    private static bool IsVirtualDeviceName(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        return name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase)
            || name.Contains("CABLE In", StringComparison.OrdinalIgnoreCase)
            || name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Virtual Audio", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Virtual Mic", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Steam Streaming", StringComparison.OrdinalIgnoreCase);
    }

    public (int DeviceId, string Name, bool IsVirtual) ResolveTargetDeviceInfo()
    {
        var devices = ListOutputDevices();
        if (!string.IsNullOrWhiteSpace(_config.MicOutputDeviceName))
        {
            var exact = devices.FirstOrDefault(d =>
                string.Equals(d.Name, _config.MicOutputDeviceName, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return (exact.DeviceId, exact.Name, exact.IsVirtual);
        }

        // 优先精确匹配 VB-Audio 的 CABLE Input（避免误选 CABLE In 16ch），其次匹配其它虚拟声卡
        var cableMain = devices.FirstOrDefault(d =>
            d.Name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase));
        if (cableMain != null) return (cableMain.DeviceId, cableMain.Name, true);

        var virt = devices.FirstOrDefault(d => d.IsVirtual);
        if (virt != null) return (virt.DeviceId, virt.Name, true);

        return (-1, "系统默认输出设备（未检测到虚拟声卡）", false);
    }

    public (int DeviceId, string Name) ResolveTargetDevice()
    {
        var info = ResolveTargetDeviceInfo();
        return (info.DeviceId, info.Name);
    }

    public MicStatusSnapshot GetStatusSnapshot()
    {
        var target = _isStreaming && !string.IsNullOrEmpty(_activeDeviceName)
            ? (_openedDeviceId, _activeDeviceName, IsVirtualDeviceName(_activeDeviceName))
            : ResolveTargetDeviceInfo();

        return new MicStatusSnapshot(
            IsStreaming: _isStreaming,
            HasVirtualDevice: target.Item3,
            IsMuted: _isMuted,
            IsStandbySilence: _isStreaming && _isStandbySilence,
            SampleRate: _activeSampleRate,
            AudioLevelPercent: _isStreaming && !_isStandbySilence ? _audioLevelPercent : 0,
            PacketsReceived: Interlocked.Read(ref _packetsReceived),
            PacketsLost: Interlocked.Read(ref _packetsLost),
            PacketsDropped: Interlocked.Read(ref _packetsDropped),
            TargetDeviceName: target.Item2,
            LastError: Volatile.Read(ref _lastError));
    }

    public void Start()
    {
        if (_udp != null) return;
        _udp = new UdpClient(new IPEndPoint(IPAddress.Any, UdpPort));
        _udp.Client.ReceiveBufferSize = 256 * 1024;
        _recvTask = Task.Run(() => ReceiveLoopAsync(_cts.Token));
        _idleWatchTask = Task.Run(() => IdleWatchLoopAsync(_cts.Token));
    }

    public void SetHostFocusActive(bool active)
    {
        bool changed = _hostFocusActive != active;
        _hostFocusActive = active;
        if (changed && _lastPhoneEndPoint != null)
        {
            SendHostControlPacket(active ? 1 : 0, sendTwice: true);
        }
    }

    private void SendHostControlPacket(int cmd, bool sendTwice)
    {
        var ep = _lastPhoneEndPoint;
        var udp = _udp;
        if (ep == null || udp == null) return;

        var pkt = new byte[HeaderSize];
        pkt[0] = (byte)'L';
        pkt[1] = (byte)'V';
        pkt[2] = (byte)'C';
        pkt[3] = (byte)'1';
        BitConverter.TryWriteBytes(pkt.AsSpan(4, 4), ComputeTokenHash(_config.Token));
        BitConverter.TryWriteBytes(pkt.AsSpan(8, 4), cmd);

        _ = Task.Run(async () =>
        {
            try
            {
                await udp.SendAsync(pkt, pkt.Length, ep);
                if (sendTwice)
                {
                    await Task.Delay(80);
                    if (_lastPhoneEndPoint != null && _udp != null)
                        await _udp.SendAsync(pkt, pkt.Length, ep);
                }
            }
            catch { }
        });
    }

    public void ReloadOutputDevice()
    {
        bool wasStreaming = _isStreaming;
        string prevName = _activeDeviceName;
        lock (_audioLock)
        {
            CloseWaveOutLocked();
        }
        _isStreaming = false;
        _audioLevelPercent = 0;
        if (wasStreaming)
        {
            StreamingStateChanged?.Invoke(false, prevName);
            ActivityLogged?.Invoke("已切换无线麦输出设备，等待下一帧重连");
        }
    }

    private void ReportErrorThrottled(string msg)
    {
        Volatile.Write(ref _lastError, msg);
        long now = DateTime.UtcNow.Ticks;
        long prev = Interlocked.Read(ref _lastErrorLogTicks);
        if ((now - prev) > TimeSpan.FromSeconds(5).Ticks)
        {
            Interlocked.Exchange(ref _lastErrorLogTicks, now);
            ActivityLogged?.Invoke(msg);
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _udp != null)
        {
            try
            {
                var res = await _udp.ReceiveAsync(ct);
                var buf = res.Buffer;
                if (buf.Length < HeaderSize) continue;

                bool isLvm1 = buf[0] == (byte)'L' && buf[1] == (byte)'V' && buf[2] == (byte)'M' && buf[3] == (byte)'1';
                bool isLvm2 = buf[0] == (byte)'L' && buf[1] == (byte)'V' && buf[2] == (byte)'M' && buf[3] == (byte)'2';
                bool isKeepAlive = buf[0] == (byte)'L' && buf[1] == (byte)'V' && buf[2] == (byte)'K' && buf[3] == (byte)'1';
                bool isBye = buf[0] == (byte)'L' && buf[1] == (byte)'V' && buf[2] == (byte)'B' && buf[3] == (byte)'1';
                if (!isLvm1 && !isLvm2 && !isKeepAlive && !isBye)
                    continue;

                uint pktHash = BitConverter.ToUInt32(buf, 4);
                if (pktHash != ComputeTokenHash(_config.Token))
                    continue;

                if (isBye)
                {
                    bool wasStreaming = _isStreaming;
                    string prevName = _activeDeviceName;
                    _lastPhoneEndPoint = null;
                    lock (_audioLock)
                    {
                        CloseWaveOutLocked();
                    }
                    _isStreaming = false;
                    _isStandbySilence = false;
                    _audioLevelPercent = 0;
                    _hasLastSeq = false;
                    if (wasStreaming)
                    {
                        StreamEnded?.Invoke();
                        StreamingStateChanged?.Invoke(false, prevName);
                        ActivityLogged?.Invoke("无线麦克风已暂停");
                    }
                    continue;
                }

                _lastPhoneEndPoint = res.RemoteEndPoint;
                long nowTicks = DateTime.UtcNow.Ticks;
                Interlocked.Exchange(ref _lastPacketTicks, nowTicks);

                if (isKeepAlive)
                {
                    // 省电模式静音/无人说话时的 10s 心跳保活包（不强制截断正在说的句子，由 ASR 统一 0.95s 静音断句）
                    int kaRate = BitConverter.ToInt32(buf, 8);
                    if (kaRate is EcoSampleRate or DefaultSampleRate)
                        _activeSampleRate = kaRate;
                    _isStandbySilence = true;
                    _audioLevelPercent = 0;
                    if (!_isStreaming)
                    {
                        var target = ResolveTargetDevice();
                        _activeDeviceName = target.Name;
                        _isStreaming = true;
                        StreamingStateChanged?.Invoke(true, target.Name);
                        ActivityLogged?.Invoke($"无线麦克风已接入（节能待机）→ {target.Name}");
                    }
                    // 若当前电脑焦点不在输入框，主动通知手机保持休眠
                    if (!_hostFocusActive && (nowTicks - Interlocked.Read(ref _lastSleepEchoTicks)) > TimeSpan.FromMilliseconds(500).Ticks)
                    {
                        Interlocked.Exchange(ref _lastSleepEchoTicks, nowTicks);
                        SendHostControlPacket(0, sendTwice: false);
                    }
                    continue;
                }

                // 若电脑焦点不在输入框且启用了焦点门控，立刻回发 LVC1(0) 让手机硬件休眠
                if (!_hostFocusActive)
                {
                    if ((nowTicks - Interlocked.Read(ref _lastSleepEchoTicks)) > TimeSpan.FromMilliseconds(500).Ticks)
                    {
                        Interlocked.Exchange(ref _lastSleepEchoTicks, nowTicks);
                        SendHostControlPacket(0, sendTwice: false);
                    }
                    continue;
                }

                int pcmLen = buf.Length - HeaderSize;
                if (pcmLen <= 0 || pcmLen > MaxPacketPcmBytes || (pcmLen & 1) != 0)
                    continue;

                int sampleRate = isLvm2 ? EcoSampleRate : DefaultSampleRate;
                _isStandbySilence = false;

                uint seq = BitConverter.ToUInt32(buf, 8);
                UpdatePacketStats(seq);

                WritePcmFrame(buf, HeaderSize, pcmLen, sampleRate);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                // Ignore transient socket errors
            }
        }
    }

    private async Task IdleWatchLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(800, ct);
                if (!_isStreaming) continue;

                long lastTicks = Interlocked.Read(ref _lastPacketTicks);
                // 适配手机端 10s 超低功耗心跳（连续丢 2 个心跳也不误断开）
                if ((DateTime.UtcNow.Ticks - lastTicks) > TimeSpan.FromSeconds(28).Ticks)
                {
                    lock (_audioLock)
                    {
                        CloseWaveOutLocked();
                    }
                    _isStreaming = false;
                    _isStandbySilence = false;
                    _lastPhoneEndPoint = null;
                    _audioLevelPercent = 0;
                    _hasLastSeq = false;
                    StreamEnded?.Invoke();
                    StreamingStateChanged?.Invoke(false, _activeDeviceName);
                    ActivityLogged?.Invoke("无线麦克风已停止");
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch { }
        }
    }

    private void UpdatePacketStats(uint seq)
    {
        Interlocked.Increment(ref _packetsReceived);
        if (_hasLastSeq)
        {
            uint delta = unchecked(seq - _lastSeq);
            if (delta == 0)
            {
                return;
            }
            if (delta > 1 && delta < 1000)
            {
                Interlocked.Add(ref _packetsLost, delta - 1);
            }
            else if (delta >= 1000)
            {
                // 手机端重启了采集流，重置计数基准
                Interlocked.Exchange(ref _packetsReceived, 1);
                Interlocked.Exchange(ref _packetsLost, 0);
                Interlocked.Exchange(ref _packetsDropped, 0);
            }
        }
        _hasLastSeq = true;
        _lastSeq = seq;
    }

    private void WritePcmFrame(byte[] packet, int offset, int length, int sampleRate)
    {
        bool justStarted = false;
        string devName = "";

        lock (_audioLock)
        {
            if (_hWaveOut != IntPtr.Zero && _activeSampleRate != sampleRate)
            {
                CloseWaveOutLocked();
            }

            if (_hWaveOut == IntPtr.Zero)
            {
                var target = ResolveTargetDevice();
                if (!OpenWaveOutLocked(target.DeviceId, target.Name, sampleRate))
                    return;
                justStarted = !_isStreaming;
                devName = target.Name;
                Volatile.Write(ref _lastError, null);
            }

            // 找一个空闲的 WAVEHDR 槽位（零堆分配）
            WaveSlot? chosen = null;
            for (int i = 0; i < BufferCount; i++)
            {
                int idx = (_nextSlot + i) % BufferCount;
                var slot = _slots[idx];
                if (!slot.InUse || (slot.Header.dwFlags & WHDR_DONE) != 0)
                {
                    if (slot.Prepared)
                    {
                        waveOutUnprepareHeader(_hWaveOut, ref slot.Header, (uint)Marshal.SizeOf<WAVEHDR>());
                        slot.Prepared = false;
                    }
                    slot.InUse = false;
                    chosen = slot;
                    _nextSlot = (idx + 1) % BufferCount;
                    break;
                }
            }

            if (chosen == null)
            {
                // 队列满时丢弃这一帧以保低延迟，避免声音越积越慢
                Interlocked.Increment(ref _packetsDropped);
                return;
            }

            if (_isMuted)
            {
                Array.Clear(chosen.Data, 0, length);
                _audioLevelPercent = 0;
            }
            else
            {
                float gain = Math.Clamp(_config.MicGain, 0.5f, 3.0f);
                double sumSq = 0;
                int samples = length >> 1;
                if (Math.Abs(gain - 1.0f) < 0.01f)
                {
                    Buffer.BlockCopy(packet, offset, chosen.Data, 0, length);
                    for (int i = 0; i < length; i += 2)
                    {
                        short s = (short)(packet[offset + i] | (packet[offset + i + 1] << 8));
                        sumSq += s * s;
                    }
                }
                else
                {
                    for (int i = 0; i < length; i += 2)
                    {
                        short s = (short)(packet[offset + i] | (packet[offset + i + 1] << 8));
                        int scaled = (int)MathF.Round(s * gain);
                        if (scaled > short.MaxValue) scaled = short.MaxValue;
                        else if (scaled < short.MinValue) scaled = short.MinValue;
                        short outS = (short)scaled;
                        chosen.Data[i] = (byte)(outS & 0xFF);
                        chosen.Data[i + 1] = (byte)((outS >> 8) & 0xFF);
                        sumSq += outS * outS;
                    }
                }

                if (samples > 0)
                {
                    double rms = Math.Sqrt(sumSq / samples) / 32768.0;
                    // 适度放大语音显示动态范围，方便肉眼判断是否收到有效人声
                    int level = (int)Math.Clamp(Math.Round(rms * 320.0), 0, 100);
                    _audioLevelPercent = level;
                }
                // 把增益后的单声道 PCM16 副本送给本地离线语音识别（不阻塞虚拟声卡输出）
                if (AudioFrameReceived != null)
                {
                    AudioFrameReceived.Invoke(chosen.Data, 0, length, sampleRate);
                }
            }

            chosen.Header = new WAVEHDR
            {
                lpData = chosen.DataHandle.AddrOfPinnedObject(),
                dwBufferLength = (uint)length,
                dwFlags = 0
            };

            int prepRes = waveOutPrepareHeader(_hWaveOut, ref chosen.Header, (uint)Marshal.SizeOf<WAVEHDR>());
            if (prepRes == 0)
            {
                chosen.Prepared = true;
                int writeRes = waveOutWrite(_hWaveOut, ref chosen.Header, (uint)Marshal.SizeOf<WAVEHDR>());
                if (writeRes == 0)
                {
                    chosen.InUse = true;
                }
                else
                {
                    waveOutUnprepareHeader(_hWaveOut, ref chosen.Header, (uint)Marshal.SizeOf<WAVEHDR>());
                    chosen.Prepared = false;
                    ReportErrorThrottled($"无线麦写入声卡失败（WinMM {writeRes}）");
                }
            }
            else
            {
                ReportErrorThrottled($"无线麦缓冲准备失败（WinMM {prepRes}）");
            }
        }

        if (justStarted)
        {
            _isStreaming = true;
            StreamingStateChanged?.Invoke(true, devName);
            ActivityLogged?.Invoke($"无线麦克风已接入 → {devName}");
        }
    }

    private bool OpenWaveOutLocked(int deviceId, string deviceName, int sampleRate)
    {
        var fmt = new WAVEFORMATEX
        {
            wFormatTag = 1, // WAVE_FORMAT_PCM
            nChannels = Channels,
            nSamplesPerSec = sampleRate,
            wBitsPerSample = BitsPerSample,
            nBlockAlign = (short)(Channels * (BitsPerSample / 8)),
            nAvgBytesPerSec = sampleRate * Channels * (BitsPerSample / 8),
            cbSize = 0
        };

        uint devArg = deviceId < 0 ? 0xFFFFFFFFu : (uint)deviceId;
        int mmRes = waveOutOpen(out var handle, devArg, ref fmt, IntPtr.Zero, IntPtr.Zero, 0);
        if (mmRes != 0)
        {
            ReportErrorThrottled($"无法打开音频设备「{deviceName}」（WinMM {mmRes}）");
            return false;
        }

        _hWaveOut = handle;
        _openedDeviceId = deviceId;
        _activeSampleRate = sampleRate;
        _activeDeviceName = deviceName;
        return true;
    }

    private void CloseWaveOutLocked()
    {
        if (_hWaveOut == IntPtr.Zero) return;
        try
        {
            waveOutReset(_hWaveOut);
            for (int i = 0; i < BufferCount; i++)
            {
                var slot = _slots[i];
                if (slot.Prepared)
                {
                    waveOutUnprepareHeader(_hWaveOut, ref slot.Header, (uint)Marshal.SizeOf<WAVEHDR>());
                    slot.Prepared = false;
                }
                slot.InUse = false;
            }
            waveOutClose(_hWaveOut);
        }
        catch { }
        _hWaveOut = IntPtr.Zero;
        _openedDeviceId = -2;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _udp?.Close(); } catch { }
        try { _udp?.Dispose(); } catch { }
        _udp = null;
        try { _recvTask?.Wait(300); } catch { }
        try { _idleWatchTask?.Wait(300); } catch { }
        lock (_audioLock)
        {
            CloseWaveOutLocked();
        }
        for (int i = 0; i < BufferCount; i++)
        {
            _slots[i].Dispose();
        }
        _cts.Dispose();
    }

    private sealed class WaveSlot : IDisposable
    {
        public readonly byte[] Data;
        public GCHandle DataHandle;
        public WAVEHDR Header;
        public bool Prepared;
        public bool InUse;

        public WaveSlot(int size)
        {
            Data = new byte[size];
            DataHandle = GCHandle.Alloc(Data, GCHandleType.Pinned);
        }

        public void Dispose()
        {
            if (DataHandle.IsAllocated)
                DataHandle.Free();
        }
    }

    private const uint WHDR_DONE = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public short wFormatTag;
        public short nChannels;
        public int nSamplesPerSec;
        public int nAvgBytesPerSec;
        public short nBlockAlign;
        public short wBitsPerSample;
        public short cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WAVEOUTCAPSW
    {
        public ushort wMid;
        public ushort wPid;
        public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szPname;
        public uint dwFormats;
        public ushort wChannels;
        public ushort wReserved1;
        public uint dwSupport;
    }

    [DllImport("winmm.dll")]
    private static extern uint waveOutGetNumDevs();

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern int waveOutGetDevCapsW(UIntPtr uDeviceID, ref WAVEOUTCAPSW pwoc, uint cbwoc);

    [DllImport("winmm.dll")]
    private static extern int waveOutOpen(out IntPtr phwo, uint uDeviceID, ref WAVEFORMATEX pwfx, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);

    [DllImport("winmm.dll")]
    private static extern int waveOutPrepareHeader(IntPtr hwo, ref WAVEHDR pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern int waveOutUnprepareHeader(IntPtr hwo, ref WAVEHDR pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern int waveOutWrite(IntPtr hwo, ref WAVEHDR pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern int waveOutReset(IntPtr hwo);

    [DllImport("winmm.dll")]
    private static extern int waveOutClose(IntPtr hwo);
}
