using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Markup;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.App;

/// <summary>English text is the key; Arabic comes from ar.json. Missing entries fall back to English.</summary>
public static class Loc
{
    static readonly Lazy<Dictionary<string, string>> Arabic = new(() =>
    {
        using var s = typeof(Loc).Assembly.GetManifestResourceStream("ar.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(s)!;
    });
    public static bool IsArabic { get; set; }
    /// <summary>Service messages with values in them are matched by their template, e.g. "{0} is reachable again".</summary>
    static readonly Lazy<(Regex Pattern, string Arabic)[]> Templates = new(() => [.. Arabic.Value.Where(p => p.Key.Contains("{0}", StringComparison.Ordinal)).OrderByDescending(p => p.Key.Length)
        .Select(p => (new Regex("^" + Regex.Replace(Regex.Escape(p.Key), @"\\\{\d\}", "(.+?)") + "$", RegexOptions.CultureInvariant | RegexOptions.Singleline), p.Value))]);

    public static string T(string text)
    {
        if (!IsArabic) return text;
        if (Arabic.Value.TryGetValue(text, out var v)) return v;
        foreach (var (pattern, arabic) in Templates.Value)
            if (pattern.Match(text) is { Success: true } m) return Regex.Replace(arabic, @"\{(\d)\}", x => m.Groups[int.Parse(x.Groups[1].Value) + 1].Value);
        return text;
    }

    /// <summary>Readable name of an enum value in the current language.</summary>
    public static string Name(Enum e) => T((e, e.ToString()) switch
    {
        (DnsOutcome.NxDomain, _) or (FailureCause.DomainNotFound, _) => "Domain not found",
        (DnsOutcome.Sinkhole, _) => "False answer",
        (FirewallPolicy.AllowByDefault, _) => "Allowed apart from blocked items",
        (ProfileKind.WireGuard, _) => "WireGuard",
        (ProfileKind.Socks5, _) => "SOCKS5 proxy",
        (ProfileKind.HttpProxy, _) => "HTTPS proxy",
        (TunnelNature.None, _) => "No tunnel",
        (TunnelNature.LocalInterception, _) => "Local routing on this PC (not a VPN)",
        (TunnelNature.ExternalWireGuard, _) => "External WireGuard VPN",
        (FailureCause.None, _) => "No problem",
        (FailureCause.IpBlockedOrUnroutable, _) => "IP blocked or no route",
        (FailureCause.TlsNameFiltering, _) => "Site name filtered (SNI)",
        (FailureCause.CertificateMismatch, _) => "Wrong certificate",
        (ResolverKind.DnsOverHttps, _) => "DNS over HTTPS",
        (ResolverKind.DnsOverTls, _) => "DNS over TLS",
        (ResolverKind.Plain, _) => "Not encrypted",
        (PrivacyMode.MaximumPrivacy, _) => "Maximum Privacy",
        (FeatureState.NeedsSetup, _) => "Needs setup",
        (FeatureState.Attention, _) => "Needs attention",
        (FeatureState.Active, _) => "Running",
        (FeatureState.Error, _) => "Not working",
        (TrafficTarget.Device, _) => "This PC",
        (TrafficTarget.Application, _) => "Program",
        (TrafficPriority.Low, _) => "Low priority",
        (TrafficPriority.Normal, _) => "Normal priority",
        (TrafficPriority.High, _) => "High priority",
        (GameSource.KnownList, _) => "Known game",
        (GameSource.Manual, _) => "Added by you",
        (GameSource.Epic, _) => "Epic Games",
        (GamingProfile.Streaming, _) => "Gaming and streaming",
        (GamingProfile.Downloads, _) => "Gaming and downloads",
        (GamingProfile.Cloud, _) => "Cloud gaming",
        (RouteCase.DirectQos, _) => "Direct with QoS",
        (RouteCase.Vpn, _) => "VPN without QoS",
        (RouteCase.VpnQos, _) => "VPN with QoS",
        (QuotaDirection.Both, _) => "Download and upload",
        (QuotaAction.Notify, _) => "Only tell me",
        (QuotaAction.Slow, _) => "Slow down",
        (QuotaAction.Block, _) => "Block internet",
        (_, var n) => Regex.Replace(Regex.Replace(n, "(?<=[a-z])(?=[A-Z])", " "), "(?<= )[A-Z](?=[a-z])", m => m.Value.ToLowerInvariant()).Replace("Dns", "DNS").Replace("Tls ", "TLS ").Replace("Http ", "HTTP ").Replace(" dns", " DNS"),
    });
    public static IReadOnlyDictionary<string, string> ArabicTable => Arabic.Value;
}

/// <summary>Left-to-right text such as paths and speeds still starts under its column header in the Arabic layout.</summary>
[MarkupExtensionReturnType(typeof(System.Windows.TextAlignment))]
public sealed class LtrStartExtension : MarkupExtension
{
    public override object ProvideValue(IServiceProvider sp) => Loc.IsArabic ? System.Windows.TextAlignment.Right : System.Windows.TextAlignment.Left;
}

[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension(string text) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider sp) => Loc.T(text);
}
