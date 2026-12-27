using System.Collections.Concurrent;
using System.IO.Pipes;
using NAudio.Wave;

namespace MedalLite.Services;

// Windows WASAPI Loopback ile ekstra sürücü gerektirmeden masaüstü/oyun/Discord sesini yakalar
// ve isimlendirilmiş boru (named pipe) üzerinden FFmpeg'e kesintisiz s16le PCM olarak aktarır.
public sealed class WasapiLoopbackService : IDisposable
{
    private readonly string _pipeName;
    private readonly NamedPipeServerStream _pipeServer;
    private readonly WasapiLoopbackCapture _capture;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentQueue<byte[]> _audioQueue = new();
    private readonly int _outputChannels;
    private readonly int _sampleRate;
    private readonly byte[] _silenceChunk;
    private readonly Task _pumpTask;
    private long _lastRealAudioTickUtc;
    private volatile bool _connected;
    private bool _disposed;

    public string PipePath => $@"\\.\pipe\{_pipeName}";
    public int SampleRate => _sampleRate;
    public int Channels => _outputChannels;

    public WasapiLoopbackService()
    {
        _pipeName = $"MedalLiteAudio_{Guid.NewGuid():N}";
        _pipeServer = new NamedPipeServerStream(
            _pipeName,
            PipeDirection.Out,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            0,
            524288);

        _capture = new WasapiLoopbackCapture();
        var fmt = _capture.WaveFormat;
        _sampleRate = fmt.SampleRate;
        _outputChannels = Math.Clamp(fmt.Channels, 1, 2);

        // 20 ms sessizlik tamponu (s16le)
        var framesPer20Ms = Math.Max(1, _sampleRate / 50);
        _silenceChunk = new byte[framesPer20Ms * _outputChannels * 2];

        _capture.DataAvailable += OnDataAvailable;
        _capture.RecordingStopped += (_, _) => _cts.Cancel();

        // Tek bir yazıcı görev: veri çakışmasını ve kesik/takılmalı sesi tamamen önler
        _pumpTask = Task.Run(RunPumpAsync);
    }

    private async Task RunPumpAsync()
    {
        try
        {
            await _pipeServer.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
            _connected = true;
            _lastRealAudioTickUtc = Environment.TickCount64;
            _capture.StartRecording();

            while (!_cts.IsCancellationRequested && _pipeServer.IsConnected)
            {
                bool wroteAny = false;
                while (_audioQueue.TryDequeue(out var chunk))
                {
                    if (!_pipeServer.IsConnected || _cts.IsCancellationRequested)
                        return;
                    await _pipeServer.WriteAsync(chunk, 0, chunk.Length, _cts.Token).ConfigureAwait(false);
                    wroteAny = true;
                }

                if (wroteAny)
                {
                    // Kuyruktan gerçek ses yazıldıysa hemen beklemeden kısa bir nefes ver
                    await Task.Delay(5, _cts.Token).ConfigureAwait(false);
                    continue;
                }

                // Gerçek ses akarken araya ASLA sessizlik sokma:
                // yalnızca >= 250 ms boyunca hiç WASAPI verisi gelmediyse sessizlik gönder (tam sessiz ortam)
                if (Environment.TickCount64 - Interlocked.Read(ref _lastRealAudioTickUtc) >= 250)
                {
                    await _pipeServer.WriteAsync(_silenceChunk, 0, _silenceChunk.Length, _cts.Token).ConfigureAwait(false);
                }

                await Task.Delay(15, _cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal kapanış
        }
        catch
        {
            // FFmpeg kapandıysa boru kapanması normaldir
        }
        finally
        {
            _connected = false;
            try { _capture.StopRecording(); } catch { }
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (!_connected || _cts.IsCancellationRequested || e.BytesRecorded <= 0)
            return;

        try
        {
            var fmt = _capture.WaveFormat;
            var pcm16 = ConvertToS16Le(e.Buffer, e.BytesRecorded, fmt, _outputChannels);
            if (pcm16.Length > 0)
            {
                Interlocked.Exchange(ref _lastRealAudioTickUtc, Environment.TickCount64);
                // Aşırı bellek birikmesini önle (en fazla ~2 saniye tampon)
                if (_audioQueue.Count > 200)
                    _audioQueue.TryDequeue(out _);
                _audioQueue.Enqueue(pcm16);
            }
        }
        catch
        {
            // Dönüştürme hatasında sessizce geç
        }
    }

    private static byte[] ConvertToS16Le(byte[] input, int bytesRecorded, WaveFormat fmt, int outChannels)
    {
        var inChannels = Math.Max(1, fmt.Channels);
        var bytesPerSample = Math.Max(1, fmt.BitsPerSample / 8);
        var frameSize = inChannels * bytesPerSample;
        var frameCount = bytesRecorded / frameSize;
        if (frameCount <= 0) return Array.Empty<byte>();

        var output = new byte[frameCount * outChannels * 2];
        var isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat ||
                      (fmt.Encoding == WaveFormatEncoding.Extensible && fmt is WaveFormatExtensible ext &&
                       ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71"));

        for (int f = 0; f < frameCount; f++)
        {
            int frameOffset = f * frameSize;
            for (int c = 0; c < outChannels; c++)
            {
                int srcCh = Math.Min(c, inChannels - 1);
                int sampleOffset = frameOffset + srcCh * bytesPerSample;
                float sample = 0f;

                if (isFloat && bytesPerSample == 4)
                    sample = BitConverter.ToSingle(input, sampleOffset);
                else if (bytesPerSample == 2)
                    sample = BitConverter.ToInt16(input, sampleOffset) / 32768f;
                else if (bytesPerSample == 4)
                    sample = BitConverter.ToInt32(input, sampleOffset) / 2147483648f;

                sample = Math.Clamp(sample, -1f, 1f);
                short val = (short)(sample * 32767f);
                int outIdx = (f * outChannels + c) * 2;
                output[outIdx] = (byte)(val & 0xFF);
                output[outIdx + 1] = (byte)((val >> 8) & 0xFF);
            }
        }

        return output;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _connected = false;
        _cts.Cancel();

        try { _capture.StopRecording(); } catch { }
        try { _capture.Dispose(); } catch { }
        try { _pipeServer.Dispose(); } catch { }
        try { _pumpTask.Wait(500); } catch { }
        _cts.Dispose();
    }
}
