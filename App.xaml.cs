using System.Threading;
using System.Windows;
using System.Windows.Threading;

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
