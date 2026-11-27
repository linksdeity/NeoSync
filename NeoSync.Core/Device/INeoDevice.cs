// The device operations NeoSync's UI relies on, so a real USB-attached Neo (NeoDevice) and the
// file-backed stand-in (VirtualNeoDevice) are interchangeable.
using NeoSync.Core.Protocol;

namespace NeoSync.Core.Device;

public interface INeoDevice : IDisposable
{
    List<NeoApplet> EnumerateApplets();
    void Restart();
    uint GetAvailableRam();
    uint GetAvailableRom();
    int GetAppletFileCount(NeoApplet applet);
    NeoFileAttributes? GetFileAttributes(NeoApplet applet, int fileIndex);
    byte[]? ReadFile(NeoApplet applet, int fileIndex, int maxBytes = 65536);
    bool WriteFile(NeoApplet applet, int fileIndex, byte[] data);
}
