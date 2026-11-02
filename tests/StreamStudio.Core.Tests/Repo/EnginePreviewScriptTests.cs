using System.Globalization;
using System.Text.RegularExpressions;
using StreamStudio.Core.Engine;
using StreamStudio.Engine.Contracts.Preview;

namespace StreamStudio.Core.Tests.Repo;

/// <summary>The page reads the live picture with its own copy of the layout; a mismatch would only show as a blank or garbled picture.</summary>
public sealed class EnginePreviewScriptTests
{
    private static readonly string Script = File.ReadAllText(Path.Combine(FindDesktopRoot(), "src", "StreamStudio.App", "wwwroot", "js", "engine-preview.js"));

    [Fact]
    public void ThePageReadsTheLayoutTheEngineWrites()
    {
        Assert.Equal(PreviewBufferLayout.Magic, (uint)Constant("MAGIC"));
        Assert.Equal(PreviewBufferLayout.Version, (uint)Constant("VERSION"));
        Assert.Equal(PreviewBufferLayout.HeaderSize, Constant("HEADER_SIZE"));
        Assert.Equal(PreviewBufferLayout.SlotCount, Constant("SLOT_COUNT"));
        Assert.Equal(PreviewBufferLayout.FlagActive, (uint)Constant("FLAG_ACTIVE"));

        Assert.Equal(PreviewBufferLayout.MagicOffset, Word("MAGIC_WORD"));
        Assert.Equal(PreviewBufferLayout.VersionOffset, Word("VERSION_WORD"));
        Assert.Equal(PreviewBufferLayout.CapacityWidthOffset, Word("CAPACITY_WIDTH_WORD"));
        Assert.Equal(PreviewBufferLayout.CapacityHeightOffset, Word("CAPACITY_HEIGHT_WORD"));
        Assert.Equal(PreviewBufferLayout.SlotSizeOffset, Word("SLOT_SIZE_WORD"));
        Assert.Equal(PreviewBufferLayout.FrameSequenceOffset, Word("FRAME_SEQUENCE_WORD"));
        Assert.Equal(PreviewBufferLayout.LatestSlotOffset, Word("LATEST_SLOT_WORD"));
        Assert.Equal(PreviewBufferLayout.FlagsOffset, Word("FLAGS_WORD"));
        Assert.Equal(PreviewBufferLayout.FrameTimeMsOffset, Word("FRAME_TIME_WORD"));
        Assert.Equal(PreviewBufferLayout.SlotInfoOffset, Word("SLOT_INFO_WORD"));
        Assert.Equal(PreviewBufferLayout.SlotInfoSize, Word("SLOT_INFO_WORDS"));

        // Slot fields are read as info + 1, + 2, + 3 after the sequence.
        Assert.Equal(0, PreviewBufferLayout.SlotSequenceField);
        Assert.Equal(4, PreviewBufferLayout.SlotWidthField);
        Assert.Equal(8, PreviewBufferLayout.SlotHeightField);
        Assert.Equal(12, PreviewBufferLayout.SlotStrideField);
        Assert.Equal(4, PreviewBufferLayout.BytesPerPixel);
    }

    [Fact]
    public void ThePageAndTheWindowUseTheSameMessages()
    {
        Assert.Contains($"'{EnginePreviewMessages.Ready}'", Script, StringComparison.Ordinal);
        Assert.Contains($"'{EnginePreviewMessages.StatsPrefix}'", Script, StringComparison.Ordinal);
        Assert.Contains($"data.kind !== '{EnginePreviewMessages.BufferKind}'", Script, StringComparison.Ordinal);
    }

    private static int Word(string name) => Constant(name) * 4;

    private static int Constant(string name)
    {
        var match = Regex.Match(Script, $@"const {name} = (0x[0-9A-Fa-f]+|\d+);");
        Assert.True(match.Success, $"engine-preview.js should define {name}.");
        var text = match.Groups[1].Value;
        return text.StartsWith("0x", StringComparison.Ordinal)
            ? int.Parse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : int.Parse(text, CultureInfo.InvariantCulture);
    }

    private static string FindDesktopRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "StreamStudio.slnx"))) return dir.FullName;
            if (File.Exists(Path.Combine(dir.FullName, "desktop", "StreamStudio.slnx"))) return Path.Combine(dir.FullName, "desktop");
        }

        throw new InvalidOperationException("Couldn't find desktop/StreamStudio.slnx above " + AppContext.BaseDirectory);
    }
}
