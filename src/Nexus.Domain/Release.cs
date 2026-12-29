using System.Security.Cryptography;
using System.Text.Json;

namespace Nexus.Domain;

public static class Release
{
    /// <summary>The version in a tag such as "v2.0.1", if it is a finished one and newer. Anything else is null, also text that is no version.</summary>
    public static string? Newer(string? tag, string current) =>
        tag is { Length: > 0 and <= 20 } && Version.TryParse(tag.TrimStart('v'), out var a) && Version.TryParse(current, out var b) && a.Build >= 0 && a > new Version(b.Major, b.Minor, Math.Max(0, b.Build)) ? a.ToString(3) : null;
}

/// <summary>What a release offers to installed copies. It is worth nothing without its signature.</summary>
public sealed record UpdateManifest(string Version, string File, long Size, string Sha256)
{
    /// <summary>The key of the publisher of NEXUS (ECDSA P-256, X and Y). Its private part is not in this repository, see build\sign-update.ps1.</summary>
    public const string PublicKey = "dD0FiaTRVFYW2EiHn8I1/MGqLc49+axiTQm8hdZ3TzOCPcE6m52P7a1MHQGic/VckE/II9SpOa6tgupCBxiPJw==";
    public const string FileName = "NEXUS-update.json", SetupName = "NEXUS-Setup.exe";
    public const long MaxSize = 500_000_000;

    sealed record Envelope(string? Data, string? Signature);
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { MaxDepth = 4 };

    /// <summary>Null unless the publisher signed exactly this text and it makes sense. GitHub alone is not trusted: who takes over the account still cannot sign.</summary>
    public static UpdateManifest? Read(ReadOnlySpan<byte> file, string publicKey = PublicKey)
    {
        try
        {
            if (JsonSerializer.Deserialize<Envelope>(file, Json) is not { Data: { } data, Signature: { } signature }) return null;
            var key = Convert.FromBase64String(publicKey);
            if (key.Length != 64) return null;
            using var ec = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = key[..32], Y = key[32..] } });
            var bytes = Convert.FromBase64String(data);
            if (!ec.VerifyData(bytes, Convert.FromBase64String(signature), HashAlgorithmName.SHA256)) return null;
            return JsonSerializer.Deserialize<UpdateManifest>(bytes, Json) is { File: SetupName, Size: > 0 and <= MaxSize, Sha256.Length: 64, Version: { } v } m && Release.Newer(v, "0.0.0") == v ? m : null;
        }
        catch (Exception e) when (e is JsonException or FormatException or CryptographicException) { return null; }
    }
}
