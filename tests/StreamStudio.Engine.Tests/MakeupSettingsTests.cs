using StreamStudio.Engine.Contracts.FaceLooks;
using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

public sealed class MakeupSettingsTests
{
    private static FaceLook Look(params string[] on)
    {
        var look = new FaceLook();
        foreach (var feature in on)
        {
            look.SetOn(feature, true);
        }

        return look;
    }

    [Fact]
    public void A_look_with_nothing_switched_on_changes_nothing_and_needs_nothing()
    {
        var settings = new MakeupSettings(new FaceLook(), 0.5, 20);

        Assert.True(settings.IsNeutral);
        Assert.Equal(MaskPlanes.None, settings.Needs);
        Assert.True(MakeupSettings.Neutral.IsNeutral);
        Assert.Equal(MaskPlanes.None, MakeupSettings.Neutral.Needs);
    }

    [Fact]
    public void A_look_with_everything_switched_on_but_no_strength_changes_nothing()
    {
        var look = Look("lips", "foundation");
        look.Intensity = 0;

        var settings = new MakeupSettings(look, 0.5, 20);

        Assert.True(settings.IsNeutral);
        Assert.Equal(MaskPlanes.None, settings.Needs);
    }

    [Fact]
    public void The_parts_of_the_face_a_look_draws_on_are_the_parts_it_needs()
    {
        var settings = new MakeupSettings(Look("lips", "blush"), 0.5, 20);

        Assert.False(settings.IsNeutral);
        Assert.Equal(MaskNeeds.For("lips") | MaskNeeds.For("blush"), settings.Needs);
    }

    [Fact]
    public void The_look_is_packed_for_the_video_effect_the_way_the_packer_does_it()
    {
        var look = Look("lips", "contour");
        look.SetNumber("lips", "opacity", 0.37);
        var expected = new float[MakeupUniforms.Floats];
        MakeupUniforms.Pack(look, expected);

        var settings = new MakeupSettings(look, 0.5, 20);

        Assert.Equal(MakeupUniforms.Floats, settings.Packed.Length);
        Assert.Equal(expected, settings.Packed);

        look.SetNumber("lips", "opacity", 0.9);
        Assert.NotEqual(settings.Packed, new MakeupSettings(look, 0.5, 20).Packed);
    }

    [Fact]
    public void Later_changes_to_the_look_do_not_reach_a_settings_already_made()
    {
        var look = Look("lips");
        var settings = new MakeupSettings(look, 0.5, 20);
        var packed = settings.Packed.ToArray();

        look.SetOn("lips", false);
        look.SetOn("brows", true);

        Assert.False(settings.IsNeutral);
        Assert.Equal(MaskNeeds.For("lips"), settings.Needs);
        Assert.Equal(packed, settings.Packed);
    }

    [Fact]
    public void The_shape_settings_come_from_the_look()
    {
        var look = Look("blush");
        look.SetNumber("blush", "size", 0.91);

        var settings = new MakeupSettings(look, 0.5, 20);

        Assert.Equal(FaceShape.From(look), settings.Shape);
        Assert.Equal(0.91f, settings.Shape.BlushSize, 0.001f);
    }

    [Theory]
    [InlineData(FaceLookWho.Everyone, false)]
    [InlineData(FaceLookWho.Main, true)]
    public void Only_the_main_face_is_followed_when_the_look_says_so(FaceLookWho who, bool mainOnly)
    {
        var look = Look("lips");
        look.Who = who;

        Assert.Equal(mainOnly, new MakeupSettings(look, 0.5, 20).MainOnly);
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(0.3, 0.3)]
    [InlineData(1.0, 1.0)]
    [InlineData(-2.0, 0.0)]
    [InlineData(7.0, 1.0)]
    [InlineData(double.NaN, 0.5)]
    [InlineData(double.PositiveInfinity, 0.5)]
    public void Steadiness_stays_between_none_and_all_and_falls_back_when_it_is_not_a_number(double given, double expected)
    {
        Assert.Equal((float)expected, new MakeupSettings(Look("lips"), given, 20).Steadiness, 0.0001f);
    }

    [Theory]
    [InlineData(12.0, 12.0)]
    [InlineData(1.0, 4.0)]
    [InlineData(100.0, 30.0)]
    [InlineData(0.0, 20.0)]
    [InlineData(-5.0, 20.0)]
    [InlineData(double.NaN, 20.0)]
    [InlineData(double.PositiveInfinity, 20.0)]
    public void The_faces_are_looked_at_between_the_slowest_and_the_fastest_rate_and_a_missing_rate_is_the_usual_one(double given, double expected)
    {
        var settings = new MakeupSettings(Look("lips"), 0.5, given);

        Assert.Equal(expected, settings.Rate, 0.0001);
        Assert.Equal(1 / expected, settings.Interval, 0.0001);
    }
}
