using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Infrastructure;

namespace Nexus.Service;

/// <summary>Where new versions come from. Another place is only for tests on this PC itself, and what it offers needs the same signature.</summary>
public sealed record UpdateFeed(string? Test)
{
    public static UpdateFeed From(string? option) => new(Uri.TryCreate(option, UriKind.Absolute, out var u) && u is { Scheme: "http", IsLoopback: true } ? option!.TrimEnd('/') : null);
    public Uri Latest => new(Test is null ? "https://api.github.com/repos/mohamedN2018/NEXUS/releases/latest" : Test + "/latest");
    public Uri File(string version, string name) => new($"{Test ?? "https://github.com/mohamedN2018/NEXUS/releases"}/download/v{version}/{name}");
}

/// <summary>
/// Asks GitHub once a day whether there is a newer NEXUS, if the user turned that on. The question holds nothing about this PC.
/// It installs a new version when the user says so, or by itself if that is turned on as well: only a setup program whose
/// size and hash the publisher signed, and only a newer version than this one.
/// </summary>
public sealed class UpdateModule(NexusCore core, SecurityModule security, INotifier notifier, AppPaths paths, ServiceIdentity identity, UpdateFeed feed, TimeProvider time, ILogger<UpdateModule> log) : IServiceModule
{
    const string NotSigned = "The new version is not signed by the publisher of NEXUS, so it was not installed.";
    static readonly TimeSpan Every = TimeSpan.FromDays(1), Again = TimeSpan.FromHours(3);
    static readonly string Current = typeof(UpdateModule).Assembly.GetName().Version!.ToString(3);
    volatile string? _new, _tried;
    volatile UpdateProgress? _progress;
    readonly DateTimeOffset _started = time.GetUtcNow();
    DateTimeOffset _next = time.GetUtcNow().AddMinutes(2);
    int _working, _installing;

    /// <param name="Sessions">Where a window was open. It opens again there.</param>
    sealed record Marker(string From, string To, bool Show, int[] Sessions);
    string Folder => Path.Combine(paths.Root, "update");
    string MarkerFile => Path.Combine(paths.Root, "update.json");

    public void Register(IpcMethods m)
    {
        // A person asks here, so the switch does not matter.
        m.Act("update.check", async ct => new UpdateStatus(Current, await AskAsync(ct)));
        m.Act("update.install", async ct => { await BeginAsync(true, ct); return null; });
    }

    public Task StartAsync(CancellationToken ct)
    {
        core.NewVersion = () => _new;
        core.Update = () => _progress;
        try { Finish(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { log.LogWarning("The last update could not be finished: {Reason}", e.Message); }
        return Task.CompletedTask;
    }

    public Task TickAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (core.Settings is { CheckUpdates: true, InstallUpdates: true } && _new is { } v && v != _tried && now - _started > TimeSpan.FromMinutes(10) && Quiet(now.LocalDateTime)) { _tried = v; _ = Task.Run(async () => { try { await BeginAsync(false, CancellationToken.None); } catch (NexusException e) { log.LogInformation("Not updated: {Reason}", e.Message); } }, CancellationToken.None); }
        if (!core.Settings.CheckUpdates || now < _next || Interlocked.Exchange(ref _working, 1) == 1) return Task.CompletedTask;
        _next = now + Every;
        _ = Task.Run(async () =>
        {
            var before = _new;
            try { if (await AskAsync(CancellationToken.None) is { } v && v != before) notifier.Publish(NotificationKind.Automation, "A new version of NEXUS is available", v); }
            catch (NexusException) { _next = now + Again; }
            finally { Volatile.Write(ref _working, 0); }
        }, CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <summary>An update by itself must not cut anything: no game, and connections through the packet engine only at night.</summary>
    bool Quiet(DateTime local) => core.RunningGame?.Invoke() is null && (!core.CarriesTraffic || local.Hour is >= 3 and < 6);

    HttpClient Http()
    {
        // The test feed lies on this PC, so names and routes do not matter there.
        var http = feed.Test is null ? security.Http() : new HttpClient(new SocketsHttpHandler { UseProxy = false });
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NEXUS"); // GitHub refuses a question without any name.
        return http;
    }

    async Task<string?> AskAsync(CancellationToken ct)
    {
        const string failed = "GitHub could not be asked for a new version. Try again later.";
        try
        {
            using var http = Http();
            http.Timeout = TimeSpan.FromSeconds(20);
            http.MaxResponseContentBufferSize = 1 << 20;
            using var r = await http.GetAsync(feed.Latest, ct).ConfigureAwait(false);
            if (r.StatusCode == HttpStatusCode.NotFound) throw new NexusException("No published version was found.");
            r.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await r.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
            var tag = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            _new = Release.Newer(tag, Current);
            core.PushSnapshot();
            return _new;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or InvalidOperationException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            log.LogInformation("No answer about new versions: {Reason}", e.GetBaseException().Message);
            throw new NexusException(failed, e);
        }
    }

    async Task BeginAsync(bool asked, CancellationToken ct)
    {
        // The setup program replaces an installation. The portable copy has none, and a test copy must not touch the real one.
        if (!identity.Elevated || !AppContext.BaseDirectory.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + "\\", StringComparison.OrdinalIgnoreCase) || !ServiceInstaller.Exists) throw new NexusException("Only an installed NEXUS can update itself. Download the new version from its page.");
        if (core.RunningGame?.Invoke() is not null) throw new NexusException(NexusCore.GameRuns);
        if (Interlocked.Exchange(ref _installing, 1) == 1) return; // It is on its way already.
        try
        {
            var version = _new ?? await AskAsync(ct) ?? throw new NexusException("You have the newest version.");
            Report(new(UpdateStage.Downloading, version, 0));
            _ = Task.Run(() => InstallAsync(version, asked), CancellationToken.None);
        }
        catch { Volatile.Write(ref _installing, 0); throw; }
    }

    void Report(UpdateProgress p) { _progress = p; core.PushSnapshot(); }

    async Task InstallAsync(string version, bool asked)
    {
        try
        {
            using var http = Http();
            http.Timeout = Timeout.InfiniteTimeSpan; // Each piece has its own.
            if (Directory.Exists(Folder)) Directory.Delete(Folder, true);
            Directory.CreateDirectory(Folder);
            using var small = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var signed = await http.GetByteArrayAsync(feed.File(version, UpdateManifest.FileName), small.Token).ConfigureAwait(false);
            if (UpdateManifest.Read(signed) is not { } m || m.Version != version) throw new NexusException(NotSigned);
            string setup = Path.Combine(Folder, UpdateManifest.SetupName);
            await DownloadAsync(http, feed.File(version, m.File), setup, m.Size, n => { int pct = (int)(n * 100 / m.Size); if (_progress?.Percent != pct) Report(new(UpdateStage.Downloading, version, pct)); }).ConfigureAwait(false);
            Report(new(UpdateStage.Checking, version, 100));
            // The file stays open, so that nobody can exchange it between the check and the start.
            await using var hold = new FileStream(setup, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (hold.Length != m.Size || !Convert.ToHexString(await SHA256.HashDataAsync(hold).ConfigureAwait(false)).Equals(m.Sha256, StringComparison.OrdinalIgnoreCase)) throw new NexusException(NotSigned);
            if (core.RunningGame?.Invoke() is not null) throw new NexusException(NexusCore.GameRuns);
            await StartSetupAsync(setup, version, asked).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromMinutes(3)).ConfigureAwait(false); // The setup program ends this service long before.
            throw new NexusException("The setup program did not start. Download the new version from its page.");
        }
        catch (Exception e) when (e is NexusException or HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or CryptographicException)
        {
            log.LogWarning("Update to {Version} failed: {Reason}", version, e.GetBaseException().Message);
            try { File.Delete(MarkerFile); } catch (IOException) { }
            Report(new(UpdateStage.Failed, version, 0, e is NexusException ? e.Message : "The new version could not be downloaded. Try again later."));
            Volatile.Write(ref _installing, 0);
        }
    }

    /// <summary>Goes on where a broken connection stopped. A line that delivers nothing for a while counts as broken.</summary>
    internal static async Task DownloadAsync(HttpClient http, Uri from, string file, long size, Action<long> progress, int tries = 12, int pauseMs = 3000, int silenceMs = 30_000)
    {
        await using var to = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
        var buffer = new byte[128 * 1024];
        for (int i = 1; ; i++)
        {
            try
            {
                using var silence = new CancellationTokenSource(silenceMs);
                using var q = new HttpRequestMessage(HttpMethod.Get, from);
                if (to.Length > 0) q.Headers.Range = new(to.Length, null);
                using var r = await http.SendAsync(q, HttpCompletionOption.ResponseHeadersRead, silence.Token).ConfigureAwait(false);
                r.EnsureSuccessStatusCode();
                if (r.StatusCode != HttpStatusCode.PartialContent || r.Content.Headers.ContentRange?.From != to.Length) to.SetLength(0);
                to.Position = to.Length;
                await using var s = await r.Content.ReadAsStreamAsync(silence.Token).ConfigureAwait(false);
                int n;
                while ((n = await s.ReadAsync(buffer, silence.Token).ConfigureAwait(false)) > 0)
                {
                    silence.CancelAfter(silenceMs);
                    if (to.Length + n > size) throw new NexusException(NotSigned); // More than was signed.
                    await to.WriteAsync(buffer.AsMemory(0, n)).ConfigureAwait(false);
                    progress(to.Length);
                }
                if (to.Length == size) return;
                throw new IOException("The download ended early.");
            }
            catch (Exception e) when (i < tries && e is HttpRequestException { StatusCode: null or >= HttpStatusCode.InternalServerError } or IOException or OperationCanceledException && i < tries) { await Task.Delay(pauseMs).ConfigureAwait(false); }
        }
    }

    /// <summary>Closes the windows, notes what has to happen afterwards, and leaves the rest to the setup program.</summary>
    async Task StartSetupAsync(string setup, string version, bool asked)
    {
        var sessions = Windows().Select(p => { using (p) return p.SessionId; }).Distinct().ToArray();
        File.WriteAllText(MarkerFile, JsonSerializer.Serialize(new Marker(Current, version, asked, sessions)));
        Report(new(UpdateStage.Installing, version, 100)); // The windows close themselves when they read this.
        for (int i = 0; i < 40 && Windows() is { Count: > 0 } open; i++) { foreach (var p in open) using (p) if (i == 39) try { p.Kill(); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } await Task.Delay(250).ConfigureAwait(false); }
        log.LogInformation("Updating from {From} to {To}", Current, version);
        // If the setup program gives up halfway, the second command starts the service that is there. Autostart and the icon stay as the user has them.
        string sc = Path.Combine(Environment.SystemDirectory, "sc.exe"), cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        Process.Start(new ProcessStartInfo(cmd, $"/d /s /c \"\"{setup}\" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /MERGETASKS=\"!startup,!desktopicon\" /LOG=\"{Path.Combine(paths.Logs, "update.log")}\" & \"{sc}\" start {ServiceInstaller.Name}\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory })?.Dispose();
    }

    /// <summary>Programs of this installation that hold its files open: the windows, and what Chrome starts.</summary>
    static List<Process> Windows() => [.. new[] { "Nexus", "Nexus.BrowserBridge" }.SelectMany(Process.GetProcessesByName).Where(p =>
    {
        try { if (p.MainModule?.FileName.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase) == true) return true; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        p.Dispose();
        return false;
    })];

    /// <summary>The first start after an update: tells how it went and opens the windows again that were open.</summary>
    void Finish()
    {
        // The setup program is still ending in there.
        if (Directory.Exists(Folder)) _ = Task.Run(async () => { await Task.Delay(TimeSpan.FromMinutes(1)); if (Volatile.Read(ref _installing) == 0) try { Directory.Delete(Folder, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogInformation("The downloaded setup program is still there: {Reason}", e.Message); } });
        if (!File.Exists(MarkerFile)) return;
        var m = JsonSerializer.Deserialize<Marker>(File.ReadAllText(MarkerFile));
        File.Delete(MarkerFile);
        if (m is null) return;
        bool ok = m.To == Current;
        log.LogInformation("Update to {Version}: {Result}", m.To, ok ? "done" : "not installed");
        if (ok) notifier.Publish(NotificationKind.Automation, "NEXUS was updated", m.To); else notifier.Publish(NotificationKind.Error, "NEXUS could not be updated", m.To);
        string app = Path.Combine(AppContext.BaseDirectory, "Nexus.exe");
        foreach (var s in m.Sessions) if (!UserSession.Start(s, app, (ok ? "--updated" : "--not-updated") + (m.Show ? "" : " --tray"))) log.LogInformation("The window was not opened again in session {Session}", s);
    }
}
