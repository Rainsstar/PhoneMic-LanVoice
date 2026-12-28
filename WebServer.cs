using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace LanVoiceInput;

public sealed class WebServer : IAsyncDisposable
{
    private readonly AppConfig _config;
    private readonly TextInjector _injector;
    private readonly ConcurrentDictionary<Guid, WebSocket> _clients = new();
    private WebApplication? _app;
    private readonly CancellationTokenSource _bgCts = new();
    private Task? _inputPollTask;
    private string _lastBroadcastInputText = "";
    private volatile bool _mirrorModeActive;

    private readonly object _pcClipLock = new();
    private string? _pendingPcClipId;
    private string? _pendingPcClipText;

    public event Action<int>? ClientCountChanged;
    public event Action<string>? ActivityLogged;
    public event Action<string, string>? NotificationRequested;

    public int ConnectedClients => _clients.Count;

    public WebServer(AppConfig config, TextInjector injector)
    {
        _config = config;
        _injector = injector;
    }

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Limits.MaxRequestBodySize = 30 * 1024 * 1024;
            options.Listen(IPAddress.Any, _config.Port);
        });

        var app = builder.Build();
        app.UseWebSockets(new WebSocketOptions
        {
            KeepAliveInterval = TimeSpan.FromSeconds(20)
        });

        app.MapGet("/", (HttpContext ctx) =>
        {
            var token = ctx.Request.Query["token"].ToString();
            if (!string.Equals(token, _config.Token, StringComparison.Ordinal))
            {
                return Results.Content(
                    "<html><body style='font-family:sans-serif;padding:40px;text-align:center;background:#0f172a;color:#f8fafc;'><h2>连接码无效</h2><p>请重新扫描电脑托盘里的二维码。</p></body></html>",
                    "text/html; charset=utf-8",
                    statusCode: 403);
            }
            return Results.Content(MobilePage.Html, "text/html; charset=utf-8");
        });

        app.MapGet("/download", (HttpContext ctx) =>
        {
            var token = ctx.Request.Query["token"].ToString();
            if (!string.Equals(token, _config.Token, StringComparison.Ordinal))
            {
                return Results.Content("无效连接码", "text/plain; charset=utf-8", statusCode: 403);
            }

            var release = AppUpdateManager.GetLatestRelease();
            var host = ctx.Request.Host.Value;
            var deepLink = $"lanvoice://connect?host={Uri.EscapeDataString(ctx.Request.Host.Host)}&port={_config.Port}&token={Uri.EscapeDataString(_config.Token)}";
            var apkUrl = $"/download/app-latest.apk?token={Uri.EscapeDataString(_config.Token)}";
            var webUrl = $"/?token={Uri.EscapeDataString(_config.Token)}";

            string html = release != null
                ? $$"""
                  <!DOCTYPE html>
                  <html lang="zh-CN">
                  <head>
                    <meta charset="UTF-8" />
                    <meta name="viewport" content="width=device-width, initial-scale=1.0" />
                    <title>下载手机端 App</title>
                    <style>
                      body { margin:0; font-family:-apple-system,sans-serif; background:#0f172a; color:#f8fafc; display:flex; align-items:center; justify-content:center; min-height:100vh; padding:20px; box-sizing:border-box; }
                      .card { width:100%; max-width:420px; background:#1e293b; border:1px solid #334155; border-radius:18px; padding:24px; text-align:center; }
                      h2 { margin:0 0 8px; font-size:20px; }
                      .meta { color:#94a3b8; font-size:13px; margin-bottom:18px; }
                      .log { text-align:left; background:#0f172a; border:1px solid #334155; border-radius:12px; padding:12px; font-size:13px; color:#cbd5e1; margin-bottom:18px; white-space:pre-wrap; }
                      .btn { display:block; width:100%; padding:13px; border-radius:12px; text-decoration:none; font-weight:600; font-size:15px; margin-bottom:10px; box-sizing:border-box; }
                      .btn-primary { background:#3b82f6; color:#fff; }
                      .btn-green { background:#10b981; color:#fff; }
                      .btn-ghost { background:transparent; border:1px solid #475569; color:#cbd5e1; }
                    </style>
                  </head>
                  <body>
                    <div class="card">
                      <h2>🎙️ 局域网语音联动 Android 版</h2>
                      <div class="meta">版本 v{{release.VersionName}} (Build {{release.VersionCode}}) · {{release.SizeBytes / 1024.0:F0}} KB</div>
                      <div class="log">{{WebUtility.HtmlEncode(release.Changelog)}}</div>
                      <a class="btn btn-primary" href="{{apkUrl}}">下载并安装 Android APK</a>
                      <a class="btn btn-green" href="{{deepLink}}">已安装？一键绑定当前电脑</a>
                      <a class="btn btn-ghost" href="{{webUrl}}">直接使用网页版</a>
                    </div>
                  </body>
                  </html>
                  """
                : $$"""
                  <!DOCTYPE html>
                  <html lang="zh-CN">
                  <head>
                    <meta charset="UTF-8" />
                    <meta name="viewport" content="width=device-width, initial-scale=1.0" />
                    <title>下载手机端 App</title>
                    <style>
                      body { margin:0; font-family:-apple-system,sans-serif; background:#0f172a; color:#f8fafc; display:flex; align-items:center; justify-content:center; min-height:100vh; padding:20px; box-sizing:border-box; }
                      .card { width:100%; max-width:420px; background:#1e293b; border:1px solid #334155; border-radius:18px; padding:24px; text-align:center; }
                      p { color:#94a3b8; font-size:14px; line-height:1.6; }
                      .btn { display:block; width:100%; padding:13px; border-radius:12px; text-decoration:none; font-weight:600; font-size:15px; background:#3b82f6; color:#fff; box-sizing:border-box; }
                    </style>
                  </head>
                  <body>
                    <div class="card">
                      <h2>尚未生成 APK 安装包</h2>
                      <p>请先在电脑端双击 <code>打包手机APK并发布更新.bat</code> 生成安装包，然后刷新本页即可下载。</p>
                      <a class="btn" href="{{webUrl}}">先使用网页版</a>
                    </div>
                  </body>
                  </html>
                  """;

            return Results.Content(html, "text/html; charset=utf-8");
        });

        app.MapGet("/api/version", (HttpContext ctx) =>
        {
            var token = ctx.Request.Query["token"].ToString();
            if (!string.Equals(token, _config.Token, StringComparison.Ordinal))
                return Results.Unauthorized();

            var release = AppUpdateManager.GetLatestRelease();
            if (release == null)
            {
                return Results.Json(new { available = false });
            }

            return Results.Json(new
            {
                available = true,
                versionCode = release.VersionCode,
                versionName = release.VersionName,
                changelog = release.Changelog,
                sizeBytes = release.SizeBytes,
                sha256 = release.Sha256,
                downloadUrl = $"/download/app-latest.apk?token={Uri.EscapeDataString(_config.Token)}"
            });
        });

        app.MapGet("/download/app-latest.apk", (HttpContext ctx) =>
        {
            var token = ctx.Request.Query["token"].ToString();
            if (!string.Equals(token, _config.Token, StringComparison.Ordinal))
                return Results.Unauthorized();

            var release = AppUpdateManager.GetLatestRelease();
            if (release == null || !File.Exists(release.ApkPath))
                return Results.NotFound("APK not built yet.");

            ActivityLogged?.Invoke($"手机正在下载安装包 v{release.VersionName}");
            return Results.File(
                release.ApkPath,
                contentType: "application/vnd.android.package-archive",
                fileDownloadName: $"LanVoiceInput-v{release.VersionName}.apk");
        });

        app.MapPost("/api/sync/image", async (HttpContext ctx) =>
        {
            var token = ctx.Request.Query["token"].ToString();
            if (!string.Equals(token, _config.Token, StringComparison.Ordinal))
                return Results.Unauthorized();

            using var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms, ctx.RequestAborted);
            var bytes = ms.ToArray();
            if (bytes.Length == 0 || bytes.Length > 25 * 1024 * 1024)
                return Results.BadRequest(new { ok = false, error = "Invalid image size" });

            var savedPath = await _injector.SetClipboardImageFromPhoneAsync(bytes);
            ActivityLogged?.Invoke($"收到手机截图 ({bytes.Length / 1024} KB)，已写入剪贴板");
            NotificationRequested?.Invoke("已收到手机截图", "已写入电脑剪贴板，可直接 Ctrl+V 粘贴");
            return Results.Json(new { ok = true, savedPath });
        });

        app.MapPost("/api/sync/clipboard", async (HttpContext ctx) =>
        {
            var token = ctx.Request.Query["token"].ToString();
            if (!string.Equals(token, _config.Token, StringComparison.Ordinal))
                return Results.Unauthorized();

            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
            var text = doc.RootElement.TryGetProperty("text", out var tp) ? tp.GetString() ?? "" : "";
            if (string.IsNullOrEmpty(text))
                return Results.BadRequest(new { ok = false });

            await _injector.SetClipboardTextFromPhoneAsync(text);
            var preview = text.Length > 36 ? text[..36] + "…" : text;
            ActivityLogged?.Invoke($"手机临时剪贴板(用完即删): {preview.Replace("\n", " ")}");
            NotificationRequested?.Invoke("收到手机临时剪贴板（Ctrl+V 粘贴一次即自动清除）", preview.Replace("\n", " "));
            return Results.Text("{\"ok\":true}", "application/json");
        });

        app.MapPost("/api/sync/text", async (HttpContext ctx) =>
        {
            var token = ctx.Request.Query["token"].ToString();
            if (!string.Equals(token, _config.Token, StringComparison.Ordinal))
                return Results.Unauthorized();

            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
            var text = doc.RootElement.TryGetProperty("text", out var tp) ? tp.GetString() ?? "" : "";
            bool? autoEnter = null;
            if (doc.RootElement.TryGetProperty("autoEnter", out var aeProp) &&
                (aeProp.ValueKind == JsonValueKind.True || aeProp.ValueKind == JsonValueKind.False))
            {
                autoEnter = aeProp.GetBoolean();
            }
            if (string.IsNullOrEmpty(text))
                return Results.BadRequest(new { ok = false });

            _injector.EnqueueText(text, autoEnter);
            var preview = text.Length > 36 ? text[..36] + "…" : text;
            ActivityLogged?.Invoke($"悬浮窗上屏: {preview.Replace("\n", " ")}");
            return Results.Text("{\"ok\":true}", "application/json");
        });

        app.Map("/ws", async (HttpContext ctx) =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest)
            {
                ctx.Response.StatusCode = 400;
                return;
            }

            var token = ctx.Request.Query["token"].ToString();
            using var socket = await ctx.WebSockets.AcceptWebSocketAsync();

            if (!string.Equals(token, _config.Token, StringComparison.Ordinal))
            {
                await socket.CloseAsync((WebSocketCloseStatus)4001, "Invalid token", CancellationToken.None);
                return;
            }

            var id = Guid.NewGuid();
            _clients[id] = socket;
            ClientCountChanged?.Invoke(_clients.Count);
            ActivityLogged?.Invoke($"手机已连接 ({ctx.Connection.RemoteIpAddress})");

            try
            {
                await ReceiveLoopAsync(socket, ctx.RequestAborted);
            }
            catch
            {
                // Client disconnected abruptly
            }
            finally
            {
                _clients.TryRemove(id, out _);
                if (_clients.IsEmpty) _mirrorModeActive = false;
                ClientCountChanged?.Invoke(_clients.Count);
                ActivityLogged?.Invoke("手机已断开");
            }
        });

        _app = app;
        await app.StartAsync();
        _inputPollTask = Task.Run(() => PollFocusedInputLoopAsync(_bgCts.Token));
    }

    private async Task PollFocusedInputLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_mirrorModeActive ? 650 : 2000, ct);
                if (_clients.IsEmpty || !_mirrorModeActive || _injector.IsSuppressingInputReader) continue;

                var res = PcInputReader.TryReadFocusedInputViaUia();
                if (!res.Supported) continue;
                if (string.Equals(res.Text, _lastBroadcastInputText, StringComparison.Ordinal)) continue;

                _lastBroadcastInputText = res.Text;
                var payload = JsonSerializer.Serialize(new
                {
                    type = "pc_input_state",
                    text = res.Text,
                    appName = res.AppName,
                    source = "auto"
                });
                var bytes = Encoding.UTF8.GetBytes(payload);
                foreach (var kv in _clients)
                {
                    try
                    {
                        if (kv.Value.State == WebSocketState.Open)
                            await kv.Value.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
                    }
                    catch { }
                }
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    public async Task<int> BroadcastUpdateAsync(AppReleaseInfo release)
    {
        var payload = JsonSerializer.Serialize(new
        {
            type = "update_available",
            versionCode = release.VersionCode,
            versionName = release.VersionName,
            changelog = release.Changelog,
            sizeBytes = release.SizeBytes,
            sha256 = release.Sha256,
            downloadUrl = $"/download/app-latest.apk?token={Uri.EscapeDataString(_config.Token)}"
        });

        var bytes = Encoding.UTF8.GetBytes(payload);
        int sent = 0;

        foreach (var kv in _clients)
        {
            try
            {
                if (kv.Value.State == WebSocketState.Open)
                {
                    await kv.Value.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
                    sent++;
                }
            }
            catch { }
        }

        ActivityLogged?.Invoke($"已向 {sent} 台手机推送新版 v{release.VersionName}");
        return sent;
    }

    public async Task BroadcastPcClipboardTextAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var id = Guid.NewGuid().ToString("N")[..10];
        lock (_pcClipLock)
        {
            _pendingPcClipId = id;
            _pendingPcClipText = text;
        }

        if (_clients.IsEmpty) return;

        var payload = JsonSerializer.Serialize(new
        {
            type = "pc_clipboard",
            id,
            text
        });
        var bytes = Encoding.UTF8.GetBytes(payload);
        foreach (var kv in _clients)
        {
            try
            {
                if (kv.Value.State == WebSocketState.Open)
                {
                    await kv.Value.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
                }
            }
            catch { }
        }

        var preview = text.Length > 30 ? text[..30] + "…" : text;
        ActivityLogged?.Invoke($"电脑剪贴板已推送到手机（一次性）: {preview.Replace("\n", " ")}");
    }

    public async Task DisconnectAllClientsAsync()
    {
        foreach (var kv in _clients)
        {
            try
            {
                if (kv.Value.State == WebSocketState.Open)
                {
                    await kv.Value.CloseAsync((WebSocketCloseStatus)4001, "Token reset", CancellationToken.None);
                }
            }
            catch { }
        }
        _clients.Clear();
        _mirrorModeActive = false;
        ClientCountChanged?.Invoke(0);
    }

    private async Task ReceiveLoopAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[8192];
        var ms = new MemoryStream();

        while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            ms.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closed", CancellationToken.None);
                    return;
                }
                ms.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            if (result.MessageType != WebSocketMessageType.Text) continue;

            var json = Encoding.UTF8.GetString(ms.ToArray());
            await HandleMessageAsync(socket, json, ct);
        }
    }

    private async Task HandleMessageAsync(WebSocket socket, string json, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp)) return;

            var type = typeProp.GetString();
            switch (type)
            {
                case "ping":
                    var pong = Encoding.UTF8.GetBytes("{\"type\":\"pong\"}");
                    await socket.SendAsync(pong, WebSocketMessageType.Text, true, ct);
                    break;

                case "hello":
                    if (root.TryGetProperty("appVersionCode", out var vcProp) && vcProp.TryGetInt32(out int clientVc))
                    {
                        var latest = AppUpdateManager.GetLatestRelease();
                        if (latest != null && latest.VersionCode > clientVc)
                        {
                            var updateJson = JsonSerializer.Serialize(new
                            {
                                type = "update_available",
                                versionCode = latest.VersionCode,
                                versionName = latest.VersionName,
                                changelog = latest.Changelog,
                                sizeBytes = latest.SizeBytes,
                                sha256 = latest.Sha256,
                                downloadUrl = $"/download/app-latest.apk?token={Uri.EscapeDataString(_config.Token)}"
                            });
                            await socket.SendAsync(Encoding.UTF8.GetBytes(updateJson), WebSocketMessageType.Text, true, ct);
                        }
                    }
                    string? pendingId;
                    string? pendingText;
                    lock (_pcClipLock)
                    {
                        pendingId = _pendingPcClipId;
                        pendingText = _pendingPcClipText;
                    }
                    // 若手机打开 App 时电脑剪贴板已有最新一条文本，自动读取并作为唯一临时项推送
                    if (string.IsNullOrEmpty(pendingText))
                    {
                        var livePcClip = await _injector.TryReadCurrentClipboardTextAsync();
                        if (!string.IsNullOrWhiteSpace(livePcClip))
                        {
                            var newId = Guid.NewGuid().ToString("N")[..10];
                            lock (_pcClipLock)
                            {
                                _pendingPcClipId = newId;
                                _pendingPcClipText = livePcClip;
                                pendingId = newId;
                                pendingText = livePcClip;
                            }
                        }
                    }
                    if (!string.IsNullOrEmpty(pendingText) && !string.IsNullOrEmpty(pendingId))
                    {
                        var clipPayload = JsonSerializer.Serialize(new
                        {
                            type = "pc_clipboard",
                            id = pendingId,
                            text = pendingText
                        });
                        await socket.SendAsync(Encoding.UTF8.GetBytes(clipPayload), WebSocketMessageType.Text, true, ct);
                    }
                    break;

                case "text":
                    var text = root.TryGetProperty("text", out var tProp) ? tProp.GetString() ?? "" : "";
                    bool? autoEnter = null;
                    if (root.TryGetProperty("autoEnter", out var aeProp) &&
                        (aeProp.ValueKind == JsonValueKind.True || aeProp.ValueKind == JsonValueKind.False))
                    {
                        autoEnter = aeProp.GetBoolean();
                    }
                    if (!string.IsNullOrEmpty(text))
                    {
                        _injector.EnqueueText(text, autoEnter);
                        var preview = text.Length > 36 ? text[..36] + "…" : text;
                        ActivityLogged?.Invoke($"上屏: {preview.Replace("\n", " ")}");
                    }
                    break;

                case "diff":
                    int backspaces = root.TryGetProperty("backspaces", out var bProp) ? bProp.GetInt32() : 0;
                    string appendText = root.TryGetProperty("text", out var dProp) ? dProp.GetString() ?? "" : "";
                    _injector.EnqueueDiff(backspaces, appendText);
                    if (!string.IsNullOrEmpty(appendText))
                    {
                        var preview = appendText.Length > 30 ? appendText[..30] + "…" : appendText;
                        ActivityLogged?.Invoke($"实时同步: {preview.Replace("\n", " ")}");
                    }
                    break;

                case "key":
                    var action = root.TryGetProperty("action", out var aProp) ? aProp.GetString() ?? "" : "";
                    int count = root.TryGetProperty("count", out var cProp) ? cProp.GetInt32() : 1;
                    if (!string.IsNullOrEmpty(action))
                    {
                        _injector.EnqueueKeyAction(action, count);
                        ActivityLogged?.Invoke($"快捷键: {action}");
                    }
                    break;

                case "clipboard":
                    var clipText = root.TryGetProperty("text", out var clProp) ? clProp.GetString() ?? "" : "";
                    if (!string.IsNullOrEmpty(clipText))
                    {
                        await _injector.SetClipboardTextFromPhoneAsync(clipText);
                        var preview = clipText.Length > 36 ? clipText[..36] + "…" : clipText;
                        ActivityLogged?.Invoke($"手机临时剪贴板(用完即删): {preview.Replace("\n", " ")}");
                        NotificationRequested?.Invoke("收到手机临时剪贴板（Ctrl+V 粘贴一次即自动清除）", preview.Replace("\n", " "));
                    }
                    break;

                case "consume_pc_clipboard":
                    var consumedId = root.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
                    lock (_pcClipLock)
                    {
                        if (consumedId == null || string.Equals(_pendingPcClipId, consumedId, StringComparison.Ordinal))
                        {
                            _pendingPcClipId = null;
                            _pendingPcClipText = null;
                        }
                    }
                    break;

                case "pull_pc_input":
                    var uia = PcInputReader.TryReadFocusedInputViaUia();
                    string pulledText;
                    string pulledApp;
                    if (uia.Supported)
                    {
                        pulledText = uia.Text;
                        pulledApp = string.IsNullOrEmpty(uia.AppName) ? "电脑输入框" : uia.AppName;
                    }
                    else
                    {
                        pulledText = await _injector.PullFocusedInputTextViaClipboardAsync();
                        pulledApp = string.IsNullOrEmpty(uia.AppName) ? "当前窗口" : uia.AppName;
                    }
                    _lastBroadcastInputText = pulledText;
                    var pullPayload = JsonSerializer.Serialize(new
                    {
                        type = "pc_input_state",
                        text = pulledText,
                        appName = pulledApp,
                        source = "pull"
                    });
                    await socket.SendAsync(Encoding.UTF8.GetBytes(pullPayload), WebSocketMessageType.Text, true, ct);
                    ActivityLogged?.Invoke($"已读取电脑输入框 ({pulledApp}, {pulledText.Length} 字)");
                    break;

                case "set_mode":
                    var modeVal = root.TryGetProperty("mode", out var modeProp) ? modeProp.GetString() ?? "" : "";
                    _mirrorModeActive = string.Equals(modeVal, "mirror", StringComparison.OrdinalIgnoreCase);
                    break;

                case "replace_text":
                    var fullText = root.TryGetProperty("text", out var rtProp) ? rtProp.GetString() ?? "" : "";
                    bool? repEnter = null;
                    if (root.TryGetProperty("autoEnter", out var raeProp) &&
                        (raeProp.ValueKind == JsonValueKind.True || raeProp.ValueKind == JsonValueKind.False))
                    {
                        repEnter = raeProp.GetBoolean();
                    }
                    _lastBroadcastInputText = fullText;
                    _injector.EnqueueReplaceText(fullText, repEnter);
                    var repPreview = fullText.Length > 30 ? fullText[..30] + "…" : fullText;
                    ActivityLogged?.Invoke($"镜像同步: {repPreview.Replace("\n", " ")}");
                    break;
            }
        }
        catch
        {
            // Ignore malformed JSON payloads
        }
    }

    public async ValueTask DisposeAsync()
    {
        _bgCts.Cancel();
        if (_inputPollTask != null) { try { await _inputPollTask; } catch { } }
        _bgCts.Dispose();
        if (_app != null)
        {
            try
            {
                await _app.StopAsync();
                await _app.DisposeAsync();
            }
            catch { }
        }
    }
}
