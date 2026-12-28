package com.dx.lanvoice;

import android.Manifest;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.content.pm.ServiceInfo;
import android.media.AudioFormat;
import android.media.AudioRecord;
import android.media.MediaRecorder;
import android.net.wifi.WifiManager;
import android.os.Build;
import android.os.IBinder;
import android.os.PowerManager;
import android.os.Process;

import org.json.JSONObject;

import java.io.File;
import java.io.FileInputStream;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetAddress;
import java.nio.charset.StandardCharsets;

public class MicStreamService extends Service {

    public static final String ACTION_STOP = "com.dx.lanvoice.ACTION_STOP_MIC";
    public static final String ACTION_TOGGLE = "com.dx.lanvoice.ACTION_TOGGLE_MIC";
    public static final String ACTION_START_SINGLE = "com.dx.lanvoice.ACTION_START_SINGLE_MIC";
    public static final String ACTION_START_CONTINUOUS = "com.dx.lanvoice.ACTION_START_CONT_MIC";
    public static final String ACTION_TOGGLE_MUTE = "com.dx.lanvoice.ACTION_TOGGLE_MUTE_MIC";
    public static final String ACTION_MIC_STATE_CHANGED = "com.dx.lanvoice.ACTION_MIC_STATE_CHANGED";
    private static final String STATE_FILE = "mic_state.txt";
    private static final String HIGH_LATENCY_FLAG = "mic_high_latency.flag";
    private static final String PREFS = "lan_voice_prefs";
    private static final String KEY_ECO_MODE = "mic_eco_mode";
    private static final String CHANNEL_ID = "lan_voice_mic_channel";
    private static final int NOTIFICATION_ID = 18766;
    private static final int HIGH_SAMPLE_RATE = 48000;
    private static final int HIGH_FRAME_BYTES = 960;  // 10ms @ 48kHz mono 16-bit
    private static final int ECO_SAMPLE_RATE = 16000;
    private static final int ECO_FRAME_BYTES = 1280;  // 40ms @ 16kHz mono 16-bit（25包/秒）
    private static final int ECO_STANDBY_BATCH_FRAMES = 4; // 安静待机时合并读 160ms（CPU 唤醒再降 4 倍）
    private static final int HEADER_BYTES = 12;
    private static final int VAD_SPEECH_THRESHOLD = 4; // 0-100 显示音量阈值
    private static final long VAD_SILENCE_HANG_MS = 600L; // 安静 0.6s 进入停发包待机
    private static final long SINGLE_INITIAL_TIMEOUT_MS = 6000L; // 单次说话：6s 未开口自动退出
    private static final long SINGLE_END_SILENCE_MS = 2200L; // 单次说话：说完停顿 2.2s 自动退出
    private static final long CONT_AUTO_STOP_SILENCE_MS = 30 * 60 * 1000L; // 持续模式连续安静 30 分钟自动停，防忘关掉电
    private static final long KEEPALIVE_INTERVAL_MS = 10000L; // 10s 心跳（比 1s 减少 10 倍 Wi-Fi 唤醒）

    private static volatile boolean streaming = false;
    private static volatile boolean muted = false;
    private static volatile boolean sleepingSilence = false;
    private static volatile boolean hostFocusedSleep = false;
    private static volatile boolean activeEcoMode = true;
    private static volatile boolean singleTurnMode = false;
    private static volatile int currentLevel = 0;
    private static volatile String lastError = "";

    private final Object sleepLock = new Object();
    private volatile boolean keepRunning = false;
    private volatile AudioRecord activeRecorder;
    private volatile DatagramSocket activeSocket;
    private PowerManager.WakeLock wakeLock;
    private WifiManager.WifiLock wifiLock;
    private Thread workerThread;
    private Thread ctrlThread;

    public static boolean isEcoModePref(android.content.Context ctx) {
        // 使用文件标志支持主进程与 :float 悬浮球进程跨进程同步（默认无标志 = 省电档）
        return !new File(ctx.getFilesDir(), HIGH_LATENCY_FLAG).exists();
    }

    public static void setEcoModePref(android.content.Context ctx, boolean eco) {
        ctx.getSharedPreferences(PREFS, MODE_PRIVATE).edit().putBoolean(KEY_ECO_MODE, eco).apply();
        File flag = new File(ctx.getFilesDir(), HIGH_LATENCY_FLAG);
        try {
            if (eco) {
                if (flag.exists()) flag.delete();
            } else {
                if (!flag.exists()) flag.createNewFile();
            }
        } catch (Exception ignored) {
        }
        activeEcoMode = eco;
    }

    public static String readCrossProcessState(android.content.Context ctx) {
        try {
            File f = new File(ctx.getFilesDir(), STATE_FILE);
            if (!f.exists()) return "off";
            if (f.length() > 64) return "off";
            byte[] buf = new byte[(int) f.length()];
            try (FileInputStream fis = new FileInputStream(f)) {
                int n = fis.read(buf);
                if (n <= 0) return "off";
                String s = new String(buf, 0, n, StandardCharsets.UTF_8).trim();
                return s.isEmpty() ? "off" : s;
            }
        } catch (Exception e) {
            return "off";
        }
    }

    private void writeCrossProcessState(String state) {
        try {
            File f = new File(getFilesDir(), STATE_FILE);
            try (java.io.FileOutputStream fos = new java.io.FileOutputStream(f, false)) {
                fos.write(state.getBytes(StandardCharsets.UTF_8));
            }
        } catch (Exception ignored) {
        }
        try {
            // 事件驱动通知 :float 悬浮球进程（彻底消除 700ms 定时轮询）
            Intent bc = new Intent(ACTION_MIC_STATE_CHANGED);
            bc.setPackage(getPackageName());
            bc.putExtra("state", state);
            sendBroadcast(bc);
        } catch (Exception ignored) {
        }
    }

    public static boolean isStreaming() {
        return streaming;
    }

    public static boolean isMuted() {
        return muted;
    }

    public static boolean isSleepingSilence() {
        return streaming && (muted || sleepingSilence || hostFocusedSleep);
    }

    public static boolean isHostFocusedSleep() {
        return streaming && hostFocusedSleep;
    }

    public static boolean isActiveEcoMode() {
        return activeEcoMode;
    }

    public static void setMuted(boolean value) {
        muted = value;
        if (value) {
            currentLevel = 0;
            sleepingSilence = true;
        }
    }

    private void wakeAudioLoop() {
        synchronized (sleepLock) {
            sleepLock.notifyAll();
        }
    }

    public static int getCurrentLevel() {
        return streaming && !muted && !sleepingSilence ? currentLevel : 0;
    }

    public static String getLastError() {
        return lastError != null ? lastError : "";
    }

    @Override
    public void onCreate() {
        super.onCreate();
        createNotificationChannel();
    }

    private boolean enterForegroundSafe() {
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            lastError = "未授予麦克风权限";
            return false;
        }
        try {
            Notification notification = buildNotification();
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                startForeground(NOTIFICATION_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE);
            } else {
                startForeground(NOTIFICATION_ID, notification);
            }
            return true;
        } catch (SecurityException se) {
            lastError = "系统拒绝启动麦克风前台服务：" + se.getMessage();
            return false;
        } catch (Exception e) {
            lastError = "启动前台服务失败：" + e.getMessage();
            return false;
        }
    }

    private void updateNotificationSafe() {
        try {
            NotificationManager nm = getSystemService(NotificationManager.class);
            if (nm != null) {
                nm.notify(NOTIFICATION_ID, buildNotification());
            }
        } catch (Exception ignored) {
        }
    }

    private void acquireLocks(boolean ecoMode) {
        try {
            PowerManager pm = (PowerManager) getSystemService(POWER_SERVICE);
            if (pm != null && wakeLock == null) {
                wakeLock = pm.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "LanVoiceInput:MicStream");
                wakeLock.setReferenceCounted(false);
                wakeLock.acquire(4 * 60 * 60 * 1000L);
            }
        } catch (Exception ignored) {
        }
        // 省电档不锁定低延迟 Wi-Fi，让芯片可在静音心跳间隔间歇休眠；仅极低延迟档持锁
        if (!ecoMode) {
            try {
                WifiManager wm = (WifiManager) getApplicationContext().getSystemService(WIFI_SERVICE);
                if (wm != null && wifiLock == null) {
                    int mode = Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q
                            ? WifiManager.WIFI_MODE_FULL_LOW_LATENCY
                            : WifiManager.WIFI_MODE_FULL_HIGH_PERF;
                    wifiLock = wm.createWifiLock(mode, "LanVoiceInput:MicWifi");
                    wifiLock.setReferenceCounted(false);
                    wifiLock.acquire();
                }
            } catch (Exception ignored) {
            }
        }
    }

    private void releaseLocks() {
        try {
            if (wifiLock != null && wifiLock.isHeld()) {
                wifiLock.release();
            }
        } catch (Exception ignored) {
        }
        wifiLock = null;
        try {
            if (wakeLock != null && wakeLock.isHeld()) {
                wakeLock.release();
            }
        } catch (Exception ignored) {
        }
        wakeLock = null;
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        String action = intent != null ? intent.getAction() : null;
        if (ACTION_STOP.equals(action)) {
            writeCrossProcessState("off");
            wakeAudioLoop();
            stopSelf();
            return START_NOT_STICKY;
        }
        if (ACTION_TOGGLE.equals(action)) {
            if (keepRunning || streaming) {
                writeCrossProcessState("off");
                wakeAudioLoop();
                stopSelf();
                return START_NOT_STICKY;
            }
            // Fall through to start in continuous mode
        }
        if (ACTION_TOGGLE_MUTE.equals(action)) {
            setMuted(!muted);
            writeCrossProcessState(muted ? "muted" : (hostFocusedSleep ? "host_sleep" : (singleTurnMode ? "single_active" : (sleepingSilence ? "cont_standby" : "cont_streaming"))));
            wakeAudioLoop();
            updateNotificationSafe();
            return START_NOT_STICKY;
        }
        if (!enterForegroundSafe()) {
            writeCrossProcessState("off");
            stopSelf();
            return START_NOT_STICKY;
        }

        boolean wantSingle = ACTION_START_SINGLE.equals(action);
        if (keepRunning && ACTION_START_CONTINUOUS.equals(action) && singleTurnMode) {
            // 单次说话中双击：无缝升级为持续监听不退出
            singleTurnMode = false;
            writeCrossProcessState(hostFocusedSleep ? "host_sleep" : (sleepingSilence ? "cont_standby" : "cont_streaming"));
            updateNotificationSafe();
            return START_NOT_STICKY;
        }
        if (!keepRunning) {
            boolean eco = isEcoModePref(this);
            activeEcoMode = eco;
            singleTurnMode = wantSingle;
            hostFocusedSleep = false;
            lastError = "";
            muted = false;
            sleepingSilence = false;
            currentLevel = 0;
            keepRunning = true;
            streaming = true;
            writeCrossProcessState(wantSingle ? "single_wait" : "cont_streaming");
            acquireLocks(eco);
            updateNotificationSafe();
            workerThread = new Thread(() -> streamLoop(eco), "lanvoice-mic-udp");
            workerThread.start();
        }
        return START_NOT_STICKY;
    }

    private void streamLoop(boolean ecoMode) {
        Process.setThreadPriority(ecoMode ? Process.THREAD_PRIORITY_DEFAULT : Process.THREAD_PRIORITY_URGENT_AUDIO);
        boolean threadBoosted = !ecoMode;
        AudioRecord recorder = null;
        DatagramSocket socket = null;
        DatagramPacket byePacket = null;
        int sampleRate = ecoMode ? ECO_SAMPLE_RATE : HIGH_SAMPLE_RATE;
        int frameBytes = ecoMode ? ECO_FRAME_BYTES : HIGH_FRAME_BYTES;
        try {
            ServerTarget target = loadTarget();
            if (target == null) {
                lastError = "尚未绑定电脑地址或连接码";
                return;
            }

            int minBuf = AudioRecord.getMinBufferSize(
                    sampleRate,
                    AudioFormat.CHANNEL_IN_MONO,
                    AudioFormat.ENCODING_PCM_16BIT);
            if (minBuf <= 0) {
                minBuf = frameBytes * 4;
            }
            int batchBytes = ecoMode ? (frameBytes * ECO_STANDBY_BATCH_FRAMES) : frameBytes;
            int bufSize = Math.max(minBuf, ecoMode ? (batchBytes * 2) : (frameBytes * 8));

            // 省电档优先使用轻量 MIC 源，避免常驻拉起 AEC/AGC/NS 重 DSP；极低延迟档保留 VOICE_COMMUNICATION
            int primarySource = ecoMode ? MediaRecorder.AudioSource.MIC : MediaRecorder.AudioSource.VOICE_COMMUNICATION;
            int fallbackSource = ecoMode ? MediaRecorder.AudioSource.VOICE_COMMUNICATION : MediaRecorder.AudioSource.MIC;
            recorder = new AudioRecord(
                    primarySource,
                    sampleRate,
                    AudioFormat.CHANNEL_IN_MONO,
                    AudioFormat.ENCODING_PCM_16BIT,
                    bufSize);

            if (recorder.getState() != AudioRecord.STATE_INITIALIZED) {
                recorder.release();
                recorder = new AudioRecord(
                        fallbackSource,
                        sampleRate,
                        AudioFormat.CHANNEL_IN_MONO,
                        AudioFormat.ENCODING_PCM_16BIT,
                        bufSize);
            }
            if (recorder.getState() != AudioRecord.STATE_INITIALIZED) {
                lastError = "手机麦克风初始化失败（可能被其他应用占用）";
                return;
            }
            activeRecorder = recorder;

            InetAddress destAddr = InetAddress.getByName(target.host);
            int udpPort = target.port + 1;
            int tokenHash = computeTokenHash(target.token);

            socket = new DatagramSocket();
            activeSocket = socket;

            // 启动零轮询阻塞控制监听线程，接收电脑端 LVC1（光标进入/移出输入框）指令
            final DatagramSocket ctrlSock = socket;
            final int expectedHash = tokenHash;
            ctrlThread = new Thread(() -> {
                byte[] ctrlBuf = new byte[32];
                DatagramPacket ctrlPkt = new DatagramPacket(ctrlBuf, ctrlBuf.length);
                while (keepRunning && !ctrlSock.isClosed()) {
                    try {
                        ctrlSock.receive(ctrlPkt);
                        if (ctrlPkt.getLength() >= HEADER_BYTES
                                && ctrlBuf[0] == 'L' && ctrlBuf[1] == 'V'
                                && ctrlBuf[2] == 'C' && ctrlBuf[3] == '1') {
                            int hash = getIntLE(ctrlBuf, 4);
                            if (hash == expectedHash) {
                                int cmd = getIntLE(ctrlBuf, 8);
                                boolean sleep = (cmd == 0);
                                if (hostFocusedSleep != sleep) {
                                    hostFocusedSleep = sleep;
                                    wakeAudioLoop();
                                }
                            }
                        }
                    } catch (Exception e) {
                        if (!keepRunning || ctrlSock.isClosed()) break;
                    }
                }
            }, "lanvoice-mic-ctrl");
            ctrlThread.start();

            byte[] packetBuf = new byte[HEADER_BYTES + frameBytes];
            packetBuf[0] = 'L';
            packetBuf[1] = 'V';
            packetBuf[2] = 'M';
            packetBuf[3] = ecoMode ? (byte) '2' : (byte) '1';
            putIntLE(packetBuf, 4, tokenHash);

            byte[] keepAliveBuf = new byte[HEADER_BYTES];
            keepAliveBuf[0] = 'L';
            keepAliveBuf[1] = 'V';
            keepAliveBuf[2] = 'K';
            keepAliveBuf[3] = '1';
            putIntLE(keepAliveBuf, 4, tokenHash);
            putIntLE(keepAliveBuf, 8, sampleRate);

            byte[] byeBuf = new byte[HEADER_BYTES];
            byeBuf[0] = 'L';
            byeBuf[1] = 'V';
            byeBuf[2] = 'B';
            byeBuf[3] = '1';
            putIntLE(byeBuf, 4, tokenHash);

            byte[] readBuf = new byte[batchBytes];
            byte[] preRollBuf = new byte[frameBytes];
            int preRollLen = 0;

            DatagramPacket packet = new DatagramPacket(packetBuf, packetBuf.length, destAddr, udpPort);
            DatagramPacket keepAlivePacket = new DatagramPacket(keepAliveBuf, keepAliveBuf.length, destAddr, udpPort);
            byePacket = new DatagramPacket(byeBuf, byeBuf.length, destAddr, udpPort);

            int seq = 0;
            int consecutiveErrors = 0;
            long startMs = System.currentTimeMillis();
            long lastSpeechMs = startMs;
            boolean hasSpoken = false;
            boolean recorderPausedForMute = false;
            long lastTxMs = 0L;
            String lastWrittenState = singleTurnMode ? "single_wait" : "cont_streaming";

            recorder.startRecording();
            if (recorder.getRecordingState() != AudioRecord.RECORDSTATE_RECORDING) {
                lastError = "无法启动录音（麦克风可能被通话或其他应用占用）";
                return;
            }

            while (keepRunning) {
                long nowMs = System.currentTimeMillis();

                // 电脑焦点不在输入框 或 手机手动静音：彻底停止 AudioRecord 硬件采集并阻塞休眠（0% CPU）
                if (muted || hostFocusedSleep) {
                    currentLevel = 0;
                    sleepingSilence = true;
                    preRollLen = 0;
                    if (!recorderPausedForMute) {
                        try {
                            if (recorder.getRecordingState() == AudioRecord.RECORDSTATE_RECORDING) {
                                recorder.stop();
                            }
                            recorderPausedForMute = true;
                        } catch (Exception ignored) {
                        }
                        if (hostFocusedSleep) {
                            // 休眠期间释放低延迟 Wi-Fi 锁，进一步省电
                            try {
                                if (wifiLock != null && wifiLock.isHeld()) wifiLock.release();
                            } catch (Exception ignored) {
                            }
                            wifiLock = null;
                        }
                    }
                    String sleepState = muted ? "muted" : "host_sleep";
                    if (!sleepState.equals(lastWrittenState)) {
                        lastWrittenState = sleepState;
                        writeCrossProcessState(sleepState);
                        updateNotificationSafe();
                    }
                    if (nowMs - lastTxMs >= KEEPALIVE_INTERVAL_MS) {
                        socket.send(keepAlivePacket);
                        lastTxMs = nowMs;
                    }
                    if (threadBoosted) {
                        Process.setThreadPriority(Process.THREAD_PRIORITY_DEFAULT);
                        threadBoosted = false;
                    }
                    synchronized (sleepLock) {
                        if (keepRunning && (muted || hostFocusedSleep)) {
                            try {
                                long waitMs = Math.max(200L, KEEPALIVE_INTERVAL_MS - (System.currentTimeMillis() - lastTxMs));
                                sleepLock.wait(waitMs);
                            } catch (InterruptedException ie) {
                                break;
                            }
                        }
                    }
                    continue;
                } else if (recorderPausedForMute) {
                    try {
                        recorder.startRecording();
                        recorderPausedForMute = false;
                        lastSpeechMs = nowMs;
                        startMs = nowMs;
                        hasSpoken = false;
                        if (!ecoMode) {
                            acquireLocks(false);
                        }
                        String wakeState = singleTurnMode ? "single_wait" : "cont_streaming";
                        if (!wakeState.equals(lastWrittenState)) {
                            lastWrittenState = wakeState;
                            writeCrossProcessState(wakeState);
                            updateNotificationSafe();
                        }
                    } catch (Exception e) {
                        lastError = "恢复麦克风失败：" + e.getMessage();
                        break;
                    }
                }

                // 省电安静待机时放大单次读取到 160ms（CPU 唤醒降 4 倍），说话时切回 40ms 保低延迟
                boolean useBatchRead = ecoMode && sleepingSilence;
                int wantRead = useBatchRead ? batchBytes : frameBytes;
                int read = useBatchRead
                        ? recorder.read(readBuf, 0, wantRead)
                        : recorder.read(packetBuf, HEADER_BYTES, wantRead);
                nowMs = System.currentTimeMillis();

                if (read > 0) {
                    consecutiveErrors = 0;
                    int level = useBatchRead
                            ? computeLevelFast(readBuf, 0, read)
                            : computeLevelFast(packetBuf, HEADER_BYTES, read);
                    currentLevel = level;
                    boolean isSpeech = level >= VAD_SPEECH_THRESHOLD;
                    if (isSpeech) {
                        hasSpoken = true;
                        lastSpeechMs = nowMs;
                    }

                    // 单次说话：6s 未开口 或 说完停顿 2.2s 自动结束；持续模式：连续安静 30 分钟防忘关自动停
                    if (singleTurnMode) {
                        if (!hasSpoken && (nowMs - startMs) >= SINGLE_INITIAL_TIMEOUT_MS) {
                            break;
                        }
                        if (hasSpoken && (nowMs - lastSpeechMs) >= SINGLE_END_SILENCE_MS) {
                            break;
                        }
                    } else if (ecoMode && (nowMs - lastSpeechMs) >= CONT_AUTO_STOP_SILENCE_MS) {
                        break;
                    }

                    if (ecoMode) {
                        if (isSpeech) {
                            if (!threadBoosted) {
                                Process.setThreadPriority(Process.THREAD_PRIORITY_URGENT_AUDIO);
                                threadBoosted = true;
                            }
                            boolean wasSleeping = sleepingSilence;
                            sleepingSilence = false;
                            String st = singleTurnMode ? "single_active" : "cont_streaming";
                            if (!st.equals(lastWrittenState)) {
                                lastWrittenState = st;
                                writeCrossProcessState(st);
                            }
                            if (useBatchRead) {
                                // 从批量 160ms 块切片成 <=40ms 单包发，避免 UDP 拆片且不丢首字
                                if (wasSleeping && preRollLen > 0) {
                                    System.arraycopy(preRollBuf, 0, packetBuf, HEADER_BYTES, preRollLen);
                                    putIntLE(packetBuf, 8, seq++);
                                    packet.setLength(HEADER_BYTES + preRollLen);
                                    socket.send(packet);
                                    preRollLen = 0;
                                }
                                for (int off = 0; off < read; off += frameBytes) {
                                    int chunk = Math.min(frameBytes, read - off);
                                    chunk &= ~1;
                                    if (chunk <= 0) break;
                                    System.arraycopy(readBuf, off, packetBuf, HEADER_BYTES, chunk);
                                    putIntLE(packetBuf, 8, seq++);
                                    packet.setLength(HEADER_BYTES + chunk);
                                    socket.send(packet);
                                }
                                lastTxMs = nowMs;
                                continue;
                            }
                            if (wasSleeping && preRollLen > 0) {
                                byte[] temp = new byte[read];
                                System.arraycopy(packetBuf, HEADER_BYTES, temp, 0, read);
                                System.arraycopy(preRollBuf, 0, packetBuf, HEADER_BYTES, preRollLen);
                                putIntLE(packetBuf, 8, seq++);
                                packet.setLength(HEADER_BYTES + preRollLen);
                                socket.send(packet);
                                System.arraycopy(temp, 0, packetBuf, HEADER_BYTES, read);
                            }
                            preRollLen = 0;
                        } else if ((nowMs - lastSpeechMs) >= VAD_SILENCE_HANG_MS) {
                            sleepingSilence = true;
                            if (threadBoosted) {
                                Process.setThreadPriority(Process.THREAD_PRIORITY_DEFAULT);
                                threadBoosted = false;
                            }
                            String st = singleTurnMode
                                    ? (hasSpoken ? "single_active" : "single_wait")
                                    : "cont_standby";
                            if (!st.equals(lastWrittenState)) {
                                lastWrittenState = st;
                                writeCrossProcessState(st);
                            }
                            if (useBatchRead) {
                                int tailLen = Math.min(frameBytes, read) & ~1;
                                if (tailLen > 0) {
                                    System.arraycopy(readBuf, read - tailLen, preRollBuf, 0, tailLen);
                                    preRollLen = tailLen;
                                }
                            } else {
                                System.arraycopy(packetBuf, HEADER_BYTES, preRollBuf, 0, read);
                                preRollLen = read;
                            }
                            if (nowMs - lastTxMs >= KEEPALIVE_INTERVAL_MS) {
                                socket.send(keepAlivePacket);
                                lastTxMs = nowMs;
                            }
                            continue;
                        } else if (useBatchRead) {
                            // 刚说完的尾音过渡帧，同样切片发送
                            for (int off = 0; off < read; off += frameBytes) {
                                int chunk = Math.min(frameBytes, read - off) & ~1;
                                if (chunk <= 0) break;
                                System.arraycopy(readBuf, off, packetBuf, HEADER_BYTES, chunk);
                                putIntLE(packetBuf, 8, seq++);
                                packet.setLength(HEADER_BYTES + chunk);
                                socket.send(packet);
                            }
                            lastTxMs = nowMs;
                            continue;
                        }
                    } else {
                        sleepingSilence = false;
                        String st = singleTurnMode
                                ? (hasSpoken ? "single_active" : "single_wait")
                                : "cont_streaming";
                        if (!st.equals(lastWrittenState)) {
                            lastWrittenState = st;
                            writeCrossProcessState(st);
                        }
                    }

                    putIntLE(packetBuf, 8, seq++);
                    packet.setLength(HEADER_BYTES + read);
                    socket.send(packet);
                    lastTxMs = nowMs;
                } else if (read == AudioRecord.ERROR_INVALID_OPERATION
                        || read == AudioRecord.ERROR_DEAD_OBJECT
                        || read == AudioRecord.ERROR_BAD_VALUE) {
                    lastError = "录音已中断（错误码 " + read + "）";
                    break;
                } else {
                    consecutiveErrors++;
                    if (consecutiveErrors > 25) {
                        lastError = "连续读取音频失败，已自动停止";
                        break;
                    }
                    try {
                        Thread.sleep(40);
                    } catch (InterruptedException ie) {
                        break;
                    }
                }
            }
        } catch (Exception e) {
            if (keepRunning) {
                lastError = "无线麦传输异常：" + (e.getMessage() != null ? e.getMessage() : e.getClass().getSimpleName());
            }
        } finally {
            // 退出前发送 1 包 LVB1 通知电脑立刻切换为已暂停状态
            if (socket != null && byePacket != null) {
                try {
                    socket.send(byePacket);
                } catch (Exception ignored) {
                }
            }
            streaming = false;
            keepRunning = false;
            sleepingSilence = false;
            hostFocusedSleep = false;
            singleTurnMode = false;
            currentLevel = 0;
            wakeAudioLoop();
            writeCrossProcessState("off");
            ctrlThread = null;
            activeRecorder = null;
            activeSocket = null;
            releaseLocks();
            if (recorder != null) {
                try {
                    if (recorder.getRecordingState() == AudioRecord.RECORDSTATE_RECORDING) {
                        recorder.stop();
                    }
                } catch (Exception ignored) {
                }
                try {
                    recorder.release();
                } catch (Exception ignored) {
                }
            }
            if (socket != null) {
                try {
                    socket.close();
                } catch (Exception ignored) {
                }
            }
            stopSelf();
        }
    }

    /** 隔点纯整型能量估算（零浮点、零 Math.sqrt，极低 CPU 占用） */
    private static int computeLevelFast(byte[] buf, int offset, int length) {
        int end = offset + (length & ~1);
        int count = 0;
        long sumAbs = 0L;
        for (int i = offset; i < end; i += 8) {
            int s = (short) ((buf[i] & 0xFF) | (buf[i + 1] << 8));
            sumAbs += s < 0 ? -s : s;
            count++;
        }
        if (count == 0) return 0;
        long avg = sumAbs / count;
        int pct = (int) ((avg * 360L) / 32768L);
        if (pct < 0) return 0;
        return Math.min(100, pct);
    }

    private static int getIntLE(byte[] buf, int offset) {
        return (buf[offset] & 0xFF)
                | ((buf[offset + 1] & 0xFF) << 8)
                | ((buf[offset + 2] & 0xFF) << 16)
                | ((buf[offset + 3] & 0xFF) << 24);
    }

    private static void putIntLE(byte[] buf, int offset, int val) {
        buf[offset] = (byte) (val & 0xFF);
        buf[offset + 1] = (byte) ((val >>> 8) & 0xFF);
        buf[offset + 2] = (byte) ((val >>> 16) & 0xFF);
        buf[offset + 3] = (byte) ((val >>> 24) & 0xFF);
    }

    private static int computeTokenHash(String token) {
        int hash = 0x811c9dc5;
        byte[] bytes = (token != null ? token : "").getBytes(StandardCharsets.UTF_8);
        for (byte b : bytes) {
            hash ^= (b & 0xFF);
            hash *= 0x01000193;
        }
        return hash;
    }

    private static final class ServerTarget {
        final String host;
        final int port;
        final String token;

        ServerTarget(String host, int port, String token) {
            this.host = host;
            this.port = port;
            this.token = token;
        }
    }

    private ServerTarget loadTarget() {
        String host = "";
        String portStr = "18765";
        String token = "";
        try {
            File f = new File(getFilesDir(), "server_config.json");
            if (f.exists()) {
                byte[] buf = new byte[(int) f.length()];
                try (FileInputStream fis = new FileInputStream(f)) {
                    int n = fis.read(buf);
                    if (n > 0) {
                        JSONObject obj = new JSONObject(new String(buf, 0, n, StandardCharsets.UTF_8));
                        host = obj.optString("host", "").trim();
                        portStr = obj.optString("port", "18765").trim();
                        token = obj.optString("token", "").trim();
                    }
                }
            }
        } catch (Exception ignored) {
        }
        if (host.isEmpty() || token.isEmpty()) {
            SharedPreferences sp = getSharedPreferences("lan_voice_prefs", MODE_PRIVATE);
            host = sp.getString("host", "").trim();
            portStr = sp.getString("port", "18765").trim();
            token = sp.getString("token", "").trim();
        }
        if (host.isEmpty() || token.isEmpty()) return null;
        int port = 18765;
        try {
            port = Integer.parseInt(portStr);
        } catch (Exception ignored) {
        }
        return new ServerTarget(host, port, token);
    }

    @Override
    public void onDestroy() {
        keepRunning = false;
        streaming = false;
        currentLevel = 0;
        writeCrossProcessState("off");
        AudioRecord r = activeRecorder;
        if (r != null) {
            try {
                if (r.getRecordingState() == AudioRecord.RECORDSTATE_RECORDING) {
                    r.stop();
                }
            } catch (Exception ignored) {
            }
        }
        DatagramSocket s = activeSocket;
        if (s != null) {
            try {
                s.close();
            } catch (Exception ignored) {
            }
        }
        releaseLocks();
        hostFocusedSleep = false;
        wakeAudioLoop();
        if (ctrlThread != null) {
            ctrlThread.interrupt();
            ctrlThread = null;
        }
        if (workerThread != null) {
            workerThread.interrupt();
            workerThread = null;
        }
        super.onDestroy();
    }

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }

    private void createNotificationChannel() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            NotificationChannel ch = new NotificationChannel(
                    CHANNEL_ID,
                    "局域网无线麦克风",
                    NotificationManager.IMPORTANCE_LOW);
            ch.setDescription("将手机麦克风低延迟传输到电脑");
            NotificationManager nm = getSystemService(NotificationManager.class);
            if (nm != null) {
                nm.createNotificationChannel(ch);
            }
        }
    }

    private Notification buildNotification() {
        Intent stopIntent = new Intent(this, MicStreamService.class);
        stopIntent.setAction(ACTION_STOP);
        int piFlags = PendingIntent.FLAG_UPDATE_CURRENT;
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) {
            piFlags |= PendingIntent.FLAG_IMMUTABLE;
        }
        PendingIntent stopPi = PendingIntent.getService(this, 102, stopIntent, piFlags);

        Intent muteIntent = new Intent(this, MicStreamService.class);
        muteIntent.setAction(ACTION_TOGGLE_MUTE);
        PendingIntent mutePi = PendingIntent.getService(this, 103, muteIntent, piFlags);

        Intent openIntent = new Intent(this, MainActivity.class);
        openIntent.addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP | Intent.FLAG_ACTIVITY_CLEAR_TOP);
        PendingIntent openPi = PendingIntent.getActivity(this, 101, openIntent, piFlags);

        Notification.Builder builder = Build.VERSION.SDK_INT >= Build.VERSION_CODES.O
                ? new Notification.Builder(this, CHANNEL_ID)
                : new Notification.Builder(this);

        String title = muted ? "🔇 无线麦克风已静音（硬件休眠中）"
                : (hostFocusedSleep ? "💤 无线麦已自动休眠（电脑不在输入框）"
                : (singleTurnMode ? "🎙️ 单次说话中（说完自动暂停）"
                : (activeEcoMode ? "∞ 持续监听中 · 省电档" : "∞ 持续监听中 · 极低延迟档")));
        String body = muted ? "已停录，仅 10s 心跳保活"
                : (hostFocusedSleep ? "硬件已停录零监听；点进电脑输入框瞬间自动唤醒"
                : (singleTurnMode ? "停顿 2.2s 或再点悬浮球即可暂停"
                : (activeEcoMode ? "不退出对话 · 安静停发包省电，移出输入框自动休眠" : "48kHz / 10ms 持续传输，移出输入框自动休眠")));
        String muteLabel = muted ? "取消静音" : "静音";

        return builder
                .setSmallIcon(R.mipmap.ic_launcher)
                .setContentTitle(title)
                .setContentText(body)
                .setContentIntent(openPi)
                .addAction(new Notification.Action.Builder(0, muteLabel, mutePi).build())
                .addAction(new Notification.Action.Builder(0, "停止", stopPi).build())
                .setOngoing(true)
                .build();
    }
}
