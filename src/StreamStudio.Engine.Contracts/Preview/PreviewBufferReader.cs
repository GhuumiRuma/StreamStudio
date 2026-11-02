using System.Runtime.CompilerServices;

namespace StreamStudio.Engine.Contracts.Preview;

/// <summary>Information about a preview frame copied out of the shared block.</summary>
public readonly record struct PreviewFrame(int Width, int Height, int Stride, uint Sequence, uint FrameTimeMs);

/// <summary>Reads the latest preview frame from a block written by <see cref="PreviewBufferWriter"/>.</summary>
/// <remarks>The page does the same in script; this reader is for native consumers and tests.</remarks>
public sealed unsafe class PreviewBufferReader
{
    private readonly byte* _base;
    private readonly long _length;

    public PreviewBufferReader(byte* basePointer, long length)
    {
        if (basePointer == null)
        {
            throw new ArgumentNullException(nameof(basePointer));
        }

        _base = basePointer;
        _length = length;
    }

    /// <summary>True once the writer has initialised the header with a layout this reader understands.</summary>
    public bool IsReady =>
        _length >= PreviewBufferLayout.HeaderSize
        && Read(PreviewBufferLayout.MagicOffset) == PreviewBufferLayout.Magic
        && Read(PreviewBufferLayout.VersionOffset) == PreviewBufferLayout.Version
        && Read(PreviewBufferLayout.SlotCountOffset) == PreviewBufferLayout.SlotCount
        && PreviewBufferLayout.TotalSize((int)Read(PreviewBufferLayout.CapacityWidthOffset), (int)Read(PreviewBufferLayout.CapacityHeightOffset)) <= _length;

    public uint FrameSequence => Read(PreviewBufferLayout.FrameSequenceOffset);

    public bool IsActive => (Read(PreviewBufferLayout.FlagsOffset) & PreviewBufferLayout.FlagActive) != 0;

    public int CapacityWidth => (int)Read(PreviewBufferLayout.CapacityWidthOffset);

    public int CapacityHeight => (int)Read(PreviewBufferLayout.CapacityHeightOffset);

    /// <summary>
    /// Copies the most recently published frame into <paramref name="destination"/> (tightly packed RGBA).
    /// Returns false if nothing has been published yet, or if the writer kept overwriting the slot while we read it.
    /// </summary>
    public bool TryReadLatest(Span<byte> destination, out PreviewFrame frame)
    {
        frame = default;
        if (!IsReady)
        {
            return false;
        }

        var capacityWidth = CapacityWidth;
        var capacityHeight = CapacityHeight;
        var slotSize = PreviewBufferLayout.SlotSize(capacityWidth, capacityHeight);

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var published = FrameSequence;
            if (published == 0)
            {
                return false;
            }

            var slot = (int)Read(PreviewBufferLayout.LatestSlotOffset);
            if (slot is < 0 or >= PreviewBufferLayout.SlotCount)
            {
                return false;
            }

            var info = PreviewBufferLayout.SlotInfo(slot);
            var before = Read(info + PreviewBufferLayout.SlotSequenceField);
            if ((before & 1) != 0)
            {
                continue;
            }

            var width = (int)Read(info + PreviewBufferLayout.SlotWidthField);
            var height = (int)Read(info + PreviewBufferLayout.SlotHeightField);
            var stride = (int)Read(info + PreviewBufferLayout.SlotStrideField);
            var bytes = (long)stride * height;
            if (width <= 0 || height <= 0 || stride < width * PreviewBufferLayout.BytesPerPixel || bytes > slotSize)
            {
                return false;
            }

            if (destination.Length < bytes)
            {
                throw new ArgumentException($"The destination needs {bytes} bytes.", nameof(destination));
            }

            new ReadOnlySpan<byte>(_base + PreviewBufferLayout.HeaderSize + ((long)slot * slotSize), (int)bytes).CopyTo(destination);

            Interlocked.MemoryBarrier();
            if (Read(info + PreviewBufferLayout.SlotSequenceField) == before)
            {
                frame = new PreviewFrame(width, height, stride, published, Read(PreviewBufferLayout.FrameTimeMsOffset));
                return true;
            }
        }

        return false;
    }

    private uint Read(int offset) => Volatile.Read(ref Unsafe.AsRef<uint>(_base + offset));
}
