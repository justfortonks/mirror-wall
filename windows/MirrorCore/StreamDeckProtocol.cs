using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MirrorWall.Core;

public sealed record StreamDeckScene(Guid Id, string Name);
public sealed record StreamDeckState(IReadOnlyList<StreamDeckScene> Scenes, Guid? Current, bool StageOpen);

internal static class StreamDeckProtocol
{
    public const int Version = 1;
    public const int MaxLineBytes = 4096;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static JsonDocument Parse(ReadOnlyMemory<byte> line)
    {
        Utf8.GetCharCount(line.Span);
        return JsonDocument.Parse(line);
    }

    public static string? String(JsonElement message, string key)
    {
        if (!message.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String) return null;
        try { return value.GetString(); }
        catch (InvalidOperationException error) { throw new InvalidDataException("Invalid JSON string.", error); }
    }

    public static string? CheckHello(JsonElement message, byte[] token)
    {
        if (String(message, "type") != "hello") return "bad-message";
        if (!message.TryGetProperty("protocol", out var version) ||
            version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int number) || number != Version)
            return "unsupported-protocol";
        string? offered = String(message, "token");
        return offered != null && CryptographicOperations.FixedTimeEquals(Utf8.GetBytes(offered), token)
            ? null : "unauthorized";
    }

    public static bool TrySwitch(JsonElement message, out int request, out Guid scene)
    {
        request = default;
        scene = default;
        return message.TryGetProperty("request", out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt32(out request) && request >= 0 &&
            String(message, "scene") is { Length: 36 } id && Guid.TryParseExact(id, "D", out scene);
    }

    public static byte[] Discovery(int port, string token) => Line(new { protocol = Version, port, token });

    public static byte[] State(StreamDeckState state) =>
        Line(new { type = "state", protocol = Version, state.Scenes, state.Current, state.StageOpen });

    public static byte[] Result(int request, bool ok) => ok
        ? Line(new { type = "result", request, ok })
        : Line(new { type = "result", request, ok, error = "unknown-scene" });

    public static byte[] Error(string error) => error == "unsupported-protocol"
        ? Line(new { type = "error", error, protocol = Version })
        : Line(new { type = "error", error });

    private static byte[] Line<T>(T message)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        Array.Resize(ref bytes, bytes.Length + 1);
        bytes[^1] = (byte)'\n';
        return bytes;
    }
}
