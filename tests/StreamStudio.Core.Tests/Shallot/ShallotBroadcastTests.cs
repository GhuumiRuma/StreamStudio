using System.Text.Json;
using StreamStudio.Core.Shallot;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Shallot;

public sealed class ShallotBroadcastTests
{
    private static ShallotState SelectedDefault()
    {
        var state = ShallotState.CreateDefault();
        state.SelectedRundownId = state.Rundown[0].Id;
        return state;
    }

    [Fact]
    public void Takes_managed_graphics_without_copying_private_script()
    {
        var studio = new StudioState();
        var shallot = SelectedDefault();
        shallot.Graphics.UseTicker = true;
        var story = shallot.Selected!;
        story.Script = "PRIVATE SCRIPT THAT MUST STAY LOCAL";
        shallot.Graphics.NetworkBug = "SHALLOT 24";
        shallot.Graphics.TickerLabel = "LATEST";
        shallot.Graphics.TickerLines = ["First headline", "Second headline"];
        shallot.Graphics.TickerSpeed = 180;

        ShallotBroadcast.Take(studio, shallot, story, DateTimeOffset.UtcNow);

        Assert.Collection(
            studio.Texts.OrderBy(text => text.Name),
            lower => Assert.Equal((TextKind.LowerThird, story.Presenter, "Studio desk", true), (lower.Kind, lower.Text, lower.Subtitle, lower.Visible)),
            bug => Assert.Equal((TextKind.Banner, "SHALLOT 24"), (bug.Kind, bug.Text)),
            ticker => Assert.Equal((TextKind.Ticker, 180d, true), (ticker.Kind, ticker.TickerSpeed, ticker.Text.Contains("First headline"))));
        var payload = JsonSerializer.Serialize(studio, StudioJson.Wire);
        Assert.Contains("First headline", payload);
        Assert.DoesNotContain("PRIVATE SCRIPT", payload);
    }

    [Fact]
    public void Reuses_managed_items_and_preserves_layout()
    {
        var studio = new StudioState();
        var shallot = SelectedDefault();
        shallot.Graphics.UseTicker = true;
        var story = shallot.Selected!;
        ShallotBroadcast.Take(studio, shallot, story, DateTimeOffset.UtcNow);
        var lowerId = shallot.Graphics.LowerThirdTextId;
        var before = studio.Texts.Single(text => text.Id == lowerId).Box.Clone();

        studio.Texts.Single(text => text.Id == lowerId).Box.X = 123;
        story.Presenter = "New presenter";
        ShallotBroadcast.TakeLowerThird(studio, shallot, story, DateTimeOffset.UtcNow.AddSeconds(1));

        var lower = studio.Texts.Single(text => text.Id == lowerId);
        Assert.Equal(3, studio.Texts.Count);
        Assert.Equal(123, lower.Box.X);
        Assert.Equal(before.Width, lower.Box.Width);
        Assert.Equal("New presenter", lower.Text);
    }

    [Fact]
    public void Hides_only_the_managed_graphics()
    {
        var studio = new StudioState { Texts = [new TextItem { Id = "mine", Visible = true }] };
        var shallot = SelectedDefault();
        shallot.Graphics.UseTicker = true;
        ShallotBroadcast.Take(studio, shallot, shallot.Selected!, DateTimeOffset.UtcNow);

        ShallotBroadcast.Hide(studio, shallot, bug: true, lowerThird: true, ticker: false);

        Assert.True(studio.Texts.Single(text => text.Id == "mine").Visible);
        Assert.False(studio.Texts.Single(text => text.Id == shallot.Graphics.NetworkBugTextId).Visible);
        Assert.False(studio.Texts.Single(text => text.Id == shallot.Graphics.LowerThirdTextId).Visible);
        Assert.True(studio.Texts.Single(text => text.Id == shallot.Graphics.TickerTextId).Visible);
    }

    [Fact]
    public void Taking_news_off_air_clears_the_story_and_hides_only_news_graphics()
    {
        var studio = new StudioState { Texts = [new TextItem { Id = "mine", Visible = true }] };
        var shallot = SelectedDefault();
        shallot.Graphics.UseTicker = true;
        shallot.OnAirRundownId = shallot.Selected!.Id;
        ShallotBroadcast.Take(studio, shallot, shallot.Selected, DateTimeOffset.UtcNow);

        ShallotBroadcast.TakeOffAir(studio, shallot);

        Assert.Null(shallot.OnAirRundownId);
        Assert.True(studio.Texts.Single(text => text.Id == "mine").Visible);
        Assert.All(studio.Texts.Where(text => text.Id != "mine"), text => Assert.False(text.Visible));

        ShallotBroadcast.Take(studio, shallot, shallot.Selected!, DateTimeOffset.UtcNow);
        Assert.All(studio.Texts.Where(text => text.Id != "mine"), text => Assert.True(text.Visible));
    }

    [Fact]
    public void Full_take_hides_managed_graphics_that_are_no_longer_enabled()
    {
        var studio = new StudioState();
        var shallot = SelectedDefault();
        shallot.Graphics.UseTicker = true;
        ShallotBroadcast.Take(studio, shallot, shallot.Selected!, DateTimeOffset.UtcNow);
        shallot.Graphics.UseNetworkBug = false;
        shallot.Graphics.UseLowerThird = false;
        shallot.Graphics.UseTicker = false;

        ShallotBroadcast.Take(studio, shallot, shallot.Selected!, DateTimeOffset.UtcNow.AddSeconds(1));

        var managed = studio.Texts.Where(text =>
            text.Id == shallot.Graphics.NetworkBugTextId
            || text.Id == shallot.Graphics.LowerThirdTextId
            || text.Id == shallot.Graphics.TickerTextId).ToArray();
        Assert.Equal(3, managed.Length);
        Assert.All(managed, text => Assert.False(text.Visible));
    }

    [Fact]
    public void Selective_take_leaves_disabled_unrequested_graphics_alone()
    {
        var studio = new StudioState();
        var shallot = SelectedDefault();
        shallot.Graphics.UseTicker = true;
        ShallotBroadcast.Take(studio, shallot, shallot.Selected!, DateTimeOffset.UtcNow);
        shallot.Graphics.UseNetworkBug = false;
        shallot.Graphics.UseLowerThird = false;
        shallot.Graphics.UseTicker = false;

        ShallotBroadcast.TakeBug(studio, shallot, DateTimeOffset.UtcNow.AddSeconds(1));
        ShallotBroadcast.TakeLowerThird(studio, shallot, shallot.Selected!, DateTimeOffset.UtcNow.AddSeconds(2));
        ShallotBroadcast.TakeTicker(studio, shallot, DateTimeOffset.UtcNow.AddSeconds(3));

        Assert.True(studio.Texts.Single(text => text.Id == shallot.Graphics.NetworkBugTextId).Visible);
        Assert.True(studio.Texts.Single(text => text.Id == shallot.Graphics.LowerThirdTextId).Visible);
        Assert.True(studio.Texts.Single(text => text.Id == shallot.Graphics.TickerTextId).Visible);
    }

    [Fact]
    public void Preview_uses_public_fields_and_preserves_live_state()
    {
        var studio = new StudioState();
        var shallot = SelectedDefault();
        shallot.Graphics.UseTicker = true;
        var story = shallot.Selected!;
        ShallotBroadcast.Take(studio, shallot, story, DateTimeOffset.UtcNow);
        var lower = studio.Texts.Single(text => text.Id == shallot.Graphics.LowerThirdTextId);
        lower.Box.X = 123;
        lower.Style.FontSize = 57;
        story.Presenter = "New presenter";
        story.Script = "PRIVATE PREVIEW SCRIPT";
        shallot.Graphics.UseTicker = false;

        var preview = ShallotBroadcast.Preview(studio, shallot, story, DateTimeOffset.UtcNow.AddSeconds(1));

        var draftLower = preview.Texts.Single(text => text.Id == shallot.Graphics.LowerThirdTextId);
        Assert.NotSame(studio, preview);
        Assert.Equal("Anchor", lower.Text);
        Assert.True(lower.Visible);
        Assert.Equal("New presenter", draftLower.Text);
        Assert.Equal(123, draftLower.Box.X);
        Assert.Equal(57, draftLower.Style.FontSize);
        Assert.False(preview.Texts.Single(text => text.Id == shallot.Graphics.TickerTextId).Visible);
        Assert.DoesNotContain("PRIVATE PREVIEW SCRIPT", JsonSerializer.Serialize(preview, StudioJson.Wire));
    }
}
