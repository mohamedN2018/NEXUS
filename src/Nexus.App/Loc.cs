using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Markup;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Browser;

namespace Nexus.App;

/// <summary>A language of the interface. Culture gives the names of days, months and countries.</summary>
public sealed record Language(string Code, string Name, string Culture, bool Rtl = false)
{
    public static readonly Language English = new("en", "English", "en-US");
    /// <summary>In the order of the list: the two that the author writes, then the others by their own name.</summary>
    public static readonly IReadOnlyList<Language> All =
    [
        English, new("ar", "العربية", "ar-EG", true),
        new("id", "Bahasa Indonesia", "id-ID"), new("de", "Deutsch", "de-DE"), new("es", "Español", "es-ES"), new("fr", "Français", "fr-FR"), new("it", "Italiano", "it-IT"), new("nl", "Nederlands", "nl-NL"), new("pl", "Polski", "pl-PL"),
        new("pt", "Português (Brasil)", "pt-BR"), new("vi", "Tiếng Việt", "vi-VN"), new("tr", "Türkçe", "tr-TR"), new("ru", "Русский", "ru-RU"), new("uk", "Українська", "uk-UA"), new("ur", "اردو", "ur-PK", true), new("fa", "فارسی", "fa-IR", true),
        new("hi", "हिन्दी", "hi-IN"), new("ko", "한국어", "ko-KR"), new("ja", "日本語", "ja-JP"), new("zh", "简体中文", "zh-CN"),
    ];
    public static Language Of(string? code) => All.FirstOrDefault(l => l.Code == code) ?? English;
    /// <summary>The language of Windows, when there is a translation.</summary>
    public static Language OfWindows => Of(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
    public override string ToString() => Name;
}

/// <summary>English text is the key. Arabic comes from ar.json, every other language from its file in Assets/lang. Missing entries fall back to English.</summary>
public static class Loc
{
    /// <summary>The texts of one language, and the explanations by "part/name/number". Arabic explanations stand in guide.json.</summary>
    public sealed record Texts(Dictionary<string, string> Ui, Dictionary<string, string> Guide)
    {
        /// <summary>Service messages with values in them are matched by their template, e.g. "{0} is reachable again".</summary>
        public Lazy<(Regex Pattern, string Text)[]> Templates { get; } = new(() => [.. Ui.Where(p => p.Key.Contains("{0}", StringComparison.Ordinal)).OrderByDescending(p => p.Key.Length)
            .Select(p => (new Regex("^" + Regex.Replace(Regex.Escape(p.Key), @"\\\{\d\}", "(.+?)") + "$", RegexOptions.CultureInvariant | RegexOptions.Singleline), p.Value))]);
    }
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Texts> Loaded = [];
    public static Texts Of(Language l) => Loaded.GetOrAdd(l.Code, code =>
    {
        if (code == "en") return new([], []);
        using var s = typeof(Loc).Assembly.GetManifestResourceStream(code + ".json")!;
        return code == "ar" ? new(JsonSerializer.Deserialize<Dictionary<string, string>>(s)!, []) : JsonSerializer.Deserialize<Texts>(s, LowerCase)!;
    });
    static readonly JsonSerializerOptions LowerCase = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static Language Language { get; set; } = Language.English;
    static bool English => Language == Language.English;
    /// <summary>The window is built from right to left.</summary>
    public static bool Rtl => Language.Rtl;
    public static CultureInfo Culture => Cultures.GetOrAdd(Language.Culture, name =>
    {
        var c = new CultureInfo(name, false);
        c.DateTimeFormat.Calendar = new GregorianCalendar(); // Persian names its own calendar, but every date here is of this one.
        return c;
    });
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, CultureInfo> Cultures = [];
    /// <summary>Country by its code, in this language.</summary>
    public static string Country(string code)
    {
        if (Language.Code is "en" or "ar") return GeoIp.Name(code, Language.Code == "ar");
        var before = CultureInfo.CurrentUICulture;
        try { CultureInfo.CurrentUICulture = Culture; return new RegionInfo(code).DisplayName; } // Windows translates it into the language of this thread.
        catch (ArgumentException) { return GeoIp.Name(code, false); }
        finally { CultureInfo.CurrentUICulture = before; }
    }
    public static string T(string text)
    {
        if (English) return text;
        var all = Of(Language);
        if (all.Ui.TryGetValue(text, out var v)) return v;
        foreach (var (pattern, other) in all.Templates.Value)
            if (pattern.Match(text) is { Success: true } m) return Regex.Replace(other, @"\{(\d)\}", x => m.Groups[int.Parse(x.Groups[1].Value) + 1].Value);
        return text;
    }

    /// <summary>A text, or data such as "Ollama (11434)". Data keeps its left-to-right order inside the Arabic layout.</summary>
    public static string Data(string text) => T(text) is var t && Rtl && t == text && text.Length > 0 && char.IsAscii(text[0]) ? "\u200E" + text + "\u200E" : t;

    public const char LeftToRight = '\u200E';
    /// <summary>A number with a Latin unit keeps its order inside an Arabic sentence: "231 KB", not "KB 231".</summary>
    public static string Ltr(string text) => Rtl ? LeftToRight + text + LeftToRight : text;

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
        (TrafficPriority.Critical, _) => "Critical priority",
        (ActivityZone.All, _) => "All",
        (ActivityZone.Internet, _) => "Internet",
        (ActivityZone.Local, _) => "Local network",
        (ActivityZone.Rules, _) => "With rules",
        (ActivityZone.Idle, _) => "Offline",
        (GameSource.KnownList, _) => "Known game",
        (GameSource.Manual, _) => "Added by you",
        (GameSource.Epic, _) => "Epic Games",
        (GamingProfile.Streaming, _) => "Gaming and streaming",
        (GamingProfile.Downloads, _) => "Gaming and downloads",
        (GamingProfile.Cloud, _) => "Cloud gaming",
        (RouteCase.DirectQos, _) => "Direct with QoS",
        (RouteCase.Vpn, _) => "VPN without QoS",
        (RouteCase.VpnQos, _) => "VPN with QoS",
        (CheckArea.Dns, _) => "DNS",
        (CheckArea.Vpn, _) => "VPN",
        (CheckLevel.Info, _) => "For your information",
        (Party.InternetProvider, _) => "Your internet provider",
        (Party.VpnOperator, _) => "The operator of your tunnel",
        (Party.DnsProvider, _) => "Your DNS provider",
        (Party.Website, _) => "The websites you visit",
        (Party.LocalNetwork, _) => "The local network and its administrator",
        (Seen.Yes, _) => "Sees it",
        (Seen.Partly, _) => "Sees a part",
        (Seen.No, _) => "Does not see it",
        (AlertKind.Impostor, _) => "Has the name of a Windows program but is stored elsewhere",
        (AlertKind.BrokenSignature, _) => "The file was changed after its maker signed it",
        (AlertKind.HiddenExtension, _) => "The file name pretends to be a document",
        (AlertKind.RunsFromTemp, _) => "An unsigned program from a temporary folder goes online",
        (AlertKind.UnsignedDownload, _) => "An unsigned program from Downloads goes online",
        (AlertKind.ManyTargets, _) => "Contacts many devices on administration ports",
        (AlertKind.DangerousSite, _) => "A site from the list of dangerous sites was asked for and blocked",
        (AlertKind.ChangedProgram, _) => "The file of an allowed program is another one now",
        (AlertKind.NewDevice, _) => "A device that was never seen in your network before",
        (AlertKind.RouterChanged, _) => "Another device answers as your router. If you did not replace the router, use no passwords in this network",
        (AlertKind.DnsChanged, _) => "A program entered another DNS server in Windows. If it was not you, set it back to automatic",
        (AlertKind.NewPort, _) => "Accepts connections from others in a public network",
        (AlertKind.DangerousAddress, _) => "A program wanted to reach an address from the list of dangerous networks and was stopped",
        (FirewallPolicy.Ask, _) => "Ask about new programs",
        (FirewallPolicy.AllowlistOnly, _) => "Only programs on the list",
        (PrivacyLevel.Own, _) => "Your own selection",
        (SituationReason.Manual, _) => "Chosen by you",
        (SituationReason.Game, _) => "Because a game runs",
        (SituationReason.Time, _) => "Because of the time",
        (SituationReason.Network, _) => "Because of the network",
        (NetworkCondition.Unknown, _) => "Not enough data",
        (NetworkCondition.Good, _) => "Everything flows",
        (NetworkCondition.Busy, _) => "In heavy use",
        (NetworkCondition.LocalProblem, _) => "Weak connection to the router",
        (NetworkCondition.OutsideProblem, _) => "Delay outside this PC",
        (ActionState.Active, _) => "In force",
        (ActionState.NoGain, _) => "Undone, no gain",
        (NetworkKind.Domain, _) => "Company network",
        (QuotaDirection.Both, _) => "Download and upload",
        (QuotaAction.Notify, _) => "Only tell me",
        (QuotaAction.Slow, _) => "Slow down",
        (QuotaAction.Block, _) => "Block internet",
        (_, var n) => Regex.Replace(Regex.Replace(n, "(?<=[a-z])(?=[A-Z])", " "), "(?<= )[A-Z](?=[a-z])", m => m.Value.ToLowerInvariant()).Replace("Dns", "DNS").Replace("Tls ", "TLS ").Replace("Http ", "HTTP ").Replace(" dns", " DNS"),
    });
}

/// <summary>Left-to-right text such as paths and speeds still starts under its column header in the Arabic layout.</summary>
[MarkupExtensionReturnType(typeof(System.Windows.TextAlignment))]
public sealed class LtrStartExtension : MarkupExtension
{
    public override object ProvideValue(IServiceProvider sp) => Loc.Rtl ? System.Windows.TextAlignment.Right : System.Windows.TextAlignment.Left;
}

[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension(string text) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider sp) => Loc.T(text);
}
