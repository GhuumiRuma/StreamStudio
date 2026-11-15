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

    /// <summary>Writes a frame built with its header already in front (EngineMessages' <c>…Frame</c> methods).</summary>
    internal static ValueTask WriteFramedAsync(Stream stream, byte[] frame, CancellationToken cancellationToken)
    {
        var length = frame.Length - HeaderSize;
        if (length > MaxPayloadBytes)
        {
            throw new ArgumentOutOfRangeException("payload", length, $"A message can be at most {MaxPayloadBytes} bytes.");
        }

        return stream.WriteAsync(frame, cancellationToken);
    }

    /// <summary>Reads one frame. Returns null when the other side closed the pipe cleanly between frames.</summary>
    /// <exception cref="InvalidDataException">The length is impossible or the pipe ended in the middle of a frame.</exception>
    public static async ValueTask<byte[]?> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var length = await ReadHeaderAsync(stream, new byte[HeaderSize], cancellationToken).ConfigureAwait(false);
        if (length < 0)
        {
            return null;
        }

        var payload = new byte[length];
        if (await ReadFullyAsync(stream, payload, cancellationToken).ConfigureAwait(false) < length)
        {
            throw new InvalidDataException("The engine pipe ended in the middle of a message.");
        }

        return payload;
    }

    /// <summary>
    /// Reads and parses one frame, like <see cref="ReadAsync"/> and <see cref="EngineMessages.Parse"/>, but reads the
    /// bytes into pooled memory that's reused once parsed. <paramref name="header"/> is the caller's own 4-byte scratch.
    /// </summary>
    internal static async ValueTask<EngineMessage?> ReadMessageAsync(Stream stream, byte[] header, CancellationToken cancellationToken)
    {
        var length = await ReadHeaderAsync(stream, header, cancellationToken).ConfigureAwait(false);
        if (length < 0)
        {
            return null;
        }

        var payload = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            if (await ReadFullyAsync(stream, payload.AsMemory(0, length), cancellationToken).ConfigureAwait(false) < length)
            {
                throw new InvalidDataException("The engine pipe ended in the middle of a message.");
            }

            // The parsed message owns copies of what it needs, so the bytes can go back to the pool.
            return EngineMessages.Parse(payload.AsSpan(0, length));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(payload);
        }
    }

    /// <summary>The next frame's payload length, or -1 when the pipe closed cleanly before it.</summary>
    private static async ValueTask<int> ReadHeaderAsync(Stream stream, byte[] header, CancellationToken cancellationToken)
    {
        var read = await ReadFullyAsync(stream, header.AsMemory(0, HeaderSize), cancellationToken).ConfigureAwait(false);
        if (read == 0)
        {
            return -1;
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

        return length;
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
