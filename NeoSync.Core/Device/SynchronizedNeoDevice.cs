// Serializes access to a device whose protocol can only handle one exchange at a time, so
// several windows (e.g. multiple preview editors saving) can share one connection safely.
using NeoSync.Core.Protocol;

namespace NeoSync.Core.Device;

public sealed class SynchronizedNeoDevice(INeoDevice inner) : INeoDevice
{
    private readonly object _lock = new();

    public List<NeoApplet> EnumerateApplets() { lock (_lock) return inner.EnumerateApplets(); }
    public void Restart() { lock (_lock) inner.Restart(); }
    public uint GetAvailableRam() { lock (_lock) return inner.GetAvailableRam(); }
    public uint GetAvailableRom() { lock (_lock) return inner.GetAvailableRom(); }
    public int GetAppletFileCount(NeoApplet applet) { lock (_lock) return inner.GetAppletFileCount(applet); }

    public NeoFileAttributes? GetFileAttributes(NeoApplet applet, int fileIndex)
    {
        lock (_lock) return inner.GetFileAttributes(applet, fileIndex);
    }

    public byte[]? ReadFile(NeoApplet applet, int fileIndex, int maxBytes = 65536)
    {
        lock (_lock) return inner.ReadFile(applet, fileIndex, maxBytes);
    }

    public bool WriteFile(NeoApplet applet, int fileIndex, byte[] data)
    {
        lock (_lock) return inner.WriteFile(applet, fileIndex, data);
    }

    public void Dispose() { lock (_lock) inner.Dispose(); }
}
