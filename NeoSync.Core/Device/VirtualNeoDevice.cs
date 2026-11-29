// A software stand-in for a connected Neo: the AlphaWord applet's eight files are stored as raw
// AlphaWord bytes in a folder on this PC, so everything that works against a real Neo (tree,
// preview/edit, Upload, Download, Delete, Quick Sync) can be used without hardware.
//
// Unlike a real Neo, file content here is persisted unencrypted on disk by design.
using NeoSync.Core.Protocol;

namespace NeoSync.Core.Device;

public sealed class VirtualNeoDevice : INeoDevice
{
    public const int FileCount = 8;
    public const uint AlphaWordAppletId = 0xa000;

    /// <summary>Text storage shared by all files, roughly what a real Neo offers AlphaWord.</summary>
    public const uint RamCapacityBytes = 400 * 1024;

    private const int MinFileSize = 512;
    private const byte PadByte = 0xa7;

    private readonly string _folder;
    private readonly object _lock = new();
    private readonly NeoApplet _alphaWord = new()
    {
        AppletId  = AlphaWordAppletId,
        Name      = "AlphaWord Plus",
        FileCount = FileCount
    };

    public VirtualNeoDevice(string folder)
    {
        _folder = folder;
        Directory.CreateDirectory(_folder);
        for (int i = 1; i <= FileCount; i++)
        {
            string path = FilePath(i);
            if (!File.Exists(path)) WriteAtomic(path, EmptyFile());
        }
    }

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NeoSync", "VirtualNeo");

    public string Folder => _folder;

    public List<NeoApplet> EnumerateApplets() => [_alphaWord];

    public void Restart() { }

    public uint GetAvailableRam()
    {
        lock (_lock)
        {
            long used = 0;
            for (int i = 1; i <= FileCount; i++) used += FileLength(i);
            long free = Math.Max(0, RamCapacityBytes - used);
            // A real Neo reports free RAM in 256-byte units.
            return (uint)(free / 256 * 256);
        }
    }

    public uint GetAvailableRom() => 0;

    public int GetAppletFileCount(NeoApplet applet) => IsAlphaWord(applet) ? FileCount : 0;

    public NeoFileAttributes? GetFileAttributes(NeoApplet applet, int fileIndex)
    {
        if (!IsValid(applet, fileIndex)) return null;
        lock (_lock)
        {
            return new NeoFileAttributes
            {
                FileName  = $"File {fileIndex}",
                MinSize   = MinFileSize,
                AllocSize = (uint)Math.Max(MinFileSize, FileLength(fileIndex)),
                Flags     = NeoFileAttributes.FlagUnknown1 | (fileIndex == 1 ? NeoFileAttributes.FlagCurrent : 0)
            };
        }
    }

    public byte[]? ReadFile(NeoApplet applet, int fileIndex, int maxBytes = 65536)
    {
        if (!IsValid(applet, fileIndex)) return null;
        lock (_lock)
        {
            byte[] data;
            try { data = File.ReadAllBytes(FilePath(fileIndex)); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }

            if (data.Length == 0) return null;
            if (data.Length <= maxBytes) return data;
            byte[] truncated = data[..maxBytes];
            Array.Clear(data);
            return truncated;
        }
    }

    /// <summary>Maximum file size after replacing this slot, accounting for the other files.</summary>
    public uint? GetMaximumFileSize(NeoApplet applet, int fileIndex)
    {
        if (!IsValid(applet, fileIndex)) return null;
        lock (_lock) return MaximumFileSize(fileIndex);
    }

    public bool WriteFile(NeoApplet applet, int fileIndex, byte[] data)
    {
        if (!IsValid(applet, fileIndex)) return false;
        lock (_lock)
        {
            if (data.Length > MaximumFileSize(fileIndex)) return false;

            try { WriteAtomic(FilePath(fileIndex), data); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            return true;
        }
    }

    public void Dispose() { }

    private bool IsValid(NeoApplet applet, int fileIndex)
        => IsAlphaWord(applet) && fileIndex >= 1 && fileIndex <= FileCount;

    private static bool IsAlphaWord(NeoApplet applet) => applet.AppletId == AlphaWordAppletId;

    private uint MaximumFileSize(int fileIndex)
    {
        long othersUsed = 0;
        for (int i = 1; i <= FileCount; i++)
            if (i != fileIndex) othersUsed += FileLength(i);
        return (uint)Math.Max(0, RamCapacityBytes - othersUsed);
    }

    private string FilePath(int fileIndex) => Path.Combine(_folder, $"File{fileIndex}.alphaword");

    private long FileLength(int fileIndex)
    {
        var info = new FileInfo(FilePath(fileIndex));
        return info.Exists ? info.Length : 0;
    }

    private static byte[] EmptyFile()
    {
        byte[] data = new byte[MinFileSize];
        Array.Fill(data, PadByte);
        return data;
    }

    private static void WriteAtomic(string path, byte[] data)
    {
        string temp = path + ".tmp";
        File.WriteAllBytes(temp, data);
        File.Move(temp, path, overwrite: true);
    }
}
