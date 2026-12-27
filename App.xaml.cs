using System.Windows;
using System.Windows.Threading;

namespace MedalLite;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        base.OnStartup(e);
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
