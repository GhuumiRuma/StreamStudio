using StreamStudio.Core.Presentation.Recording;
using StreamStudio.Core.Recording;

namespace StreamStudio.Core.Tests.Recording;

public sealed class CommentaryCutsTests
{
    private static readonly CommentaryEditOptions CutOnly = new(CutPauses: true, MinPauseSeconds: 1, SplitAtMarks: false);

    [Fact]
    public void Reads_silences_including_one_still_open_at_the_end()
    {
        const string output = """
            [silencedetect @ 0000020] silence_start: 0
            [silencedetect @ 0000020] silence_end: 2.5 | silence_duration: 2.5
            size=N/A time=00:00:30.00 bitrate=N/A speed= 300x
            [silencedetect @ 0000020] silence_start: 10.25
            [silencedetect @ 0000020] silence_end: 14 | silence_duration: 3.75
            [silencedetect @ 0000020] silence_start: 27.5
            """;

        Assert.Equal([new EditSegment(0, 2.5), new EditSegment(10.25, 14), new EditSegment(27.5, 30)], CommentaryCuts.ParseSilences(output, 30));
    }

    [Fact]
    public void Cuts_long_pauses_but_keeps_a_little_breathing_room_around_her_words()
    {
        var silences = new[] { new EditSegment(0, 2.5), new EditSegment(10, 14), new EditSegment(20, 20.6), new EditSegment(27.5, 30) };

        var keep = CommentaryCuts.Build(30, silences, [], CutOnly)!;

        // The opening and closing silences go entirely; the short 0.6 s pause stays.
        Assert.Equal(
            [new EditSegment(2.5 - CommentaryCuts.LeadIn, 10 + CommentaryCuts.TailOut), new EditSegment(14 - CommentaryCuts.LeadIn, 27.5 + CommentaryCuts.TailOut)],
            keep);
    }

    [Fact]
    public void Splits_at_her_marks_inside_kept_pieces_and_ignores_marks_in_cut_pauses()
    {
        var keep = CommentaryCuts.Build(30, [new EditSegment(10, 14)], [5, 12, 20], CutOnly with { SplitAtMarks = true })!;

        Assert.Equal([new EditSegment(0, 5), new EditSegment(5, 10 + CommentaryCuts.TailOut), new EditSegment(14 - CommentaryCuts.LeadIn, 20), new EditSegment(20, 30)], keep);
    }

    [Fact]
    public void Nothing_to_change_opens_the_whole_video()
    {
        Assert.Null(CommentaryCuts.Build(30, [new EditSegment(5, 5.4)], [], CutOnly));
        Assert.Null(CommentaryCuts.Build(30, [], [0.05, 29.95], new CommentaryEditOptions(CutPauses: false, SplitAtMarks: true)));
        Assert.Null(CommentaryCuts.Build(30, [new EditSegment(0, 30)], [], CutOnly));
    }

    [Fact]
    public void Tiny_pieces_between_pauses_are_dropped()
    {
        var keep = CommentaryCuts.Build(30, [new EditSegment(5, 10), new EditSegment(10.2, 15)], [], CutOnly)!;

        Assert.Equal([new EditSegment(0, 5 + CommentaryCuts.TailOut), new EditSegment(15 - CommentaryCuts.LeadIn, 30)], keep);
    }

    [Fact]
    public void Recording_words_stay_plain()
    {
        Assert.Equal("0:07", RecordWords.Clock(TimeSpan.FromSeconds(7.9)));
        Assert.Equal("12:04", RecordWords.Clock(TimeSpan.FromSeconds(724)));
        Assert.Equal("1:02:03", RecordWords.Clock(TimeSpan.FromSeconds(3723)));
        var lines = new List<string>
        {
            RecordWords.Marks(0), RecordWords.Marks(1), RecordWords.Marks(3),
            RecordWords.PlanResult(new CommentaryEditPlan([new(0, 5), new(9, 20)], 20, 4, null), 2),
            RecordWords.PlanResult(CommentaryEditPlan.Unchanged(20), 1),
            RecordWords.PlanResult(CommentaryEditPlan.Unchanged(0, problem: "x"), 1),
        };
        lines.AddRange(CommentaryEditOptions.PauseChoices.Select(RecordWords.PauseChoice));
        foreach (var phase in Enum.GetValues<StreamRecordingPhase>())
        {
            lines.Add(RecordWords.Headline(new OfflineRecordingStatus(phase)));
            lines.Add(RecordWords.Headline(new OfflineRecordingStatus(phase, "a.mp4", Paused: true)));
        }

        string[] jargon = ["error", "http", "oauth", "token", "scope", "401", "ffmpeg", "silencedetect", "segment", "track 2"];
        Assert.All(lines, line => Assert.All(jargon, word => Assert.DoesNotContain(word, line, StringComparison.OrdinalIgnoreCase)));
    }
}
