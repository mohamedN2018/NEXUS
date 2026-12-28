namespace Nexus.Application;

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
    public static bool Running(string pipe) => Directory.GetFiles(@"\\.\pipe\").Any(p => p.EndsWith('\\' + pipe, StringComparison.OrdinalIgnoreCase));
}
