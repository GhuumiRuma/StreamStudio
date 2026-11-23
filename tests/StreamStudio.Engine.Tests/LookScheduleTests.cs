using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

public sealed class LookScheduleTests
{
    // Pictures per second, looks asked for per second, and the looks per second that should come of it. The pictures can't be
    // looked at more than once each, so when they come slower than the looks are asked for, they set the pace.
    [Theory]
    [InlineData(30, 20, 20)]
    [InlineData(30, 30, 30)]
    [InlineData(60, 30, 30)]
    [InlineData(60, 20, 20)]
    [InlineData(25, 20, 20)]
    [InlineData(24, 4, 4)]
    [InlineData(24, 30, 24)]
    public void Looks_come_as_often_as_asked_however_the_pictures_happen_to_fall(double pictures, double asked, double expected)
    {
        const double Seconds = 20;

        var looks = Looks(pictures, 1 / asked, Seconds);

        Assert.Equal(expected * Seconds, looks, expected * Seconds * 0.03);
    }

    [Fact]
    public void The_first_look_is_due_at_once_and_the_next_one_an_interval_later()
    {
        var schedule = new LookSchedule();

        schedule.Picture(100.00);
        Assert.True(schedule.IsDue);
        schedule.Took(0.1);

        schedule.Picture(100.03);
        Assert.False(schedule.IsDue);
        schedule.Picture(100.06);
        Assert.False(schedule.IsDue);
        schedule.Picture(100.09);
        Assert.True(schedule.IsDue);
    }

    [Fact]
    public void A_look_that_had_to_wait_is_made_up_for_so_the_looks_keep_their_rhythm()
    {
        var schedule = new LookSchedule();
        schedule.Picture(0.00);
        schedule.Took(0.1);
        schedule.Picture(0.05);
        schedule.Picture(0.10);
        Assert.True(schedule.IsDue);

        // The face thread was busy, so the look is only taken at 0.15, but the one after it is still due at 0.2, not 0.25.
        schedule.Picture(0.15);
        schedule.Took(0.1);
        schedule.Picture(0.175);
        Assert.False(schedule.IsDue);
        schedule.Picture(0.20);
        Assert.True(schedule.IsDue);
    }

    [Fact]
    public void After_a_long_pause_it_starts_afresh_instead_of_rushing_to_catch_up()
    {
        const double Interval = 0.05;
        var schedule = new LookSchedule();
        var now = 0.0;
        for (var i = 0; i < 30; i++)
        {
            schedule.Picture(now += 1 / 30.0);
            if (schedule.IsDue)
                schedule.Took(Interval);
        }

        // Nothing is drawn for two seconds, then the pictures carry on.
        now += 2;
        var looks = 0;
        for (var i = 0; i < 10; i++)
        {
            schedule.Picture(now += 1 / 30.0);
            if (!schedule.IsDue)
                continue;

            schedule.Took(Interval);
            looks++;
        }

        // Ten pictures are a third of a second: about seven looks at twenty a second, not one for every picture.
        Assert.InRange(looks, 5, 8);
    }

    [Fact]
    public void Starting_again_makes_a_look_due_at_once_and_counts_the_interval_from_there()
    {
        var schedule = new LookSchedule();
        schedule.Picture(0.00);
        schedule.Took(0.2);
        schedule.Picture(0.05);
        Assert.False(schedule.IsDue);

        schedule.Restart();
        Assert.True(schedule.IsDue);
        schedule.Took(0.2);

        schedule.Picture(0.10);
        Assert.False(schedule.IsDue);
        schedule.Picture(0.20);
        Assert.False(schedule.IsDue);
        schedule.Picture(0.25);
        Assert.True(schedule.IsDue);
    }

    // The looks taken in a stretch of pictures that come at a steady rate, but each a few thousandths of a second early or
    // late as real ones are, taking a look at each picture one is due at.
    private static int Looks(double picturesPerSecond, double interval, double seconds)
    {
        var schedule = new LookSchedule();
        var noise = new Random(7);
        var looks = 0;
        var pictures = (int)(seconds * picturesPerSecond);
        for (var i = 0; i < pictures; i++)
        {
            schedule.Picture(i / picturesPerSecond + (noise.NextDouble() - 0.5) * 0.004);
            if (!schedule.IsDue)
                continue;

            schedule.Took(interval);
            looks++;
        }

        return looks;
    }
}
