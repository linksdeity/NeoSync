using System.Text.Json;

namespace NeoSync.App;

/// <summary>Stores local labels for numbered Neo file slots.</summary>
internal sealed class FileNameSettings(string path)
{
    public const int MaxNameLength = 80;

    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "NeoSync", "file-names.json");

    private Dictionary<string, string>? _names;

    public string? Get(string fileKey)
    {
        Load();
        return _names!.TryGetValue(fileKey, out string? name) ? name : null;
    }

    public void Set(string fileKey, string? name)
    {
        string? normalized = name?.Trim();
        if (normalized is { Length: 0 }) normalized = null;
        if (normalized is not null
            && (normalized.Length > MaxNameLength || normalized.Any(char.IsControl)))
            throw new ArgumentException("The name is too long or contains control characters.", nameof(name));

        Load();
        if (normalized is null && !_names!.ContainsKey(fileKey)) return;
        if (normalized is not null && _names!.TryGetValue(fileKey, out string? current) && current == normalized) return;

        var updated = new Dictionary<string, string>(_names!, StringComparer.Ordinal);
        if (normalized is null) updated.Remove(fileKey);
        else updated[fileKey] = normalized;

        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        string tempPath = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(updated));
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
        _names = updated;
    }

    private void Load()
    {
        if (_names is not null) return;

        string json;
        try { json = File.ReadAllText(path); }
        catch (FileNotFoundException) { _names = new(StringComparer.Ordinal); return; }
        catch (DirectoryNotFoundException) { _names = new(StringComparer.Ordinal); return; }

        var saved = JsonSerializer.Deserialize<Dictionary<string, string?>>(json)
            ?? throw new JsonException("Expected a collection of file names.");
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, name) in saved)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength || name.Any(char.IsControl))
                throw new JsonException("A saved file name is invalid.");
            names.Add(key, name);
        }
        _names = names;
    }
}
