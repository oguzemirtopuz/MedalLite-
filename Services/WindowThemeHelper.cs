using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MedalLite.Services;

// Windows 10/11 yerel başlık çubuğunu uygulamanın koyu grafit (#171719) temasına uydurur.
public static class WindowThemeHelper
{
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;
    private const int DwmwaBorderColor = 34;

    // COLORREF formatı: 0x00BBGGRR
    private const int CaptionColorRef = 0x00191717; // #171719
    private const int TextColorRef = 0x00EBEBEB;    // #EBEBEB
    private const int BorderColorRef = 0x002E2A2A;  // #2A2A2E

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void AttachDarkTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero)
        {
            ApplyToHandle(handle);
            return;
        }

        window.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero)
                ApplyToHandle(hwnd);
        };
    }

    private static void ApplyToHandle(IntPtr hwnd)
    {
        try
        {
            int enabled = 1;
            if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref enabled, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, ref enabled, sizeof(int));

            // Windows 11 üzerinde başlık çubuğu rengini üst araç çubuğu (#171719) ile birebir eşitle
            int caption = CaptionColorRef;
            DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref caption, sizeof(int));

            int text = TextColorRef;
            DwmSetWindowAttribute(hwnd, DwmwaTextColor, ref text, sizeof(int));

            int border = BorderColorRef;
            DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref border, sizeof(int));
        }
        catch
        {
            // Desteklenmeyen eski Windows sürümlerinde sessizce geç
        }
    }

    // Varsayılan beyaz MessageBox yerine temaya uyumlu koyu onay penceresi
    public static bool ShowConfirmDialog(
        Window owner,
        string title,
        string message,
        string confirmText = "Evet",
        string cancelText = "İptal",
        bool isDanger = false)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 420,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            ResizeMode = ResizeMode.NoResize,
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x11, 0x11, 0x12)),
            Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xEB, 0xEB, 0xEB)),
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI")
        };

        var root = new System.Windows.Controls.StackPanel();

        var body = new System.Windows.Controls.Border
        {
            Padding = new Thickness(18, 16, 18, 16),
            Child = new System.Windows.Controls.TextBlock
            {
                Text = message,
                FontSize = 12.5,
                Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xCF, 0xCF, 0xD4)),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 19
            }
        };
        root.Children.Add(body);

        var footPanel = new System.Windows.Controls.StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right
        };

        var btnCancel = new System.Windows.Controls.Button
        {
            Content = cancelText,
            MinWidth = 76,
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true,
            Style = (Style)System.Windows.Application.Current.FindResource("DarkButton")
        };
        var btnConfirm = new System.Windows.Controls.Button
        {
            Content = confirmText,
            MinWidth = 96,
            IsDefault = true,
            Style = (Style)System.Windows.Application.Current.FindResource(isDanger ? "DangerButton" : "AccentButton")
        };
        btnConfirm.Click += (_, _) => { dialog.DialogResult = true; dialog.Close(); };

        footPanel.Children.Add(btnCancel);
        footPanel.Children.Add(btnConfirm);

        var footer = new System.Windows.Controls.Border
        {
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x17, 0x17, 0x19)),
            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2A, 0x2A, 0x2E)),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(18, 12, 18, 12),
            Child = footPanel
        };
        root.Children.Add(footer);

        dialog.Content = root;
        AttachDarkTitleBar(dialog);
        return dialog.ShowDialog() == true;
    }
}
