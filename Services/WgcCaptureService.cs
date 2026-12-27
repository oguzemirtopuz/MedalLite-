using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace MedalLite.Services;

// Windows.Graphics.Capture (WGC) + en yüksek D3D11 GPU önceliği (SetGPUThreadPriority(7))
// ile %99 GPU yükü altında bile takılmasız ekran yakalama sağlar ve rawvideo BGRA olarak named pipe'a aktarır.
public sealed class WgcCaptureService : IDisposable
{
    private readonly string _pipeName;
    private readonly NamedPipeServerStream _pipeServer;
    private readonly int _fps;
    private readonly CancellationTokenSource _cts = new();

    private ID3D11Device? _d3dDevice;
    private ID3D11DeviceContext? _d3dContext;
    private ID3D11Texture2D? _stagingTexture;
    private IDirect3DDevice? _winrtDevice;
    private GraphicsCaptureItem? _captureItem;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;

    private readonly object _frameLock = new();
    private byte[] _latestFrame = Array.Empty<byte>();
    private byte[] _writeFrame = Array.Empty<byte>();
    private bool _hasFrame;
    private int _arrived; // son log aralığında WGC'den gelen kare sayısı
    private readonly ManualResetEventSlim _firstFrameEvent = new(false);

    private readonly ManualResetEventSlim _initDone = new(false);
    private Exception? _initException;
    private Thread? _pumpThread;
    private bool _disposed;

    public string PipePath => $@"\\.\pipe\{_pipeName}";
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int FrameRate => _fps;
    public bool IsSupported => GraphicsCaptureSession.IsSupported();

    public WgcCaptureService(int fps)
    {
        _fps = Math.Clamp(fps, 15, 120);
        _pipeName = $"MedalLiteVideo_{Guid.NewGuid():N}";
        _pipeServer = new NamedPipeServerStream(
            _pipeName,
            PipeDirection.Out,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            0,
            1024 * 1024);

        _pumpThread = new Thread(RunPumpLoop)
        {
            IsBackground = true,
            Priority = ThreadPriority.Highest,
            Name = "MedalLite-WGC-Pump"
        };
        _pumpThread.SetApartmentState(ApartmentState.MTA);
        _pumpThread.Start();

        // Width ve Height bilgisini FFmpeg argümanlarında kullanmak için MTA kurulumunu bekle
        if (!_initDone.Wait(5000))
            throw new TimeoutException("WGC başlatma zaman aşımına uğradı.");
        if (_initException != null)
            throw _initException;
    }

    private void InitializeD3DAndWgc()
    {
        if (!GraphicsCaptureSession.IsSupported())
            throw new PlatformNotSupportedException("Bu Windows sürümü Windows.Graphics.Capture desteklemiyor.");

        // 1. D3D11 cihazını BGRA desteğiyle oluştur
        var result = D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0],
            out _d3dDevice,
            out _d3dContext);

        if (result.Failure || _d3dDevice == null || _d3dContext == null)
            throw new InvalidOperationException($"D3D11 cihazı oluşturulamadı (0x{result.Code:X}).");

        // 2. En yüksek GPU önceliğini ayarla (oyun %99 GPU olsa bile yakalama öncelikli olsun)
        using var dxgiDevice = _d3dDevice.QueryInterface<IDXGIDevice>();
        try { dxgiDevice.GPUThreadPriority = 7; } catch { }

        // 3. WinRT IDirect3DDevice sarmalayıcısı oluştur
        var hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out var inspectablePtr);
        if (hr != 0 || inspectablePtr == IntPtr.Zero)
            throw new InvalidOperationException($"WinRT D3D cihazı oluşturulamadı (0x{hr:X}).");

        try
        {
            _winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(inspectablePtr);
        }
        finally
        {
            Marshal.Release(inspectablePtr);
        }

        // 4. Birincil monitör için GraphicsCaptureItem oluştur (IGraphicsCaptureItem COM IID)
        var hMonitor = MonitorFromPoint(new POINT { X = 0, Y = 0 }, MONITOR_DEFAULTTOPRIMARY);
        var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var itemGuid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        var itemHr = interop.CreateForMonitor(hMonitor, ref itemGuid, out var itemPtr);
        if (itemHr != 0 || itemPtr == IntPtr.Zero)
            throw new InvalidOperationException($"Monitör yakalama oturumu oluşturulamadı (0x{itemHr:X}).");

        try
        {
            _captureItem = MarshalInterface<GraphicsCaptureItem>.FromAbi(itemPtr);
        }
        finally
        {
            Marshal.Release(itemPtr);
        }

        Width = _captureItem.Size.Width;
        Height = _captureItem.Size.Height;

        // Çift sayı garantisi (H.264 / YUV420p zorunluluğu)
        if ((Width & 1) != 0) Width--;
        if ((Height & 1) != 0) Height--;

        var byteSize = Width * Height * 4;
        _latestFrame = new byte[byteSize];
        _writeFrame = new byte[byteSize];

        // 5. Yeniden kullanılabilir CPU-okunabilir staging doku (sıfır kare başı tahsis)
        var desc = new Texture2DDescription
        {
            Width = (uint)Width,
            Height = (uint)Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None
        };
        _stagingTexture = _d3dDevice.CreateTexture2D(desc);

        // 6. Free-threaded capture frame pool (ayrı arka plan thread'inde kare alır)
        _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            _winrtDevice,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            2,
            _captureItem.Size);

        _framePool.FrameArrived += OnFrameArrived;

        _session = _framePool.CreateCaptureSession(_captureItem);
        try { _session.IsCursorCaptureEnabled = true; } catch { }
        // Windows 10 21H2 (19044/19045)+ ve Windows 11'de sarı yakalama çerçevesini kapat
        try
        {
            if (Windows.Foundation.Metadata.ApiInformation.IsPropertyPresent(
                    "Windows.Graphics.Capture.GraphicsCaptureSession", "IsBorderRequired"))
            {
                _session.IsBorderRequired = false;
            }
        }
        catch { }
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        if (_disposed || _cts.IsCancellationRequested || _d3dContext == null || _stagingTexture == null)
            return;

        using var frame = sender.TryGetNextFrame();
        if (frame == null) return;

        try
        {
            var access = frame.Surface.As<IDirect3DDxgiInterfaceAccess>();
            var texGuid = typeof(ID3D11Texture2D).GUID;
            var texHr = access.GetInterface(ref texGuid, out var texPtr);
            if (texHr != 0 || texPtr == IntPtr.Zero) return;

            using var srcTex = new ID3D11Texture2D(texPtr);
            var srcDesc = srcTex.Description;

            if (srcDesc.Width == (uint)Width && srcDesc.Height == (uint)Height)
            {
                _d3dContext.CopyResource(_stagingTexture, srcTex);
            }
            else
            {
                // Tek/çift piksel hizalama farkı varsa kırparak kopyala
                var copyBox = new Vortice.Mathematics.Box(0, 0, 0, Width, Height, 1);
                _d3dContext.CopySubresourceRegion(_stagingTexture, 0, 0, 0, 0, srcTex, 0, copyBox);
            }

            var mapped = _d3dContext.Map(_stagingTexture, 0, MapMode.Read);
            try
            {
                var rowBytes = Width * 4;
                var srcPitch = (int)mapped.RowPitch;
                var srcBase = mapped.DataPointer;

                lock (_frameLock)
                {
                    if (srcPitch == rowBytes)
                    {
                        Marshal.Copy(srcBase, _latestFrame, 0, _latestFrame.Length);
                    }
                    else
                    {
                        for (int y = 0; y < Height; y++)
                        {
                            Marshal.Copy(srcBase + y * srcPitch, _latestFrame, y * rowBytes, rowBytes);
                        }
                    }
                    _hasFrame = true;
                    Interlocked.Increment(ref _arrived);
                }

                if (!_firstFrameEvent.IsSet)
                    _firstFrameEvent.Set();
            }
            finally
            {
                _d3dContext.Unmap(_stagingTexture, 0);
            }
        }
        catch (Exception ex)
        {
            DiagLog.Write($"WGC kare hatasi: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void RunPumpLoop()
    {
        try
        {
            try
            {
                InitializeD3DAndWgc();
            }
            catch (Exception ex)
            {
                _initException = ex;
                _initDone.Set();
                return;
            }
            _initDone.Set();

            DiagLog.Write($"WGC pump basladi ({Width}x{Height}@{_fps})");
            // Önce FFmpeg borusuna bağlanmayı bekle
            var waitTask = _pipeServer.WaitForConnectionAsync(_cts.Token);
            waitTask.GetAwaiter().GetResult();
            DiagLog.Write("WGC pipe baglandi");

            // Yakalamayı başlat (InitializeD3DAndWgc ile aynı MTA thread'inde!)
            _session?.StartCapture();
            DiagLog.Write("WGC StartCapture ok");

            // İlk kareyi bekle (en fazla 3 sn)
            var gotFirst = _firstFrameEvent.Wait(3000, _cts.Token);
            DiagLog.Write($"WGC ilk kare: {gotFirst}");

            var sw = Stopwatch.StartNew();
            double frameIntervalMs = 1000.0 / _fps;
            long frameIndex = 0;
            var statSw = Stopwatch.StartNew();
            var writeSw = new Stopwatch();
            int written = 0;
            double maxWriteMs = 0;

            while (!_cts.IsCancellationRequested && _pipeServer.IsConnected)
            {
                if (_hasFrame)
                {
                    lock (_frameLock)
                    {
                        Buffer.BlockCopy(_latestFrame, 0, _writeFrame, 0, _writeFrame.Length);
                    }

                    writeSw.Restart();
                    _pipeServer.Write(_writeFrame, 0, _writeFrame.Length);
                    maxWriteMs = Math.Max(maxWriteMs, writeSw.Elapsed.TotalMilliseconds);
                    written++;
                }

                frameIndex++;
                double targetMs = frameIndex * frameIntervalMs;
                double remainingMs = targetMs - sw.Elapsed.TotalMilliseconds;

                if (remainingMs > 2.0)
                {
                    Thread.Sleep((int)(remainingMs - 1.0));
                }
                while (sw.Elapsed.TotalMilliseconds < targetMs && !_cts.IsCancellationRequested)
                {
                    Thread.SpinWait(20);
                }

                if (statSw.Elapsed.TotalSeconds >= 1.0)
                {
                    var arrived = Interlocked.Exchange(ref _arrived, 0);
                    DiagLog.Write($"wgc={arrived} yazilan={written} maxYazma={maxWriteMs:F0}ms");
                    written = 0;
                    maxWriteMs = 0;
                    statSw.Restart();
                }

                // Yalnızca sistem uykusu gibi uzun kesintide sıfırla. Kısa gecikmede kare atlamak
                // videoyu sesten kısa yapar (rawvideo'da zaman = kare sayısı).
                if (sw.Elapsed.TotalMilliseconds - targetMs > 5000.0)
                {
                    sw.Restart();
                    frameIndex = 0;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal kapanış
        }
        catch (Exception ex)
        {
            DiagLog.Write($"WGC pump HATA: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();

        try { _pipeServer.Dispose(); } catch { }
        try { _pumpThread?.Join(500); } catch { }

        if (_framePool != null)
        {
            try { _framePool.FrameArrived -= OnFrameArrived; } catch { }
        }
        try { _session?.Dispose(); } catch { }
        try { _framePool?.Dispose(); } catch { }
        try { _stagingTexture?.Dispose(); } catch { }
        try { _d3dContext?.Dispose(); } catch { }
        try { _d3dDevice?.Dispose(); } catch { }
        _initDone.Dispose();
        _firstFrameEvent.Dispose();
        _cts.Dispose();
    }

    private const uint MONITOR_DEFAULTTOPRIMARY = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    [ComImport]
    [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        [PreserveSig]
        int CreateForWindow([In] IntPtr window, [In] ref Guid iid, out IntPtr result);

        [PreserveSig]
        int CreateForMonitor([In] IntPtr monitor, [In] ref Guid iid, out IntPtr result);
    }

    [ComImport]
    [Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDirect3DDxgiInterfaceAccess
    {
        [PreserveSig]
        int GetInterface([In] ref Guid iid, out IntPtr p);
    }
}
