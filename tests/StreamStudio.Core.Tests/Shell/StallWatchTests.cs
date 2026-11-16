using System.Diagnostics;
using StreamStudio.Core.Shell;

namespace StreamStudio.Core.Tests.Shell;

public sealed class StallWatchTests
{
    private static readonly TimeSpan Threshold = TimeSpan.FromSeconds(5);

    [Fact]
    public void AWindowThatKeepsAnsweringIsNeverReported()
    {
        var watch = new StallWatch(Threshold);
        for (var second = 0; second < 30; second++)
        {
            Assert.Equal(new StallCheck(Ask: true), watch.Check(At(second)));
            watch.Answered(At(second + 0.01));
        }
    }

    [Fact]
    public void AFreezeIsReportedOnceAndItsEndSaysHowLongItLasted()
    {
        var watch = new StallWatch(Threshold);
        Assert.True(watch.Check(At(0)).Ask);

        // No second request piles up while the first waits, and nothing is said before five seconds.
        for (var second = 1; second < 5; second++)
        {
            Assert.Equal(new StallCheck(Ask: false), watch.Check(At(second)));
        }

        var frozen = watch.Check(At(5.5));
        Assert.False(frozen.Ask);
        Assert.Equal(5.5, frozen.StalledFor!.Value.TotalSeconds, precision: 3);

        for (var second = 6; second <= 12; second++)
        {
            Assert.Equal(new StallCheck(Ask: false), watch.Check(At(second)));
        }

        watch.Answered(At(12.5));
        var back = watch.Check(At(13));
        Assert.True(back.Ask);
        Assert.Null(back.StalledFor);
        Assert.Equal(12.5, back.AnsweredAfter!.Value.TotalSeconds, precision: 3);

        watch.Answered(At(13.01));
        Assert.Equal(new StallCheck(Ask: true), watch.Check(At(14)));
    }

    [Fact]
    public void TimeThePcSpentAsleepIsNotAFreeze()
    {
        var watch = new StallWatch(Threshold);
        Assert.True(watch.Check(At(0)).Ask);

        // The PC sleeps for an hour, and the window gets to the request only once it wakes up.
        Assert.Equal(new StallCheck(Ask: true), watch.Check(At(3600)));
        watch.Answered(At(3600.1));

        Assert.Equal(new StallCheck(Ask: true), watch.Check(At(3601)));
    }

    // Stopwatch timestamps; never zero, which would mean "nothing asked yet".
    private static long At(double seconds) => 1_000 + (long)(seconds * Stopwatch.Frequency);
}
