using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Nexus.Service;

/// <summary>Names the account behind a connection before it has sent anything. Only for counting: rights come from the caller's token.</summary>
static partial class PipeClient
{
    public static string UserOf(NamedPipeServerStream pipe)
    {
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint id)) return "";
        using var process = OpenProcess(0x1000, false, id); // Query limited information.
        if (process.IsInvalid || !OpenProcessToken(process, 0x8 | 0x2, out var token)) return "";
        using (token)
        using (var user = new WindowsIdentity(token.DangerousGetHandle()))
            return user.User?.Value ?? "";
    }

    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint id);
    [LibraryImport("kernel32.dll", SetLastError = true)] private static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint id);
    [LibraryImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
}
