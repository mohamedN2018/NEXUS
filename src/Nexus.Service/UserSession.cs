using System.Runtime.InteropServices;

namespace Nexus.Service;

/// <summary>Starts a program for a signed-in user, with the rights of that user and not with those of the service.</summary>
static partial class UserSession
{
    const uint UnicodeEnvironment = 0x400;

    public static bool Start(int session, string exe, string arguments)
    {
        if (!WTSQueryUserToken((uint)session, out nint token)) return false; // Signed out meanwhile.
        nint environment = 0, desktop = Marshal.StringToHGlobalUni(@"winsta0\default");
        try
        {
            CreateEnvironmentBlock(out environment, token, false);
            var start = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = desktop };
            var line = $"\"{exe}\" {arguments}\0".ToCharArray();
            if (!CreateProcessAsUserW(token, exe, line, 0, 0, false, UnicodeEnvironment, environment, Path.GetDirectoryName(exe), in start, out var p)) return false;
            CloseHandle(p.Process);
            CloseHandle(p.Thread);
            return true;
        }
        finally
        {
            if (environment != 0) DestroyEnvironmentBlock(environment);
            Marshal.FreeHGlobal(desktop);
            CloseHandle(token);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct StartupInfo { public int Size; public nint Reserved, Desktop, Title; public int X, Y, XSize, YSize, XCount, YCount, Fill, Flags; public short Show, Reserved2; public nint Reserved3, Input, Output, Error; }
    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInformation { public nint Process, Thread; public int ProcessId, ThreadId; }

    [LibraryImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSQueryUserToken(uint session, out nint token);
    [LibraryImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateEnvironmentBlock(out nint environment, nint token, [MarshalAs(UnmanagedType.Bool)] bool inherit);
    [LibraryImport("userenv.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyEnvironmentBlock(nint environment);
    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcessAsUserW(nint token, string application, [In, Out] char[] commandLine, nint processSecurity, nint threadSecurity, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint flags, nint environment, string? folder, in StartupInfo start, out ProcessInformation process);
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
