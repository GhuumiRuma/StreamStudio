using System.Runtime.CompilerServices;

namespace StreamStudio.Engine.Contracts.Preview;

/// <summary>Writes preview frames into a shared-memory block laid out as <see cref="PreviewBufferLayout"/>.</summary>
/// <remarks>Single writer only. The caller owns the memory and keeps it mapped for the writer's lifetime.</remarks>
public sealed unsafe class PreviewBufferWriter
{
    private readonly byte* _base;
    private readonly int _slotSize;

    public PreviewBufferWriter(byte* basePointer, long length, int capacityWidth, int capacityHeight)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacityWidth, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacityHeight, 2);
        if (basePointer == null)
        {
            throw new ArgumentNullException(nameof(basePointer));
        }

        var needed = PreviewBufferLayout.TotalSize(capacityWidth, capacityHeight);
        if (length < needed)
        {
            throw new ArgumentException($"The preview buffer is {length} bytes; {needed} are needed.", nameof(length));
        }

        _base = basePointer;
        CapacityWidth = capacityWidth;
        CapacityHeight = capacityHeight;
        _slotSize = PreviewBufferLayout.SlotSize(capacityWidth, capacityHeight);

        new Span<byte>(basePointer, PreviewBufferLayout.HeaderSize).Clear();
        Write(PreviewBufferLayout.VersionOffset, PreviewBufferLayout.Version);
        Write(PreviewBufferLayout.CapacityWidthOffset, (uint)capacityWidth);
        Write(PreviewBufferLayout.CapacityHeightOffset, (uint)capacityHeight);
        Write(PreviewBufferLayout.CapacityStrideOffset, (uint)(capacityWidth * PreviewBufferLayout.BytesPerPixel));
        Write(PreviewBufferLayout.SlotCountOffset, PreviewBufferLayout.SlotCount);
        Write(PreviewBufferLayout.HeaderSizeOffset, PreviewBufferLayout.HeaderSize);
        Write(PreviewBufferLayout.SlotSizeOffset, (uint)_slotSize);
        Write(PreviewBufferLayout.LatestSlotOffset, PreviewBufferLayout.SlotCount - 1);
        Volatile.Write(ref Field(PreviewBufferLayout.MagicOffset), PreviewBufferLayout.Magic);
    }

    public int CapacityWidth { get; }

    public int CapacityHeight { get; }

    public uint FramesWritten { get; private set; }

    /// <summary>Copies one RGBA frame (rows of <paramref name="sourceStride"/> bytes) into the next slot and publishes it.</summary>
    public void WriteFrame(byte* source, int sourceStride, int width, int height, uint frameTimeMs)
    {
        if (width <= 0 || height <= 0 || width > CapacityWidth || height > CapacityHeight)
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"Frame {width}x{height} does not fit the {CapacityWidth}x{CapacityHeight} preview buffer.");
        }

        var rowBytes = width * PreviewBufferLayout.BytesPerPixel;
        if (sourceStride < rowBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceStride));
        }

        var latest = (int)Volatile.Read(ref Field(PreviewBufferLayout.LatestSlotOffset));
        var slot = (latest + 1) % PreviewBufferLayout.SlotCount;
        var info = PreviewBufferLayout.SlotInfo(slot);
        ref var sequence = ref Field(info + PreviewBufferLayout.SlotSequenceField);

        var start = Volatile.Read(ref sequence) | 1u;
        Volatile.Write(ref sequence, start);

        var destination = _base + PreviewBufferLayout.HeaderSize + ((long)slot * _slotSize);
        if (sourceStride == rowBytes)
        {
            Buffer.MemoryCopy(source, destination, _slotSize, (long)rowBytes * height);
        }
        else
        {
            for (var row = 0; row < height; row++)
            {
                Buffer.MemoryCopy(source + ((long)row * sourceStride), destination + ((long)row * rowBytes), rowBytes, rowBytes);
            }
        }

        Write(info + PreviewBufferLayout.SlotWidthField, (uint)width);
        Write(info + PreviewBufferLayout.SlotHeightField, (uint)height);
        Write(info + PreviewBufferLayout.SlotStrideField, (uint)rowBytes);
        Volatile.Write(ref sequence, start + 1);

        Write(PreviewBufferLayout.FrameTimeMsOffset, frameTimeMs);
        Volatile.Write(ref Field(PreviewBufferLayout.LatestSlotOffset), (uint)slot);
        Interlocked.Increment(ref Field(PreviewBufferLayout.FrameSequenceOffset));
        FramesWritten++;
    }

    /// <summary>Sets or clears <see cref="PreviewBufferLayout.FlagActive"/> so the page can show "paused" instead of a frozen frame.</summary>
    public void SetActive(bool active)
    {
        ref var flags = ref Field(PreviewBufferLayout.FlagsOffset);
        var value = active ? flags | PreviewBufferLayout.FlagActive : flags & ~PreviewBufferLayout.FlagActive;
        Volatile.Write(ref flags, value);
    }

    private ref uint Field(int offset) => ref Unsafe.AsRef<uint>(_base + offset);

    private void Write(int offset, uint value) => Volatile.Write(ref Field(offset), value);
}
