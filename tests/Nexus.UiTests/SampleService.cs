using Nexus.App;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.UiTests;

/// <summary>
/// Answers like the service, but everything is invented: for pictures that show nothing of a real PC. The programs do not
/// exist. Every picture made with it says that the data is a sample. It also shows the pages in the state "everything works".
/// </summary>
sealed class SampleService(string pipeName) : IDisposable
{
    readonly CancellationTokenSource _stop = new();
    readonly SemaphoreSlim _write = new(1);
    static readonly DateTimeOffset Now = DateTimeOffset.Now;
    static string Exe(string name) => $@"C:\Program Files\{name}\{name.Replace(" ", "")}.exe";

    static readonly (string Name, int Connections, long Down, long Up, double DownBps, double UpBps)[] Programs =
    [
        ("Aurora Browser", 34, 1_840_000_000, 96_000_000, 11_400_000, 620_000), ("Stream Player", 6, 3_120_000_000, 21_000_000, 6_900_000, 90_000), ("Cloud Folder", 9, 410_000_000, 780_000_000, 310_000, 2_450_000),
        ("Video Call", 4, 260_000_000, 240_000_000, 1_250_000, 1_180_000), ("Postbox Mail", 5, 48_000_000, 12_000_000, 42_000, 9_000), ("Game Launcher", 3, 2_400_000_000, 8_000_000, 0, 0), ("Music Box", 2, 190_000_000, 3_000_000, 320_000, 4_000), ("Photo Studio", 2, 35_000_000, 61_000_000, 0, 12_000),
    ];
    // Names for documentation, and addresses of large public services, so that country and owner are real ones.
    static readonly (int App, string? Domain, string Address, int Port, long Connections, long Sent, long Received, int Minutes)[] Destinations =
    [
        (0, "www.example.com", "104.18.26.120", 443, 212, 18_000_000, 640_000_000, 1), (0, "video.example.org", "142.250.74.110", 443, 41, 6_000_000, 910_000_000, 3), (0, "googleads.g.doubleclick.net", "142.250.74.98", 443, 96, 2_400_000, 11_000_000, 4), (0, "www.google-analytics.com", "142.250.74.46", 443, 74, 1_900_000, 800_000, 4),
        (1, "media.example.net", "151.101.1.140", 443, 63, 9_000_000, 2_980_000_000, 1), (2, "files.example.com", "52.95.110.1", 443, 388, 742_000_000, 391_000_000, 2), (3, "call.example.org", "20.190.160.20", 443, 18, 231_000_000, 249_000_000, 12), (4, "mail.example.com", "9.9.9.9", 993, 132, 11_000_000, 46_000_000, 5),
        (5, "download.example.net", "23.56.98.10", 443, 27, 7_000_000, 2_390_000_000, 95), (6, "radio.example.org", "185.199.108.153", 443, 14, 2_600_000, 186_000_000, 8), (7, null, "1.1.1.1", 443, 6, 60_000_000, 34_000_000, 40),
    ];

    static readonly SystemState State = new()
    {
        Firewall = Health.Good, Antivirus = Health.Good, Updates = Health.Good, Networks = [("Home network", NetworkKind.Private)], RemoteDesktop = false, Smb1 = false, NexusFirewall = true, DnsThroughNexus = true, DnsEncrypted = true, DnsProvider = "Cloudflare", ThreatList = true, SystemDns = ["127.0.0.1"],
        Listeners = [new(135, "svchost", @"C:\Windows\System32\svchost.exe", false), new(5040, "svchost", @"C:\Windows\System32\svchost.exe", false), new(49700, "StreamPlayer", Exe("Stream Player"), false)],
    };
    static readonly ConnectionQuestion Question = new() { Path = Exe("Video Call"), Name = "Video Call", Publisher = "Sample Software Ltd", Address = "20.190.160.20", Domain = "call.example.org", Port = 443, Protocol = "TCP", At = Now };
    public static ConnectionQuestion Asked => Question;

    static ThroughputSample Point(int secondsAgo)
    {
        double t = secondsAgo / 9.0;
        return new(DateTimeOffset.Now.AddSeconds(-secondsAgo), 14_000_000 + 6_000_000 * Math.Sin(t) + 4_000_000 * Math.Sin(t * 2.7 + 1) + 2_000_000 * Math.Sin(t * 7.1), 3_100_000 + 900_000 * Math.Sin(t * 1.3 + 2) + 500_000 * Math.Sin(t * 5.3));
    }

    static readonly BlocklistSettings Lists = new() { Lists = ["threats", "ads", "windows"] };
    static readonly SituationSettings Modes = new() { Automatic = true, Modes = [.. Situation.Standard.Select(m => m.Kind == SituationKind.Home ? m with { Networks = ["Home network"], Privacy = PrivacyLevel.Balanced } : m)] };
    static readonly AddressSettings Addresses = new() { Dangerous = true, Rules = [new(Guid.NewGuid(), Exe("Photo Studio"), ["BR", "IN", "SG"]), new(Guid.NewGuid(), null, ["KP"])] };
    static readonly FirewallRule[] Rules =
    [
        new() { Name = "Photo Studio offline", ApplicationPath = Exe("Photo Studio") }, new() { Name = "No game downloads at work", ApplicationPath = Exe("Game Launcher"), Schedule = new RuleSchedule(62, new(9, 0), new(17, 0)) }, new() { Name = "Tracker", Domain = "*.example.net" },
    ];
    public static readonly AdapterFacts[] Adapters = [new("Ethernet", "Sample Gigabit adapter", "192.0.2.10/24", "192.0.2.1", "127.0.0.1", Ui.Mbit(1e9), "02:00:5e:10:00:11", false), new("Wi-Fi", "Sample Wi-Fi 6 adapter", "198.51.100.14/24", "198.51.100.1", "127.0.0.1", Ui.Mbit(866e6), "02:00:5e:10:00:12", true)];
    public static void Fill(NetToolsVm t) => t.Show([.. Enumerable.Range(0, 90).Select(i => (DateTime.Now.AddSeconds(i - 90), i is 31 or 32 ? (double?)null : 18 + 5 * Math.Sin(i / 4.0) + (i % 23 == 0 ? 21 : i % 3)))], "www.example.com",
        [new(1, "192.0.2.1", 1, "router", Loc.T("Local network"), "—"), new(2, "198.51.100.1", 6, null, "—", "Sample Telecom"), new(3, null, null, null, "—", "—"), new(4, "203.0.113.9", 15, "core1.example.net", "—", "Sample Backbone"), new(5, "203.0.113.80", 18, "www.example.com", "—", "Sample Hosting")]);
    static readonly LanDevice[] Devices =
    [
        new() { IpAddress = "192.0.2.1", MacAddress = "02:00:5e:10:00:10", HostName = "router", Manufacturer = "Sample Networks", IsOnline = true, IsGateway = true, FirstSeen = Now.AddDays(-90), LastSeen = Now },
        new() { IpAddress = "192.0.2.10", MacAddress = "02:00:5e:10:00:11", HostName = "my-pc", Manufacturer = "Sample Boards", IsOnline = true, IsThisPc = true, FirstSeen = Now.AddDays(-90), LastSeen = Now },
        new() { IpAddress = "192.0.2.24", MacAddress = "02:00:5e:10:00:01", Manufacturer = "Sample Devices", IsOnline = true, FirstSeen = Now.AddHours(-5), LastSeen = Now.AddMinutes(-3), BytesSentFromThisPc = 120_000, BytesReceivedByThisPc = 480_000 },
        new() { IpAddress = "192.0.2.31", MacAddress = "02:00:5e:10:00:02", HostName = "living-room-tv", OwnName = "TV", Kind = DeviceKind.Television, Watched = true, Manufacturer = "Sample Screens", IsOnline = true, FirstSeen = Now.AddDays(-60), LastSeen = Now.AddMinutes(-3) },
        new() { IpAddress = "192.0.2.32", MacAddress = "02:00:5e:10:00:03", HostName = "phone", Kind = DeviceKind.Phone, Manufacturer = "Sample Phones", IsOnline = false, RandomizedMac = true, FirstSeen = Now.AddDays(-40), LastSeen = Now.AddHours(-9) },
    ];
    static readonly TrafficPolicy[] Policies =
    [
        new() { Name = "Cloud Folder", Path = Exe("Cloud Folder"), DownBps = 20_000_000, UpBps = 3_000_000, Priority = TrafficPriority.Low }, new() { Name = "Video Call", Path = Exe("Video Call"), Priority = TrafficPriority.High }, new() { Name = "Game Launcher", Path = Exe("Game Launcher"), DownBps = 40_000_000, Schedule = new RuleSchedule(127, new(18, 0), new(23, 0)) },
    ];

    static DashboardSnapshot Snapshot() => new()
    {
        At = DateTimeOffset.Now, InternetUp = true, Tunnel = new TunnelStatus(), Mode = PrivacyMode.PrivateDns, DownloadBps = Point(0).DownloadBps, UploadBps = Point(0).UploadBps, TotalDownloaded = Programs.Sum(p => p.Down), TotalUploaded = Programs.Sum(p => p.Up), ActiveConnections = Programs.Sum(p => p.Connections), ActiveApplications = Programs.Length,
        Dns = new DnsStatus { ProxyRunning = true, SystemUsesProxy = true, CurrentResolver = "Cloudflare", Encrypted = true, Queries = 4812, CacheHits = 2960, Blocked = 731, AverageLatencyMs = 14 }, Firewall = new FirewallStatus(true, Rules.Length, 214, 128, false, null), HealthScore = 97, Capabilities = new Capabilities(true, true, true, true, null), SitesUp = 3, SitesTotal = 3,
        Features = [new("monitor", FeatureState.Active), new("privacy", FeatureState.Active), new("apps", FeatureState.Active), new("devices", FeatureState.Ready), new("tools", FeatureState.Ready), new("history", FeatureState.Active), new("security", FeatureState.Active), new("traffic", FeatureState.Active), new("usage", FeatureState.Active), new("gaming", FeatureState.Ready), new("intelligence", FeatureState.Ready)],
        Condition = NetworkCondition.Good, Situation = new(Situation.Standard[0].Id, Situation.Standard[0].Name, SituationKind.Home, SituationReason.Network, false, null), Privacy = PrivacyLevel.Balanced, DangerousBlocked = true, Policy = FirewallPolicy.Ask,
        Adapters = [new("Ethernet", Point(0).DownloadBps, Point(0).UploadBps, true), new("Wi-Fi", 0, 0)], TodayDown = 6_420_000_000, TodayUp = 910_000_000, TopProgram = new("Stream Player", Point(0).DownloadBps * 0.7, Point(0).UploadBps * 0.1),
    };

    static UsageDaysReport Days(UsageDaysRequest r)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var days = new List<UsageDay>();
        for (var d = r.From; d <= r.To && d <= today; d = d.AddDays(1)) { double s = 2.4 + Math.Sin(d.DayNumber * 0.9) + 0.9 * Math.Sin(d.DayNumber * 2.3); if (d.DayNumber % 11 != 0 || d == today) days.Add(new(d, (long)(s * 2.6e9), (long)(s * 0.35e9), d < today.AddDays(-45))); }
        return new UsageDaysReport { Days = days, FirstDay = today.AddDays(-400), Imported = 300 };
    }

    static UsageReport Usage(UsageReportRequest r)
    {
        var (from, to) = QuotaCalendar.Window(r.Period, r.Period == QuotaPeriod.Week ? 0 : 1, Now, TimeZoneInfo.Local);
        var points = new List<UsageBucket>();
        for (var t = from; t < to && t < Now; t = r.Period == QuotaPeriod.Day ? t.AddHours(1) : t.AddDays(1)) { double s = 2.2 + Math.Sin(points.Count * 0.9) + 0.6 * Math.Sin(points.Count * 2.3); points.Add(new(t, (long)(s * 2.6e9), (long)(s * 0.35e9))); }
        var apps = Programs.Select(p => new AppUsage(Exe(p.Name), p.Down * 22, p.Up * 14)).OrderByDescending(a => a.Down + a.Up).ToList();
        return new UsageReport { From = from, To = to, Down = points.Sum(p => p.Down), Up = points.Sum(p => p.Up), Apps = apps, Points = points, DataSince = from };
    }

    static QuotaStatus Allowance(string name, TrafficTarget target, string? path, long limit, double used, QuotaAction action)
    {
        var (from, to) = QuotaCalendar.Window(QuotaPeriod.Month, 1, Now, TimeZoneInfo.Local);
        return new() { Policy = new QuotaPolicy { Name = name, Target = target, Path = path, LimitBytes = limit, Action = action }, PeriodStart = from, PeriodEnd = to, Used = (long)(limit * used) };
    }

    static SecurityStatus Security() => new()
    {
        ScannedAt = DateTimeOffset.Now.AddMinutes(-2), Checks = SecurityAssessment.Run(State), Privacy = PrivacyReport.Build(State), Listeners = State.Listeners, Blocklist = Lists, Level = PrivacyLevel.Balanced, DnsThroughNexus = true, ListBlocks = 731,
        Lists = [.. Engine.Security.Blocklist.Sources.Select(s => new BlocklistStatus(s.Id, s.Name, s.Homepage, Lists.Lists.Contains(s.Id), Lists.Lists.Contains(s.Id) ? s.Id == "ads" ? 101_108 : s.Id == "threats" ? 130_352 : 399 : 0, Lists.Lists.Contains(s.Id) ? Now.AddHours(-3) : null, null, false))],
        Alerts = [new() { Id = "1", Kind = AlertKind.NewDevice, At = Now.AddHours(-5), Subject = "02:00:5e:10:00:01", Detail = "192.0.2.24 · Sample Devices" }],
    };

    static object? Answer(string method, JsonElement? body)
    {
        T Arg<T>() => body!.Value.Deserialize<T>(IpcProtocol.Json)!;
        return method switch
        {
            "subscribe" => null, "snapshot" => Snapshot(), "samples" => Enumerable.Range(0, 180).Reverse().Select(Point).ToList(),
            "apps" => Programs.Select(p => new AppTraffic { Key = Exe(p.Name), Name = p.Name, ExecutablePath = Exe(p.Name), ActiveConnections = p.Connections, BytesReceived = p.Down, BytesSent = p.Up, DownloadBps = p.DownBps, UploadBps = p.UpBps, FirstSeen = Now.AddDays(-20), LastSeen = Now }).ToList(),
            "gaming" => new GamingStatus { Settings = new(), Games = [] }, "gaming.history" => new List<GameSession>(),
            "intelligence" => new IntelligenceStatus { Settings = new(), Condition = NetworkCondition.Good, Explanation = "The line has room, and nothing waits.", Now = new(Now, 4, 21, 1, 14, 17e6, 3.9e6), LineKnown = true, LineDownBps = 100e6, LineUpBps = 20e6 },
            "intelligence.history" => Enumerable.Range(0, 96).Select(i => new NetworkPeriod(Now.AddMinutes(15 * (i - 96)), 6 + 4 * Math.Sin(i / 7.0), 22 + 3 * Math.Sin(i / 5.0), 1, 14, 2e7 * (1 + Math.Sin(i / 9.0)), 4e6, NetworkCondition.Good)).ToList(),
            "connections" or "history.connections" => Destinations.Select((d, i) => new ConnectionInfo { Protocol = TransportProtocol.Tcp, LocalAddress = "192.0.2.10", LocalPort = 50100 + i, RemoteAddress = d.Address, RemotePort = d.Port, State = "Established", ProcessId = 4000 + d.App * 4, ProcessName = Programs[d.App].Name, ExecutablePath = Exe(Programs[d.App].Name), Domain = d.Domain, FirstSeen = Now.AddMinutes(-9), LastSeen = Now, BytesSent = d.Sent / 40, BytesReceived = d.Received / 40, DownloadBps = Programs[d.App].DownBps * d.Received / Destinations.Where(x => x.App == d.App).Sum(x => x.Received), UploadBps = Programs[d.App].UpBps * d.Sent / Destinations.Where(x => x.App == d.App).Sum(x => x.Sent) }).ToList(),
            "talks" => Destinations.Select(d => new Talk(Programs[d.App].Name, Exe(Programs[d.App].Name), d.Address, d.Domain, d.Port, d.Connections, d.Sent, d.Received, Now.AddMinutes(-d.Minutes))).Where(t => Arg<TalkRequest>().Path is not { } p || p == t.Path).ToList(),
            "history.notifications" => new List<Notification> { new(Now.AddMinutes(-18), NotificationKind.SecurityAlert, "A dangerous site was blocked", "phishing.example"), new(Now.AddHours(-2), NotificationKind.NewApplication, "New application", "Photo Studio"), new(Now.AddHours(-5), NotificationKind.SecurityAlert, "A new device is in your network", "192.0.2.24 · Sample Devices") },
            "history.blocked" => new List<BlockedConnection> { new(Now.AddMinutes(-3), Exe("Photo Studio"), "1.1.1.1", 443, "TCP", "Blocked: Photo Studio offline"), new(Now.AddMinutes(-18), Exe("Aurora Browser"), "203.0.113.9", 443, "TCP", "Dangerous address"), new(Now.AddMinutes(-44), Exe("Music Box"), "198.51.100.7", 80, "TCP", "Blocked country") },
            "security" or "security.scan" => Security(), "addresses" => new AddressStatus { Settings = Addresses, Ranges = 41_208, ListEntries = 1768, ListUpdated = Now.AddHours(-4), Blocked = 3 },
            "situations" => new SituationStatus { Settings = Modes, Now = Snapshot().Situation, Networks = [new("Home network", NetworkKind.Private)] },
            "settings" => new NexusSettings { Mode = PrivacyMode.PrivateDns, FirewallPolicy = FirewallPolicy.Ask, AllowedApps = [.. Programs.Select(p => Exe(p.Name))], TrafficControl = true, LinkDownBps = 100_000_000, LinkUpBps = 20_000_000 },
            "rules" => Rules, "quotas" => new List<QuotaStatus> { Allowance("This PC", TrafficTarget.Device, null, 250L << 30, 0.62, QuotaAction.Notify), Allowance("Stream Player", TrafficTarget.Application, Exe("Stream Player"), 80L << 30, 0.84, QuotaAction.Slow) }, "usage.report" => Usage(Arg<UsageReportRequest>()), "usage.days" => Days(Arg<UsageDaysRequest>()),
            "traffic" => new TrafficStatus { Enabled = true, EngineRunning = true, LinkDownBps = 100_000_000, LinkUpBps = 20_000_000, VpnOnlyApps = [], Policies = [.. Policies.Select(p => new TrafficPolicyStatus(p, true, p.Name == "Cloud Folder" ? 310_000 : p.Name == "Video Call" ? 1_250_000 : 0, p.Name == "Cloud Folder" ? 2_450_000 : p.Name == "Video Call" ? 1_180_000 : 0, p.Name == "Cloud Folder", false))] },
            "lan.devices" => Devices, "lan.subnets" => new List<SubnetInfo> { new("192.0.2.0/24", "Wi-Fi", "192.0.2.10", "192.0.2.1") }, "lan.events" => new List<DeviceEvent> { new(Now.AddMinutes(-50), "02:00:5e:10:00:01", true), new(Now.AddHours(-4), "02:00:5e:10:00:01", false), new(Now.AddMinutes(-30), "02:00:5e:10:00:02", true) }, "overrides" or "sites" or "profiles" or "routing" => Array.Empty<string>(),
            _ => throw new NexusException($"Not in the sample: {method}"),
        };
    }

    public void Start() => _ = Task.Run(async () =>
    {
        using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        await pipe.WaitForConnectionAsync(_stop.Token);
        async Task Send(IpcMessage m) { await _write.WaitAsync(); try { await IpcProtocol.WriteAsync(pipe, m, _stop.Token); } finally { _write.Release(); } }
        static JsonElement? Json(object? o) => o is null ? null : JsonSerializer.SerializeToElement(o, o.GetType(), IpcProtocol.Json);
        _ = Task.Run(async () => { try { while (true) { await Task.Delay(1000, _stop.Token); await Send(new IpcMessage { Method = "snapshot", Body = Json(Snapshot()) }); } } catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { } });
        try
        {
            while (await IpcProtocol.ReadAsync(pipe, IpcProtocol.MaxFrame, _stop.Token) is { } m)
            {
                IpcMessage answer;
                try { answer = new IpcMessage { Id = m.Id, Body = Json(Answer(m.Method!, m.Body)) }; }
                catch (NexusException e) { Console.WriteLine(e.Message); answer = new IpcMessage { Id = m.Id, Error = e.Message }; }
                await Send(answer);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException) { }
    });
    public void Dispose() => _stop.Cancel();
}
