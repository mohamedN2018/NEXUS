namespace Nexus.Domain;

public static class Release
{
    /// <summary>The version in a tag such as "v2.0.1", if it is a finished one and newer. Anything else is null, also text that is no version.</summary>
    public static string? Newer(string? tag, string current) =>
        tag is { Length: > 0 and <= 20 } && Version.TryParse(tag.TrimStart('v'), out var a) && Version.TryParse(current, out var b) && a.Build >= 0 && a > new Version(b.Major, b.Minor, Math.Max(0, b.Build)) ? a.ToString(3) : null;
}
