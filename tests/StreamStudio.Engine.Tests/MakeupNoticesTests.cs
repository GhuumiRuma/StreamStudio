using StreamStudio.Engine.Makeup;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Tests;

/// <summary>What the owner is told when makeup stops working, and that she is not told again and again.</summary>
public sealed class MakeupNoticesTests
{
    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void AFailedModelLoadAndOtherProblemsGetTheirOwnPlainWords()
    {
        var notices = new MakeupNotices(new ManualTime());

        var models = notices.For(EngineLogLevel.Error, "makeup", "The face models couldn't be loaded. System.IO.IOException: gone");
        var other = notices.For(EngineLogLevel.Error, "makeup", "The video effect didn't compile: nope");

        Assert.Equal(MakeupNotices.ModelsNotice, models);
        Assert.Equal(MakeupNotices.ProblemNotice, other);
        Assert.NotEqual(models, other);
    }

    [Fact]
    public void OnlyMakeupErrorsThatNeedHerAttentionAreTold()
    {
        var notices = new MakeupNotices(new ManualTime());

        Assert.Null(notices.For(EngineLogLevel.Warning, "makeup", "The makeup filter can't find faces because its models didn't load, so it leaves the picture alone."));
        Assert.Null(notices.For(EngineLogLevel.Info, "makeup", "The face models loaded in 200 ms."));
        Assert.Null(notices.For(EngineLogLevel.Error, "session", "The face models couldn't be loaded."));
        Assert.Null(notices.For(EngineLogLevel.Error, "makeup", "Looking for faces failed once; the tracking starts again. System.Exception: x"));
        Assert.Null(notices.For(EngineLogLevel.Error, "makeup", "Could not close the makeup filter cleanly. System.Exception: x"));
    }

    [Fact]
    public void TheSameProblemIsToldOnceAndThenAgainAfterAWhile()
    {
        var time = new ManualTime();
        var notices = new MakeupNotices(time);
        const string line = "The makeup filter failed while drawing. System.Exception: x";

        Assert.Equal(MakeupNotices.ProblemNotice, notices.For(EngineLogLevel.Error, "makeup", line));
        time.Now += TimeSpan.FromMinutes(9);
        Assert.Null(notices.For(EngineLogLevel.Error, "makeup", line));
        time.Now += TimeSpan.FromMinutes(2);
        Assert.Equal(MakeupNotices.ProblemNotice, notices.For(EngineLogLevel.Error, "makeup", line));
    }

    [Fact]
    public void TheWordsAreShortAndPlain()
    {
        foreach (var text in new[] { MakeupNotices.ModelsNotice, MakeupNotices.ProblemNotice })
        {
            Assert.True(text.Length < 200, text);
            foreach (var jargon in new[] { "error", "exception", "onnx", "http", "token" })
            {
                Assert.DoesNotContain(jargon, text, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
