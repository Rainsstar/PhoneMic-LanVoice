package com.dx.lanvoice;

import android.app.Service;
import android.content.BroadcastReceiver;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.SharedPreferences;
import android.graphics.Color;
import android.graphics.PixelFormat;
import android.graphics.drawable.GradientDrawable;
import android.os.Build;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.provider.Settings;
import android.text.Editable;
import android.text.TextWatcher;
import android.util.DisplayMetrics;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.View;
import android.view.WindowManager;
import android.view.inputmethod.BaseInputConnection;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputMethodManager;
import android.widget.Button;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;

public class FloatingBallService extends Service {

    public static final String ACTION_SHOW_PANEL = "com.dx.lanvoice.ACTION_SHOW_PANEL";
    /** true = 悬浮球仅做无线麦「启动/暂停」直控按钮；旧输入面板等逻辑完整保留在后台不删除，改回 false 即可恢复 */
    private static final boolean SIMPLE_MIC_TOGGLE_ONLY = true;
    private static final String FLAG_FILE = "float_enabled.flag";
    private static final String PREFS = "lan_voice_prefs";
    private static final String KEY_FLOAT_DELAY = "float_auto_delay_ms_v4";
    // 0 表示仅手动发送；20ms 为定稿瞬发
    private static final long[] DELAY_OPTIONS = new long[]{20L, 50L, 150L, 0L};

    private final Handler handler = new Handler(Looper.getMainLooper());
    private WindowManager windowManager;
    private View ballView;
    private WindowManager.LayoutParams ballParams;

    private View panelView;
    private EditText floatingInput;
    private TextView statusHint;
    private TextView delayToggleBtn;
    private Button micTogglePanelBtn;
    private boolean panelShowing = false;
    private boolean clearingInput = false;
    private long autoSendDelayMs = 20L;
    private String lastFloatingSyncedClip = "";
    private long lastFloatingSyncedClipAtMs = 0L;
    private long lastBallTapAtMs = 0L;
    private String lastAppliedMicState = "";
    private final Runnable singleTapOpenTask = () -> {
        if (SIMPLE_MIC_TOGGLE_ONLY) {
            onBallSingleTapMic();
        } else {
            toggleInputPanel();
        }
    };
    private boolean micStateReceiverRegistered = false;
    /** 事件驱动监听无线麦状态与亮屏，彻底取消 700ms 定时轮询（息屏零唤醒） */
    private final BroadcastReceiver micStateReceiver = new BroadcastReceiver() {
        @Override
        public void onReceive(Context context, Intent intent) {
            if (intent == null) return;
            String action = intent.getAction();
            if (MicStreamService.ACTION_MIC_STATE_CHANGED.equals(action)) {
                String st = intent.getStringExtra("state");
                handler.post(() -> refreshFloatingMicVisual(st));
            } else if (Intent.ACTION_SCREEN_ON.equals(action)) {
                handler.post(() -> refreshFloatingMicVisual(null));
            }
        }
    };

    private final Runnable autoSendTask = new Runnable() {
        @Override
        public void run() {
            if (!panelShowing || floatingInput == null) return;
            Editable ed = floatingInput.getText();
            if (ed == null || ed.toString().trim().isEmpty()) return;

            // 关键防护：输入法仍在语音识别/拼音组词（composing 状态）时等待定稿，定稿后 20ms 瞬发
            if (BaseInputConnection.getComposingSpanStart(ed) != -1) {
                handler.postDelayed(this, 30L);
                return;
            }
            sendCurrentInput(null);
        }
    };

    public static boolean isEnabledFlag(Context ctx) {
        return new java.io.File(ctx.getFilesDir(), FLAG_FILE).exists();
    }

    public static void setEnabledFlag(Context ctx, boolean enabled) {
        java.io.File f = new java.io.File(ctx.getFilesDir(), FLAG_FILE);
        try {
            if (enabled) {
                if (!f.exists()) f.createNewFile();
            } else {
                if (f.exists()) f.delete();
            }
        } catch (Exception ignored) {
        }
    }

    @Override
    public void onCreate() {
        super.onCreate();
        if (!Settings.canDrawOverlays(this)) {
            setEnabledFlag(this, false);
            stopSelf();
            return;
        }

        windowManager = (WindowManager) getSystemService(WINDOW_SERVICE);
        if (windowManager == null) {
            setEnabledFlag(this, false);
            stopSelf();
            return;
        }

        autoSendDelayMs = getSharedPreferences(PREFS, MODE_PRIVATE).getLong(KEY_FLOAT_DELAY, 20L);
        createFloatingBall();
        setEnabledFlag(this, true);
        registerMicStateReceiverSafe();
        refreshFloatingMicVisual(null);
    }

    private void registerMicStateReceiverSafe() {
        if (micStateReceiverRegistered) return;
        try {
            IntentFilter filter = new IntentFilter();
            filter.addAction(MicStreamService.ACTION_MIC_STATE_CHANGED);
            filter.addAction(Intent.ACTION_SCREEN_ON);
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                registerReceiver(micStateReceiver, filter, Context.RECEIVER_NOT_EXPORTED);
            } else {
                registerReceiver(micStateReceiver, filter);
            }
            micStateReceiverRegistered = true;
        } catch (Exception ignored) {
        }
    }

    private void unregisterMicStateReceiverSafe() {
        if (!micStateReceiverRegistered) return;
        try {
            unregisterReceiver(micStateReceiver);
        } catch (Exception ignored) {
        }
        micStateReceiverRegistered = false;
    }

    private void createFloatingBall() {
        int sizePx = dp(60);
        TextView btn = new TextView(this);
        btn.setText("🎙️");
        btn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 24);
        btn.setGravity(Gravity.CENTER);
        btn.setTextColor(Color.WHITE);
        btn.setElevation(dp(6));

        GradientDrawable bg = new GradientDrawable(
                GradientDrawable.Orientation.TL_BR,
                new int[]{Color.parseColor("#2563EB"), Color.parseColor("#06B6D4")}
        );
        bg.setShape(GradientDrawable.OVAL);
        bg.setStroke(dp(2), Color.argb(190, 255, 255, 255));
        btn.setBackground(bg);

        int overlayType = Build.VERSION.SDK_INT >= Build.VERSION_CODES.O
                ? WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY
                : WindowManager.LayoutParams.TYPE_PHONE;

        ballParams = new WindowManager.LayoutParams(
                sizePx,
                sizePx,
                overlayType,
                WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE
                        | WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN,
                PixelFormat.TRANSLUCENT
        );
        ballParams.gravity = Gravity.TOP | Gravity.START;
        DisplayMetrics dm = getResources().getDisplayMetrics();
        ballParams.x = dm.widthPixels - sizePx - dp(10);
        ballParams.y = dm.heightPixels / 2;

        btn.setOnTouchListener(new View.OnTouchListener() {
            private int startX, startY;
            private float downRawX, downRawY;
            private long downTime;
            private boolean moved;

            @Override
            public boolean onTouch(View v, MotionEvent event) {
                switch (event.getAction()) {
                    case MotionEvent.ACTION_DOWN:
                        startX = ballParams.x;
                        startY = ballParams.y;
                        downRawX = event.getRawX();
                        downRawY = event.getRawY();
                        downTime = System.currentTimeMillis();
                        moved = false;
                        v.setAlpha(0.85f);
                        return true;

                    case MotionEvent.ACTION_MOVE:
                        int dx = (int) (event.getRawX() - downRawX);
                        int dy = (int) (event.getRawY() - downRawY);
                        if (Math.abs(dx) > dp(5) || Math.abs(dy) > dp(5)) {
                            moved = true;
                        }
                        int screenH = getResources().getDisplayMetrics().heightPixels;
                        int minY = dp(44);
                        int maxY = Math.max(minY, screenH - sizePx - dp(56));
                        ballParams.x = startX + dx;
                        ballParams.y = Math.max(minY, Math.min(maxY, startY + dy));
                        windowManager.updateViewLayout(v, ballParams);
                        return true;

                    case MotionEvent.ACTION_UP:
                        v.setAlpha(1.0f);
                        long elapsed = System.currentTimeMillis() - downTime;
                        if (!moved) {
                            if (elapsed >= 700) {
                                handler.removeCallbacks(singleTapOpenTask);
                                Toast.makeText(FloatingBallService.this, "已关闭悬浮球", Toast.LENGTH_SHORT).show();
                                setEnabledFlag(FloatingBallService.this, false);
                                stopSelf();
                            } else {
                                long now = System.currentTimeMillis();
                                if (now - lastBallTapAtMs < 260L) {
                                    lastBallTapAtMs = 0L;
                                    handler.removeCallbacks(singleTapOpenTask);
                                    if (SIMPLE_MIC_TOGGLE_ONLY) {
                                        onBallDoubleTapMic();
                                    } else {
                                        toggleWirelessMicFromFloat();
                                    }
                                } else {
                                    lastBallTapAtMs = now;
                                    handler.removeCallbacks(singleTapOpenTask);
                                    handler.postDelayed(singleTapOpenTask, 260L);
                                }
                            }
                        } else {
                            DisplayMetrics curDm = getResources().getDisplayMetrics();
                            int screenW = curDm.widthPixels;
                            int minY2 = dp(44);
                            int maxY2 = Math.max(minY2, curDm.heightPixels - sizePx - dp(56));
                            ballParams.x = (ballParams.x + v.getWidth() / 2 < screenW / 2)
                                    ? dp(8)
                                    : screenW - v.getWidth() - dp(8);
                            ballParams.y = Math.max(minY2, Math.min(maxY2, ballParams.y));
                            windowManager.updateViewLayout(v, ballParams);
                        }
                        return true;
                }
                return false;
            }
        });

        ballView = btn;
        windowManager.addView(ballView, ballParams);
    }

    private void toggleInputPanel() {
        if (panelShowing) {
            hideInputPanel();
        } else {
            showInputPanel();
        }
    }

    private void showInputPanel() {
        if (panelShowing || windowManager == null) return;

        LinearLayout container = new LinearLayout(this) {
            @Override
            public boolean dispatchKeyEvent(KeyEvent event) {
                if (event.getKeyCode() == KeyEvent.KEYCODE_BACK && event.getAction() == KeyEvent.ACTION_UP) {
                    hideInputPanel();
                    return true;
                }
                return super.dispatchKeyEvent(event);
            }
        };
        container.setOrientation(LinearLayout.VERTICAL);
        container.setPadding(dp(12), dp(10), dp(12), dp(10));
        GradientDrawable cardBg = new GradientDrawable();
        cardBg.setColor(Color.parseColor("#F20F172A"));
        cardBg.setCornerRadius(dp(16));
        cardBg.setStroke(dp(1), Color.parseColor("#38BDF8"));
        container.setBackground(cardBg);

        // 顶部栏
        LinearLayout header = new LinearLayout(this);
        header.setOrientation(LinearLayout.HORIZONTAL);
        header.setGravity(Gravity.CENTER_VERTICAL);

        statusHint = new TextView(this);
        statusHint.setTextColor(Color.parseColor("#E2E8F0"));
        statusHint.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12);
        LinearLayout.LayoutParams titleLp = new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f);
        header.addView(statusHint, titleLp);

        delayToggleBtn = makeSmallHeaderBtn("", "#1E3A8A", v -> cycleAutoDelay());
        header.addView(delayToggleBtn);
        header.addView(makeSmallHeaderBtn("📋", "#334155", v -> syncClipboardFromFloating()));
        header.addView(makeSmallHeaderBtn("完整版", "#334155", v -> {
            hideInputPanel();
            openFullApp();
        }));
        header.addView(makeSmallHeaderBtn("✕", "#475569", v -> hideInputPanel()));
        container.addView(header);
        refreshDelayLabel();
        refreshFloatingMicVisual();

        // 点击悬浮框外部任意空白区域，立刻自动收起悬浮框
        container.setOnTouchListener((v, event) -> {
            if (event.getAction() == MotionEvent.ACTION_OUTSIDE) {
                hideInputPanel();
                return true;
            }
            return false;
        });

        // 输入框（弹出即自动聚焦拉起输入法；拦截返回键/侧滑返回一键收起悬浮框与键盘）
        floatingInput = new EditText(this) {
            @Override
            public boolean onKeyPreIme(int keyCode, KeyEvent event) {
                if (keyCode == KeyEvent.KEYCODE_BACK && event.getAction() == KeyEvent.ACTION_UP) {
                    hideInputPanel();
                    return true;
                }
                return super.onKeyPreIme(keyCode, event);
            }
        };
        floatingInput.setHint("点输入法麦克风说话，识别完成后自动上屏...");
        floatingInput.setHintTextColor(Color.parseColor("#64748B"));
        floatingInput.setTextColor(Color.WHITE);
        floatingInput.setTextSize(TypedValue.COMPLEX_UNIT_SP, 16);
        floatingInput.setMinLines(2);
        floatingInput.setMaxLines(4);
        floatingInput.setGravity(Gravity.TOP | Gravity.START);
        floatingInput.setImeOptions(EditorInfo.IME_ACTION_SEND);
        floatingInput.setPadding(dp(10), dp(8), dp(10), dp(8));
        GradientDrawable inputBg = new GradientDrawable();
        inputBg.setColor(Color.parseColor("#1E293B"));
        inputBg.setCornerRadius(dp(10));
        inputBg.setStroke(dp(1), Color.parseColor("#334155"));
        floatingInput.setBackground(inputBg);

        LinearLayout.LayoutParams inputLp = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        inputLp.topMargin = dp(8);
        inputLp.bottomMargin = dp(8);
        container.addView(floatingInput, inputLp);

        floatingInput.setOnEditorActionListener((v, actionId, event) -> {
            if (actionId == EditorInfo.IME_ACTION_SEND || actionId == EditorInfo.IME_ACTION_DONE) {
                sendCurrentInput(false);
                return true;
            }
            return false;
        });

        floatingInput.addTextChangedListener(new TextWatcher() {
            @Override
            public void beforeTextChanged(CharSequence s, int start, int count, int after) {}

            @Override
            public void onTextChanged(CharSequence s, int start, int before, int count) {}

            @Override
            public void afterTextChanged(Editable s) {
                if (clearingInput) return;
                handler.removeCallbacks(autoSendTask);
                if (autoSendDelayMs <= 0L) return;
                if (s == null || s.toString().trim().isEmpty()) return;

                // 输入法仍在语音识别/组词中（未定稿）：挂上 30ms 轻轮询，一旦定稿去掉 composing span 立刻瞬发
                if (BaseInputConnection.getComposingSpanStart(s) != -1) {
                    if (statusHint != null) {
                        statusHint.setText("🎙️ 正在语音识别中...");
                    }
                    handler.postDelayed(autoSendTask, 30L);
                    return;
                }

                if (statusHint != null) {
                    statusHint.setText("🎙️ 定稿后 " + formatDelay(autoSendDelayMs) + " 瞬发上屏");
                }
                handler.postDelayed(autoSendTask, autoSendDelayMs);
            }
        });

        // 底部操作按钮行
        LinearLayout actions = new LinearLayout(this);
        actions.setOrientation(LinearLayout.HORIZONTAL);
        actions.addView(makeActionBtn("立即上屏", "#2563EB", v -> sendCurrentInput(false)));
        actions.addView(makeActionBtn("上屏并回车 ↵", "#10B981", v -> sendCurrentInput(true)));
        actions.addView(makeActionBtn("清空", "#334155", v -> clearInputCleanly(true)));
        container.addView(actions);

        // 无线麦克风大号快捷开关按钮（方便单手点击）
        micTogglePanelBtn = new Button(this);
        micTogglePanelBtn.setAllCaps(false);
        micTogglePanelBtn.setTextColor(Color.WHITE);
        micTogglePanelBtn.setTextSize(TypedValue.COMPLEX_UNIT_SP, 15);
        micTogglePanelBtn.setTypeface(null, android.graphics.Typeface.BOLD);
        micTogglePanelBtn.setMinimumHeight(dp(48));
        micTogglePanelBtn.setMinHeight(dp(48));
        micTogglePanelBtn.setPadding(dp(12), dp(10), dp(12), dp(10));
        micTogglePanelBtn.setOnClickListener(v -> toggleWirelessMicFromFloat());
        LinearLayout.LayoutParams micLp = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        micLp.topMargin = dp(8);
        container.addView(micTogglePanelBtn, micLp);
        refreshFloatingMicVisual();

        int overlayType = Build.VERSION.SDK_INT >= Build.VERSION_CODES.O
                ? WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY
                : WindowManager.LayoutParams.TYPE_PHONE;

        DisplayMetrics dm = getResources().getDisplayMetrics();
        int panelWidth = dm.widthPixels - dp(24);

        WindowManager.LayoutParams params = new WindowManager.LayoutParams(
                panelWidth,
                WindowManager.LayoutParams.WRAP_CONTENT,
                overlayType,
                WindowManager.LayoutParams.FLAG_WATCH_OUTSIDE_TOUCH
                        | WindowManager.LayoutParams.FLAG_NOT_TOUCH_MODAL,
                PixelFormat.TRANSLUCENT
        );
        params.gravity = Gravity.TOP | Gravity.CENTER_HORIZONTAL;
        params.y = dp(72);
        params.softInputMode = WindowManager.LayoutParams.SOFT_INPUT_STATE_ALWAYS_VISIBLE
                | WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE;

        panelView = container;
        if (ballView != null) ballView.setVisibility(View.GONE);
        windowManager.addView(panelView, params);
        panelShowing = true;

        // 立刻聚焦输入框并拉起手机输入法
        floatingInput.requestFocus();
        handler.postDelayed(() -> {
            if (floatingInput != null) {
                floatingInput.requestFocus();
                InputMethodManager imm = (InputMethodManager) getSystemService(Context.INPUT_METHOD_SERVICE);
                if (imm != null) {
                    imm.showSoftInput(floatingInput, InputMethodManager.SHOW_IMPLICIT);
                }
            }
        }, 30);
        // 点开悬浮球获得焦点时，也自动同步手机刚复制的文字或图片到电脑临时剪贴板
        handler.postDelayed(() -> syncClipboardFromFloatingAuto(false), 120);
        handler.postDelayed(() -> syncClipboardFromFloatingAuto(false), 450);
    }

    private void cycleAutoDelay() {
        int idx = 0;
        for (int i = 0; i < DELAY_OPTIONS.length; i++) {
            if (DELAY_OPTIONS[i] == autoSendDelayMs) {
                idx = i;
                break;
            }
        }
        autoSendDelayMs = DELAY_OPTIONS[(idx + 1) % DELAY_OPTIONS.length];
        SharedPreferences sp = getSharedPreferences(PREFS, MODE_PRIVATE);
        sp.edit().putLong(KEY_FLOAT_DELAY, autoSendDelayMs).apply();
        handler.removeCallbacks(autoSendTask);
        refreshDelayLabel();
        Toast.makeText(this, autoSendDelayMs > 0 ? "自动上屏停顿：" + formatDelay(autoSendDelayMs) : "已切为手动发送（说完点立即上屏）", Toast.LENGTH_SHORT).show();
    }

    private void refreshDelayLabel() {
        if (delayToggleBtn != null) {
            delayToggleBtn.setText(autoSendDelayMs > 0 ? "极速:" + formatDelay(autoSendDelayMs) : "仅手动");
        }
        if (statusHint != null) {
            statusHint.setText(autoSendDelayMs > 0
                    ? "🎙️ 语音直输（定稿后 " + formatDelay(autoSendDelayMs) + " 瞬发上屏）"
                    : "🎙️ 语音直输（手动点击上屏）");
        }
    }

    private String formatDelay(long ms) {
        return ms < 1000 ? (ms + "ms") : String.format(java.util.Locale.US, "%.1fs", ms / 1000.0);
    }

    private void clearInputCleanly(boolean resetIme) {
        handler.removeCallbacks(autoSendTask);
        if (floatingInput == null) return;
        clearingInput = true;
        floatingInput.setText("");
        clearingInput = false;
        // 仅在手动清空时重置输入法，避免连续语音听写时每次上屏都强制打断麦克风
        if (resetIme) {
            InputMethodManager imm = (InputMethodManager) getSystemService(Context.INPUT_METHOD_SERVICE);
            if (imm != null) {
                imm.restartInput(floatingInput);
            }
        }
    }

    private void hideInputPanel() {
        handler.removeCallbacks(autoSendTask);
        if (!panelShowing) return;
        panelShowing = false;

        if (floatingInput != null) {
            InputMethodManager imm = (InputMethodManager) getSystemService(Context.INPUT_METHOD_SERVICE);
            if (imm != null) {
                imm.hideSoftInputFromWindow(floatingInput.getWindowToken(), 0);
            }
        }
        if (windowManager != null && panelView != null) {
            try {
                windowManager.removeView(panelView);
            } catch (Exception ignored) {
            }
        }
        panelView = null;
        floatingInput = null;
        statusHint = null;
        delayToggleBtn = null;
        micTogglePanelBtn = null;
        if (ballView != null) ballView.setVisibility(View.VISIBLE);
        refreshFloatingMicVisual();
    }

    private void onBallSingleTapMic() {
        String state = MicStreamService.readCrossProcessState(this);
        if ("off".equals(state)) {
            startMicActionFromFloat(MicStreamService.ACTION_START_SINGLE, "start_single",
                    "单次说话已开始（停顿自动暂停，再点即停）");
        } else if (state.startsWith("single_")) {
            stopMicFromFloat("已暂停单次说话");
        } else {
            // 持续监听模式下误单击不打断，提示双击暂停
            Toast.makeText(this, "持续监听中（双击悬浮球暂停）", Toast.LENGTH_SHORT).show();
        }
    }

    private void onBallDoubleTapMic() {
        String state = MicStreamService.readCrossProcessState(this);
        if (state.startsWith("cont_") || "host_sleep".equals(state) || "muted".equals(state) || "streaming".equals(state) || "standby".equals(state)) {
            stopMicFromFloat("已暂停持续监听");
        } else {
            startMicActionFromFloat(MicStreamService.ACTION_START_CONTINUOUS, "start_continuous",
                    "已开启持续监听对话（移出输入框自动休眠，再双击暂停）");
        }
    }

    private void stopMicFromFloat(String toastMsg) {
        try {
            Intent stop = new Intent(this, MicStreamService.class);
            stop.setAction(MicStreamService.ACTION_STOP);
            startService(stop);
        } catch (Exception e) {
            try {
                stopService(new Intent(this, MicStreamService.class));
            } catch (Exception ignored) {
            }
        }
        Toast.makeText(this, toastMsg, Toast.LENGTH_SHORT).show();
        handler.postDelayed(this::refreshFloatingMicVisual, 250L);
    }

    private void startMicActionFromFloat(String serviceAction, String fallbackExtra, String toastMsg) {
        if (checkSelfPermission(android.Manifest.permission.RECORD_AUDIO) != android.content.pm.PackageManager.PERMISSION_GRANTED) {
            Toast.makeText(this, "请先授予麦克风权限", Toast.LENGTH_SHORT).show();
            Intent open = new Intent(this, MainActivity.class);
            open.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_SINGLE_TOP | Intent.FLAG_ACTIVITY_CLEAR_TOP);
            open.putExtra(fallbackExtra, true);
            startActivity(open);
            return;
        }
        try {
            Intent svc = new Intent(this, MicStreamService.class);
            svc.setAction(serviceAction);
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                startForegroundService(svc);
            } else {
                startService(svc);
            }
            Toast.makeText(this, toastMsg, Toast.LENGTH_SHORT).show();
        } catch (Exception e) {
            Intent open = new Intent(this, MainActivity.class);
            open.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_SINGLE_TOP | Intent.FLAG_ACTIVITY_CLEAR_TOP);
            open.putExtra(fallbackExtra, true);
            startActivity(open);
        }
        handler.postDelayed(this::refreshFloatingMicVisual, 300L);
    }

    private void toggleWirelessMicFromFloat() {
        String curState = MicStreamService.readCrossProcessState(this);
        if (!"off".equals(curState)) {
            stopMicFromFloat("已暂停无线麦（省电待机）");
            return;
        }
        boolean eco = MicStreamService.isEcoModePref(this);
        startMicActionFromFloat(MicStreamService.ACTION_START_CONTINUOUS, "start_continuous",
                eco ? "已启动无线麦（省电档 · 再双击暂停）" : "已启动无线麦（极低延迟档 · 再双击暂停）");
    }

    private void refreshFloatingMicVisual() {
        refreshFloatingMicVisual(null);
    }

    private void refreshFloatingMicVisual(String knownState) {
        String state = (knownState != null && !knownState.isEmpty())
                ? knownState
                : MicStreamService.readCrossProcessState(this);
        if (state.equals(lastAppliedMicState) && micTogglePanelBtn == null) {
            return;
        }
        boolean ballNeedsUpdate = !state.equals(lastAppliedMicState);
        lastAppliedMicState = state;
        if (ballNeedsUpdate && ballView instanceof TextView tv) {
            int c1;
            int c2;
            String glyph;
            if ("single_wait".equals(state) || "single_active".equals(state)) {
                c1 = Color.parseColor("#EA580C");
                c2 = Color.parseColor("#F59E0B");
                glyph = "●";
            } else if ("host_sleep".equals(state)) {
                c1 = Color.parseColor("#334155");
                c2 = Color.parseColor("#475569");
                glyph = "💤";
            } else if ("cont_streaming".equals(state) || "streaming".equals(state)) {
                c1 = Color.parseColor("#DC2626");
                c2 = Color.parseColor("#9333EA");
                glyph = "∞";
            } else if ("cont_standby".equals(state) || "standby".equals(state)) {
                c1 = Color.parseColor("#059669");
                c2 = Color.parseColor("#06B6D4");
                glyph = "∞";
            } else if ("muted".equals(state)) {
                c1 = Color.parseColor("#B45309");
                c2 = Color.parseColor("#D97706");
                glyph = "🔇";
            } else {
                c1 = Color.parseColor("#2563EB");
                c2 = Color.parseColor("#06B6D4");
                glyph = "🎙️";
            }
            tv.setText(glyph);
            GradientDrawable bg = new GradientDrawable(
                    GradientDrawable.Orientation.TL_BR,
                    new int[]{c1, c2});
            bg.setShape(GradientDrawable.OVAL);
            bg.setStroke(dp(2), Color.argb(190, 255, 255, 255));
            tv.setBackground(bg);
        }
        if (micTogglePanelBtn != null) {
            GradientDrawable btnBg = new GradientDrawable();
            btnBg.setCornerRadius(dp(12));
            if ("single_wait".equals(state) || "single_active".equals(state)) {
                micTogglePanelBtn.setText("● 单次说话中（点此暂停）");
                btnBg.setColor(Color.parseColor("#EA580C"));
                btnBg.setStroke(dp(1), Color.parseColor("#FCD34D"));
            } else if ("host_sleep".equals(state)) {
                micTogglePanelBtn.setText("💤 已自动休眠（电脑未在输入框）");
                btnBg.setColor(Color.parseColor("#334155"));
                btnBg.setStroke(dp(1), Color.parseColor("#94A3B8"));
            } else if ("cont_streaming".equals(state) || "streaming".equals(state)) {
                micTogglePanelBtn.setText("∞ 持续监听中（点此暂停）");
                btnBg.setColor(Color.parseColor("#DC2626"));
                btnBg.setStroke(dp(1), Color.parseColor("#FCA5A5"));
            } else if ("cont_standby".equals(state) || "standby".equals(state)) {
                micTogglePanelBtn.setText("∞ 持续监听待机中（点此暂停）");
                btnBg.setColor(Color.parseColor("#059669"));
                btnBg.setStroke(dp(1), Color.parseColor("#6EE7B7"));
            } else if ("muted".equals(state)) {
                micTogglePanelBtn.setText("🔇 无线麦静音中（点此暂停）");
                btnBg.setColor(Color.parseColor("#B45309"));
                btnBg.setStroke(dp(1), Color.parseColor("#FCD34D"));
            } else {
                micTogglePanelBtn.setText("🎙️ 点击开启无线麦克风");
                btnBg.setColor(Color.parseColor("#1D4ED8"));
                btnBg.setStroke(dp(1), Color.parseColor("#60A5FA"));
            }
            micTogglePanelBtn.setBackground(btnBg);
        }
    }

    private void sendCurrentInput(Boolean autoEnter) {
        handler.removeCallbacks(autoSendTask);
        if (floatingInput == null) return;
        String text = floatingInput.getText().toString();
        if (text.trim().isEmpty()) return;

        clearInputCleanly(false);

        if (statusHint != null) {
            statusHint.setText("⏳ 正在上屏到电脑...");
        }
        SyncUploader.uploadVoiceText(this, text, autoEnter, () -> {
            if (statusHint != null) {
                String preview = text.length() > 14 ? text.substring(0, 14) + "…" : text;
                statusHint.setText("✅ 已上屏：" + preview.replace("\n", " "));
            }
        });
    }

    private void syncClipboardFromFloating() {
        syncClipboardFromFloatingAuto(true);
    }

    private void syncClipboardFromFloatingAuto(boolean manual) {
        if (!SyncUploader.hasServerConfig(this)) return;
        ClipboardManager cm = (ClipboardManager) getSystemService(Context.CLIPBOARD_SERVICE);
        if (cm == null || !cm.hasPrimaryClip() || cm.getPrimaryClip() == null || cm.getPrimaryClip().getItemCount() == 0) {
            if (manual) Toast.makeText(this, "手机剪贴板为空", Toast.LENGTH_SHORT).show();
            return;
        }
        ClipData clip = cm.getPrimaryClip();
        ClipData.Item item = clip.getItemAt(0);
        long now = System.currentTimeMillis();

        android.net.Uri clipUri = item.getUri();
        if (clipUri != null) {
            boolean isImage = clip.getDescription() != null && clip.getDescription().hasMimeType("image/*");
            if (!isImage) {
                try {
                    String mime = getContentResolver().getType(clipUri);
                    isImage = mime != null && mime.startsWith("image/");
                } catch (Exception ignored) {}
            }
            if (isImage) {
                String key = "img:" + clipUri.toString();
                if (!manual && key.equals(lastFloatingSyncedClip) && (now - lastFloatingSyncedClipAtMs) < 5000L) return;
                lastFloatingSyncedClip = key;
                lastFloatingSyncedClipAtMs = now;
                SyncUploader.uploadImageUri(this, clipUri, true);
                return;
            }
        }

        CharSequence cs = item.coerceToText(this);
        String text = cs != null ? cs.toString() : "";
        if (text.trim().isEmpty()) {
            if (manual) Toast.makeText(this, "手机剪贴板为空", Toast.LENGTH_SHORT).show();
            return;
        }
        if (!manual && text.equals(lastFloatingSyncedClip) && (now - lastFloatingSyncedClipAtMs) < 5000L) return;
        lastFloatingSyncedClip = text;
        lastFloatingSyncedClipAtMs = now;
        SyncUploader.uploadClipboardText(this, text, true);
    }

    private TextView makeSmallHeaderBtn(String label, String hexColor, View.OnClickListener click) {
        TextView tv = new TextView(this);
        tv.setText(label);
        tv.setTextColor(Color.WHITE);
        tv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11);
        tv.setPadding(dp(7), dp(4), dp(7), dp(4));
        GradientDrawable bg = new GradientDrawable();
        bg.setColor(Color.parseColor(hexColor));
        bg.setCornerRadius(dp(6));
        tv.setBackground(bg);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        lp.leftMargin = dp(5);
        tv.setLayoutParams(lp);
        tv.setOnClickListener(click);
        return tv;
    }

    private Button makeActionBtn(String label, String hexColor, View.OnClickListener click) {
        Button b = new Button(this);
        b.setText(label);
        b.setAllCaps(false);
        b.setTextColor(Color.WHITE);
        b.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13);
        b.setPadding(dp(6), dp(6), dp(6), dp(6));
        b.setMinHeight(0);
        b.setMinimumHeight(dp(36));
        GradientDrawable bg = new GradientDrawable();
        bg.setColor(Color.parseColor(hexColor));
        bg.setCornerRadius(dp(9));
        b.setBackground(bg);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f);
        lp.leftMargin = dp(3);
        lp.rightMargin = dp(3);
        b.setLayoutParams(lp);
        b.setOnClickListener(click);
        return b;
    }

    private void openFullApp() {
        Intent intent = new Intent(this, MainActivity.class);
        intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_SINGLE_TOP | Intent.FLAG_ACTIVITY_CLEAR_TOP);
        startActivity(intent);
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent != null && ACTION_SHOW_PANEL.equals(intent.getAction())) {
            handler.post(SIMPLE_MIC_TOGGLE_ONLY ? this::toggleWirelessMicFromFloat : this::showInputPanel);
        }
        return START_STICKY;
    }

    @Override
    public void onDestroy() {
        super.onDestroy();
        handler.removeCallbacks(singleTapOpenTask);
        unregisterMicStateReceiverSafe();
        setEnabledFlag(this, false);
        hideInputPanel();
        if (windowManager != null && ballView != null) {
            try {
                windowManager.removeView(ballView);
            } catch (Exception ignored) {
            }
            ballView = null;
        }
    }

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }

    private int dp(int v) {
        return (int) TypedValue.applyDimension(
                TypedValue.COMPLEX_UNIT_DIP, v, getResources().getDisplayMetrics());
    }
}
