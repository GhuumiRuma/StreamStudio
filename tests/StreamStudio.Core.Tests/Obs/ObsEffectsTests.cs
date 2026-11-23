using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Core.FaceLooks;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Obs;

public sealed class ObsEffectsTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void CatalogueShowsOnlyInstalledKindsForAChannel()
    {
        var available = ObsEffects.Available(["chroma_key_filter_v2", "gain_filter", "missing"], ObsEffectChannel.Video);

        var item = Assert.Single(available);
        Assert.Equal("chroma_key_filter_v2", item.Id);
        Assert.Equal("Green screen", item.FriendlyName);
    }

    [Fact]
    public void MakeupAndTouchUpIsAVideoEffectOnlyWhenTheEngineHasIt()
    {
        Assert.DoesNotContain(ObsEffects.Available(["chroma_key_filter_v2", "gain_filter"], ObsEffectChannel.Video), item => FaceLookFilter.IsMakeup(item.Id));

        var item = Assert.Single(ObsEffects.Available([FaceLookFilter.Kind, "gain_filter"], ObsEffectChannel.Video));
        Assert.Equal(FaceLookFilter.Kind, item.Id);
        Assert.Equal("Makeup and touch-up", item.FriendlyName);
        Assert.DoesNotContain(ObsEffects.Available([FaceLookFilter.Kind], ObsEffectChannel.Sound), sound => FaceLookFilter.IsMakeup(sound.Id));
    }

    [Theory]
    [InlineData("chroma_key_filter", "Green screen")]
    [InlineData("chroma_key_filter_v2", "Green screen")]
    [InlineData("noise_suppress_filter", "Remove background noise")]
    [InlineData("noise_suppress_filter_v2", "Remove background noise")]
    [InlineData("mask_filter", "Image mask / blend")]
    public void FriendlyNamesIncludeOlderIds(string kind, string expected)
    {
        Assert.Equal(expected, ObsEffects.FriendlyName(kind));
    }

    [Theory]
    [InlineData("#00ff00", 0x00ff00)]
    [InlineData("#0000ff", 0xff0000)]
    [InlineData("#ff00ff", 0xff00ff)]
    public void GreenScreenCustomColorsUseLibobsBgrOrder(string hex, int expected)
    {
        var settings = ObsEffects.GreenScreenSettings("custom", hex, 400, 80, 100);

        Assert.Equal(expected, settings["key_color"]!.GetValue<int>());
    }

    [Fact]
    public void GreenScreenRangesAreClamped()
    {
        var settings = ObsEffects.GreenScreenSettings("green", null, -2, 5000, 0);

        Assert.Equal(1, settings["similarity"]!.GetValue<int>());
        Assert.Equal(1000, settings["smoothness"]!.GetValue<int>());
        Assert.Equal(1, settings["spill"]!.GetValue<int>());
    }

    [Fact]
    public void PropertyFormParsesNestedFieldsAndTypedListItems()
    {
        var form = ObsPropertyForm.FromJson(Json("""
        {
          "sourceName":"Camera",
          "kind":"dshow_input",
          "properties":[
            {"name":"url","label":"URL","type":"text"},
            {"name":"enabled","label":"Enabled","type":"bool","value":true},
            {"name":"quality","label":"Quality","type":"list","listFormat":"Int","items":[{"name":"High","value":2,"enabled":false}]},
            {"name":"group","label":"Group","type":"group","children":[{"name":"amount","label":"Amount","type":"int","min":1,"max":10,"value":4}]}
          ]
        }
        """));

        Assert.Equal("Camera", form.SourceName);
        Assert.Equal(4, form.Properties.Count);
        Assert.True(form.Properties[1].Value!.Value.GetBoolean());
        Assert.False(form.Properties[2].Items[0].Enabled);
        Assert.Equal(4, form.Properties[3].Children[0].Value!.Value.GetInt32());
    }

    [Fact]
    public void FilterInfoParsesOrderEnabledAndSettings()
    {
        var filter = ObsSourceFilterInfo.FromJson(Json("""{"filterName":"Gate","filterKind":"noise_gate_filter","filterEnabled":false,"filterIndex":2,"filterSettings":{"close_threshold":-32}}"""));

        Assert.Equal("Gate", filter.Name);
        Assert.Equal("noise_gate_filter", filter.Kind);
        Assert.False(filter.Enabled);
        Assert.Equal(2, filter.Index);
        Assert.Equal(-32, filter.Settings.GetProperty("close_threshold").GetInt32());
    }
}
