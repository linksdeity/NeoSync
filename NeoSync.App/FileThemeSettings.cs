using System.Diagnostics;

namespace NeoSync.App;

/// <summary>Remembers themes chosen for individual files. Files without an entry follow the
/// main window's theme.</summary>
internal sealed class FileThemeSettings(string path)
{
    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "NeoSync", "file-themes.txt");

    private Dictionary<string, string>? _themes;

    public AppTheme? Get(string fileKey)
    {
        Load();
        return _themes!.TryGetValue(fileKey, out string? name)
            ? AppTheme.All.FirstOrDefault(t => t.Name == name)
            : null;
    }

    /// <summary>Stores a file's theme; null makes the file follow the main theme again.</summary>
    public void Set(string fileKey, AppTheme? theme)
    {
        Load();
        if (theme is null)
        {
            if (!_themes!.Remove(fileKey)) return;
        }
        else if (_themes!.TryGetValue(fileKey, out string? current) && current == theme.Name) return;
        else _themes[fileKey] = theme.Name;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllLines(path, _themes.Select(entry => $"{entry.Key}\t{entry.Value}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Could not save file themes: {ex.Message}");
        }
    }

    private void Load()
    {
        if (_themes is not null) return;
        _themes = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(path)) return;
            foreach (string line in File.ReadAllLines(path))
            {
                int tab = line.IndexOf('\t');
                if (tab > 0) _themes[line[..tab]] = line[(tab + 1)..];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Could not read file themes: {ex.Message}");
        }
    }
}
