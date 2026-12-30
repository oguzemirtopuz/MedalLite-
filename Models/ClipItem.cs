using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;

namespace MedalLite.Models;

// Galeride gösterilen klip veya ekran görüntüsü öğesi
public class ClipItem : INotifyPropertyChanged
{
    private string _displayName = string.Empty;
    private bool _isFavorite;
    private string? _thumbnailPath;
    private BitmapImage? _thumbnailImage;

    public string FileName { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public string MediaType { get; set; } = "clip"; // "clip", "screenshot" veya "audio"
    public DateTime CreatedAt { get; set; }
    public long FileSizeBytes { get; set; }

    public string DisplayName
    {
        get => _displayName;
        set
        {
            if (_displayName != value)
            {
                _displayName = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite != value)
            {
                _isFavorite = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FavoriteGlyph));
            }
        }
    }

    public string? ThumbnailPath
    {
        get => _thumbnailPath;
        set
        {
            if (_thumbnailPath != value)
            {
                _thumbnailPath = value;
                OnPropertyChanged();
            }
        }
    }

    // Dosyayı kilitlememesi için bellek içine yüklenen (OnLoad) küçük resim
    public BitmapImage? ThumbnailImage
    {
        get => _thumbnailImage;
        set
        {
            if (!ReferenceEquals(_thumbnailImage, value))
            {
                _thumbnailImage = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsVideo => MediaType == "clip";
    public bool IsAudio => MediaType == "audio";
    public bool IsImage => MediaType == "screenshot";
    public string FavoriteGlyph => IsFavorite ? "★" : "☆";
    public string TypeBadge => MediaType switch
    {
        "clip" => "KLİP",
        "audio" => "SES",
        _ => "SS"
    };
    public string FormattedDate => CreatedAt.ToString("dd.MM.yyyy HH:mm");
    public string FormattedSize
    {
        get
        {
            double kb = FileSizeBytes / 1024.0;
            if (kb < 1024.0) return $"{kb:F0} KB";
            double mb = kb / 1024.0;
            return mb >= 1024 ? $"{mb / 1024.0:F2} GB" : $"{mb:F1} MB";
        }
    }

    // Küçük resmi FileShare.Read ile belleğe okur ve dosya tutamacını hemen serbest bırakır
    public static BitmapImage? LoadUnlockedThumbnail(string? path, int decodeWidth = 240)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return null;

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = decodeWidth;
            bmp.StreamSource = fs;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public static ClipItem FromFile(string path, ClipMetadataEntry? meta, string thumbsDir)
    {
        var fi = new FileInfo(path);
        var ext = fi.Extension.ToLowerInvariant();
        var isVideo = ext is ".mp4" or ".mkv" or ".mov" or ".webm";
        var isAudio = ext is ".m4a" or ".wav";
        var defaultName = Path.GetFileNameWithoutExtension(fi.Name);
        var thumbCandidate = isVideo
            ? Path.Combine(thumbsDir, $"{defaultName}.jpg")
            : (isAudio ? null : path);

        var resolvedThumb = !string.IsNullOrEmpty(thumbCandidate) && File.Exists(thumbCandidate)
            ? thumbCandidate
            : null;

        return new ClipItem
        {
            FileName = fi.Name,
            FullPath = fi.FullName,
            DisplayName = !string.IsNullOrWhiteSpace(meta?.DisplayName) ? meta.DisplayName : defaultName,
            MediaType = isVideo ? "clip" : (isAudio ? "audio" : "screenshot"),
            IsFavorite = meta?.IsFavorite ?? false,
            CreatedAt = fi.CreationTime,
            FileSizeBytes = fi.Exists ? fi.Length : 0,
            ThumbnailPath = resolvedThumb,
            ThumbnailImage = LoadUnlockedThumbnail(resolvedThumb)
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? prop = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
}

public class ClipMetadataEntry
{
    public string? DisplayName { get; set; }
    public bool IsFavorite { get; set; }
}
