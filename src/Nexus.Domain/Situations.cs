namespace Nexus.Domain;

/// <summary>How much is blocked by public lists. Own: a selection that is none of the others. New values stand at the end.</summary>
public enum PrivacyLevel { Off, Basic, Balanced, Strict, Own, Aggressive }

/// <summary>The ready-made selections of blocklists, by their ids.</summary>
public static class PrivacyLevels
{
    public const string Threats = "threats", MoreThreats = "threats-more", Ads = "ads", MoreAds = "ads-more", AllAds = "ads-all", Popups = "popups", Windows = "windows";
    public static IReadOnlyList<string> Lists(PrivacyLevel level) => level switch
    {
        PrivacyLevel.Basic => [Threats],
        PrivacyLevel.Balanced => [Threats, Ads, Windows],
        PrivacyLevel.Strict => [MoreThreats, MoreAds, Windows],
        PrivacyLevel.Aggressive => [MoreThreats, AllAds, Popups, Windows],
        _ => [],
    };
    public static PrivacyLevel Of(IReadOnlyCollection<string> lists)
    {
        foreach (var l in new[] { PrivacyLevel.Off, PrivacyLevel.Basic, PrivacyLevel.Balanced, PrivacyLevel.Strict, PrivacyLevel.Aggressive })
            if (Lists(l).ToHashSet().SetEquals(lists)) return l;
        return PrivacyLevel.Own;
    }
}

public enum SituationKind { Home, Public, Game, Work, Own }
/// <summary>Why a mode is in force.</summary>
public enum SituationReason { None, Manual, Game, Time, Network }

/// <summary>
/// One set of choices for a situation. A choice that is null leaves things as they are. A mode never starts or stops a
/// tunnel or the speed engine and never changes the DNS of Windows: these cut connections and stay with the user.
/// </summary>
public sealed record Situation
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; init; }
    public SituationKind Kind { get; init; } = SituationKind.Own;

    public FirewallPolicy? Policy { get; init; }
    public PrivacyLevel? Privacy { get; init; }
    /// <summary>Other devices cannot open connections to this PC.</summary>
    public bool BlockIncoming { get; init; }
    /// <summary>Only messages about protection and limits appear.</summary>
    public bool Quiet { get; init; }
    /// <summary>Speed rules that work only during this mode.</summary>
    public IReadOnlyList<Guid> SpeedRules { get; init; } = [];

    /// <summary>Names of networks as Windows shows them.</summary>
    public IReadOnlyList<string> Networks { get; init; } = [];
    public bool OnPublicNetworks { get; init; }
    public bool WithGame { get; init; }
    public RuleSchedule? Schedule { get; init; }

    public bool StartsByItself => Networks.Count > 0 || OnPublicNetworks || WithGame || Schedule is not null;

    public string? Validate() =>
        string.IsNullOrWhiteSpace(Name) || Name.Length > 60 ? "The name of a mode must be 1-60 characters."
        : Policy is { } p && !Enum.IsDefined(p) || Privacy is { } l && (!Enum.IsDefined(l) || l == PrivacyLevel.Own) || !Enum.IsDefined(Kind) ? "The request is missing its data."
        : Networks.Count > 50 || SpeedRules.Count > 500 ? "Too many entries in this mode." : null;

    /// <summary>What a new installation starts with. Nothing of it happens before the user turns it on.</summary>
    public static IReadOnlyList<Situation> Standard { get; } =
    [
        new() { Id = new("6f1c2a10-0000-4000-8000-000000000001"), Name = "At home", Kind = SituationKind.Home },
        new() { Id = new("6f1c2a10-0000-4000-8000-000000000002"), Name = "Public place", Kind = SituationKind.Public, BlockIncoming = true, OnPublicNetworks = true },
        new() { Id = new("6f1c2a10-0000-4000-8000-000000000003"), Name = "Game", Kind = SituationKind.Game, Quiet = true, WithGame = true },
        new() { Id = new("6f1c2a10-0000-4000-8000-000000000004"), Name = "Work", Kind = SituationKind.Work },
    ];
}

public static class SituationArbiter
{
    /// <summary>What the user chose goes first, then a game, then the time, then the network. The first match in the list wins.</summary>
    public static (Situation? Mode, SituationReason Reason) Choose(IReadOnlyList<Situation> modes, bool automatic, Guid? manual, bool game, DateTime local, IReadOnlyList<(string Name, NetworkKind Kind)> networks)
    {
        if (manual is { } id && modes.FirstOrDefault(m => m.Id == id) is { } chosen) return (chosen, SituationReason.Manual);
        if (!automatic) return (null, SituationReason.None);
        if (game && modes.FirstOrDefault(m => m.WithGame) is { } g) return (g, SituationReason.Game);
        if (modes.FirstOrDefault(m => m.Schedule?.IsActive(local) == true) is { } t) return (t, SituationReason.Time);
        // The name of one network says more than that a network is public.
        if (modes.FirstOrDefault(m => m.Networks.Any(n => networks.Any(x => x.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))) is { } w) return (w, SituationReason.Network);
        if (networks.Any(n => n.Kind == NetworkKind.Public) && modes.FirstOrDefault(m => m.OnPublicNetworks) is { } p) return (p, SituationReason.Network);
        return (null, SituationReason.None);
    }
}

/// <summary>What was found about the network that this PC is in.</summary>
public sealed record Neighbour(string Address, string Mac);
public sealed record NetworkFacts(string Adapter, string Gateway, string GatewayMac, IReadOnlyList<string> FixedDns, IReadOnlyList<Neighbour> Neighbours);

/// <summary>
/// Compares two looks at the same network. It only judges what cannot be explained by joining another network: the caller
/// passes null for <paramref name="before"/> when the connection was interrupted in between.
/// </summary>
public static class NetworkWatch
{
    public static bool RouterChanged(NetworkFacts? before, NetworkFacts now) => before is not null && before.Adapter == now.Adapter && before.Gateway == now.Gateway && before.GatewayMac != now.GatewayMac;

    public static bool DnsChanged(NetworkFacts? before, NetworkFacts now) => before is not null && before.Adapter == now.Adapter && now.FixedDns.Count > 0 && !before.FixedDns.SequenceEqual(now.FixedDns);
}
