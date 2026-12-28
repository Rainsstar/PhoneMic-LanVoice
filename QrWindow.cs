namespace LanVoiceInput;

public sealed class QrWindow : Form
{
    private readonly AppConfig _config;
    private readonly Func<Task> _onResetToken;
    private readonly Func<Task> _onPushUpdate;
    private readonly Action _onConfigChanged;
    private readonly Action<bool>? _onLocalAsrToggled;
    private readonly Func<Task>? _onDownloadAsrModel;
    private readonly Action<bool>? _onRequireFocusToggled;

    private readonly PictureBox _qrBox;
    private readonly ComboBox _ipCombo;
    private readonly TextBox _urlBox;
    private readonly Label _statusLabel;
    private readonly ComboBox _modeCombo;
    private readonly CheckBox _autoEnterCheck;
    private readonly CheckBox _localAsrCheck;
    private readonly CheckBox _requireFocusCheck;
    private readonly Button _downloadAsrBtn;
    private readonly Label _localAsrStatusLabel;
    private readonly Label _apkStatusLabel;
    private readonly Label _micStatusLabel;
    private readonly Label _activityLabel;

    private List<NetworkEndpointOption> _ipOptions = [];

    public string CurrentUrl { get; private set; } = "";

    public QrWindow(
        AppConfig config,
        Func<Task> onResetToken,
        Func<Task> onPushUpdate,
        Action onConfigChanged,
        Action<bool>? onLocalAsrToggled = null,
        Func<Task>? onDownloadAsrModel = null,
        Action<bool>? onRequireFocusToggled = null)
    {
        _config = config;
        _onResetToken = onResetToken;
        _onPushUpdate = onPushUpdate;
        _onConfigChanged = onConfigChanged;
        _onLocalAsrToggled = onLocalAsrToggled;
        _onDownloadAsrModel = onDownloadAsrModel;
        _onRequireFocusToggled = onRequireFocusToggled;

        Text = "局域网语音输入联动";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(450, 756);
        BackColor = Color.FromArgb(248, 250, 252);
        Font = new Font("Microsoft YaHei UI", 9.5f);
        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                Icon = Icon.ExtractAssociatedIcon(exePath);
        }
        catch { }

        var title = new Label
        {
            Text = "手机扫码即可语音上屏 / 下载 App",
            Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold),
            ForeColor = Color.FromArgb(15, 23, 42),
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Bounds = new Rectangle(16, 12, 418, 28)
        };

        _statusLabel = new Label
        {
            Text = "● 等待手机扫码连接（确保在同一 Wi-Fi）",
            Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold),
            ForeColor = Color.FromArgb(180, 83, 9),
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Bounds = new Rectangle(16, 42, 418, 22)
        };

        var qrCard = new Panel
        {
            BackColor = Color.White,
            Bounds = new Rectangle(103, 72, 244, 244),
            Padding = new Padding(10)
        };
        qrCard.Paint += (_, e) =>
        {
            using var pen = new Pen(Color.FromArgb(226, 232, 240), 1);
            e.Graphics.DrawRectangle(pen, 0, 0, qrCard.Width - 1, qrCard.Height - 1);
        };

        _qrBox = new PictureBox
        {
            Dock = DockStyle.Fill,
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.White
        };
        qrCard.Controls.Add(_qrBox);

        var ipLabel = new Label
        {
            Text = "局域网网卡：",
            ForeColor = Color.FromArgb(71, 85, 105),
            AutoSize = false,
            Bounds = new Rectangle(24, 330, 108, 26),
            TextAlign = ContentAlignment.MiddleLeft
        };

        _ipCombo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Bounds = new Rectangle(134, 330, 230, 26)
        };
        _ipCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_ipCombo.SelectedItem is NetworkEndpointOption opt)
            {
                _config.PreferredIp = opt.Ip;
                _config.Save();
                UpdateQrAndUrl();
            }
        };

        var refreshIpBtn = new Button
        {
            Text = "刷新",
            Bounds = new Rectangle(370, 329, 56, 28),
            FlatStyle = FlatStyle.System
        };
        refreshIpBtn.Click += (_, _) =>
        {
            LoadIpOptions();
            RefreshApkStatus();
        };

        _urlBox = new TextBox
        {
            ReadOnly = true,
            BackColor = Color.White,
            ForeColor = Color.FromArgb(51, 65, 85),
            Bounds = new Rectangle(24, 366, 402, 26)
        };

        var copyBtn = new Button
        {
            Text = "复制链接",
            Bounds = new Rectangle(24, 402, 126, 34),
            BackColor = Color.FromArgb(37, 99, 235),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };
        copyBtn.FlatAppearance.BorderSize = 0;
        copyBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(CurrentUrl))
            {
                Clipboard.SetText(CurrentUrl);
                SetActivity("已复制手机端链接到剪贴板");
            }
        };

        var pushUpdateBtn = new Button
        {
            Text = "推送新版到手机",
            Bounds = new Rectangle(158, 402, 140, 34),
            BackColor = Color.FromArgb(16, 185, 129),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };
        pushUpdateBtn.FlatAppearance.BorderSize = 0;
        pushUpdateBtn.Click += async (_, _) =>
        {
            RefreshApkStatus();
            await _onPushUpdate();
        };

        var resetTokenBtn = new Button
        {
            Text = "重置连接码",
            Bounds = new Rectangle(306, 402, 120, 34),
            BackColor = Color.White,
            ForeColor = Color.FromArgb(51, 65, 85),
            FlatStyle = FlatStyle.Flat
        };
        resetTokenBtn.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
        resetTokenBtn.Click += async (_, _) =>
        {
            await _onResetToken();
            UpdateQrAndUrl();
            SetActivity("连接码已重置，请重新扫码");
        };

        _apkStatusLabel = new Label
        {
            Text = "手机安装包：检测中...",
            Font = new Font("Microsoft YaHei UI", 8.5f),
            ForeColor = Color.FromArgb(71, 85, 105),
            AutoSize = false,
            AutoEllipsis = true,
            Bounds = new Rectangle(24, 444, 402, 24)
        };

        var modeLabel = new Label
        {
            Text = "上屏方式：",
            ForeColor = Color.FromArgb(71, 85, 105),
            AutoSize = false,
            Bounds = new Rectangle(24, 476, 108, 26),
            TextAlign = ContentAlignment.MiddleLeft
        };

        _modeCombo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Bounds = new Rectangle(134, 476, 292, 26)
        };
        _modeCombo.Items.Add("无痕剪贴板粘贴（推荐，自动还原）");
        _modeCombo.Items.Add("SendInput Unicode 直输（不碰剪贴板）");
        _modeCombo.SelectedIndex = (int)_config.Mode;
        _modeCombo.SelectedIndexChanged += (_, _) =>
        {
            _config.Mode = (InjectionMode)_modeCombo.SelectedIndex;
            _config.Save();
            _onConfigChanged();
        };

        _autoEnterCheck = new CheckBox
        {
            Text = "每次上屏后默认自动按回车（Enter）",
            Checked = _config.AutoEnter,
            ForeColor = Color.FromArgb(51, 65, 85),
            Bounds = new Rectangle(24, 512, 402, 26)
        };
        _autoEnterCheck.CheckedChanged += (_, _) =>
        {
            _config.AutoEnter = _autoEnterCheck.Checked;
            _config.Save();
            _onConfigChanged();
        };

        _localAsrCheck = new CheckBox
        {
            Text = "本地离线语音识别并自动上屏（SenseVoice）",
            Checked = _config.LocalAsrEnabled,
            ForeColor = Color.FromArgb(15, 23, 42),
            Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold),
            Bounds = new Rectangle(24, 540, 304, 26)
        };
        _localAsrCheck.CheckedChanged += (_, _) =>
        {
            _config.LocalAsrEnabled = _localAsrCheck.Checked;
            _config.Save();
            _onLocalAsrToggled?.Invoke(_localAsrCheck.Checked);
            _onConfigChanged();
        };

        _downloadAsrBtn = new Button
        {
            Text = LocalAsrService.IsModelReady() ? "模型就绪" : "下载模型",
            Enabled = !LocalAsrService.IsModelReady(),
            Bounds = new Rectangle(332, 539, 94, 26),
            FlatStyle = FlatStyle.System
        };
        _downloadAsrBtn.Click += async (_, _) =>
        {
            if (_onDownloadAsrModel != null)
            {
                _downloadAsrBtn.Enabled = false;
                _downloadAsrBtn.Text = "下载中...";
                await _onDownloadAsrModel();
            }
        };

        _requireFocusCheck = new CheckBox
        {
            Text = "仅光标焦点在输入框时识别（移出输入框不识别）",
            Checked = _config.LocalAsrRequireInputFocus,
            ForeColor = Color.FromArgb(51, 65, 85),
            Bounds = new Rectangle(24, 566, 402, 24)
        };
        _requireFocusCheck.CheckedChanged += (_, _) =>
        {
            _config.LocalAsrRequireInputFocus = _requireFocusCheck.Checked;
            _config.Save();
            _onRequireFocusToggled?.Invoke(_requireFocusCheck.Checked);
            _onConfigChanged();
        };

        _localAsrStatusLabel = new Label
        {
            Text = LocalAsrService.IsModelReady() ? "离线识别：模型已就绪" : "离线识别：尚未下载模型（约 155MB 压缩包）",
            Font = new Font("Microsoft YaHei UI", 8.2f),
            ForeColor = Color.FromArgb(71, 85, 105),
            AutoSize = false,
            AutoEllipsis = true,
            Bounds = new Rectangle(24, 594, 402, 20)
        };

        _micStatusLabel = new Label
        {
            Text = "无线麦克风：检测虚拟声卡中...",
            Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(71, 85, 105),
            AutoSize = false,
            AutoEllipsis = true,
            Bounds = new Rectangle(24, 620, 402, 34)
        };

        _activityLabel = new Label
        {
            Text = "扫码后可直接使用网页版，也能在页面顶部一键下载安装 Android App",
            Font = new Font("Microsoft YaHei UI", 8.5f),
            ForeColor = Color.FromArgb(100, 116, 139),
            AutoSize = false,
            AutoEllipsis = true,
            Bounds = new Rectangle(24, 662, 402, 76)
        };

        Controls.AddRange(
        [
            title, _statusLabel, qrCard,
            ipLabel, _ipCombo, refreshIpBtn,
            _urlBox, copyBtn, pushUpdateBtn, resetTokenBtn,
            _apkStatusLabel,
            modeLabel, _modeCombo, _autoEnterCheck,
            _localAsrCheck, _downloadAsrBtn, _requireFocusCheck, _localAsrStatusLabel,
            _micStatusLabel,
            _activityLabel
        ]);

        FormClosing += (_, e) =>
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
            }
        };

        LoadIpOptions();
        RefreshApkStatus();
    }

    public void RefreshApkStatus()
    {
        if (InvokeRequired)
        {
            BeginInvoke(RefreshApkStatus);
            return;
        }

        var rel = AppUpdateManager.GetLatestRelease();
        if (rel != null)
        {
            _apkStatusLabel.Text = $"手机端 APK：v{rel.VersionName} (Build {rel.VersionCode}, {rel.SizeBytes / 1024.0:F0} KB) 扫码可下载";
            _apkStatusLabel.ForeColor = Color.FromArgb(5, 150, 105);
        }
        else
        {
            _apkStatusLabel.Text = "手机端 APK：未打包（双击 打包手机APK并发布更新.bat 后即可扫码下载）";
            _apkStatusLabel.ForeColor = Color.FromArgb(180, 83, 9);
        }
    }

    public void SyncControlsFromConfig()
    {
        if (InvokeRequired)
        {
            BeginInvoke(SyncControlsFromConfig);
            return;
        }
        _modeCombo.SelectedIndex = (int)_config.Mode;
        _autoEnterCheck.Checked = _config.AutoEnter;
        _localAsrCheck.Checked = _config.LocalAsrEnabled;
        _requireFocusCheck.Checked = _config.LocalAsrRequireInputFocus;
        UpdateQrAndUrl();
        RefreshApkStatus();
    }

    public void UpdateAsrStatus(string status, bool modelReady, bool downloading)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => UpdateAsrStatus(status, modelReady, downloading));
            return;
        }
        _localAsrStatusLabel.Text = $"离线识别：{status}";
        _localAsrStatusLabel.ForeColor = status.Contains("失败") || status.Contains("出错")
            ? Color.FromArgb(220, 38, 38)
            : (modelReady ? Color.FromArgb(5, 150, 105) : Color.FromArgb(71, 85, 105));
        _downloadAsrBtn.Text = downloading ? "下载中..." : (modelReady ? "模型就绪" : "下载模型");
        _downloadAsrBtn.Enabled = !modelReady && !downloading;
        if (_localAsrCheck.Checked != _config.LocalAsrEnabled)
            _localAsrCheck.Checked = _config.LocalAsrEnabled;
    }

    public void UpdateClientCount(int count)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => UpdateClientCount(count));
            return;
        }

        if (count > 0)
        {
            _statusLabel.Text = $"● 已连接 {count} 台手机（随时可语音输入）";
            _statusLabel.ForeColor = Color.FromArgb(5, 150, 105);
        }
        else
        {
            _statusLabel.Text = "● 等待手机扫码连接（确保在同一 Wi-Fi）";
            _statusLabel.ForeColor = Color.FromArgb(180, 83, 9);
        }
    }

    public void SetActivity(string text)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => SetActivity(text));
            return;
        }
        _activityLabel.Text = $"[{DateTime.Now:HH:mm:ss}] {text}";
    }

    public void UpdateMicStatus(UdpMicReceiver.MicStatusSnapshot snap, int udpPort)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => UpdateMicStatus(snap, udpPort));
            return;
        }

        if (!string.IsNullOrEmpty(snap.LastError))
        {
            _micStatusLabel.Text = $"无线麦异常：{snap.LastError}";
            _micStatusLabel.ForeColor = Color.FromArgb(220, 38, 38);
            return;
        }

        if (snap.IsStreaming)
        {
            long total = snap.PacketsReceived + snap.PacketsLost;
            double lossPct = total > 0 ? (snap.PacketsLost * 100.0 / total) : 0.0;
            string rateTag = snap.SampleRate == 16000 ? "16k 省电" : "48k 低延迟";
            if (snap.IsMuted)
            {
                _micStatusLabel.Text = $"● 无线麦静音省电（{rateTag} · 仅心跳保活）\r\n输出：{snap.TargetDeviceName}";
                _micStatusLabel.ForeColor = Color.FromArgb(180, 83, 9);
            }
            else if (snap.IsStandbySilence)
            {
                _micStatusLabel.Text = $"● 无线麦节能待机（{rateTag} · 安静已停发包）  丢包 {lossPct:F1}%\r\n输出：{snap.TargetDeviceName}";
                _micStatusLabel.ForeColor = Color.FromArgb(16, 185, 129);
            }
            else
            {
                int bars = Math.Clamp(snap.AudioLevelPercent / 10, 0, 10);
                string meter = new string('█', bars) + new string('░', 10 - bars);
                _micStatusLabel.Text = $"● 无线麦传输中（{rateTag}）  {meter} {snap.AudioLevelPercent}%  丢包 {lossPct:F1}%\r\n输出：{snap.TargetDeviceName}";
                _micStatusLabel.ForeColor = Color.FromArgb(5, 150, 105);
            }
        }
        else if (snap.HasVirtualDevice)
        {
            _micStatusLabel.Text = $"○ 无线麦就绪（UDP {udpPort}）→ {snap.TargetDeviceName}\r\n请在微信/会议中将麦克风选为 CABLE Output";
            _micStatusLabel.ForeColor = Color.FromArgb(37, 99, 235);
        }
        else
        {
            _micStatusLabel.Text = $"▲ 未检测到虚拟声卡（当前：{snap.TargetDeviceName}）\r\n请先安装 VB-Audio Virtual Cable 后再使用无线麦";
            _micStatusLabel.ForeColor = Color.FromArgb(180, 83, 9);
        }
    }

    private void LoadIpOptions()
    {
        _ipOptions = NetworkHelper.GetLocalIpv4Options();
        _ipCombo.Items.Clear();
        foreach (var opt in _ipOptions)
            _ipCombo.Items.Add(opt);

        int selectIdx = 0;
        if (!string.IsNullOrEmpty(_config.PreferredIp))
        {
            int found = _ipOptions.FindIndex(x => x.Ip == _config.PreferredIp);
            if (found >= 0) selectIdx = found;
        }

        if (_ipCombo.Items.Count > 0)
            _ipCombo.SelectedIndex = selectIdx;

        UpdateQrAndUrl();
    }

    public void UpdateQrAndUrl()
    {
        var ip = (_ipCombo.SelectedItem as NetworkEndpointOption)?.Ip
                 ?? _ipOptions.FirstOrDefault()?.Ip
                 ?? "127.0.0.1";

        CurrentUrl = $"http://{ip}:{_config.Port}/?token={_config.Token}";
        _urlBox.Text = CurrentUrl;

        var oldImg = _qrBox.Image;
        _qrBox.Image = QrCodeGenerator.RenderBitmap(CurrentUrl, pixelsPerModule: 8, quietZoneModules: 3);
        oldImg?.Dispose();
    }
}
