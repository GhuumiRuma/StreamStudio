using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Studio;

public sealed class SocialLinksTests
{
    [Theory]
    [InlineData("twitch", "myname", "myname")]
    [InlineData("twitch", "@myname", "myname")]
    [InlineData("twitch", "https://twitch.tv/myname/", "myname")]
    [InlineData("youtube", "myname", "@myname")]
    [InlineData("youtube", "@myname", "@myname")]
    [InlineData("youtube", "https://www.youtube.com/@myname", "@myname")]
    [InlineData("instagram", "https://instagram.com/myname?hl=en", "@myname")]
    [InlineData("reddit", "myname", "u/myname")]
    [InlineData("reddit", "u/myname", "u/myname")]
    [InlineData("bluesky", "me.bsky.social", "@me.bsky.social")]
    [InlineData("discord", "https://discord.gg/abc123", "discord.gg/abc123")]
    [InlineData("discord", "discord.gg/abc123", "discord.gg/abc123")]
    [InlineData("website", "www.mysite.com", "mysite.com")]
    [InlineData("website", "mysite.com", "mysite.com")]
    [InlineData("somewhere-new", "me", "me")]
    public void An_account_shows_as_a_name_or_an_address_whichever_way_it_was_typed(string network, string typed, string expected)
    {
        Assert.Equal(expected, SocialLinks.Display(network, typed));
    }

    [Theory]
    [InlineData("youtube", null)]
    [InlineData("youtube", "")]
    [InlineData("youtube", "   ")]
    [InlineData("youtube", "@")]
    public void An_account_with_nothing_typed_has_nothing_to_show(string network, string? typed)
    {
        Assert.Equal("", SocialLinks.Display(network, typed));
    }

    [Fact]
    public void A_very_long_name_is_cut_short()
    {
        Assert.Equal(60, SocialLinks.Display("youtube", new string('a', 100)).Length);
    }

    [Fact]
    public void A_social_media_bar_shows_every_account_until_some_are_left_out()
    {
        var bar = new TextItem();
        string[] accounts = ["a", "b", "c"];

        Assert.True(SocialLinks.IsPicked(bar, "b"));

        SocialLinks.SetPicked(bar, "b", false, accounts);
        Assert.Equal(["a", "c"], bar.SocialIds);
        Assert.True(SocialLinks.IsPicked(bar, "a"));
        Assert.False(SocialLinks.IsPicked(bar, "b"));

        SocialLinks.SetPicked(bar, "b", true, accounts);
        Assert.Null(bar.SocialIds);
    }

    [Fact]
    public void A_bar_left_without_its_accounts_can_still_pick_the_one_that_is_left()
    {
        var state = new StudioState();
        state.Socials.AddRange([new SocialLink { Id = "twitch" }, new SocialLink { Id = "youtube" }]);
        state.Texts.Add(new TextItem { Kind = TextKind.Socials, SocialIds = ["twitch"] });

        state.Socials.RemoveAll(l => l.Id == "twitch");
        var bar = StudioService.Normalize(state).Texts[0];

        Assert.Empty(bar.SocialIds!);
        Assert.True(SocialLinks.CanPickAccounts(bar, 1));

        SocialLinks.SetPicked(bar, "youtube", true, ["youtube"]);
        Assert.Null(bar.SocialIds);
        Assert.False(SocialLinks.CanPickAccounts(bar, 1));
        Assert.True(SocialLinks.CanPickAccounts(bar, 2));
        Assert.False(SocialLinks.CanPickAccounts(new TextItem { SocialIds = [] }, 0));
    }

    [Fact]
    public void Undo_puts_a_removed_account_back_in_the_bars_that_had_picked_it()
    {
        var state = new StudioState();
        state.Socials.AddRange([new SocialLink { Id = "a" }, new SocialLink { Id = "b", Network = "youtube", Handle = "me" }, new SocialLink { Id = "c" }]);
        state.Texts.AddRange(
        [
            new TextItem { Id = "just-b", SocialIds = ["b"] },
            new TextItem { Id = "just-a", SocialIds = ["a"] },
            new TextItem { Id = "all-three", SocialIds = ["a", "b", "c"] },
            new TextItem { Id = "b-and-c", SocialIds = ["b", "c"] },
        ]);
        Assert.Null(SocialLinks.Remember(state, "gone"));

        var removed = SocialLinks.Remember(state, "b")!;
        state.Socials.RemoveAll(l => l.Id == "b");
        state = StudioService.Normalize(state);
        Assert.Empty(Bar(state, "just-b").SocialIds!);
        // Before undoing, she puts this bar back on every account.
        SocialLinks.SetPicked(Bar(state, "b-and-c"), "a", true, ["a", "c"]);

        SocialLinks.Restore(state, removed);
        state = StudioService.Normalize(state);

        Assert.Equal(["a", "b", "c"], state.Socials.Select(l => l.Id));
        Assert.Equal(("youtube", "me"), (state.Socials[1].Network, state.Socials[1].Handle));
        Assert.Equal(["b"], Bar(state, "just-b").SocialIds);
        Assert.Equal(["a"], Bar(state, "just-a").SocialIds);
        // It keeps its own list, so accounts added later still stay out of it.
        Assert.Equal(["a", "b", "c"], Bar(state, "all-three").SocialIds!.Order());
        Assert.Null(Bar(state, "b-and-c").SocialIds);
    }

    [Fact]
    public void The_overlay_gets_the_accounts_that_are_on_and_have_something_to_show_in_order()
    {
        var views = SocialLinks.ForOverlay(
        [
            new SocialLink { Id = "1", Network = "twitch", Handle = "me" },
            new SocialLink { Id = "2", Network = "youtube", Handle = "me", Enabled = false },
            new SocialLink { Id = "3", Network = "tiktok", Handle = "   " },
            new SocialLink { Id = "4", Network = "discord", Handle = "discord.gg/abc" },
        ]);

        Assert.Equal(["1", "4"], views.Select(view => view.Id));
        Assert.Equal(new SocialAccountView("1", "twitch", "Twitch", "#9146FF", "platform-twitch.svg", "me"), views[0]);
        Assert.Null(views[1].Icon);
        Assert.Equal("discord.gg/abc", views[1].Label);
    }

    [Fact]
    public void Every_network_has_its_own_id_and_an_unknown_one_looks_like_a_website()
    {
        Assert.Equal(SocialNetworks.All.Count, SocialNetworks.All.Select(network => network.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(SocialNetworks.All, network => Assert.False(string.IsNullOrWhiteSpace(network.Example)));
        Assert.Same(SocialNetworks.Twitch, SocialNetworks.Find("twitch"));
        Assert.Null(SocialNetworks.Find(null));
        Assert.Equal("website", SocialNetworks.Get("not-a-network").Id);
    }

    private static TextItem Bar(StudioState state, string id) => state.Texts.Single(t => t.Id == id);
}
