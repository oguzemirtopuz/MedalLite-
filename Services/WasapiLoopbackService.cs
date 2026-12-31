using System.Diagnostics;
using System.IO.Pipes;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MedalLite.Services;

// Tek bir 48 kHz stereo s16le named pipe üzerinden masaüstü/oyun/Discord sesini (WASAPI Loopback)
// ve mikrofonu (WASAPI Capture) FFmpeg'in dshow darboğazına girmeden C# içinde miksleyip aktarır.
public sealed class WasapiLoopbackService : IDisposable
{
    public const int TargetSampleRate = 48000;
    public const int TargetChannels = 2;
    private const int BytesPerFrame = TargetChannels * 2; // s16le stereo = 4 byte/frame

    private readonly string _pipeName;
    private readonly NamedPipeServerStream _pipeServer;
    private readonly string _desktopPipeName;
    private readonly NamedPipeServerStream? _desktopPipeServer;
    private readonly string _micPipeName;
    private readonly NamedPipeServerStream? _micPipeServer;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _pumpTask;

    private readonly bool _recordDesktop;
    private readonly bool _recordMic;
    private readonly string? _micDeviceName;

    private WasapiLoopbackCapture? _desktopCapture;
    private WasapiCapture? _micCapture;

    private readonly FloatRingBuffer _desktopRing = new(TargetSampleRate * 2); // 2 sn kapasite (stereo float)
    private readonly FloatRingBuffer _micRing = new(TargetSampleRate * 2);

    private double _desktopResamplePos;
    private double _micResamplePos;
    private readonly object _desktopResampleLock = new();
    private readonly object _micResampleLock = new();

    private volatile bool _connected;
    private bool _disposed;

    public string PipePath => $@"\\.\pipe\{_pipeName}";
    public string DesktopPipePath => $@"\\.\pipe\{_desktopPipeName}";
    public string MicPipePath => $@"\\.\pipe\{_micPipeName}";
    public int SampleRate => TargetSampleRate;
    public int Channels => TargetChannels;
    public bool DesktopActive { get; private set; }
    public bool MicActive { get; private set; }
    public bool IsMultiTrack => _desktopPipeServer != null && _micPipeServer != null;
    public string? WarningMessage { get; private set; }

    public WasapiLoopbackService(bool recordDesktop, bool recordMic, string? micDeviceName = null)
    {
        _recordDesktop = recordDesktop;
        _recordMic = recordMic;
        _micDeviceName = micDeviceName;

        _pipeName = $"MedalLiteAudio_{Guid.NewGuid():N}";
        _desktopPipeName = $"MedalLiteDesktop_{Guid.NewGuid():N}";
        _micPipeName = $"MedalLiteMic_{Guid.NewGuid():N}";
        _pipeServer = new NamedPipeServerStream(
            _pipeName,
            PipeDirection.Out,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            0,
            262144);

        var warnings = new List<string>();

        if (_recordDesktop)
        {
            try
            {
                _desktopCapture = new WasapiLoopbackCapture();
                _desktopCapture.DataAvailable += OnDesktopData;
                _desktopCapture.RecordingStopped += (_, _) => { DesktopActive = false; };
                DesktopActive = true;
            }
            catch
            {
                DesktopActive = false;
                warnings.Add("Masaüstü sesi başlatılamadı");
            }
        }

        if (_recordMic)
        {
            try
            {
                var micDevice = FindCaptureDevice(_micDeviceName);
                _micCapture = micDevice != null ? new WasapiCapture(micDevice) : new WasapiCapture();
                _micCapture.DataAvailable += OnMicData;
                _micCapture.RecordingStopped += (_, _) => { MicActive = false; };
                MicActive = true;
            }
            catch
            {
                MicActive = false;
                warnings.Add("Mikrofon bulunamadı");
            }
        }

        if (warnings.Count > 0)
            WarningMessage = $"({string.Join(", ", warnings)} - atlandı)";

        // Hem masaüstü hem mikrofon aktifse DaVinci Resolve için 3 ayrı kanal (Mix + Dış Sesler + Mikrofon) aç
        if (DesktopActive && MicActive)
        {
            _desktopPipeServer = new NamedPipeServerStream(
                _desktopPipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 262144);
            _micPipeServer = new NamedPipeServerStream(
                _micPipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 262144);
        }

        _pumpTask = Task.Run(RunPumpAsync);
    }

    public static List<string> ListCaptureDevices()
    {
        var list = new List<string>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
            foreach (var dev in devices)
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(dev.FriendlyName) && !list.Contains(dev.FriendlyName))
                        list.Add(dev.FriendlyName);
                }
                finally
                {
                    dev.Dispose();
                }
            }
        }
        catch { }
        return list;
    }

    private static MMDevice? FindCaptureDevice(string? friendlyName)
    {
        using var enumerator = new MMDeviceEnumerator();
        if (!string.IsNullOrWhiteSpace(friendlyName))
        {
            var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
            MMDevice? match = null;
            foreach (var dev in devices)
            {
                if (match == null &&
                    (string.Equals(dev.FriendlyName, friendlyName, StringComparison.OrdinalIgnoreCase) ||
                     dev.FriendlyName.Contains(friendlyName, StringComparison.OrdinalIgnoreCase) ||
                     friendlyName.Contains(dev.FriendlyName, StringComparison.OrdinalIgnoreCase)))
                {
                    match = dev;
                }
                else
                {
                    dev.Dispose();
                }
            }
            if (match != null) return match;
        }

        try { return enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications); }
        catch { return enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia); }
    }

    private async Task RunPumpAsync()
    {
        try
        {
            var connectTasks = new List<Task> { _pipeServer.WaitForConnectionAsync(_cts.Token) };
            if (_desktopPipeServer != null) connectTasks.Add(_desktopPipeServer.WaitForConnectionAsync(_cts.Token));
            if (_micPipeServer != null) connectTasks.Add(_micPipeServer.WaitForConnectionAsync(_cts.Token));
            await Task.WhenAll(connectTasks).ConfigureAwait(false);
            _connected = true;

            try { _desktopCapture?.StartRecording(); } catch { DesktopActive = false; }
            try { _micCapture?.StartRecording(); } catch { MicActive = false; }

            var sw = Stopwatch.StartNew();
            long framesSent = 0;

            // Geçici karıştırma tamponları (maks 100 ms tek iterasyonda)
            const int maxBatchFrames = TargetSampleRate / 10;
            var deskBuf = new float[maxBatchFrames * TargetChannels];
            var micBuf = new float[maxBatchFrames * TargetChannels];
            var mixBytes = new byte[maxBatchFrames * BytesPerFrame];
            var deskBytes = _desktopPipeServer != null ? new byte[maxBatchFrames * BytesPerFrame] : null;
            var micBytes = _micPipeServer != null ? new byte[maxBatchFrames * BytesPerFrame] : null;

            while (!_cts.IsCancellationRequested && _pipeServer.IsConnected)
            {
                long expectedFrames = (long)(sw.Elapsed.TotalSeconds * TargetSampleRate);
                long deficit = expectedFrames - framesSent;

                if (deficit > 0)
                {
                    int batchFrames = (int)Math.Min(deficit, maxBatchFrames);
                    int sampleCount = batchFrames * TargetChannels;
                    int byteCount = batchFrames * BytesPerFrame;

                    // İki kanaldan da tam olarak batchFrames kadar örnek oku (yoksa 0.0f sessizlik doldur)
                    int deskRead = _desktopRing.ReadStereo(deskBuf, batchFrames);
                    int micRead = _micRing.ReadStereo(micBuf, batchFrames);

                    if (deskRead < sampleCount)
                        Array.Clear(deskBuf, deskRead, sampleCount - deskRead);
                    if (micRead < sampleCount)
                        Array.Clear(micBuf, micRead, sampleCount - micRead);

                    // Mix + ayrı Dış Sesler ve Mikrofon s16le stereo tamponlarını doldur
                    for (int i = 0; i < sampleCount; i++)
                    {
                        float d = deskBuf[i];
                        float m = micBuf[i];
                        float mixed = d + m;
                        if (mixed > 1f) mixed = 1f;
                        else if (mixed < -1f) mixed = -1f;

                        short sMix = (short)(mixed * 32767f);
                        int byteIdx = i * 2;
                        mixBytes[byteIdx] = (byte)(sMix & 0xFF);
                        mixBytes[byteIdx + 1] = (byte)((sMix >> 8) & 0xFF);

                        if (deskBytes != null)
                        {
                            float cd = d > 1f ? 1f : (d < -1f ? -1f : d);
                            short sDesk = (short)(cd * 32767f);
                            deskBytes[byteIdx] = (byte)(sDesk & 0xFF);
                            deskBytes[byteIdx + 1] = (byte)((sDesk >> 8) & 0xFF);
                        }

                        if (micBytes != null)
                        {
                            float cm = m > 1f ? 1f : (m < -1f ? -1f : m);
                            short sMic = (short)(cm * 32767f);
                            micBytes[byteIdx] = (byte)(sMic & 0xFF);
                            micBytes[byteIdx + 1] = (byte)((sMic >> 8) & 0xFF);
                        }
                    }

                    await _pipeServer.WriteAsync(mixBytes.AsMemory(0, byteCount), _cts.Token).ConfigureAwait(false);
                    if (_desktopPipeServer != null && deskBytes != null && _desktopPipeServer.IsConnected)
                        await _desktopPipeServer.WriteAsync(deskBytes.AsMemory(0, byteCount), _cts.Token).ConfigureAwait(false);
                    if (_micPipeServer != null && micBytes != null && _micPipeServer.IsConnected)
                        await _micPipeServer.WriteAsync(micBytes.AsMemory(0, byteCount), _cts.Token).ConfigureAwait(false);

                    framesSent += batchFrames;
                }

                await Task.Delay(5, _cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal kapanış
        }
        catch
        {
            // FFmpeg boruyu kapattıysa normaldir
        }
        finally
        {
            _connected = false;
            try { _desktopCapture?.StopRecording(); } catch { }
            try { _micCapture?.StopRecording(); } catch { }
        }
    }

    private void OnDesktopData(object? sender, WaveInEventArgs e)
    {
        if (!_connected || _cts.IsCancellationRequested || e.BytesRecorded <= 0 || _desktopCapture == null)
            return;
        PushResampled(e.Buffer, e.BytesRecorded, _desktopCapture.WaveFormat, _desktopRing, _desktopResampleLock, ref _desktopResamplePos);
    }

    private void OnMicData(object? sender, WaveInEventArgs e)
    {
        if (!_connected || _cts.IsCancellationRequested || e.BytesRecorded <= 0 || _micCapture == null)
            return;
        PushResampled(e.Buffer, e.BytesRecorded, _micCapture.WaveFormat, _micRing, _micResampleLock, ref _micResamplePos);
    }

    private static void PushResampled(byte[] raw, int bytesRecorded, WaveFormat fmt, FloatRingBuffer targetRing, object sync, ref double resamplePos)
    {
        var inChannels = Math.Max(1, fmt.Channels);
        var bytesPerSample = Math.Max(1, fmt.BitsPerSample / 8);
        var frameSize = inChannels * bytesPerSample;
        var inFrames = bytesRecorded / frameSize;
        if (inFrames <= 0) return;

        var isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat ||
                      (fmt.Encoding == WaveFormatEncoding.Extensible && fmt is WaveFormatExtensible ext &&
                       ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71"));

        static float ReadSample(byte[] buf, int offset, int bps, bool flt)
        {
            if (flt && bps == 4) return BitConverter.ToSingle(buf, offset);
            if (bps == 2) return BitConverter.ToInt16(buf, offset) / 32768f;
            if (bps == 3)
            {
                int val = buf[offset] | (buf[offset + 1] << 8) | ((sbyte)buf[offset + 2] << 16);
                return val / 8388608f;
            }
            if (bps == 4) return BitConverter.ToInt32(buf, offset) / 2147483648f;
            return 0f;
        }

        lock (sync)
        {
            // Aynı örnekleme hızındaysa (48000 Hz) sıfır enterpolasyonla doğrudan yaz
            if (fmt.SampleRate == TargetSampleRate)
            {
                for (int f = 0; f < inFrames; f++)
                {
                    int off = f * frameSize;
                    float l = ReadSample(raw, off, bytesPerSample, isFloat);
                    float r = inChannels > 1 ? ReadSample(raw, off + bytesPerSample, bytesPerSample, isFloat) : l;
                    targetRing.WriteStereoFrame(l, r);
                }
            }
            else
            {
                double step = (double)fmt.SampleRate / TargetSampleRate;
                while (resamplePos < inFrames)
                {
                    int idx = (int)resamplePos;
                    int nextIdx = Math.Min(idx + 1, inFrames - 1);
                    float frac = (float)(resamplePos - idx);

                    int off0 = idx * frameSize;
                    int off1 = nextIdx * frameSize;

                    float l0 = ReadSample(raw, off0, bytesPerSample, isFloat);
                    float l1 = ReadSample(raw, off1, bytesPerSample, isFloat);
                    float r0 = inChannels > 1 ? ReadSample(raw, off0 + bytesPerSample, bytesPerSample, isFloat) : l0;
                    float r1 = inChannels > 1 ? ReadSample(raw, off1 + bytesPerSample, bytesPerSample, isFloat) : l1;

                    targetRing.WriteStereoFrame(l0 + (l1 - l0) * frac, r0 + (r1 - r0) * frac);
                    resamplePos += step;
                }
                resamplePos -= inFrames;
                if (resamplePos < 0) resamplePos = 0;
            }

            // Aşırı gecikme / kayma birikirse en eski fazlayı 80 ms'ye indir (yankı/tekrar oluşmaz)
            const int maxBufferedFrames = TargetSampleRate / 4; // 250 ms
            const int trimToFrames = TargetSampleRate / 12;     // ~83 ms
            targetRing.TrimIfOver(maxBufferedFrames, trimToFrames);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _connected = false;
        _cts.Cancel();

        try { _desktopCapture?.StopRecording(); } catch { }
        try { _desktopCapture?.Dispose(); } catch { }
        try { _micCapture?.StopRecording(); } catch { }
        try { _micCapture?.Dispose(); } catch { }
        try { _pipeServer.Dispose(); } catch { }
        try { _desktopPipeServer?.Dispose(); } catch { }
        try { _micPipeServer?.Dispose(); } catch { }
        try { _pumpTask.Wait(500); } catch { }
        _cts.Dispose();
    }

    // İş parçacığı güvenli stereo float halka tamponu
    private sealed class FloatRingBuffer
    {
        private readonly float[] _left;
        private readonly float[] _right;
        private readonly int _capacity;
        private readonly object _lock = new();
        private int _readPos;
        private int _writePos;
        private int _count;

        public FloatRingBuffer(int capacityFrames)
        {
            _capacity = capacityFrames;
            _left = new float[capacityFrames];
            _right = new float[capacityFrames];
        }

        public void WriteStereoFrame(float l, float r)
        {
            lock (_lock)
            {
                _left[_writePos] = l;
                _right[_writePos] = r;
                _writePos++;
                if (_writePos == _capacity) _writePos = 0;

                if (_count < _capacity)
                {
                    _count++;
                }
                else
                {
                    _readPos++;
                    if (_readPos == _capacity) _readPos = 0;
                }
            }
        }

        public int ReadStereo(float[] interleavedDest, int frames)
        {
            lock (_lock)
            {
                int toRead = Math.Min(frames, _count);
                for (int i = 0; i < toRead; i++)
                {
                    int idx = i * 2;
                    interleavedDest[idx] = _left[_readPos];
                    interleavedDest[idx + 1] = _right[_readPos];
                    _readPos++;
                    if (_readPos == _capacity) _readPos = 0;
                }
                _count -= toRead;
                return toRead * 2;
            }
        }

        public void TrimIfOver(int maxFrames, int keepFrames)
        {
            lock (_lock)
            {
                if (_count > maxFrames)
                {
                    int drop = _count - keepFrames;
                    _readPos = (_readPos + drop) % _capacity;
                    _count = keepFrames;
                }
            }
        }
    }
}
