using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;

namespace Nexus.Engine.Browser;

/// <summary>Names shared by the browser extension, the small program that Chrome starts, and the NEXUS window.</summary>
public static class BrowserProtocol
{
    public const string HostName = "com.nexus.browser";
    /// <summary>Follows from the "key" in the extension's manifest.</summary>
    public const string ExtensionId = "lmgfpkfddhfhnfhlacnplgilcelajoff";
    public const string Origin = $"chrome-extension://{ExtensionId}/";
    public const int MaxFrame = 1024 * 1024;

    public static string PipeFor(SecurityIdentifier user) => "NEXUS.Browser.v1." + user.Value;

    /// <summary>Chrome's own framing: a 32-bit length, then JSON. Null when the other side closed.</summary>
    public static async Task<byte[]?> ReadAsync(Stream s, CancellationToken ct)
    {
        var head = new byte[4];
        int n = await s.ReadAtLeastAsync(head, 4, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        if (n < 4) return null;
        int len = BinaryPrimitives.ReadInt32LittleEndian(head);
        if (len is <= 0 or > MaxFrame) throw new InvalidDataException("The message length is not valid.");
        var body = new byte[len];
        await s.ReadExactlyAsync(body, ct).ConfigureAwait(false);
        return body;
    }
    public static async Task WriteAsync(Stream s, ReadOnlyMemory<byte> body, CancellationToken ct)
    {
        var frame = new byte[body.Length + 4];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame.AsMemory(4));
        await s.WriteAsync(frame, ct).ConfigureAwait(false);
        await s.FlushAsync(ct).ConfigureAwait(false);
    }
}

/// <summary>
/// Receives the requests inside the user's own NEXUS window. The pipe belongs to this user alone: other accounts on
/// the PC cannot open it, and the NEXUS service, which every account can talk to, never sees the data.
/// </summary>
public sealed class BrowserReceiver(RequestLog log, SecurityIdentifier user, string? pipeName = null) : IDisposable
{
    readonly CancellationTokenSource _stop = new();
    readonly string _pipe = pipeName ?? BrowserProtocol.PipeFor(user);
    int _clients;
    /// <summary>Browser profiles that are connected now.</summary>
    public int Clients => Volatile.Read(ref _clients);
    /// <summary>Why nothing can be received, or null.</summary>
    public string? Error { get; private set; }

    public void Start() => _ = Task.Run(ListenAsync);

    async Task ListenAsync()
    {
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        security.SetOwner(user); // The bridge checks the owner, so another account cannot pose as this window.
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        bool first = true;
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = NamedPipeServerStreamAcl.Create(_pipe, PipeDirection.In, 16, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : 0), 256 * 1024, 0, security);
                (first, Error) = (false, null);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Error = "Another program already receives the browser data.";
                await Task.Delay(3000, _stop.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                continue;
            }
            try { await pipe.WaitForConnectionAsync(_stop.Token); }
            catch (Exception e) when (e is IOException or OperationCanceledException) { await pipe.DisposeAsync(); continue; }
            _ = Task.Run(() => ServeAsync(pipe));
        }
    }

    async Task ServeAsync(NamedPipeServerStream pipe)
    {
        Interlocked.Increment(ref _clients);
        try
        {
            await using var _ = pipe;
            while (await BrowserProtocol.ReadAsync(pipe, _stop.Token) is { } m) log.Add(m);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or InvalidDataException or JsonException or ObjectDisposedException) { }
        finally { Interlocked.Decrement(ref _clients); }
    }

    public void Dispose() => _stop.Cancel();
}

/// <summary>Tells Chrome and Edge, which use the same extensions, which program it may start for the NEXUS extension. Per user, reversible, no administrator rights.</summary>
public static class BrowserSetup
{
    static readonly string[] Keys = [.. new[] { @"Software\Google\Chrome", @"Software\Microsoft\Edge" }.Select(b => $@"{b}\NativeMessagingHosts\{BrowserProtocol.HostName}")];
    static string Manifest => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NEXUS", BrowserProtocol.HostName + ".json");

    public static bool Registered { get { using var k = Registry.CurrentUser.OpenSubKey(Keys[0]); return k?.GetValue(null) is string f && File.Exists(f); } }

    /// <summary>Written again at every start, because an update may have moved the program.</summary>
    public static void Register(string bridge)
    {
        if (!File.Exists(bridge)) throw new FileNotFoundException("The browser bridge is missing. Repair the NEXUS installation.", bridge);
        Directory.CreateDirectory(Path.GetDirectoryName(Manifest)!);
        File.WriteAllText(Manifest, JsonSerializer.Serialize(new { name = BrowserProtocol.HostName, description = "Shows the browser's requests in NEXUS", path = bridge, type = "stdio", allowed_origins = new[] { BrowserProtocol.Origin } }));
        foreach (var key in Keys) { using var k = Registry.CurrentUser.CreateSubKey(key); k.SetValue(null, Manifest); }
    }

    public static void Unregister()
    {
        foreach (var key in Keys) Registry.CurrentUser.DeleteSubKey(key, throwOnMissingSubKey: false);
        try { File.Delete(Manifest); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
