using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using MedalLite.Models;

namespace MedalLite.Services;

// FFmpeg tabanlı masaüstü + oyun (DXGI ddagrab + NVENC) halka tampon (ring buffer) kayıt servisi
public sealed class FFmpegService : IDisposable
{
    private Process? _recorderProcess;
    private IntPtr _jobHandle = IntPtr.Zero;
    private WgcCaptureService? _wgcCapture;
    private WasapiLoopbackService? _wasapiLoopback;
    private AppConfig _config;
    private readonly object _lock = new();
    private bool _isSaving;
    private bool _timerPeriodActive;
    private bool _stopRequested;
    private int _autoRestartCount;
    private const int MaxAutoRestarts = 5;
    private string _lastError = string.Empty;

    public bool IsRecording
    {
        get
        {
            lock (_lock)
                return _recorderProcess != null && !_recorderProcess.HasExited;
        }
    }

    public string LastError => _lastError;
    public event Action<bool>? RecordingStateChanged;
    public event Action<string>? StatusMessage;

    public string BufferDir => Path.Combine(_config.OutputDirectory, ".buffer");
    public string SessionBufferDir => Path.Combine(BufferDir, $"s_{Environment.ProcessId}");
    public string ThumbsDir => Path.Combine(_config.OutputDirectory, ".thumbs");

    public FFmpegService(AppConfig config)
    {
        _config = config;
        EnsureDirectories();
    }

    public void UpdateConfig(AppConfig config)
    {
        _config = config;
        EnsureDirectories();
    }

    private void EnsureDirectories()
    {
        Directory.CreateDirectory(_config.OutputDirectory);
        Directory.CreateDirectory(BufferDir);
        Directory.CreateDirectory(SessionBufferDir);
        Directory.CreateDirectory(ThumbsDir);
    }

    // Sistemdeki DirectShow ses cihazlarını listeler
    public static List<string> ListAudioDevices(string ffmpegPath)
    {
        var devices = new List<string>();
        if (!File.Exists(ffmpegPath))
            return devices;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = "-hide_banner -list_devices true -f dshow -i dummy",
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
                StandardErrorEncoding = Encoding.UTF8
            };

            using var proc = Process.Start(psi);
            if (proc == null) return devices;

            var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(8000);

            var regex = new Regex("\"([^\"]+)\"\\s+\\(audio\\)");
            foreach (Match match in regex.Matches(stderr))
            {
                var name = match.Groups[1].Value;
                if (!devices.Contains(name))
                    devices.Add(name);
            }
        }
        catch
        {
            // Cihaz listeleme başarısız olursa boş liste dön
        }

        return devices;
    }

    private static string? _cachedAutoEncoder;
    private static string? _cachedAutoEncoderFfmpegPath;

    // Ekran kartına göre gerçekten çalışan en iyi H.264 kodlayıcıyı test ederek bulur.
    public static string ResolveEncoder(string ffmpegPath, string? preferredEncoder)
    {
        var pref = preferredEncoder?.Trim().ToLowerInvariant() ?? "auto";
        if (pref is "h264_nvenc" or "h264_amf" or "h264_qsv" or "libx264")
            return pref;

        if (!string.IsNullOrEmpty(_cachedAutoEncoder) &&
            string.Equals(_cachedAutoEncoderFfmpegPath, ffmpegPath, StringComparison.OrdinalIgnoreCase))
            return _cachedAutoEncoder;

        string[] candidates = ["h264_nvenc", "h264_amf", "h264_qsv", "libx264"];
        foreach (var enc in candidates)
        {
            if (ProbeEncoder(ffmpegPath, enc))
            {
                _cachedAutoEncoder = enc;
                _cachedAutoEncoderFfmpegPath = ffmpegPath;
                DiagLog.Write($"ENCODER AUTO-SELECT: {enc}");
                return enc;
            }
        }

        _cachedAutoEncoder = "libx264";
        _cachedAutoEncoderFfmpegPath = ffmpegPath;
        return "libx264";
    }

    public static string GetEncoderShortLabel(string encoder) => encoder switch
    {
        "h264_nvenc" => "NVENC",
        "h264_amf" => "AMF",
        "h264_qsv" => "QSV",
        "libx264" => "x264",
        _ => encoder
    };

    private static bool ProbeEncoder(string ffmpegPath, string encoder)
    {
        try
        {
            var pixFmt = encoder == "h264_qsv" ? "nv12" : "yuv420p";
            var extra = encoder == "h264_amf"
                ? "-usage lowlatency -quality speed"
                : (encoder == "h264_nvenc" ? "-preset p1" : "-preset veryfast");

            var args = $"-hide_banner -loglevel error -f lavfi -i color=c=black:s=256x256:d=0.1 -frames:v 1 -pix_fmt {pixFmt} -c:v {encoder} {extra} -f null -";
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc == null) return false;

            var stderrTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(6000))
            {
                try { proc.Kill(true); } catch { }
                DiagLog.Write($"ENCODER PROBE {encoder}: TIMEOUT");
                return false;
            }
            var err = stderrTask.GetAwaiter().GetResult();
            var ok = proc.ExitCode == 0;
            DiagLog.Write(ok ? $"ENCODER PROBE {encoder}: OK" : $"ENCODER PROBE {encoder}: FAIL ({err.Trim().Replace("\r", " ").Replace("\n", " | ")})");
            return ok;
        }
        catch (Exception ex)
        {
            DiagLog.Write($"ENCODER PROBE {encoder}: EXC {ex.Message}");
            return false;
        }
    }

    public bool StartRecording()
    {
        lock (_lock)
        {
            if (IsRecording)
                return true;

            var resolvedFfmpeg = _config.ResolveFfmpegPath();
            if (string.IsNullOrEmpty(resolvedFfmpeg) || !File.Exists(resolvedFfmpeg))
            {
                _lastError = "FFmpeg bulunamadı. Lütfen 'winget install ffmpeg' ile kurup uygulamayı yeniden açın.";
                StatusMessage?.Invoke(_lastError);
                return false;
            }

            EnsureDirectories();
            CleanBuffer();
            StopWgc();
            StopWasapi();
            _stopRequested = false;

            var selectedEncoder = ResolveEncoder(_config.FfmpegPath, _config.VideoEncoder);
            var args = BuildRecorderArguments(selectedEncoder, out var skippedWarning, out var newWgc, out var newWasapi);
            _wgcCapture = newWgc;
            _wasapiLoopback = newWasapi;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = _config.FfmpegPath,
                    Arguments = args,
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                var errTail = new Queue<string>();

                // -progress pipe:1 çıktısından saniyelik frame/dup/drop artışı ve speed okuma
                long curFrame = 0, curDup = 0, curDrop = 0;
                long prevFrame = 0, prevDup = 0, prevDrop = 0;
                int zeroFrameStreak = 0;
                bool stallRestartTriggered = false;
                string curSpeed = "?";
                var progSw = Stopwatch.StartNew();

                proc.OutputDataReceived += (_, e) =>
                {
                    var line = e.Data;
                    if (string.IsNullOrWhiteSpace(line)) return;

                    var eq = line.IndexOf('=');
                    if (eq <= 0) return;

                    var key = line[..eq].Trim();
                    var val = line[(eq + 1)..].Trim();

                    switch (key)
                    {
                        case "frame":
                            long.TryParse(val, out curFrame);
                            break;
                        case "dup_frames":
                            long.TryParse(val, out curDup);
                            break;
                        case "drop_frames":
                            long.TryParse(val, out curDrop);
                            break;
                        case "speed":
                            curSpeed = val;
                            break;
                        case "progress":
                            if (progSw.Elapsed.TotalSeconds >= 1.0)
                            {
                                var dFrame = curFrame - prevFrame;
                                var dDup = curDup - prevDup;
                                var dDrop = curDrop - prevDrop;
                                var yeni = dFrame - dDup;
                                prevFrame = curFrame;
                                prevDup = curDup;
                                prevDrop = curDrop;
                                progSw.Restart();
                                DiagLog.Write($"ffmpeg +frame={dFrame} +dup={dDup} +drop={dDrop} yeni={yeni} speed={curSpeed}");

                                // Video akışı donarsa (5 sn üst üste +frame=0) otomatik yeniden başlat
                                if (curFrame > 0 && dFrame == 0)
                                {
                                    zeroFrameStreak++;
                                    if (zeroFrameStreak >= 5 && !stallRestartTriggered && !_stopRequested)
                                    {
                                        stallRestartTriggered = true;
                                        DiagLog.Write("FFMPEG VIDEO STALL DETECTED (5s frame=0) -> AUTO-RESTART");
                                        _ = Task.Run(() =>
                                        {
                                            try
                                            {
                                                bool shouldRestart;
                                                lock (_lock)
                                                    shouldRestart = ReferenceEquals(_recorderProcess, proc) && !_stopRequested;
                                                if (shouldRestart)
                                                {
                                                    StopRecording();
                                                    StartRecording();
                                                }
                                            }
                                            catch { }
                                        });
                                    }
                                }
                                else
                                {
                                    zeroFrameStreak = 0;
                                }
                            }
                            break;
                    }
                };

                proc.ErrorDataReceived += (_, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                    {
                        lock (errTail)
                        {
                            errTail.Enqueue(e.Data);
                            if (errTail.Count > 12) errTail.Dequeue();
                        }
                    }
                };

                proc.Exited += (_, _) =>
                {
                    string tail;
                    lock (errTail)
                        tail = string.Join(" | ", errTail);
                    DiagLog.Write($"FFMPEG KAPANDI {tail}");

                    string? errorToShow = null;
                    bool shouldAutoRestart = false;
                    lock (_lock)
                    {
                        if (ReferenceEquals(_recorderProcess, proc))
                        {
                            _recorderProcess = null;
                            DisableHighResTimer();
                            StopWgc();
                            StopWasapi();
                            if (!string.IsNullOrWhiteSpace(tail))
                            {
                                _lastError = tail;
                                errorToShow = tail;
                            }

                            // Ekran kilidi, alt-tab veya çözünürlük değişiminde ddagrab koparsa otomatik yeniden başlat
                            if (!_stopRequested &&
                                _autoRestartCount < MaxAutoRestarts &&
                                (tail.Contains("887a0026", StringComparison.OrdinalIgnoreCase) ||
                                 tail.Contains("AcquireNextFrame", StringComparison.OrdinalIgnoreCase)))
                            {
                                _autoRestartCount++;
                                shouldAutoRestart = true;
                            }
                        }
                    }

                    RecordingStateChanged?.Invoke(false);
                    if (shouldAutoRestart)
                    {
                        DiagLog.Write($"FFMPEG AUTO-RESTART deneme={_autoRestartCount}/{MaxAutoRestarts}");
                        StatusMessage?.Invoke("Yakalama koptu, kayıt otomatik yeniden başlatılıyor...");
                        _ = Task.Delay(2000).ContinueWith(_ =>
                        {
                            if (!_stopRequested)
                                StartRecording();
                        });
                    }
                    else if (!string.IsNullOrWhiteSpace(errorToShow))
                    {
                        StatusMessage?.Invoke($"Kayıt hatası: {errorToShow}");
                    }
                };

                if (!proc.Start())
                {
                    StopWgc();
                    StopWasapi();
                    _lastError = "FFmpeg başlatılamadı.";
                    return false;
                }

                // Windows Oyun Modu / %99 GPU oyun yükünde ddagrab yakalama döngüsünün aç kalmasını önle
                try { proc.PriorityClass = ProcessPriorityClass.High; } catch { }
                EnableHighResTimer();
                RaiseGpuPriority(Process.GetCurrentProcess(), "MedalLite", _config.UseRealtimeGpuPriority);
                // ffmpeg GPU'yu henüz açmadan çağrı hata veriyor olabilir; 3 sn sonra dene
                var useRealtime = _config.UseRealtimeGpuPriority;
                _ = Task.Delay(3000).ContinueWith(_ => RaiseGpuPriority(proc, "ffmpeg", useRealtime));
                DiagLog.Write($"KAYIT {args}");

                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
                AttachToKillOnCloseJob(proc);
                _recorderProcess = proc;
                _lastError = string.Empty;
                _autoRestartCount = 0;
                RecordingStateChanged?.Invoke(true);
                var engineLabel = _wgcCapture != null ? "WGC" : "DXGI";
                var encLabel = GetEncoderShortLabel(selectedEncoder);
                var status = $"Arka plan kaydı aktif ({_config.Resolution} {_config.FrameRate} FPS • {engineLabel} + {encLabel}).";
                if (!string.IsNullOrWhiteSpace(skippedWarning))
                    status += $" {skippedWarning}";
                StatusMessage?.Invoke(status);
                return true;
            }
            catch (Exception ex)
            {
                StopWgc();
                StopWasapi();
                _lastError = ex.Message;
                StatusMessage?.Invoke($"Kayıt başlatılamadı: {ex.Message}");
                return false;
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [System.Runtime.InteropServices.DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern int D3DKMTSetProcessSchedulingPriorityClass(IntPtr hProcess, int priority);

    private static bool IsRunningAsAdmin()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var principal = new System.Security.Principal.WindowsPrincipal(identity);
            return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    // OBS'in kullandığı süreç düzeyinde GPU önceliği (4 = High, 5 = Realtime). Realtime için yönetici izni gerekir.
    private static void RaiseGpuPriority(Process p, string name, bool allowRealtime)
    {
        try
        {
            var isAdmin = IsRunningAsAdmin();
            var target = (allowRealtime && isAdmin) ? 5 : 4;
            var label = target == 5 ? "Realtime" : "High";
            var status = D3DKMTSetProcessSchedulingPriorityClass(p.Handle, target);
            DiagLog.Write($"GPU onceligi {name}: hedef={label}({target}) admin={isAdmin} ayar={allowRealtime} durum=0x{status:X8}");
        }
        catch (Exception ex) { DiagLog.Write($"GPU onceligi {name}: {ex.Message}"); }
    }

    private void EnableHighResTimer()
    {
        if (!_timerPeriodActive)
        {
            try { timeBeginPeriod(1); _timerPeriodActive = true; } catch { }
        }
    }

    private void DisableHighResTimer()
    {
        if (_timerPeriodActive)
        {
            try { timeEndPeriod(1); } catch { }
            _timerPeriodActive = false;
        }
    }

    private void StopWgc()
    {
        var w = _wgcCapture;
        _wgcCapture = null;
        if (w != null)
        {
            try { w.Dispose(); } catch { }
        }
    }

    private void StopWasapi()
    {
        var w = _wasapiLoopback;
        _wasapiLoopback = null;
        if (w != null)
        {
            try { w.Dispose(); } catch { }
        }
    }

    private string BuildRecorderArguments(string encoder, out string? skippedWarning, out WgcCaptureService? wgc, out WasapiLoopbackService? wasapi)
    {
        wgc = null;
        wasapi = null;
        var sb = new StringBuilder();
        var segSec = Math.Clamp(_config.SegmentDurationSeconds, 1, 5);
        var fps = Math.Clamp(_config.FrameRate, 15, 120);
        var bitrate = Math.Clamp(_config.VideoBitrateMbps, 4, 50);
        // Hedef klip süresinden biraz daha fazla segment tut (güvenli pay)
        var wrapCount = Math.Max(10, (int)Math.Ceiling((_config.ClipDurationSeconds + 12.0) / segSec));

        sb.Append("-hide_banner -loglevel error -progress pipe:1 ");

        var wantWgc = !string.Equals(_config.CaptureEngine, "ddagrab", StringComparison.OrdinalIgnoreCase);
        var useWgc = false;
        var warnings = new List<string>();

        if (wantWgc)
        {
            try
            {
                wgc = new WgcCaptureService(fps);
                useWgc = true;
            }
            catch (Exception ex)
            {
                wgc?.Dispose();
                wgc = null;
                warnings.Add($"WGC başlatılamadı, ddagrab kullanılıyor: {ex.Message}");
            }
        }

        if (useWgc && wgc != null)
        {
            // WGC + SetGPUThreadPriority(7): rawvideo BGRA pipe (küçük kuyruk = düşük RAM)
            sb.Append($"-thread_queue_size 8 -f rawvideo -pixel_format bgra -video_size {wgc.Width}x{wgc.Height} -framerate {fps} -i \"{wgc.PipePath}\" ");
        }
        else
        {
            // Yedek motor: DXGI Desktop Duplication (ddagrab)
            sb.Append($"-thread_queue_size 1024 -f lavfi -i \"ddagrab=framerate={fps}:draw_mouse=1:dup_frames=0\" ");
        }

        var wantDesktop = _config.RecordDesktopAudio;
        var wantMic = _config.RecordMicrophone;
        var hasAudio = false;

        if (wantDesktop || wantMic)
        {
            // Tek bir C# WASAPI mikser borusu (dshow darboğazı olmadan tam 60 FPS video + pürüzsüz ses)
            wasapi = new WasapiLoopbackService(wantDesktop, wantMic, _config.MicrophoneDevice);
            if (!string.IsNullOrWhiteSpace(wasapi.WarningMessage))
                warnings.Add(wasapi.WarningMessage);
            if (wasapi.DesktopActive || wasapi.MicActive)
            {
                sb.Append($"-thread_queue_size 2048 -f s16le -ar {wasapi.SampleRate} -ac {wasapi.Channels} -i \"{wasapi.PipePath}\" ");
                hasAudio = true;
            }
            else
            {
                wasapi.Dispose();
                wasapi = null;
            }
        }

        skippedWarning = warnings.Count > 0 ? string.Join(" ", warnings) : null;

        if (hasAudio && wasapi != null && wasapi.IsMultiTrack)
        {
            // Tek 6-kanallı pipe'ı FFmpeg içinde deadlock olmadan 3 stereo AAC kanala böl
            sb.Append("-filter_complex \"[1:a]asplit=3[s1][s2][s3];[s1]pan=stereo|c0=c0|c1=c1[amix];[s2]pan=stereo|c0=c2|c1=c3[adesk];[s3]pan=stereo|c0=c4|c1=c5[amic]\" ");
            sb.Append("-map 0:v -map \"[amix]\" -map \"[adesk]\" -map \"[amic]\" ");
        }
        else if (hasAudio)
            sb.Append("-map 0:v -map 1:a ");
        else
            sb.Append("-map 0:v ");

        // Çözünürlük kontrolü: DPI ölçeklemesinden (125%/150%) etkilenmemek için fiziksel piksel yüksekliğini al
        var res = _config.Resolution?.Trim() ?? "1080p";
        int? targetHeight = res switch
        {
            "720p" => 720,
            "1080p" => 1080,
            "1440p" => 1440,
            _ => null
        };
        var sourceHeight = useWgc && wgc != null ? wgc.Height : GetPhysicalPrimaryScreenHeight();
        var needsScale = targetHeight.HasValue && targetHeight.Value < sourceHeight;
        var targetPixFmt = encoder switch
        {
            "h264_amf" or "h264_qsv" => "nv12",
            _ => "yuv420p"
        };

        if (useWgc)
        {
            // NVENC ve AMF BGRA rawvideo'yu doğrudan alabilir; ölçekleme veya QSV/x264 için dönüştür
            if (needsScale)
                sb.Append($"-vf \"scale=-2:{targetHeight!.Value},format={targetPixFmt}\" ");
            else if (encoder is "h264_qsv" or "libx264")
                sb.Append($"-vf \"format={targetPixFmt}\" ");
        }
        else
        {
            // ddagrab d3d11 GPU dokusu üretir: NVENC ve AMF ölçekleme yoksa sıfır-kopya alabilir
            if (needsScale)
                sb.Append($"-vf \"hwdownload,format=bgra,scale=-2:{targetHeight!.Value},format={targetPixFmt}\" ");
            else if (encoder is "h264_qsv" or "libx264")
                sb.Append($"-vf \"hwdownload,format=bgra,format={targetPixFmt}\" ");
        }

        // Video kodlama: NVIDIA (NVENC), AMD (AMF), Intel (QSV) veya CPU (libx264)
        var gop = fps * segSec;
        var encoderArgs = encoder switch
        {
            // AMD Radeon: düşük gecikmeli AMF hız profili (eski/yeni FFmpeg sürümleriyle uyumlu)
            "h264_amf" => $"-c:v h264_amf -usage lowlatency -quality speed -rc cbr -b:v {bitrate}M -maxrate {bitrate + 4}M -bufsize {bitrate * 2}M -bf 0 -g {gop} -force_key_frames \"expr:gte(t,n_forced*{segSec})\" ",
            // Intel QuickSync: çok hızlı ön ayar + düşük tampon gecikmesi
            "h264_qsv" => $"-c:v h264_qsv -preset veryfast -async_depth 1 -b:v {bitrate}M -maxrate {bitrate + 4}M -bufsize {bitrate * 2}M -bf 0 -g {gop} -force_key_frames \"expr:gte(t,n_forced*{segSec})\" ",
            // CPU yedek kodlayıcı: donanım kodlayıcı yoksa düşük gecikmeli x264
            "libx264" => $"-c:v libx264 -preset veryfast -tune zerolatency -b:v {bitrate}M -maxrate {bitrate + 4}M -bufsize {bitrate * 2}M -bf 0 -g {gop} -keyint_min {gop} -sc_threshold 0 -force_key_frames \"expr:gte(t,n_forced*{segSec})\" ",
            // NVIDIA (varsayılan, mevcut kanıtlanmış ayar)
            _ => $"-c:v h264_nvenc -preset p1 -tune ll -zerolatency 1 -rc cbr -b:v {bitrate}M -maxrate {bitrate + 4}M -bufsize {bitrate * 2}M -bf 0 -g {gop} -keyint_min {gop} -force_key_frames \"expr:gte(t,n_forced*{segSec})\" "
        };
        sb.Append($"-fps_mode cfr -r {fps} {encoderArgs}");

        if (hasAudio)
            sb.Append("-c:a aac -b:a 160k -ar 48000 -ac 2 ");

        // Ring buffer segment çıkışı: bu oturuma özel klasörde zaman damgalarını sıfırlamadan yaz
        var segPattern = Path.Combine(SessionBufferDir, "seg_%05d.ts").Replace('\\', '/');
        sb.Append($"-f segment -segment_time {segSec} -segment_wrap {wrapCount} \"{segPattern}\"");

        return sb.ToString();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

    // DPI ölçeklemesinden (125%, 150% vb.) bağımsız gerçek fiziksel ekran yüksekliğini döndürür
    private static int GetPhysicalPrimaryScreenHeight()
    {
        try
        {
            const int DesktopVertRes = 117; // DESKTOPVERTRES
            var hdc = GetDC(IntPtr.Zero);
            if (hdc != IntPtr.Zero)
            {
                try
                {
                    var h = GetDeviceCaps(hdc, DesktopVertRes);
                    if (h >= 480) return h;
                }
                finally
                {
                    ReleaseDC(IntPtr.Zero, hdc);
                }
            }
            return GetSystemMetrics(1);
        }
        catch
        {
            return Screen.PrimaryScreen?.Bounds.Height ?? 1080;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int infoType, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    // MedalLite beklenmedik şekilde kapanırsa FFmpeg'in arka planda yetim kalmasını önler
    private void AttachToKillOnCloseJob(Process proc)
    {
        try
        {
            if (_jobHandle == IntPtr.Zero)
            {
                _jobHandle = CreateJobObject(IntPtr.Zero, null);
                if (_jobHandle != IntPtr.Zero)
                {
                    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION (x64 boyutu: 144 byte, LimitFlags offset: 16)
                    var info = new byte[144];
                    BitConverter.GetBytes(0x00002000).CopyTo(info, 16); // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                    var ptr = System.Runtime.InteropServices.Marshal.AllocHGlobal(info.Length);
                    try
                    {
                        System.Runtime.InteropServices.Marshal.Copy(info, 0, ptr, info.Length);
                        SetInformationJobObject(_jobHandle, 9, ptr, (uint)info.Length);
                    }
                    finally
                    {
                        System.Runtime.InteropServices.Marshal.FreeHGlobal(ptr);
                    }
                }
            }
            if (_jobHandle != IntPtr.Zero)
                AssignProcessToJobObject(_jobHandle, proc.Handle);
        }
        catch { }
    }

    public void StopRecording()
    {
        Process? proc;
        lock (_lock)
        {
            _stopRequested = true;
            proc = _recorderProcess;
            _recorderProcess = null;
            DisableHighResTimer();
            StopWgc();
            StopWasapi();
        }

        if (proc == null)
            return;

        try
        {
            if (!proc.HasExited)
            {
                try
                {
                    proc.StandardInput.WriteLine("q");
                    proc.StandardInput.Flush();
                }
                catch { }

                if (!proc.WaitForExit(2000))
                    proc.Kill(true);
            }
        }
        catch { }
        finally
        {
            proc.Dispose();
            RecordingStateChanged?.Invoke(false);
            StatusMessage?.Invoke("Kayıt durduruldu.");
        }
    }

    private void CleanBuffer()
    {
        try
        {
            if (!Directory.Exists(BufferDir)) return;
            foreach (var file in Directory.GetFiles(BufferDir, "seg_*.ts"))
            {
                try { File.Delete(file); } catch { }
            }
            foreach (var dir in Directory.GetDirectories(BufferDir, "s_*"))
            {
                try { Directory.Delete(dir, true); } catch { }
            }
            Directory.CreateDirectory(SessionBufferDir);
        }
        catch { }
    }

    // Son N saniyelik segmentleri birleştirip tek bir MP4 klibi kaydeder
    public async Task<string?> SaveClipAsync(int durationSeconds)
    {
        lock (_lock)
        {
            if (_isSaving)
            {
                StatusMessage?.Invoke("Zaten bir klip kaydediliyor...");
                return null;
            }
            _isSaving = true;
        }

        string? concatListPath = null;
        string? savedOutputFile = null;
        try
        {
            EnsureDirectories();
            var segSec = Math.Clamp(_config.SegmentDurationSeconds, 1, 5);
            var neededCount = Math.Max(1, (int)Math.Ceiling((double)durationSeconds / segSec));

            var cutoffUtc = DateTime.UtcNow.AddSeconds(-(durationSeconds + 20));
            var allSegments = Directory.GetFiles(SessionBufferDir, "seg_*.ts")
                .Select(p => new FileInfo(p))
                .Where(f => f.Length > 1024 && f.LastWriteTimeUtc >= cutoffUtc)
                .OrderBy(f => f.LastWriteTimeUtc)
                .ToList();

            if (allSegments.Count == 0)
            {
                DiagLog.Write($"KLIP BASARISIZ: tamponda segment yok (dir={SessionBufferDir})");
                StatusMessage?.Invoke("Tamponda henüz klip verisi yok. Kaydın açık olduğundan emin olun.");
                return null;
            }

            // En yeni dosya hâlâ yazılıyor olabilir; yeterli segment varsa onu hariç tut
            if (allSegments.Count > 1 && (DateTime.UtcNow - allSegments[^1].LastWriteTimeUtc).TotalMilliseconds < 1500)
                allSegments.RemoveAt(allSegments.Count - 1);

            var selected = allSegments.TakeLast(neededCount).ToList();
            if (selected.Count == 0)
            {
                DiagLog.Write("KLIP BASARISIZ: secilen segment listesi bos");
                return null;
            }

            var timestamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            var outputFile = Path.Combine(_config.OutputDirectory, $"Klip_{timestamp}.mp4");
            concatListPath = Path.Combine(SessionBufferDir, $"concat_{Guid.NewGuid():N}.txt");

            // FFmpeg concat listesi (BOM'suz UTF-8 gerekir, aksi halde FFmpeg ilk satırı reddeder)
            var lines = selected.Select(f => $"file '{f.FullName.Replace("\\", "/").Replace("'", "'\\''")}'");
            await File.WriteAllLinesAsync(concatListPath, lines, new UTF8Encoding(false));

            // Sürekli PTS'li segmentleri ve tüm ses kanallarını (-map 0) kayıpsız birleştir
            var args = $"-hide_banner -loglevel error -f concat -safe 0 -i \"{concatListPath}\" -map 0 -t {durationSeconds} -c copy -avoid_negative_ts make_zero -movflags +faststart -y \"{outputFile}\"";
            var ok = await RunFfmpegOnceAsync(args, 30000);
            if (!ok || !File.Exists(outputFile))
            {
                DiagLog.Write($"KLIP BASARISIZ: ffmpeg concat hata (out={Path.GetFileName(outputFile)})");
                StatusMessage?.Invoke("Klip birleştirme başarısız oldu.");
                return null;
            }

            savedOutputFile = outputFile;
            DiagLog.Write($"KLIP {Path.GetFileName(outputFile)} (seg={selected.Count})");
            StatusMessage?.Invoke($"Klip kaydedildi: {Path.GetFileName(outputFile)}");
        }
        catch (Exception ex)
        {
            DiagLog.Write($"KLIP HATA: {ex.Message}");
            StatusMessage?.Invoke($"Klip kaydedilirken hata: {ex.Message}");
            return null;
        }
        finally
        {
            if (!string.IsNullOrEmpty(concatListPath) && File.Exists(concatListPath))
            {
                try { File.Delete(concatListPath); } catch { }
            }
            lock (_lock)
                _isSaving = false;
        }

        // Küçük resmi kilit dışındayken üret ki ardışık F8 basımları bloke olmasın
        if (savedOutputFile != null)
            await GenerateThumbnailAsync(savedOutputFile);

        return savedOutputFile;
    }

    public async Task GenerateThumbnailAsync(string videoPath)
    {
        try
        {
            var baseName = Path.GetFileNameWithoutExtension(videoPath);
            var thumbPath = Path.Combine(ThumbsDir, $"{baseName}.jpg");
            var args = $"-hide_banner -loglevel error -ss 00:00:01 -i \"{videoPath}\" -frames:v 1 -vf \"scale=360:-1\" -q:v 4 -y \"{thumbPath}\"";
            var ok = await RunFfmpegOnceAsync(args, 10000);
            if (!ok || !File.Exists(thumbPath))
            {
                // 1. saniyede kare yoksa ilk kareyi al
                args = $"-hide_banner -loglevel error -i \"{videoPath}\" -frames:v 1 -vf \"scale=360:-1\" -q:v 4 -y \"{thumbPath}\"";
                await RunFfmpegOnceAsync(args, 10000);
            }
        }
        catch { }
    }

    // Hızlı ve hafif ekran görüntüsü (PNG)
    public string? TakeScreenshot()
    {
        try
        {
            EnsureDirectories();
            var bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            var timestamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            var outputFile = Path.Combine(_config.OutputDirectory, $"SS_{timestamp}.png");

            using var bmp = new Bitmap(bounds.Width, bounds.Height);
            using (var g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
            }
            bmp.Save(outputFile, ImageFormat.Png);

            DiagLog.Write($"SS {Path.GetFileName(outputFile)} ({bounds.Width}x{bounds.Height})");
            StatusMessage?.Invoke($"Ekran görüntüsü alındı: {Path.GetFileName(outputFile)}");
            return outputFile;
        }
        catch (Exception ex)
        {
            DiagLog.Write($"SS HATA: {ex.Message}");
            StatusMessage?.Invoke($"Ekran görüntüsü alınamadı: {ex.Message}");
            return null;
        }
    }

    private async Task<bool> RunFfmpegOnceAsync(string args, int timeoutMs)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _config.FfmpegPath,
            Arguments = args,
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        using var proc = Process.Start(psi);
        if (proc == null) return false;

        // Boru dolup FFmpeg'i kilitlememesi için stderr'i arka planda boşalt
        var stderrTask = proc.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            if (proc.ExitCode != 0 && !string.IsNullOrWhiteSpace(stderr))
                DiagLog.Write($"FFMPEG ONCE ERR code={proc.ExitCode}: {stderr.Trim()}");
            return proc.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            DiagLog.Write($"FFMPEG ONCE TIMEOUT ({timeoutMs}ms)");
            try { proc.Kill(true); } catch { }
            return false;
        }
    }

    public void Dispose()
    {
        StopRecording();
        if (_jobHandle != IntPtr.Zero)
        {
            try { CloseHandle(_jobHandle); } catch { }
            _jobHandle = IntPtr.Zero;
        }
    }
}
