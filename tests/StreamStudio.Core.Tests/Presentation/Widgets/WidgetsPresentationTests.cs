using System.Globalization;
using StreamStudio.Core.Presentation.Tools;
using StreamStudio.Core.Presentation.Widgets;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Presentation.Widgets;

public sealed class WidgetsPresentationTests
{
    [Fact]
    public void GoalProgressFormatsUnitsCurrencyAndPercentages()
    {
        var goal = new Goal { Kind = GoalKind.Followers, Current = 37, Target = 100 };
        Assert.Equal("37 / 100 followers", GoalPresentation.ProgressText(goal, CultureInfo.InvariantCulture));
        Assert.Equal("37%", GoalPresentation.PercentText(goal));

        var tips = new Goal { Kind = GoalKind.Tips, Current = 125, Target = 100, Currency = "USD" };
        Assert.Contains("125", GoalPresentation.ProgressText(tips, CultureInfo.GetCultureInfo("en-US")));
        Assert.Equal("125%", GoalPresentation.PercentText(tips));

        var zeroTarget = new Goal { Kind = GoalKind.Custom, Current = 0, Target = 0, Unit = "push-ups" };
        Assert.Equal("100%", GoalPresentation.PercentText(zeroTarget));
    }

    [Fact]
    public void GoalTemplatesHaveExpectedDefaults()
    {
        var follower = GoalPresentation.Create(GoalPresentation.Templates.Single(t => t.Kind == GoalKind.Followers));
        var sub = GoalPresentation.Create(GoalPresentation.Templates.Single(t => t.Kind == GoalKind.Subscribers));
        var tips = GoalPresentation.Create(GoalPresentation.Templates.Single(t => t.Kind == GoalKind.Tips));
        var custom = GoalPresentation.Create(GoalPresentation.Templates.Single(t => t.Kind == GoalKind.Custom));

        Assert.Equal(100, follower.Target);
        Assert.Equal("Follower goal", follower.Title);
        Assert.Equal(50, sub.Target);
        Assert.Equal("USD", tips.Currency);
        Assert.Equal("push-ups", custom.Unit);
        Assert.True(follower.Visible);
        Assert.True(follower.CelebrateWhenReached);
        Assert.Equal(220, sub.Box.Width);
        Assert.Equal(220, sub.Box.Height);
    }

    [Fact]
    public void NewWidgetsUseFreeNonOverlappingSafeZoneSpots()
    {
        var state = new StudioState();

        var goal = GoalPresentation.Create(GoalPresentation.Templates.First(), state.OccupiedBoxes());
        state.Goals.Add(goal);
        var timer = TimerPresentation.Create(TimerKind.Countdown, DateTimeOffset.Parse("2026-09-26T20:00:00Z", CultureInfo.InvariantCulture), state.OccupiedBoxes());
        state.Timers.Add(timer);
        var text = TextWidgetTemplates.Create(TextWidgetTemplates.All.First(), state.OccupiedBoxes());
        state.Texts.Add(text);

        var boxes = state.OccupiedBoxes().ToList();
        Assert.All(boxes, AssertInsideSafeZone);
        AssertNoOverlap(boxes);
    }

    [Fact]
    public void DuplicatedWidgetUsesAFreeSpotAwayFromOriginal()
    {
        var state = new StudioState();
        var original = TextWidgetTemplates.Create(TextWidgetTemplates.All.First(), state.OccupiedBoxes());
        state.Texts.Add(original);

        var duplicate = StudioJson.DeepClone(original);
        duplicate.Id = StudioIds.New();
        duplicate.Box = LayoutBox.FreeSpotInSafeZone(original.Box.Width, original.Box.Height, original.Box.Y, state.OccupiedBoxes());
        state.Texts.Add(duplicate);

        Assert.False(original.Box.X == duplicate.Box.X && original.Box.Y == duplicate.Box.Y);
        AssertNoOverlap([original.Box, duplicate.Box]);
    }

    [Theory]
    [InlineData("1:02:03", 3723000)]
    [InlineData("2:30", 150000)]
    [InlineData("5", 300000)]
    public void ParsesDurations(string input, long expectedMs)
    {
        Assert.True(TimerPresentation.TryParseDuration(input, out var ms));
        Assert.Equal(expectedMs, ms);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1:99")]
    [InlineData("nope")]
    public void RejectsBadDurations(string input)
    {
        Assert.False(TimerPresentation.TryParseDuration(input, out _));
    }

    [Fact]
    public void TimerDisplayHandlesKindsStatesAndRoundUp()
    {
        var now = DateTimeOffset.Parse("2026-09-26T20:00:00Z", CultureInfo.InvariantCulture);
        var countdown = new StreamTimer { Kind = TimerKind.Countdown, DurationMs = 10_000, State = TimerRunState.Running, RunningSince = now.AddMilliseconds(-9501) };
        Assert.Equal("00:01", TimerPresentation.Display(countdown, now, null));
        Assert.Equal("Done", TimerPresentation.StateText(countdown, now.AddSeconds(1)));

        var stopwatch = new StreamTimer { Kind = TimerKind.Stopwatch, State = TimerRunState.Running, RunningSince = now.AddMilliseconds(-1999) };
        Assert.Equal("00:01", TimerPresentation.Display(stopwatch, now, null));

        var uptime = new StreamTimer { Kind = TimerKind.StreamUptime };
        Assert.Equal("Starts when you go live", TimerPresentation.Display(uptime, now, null));
        Assert.Equal("01:00", TimerPresentation.Display(uptime, now, now.AddMinutes(-1)));
    }

    [Fact]
    public void CountdownToPastTimesAreRejected()
    {
        var now = DateTimeOffset.Parse("2026-09-26T20:00:00Z", CultureInfo.InvariantCulture);
        Assert.True(TimerPresentation.IsPastTarget(now.AddSeconds(-1), now));
        Assert.False(TimerPresentation.IsPastTarget(now.AddSeconds(20), now));
    }

    [Theory]
    [InlineData("https://www.twitch.tv/Some_Channel", "some_channel")]
    [InlineData(" @ALEXEXAMPLE ", "alexexample")]
    [InlineData("name_123", "name_123")]
    public void NormalizesTwitchChannels(string input, string expected)
    {
        Assert.True(TwitchChannelNames.TryNormalize(input, out var channel, out var problem), problem);
        Assert.Equal(expected, channel);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("name-with-dash")]
    [InlineData("abcdefghijklmnopqrstuvwxyz")]
    public void RejectsInvalidTwitchChannels(string input)
    {
        Assert.False(TwitchChannelNames.TryNormalize(input, out _, out var problem));
        Assert.NotNull(problem);
    }

    [Fact]
    public void TextTemplatesCreateExpectedKinds()
    {
        var templates = TextWidgetTemplates.All.Select(template => TextWidgetTemplates.Create(template)).ToList();
        // Copy mode shows the same overlay on Twitch, so templates must not name another platform.
        Assert.Contains(templates, t => t.Kind == TextKind.Banner && t.Text.Contains("@yourname", StringComparison.Ordinal));
        Assert.DoesNotContain(templates, t => new[] { "TikTok", "YouTube", "Kick" }.Any(name => t.Text.Contains(name, StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(templates, t => t.Kind == TextKind.Ticker && t.TickerSpeed > 0);
        Assert.Contains(templates, t => t.Kind == TextKind.LowerThird && !string.IsNullOrWhiteSpace(t.Subtitle));
    }

    [Fact]
    public void TextTemplatesIncludeLikeAndSubscribeASceneTitleAndASocialMediaBar()
    {
        TextItem Make(string name) => TextWidgetTemplates.Create(TextWidgetTemplates.All.Single(t => t.Name == name));

        var like = Make("Like and subscribe");
        Assert.Equal(TextKind.Ticker, like.Kind);
        Assert.Contains("subscribe", like.Text, StringComparison.OrdinalIgnoreCase);

        var title = Make("Scene title");
        Assert.Equal(TextWidgetTemplates.SceneNameWord, title.Text);
        Assert.Equal(5, title.SceneIntroSeconds);

        var bar = Make("Social media bar");
        Assert.Equal(TextKind.Socials, bar.Kind);
        Assert.Null(bar.SceneIntroSeconds);
        Assert.Equal(SocialLayout.Scroll, bar.SocialLayout);
        Assert.True(bar.Box.Y > 900);
        Assert.True(SafeZone.Contains(bar.Box), "A new social media bar should show on a vertical stream too.");
    }

    [Fact]
    public void ASocialMediaBarAddedBesideABottomTickerStaysNearTheBottomJustAboveIt()
    {
        var ticker = TextWidgetTemplates.Create(TextWidgetTemplates.All.Single(t => t.Name == "Like and subscribe"));

        var bar = TextWidgetTemplates.Create(TextWidgetTemplates.All.Single(t => t.Name == "Social media bar"), [ticker.Box]);

        Assert.False(bar.Box.Overlaps(ticker.Box));
        Assert.True(bar.Box.Y > Stage.Height / 2, $"The bar should stay on the bottom half of the stage, but is at {bar.Box.Y}.");
        Assert.True(bar.Box.Y < ticker.Box.Y);
    }

    [Fact]
    public void ATextMadeInASceneBelongsToThatSceneOnly()
    {
        var template = TextWidgetTemplates.All[0];

        Assert.Null(TextWidgetTemplates.Create(template).Scenes);
        Assert.Equal(["Game"], TextWidgetTemplates.Create(template, scene: "Game").Scenes);
    }

    [Fact]
    public void DetectsScreensThatUseTimerForDeleteWarningAndUndoRestore()
    {
        var state = new StudioState
        {
            Timers = [new StreamTimer { Id = "timer1", Name = "Break" }],
            Screens = [new Screen { Id = "screen1", Name = "Be right back", TimerId = "timer1" }],
        };

        var usingScreens = TimerPresentation.ScreenNamesUsingTimer(state, "timer1");
        Assert.Equal(["Be right back"], usingScreens);

        var removed = StudioJson.DeepClone(state.Timers[0]);
        state.Timers.RemoveAll(t => t.Id == "timer1");
        foreach (var screen in state.Screens.Where(s => s.TimerId == "timer1")) screen.TimerId = null;
        state.Timers.Insert(0, removed);
        state.Screens[0].TimerId = removed.Id;

        Assert.Equal("timer1", state.Screens[0].TimerId);
    }

    [Fact]
    public void BackgroundFieldsChangeOnePartAndKeepTheOther()
    {
        const string current = "rgba(255,0,0,0.4)";
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal("rgba(0,0,255,0.4)", WidgetStyle.WithColor(current, "#0000FF"));
            Assert.Equal("rgba(255,0,0,0.4)", WidgetStyle.WithColor(current, null));
            Assert.Equal("rgba(255,0,0,0.75)", WidgetStyle.WithOpacity(current, "0.75"));
            Assert.Equal("rgba(255,0,0,0.4)", WidgetStyle.WithOpacity(current, "half"));
            Assert.Equal("transparent", WidgetStyle.WithColor("transparent", "#0000FF"));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void NoBackgroundIsTransparentAndUntickingItGivesBlack()
    {
        Assert.Equal("transparent", WidgetStyle.WithNone(true, 0.55));
        Assert.Equal("rgba(0,0,0,0.55)", WidgetStyle.WithNone(false, 0.55));
        Assert.True(WidgetStyle.IsNone("Transparent"));
        Assert.False(WidgetStyle.IsNone("rgba(0,0,0,0.55)"));
    }

    private static void AssertInsideSafeZone(LayoutBox box)
    {
        Assert.True(box.X >= Stage.VerticalSafeLeft, $"X {box.X} is left of safe zone.");
        Assert.True(box.X + box.Width <= Stage.VerticalSafeRight, $"Right {box.X + box.Width} is outside safe zone.");
        Assert.True(box.Y >= 0 && box.Y + box.Height <= Stage.Height, $"Y {box.Y} is outside stage.");
    }

    private static void AssertNoOverlap(IReadOnlyList<LayoutBox> boxes)
    {
        for (var i = 0; i < boxes.Count; i++)
        for (var j = i + 1; j < boxes.Count; j++)
        {
            Assert.False(Overlaps(boxes[i], boxes[j]), $"Boxes {i} and {j} overlap.");
        }
    }

    private static bool Overlaps(LayoutBox a, LayoutBox b) =>
        a.X < b.X + b.Width && a.X + a.Width > b.X && a.Y < b.Y + b.Height && a.Y + a.Height > b.Y;
}
