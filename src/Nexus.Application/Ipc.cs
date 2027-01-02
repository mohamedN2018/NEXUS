using Nexus.Domain;
using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexus.Application;

/// <summary>Length-prefixed JSON frames over a local named pipe.</summary>
public static class IpcProtocol
{
    public const string PipeName = "NEXUS.Service.v1";
    public const int MaxFrame = 8 * 1024 * 1024;
    public const int MaxRequestFrame = 1024 * 1024;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(null, allowIntegerValues: false) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 32,
    };

    public static async Task WriteAsync(Stream s, IpcMessage message, CancellationToken ct)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        if (body.Length > MaxFrame) throw new InvalidDataException("IPC frame too large.");
        var frame = new byte[body.Length + 4];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        await s.WriteAsync(frame, ct).ConfigureAwait(false);
        await s.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Returns null when the peer closed the pipe between frames.</summary>
    public static async Task<IpcMessage?> ReadAsync(Stream s, int maxFrame, CancellationToken ct)
    {
        var head = new byte[4];
        int n = await s.ReadAtLeastAsync(head, 4, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        if (n == 0) return null;
        if (n < 4) throw new EndOfStreamException();
        int len = BinaryPrimitives.ReadInt32LittleEndian(head);
        if (len <= 0 || len > maxFrame) throw new InvalidDataException("IPC frame length is not valid.");
        var body = new byte[len];
        await s.ReadExactlyAsync(body, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<IpcMessage>(body, Json) ?? throw new InvalidDataException("Empty IPC message.");
    }
}

/// <summary>Request: Id + Method + Body. Response: Id + Body or Error. Event: Method + Body without Id.</summary>
public sealed record IpcMessage
{
    public long? Id { get; init; }
    public string? Method { get; init; }
    public JsonElement? Body { get; init; }
    public string? Error { get; init; }
}

public sealed record SetAccessRequest(string ApplicationPath, Domain.AppAccess Access, int? PauseMinutes);
public sealed record AddSiteRequest(string Host, int IntervalSeconds);
public sealed record HostRequest(string Host);
public sealed record IdRequest(Guid Id);
public sealed record FixRequest(string Host, bool AllowDnsChange, bool AllowRouteChange);
public sealed record SetModeRequest(Domain.PrivacyMode Mode);
public sealed record ImportWireGuardRequest(string Name, string Config);
public sealed record SaveProxyRequest(Guid? Id, string Name, Domain.ProfileKind Kind, string Host, int Port, string? UserName, string? Password, bool UseTls);
public sealed record ConnectRequest(Guid? ProfileId);
public sealed record LanScanRequest(string? Subnet);
public sealed record EditDeviceRequest(string Key, string? Name, DeviceKind Kind, bool Watched);
public sealed record LimitRequest(int Limit);
