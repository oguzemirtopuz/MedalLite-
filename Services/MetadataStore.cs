using System.IO;
using System.Text.Json;
using RealMedal.Models;

namespace RealMedal.Services;

// Klip isimlerini ve favori durumlarını metadata.json dosyasında saklar
public class MetadataStore
{
    private readonly string _metadataPath;
    private Dictionary<string, ClipMetadataEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public MetadataStore(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        _metadataPath = Path.Combine(outputDirectory, "metadata.json");
        Load();
    }

    private void Load()
    {
        try
        {
            if (File.Exists(_metadataPath))
            {
                var json = File.ReadAllText(_metadataPath);
                var data = JsonSerializer.Deserialize<Dictionary<string, ClipMetadataEntry>>(json);
                if (data != null)
                    _entries = new Dictionary<string, ClipMetadataEntry>(data, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch
        {
            _entries = new(StringComparer.OrdinalIgnoreCase);
        }
    }

    public void Save()
    {
        try
        {
            var options = new JsonSerializerOptions { WriteIndented = true };
            File.WriteAllText(_metadataPath, JsonSerializer.Serialize(_entries, options));
        }
        catch
        {
            // Yazma hatası olursa uygulama çökmesin
        }
    }

    public ClipMetadataEntry? Get(string fileName)
        => _entries.TryGetValue(fileName, out var entry) ? entry : null;

    public void SetDisplayName(string fileName, string displayName)
    {
        if (!_entries.TryGetValue(fileName, out var entry))
        {
            entry = new ClipMetadataEntry();
            _entries[fileName] = entry;
        }
        entry.DisplayName = displayName;
        Save();
    }

    public void SetFavorite(string fileName, bool isFavorite)
    {
        if (!_entries.TryGetValue(fileName, out var entry))
        {
            entry = new ClipMetadataEntry();
            _entries[fileName] = entry;
        }
        entry.IsFavorite = isFavorite;
        Save();
    }

    public void Remove(string fileName)
    {
        if (_entries.Remove(fileName))
            Save();
    }

    public void RenameKey(string oldFileName, string newFileName)
    {
        if (_entries.Remove(oldFileName, out var entry))
        {
            _entries[newFileName] = entry;
            Save();
        }
    }
}
