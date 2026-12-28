using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace LanVoiceInput;

public enum InjectionMode
{
    ClipboardRestore = 0,
    SendInputUnicode = 1
}

public sealed class AppConfig
{
    private const string RunRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppRegistryName = "LanVoiceInput";

    public int Port { get; set; } = 18765;
    public string Token { get; set; } = GenerateToken();
    public InjectionMode Mode { get; set; } = InjectionMode.ClipboardRestore;
    public bool AutoEnter { get; set; } = false;
    public string? PreferredIp { get; set; }
    public string? MicOutputDeviceName { get; set; }
    public float MicGain { get; set; } = 1.0f;
    public bool LocalAsrEnabled { get; set; } = false;
    public bool LocalAsrRequireInputFocus { get; set; } = true;
    public int PhoneSleepGraceSeconds { get; set; } = 15;
    public string LocalAsrLanguage { get; set; } = "auto";

    public static string ConfigDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LanVoiceInput");

    public static string ConfigPath => Path.Combine(ConfigDirectory, "config.json");

    public static string GenerateToken()
    {
        Span<byte> bytes = stackalloc byte[9];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json);
                if (cfg != null)
                {
                    if (cfg.Port is < 1024 or > 65535) cfg.Port = 18765;
                    if (string.IsNullOrWhiteSpace(cfg.Token)) cfg.Token = GenerateToken();
                    if (float.IsNaN(cfg.MicGain) || float.IsInfinity(cfg.MicGain)) cfg.MicGain = 1.0f;
                    cfg.MicGain = Math.Clamp(cfg.MicGain, 0.5f, 3.0f);
                    cfg.PhoneSleepGraceSeconds = Math.Clamp(cfg.PhoneSleepGraceSeconds, 0, 300);
                    return cfg;
                }
            }
        }
        catch
        {
            // Fall back to defaults on corrupted config
        }

        var fresh = new AppConfig();
        fresh.Save();
        return fresh;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(ConfigDirectory);
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(ConfigPath, json);
        }
        catch
        {
            // Ignore write errors
        }
    }

    public static string? GetAutoStartPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryKey, false);
            var raw = key?.GetValue(AppRegistryName) as string;
            if (string.IsNullOrWhiteSpace(raw)) return null;
            return raw.Trim().Trim('"');
        }
        catch
        {
            return null;
        }
    }

    public static bool IsAutoStartEnabled()
    {
        return !string.IsNullOrWhiteSpace(GetAutoStartPath());
    }

    public static void SetAutoStart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryKey, true);
            if (key == null) return;

            if (enable)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath))
                {
                    key.SetValue(AppRegistryName, $"\"{exePath}\"");
                }
            }
            else
            {
                key.DeleteValue(AppRegistryName, false);
            }
        }
        catch
        {
            // Ignore registry errors
        }
    }
}
