using System.IO;
using System.Text.Json;

namespace MedalLite.Models;

// Kullanıcı ayarlarını tutan yapılandırma modeli
public class AppConfig
{
    public string FfmpegPath { get; set; } = @"C:\ffmpeg\bin\ffmpeg.exe";
    public string OutputDirectory { get; set; } = GetDefaultOutputDirectory();
    public int ClipDurationSeconds { get; set; } = 30;
    public string Resolution { get; set; } = "1080p"; // "720p", "1080p", "Orijinal"
    public string CaptureEngine { get; set; } = "WGC"; // "WGC" veya "ddagrab"
    // "auto", "h264_nvenc", "h264_amf", "h264_qsv" veya "libx264"
    public string VideoEncoder { get; set; } = "auto";
    // Yönetici olarak çalışırken GPU zamanlama önceliğini Realtime (5) yap (false = her zaman High (4))
    public bool UseRealtimeGpuPriority { get; set; } = true;
    public int FrameRate { get; set; } = 60;
    public int VideoBitrateMbps { get; set; } = 12;
    public int SegmentDurationSeconds { get; set; } = 2;

    // Klip kısayolu (varsayılan: Alt + F9)
    public uint ClipHotkeyModifiers { get; set; } = 0x0001; // MOD_ALT
    public uint ClipHotkeyKey { get; set; } = 0x78;       // VK_F9

    // Ekran görüntüsü kısayolu (varsayılan: Alt + F10)
    public uint ScreenshotHotkeyModifiers { get; set; } = 0x0001; // MOD_ALT
    public uint ScreenshotHotkeyKey { get; set; } = 0x79;       // VK_F10

    public const string AutoWasapiDevice = "WASAPI Loopback (Otomatik)";

    // Ses ayarları
    public bool RecordDesktopAudio { get; set; } = true;
    public string DesktopAudioDevice { get; set; } = AutoWasapiDevice;
    public bool RecordMicrophone { get; set; } = true;
    public string MicrophoneDevice { get; set; } = "Microphone (High Definition Audio Device)";
    public bool PlaySoundEffects { get; set; } = true;

    // Başlangıç ayarları
    public bool AutoStartRecording { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;

    // Yerel ağ (LAN) senkron ayarları — ekstra uygulama olmadan telefon bağlantısı
    public bool EnableLanSync { get; set; } = false;
    public int LanSyncPort { get; set; } = 8765;
    public string LanSyncPin { get; set; } = string.Empty;
    public string AudioSyncSubfolder { get; set; } = "TelefonSes";

    public void EnsureLanSyncPin()
    {
        if (string.IsNullOrWhiteSpace(LanSyncPin))
            LanSyncPin = Random.Shared.Next(100000, 999999).ToString();
    }

    private static string ConfigFilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MedalLite", "config.json");

    private static string LegacyConfigFilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RealMedal", "config.json");

    public static bool ConfigExists() => File.Exists(ConfigFilePath) || File.Exists(LegacyConfigFilePath);

    public static string GetDefaultOutputDirectory()
    {
        var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (!string.IsNullOrWhiteSpace(videos))
            return Path.Combine(videos, "MedalLite");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "MedalLite");
    }

    public void EnsureValidOutputDirectory()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(OutputDirectory))
            {
                OutputDirectory = GetDefaultOutputDirectory();
                return;
            }
            var root = Path.GetPathRoot(OutputDirectory);
            if (!string.IsNullOrEmpty(root) && !Directory.Exists(root))
            {
                OutputDirectory = GetDefaultOutputDirectory();
                return;
            }
            Directory.CreateDirectory(OutputDirectory);
        }
        catch
        {
            OutputDirectory = GetDefaultOutputDirectory();
            try { Directory.CreateDirectory(OutputDirectory); } catch { }
        }
    }

    // FFmpeg yolunu doğrular; bulunamazsa uygulama yanı, PATH, WinGet ve yaygın konumlarda otomatik arar
    public string? ResolveFfmpegPath()
    {
        if (!string.IsNullOrWhiteSpace(FfmpegPath) && File.Exists(FfmpegPath))
            return FfmpegPath;

        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"),
            Path.Combine(AppContext.BaseDirectory, "ffmpeg", "bin", "ffmpeg.exe"),
            @"C:\ffmpeg\bin\ffmpeg.exe",
            @"C:\Program Files\ffmpeg\bin\ffmpeg.exe",
            @"C:\ProgramData\chocolatey\bin\ffmpeg.exe"
        };

        // PATH ortam değişkenindeki tüm klasörleri kontrol et
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try { candidates.Add(Path.Combine(dir.Trim(), "ffmpeg.exe")); } catch { }
            }
        }

        // WinGet paket klasörü (winget install ffmpeg)
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            var wingetDir = Path.Combine(localAppData, "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(wingetDir))
            {
                try
                {
                    foreach (var found in Directory.EnumerateFiles(wingetDir, "ffmpeg.exe", SearchOption.AllDirectories))
                        candidates.Add(found);
                }
                catch { }
            }

            // WinGet links klasörü
            var wingetLinks = Path.Combine(localAppData, "Microsoft", "WinGet", "Links", "ffmpeg.exe");
            candidates.Add(wingetLinks);
        }

        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
            {
                FfmpegPath = candidate;
                return candidate;
            }
        }

        return null;
    }

    public static AppConfig Load()
    {
        try
        {
            var path = File.Exists(ConfigFilePath)
                ? ConfigFilePath
                : (File.Exists(LegacyConfigFilePath) ? LegacyConfigFilePath : null);

            if (path != null)
            {
                var json = File.ReadAllText(path);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json);
                if (cfg != null)
                {
                    if (string.IsNullOrWhiteSpace(cfg.Resolution))
                        cfg.Resolution = "1080p";
                    if (string.IsNullOrWhiteSpace(cfg.DesktopAudioDevice))
                        cfg.DesktopAudioDevice = AutoWasapiDevice;
                    return cfg;
                }
            }
        }
        catch
        {
            // Bozuk dosya durumunda varsayılan ayarlara dön
        }

        return new AppConfig();
    }

    public void Save()
    {
        var dir = Path.GetDirectoryName(ConfigFilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var options = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(ConfigFilePath, JsonSerializer.Serialize(this, options));
    }

    public static string FormatHotkey(uint modifiers, uint virtualKey)
    {
        var parts = new List<string>();
        if ((modifiers & 0x0002) != 0) parts.Add("Ctrl");
        if ((modifiers & 0x0001) != 0) parts.Add("Alt");
        if ((modifiers & 0x0004) != 0) parts.Add("Shift");
        if ((modifiers & 0x0008) != 0) parts.Add("Win");

        var keyName = System.Windows.Forms.Keys.None;
        try { keyName = (System.Windows.Forms.Keys)virtualKey; } catch { }
        parts.Add(keyName.ToString());
        return string.Join(" + ", parts);
    }
}
