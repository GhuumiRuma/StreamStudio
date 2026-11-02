using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.Engine.Tests;

public sealed class EngineFramesTests
{
    [Fact]
    public async Task WriteAsync_writes_little_endian_length_and_payload()
    {
        using var stream = new MemoryStream();
        var payload = Encoding.UTF8.GetBytes("hello");

        await EngineFrames.WriteAsync(stream, payload);

        var bytes = stream.ToArray();
        Assert.Equal(payload.Length, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(0, EngineFrames.HeaderSize)));
        Assert.Equal(payload, bytes[EngineFrames.HeaderSize..]);
    }

    [Fact]
    public async Task ReadAsync_reads_zero_length_frame()
    {
        using var stream = new MemoryStream([0, 0, 0, 0]);

        var payload = await EngineFrames.ReadAsync(stream);

        Assert.NotNull(payload);
        Assert.Empty(payload);
    }

    [Fact]
    public async Task ReadAsync_returns_null_between_frames_when_stream_ends()
    {
        using var stream = new MemoryStream();

        var payload = await EngineFrames.ReadAsync(stream);

        Assert.Null(payload);
    }

    [Theory]
    [InlineData(new byte[] { 1 })]
    [InlineData(new byte[] { 1, 0, 0 })]
    public async Task ReadAsync_rejects_short_headers(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);

        var ex = await Assert.ThrowsAsync<InvalidDataException>(async () => await EngineFrames.ReadAsync(stream));

        Assert.Contains("header", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(EngineFrames.MaxPayloadBytes + 1)]
    public async Task ReadAsync_rejects_impossible_lengths(int length)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, length);
        using var stream = new MemoryStream(header);

        var ex = await Assert.ThrowsAsync<InvalidDataException>(async () => await EngineFrames.ReadAsync(stream));

        Assert.Contains(length.ToString(System.Globalization.CultureInfo.InvariantCulture), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadAsync_rejects_payload_that_ends_early()
    {
        using var stream = new MemoryStream([5, 0, 0, 0, 1, 2]);

        var ex = await Assert.ThrowsAsync<InvalidDataException>(async () => await EngineFrames.ReadAsync(stream));

        Assert.Contains("middle of a message", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriteAsync_rejects_oversized_payload_before_writing()
    {
        using var stream = new MemoryStream();
        var payload = new byte[EngineFrames.MaxPayloadBytes + 1];

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await EngineFrames.WriteAsync(stream, payload));
        Assert.Equal(0, stream.Length);
    }
}
