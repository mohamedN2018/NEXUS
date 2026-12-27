using System.Text.Json;
using Microsoft.Extensions.Logging;
using Nexus.Application;

namespace Nexus.Infrastructure;

public sealed class NetworkJournal(string path) : INetworkJournal
{
    readonly object _gate = new();

    public void Begin(JournalEntry entry)
    {
        lock (_gate)
        {
            var all = Read();
            // The first record holds the user's original value. Never overwrite it with one NEXUS set itself.
            if (all.Any(e => e.Key == entry.Key)) return;
            all.Add(entry);
            Write(all);
        }
    }

    public void Complete(string key)
    {
        lock (_gate)
        {
            var all = Read();
            if (all.RemoveAll(e => e.Key == key) > 0) Write(all);
        }
    }

    public IReadOnlyList<JournalEntry> Pending() { lock (_gate) return Read(); }

    List<JournalEntry> Read()
    {
        if (!File.Exists(path)) return [];
        try { return JsonSerializer.Deserialize<List<JournalEntry>>(File.ReadAllBytes(path)) ?? []; }
        catch (JsonException)
        {
            // Writes are atomic, so this means outside damage. Keep the evidence and continue.
            File.Move(path, $"{path}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}", overwrite: true);
            return [];
        }
    }

    void Write(List<JournalEntry> all)
    {
        var tmp = path + ".tmp";
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            JsonSerializer.Serialize(f, all);
            f.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true);
    }
}

public sealed class NetworkRestorer(INetworkJournal journal, IEnumerable<IRollbackHandler> handlers, ILogger<NetworkRestorer> log)
{
    /// <summary>Undoes every pending change, newest first. One failure does not stop the others.</summary>
    public (int Undone, int Failed) RestoreAll()
    {
        int ok = 0, bad = 0;
        foreach (var e in journal.Pending().Reverse())
        {
            try
            {
                var h = handlers.FirstOrDefault(x => x.Kind == e.Kind) ?? throw new InvalidOperationException($"No handler for {e.Kind}");
                h.Undo(e);
                journal.Complete(e.Key);
                ok++;
                log.LogInformation("Restored {Key}", e.Key);
            }
            catch (Exception ex) { bad++; log.LogError(ex, "Could not restore {Key}", e.Key); }
        }
        return (ok, bad);
    }
}
