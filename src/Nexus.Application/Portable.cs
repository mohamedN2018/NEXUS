using System.IO.Pipes;
using System.Security.Principal;

namespace Nexus.Application;

/// <summary>
/// Any program can create a pipe with the name of the service while the service is not running. It would receive tunnel keys
/// and passwords, and could show protection that does not exist. Only a program with administrator rights can make
/// Windows or the administrators the owner, so the owner tells the real service.
/// </summary>
public static class ServicePipe
{
    public static bool IsTrusted(PipeStream pipe, bool allowOwnUser = false)
    {
        var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if (owner is null) return false;
        if (owner.IsWellKnown(WellKnownSidType.LocalSystemSid) || owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)) return true;
        using var me = WindowsIdentity.GetCurrent();
        return allowOwnUser && owner == me.User;
    }
}

/// <summary>
/// The copy that runs from a folder without being installed. It has its own pipe and data, so it never mixes with an
/// installed NEXUS. The build puts the marker file next to the program files.
/// </summary>
public static class Portable
{
    public const string PipeName = "NEXUS.Portable.v1", Marker = "portable.txt", ExitCommand = "portable.exit";
    public static bool Active { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, Marker));
    /// <summary>Beside the folder with the program files, so that an update can replace that folder.</summary>
    public static string Data { get; } = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Data"));
    /// <summary>Whether some program has opened the pipe. Who it is, <see cref="ServicePipe.IsTrusted"/> tells.</summary>
    public static bool Running(string pipe) => Directory.GetFiles(@"\\.\pipe\").Any(p => p.EndsWith('\\' + pipe, StringComparison.OrdinalIgnoreCase));
}
