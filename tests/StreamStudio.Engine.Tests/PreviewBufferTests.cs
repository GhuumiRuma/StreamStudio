using System.Runtime.InteropServices;
using StreamStudio.Engine.Contracts.Preview;

namespace StreamStudio.Engine.Tests;

public sealed unsafe class PreviewBufferTests
{
    [Theory]
    [InlineData(4, 2, 32)]
    [InlineData(960, 540, 2_073_600)]
    public void SlotSize_is_tightly_packed_rgba(int width, int height, int expected) =>
        Assert.Equal(expected, PreviewBufferLayout.SlotSize(width, height));

    [Fact]
    public void TotalSize_and_offsets_are_aligned_and_non_overlapping()
    {
        var slotSize = PreviewBufferLayout.SlotSize(16, 8);

        Assert.Equal(PreviewBufferLayout.HeaderSize + (long)PreviewBufferLayout.SlotCount * slotSize, PreviewBufferLayout.TotalSize(16, 8));
        Assert.Equal(PreviewBufferLayout.HeaderSize, PreviewBufferLayout.SlotDataOffset(0, 16, 8));
        Assert.Equal(PreviewBufferLayout.HeaderSize + slotSize, PreviewBufferLayout.SlotDataOffset(1, 16, 8));
        Assert.Equal(PreviewBufferLayout.SlotInfoOffset + PreviewBufferLayout.SlotInfoSize, PreviewBufferLayout.SlotInfo(1));
        Assert.Equal(0, PreviewBufferLayout.HeaderSize % 16);
        Assert.True(PreviewBufferLayout.SlotInfo(PreviewBufferLayout.SlotCount - 1) + PreviewBufferLayout.SlotInfoSize <= PreviewBufferLayout.HeaderSize);
    }

    [Theory]
    [InlineData(1920, 1080, 960, 540, 960, 540)]
    [InlineData(1919, 1079, 960, 540, 960, 538)]
    [InlineData(640, 480, 960, 540, 640, 480)]
    [InlineData(1080, 1920, 960, 540, 302, 540)]
    [InlineData(0, 1080, 960, 540, 0, 0)]
    public void FitWithin_keeps_even_dimensions_without_upscaling(int sourceWidth, int sourceHeight, int capacityWidth, int capacityHeight, int expectedWidth, int expectedHeight) =>
        Assert.Equal((expectedWidth, expectedHeight), PreviewBufferLayout.FitWithin(sourceWidth, sourceHeight, capacityWidth, capacityHeight));

    [Fact]
    public void Writer_initializes_header_and_reader_reports_ready()
    {
        using var buffer = NativeBuffer.Create(4, 2);

        var writer = new PreviewBufferWriter(buffer.Pointer, buffer.Length, 4, 2);
        var reader = new PreviewBufferReader(buffer.Pointer, buffer.Length);

        Assert.True(reader.IsReady);
        Assert.Equal(4, reader.CapacityWidth);
        Assert.Equal(2, reader.CapacityHeight);
        Assert.False(reader.IsActive);
        Assert.Equal(0u, reader.FrameSequence);
        Assert.Equal(0u, writer.FramesWritten);
    }

    [Fact]
    public void Writer_and_reader_round_trip_latest_frame()
    {
        using var buffer = NativeBuffer.Create(4, 2);
        var writer = new PreviewBufferWriter(buffer.Pointer, buffer.Length, 4, 2);
        var reader = new PreviewBufferReader(buffer.Pointer, buffer.Length);
        Span<byte> source = stackalloc byte[4 * 2 * 4];
        for (var i = 0; i < source.Length; i++)
        {
            source[i] = (byte)(i + 1);
        }

        fixed (byte* sourcePointer = source)
        {
            writer.WriteFrame(sourcePointer, 4 * 4, 4, 2, 1234);
        }

        var destination = new byte[source.Length];
        Assert.True(reader.TryReadLatest(destination, out var frame));
        Assert.Equal(source.ToArray(), destination);
        Assert.Equal(new PreviewFrame(4, 2, 16, 1, 1234), frame);
        Assert.Equal(1u, writer.FramesWritten);
    }

    [Fact]
    public void Writer_copies_from_padded_source_stride()
    {
        using var buffer = NativeBuffer.Create(2, 2);
        var writer = new PreviewBufferWriter(buffer.Pointer, buffer.Length, 2, 2);
        var reader = new PreviewBufferReader(buffer.Pointer, buffer.Length);
        Span<byte> source = stackalloc byte[24]
        {
            1, 2, 3, 4, 5, 6, 7, 8, 99, 99, 99, 99,
            9, 10, 11, 12, 13, 14, 15, 16, 88, 88, 88, 88,
        };

        fixed (byte* sourcePointer = source)
        {
            writer.WriteFrame(sourcePointer, 12, 2, 2, 77);
        }

        var destination = new byte[16];
        Assert.True(reader.TryReadLatest(destination, out _));
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16], destination);
    }

    [Fact]
    public void Reader_rejects_unready_or_torn_frames()
    {
        using var buffer = NativeBuffer.Create(2, 2);
        var reader = new PreviewBufferReader(buffer.Pointer, buffer.Length);
        Span<byte> destination = stackalloc byte[16];

        Assert.False(reader.TryReadLatest(destination, out _));

        var writer = new PreviewBufferWriter(buffer.Pointer, buffer.Length, 2, 2);
        fixed (byte* source = destination)
        {
            writer.WriteFrame(source, 8, 2, 2, 1);
        }

        WriteUInt(buffer.Pointer, PreviewBufferLayout.SlotInfo(0) + PreviewBufferLayout.SlotSequenceField, 3);

        Assert.False(reader.TryReadLatest(destination, out _));
    }

    [Fact]
    public void Reader_throws_when_destination_is_too_small()
    {
        using var buffer = NativeBuffer.Create(2, 2);
        var writer = new PreviewBufferWriter(buffer.Pointer, buffer.Length, 2, 2);
        var reader = new PreviewBufferReader(buffer.Pointer, buffer.Length);
        Span<byte> source = stackalloc byte[16];
        fixed (byte* sourcePointer = source)
        {
            writer.WriteFrame(sourcePointer, 8, 2, 2, 1);
        }

        Assert.Throws<ArgumentException>(() => reader.TryReadLatest(stackalloc byte[15], out _));
    }

    [Fact]
    public void Writer_validates_size_and_source_stride()
    {
        using var buffer = NativeBuffer.Create(2, 2);
        Assert.Throws<ArgumentException>(() => new PreviewBufferWriter(buffer.Pointer, buffer.Length - 1, 2, 2));
        var writer = new PreviewBufferWriter(buffer.Pointer, buffer.Length, 2, 2);
        Span<byte> source = stackalloc byte[16];
        fixed (byte* sourcePointer = source)
        {
            try
            {
                writer.WriteFrame(sourcePointer, 4, 2, 2, 1);
                throw new Xunit.Sdk.XunitException("Expected source stride validation to throw.");
            }
            catch (ArgumentOutOfRangeException)
            {
            }

            try
            {
                writer.WriteFrame(sourcePointer, 8, 3, 2, 1);
                throw new Xunit.Sdk.XunitException("Expected frame size validation to throw.");
            }
            catch (ArgumentOutOfRangeException)
            {
            }
        }
    }

    [Fact]
    public void SetActive_toggles_reader_active_flag()
    {
        using var buffer = NativeBuffer.Create(2, 2);
        var writer = new PreviewBufferWriter(buffer.Pointer, buffer.Length, 2, 2);
        var reader = new PreviewBufferReader(buffer.Pointer, buffer.Length);

        writer.SetActive(true);
        Assert.True(reader.IsActive);
        writer.SetActive(false);
        Assert.False(reader.IsActive);
    }

    [Fact]
    public void PreviewClock_age_wraps_like_uint_subtraction()
    {
        Assert.Equal(15u, PreviewClock.AgeMs(uint.MaxValue - 4, 10));
        Assert.True(PreviewClock.NowMs() > 0);
    }

    private static void WriteUInt(byte* pointer, int offset, uint value) => *(uint*)(pointer + offset) = value;

    private sealed unsafe class NativeBuffer : IDisposable
    {
        private NativeBuffer(byte* pointer, long length)
        {
            Pointer = pointer;
            Length = length;
        }

        public byte* Pointer { get; }

        public long Length { get; }

        public static NativeBuffer Create(int width, int height)
        {
            var length = PreviewBufferLayout.TotalSize(width, height);
            var pointer = (byte*)NativeMemory.AllocZeroed((nuint)length);
            return new NativeBuffer(pointer, length);
        }

        public void Dispose() => NativeMemory.Free(Pointer);
    }
}


