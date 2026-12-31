using System.Diagnostics;
using Microsoft.Win32;

namespace MedalLite.Services;

// Windows açılışında otomatik başlatma kaydını yönetir.
// Yönetici olarak çalıştırıldığında Görev Zamanlayıcı (/RL HIGHEST) ile UAC sormadan admin açar;
// normal yetkideyse HKCU Run kaydına düşer.
public static class StartupService
{
    private const string RunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "MedalLite";
    private const string TaskName = "MedalLite";

    public static bool IsEnabled()
    {
        if (IsScheduledTaskExists())
            return true;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            return key?.GetValue(AppValueName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static void SetEnabled(bool enable)
    {
        var exePath = Environment.ProcessPath;
        if (enable && !string.IsNullOrWhiteSpace(exePath))
        {
            // Önce Görev Zamanlayıcı (yönetici haklarıyla sessiz başlangıç) dene
            if (TryCreateElevatedTask(exePath))
            {
                // Çift açılış olmasın diye eski HKCU Run kaydını temizle
                DeleteRunKey();
                DiagLog.Write("STARTUP: Task Scheduler (HIGHEST) kaydedildi");
                return;
            }

            // Yönetici izni yoksa standart HKCU Run kaydını kullan
            SetRunKey(exePath);
            DiagLog.Write("STARTUP: HKCU Run kaydedildi (normal yetki)");
        }
        else
        {
            TryDeleteScheduledTask();
            DeleteRunKey();
            DiagLog.Write("STARTUP: Otomatik baslatma kaldirildi");
        }
    }

    private static bool IsScheduledTaskExists()
    {
        try
        {
            var exit = RunSchtasks($"/Query /TN \"{TaskName}\"");
            return exit == 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryCreateElevatedTask(string exePath)
    {
        try
        {
            var args = $"/Create /F /TN \"{TaskName}\" /TR \"\\\"{exePath}\\\"\" /SC ONLOGON /RL HIGHEST";
            return RunSchtasks(args) == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void TryDeleteScheduledTask()
    {
        try
        {
            RunSchtasks($"/Delete /F /TN \"{TaskName}\"");
        }
        catch { }
    }

    private static void SetRunKey(string exePath)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, true);
            key?.SetValue(AppValueName, $"\"{exePath}\"");
        }
        catch { }
    }

    private static void DeleteRunKey()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            key?.DeleteValue(AppValueName, false);
        }
        catch { }
    }

    private static int RunSchtasks(string arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "schtasks.exe",
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi);
        if (proc == null) return -1;
        proc.WaitForExit(5000);
        return proc.ExitCode;
    }
}
