using StreamStudio.Core.Common;

namespace StreamStudio.Core.Tests.Common;

public sealed class IoRetryTests
{
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(120);

    [Fact]
    public void A_failure_worth_retrying_is_tried_again_after_a_pause_and_the_last_one_comes_through()
    {
        var tries = 0;
        var pauses = new List<TimeSpan>();

        var thrown = Assert.Throws<IOException>(() => IoRetry.Run<int>(() => throw new IOException("try " + ++tries), 3, Pause, static ex => ex is IOException, pauses.Add));

        Assert.Equal(3, tries);
        Assert.Equal([Pause, Pause], pauses);
        Assert.Equal("try 3", thrown.Message);
    }

    [Fact]
    public void A_failure_not_worth_retrying_comes_through_straight_away()
    {
        var tries = 0;
        var pauses = new List<TimeSpan>();

        Assert.Throws<UnauthorizedAccessException>(() => IoRetry.Run<int>(() => { tries++; throw new UnauthorizedAccessException(); }, 5, Pause, static ex => ex is IOException, pauses.Add));

        Assert.Equal(1, tries);
        Assert.Empty(pauses);
    }

    [Fact]
    public async Task An_action_that_works_on_a_later_try_finishes_after_pausing_without_blocking()
    {
        var tries = 0;
        var pauses = new List<TimeSpan>();

        await IoRetry.RunAsync(
            () => { if (++tries < 3) throw new IOException(); },
            5,
            Pause,
            static ex => ex is IOException,
            (pause, _) => { pauses.Add(pause); return Task.CompletedTask; },
            TestContext.Current.CancellationToken);

        Assert.Equal(3, tries);
        Assert.Equal([Pause, Pause], pauses);
    }

    [Fact]
    public void Looking_for_something_pauses_after_every_try_that_finds_nothing()
    {
        var tries = 0;
        var pauses = new List<TimeSpan>();

        Assert.Null(IoRetry.UntilFound<string>(() => { tries++; return null; }, 4, Pause, pauses.Add));
        Assert.Equal(4, tries);
        Assert.Equal(4, pauses.Count);

        Assert.Equal("found", IoRetry.UntilFound(() => ++tries == 6 ? "found" : null, 4, Pause, pauses.Add));
    }
}