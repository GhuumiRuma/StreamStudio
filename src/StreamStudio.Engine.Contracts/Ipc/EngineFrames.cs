using System.Buffers;
using System.Buffers.Binary;

namespace StreamStudio.Engine.Contracts.Ipc;

/// <summary>
/// How messages travel over the engine pipe: a 4-byte little-endian length, then that many bytes of UTF-8 JSON.
/// </summary>
public static class EngineFrames
{
    public const int HeaderSize = 4;

    /// <summary>Big enough for a full-size PNG screenshot as base64; anything larger means the stream is corrupt.</summary>
    public const int MaxPayloadBytes = 32 * 1024 * 1024;

    /// <summary>Writes one frame with a single write call.</summary>
    public static async ValueTask WriteAsync(Stream stream, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (payload.Length > MaxPayloadBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(payload), payload.Length, $"A message can be at most {MaxPayloadBytes} bytes.");
        }

        var buffer = ArrayPool<byte>.Shared.Rent(HeaderSize + payload.Length);
        try
        {
            BinaryPrimitives.WriteInt32LittleEndian(buffer, payload.Length);
            payload.Span.CopyTo(buffer.AsSpan(HeaderSize));
            await stream.WriteAsync(buffer.AsMemory(0, HeaderSize + payload.Length), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Reads one frame. Returns null when the other side closed the pipe cleanly between frames.</summary>
    /// <exception cref="InvalidDataException">The length is impossible or the pipe ended in the middle of a frame.</exception>
    public static async ValueTask<byte[]?> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var header = new byte[HeaderSize];
        var read = await ReadFullyAsync(stream, header, cancellationToken).ConfigureAwait(false);
        if (read == 0)
        {
            return null;
        }

        if (read < HeaderSize)
        {
            throw new InvalidDataException("The engine pipe ended in the middle of a message header.");
        }

        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 0 or > MaxPayloadBytes)
        {
            throw new InvalidDataException($"The engine pipe sent an impossible message length ({length}).");
        }

        var payload = new byte[length];
        if (await ReadFullyAsync(stream, payload, cancellationToken).ConfigureAwait(false) < length)
        {
            throw new InvalidDataException("The engine pipe ended in the middle of a message.");
        }

        return payload;
    }

    private static async ValueTask<int> ReadFullyAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[total..], cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }
}
