namespace NeoSync.App;

/// <summary>Persists the user's chosen Quick Sync destination folder across runs. The Virtual Neo
/// keeps its own folder so its files never mix with a physical Neo's.</summary>
internal static class QuickSyncSettings
{
    private static string AppDataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NeoSync");

    private static string ConfigPath(bool virtualNeo)
        => Path.Combine(AppDataFolder, virtualNeo ? "quicksync-folder-virtual.txt" : "quicksync-folder.txt");

    public static string DefaultFolder(bool virtualNeo) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        virtualNeo ? "VirtualNeoSync" : "NeoSync");

    public static string GetFolder(bool virtualNeo)
    {
        try
        {
            string configPath = ConfigPath(virtualNeo);
            string? saved = File.Exists(configPath) ? File.ReadAllText(configPath).Trim() : null;
            return string.IsNullOrEmpty(saved) ? DefaultFolder(virtualNeo) : saved;
        }
        catch
        {
            return DefaultFolder(virtualNeo);
        }
    }

    public static void SetFolder(bool virtualNeo, string path)
    {
        Directory.CreateDirectory(AppDataFolder);
        File.WriteAllText(ConfigPath(virtualNeo), path);
    }
}