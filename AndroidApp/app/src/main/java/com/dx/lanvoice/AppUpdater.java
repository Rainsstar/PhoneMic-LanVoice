package com.dx.lanvoice;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Intent;
import android.net.Uri;
import android.os.Build;
import android.provider.Settings;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.TextView;
import android.widget.Toast;

import java.io.BufferedInputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URL;

public final class AppUpdater {

    private AppUpdater() {}

    public static void downloadAndInstall(Activity activity, String downloadUrl, String versionName) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O &&
                !activity.getPackageManager().canRequestPackageInstalls()) {
            new AlertDialog.Builder(activity)
                    .setTitle("需要安装权限")
                    .setMessage("请在接下来的系统页面中开启「允许来自此来源的应用」，开启后返回再次点击更新即可。")
                    .setPositiveButton("去开启", (d, w) -> {
                        Intent intent = new Intent(
                                Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                                Uri.parse("package:" + activity.getPackageName()));
                        activity.startActivity(intent);
                    })
                    .setNegativeButton("取消", null)
                    .show();
            return;
        }

        LinearLayout layout = new LinearLayout(activity);
        layout.setOrientation(LinearLayout.VERTICAL);
        layout.setPadding(60, 40, 60, 30);

        TextView statusTv = new TextView(activity);
        statusTv.setText("正在从电脑局域网下载 v" + versionName + " ...");
        layout.addView(statusTv);

        ProgressBar progressBar = new ProgressBar(activity, null, android.R.attr.progressBarStyleHorizontal);
        progressBar.setIndeterminate(true);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT,
                LinearLayout.LayoutParams.WRAP_CONTENT);
        lp.topMargin = 24;
        layout.addView(progressBar, lp);

        AlertDialog dialog = new AlertDialog.Builder(activity)
                .setTitle("下载新版更新")
                .setView(layout)
                .setCancelable(false)
                .create();
        dialog.show();

        new Thread(() -> {
            HttpURLConnection conn = null;
            try {
                File updatesDir = new File(activity.getCacheDir(), "updates");
                if (!updatesDir.exists()) updatesDir.mkdirs();
                File apkFile = new File(updatesDir, "LanVoiceInput-update.apk");
                if (apkFile.exists()) apkFile.delete();

                URL url = new URL(downloadUrl);
                conn = (HttpURLConnection) url.openConnection();
                conn.setConnectTimeout(6000);
                conn.setReadTimeout(15000);
                conn.connect();

                int code = conn.getResponseCode();
                if (code != 200) {
                    throw new RuntimeException("HTTP " + code);
                }

                int total = conn.getContentLength();
                if (total > 0) {
                    activity.runOnUiThread(() -> {
                        progressBar.setIndeterminate(false);
                        progressBar.setMax(100);
                    });
                }

                try (InputStream in = new BufferedInputStream(conn.getInputStream());
                     FileOutputStream out = new FileOutputStream(apkFile)) {
                    byte[] buf = new byte[8192];
                    int read;
                    long downloaded = 0;
                    while ((read = in.read(buf)) != -1) {
                        out.write(buf, 0, read);
                        downloaded += read;
                        if (total > 0) {
                            int pct = (int) Math.min(100, (downloaded * 100L) / total);
                            activity.runOnUiThread(() -> {
                                progressBar.setProgress(pct);
                                statusTv.setText("已下载 " + pct + "% ...");
                            });
                        }
                    }
                    out.flush();
                }

                activity.runOnUiThread(() -> {
                    dialog.dismiss();
                    triggerInstall(activity, apkFile);
                });
            } catch (Exception e) {
                activity.runOnUiThread(() -> {
                    dialog.dismiss();
                    Toast.makeText(activity, "下载更新失败：" + e.getMessage(), Toast.LENGTH_LONG).show();
                });
            } finally {
                if (conn != null) conn.disconnect();
            }
        }).start();
    }

    private static void triggerInstall(Activity activity, File apkFile) {
        try {
            Uri apkUri = ApkFileProvider.getUriForApk(activity, apkFile);
            Intent intent = new Intent(Intent.ACTION_VIEW);
            intent.setDataAndType(apkUri, "application/vnd.android.package-archive");
            intent.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_ACTIVITY_NEW_TASK);
            activity.startActivity(intent);
        } catch (Exception e) {
            Toast.makeText(activity, "无法调起安装器：" + e.getMessage(), Toast.LENGTH_LONG).show();
        }
    }
}
