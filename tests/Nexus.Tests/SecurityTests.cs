using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Service;
using Nexus.Engine.Security;

namespace Nexus.Tests;

public class SecurityTests
{
    [Fact]
    public void The_address_list_leaves_out_mistakes_and_private_networks()
    {
        var all = Nexus.Engine.Security.AddressList.Parse("""
            {"cidr":"1.10.16.0/20","sblid":"SBL1","rir":"apnic"}
            {"cidr":"192.168.0.0/16"}
            {"cidr":"1.1.1.0/24"}
            {"cidr":"0.0.0.0/0"}
            {"cidr":"64.0.0.0/2"}
            {"cidr":"2001:678:254::/48","sblid":"SBL2","rir":"ripencc"}
            {"cidr":17}
            [1,2]
            not json
            {"type":"metadata","timestamp":1,"copyright":"(c) 2026 The Spamhaus Project SLU"}
            """);
        Assert.Equal(["1.10.16.0/20", "2001:678:254::/48"], all.Select(c => c.ToString()));
    }

    [Fact]
    public void Only_the_same_publisher_or_the_same_content_is_the_same_program()
    {
        ProgramTrust P(string? publisher, string? hash) => new(@"C:\a.exe", publisher, DateTime.UtcNow, 1, hash);
        Assert.True(AskModule.Same(P("Maker", null), P("Maker", null)));
        Assert.False(AskModule.Same(P("Maker", null), P("Other", null)));
        Assert.False(AskModule.Same(P("Maker", null), P(null, "AA")));
        Assert.True(AskModule.Same(P(null, "AA"), P(null, "AA")));
        Assert.False(AskModule.Same(P(null, "AA"), P(null, "BB")));
        Assert.False(AskModule.Same(P(null, "AA"), P("Maker", null))); // A signature that appears is no proof that the maker is the same.
        Assert.False(AskModule.Same(P(null, null), P(null, null)));
    }

    [Fact]
    public void Tools_that_run_scripts_do_not_count_as_windows()
    {
        Assert.True(Nexus.Engine.Security.SignatureCheck.IsWindows(Path.Combine(Environment.SystemDirectory, "svchost.exe")));
        Assert.False(Nexus.Engine.Security.SignatureCheck.IsWindows(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe")));
        Assert.False(Nexus.Engine.Security.SignatureCheck.IsWindows(Environment.ProcessPath!));
    }

    static readonly SystemState Healthy = new()
    {
        Firewall = Health.Good, Antivirus = Health.Good, Updates = Health.Good, NexusFirewall = true, RemoteDesktop = false, Smb1 = false, HostName = "PC",
        DnsThroughNexus = true, DnsEncrypted = true, DnsLeak = false, ThreatList = true,
    };
    static CheckLevel Level(SystemState s, string id) => SecurityAssessment.Run(s).Single(c => c.Id == id).Level;
    static Seen Sees(SystemState s, Party p, string what) => PrivacyReport.Build(s).Single(x => x.Party == p).Items.Single(i => i.What == what).Seen;

    [Fact]
    public void Healthy_pc_has_no_warning_and_unknown_is_not_good()
    {
        Assert.DoesNotContain(SecurityAssessment.Run(Healthy), c => c.Level is CheckLevel.Warning or CheckLevel.Advice or CheckLevel.Unknown);
        // Nothing could be read: that must never look like a good result.
        var blind = SecurityAssessment.Run(new SystemState());
        Assert.All(blind.Where(c => c.Id is "firewall" or "antivirus" or "updates"), c => Assert.Equal(CheckLevel.Unknown, c.Level));
        Assert.DoesNotContain(blind, c => c.Id is "rdp" or "smb1");
    }

    [Fact]
    public void Open_services_weigh_more_in_a_public_network()
    {
        var s = Healthy with { Listeners = [new(5432, "postgres", null, false), new(443, "web", null, false)], RemoteDesktop = true, Networks = [("Home", NetworkKind.Private)] };
        Assert.Equal(CheckLevel.Advice, Level(s, "services")); Assert.Equal(CheckLevel.Advice, Level(s, "rdp"));
        s = s with { Networks = [("Cafe", NetworkKind.Public)] };
        Assert.Equal(CheckLevel.Warning, Level(s, "services")); Assert.Equal(CheckLevel.Warning, Level(s, "rdp"));
        Assert.Equal("PostgreSQL (5432)", SecurityAssessment.Run(s).Single(c => c.Id == "services").Detail);
        Assert.Equal(CheckLevel.Good, Level(Healthy with { Listeners = [new(443, "web", null, false)] }, "services"));
    }

    [Fact]
    public void Threat_list_without_private_dns_is_not_reported_as_protection()
    {
        Assert.Equal(CheckLevel.Good, Level(Healthy, "threat-list"));
        Assert.Equal(CheckLevel.Advice, Level(Healthy with { DnsThroughNexus = false }, "threat-list"));
        Assert.Equal(CheckLevel.Warning, Level(Healthy with { DnsLeak = true }, "dns"));
        Assert.Equal(CheckLevel.Warning, Level(Healthy with { DnsEncrypted = false }, "dns"));
        Assert.Equal(CheckLevel.Warning, Level(Healthy with { VpnWanted = true }, "vpn"));
    }

    [Fact]
    public void Privacy_report_follows_the_real_state()
    {
        const string sites = "The sites you visit", address = "Your real address";
        var plain = Healthy with { DnsThroughNexus = false };
        Assert.Equal(Seen.Yes, Sees(plain, Party.InternetProvider, sites));
        Assert.Equal(Seen.Partly, Sees(Healthy, Party.InternetProvider, sites));
        Assert.Equal(Seen.Yes, Sees(Healthy, Party.Website, address));
        // The mode is chosen, but the tunnel is down: nothing may be claimed.
        Assert.Equal(Seen.Yes, Sees(Healthy with { VpnWanted = true }, Party.Website, address));
        Assert.False(PrivacyReport.Build(Healthy with { VpnWanted = true }).Single(p => p.Party == Party.VpnOperator).Involved);
        var vpn = Healthy with { VpnWanted = true, VpnUp = true };
        Assert.Equal(Seen.No, Sees(vpn, Party.InternetProvider, sites)); Assert.Equal(Seen.No, Sees(vpn, Party.Website, address)); Assert.Equal(Seen.Yes, Sees(vpn, Party.VpnOperator, address));
        // One rule beside the tunnel is enough to make both statements partly wrong.
        var split = vpn with { DirectRules = 1 };
        Assert.Equal(Seen.Partly, Sees(split, Party.InternetProvider, sites)); Assert.Equal(Seen.Partly, Sees(split, Party.Website, address));
        // No state hides everything.
        foreach (var s in new[] { plain, Healthy, vpn, split }) Assert.All(PrivacyReport.Build(s).Where(p => p.Involved), p => Assert.Contains(p.Items, i => i.Seen == Seen.Yes));
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\svchost.exe", Signature.Unknown, null)]
    [InlineData(@"C:\Users\a\AppData\Roaming\svchost.exe", Signature.Valid, AlertKind.Impostor)]
    [InlineData(@"C:\WindowsFake\explorer.exe", Signature.None, AlertKind.Impostor)]
    [InlineData(@"C:\Program Files\App\app.exe", Signature.Broken, AlertKind.BrokenSignature)]
    [InlineData(@"C:\Program Files\App\app.exe", Signature.None, null)]
    [InlineData(@"C:\Users\a\Desktop\invoice.pdf.exe", Signature.Valid, AlertKind.HiddenExtension)]
    [InlineData(@"C:\Users\a\Desktop\setup-1.2.exe", Signature.None, null)]
    [InlineData(@"C:\Users\a\AppData\Local\Temp\x\tool.exe", Signature.None, AlertKind.RunsFromTemp)]
    [InlineData(@"C:\Users\a\AppData\Local\Temp\x\setup.exe", Signature.Valid, null)]
    [InlineData(@"C:\Users\a\AppData\Local\Temp\x\setup.exe", Signature.Unknown, null)]
    [InlineData(@"D:\$Recycle.Bin\S-1\a.exe", Signature.None, AlertKind.RunsFromTemp)]
    [InlineData(@"C:\Users\a\Downloads\tool.exe", Signature.None, AlertKind.UnsignedDownload)]
    public void Programs_are_judged_by_clear_rules(string path, Signature signature, AlertKind? expected) => Assert.Equal(expected, ProgramRules.Check(path, signature, @"C:\Windows"));

    [Fact]
    public void Signatures_are_read_from_real_files()
    {
        using var d = new TempDir();
        // The .NET host is signed inside the file by Microsoft.
        var signed = Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "coreclr.dll");
        Assert.Equal(Signature.Valid, SignatureCheck.Read(signed));
        var bytes = File.ReadAllBytes(signed);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(d.File("changed.dll"), bytes);
        Assert.Equal(Signature.Broken, SignatureCheck.Read(d.File("changed.dll")));
        Assert.Equal(Signature.None, SignatureCheck.Read(typeof(SecurityTests).Assembly.Location));
        Assert.Equal(Signature.Unknown, SignatureCheck.Read(d.File("missing.exe")));
        Assert.Equal(Signature.Unknown, SignatureCheck.Read(@"\\server\share\a.exe"));
    }

    static Blocklist List(string text) => Blocklist.Parse(new StringReader(text));

    [Fact]
    public void Lists_of_all_formats_are_understood()
    {
        var l = List("# comment\n! comment\n[Adblock Plus]\nbad.example\n0.0.0.0 hosts.example # why\n127.0.0.1 loop.example\n||adblock.example^\n||rule.example^$third-party\n*.wild.example\nlocalhost\n0.0.0.0 0.0.0.0\n/regex.*/\nBAD.example\n");
        Assert.Equal(5, l.Count);
        foreach (var x in new[] { "bad.example", "www.bad.example", "a.b.BAD.example.", "hosts.example", "loop.example", "adblock.example", "x.wild.example" }) Assert.True(l.Contains(x), x);
        foreach (var x in new[] { "notbad.example", "example", "bad.example.org", "rule.example", "localhost", "" }) Assert.False(l.Contains(x), x);
    }

    [Fact]
    public void A_wrong_list_cannot_block_essential_sites()
    {
        var l = List("microsoft.com\ngoogle.com\ncom\nads.google.com\n");
        Assert.Equal("ads.google.com", l.Entry("a.b.ads.google.com")); // Alerts are kept for the listed domain, not for each name below it.
        Assert.False(l.Contains("update.microsoft.com")); Assert.False(l.Contains("www.google.com")); Assert.True(l.Contains("ads.google.com"));
    }

    sealed class Reply(Func<HttpResponseMessage> f) : HttpMessageHandler { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(f()); }

    [Fact]
    public async Task A_broken_download_keeps_the_old_list()
    {
        using var d = new TempDir();
        var file = d.File("list.txt");
        Task<Blocklist> Get(HttpStatusCode code, string body) => Blocklist.DownloadAsync(new HttpClient(new Reply(() => new(code) { Content = new StringContent(body) })), Blocklist.Sources[0], file, default);
        Assert.Equal(2000, (await Get(HttpStatusCode.OK, string.Join('\n', Enumerable.Range(0, 2000).Select(i => $"bad{i}.example")))).Count);
        await Assert.ThrowsAsync<HttpRequestException>(() => Get(HttpStatusCode.NotFound, "404"));
        // A login page of a hotel network answers with 200 as well.
        await Assert.ThrowsAsync<NexusException>(() => Get(HttpStatusCode.OK, "<html><body>Please sign in</body></html>"));
        Assert.Equal(2000, Blocklist.Load(file).Count);
        Assert.Equal([file], Directory.GetFiles(Path.GetDirectoryName(file)!, "list*"));
    }

    [Fact]
    public void Windows_state_is_read_without_errors()
    {
        var s = WindowsReader.Read();
        Assert.Equal(Environment.MachineName, s.HostName);
        Assert.NotNull(s.RemoteDesktop);
    }

    [Fact]
    public void Hardware_address_in_ipv6_is_recognised()
    {
        Assert.True(WindowsReader.ShowsHardware(IPAddress.Parse("2001:db8::0211:22ff:fe33:4455").GetAddressBytes()));
        Assert.False(WindowsReader.ShowsHardware(IPAddress.Parse("2001:db8::a1b2:c3d4:e5f6:1234").GetAddressBytes()));
    }

    [Fact]
    public void Only_redirections_in_the_hosts_file_count() =>
        Assert.Equal(["site.example", "two.example"], WindowsReader.ParseHosts("# 1.2.3.4 no.example\n127.0.0.1 localhost\n0.0.0.0 ads.example\n::1 localhost\n203.0.113.5 site.example two.example # x\nnonsense\n"));

    [Fact]
    public void Mtu_result_does_not_guess()
    {
        MtuResult R(int? mtu, bool silent = false) => new(default, "1.1.1.1", "Direct", mtu, 1500, silent);
        Assert.Contains("nothing can be said", R(null).Verdict); Assert.Contains("Full size", R(1500).Verdict); Assert.Contains("Normal", R(1492).Verdict); Assert.Contains("disappear", R(1400, true).Verdict);
    }

    /// <summary>These texts come from the rules and not from the interface, so the search in the source text does not find them.</summary>
    [Fact]
    public void Every_finding_is_translated()
    {
        var arabic = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(TranslationTests.App(), "Assets", "ar.json")))!;
        var used = new HashSet<string>();
        bool[] both = [true, false];
        foreach (var vpn in both) foreach (var dns in both) foreach (var enc in both) foreach (var x in both)
        {
            var s = Healthy with
            {
                VpnUp = vpn, VpnWanted = x, DnsThroughNexus = dns, DnsEncrypted = enc, DnsLeak = x && !enc, KillSwitch = enc, DirectRules = x ? 1 : 0, ThreatList = enc, NexusFirewall = x, RemoteDesktop = x, Smb1 = x, Ipv6Internet = dns, Ipv6ShowsHardware = x && dns,
                Firewall = x ? Health.Good : Health.Poor, Antivirus = x ? Health.Unknown : Health.Poor, Updates = x ? Health.Good : Health.Poor, Listeners = x ? [new(3306, "a", null, false)] : [], Networks = [("n", x ? NetworkKind.Public : NetworkKind.Private)], TlsReaders = ["t"], Proxy = "p", HostsNames = ["h"],
            };
            foreach (var c in SecurityAssessment.Run(s)) { used.Add(c.Title); if (c.Detail.EndsWith('.')) used.Add(c.Detail); }
            foreach (var i in PrivacyReport.Build(s).SelectMany(p => p.Items)) { used.Add(i.What); used.Add(i.Why); }
        }
        foreach (var p in Enumerable.Range(1, 65535)) if (ServicePorts.Name(p) is { } n && n.Contains(' ') && !n.EndsWith("Server", StringComparison.Ordinal)) used.Add(n);
        foreach (var l in Blocklist.Sources) used.Add(l.Name);
        foreach (var m in new int?[] { null, 1200, 1400, 1500 }) foreach (var silent in both) used.Add(new MtuResult(default, "", "", m, null, silent).Verdict);
        var missing = used.Where(u => u.Length > 0 && !arabic.ContainsKey(u)).Order().ToList();
        Assert.True(missing.Count == 0, "Not translated:\n" + string.Join("\n", missing));
    }
}
