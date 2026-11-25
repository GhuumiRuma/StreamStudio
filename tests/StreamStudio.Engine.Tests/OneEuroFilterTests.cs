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

    [Fact]
    public void A_weight_is_needed_for_every_number_or_none()
    {
        Assert.Throws<ArgumentException>(() => new OneEuroFilter(3, [1f, 1f]));
    }

    // What the tracker asks for: a gate of 0.12 face widths a second, beta of 60, and a trail of 3 to 12 thousandths of a face width.
    private const float Unit = 300f;
    private const float Beta = 60f;
    private const float Gate = 0.12f;

    [Theory]
    [InlineData(0f, 3f)]
    [InlineData(0.5f, 3f)]
    [InlineData(1f, 3f)]
    public void A_sudden_move_is_mostly_caught_up_with_in_a_single_picture(float steadiness, float mostLeft)
    {
        // A tenth of the face's width in one picture: a head that is jerked, or a lid that shuts. It used to take three or four.
        var step = Step(30f);

        var shown = Follow(step, steadiness, 1f, 0f);

        Assert.True(30f - shown[Lead] < mostLeft, $"{30f - shown[Lead]} px left after one picture");
    }

    [Theory]
    [InlineData(0f, 0.8f)]
    [InlineData(0.5f, 1.3f)]
    [InlineData(1f, 1.55f)]
    public void A_blink_sized_move_is_followed_closely_at_any_steadiness(float steadiness, float mostOff)
    {
        var blink = Blink();

        var off = Rms(blink, Follow(blink, steadiness, 1f, 0f));

        Assert.True(off < mostOff, $"{off} px off on average");
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(0.5f)]
    public void Numbers_given_more_weight_follow_a_blink_closer(float steadiness)
    {
        var blink = Blink();

        var plain = Rms(blink, Follow(blink, steadiness, 1f, 0f));
        var tight = Rms(blink, Follow(blink, steadiness, 2f, 0f));

        Assert.True(tight < plain * 0.8f, $"plain {plain}, tight {tight}");
    }

    [Fact]
    public void Numbers_given_less_weight_hold_stiller()
    {
        var rest = new float[600];

        var plain = Rms(rest, Follow(rest, 0.5f, 1f, 1.5f), 60);
        var calm = Rms(rest, Follow(rest, 0.5f, 0.5f, 1.5f), 60);

        Assert.True(calm < plain * 0.85f, $"plain {plain}, calm {calm}");
    }

    [Fact]
    public void Small_wobbles_below_the_gate_do_not_loosen_the_filter()
    {
        var rest = new float[600];

        var gated = Rms(rest, Follow(rest, 0.5f, 1f, 1.5f), 60);
        var open = Rms(rest, Follow(rest, 0.5f, 1f, 1.5f, gate: 0f), 60);

        Assert.True(gated < open * 0.75f, $"gated {gated}, open {open}");
    }

    [Fact]
    public void The_calmest_setting_holds_a_wobbling_number_stiller_than_it_used_to()
    {
        var rest = new float[600];

        var off = Rms(rest, Follow(rest, 1f, 1f, 1.5f), 60);

        Assert.True(off < 0.27f, $"{off} px off on average");
    }

    [Theory]
    [InlineData(1f, 17f)]
    [InlineData(2f, 18.5f)]
    [InlineData(0.5f, 14f)]
    public void A_number_never_trails_the_new_one_by_more_than_the_cap_and_a_higher_weight_shortens_it(float weight, float shown)
    {
        // With no speed-up at all the steadied number would crawl; the cap is 0.01 of 300, so 3 px, divided by the weight.
        var filter = new OneEuroFilter(1, [weight]);
        filter.Apply(new float[] { 0f }, Frame, 0.5f, 0f, Unit, 0f, 0.01f);

        float[] values = [20f];
        filter.Apply(values, Frame, 0.5f, 0f, Unit, 0f, 0.01f);

        Assert.Equal(shown, values[0], 0.001f);
    }

    [Fact]
    public void Without_a_cap_the_same_number_crawls()
    {
        var filter = new OneEuroFilter(1);
        filter.Apply(new float[] { 0f }, Frame, 0.5f, 0f, Unit);

        float[] values = [20f];
        filter.Apply(values, Frame, 0.5f, 0f, Unit);

        Assert.InRange(values[0], 2f, 3f);
    }

    private const int Lead = 40;

    // How the steadied number moves when the numbers are fed in: the tracker's settings for this steadiness, and this many px of noise.
    private static float[] Follow(float[] truth, float steadiness, float weight, float noise, float gate = Gate)
    {
        var filter = new OneEuroFilter(1, [weight]);
        var wobble = new Random(1);
        var minCutoff = 4f * MathF.Pow(0.125f, steadiness);
        var cap = 0.003f + 0.009f * steadiness;
        var shown = new float[truth.Length];
        for (var i = 0; i < truth.Length; i++)
        {
            float[] values = [truth[i] + noise * ((float)wobble.NextDouble() - 0.5f) * 2f];
            filter.Apply(values, Frame, minCutoff, Beta, Unit, gate, cap);
            shown[i] = values[0];
        }

        return shown;
    }

    // Still, then 30 px at once.
    private static float[] Step(float height)
    {
        var truth = new float[Lead + 20];
        Array.Fill(truth, height, Lead, 20);
        return truth;
    }

    // Still, then a 9 px move out over two pictures and back over two: about as quick as an eye closing and opening.
    private static float[] Blink()
    {
        var truth = new float[Lead + 12];
        truth[Lead] = 4.5f;
        truth[Lead + 1] = 9f;
        truth[Lead + 2] = 4.5f;
        return truth;
    }

    private static float Rms(float[] truth, float[] shown, int from = Lead)
    {
        double total = 0;
        for (var i = from; i < truth.Length; i++)
            total += (shown[i] - truth[i]) * (shown[i] - truth[i]);

        return (float)Math.Sqrt(total / (truth.Length - from));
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
