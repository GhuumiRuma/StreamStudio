using StreamStudio.Core.Recording;

namespace StreamStudio.Core.Tests.Recording;

/// <summary>What she calls a recorded sound is made safe to use as a file's name.</summary>
public sealed class RecordingNamesTests
{
    [Theory]
    [InlineData("Door knock", "Door knock")]
    [InlineData("  Door   knock  ", "Door knock")]
    [InlineData("Café ñandú 🎉", "Café ñandú 🎉")]
    [InlineData("a/b\\c:d*e?f\"g<h>i|j", "a b c d e f g h i j")]
    [InlineData("a\tb\nc\r\nd", "a b c d")]
    [InlineData("..\\..\\evil", ".. .. evil")]
    [InlineData("Boom...", "Boom")]
    [InlineData("Boom. . ", "Boom")]
    [InlineData("a.b.", "a.b")]
    public void A_name_is_cleaned_up_to_something_a_file_can_be_called(string typed, string expected) =>
        Assert.Equal(expected, RecordingNames.Sanitize(typed));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("    ")]
    [InlineData("???")]
    [InlineData("...")]
    [InlineData(" . ")]
    [InlineData("\t\n")]
    public void Nothing_left_is_the_default_name(string? typed) =>
        Assert.Equal("My recording", RecordingNames.Sanitize(typed));

    [Theory]
    [InlineData("CON", "My CON")]
    [InlineData("con", "My con")]
    [InlineData("Nul", "My Nul")]
    [InlineData("COM1", "My COM1")]
    [InlineData("lpt9", "My lpt9")]
    [InlineData("COM²", "My COM²")]
    [InlineData("AUX.", "My AUX")]
    [InlineData("CON.test", "My CON.test")]
    [InlineData("Con ", "My Con")]
    [InlineData("PRN", "My PRN")]
    public void A_name_windows_keeps_for_itself_gets_a_word_in_front(string typed, string expected) =>
        Assert.Equal(expected, RecordingNames.Sanitize(typed));

    [Theory]
    [InlineData("CONSOLE")]
    [InlineData("COM0")]
    [InlineData("COM10")]
    [InlineData("LPT")]
    [InlineData("My CON")]
    [InlineData("NULL")]
    public void A_name_that_only_looks_like_one_is_left_alone(string typed) =>
        Assert.Equal(typed, RecordingNames.Sanitize(typed));

    [Fact]
    public void A_long_name_is_cut_to_sixty_characters()
    {
        Assert.Equal(60, RecordingNames.MaxLength);
        Assert.Equal(new string('a', 60), RecordingNames.Sanitize(new string('a', 100)));
        Assert.Equal(new string('a', 60), RecordingNames.Sanitize(new string('a', 60)));
    }

    [Fact]
    public void The_cut_never_splits_a_character_in_two_or_leaves_a_space_at_the_end()
    {
        var emoji = new string('a', 59) + "🎉" + "b";
        var spaced = new string('a', 59) + " " + new string('b', 10);

        var cutEmoji = RecordingNames.Sanitize(emoji);

        Assert.Equal(new string('a', 59), cutEmoji);
        Assert.False(char.IsHighSurrogate(cutEmoji[^1]));
        Assert.Equal(new string('a', 59), RecordingNames.Sanitize(spaced));
    }

    [Fact]
    public void Stream_and_clip_files_put_the_timestamp_before_the_safe_stream_title()
    {
        var timestamp = new DateTimeOffset(2026, 12, 5, 15, 36, 51, TimeSpan.Zero);

        Assert.Equal("Stream-2026-12-05-153651-Raid night cozy run 🎮.mp4",
            RecordingNames.StreamFileName(timestamp, "  Raid night: cozy / run 🎮  "));
        Assert.Equal("Clip-2026-12-05-153651-Raid night cozy run 🎮.mp4",
            RecordingNames.ClipFileName(timestamp, "  Raid night: cozy / run 🎮  "));
        Assert.Equal("Stream-2026-12-05-153651-Stream.mp4",
            RecordingNames.StreamFileName(timestamp, null));
    }

    [Fact]
    public void An_existing_stream_file_gets_a_number_instead_of_a_random_id()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "ss-stream-name-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var fileName = RecordingNames.StreamFileName(
                new DateTimeOffset(2026, 12, 5, 15, 36, 51, TimeSpan.Zero), "Raid night");
            File.WriteAllBytes(Path.Combine(root, fileName), [1]);

            var next = RecordingNames.AvailableFile(root, fileName);

            Assert.Equal(Path.Combine(root, fileName[..^4] + "-2.mp4"), next);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Whatever_she_types_the_result_is_a_name_a_file_can_have()
    {
        var invalid = Path.GetInvalidFileNameChars();
        var nasty = new[]
        {
            "con", "a<b", "x" + new string('.', 80), "\u0001\u0002", "..", ".", "COM1.", new string('\\', 70),
            string.Concat(Enumerable.Repeat("😀", 31)), "a" + new string(' ', 200) + "b", "name\0withnull", "trailing space ",
        };

        foreach (var typed in nasty)
        {
            var name = RecordingNames.Sanitize(typed);

            Assert.NotEmpty(name);
            Assert.InRange(name.Length, 1, RecordingNames.MaxLength);
            Assert.DoesNotContain(name, character => Array.IndexOf(invalid, character) >= 0);
            Assert.False(name.EndsWith(' ') || name.EndsWith('.'), $"'{name}' ends with a space or a dot.");
            Assert.False(char.IsHighSurrogate(name[^1]), $"'{name}' ends half way through a character.");
        }
    }
}
