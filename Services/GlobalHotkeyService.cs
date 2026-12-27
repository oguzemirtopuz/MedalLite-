using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MedalLite.Services;

// Oyun içinde ve masaüstünde çalışan sistem geneli (global) kısayol yöneticisi
public sealed class GlobalHotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;

    public const int ClipHotkeyId = 9001;
    public const int ScreenshotHotkeyId = 9002;

    private readonly IntPtr _hwnd;
    private readonly HwndSource? _source;
    private readonly Dictionary<int, Action> _callbacks = new();
    private bool _disposed;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public GlobalHotkeyService(Window window)
    {
        var helper = new WindowInteropHelper(window);
        _hwnd = helper.EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
    }

    public bool Register(int id, uint modifiers, uint virtualKey, Action callback)
    {
        Unregister(id);
        // 0x4000 = MOD_NOREPEAT (tuşa basılı tutulunca arka arkaya tetiklenmesin)
        var ok = RegisterHotKey(_hwnd, id, modifiers | 0x4000, virtualKey);
        if (ok)
            _callbacks[id] = callback;
        return ok;
    }

    public void Unregister(int id)
    {
        if (_callbacks.Remove(id))
            UnregisterHotKey(_hwnd, id);
    }

    public void UnregisterAll()
    {
        foreach (var id in _callbacks.Keys.ToList())
            UnregisterHotKey(_hwnd, id);
        _callbacks.Clear();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            var id = wParam.ToInt32();
            if (_callbacks.TryGetValue(id, out var action))
            {
                handled = true;
                action.Invoke();
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UnregisterAll();
        _source?.RemoveHook(WndProc);
    }
}
