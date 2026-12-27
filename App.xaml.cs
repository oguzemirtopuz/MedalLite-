using System.Threading;
using System.Windows;
using System.Windows.Threading;
using MedalLite.Services;

namespace MedalLite;

public partial class App : System.Windows.Application
{
    private const string MutexName = @"Local\MedalLite_SingleInstance_Mutex";
    private const string ShowEventName = @"Local\MedalLite_ShowWindow_Event";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showEvent;

    protected override void OnStartup(StartupEventArgs e)
    {
        _instanceMutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            // Uygulama zaten çalışıyor: mevcut pencereyi öne getir ve ikinci kopyayı kapat
            try
            {
                using var ev = EventWaitHandle.OpenExisting(ShowEventName);
                ev.Set();
            }
            catch { }

            Shutdown(0);
            return;
        }

        // Mutex kullanmayan eski bir sürüm arkada açıksa ikinci kopya olarak devam etme
        var me = System.Diagnostics.Process.GetCurrentProcess();
        DiagLog.Write($"BASLADI PID={me.Id} yol={Environment.ProcessPath}");
        foreach (var other in System.Diagnostics.Process.GetProcessesByName(me.ProcessName))
        {
            if (other.Id == me.Id || other.SessionId != me.SessionId || other.WaitForExit(3000))
                continue;

            string path = "yol okunamadi";
            try { path = other.MainModule?.FileName ?? path; } catch { }
            DiagLog.Write($"BASKA KOPYA PID={other.Id} yol={path}");
            System.Windows.MessageBox.Show(
                $"Başka bir MedalLite zaten açık (PID {other.Id}):\n{path}\n\nÖnce onu kapat.", "MedalLite");
            Shutdown(0);
            return;
        }

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        StartShowListener();

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        base.OnStartup(e);
    }

    private void StartShowListener()
    {
        Task.Run(() =>
        {
            while (_showEvent != null)
            {
                try
                {
                    if (_showEvent.WaitOne())
                    {
                        Dispatcher.BeginInvoke(() =>
                        {
                            if (MainWindow is MainWindow mw)
                                mw.BringToFront();
                        });
                    }
                }
                catch
                {
                    break;
                }
            }
        });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _showEvent?.Dispose(); } catch { }
        _showEvent = null;
        try { _instanceMutex?.ReleaseMutex(); } catch { }
        try { _instanceMutex?.Dispose(); } catch { }
        _instanceMutex = null;
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        System.Windows.MessageBox.Show(
            $"MedalLite başlatılırken bir hata oluştu:\n\n{e.Exception.Message}",
            "MedalLite Hata",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            System.Windows.MessageBox.Show(
                $"Beklenmeyen bir hata oluştu:\n\n{ex.Message}",
                "MedalLite Hata",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }
}
