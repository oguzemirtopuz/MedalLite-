using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MedalLite.Services;

// Oyun içinde ve masaüstünde çalışan sistem geneli (global) kısayol yöneticisi.
// RegisterHotKey ana yöntemdir; WH_KEYBOARD_LL tam ekran oyun / çakışma durumlarında yedek olarak çalışır.
public sealed class GlobalHotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int WhKeyboardLl = 13;
    private const int WmKeydown = 0x0100;
    private const int WmSyskeydown = 0x0104;

    private const int VkMenu = 0x12;     // Alt
    private const int VkControl = 0x11;  // Ctrl
    private const int VkShift = 0x10;    // Shift
    private const int VkLwin = 0x5B;
    private const int VkRwin = 0x5C;

    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;

    private const long DebounceMs = 350;

    public const int ClipHotkeyId = 9001;
    public const int ScreenshotHotkeyId = 9002;

    private sealed class HotkeyBinding
    {
        public int Id { get; init; }
        public uint Modifiers { get; init; }
        public uint VirtualKey { get; init; }
        public required Action Callback { get; init; }
        public long LastFiredTick { get; set; }
    }

    private readonly Window _window;
    private readonly IntPtr _hwnd;
    private readonly HwndSource? _source;
    private readonly Dictionary<int, HotkeyBinding> _bindings = new();
    private readonly LowLevelKeyboardProc _hookProc;
    private IntPtr _hookHandle = IntPtr.Zero;
    private bool _disposed;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    public GlobalHotkeyService(Window window)
    {
        _window = window;
        var helper = new WindowInteropHelper(window);
        _hwnd = helper.EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);

        _hookProc = KeyboardHookCallback;
        InstallKeyboardHook();
    }

    private void InstallKeyboardHook()
    {
        try
        {
            using var curProc = Process.GetCurrentProcess();
            using var curMod = curProc.MainModule;
            var hMod = GetModuleHandle(curMod?.ModuleName);
            _hookHandle = SetWindowsHookEx(WhKeyboardLl, _hookProc, hMod, 0);
            if (_hookHandle == IntPtr.Zero)
            {
                var err = Marshal.GetLastWin32Error();
                DiagLog.Write($"HOTKEY HOOK FAIL err={err}");
            }
            else
            {
                DiagLog.Write("HOTKEY HOOK OK (WH_KEYBOARD_LL)");
            }
        }
        catch (Exception ex)
        {
            DiagLog.Write($"HOTKEY HOOK EXC {ex.Message}");
        }
    }

    public bool Register(int id, uint modifiers, uint virtualKey, Action callback)
    {
        Unregister(id);
        // 0x4000 = MOD_NOREPEAT (tuşa basılı tutulunca arka arkaya tetiklenmesin)
        var ok = RegisterHotKey(_hwnd, id, modifiers | 0x4000, virtualKey);
        var err = ok ? 0 : Marshal.GetLastWin32Error();
        _bindings[id] = new HotkeyBinding
        {
            Id = id,
            Modifiers = modifiers,
            VirtualKey = virtualKey,
            Callback = callback
        };
        DiagLog.Write($"HOTKEY REGISTER id={id} mod={modifiers} vk={virtualKey} ok={ok} err={err}");
        // RegisterHotKey başarısız olsa bile WH_KEYBOARD_LL kancası aktifse çalışmaya devam eder
        return ok || _hookHandle != IntPtr.Zero;
    }

    public void Unregister(int id)
    {
        if (_bindings.Remove(id))
            UnregisterHotKey(_hwnd, id);
    }

    public void UnregisterAll()
    {
        foreach (var id in _bindings.Keys.ToList())
            UnregisterHotKey(_hwnd, id);
        _bindings.Clear();
    }

    private void TryFire(HotkeyBinding binding, string source)
    {
        var now = Environment.TickCount64;
        if (now - binding.LastFiredTick < DebounceMs)
            return;

        binding.LastFiredTick = now;
        DiagLog.Write($"HOTKEY FIRE id={binding.Id} vk={binding.VirtualKey} src={source}");
        _window.Dispatcher.BeginInvoke(binding.Callback);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            var id = wParam.ToInt32();
            if (_bindings.TryGetValue(id, out var binding))
            {
                handled = true;
                TryFire(binding, "RegisterHotKey");
            }
        }
        return IntPtr.Zero;
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam == WmKeydown || wParam == WmSyskeydown))
        {
            var vkCode = (uint)Marshal.ReadInt32(lParam);
            var activeMods = GetActiveModifiers();

            foreach (var binding in _bindings.Values)
            {
                if (binding.VirtualKey == vkCode && binding.Modifiers == activeMods)
                {
                    TryFire(binding, "Hook");
                    break;
                }
            }
        }
        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private static uint GetActiveModifiers()
    {
        uint mods = 0;
        if ((GetAsyncKeyState(VkMenu) & 0x8000) != 0) mods |= ModAlt;
        if ((GetAsyncKeyState(VkControl) & 0x8000) != 0) mods |= ModControl;
        if ((GetAsyncKeyState(VkShift) & 0x8000) != 0) mods |= ModShift;
        if ((GetAsyncKeyState(VkLwin) & 0x8000) != 0 || (GetAsyncKeyState(VkRwin) & 0x8000) != 0) mods |= ModWin;
        return mods;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hookHandle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
        UnregisterAll();
        _source?.RemoveHook(WndProc);
    }
}
