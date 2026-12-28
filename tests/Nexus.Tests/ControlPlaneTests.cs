using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.ControlPlane;
using Nexus.Engine.Firewall;

namespace Nexus.Tests;

/// <summary>A panel on this PC with a certificate of its own authority. It checks signatures as the real one does.</summary>
sealed class FakePanel : IDisposable
{
    readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    readonly X509Certificate2 _server;
    readonly CancellationTokenSource _stop = new();
    readonly HashSet<string> _nonces = [];
    ECDsa? _key;
    public X509Certificate2 Authority { get; }
    public string Url => $"https://localhost:{((IPEndPoint)_listener.LocalEndpoint).Port}";
    public string WireGuard = "", Status = "active", Endpoint = "203.0.113.2:51820";
    public string? Broken;
    /// <summary>Changes something and then loses its answer.</summary>
    public bool LoseNextAnswer;
    public readonly List<string> Requests = [];
    public readonly string GatewayKey = Curve25519.NewKeyPair().Public;
    public readonly Guid Device = Guid.NewGuid(), Gateway = Guid.NewGuid();

    public FakePanel()
    {
        using var ca = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var r = new CertificateRequest("CN=Test authority", ca, HashAlgorithmName.SHA256);
        r.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        r.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        Authority = r.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(2));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var q = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        q.CertificateExtensions.Add(names.Build());
        using var c = q.Create(Authority, DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1), RandomNumberGenerator.GetBytes(8));
        using var with = c.CopyWithPrivateKey(key);
        _server = X509CertificateLoader.LoadPkcs12(with.Export(X509ContentType.Pfx), null); // Windows needs a stored key for TLS.
        _listener.Start();
        _ = AcceptAsync();
    }

    async Task AcceptAsync()
    {
        try { while (true) { var c = await _listener.AcceptTcpClientAsync(_stop.Token); _ = ServeAsync(c); } } catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    async Task ServeAsync(TcpClient c)
    {
        try
        {
            using var _ = c;
            await using var s = new SslStream(c.GetStream());
            await s.AuthenticateAsServerAsync(_server);
            while (true)
            {
                var head = new List<byte>();
                var one = new byte[1];
                while (!(head.Count > 3 && head[^4] == 13 && head[^3] == 10 && head[^2] == 13 && head[^1] == 10)) { if (await s.ReadAsync(one) == 0) return; head.Add(one[0]); }
                var lines = Encoding.ASCII.GetString([.. head]).Split("\r\n");
                var headers = lines.Skip(1).Where(l => l.Contains(':')).ToDictionary(l => l[..l.IndexOf(':')], l => l[(l.IndexOf(':') + 1)..].Trim(), StringComparer.OrdinalIgnoreCase);
                var body = new byte[int.Parse(headers.GetValueOrDefault("Content-Length", "0"))];
                await s.ReadExactlyAsync(body);
                var (method, path) = (lines[0].Split(' ')[0], lines[0].Split(' ')[1]);
                lock (Requests) Requests.Add($"{method} {path}");
                var (status, answer) = Answer(method, path, headers, body);
                if (LoseNextAnswer) { LoseNextAnswer = false; return; }
                var bytes = Encoding.UTF8.GetBytes(answer);
                await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} X\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\n{(status == 302 ? "Location: https://example.com/\r\n" : "")}\r\n"));
                await s.WriteAsync(bytes);
            }
        }
        catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException or OperationCanceledException) { }
    }

    static string Error(string code) => $$"""{"error":"{{code}}","message":"text"}""";
    static string Text(JsonNode? n) => n!.GetValue<string>();

    (int, string) Answer(string method, string path, Dictionary<string, string> h, byte[] body)
    {
        if (Broken == "page") return (502, "<html>Bad gateway</html>");
        if (Broken == "null") return (200, State().Replace($"\"{Endpoint}\"", "null", StringComparison.Ordinal));
        if (Broken == "long") return (400, JsonSerializer.Serialize(new { error = "odd", message = new string('\u0639', 100_000) + "\n" }));
        if (Broken == "redirect") return (302, "{}");
        if (Broken is { } code) return (code == "busy" ? 503 : 401, Error(code));
        var json = body.Length > 0 ? JsonNode.Parse(body) : null;
        if (path == "/api/v1/enroll")
        {
            if (Text(json!["code"]) != "GOOD-CODE") return (403, Error("code"));
            _key = ECDsa.Create();
            _key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(Text(json["signing_key"])), out _);
            WireGuard = Text(json["wg_public_key"]);
            return (201, State());
        }
        var text = PanelClient.SignedText(method, path, h["X-Nexus-Time"], h["X-Nexus-Nonce"], body);
        if (h["X-Nexus-Device"] != Device.ToString() || !_key!.VerifyData(Encoding.UTF8.GetBytes(text), Convert.FromBase64String(h["X-Nexus-Signature"]), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)) return (401, Error("signature"));
        if (!_nonces.Add(h["X-Nexus-Nonce"])) return (401, Error("replay"));
        if (path == "/api/v1/device/key") WireGuard = Text(json!["wg_public_key"]);
        if (method == "DELETE") return (200, """{"id":"x","status":"revoked"}""");
        if (path == "/api/v1/device/gateways" && method == "GET") return (200, $$"""[{"id":"{{Gateway}}","name":"Here","region":"","endpoint":"127.0.0.1:51820","online":true,"devices":1,"line_use":0.1}]""");
        return (200, State());
    }

    string State() => $$"""
        {"id":"{{Device}}","name":"PC","status":"{{Status}}","account":"Family","wg_public_key":"{{WireGuard}}","down_mbit":20.0,"up_mbit":null,
         "allowance":{"used":5,"limit":1000000,"action":"block","used_up":false,"start":"2026-12-01","end":"2027-01-01"},
         "tunnel":{{(Status != "active" ? "null" : $$"""{"gateway":"{{Gateway}}","gateway_name":"Here","endpoint":"{{Endpoint}}","public_key":"{{GatewayKey}}","addresses":["10.86.0.2/32","fd86:6e78::2/128"],"dns":"1.1.1.1","mtu":1420,"online":true}""")}}}
        """;

    public PanelClient Client(bool trusted = true) => new(Url, "1.2.0", TimeProvider.System, async (host, port, ct) => { var s = new Socket(SocketType.Stream, ProtocolType.Tcp); await s.ConnectAsync(IPAddress.Loopback, port, ct); return new NetworkStream(s, true); }, trusted ? Authority : null);
    public void Dispose() { _stop.Cancel(); _listener.Dispose(); _server.Dispose(); Authority.Dispose(); }
}

public class ControlPlaneTests
{
    static readonly ManagedTunnel Tunnel = new() { Gateway = Guid.NewGuid(), GatewayName = "Here", Endpoint = "vpn.example.com:51820", PublicKey = Curve25519.NewKeyPair().Public, Addresses = ["10.86.0.2/32", "fd86:6e78::2/128"], Dns = "1.1.1.1" };

    [Theory] // The first pair is from RFC 7748, section 6.1. The others were made with OpenSSL.
    [InlineData("5dab087e624a8a4b79e17f8b83800ee66f3bb1292618b6fd1c2f8b27ff88e0eb", "de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f")]
    [InlineData("a8abababababababababababababababababababababababababababababab6b", "e3712d851a0e5d79b831c5e34ab22b41a198171de209b8b8faca23a11c624859")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000", "2fe57da347cd62431528daac5fbb290730fff684afc4cfc2ed90995f58cb3b74")]
    public void Keys_follow_the_standard(string privateKey, string publicKey) =>
        Assert.Equal(publicKey, Convert.ToHexStringLower(Convert.FromBase64String(Curve25519.PublicKey(Convert.ToBase64String(Convert.FromHexString(privateKey))))));

    [Fact]
    public void Settings_of_the_panel_become_a_tunnel()
    {
        var key = Curve25519.NewKeyPair().Private;
        var c = WireGuardConfig.Parse(Tunnel.ToConfig(key));
        Assert.Equal((key, "vpn.example.com", 51820, 1420, 25), (c.PrivateKey, c.EndpointHost, c.EndpointPort, c.Mtu, c.KeepAlive));
        Assert.Equal(2, c.Addresses.Count);
        Assert.Equal(2, c.AllowedIps.Count);
    }

    [Theory]
    [InlineData("x.example.com:51820\nPostUp = calc", null, null)]
    [InlineData(null, "10.0.0.0/8", null)]
    [InlineData(null, null, "1.1.1.1\nX = y")]
    [InlineData("no port", null, null)]
    public void Strange_settings_are_refused(string? endpoint, string? address, string? dns) =>
        Assert.Throws<FormatException>(() => (Tunnel with { Endpoint = endpoint ?? Tunnel.Endpoint, Addresses = address is null ? Tunnel.Addresses : [address], Dns = dns ?? Tunnel.Dns }).ToConfig("k"));

    [Theory]
    [InlineData("panel.example.com", "https://panel.example.com")]
    [InlineData(" https://panel.example.com/ ", "https://panel.example.com")]
    [InlineData("https://localhost:8443", "https://localhost:8443")]
    [InlineData("http://panel.example.com", null)]
    [InlineData("https://user:secret@panel.example.com", null)]
    [InlineData("https://panel.example.com/login", null)]
    [InlineData("", null)]
    public void Only_https_addresses_are_accepted(string text, string? result)
    {
        if (result is null) Assert.Throws<FormatException>(() => PanelClient.Address(text)); else Assert.Equal(result, PanelClient.Address(text));
    }

    [Fact]
    public async Task Requests_are_signed_and_never_repeated()
    {
        using var p = new FakePanel();
        using var c = p.Client();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await c.OpenAsync<ManagedDevice>(HttpMethod.Post, "/api/v1/enroll", new { code = "GOOD-CODE", signing_key = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()), wg_public_key = "k" }, default);
        for (int i = 0; i < 3; i++) Assert.Equal(ManagedStatus.Active, (await c.DeviceAsync<ManagedDevice>(HttpMethod.Get, "/api/v1/device", null, p.Device, key, default)).Status);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Equal("signature", (await Assert.ThrowsAsync<PanelException>(() => c.DeviceAsync<ManagedDevice>(HttpMethod.Get, "/api/v1/device", null, p.Device, other, default))).Code);
    }

    [Fact]
    public async Task Unknown_certificates_redirects_and_foreign_pages_are_refused()
    {
        using var p = new FakePanel();
        using (var c = p.Client(trusted: false)) Assert.IsType<System.Security.Authentication.AuthenticationException>((await Assert.ThrowsAsync<HttpRequestException>(() => c.OpenAsync<ManagedDevice>(HttpMethod.Get, "/x", null, default))).InnerException);
        Assert.Empty(p.Requests);
        using var d = p.Client();
        p.Broken = "redirect";
        Assert.Equal("answer", (await Assert.ThrowsAsync<PanelException>(() => d.AdminAsync<PanelOverview>(HttpMethod.Get, "/api/v1/manage", null, "secret", default))).Code);
        Assert.Single(p.Requests);
        p.Broken = "page";
        Assert.Equal("busy", (await Assert.ThrowsAsync<PanelException>(() => d.OpenAsync<ManagedDevice>(HttpMethod.Get, "/x", null, default))).Code);
    }

    [Fact]
    public void Kill_switch_opens_the_panel_only_for_the_service()
    {
        const string Exe = @"C:\Program Files\NEXUS\Nexus.Service.exe";
        var plan = new KillSwitchPlan([1], [], [], false);
        var opened = FilterCompiler.KillSwitch(plan with { Panel = (Exe, new IPEndPoint(IPAddress.Parse("203.0.113.10"), 443)) }).Except(FilterCompiler.KillSwitch(plan)).ToList();
        var f = Assert.Single(opened);
        Assert.Equal((Exe, "203.0.113.10/32", ((ushort)443, (ushort)443), (byte)6, FilterLayer.OutboundV4, true), (f.AppPath, f.Remote.ToString(), f.RemotePort!.Value, f.Protocol!.Value, f.Layer, f.Permit));
    }
}

/// <summary>The real service against the stand-in for a panel, without administrator rights and without a tunnel.</summary>
public class ControlServiceTests
{
    static async Task<ControlStatus> Do(Stream pipe, string method, object? body = null) => ServiceProcessTests.As<ControlStatus>(await ServiceProcessTests.Call(pipe, method, body));

    [Fact]
    public async Task This_pc_enrols_follows_the_panel_and_leaves()
    {
        using var d = new TempDir();
        using var p = new FakePanel { Status = "pending" };
        var ca = Path.Combine(d.Path, "ca.pem");
        File.WriteAllText(ca, p.Authority.ExportCertificatePem());
        string first;
        using (var svc = new ServiceProcessTests.Running(d.Path, "--panel-ca", ca))
        {
            using var pipe = await svc.Connect();
            Assert.Null((await Do(pipe, "control")).Panel);
            Assert.Contains("https address", (await ServiceProcessTests.Call(pipe, "control.enroll", new EnrollRequest("http://localhost", "GOOD-CODE", "PC"))).Error);
            Assert.Contains("code is wrong", (await ServiceProcessTests.Call(pipe, "control.enroll", new EnrollRequest(p.Url, "BAD", "PC"))).Error);
            var s = await Do(pipe, "control.enroll", new EnrollRequest(p.Url, "GOOD-CODE", "PC"));
            Assert.Equal((ManagedStatus.Pending, (Guid?)null, false), (s.Device!.Status, s.ProfileId, s.Connected));
            Assert.Contains("already", (await ServiceProcessTests.Call(pipe, "control.enroll", new EnrollRequest(p.Url, "GOOD-CODE", "PC"))).Error);

            p.Status = "active";
            s = await Do(pipe, "control.refresh");
            Assert.NotNull(s.ProfileId);
            var profile = Assert.Single(ServiceProcessTests.As<List<TunnelProfile>>(await ServiceProcessTests.Call(pipe, "profiles")));
            Assert.Equal((s.ProfileId.Value, "Gateway Here", "203.0.113.2", true, p.GatewayKey), (profile.Id, profile.Name, profile.Host, profile.Managed, profile.PublicKey));
            Assert.Contains("belongs to a gateway", (await ServiceProcessTests.Call(pipe, "profile.delete", new IdRequest(profile.Id))).Error);
            Assert.NotNull(Assert.Single(ServiceProcessTests.As<List<ManagedGateway>>(await ServiceProcessTests.Call(pipe, "control.gateways"))).DelayMs);

            // Another address of the gateway arrives in the same profile.
            p.Endpoint = "203.0.113.3:51821";
            await Do(pipe, "control.refresh");
            profile = Assert.Single(ServiceProcessTests.As<List<TunnelProfile>>(await ServiceProcessTests.Call(pipe, "profiles")));
            Assert.Equal((s.ProfileId.Value, "203.0.113.3", 51821), (profile.Id, profile.Host, profile.Port));

            first = p.WireGuard;
            p.LoseNextAnswer = true; // The panel has the new key, and this PC does not know that yet.
            Assert.NotNull((await ServiceProcessTests.Call(pipe, "control.rotate")).Error);
            Assert.NotEqual(first, p.WireGuard);
            string second = p.WireGuard;
            Assert.Null((await Do(pipe, "control.rotate")).Error); // Pressed again: the key that may be in force is never lost.
            Assert.Equal(second, p.WireGuard);
            p.LoseNextAnswer = true;
            Assert.NotNull((await ServiceProcessTests.Call(pipe, "control.rotate")).Error);
            Assert.NotEqual(second, p.WireGuard);
            Assert.NotNull((await Do(pipe, "control")).Error);
            p.Broken = "null";
            Assert.Contains("does not answer like", (await ServiceProcessTests.Call(pipe, "control.refresh")).Error);
            p.Broken = "long"; // Must not grow into a message that the app cannot receive.
            Assert.InRange((await ServiceProcessTests.Call(pipe, "control.refresh")).Error!.Length, 200, 300);
            p.Broken = "busy";
            Assert.Contains("busy", (await ServiceProcessTests.Call(pipe, "control.refresh")).Error);
            Assert.Single(ServiceProcessTests.As<List<TunnelProfile>>(await ServiceProcessTests.Call(pipe, "profiles"))); // Nothing is lost while the panel is away.
            p.Broken = null;
            Assert.Null((await Do(pipe, "control.refresh")).Error);
        }
        // Keys are neither in the database nor in the log as text.
        foreach (var f in Directory.GetFiles(d.Path, "*", SearchOption.AllDirectories).Where(f => f != ca))
            using (var r = new StreamReader(new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))) Assert.DoesNotContain("PrivateKey =", r.ReadToEnd());

        using (var svc = new ServiceProcessTests.Running(d.Path, "--panel-ca", ca))
        {
            using var pipe = await svc.Connect();
            var s = await Do(pipe, "control.refresh"); // The stored key still signs.
            Assert.Equal(ManagedStatus.Active, s.Device!.Status);
            p.Broken = "revoked";
            Assert.Contains("removed in the panel", (await ServiceProcessTests.Call(pipe, "control.refresh")).Error);
            Assert.True((await Do(pipe, "control")).Removed);
            Assert.Null((await Do(pipe, "control.leave", new LeaveRequest(false))).Panel);
            Assert.Empty(ServiceProcessTests.As<List<TunnelProfile>>(await ServiceProcessTests.Call(pipe, "profiles")));
        }
    }

    [Fact]
    public async Task A_panel_that_is_gone_can_be_left()
    {
        using var d = new TempDir();
        using var p = new FakePanel();
        var ca = Path.Combine(d.Path, "ca.pem");
        File.WriteAllText(ca, p.Authority.ExportCertificatePem());
        using var svc = new ServiceProcessTests.Running(d.Path, "--panel-ca", ca);
        using var pipe = await svc.Connect();
        Assert.NotNull((await Do(pipe, "control.enroll", new EnrollRequest(p.Url, "GOOD-CODE", "PC"))).ProfileId);
        p.Broken = "page"; // Only the web server in front of it is left.
        Assert.NotNull((await ServiceProcessTests.Call(pipe, "control.leave", new LeaveRequest(false))).Error);
        Assert.NotNull((await Do(pipe, "control")).Panel);
        Assert.Null((await Do(pipe, "control.leave", new LeaveRequest(true))).Panel);
        Assert.Empty(ServiceProcessTests.As<List<TunnelProfile>>(await ServiceProcessTests.Call(pipe, "profiles")));
    }
}
