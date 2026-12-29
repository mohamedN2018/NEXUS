using System.Text.Json;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.Service;

/// <summary>
/// Asks GitHub once a day whether there is a newer NEXUS, if the user turned that on. It only tells. It downloads nothing and
/// starts nothing, and the question holds nothing about this PC.
/// </summary>
public sealed class UpdateModule(NexusCore core, SecurityModule security, INotifier notifier, TimeProvider time, ILogger<UpdateModule> log) : IServiceModule
{
    public const string Address = "https://api.github.com/repos/mohamedN2018/NEXUS/releases/latest";
    static readonly TimeSpan Every = TimeSpan.FromDays(1), Again = TimeSpan.FromHours(3);
    static readonly string Current = typeof(UpdateModule).Assembly.GetName().Version!.ToString(3);
    volatile string? _new;
    DateTimeOffset _next = time.GetUtcNow().AddMinutes(2);
    int _working;

    public void Register(IpcMethods m)
    {
        // A person asks here, so the switch does not matter.
        m.Act("update.check", async ct => new UpdateStatus(Current, await AskAsync(ct)));
    }

    public Task StartAsync(CancellationToken ct) { core.NewVersion = () => _new; return Task.CompletedTask; }

    public Task TickAsync(DateTimeOffset now, CancellationToken ct)
    {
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

    async Task<string?> AskAsync(CancellationToken ct)
    {
        const string failed = "GitHub could not be asked for a new version. Try again later.";
        try
        {
            using var http = security.Http();
            http.Timeout = TimeSpan.FromSeconds(20);
            http.MaxResponseContentBufferSize = 1 << 20;
            http.DefaultRequestHeaders.UserAgent.ParseAdd("NEXUS"); // GitHub refuses a question without any name.
            using var r = await http.GetAsync(new Uri(Address), ct).ConfigureAwait(false);
            if (r.StatusCode == System.Net.HttpStatusCode.NotFound) throw new NexusException("No published version was found.");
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
}
