using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Browser;
using Nexus.Engine.Firewall;
using Nexus.Engine.Security;
using Nexus.Infrastructure;

namespace Nexus.Service;

/// <summary>Keeps programs away from chosen countries and from networks that are known to be dangerous. Works on addresses, so it needs no Private DNS.</summary>
public sealed class AddressModule(NexusCore core, FirewallEngine firewall, SecurityModule security, IRepository repo, AppPaths paths, TimeProvider time, ILogger<AddressModule> log) : IServiceModule
{
    const string Kind = "addresses", Country = "Blocked country", Danger = "Dangerous address";
    readonly object _gate = new();
    AddressSettings _settings = new();
    IReadOnlyList<Cidr> _list = [];
    DateTimeOffset? _updated;
    DateTimeOffset _nextTry;
    string? _error, _listError;
    int _ranges, _busy;
    long _blocked;

    string Folder => Path.Combine(paths.Root, "lists");

    public void Register(IpcMethods m)
    {
        m.Read("addresses", Status);
        m.Act<AddressSettings>("addresses.save", async (s, ct) => { await Task.Run(() => Save(s), ct); return Status(); });
    }

    public Task StartAsync(CancellationToken ct)
    {
        if (repo.LoadAll<AddressSettings>(Kind).FirstOrDefault() is { } s && s.Validate() is null) _settings = s;
        core.DangerousBlocked = () => DangerousBlocked;
        firewall.Blocked += b =>
        {
            if (b.Reason is not (Country or Danger)) return;
            Interlocked.Increment(ref _blocked);
            if (b.Reason == Danger) security.Raise(AlertKind.DangerousAddress, b.RemoteAddress, b.Application is { } a ? Path.GetFileName(a) : "", TimeSpan.FromDays(1));
        };
        LoadList();
        // The filters need a moment, and the rest of NEXUS does not have to wait for them.
        if (Wanted(_settings)) _ = Task.Run(() => { try { lock (_gate) Apply(_settings); } catch (NexusException e) { _error = e.Message; log.LogError("Address filters are not active: {Reason}", e.Message); } }, ct);
        return Task.CompletedTask;
    }

    public bool DangerousBlocked => _settings.Dangerous && _list.Count > 0 && _error is null;

    static bool Wanted(AddressSettings s) => s.Dangerous || s.Rules.Any(r => r.Enabled);

    void LoadList()
    {
        if (!_settings.Dangerous) { _list = []; return; }
        try
        {
            _list = AddressList.Load(Folder);
            var file = Path.Combine(Folder, AddressList.Sources[0].File);
            _updated = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogWarning("The address list could not be read: {Reason}", e.Message); }
    }

    void Save(AddressSettings s)
    {
        if (s.Validate() is { } err) throw new NexusException(err);
        lock (_gate)
        {
            var old = _settings;
            _settings = s;
            if (s.Dangerous != old.Dangerous) LoadList();
            try { Apply(s); } catch (NexusException) { _settings = old; LoadList(); throw; }
            _error = null;
            repo.Upsert(Kind, "current", s);
            repo.AddAudit("Countries and addresses", $"{s.Rules.Where(r => r.Enabled).SelectMany(r => r.Countries).Distinct().Count()} countries, dangerous addresses {(s.Dangerous ? "on" : "off")}");
        }
        _nextTry = default;
        StartUpdate();
    }

    void Apply(AddressSettings s)
    {
        var blocks = new List<AddressBlock>();
        // Programs with the same countries share nothing in Windows, but the ranges are looked up only once.
        var known = new Dictionary<string, IReadOnlyList<AddressRange>>();
        GeoIp? geo = null;
        foreach (var g in s.Rules.Where(r => r.Enabled).GroupBy(r => r.ApplicationPath?.ToLowerInvariant()))
        {
            var codes = g.SelectMany(r => r.Countries).Distinct().Order(StringComparer.Ordinal).ToList();
            var key = string.Join(',', codes);
            if (!known.TryGetValue(key, out var ranges)) known[key] = ranges = (geo ??= GeoIp.Load()).Ranges(codes);
            if (ranges.Count > 0) blocks.Add(new(Country, g.First().ApplicationPath, ranges));
        }
        if (s.Dangerous && _list.Count > 0) blocks.Add(new(Danger, null, [.. _list.Select(c => c.Range)]));
        firewall.SetAddresses(blocks, s.Allowed);
        _ranges = blocks.Sum(b => b.Ranges.Count);
        _files = Files();
    }

    string _files = "";
    /// <summary>Windows can only filter a program whose file is there.</summary>
    string Files() => string.Concat(_settings.Rules.Select(r => r.ApplicationPath is null || File.Exists(r.ApplicationPath) ? '1' : '0'));
    DateTimeOffset _nextLook;

    public Task TickAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (now >= _nextLook && _settings.Rules.Count > 0)
        {
            _nextLook = now.AddSeconds(30);
            if (Files() != _files && _error is null) _ = Task.Run(() => { try { lock (_gate) Apply(_settings); } catch (NexusException e) { _error = e.Message; } }, ct);
        }
        if (_settings.Dangerous && now >= _nextTry) StartUpdate();
        return Task.CompletedTask;
    }

    /// <summary>The authors ask for at most one download a day.</summary>
    void StartUpdate()
    {
        var now = time.GetUtcNow();
        if (!_settings.Dangerous || _list.Count > 0 && now - _updated < TimeSpan.FromHours(25)) { _nextTry = now.AddHours(1); return; }
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        _nextTry = now.AddHours(1);
        _ = Task.Run(async () =>
        {
            try
            {
                using var http = security.Http();
                await AddressList.DownloadAsync(http, Folder, CancellationToken.None);
                lock (_gate) { LoadList(); Apply(_settings); }
                _listError = null;
            }
            catch (Exception e) when (e is HttpRequestException or IOException or NexusException or OperationCanceledException or UnauthorizedAccessException)
            {
                _listError = e is NexusException ? e.Message : "The list could not be downloaded. NEXUS tries again later.";
                log.LogWarning("Address list not updated: {Reason}", e.GetBaseException().Message);
            }
            finally { Volatile.Write(ref _busy, 0); }
        });
    }

    AddressStatus Status() => new() { Settings = _settings, Ranges = _ranges, ListEntries = _list.Count, ListUpdated = _updated, Error = _error ?? _listError, Blocked = Interlocked.Read(ref _blocked) };
}
