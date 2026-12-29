namespace Nexus.Domain;

/// <summary>Unknown means that Windows did not tell. It is never shown as good.</summary>
public enum CheckLevel { Good, Info, Advice, Warning, Unknown }
public enum CheckArea { Protection, Network, Dns, Vpn, Privacy }

/// <summary>One finding about this PC. Page is the page that can change it.</summary>
public sealed record SecurityCheck(string Id, CheckArea Area, CheckLevel Level, string Title, string Detail, PageId? Page = null);

public enum NetworkKind { Public, Private, Domain }
public enum Health { Good, NotMonitored, Poor, Snoozed, Unknown }

/// <summary>A program that accepts connections from other devices, as far as the firewall lets them through.</summary>
public sealed record Listener(int Port, string Program, string? Path, bool Ipv6)
{
    /// <summary>What the port is usually used for. Null when it has no common meaning.</summary>
    public string? Service => ServicePorts.Name(Port);
    public bool Sensitive => ServicePorts.Sensitive(Port);
}

public static class ServicePorts
{
    // The second value marks services that often run without a password or are popular targets.
    static readonly Dictionary<int, (string Name, bool Sensitive)> Known = new()
    {
        [21] = ("FTP", true), [22] = ("SSH", false), [23] = ("Telnet", true), [80] = ("Web server", false), [135] = ("Windows RPC", false), [139] = ("Windows file sharing", false), [443] = ("Web server", false), [445] = ("Windows file sharing", false),
        [1433] = ("SQL Server", true), [2375] = ("Docker without password", true), [3000] = ("Development server", false), [3306] = ("MySQL", true), [3389] = ("Remote Desktop", true), [5040] = ("Windows devices", false), [5173] = ("Development server", false), [5357] = ("Windows devices", false),
        [5432] = ("PostgreSQL", true), [5900] = ("VNC", true), [5985] = ("Windows remote management", true), [6379] = ("Redis", true), [7680] = ("Windows Update sharing", false), [8000] = ("Development server", false), [8080] = ("Web server", false), [9200] = ("Elasticsearch", true),
        [11211] = ("Memcached", true), [11434] = ("Ollama", true), [27017] = ("MongoDB", true),
    };
    public static string? Name(int port) => Known.TryGetValue(port, out var k) ? k.Name : null;
    public static bool Sensitive(int port) => Known.TryGetValue(port, out var k) && k.Sensitive;
}

/// <summary>What was read from Windows and NEXUS. Null fields could not be read.</summary>
public sealed record SystemState
{
    public Health Firewall { get; init; } = Health.Unknown;
    public Health Antivirus { get; init; } = Health.Unknown;
    public Health Updates { get; init; } = Health.Unknown;
    public IReadOnlyList<(string Name, NetworkKind Kind)> Networks { get; init; } = [];
    public string HostName { get; init; } = "";
    public bool? RemoteDesktop { get; init; }
    public bool? Smb1 { get; init; }
    public bool Ipv6Internet { get; init; }
    /// <summary>An IPv6 address contains the hardware address of the network card, so it stays recognisable everywhere.</summary>
    public bool Ipv6ShowsHardware { get; init; }
    /// <summary>Names in the hosts file that point somewhere else than to this PC.</summary>
    public IReadOnlyList<string> HostsNames { get; init; } = [];
    public string? Proxy { get; init; }
    /// <summary>Installed products whose certificate lets them read HTTPS on this PC.</summary>
    public IReadOnlyList<string> TlsReaders { get; init; } = [];
    public IReadOnlyList<Listener> Listeners { get; init; } = [];

    public bool NexusFirewall { get; init; }
    public bool DnsThroughNexus { get; init; }
    public bool? DnsEncrypted { get; init; }
    public string? DnsProvider { get; init; }
    public IReadOnlyList<string> SystemDns { get; init; } = [];
    public bool? DnsLeak { get; init; }
    public bool VpnWanted { get; init; }
    public bool VpnUp { get; init; }
    public string? VpnName { get; init; }
    public bool KillSwitch { get; init; }
    /// <summary>Programs or sites that a rule sends beside the tunnel.</summary>
    public int DirectRules { get; init; }
    public bool ThreatList { get; init; }
}

/// <summary>Turns the state into findings. Reads only; every change stays with the user.</summary>
public static class SecurityAssessment
{
    public static IReadOnlyList<SecurityCheck> Run(SystemState s)
    {
        var list = new List<SecurityCheck>();
        void Add(string id, CheckArea area, CheckLevel level, string title, string detail = "", PageId? page = null) => list.Add(new(id, area, level, title, detail, page));
        bool open = s.Networks.Any(n => n.Kind == NetworkKind.Public);

        Provider("firewall", s.Firewall, "Windows reports an active firewall", "No firewall is active", "Turn on Windows Firewall, or the firewall of your security program.");
        Provider("antivirus", s.Antivirus, "Windows reports active virus protection", "Virus protection is off or out of date", "Open Windows Security and turn it on or update it.");
        Provider("updates", s.Updates, "Automatic Windows updates are on", "Automatic Windows updates are off", "Security fixes arrive through Windows Update.");
        void Provider(string id, Health h, string good, string bad, string advice)
        {
            if (h == Health.Good) Add(id, CheckArea.Protection, CheckLevel.Good, good);
            else if (h == Health.Unknown) Add(id, CheckArea.Protection, CheckLevel.Unknown, "Windows did not report this", id switch { "firewall" => "Firewall", "antivirus" => "Virus protection", _ => "Windows updates" });
            else Add(id, CheckArea.Protection, CheckLevel.Warning, bad, advice);
        }
        Add("nexus-firewall", CheckArea.Protection, s.NexusFirewall ? CheckLevel.Good : CheckLevel.Warning, s.NexusFirewall ? "The NEXUS firewall works" : "The NEXUS firewall does not work", s.NexusFirewall ? "" : "Blocked programs are not blocked now.", PageId.Firewall);
        Add("threat-list", CheckArea.Protection, s.ThreatList && s.DnsThroughNexus ? CheckLevel.Good : CheckLevel.Advice,
            !s.ThreatList ? "Known dangerous sites are not blocked" : s.DnsThroughNexus ? "Known dangerous sites are blocked" : "The list of dangerous sites has no effect",
            !s.ThreatList ? "You can turn on a list of phishing and malware sites." : s.DnsThroughNexus ? "" : "It works through Private DNS. Turn Private DNS on.", !s.ThreatList ? PageId.Blocklists : s.DnsThroughNexus ? null : PageId.Vpn);

        if (s.RemoteDesktop is { } rdp) Add("rdp", CheckArea.Network, rdp ? open ? CheckLevel.Warning : CheckLevel.Advice : CheckLevel.Good, rdp ? "Remote Desktop is on" : "Remote Desktop is off", rdp ? "Others can try passwords from the network. Turn it off if you do not use it." : "");
        if (s.Smb1 == true) Add("smb1", CheckArea.Network, CheckLevel.Warning, "The old file sharing protocol SMB 1 is installed", "It is unsafe. Remove it under Windows features unless an old device needs it.");
        var risky = s.Listeners.Where(l => l.Sensitive && l.Port != 3389).DistinctBy(l => l.Port).OrderBy(l => l.Port).ToList();
        if (risky.Count > 0) Add("services", CheckArea.Network, open ? CheckLevel.Warning : CheckLevel.Advice, "Services wait for connections from the network", string.Join(", ", risky.Select(l => $"{l.Service} ({l.Port})")), PageId.Exposure);
        else Add("services", CheckArea.Network, CheckLevel.Good, "No sensitive service waits for connections from the network", "", PageId.Exposure);
        foreach (var (name, kind) in s.Networks) if (kind == NetworkKind.Public) Add("network:" + name, CheckArea.Network, CheckLevel.Good, "Windows treats this network as public", name);
            else Add("network:" + name, CheckArea.Network, CheckLevel.Info, "Windows trusts this network", name);

        if (s.DnsLeak == true) Add("dns", CheckArea.Dns, CheckLevel.Warning, "Some programs ask another DNS server", "Run the leak test under DNS Protection for details.", PageId.Dns);
        else if (s is { DnsThroughNexus: true, DnsEncrypted: true }) Add("dns", CheckArea.Dns, CheckLevel.Good, "DNS queries are encrypted", s.DnsProvider ?? "", PageId.Dns);
        else if (s.DnsThroughNexus) Add("dns", CheckArea.Dns, CheckLevel.Warning, "DNS queries are not encrypted at the moment", "No encrypted provider answers.", PageId.Dns);
        else Add("dns", CheckArea.Dns, CheckLevel.Advice, "Windows sends DNS queries without NEXUS", string.Join(", ", s.SystemDns), PageId.Vpn);
        if (s.HostsNames.Count > 0) Add("hosts", CheckArea.Dns, CheckLevel.Info, "The hosts file sends names to other addresses", string.Join(", ", s.HostsNames.Take(8)));

        if (s is { VpnWanted: true, VpnUp: false }) Add("vpn", CheckArea.Vpn, CheckLevel.Warning, "The tunnel is not connected", s.KillSwitch ? "The kill switch blocks the internet until it is back." : "Traffic leaves without the tunnel.", PageId.Vpn);
        else if (s.VpnUp) Add("vpn", CheckArea.Vpn, CheckLevel.Good, "The tunnel is connected", s.VpnName ?? "", PageId.Vpn);
        else Add("vpn", CheckArea.Vpn, CheckLevel.Info, "No tunnel is active", "Websites see your normal address.", PageId.Vpn);
        if (s.VpnUp && !s.KillSwitch) Add("kill-switch", CheckArea.Vpn, CheckLevel.Advice, "The kill switch is off", "Without it, traffic leaves directly when the tunnel fails.", PageId.Vpn);
        if (s.VpnUp && s.DirectRules > 0) Add("split", CheckArea.Vpn, CheckLevel.Info, "Some traffic goes beside the tunnel because of your rules", s.DirectRules.ToString(System.Globalization.CultureInfo.InvariantCulture), PageId.Vpn);

        if (s.Ipv6ShowsHardware) Add("ipv6-id", CheckArea.Privacy, CheckLevel.Advice, "Your IPv6 address contains the number of your network card", "Websites can recognise this PC by it in every network. Windows normally uses temporary addresses instead.");
        else if (s.Ipv6Internet) Add("ipv6-id", CheckArea.Privacy, CheckLevel.Good, "Your IPv6 address does not contain the number of your network card");
        if (s.TlsReaders.Count > 0) Add("tls", CheckArea.Privacy, CheckLevel.Info, "A program on this PC can read HTTPS", string.Join(", ", s.TlsReaders));
        if (s.Proxy is { } proxy) Add("proxy", CheckArea.Privacy, CheckLevel.Advice, "Windows sends web traffic through a proxy", proxy);
        Add("host-name", CheckArea.Privacy, CheckLevel.Info, "Other devices on your network see the name of this PC", s.HostName);
        return list;
    }
}

public enum AlertKind { Impostor, BrokenSignature, HiddenExtension, RunsFromTemp, UnsignedDownload, ManyTargets, DangerousSite, ChangedProgram, NewDevice, RouterChanged, DnsChanged, NewPort, DangerousAddress }

/// <summary>Something unusual with its reason. It is a hint and no proof that a program is harmful.</summary>
public sealed record SecurityAlert
{
    public required string Id { get; init; }
    public required AlertKind Kind { get; init; }
    public required DateTimeOffset At { get; init; }
    /// <summary>Program file, or the site for <see cref="AlertKind.DangerousSite"/>.</summary>
    public required string Subject { get; init; }
    public string Detail { get; init; } = "";
    /// <summary>The user knows it. The same alert does not come again.</summary>
    public bool Known { get; init; }
    /// <summary>The subject is a program file. Otherwise it is a site, an address or a device.</summary>
    public static bool HasFile(AlertKind k) => k is not (AlertKind.DangerousSite or AlertKind.DangerousAddress or AlertKind.NewDevice or AlertKind.RouterChanged or AlertKind.DnsChanged);
    public CheckLevel Level => Kind is AlertKind.UnsignedDownload or AlertKind.DangerousSite or AlertKind.DangerousAddress or AlertKind.NewDevice ? CheckLevel.Info : CheckLevel.Warning;
}

public enum Signature { Valid, None, Broken, Untrusted, Unknown }

/// <summary>Rules about a program that uses the network. Each one has a reason that can be shown.</summary>
public static class ProgramRules
{
    static readonly HashSet<string> System = new(["svchost.exe", "lsass.exe", "csrss.exe", "services.exe", "winlogon.exe", "smss.exe", "wininit.exe", "spoolsv.exe", "explorer.exe", "taskhostw.exe", "dwm.exe", "conhost.exe", "dllhost.exe", "rundll32.exe", "runtimebroker.exe", "searchindexer.exe"], StringComparer.OrdinalIgnoreCase);
    static readonly string[] Documents = [".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".jpg", ".jpeg", ".png", ".gif", ".txt", ".mp4", ".mp3", ".zip", ".rar", ".htm", ".html"];

    static readonly HashSet<string> ScriptHosts = new(["powershell.exe", "powershell_ise.exe", "cmd.exe", "wscript.exe", "cscript.exe", "mshta.exe", "rundll32.exe", "regsvr32.exe", "certutil.exe", "bitsadmin.exe", "curl.exe", "ftp.exe", "ssh.exe", "scp.exe", "sftp.exe", "msbuild.exe", "installutil.exe", "wmic.exe", "msiexec.exe", "tar.exe", "finger.exe", "tftp.exe"], StringComparer.OrdinalIgnoreCase);
    /// <summary>Tools of Windows that do what others tell them. Harmful programs like to use them, so they are asked about like any other program.</summary>
    public static bool RunsScripts(string path) => ScriptHosts.Contains(global::System.IO.Path.GetFileName(path));

    public static bool InTemp(string path) => Has(path, @"\AppData\Local\Temp\") || Has(path, @"\Windows\Temp\") || Has(path, @"\$Recycle.Bin\");
    static bool InDownloads(string path) => Has(path, @"\Downloads\");
    static bool Has(string path, string part) => path.Contains(part, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the signature matters for the decision. Checking it reads the whole file.</summary>
    public static bool NeedsSignature(string path, string windows) => !AppPath.InFolder(windows, path) || InTemp(path);

    public static AlertKind? Check(string path, Signature signature, string windows)
    {
        var name = global::System.IO.Path.GetFileName(path);
        if (System.Contains(name) && !AppPath.InFolder(windows, path)) return AlertKind.Impostor;
        if (signature == Signature.Broken) return AlertKind.BrokenSignature;
        var inner = global::System.IO.Path.GetExtension(global::System.IO.Path.GetFileNameWithoutExtension(name));
        if (Documents.Contains(inner, StringComparer.OrdinalIgnoreCase)) return AlertKind.HiddenExtension;
        if (signature != Signature.None) return null;
        return InTemp(path) ? AlertKind.RunsFromTemp : InDownloads(path) ? AlertKind.UnsignedDownload : null;
    }

    /// <summary>One program that contacts many machines on the same administration port looks like a worm or a scanner.</summary>
    public const int ManyTargets = 30;
    public static bool IsScanPort(int port) => port is 22 or 23 or 135 or 139 or 445 or 1433 or 3389 or 5900 or 5985;
}

// ---- Privacy report --------------------------------------------------------------------------------------------------

public enum Party { InternetProvider, VpnOperator, DnsProvider, Website, LocalNetwork }
public enum Seen { Yes, Partly, No }
public sealed record SeenItem(string What, Seen Seen, string Why);
public sealed record PartyReport(Party Party, bool Involved, IReadOnlyList<SeenItem> Items);

/// <summary>Who can see what right now, from the real state and not from the chosen mode.</summary>
public static class PrivacyReport
{
    public static IReadOnlyList<PartyReport> Build(SystemState s)
    {
        bool vpn = s.VpnUp, dns = s is { DnsThroughNexus: true, DnsEncrypted: true }, split = s.DirectRules > 0;
        // Everybody on the way to the internet sees the same, whether that is the provider or the operator of the Wi-Fi.
        SeenItem[] onTheWay =
        [
            vpn ? split ? new("The sites you visit", Seen.Partly, "Only those that your rules send beside the tunnel.") : new("The sites you visit", Seen.No, "They see only the tunnel server.")
                : dns ? new("The sites you visit", Seen.Partly, "DNS is encrypted, but addresses and most site names in TLS stay visible.") : new("The sites you visit", Seen.Yes, "DNS queries, addresses and site names are readable, unless your browser encrypts its DNS itself."),
            new("What you do on HTTPS sites", Seen.No, "HTTPS encrypts pages, passwords and messages."),
            new("How much data you use, and when", Seen.Yes, vpn ? "A tunnel does not hide the amount." : "This is always visible on the line."),
            vpn ? new("That you use a tunnel", Seen.Yes, "The tunnel can be recognised as such.") : new("Your address", Seen.Yes, "Your connection belongs to them."),
        ];
        return
        [
            new(Party.InternetProvider, true, onTheWay),
            new(Party.VpnOperator, vpn, vpn ?
            [
                new("Your real address", Seen.Yes, "The server needs it to answer you."),
                new("The sites you visit", dns ? Seen.Partly : Seen.Yes, dns ? "Not your DNS queries, but addresses and most site names in TLS." : "The operator sees what your provider saw before."),
                new("What you do on HTTPS sites", Seen.No, "HTTPS encrypts pages, passwords and messages."),
            ] : []),
            new(Party.DnsProvider, true,
            [
                new("Every site name you look up", Seen.Yes, dns ? "The provider that you chose has to know the name to answer." : "Your DNS server is usually run by your provider."),
                new("Your real address", vpn && s.DnsThroughNexus ? Seen.No : Seen.Yes, vpn && s.DnsThroughNexus ? "It sees the address of the tunnel server." : "Queries come from your address."),
                new("The pages you open", Seen.No, "Only names are asked, never full addresses of pages."),
            ]),
            new(Party.Website, true,
            [
                new("Your real address", vpn ? split ? Seen.Partly : Seen.No : Seen.Yes, vpn ? split ? "Sites that your rules send beside the tunnel see it." : "Sites see the address of the tunnel server." : "Every site sees the address of your connection."),
                new("Your account and cookies", Seen.Yes, "No tunnel changes this. A site that knows you still knows you."),
                new("Your browser and its properties", Seen.Yes, "They can be enough to recognise the browser. The button above shows yours."),
                new("The number of your network card (MAC)", Seen.No, s.Ipv6ShowsHardware && !vpn ? "Not directly. But your IPv6 address contains it, see Protection." : "It does not leave your own network."),
            ]),
            new(Party.LocalNetwork, true,
            [
                .. onTheWay.Take(3),
                new("The name of this PC and its network card (MAC)", Seen.Yes, "Every device tells the network both when it connects."),
                s.Listeners.Count > 0 ? new("Open services of this PC", Seen.Partly, "As far as the firewall lets others through. See Protection.") : new("Open services of this PC", Seen.No, "No program waits for connections."),
            ]),
        ];
    }
}
