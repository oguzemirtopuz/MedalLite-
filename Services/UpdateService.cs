using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace MedalLite.Services;

public record UpdateCheckResult(bool IsUpdateAvailable, string CurrentVersion, string LatestVersion, string? DownloadUrl, string? ReleaseUrl, string? ErrorMessage = null);

// GitHub Releases üzerinden tek tıkla güncelleme kontrolü, indirme ve kurulum servisi
public static class UpdateService
{
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/oguzemirtopuz/MedalLite-/releases/latest";
    private const string ExpectedAssetName = "MedalLite-win-x64.zip";

    public static string GetCurrentVersionString()
    {
        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        if (ver == null) return "1.0.0";
        return $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}";
    }

    public static async Task<UpdateCheckResult> CheckForUpdateAsync()
    {
        var currentStr = GetCurrentVersionString();
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("MedalLite-Updater/1.0");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

            var json = await http.GetStringAsync(LatestReleaseApiUrl).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? "" : "";
            var releaseUrl = root.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() : null;
            var latestClean = tagName.TrimStart('v', 'V').Trim();

            string? downloadUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                    if (string.Equals(name, ExpectedAssetName, StringComparison.OrdinalIgnoreCase))
                    {
                        downloadUrl = asset.TryGetProperty("browser_download_url", out var dl) ? dl.GetString() : null;
                        break;
                    }
                }
            }

            if (!Version.TryParse(currentStr, out var curVer))
                curVer = new Version(1, 0, 0);
            if (!Version.TryParse(latestClean, out var latVer))
                return new UpdateCheckResult(false, currentStr, tagName, downloadUrl, releaseUrl, "Sürüm numarası okunamadı.");

            var available = latVer > curVer;
            return new UpdateCheckResult(available, currentStr, latestClean, downloadUrl, releaseUrl);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, currentStr, currentStr, null, null, ex.Message);
        }
    }

    // Güncel ZIP'i indirir, çıkarır ve mevcut uygulama kapandıktan sonra dosyaları yenileyip yeniden başlatan script'i çalıştırır
    public static async Task<(bool Ok, string? Error)> DownloadAndLaunchInstallerAsync(string downloadUrl, Action<string>? onProgress = null)
    {
        try
        {
            var tempRoot = Path.Combine(Path.GetTempPath(), $"MedalLiteUpdate_{Guid.NewGuid():N}");
            var zipPath = Path.Combine(tempRoot, ExpectedAssetName);
            var extractDir = Path.Combine(tempRoot, "extracted");
            Directory.CreateDirectory(extractDir);

            onProgress?.Invoke("Güncelleme indiriliyor...");
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("MedalLite-Updater/1.0");
                using var resp = await http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();

                await using var netStream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                await using var fileStream = File.Create(zipPath);
                await netStream.CopyToAsync(fileStream).ConfigureAwait(false);
            }

            onProgress?.Invoke("Paket açılıyor...");
            ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

            var targetDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var currentExe = Environment.ProcessPath ?? Path.Combine(targetDir, "MedalLite.exe");
            var currentPid = Environment.ProcessId;

            var scriptPath = Path.Combine(tempRoot, "apply_update.ps1");
            var escapedExtract = extractDir.Replace("'", "''");
            var escapedTarget = targetDir.Replace("'", "''");
            var escapedExe = currentExe.Replace("'", "''");
            var escapedTemp = tempRoot.Replace("'", "''");

            var script = $"""
$ErrorActionPreference = 'SilentlyContinue'
Wait-Process -Id {currentPid} -Timeout 15
Start-Sleep -Milliseconds 600
Copy-Item -Path '{escapedExtract}\*' -Destination '{escapedTarget}' -Recurse -Force
Start-Process -FilePath '{escapedExe}'
Start-Sleep -Milliseconds 500
Remove-Item -Path '{escapedTemp}' -Recurse -Force
""";
            await File.WriteAllTextAsync(scriptPath, script, new UTF8Encoding(false)).ConfigureAwait(false);

            onProgress?.Invoke("Uygulama güncelleniyor ve yeniden başlatılıyor...");
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            Process.Start(psi);
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
