using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MirrorWall.Core;

public sealed record StreamDeckScene(Guid Id, string Name);
public sealed record StreamDeckSlot(int Id, string Name, bool Showing, bool Recording, bool Problem);
public sealed record StreamDeckState(IReadOnlyList<StreamDeckScene> Scenes, Guid? Current, bool StageOpen,
    IReadOnlyList<StreamDeckSlot> Slots, bool Standby = false);

public abstract record StreamDeckCommand
{
    public sealed record Switch(Guid Scene) : StreamDeckCommand;
    public sealed record Standby(bool On) : StreamDeckCommand;
    public sealed record Record(int? Slot, bool On) : StreamDeckCommand;
    public sealed record Screenshot(int? Slot) : StreamDeckCommand;
}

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

    public static bool TryCommand(JsonElement message, string type, out int request, out StreamDeckCommand? command)
    {
        request = default;
        command = null;
        if (!message.TryGetProperty("request", out var value) || value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt32(out request) || request < 0) return false;

        if (type == "switch")
        {
            if (String(message, "scene") is not { Length: 36 } id || !Guid.TryParseExact(id, "D", out var scene))
                return false;
            command = new StreamDeckCommand.Switch(scene);
            return true;
        }

        bool on = false;
        if (type is "record" or "standby")
        {
            if (!message.TryGetProperty("on", out value) || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return false;
            on = value.GetBoolean();
        }
        if (type == "standby")
        {
            command = new StreamDeckCommand.Standby(on);
            return true;
        }
        if (!message.TryGetProperty("slot", out value)) return false;
        int? slot = null;
        if (value.ValueKind != JsonValueKind.Null)
        {
            if (value.ValueKind != JsonValueKind.Number) return false;
            // A whole number outside Int32 is valid but cannot name a slot.
            if (!value.TryGetInt32(out int id))
                return value.GetRawText().AsSpan().IndexOfAny('.', 'e', 'E') < 0;
            slot = id;
        }
        command = type == "record" ? new StreamDeckCommand.Record(slot, on) : new StreamDeckCommand.Screenshot(slot);
        return true;
    }

    public static byte[] Discovery(int port, string token) => Line(new { protocol = Version, port, token });

    public static byte[] State(StreamDeckState state) =>
        Line(new { type = "state", protocol = Version, state.Scenes, state.Current, state.StageOpen, state.Standby, state.Slots });

    public static byte[] Result(int request, string? error) => error == null
        ? Line(new { type = "result", request, ok = true })
        : Line(new { type = "result", request, ok = false, error });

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
