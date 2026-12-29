using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexus.Engine.Browser;

public enum RequestKind { Page, Frame, Style, Script, Image, Font, Media, Data, WebSocket, Ping, Other }

/// <summary>One request of the browser. It holds no query text, headers, cookies or content.</summary>
public sealed record BrowserRequest
{
    public required long Id { get; init; }
    public required DateTimeOffset At { get; init; }
    /// <summary>The site that was open in the tab.</summary>
    public required string Site { get; init; }
    public required string Host { get; init; }
    /// <summary>Full address without the part after "?".</summary>
    public required string Address { get; init; }
    /// <summary>The address had more after "?". It is dropped in the browser, because it often holds search terms or keys.</summary>
    public bool Shortened { get; init; }
    public required string Method { get; init; }
    public required RequestKind Kind { get; init; }
    public string? Ip { get; init; }
    public GeoInfo? Geo { get; init; }
    public string? Country => Geo?.Country;
    public string? Owner => Geo?.Owner;
    public SiteCategory Category { get; init; }
    /// <summary>Answered from the browser's own store, so nothing left the PC.</summary>
    public bool FromCache { get; init; }
    public int? Status { get; init; }
    public string? Error { get; init; }
    public double? DurationMs { get; init; }
    public bool ThirdParty { get; init; }
    public bool Encrypted { get; init; }
    /// <summary>Everyone on the way to the server could read this request.</summary>
    public bool Exposed => !Encrypted && !FromCache && Geo?.Local != true;
    /// <summary>For narrow columns. "http://" stays visible because it is the exception that matters.</summary>
    public string Short => Address.StartsWith("https://", StringComparison.Ordinal) ? Address[8..] : Address;
}

public sealed record SiteSummary(string Site, SiteCategory Category, int Requests, int ThirdParties, int Unencrypted, IReadOnlyList<CountryCount> Countries, DateTimeOffset LastSeen);
/// <param name="Country">Two-letter code; null when unknown.</param>
public sealed record CountryCount(string? Country, int Requests);

/// <summary>What the ad blocker in the browser says about itself. It names no sites.</summary>
public sealed record AdBlockerReport(bool On, int Rules, int Domains, long Blocked, double Updated, int Allowed, bool Busy, string? Error, string? Version);

/// <summary>The latest requests, kept in memory only. Closing NEXUS or turning the feature off forgets them.</summary>
public sealed class RequestLog(TimeProvider time, int capacity = 20_000)
{
    sealed record Batch([property: JsonPropertyName("items")] List<Item?>? Items, [property: JsonPropertyName("ads")] AdBlockerReport? Ads = null);
    /// <summary>Short names because a busy page sends hundreds of these.</summary>
    sealed record Item(double T, string? P, string? U, bool Q, string? M, string? K, string? I, bool C, int? S, string? E, double? D);
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { MaxDepth = 8 };

    readonly object _gate = new();
    readonly Queue<BrowserRequest> _items = new();
    long _next;
    volatile AdBlockerReport? _ads;

    /// <summary>Null until the extension reported. Extensions before the ad blocker never do.</summary>
    public AdBlockerReport? Ads => _ads;

    /// <summary>Grows with every change, so that readers can skip work.</summary>
    public long Version { get { lock (_gate) return _next; } }
    public int Count { get { lock (_gate) return _items.Count; } }

    /// <summary>Takes one message of the browser extension. Entries that make no sense are skipped.</summary>
    public int Add(ReadOnlySpan<byte> json)
    {
        if (JsonSerializer.Deserialize<Batch>(json, Json) is not { Items: { } items } batch) return 0;
        if (batch.Ads is { } a) _ads = a with { Error = a.Error is { Length: > 0 } e ? e[..Math.Min(e.Length, 200)] : null };
        var now = time.GetUtcNow();
        var add = new List<BrowserRequest>(items.Count);
        foreach (var i in items.Take(5000)) if (i is not null && Convert(i, now) is { } r) add.Add(r);
        lock (_gate)
        {
            foreach (var r in add) _items.Enqueue(r with { Id = ++_next });
            while (_items.Count > capacity) _items.Dequeue();
        }
        return add.Count;
    }

    BrowserRequest? Convert(Item i, DateTimeOffset now)
    {
        if (i.U is not { Length: > 0 and <= 4096 } || !Uri.TryCreate(i.U, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https" or "ws" or "wss") || u.Host.Length == 0) return null;
        // The extension already removes these. Doing it again here means a changed extension cannot make NEXUS keep them.
        string port = u.IsDefaultPort ? "" : ":" + u.Port;
        var path = u.AbsolutePath;
        var page = i.P is { Length: > 0 and <= 255 } p && Uri.CheckHostName(p.Trim('[', ']')) != UriHostNameType.Unknown ? p : u.Host;
        // The browser's clock is this PC's clock; anything else is a broken message.
        var at = i.T is > 0 and < 253402300799000 && Math.Abs((DateTimeOffset.FromUnixTimeMilliseconds((long)i.T) - now).TotalMinutes) < 60 ? DateTimeOffset.FromUnixTimeMilliseconds((long)i.T) : now;
        string site = Sites.Of(page), host = u.Host.ToLowerInvariant();
        var where = i.C ? null : GeoIp.Default.Find(i.I);
        return new BrowserRequest
        {
            Id = 0, At = at, Site = site, Host = host, Address = $"{u.Scheme}://{host}{port}{(path.Length > 1000 ? path[..1000] + "…" : path)}", Shortened = i.Q || u.Query.Length > 0,
            Method = i.M is { Length: > 0 and <= 16 } m && m.All(char.IsAsciiLetter) ? m.ToUpperInvariant() : "GET",
            Kind = i.K switch
            {
                "main_frame" => RequestKind.Page, "sub_frame" => RequestKind.Frame, "stylesheet" => RequestKind.Style, "script" => RequestKind.Script, "image" => RequestKind.Image, "font" => RequestKind.Font,
                "media" => RequestKind.Media, "xmlhttprequest" => RequestKind.Data, "websocket" => RequestKind.WebSocket, "ping" or "csp_report" => RequestKind.Ping, _ => RequestKind.Other,
            },
            Ip = where is null ? null : i.I!.Trim('[', ']'), Geo = where, Category = Sites.Category(host), FromCache = i.C,
            Status = i.S is >= 100 and < 1000 ? i.S : null, Error = i.E is { Length: > 0 } e ? e[..Math.Min(e.Length, 80)] : null, DurationMs = i.D is >= 0 and < 86_400_000 ? i.D : null,
            ThirdParty = Sites.Of(host) != site, Encrypted = u.Scheme is "https" or "wss",
        };
    }

    /// <summary>Newest first. A null site means all sites.</summary>
    public List<BrowserRequest> Latest(string? site, Func<BrowserRequest, bool>? match = null, int limit = int.MaxValue)
    {
        BrowserRequest[] all;
        lock (_gate) all = [.. _items];
        // Requests are reported when they end, but people look for them by the time they began.
        return [.. all.Where(r => (site is null || r.Site == site) && (match is null || match(r))).OrderByDescending(r => r.At).ThenByDescending(r => r.Id).Take(limit)];
    }

    /// <summary>Sites by the time they were last used.</summary>
    public List<SiteSummary> BySite()
    {
        BrowserRequest[] all;
        lock (_gate) all = [.. _items];
        return [.. all.GroupBy(r => r.Site).Select(g => new SiteSummary(g.Key, Sites.Category(g.Key), g.Count(), g.Where(r => r.ThirdParty).Select(r => Sites.Of(r.Host)).Distinct().Count(), g.Count(r => r.Exposed), Countries(g), g.Max(r => r.At))).OrderByDescending(s => s.LastSeen)];
    }

    /// <summary>Only requests that really went to a server on the internet are counted.</summary>
    public static IReadOnlyList<CountryCount> Countries(IEnumerable<BrowserRequest> items) =>
        [.. items.Where(r => r.Geo is { Local: false }).GroupBy(r => r.Country).Select(g => new CountryCount(g.Key, g.Count())).OrderByDescending(c => c.Requests).ThenBy(c => c.Country, StringComparer.Ordinal)];

    public void Clear() { lock (_gate) { _items.Clear(); _next++; } }
    public void ForgetAds() => _ads = null;
}
