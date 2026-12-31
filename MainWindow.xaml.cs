using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Forms;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MedalLite.Models;
using MedalLite.Services;

namespace MedalLite;

public partial class MainWindow : Window
{
    private AppConfig _config;
    private MetadataStore _metadata;
    private readonly FFmpegService _ffmpeg;
    private readonly LanSyncServer _lanSync;
    private GlobalHotkeyService? _hotkeys;
    private NotifyIcon? _trayIcon;
    private readonly DispatcherTimer _seekTimer;
    private bool _isDraggingSeek;
    private bool _isPlaying;
    private bool _allowExit;
    private bool _suppressSelectionChanged;
    private bool _clipsDirty;
    private bool _isTakingScreenshot;
    private readonly bool _isFirstRun;

    private readonly List<ClipItem> _allItems = new();
    private readonly ObservableCollection<ClipItem> _filteredItems = new();

    public MainWindow()
    {
        InitializeComponent();
        WindowThemeHelper.AttachDarkTitleBar(this);

        _config = AppConfig.Load();
        _isFirstRun = !AppConfig.ConfigExists();
        _config.EnsureValidOutputDirectory();
        _config.ResolveFfmpegPath();
        _metadata = new MetadataStore(_config.OutputDirectory);
        _ffmpeg = new FFmpegService(_config);
        _lanSync = new LanSyncServer(_config);
        _lanSync.StatusMessage += msg => Dispatcher.Invoke(() => SetFooterStatus(msg));
        _lanSync.AudioClipReceived += fileName => Dispatcher.Invoke(() =>
        {
            _trayIcon?.ShowBalloonTip(2000, "MedalLite", $"Telefondan ses klibi alındı: {fileName}", ToolTipIcon.Info);
            if (IsVisible && WindowState != WindowState.Minimized)
                ReloadClips();
            else
                _clipsDirty = true;
        });

        _ffmpeg.RecordingStateChanged += isRec => Dispatcher.Invoke(() => UpdateRecordingUi(isRec));
        _ffmpeg.StatusMessage += msg => Dispatcher.Invoke(() => SetFooterStatus(msg));

        ClipListBox.ItemsSource = _filteredItems;

        _seekTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _seekTimer.Tick += SeekTimer_Tick;

        SetupTrayIcon();
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;

        // Pencere odağı kaybeder, küçülür veya gizlenirse video her koşulda duraklar
        Deactivated += (_, _) => PausePlayer("odak kaybi");
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) PausePlayer("kucultme"); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) PausePlayer("gizleme"); };
    }

    private void PausePlayer(string reason)
    {
        if (!_isPlaying) return;
        try { Player.Pause(); } catch { }
        _isPlaying = false;
        BtnPlayPause.Content = "▶";
        DiagLog.Write($"PAUSE ({reason})");
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _hotkeys = new GlobalHotkeyService(this);
        RegisterHotkeys();
        RefreshHotkeyFooter();
        ReloadClips();

        if (_isFirstRun)
        {
            var setupWin = new SettingsWindow(_config) { Owner = this };
            if (setupWin.ShowDialog() == true)
            {
                _config.EnsureValidOutputDirectory();
                _metadata = new MetadataStore(_config.OutputDirectory);
                _ffmpeg.UpdateConfig(_config);
                RegisterHotkeys();
                RefreshHotkeyFooter();
                ReloadClips();
            }
            else
            {
                _config.Save();
            }
        }

        if (_config.AutoStartRecording)
            _ffmpeg.StartRecording();
        else
            UpdateRecordingUi(false);

        if (_config.EnableLanSync)
            _lanSync.Start();
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowExit)
        {
            e.Cancel = true;
            StopPlayer();
            _suppressSelectionChanged = true;
            try { ClipListBox.SelectedItem = null; } finally { _suppressSelectionChanged = false; }
            Player.Visibility = Visibility.Collapsed;
            ImageViewer.Visibility = Visibility.Collapsed;
            PlaybackBar.Visibility = Visibility.Collapsed;
            ActionBar.Visibility = Visibility.Collapsed;
            EmptyPlaceholder.Visibility = Visibility.Visible;
            Hide();
            _trayIcon?.ShowBalloonTip(2000, "MedalLite", "Arka planda çalışmaya devam ediyor. Açmak için sistem tepsisindeki simgeye tıklayın.", ToolTipIcon.Info);
            return;
        }

        _seekTimer.Stop();
        StopPlayer();
        _hotkeys?.Dispose();
        _lanSync.Dispose();
        _ffmpeg.Dispose();
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
    }

    private void SetupTrayIcon()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Aç", null, (_, _) => Dispatcher.Invoke(ShowFromTray));
        menu.Items.Add("Klip Al", null, async (_, _) => await TriggerClipAsync());
        menu.Items.Add("Screenshot Al", null, async (_, _) => await TriggerScreenshotAsync());
        menu.Items.Add("Kaydı Başlat / Durdur", null, (_, _) => Dispatcher.Invoke(ToggleRecording));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Çıkış", null, (_, _) => Dispatcher.Invoke(ExitApp));

        System.Drawing.Icon trayGraphic = SystemIcons.Application;
        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        if (File.Exists(icoPath))
        {
            try { trayGraphic = new System.Drawing.Icon(icoPath); } catch { }
        }
        else if (!string.IsNullOrEmpty(Environment.ProcessPath))
        {
            try { trayGraphic = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath) ?? SystemIcons.Application; } catch { }
        }

        _trayIcon = new NotifyIcon
        {
            Icon = trayGraphic,
            Text = "MedalLite",
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(ShowFromTray);
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                Dispatcher.Invoke(ShowFromTray);
        };
    }

    public void BringToFront() => ShowFromTray();

    private void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        if (_clipsDirty || _allItems.Count == 0)
        {
            _clipsDirty = false;
            ReloadClips();
        }
    }

    private void ExitApp()
    {
        _allowExit = true;
        Close();
        System.Windows.Application.Current.Shutdown();
    }

    private void RegisterHotkeys()
    {
        if (_hotkeys == null) return;

        var okClip = _hotkeys.Register(GlobalHotkeyService.ClipHotkeyId, _config.ClipHotkeyModifiers, _config.ClipHotkeyKey,
            () => _ = TriggerClipAsync());
        var okSs = _hotkeys.Register(GlobalHotkeyService.ScreenshotHotkeyId, _config.ScreenshotHotkeyModifiers, _config.ScreenshotHotkeyKey,
            () => _ = TriggerScreenshotAsync());

        if (!okClip || !okSs)
            SetFooterStatus("Uyarı: Seçilen kısayollardan biri başka bir uygulama tarafından kullanılıyor.");
    }

    private void RefreshHotkeyFooter()
    {
        var clipKey = AppConfig.FormatHotkey(_config.ClipHotkeyModifiers, _config.ClipHotkeyKey);
        var ssKey = AppConfig.FormatHotkey(_config.ScreenshotHotkeyModifiers, _config.ScreenshotHotkeyKey);
        FooterHotkeys.Text = $"Klip: {clipKey} ({_config.ClipDurationSeconds} sn)  |  SS: {ssKey}";
    }

    private void UpdateRecordingUi(bool isRecording)
    {
        if (isRecording)
        {
            StatusDot.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE8, 0x6E, 0x1C));
            StatusText.Text = $"Kayıtta  {_config.Resolution} {_config.FrameRate} FPS";
            BtnToggleRecord.Content = "Kaydı Durdur";
        }
        else
        {
            StatusDot.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x63, 0x63, 0x68));
            StatusText.Text = "Durduruldu";
            BtnToggleRecord.Content = "Kaydı Başlat";
        }
    }

    private void SetFooterStatus(string msg)
    {
        FooterStatus.Text = msg;
    }

    private async Task TriggerClipAsync()
    {
        DiagLog.Write($"TRIGGER KLIP ({_config.ClipDurationSeconds}s, isRec={_ffmpeg.IsRecording})");
        Dispatcher.Invoke(() =>
        {
            BtnClipNow.IsEnabled = false;
            SetFooterStatus($"Son {_config.ClipDurationSeconds} sn klip kaydediliyor...");
        });

        string? savedPath = null;
        try
        {
            savedPath = await Task.Run(() => _ffmpeg.SaveClipAsync(_config.ClipDurationSeconds));
        }
        finally
        {
            Dispatcher.Invoke(() => BtnClipNow.IsEnabled = true);
        }

        Dispatcher.Invoke(() =>
        {
            if (savedPath != null)
            {
                if (_config.PlaySoundEffects)
                    SoundService.PlayClipSaved();
                _trayIcon?.ShowBalloonTip(2000, "MedalLite", $"Klip kaydedildi: {Path.GetFileName(savedPath)}", ToolTipIcon.Info);
                if (IsVisible && WindowState != WindowState.Minimized)
                    ReloadClips();
                else
                    _clipsDirty = true;
            }
            else
            {
                _trayIcon?.ShowBalloonTip(2500, "MedalLite", "Klip alınamadı. Kayıt açık mı kontrol edin (diag.log).", ToolTipIcon.Warning);
            }
        });
    }

    private async Task TriggerScreenshotAsync()
    {
        if (_isTakingScreenshot) return;
        _isTakingScreenshot = true;
        DiagLog.Write("TRIGGER SS");

        string? savedPath = null;
        try
        {
            savedPath = await Task.Run(() => _ffmpeg.TakeScreenshot());
        }
        finally
        {
            _isTakingScreenshot = false;
        }

        Dispatcher.Invoke(() =>
        {
            if (savedPath != null)
            {
                if (_config.PlaySoundEffects)
                    SoundService.PlayScreenshotTaken();
                _trayIcon?.ShowBalloonTip(1500, "MedalLite", $"Screenshot alındı: {Path.GetFileName(savedPath)}", ToolTipIcon.Info);
                if (IsVisible && WindowState != WindowState.Minimized)
                    ReloadClips();
                else
                    _clipsDirty = true;
            }
            else
            {
                _trayIcon?.ShowBalloonTip(2000, "MedalLite", "Ekran görüntüsü alınamadı (diag.log).", ToolTipIcon.Warning);
            }
        });
    }

    private void ToggleRecording()
    {
        if (_ffmpeg.IsRecording)
            _ffmpeg.StopRecording();
        else if (!_ffmpeg.StartRecording() && !string.IsNullOrEmpty(_ffmpeg.LastError))
            SetFooterStatus($"Hata: {_ffmpeg.LastError}");
    }

    private void ReloadClips()
    {
        var selectedPath = (ClipListBox.SelectedItem as ClipItem)?.FullPath;
        _allItems.Clear();

        if (Directory.Exists(_config.OutputDirectory))
        {
            var files = Directory.GetFiles(_config.OutputDirectory)
                .Where(f =>
                {
                    var ext = Path.GetExtension(f).ToLowerInvariant();
                    return ext is ".mp4" or ".mkv" or ".mov" or ".webm" or ".png" or ".jpg" or ".jpeg";
                })
                .ToList();

            var audioSub = string.IsNullOrWhiteSpace(_config.AudioSyncSubfolder) ? "TelefonSes" : _config.AudioSyncSubfolder;
            var audioDir = Path.Combine(_config.OutputDirectory, audioSub);
            if (Directory.Exists(audioDir))
            {
                files.AddRange(Directory.GetFiles(audioDir).Where(f =>
                {
                    var ext = Path.GetExtension(f).ToLowerInvariant();
                    return ext is ".m4a" or ".wav";
                }));
            }

            foreach (var file in files.OrderByDescending(File.GetCreationTimeUtc))
            {
                var fn = Path.GetFileName(file);
                var item = ClipItem.FromFile(file, _metadata.Get(fn), _ffmpeg.ThumbsDir);
                _allItems.Add(item);
            }
        }

        ApplyFilter(selectedPath);
    }

    private void ApplyFilter(string? preservePath = null)
    {
        _suppressSelectionChanged = true;
        try
        {
            _filteredItems.Clear();
            var query = TxtSearch?.Text?.Trim() ?? string.Empty;

            foreach (var item in _allItems)
            {
                if (FilterFav.IsChecked == true && !item.IsFavorite) continue;
                if (FilterClips.IsChecked == true && !item.IsVideo) continue;
                if (FilterShots.IsChecked == true && !item.IsImage) continue;
                if (FilterAudio.IsChecked == true && !item.IsAudio) continue;

                if (!string.IsNullOrEmpty(query) &&
                    !item.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !item.FileName.Contains(query, StringComparison.OrdinalIgnoreCase))
                    continue;

                _filteredItems.Add(item);
            }

            if (!string.IsNullOrEmpty(preservePath))
            {
                var match = _filteredItems.FirstOrDefault(i => i.FullPath == preservePath);
                if (match != null)
                    ClipListBox.SelectedItem = match;
            }
        }
        finally
        {
            _suppressSelectionChanged = false;
        }
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded)
            ApplyFilter((ClipListBox.SelectedItem as ClipItem)?.FullPath);
    }

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded)
            ApplyFilter((ClipListBox.SelectedItem as ClipItem)?.FullPath);
    }

    private void ClipListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Liste yenilenirken veya pencere arka planda/tepsideyken ASLA video oynatma
        if (_suppressSelectionChanged || !IsVisible || WindowState == WindowState.Minimized)
            return;

        StopPlayer();

        if (ClipListBox.SelectedItem is not ClipItem item || !File.Exists(item.FullPath))
        {
            EmptyPlaceholder.Visibility = Visibility.Visible;
            AudioPlaceholder.Visibility = Visibility.Collapsed;
            Player.Visibility = Visibility.Collapsed;
            ImageViewer.Visibility = Visibility.Collapsed;
            PlaybackBar.Visibility = Visibility.Collapsed;
            ActionBar.Visibility = Visibility.Collapsed;
            return;
        }

        EmptyPlaceholder.Visibility = Visibility.Collapsed;
        ActionBar.Visibility = Visibility.Visible;
        SelectedTitle.Text = item.DisplayName;
        SelectedMeta.Text = $"{item.FormattedDate}  •  {item.FormattedSize}  •  {item.FileName}";
        BtnFavorite.Content = item.IsFavorite ? "★ Favorilerde" : "☆ Favori";

        if (item.IsVideo || item.IsAudio)
        {
            ImageViewer.Visibility = Visibility.Collapsed;
            Player.Visibility = Visibility.Visible;
            AudioPlaceholder.Visibility = item.IsAudio ? Visibility.Visible : Visibility.Collapsed;
            if (item.IsAudio)
                TxtAudioTitle.Text = item.DisplayName;
            PlaybackBar.Visibility = Visibility.Visible;

            Player.Source = new Uri(item.FullPath);
            Player.Volume = VolumeSlider.Value;
            // Uygulama önde değilse (odak oyundaysa) asla otomatik oynatma
            if (IsActive)
            {
                DiagLog.Write($"PLAY {item.FileName}");
                Player.Play();
                _isPlaying = true;
                BtnPlayPause.Content = "⏸";
            }
            else
            {
                Player.Pause();
                _isPlaying = false;
                BtnPlayPause.Content = "▶";
            }
            _seekTimer.Start();
        }
        else
        {
            AudioPlaceholder.Visibility = Visibility.Collapsed;
            Player.Visibility = Visibility.Collapsed;
            PlaybackBar.Visibility = Visibility.Collapsed;
            ImageViewer.Visibility = Visibility.Visible;

            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(item.FullPath);
                bmp.EndInit();
                ImageViewer.Source = bmp;
            }
            catch
            {
                ImageViewer.Source = null;
            }
        }
    }

    private void StopPlayer()
    {
        _seekTimer.Stop();
        try
        {
            Player.Stop();
            Player.Source = null;
        }
        catch { }
        _isPlaying = false;
    }

    private void Player_MediaOpened(object sender, RoutedEventArgs e)
    {
        if (Player.NaturalDuration.HasTimeSpan)
        {
            SeekSlider.Maximum = Player.NaturalDuration.TimeSpan.TotalSeconds;
            UpdateTimeLabel(TimeSpan.Zero, Player.NaturalDuration.TimeSpan);
        }
    }

    private void Player_MediaEnded(object sender, RoutedEventArgs e)
    {
        Player.Position = TimeSpan.Zero;
        Player.Pause();
        _isPlaying = false;
        BtnPlayPause.Content = "▶";
    }

    private void SeekTimer_Tick(object? sender, EventArgs e)
    {
        if (!_isDraggingSeek && Player.NaturalDuration.HasTimeSpan)
        {
            SeekSlider.Value = Player.Position.TotalSeconds;
            UpdateTimeLabel(Player.Position, Player.NaturalDuration.TimeSpan);
        }
    }

    private void UpdateTimeLabel(TimeSpan cur, TimeSpan total)
    {
        TxtTime.Text = $"{cur:mm\\:ss} / {total:mm\\:ss}";
    }

    private void BtnPlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (Player.Source == null) return;
        if (_isPlaying)
        {
            Player.Pause();
            _isPlaying = false;
            BtnPlayPause.Content = "▶";
        }
        else
        {
            Player.Play();
            _isPlaying = true;
            BtnPlayPause.Content = "⏸";
        }
    }

    private void SeekSlider_DragStarted(object sender, DragStartedEventArgs e) => _isDraggingSeek = true;

    private void SeekSlider_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _isDraggingSeek = false;
        Player.Position = TimeSpan.FromSeconds(SeekSlider.Value);
    }

    private void SeekSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isDraggingSeek && Player.NaturalDuration.HasTimeSpan)
            UpdateTimeLabel(TimeSpan.FromSeconds(SeekSlider.Value), Player.NaturalDuration.TimeSpan);
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Player != null)
            Player.Volume = e.NewValue;
    }

    private void ToggleFavorite(ClipItem item)
    {
        item.IsFavorite = !item.IsFavorite;
        _metadata.SetFavorite(item.FileName, item.IsFavorite);
        if (ReferenceEquals(ClipListBox.SelectedItem, item))
            BtnFavorite.Content = item.IsFavorite ? "★ Favorilerde" : "☆ Favori";

        if (FilterFav.IsChecked == true && !item.IsFavorite)
            ApplyFilter();
    }

    private void CardFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is ClipItem item)
            ToggleFavorite(item);
        e.Handled = true;
    }

    private void BtnFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (ClipListBox.SelectedItem is ClipItem item)
            ToggleFavorite(item);
    }

    private void BtnRename_Click(object sender, RoutedEventArgs e)
    {
        if (ClipListBox.SelectedItem is not ClipItem item) return;

        var newName = ShowRenameDialog(item.DisplayName);
        if (string.IsNullOrWhiteSpace(newName)) return;

        item.DisplayName = newName.Trim();
        _metadata.SetDisplayName(item.FileName, item.DisplayName);
        SelectedTitle.Text = item.DisplayName;
        SetFooterStatus($"Yeniden adlandırıldı: {item.DisplayName}");
    }

    private string? ShowRenameDialog(string currentName)
    {
        var dialog = new Window
        {
            Title = "Yeniden Adlandır",
            Width = 400,
            Height = 160,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x11, 0x11, 0x12)),
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xEB, 0xEB, 0xEB))
        };

        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = "Yeni ad", Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xCF, 0xCF, 0xD4)), Margin = new Thickness(0, 0, 0, 6) });
        var tb = new System.Windows.Controls.TextBox
        {
            Text = currentName,
            Height = 30,
            Padding = new Thickness(8, 5, 8, 5),
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x17, 0x17, 0x19)),
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xEB, 0xEB, 0xEB)),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE8, 0x6E, 0x1C)),
            CaretBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE8, 0x6E, 0x1C))
        };
        tb.SelectAll();
        panel.Children.Add(tb);

        var btns = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var btnOk = new System.Windows.Controls.Button { Content = "Kaydet", Width = 80, Margin = new Thickness(0, 0, 8, 0), IsDefault = true, Style = (Style)FindResource("AccentButton") };
        var btnCancel = new System.Windows.Controls.Button { Content = "İptal", Width = 70, IsCancel = true, Style = (Style)FindResource("DarkButton") };
        btnOk.Click += (_, _) => { dialog.DialogResult = true; dialog.Close(); };
        btns.Children.Add(btnOk);
        btns.Children.Add(btnCancel);
        panel.Children.Add(btns);

        dialog.Content = panel;
        WindowThemeHelper.AttachDarkTitleBar(dialog);
        tb.Focus();
        return dialog.ShowDialog() == true ? tb.Text : null;
    }

    private void BtnOpenExternal_Click(object sender, RoutedEventArgs e)
    {
        if (ClipListBox.SelectedItem is not ClipItem item || !File.Exists(item.FullPath)) return;
        StopPlayer();
        BtnPlayPause.Content = "▶";
        Process.Start(new ProcessStartInfo(item.FullPath) { UseShellExecute = true });
    }

    private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (ClipListBox.SelectedItem is not ClipItem item || !File.Exists(item.FullPath)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.FullPath}\"") { UseShellExecute = true });
    }

    private async void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (ClipListBox.SelectedItem is not ClipItem item) return;

        var confirmed = WindowThemeHelper.ShowConfirmDialog(
            this,
            "Silme Onayı",
            $"\"{item.DisplayName}\" dosyası kalıcı olarak silinsin mi?\n\nBu işlem geri alınamaz.",
            confirmText: "Sil",
            cancelText: "İptal",
            isDanger: true);

        if (!confirmed) return;

        // Önizleme ve küçük resim tutamaçlarını tamamen serbest bırak
        StopPlayer();
        ImageViewer.Source = null;
        item.ThumbnailImage = null;
        var thumbToDelete = item.IsVideo ? item.ThumbnailPath : null;
        var fullToDelete = item.FullPath;
        var fileName = item.FileName;
        var displayName = item.DisplayName;

        try
        {
            await DeleteFileWithRetryAsync(fullToDelete);
            if (!string.IsNullOrEmpty(thumbToDelete))
                await DeleteFileWithRetryAsync(thumbToDelete);

            _metadata.Remove(fileName);
            ReloadClips();
            SetFooterStatus($"Silindi: {displayName}");
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"Dosya silinemedi: {ex.Message}", "Hata", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static async Task DeleteFileWithRetryAsync(string path)
    {
        if (!File.Exists(path)) return;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                File.Delete(path);
                return;
            }
            catch (IOException) when (attempt < 4)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                await Task.Delay(120);
            }
        }
    }

    private void BtnToggleRecord_Click(object sender, RoutedEventArgs e) => ToggleRecording();

    private async void BtnClipNow_Click(object sender, RoutedEventArgs e) => await TriggerClipAsync();

    private async void BtnScreenshot_Click(object sender, RoutedEventArgs e) => await TriggerScreenshotAsync();

    private void BtnSettings_Click(object sender, RoutedEventArgs e)
    {
        var wasRecording = _ffmpeg.IsRecording;
        var win = new SettingsWindow(_config) { Owner = this };
        if (win.ShowDialog() == true)
        {
            _ffmpeg.StopRecording();
            Directory.CreateDirectory(_config.OutputDirectory);
            _metadata = new MetadataStore(_config.OutputDirectory);
            _ffmpeg.UpdateConfig(_config);
            _lanSync.UpdateConfig(_config);
            if (_config.EnableLanSync)
                _lanSync.Start();
            else
                _lanSync.Stop();
            RegisterHotkeys();
            RefreshHotkeyFooter();
            ReloadClips();

            if (wasRecording)
                _ffmpeg.StartRecording();
            SetFooterStatus("Ayarlar kaydedildi.");
        }
    }
}
