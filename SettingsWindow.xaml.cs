using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using MedalLite.Models;
using MedalLite.Services;

namespace MedalLite;

public partial class SettingsWindow : Window
{
    private readonly AppConfig _config;

    private static readonly (string Label, uint Vk)[] SupportedKeys =
    [
        ("F1", 0x70), ("F2", 0x71), ("F3", 0x72), ("F4", 0x73),
        ("F5", 0x74), ("F6", 0x75), ("F7", 0x76), ("F8", 0x77),
        ("F9", 0x78), ("F10", 0x79), ("F11", 0x7A), ("F12", 0x7B),
        ("C", 0x43), ("K", 0x4B), ("P", 0x50), ("S", 0x53),
        ("X", 0x58), ("Z", 0x5A), ("Insert", 0x2D), ("Home", 0x24),
        ("End", 0x23), ("PrintScreen", 0x2C)
    ];

    public SettingsWindow(AppConfig config)
    {
        InitializeComponent();
        WindowThemeHelper.AttachDarkTitleBar(this);
        _config = config;
        LoadValues();
    }

    private void LoadValues()
    {
        TxtDuration.Text = _config.ClipDurationSeconds.ToString();
        TxtBitrate.Text = _config.VideoBitrateMbps.ToString();
        TxtOutputDir.Text = _config.OutputDirectory;
        ChkAutoStart.IsChecked = _config.AutoStartRecording;
        ChkStartWithWindows.IsChecked = StartupService.IsEnabled() || _config.StartWithWindows;
        ChkRealtimeGpuPriority.IsChecked = _config.UseRealtimeGpuPriority;
        ChkSoundEffects.IsChecked = _config.PlaySoundEffects;

        CmbCaptureEngine.SelectedIndex = string.Equals(_config.CaptureEngine, "ddagrab", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        CmbVideoEncoder.SelectedIndex = (_config.VideoEncoder?.Trim().ToLowerInvariant()) switch
        {
            "h264_nvenc" => 1,
            "h264_amf" => 2,
            "h264_qsv" => 3,
            "libx264" => 4,
            _ => 0
        };

        CmbResolution.SelectedIndex = _config.Resolution switch
        {
            "720p" => 0,
            "1440p" => 2,
            "Orijinal" => 3,
            _ => 1
        };

        CmbFps.SelectedIndex = _config.FrameRate switch
        {
            <= 30 => 0,
            >= 90 => 2,
            _ => 1
        };

        foreach (var (label, vk) in SupportedKeys)
        {
            CmbClipKey.Items.Add(new ComboBoxItem { Content = label, Tag = vk });
            CmbSsKey.Items.Add(new ComboBoxItem { Content = label, Tag = vk });
        }

        SelectKey(CmbClipKey, _config.ClipHotkeyKey);
        SelectKey(CmbSsKey, _config.ScreenshotHotkeyKey);

        ChkClipCtrl.IsChecked = (_config.ClipHotkeyModifiers & 0x0002) != 0;
        ChkClipAlt.IsChecked = (_config.ClipHotkeyModifiers & 0x0001) != 0;
        ChkClipShift.IsChecked = (_config.ClipHotkeyModifiers & 0x0004) != 0;

        ChkSsCtrl.IsChecked = (_config.ScreenshotHotkeyModifiers & 0x0002) != 0;
        ChkSsAlt.IsChecked = (_config.ScreenshotHotkeyModifiers & 0x0001) != 0;
        ChkSsShift.IsChecked = (_config.ScreenshotHotkeyModifiers & 0x0004) != 0;

        ChkDesktopAudio.IsChecked = _config.RecordDesktopAudio;
        ChkMicAudio.IsChecked = _config.RecordMicrophone;

        _config.EnsureLanSyncPin();
        ChkLanSync.IsChecked = _config.EnableLanSync;
        TxtLanPort.Text = _config.LanSyncPort.ToString();
        TxtLanPin.Text = _config.LanSyncPin;
        var ips = LanSyncServer.GetLocalIPv4Addresses();
        TxtLanAddress.Text = ips.Count > 0
            ? $"PC Adresi: {string.Join("  |  ", ips.Select(ip => $"{ip}:{_config.LanSyncPort}"))}"
            : "PC Adresi: Yerel ağ IP'si bulunamadı";

        // Masaüstü sesi: sürücüsüz WASAPI Loopback (her Windows PC'de otomatik çalışır)
        CmbDesktopAudio.Items.Add(AppConfig.AutoWasapiDevice);
        CmbDesktopAudio.SelectedItem = AppConfig.AutoWasapiDevice;

        // Mikrofonlar: doğrudan Windows WASAPI cihaz listesinden (<5 ms, FFmpeg gerekmez)
        var micDevices = WasapiLoopbackService.ListCaptureDevices();
        foreach (var dev in micDevices)
            CmbMicAudio.Items.Add(dev);

        if (!string.IsNullOrWhiteSpace(_config.MicrophoneDevice) &&
            !CmbMicAudio.Items.Contains(_config.MicrophoneDevice))
        {
            if (micDevices.Count > 0)
                CmbMicAudio.SelectedIndex = 0;
            else
                CmbMicAudio.Items.Add(_config.MicrophoneDevice);
        }

        if (CmbMicAudio.SelectedItem == null && CmbMicAudio.Items.Contains(_config.MicrophoneDevice))
            CmbMicAudio.SelectedItem = _config.MicrophoneDevice;
        else if (CmbMicAudio.SelectedItem == null && CmbMicAudio.Items.Count > 0)
            CmbMicAudio.SelectedIndex = 0;
        TxtUpdateStatus.Text = $"Mevcut sürüm: v{UpdateService.GetCurrentVersionString()}";
    }

    private static void SelectKey(System.Windows.Controls.ComboBox combo, uint vk)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (item.Tag is uint tag && tag == vk)
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0)
            combo.SelectedIndex = 0;
    }

    private void BtnBrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Kliplerin ve ekran görüntülerinin kaydedileceği klasörü seçin",
            SelectedPath = TxtOutputDir.Text
        };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            TxtOutputDir.Text = dialog.SelectedPath;
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(TxtDuration.Text, out var dur) || dur < 5 || dur > 300)
        {
            System.Windows.MessageBox.Show("Klip süresi 5 ile 300 saniye arasında olmalıdır.", "Geçersiz Değer", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!int.TryParse(TxtBitrate.Text, out var bitrate) || bitrate < 4 || bitrate > 50)
        {
            System.Windows.MessageBox.Show("Bitrate 4 ile 50 Mbps arasında olmalıdır.", "Geçersiz Değer", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(TxtOutputDir.Text))
        {
            System.Windows.MessageBox.Show("Geçerli bir kayıt klasörü seçin.", "Geçersiz Değer", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _config.ClipDurationSeconds = dur;
        _config.VideoBitrateMbps = bitrate;
        _config.CaptureEngine = CmbCaptureEngine.SelectedIndex == 1 ? "ddagrab" : "WGC";
        _config.VideoEncoder = CmbVideoEncoder.SelectedIndex switch
        {
            1 => "h264_nvenc",
            2 => "h264_amf",
            3 => "h264_qsv",
            4 => "libx264",
            _ => "auto"
        };
        _config.Resolution = CmbResolution.SelectedIndex switch
        {
            0 => "720p",
            2 => "1440p",
            3 => "Orijinal",
            _ => "1080p"
        };
        _config.FrameRate = CmbFps.SelectedIndex switch
        {
            0 => 30,
            2 => 120,
            _ => 60
        };
        _config.OutputDirectory = TxtOutputDir.Text.Trim();
        _config.AutoStartRecording = ChkAutoStart.IsChecked == true;
        _config.StartWithWindows = ChkStartWithWindows.IsChecked == true;
        _config.UseRealtimeGpuPriority = ChkRealtimeGpuPriority.IsChecked == true;
        _config.PlaySoundEffects = ChkSoundEffects.IsChecked == true;

        StartupService.SetEnabled(_config.StartWithWindows);

        uint clipMod = 0;
        if (ChkClipAlt.IsChecked == true) clipMod |= 0x0001;
        if (ChkClipCtrl.IsChecked == true) clipMod |= 0x0002;
        if (ChkClipShift.IsChecked == true) clipMod |= 0x0004;
        _config.ClipHotkeyModifiers = clipMod;
        if (CmbClipKey.SelectedItem is ComboBoxItem clipItem && clipItem.Tag is uint clipVk)
            _config.ClipHotkeyKey = clipVk;

        uint ssMod = 0;
        if (ChkSsAlt.IsChecked == true) ssMod |= 0x0001;
        if (ChkSsCtrl.IsChecked == true) ssMod |= 0x0002;
        if (ChkSsShift.IsChecked == true) ssMod |= 0x0004;
        _config.ScreenshotHotkeyModifiers = ssMod;
        if (CmbSsKey.SelectedItem is ComboBoxItem ssItem && ssItem.Tag is uint ssVk)
            _config.ScreenshotHotkeyKey = ssVk;

        _config.RecordDesktopAudio = ChkDesktopAudio.IsChecked == true;
        _config.DesktopAudioDevice = CmbDesktopAudio.SelectedItem?.ToString() ?? _config.DesktopAudioDevice;
        _config.RecordMicrophone = ChkMicAudio.IsChecked == true;
        _config.MicrophoneDevice = CmbMicAudio.SelectedItem?.ToString() ?? _config.MicrophoneDevice;

        if (!int.TryParse(TxtLanPort.Text, out var lanPort) || lanPort < 1024 || lanPort > 65535)
        {
            System.Windows.MessageBox.Show("Yerel ağ portu 1024 ile 65535 arasında olmalıdır.", "Geçersiz Değer", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _config.EnableLanSync = ChkLanSync.IsChecked == true;
        _config.LanSyncPort = lanPort;
        _config.LanSyncPin = TxtLanPin.Text.Trim();
        _config.EnsureLanSyncPin();

        _config.Save();
        DialogResult = true;
        Close();
    }

    private void BtnRegenPin_Click(object sender, RoutedEventArgs e)
    {
        TxtLanPin.Text = Random.Shared.Next(100000, 999999).ToString();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private async void BtnCheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        BtnCheckUpdate.IsEnabled = false;
        TxtUpdateStatus.Text = "GitHub'da en güncel sürüm kontrol ediliyor...";

        var result = await UpdateService.CheckForUpdateAsync();
        if (!string.IsNullOrEmpty(result.ErrorMessage))
        {
            TxtUpdateStatus.Text = $"Kontrol hatası: {result.ErrorMessage}";
            BtnCheckUpdate.IsEnabled = true;
            return;
        }

        if (!result.IsUpdateAvailable)
        {
            TxtUpdateStatus.Text = $"Güncelsiniz! (v{result.CurrentVersion})";
            BtnCheckUpdate.IsEnabled = true;
            return;
        }

        if (string.IsNullOrEmpty(result.DownloadUrl))
        {
            TxtUpdateStatus.Text = $"Yeni sürüm var (v{result.LatestVersion}), ancak ZIP paketi bulunamadı.";
            BtnCheckUpdate.IsEnabled = true;
            return;
        }

        var confirmed = WindowThemeHelper.ShowConfirmDialog(
            this,
            "Güncelleme Mevcut",
            $"Yeni sürüm bulundu: v{result.LatestVersion} (mevcut: v{result.CurrentVersion})\n\nİndirilip otomatik kurulsun mu?",
            confirmText: "İndir ve Kur",
            cancelText: "Daha Sonra");

        if (!confirmed)
        {
            TxtUpdateStatus.Text = $"Yeni sürüm mevcut: v{result.LatestVersion}";
            BtnCheckUpdate.IsEnabled = true;
            return;
        }

        var (ok, err) = await UpdateService.DownloadAndLaunchInstallerAsync(
            result.DownloadUrl,
            msg => Dispatcher.Invoke(() => TxtUpdateStatus.Text = msg));

        if (!ok)
        {
            TxtUpdateStatus.Text = $"Güncelleme başarısız: {err}";
            BtnCheckUpdate.IsEnabled = true;
            return;
        }

        // Uygulamayı kapat ki güncelleyici script dosyaları yenileyip yeniden başlatsın
        System.Windows.Application.Current.Shutdown();
        Environment.Exit(0);
    }
}
