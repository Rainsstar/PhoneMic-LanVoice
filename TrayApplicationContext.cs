using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace LanVoiceInput;

public sealed class TrayApplicationContext : ApplicationContext
{
    private readonly AppConfig _config;
    private readonly QrWindow _qrWindow;
    private readonly TextInjector _injector;
    private readonly WebServer _server;
    private readonly UdpMicReceiver _micReceiver;
    private readonly LocalAsrService _localAsr;
    private readonly ClipboardWatcher _clipboardWatcher;
    private readonly NotifyIcon _trayIcon;
    private readonly System.Windows.Forms.Timer _micStatusTimer;
    private readonly CancellationTokenSource _focusWatchCts = new();
    private Task? _focusWatchTask;
    private volatile bool _isEditableInputFocused;
    private string _focusedAppName = "";

    private readonly ToolStripMenuItem _statusMenuItem;
    private readonly ToolStripMenuItem _micOutputMenu;
    private readonly ToolStripMenuItem _localAsrMenuItem;
    private readonly ToolStripMenuItem _requireFocusMenuItem;
    private readonly ToolStripMenuItem _modeClipboardItem;
    private readonly ToolStripMenuItem _modeSendInputItem;
    private readonly ToolStripMenuItem _autoEnterItem;
    private readonly ToolStripMenuItem _autoStartItem;

    private Icon _idleIcon;
    private Icon _connectedIcon;

    public TrayApplicationContext()
    {
        _config = AppConfig.Load();

        _qrWindow = new QrWindow(
            _config,
            ResetTokenAsync,
            PushUpdateAsync,
            RefreshMenuChecks,
            OnLocalAsrToggled,
            DownloadAsrModelAsync,
            OnRequireFocusToggled);
        _ = _qrWindow.Handle;

        _injector = new TextInjector(_qrWindow, () => _config);
        _server = new WebServer(_config, _injector);
        _micReceiver = new UdpMicReceiver(_config);
        _localAsr = new LocalAsrService(_config);
        _clipboardWatcher = new ClipboardWatcher(() => _injector.IsSuppressingClipboardMonitor);

        _idleIcon = CreateTrayIcon(connected: false);
        _connectedIcon = CreateTrayIcon(connected: true);

        _statusMenuItem = new ToolStripMenuItem("状态：等待手机扫码") { Enabled = false };
        _micOutputMenu = new ToolStripMenuItem("无线麦克风输出设备");
        _micOutputMenu.DropDownOpening += (_, _) => PopulateMicOutputDevicesMenu();
        _localAsrMenuItem = new ToolStripMenuItem("本地离线识别上屏 (SenseVoice)", null, (_, _) => ToggleLocalAsrFromMenu());
        _requireFocusMenuItem = new ToolStripMenuItem("仅焦点在输入框时识别", null, (_, _) => ToggleRequireFocusFromMenu());
        _modeClipboardItem = new ToolStripMenuItem("无痕剪贴板粘贴（推荐）", null, (_, _) => SetMode(InjectionMode.ClipboardRestore));
        _modeSendInputItem = new ToolStripMenuItem("SendInput Unicode 直输", null, (_, _) => SetMode(InjectionMode.SendInputUnicode));
        _autoEnterItem = new ToolStripMenuItem("上屏后自动回车", null, (_, _) => ToggleAutoEnter());
        _autoStartItem = new ToolStripMenuItem("开机自启动", null, (_, _) => ToggleAutoStart());

        var modeMenu = new ToolStripMenuItem("上屏模式");
        modeMenu.DropDownItems.Add(_modeClipboardItem);
        modeMenu.DropDownItems.Add(_modeSendInputItem);

        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusMenuItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("显示二维码 / 状态", null, (_, _) => ShowQrWindow());
        menu.Items.Add("打开手机截图目录", null, (_, _) => OpenScreenshotsFolder());
        menu.Items.Add("推送手机端 APK 更新", null, async (_, _) => await PushUpdateAsync());
        menu.Items.Add("复制手机端链接", null, (_, _) => CopyLink());
        menu.Items.Add("重置连接码", null, async (_, _) => await ResetTokenAsync());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_micOutputMenu);
        menu.Items.Add(_localAsrMenuItem);
        menu.Items.Add(_requireFocusMenuItem);
        menu.Items.Add(modeMenu);
        menu.Items.Add(_autoEnterItem);
        menu.Items.Add(_autoStartItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, async (_, _) => await ExitAppAsync());

        _trayIcon = new NotifyIcon
        {
            Icon = _idleIcon,
            Text = "局域网语音输入联动（等待连接）",
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                ShowQrWindow();
        };

        _server.ClientCountChanged += OnClientCountChanged;
        _server.ActivityLogged += msg => _qrWindow.SetActivity(msg);
        _server.NotificationRequested += OnNotificationRequested;
        _micReceiver.ActivityLogged += msg => _qrWindow.SetActivity(msg);
        _micReceiver.StreamingStateChanged += OnMicStreamingChanged;
        _micReceiver.AudioFrameReceived += (buf, offset, len, sr) =>
        {
            if (!_config.LocalAsrEnabled) return;
            if (_config.LocalAsrRequireInputFocus && !_isEditableInputFocused) return;
            _localAsr.FeedPcm16(buf, offset, len, sr);
        };
        _micReceiver.StreamEnded += () => _localAsr.FlushUtterance();
        _localAsr.StatusChanged += status =>
            _qrWindow.UpdateAsrStatus(status, LocalAsrService.IsModelReady(), _localAsr.IsDownloading);
        _localAsr.TextRecognized += (text, ms) =>
        {
            if (_config.LocalAsrRequireInputFocus && !_isEditableInputFocused)
            {
                _qrWindow.SetActivity($"已丢弃（焦点已离开输入框）：{text}");
                return;
            }
            _injector.EnqueueText(text, _config.AutoEnter ? true : null);
            _qrWindow.SetActivity($"本地识别({ms}ms) → {text}");
        };
        if (_config.LocalAsrEnabled && LocalAsrService.IsModelReady())
        {
            _ = _localAsr.EnsureLoadedAsync();
        }
        _focusWatchTask = Task.Run(() => FocusWatchLoopAsync(_focusWatchCts.Token));
        _clipboardWatcher.PcClipboardTextCopied += text =>
        {
            _injector.CancelEphemeralPhoneClipboard();
            _ = _server.BroadcastPcClipboardTextAsync(text);
        };

        RefreshMenuChecks();

        _micStatusTimer = new System.Windows.Forms.Timer { Interval = 450 };
        _micStatusTimer.Tick += (_, _) =>
        {
            if (_qrWindow.Visible)
            {
                _qrWindow.UpdateMicStatus(_micReceiver.GetStatusSnapshot(), _micReceiver.UdpPort);
            }
        };
        _micStatusTimer.Start();

        _ = StartServerAsync();
    }

    private async Task StartServerAsync()
    {
        try
        {
            await _server.StartAsync();
            try
            {
                _micReceiver.Start();
                _qrWindow.UpdateMicStatus(_micReceiver.GetStatusSnapshot(), _micReceiver.UdpPort);
                var autoPath = AppConfig.GetAutoStartPath();
                var curPath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(autoPath)
                    && !string.IsNullOrWhiteSpace(curPath)
                    && !string.Equals(autoPath, curPath, StringComparison.OrdinalIgnoreCase))
                {
                    _qrWindow.SetActivity($"服务已启动（UDP {_micReceiver.UdpPort}）。提示：开机自启仍指向旧路径 {autoPath}");
                }
                else
                {
                    _qrWindow.SetActivity($"服务已启动，TCP {_config.Port} / 无线麦 UDP {_micReceiver.UdpPort}");
                }
            }
            catch (Exception micEx)
            {
                _qrWindow.SetActivity($"服务已启动（端口 {_config.Port}），无线麦 UDP 启动失败：{micEx.Message}");
            }
            ShowQrWindow();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"启动局域网服务失败（端口 {_config.Port} 可能被占用）：\n{ex.Message}",
                "局域网语音输入联动",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            await ExitAppAsync();
        }
    }

    private async Task PushUpdateAsync()
    {
        var release = AppUpdateManager.GetLatestRelease();
        _qrWindow.RefreshApkStatus();

        if (release == null)
        {
            MessageBox.Show(
                "未检测到手机端 APK 安装包。\n\n请先运行 打包手机APK并发布更新.bat 生成安装包后再推送，或从 GitHub Releases 下载 APK 放入 releases\\LanVoiceInput-latest.apk。",
                "推送手机端更新",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        int count = await _server.BroadcastUpdateAsync(release);
        if (count > 0)
        {
            _trayIcon.ShowBalloonTip(
                2000,
                "已推送新版更新",
                $"已向 {count} 台已连接手机推送 v{release.VersionName}，请在手机上确认安装。",
                ToolTipIcon.Info);
        }
        else
        {
            _trayIcon.ShowBalloonTip(
                2000,
                "新版 APK 已就绪",
                $"v{release.VersionName} 已托管，当前无在线手机；手机连接后会自动提示更新，或切到“下载/绑定 App”扫码下载。",
                ToolTipIcon.Info);
        }
    }

    private void OnClientCountChanged(int count)
    {
        if (_qrWindow.InvokeRequired)
        {
            _qrWindow.BeginInvoke(() => OnClientCountChanged(count));
            return;
        }

        _qrWindow.UpdateClientCount(count);
        _trayIcon.Icon = count > 0 ? _connectedIcon : _idleIcon;
        _trayIcon.Text = count > 0
            ? $"局域网语音输入联动（已连接 {count} 台）"
            : "局域网语音输入联动（等待连接）";
        _statusMenuItem.Text = count > 0 ? $"状态：已连接 {count} 台手机" : "状态：等待手机扫码";
    }

    private void ShowQrWindow()
    {
        _qrWindow.RefreshApkStatus();
        if (!_qrWindow.Visible)
        {
            _qrWindow.Show();
        }
        if (_qrWindow.WindowState == FormWindowState.Minimized)
        {
            _qrWindow.WindowState = FormWindowState.Normal;
        }
        _qrWindow.Activate();
    }

    private void OnNotificationRequested(string title, string body)
    {
        if (_qrWindow.InvokeRequired)
        {
            _qrWindow.BeginInvoke(() => OnNotificationRequested(title, body));
            return;
        }
        _trayIcon.ShowBalloonTip(1800, title, body, ToolTipIcon.Info);
    }

    private static void OpenScreenshotsFolder()
    {
        Directory.CreateDirectory(TextInjector.ScreenshotsDirectory);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = TextInjector.ScreenshotsDirectory,
            UseShellExecute = true
        });
    }

    private void CopyLink()
    {
        if (!string.IsNullOrEmpty(_qrWindow.CurrentUrl))
        {
            Clipboard.SetText(_qrWindow.CurrentUrl);
            _trayIcon.ShowBalloonTip(1500, "已复制链接", "可直接发送到手机浏览器打开", ToolTipIcon.Info);
        }
    }

    private async Task ResetTokenAsync()
    {
        _config.Token = AppConfig.GenerateToken();
        _config.Save();
        await _server.DisconnectAllClientsAsync();
        _qrWindow.SyncControlsFromConfig();
    }

    private void SetMode(InjectionMode mode)
    {
        _config.Mode = mode;
        _config.Save();
        RefreshMenuChecks();
        _qrWindow.SyncControlsFromConfig();
    }

    private void ToggleAutoEnter()
    {
        _config.AutoEnter = !_config.AutoEnter;
        _config.Save();
        RefreshMenuChecks();
        _qrWindow.SyncControlsFromConfig();
    }

    private void ToggleAutoStart()
    {
        bool next = !AppConfig.IsAutoStartEnabled();
        AppConfig.SetAutoStart(next);
        RefreshMenuChecks();
    }

    private async Task FocusWatchLoopAsync(CancellationToken ct)
    {
        bool prevFocused = false;
        bool phoneSlept = false;
        long unfocusedSinceTicks = 0;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_config.LocalAsrEnabled && _config.LocalAsrRequireInputFocus)
                {
                    var st = PcInputReader.CheckEditableFocus();
                    _isEditableInputFocused = st.IsEditableInput;
                    _focusedAppName = st.AppName;

                    if (st.IsEditableInput)
                    {
                        unfocusedSinceTicks = 0;
                        bool wasSlept = phoneSlept;
                        phoneSlept = false;
                        // 若未真正休眠，_hostFocusActive 已为 true，零多余 UDP 发包、0ms 瞬开
                        _micReceiver.SetHostFocusActive(true);

                        if (!prevFocused && _localAsr.IsReady)
                        {
                            string tag = string.IsNullOrEmpty(st.AppName) ? "" : $" [{st.AppName}]";
                            string msg = wasSlept
                                ? $"输入框就绪{tag}（已唤醒手机监听）"
                                : $"输入框就绪{tag}（手机热待命，零延迟）";
                            _qrWindow.UpdateAsrStatus(msg, LocalAsrService.IsModelReady(), _localAsr.IsDownloading);
                        }
                    }
                    else
                    {
                        long nowTicks = DateTime.UtcNow.Ticks;
                        if (prevFocused || unfocusedSinceTicks == 0)
                        {
                            // 焦点刚离开输入框：立刻清电脑缓冲停止上屏（0ms 防误输），但暂不休眠手机
                            unfocusedSinceTicks = nowTicks;
                            _localAsr.ClearBuffer();
                            int grace = Math.Clamp(_config.PhoneSleepGraceSeconds, 0, 300);
                            if (grace > 0 && !phoneSlept)
                            {
                                _qrWindow.UpdateAsrStatus($"焦点已离开（暂停识别，{grace}s 后休眠手机）", LocalAsrService.IsModelReady(), _localAsr.IsDownloading);
                            }
                        }

                        int graceSec = Math.Clamp(_config.PhoneSleepGraceSeconds, 0, 300);
                        double awaySec = (nowTicks - unfocusedSinceTicks) / (double)TimeSpan.TicksPerSecond;
                        if (!phoneSlept && awaySec >= graceSec)
                        {
                            // 离开输入框满宽限期（默认 15s）后才通知手机停录进入真硬件休眠
                            phoneSlept = true;
                            _micReceiver.SetHostFocusActive(false);
                            _qrWindow.UpdateAsrStatus("焦点不在输入框（手机已自动休眠）", LocalAsrService.IsModelReady(), _localAsr.IsDownloading);
                        }
                    }
                    prevFocused = st.IsEditableInput;
                }
                else
                {
                    _isEditableInputFocused = true;
                    unfocusedSinceTicks = 0;
                    phoneSlept = false;
                    _micReceiver.SetHostFocusActive(true);
                    prevFocused = true;
                }
                await Task.Delay(250, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                try { await Task.Delay(500, ct); } catch { break; }
            }
        }
    }

    private void ToggleRequireFocusFromMenu()
    {
        bool next = !_config.LocalAsrRequireInputFocus;
        _config.LocalAsrRequireInputFocus = next;
        _config.Save();
        OnRequireFocusToggled(next);
        RefreshMenuChecks();
        _qrWindow.SyncControlsFromConfig();
    }

    private void OnRequireFocusToggled(bool requireFocus)
    {
        if (!requireFocus)
        {
            _isEditableInputFocused = true;
            _micReceiver.SetHostFocusActive(true);
            _qrWindow.UpdateAsrStatus(_localAsr.IsReady ? "全局识别已开启（不限焦点）" : _localAsr.StatusText, LocalAsrService.IsModelReady(), _localAsr.IsDownloading);
        }
        else
        {
            _qrWindow.UpdateAsrStatus("已开启：仅焦点在输入框时唤醒手机监听", LocalAsrService.IsModelReady(), _localAsr.IsDownloading);
        }
    }

    private void ToggleLocalAsrFromMenu()
    {
        bool next = !_config.LocalAsrEnabled;
        _config.LocalAsrEnabled = next;
        _config.Save();
        OnLocalAsrToggled(next);
        RefreshMenuChecks();
        _qrWindow.SyncControlsFromConfig();
    }

    private void OnLocalAsrToggled(bool enabled)
    {
        if (!enabled)
        {
            _localAsr.ClearBuffer();
            _qrWindow.UpdateAsrStatus("已关闭", LocalAsrService.IsModelReady(), _localAsr.IsDownloading);
            return;
        }
        if (LocalAsrService.IsModelReady())
        {
            _ = _localAsr.EnsureLoadedAsync();
        }
        else
        {
            _ = DownloadAsrModelAsync();
        }
    }

    private async Task DownloadAsrModelAsync()
    {
        bool ok = await _localAsr.DownloadModelAsync();
        if (ok && _config.LocalAsrEnabled)
        {
            await _localAsr.EnsureLoadedAsync();
        }
    }

    private void RefreshMenuChecks()
    {
        _modeClipboardItem.Checked = _config.Mode == InjectionMode.ClipboardRestore;
        _modeSendInputItem.Checked = _config.Mode == InjectionMode.SendInputUnicode;
        _localAsrMenuItem.Checked = _config.LocalAsrEnabled;
        _requireFocusMenuItem.Checked = _config.LocalAsrRequireInputFocus;
        _autoEnterItem.Checked = _config.AutoEnter;
        _autoStartItem.Checked = AppConfig.IsAutoStartEnabled();
    }

    private void PopulateMicOutputDevicesMenu()
    {
        _micOutputMenu.DropDownItems.Clear();

        var muteItem = new ToolStripMenuItem("静音无线麦克风", null, (_, _) =>
        {
            _micReceiver.IsMuted = !_micReceiver.IsMuted;
            _qrWindow.UpdateMicStatus(_micReceiver.GetStatusSnapshot(), _micReceiver.UdpPort);
        })
        {
            Checked = _micReceiver.IsMuted
        };
        _micOutputMenu.DropDownItems.Add(muteItem);

        var gainMenu = new ToolStripMenuItem($"麦克风增益（当前 {(int)MathF.Round(_config.MicGain * 100)}%）");
        foreach (float g in new[] { 1.0f, 1.5f, 2.0f, 2.5f })
        {
            float captured = g;
            var gItem = new ToolStripMenuItem($"{(int)MathF.Round(g * 100)}%", null, (_, _) =>
            {
                _config.MicGain = captured;
                _config.Save();
                _qrWindow.SetActivity($"无线麦增益已设为 {(int)MathF.Round(captured * 100)}%");
            })
            {
                Checked = Math.Abs(_config.MicGain - g) < 0.05f
            };
            gainMenu.DropDownItems.Add(gItem);
        }
        _micOutputMenu.DropDownItems.Add(gainMenu);
        _micOutputMenu.DropDownItems.Add(new ToolStripSeparator());

        bool isAuto = string.IsNullOrWhiteSpace(_config.MicOutputDeviceName);
        var autoItem = new ToolStripMenuItem("自动选择虚拟声卡（推荐）", null, (_, _) =>
        {
            _config.MicOutputDeviceName = null;
            _config.Save();
            _micReceiver.ReloadOutputDevice();
        })
        {
            Checked = isAuto
        };
        _micOutputMenu.DropDownItems.Add(autoItem);
        _micOutputMenu.DropDownItems.Add(new ToolStripSeparator());

        var devices = UdpMicReceiver.ListOutputDevices();
        if (devices.Count == 0)
        {
            _micOutputMenu.DropDownItems.Add(new ToolStripMenuItem("未检测到音频输出设备") { Enabled = false });
            return;
        }

        foreach (var dev in devices)
        {
            string label = dev.IsVirtual ? $"[虚拟声卡] {dev.Name}" : dev.Name;
            bool isSelected = !isAuto && string.Equals(_config.MicOutputDeviceName, dev.Name, StringComparison.OrdinalIgnoreCase);
            var item = new ToolStripMenuItem(label, null, (_, _) =>
            {
                _config.MicOutputDeviceName = dev.Name;
                _config.Save();
                _micReceiver.ReloadOutputDevice();
            })
            {
                Checked = isSelected
            };
            _micOutputMenu.DropDownItems.Add(item);
        }
    }

    private void OnMicStreamingChanged(bool streaming, string deviceName)
    {
        if (_qrWindow.InvokeRequired)
        {
            _qrWindow.BeginInvoke(() => OnMicStreamingChanged(streaming, deviceName));
            return;
        }
        if (streaming)
        {
            _trayIcon.ShowBalloonTip(1600, "无线麦克风已接通", $"输出到：{deviceName}", ToolTipIcon.Info);
        }
    }

    private async Task ExitAppAsync()
    {
        _trayIcon.Visible = false;
        _focusWatchCts.Cancel();
        try { _focusWatchTask?.Wait(300); } catch { }
        _focusWatchCts.Dispose();
        _micStatusTimer.Stop();
        _micStatusTimer.Dispose();
        _micReceiver.Dispose();
        _localAsr.Dispose();
        _clipboardWatcher.Dispose();
        await _server.DisposeAsync();
        _injector.Dispose();
        _qrWindow.Dispose();
        _trayIcon.Dispose();
        _idleIcon.Dispose();
        _connectedIcon.Dispose();
        ExitThread();
    }

    private static Icon CreateTrayIcon(bool connected)
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var bgBrush = new SolidBrush(connected ? Color.FromArgb(16, 185, 129) : Color.FromArgb(37, 99, 235));
        g.FillEllipse(bgBrush, 1, 1, 30, 30);

        using var whiteBrush = new SolidBrush(Color.White);
        using var whitePen = new Pen(Color.White, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.FillRectangle(whiteBrush, 13, 7, 6, 10);
        g.FillEllipse(whiteBrush, 13, 5, 6, 6);
        g.FillEllipse(whiteBrush, 13, 14, 6, 6);

        g.DrawArc(whitePen, 10, 10, 12, 12, 15, 150);
        g.DrawLine(whitePen, 16, 22, 16, 26);
        g.DrawLine(whitePen, 12, 26, 20, 26);

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(hIcon);
            return (Icon)tmp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
