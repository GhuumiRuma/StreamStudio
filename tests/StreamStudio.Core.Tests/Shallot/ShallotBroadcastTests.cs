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
        Assert.NotNull(story.ScriptId);
        shallot.Scripts.Single(script => script.Id == story.ScriptId).Sections[0].Text = story.Script;
        shallot.Graphics.NetworkBug = "SHALLOT 24";
        shallot.Graphics.TickerLabel = "LATEST";
        shallot.Graphics.TickerLines = ["First headline", "Second headline"];
        shallot.Graphics.TickerSpeed = 180;

        ShallotBroadcast.Take(studio, shallot, story, DateTimeOffset.UtcNow);

        Assert.Collection(
            studio.Texts.OrderBy(text => text.Name),
            lower => Assert.Equal((TextKind.LowerThird, story.Presenter, story.Role, true), (lower.Kind, lower.Text, lower.Subtitle, lower.Visible)),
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

    [Fact]
    public void The_ticker_reads_label_then_slogan_then_headlines_and_leaves_out_an_empty_slogan()
    {
        var studio = new StudioState();
        var shallot = ShallotState.CreateDefault();
        shallot.Graphics.UseTicker = true;
        shallot.Graphics.TickerLabel = "LATEST";
        shallot.Graphics.Slogan = "Only the filtered";
        shallot.Graphics.TickerLines = ["One", "  ", "Two"];

        ShallotBroadcast.TakeTicker(studio, shallot, DateTimeOffset.UtcNow);
        var ticker = studio.Texts.Single(text => text.Id == shallot.Graphics.TickerTextId);
        Assert.Equal("LATEST  •  Only the filtered  •  One  •  Two", ticker.Text);

        shallot.Graphics.Slogan = "";
        ShallotBroadcast.TakeTicker(studio, shallot, DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.Equal("LATEST  •  One  •  Two", ticker.Text);
    }

    [Fact]
    public void New_graphics_are_named_for_News_and_made_in_the_chosen_theme()
    {
        var studio = new StudioState();
        var shallot = ShallotState.CreateDefault();
        shallot.SelectedRundownId = shallot.Rundown[0].Id;
        shallot.Graphics.UseTicker = true;

        ShallotBroadcast.Take(studio, shallot, shallot.Selected!, DateTimeOffset.UtcNow);

        var theme = ShallotThemes.Get(shallot.Graphics.Theme);
        Assert.Equal(ShallotThemes.Glomerulus, theme);
        AssertLook(theme.NetworkBug, Item(studio, shallot.Graphics.NetworkBugTextId), "News network bug");
        AssertLook(theme.LowerThird, Item(studio, shallot.Graphics.LowerThirdTextId), "News lower third");
        AssertLook(theme.Ticker, Item(studio, shallot.Graphics.TickerTextId), "News ticker");
        Assert.Equal(
            new string?[] { theme.Id, theme.Id, theme.Id },
            new[] { shallot.Graphics.NetworkBugStyledWith, shallot.Graphics.LowerThirdStyledWith, shallot.Graphics.TickerStyledWith });
        Assert.DoesNotContain(studio.Texts, text => text.Name.Contains("Shallot", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_new_theme_reaches_each_graphic_at_its_next_take_and_her_own_touches_last_until_then()
    {
        var studio = new StudioState();
        var live = ShallotState.CreateDefault();
        live.SelectedRundownId = live.Rundown[0].Id;
        TakeLikeThePage(studio, live, (s, copy) => ShallotBroadcast.Take(s, copy, copy.Selected!, DateTimeOffset.UtcNow));
        var lower = Item(studio, live.Graphics.LowerThirdTextId);
        var bug = Item(studio, live.Graphics.NetworkBugTextId);

        // She makes the lower third green and bigger, and moves it, in Text & banners.
        lower.Style.Background = "rgba(0,128,0,0.9)";
        lower.Style.FontSize = 57;
        lower.Box.X = 123;
        TakeLikeThePage(studio, live, (s, copy) => ShallotBroadcast.Take(s, copy, copy.Selected!, DateTimeOffset.UtcNow.AddSeconds(1)));
        Assert.Equal("rgba(0,128,0,0.9)", lower.Style.Background);

        live.Graphics.Theme = ShallotThemes.ClassicId;
        TakeLikeThePage(studio, live, (s, copy) => ShallotBroadcast.TakeLowerThird(s, copy, copy.Selected!, DateTimeOffset.UtcNow.AddSeconds(2)));

        AssertLook(ShallotThemes.Classic.LowerThird, lower, "News lower third");
        Assert.Equal((57d, 123d), (lower.Style.FontSize, lower.Box.X));
        Assert.Equal(ShallotThemes.Glomerulus.NetworkBug.Background, bug.Style.Background);
        Assert.Equal((ShallotThemes.ClassicId, ShallotThemes.GlomerulusId), (live.Graphics.LowerThirdStyledWith, live.Graphics.NetworkBugStyledWith));

        TakeLikeThePage(studio, live, (s, copy) => ShallotBroadcast.TakeBug(s, copy, DateTimeOffset.UtcNow.AddSeconds(3)));
        AssertLook(ShallotThemes.Classic.NetworkBug, bug, "News network bug");
    }

    [Fact]
    public void Graphics_made_before_themes_were_classic_so_only_a_different_theme_restyles_them()
    {
        var studio = new StudioState();
        var shallot = ShallotState.CreateDefault();
        shallot.Graphics.Theme = ShallotThemes.ClassicId;
        ShallotBroadcast.TakeBug(studio, shallot, DateTimeOffset.UtcNow);
        var bug = Item(studio, shallot.Graphics.NetworkBugTextId);
        bug.Name = "ShallotStudio network bug";
        bug.Style.Color = "#00FF00";
        shallot.Graphics.NetworkBugStyledWith = null;

        ShallotBroadcast.TakeBug(studio, shallot, DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.Equal(("News network bug", "#00FF00"), (bug.Name, bug.Style.Color));

        shallot.Graphics.Theme = ShallotThemes.GlomerulusId;
        shallot.Graphics.NetworkBugStyledWith = null;
        ShallotBroadcast.TakeBug(studio, shallot, DateTimeOffset.UtcNow.AddSeconds(2));
        AssertLook(ShallotThemes.Glomerulus.NetworkBug, bug, "News network bug");
    }

    [Fact]
    public void Preview_shows_a_new_theme_before_it_is_taken()
    {
        var studio = new StudioState();
        var shallot = ShallotState.CreateDefault();
        shallot.SelectedRundownId = shallot.Rundown[0].Id;
        ShallotBroadcast.Take(studio, shallot, shallot.Selected!, DateTimeOffset.UtcNow);
        shallot.Graphics.Theme = ShallotThemes.ClassicId;

        var preview = ShallotBroadcast.Preview(studio, shallot, shallot.Selected!, DateTimeOffset.UtcNow.AddSeconds(1));

        AssertLook(ShallotThemes.Classic.NetworkBug, Item(preview, shallot.Graphics.NetworkBugTextId), "News network bug");
        AssertLook(ShallotThemes.Glomerulus.NetworkBug, Item(studio, shallot.Graphics.NetworkBugTextId), "News network bug");
        Assert.Equal(ShallotThemes.GlomerulusId, shallot.Graphics.NetworkBugStyledWith);
    }

    [Fact]
    public void An_upgraded_show_she_named_herself_looks_the_same_on_its_first_take()
    {
        var studio = new StudioState();
        var shallot = new ShallotState { Graphics = new ShallotGraphics { Theme = ShallotThemes.ClassicId, TickerLabel = "LATEST", TickerLines = ["Her own update"], UseTicker = true } };
        shallot.Rundown.Add(new ShallotRundownItem());
        ShallotBroadcast.Take(studio, shallot, shallot.Rundown[0], DateTimeOffset.UtcNow);
        var bug = Item(studio, shallot.Graphics.NetworkBugTextId);
        bug.Style.FontFamily = "Georgia";
        bug.Style.Color = "#00FF00";

        // As saved before themes: her own name, and no theme, slogan, glomerulusApplied or record of how each graphic was styled.
        var saved = new ShallotState
        {
            Rundown = shallot.Rundown,
            Graphics = new ShallotGraphics
            {
                NetworkBug = "MY NEWS",
                TickerLabel = "LATEST",
                TickerLines = ["Her own update"],
                UseTicker = true,
                NetworkBugTextId = shallot.Graphics.NetworkBugTextId,
                LowerThirdTextId = shallot.Graphics.LowerThirdTextId,
                TickerTextId = shallot.Graphics.TickerTextId,
                GlomerulusApplied = false,
            },
        };
        var upgraded = ShallotService.Normalize(saved);
        ShallotBroadcast.Take(studio, upgraded, upgraded.Rundown[0], DateTimeOffset.UtcNow.AddSeconds(1));

        Assert.Equal(("MY NEWS", "Georgia", "#00FF00"), (bug.Text, bug.Style.FontFamily, bug.Style.Color));
        Assert.Equal("LATEST  •  Her own update", Item(studio, upgraded.Graphics.TickerTextId).Text);
    }

    // What the News page does: take on a copy, then keep which items it used and the theme each took on.
    private static void TakeLikeThePage(StudioState studio, ShallotState live, Action<StudioState, ShallotState> take)
    {
        var copy = StudioJson.DeepClone(live);
        take(studio, copy);
        ShallotBroadcast.KeepTakenGraphics(live.Graphics, copy.Graphics);
    }

    private static TextItem Item(StudioState studio, string? id) => studio.Texts.Single(text => text.Id == id);

    private static void AssertLook(ShallotGraphicLook look, TextItem item, string name)
    {
        Assert.Equal(name, item.Name);
        Assert.Equal((look.FontFamily, look.Color, look.Background, true), (item.Style.FontFamily, item.Style.Color, item.Style.Background, item.Style.Bold));
    }
}
