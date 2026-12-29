using System.ComponentModel;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;
using Nexus.Domain;

namespace Nexus.Engine.Security;

/// <summary>Reads settings of Windows. Nothing here changes anything.</summary>
public static unsafe partial class WindowsReader
{
    [LibraryImport("wscapi.dll")] private static partial int WscGetSecurityProviderHealth(uint provider, out int health);

    static Health Provider(uint id)
    {
        try { return WscGetSecurityProviderHealth(id, out int h) == 0 ? h switch { 0 => Health.Good, 1 => Health.NotMonitored, 2 => Health.Poor, 3 => Health.Snoozed, _ => Health.Unknown } : Health.Unknown; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return Health.Unknown; }
    }

    static object? Value(RegistryKey root, string key, string name) { try { using var k = root.OpenSubKey(key); return k?.GetValue(name); } catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { return null; } }

    /// <summary>Everything except the parts that belong to NEXUS itself. Takes a moment, so it runs in the background.</summary>
    public static SystemState Read()
    {
        var addresses = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback).SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetworkV6 && !a.IsIPv6LinkLocal && !a.IsIPv6UniqueLocal && !a.IsIPv6Teredo && (a.GetAddressBytes()[0] & 0xE0) == 0x20).ToList();
        return new SystemState
        {
            Firewall = Provider(1), Updates = Provider(2), Antivirus = Provider(4), Networks = Networks(), HostName = Environment.MachineName,
            RemoteDesktop = Value(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Terminal Server", "fDenyTSConnections") is int deny ? deny == 0 : null,
            Smb1 = Value(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\mrxsmb10", "Start") is int start && start != 4,
            Ipv6Internet = addresses.Count > 0, Ipv6ShowsHardware = addresses.Any(a => ShowsHardware(a.GetAddressBytes())),
            HostsNames = HostsNames(), Proxy = Proxy(), TlsReaders = TlsReaders(),
        };
    }

    /// <summary>DNS servers that somebody entered for this adapter. Servers that the router handed out are not in it.</summary>
    public static IReadOnlyList<string> FixedDns(string adapterId) => (Value(Registry.LocalMachine, $@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{adapterId}", "NameServer") as string ?? "").Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>EUI-64 puts ff:fe into the middle of the hardware address and flips one bit.</summary>
    internal static bool ShowsHardware(ReadOnlySpan<byte> ip) => ip[11] == 0xFF && ip[12] == 0xFE && (ip[8] & 2) != 0;

    public static List<(string Name, NetworkKind Kind)> Networks()
    {
        var list = new List<(string, NetworkKind)>();
        try
        {
            dynamic nlm = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"))!)!;
            foreach (dynamic n in nlm.GetNetworks(1)) list.Add(((string)n.GetName(), (int)n.GetCategory() switch { 0 => NetworkKind.Public, 2 => NetworkKind.Domain, _ => NetworkKind.Private }));
        }
        catch (Exception e) when (e is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException) { }
        return list;
    }

    internal static List<string> ParseHosts(string text) => [.. text.Split('\n').Select(l => l.Split('#')[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length >= 2)
        .Where(p => System.Net.IPAddress.TryParse(p[0], out var ip) && !System.Net.IPAddress.IsLoopback(ip) && !ip.Equals(System.Net.IPAddress.Any)).SelectMany(p => p.Skip(1)).Distinct(StringComparer.OrdinalIgnoreCase)];

    static List<string> HostsNames()
    {
        try { var f = new FileInfo(Path.Combine(Environment.SystemDirectory, @"drivers\etc\hosts")); return f.Exists && f.Length < 5_000_000 ? ParseHosts(File.ReadAllText(f.FullName)) : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    static string? Proxy()
    {
        foreach (var sid in Registry.Users.GetSubKeyNames().Where(s => s.StartsWith("S-1-5-21-", StringComparison.Ordinal) && !s.EndsWith("_Classes", StringComparison.Ordinal)))
        {
            string key = sid + @"\Software\Microsoft\Windows\CurrentVersion\Internet Settings";
            if (Value(Registry.Users, key, "ProxyEnable") is 1 && Value(Registry.Users, key, "ProxyServer") is string { Length: > 0 } server) return Host(server);
            if (Value(Registry.Users, key, "AutoConfigURL") is string { Length: > 0 } pac) return Host(pac);
        }
        return null;
        // A proxy address can contain a password.
        static string Host(string s) { s = s.Contains('@') ? s[(s.LastIndexOf('@') + 1)..] : s; return s.Length > 100 ? s[..100] : s; }
    }

    static readonly string[] Readers = ["avast", "avg ", "kaspersky", "eset ssl", "bitdefender", "fiddler", "charles proxy", "mitmproxy", "adguard", "burp", "portswigger", "netfilter", "sophos ssl", "zscaler", "fortinet", "dr.web", "superfish"];
    static List<string> TlsReaders()
    {
        try
        {
            using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            return [.. store.Certificates.Select(c => c.GetNameInfo(X509NameType.SimpleName, false)).Where(n => Readers.Any(r => n.Contains(r, StringComparison.OrdinalIgnoreCase))).Distinct().Order(StringComparer.Ordinal)];
        }
        catch (CryptographicException) { return []; }
    }
}

/// <summary>Asks Windows about the signature inside a program file. Nothing is sent: revocation lists are not fetched.</summary>
public static unsafe partial class SignatureCheck
{
    [LibraryImport("wintrust.dll")] private static partial int WinVerifyTrust(nint hwnd, Guid* action, byte* data);

    /// <summary>The whole file is read for the check, so very large ones are left out.</summary>
    const long MaxBytes = 300_000_000;

    /// <summary>Name in the signature when Windows accepts it, otherwise null.</summary>
    public static string? Publisher(string path)
    {
        if (Read(path) != Signature.Valid) return null;
        try
        {
#pragma warning disable SYSLIB0057 // There is no newer way to read the certificate of a signed program.
            using var c = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            return c.GetNameInfo(X509NameType.SimpleName, false) is { Length: > 0 } n ? n : null;
        }
        catch (CryptographicException) { return null; }
    }

    static readonly SecurityIdentifier Installer = new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
    /// <summary>Part of Windows: in its folder, and only the Windows installer may change it. Programs that run scripts of others are not covered, because anybody can use them.</summary>
    public static bool IsWindows(string path)
    {
        if (!AppPath.InFolder(Environment.GetFolderPath(Environment.SpecialFolder.Windows), path) || ProgramRules.RunsScripts(path)) return false;
        try { return new FileInfo(path).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier o && o == Installer; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return false; }
    }

    public static Signature Read(string path)
    {
        if (!AppPath.IsLocal(path)) return Signature.Unknown; // The service would sign in to that server.
        try { var f = new FileInfo(path); if (!f.Exists || f.Length > MaxBytes) return Signature.Unknown; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Signature.Unknown; }
        var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
        fixed (char* p = path)
        {
            byte* file = stackalloc byte[32], data = stackalloc byte[88];
            new Span<byte>(file, 32).Clear(); new Span<byte>(data, 88).Clear();
            *(uint*)file = 32; *(char**)(file + 8) = p;
            *(uint*)data = 88;
            *(uint*)(data + 24) = 2;        // No user interface.
            *(uint*)(data + 28) = 0;        // No revocation check.
            *(uint*)(data + 32) = 1;        // A file.
            *(byte**)(data + 40) = file;
            *(uint*)(data + 48) = 1;        // Verify, and close below.
            *(uint*)(data + 72) = 0x1010;   // Revocation: none. Only certificates that are already on this PC.
            int rc = WinVerifyTrust(-1, &action, data);
            *(uint*)(data + 48) = 2;
            _ = WinVerifyTrust(-1, &action, data);
            return unchecked((uint)rc) switch
            {
                0 => Signature.Valid,
                0x800B0100 => Signature.None,                                      // TRUST_E_NOSIGNATURE
                0x80096010 => Signature.Broken,                                    // TRUST_E_BAD_DIGEST: the file was changed after signing.
                0x800B0109 or 0x800B010A or 0x800B0101 or 0x800B010C or 0x800B0004 or 0x800B0111 => Signature.Untrusted,
                _ => Signature.Unknown,
            };
        }
    }
}
