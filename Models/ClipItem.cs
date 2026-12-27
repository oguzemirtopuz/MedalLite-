using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace RealMedal.Models;

// Galeride gösterilen klip veya ekran görüntüsü öğesi
public class ClipItem : INotifyPropertyChanged
{
    private string _displayName = string.Empty;
    private bool _isFavorite;
    private string? _thumbnailPath;

    public string FileName { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public string MediaType { get; set; } = "clip"; // "clip" veya "screenshot"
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

    public bool IsVideo => MediaType == "clip";
    public string FavoriteGlyph => IsFavorite ? "★" : "☆";
    public string TypeBadge => IsVideo ? "KLİP" : "SS";
    public string FormattedDate => CreatedAt.ToString("dd.MM.yyyy HH:mm");
    public string FormattedSize
    {
        get
        {
            double mb = FileSizeBytes / (1024.0 * 1024.0);
            return mb >= 1024 ? $"{mb / 1024.0:F2} GB" : $"{mb:F1} MB";
        }
    }

    public static ClipItem FromFile(string path, ClipMetadataEntry? meta, string thumbsDir)
    {
        var fi = new FileInfo(path);
        var ext = fi.Extension.ToLowerInvariant();
        var isVideo = ext is ".mp4" or ".mkv" or ".mov" or ".webm";
        var defaultName = Path.GetFileNameWithoutExtension(fi.Name);
        var thumbCandidate = isVideo
            ? Path.Combine(thumbsDir, $"{defaultName}.jpg")
            : path;

        return new ClipItem
        {
            FileName = fi.Name,
            FullPath = fi.FullName,
            DisplayName = !string.IsNullOrWhiteSpace(meta?.DisplayName) ? meta.DisplayName : defaultName,
            MediaType = isVideo ? "clip" : "screenshot",
            IsFavorite = meta?.IsFavorite ?? false,
            CreatedAt = fi.CreationTime,
            FileSizeBytes = fi.Exists ? fi.Length : 0,
            ThumbnailPath = File.Exists(thumbCandidate) ? thumbCandidate : null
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
