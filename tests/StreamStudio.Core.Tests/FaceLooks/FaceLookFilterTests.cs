using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Core.FaceLooks;
using StreamStudio.Engine.Contracts.FaceLooks;

namespace StreamStudio.Core.Tests.FaceLooks;

/// <summary>The makeup and touch-up filter as the app sets it: the settings it is given and the ones read back.</summary>
public sealed class FaceLookFilterTests
{
    private static JsonElement Json(JsonNode node) => JsonDocument.Parse(node.ToJsonString()).RootElement.Clone();

    [Fact]
    public void The_settings_hold_the_look_as_text_the_two_tracking_numbers_and_whether_the_camera_is_held_back()
    {
        var settings = Json(FaceLookFilter.Settings(FaceLookPresets.Create("Glam")!, 0.8, 12));

        Assert.Equal(["look", "steadiness", "rate", "holdBack"], settings.EnumerateObject().Select(p => p.Name));
        Assert.Equal(JsonValueKind.String, settings.GetProperty("look").ValueKind);
        Assert.Equal(JsonValueKind.Number, settings.GetProperty("steadiness").ValueKind);
        Assert.Equal(JsonValueKind.Number, settings.GetProperty("rate").ValueKind);
        Assert.Equal(JsonValueKind.True, settings.GetProperty("holdBack").ValueKind);
        Assert.True(FaceLook.TryParse(settings.GetProperty("look").GetString(), out _));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Holding_the_camera_back_is_read_back_as_given(bool holdBack)
    {
        var settings = Json(FaceLookFilter.Settings(new FaceLook(), 0.5, 30, holdBack));

        Assert.Equal(holdBack, FaceLookFilter.HoldBackFrom(settings));
    }

    [Fact]
    public void A_filter_saved_before_there_was_a_choice_holds_the_camera_back()
    {
        Assert.True(FaceLookFilter.HoldBackFrom(Json(new JsonObject { ["look"] = "{}", ["steadiness"] = 0.5, ["rate"] = 30 })));
    }

    [Fact]
    public void What_is_given_to_the_filter_is_what_is_read_back()
    {
        var look = FaceLookPresets.Create("Night out")!;
        look.Who = FaceLookWho.Main;
        look.Intensity = 0.6;

        var settings = Json(FaceLookFilter.Settings(look, 0.8, 12));

        Assert.True(FaceLookFilter.LookFrom(settings).SameSettingsAs(look));
        Assert.Equal("Night out", FaceLookFilter.LookFrom(settings).Name);
        Assert.Equal(0.8, FaceLookFilter.SteadinessFrom(settings));
        Assert.Equal(12, FaceLookFilter.RateFrom(settings));
    }

    [Fact]
    public void The_tracking_settings_are_kept_in_their_ranges()
    {
        Assert.Equal(0, FaceLookFilter.CleanSteadiness(-3));
        Assert.Equal(1, FaceLookFilter.CleanSteadiness(9));
        Assert.Equal(FaceLookFilter.DefaultSteadiness, FaceLookFilter.CleanSteadiness(double.NaN));
        Assert.Equal(FaceLookFilter.SlowestRate, FaceLookFilter.CleanRate(1));
        Assert.Equal(FaceLookFilter.FastestRate, FaceLookFilter.CleanRate(500));
        Assert.Equal(FaceLookFilter.DefaultRate, FaceLookFilter.CleanRate(0));
        Assert.Equal(FaceLookFilter.DefaultRate, FaceLookFilter.CleanRate(-5));
        Assert.Equal(FaceLookFilter.DefaultRate, FaceLookFilter.CleanRate(double.PositiveInfinity));
        Assert.Equal(15, FaceLookFilter.CleanRate(15));

        var settings = Json(FaceLookFilter.Settings(new FaceLook(), 7, 1000));
        Assert.Equal(1, settings.GetProperty("steadiness").GetDouble());
        Assert.Equal(FaceLookFilter.FastestRate, settings.GetProperty("rate").GetDouble());
    }

    [Fact]
    public void A_filter_with_nothing_readable_has_every_effect_off_and_the_usual_tracking()
    {
        foreach (var settings in new[] { new JsonObject(), new JsonObject { ["look"] = "not json", ["steadiness"] = "x", ["rate"] = false } })
        {
            var element = Json(settings);

            Assert.True(FaceLookFilter.LookFrom(element).IsNeutral);
            Assert.Equal(FaceLookFilter.DefaultSteadiness, FaceLookFilter.SteadinessFrom(element));
            Assert.Equal(FaceLookFilter.DefaultRate, FaceLookFilter.RateFrom(element));
        }
    }

    [Fact]
    public void A_new_filter_starts_with_a_light_natural_look()
    {
        var settings = Json(FaceLookFilter.NewSettings());

        var look = FaceLookFilter.LookFrom(settings);
        Assert.False(look.IsNeutral);
        Assert.Equal(FaceLookFilter.StarterPreset, look.Name);
        Assert.True(look.SameSettingsAs(FaceLookPresets.Create(FaceLookFilter.StarterPreset)!));
        Assert.Equal(FaceLookFilter.DefaultSteadiness, FaceLookFilter.SteadinessFrom(settings));
        Assert.Equal(FaceLookFilter.DefaultRate, FaceLookFilter.RateFrom(settings));
    }

    [Fact]
    public void Only_the_makeup_kind_is_the_makeup_filter()
    {
        Assert.True(FaceLookFilter.IsMakeup("streamstudio_makeup"));
        Assert.False(FaceLookFilter.IsMakeup("color_filter_v2"));
        Assert.False(FaceLookFilter.IsMakeup("STREAMSTUDIO_MAKEUP"));
        Assert.False(FaceLookFilter.IsMakeup(null));
    }
}
