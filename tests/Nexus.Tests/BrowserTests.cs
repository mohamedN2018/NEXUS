using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Nexus.Engine.Browser;

namespace Nexus.Tests;

public class GeoTests
{
    [Fact]
    public void The_ranges_of_a_country_hold_exactly_its_addresses()
    {
        var geo = GeoIp.Default;
        var egypt = geo.Ranges(["EG"]);
        Assert.InRange(egypt.Count, 50, 5000);
        foreach (var r in egypt) { Assert.Equal("EG", geo.Find(r.From).Country); Assert.Equal("EG", geo.Find(r.To).Country); }
        Assert.Contains(egypt, r => r.From.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6);
        Assert.True(geo.Ranges(["EG", "SA"]).Count <= egypt.Count + geo.Ranges(["SA"]).Count);
        Assert.Empty(geo.Ranges(["??"]));
        Assert.All(GeoIp.Codes, c => Assert.Equal(2, c.Length));
    }

    [Theory]
    [InlineData("8.8.8.8", "US", "Google")]
    [InlineData("1.1.1.1", null, "Cloudflare")] // Answers from many countries; only the owner is certain.
    [InlineData("41.33.0.1", "EG", "Telecom Egypt")]
    [InlineData("2001:4860:4860::8888", null, "Google")]
    [InlineData("[2606:4700:4700::1111]", null, "Cloudflare")]
    [InlineData("::ffff:8.8.8.8", "US", "Google")]
    public void Finds_country_and_owner(string ip, string? country, string owner)
    {
        var g = GeoIp.Default.Find(ip)!;
        Assert.False(g.Local);
        if (country is not null) Assert.Equal(country, g.Country);
        Assert.Contains(owner, g.Owner, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("192.168.1.5")] [InlineData("10.0.0.1")] [InlineData("172.20.1.1")] [InlineData("127.0.0.1")] [InlineData("::1")] [InlineData("fe80::1")] [InlineData("fd00::1")] [InlineData("100.64.0.1")]
    public void Local_addresses_have_no_country(string ip) => Assert.Equal(new GeoInfo(null, null, true), GeoIp.Default.Find(ip));

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("example.com")]
    public void Not_an_address(string? ip) => Assert.Null(GeoIp.Default.Find(ip));

    [Fact]
    public void Country_names_follow_the_language() => Assert.Equal(("Egypt", "مصر", "Germany", "ألمانيا"), (GeoIp.Name("EG", false), GeoIp.Name("EG", true), GeoIp.Name("DE", false), GeoIp.Name("DE", true)));

    [Fact]
    public void Edges_do_not_fail() { foreach (var ip in new[] { "0.0.0.0", "255.255.255.255", "223.255.255.255", "ffff::1", "2000::", "::" }) GeoIp.Default.Find(ip); Assert.Matches(@"^\d{4}-\d{2}$", GeoIp.Default.Month); }
}

public class RequestLogTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
    static RequestLog Log(int capacity = 100) => new(new Clock(), capacity);
    static byte[] Batch(params object?[] items) => JsonSerializer.SerializeToUtf8Bytes(new { items });
    static object Item(string u, string? p = "www.example.com", string? k = "script", string? i = "8.8.8.8", bool c = false, int? s = 200, string? e = null, bool q = false) => new { t = Now.ToUnixTimeMilliseconds(), p, u, q, m = "get", k, i, c, s, e, d = 12.5 };

    [Theory]
    [InlineData("www.example.com", "example.com")]
    [InlineData("a.b.example.com.eg", "example.com.eg")]
    [InlineData("shop.example.co.uk", "example.co.uk")]
    [InlineData("example.eg", "example.eg")]
    [InlineData("localhost", "localhost")]
    [InlineData("192.168.1.1", "192.168.1.1")]
    [InlineData("WWW.Example.COM.", "example.com")]
    public void Groups_hosts_by_site(string host, string site) => Assert.Equal(site, Sites.Of(host));

    [Theory]
    [InlineData("www.youtube.com", SiteCategory.Video)]
    [InlineData("music.youtube.com", SiteCategory.Music)]
    [InlineData("stats.g.doubleclick.net", SiteCategory.Advertising)]
    [InlineData("www.google-analytics.com", SiteCategory.Analytics)]
    [InlineData("mail.google.com", SiteCategory.Email)]
    [InlineData("www.moi.gov.eg", SiteCategory.Government)]
    [InlineData("cu.edu.eg", SiteCategory.Education)]
    [InlineData("notyoutube.com", SiteCategory.Unclassified)]
    [InlineData("some-unknown-site.com", SiteCategory.Unclassified)]
    public void Names_the_kind_of_site(string host, SiteCategory c) => Assert.Equal(c, Sites.Category(host));

    [Fact]
    public void Category_list_is_well_formed() { Assert.True(Sites.List.Count > 400); Assert.All(Sites.List.Keys, h => Assert.True(Uri.CheckHostName(h) == UriHostNameType.Dns && h == h.ToLowerInvariant(), h)); Assert.DoesNotContain(SiteCategory.Unclassified, Sites.List.Values); }

    [Fact]
    public void Reads_a_batch()
    {
        var l = Log();
        Assert.Equal(1, l.Add(Batch(Item("https://cdn.other.com/a/b.js"))));
        var r = Assert.Single(l.Latest(null));
        Assert.Equal(("example.com", "cdn.other.com", "https://cdn.other.com/a/b.js", "GET", RequestKind.Script, "8.8.8.8", "US"), (r.Site, r.Host, r.Address, r.Method, r.Kind, r.Ip, r.Country));
        Assert.True(r is { ThirdParty: true, Encrypted: true, FromCache: false, Status: 200, DurationMs: 12.5 });
        Assert.Equal(Now, r.At);
    }

    [Fact]
    public void Reads_what_the_ad_blocker_reports()
    {
        var l = Log();
        l.Add(Batch());
        Assert.Null(l.Ads); // An extension without the blocker.
        l.Add(JsonSerializer.SerializeToUtf8Bytes(new { items = Array.Empty<object>(), ads = new { on = true, rules = 14080, domains = 359212, blocked = 7, updated = 1.8e12, allowed = 1, busy = false, error = "", version = "1.0.0" } }));
        Assert.True(l.Ads is { On: true, Rules: 14080, Blocked: 7, Error: null });
        l.ForgetAds();
        Assert.Null(l.Ads);
    }

    [Fact]
    public void Never_keeps_secrets_from_the_address()
    {
        var l = Log();
        l.Add(Batch(Item("https://user:pass@example.com:8443/login?token=abc#frag")));
        var r = Assert.Single(l.Latest(null));
        Assert.Equal("https://example.com:8443/login", r.Address);
        Assert.True(r.Shortened);
        Assert.DoesNotContain("pass", JsonSerializer.Serialize(r), StringComparison.Ordinal);
        Assert.DoesNotContain("abc", JsonSerializer.Serialize(r), StringComparison.Ordinal);
    }

    [Fact]
    public void Skips_what_makes_no_sense()
    {
        var l = Log();
        Assert.Equal(0, l.Add(Batch(null, Item("chrome-extension://abc/x"), Item("file:///c:/x"), Item("not a url"), Item(""), Item("https://" + new string('a', 5000)))));
        Assert.Equal(0, l.Add("{}"u8));
        Assert.Throws<JsonException>(() => l.Add("nonsense"u8));
        Assert.Equal(1, l.Add(Batch(new { t = -5, u = "wss://x.example.com/s", k = "websocket", i = "999.1.1.1", s = 7, m = "<b>" })));
        var r = Assert.Single(l.Latest(null));
        Assert.True(r is { Ip: null, Country: null, Status: null, Method: "GET", Kind: RequestKind.WebSocket, Encrypted: true, Site: "example.com" });
        Assert.Equal(Now, r.At);
    }

    [Fact]
    public void Cached_answers_have_no_server() { var l = Log(); l.Add(Batch(Item("https://example.com/a", c: true))); Assert.True(l.Latest(null)[0] is { FromCache: true, Ip: null, Country: null }); }

    [Fact]
    public void Summarises_sites_and_countries()
    {
        var l = Log();
        l.Add(Batch(Item("https://example.com/"), Item("https://a.doubleclick.net/x", i: "41.33.0.1"), Item("http://b.doubleclick.net/y"), Item("http://192.168.1.1/z", i: "192.168.1.1"), Item("https://example.com/c", c: true), Item("https://second.org/", p: "second.org")));
        var s = l.BySite();
        Assert.Equal(2, s.Count);
        var e = s.Single(x => x.Site == "example.com");
        Assert.Equal((5, 2, 1), (e.Requests, e.ThirdParties, e.Unencrypted));
        Assert.Equal([new CountryCount("US", 2), new CountryCount("EG", 1)], e.Countries);
        Assert.Equal(5, l.Latest("example.com").Count);
        Assert.Equal(2, l.Latest("example.com", r => r.Category == SiteCategory.Advertising).Count);
    }

    [Fact]
    public void Lists_by_start_time_although_requests_are_reported_at_their_end()
    {
        var l = Log();
        object At(string u, int s) => new { t = Now.AddSeconds(s).ToUnixTimeMilliseconds(), p = "example.com", u, k = "image" };
        l.Add(Batch(At("https://example.com/2", -2), At("https://example.com/1", -1), At("http://example.com/3", -3)));
        Assert.Equal(["example.com/1", "example.com/2", "http://example.com/3"], l.Latest(null).Select(r => r.Short));
        Assert.Equal(1, l.BySite()[0].Unencrypted); // Without a server address it still counts: nobody knows it stayed on this PC.
    }

    [Fact]
    public void Keeps_only_the_newest()
    {
        var l = Log(10);
        for (int i = 0; i < 25; i++) l.Add(Batch(Item($"https://example.com/{i}")));
        Assert.Equal((10, "https://example.com/24"), (l.Count, l.Latest(null)[0].Address));
        l.Clear();
        Assert.Empty(l.Latest(null));
    }
}

/// <summary>The real bridge program between a pretend Chrome and the real receiver.</summary>
public class BrowserBridgeTests
{
    static readonly SecurityIdentifier Me = WindowsIdentity.GetCurrent().User!;
    static readonly string Exe = Path.Combine(AppContext.BaseDirectory, "Nexus.BrowserBridge.exe");
    static Process Bridge(string pipe, string origin = BrowserProtocol.Origin)
    {
        var i = new ProcessStartInfo(Exe, [origin, "--parent-window=0"]) { RedirectStandardInput = true, UseShellExecute = false };
        i.Environment["NEXUS_BROWSER_PIPE"] = pipe;
        return Process.Start(i)!;
    }
    static ReadOnlyMemory<byte> Message(int n) => Encoding.UTF8.GetBytes($$"""{"items":[{"t":0,"p":"example.com","u":"https://example.com/{{n}}","m":"GET","k":"image","i":"8.8.8.8","s":200}]}""");
    static async Task Until(Func<bool> f) { for (int i = 0; i < 100 && !f(); i++) await Task.Delay(100); Assert.True(f()); }

    [Fact]
    public async Task Requests_reach_the_window_even_after_it_was_closed_for_a_while()
    {
        string pipe = "nexus-test-" + Guid.NewGuid().ToString("N");
        var log = new RequestLog(TimeProvider.System);
        using var b = Bridge(pipe);
        var input = b.StandardInput.BaseStream;
        await BrowserProtocol.WriteAsync(input, Message(1), default);
        await Task.Delay(1500);
        Assert.False(b.HasExited); // No window yet: the bridge throws the data away and stays.
        int n = 1;
        using (var r = new BrowserReceiver(log, Me, pipe))
        {
            r.Start();
            await Until(() => { BrowserProtocol.WriteAsync(input, Message(++n), default).Wait(); return log.Count > 0; });
            Assert.Equal(1, r.Clients);
        }
        int before = log.Count;
        using (var r = new BrowserReceiver(log, Me, pipe)) { r.Start(); await Until(() => { BrowserProtocol.WriteAsync(input, Message(++n), default).Wait(); return log.Count > before; }); }
        b.StandardInput.Close();
        Assert.True(b.WaitForExit(5000));
        Assert.Equal(0, b.ExitCode);
    }

    [Fact]
    public void Other_extensions_are_refused() { using var b = Bridge("x", "chrome-extension://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/"); Assert.True(b.WaitForExit(10_000)); Assert.Equal(1, b.ExitCode); }

    [Fact]
    public void Pipe_belongs_to_this_user_only()
    {
        string pipe = "nexus-test-" + Guid.NewGuid().ToString("N");
        using var r = new BrowserReceiver(new RequestLog(TimeProvider.System), Me, pipe);
        r.Start();
        using var c = new NamedPipeClientStream(".", pipe, PipeAccessRights.WriteData | PipeAccessRights.ReadPermissions | PipeAccessRights.Synchronize, PipeOptions.None, TokenImpersonationLevel.Anonymous, HandleInheritability.None);
        c.Connect(5000);
        var s = c.GetAccessControl();
        Assert.Equal(Me, s.GetOwner(typeof(SecurityIdentifier)));
        var allowed = s.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().Where(x => x.AccessControlType == System.Security.AccessControl.AccessControlType.Allow).Select(x => x.IdentityReference);
        Assert.Equal([Me], allowed);
    }

    /// <summary>The id in the code must follow from the key in the manifest, or Chrome refuses to start the bridge.</summary>
    [Fact]
    public void Extension_id_matches_its_key()
    {
        var f = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "browser-extension", "manifest.json"));
        using var d = JsonDocument.Parse(File.ReadAllText(f));
        var hash = System.Security.Cryptography.SHA256.HashData(Convert.FromBase64String(d.RootElement.GetProperty("key").GetString()!));
        Assert.Equal(BrowserProtocol.ExtensionId, string.Concat(hash.Take(16).SelectMany(b => new[] { (char)('a' + (b >> 4)), (char)('a' + (b & 15)) })));
        Assert.Equal("not_allowed", d.RootElement.GetProperty("incognito").GetString());
        // Every permission is explained in docs/BROWSER_EXTENSION.md and PRIVACY.md. A new one needs its reason there first.
        Assert.Equal(["webRequest", "nativeMessaging", "declarativeNetRequest", "scripting", "storage", "unlimitedStorage", "webNavigation", "alarms", "tabs"], d.RootElement.GetProperty("permissions").EnumerateArray().Select(x => x.GetString()));
    }
}
