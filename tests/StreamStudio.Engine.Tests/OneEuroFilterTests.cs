using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

public sealed class OneEuroFilterTests
{
    private const float Frame = 1f / 24f;

    [Fact]
    public void The_first_numbers_pass_straight_through()
    {
        var filter = new OneEuroFilter(3);
        float[] values = [10f, 20f, 30f];

        filter.Apply(values, Frame, 1f, 20f, 100f);

        Assert.Equal([10f, 20f, 30f], values);
    }

    [Fact]
    public void Numbers_that_only_wobble_are_steadied_and_a_lower_cutoff_steadies_them_more()
    {
        var calm = Spread(0.5f);
        var lively = Spread(4f);

        Assert.True(calm < 0.4f, $"calm {calm}");
        Assert.True(calm < lively * 0.7f, $"calm {calm}, lively {lively}");
        Assert.True(lively < 0.9f, $"lively {lively}");
    }

    [Fact]
    public void A_steady_move_is_followed_closely_even_with_the_lowest_cutoff()
    {
        var filter = new OneEuroFilter(1);
        var shown = 0f;
        var truth = 0f;
        for (var i = 0; i < 60; i++)
        {
            truth = i * 10f;
            float[] values = [truth];
            filter.Apply(values, Frame, 0.5f, 20f, 160f);
            shown = values[0];
        }

        Assert.InRange(truth - shown, 0f, 6f);
    }

    [Fact]
    public void After_a_reset_the_next_numbers_are_taken_as_they_are()
    {
        var filter = new OneEuroFilter(1);
        for (var i = 0; i < 10; i++)
            filter.Apply(new float[] { 5f }, Frame, 0.5f, 20f, 100f);

        filter.Reset();
        float[] values = [500f];
        filter.Apply(values, Frame, 0.5f, 20f, 100f);

        Assert.Equal(500f, values[0]);
    }

    [Fact]
    public void A_long_gap_between_pictures_does_not_throw_the_numbers_off()
    {
        var filter = new OneEuroFilter(1);
        filter.Apply(new float[] { 0f }, Frame, 0.5f, 20f, 100f);

        float[] values = [100f];
        filter.Apply(values, 30f, 0.5f, 20f, 100f);

        Assert.InRange(values[0], 0f, 100f);
    }

    // How far the steadied numbers stray from the truth when the input wobbles by up to half a pixel.
    private static float Spread(float minCutoff)
    {
        var filter = new OneEuroFilter(1);
        var noise = new Random(3);
        double total = 0;
        const int Pictures = 400;
        for (var i = 0; i < Pictures + 40; i++)
        {
            float[] values = [100f + ((float)noise.NextDouble() - 0.5f)];
            filter.Apply(values, Frame, minCutoff, 20f, 400f);
            if (i >= 40)
                total += (values[0] - 100f) * (values[0] - 100f);
        }

        return (float)Math.Sqrt(total / Pictures);
    }
}
