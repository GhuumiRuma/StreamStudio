using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Studio;

public sealed class SceneVisibilityTests : IDisposable
{
    private static readonly string[] Scenes = ["Game", "Chatting", "Break"];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-scenes-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    [Fact]
    public void A_text_belongs_to_every_scene_until_it_is_narrowed_down()
    {
        var everywhere = new TextItem { Scenes = null, Visible = true };
        var nowhere = new TextItem { Scenes = [], Visible = true };
        var some = new TextItem { Scenes = ["Game"], Visible = true };

        Assert.True(SceneVisibility.IsShownIn(everywhere, "Game"));
        Assert.True(SceneVisibility.IsShownIn(everywhere, null));
        Assert.False(SceneVisibility.IsShownIn(nowhere, "Game"));
        Assert.True(SceneVisibility.IsShownIn(some, "Game"));
        Assert.False(SceneVisibility.IsShownIn(some, "game"));
        Assert.False(SceneVisibility.IsShownIn(some, null));
    }

    [Fact]
    public void A_text_is_on_stream_only_when_it_is_switched_on_and_in_the_live_scene()
    {
        var text = new TextItem { Scenes = ["Game"], Visible = true };

        Assert.True(SceneVisibility.IsOnStream(text, "Game"));
        Assert.False(SceneVisibility.IsOnStream(text, "Chatting"));
        Assert.False(SceneVisibility.IsOnStream(text, null));

        text.Visible = false;
        Assert.False(SceneVisibility.IsOnStream(text, "Game"));
        Assert.False(SceneVisibility.IsOnStream(new TextItem { Visible = false }, "Game"));
        Assert.True(SceneVisibility.IsOnStream(new TextItem { Visible = true }, null));
    }

    [Fact]
    public void Picking_scenes_goes_back_to_every_scene_once_all_of_them_are_picked()
    {
        var text = new TextItem();

        SceneVisibility.Set(text, "Chatting", false, Scenes);
        Assert.Equal(["Game", "Break"], text.Scenes);

        SceneVisibility.Set(text, "Break", false, Scenes);
        Assert.Equal(["Game"], text.Scenes);

        SceneVisibility.Set(text, "Chatting", true, Scenes);
        Assert.Equal(["Game", "Chatting"], text.Scenes);

        SceneVisibility.Set(text, "Break", true, Scenes);
        Assert.Null(text.Scenes);

        SceneVisibility.OnlyIn(text, "Break");
        Assert.Equal(["Break"], text.Scenes);
    }

    [Fact]
    public void The_last_scene_can_be_switched_off_so_a_text_can_belong_to_none()
    {
        var text = new TextItem { Scenes = ["Game"] };

        SceneVisibility.Set(text, "Game", false, Scenes);

        Assert.NotNull(text.Scenes);
        Assert.Empty(text.Scenes);
    }

    [Fact]
    public void Selecting_works_before_the_scene_list_is_known()
    {
        var text = new TextItem();

        SceneVisibility.Set(text, "Game", false, []);
        Assert.Empty(text.Scenes!);

        SceneVisibility.Set(text, "Game", true, []);
        Assert.Null(text.Scenes);
    }

    [Fact]
    public void A_list_selection_ignores_repeats_and_entries_it_was_not_told_about()
    {
        Assert.Equal(["b"], ListSelection.Set(null, "a", false, ["a", "b", "a", "b"]));
        Assert.Null(ListSelection.Set(["a"], "b", true, ["a", "b", "b"]));
        Assert.Equal(["a", "z"], ListSelection.Set(["a"], "z", true, ["a", "b"]));
    }

    [Theory]
    [InlineData(null, "Every scene")]
    [InlineData("", "No scene")]
    [InlineData("Game", "“Game”")]
    [InlineData("Game|Break", "2 scenes")]
    [InlineData("Game|Gone", "“Game”")]
    [InlineData("Gone", "No scene")]
    public void The_summary_names_the_scenes_that_still_exist(string? stored, string expected)
    {
        var text = new TextItem { Scenes = stored is null ? null : [.. stored.Split('|', StringSplitOptions.RemoveEmptyEntries)] };

        Assert.Equal(expected, SceneVisibility.Summary(text, Scenes));
    }

    [Fact]
    public void The_summary_uses_the_saved_names_while_the_scenes_are_not_known_yet()
    {
        Assert.Equal("2 scenes", SceneVisibility.Summary(new TextItem { Scenes = ["Game", "Gone"] }, []));
        Assert.Equal("“Game”", SceneVisibility.Summary(new TextItem { Scenes = ["Game"] }, []));
    }

    [Fact]
    public void A_copied_scene_shows_what_the_scene_it_was_copied_from_shows()
    {
        var state = new StudioState();
        state.Texts.Add(new TextItem { Id = "a", Scenes = ["Game"] });
        state.Texts.Add(new TextItem { Id = "b", Scenes = ["Chatting"] });
        state.Texts.Add(new TextItem { Id = "c", Scenes = null });
        state.Texts.Add(new TextItem { Id = "d", Scenes = ["Game", "Game copy"] });

        Assert.True(SceneVisibility.CopyScene(state, "Game", "Game copy"));

        Assert.Equal(["Game", "Game copy"], state.Texts[0].Scenes);
        Assert.Equal(["Chatting"], state.Texts[1].Scenes);
        Assert.Null(state.Texts[2].Scenes);
        Assert.Equal(["Game", "Game copy"], state.Texts[3].Scenes);
        Assert.False(SceneVisibility.CopyScene(state, "Game", "Game copy"));
        Assert.False(SceneVisibility.CopyScene(state, "Game", "Game"));
    }

    [Fact]
    public void A_renamed_scene_keeps_its_texts()
    {
        var state = new StudioState();
        state.Texts.Add(new TextItem { Id = "a", Scenes = ["Game", "Break"] });
        state.Texts.Add(new TextItem { Id = "b", Scenes = ["Chatting"] });
        state.Texts.Add(new TextItem { Id = "c", Scenes = null });
        state.Texts.Add(new TextItem { Id = "d", Scenes = ["Game", "Playing"] });

        Assert.True(SceneVisibility.IsUsed(state, "Game"));
        Assert.True(SceneVisibility.RenameScene(state, "Game", "Playing"));

        Assert.Equal(["Playing", "Break"], state.Texts[0].Scenes);
        Assert.Equal(["Chatting"], state.Texts[1].Scenes);
        Assert.Null(state.Texts[2].Scenes);
        Assert.Equal(["Playing"], state.Texts[3].Scenes);
        Assert.False(SceneVisibility.IsUsed(state, "Game"));
        Assert.False(SceneVisibility.RenameScene(state, "Game", "Playing"));
        Assert.False(SceneVisibility.RenameScene(state, "Playing", "Playing"));
    }

    [Fact]
    public void Only_texts_that_name_a_scene_count_as_using_it()
    {
        var state = new StudioState();
        state.Texts.Add(new TextItem { Scenes = null });
        state.Texts.Add(new TextItem { Scenes = [] });

        Assert.False(SceneVisibility.IsUsed(state, "Game"));
    }

    [Fact]
    public void Free_spots_for_a_new_text_ignore_texts_that_are_not_in_that_scene()
    {
        var state = new StudioState();
        state.Stickers.Add(new Sticker { Box = new LayoutBox { X = 1 } });
        state.Texts.Add(new TextItem { Scenes = ["Game"], Box = new LayoutBox { X = 2 } });
        state.Texts.Add(new TextItem { Scenes = ["Chatting"], Box = new LayoutBox { X = 3 } });
        state.Texts.Add(new TextItem { Scenes = null, Box = new LayoutBox { X = 4 } });

        Assert.Equal([1d, 2d, 4d], state.OccupiedBoxes("Game").Select(box => box.X));
        Assert.Equal([1d, 2d, 3d, 4d], state.OccupiedBoxes().Select(box => box.X));
    }

    [Fact]
    public void Saving_cleans_up_scene_lists_social_picks_and_intro_seconds()
    {
        var state = StudioState.CreateDefault();
        state.Socials.Add(new SocialLink { Id = "me", Network = "twitch", Handle = "myname" });
        state.Socials.Add(new SocialLink { Id = "other", Network = null!, Handle = null! });
        state.Texts.Add(new TextItem { Id = "a", Scenes = ["Game", " ", "Game", "Break"], SceneIntroSeconds = 0, SocialIds = ["me", "gone", "me"] });
        state.Texts.Add(new TextItem { Id = "b", Scenes = [], SocialIds = [] });
        state.Texts.Add(new TextItem { Id = "c" });

        var normalized = StudioService.Normalize(state);

        Assert.Equal(["Game", "Break"], normalized.Texts[0].Scenes);
        Assert.Equal(1, normalized.Texts[0].SceneIntroSeconds);
        Assert.Equal(["me"], normalized.Texts[0].SocialIds);
        Assert.Empty(normalized.Texts[1].Scenes!);
        Assert.Empty(normalized.Texts[1].SocialIds!);
        Assert.Null(normalized.Texts[2].Scenes);
        Assert.Null(normalized.Texts[2].SocialIds);
        Assert.Null(normalized.Texts[2].SceneIntroSeconds);
        Assert.Equal(("", ""), (normalized.Socials[1].Network, normalized.Socials[1].Handle));
    }

    [Fact]
    public void A_studio_file_from_before_per_scene_texts_loads_as_texts_for_every_scene()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        File.WriteAllText(paths.StudioFile, """
            { "schemaVersion": 1, "texts": [ { "id": "old", "name": "Follow me", "kind": "ticker", "text": "Hi", "visible": true } ] }
            """);

        using var service = new StudioService(paths, new FakeTimeProvider(), NullLogger<StudioService>.Instance);

        var text = Assert.Single(service.Current.Texts);
        Assert.Null(text.Scenes);
        Assert.Null(text.SceneIntroSeconds);
        Assert.Null(text.SocialIds);
        Assert.Equal(SocialLayout.Scroll, text.SocialLayout);
        Assert.True(text.ShowHandles);
        Assert.True(text.ColoredIcons);
        Assert.Empty(service.Current.Socials);
        Assert.True(SceneVisibility.IsOnStream(text, "Any scene"));
    }

    [Fact]
    public async Task Scenes_social_accounts_and_social_bars_survive_saving()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        using (var service = new StudioService(paths, new FakeTimeProvider(), NullLogger<StudioService>.Instance))
        {
            service.Update(StudioAreas.Socials, state => state.Socials.Add(new SocialLink { Id = "me", Network = "youtube", Handle = "myname", Enabled = false }));
            service.Update(StudioAreas.Texts, state =>
            {
                state.Texts.Add(new TextItem { Id = "bar", Kind = TextKind.Socials, SocialLayout = SocialLayout.Static, ShowHandles = false, ColoredIcons = false, SocialIds = ["me"] });
                state.Texts.Add(new TextItem { Id = "some", Scenes = ["Game"], SceneIntroSeconds = 5 });
                state.Texts.Add(new TextItem { Id = "none", Scenes = [] });
            });
            await service.FlushAsync();
        }

        using var reloaded = new StudioService(paths, new FakeTimeProvider(), NullLogger<StudioService>.Instance);

        var account = Assert.Single(reloaded.Current.Socials);
        Assert.Equal(("me", "youtube", "myname", false), (account.Id, account.Network, account.Handle, account.Enabled));
        var bar = reloaded.Current.Texts.Single(t => t.Id == "bar");
        Assert.Equal((TextKind.Socials, SocialLayout.Static, false, false), (bar.Kind, bar.SocialLayout, bar.ShowHandles, bar.ColoredIcons));
        Assert.Equal(["me"], bar.SocialIds);
        Assert.Null(bar.Scenes);
        var some = reloaded.Current.Texts.Single(t => t.Id == "some");
        Assert.Equal(["Game"], some.Scenes);
        Assert.Equal(5, some.SceneIntroSeconds);
        Assert.Empty(reloaded.Current.Texts.Single(t => t.Id == "none").Scenes!);
    }
}
