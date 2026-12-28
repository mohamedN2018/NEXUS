// Chrome starts this program for the NEXUS extension and writes the requests to its input. It passes them to the NEXUS
// window of the same user and keeps nothing. While that window is closed the data is thrown away.
using System.IO.Pipes;
using System.Security.Principal;
using Nexus.Engine.Browser;

if (args.Length == 0 || args[0] != BrowserProtocol.Origin) return 1; // Only the NEXUS extension may use it.
string? Option(string name) => Environment.GetEnvironmentVariable(name);
using var me = WindowsIdentity.GetCurrent();
var user = me.User!;
string name = Option("NEXUS_BROWSER_PIPE") ?? BrowserProtocol.PipeFor(user);
NamedPipeClientStream? pipe = null;
var nextTry = DateTime.MinValue;

using var input = Console.OpenStandardInput();
try
{
    while (await BrowserProtocol.ReadAsync(input, default) is { } message)
    {
        if (pipe is null && DateTime.UtcNow >= nextTry) { pipe = await ConnectAsync(); if (pipe is null) nextTry = DateTime.UtcNow.AddSeconds(2); }
        if (pipe is null) continue;
        try { await BrowserProtocol.WriteAsync(pipe, message, default); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { pipe.Dispose(); pipe = null; }
    }
    return 0;
}
catch (Exception e) when (e is IOException or InvalidDataException) { return 2; }
finally { pipe?.Dispose(); }

async Task<NamedPipeClientStream?> ConnectAsync()
{
    // Anonymous: the receiver learns nothing it could use to act as this user.
    var p = new NamedPipeClientStream(".", name, PipeAccessRights.WriteData | PipeAccessRights.ReadPermissions | PipeAccessRights.Synchronize, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous, HandleInheritability.None);
    try
    {
        await p.ConnectAsync(200);
        // Someone else's pipe with this name must never receive the browsing data.
        if (user.Equals(p.GetAccessControl().GetOwner(typeof(SecurityIdentifier)))) return p;
    }
    catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { }
    p.Dispose();
    return null;
}
