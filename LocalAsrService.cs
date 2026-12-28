using System.Diagnostics;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using SherpaOnnx;

namespace LanVoiceInput;

public sealed partial class LocalAsrService : IDisposable
{
    private const int TargetSampleRate = 16000;
    private const int PreRollSamples = 4800;           // 300ms pre-roll（防止开口首字被切）
    private const int MinSpeechSamples = 1600;         // 100ms（短词如“好的/对/发送”不丢）
    // 统一按“最后一次检测到人声的墙钟时间”断句，兼容手机 16k 停发包与 48k 连续流
    private const long EndSpeechSilenceMs = 950;       // 停顿 0.95s 再出字，避免句中换气被提前截断
    private const int MaxUtteranceSamples = 16000 * 10; // 10s max per segment
    private const float BaseStartRmsThreshold = 0.012f;
    private const float BaseContinueRmsThreshold = 0.008f;
    private const float MaxAdaptiveStartThreshold = 0.032f; // 限制底噪上限，防止第一句后把第二句吞掉

    private const string ModelArchiveUrl =
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2024-07-17.tar.bz2";
    private const string HfMirrorModelUrl =
        "https://hf-mirror.com/csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2024-07-17/resolve/main/model.int8.onnx";
    private const string HfMirrorTokensUrl =
        "https://hf-mirror.com/csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2024-07-17/resolve/main/tokens.txt";
    private const string ExtractedFolderName = "sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2024-07-17";

    private readonly AppConfig _config;
    private readonly object _vadLock = new();
    private readonly object _recognizerLock = new();
    private readonly CancellationTokenSource _cts = new();

    private readonly float[] _preRoll = new float[PreRollSamples];
    private int _preRollPos;
    private int _preRollCount;

    private readonly List<float> _utterance = new(TargetSampleRate * 4);
    private bool _inSpeech;
    private int _speechSamples;
    private float _noiseFloorRms = 0.003f;
    private long _lastSpeechTicks;

    private readonly Channel<float[]> _decodeQueue = Channel.CreateBounded<float[]>(
        new BoundedChannelOptions(8)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });

    private OfflineRecognizer? _recognizer;
    private string _loadedLanguage = "";
    private volatile bool _isLoading;
    private volatile bool _isDownloading;
    private string _statusText = "未加载";
    private readonly Task _workerTask;
    private readonly Task _watchdogTask;

    public event Action<string, long>? TextRecognized;
    public event Action<string>? StatusChanged;

    public bool IsReady => _recognizer != null;
    public bool IsLoading => _isLoading;
    public bool IsDownloading => _isDownloading;
    public string StatusText => _statusText;

    public static string ModelsRootDirectory => Path.Combine(AppConfig.ConfigDirectory, "models");
    public static string ModelDirectory => Path.Combine(ModelsRootDirectory, "sense-voice-int8");
    public static string ModelPath => Path.Combine(ModelDirectory, "model.int8.onnx");
    public static string TokensPath => Path.Combine(ModelDirectory, "tokens.txt");

    public static bool IsModelReady() => File.Exists(ModelPath) && File.Exists(TokensPath);

    public LocalAsrService(AppConfig config)
    {
        _config = config;
        _workerTask = Task.Run(() => DecodeLoopAsync(_cts.Token));
        _watchdogTask = Task.Run(() => IdleFlushLoopAsync(_cts.Token));
        SetStatus(IsModelReady() ? "模型已就绪（未启用）" : "未下载模型（约 228MB）");
    }

    private async Task IdleFlushLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(100, ct);
                float[]? readyToDecode = null;
                lock (_vadLock)
                {
                    if (_inSpeech && _lastSpeechTicks > 0)
                    {
                        double silentMs = (DateTime.UtcNow.Ticks - _lastSpeechTicks) / (double)TimeSpan.TicksPerMillisecond;
                        if (silentMs >= EndSpeechSilenceMs)
                        {
                            readyToDecode = FinalizeLocked();
                        }
                    }
                }
                if (readyToDecode != null)
                {
                    _decodeQueue.Writer.TryWrite(readyToDecode);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch { }
        }
    }

    private void SetStatus(string status)
    {
        _statusText = status;
        StatusChanged?.Invoke(status);
    }

    public Task EnsureLoadedAsync()
    {
        if (!IsModelReady())
        {
            SetStatus("未下载模型（约 228MB）");
            return Task.CompletedTask;
        }

        string desiredLang = string.IsNullOrWhiteSpace(_config.LocalAsrLanguage) ? "auto" : _config.LocalAsrLanguage.Trim();
        lock (_recognizerLock)
        {
            if (_recognizer != null && string.Equals(_loadedLanguage, desiredLang, StringComparison.OrdinalIgnoreCase))
            {
                return Task.CompletedTask;
            }
            if (_isLoading)
            {
                return Task.CompletedTask;
            }
            _isLoading = true;
        }

        SetStatus("正在加载 SenseVoice 本地模型...");
        return Task.Run(() =>
        {
            var sw = Stopwatch.StartNew();
            try
            {
                int threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 6);
                var cfg = new OfflineRecognizerConfig
                {
                    ModelConfig = new OfflineModelConfig
                    {
                        SenseVoice = new OfflineSenseVoiceModelConfig
                        {
                            Model = ModelPath,
                            Language = desiredLang,
                            UseInverseTextNormalization = 1
                        },
                        Tokens = TokensPath,
                        NumThreads = threads,
                        Debug = 0,
                        Provider = "cpu"
                    }
                };
                var next = new OfflineRecognizer(cfg);
                lock (_recognizerLock)
                {
                    var old = _recognizer;
                    _recognizer = next;
                    _loadedLanguage = desiredLang;
                    old?.Dispose();
                }
                sw.Stop();
                SetStatus($"就绪（{desiredLang}，{threads}线程，加载 {sw.ElapsedMilliseconds}ms）");
            }
            catch (Exception ex)
            {
                SetStatus($"模型加载失败：{ex.Message}");
            }
            finally
            {
                _isLoading = false;
            }
        });
    }

    public async Task<bool> DownloadModelAsync(CancellationToken ct = default)
    {
        if (IsModelReady())
        {
            SetStatus("模型已就绪");
            return true;
        }
        if (_isDownloading) return false;
        _isDownloading = true;

        try
        {
            Directory.CreateDirectory(ModelsRootDirectory);
            string archivePath = Path.Combine(ModelsRootDirectory, "sense-voice-int8.tar.bz2");

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            bool extracted = false;

            try
            {
                SetStatus("正在从 GitHub 下载 SenseVoice 模型（~155MB）...");
                await DownloadFileWithProgressAsync(http, ModelArchiveUrl, archivePath, "下载中", ct);
                SetStatus("正在解压 SenseVoice 模型...");
                await ExtractTarBz2Async(archivePath, ModelsRootDirectory, ct);
                string extractedDir = Path.Combine(ModelsRootDirectory, ExtractedFolderName);
                if (Directory.Exists(extractedDir))
                {
                    if (Directory.Exists(ModelDirectory))
                        Directory.Delete(ModelDirectory, true);
                    Directory.Move(extractedDir, ModelDirectory);
                }
                extracted = IsModelReady();
            }
            catch
            {
                // GitHub 慢或不可达时自动切换 HuggingFace 国内镜像逐文件下载
                SetStatus("GitHub 下载失败，正在切换镜像下载...");
                Directory.CreateDirectory(ModelDirectory);
                await DownloadFileWithProgressAsync(http, HfMirrorModelUrl, ModelPath, "下载模型", ct);
                await DownloadFileWithProgressAsync(http, HfMirrorTokensUrl, TokensPath, "下载词表", ct);
                extracted = IsModelReady();
            }
            finally
            {
                try { if (File.Exists(archivePath)) File.Delete(archivePath); } catch { }
            }

            if (extracted)
            {
                SetStatus("模型下载完成，准备加载...");
                return true;
            }
            SetStatus("模型下载不完整，请重试");
            return false;
        }
        catch (Exception ex)
        {
            SetStatus($"下载失败：{ex.Message}");
            return false;
        }
        finally
        {
            _isDownloading = false;
        }
    }

    private async Task DownloadFileWithProgressAsync(HttpClient http, string url, string destPath, string label, CancellationToken ct)
    {
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        long? total = resp.Content.Headers.ContentLength;
        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Create(destPath);
        byte[] buf = new byte[64 * 1024];
        long readTotal = 0;
        long lastReportMs = 0;
        var sw = Stopwatch.StartNew();
        while (true)
        {
            int n = await src.ReadAsync(buf, ct);
            if (n <= 0) break;
            await dst.WriteAsync(buf.AsMemory(0, n), ct);
            readTotal += n;
            if (sw.ElapsedMilliseconds - lastReportMs >= 500)
            {
                lastReportMs = sw.ElapsedMilliseconds;
                if (total.HasValue && total.Value > 0)
                {
                    int pct = (int)(readTotal * 100 / total.Value);
                    SetStatus($"{label}：{pct}%（{readTotal / 1048576.0:F1} / {total.Value / 1048576.0:F1} MB）");
                }
                else
                {
                    SetStatus($"{label}：{readTotal / 1048576.0:F1} MB");
                }
            }
        }
    }

    private static async Task ExtractTarBz2Async(string archivePath, string destDir, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "tar.exe",
            Arguments = $"-xjf \"{archivePath}\" -C \"{destDir}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动系统 tar.exe 解压模型");
        await proc.WaitForExitAsync(ct);
        if (proc.ExitCode != 0)
        {
            string err = await proc.StandardError.ReadToEndAsync(ct);
            throw new InvalidOperationException($"解压失败 (exit {proc.ExitCode}): {err}");
        }
    }

    public void FeedPcm16(byte[] buffer, int offset, int length, int sampleRate)
    {
        if (!_config.LocalAsrEnabled || _recognizer == null) return;
        if (length <= 0) return;

        float[] chunk16k = ConvertTo16kFloat(buffer, offset, length, sampleRate);
        if (chunk16k.Length == 0) return;

        float[]? readyToDecode = null;

        lock (_vadLock)
        {
            long nowTicks = DateTime.UtcNow.Ticks;
            double sumSq = 0;
            for (int i = 0; i < chunk16k.Length; i++)
            {
                float s = chunk16k[i];
                sumSq += s * s;
            }
            float rms = (float)Math.Sqrt(sumSq / chunk16k.Length);

            // 双门限迟滞：起音门限稍高防误触，续音门限更低防句尾/轻声被截断
            float startThreshold = Math.Clamp(Math.Max(BaseStartRmsThreshold, _noiseFloorRms * 2.5f), BaseStartRmsThreshold, MaxAdaptiveStartThreshold);
            float contThreshold = Math.Clamp(Math.Max(BaseContinueRmsThreshold, _noiseFloorRms * 1.6f), BaseContinueRmsThreshold, MaxAdaptiveStartThreshold * 0.75f);

            if (!_inSpeech)
            {
                if (rms >= startThreshold)
                {
                    _inSpeech = true;
                    _lastSpeechTicks = nowTicks;
                    _speechSamples = chunk16k.Length;
                    _utterance.Clear();
                    AppendPreRollLocked();
                    _utterance.AddRange(chunk16k);
                }
                else
                {
                    // 上升极慢、下降较快，避免第一句尾音/喘气拉高底噪导致第二句识别不到
                    float alpha = rms > _noiseFloorRms ? 0.02f : 0.15f;
                    _noiseFloorRms = _noiseFloorRms * (1f - alpha) + rms * alpha;
                    PushPreRollLocked(chunk16k);
                }
            }
            else
            {
                _utterance.AddRange(chunk16k);
                if (rms >= contThreshold)
                {
                    _speechSamples += chunk16k.Length;
                    _lastSpeechTicks = nowTicks;
                }

                double silentMs = (nowTicks - _lastSpeechTicks) / (double)TimeSpan.TicksPerMillisecond;
                if (silentMs >= EndSpeechSilenceMs || _utterance.Count >= MaxUtteranceSamples)
                {
                    readyToDecode = FinalizeLocked();
                }
            }
        }

        if (readyToDecode != null)
        {
            _decodeQueue.Writer.TryWrite(readyToDecode);
        }
    }

    public void FlushUtterance()
    {
        float[]? readyToDecode;
        lock (_vadLock)
        {
            readyToDecode = FinalizeLocked();
        }
        if (readyToDecode != null)
        {
            _decodeQueue.Writer.TryWrite(readyToDecode);
        }
    }

    public void ClearBuffer()
    {
        lock (_vadLock)
        {
            _utterance.Clear();
            _inSpeech = false;
            _speechSamples = 0;
            _lastSpeechTicks = 0;
            _preRollPos = 0;
            _preRollCount = 0;
        }
    }

    private float[]? FinalizeLocked()
    {
        if (!_inSpeech) return null;
        float[]? result = _speechSamples >= MinSpeechSamples ? _utterance.ToArray() : null;
        _utterance.Clear();
        _inSpeech = false;
        _speechSamples = 0;
        _lastSpeechTicks = 0;
        return result;
    }

    private void PushPreRollLocked(float[] samples)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            _preRoll[_preRollPos] = samples[i];
            _preRollPos = (_preRollPos + 1) % PreRollSamples;
            if (_preRollCount < PreRollSamples) _preRollCount++;
        }
    }

    private void AppendPreRollLocked()
    {
        if (_preRollCount == 0) return;
        int start = (_preRollPos - _preRollCount + PreRollSamples) % PreRollSamples;
        for (int i = 0; i < _preRollCount; i++)
        {
            _utterance.Add(_preRoll[(start + i) % PreRollSamples]);
        }
        _preRollPos = 0;
        _preRollCount = 0;
    }

    private static float[] ConvertTo16kFloat(byte[] buffer, int offset, int length, int sampleRate)
    {
        int sampleCount = length >> 1;
        if (sampleCount <= 0) return [];

        if (sampleRate == 48000)
        {
            // 48kHz → 16kHz 3:1 均值降采样（轻量抗混叠）
            int outCount = sampleCount / 3;
            if (outCount <= 0) return [];
            var outSamples = new float[outCount];
            for (int i = 0; i < outCount; i++)
            {
                int baseIdx = offset + i * 6;
                short s0 = (short)(buffer[baseIdx] | (buffer[baseIdx + 1] << 8));
                short s1 = (short)(buffer[baseIdx + 2] | (buffer[baseIdx + 3] << 8));
                short s2 = (short)(buffer[baseIdx + 4] | (buffer[baseIdx + 5] << 8));
                outSamples[i] = (s0 + s1 + s2) / (3f * 32768f);
            }
            return outSamples;
        }

        var result = new float[sampleCount];
        for (int i = 0; i < sampleCount; i++)
        {
            int idx = offset + (i << 1);
            short s = (short)(buffer[idx] | (buffer[idx + 1] << 8));
            result[i] = s / 32768f;
        }
        return result;
    }

    private async Task DecodeLoopAsync(CancellationToken ct)
    {
        await foreach (var samples in _decodeQueue.Reader.ReadAllAsync(ct))
        {
            OfflineRecognizer? rec;
            lock (_recognizerLock)
            {
                rec = _recognizer;
            }
            if (rec == null || samples.Length < MinSpeechSamples) continue;

            var sw = Stopwatch.StartNew();
            try
            {
                using var stream = rec.CreateStream();
                stream.AcceptWaveform(TargetSampleRate, samples);
                rec.Decode(stream);
                string raw = stream.Result?.Text ?? "";
                string clean = CleanRecognizedText(raw);
                sw.Stop();

                if (!string.IsNullOrWhiteSpace(clean))
                {
                    double audioSec = samples.Length / (double)TargetSampleRate;
                    SetStatus($"识别({sw.ElapsedMilliseconds}ms/{audioSec:F1}s)：{(clean.Length > 16 ? clean[..16] + "…" : clean)}");
                    TextRecognized?.Invoke(clean, sw.ElapsedMilliseconds);
                }
            }
            catch (Exception ex)
            {
                SetStatus($"识别出错：{ex.Message}");
            }
        }
    }

    public static string CleanRecognizedText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string stripped = SenseVoiceTagRegex().Replace(raw, "").Trim();
        if (stripped.Length == 0) return "";
        // 忽略纯标点噪声
        bool hasWordChar = false;
        foreach (char c in stripped)
        {
            if (char.IsLetterOrDigit(c))
            {
                hasWordChar = true;
                break;
            }
        }
        return hasWordChar ? stripped : "";
    }

    public void Dispose()
    {
        _decodeQueue.Writer.TryComplete();
        _cts.Cancel();
        try { _workerTask.Wait(400); } catch { }
        try { _watchdogTask.Wait(200); } catch { }
        lock (_recognizerLock)
        {
            _recognizer?.Dispose();
            _recognizer = null;
        }
        _cts.Dispose();
    }

    [GeneratedRegex(@"<\|[^|>]+\|>")]
    private static partial Regex SenseVoiceTagRegex();
}
