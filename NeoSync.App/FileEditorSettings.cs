using System.Diagnostics;
using System.Text.Json;

namespace NeoSync.App;

internal sealed record FileEditorOptions(
    float FontSize = 10f, bool SpellCheck = true, bool Lines = false, bool Stripes = false)
{
    internal const float MinimumFontSize = 7f;
    internal const float MaximumFontSize = 28f;
    internal bool IsValid => float.IsFinite(FontSize)
        && FontSize >= MinimumFontSize && FontSize <= MaximumFontSize;
}

/// <summary>Remembers each file slot's preview options between windows and connections.</summary>
internal sealed class FileEditorSettings(string path)
{
    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "NeoSync", "file-editor-settings.json");

    private Dictionary<string, FileEditorOptions>? _options;

    public FileEditorOptions Get(string fileKey)
    {
        Load();
        return _options!.TryGetValue(fileKey, out var options) ? options : new FileEditorOptions();
    }

    public void Set(string fileKey, FileEditorOptions? options)
    {
        if (options is not null && !options.IsValid)
            throw new ArgumentOutOfRangeException(nameof(options));
        Load();
        if (options is null)
        {
            if (!_options!.Remove(fileKey)) return;
        }
        else if (_options!.TryGetValue(fileKey, out var current) && current == options) return;
        else _options[fileKey] = options;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(_options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Could not save file editor settings: {ex.Message}");
        }
    }

    private void Load()
    {
        if (_options is not null) return;
        _options = new Dictionary<string, FileEditorOptions>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(path)) return;
            var saved = JsonSerializer.Deserialize<Dictionary<string, FileEditorOptions?>>(File.ReadAllText(path))
                ?? throw new JsonException("Expected file editor settings.");
            foreach (var (key, options) in saved)
            {
                if (options is not null && options.IsValid) _options[key] = options;
                else Trace.TraceWarning($"Invalid editor settings for file slot '{key}'.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning($"Could not read file editor settings: {ex.Message}");
        }
    }
}
