using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace StreamStudio.Engine.Contracts.Ipc;

/// <summary>
/// Encodes and decodes the three message shapes. Everything is written with <see cref="Utf8JsonWriter"/> and read as
/// <see cref="JsonElement"/>, never with reflection-based serialization, because the engine is trimmed.
/// <list type="bullet">
/// <item><c>{"op":"req","id":1,"type":"GetSceneList","data":{}}</c></item>
/// <item><c>{"op":"res","id":1,"ok":true,"data":{}}</c> or <c>{"op":"res","id":1,"ok":false,"code":600,"error":"…"}</c></item>
/// <item><c>{"op":"evt","type":"SceneCreated","data":{}}</c></item>
/// </list>
/// </summary>
public static class EngineMessages
{
    public static byte[] Request(long id, string type, JsonNode? data) => Write(writer =>
    {
        writer.WriteString("op", EngineProtocol.OpRequest);
        writer.WriteNumber("id", id);
        writer.WriteString("type", type);
        WriteData(writer, data);
    });

    public static byte[] Response(long id, JsonNode? data) => Write(writer =>
    {
        writer.WriteString("op", EngineProtocol.OpResponse);
        writer.WriteNumber("id", id);
        writer.WriteBoolean("ok", true);
        WriteData(writer, data);
    });

    public static byte[] Error(long id, int code, string? comment) => Write(writer =>
    {
        writer.WriteString("op", EngineProtocol.OpResponse);
        writer.WriteNumber("id", id);
        writer.WriteBoolean("ok", false);
        writer.WriteNumber("code", code);
        writer.WriteString("error", comment ?? string.Empty);
    });

    public static byte[] Event(string type, JsonNode? data) => Write(writer =>
    {
        writer.WriteString("op", EngineProtocol.OpEvent);
        writer.WriteString("type", type);
        WriteData(writer, data);
    });

    /// <summary>Parses one frame. The returned elements stay valid after the call (they own their memory).</summary>
    /// <exception cref="InvalidDataException">The frame isn't one of the three message shapes.</exception>
    public static EngineMessage Parse(ReadOnlySpan<byte> payload)
    {
        JsonElement root;
        try
        {
            var reader = new Utf8JsonReader(payload);
            root = JsonElement.ParseValue(ref reader);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The engine pipe sent a message that isn't valid JSON.", ex);
        }

        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("op", out var opElement) || opElement.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException("The engine pipe sent a message without an \"op\".");
        }

        var data = root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object ? d : EmptyObject;
        switch (opElement.GetString())
        {
            case EngineProtocol.OpRequest:
                return new EngineMessage(EngineMessageKind.Request, RequiredId(root), RequiredString(root, "type"), data, true, 0, null);
            case EngineProtocol.OpResponse:
                {
                    var ok = root.TryGetProperty("ok", out var okElement) && okElement.ValueKind == JsonValueKind.True;
                    var code = !ok && root.TryGetProperty("code", out var c) && c.TryGetInt32(out var value) ? value : ok ? EngineStatus.Success : EngineStatus.GenericError;
                    var error = !ok && root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
                    return new EngineMessage(EngineMessageKind.Response, RequiredId(root), null, data, ok, code, error);
                }

            case EngineProtocol.OpEvent:
                return new EngineMessage(EngineMessageKind.Event, 0, RequiredString(root, "type"), data, true, 0, null);
            default:
                throw new InvalidDataException($"The engine pipe sent an unknown message kind \"{opElement.GetString()}\".");
        }
    }

    /// <summary>An empty JSON object, handed out instead of a missing <c>data</c> so callers can always TryGetProperty.</summary>
    public static JsonElement EmptyObject { get; } = ParseElement("{}"u8);

    private static JsonElement ParseElement(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json);
        return JsonElement.ParseValue(ref reader);
    }

    private static long RequiredId(JsonElement root) =>
        root.TryGetProperty("id", out var id) && id.TryGetInt64(out var value)
            ? value
            : throw new InvalidDataException("The engine pipe sent a request or response without an id.");

    private static string RequiredString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : throw new InvalidDataException($"The engine pipe sent a message without a \"{name}\".");

    private static void WriteData(Utf8JsonWriter writer, JsonNode? data)
    {
        writer.WritePropertyName("data");
        if (data is null)
        {
            writer.WriteStartObject();
            writer.WriteEndObject();
        }
        else
        {
            data.WriteTo(writer);
        }
    }

    private static byte[] Write(Action<Utf8JsonWriter> body)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            body(writer);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }
}

public enum EngineMessageKind
{
    Request,
    Response,
    Event,
}

/// <summary>One decoded message. <see cref="Data"/> is always an object (empty when the sender gave none).</summary>
public readonly record struct EngineMessage(
    EngineMessageKind Kind,
    long Id,
    string? Type,
    JsonElement Data,
    bool Ok,
    int Code,
    string? Error);
