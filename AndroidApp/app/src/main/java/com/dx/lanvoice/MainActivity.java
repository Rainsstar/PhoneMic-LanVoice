package com.dx.lanvoice;

import android.Manifest;
import android.annotation.SuppressLint;
import android.app.Activity;
import android.app.AlertDialog;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.graphics.Color;
import android.graphics.Insets;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
import android.view.Gravity;
import android.view.View;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.view.WindowManager;
import android.webkit.JavascriptInterface;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.Button;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;

import org.json.JSONObject;

import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.net.HttpURLConnection;
import java.net.URL;
import java.util.ArrayList;
import java.util.List;

public class MainActivity extends Activity {

    private static final String PREFS = "lan_voice_prefs";
    private static final String KEY_HOST = "host";
    private static final String KEY_PORT = "port";
    private static final String KEY_TOKEN = "token";
    private static final String KEY_AUTO_SCREENSHOT = "auto_screenshot";
    private static final String KEY_FLOATING_BALL = "floating_ball";
    private static final int REQ_MEDIA_PERMS = 2001;
    private static final int REQ_OVERLAY_PERM = 2002;
    private static final int REQ_MIC_PERM = 2003;

    private final Handler mainHandler = new Handler(Looper.getMainLooper());
    private WebView webView;
    private LinearLayout setupOverlay;
    private TextView setupStatusText;
    private boolean updateDialogShowing = false;

    private ClipboardManager clipboardManager;
    private ClipboardManager.OnPrimaryClipChangedListener clipListener;
    private String lastSyncedPhoneClip = "";
    private long lastSyncedPhoneClipAtMs = 0L;
    private String activeEphemeralPcText = null;
    private long suppressPhoneClipUntilMs = 0L;
    private final Runnable clearEphemeralClipTask = () -> clearEphemeralClipboardIfMatches();

    @SuppressLint("SetJavaScriptEnabled")
    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);

        clipboardManager = (ClipboardManager) getSystemService(Context.CLIPBOARD_SERVICE);
        clipListener = () -> {
            if (hasWindowFocus()) {
                syncPhoneClipboardIfNew(false);
            }
        };

        FrameLayout root = new FrameLayout(this);
        root.setBackgroundColor(Color.parseColor("#0F172A"));
        root.setFitsSystemWindows(true);
        root.setOnApplyWindowInsetsListener((v, insets) -> {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                Insets bars = insets.getInsets(
                        WindowInsets.Type.systemBars()
                                | WindowInsets.Type.displayCutout()
                                | WindowInsets.Type.ime());
                v.setPadding(bars.left, bars.top, bars.right, bars.bottom);
                return WindowInsets.CONSUMED;
            } else {
                v.setPadding(
                        insets.getSystemWindowInsetLeft(),
                        insets.getSystemWindowInsetTop(),
                        insets.getSystemWindowInsetRight(),
                        insets.getSystemWindowInsetBottom());
                return insets.consumeSystemWindowInsets();
            }
        });

        webView = new WebView(this);
        webView.setBackgroundColor(Color.parseColor("#0F172A"));
        WebSettings settings = webView.getSettings();
        settings.setJavaScriptEnabled(true);
        settings.setDomStorageEnabled(true);
        settings.setCacheMode(WebSettings.LOAD_NO_CACHE);
        webView.addJavascriptInterface(new AndroidBridge(), "AndroidBridge");
        webView.setWebViewClient(new WebViewClient() {
            @Override
            public void onPageFinished(WebView view, String url) {
                if (url != null && !url.startsWith("about:")) {
                    setupOverlay.setVisibility(View.GONE);
                }
            }

            @Override
            public void onReceivedError(WebView view, WebResourceRequest request, WebResourceError error) {
                if (request != null && request.isForMainFrame()) {
                    runOnUiThread(() -> showSetupOverlay("无法连接到电脑，请确认电脑端已启动且在同一 Wi-Fi"));
                }
            }
        });

        root.addView(webView, new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MATCH_PARENT,
                FrameLayout.LayoutParams.MATCH_PARENT));

        setupOverlay = buildSetupOverlay();
        root.addView(setupOverlay, new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MATCH_PARENT,
                FrameLayout.LayoutParams.MATCH_PARENT));

        setContentView(root);
        configureSystemBars();
        root.requestApplyInsets();

        if (!handleIncomingIntent(getIntent())) {
            loadSavedServer();
        }

        applyAutoScreenshotPreference();
        applyFloatingBallPreference();
    }

    private void configureSystemBars() {
        try {
            getWindow().setStatusBarColor(Color.parseColor("#0F172A"));
            getWindow().setNavigationBarColor(Color.parseColor("#0F172A"));
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                WindowInsetsController ctrl = getWindow().getInsetsController();
                if (ctrl != null) {
                    ctrl.setSystemBarsAppearance(0,
                            WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS
                                    | WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS);
                }
            }
        } catch (Exception ignored) {
        }
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (webView != null) {
            webView.onResume();
            webView.resumeTimers();
        }
        if (clipboardManager != null && clipListener != null) {
            try {
                clipboardManager.addPrimaryClipChangedListener(clipListener);
            } catch (Exception ignored) {
            }
        }
    }

    @Override
    protected void onPause() {
        super.onPause();
        if (clipboardManager != null && clipListener != null) {
            try {
                clipboardManager.removePrimaryClipChangedListener(clipListener);
            } catch (Exception ignored) {
            }
        }
        // 进入后台暂停 WebView 渲染与 JS 定时器，最大限度省电
        if (webView != null) {
            webView.onPause();
            webView.pauseTimers();
        }
    }

    @Override
    protected void onDestroy() {
        super.onDestroy();
        mainHandler.removeCallbacks(clearEphemeralClipTask);
        if (webView != null) {
            webView.destroy();
        }
    }

    @Override
    public void onWindowFocusChanged(boolean hasFocus) {
        super.onWindowFocusChanged(hasFocus);
        if (!hasFocus) return;

        // 如果之前自动写入了电脑的一次性剪贴板内容，且当前仍是那条内容，则立刻清除并返回；
        // 如果用户在外边复制了新的手机内容，则继续往下把它自动同步到电脑！
        if (activeEphemeralPcText != null && clearEphemeralClipboardIfMatches()) {
            return;
        }

        // 立刻读取并同步手机最新剪贴板（支持文本与图片），并在 200ms / 550ms 补读兜底兼容国产 ROM 剪贴板延迟授权
        syncPhoneClipboardIfNew(false);
        mainHandler.postDelayed(() -> syncPhoneClipboardIfNew(false), 200);
        mainHandler.postDelayed(() -> syncPhoneClipboardIfNew(false), 550);
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        handleIncomingIntent(intent);
    }

    private boolean handleIncomingIntent(Intent intent) {
        if (intent == null) return false;

        if (Intent.ACTION_SEND.equals(intent.getAction())) {
            String type = intent.getType();
            if ("text/plain".equals(type)) {
                String sharedText = intent.getStringExtra(Intent.EXTRA_TEXT);
                if (sharedText != null && !sharedText.isEmpty()) {
                    SyncUploader.uploadClipboardText(this, sharedText, true);
                }
            } else if (type != null && type.startsWith("image/")) {
                Uri imageUri = Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU
                        ? intent.getParcelableExtra(Intent.EXTRA_STREAM, Uri.class)
                        : intent.getParcelableExtra(Intent.EXTRA_STREAM);
                if (imageUri != null) {
                    SyncUploader.uploadImageUri(this, imageUri, true);
                }
            }
            loadSavedServer();
            return true;
        }

        if (intent.getBooleanExtra("start_single", false)) {
            startMicWithAction(MicStreamService.ACTION_START_SINGLE);
            return true;
        }

        if (intent.getBooleanExtra("start_continuous", false)) {
            startMicWithAction(MicStreamService.ACTION_START_CONTINUOUS);
            return true;
        }

        if (intent.getBooleanExtra("toggle_mic", false)) {
            setWirelessMicEnabledInternal(!MicStreamService.isStreaming());
            return true;
        }

        if (intent.getBooleanExtra("from_floating_ball", false)) {
            if (webView != null && (webView.getUrl() == null || webView.getUrl().startsWith("about:"))) {
                loadSavedServer();
            }
            mainHandler.postDelayed(() -> {
                if (webView != null) {
                    webView.evaluateJavascript("if (window.inputBox) { window.inputBox.focus(); }", null);
                }
            }, 300);
            return true;
        }

        return handleDeepLink(intent);
    }

    private void syncPhoneClipboardIfNew(boolean showEmptyToast) {
        if (!SyncUploader.hasServerConfig(this)) return;
        if (System.currentTimeMillis() < suppressPhoneClipUntilMs) return;
        if (clipboardManager == null || !clipboardManager.hasPrimaryClip()) {
            if (showEmptyToast) Toast.makeText(this, "手机剪贴板为空", Toast.LENGTH_SHORT).show();
            return;
        }
        ClipData clip = clipboardManager.getPrimaryClip();
        if (clip == null || clip.getItemCount() == 0) {
            if (showEmptyToast) Toast.makeText(this, "手机剪贴板为空", Toast.LENGTH_SHORT).show();
            return;
        }
        ClipData.Item item = clip.getItemAt(0);
        long now = System.currentTimeMillis();

        // 优先检测手机剪贴板里复制的图片（Uri + image/* MIME）
        Uri clipUri = item.getUri();
        if (clipUri != null) {
            boolean isImage = clip.getDescription() != null && clip.getDescription().hasMimeType("image/*");
            if (!isImage) {
                try {
                    String mime = getContentResolver().getType(clipUri);
                    isImage = mime != null && mime.startsWith("image/");
                } catch (Exception ignored) {
                }
            }
            if (isImage) {
                String uriKey = "img:" + clipUri.toString();
                if (!showEmptyToast && uriKey.equals(lastSyncedPhoneClip) && (now - lastSyncedPhoneClipAtMs) < 5000L) {
                    return;
                }
                lastSyncedPhoneClip = uriKey;
                lastSyncedPhoneClipAtMs = now;
                SyncUploader.uploadImageUri(this, clipUri, true);
                return;
            }
        }

        CharSequence cs = item.coerceToText(this);
        String text = cs != null ? cs.toString() : "";
        if (text.trim().isEmpty()) {
            if (showEmptyToast) Toast.makeText(this, "手机剪贴板为空", Toast.LENGTH_SHORT).show();
            return;
        }
        if (text.equals(activeEphemeralPcText)) return;
        if (!showEmptyToast && text.equals(lastSyncedPhoneClip) && (now - lastSyncedPhoneClipAtMs) < 5000L) return;

        lastSyncedPhoneClip = text;
        lastSyncedPhoneClipAtMs = now;
        SyncUploader.uploadClipboardText(this, text, true);
    }

    private void copyEphemeralPcText(String text) {
        if (clipboardManager == null || text == null || text.isEmpty()) return;
        // 自动写入电脑剪贴板前，先抢先读取并上传手机原本的新剪贴板，避免被覆盖丢失
        if (hasWindowFocus()) {
            syncPhoneClipboardIfNew(false);
        }
        suppressPhoneClipUntilMs = System.currentTimeMillis() + 3000L;
        activeEphemeralPcText = text;
        ClipData clip = ClipData.newPlainText("pc_once", text);
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            android.os.PersistableBundle extras = new android.os.PersistableBundle();
            extras.putBoolean(android.content.ClipDescription.EXTRA_IS_SENSITIVE, true);
            clip.getDescription().setExtras(extras);
        }
        clipboardManager.setPrimaryClip(clip);

        mainHandler.removeCallbacks(clearEphemeralClipTask);
        mainHandler.postDelayed(clearEphemeralClipTask, 30000L);
    }

    private boolean clearEphemeralClipboardIfMatches() {
        mainHandler.removeCallbacks(clearEphemeralClipTask);
        String expected = activeEphemeralPcText;
        activeEphemeralPcText = null;
        if (clipboardManager == null || expected == null) return false;

        try {
            if (clipboardManager.hasPrimaryClip()) {
                ClipData clip = clipboardManager.getPrimaryClip();
                if (clip != null && clip.getItemCount() > 0) {
                    CharSequence cur = clip.getItemAt(0).coerceToText(this);
                    if (cur != null && expected.equals(cur.toString())) {
                        suppressPhoneClipUntilMs = System.currentTimeMillis() + 2000L;
                        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                            clipboardManager.clearPrimaryClip();
                        } else {
                            clipboardManager.setPrimaryClip(ClipData.newPlainText("", ""));
                        }
                        return true;
                    }
                }
            }
        } catch (Exception ignored) {
        }
        return false;
    }

    private boolean isAutoScreenshotPrefOn() {
        return getSharedPreferences(PREFS, MODE_PRIVATE).getBoolean(KEY_AUTO_SCREENSHOT, true);
    }

    private void applyAutoScreenshotPreference() {
        if (!isAutoScreenshotPrefOn()) {
            stopService(new Intent(this, SyncForegroundService.class));
            return;
        }
        if (hasImagePermission()) {
            startScreenshotServiceSafe();
        } else {
            requestScreenshotPermissions();
        }
    }

    private boolean hasImagePermission() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            return checkSelfPermission(Manifest.permission.READ_MEDIA_IMAGES) == PackageManager.PERMISSION_GRANTED;
        }
        return checkSelfPermission(Manifest.permission.READ_EXTERNAL_STORAGE) == PackageManager.PERMISSION_GRANTED;
    }

    private void requestScreenshotPermissions() {
        List<String> perms = new ArrayList<>();
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            if (checkSelfPermission(Manifest.permission.READ_MEDIA_IMAGES) != PackageManager.PERMISSION_GRANTED) {
                perms.add(Manifest.permission.READ_MEDIA_IMAGES);
            }
            if (checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
                perms.add(Manifest.permission.POST_NOTIFICATIONS);
            }
        } else {
            if (checkSelfPermission(Manifest.permission.READ_EXTERNAL_STORAGE) != PackageManager.PERMISSION_GRANTED) {
                perms.add(Manifest.permission.READ_EXTERNAL_STORAGE);
            }
        }
        if (!perms.isEmpty()) {
            requestPermissions(perms.toArray(new String[0]), REQ_MEDIA_PERMS);
        }
    }

    private void startScreenshotServiceSafe() {
        try {
            Intent svc = new Intent(this, SyncForegroundService.class);
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                startForegroundService(svc);
            } else {
                startService(svc);
            }
        } catch (Exception ignored) {
        }
    }

    private void applyFloatingBallPreference() {
        boolean want = FloatingBallService.isEnabledFlag(this);
        if (!want) {
            stopService(new Intent(this, FloatingBallService.class));
            return;
        }
        if (Settings.canDrawOverlays(this)) {
            startService(new Intent(this, FloatingBallService.class));
        }
    }

    private void setFloatingBallEnabledInternal(boolean enable) {
        if (!enable) {
            FloatingBallService.setEnabledFlag(this, false);
            stopService(new Intent(this, FloatingBallService.class));
            Toast.makeText(this, "已关闭悬浮球", Toast.LENGTH_SHORT).show();
            return;
        }
        if (!Settings.canDrawOverlays(this)) {
            FloatingBallService.setEnabledFlag(this, true);
            Toast.makeText(this, "请授予「悬浮窗 / 显示在其他应用上层」权限", Toast.LENGTH_LONG).show();
            Intent intent = new Intent(Settings.ACTION_MANAGE_OVERLAY_PERMISSION, Uri.parse("package:" + getPackageName()));
            startActivityForResult(intent, REQ_OVERLAY_PERM);
            return;
        }
        FloatingBallService.setEnabledFlag(this, true);
        startService(new Intent(this, FloatingBallService.class));
        Toast.makeText(this, "已开启悬浮球（点击即可说话，长按关闭）", Toast.LENGTH_SHORT).show();
    }

    private void startMicWithAction(String action) {
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(new String[]{Manifest.permission.RECORD_AUDIO}, REQ_MIC_PERM);
            return;
        }
        try {
            Intent svc = new Intent(this, MicStreamService.class);
            svc.setAction(action);
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                startForegroundService(svc);
            } else {
                startService(svc);
            }
        } catch (Exception e) {
            Toast.makeText(this, "启动无线麦克风失败：" + e.getMessage(), Toast.LENGTH_SHORT).show();
        }
    }

    private void startWirelessMicServiceSafe() {
        try {
            Intent svc = new Intent(this, MicStreamService.class);
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                startForegroundService(svc);
            } else {
                startService(svc);
            }
        } catch (Exception e) {
            Toast.makeText(this, "启动无线麦克风失败：" + e.getMessage(), Toast.LENGTH_SHORT).show();
        }
    }

    private void setWirelessMicEnabledInternal(boolean enable) {
        if (!enable) {
            stopService(new Intent(this, MicStreamService.class));
            Toast.makeText(this, "已关闭无线麦克风", Toast.LENGTH_SHORT).show();
            return;
        }
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            List<String> perms = new ArrayList<>();
            perms.add(Manifest.permission.RECORD_AUDIO);
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU
                    && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
                perms.add(Manifest.permission.POST_NOTIFICATIONS);
            }
            requestPermissions(perms.toArray(new String[0]), REQ_MIC_PERM);
            return;
        }
        startWirelessMicServiceSafe();
        Toast.makeText(this, "无线麦克风已开启（可在通知栏一键停止）", Toast.LENGTH_SHORT).show();
    }

    @Override
    public void onRequestPermissionsResult(int requestCode, String[] permissions, int[] grantResults) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == REQ_MEDIA_PERMS) {
            if (hasImagePermission() && isAutoScreenshotPrefOn()) {
                startScreenshotServiceSafe();
                Toast.makeText(this, "截屏自动同步已开启", Toast.LENGTH_SHORT).show();
            }
        } else if (requestCode == REQ_MIC_PERM) {
            if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED) {
                startWirelessMicServiceSafe();
                Toast.makeText(this, "无线麦克风已开启（可在通知栏一键停止）", Toast.LENGTH_SHORT).show();
            } else {
                Toast.makeText(this, "需要麦克风权限才能使用无线麦", Toast.LENGTH_SHORT).show();
            }
            if (webView != null) {
                mainHandler.postDelayed(() -> webView.evaluateJavascript("if(window.refreshMicBtnUi) window.refreshMicBtnUi();", null), 200);
            }
        }
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode == REQ_OVERLAY_PERM) {
            if (Settings.canDrawOverlays(this)) {
                FloatingBallService.setEnabledFlag(this, true);
                startService(new Intent(this, FloatingBallService.class));
                Toast.makeText(this, "已开启悬浮球", Toast.LENGTH_SHORT).show();
            } else {
                FloatingBallService.setEnabledFlag(this, false);
            }
        }
    }

    private LinearLayout buildSetupOverlay() {
        LinearLayout box = new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL);
        box.setGravity(Gravity.CENTER);
        box.setBackgroundColor(Color.parseColor("#0F172A"));
        box.setPadding(64, 64, 64, 64);

        TextView title = new TextView(this);
        title.setText("🎙️ 局域网语音输入联动");
        title.setTextColor(Color.WHITE);
        title.setTextSize(22);
        title.setGravity(Gravity.CENTER);
        box.addView(title);

        setupStatusText = new TextView(this);
        setupStatusText.setText("请绑定电脑端连接地址，或使用手机浏览器扫码后点击「一键绑定当前电脑」");
        setupStatusText.setTextColor(Color.parseColor("#94A3B8"));
        setupStatusText.setTextSize(14);
        setupStatusText.setGravity(Gravity.CENTER);
        LinearLayout.LayoutParams statusLp = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        statusLp.topMargin = 24;
        statusLp.bottomMargin = 40;
        box.addView(setupStatusText, statusLp);

        Button configBtn = new Button(this);
        configBtn.setText("绑定 / 粘贴电脑链接");
        configBtn.setAllCaps(false);
        configBtn.setTextColor(Color.WHITE);
        configBtn.setBackgroundColor(Color.parseColor("#2563EB"));
        configBtn.setOnClickListener(v -> showSettingsDialog());
        LinearLayout.LayoutParams btnLp = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        btnLp.bottomMargin = 24;
        box.addView(configBtn, btnLp);

        Button retryBtn = new Button(this);
        retryBtn.setText("重新连接已保存的电脑");
        retryBtn.setAllCaps(false);
        retryBtn.setTextColor(Color.parseColor("#E2E8F0"));
        retryBtn.setBackgroundColor(Color.parseColor("#1E293B"));
        retryBtn.setOnClickListener(v -> loadSavedServer());
        box.addView(retryBtn, btnLp);

        return box;
    }

    private void showSetupOverlay(String msg) {
        setupStatusText.setText(msg);
        setupOverlay.setVisibility(View.VISIBLE);
    }

    private boolean handleDeepLink(Intent intent) {
        if (intent == null || intent.getData() == null) return false;
        Uri uri = intent.getData();
        if (!"lanvoice".equalsIgnoreCase(uri.getScheme())) return false;

        String host = uri.getQueryParameter("host");
        String port = uri.getQueryParameter("port");
        String token = uri.getQueryParameter("token");

        if (host != null && !host.isEmpty() && token != null && !token.isEmpty()) {
            saveServer(host, (port != null && !port.isEmpty()) ? port : "18765", token);
            Toast.makeText(this, "已绑定电脑 " + host, Toast.LENGTH_SHORT).show();
            loadSavedServer();
            return true;
        }
        return false;
    }

    private void saveServer(String host, String port, String token) {
        SharedPreferences sp = getSharedPreferences(PREFS, MODE_PRIVATE);
        sp.edit()
                .putString(KEY_HOST, host.trim())
                .putString(KEY_PORT, port.trim())
                .putString(KEY_TOKEN, token.trim())
                .apply();
        SyncUploader.saveServerConfigFile(this, host, port, token);
    }

    private void loadSavedServer() {
        SharedPreferences sp = getSharedPreferences(PREFS, MODE_PRIVATE);
        String host = sp.getString(KEY_HOST, "");
        String port = sp.getString(KEY_PORT, "18765");
        String token = sp.getString(KEY_TOKEN, "");

        if (host.isEmpty() || token.isEmpty()) {
            showSetupOverlay("尚未绑定电脑，请点击下方按钮粘贴电脑端链接，或扫码打开下载页点击一键绑定。");
            return;
        }

        SyncUploader.saveServerConfigFile(this, host, port, token);

        String url = "http://" + host + ":" + port + "/?token=" + Uri.encode(token);
        setupOverlay.setVisibility(View.GONE);
        webView.loadUrl(url);
    }

    private void showSettingsDialog() {
        SharedPreferences sp = getSharedPreferences(PREFS, MODE_PRIVATE);

        LinearLayout form = new LinearLayout(this);
        form.setOrientation(LinearLayout.VERTICAL);
        form.setPadding(52, 28, 52, 16);

        EditText linkEt = new EditText(this);
        linkEt.setHint("直接粘贴完整链接（自动解析 IP 与连接码）");
        linkEt.setSingleLine(true);
        form.addView(linkEt);

        Button pasteBtn = new Button(this);
        pasteBtn.setText("从剪贴板粘贴链接并解析");
        pasteBtn.setAllCaps(false);
        form.addView(pasteBtn);

        EditText hostEt = new EditText(this);
        hostEt.setHint("电脑局域网 IP（如 192.168.1.105）");
        hostEt.setText(sp.getString(KEY_HOST, ""));
        hostEt.setSingleLine(true);
        form.addView(hostEt);

        EditText portEt = new EditText(this);
        portEt.setHint("端口（默认 18765）");
        portEt.setText(sp.getString(KEY_PORT, "18765"));
        portEt.setSingleLine(true);
        form.addView(portEt);

        EditText tokenEt = new EditText(this);
        tokenEt.setHint("连接码 Token");
        tokenEt.setText(sp.getString(KEY_TOKEN, ""));
        tokenEt.setSingleLine(true);
        form.addView(tokenEt);

        pasteBtn.setOnClickListener(v -> {
            if (clipboardManager != null && clipboardManager.hasPrimaryClip()
                    && clipboardManager.getPrimaryClip() != null
                    && clipboardManager.getPrimaryClip().getItemCount() > 0) {
                CharSequence clip = clipboardManager.getPrimaryClip().getItemAt(0).coerceToText(this);
                String raw = clip != null ? clip.toString().trim() : "";
                linkEt.setText(raw);
                parseUrlIntoFields(raw, hostEt, portEt, tokenEt);
            } else {
                Toast.makeText(this, "剪贴板为空", Toast.LENGTH_SHORT).show();
            }
        });

        new AlertDialog.Builder(this)
                .setTitle("绑定电脑 (v" + getAppVersionName() + ")")
                .setView(form)
                .setPositiveButton("保存并连接", (d, w) -> {
                    String rawLink = linkEt.getText().toString().trim();
                    if (!rawLink.isEmpty() && hostEt.getText().toString().trim().isEmpty()) {
                        parseUrlIntoFields(rawLink, hostEt, portEt, tokenEt);
                    }
                    String h = hostEt.getText().toString().trim();
                    String p = portEt.getText().toString().trim();
                    String t = tokenEt.getText().toString().trim();
                    if (h.isEmpty() || t.isEmpty()) {
                        Toast.makeText(this, "请填写电脑 IP 和连接码", Toast.LENGTH_SHORT).show();
                        return;
                    }
                    saveServer(h, p.isEmpty() ? "18765" : p, t);
                    loadSavedServer();
                })
                .setNeutralButton("检查新版更新", (d, w) -> checkUpdateManually())
                .setNegativeButton("取消", null)
                .show();
    }

    private void parseUrlIntoFields(String raw, EditText hostEt, EditText portEt, EditText tokenEt) {
        try {
            Uri uri = Uri.parse(raw);
            if ("lanvoice".equalsIgnoreCase(uri.getScheme())) {
                String h = uri.getQueryParameter("host");
                String p = uri.getQueryParameter("port");
                String t = uri.getQueryParameter("token");
                if (h != null) hostEt.setText(h);
                if (p != null) portEt.setText(p);
                if (t != null) tokenEt.setText(t);
            } else if (uri.getHost() != null) {
                hostEt.setText(uri.getHost());
                portEt.setText(uri.getPort() > 0 ? String.valueOf(uri.getPort()) : "18765");
                String t = uri.getQueryParameter("token");
                if (t != null) tokenEt.setText(t);
            }
        } catch (Exception ignored) {
        }
    }

    private void checkUpdateManually() {
        SharedPreferences sp = getSharedPreferences(PREFS, MODE_PRIVATE);
        String host = sp.getString(KEY_HOST, "");
        String port = sp.getString(KEY_PORT, "18765");
        String token = sp.getString(KEY_TOKEN, "");
        if (host.isEmpty() || token.isEmpty()) {
            Toast.makeText(this, "请先绑定电脑地址", Toast.LENGTH_SHORT).show();
            return;
        }

        String apiUrl = "http://" + host + ":" + port + "/api/version?token=" + Uri.encode(token);
        String origin = "http://" + host + ":" + port;

        new Thread(() -> {
            try {
                HttpURLConnection conn = (HttpURLConnection) new URL(apiUrl).openConnection();
                conn.setConnectTimeout(4000);
                conn.setReadTimeout(4000);
                if (conn.getResponseCode() != 200) {
                    throw new RuntimeException("HTTP " + conn.getResponseCode());
                }
                StringBuilder sb = new StringBuilder();
                try (BufferedReader br = new BufferedReader(new InputStreamReader(conn.getInputStream()))) {
                    String line;
                    while ((line = br.readLine()) != null) sb.append(line);
                }
                JSONObject obj = new JSONObject(sb.toString());
                if (!obj.optBoolean("available", false)) {
                    runOnUiThread(() -> Toast.makeText(this, "电脑端尚未发布新版 APK", Toast.LENGTH_SHORT).show());
                    return;
                }
                int remoteCode = obj.optInt("versionCode", 0);
                String remoteName = obj.optString("versionName", "");
                String changelog = obj.optString("changelog", "");
                String downloadPath = obj.optString("downloadUrl", "");

                if (remoteCode > getAppVersionCode()) {
                    runOnUiThread(() -> showUpdateDialog(remoteName, changelog, origin + downloadPath));
                } else {
                    runOnUiThread(() -> Toast.makeText(this, "当前已是最新版 (v" + getAppVersionName() + ")", Toast.LENGTH_SHORT).show());
                }
            } catch (Exception e) {
                runOnUiThread(() -> Toast.makeText(this, "检查更新失败：" + e.getMessage(), Toast.LENGTH_SHORT).show());
            }
        }).start();
    }

    private void showUpdateDialog(String versionName, String changelog, String fullDownloadUrl) {
        if (updateDialogShowing || isFinishing()) return;
        updateDialogShowing = true;

        new AlertDialog.Builder(this)
                .setTitle("发现新版本 v" + versionName)
                .setMessage(changelog)
                .setPositiveButton("立即更新", (d, w) -> {
                    updateDialogShowing = false;
                    AppUpdater.downloadAndInstall(this, fullDownloadUrl, versionName);
                })
                .setNegativeButton("稍后", (d, w) -> updateDialogShowing = false)
                .setOnCancelListener(d -> updateDialogShowing = false)
                .show();
    }

    private int getAppVersionCode() {
        try {
            PackageInfo pi = getPackageManager().getPackageInfo(getPackageName(), 0);
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                return (int) pi.getLongVersionCode();
            }
            return pi.versionCode;
        } catch (Exception e) {
            return 1;
        }
    }

    private String getAppVersionName() {
        try {
            PackageInfo pi = getPackageManager().getPackageInfo(getPackageName(), 0);
            return pi.versionName != null ? pi.versionName : "1.1.0";
        } catch (Exception e) {
            return "1.1.0";
        }
    }

    private final class AndroidBridge {
        @JavascriptInterface
        public int getVersionCode() {
            return getAppVersionCode();
        }

        @JavascriptInterface
        public void setKeepScreenOn(boolean enable) {
            runOnUiThread(() -> {
                if (enable) {
                    getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
                } else {
                    getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
                }
            });
        }

        @JavascriptInterface
        public void openSettings() {
            runOnUiThread(MainActivity.this::showSettingsDialog);
        }

        @JavascriptInterface
        public void promptUpdate(String versionName, String changelog, String fullDownloadUrl) {
            runOnUiThread(() -> showUpdateDialog(versionName, changelog, fullDownloadUrl));
        }

        @JavascriptInterface
        public void startUpdate(String fullDownloadUrl, String versionName) {
            runOnUiThread(() -> AppUpdater.downloadAndInstall(MainActivity.this, fullDownloadUrl, versionName));
        }

        @JavascriptInterface
        public void syncClipboardNow() {
            runOnUiThread(() -> syncPhoneClipboardIfNew(true));
        }

        @JavascriptInterface
        public void syncLatestScreenshotNow() {
            runOnUiThread(() -> {
                if (!hasImagePermission()) {
                    requestScreenshotPermissions();
                    Toast.makeText(MainActivity.this, "请授予相册图片权限后再点一次", Toast.LENGTH_SHORT).show();
                    return;
                }
                SyncUploader.checkAndUploadLatestScreenshot(MainActivity.this, false, true);
            });
        }

        @JavascriptInterface
        public boolean isAutoScreenshotEnabled() {
            return isAutoScreenshotPrefOn() && hasImagePermission();
        }

        @JavascriptInterface
        public void setAutoScreenshotEnabled(boolean enable) {
            runOnUiThread(() -> {
                getSharedPreferences(PREFS, MODE_PRIVATE).edit().putBoolean(KEY_AUTO_SCREENSHOT, enable).apply();
                applyAutoScreenshotPreference();
                Toast.makeText(MainActivity.this, enable ? "已开启截屏自动同步" : "已关闭截屏自动同步（更省电）", Toast.LENGTH_SHORT).show();
            });
        }

        @JavascriptInterface
        public void copyEphemeralText(String text) {
            runOnUiThread(() -> copyEphemeralPcText(text));
        }

        @JavascriptInterface
        public boolean isFloatingBallEnabled() {
            return FloatingBallService.isEnabledFlag(MainActivity.this);
        }

        @JavascriptInterface
        public void setFloatingBallEnabled(boolean enable) {
            runOnUiThread(() -> setFloatingBallEnabledInternal(enable));
        }

        @JavascriptInterface
        public void enterFloatOnlyPowerSave() {
            runOnUiThread(() -> {
                if (!Settings.canDrawOverlays(MainActivity.this)) {
                    FloatingBallService.setEnabledFlag(MainActivity.this, true);
                    Toast.makeText(MainActivity.this, "请先授予「悬浮窗」权限，再点一次极省电模式", Toast.LENGTH_LONG).show();
                    Intent intent = new Intent(Settings.ACTION_MANAGE_OVERLAY_PERMISSION, Uri.parse("package:" + getPackageName()));
                    startActivityForResult(intent, REQ_OVERLAY_PERM);
                    return;
                }
                // 1. 关闭截屏自动同步前台服务（消除第二个常驻服务与相册监听）
                getSharedPreferences(PREFS, MODE_PRIVATE).edit().putBoolean(KEY_AUTO_SCREENSHOT, false).apply();
                stopService(new Intent(MainActivity.this, SyncForegroundService.class));
                // 2. 确保仅保留零轮询 :float 悬浮球进程
                FloatingBallService.setEnabledFlag(MainActivity.this, true);
                startService(new Intent(MainActivity.this, FloatingBallService.class));
                // 3. 主动断开并退出主界面，释放 WebView/Chromium 渲染进程与 WebSocket
                Toast.makeText(MainActivity.this, "已切到纯悬浮球极省电模式（已关闭截图监控与主界面）", Toast.LENGTH_SHORT).show();
                try {
                    if (webView != null) {
                        webView.stopLoading();
                        webView.loadUrl("about:blank");
                    }
                } catch (Exception ignored) {
                }
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.LOLLIPOP) {
                    finishAndRemoveTask();
                } else {
                    finish();
                }
            });
        }

        @JavascriptInterface
        public boolean isWirelessMicEnabled() {
            return MicStreamService.isStreaming();
        }

        @JavascriptInterface
        public void setWirelessMicEnabled(boolean enable) {
            runOnUiThread(() -> setWirelessMicEnabledInternal(enable));
        }

        @JavascriptInterface
        public void setWirelessMicMuted(boolean muted) {
            runOnUiThread(() -> MicStreamService.setMuted(muted));
        }

        @JavascriptInterface
        public boolean isWirelessMicEcoMode() {
            return MicStreamService.isEcoModePref(MainActivity.this);
        }

        @JavascriptInterface
        public void setWirelessMicEcoMode(boolean eco) {
            runOnUiThread(() -> {
                MicStreamService.setEcoModePref(MainActivity.this, eco);
                boolean wasStreaming = MicStreamService.isStreaming();
                if (wasStreaming) {
                    stopService(new Intent(MainActivity.this, MicStreamService.class));
                    mainHandler.postDelayed(() -> {
                        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED) {
                            startWirelessMicServiceSafe();
                        }
                    }, 350);
                }
                Toast.makeText(
                        MainActivity.this,
                        eco ? "已切到省电对话档（16kHz · 安静自动停发包）" : "已切到极低延迟档（48kHz · 连续发包）",
                        Toast.LENGTH_SHORT).show();
            });
        }

        @JavascriptInterface
        public String getWirelessMicStatus() {
            try {
                JSONObject obj = new JSONObject();
                obj.put("streaming", MicStreamService.isStreaming());
                obj.put("muted", MicStreamService.isMuted());
                obj.put("sleeping", MicStreamService.isSleepingSilence());
                obj.put("hostSleep", MicStreamService.isHostFocusedSleep());
                obj.put("ecoMode", MicStreamService.isEcoModePref(MainActivity.this));
                obj.put("level", MicStreamService.getCurrentLevel());
                obj.put("error", MicStreamService.getLastError());
                obj.put("hasPerm", checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED);
                return obj.toString();
            } catch (Exception e) {
                return "{}";
            }
        }
    }
}
