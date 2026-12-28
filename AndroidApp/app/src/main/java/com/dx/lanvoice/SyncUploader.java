package com.dx.lanvoice;

import android.content.ContentResolver;
import android.content.ContentUris;
import android.content.Context;
import android.content.SharedPreferences;
import android.database.Cursor;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.net.Uri;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.provider.MediaStore;
import android.widget.Toast;

import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.Locale;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

public final class SyncUploader {

    private static final String PREFS = "lan_voice_prefs";
    private static final String KEY_HOST = "host";
    private static final String KEY_PORT = "port";
    private static final String KEY_TOKEN = "token";
    private static final Handler MAIN = new Handler(Looper.getMainLooper());
    private static final ExecutorService NET_EXECUTOR = Executors.newSingleThreadExecutor(r -> {
        Thread t = new Thread(r, "lanvoice-net");
        t.setDaemon(true);
        return t;
    });

    private static volatile long lastUploadedScreenshotId = -1L;
    private static volatile long cachedConfigLastMod = -1L;
    private static volatile JSONObject cachedConfigJson = null;

    public static void saveServerConfigFile(Context ctx, String host, String port, String token) {
        try {
            JSONObject obj = new JSONObject();
            obj.put("host", host.trim());
            obj.put("port", port.trim());
            obj.put("token", token.trim());
            java.io.File f = new java.io.File(ctx.getFilesDir(), "server_config.json");
            try (java.io.FileOutputStream fos = new java.io.FileOutputStream(f)) {
                fos.write(obj.toString().getBytes(StandardCharsets.UTF_8));
            }
        } catch (Exception ignored) {
        }
    }

    private static JSONObject loadServerConfigFile(Context ctx) {
        try {
            java.io.File f = new java.io.File(ctx.getFilesDir(), "server_config.json");
            if (!f.exists()) return null;
            long mod = f.lastModified();
            JSONObject cached = cachedConfigJson;
            if (cached != null && mod == cachedConfigLastMod) {
                return cached;
            }
            byte[] buf = new byte[(int) f.length()];
            try (java.io.FileInputStream fis = new java.io.FileInputStream(f)) {
                int read = fis.read(buf);
                if (read > 0) {
                    JSONObject parsed = new JSONObject(new String(buf, 0, read, StandardCharsets.UTF_8));
                    cachedConfigLastMod = mod;
                    cachedConfigJson = parsed;
                    return parsed;
                }
            }
        } catch (Exception ignored) {
        }
        return null;
    }

    private static void drainQuietly(HttpURLConnection conn, int code) {
        try (InputStream is = (code >= 400 ? conn.getErrorStream() : conn.getInputStream())) {
            if (is != null) {
                byte[] skip = new byte[256];
                while (is.read(skip) != -1) { /* drain for HTTP Keep-Alive reuse */ }
            }
        } catch (Exception ignored) {
        }
    }

    public static boolean hasServerConfig(Context ctx) {
        JSONObject fileCfg = loadServerConfigFile(ctx);
        if (fileCfg != null && !fileCfg.optString("host").isEmpty() && !fileCfg.optString("token").isEmpty()) {
            return true;
        }
        SharedPreferences sp = ctx.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
        return !sp.getString(KEY_HOST, "").isEmpty() && !sp.getString(KEY_TOKEN, "").isEmpty();
    }

    private static String buildEndpoint(Context ctx, String path) {
        String host = "";
        String port = "18765";
        String token = "";
        JSONObject fileCfg = loadServerConfigFile(ctx);
        if (fileCfg != null) {
            host = fileCfg.optString("host", "").trim();
            port = fileCfg.optString("port", "18765").trim();
            token = fileCfg.optString("token", "").trim();
        }
        if (host.isEmpty() || token.isEmpty()) {
            SharedPreferences sp = ctx.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
            host = sp.getString(KEY_HOST, "").trim();
            port = sp.getString(KEY_PORT, "18765").trim();
            token = sp.getString(KEY_TOKEN, "").trim();
        }
        if (host.isEmpty() || token.isEmpty()) return null;
        return "http://" + host + ":" + port + path + "?token=" + Uri.encode(token);
    }

    public static void uploadClipboardText(Context ctx, String text, boolean showToast) {
        if (text == null || text.trim().isEmpty()) return;
        String endpoint = buildEndpoint(ctx, "/api/sync/clipboard");
        if (endpoint == null) return;

        Context appCtx = ctx.getApplicationContext();
        NET_EXECUTOR.execute(() -> {
            HttpURLConnection conn = null;
            try {
                JSONObject payload = new JSONObject();
                payload.put("text", text);
                byte[] body = payload.toString().getBytes(StandardCharsets.UTF_8);

                conn = (HttpURLConnection) new URL(endpoint).openConnection();
                conn.setRequestMethod("POST");
                conn.setConnectTimeout(4000);
                conn.setReadTimeout(6000);
                conn.setDoOutput(true);
                conn.setRequestProperty("Content-Type", "application/json; charset=utf-8");
                conn.setRequestProperty("Connection", "keep-alive");
                conn.setFixedLengthStreamingMode(body.length);
                try (OutputStream os = conn.getOutputStream()) {
                    os.write(body);
                }

                int code = conn.getResponseCode();
                drainQuietly(conn, code);
                if (code == 200 && showToast) {
                    toast(appCtx, "已同步临时剪贴板到电脑（粘贴一次即自动清除）");
                } else if (code != 200 && showToast) {
                    toast(appCtx, "同步剪贴板失败：HTTP " + code);
                }
            } catch (Exception e) {
                if (conn != null) conn.disconnect();
                if (showToast) {
                    toast(appCtx, "同步剪贴板失败：" + e.getMessage());
                }
            }
        });
    }

    public static void uploadVoiceText(Context ctx, String text, Boolean autoEnter, Runnable onSuccess) {
        if (text == null || text.isEmpty()) return;
        String endpoint = buildEndpoint(ctx, "/api/sync/text");
        if (endpoint == null) {
            toast(ctx, "请先在 App 中绑定电脑");
            return;
        }

        Context appCtx = ctx.getApplicationContext();
        NET_EXECUTOR.execute(() -> {
            HttpURLConnection conn = null;
            try {
                JSONObject payload = new JSONObject();
                payload.put("text", text);
                if (autoEnter != null) {
                    payload.put("autoEnter", autoEnter);
                }
                byte[] body = payload.toString().getBytes(StandardCharsets.UTF_8);

                conn = (HttpURLConnection) new URL(endpoint).openConnection();
                conn.setRequestMethod("POST");
                conn.setConnectTimeout(3000);
                conn.setReadTimeout(5000);
                conn.setDoOutput(true);
                conn.setRequestProperty("Content-Type", "application/json; charset=utf-8");
                conn.setRequestProperty("Connection", "keep-alive");
                conn.setFixedLengthStreamingMode(body.length);
                try (OutputStream os = conn.getOutputStream()) {
                    os.write(body);
                }

                int code = conn.getResponseCode();
                drainQuietly(conn, code);
                if (code == 200) {
                    if (onSuccess != null) MAIN.post(onSuccess);
                } else {
                    toast(appCtx, "上屏失败：HTTP " + code);
                }
            } catch (Exception e) {
                if (conn != null) conn.disconnect();
                toast(appCtx, "无法连接电脑：" + e.getMessage());
            }
        });
    }

    public static void uploadImageUri(Context ctx, Uri uri, boolean showToast) {
        if (uri == null) return;
        String endpoint = buildEndpoint(ctx, "/api/sync/image");
        if (endpoint == null) return;

        Context appCtx = ctx.getApplicationContext();
        new Thread(() -> {
            HttpURLConnection conn = null;
            try {
                byte[] bytes = readImageBytes(appCtx.getContentResolver(), uri);
                if (bytes == null || bytes.length == 0) {
                    if (showToast) toast(appCtx, "读取图片失败");
                    return;
                }

                conn = (HttpURLConnection) new URL(endpoint).openConnection();
                conn.setRequestMethod("POST");
                conn.setConnectTimeout(6000);
                conn.setReadTimeout(15000);
                conn.setDoOutput(true);
                conn.setRequestProperty("Content-Type", "application/octet-stream");
                conn.setFixedLengthStreamingMode(bytes.length);
                try (OutputStream os = conn.getOutputStream()) {
                    os.write(bytes);
                }

                int code = conn.getResponseCode();
                if (code == 200) {
                    if (showToast) toast(appCtx, "截图已同步到电脑剪贴板（可直接 Ctrl+V）");
                } else if (showToast) {
                    toast(appCtx, "同步截图失败：HTTP " + code);
                }
            } catch (Exception e) {
                if (showToast) toast(appCtx, "同步截图失败：" + e.getMessage());
            } finally {
                if (conn != null) conn.disconnect();
            }
        }).start();
    }

    public static void checkAndUploadLatestScreenshot(Context ctx, boolean onlyRecent, boolean showToast) {
        if (!hasServerConfig(ctx)) return;
        Context appCtx = ctx.getApplicationContext();
        new Thread(() -> {
            try {
                int attempts = onlyRecent ? 4 : 1;
                for (int attempt = 0; attempt < attempts; attempt++) {
                    ScreenshotCandidate candidate = queryLatestScreenshot(appCtx.getContentResolver());
                    if (candidate == null) {
                        if (!onlyRecent && showToast) {
                            toast(appCtx, "相册中未找到截图文件");
                        }
                        return;
                    }

                    if (candidate.isPending) {
                        Thread.sleep(450);
                        continue;
                    }

                    if (onlyRecent) {
                        long nowSec = System.currentTimeMillis() / 1000L;
                        if (nowSec - candidate.dateAddedSec > 25) {
                            return;
                        }
                        if (candidate.id == lastUploadedScreenshotId) {
                            return;
                        }
                    }

                    lastUploadedScreenshotId = candidate.id;
                    uploadImageUri(appCtx, candidate.uri, showToast);
                    return;
                }
            } catch (SecurityException se) {
                if (showToast) toast(appCtx, "请先授予相册图片读取权限");
            } catch (Exception e) {
                if (showToast) toast(appCtx, "读取截图失败：" + e.getMessage());
            }
        }).start();
    }

    private static final class ScreenshotCandidate {
        final long id;
        final Uri uri;
        final long dateAddedSec;
        final boolean isPending;

        ScreenshotCandidate(long id, Uri uri, long dateAddedSec, boolean isPending) {
            this.id = id;
            this.uri = uri;
            this.dateAddedSec = dateAddedSec;
            this.isPending = isPending;
        }
    }

    private static ScreenshotCandidate queryLatestScreenshot(ContentResolver cr) {
        String[] projection = Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q
                ? new String[]{
                        MediaStore.Images.Media._ID,
                        MediaStore.Images.Media.DISPLAY_NAME,
                        MediaStore.Images.Media.BUCKET_DISPLAY_NAME,
                        MediaStore.Images.Media.RELATIVE_PATH,
                        MediaStore.Images.Media.DATE_ADDED,
                        MediaStore.Images.Media.IS_PENDING
                }
                : new String[]{
                        MediaStore.Images.Media._ID,
                        MediaStore.Images.Media.DISPLAY_NAME,
                        MediaStore.Images.Media.BUCKET_DISPLAY_NAME,
                        MediaStore.Images.Media.DATE_ADDED
                };

        String sort = MediaStore.Images.Media.DATE_ADDED + " DESC";
        try (Cursor c = cr.query(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, projection, null, null, sort)) {
            if (c == null) return null;
            int checked = 0;
            while (c.moveToNext() && checked < 15) {
                checked++;
                long id = c.getLong(c.getColumnIndexOrThrow(MediaStore.Images.Media._ID));
                String name = getStringSafe(c, MediaStore.Images.Media.DISPLAY_NAME);
                String bucket = getStringSafe(c, MediaStore.Images.Media.BUCKET_DISPLAY_NAME);
                String relPath = Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q
                        ? getStringSafe(c, MediaStore.Images.Media.RELATIVE_PATH)
                        : "";
                long dateAdded = c.getLong(c.getColumnIndexOrThrow(MediaStore.Images.Media.DATE_ADDED));
                boolean isPending = Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q
                        && c.getInt(c.getColumnIndexOrThrow(MediaStore.Images.Media.IS_PENDING)) != 0;

                String combined = (name + " " + bucket + " " + relPath).toLowerCase(Locale.ROOT);
                if (combined.contains("screenshot")
                        || combined.contains("screen_shot")
                        || combined.contains("截屏")
                        || combined.contains("截图")
                        || combined.contains("capture")) {
                    Uri uri = ContentUris.withAppendedId(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, id);
                    return new ScreenshotCandidate(id, uri, dateAdded, isPending);
                }
            }
        }
        return null;
    }

    private static String getStringSafe(Cursor c, String col) {
        int idx = c.getColumnIndex(col);
        if (idx < 0 || c.isNull(idx)) return "";
        return c.getString(idx);
    }

    private static byte[] readImageBytes(ContentResolver cr, Uri uri) throws Exception {
        ByteArrayOutputStream raw = new ByteArrayOutputStream();
        try (InputStream is = cr.openInputStream(uri)) {
            if (is == null) return null;
            byte[] buf = new byte[16384];
            int n;
            while ((n = is.read(buf)) != -1) {
                raw.write(buf, 0, n);
            }
        }
        byte[] bytes = raw.toByteArray();
        if (bytes.length <= 6 * 1024 * 1024) {
            return bytes;
        }
        Bitmap bmp = BitmapFactory.decodeByteArray(bytes, 0, bytes.length);
        if (bmp == null) return bytes;
        ByteArrayOutputStream compressed = new ByteArrayOutputStream();
        bmp.compress(Bitmap.CompressFormat.JPEG, 92, compressed);
        bmp.recycle();
        return compressed.toByteArray();
    }

    private static void toast(Context ctx, String msg) {
        MAIN.post(() -> Toast.makeText(ctx, msg, Toast.LENGTH_SHORT).show());
    }
}
