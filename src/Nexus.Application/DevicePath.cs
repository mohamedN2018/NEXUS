using System.Runtime.InteropServices;

namespace Nexus.Application;

/// <summary>Windows drivers and events name files by volume (\Device\HarddiskVolume3\...); people and rules use drive letters.</summary>
public static partial class DevicePath
{
    static readonly Lazy<Dictionary<string, string>> Volumes = new(() =>
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var buf = new char[512];
        foreach (var drive in Environment.GetLogicalDrives())
        {
            uint n = QueryDosDevice(drive[..2], buf, (uint)buf.Length);
            if (n > 0) d[new string(buf, 0, Array.IndexOf(buf, '\0'))] = drive[..2];
        }
        return d;
    });

    /// <summary>Returns the text unchanged when the volume has no drive letter.</summary>
    public static string ToDos(string device)
    {
        foreach (var (dev, drive) in Volumes.Value) if (device.StartsWith(dev + "\\", StringComparison.OrdinalIgnoreCase)) return drive + device[dev.Length..];
        return device;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "QueryDosDeviceW", StringMarshalling = StringMarshalling.Utf16)] private static partial uint QueryDosDevice(string name, [Out] char[] target, uint max);
}
