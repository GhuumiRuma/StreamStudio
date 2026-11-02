using System.Globalization;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Presentation.Sounds;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Presentation.Sounds;

/// <summary>
/// The words for her sounds' keys (0.10.0): when they work and her test in plain words (not as a problem), the warning
/// for keys her game would lose, the tip about good keys, and the tray balloon when some can't be used while she's live.
/// </summary>
public sealed class SoundKeysPresenterTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-23T19:30:00-07:00", CultureInfo.InvariantCulture);

    [Fact]
    public void While_she_is_live_her_keys_are_on()
    {
        var live = new SoundKeysState(true, null, null);

        Assert.Equal("You're live, so your sound keys are on.", SoundKeysPresenter.Status(live, Now, hasKeys: true));
        Assert.Equal("Sound keys: on (you're live)", SoundKeysPresenter.ShortStatus(live, Now, hasKeys: true));
        Assert.False(SoundKeysPresenter.ShowsTest(live, hasKeys: true));
    }

    [Fact]
    public void While_she_isnt_live_it_says_when_they_work_without_calling_it_a_problem()
    {
        Assert.Equal(
            "Your sound keys work while you're live, or while you test them. Until then, your game keeps those keys.",
            SoundKeysPresenter.Status(SoundKeysState.Off, Now, hasKeys: true));
        Assert.Equal("Sound keys: off until you go live", SoundKeysPresenter.ShortStatus(SoundKeysState.Off, Now, hasKeys: true));
        Assert.True(SoundKeysPresenter.ShowsTest(SoundKeysState.Off, hasKeys: true));
        Assert.Equal("Test keys", SoundKeysPresenter.TestButtonLabel(SoundKeysState.Off));
        Assert.DoesNotContain("can't", SoundKeysPresenter.Off, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void While_she_tests_it_counts_down_and_says_viewers_cant_hear_them()
    {
        var testing = new SoundKeysState(false, null, Now + TimeSpan.FromMinutes(10));

        Assert.Equal(
            "Testing your sound keys: 10:00 left. Viewers can't hear them, because you aren't live.",
            SoundKeysPresenter.Status(testing, Now, hasKeys: true));
        Assert.Equal("Testing sound keys: 7:30 left", SoundKeysPresenter.ShortStatus(testing, Now + TimeSpan.FromSeconds(150), hasKeys: true));
        Assert.Equal("Stop test", SoundKeysPresenter.TestButtonLabel(testing));
        Assert.True(SoundKeysPresenter.ShowsTest(testing, hasKeys: true));
    }

    [Fact]
    public void A_test_she_started_can_still_be_stopped_after_she_removes_her_last_key()
    {
        var testing = new SoundKeysState(false, null, Now + TimeSpan.FromMinutes(3));

        Assert.True(SoundKeysPresenter.ShowsTest(testing, hasKeys: false));
        Assert.StartsWith("Testing your sound keys: 3:00 left.", SoundKeysPresenter.Status(testing, Now, hasKeys: false), StringComparison.Ordinal);
    }

    [Fact]
    public void Without_any_sound_keys_it_says_where_to_add_one_and_there_is_nothing_to_test()
    {
        Assert.Equal(SoundKeysPresenter.NoKeys, SoundKeysPresenter.Status(SoundKeysState.Off, Now, hasKeys: false));
        Assert.StartsWith("None of your sounds has a key yet. Add one with ", SoundKeysPresenter.NoKeys, StringComparison.Ordinal);
        Assert.EndsWith(" Edit → Sound shortcut.", SoundKeysPresenter.NoKeys, StringComparison.Ordinal);
        Assert.Equal("No sound keys yet", SoundKeysPresenter.ShortStatus(SoundKeysState.Off, Now, hasKeys: false));
        Assert.False(SoundKeysPresenter.ShowsTest(SoundKeysState.Off, hasKeys: false));
    }

    [Fact]
    public void Just_after_the_stream_stops_it_says_they_stay_on_for_a_minute()
    {
        var grace = new SoundKeysState(false, Now + TimeSpan.FromMinutes(1), null);

        Assert.Equal(
            "Your stream stopped. Your sound keys stay on for a minute in case it's only reconnecting.",
            SoundKeysPresenter.Status(grace, Now, hasKeys: true));
        Assert.Equal("Sound keys: on for a minute (stream stopped)", SoundKeysPresenter.ShortStatus(grace, Now, hasKeys: true));
        Assert.True(SoundKeysPresenter.ShowsTest(grace, hasKeys: true));

        // A test she starts in that minute is what it talks about.
        var both = grace with { TestEndsAt = Now + TimeSpan.FromMinutes(10) };
        Assert.Equal("Testing sound keys: 10:00 left", SoundKeysPresenter.ShortStatus(both, Now, hasKeys: true));
    }

    [Fact]
    public void The_test_button_says_what_it_does()
    {
        Assert.Equal(
            "Turns your sound keys on for 10 minutes so you can try them in your game. Viewers can't hear them, because you aren't live.",
            SoundKeysPresenter.TestHint);
    }

    [Theory]
    [InlineData(600.0, "10:00")]
    [InlineData(599.2, "10:00")]
    [InlineData(61.0, "1:01")]
    [InlineData(60.0, "1:00")]
    [InlineData(59.001, "1:00")]
    [InlineData(9.0, "0:09")]
    [InlineData(0.001, "0:01")]
    [InlineData(0.0, "0:00")]
    [InlineData(-5.0, "0:00")]
    public void The_countdown_rounds_up_so_it_never_shows_zero_while_the_test_is_on(double seconds, string expected)
    {
        Assert.Equal(expected, SoundKeysPresenter.Countdown(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void Only_keys_that_work_count_as_her_sound_keys()
    {
        static StudioState With(params string?[] keys) => new()
        {
            Soundboards =
            {
                new Soundboard { Id = "b1" },
                new Soundboard { Id = "b2", Sounds = keys.Select((k, i) => new SoundItem { Id = "s" + i, Hotkey = k }).ToList() },
            },
        };

        Assert.False(SoundKeysPresenter.HasKeys(new StudioState()));
        Assert.False(SoundKeysPresenter.HasKeys(With(null, "", "KeyA", "not a key")));
        Assert.True(SoundKeysPresenter.HasKeys(With(null, "Ctrl+Alt+Digit1")));
        Assert.True(SoundKeysPresenter.HasKeys(With("F14")));
    }

    [Theory]
    [InlineData("Numpad1")]
    [InlineData("F14")]
    [InlineData("NumpadAdd")]
    public void A_key_without_Ctrl_Alt_Shift_or_Win_gets_a_warning_in_plain_words(string keys)
    {
        Assert.Equal(
            "While your sound keys are on, your game won't get this key. Ctrl + Alt + a number is a safer choice.",
            SoundKeysPresenter.KeyWarning(keys));
    }

    [Theory]
    [InlineData("Ctrl+Alt+Digit1")]
    [InlineData("Shift+F14")]
    [InlineData("Ctrl+Numpad1")]
    [InlineData("Win+KeyS")]
    [InlineData("KeyA")]
    [InlineData("")]
    [InlineData(null)]
    public void Other_keys_dont(string? keys)
    {
        Assert.Null(SoundKeysPresenter.KeyWarning(keys));
    }

    [Fact]
    public void The_tip_suggests_keys_her_game_doesnt_use()
    {
        Assert.Equal("Tip: Ctrl + Alt + a number (like Ctrl + Alt + 1) makes a good sound key. Games rarely use those.", SoundKeysPresenter.Tip);

        // The key it suggests works as a sound key, and isn't warned about.
        Assert.True(HotkeyGesture.TryParse("Ctrl+Alt+1", out var gesture, out var reason), reason);
        Assert.Equal("Ctrl + Alt + 1", gesture.ToFriendlyString());
        Assert.Null(SoundKeysPresenter.KeyWarning("Ctrl+Alt+1"));
    }

    [Fact]
    public void The_balloon_always_ends_by_saying_where_to_pick_other_keys()
    {
        Assert.StartsWith("You can pick other keys on the Soundboard page with ", SoundKeysPresenter.KeysProblemWayOut, StringComparison.Ordinal);
        Assert.EndsWith(" Edit.", SoundKeysPresenter.KeysProblemWayOut, StringComparison.Ordinal);
        Assert.Equal(60, SoundKeysPresenter.KeysProblemWayOut.Length);
    }

    [Fact]
    public void One_key_that_cant_be_used_names_the_key_and_the_sound()
    {
        var (title, text) = SoundKeysPresenter.KeysProblem([Failed("s1", "Air horn", "Ctrl+Alt+Digit1", "Another app is using this shortcut.")]);

        Assert.Equal("A sound key isn't working", title);
        Assert.Equal("Ctrl + Alt + 1 for “Air horn”: Another app is using this shortcut. " + SoundKeysPresenter.KeysProblemWayOut, text);
    }

    [Fact]
    public void Without_a_reason_it_still_says_it_cant_be_used()
    {
        var (_, text) = SoundKeysPresenter.KeysProblem([Failed("s1", "Air horn", "Ctrl+Alt+Digit1", "  ")]);
        var (_, none) = SoundKeysPresenter.KeysProblem([Failed("s1", "Air horn", "Ctrl+Alt+Digit1", null)]);

        Assert.Equal("Ctrl + Alt + 1 for “Air horn”: It can't be used. " + SoundKeysPresenter.KeysProblemWayOut, text);
        Assert.Equal(text, none);
    }

    [Fact]
    public void Several_keys_that_cant_be_used_are_named_together()
    {
        var (title, text) = SoundKeysPresenter.KeysProblem(
        [
            Failed("s1", "Air horn", "Ctrl+Alt+Digit1", "Another app is using this shortcut."),
            Failed("s2", "Applause", "Ctrl+Alt+Digit2", "Another app is using this shortcut."),
        ]);

        Assert.Equal("Some sound keys aren't working", title);
        Assert.Equal(
            "2 sound keys can't be used, most likely because another app uses them: “Air horn”, “Applause”. " + SoundKeysPresenter.KeysProblemWayOut,
            text);
    }

    [Fact]
    public void A_long_reason_is_cut_short_so_the_balloon_still_says_where_to_fix_it()
    {
        var (_, text) = SoundKeysPresenter.KeysProblem([Failed("s1", "Air horn", "Ctrl+Alt+Digit1", new string('x', 300))]);

        Assert.Equal(255, text.Length);
        Assert.Equal("Ctrl + Alt + 1 for “Air horn”: " + new string('x', 162) + "… " + SoundKeysPresenter.KeysProblemWayOut, text);
    }

    [Fact]
    public void Cutting_it_short_never_splits_an_emoji()
    {
        // The cut would fall between the two halves of the emoji, so it's left out whole.
        var reason = new string('x', 161) + "😀" + new string('y', 20);

        var (_, text) = SoundKeysPresenter.KeysProblem([Failed("s1", "Air horn", "Ctrl+Alt+Digit1", reason)]);

        Assert.Equal("Ctrl + Alt + 1 for “Air horn”: " + new string('x', 161) + "… " + SoundKeysPresenter.KeysProblemWayOut, text);
        AssertNoLoneSurrogates(text);
    }

    [Fact]
    public void Many_keys_that_cant_be_used_still_fit_a_balloon()
    {
        var failed = Enumerable.Range(1, 12)
            .Select(i => Failed("s" + i, string.Create(CultureInfo.InvariantCulture, $"Sound with a really rather long name {i:00}"), "Ctrl+Alt+Digit" + (i % 10), "Another app is using this shortcut."))
            .ToList();

        var (title, text) = SoundKeysPresenter.KeysProblem(failed);

        Assert.True(title.Length <= 63);
        Assert.True(text.Length <= 255, text.Length.ToString(CultureInfo.InvariantCulture));
        Assert.StartsWith("12 sound keys can't be used, most likely because another app uses them: “Sound with a really rather long…”", text, StringComparison.Ordinal);
        Assert.EndsWith("… " + SoundKeysPresenter.KeysProblemWayOut, text, StringComparison.Ordinal);
        AssertNoLoneSurrogates(text);
    }

    [Fact]
    public void Long_names_are_cut_short_without_splitting_an_emoji_and_stay_on_one_line()
    {
        var (_, cutName) = SoundKeysPresenter.KeysProblem([Failed("s1", new string('a', 30) + "😀bbbb", "Ctrl+Alt+Digit1", "Taken.")]);
        var (_, exactly32) = SoundKeysPresenter.KeysProblem([Failed("s1", new string('n', 32), "Ctrl+Alt+Digit1", "Taken.")]);
        var (_, longName) = SoundKeysPresenter.KeysProblem([Failed("s1", new string('n', 40), "Ctrl+Alt+Digit1", "Taken.")]);
        var (_, twoLines) = SoundKeysPresenter.KeysProblem([Failed("s1", "Air\r\nhorn", "Ctrl+Alt+Digit1", "Taken\nnow.")]);
        var (_, blank) = SoundKeysPresenter.KeysProblem([Failed("s1", " ", "Ctrl+Alt+Digit1", "Taken.")]);

        Assert.StartsWith($"Ctrl + Alt + 1 for “{new string('a', 30)}…”: Taken.", cutName, StringComparison.Ordinal);
        AssertNoLoneSurrogates(cutName);
        Assert.StartsWith($"Ctrl + Alt + 1 for “{new string('n', 32)}”: Taken.", exactly32, StringComparison.Ordinal);
        Assert.StartsWith($"Ctrl + Alt + 1 for “{new string('n', 31)}…”: Taken.", longName, StringComparison.Ordinal);
        Assert.StartsWith("Ctrl + Alt + 1 for “Air  horn”: Taken now.", twoLines, StringComparison.Ordinal);
        Assert.DoesNotContain(twoLines, char.IsControl);
        Assert.StartsWith("Ctrl + Alt + 1 for “Sound”: Taken.", blank, StringComparison.Ordinal);
    }

    [Fact]
    public void Bad_input_is_refused()
    {
        Assert.Throws<ArgumentNullException>(() => SoundKeysPresenter.Status(null!, Now, true));
        Assert.Throws<ArgumentNullException>(() => SoundKeysPresenter.ShortStatus(null!, Now, true));
        Assert.Throws<ArgumentNullException>(() => SoundKeysPresenter.ShowsTest(null!, true));
        Assert.Throws<ArgumentNullException>(() => SoundKeysPresenter.TestButtonLabel(null!));
        Assert.Throws<ArgumentNullException>(() => SoundKeysPresenter.HasKeys(null!));
        Assert.Throws<ArgumentNullException>(() => SoundKeysPresenter.KeysProblem(null!));
    }

    private static HotkeyBindingStatus Failed(string soundId, string name, string keys, string? message)
    {
        Assert.True(HotkeyGesture.TryParse(keys, out var gesture, out var reason), reason);
        var binding = new HotkeyBinding(HotkeyBindingMapper.SoundBindingId(soundId), name, gesture, new HotkeyIntent(HotkeyIntentKind.PlaySound, soundId));
        return new HotkeyBindingStatus(binding, new HotkeyCheckResult(HotkeyStatusKind.UsedByAnotherApp, message));
    }

    private static void AssertNoLoneSurrogates(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]))
            {
                Assert.True(i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]), $"A lone high surrogate at {i}.");
                i++;
            }
            else
            {
                Assert.False(char.IsLowSurrogate(text[i]), $"A lone low surrogate at {i}.");
            }
        }
    }
}
