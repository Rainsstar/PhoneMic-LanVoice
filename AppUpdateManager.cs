using System.Security.Cryptography;
using System.Text.Json;

namespace LanVoiceInput;

public sealed record AppReleaseInfo(
    int VersionCode,
    string VersionName,
    string Changelog,
    long SizeBytes,
    string ApkPath,
    string Sha256,
    DateTime UpdatedAtUtc);

public static class AppUpdateManager
{
    public static string FindReleasesDirectory()
    {
        var baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDir, "releases"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "releases")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "releases")),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "LanVoiceInput", "releases")
        ];

        foreach (var dir in candidates)
        {
            if (Directory.Exists(dir) && File.Exists(Path.Combine(dir, "LanVoiceInput-latest.apk")))
                return dir;
        }

        // Default to project/app releases folder
        var preferred = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "releases"));
        if (Directory.Exists(Path.GetDirectoryName(preferred)!))
            return preferred;

        return Path.Combine(baseDir, "releases");
    }

    public static AppReleaseInfo? GetLatestRelease()
    {
        try
        {
            var dir = FindReleasesDirectory();
            var apkPath = Path.Combine(dir, "LanVoiceInput-latest.apk");
            if (!File.Exists(apkPath))
                return null;

            var fileInfo = new FileInfo(apkPath);
            int versionCode = 1;
            string versionName = "1.0.0";
            string changelog = "局域网语音输入联动新版更新";

            var metaPath = Path.Combine(dir, "version.json");
            if (File.Exists(metaPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(metaPath));
                var root = doc.RootElement;
                if (root.TryGetProperty("versionCode", out var vc) && vc.TryGetInt32(out int vci))
                    versionCode = vci;
                if (root.TryGetProperty("versionName", out var vn) && vn.ValueKind == JsonValueKind.String)
                    versionName = vn.GetString() ?? versionName;
                if (root.TryGetProperty("changelog", out var cl) && cl.ValueKind == JsonValueKind.String)
                    changelog = cl.GetString() ?? changelog;
            }

            string sha256;
            using (var fs = File.OpenRead(apkPath))
            {
                sha256 = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
            }

            return new AppReleaseInfo(
                versionCode,
                versionName,
                changelog,
                fileInfo.Length,
                apkPath,
                sha256,
                fileInfo.LastWriteTimeUtc);
        }
        catch
        {
            return null;
        }
    }
}
