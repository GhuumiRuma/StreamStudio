using StreamStudio.Core.Common;

namespace StreamStudio.Core.Tests.Common;

public sealed class BackoffScheduleTests
{
    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 5)]
    [InlineData(3, 10)]
    [InlineData(4, 10)]
    [InlineData(50, 10)]
    public void Each_failure_in_a_row_waits_the_next_step_and_the_last_step_repeats(int failuresInRow, double seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), BackoffSchedule.FromSeconds(2, 5, 10).Delay(failuresInRow));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void No_failures_yet_waits_the_first_step(int failuresInRow)
    {
        Assert.Equal(TimeSpan.FromMilliseconds(500), BackoffSchedule.FromSeconds(0.5, 2).Delay(failuresInRow));
    }

    [Fact]
    public void A_schedule_needs_a_step()
    {
        Assert.Throws<ArgumentException>(() => new BackoffSchedule([]));
    }
}