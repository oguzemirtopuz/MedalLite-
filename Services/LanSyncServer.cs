using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MedalLite.Models;

namespace MedalLite.Services;

// Yönetici izni gerektirmeyen, hafif TcpListener tabanlı yerel ağ (LAN) senkron sunucusu.
// Ethernet PC <-> Wi-Fi Telefon arasında doğrudan çalışır.
public sealed class LanSyncServer : IDisposable
{
    private const long MaxUploadBytes = 50L * 1024L * 1024L; // 50 MB güvenlik sınırı
    private const int HeaderBufferLimit = 32 * 1024;

    private static readonly HashSet<string> AllowedClipExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".webm", ".png", ".jpg", ".jpeg"
    };

    private static readonly HashSet<string> AllowedAudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".m4a", ".wav"
    };

    private AppConfig _config;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private readonly object _stateLock = new();

    public event Action<string>? StatusMessage;
    public event Action<string>? AudioClipReceived;

    public bool IsRunning { get; private set; }
    public int ActivePort { get; private set; }
    public string? LastError { get; private set; }

    public LanSyncServer(AppConfig config)
    {
        _config = config;
    }

    public void UpdateConfig(AppConfig config)
    {
        _config = config;
    }

    public void Start()
    {
        Stop();
        if (!_config.EnableLanSync) return;

        _config.EnsureLanSyncPin();
        var port = _config.LanSyncPort is >= 1024 and <= 65535 ? _config.LanSyncPort : 8765;

        lock (_stateLock)
        {
            try
            {
                _cts = new CancellationTokenSource();
                _listener = new TcpListener(IPAddress.Any, port);
                _listener.Start();
                IsRunning = true;
                ActivePort = port;
                LastError = null;
                var token = _cts.Token;
                _acceptTask = Task.Run(() => AcceptLoopAsync(_listener, token), token);
                DiagLog.Write($"LANSYNC started on 0.0.0.0:{port}");
                StatusMessage?.Invoke($"Yerel ağ senkronu aktif (Port {port})");
            }
            catch (Exception ex)
            {
                IsRunning = false;
                LastError = ex.Message;
                DiagLog.Write($"LANSYNC start failed: {ex.Message}");
                StatusMessage?.Invoke($"Yerel ağ senkronu başlatılamadı: {ex.Message}");
            }
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        TcpListener? listener;

        lock (_stateLock)
        {
            cts = _cts;
            listener = _listener;
            _cts = null;
            _listener = null;
            IsRunning = false;
        }

        try { cts?.Cancel(); } catch { }
        try { listener?.Stop(); } catch { }
        try { _acceptTask?.Wait(500); } catch { }
        cts?.Dispose();
    }

    public void Dispose() => Stop();

    public static List<string> GetLocalIPv4Addresses()
    {
        var result = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                var ipProps = ni.GetIPProperties();
                foreach (var ua in ipProps.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var ip = ua.Address.ToString();
                    if (!ip.StartsWith("169.254.") && !result.Contains(ip))
                        result.Add(ip);
                }
            }
        }
        catch { }

        // Öncelik yaygın yerel ağ adreslerinde (192.168.*, 10.*)
        return result
            .OrderByDescending(ip => ip.StartsWith("192.168."))
            .ThenByDescending(ip => ip.StartsWith("10."))
            .ToList();
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            client.ReceiveTimeout = 15000;
            client.SendTimeout = 30000;

            try
            {
                await using var stream = client.GetStream();
                var req = await ReadRequestHeaderAsync(stream, ct).ConfigureAwait(false);
                if (req == null) return;

                var (method, rawPath, query, headers) = req.Value;

                // PIN doğrulaması (header veya query string üzerinden)
                var providedPin = headers.TryGetValue("x-medal-pin", out var hp)
                    ? hp
                    : (query.TryGetValue("pin", out var qp) ? qp : string.Empty);

                if (!PinMatches(providedPin, _config.LanSyncPin))
                {
                    await WriteJsonAsync(stream, 401, "Unauthorized", new { error = "Geçersiz PIN" }, ct).ConfigureAwait(false);
                    return;
                }

                if (method == "GET" && rawPath == "/api/ping")
                {
                    await WriteJsonAsync(stream, 200, "OK", new
                    {
                        ok = true,
                        app = "MedalLite",
                        version = UpdateService.GetCurrentVersionString(),
                        audioSubfolder = _config.AudioSyncSubfolder
                    }, ct).ConfigureAwait(false);
                    return;
                }

                if (method == "GET" && rawPath == "/api/clips")
                {
                    await HandleListClipsAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                if (method == "GET" && rawPath.StartsWith("/api/clips/", StringComparison.Ordinal))
                {
                    var encodedName = rawPath["/api/clips/".Length..];
                    var fileName = Uri.UnescapeDataString(encodedName);
                    await HandleStreamClipAsync(stream, fileName, headers, ct).ConfigureAwait(false);
                    return;
                }

                if (method == "POST" && rawPath == "/api/audio-clips")
                {
                    await HandleUploadAudioClipAsync(stream, query, headers, ct).ConfigureAwait(false);
                    return;
                }

                await WriteJsonAsync(stream, 404, "Not Found", new { error = "Uç nokta bulunamadı" }, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                DiagLog.Write($"LANSYNC client err: {ex.Message}");
            }
        }
    }

    private async Task HandleListClipsAsync(NetworkStream stream, CancellationToken ct)
    {
        var items = new List<object>();
        if (Directory.Exists(_config.OutputDirectory))
        {
            var files = Directory.GetFiles(_config.OutputDirectory)
                .Where(f => AllowedClipExtensions.Contains(Path.GetExtension(f)))
                .Select(f => new FileInfo(f))
                .OrderByDescending(fi => fi.CreationTimeUtc)
                .Take(200);

            foreach (var fi in files)
            {
                var ext = fi.Extension.ToLowerInvariant();
                var isVideo = ext is ".mp4" or ".mkv" or ".mov" or ".webm";
                items.Add(new
                {
                    name = fi.Name,
                    sizeBytes = fi.Length,
                    createdAtSec = new DateTimeOffset(fi.CreationTimeUtc).ToUnixTimeSeconds(),
                    isVideo,
                    mimeType = GetMimeType(ext)
                });
            }
        }

        await WriteJsonAsync(stream, 200, "OK", new { clips = items }, ct).ConfigureAwait(false);
    }

    private async Task HandleStreamClipAsync(
        NetworkStream stream,
        string requestedName,
        Dictionary<string, string> headers,
        CancellationToken ct)
    {
        var safeName = Path.GetFileName(requestedName);
        if (string.IsNullOrWhiteSpace(safeName) ||
            safeName != requestedName ||
            !AllowedClipExtensions.Contains(Path.GetExtension(safeName)))
        {
            await WriteJsonAsync(stream, 400, "Bad Request", new { error = "Geçersiz dosya adı" }, ct).ConfigureAwait(false);
            return;
        }

        var fullPath = Path.GetFullPath(Path.Combine(_config.OutputDirectory, safeName));
        var baseDir = Path.GetFullPath(_config.OutputDirectory) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
        {
            await WriteJsonAsync(stream, 404, "Not Found", new { error = "Dosya bulunamadı" }, ct).ConfigureAwait(false);
            return;
        }

        var fi = new FileInfo(fullPath);
        var totalLen = fi.Length;
        var mime = GetMimeType(fi.Extension.ToLowerInvariant());

        long start = 0;
        long end = totalLen - 1;
        var isPartial = false;

        if (headers.TryGetValue("range", out var rangeHeader) &&
            rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            var spec = rangeHeader["bytes=".Length..].Split(',')[0].Trim();
            var parts = spec.Split('-');
            if (parts.Length == 2)
            {
                if (long.TryParse(parts[0], out var parsedStart))
                    start = Math.Clamp(parsedStart, 0, Math.Max(0, totalLen - 1));
                if (!string.IsNullOrEmpty(parts[1]) && long.TryParse(parts[1], out var parsedEnd))
                    end = Math.Clamp(parsedEnd, start, Math.Max(0, totalLen - 1));
                isPartial = true;
            }
        }

        var contentLength = Math.Max(0, end - start + 1);
        var statusLine = isPartial ? "HTTP/1.1 206 Partial Content" : "HTTP/1.1 200 OK";

        var headerSb = new StringBuilder();
        headerSb.Append(statusLine).Append("\r\n");
        headerSb.Append("Content-Type: ").Append(mime).Append("\r\n");
        headerSb.Append("Accept-Ranges: bytes\r\n");
        if (isPartial)
            headerSb.Append($"Content-Range: bytes {start}-{end}/{totalLen}\r\n");
        headerSb.Append("Content-Length: ").Append(contentLength).Append("\r\n");
        headerSb.Append("Connection: close\r\n\r\n");

        var headerBytes = Encoding.ASCII.GetBytes(headerSb.ToString());
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);

        await using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, true);
        fs.Seek(start, SeekOrigin.Begin);
        var buf = new byte[65536];
        long remaining = contentLength;
        while (remaining > 0)
        {
            var toRead = (int)Math.Min(buf.Length, remaining);
            var read = await fs.ReadAsync(buf.AsMemory(0, toRead), ct).ConfigureAwait(false);
            if (read <= 0) break;
            await stream.WriteAsync(buf.AsMemory(0, read), ct).ConfigureAwait(false);
            remaining -= read;
        }
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private async Task HandleUploadAudioClipAsync(
        NetworkStream stream,
        Dictionary<string, string> query,
        Dictionary<string, string> headers,
        CancellationToken ct)
    {
        if (!headers.TryGetValue("content-length", out var lenStr) ||
            !long.TryParse(lenStr, out var contentLength) ||
            contentLength <= 0 || contentLength > MaxUploadBytes)
        {
            await WriteJsonAsync(stream, 400, "Bad Request", new { error = "Geçersiz dosya boyutu" }, ct).ConfigureAwait(false);
            return;
        }

        var rawName = query.TryGetValue("name", out var qn)
            ? qn
            : (headers.TryGetValue("x-file-name", out var hn) ? hn : $"Ses_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.m4a");
        var safeName = SanitizeFileName(Path.GetFileName(rawName));
        var ext = Path.GetExtension(safeName);
        if (!AllowedAudioExtensions.Contains(ext))
        {
            await WriteJsonAsync(stream, 400, "Bad Request", new { error = "Sadece .m4a ve .wav kabul edilir" }, ct).ConfigureAwait(false);
            return;
        }

        var subfolder = string.IsNullOrWhiteSpace(_config.AudioSyncSubfolder) ? "TelefonSes" : SanitizeFileName(_config.AudioSyncSubfolder);
        var targetDir = Path.Combine(_config.OutputDirectory, subfolder);
        Directory.CreateDirectory(targetDir);

        var targetPath = Path.Combine(targetDir, safeName);
        var tempPath = targetPath + ".tmp";

        try
        {
            await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
            {
                var buf = new byte[65536];
                long remaining = contentLength;
                while (remaining > 0)
                {
                    var toRead = (int)Math.Min(buf.Length, remaining);
                    var read = await stream.ReadAsync(buf.AsMemory(0, toRead), ct).ConfigureAwait(false);
                    if (read <= 0) throw new IOException("Bağlantı erken kapandı.");
                    await fs.WriteAsync(buf.AsMemory(0, read), ct).ConfigureAwait(false);
                    remaining -= read;
                }
            }

            File.Move(tempPath, targetPath, overwrite: true);
            DiagLog.Write($"LANSYNC received audio: {safeName} ({contentLength} bytes)");
            AudioClipReceived?.Invoke(safeName);
            StatusMessage?.Invoke($"Telefondan ses klibi alındı: {safeName}");
            await WriteJsonAsync(stream, 200, "OK", new { ok = true, savedAs = safeName, folder = targetDir }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            await WriteJsonAsync(stream, 500, "Internal Server Error", new { error = ex.Message }, ct).ConfigureAwait(false);
        }
    }

    private static async Task<(string Method, string Path, Dictionary<string, string> Query, Dictionary<string, string> Headers)?>
        ReadRequestHeaderAsync(NetworkStream stream, CancellationToken ct)
    {
        var raw = new List<byte>(1024);
        var single = new byte[1];

        while (raw.Count < HeaderBufferLimit)
        {
            var n = await stream.ReadAsync(single, ct).ConfigureAwait(false);
            if (n <= 0) return null;
            raw.Add(single[0]);
            var count = raw.Count;
            if (count >= 4 &&
                raw[count - 4] == '\r' && raw[count - 3] == '\n' &&
                raw[count - 2] == '\r' && raw[count - 1] == '\n')
            {
                break;
            }
        }

        if (raw.Count >= HeaderBufferLimit) return null;

        var text = Encoding.ASCII.GetString(raw.ToArray());
        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;

        var reqParts = lines[0].Split(' ');
        if (reqParts.Length < 2) return null;

        var method = reqParts[0].ToUpperInvariant();
        var fullTarget = reqParts[1];
        var qIdx = fullTarget.IndexOf('?');
        var path = qIdx >= 0 ? fullTarget[..qIdx] : fullTarget;
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (qIdx >= 0 && qIdx + 1 < fullTarget.Length)
        {
            foreach (var pair in fullTarget[(qIdx + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                if (eq > 0)
                {
                    var k = Uri.UnescapeDataString(pair[..eq]);
                    var v = Uri.UnescapeDataString(pair[(eq + 1)..]);
                    query[k] = v;
                }
            }
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            var k = lines[i][..colon].Trim().ToLowerInvariant();
            var v = lines[i][(colon + 1)..].Trim();
            headers[k] = v;
        }

        return (method, path, query, headers);
    }

    private static async Task WriteJsonAsync(NetworkStream stream, int code, string reason, object payload, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(payload);
        var body = Encoding.UTF8.GetBytes(json);
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {code} {reason}\r\n" +
            "Content-Type: application/json; charset=utf-8\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Connection: close\r\n\r\n");
        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static bool PinMatches(string provided, string expected)
    {
        if (string.IsNullOrEmpty(expected)) return false;
        var a = Encoding.UTF8.GetBytes(provided ?? string.Empty);
        var b = Encoding.UTF8.GetBytes(expected);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Where(c => !invalid.Contains(c)).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? $"Ses_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.m4a" : cleaned;
    }

    private static string GetMimeType(string ext) => ext switch
    {
        ".mp4" => "video/mp4",
        ".mkv" => "video/x-matroska",
        ".mov" => "video/quicktime",
        ".webm" => "video/webm",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".m4a" => "audio/mp4",
        ".wav" => "audio/wav",
        _ => "application/octet-stream"
    };
}
