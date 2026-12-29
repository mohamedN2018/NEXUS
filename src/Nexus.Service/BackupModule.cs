using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.Service;

/// <summary>What is in a settings file. No tunnels, keys, passwords, history or alerts: they never leave this PC this way.</summary>
public sealed record SettingsFile
{
    public const int Current = 1;
    [JsonPropertyName("nexusSettings")] public required int Format { get; init; }
    public required string Version { get; init; }
    public required DateTimeOffset At { get; init; }
    public NexusSettings? Settings { get; init; }
    public IReadOnlyList<FirewallRule>? Rules { get; init; }
    public IReadOnlyList<TrafficPolicy>? SpeedRules { get; init; }
    public IReadOnlyList<QuotaPolicy>? Allowances { get; init; }
    public BlocklistSettings? Blocklists { get; init; }
    public AddressSettings? Addresses { get; init; }
    public SituationSettings? Modes { get; init; }
    public GamingSettings? Gaming { get; init; }
    public IReadOnlyList<GameChoice>? Games { get; init; }
    public IntelligenceSettings? Automation { get; init; }
    public IReadOnlyList<AddSiteRequest>? Sites { get; init; }
}

/// <summary>Writes the settings into one file and reads them back. Reading uses the same commands as the window, with all their checks.</summary>
public sealed class BackupModule(NexusCore core, IRepository repo, TimeProvider time, ILogger<BackupModule> log) : IServiceModule
{
    IpcMethods? _all;
    static readonly JsonSerializerOptions Readable = new(IpcProtocol.Json) { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public void Register(IpcMethods m)
    {
        _all = m;
        m.Read("settings.export", () => JsonSerializer.Serialize(Collect(), Readable));
        m.Act<ImportRequest>("settings.import", async (r, ct) => await ImportAsync(r, ct));
    }

    internal SettingsFile Collect() => new()
    {
        Format = SettingsFile.Current, Version = typeof(BackupModule).Assembly.GetName().Version!.ToString(3), At = time.GetUtcNow(),
        // The mode needs a tunnel or changes the DNS of Windows, and the profile belongs to a key: both stay out.
        Settings = core.Settings with { Mode = PrivacyMode.Standard, ActiveProfileId = null, DriverConsent = false, TrafficControl = false, VpnOnlyApps = [], RequireElevationForChanges = false },
        Rules = [.. core.Rules.Where(r => r.ExpiresAt is null)],
        SpeedRules = [.. repo.LoadAll<TrafficPolicy>("traffic").Where(p => p.ExpiresAt is null)], Allowances = repo.LoadAll<QuotaPolicy>("quota"),
        Blocklists = repo.LoadAll<BlocklistSettings>("blocklist").FirstOrDefault(), Addresses = repo.LoadAll<AddressSettings>("addresses").FirstOrDefault(),
        Modes = repo.LoadAll<SituationSettings>("situations").FirstOrDefault() is { } s ? s with { Manual = null, Automatic = false } : null,
        Gaming = repo.LoadAll<GamingSettings>("gaming").FirstOrDefault(), Games = repo.LoadAll<GameChoice>("game"), Automation = repo.LoadAll<IntelligenceSettings>("intelligence").FirstOrDefault(),
        Sites = [.. core.Sites.Sites.Select(x => new AddSiteRequest(x.Host, x.IntervalSeconds))],
    };

    async Task<ImportReport> ImportAsync(ImportRequest r, CancellationToken ct)
    {
        const string wrong = "This is not a settings file of NEXUS.";
        SettingsFile f;
        try { f = JsonSerializer.Deserialize<SettingsFile>(r.Text, IpcProtocol.Json) ?? throw new NexusException(wrong); }
        catch (JsonException) { throw new NexusException(wrong); }
        if (f.Format > SettingsFile.Current) throw new NexusException("This file is from a newer version of NEXUS.");
        if (f.Format < 1) throw new NexusException(wrong);

        var parts = new List<ImportPart>();
        var failed = new List<string>();
        void Part(string name, int count) { if (count > 0) parts.Add(new(name, count)); }
        Part("General settings", f.Settings is null ? 0 : 1); Part("Firewall rules", f.Rules?.Count ?? 0); Part("Allowed programs", f.Settings?.AllowedApps.Count ?? 0); Part("Speed rules", f.SpeedRules?.Count ?? 0); Part("Data allowances", f.Allowances?.Count ?? 0);
        Part("Blocklists", f.Blocklists?.Lists.Count ?? 0); Part("Blocked countries", f.Addresses?.Rules.SelectMany(x => x.Countries).Distinct().Count() ?? 0); Part("Modes", f.Modes?.Modes.Count ?? 0); Part("Games", f.Games?.Count ?? 0); Part("Websites", f.Sites?.Count ?? 0);
        if (parts.Count == 0) throw new NexusException(wrong);
        if (!r.Apply) return new(f.Version, f.At, parts, []);

        async Task Do(string method, object? body, string what)
        {
            try { await _all!.All[method].Run(body is null ? null : JsonSerializer.SerializeToElement(body, body.GetType(), IpcProtocol.Json), ct); }
            catch (Exception e) when (e is NexusException or JsonException) { failed.Add($"{what}: {e.Message}"); }
        }
        if (f.Settings is { } s)
        {
            var now = core.Settings;
            await Do("settings.save", s with { ActiveProfileId = now.ActiveProfileId, DriverConsent = now.DriverConsent, RequireElevationForChanges = now.RequireElevationForChanges, KillSwitch = now.KillSwitch }, "General settings");
        }
        foreach (var x in f.Rules ?? []) await Do("rule.save", x, x.Name);
        foreach (var x in f.SpeedRules ?? []) await Do("traffic.save", x, x.Name);
        foreach (var x in f.Allowances ?? []) await Do("quota.save", x, x.Name);
        if (f.Blocklists is not null) await Do("security.lists", f.Blocklists, "Blocklists");
        if (f.Addresses is not null) await Do("addresses.save", f.Addresses, "Blocked countries");
        if (f.Modes is not null) await Do("situations.save", f.Modes with { Automatic = false }, "Modes");
        if (f.Gaming is not null) await Do("gaming.settings", f.Gaming, "Games");
        foreach (var x in f.Games ?? []) await Do("gaming.choice", x, x.Name ?? x.Path);
        if (f.Automation is not null) await Do("intelligence.settings", f.Automation, "Automation");
        foreach (var x in f.Sites ?? []) await Do("site.add", x, x.Host);
        if (f.Settings is { } p)
        {
            foreach (var app in p.AllowedApps.Where(File.Exists)) await Do("firewall.allow", new AllowRequest(app, true), Path.GetFileName(app));
            // Last, so that everything that is allowed is allowed already.
            if (p.FirewallPolicy != core.Settings.FirewallPolicy) await Do("firewall.policy", new PolicyRequest(p.FirewallPolicy), "Firewall policy");
        }
        repo.AddAudit("Settings file", $"read: {parts.Sum(x => x.Count)} entries, {failed.Count} failed");
        log.LogInformation("A settings file was read: {Failed} entries failed", failed.Count);
        return new(f.Version, f.At, parts, [.. failed.Take(50)]);
    }
}
