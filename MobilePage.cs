namespace LanVoiceInput;

public static class MobilePage
{
    public const string Html = """
<!DOCTYPE html>
<html lang="zh-CN">
<head>
  <meta charset="UTF-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0, maximum-scale=1.0, user-scalable=no, interactive-widget=resizes-content" />
  <title>语音输入联动</title>
  <style>
    :root {
      --bg: #0f172a;
      --card: #1e293b;
      --border: #334155;
      --text: #f8fafc;
      --muted: #94a3b8;
      --primary: #3b82f6;
      --primary-active: #2563eb;
      --success: #10b981;
      --success-active: #059669;
      --danger: #ef4444;
      --warn: #f59e0b;
    }
    * { box-sizing: border-box; -webkit-tap-highlight-color: transparent; }
    html, body {
      margin: 0;
      padding: 0;
      height: 100dvh;
      background: var(--bg);
      color: var(--text);
      font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", "PingFang SC", "Microsoft YaHei", sans-serif;
      overflow: hidden;
    }
    .app {
      display: flex;
      flex-direction: column;
      height: 100dvh;
      max-width: 640px;
      margin: 0 auto;
      padding: 12px 14px calc(10px + env(safe-area-inset-bottom));
      gap: 10px;
    }
    .header {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 6px;
      flex-shrink: 0;
    }
    .title-wrap {
      display: flex;
      align-items: center;
      gap: 8px;
      font-weight: 600;
      font-size: 16px;
    }
    .header-actions {
      display: flex;
      align-items: center;
      gap: 6px;
    }
    .status-pill {
      display: inline-flex;
      align-items: center;
      gap: 6px;
      font-size: 12px;
      padding: 4px 10px;
      border-radius: 999px;
      background: var(--card);
      border: 1px solid var(--border);
      color: var(--muted);
    }
    .dot {
      width: 8px;
      height: 8px;
      border-radius: 50%;
      background: var(--warn);
    }
    .dot.ok { background: var(--success); box-shadow: 0 0 8px var(--success); }
    .dot.err { background: var(--danger); }

    .mini-btn {
      background: var(--card);
      color: var(--muted);
      border: 1px solid var(--border);
      border-radius: 999px;
      padding: 4px 10px;
      font-size: 12px;
      cursor: pointer;
      text-decoration: none;
    }
    .mini-btn.on {
      color: #fde68a;
      border-color: #b45309;
      background: rgba(245, 158, 11, 0.14);
    }

    .banner {
      display: none;
      align-items: center;
      justify-content: space-between;
      gap: 8px;
      background: rgba(59, 130, 246, 0.15);
      border: 1px solid rgba(59, 130, 246, 0.45);
      border-radius: 12px;
      padding: 8px 12px;
      font-size: 13px;
      flex-shrink: 0;
    }
    .banner.show { display: flex; }
    .banner-actions {
      display: flex;
      align-items: center;
      gap: 6px;
      flex-shrink: 0;
    }
    .banner-btn {
      background: var(--primary);
      color: #fff;
      border: none;
      border-radius: 8px;
      padding: 6px 10px;
      font-size: 12px;
      font-weight: 600;
      text-decoration: none;
      cursor: pointer;
    }
    .banner-btn.green { background: var(--success); }
    .banner-close {
      background: transparent;
      border: none;
      color: var(--muted);
      font-size: 16px;
      padding: 0 4px;
      cursor: pointer;
    }

    .mode-bar {
      display: grid;
      grid-template-columns: repeat(4, 1fr);
      background: var(--card);
      border: 1px solid var(--border);
      border-radius: 12px;
      padding: 3px;
      gap: 4px;
      flex-shrink: 0;
    }
    .mode-btn {
      border: none;
      background: transparent;
      color: var(--muted);
      font-size: 13px;
      font-weight: 500;
      padding: 7px 4px;
      border-radius: 9px;
      cursor: pointer;
      transition: all .15s;
    }
    .mode-btn.active {
      background: var(--primary);
      color: #fff;
    }

    .editor-wrap {
      position: relative;
      flex: 1;
      min-height: 110px;
      display: flex;
      flex-direction: column;
      background: var(--card);
      border: 1px solid var(--border);
      border-radius: 14px;
      overflow: hidden;
    }
    .editor-wrap:focus-within {
      border-color: var(--primary);
    }
    textarea {
      flex: 1;
      width: 100%;
      border: none;
      outline: none;
      resize: none;
      background: transparent;
      color: var(--text);
      font-size: 18px;
      line-height: 1.55;
      padding: 12px 14px;
    }
    textarea::placeholder { color: #64748b; }

    .progress-track {
      height: 3px;
      width: 100%;
      background: transparent;
      overflow: hidden;
    }
    .progress-fill {
      height: 100%;
      width: 0%;
      background: var(--success);
      transition: width linear;
    }
    .editor-footer {
      display: flex;
      justify-content: space-between;
      align-items: center;
      padding: 6px 12px;
      font-size: 12px;
      color: var(--muted);
      border-top: 1px solid rgba(51, 65, 85, 0.6);
    }

    .primary-actions {
      display: grid;
      grid-template-columns: 1fr 1fr auto;
      gap: 8px;
      flex-shrink: 0;
    }
    .btn {
      border: none;
      border-radius: 12px;
      padding: 12px 14px;
      font-size: 15px;
      font-weight: 600;
      color: #fff;
      cursor: pointer;
      display: inline-flex;
      align-items: center;
      justify-content: center;
      gap: 6px;
      user-select: none;
    }
    .btn:active { transform: scale(0.98); }
    .btn-primary { background: var(--primary); }
    .btn-primary:active { background: var(--primary-active); }
    .btn-success { background: var(--success); }
    .btn-success:active { background: var(--success-active); }
    .btn-ghost {
      background: var(--card);
      border: 1px solid var(--border);
      color: var(--muted);
      padding: 12px 14px;
    }

    .key-bar {
      display: grid;
      grid-template-columns: repeat(5, 1fr);
      gap: 6px;
      flex-shrink: 0;
    }
    .key-btn {
      background: var(--card);
      border: 1px solid var(--border);
      color: var(--text);
      border-radius: 10px;
      padding: 9px 4px;
      font-size: 12px;
      font-weight: 500;
      cursor: pointer;
      user-select: none;
    }
    .key-btn:active { background: #334155; }

    .history {
      display: flex;
      gap: 6px;
      overflow-x: auto;
      flex-shrink: 0;
      padding-bottom: 2px;
      scrollbar-width: none;
    }
    .history::-webkit-scrollbar { display: none; }
    .chip {
      flex-shrink: 0;
      max-width: 220px;
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
      font-size: 12px;
      color: var(--muted);
      background: rgba(30, 41, 59, 0.8);
      border: 1px solid var(--border);
      border-radius: 999px;
      padding: 5px 10px;
      cursor: pointer;
    }
    .chip:active { border-color: var(--primary); color: var(--text); }

    .sync-bar {
      display: grid;
      grid-template-columns: repeat(2, 1fr);
      gap: 6px;
      flex-shrink: 0;
    }
    .sync-btn {
      background: var(--card);
      border: 1px solid var(--border);
      color: #cbd5e1;
      border-radius: 10px;
      padding: 8px 4px;
      font-size: 12px;
      cursor: pointer;
      text-align: center;
      user-select: none;
    }
    .sync-btn.active {
      border-color: var(--success);
      color: #6ee7b7;
      background: rgba(16, 185, 129, 0.14);
    }
    .sync-btn.mic-on {
      border-color: #ef4444;
      color: #fecaca;
      background: linear-gradient(135deg, rgba(220, 38, 38, 0.35), rgba(239, 68, 68, 0.22));
      box-shadow: 0 0 14px rgba(239, 68, 68, 0.28);
    }
    .sync-btn.mic-standby {
      border-color: #10b981;
      color: #a7f3d0;
      background: rgba(16, 185, 129, 0.2);
    }
    .sync-btn.mic-muted {
      border-color: #f59e0b;
      color: #fde68a;
      background: rgba(245, 158, 11, 0.2);
    }
    .mic-main-btn {
      grid-column: span 2;
      min-height: 54px;
      padding: 14px 16px;
      font-size: 16px;
      font-weight: 700;
      border-radius: 14px;
      border: 1.5px solid #3b82f6;
      background: rgba(37, 99, 235, 0.2);
      color: #eff6ff;
      letter-spacing: 0.3px;
    }
    .mic-sub-btn {
      grid-column: span 2;
      min-height: 40px;
      padding: 9px 12px;
      font-size: 13px;
      font-weight: 600;
      border-radius: 11px;
    }
    .sync-btn:active { background: #334155; }

    .pc-clip-card {
      display: none;
      flex-direction: column;
      gap: 8px;
      background: rgba(16, 185, 129, 0.12);
      border: 1px solid rgba(16, 185, 129, 0.45);
      border-radius: 12px;
      padding: 10px 12px;
      flex-shrink: 0;
    }
    .pc-clip-card.show { display: flex; }
    .pc-clip-head {
      display: flex;
      align-items: center;
      justify-content: space-between;
      font-size: 12px;
      color: #6ee7b7;
      font-weight: 600;
    }
    .pc-clip-preview {
      font-size: 13px;
      color: var(--text);
      background: rgba(15, 23, 42, 0.65);
      border-radius: 8px;
      padding: 7px 9px;
      max-height: 64px;
      overflow: hidden;
      word-break: break-all;
      white-space: pre-wrap;
    }
    .pc-clip-actions {
      display: flex;
      gap: 6px;
    }
    .pc-clip-actions button {
      flex: 1;
      border: none;
      border-radius: 8px;
      padding: 7px 8px;
      font-size: 12px;
      font-weight: 600;
      cursor: pointer;
      color: #fff;
    }
    .pc-clip-copy { background: var(--success); }
    .pc-clip-fill { background: var(--primary); }
    .pc-clip-drop { flex: 0 0 auto !important; background: #334155; color: #cbd5e1 !important; padding: 7px 10px !important; }

    .pc-input-bar {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 6px;
      background: rgba(30, 41, 59, 0.85);
      border: 1px solid var(--border);
      border-radius: 10px;
      padding: 6px 8px;
      font-size: 12px;
      color: var(--muted);
      flex-shrink: 0;
    }
    .pc-input-text {
      flex: 1;
      min-width: 0;
      white-space: nowrap;
      overflow: hidden;
      text-overflow: ellipsis;
      color: #cbd5e1;
    }
    .pc-input-btn {
      background: #334155;
      border: 1px solid #475569;
      color: #e2e8f0;
      border-radius: 7px;
      padding: 4px 8px;
      font-size: 11px;
      cursor: pointer;
      white-space: nowrap;
      flex-shrink: 0;
    }
    .pc-input-btn.primary { background: rgba(59, 130, 246, 0.25); border-color: var(--primary); color: #93c5fd; }
    .delay-pill {
      background: rgba(51, 65, 85, 0.7);
      border: 1px solid #475569;
      color: #cbd5e1;
      border-radius: 6px;
      padding: 2px 7px;
      font-size: 11px;
      cursor: pointer;
    }

    .toast {
      position: fixed;
      top: 56px;
      left: 50%;
      transform: translateX(-50%) translateY(-10px);
      background: rgba(15, 23, 42, 0.94);
      border: 1px solid var(--border);
      color: var(--text);
      padding: 6px 14px;
      border-radius: 999px;
      font-size: 13px;
      opacity: 0;
      pointer-events: none;
      transition: all .2s;
      z-index: 99;
    }
    .toast.show { opacity: 1; transform: translateX(-50%) translateY(0); }
  </style>
</head>
<body>
  <div class="app">
    <div class="header">
      <div class="title-wrap">
        <span>🎙️ 语音联动</span>
        <span class="status-pill"><span id="dot" class="dot"></span><span id="statusText">连接中...</span></span>
      </div>
      <div class="header-actions">
        <a id="appDownloadBtn" class="mini-btn" href="#" style="display:none;">下载App</a>
        <button id="floatBtn" class="mini-btn" type="button" style="display:none;">悬浮球</button>
        <button id="configBtn" class="mini-btn" type="button" style="display:none;">切换电脑</button>
        <button id="wakeBtn" class="mini-btn" type="button">常亮</button>
      </div>
    </div>

    <div id="installBanner" class="banner">
      <span id="installBannerText">📱 可直接安装 Android 独立版 App</span>
      <div class="banner-actions">
        <a id="installApkLink" class="banner-btn" href="#">下载APK</a>
        <a id="bindAppLink" class="banner-btn green" href="#">绑定App</a>
        <button id="closeInstallBanner" class="banner-close" type="button">×</button>
      </div>
    </div>

    <div id="updateBanner" class="banner">
      <span id="updateText">发现新版本可更新</span>
      <button id="updateNowBtn" class="banner-btn" type="button">立即更新</button>
    </div>

    <div id="pcClipCard" class="pc-clip-card">
      <div class="pc-clip-head">
        <span>💻 电脑已复制（一次性 · 用完即焚）</span>
        <span>不保留记录</span>
      </div>
      <div id="pcClipPreview" class="pc-clip-preview"></div>
      <div class="pc-clip-actions">
        <button id="pcClipCopyBtn" class="pc-clip-copy" type="button">复制并使用</button>
        <button id="pcClipFillBtn" class="pc-clip-fill" type="button">填入输入框</button>
        <button id="pcClipDropBtn" class="pc-clip-drop" type="button">丢弃</button>
      </div>
    </div>

    <div id="syncBar" class="sync-bar" style="display:none;">
      <button id="syncClipBtn" class="sync-btn" type="button">📋 同步剪贴板</button>
      <button id="syncShotBtn" class="sync-btn" type="button">🖼️ 发最新截图</button>
      <button id="autoShotBtn" class="sync-btn active" type="button" style="grid-column:span 2;">截屏自动同步: 开</button>
      <button id="micBtn" class="sync-btn mic-main-btn" type="button">🎙️ 点击开启无线麦克风</button>
      <button id="micEcoBtn" class="sync-btn mic-sub-btn active" type="button" style="display:none;">🔋 省电对话档（16kHz · 安静自动停发包）</button>
      <button id="micMuteBtn" class="sync-btn mic-sub-btn" type="button" style="display:none;">🔇 静音省电（停发包不断连）</button>
      <button id="floatOnlyBtn" class="sync-btn mic-sub-btn" type="button" style="display:none;">🍃 仅留悬浮球极省电（关截图监控并退界面）</button>
    </div>

    <div class="mode-bar">
      <button class="mode-btn active" data-mode="auto" type="button">停顿上屏</button>
      <button class="mode-btn" data-mode="live" type="button">实时流式</button>
      <button class="mode-btn" data-mode="mirror" type="button">镜像编辑</button>
      <button class="mode-btn" data-mode="manual" type="button">手动发送</button>
    </div>

    <div class="pc-input-bar">
      <span id="pcInputPreview" class="pc-input-text">🖥️ 电脑输入框：等待读取（支持自动同步或点右侧拉取）</span>
      <button id="pullPcInputBtn" class="pc-input-btn primary" type="button">📥 读取电脑框</button>
      <button id="loadPcInputBtn" class="pc-input-btn" type="button" style="display:none;">载入编辑</button>
    </div>

    <div class="editor-wrap">
      <textarea id="inputBox" placeholder="点这里语音输入，或点上方「读取电脑框」拉取文字后在任意位置移动光标修改..." autocomplete="off" autocorrect="off" spellcheck="false"></textarea>
      <div class="progress-track"><div id="progressFill" class="progress-fill"></div></div>
      <div class="editor-footer">
        <span id="modeHint">说完停顿 0.5 秒自动上屏</span>
        <div style="display:flex;align-items:center;gap:8px;">
          <button id="delayBtn" class="delay-pill" type="button">停顿 0.5s</button>
          <span id="charCount">0 字</span>
        </div>
      </div>
    </div>

    <div class="primary-actions">
      <button id="sendBtn" class="btn btn-primary" type="button">立即上屏</button>
      <button id="sendEnterBtn" class="btn btn-success" type="button">上屏并回车 ↵</button>
      <button id="clearBtn" class="btn btn-ghost" type="button">清空</button>
    </div>

    <div class="key-bar">
      <button class="key-btn" data-key="enter" type="button">回车 ↵</button>
      <button class="key-btn" data-key="newline" type="button">换行 ⇧↵</button>
      <button class="key-btn" data-key="backspace" type="button">退格 ⌫</button>
      <button class="key-btn" data-key="undo" type="button">撤回</button>
      <button class="key-btn" data-key="clear_input" type="button">清空电脑</button>
    </div>

    <div id="historyBar" class="history"></div>
  </div>

  <div id="toast" class="toast"></div>

  <script>
    const params = new URLSearchParams(location.search);
    const token = params.get('token') || '';
    const isAndroidApp = typeof window.AndroidBridge !== 'undefined';
    const appVersionCode = isAndroidApp ? Number(window.AndroidBridge.getVersionCode()) : 0;

    const inputBox = document.getElementById('inputBox');
    window.inputBox = inputBox;
    const dot = document.getElementById('dot');
    const statusText = document.getElementById('statusText');
    const modeHint = document.getElementById('modeHint');
    const charCount = document.getElementById('charCount');
    const progressFill = document.getElementById('progressFill');
    const historyBar = document.getElementById('historyBar');
    const toastEl = document.getElementById('toast');
    const wakeBtn = document.getElementById('wakeBtn');
    const floatBtn = document.getElementById('floatBtn');
    const configBtn = document.getElementById('configBtn');
    const appDownloadBtn = document.getElementById('appDownloadBtn');
    const installBanner = document.getElementById('installBanner');
    const installBannerText = document.getElementById('installBannerText');
    const installApkLink = document.getElementById('installApkLink');
    const bindAppLink = document.getElementById('bindAppLink');
    const closeInstallBanner = document.getElementById('closeInstallBanner');
    const updateBanner = document.getElementById('updateBanner');
    const updateText = document.getElementById('updateText');
    const updateNowBtn = document.getElementById('updateNowBtn');
    const pcClipCard = document.getElementById('pcClipCard');
    const pcClipPreview = document.getElementById('pcClipPreview');
    const pcClipCopyBtn = document.getElementById('pcClipCopyBtn');
    const pcClipFillBtn = document.getElementById('pcClipFillBtn');
    const pcClipDropBtn = document.getElementById('pcClipDropBtn');
    const syncBar = document.getElementById('syncBar');
    const syncClipBtn = document.getElementById('syncClipBtn');
    const syncShotBtn = document.getElementById('syncShotBtn');
    const autoShotBtn = document.getElementById('autoShotBtn');
    const micBtn = document.getElementById('micBtn');
    const micEcoBtn = document.getElementById('micEcoBtn');
    const micMuteBtn = document.getElementById('micMuteBtn');
    const floatOnlyBtn = document.getElementById('floatOnlyBtn');
    let micPollTimer = null;
    let lastMicErrorShown = '';
    const pcInputPreview = document.getElementById('pcInputPreview');
    const pullPcInputBtn = document.getElementById('pullPcInputBtn');
    const loadPcInputBtn = document.getElementById('loadPcInputBtn');
    const delayBtn = document.getElementById('delayBtn');

    let ws = null;
    let mode = localStorage.getItem('lvi_mode') || 'auto';
    let autoTimer = null;
    let liveTimer = null;
    let mirrorTimer = null;
    let lastLiveSynced = '';
    let lastMirrorSynced = '';
    let latestPcInputText = '';
    let lastLocalEditAt = 0;
    let isComposing = false;
    let historyList = [];
    let wakeLock = null;
    let nativeKeepScreen = false;
    let pendingUpdate = null;
    let pendingPcClip = null;
    const DELAY_STEPS = [30, 80, 200, 500];
    let autoDelayMs = Number(localStorage.getItem('lvi_auto_delay_v2') || 30);
    if (!DELAY_STEPS.includes(autoDelayMs)) autoDelayMs = 30;

    function formatMs(ms) {
      return ms < 1000 ? `${ms}ms` : `${(ms / 1000).toFixed(1).replace(/\.0$/, '')}s`;
    }

    function refreshDelayUi() {
      const label = formatMs(autoDelayMs);
      delayBtn.textContent = `极速 ${label}`;
      delayBtn.style.display = mode === 'auto' ? 'inline-block' : 'none';
      if (mode === 'auto') modeHint.textContent = `定稿后 ${label} 毫秒级直发上屏`;
    }

    delayBtn.addEventListener('click', () => {
      const idx = DELAY_STEPS.indexOf(autoDelayMs);
      autoDelayMs = DELAY_STEPS[(idx + 1) % DELAY_STEPS.length];
      localStorage.setItem('lvi_auto_delay_v2', String(autoDelayMs));
      refreshDelayUi();
      showToast(`自动上屏停顿已设为 ${formatMs(autoDelayMs)}`);
    });

    pullPcInputBtn.addEventListener('click', () => {
      if (sendPayload({ type: 'pull_pc_input' })) {
        showToast('正在读取电脑输入框...');
      }
    });

    loadPcInputBtn.addEventListener('click', () => {
      applyMode('mirror');
      inputBox.value = latestPcInputText;
      lastMirrorSynced = latestPcInputText;
      updateCount();
      inputBox.focus();
      showToast('已载入，可任意移动光标修改');
    });

    function consumePcClip(action) {
      if (!pendingPcClip) return;
      const item = pendingPcClip;
      pendingPcClip = null;
      pcClipPreview.textContent = '';
      pcClipCard.classList.remove('show');

      if (ws && ws.readyState === WebSocket.OPEN) {
        ws.send(JSON.stringify({ type: 'consume_pc_clipboard', id: item.id }));
      }

      if (action === 'copy') {
        if (isAndroidApp && typeof window.AndroidBridge.copyEphemeralText === 'function') {
          window.AndroidBridge.copyEphemeralText(item.text);
          showToast('已临时复制（用完后自动清除）');
        } else if (navigator.clipboard && navigator.clipboard.writeText) {
          navigator.clipboard.writeText(item.text).then(() => showToast('已复制（卡片已销毁）')).catch(() => showToast('请改用“填入输入框”'));
        } else {
          showToast('请改用“填入输入框”');
        }
      } else if (action === 'fill') {
        inputBox.value = item.text;
        updateCharCount();
        inputBox.focus();
        showToast('已填入输入框（一次性记录已销毁）');
      } else {
        showToast('已销毁电脑剪贴板内容');
      }
    }

    pcClipCopyBtn.addEventListener('click', () => consumePcClip('copy'));
    pcClipFillBtn.addEventListener('click', () => consumePcClip('fill'));
    pcClipDropBtn.addEventListener('click', () => consumePcClip('drop'));

    function refreshAutoShotUi() {
      if (!isAndroidApp || typeof window.AndroidBridge.isAutoScreenshotEnabled !== 'function') return;
      const on = !!window.AndroidBridge.isAutoScreenshotEnabled();
      autoShotBtn.classList.toggle('active', on);
      autoShotBtn.textContent = on ? '截屏自动同步: 开' : '截屏自动同步: 关';
    }

    function refreshMicBtnUi() {
      if (!isAndroidApp || typeof window.AndroidBridge.isWirelessMicEnabled !== 'function') return;
      let on = !!window.AndroidBridge.isWirelessMicEnabled();
      let muted = false;
      let sleeping = false;
      let hostSleep = false;
      let ecoMode = true;
      let level = 0;
      let err = '';
      if (typeof window.AndroidBridge.getWirelessMicStatus === 'function') {
        try {
          const st = JSON.parse(window.AndroidBridge.getWirelessMicStatus() || '{}');
          on = !!st.streaming;
          muted = !!st.muted;
          sleeping = !!st.sleeping;
          hostSleep = !!st.hostSleep;
          if (typeof st.ecoMode === 'boolean') ecoMode = st.ecoMode;
          level = Number(st.level || 0);
          err = st.error || '';
        } catch {}
      }
      if (typeof window.AndroidBridge.setWirelessMicEcoMode === 'function') {
        micEcoBtn.style.display = 'block';
        micEcoBtn.classList.toggle('active', ecoMode);
        micEcoBtn.textContent = ecoMode
          ? '🔋 省电对话档（16kHz · 安静停发包）点此切换'
          : '⚡ 极低延迟档（48kHz · 连续发包）点此切换';
      }
      micBtn.classList.toggle('mic-on', on && !muted && !sleeping);
      micBtn.classList.toggle('mic-standby', on && !muted && sleeping && !hostSleep);
      micBtn.classList.toggle('mic-muted', on && (muted || hostSleep));
      if (on) {
        if (muted) micBtn.textContent = '🔇 静音省电中（点击关闭）';
        else if (hostSleep) micBtn.textContent = '💤 已自动休眠（点进电脑输入框唤醒）';
        else if (sleeping) micBtn.textContent = '💤 节能待机中（开口即传 · 点击关闭）';
        else micBtn.textContent = `🔴 无线麦传输中 ${level}%（点击关闭）`;
        if (typeof window.AndroidBridge.setWirelessMicMuted === 'function') {
          micMuteBtn.style.display = 'block';
          micMuteBtn.classList.toggle('active', muted);
          micMuteBtn.textContent = muted ? '🔊 取消静音（恢复收音）' : '🔇 静音省电（停发包不断连）';
        }
        lastMicErrorShown = '';
      } else {
        micBtn.textContent = '🎙️ 点击开启无线麦克风';
        micMuteBtn.style.display = 'none';
        if (err && err !== lastMicErrorShown) {
          lastMicErrorShown = err;
          showToast(err);
        }
      }
    }
    window.refreshMicBtnUi = refreshMicBtnUi;

    function refreshFloatBtnUi() {
      if (!isAndroidApp || typeof window.AndroidBridge.isFloatingBallEnabled !== 'function') return;
      const on = !!window.AndroidBridge.isFloatingBallEnabled();
      floatBtn.classList.toggle('active', on);
      floatBtn.textContent = on ? '悬浮球:开' : '悬浮球';
    }

    if (isAndroidApp) {
      configBtn.style.display = 'inline-block';
      configBtn.addEventListener('click', () => window.AndroidBridge.openSettings());
      if (typeof window.AndroidBridge.setFloatingBallEnabled === 'function') {
        floatBtn.style.display = 'inline-block';
        floatBtn.addEventListener('click', () => {
          const cur = !!window.AndroidBridge.isFloatingBallEnabled();
          window.AndroidBridge.setFloatingBallEnabled(!cur);
          setTimeout(refreshFloatBtnUi, 350);
        });
        refreshFloatBtnUi();
      }
      if (typeof window.AndroidBridge.syncClipboardNow === 'function') {
        syncBar.style.display = 'grid';
        syncClipBtn.addEventListener('click', () => window.AndroidBridge.syncClipboardNow());
        syncShotBtn.addEventListener('click', () => window.AndroidBridge.syncLatestScreenshotNow());
        autoShotBtn.addEventListener('click', () => {
          const cur = !!window.AndroidBridge.isAutoScreenshotEnabled();
          window.AndroidBridge.setAutoScreenshotEnabled(!cur);
          setTimeout(refreshAutoShotUi, 150);
        });
        refreshAutoShotUi();
        if (typeof window.AndroidBridge.enterFloatOnlyPowerSave === 'function') {
          floatOnlyBtn.style.display = 'block';
          floatOnlyBtn.addEventListener('click', () => {
            window.AndroidBridge.enterFloatOnlyPowerSave();
          });
        }
        if (typeof window.AndroidBridge.setWirelessMicEnabled === 'function') {
          micBtn.addEventListener('click', () => {
            const cur = !!window.AndroidBridge.isWirelessMicEnabled();
            lastMicErrorShown = '';
            window.AndroidBridge.setWirelessMicEnabled(!cur);
            setTimeout(refreshMicBtnUi, 250);
            setTimeout(refreshMicBtnUi, 800);
          });
          if (typeof window.AndroidBridge.setWirelessMicEcoMode === 'function') {
            micEcoBtn.addEventListener('click', () => {
              let nextEco = true;
              try {
                const st = JSON.parse(window.AndroidBridge.getWirelessMicStatus() || '{}');
                nextEco = st.ecoMode === false;
              } catch {}
              window.AndroidBridge.setWirelessMicEcoMode(nextEco);
              setTimeout(refreshMicBtnUi, 200);
              setTimeout(refreshMicBtnUi, 600);
            });
          }
          if (typeof window.AndroidBridge.setWirelessMicMuted === 'function') {
            micMuteBtn.addEventListener('click', () => {
              let nextMuted = true;
              try {
                const st = JSON.parse(window.AndroidBridge.getWirelessMicStatus() || '{}');
                nextMuted = !st.muted;
              } catch {}
              window.AndroidBridge.setWirelessMicMuted(nextMuted);
              refreshMicBtnUi();
            });
          }
          if (!micPollTimer) {
            micPollTimer = setInterval(() => {
              if (!document.hidden) refreshMicBtnUi();
            }, 600);
          }
          window.addEventListener('focus', refreshMicBtnUi);
          document.addEventListener('visibilitychange', () => { if (!document.hidden) refreshMicBtnUi(); });
          refreshMicBtnUi();
        } else {
          micBtn.style.display = 'none';
        }
      }
    } else {
      const downloadPageUrl = `/download?token=${encodeURIComponent(token)}`;
      const apkDirectUrl = `/download/app-latest.apk?token=${encodeURIComponent(token)}`;
      const host = location.hostname;
      const port = location.port || '18765';
      const deepLink = `lanvoice://connect?host=${encodeURIComponent(host)}&port=${encodeURIComponent(port)}&token=${encodeURIComponent(token)}`;

      appDownloadBtn.style.display = 'inline-block';
      appDownloadBtn.href = downloadPageUrl;
      installApkLink.href = apkDirectUrl;
      bindAppLink.href = deepLink;

      closeInstallBanner.addEventListener('click', () => {
        installBanner.classList.remove('show');
      });

      // 自动检查电脑端是否已打包好 APK，有则直接展示扫码下载条
      fetch(`/api/version?token=${encodeURIComponent(token)}`)
        .then(r => r.ok ? r.json() : null)
        .then(info => {
          if (info && info.available) {
            installBannerText.textContent = `📱 Android App v${info.versionName} 可下载`;
            installBanner.classList.add('show');
          }
        })
        .catch(() => {});
    }

    function showToast(msg) {
      toastEl.textContent = msg;
      toastEl.classList.add('show');
      clearTimeout(showToast._t);
      showToast._t = setTimeout(() => toastEl.classList.remove('show'), 1400);
    }

    function setStatus(state, text) {
      dot.className = 'dot ' + (state === 'ok' ? 'ok' : state === 'err' ? 'err' : '');
      statusText.textContent = text;
    }

    function handleUpdateOffer(info) {
      if (!info || !info.downloadUrl) return;
      pendingUpdate = info;
      updateText.textContent = `发现新版 v${info.versionName} (${Math.max(1, Math.round((info.sizeBytes || 0) / 1024))} KB)`;
      updateBanner.classList.add('show');

      if (isAndroidApp) {
        const fullUrl = location.origin + info.downloadUrl;
        window.AndroidBridge.promptUpdate(
          info.versionName || '',
          info.changelog || '新版本已发布',
          fullUrl
        );
      }
    }

    updateNowBtn.addEventListener('click', () => {
      if (!pendingUpdate) return;
      const fullUrl = location.origin + pendingUpdate.downloadUrl;
      if (isAndroidApp) {
        window.AndroidBridge.startUpdate(fullUrl, pendingUpdate.versionName || 'latest');
      } else {
        location.href = fullUrl;
      }
    });

    function connect() {
      const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
      const url = `${proto}//${location.host}/ws?token=${encodeURIComponent(token)}`;
      setStatus('warn', '连接中...');
      ws = new WebSocket(url);

      ws.onopen = () => {
        setStatus('ok', '已连接电脑');
        ws.send(JSON.stringify({ type: 'hello', appVersionCode: isAndroidApp ? appVersionCode : 0 }));
        ws.send(JSON.stringify({ type: 'set_mode', mode }));
      };

      ws.onmessage = (ev) => {
        try {
          const msg = JSON.parse(ev.data);
          if (msg.type === 'update_available') {
            handleUpdateOffer(msg);
          } else if (msg.type === 'pc_clipboard' && msg.text) {
            if (isAndroidApp && typeof window.AndroidBridge.copyEphemeralText === 'function') {
              window.AndroidBridge.copyEphemeralText(msg.text);
              if (ws && ws.readyState === WebSocket.OPEN) {
                ws.send(JSON.stringify({ type: 'consume_pc_clipboard', id: msg.id || '' }));
              }
              pendingPcClip = null;
              pcClipCard.classList.remove('show');
              showToast('已自动写入手机临时剪贴板（直接粘贴，用完即焚）');
            } else {
              pendingPcClip = { id: msg.id || '', text: msg.text };
              pcClipPreview.textContent = msg.text.length > 160 ? msg.text.slice(0, 160) + '…' : msg.text;
              pcClipCard.classList.add('show');
              showToast('收到电脑剪贴板（一次性）');
            }
          } else if (msg.type === 'pc_input_state') {
            latestPcInputText = msg.text || '';
            const appTag = msg.appName ? `[${msg.appName}] ` : '';
            const oneLine = latestPcInputText.replace(/\s+/g, ' ').trim();
            pcInputPreview.textContent = oneLine
              ? `🖥️ ${appTag}${oneLine}`
              : `🖥️ ${appTag}电脑输入框为空`;
            loadPcInputBtn.style.display = 'inline-block';

            if (msg.source === 'pull') {
              applyMode('mirror');
              inputBox.value = latestPcInputText;
              lastMirrorSynced = latestPcInputText;
              updateCount();
              inputBox.focus();
              showToast(`已读取电脑框 (${latestPcInputText.length} 字)，可任意改字`);
            } else if (mode === 'mirror' && !isComposing && Date.now() - lastLocalEditAt > 1200) {
              if (inputBox.value !== latestPcInputText) {
                inputBox.value = latestPcInputText;
                lastMirrorSynced = latestPcInputText;
                updateCount();
              }
            }
          }
        } catch {}
      };

      ws.onclose = (ev) => {
        if (ev.code === 4001) {
          setStatus('err', '连接码已失效');
          showToast('连接码已更新，请重新绑定');
          return;
        }
        setStatus('warn', '重连中...');
        setTimeout(connect, 1500);
      };

      ws.onerror = () => {
        try { ws.close(); } catch {}
      };
    }

    setInterval(() => {
      if (ws && ws.readyState === WebSocket.OPEN) {
        ws.send(JSON.stringify({ type: 'ping' }));
      }
    }, 15000);

    function sendPayload(obj) {
      if (!ws || ws.readyState !== WebSocket.OPEN) {
        showToast('未连接到电脑');
        return false;
      }
      ws.send(JSON.stringify(obj));
      return true;
    }

    function addHistory(text) {
      const clean = text.trim();
      if (!clean) return;
      historyList = [clean, ...historyList.filter(x => x !== clean)].slice(0, 8);
      historyBar.innerHTML = '';
      for (const item of historyList) {
        const el = document.createElement('button');
        el.type = 'button';
        el.className = 'chip';
        el.textContent = item;
        el.title = '点击重新上屏';
        el.onclick = () => {
          if (sendPayload({ type: 'text', text: item })) {
            showToast('已重新上屏');
          }
        };
        historyBar.appendChild(el);
      }
    }

    function resetProgress() {
      progressFill.style.transition = 'none';
      progressFill.style.width = '0%';
    }

    function startProgress(ms) {
      resetProgress();
      requestAnimationFrame(() => {
        requestAnimationFrame(() => {
          progressFill.style.transition = `width ${ms}ms linear`;
          progressFill.style.width = '100%';
        });
      });
    }

    function flushSend(autoEnter) {
      clearTimeout(autoTimer);
      clearTimeout(mirrorTimer);
      resetProgress();
      const text = inputBox.value;
      if (!text && mode !== 'mirror') return;

      if (mode === 'mirror') {
        if (sendPayload({ type: 'replace_text', text, autoEnter: autoEnter === true ? true : null })) {
          lastMirrorSynced = text;
          if (autoEnter) {
            addHistory(text);
            inputBox.value = '';
            lastMirrorSynced = '';
            updateCount();
            showToast('已同步并回车');
          } else {
            showToast('已覆盖同步到电脑');
          }
        }
        return;
      }

      if (mode === 'live') {
        const remaining = computeDiff(lastLiveSynced, text);
        if (remaining.backspaces > 0 || remaining.appendText) {
          sendPayload({ type: 'diff', backspaces: remaining.backspaces, text: remaining.appendText });
        }
        if (autoEnter) sendPayload({ type: 'key', action: 'enter' });
        addHistory(text);
        inputBox.value = '';
        lastLiveSynced = '';
        updateCount();
        showToast(autoEnter ? '已同步并回车' : '已同步');
        return;
      }

      if (sendPayload({ type: 'text', text, autoEnter: autoEnter === true ? true : null })) {
        addHistory(text);
        inputBox.value = '';
        lastLiveSynced = '';
        updateCount();
        showToast(autoEnter ? '已上屏并回车' : '已上屏');
      }
    }

    function computeDiff(prev, curr) {
      let i = 0;
      const minLen = Math.min(prev.length, curr.length);
      while (i < minLen && prev[i] === curr[i]) i++;
      return {
        backspaces: prev.length - i,
        appendText: curr.slice(i)
      };
    }

    function syncLiveNow() {
      if (isComposing) return;
      const curr = inputBox.value;
      if (curr === lastLiveSynced) return;
      const { backspaces, appendText } = computeDiff(lastLiveSynced, curr);
      if (sendPayload({ type: 'diff', backspaces, text: appendText })) {
        lastLiveSynced = curr;
      }
    }

    function updateCount() {
      charCount.textContent = `${inputBox.value.length} 字`;
    }

    function syncMirrorNow() {
      if (isComposing) return;
      const curr = inputBox.value;
      if (curr === lastMirrorSynced) return;
      if (sendPayload({ type: 'replace_text', text: curr })) {
        lastMirrorSynced = curr;
      }
    }

    function applyMode(nextMode) {
      mode = nextMode;
      localStorage.setItem('lvi_mode', mode);
      clearTimeout(autoTimer);
      clearTimeout(liveTimer);
      clearTimeout(mirrorTimer);
      resetProgress();
      lastLiveSynced = mode === 'live' ? inputBox.value : '';
      lastMirrorSynced = mode === 'mirror' ? inputBox.value : '';

      document.querySelectorAll('.mode-btn').forEach(b => {
        b.classList.toggle('active', b.dataset.mode === mode);
      });

      if (mode === 'auto') refreshDelayUi();
      else if (mode === 'live') modeHint.textContent = '极速流式同步（45ms 延迟）';
      else if (mode === 'mirror') modeHint.textContent = '镜像编辑：任意移动光标插字/删字都会同步电脑';
      else modeHint.textContent = '手动点击下方按钮上屏到电脑';
      delayBtn.style.display = mode === 'auto' ? 'inline-block' : 'none';
      if (ws && ws.readyState === WebSocket.OPEN) {
        ws.send(JSON.stringify({ type: 'set_mode', mode }));
      }
    }

    document.querySelectorAll('.mode-btn').forEach(btn => {
      btn.addEventListener('click', () => applyMode(btn.dataset.mode));
    });

    inputBox.addEventListener('compositionstart', () => { isComposing = true; });
    inputBox.addEventListener('compositionend', () => {
      isComposing = false;
      handleInput();
    });
    inputBox.addEventListener('input', handleInput);

    function handleInput() {
      lastLocalEditAt = Date.now();
      updateCount();
      if (mode === 'auto') {
        clearTimeout(autoTimer);
        if (!inputBox.value.trim()) {
          resetProgress();
          return;
        }
        startProgress(autoDelayMs);
        autoTimer = setTimeout(() => {
          if (!isComposing && inputBox.value) flushSend(false);
        }, autoDelayMs);
      } else if (mode === 'live') {
        clearTimeout(liveTimer);
        liveTimer = setTimeout(syncLiveNow, 45);
      } else if (mode === 'mirror') {
        clearTimeout(mirrorTimer);
        mirrorTimer = setTimeout(syncMirrorNow, 260);
      }
    }

    document.getElementById('sendBtn').addEventListener('click', () => flushSend(false));
    document.getElementById('sendEnterBtn').addEventListener('click', () => flushSend(true));
    document.getElementById('clearBtn').addEventListener('click', () => {
      clearTimeout(autoTimer);
      clearTimeout(liveTimer);
      resetProgress();
      inputBox.value = '';
      lastLiveSynced = '';
      updateCount();
      inputBox.focus();
    });

    document.querySelectorAll('.key-btn').forEach(btn => {
      btn.addEventListener('click', () => {
        const action = btn.dataset.key;
        if (sendPayload({ type: 'key', action, count: 1 })) {
          if (action === 'enter' && mode === 'live') {
            inputBox.value = '';
            lastLiveSynced = '';
            updateCount();
          }
        }
      });
    });

    async function toggleWakeLock() {
      if (isAndroidApp) {
        nativeKeepScreen = !nativeKeepScreen;
        window.AndroidBridge.setKeepScreenOn(nativeKeepScreen);
        wakeBtn.classList.toggle('on', nativeKeepScreen);
        wakeBtn.textContent = nativeKeepScreen ? '常亮中' : '常亮';
        return;
      }
      if (!('wakeLock' in navigator)) {
        showToast('当前浏览器不支持常亮接口');
        return;
      }
      if (wakeLock) {
        await wakeLock.release();
        wakeLock = null;
        wakeBtn.classList.remove('on');
        wakeBtn.textContent = '常亮';
      } else {
        try {
          wakeLock = await navigator.wakeLock.request('screen');
          wakeBtn.classList.add('on');
          wakeBtn.textContent = '常亮中';
          wakeLock.addEventListener('release', () => {
            wakeLock = null;
            wakeBtn.classList.remove('on');
            wakeBtn.textContent = '常亮';
          });
        } catch {
          showToast('开启常亮失败');
        }
      }
    }

    wakeBtn.addEventListener('click', toggleWakeLock);
    document.addEventListener('visibilitychange', () => {
      if (document.visibilityState === 'visible' && (!ws || ws.readyState === WebSocket.CLOSED)) {
        connect();
      }
    });

    applyMode(mode);
    connect();
  </script>
</body>
</html>
""";
}
