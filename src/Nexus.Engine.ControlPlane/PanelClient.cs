using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexus.Engine.ControlPlane;

/// <summary>The panel refused a request. The code is stable, the text is for people.</summary>
public sealed class PanelException(string code, string message, int status) : Exception(message)
{
    public string Code => code;
    public int Status => status;
}

/// <summary>
/// Talks to a control panel over HTTPS. A device signs each request with a key that never leaves this PC, so there is no
/// password that could be stolen on the way. Certificates are always checked and redirects are never followed.
/// </summary>
public sealed class PanelClient : IDisposable
{
    /// <summary>Text can grow sixfold on its way to the app, whose messages may have 8 MB.</summary>
    public const int MaxAnswer = 1024 * 1024;
    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, RespectNullableAnnotations = true, Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false) } };

    readonly HttpClient _http;
    readonly TimeProvider _time;

    /// <param name="connect">Opens the connection, so that the caller decides about its way.</param>
    /// <param name="authority">Certificate of a private authority that is accepted for this panel in addition to nothing else.</param>
    public PanelClient(string panel, string version, TimeProvider time, Func<string, int, CancellationToken, ValueTask<Stream>> connect, X509Certificate2? authority = null)
    {
        _time = time;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false, PooledConnectionIdleTimeout = TimeSpan.FromSeconds(20), ConnectTimeout = TimeSpan.FromSeconds(12),
            ConnectCallback = (c, ct) => connect(c.DnsEndPoint.Host, c.DnsEndPoint.Port, ct),
        };
        if (authority is not null) handler.SslOptions = new SslClientAuthenticationOptions { CertificateChainPolicy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, CustomTrustStore = { authority }, RevocationMode = X509RevocationMode.NoCheck } };
        _http = new HttpClient(handler) { BaseAddress = new Uri(Address(panel)), Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = MaxAnswer };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NEXUS", version));
        _http.DefaultRequestHeaders.Add("X-Nexus-Version", version);
        _http.DefaultRequestHeaders.AcceptLanguage.Add(new("en")); // NEXUS translates messages itself.
    }

    /// <summary>The address in one form, or an error. Only https is accepted.</summary>
    public static string Address(string text)
    {
        text = text.Trim();
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || u.UserInfo.Length > 0 || u.AbsolutePath != "/" || u.Query.Length > 0 || u.Fragment.Length > 0 || u.HostNameType is UriHostNameType.Unknown or UriHostNameType.Basic)
            throw new FormatException("Enter the https address of the panel, for example https://panel.example.com.");
        return u.GetLeftPart(UriPartial.Authority);
    }

    public Task<T> DeviceAsync<T>(HttpMethod method, string path, object? body, Guid device, ECDsa key, CancellationToken ct) => SendAsync<T>(method, path, body, (r, bytes) =>
    {
        string stamp = _time.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        r.Headers.Add("X-Nexus-Device", device.ToString());
        r.Headers.Add("X-Nexus-Time", stamp);
        r.Headers.Add("X-Nexus-Nonce", nonce);
        r.Headers.Add("X-Nexus-Signature", Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(SignedText(method.Method, path, stamp, nonce, bytes)), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)));
    }, ct);

    public static string SignedText(string method, string path, string stamp, string nonce, byte[] body) => string.Join('\n', method, path, stamp, nonce, Convert.ToHexStringLower(SHA256.HashData(body)));

    public Task<T> AdminAsync<T>(HttpMethod method, string path, object? body, string token, CancellationToken ct) => SendAsync<T>(method, path, body, (r, _) => r.Headers.Authorization = new("Bearer", token), ct);
    public Task<T> OpenAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct) => SendAsync<T>(method, path, body, (_, _) => { }, ct);

    async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, Action<HttpRequestMessage, byte[]> prove, CancellationToken ct)
    {
        var bytes = body is null ? [] : JsonSerializer.SerializeToUtf8Bytes(body, body.GetType(), Json);
        using var r = new HttpRequestMessage(method, path);
        if (body is not null) r.Content = new ByteArrayContent(bytes) { Headers = { ContentType = new("application/json") } };
        prove(r, bytes);
        using var a = await _http.SendAsync(r, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        if (a.IsSuccessStatusCode)
        {
            try { return await a.Content.ReadFromJsonAsync<T>(Json, ct).ConfigureAwait(false) ?? throw new JsonException("Empty answer."); }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { throw new PanelException("answer", "This address does not answer like a NEXUS panel.", (int)a.StatusCode); }
        }
        PanelError? error = null;
        try { error = await a.Content.ReadFromJsonAsync<PanelError>(Json, ct).ConfigureAwait(false); } catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        // Something else than a panel, for example the error page of a web server in front of it.
        throw error?.Error is null ? new PanelException(a.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout ? "busy" : "answer", "This address does not answer like a NEXUS panel.", (int)a.StatusCode) : new PanelException(Short(error.Error), Short(error.Message ?? ""), (int)a.StatusCode);
    }

    /// <summary>Messages of a panel are shown, so they may neither be endless nor break the line.</summary>
    static string Short(string s) => new([.. s.Where(c => !char.IsControl(c)).Take(200)]);

    sealed record PanelError(string? Error, string? Message);
    public void Dispose() => _http.Dispose();
}
