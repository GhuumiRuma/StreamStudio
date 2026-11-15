using System.Buffers;
using System.Buffers.Binary;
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
    // Each thread reuses one buffer and writer, so a message costs only its final array. A buffer that grew for a
    // big message (a screenshot) isn't kept.
    private const int MaxKeptBufferBytes = 64 * 1024;

    [ThreadStatic]
    private static ArrayBufferWriter<byte>? t_buffer;

    [ThreadStatic]
    private static Utf8JsonWriter? t_writer;

    public static byte[] Request(long id, string type, JsonNode? data) => Write((id, type, data), WriteRequest, framed: false);

    public static byte[] Response(long id, JsonNode? data) => Write((id, data), WriteResponse, framed: false);

    public static byte[] Error(long id, int code, string? comment) => Write((id, code, comment), WriteError, framed: false);

    public static byte[] Event(string type, JsonNode? data) => Write((type, data), WriteEvent, framed: false);

    // The same messages with their frame header (EngineFrames) already in front, so they're written as they are.
    internal static byte[] RequestFrame(long id, string type, JsonNode? data) => Write((id, type, data), WriteRequest, framed: true);

    internal static byte[] ResponseFrame(long id, JsonNode? data) => Write((id, data), WriteResponse, framed: true);

    internal static byte[] ErrorFrame(long id, int code, string? comment) => Write((id, code, comment), WriteError, framed: true);

    internal static byte[] EventFrame(string type, JsonNode? data) => Write((type, data), WriteEvent, framed: true);

    /// <summary>An event whose data <paramref name="writeData"/> writes straight to JSON (one value, normally an object).</summary>
    internal static byte[] EventFrame<TState>(string type, TState state, Action<Utf8JsonWriter, TState> writeData) =>
        Write((type, state, writeData), WriteRawEvent, framed: true);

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

    private static void WriteRequest(Utf8JsonWriter writer, (long Id, string Type, JsonNode? Data) message)
    {
        writer.WriteString("op", EngineProtocol.OpRequest);
        writer.WriteNumber("id", message.Id);
        writer.WriteString("type", message.Type);
        WriteData(writer, message.Data);
    }

    private static void WriteResponse(Utf8JsonWriter writer, (long Id, JsonNode? Data) message)
    {
        writer.WriteString("op", EngineProtocol.OpResponse);
        writer.WriteNumber("id", message.Id);
        writer.WriteBoolean("ok", true);
        WriteData(writer, message.Data);
    }

    private static void WriteError(Utf8JsonWriter writer, (long Id, int Code, string? Comment) message)
    {
        writer.WriteString("op", EngineProtocol.OpResponse);
        writer.WriteNumber("id", message.Id);
        writer.WriteBoolean("ok", false);
        writer.WriteNumber("code", message.Code);
        writer.WriteString("error", message.Comment ?? string.Empty);
    }

    private static void WriteEvent(Utf8JsonWriter writer, (string Type, JsonNode? Data) message)
    {
        writer.WriteString("op", EngineProtocol.OpEvent);
        writer.WriteString("type", message.Type);
        WriteData(writer, message.Data);
    }

    private static void WriteRawEvent<TState>(Utf8JsonWriter writer, (string Type, TState State, Action<Utf8JsonWriter, TState> WriteData) message)
    {
        writer.WriteString("op", EngineProtocol.OpEvent);
        writer.WriteString("type", message.Type);
        writer.WritePropertyName("data");
        message.WriteData(writer, message.State);
    }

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

    private static byte[] Write<TState>(TState state, Action<Utf8JsonWriter, TState> body, bool framed)
    {
        var buffer = t_buffer ??= new ArrayBufferWriter<byte>(256);
        var writer = t_writer;
        if (writer is null)
        {
            t_writer = writer = new Utf8JsonWriter(buffer);
        }
        else
        {
            writer.Reset(buffer);
        }

        try
        {
            if (framed)
            {
                buffer.GetSpan(EngineFrames.HeaderSize);
                buffer.Advance(EngineFrames.HeaderSize);
            }

            writer.WriteStartObject();
            body(writer, state);
            writer.WriteEndObject();
            writer.Flush();
            var message = buffer.WrittenSpan.ToArray();
            if (framed)
            {
                BinaryPrimitives.WriteInt32LittleEndian(message, message.Length - EngineFrames.HeaderSize);
            }

            return message;
        }
        finally
        {
            if (buffer.Capacity > MaxKeptBufferBytes)
            {
                t_buffer = null;
                t_writer = null;
            }
            else
            {
                buffer.ResetWrittenCount();
            }
        }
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
