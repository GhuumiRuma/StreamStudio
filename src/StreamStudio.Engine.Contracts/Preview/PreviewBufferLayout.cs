namespace StreamStudio.Engine.Contracts.Preview;

/// <summary>
/// Layout of the shared-memory block the engine writes preview frames into. The app hands the same block to
/// the page (WebView2 shared buffer), which draws the latest frame on a canvas. Every header field is a
/// little-endian <see cref="uint"/> so the page can read them with a <c>Uint32Array</c>.
/// </summary>
/// <remarks>
/// The writer fills slot <c>(latest + 1) % SlotCount</c>, then publishes it by writing <see cref="LatestSlotOffset"/>
/// and incrementing <see cref="FrameSequenceOffset"/>. Each slot has its own sequence number that is odd while
/// the slot is being written (a seqlock), so a reader that copies a slot can tell whether it raced the writer.
/// Pixels are tightly packed RGBA (stride = width * 4), which is what canvas <c>ImageData</c> expects.
/// </remarks>
public static class PreviewBufferLayout
{
    /// <summary>"SSPV" read as a little-endian uint32.</summary>
    public const uint Magic = 0x56505353;
    public const uint Version = 1;

    public const int HeaderSize = 256;
    public const int SlotCount = 3;
    public const int BytesPerPixel = 4;

    /// <summary>Default preview capacity: a 16:9 picture at 960x540 (any other aspect ratio fits inside it).</summary>
    public const int DefaultCapacityWidth = 960;
    public const int DefaultCapacityHeight = 540;

    public const int MagicOffset = 0;
    public const int VersionOffset = 4;
    public const int CapacityWidthOffset = 8;
    public const int CapacityHeightOffset = 12;
    public const int CapacityStrideOffset = 16;
    public const int SlotCountOffset = 20;
    public const int HeaderSizeOffset = 24;
    public const int SlotSizeOffset = 28;
    public const int FrameSequenceOffset = 32;
    public const int LatestSlotOffset = 36;
    public const int FlagsOffset = 40;

    /// <summary>
    /// When the latest frame was published: Unix time in milliseconds, low 32 bits (<c>Date.now() &gt;&gt;&gt; 0</c> in
    /// script), so a reader can tell how old the frame is with an unsigned subtraction.
    /// </summary>
    public const int FrameTimeMsOffset = 44;

    /// <summary>Per-slot info starts here: <see cref="SlotCount"/> entries of <see cref="SlotInfoSize"/> bytes.</summary>
    public const int SlotInfoOffset = 48;
    public const int SlotInfoSize = 16;
    public const int SlotSequenceField = 0;
    public const int SlotWidthField = 4;
    public const int SlotHeightField = 8;
    public const int SlotStrideField = 12;

    /// <summary>Flag bit set while the engine is producing frames (cleared when paused or stopping).</summary>
    public const uint FlagActive = 1;

    public static int SlotSize(int capacityWidth, int capacityHeight) => checked(capacityWidth * capacityHeight * BytesPerPixel);

    public static long TotalSize(int capacityWidth, int capacityHeight) => HeaderSize + (long)SlotCount * SlotSize(capacityWidth, capacityHeight);

    public static int SlotDataOffset(int slot, int capacityWidth, int capacityHeight) => HeaderSize + (slot * SlotSize(capacityWidth, capacityHeight));

    public static int SlotInfo(int slot) => SlotInfoOffset + (slot * SlotInfoSize);

    /// <summary>
    /// Largest even-sized picture with the canvas's aspect ratio that fits in the capacity (never upscales).
    /// </summary>
    public static (int Width, int Height) FitWithin(int sourceWidth, int sourceHeight, int capacityWidth, int capacityHeight)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0 || capacityWidth <= 0 || capacityHeight <= 0)
        {
            return (0, 0);
        }

        var scale = Math.Min(1.0, Math.Min((double)capacityWidth / sourceWidth, (double)capacityHeight / sourceHeight));
        var width = Math.Max(2, (int)Math.Floor(sourceWidth * scale) & ~1);
        var height = Math.Max(2, (int)Math.Floor(sourceHeight * scale) & ~1);
        return (Math.Min(width, capacityWidth & ~1), Math.Min(height, capacityHeight & ~1));
    }
}
