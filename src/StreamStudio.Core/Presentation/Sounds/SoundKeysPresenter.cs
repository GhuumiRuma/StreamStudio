using System.Globalization;
using System.Text;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Presentation.Sounds;

/// <summary>
/// The words for her sounds' keys (0.10.0): when they work, her test, the warning for keys her game would lose, and the
/// tray balloon when some can't be used. Shown on the Soundboard page, in the sound editor, on the Shortcuts page and in
/// the pop-out soundboard.
/// </summary>
public static class SoundKeysPresenter
{
    public const string TestLabel = "Test keys";
    public const string StopTestLabel = "Stop test";

    /// <summary>What the Test keys button explains.</summary>
    public static readonly string TestHint =
        $"Turns your sound keys on for {(int)SoundKeys.TestLength.TotalMinutes} minutes so you can try them in your game. Viewers can't hear them, because you aren't live.";

    public const string NoKeys = "None of your sounds has a key yet. Add one with ✏️ Edit → Sound shortcut.";
    public const string Off = "Your sound keys work while you're live, or while you test them. Until then, your game keeps those keys.";
    public const string Live = "You're live, so your sound keys are on.";
    public const string Grace = "Your stream stopped. Your sound keys stay on for a minute in case it's only reconnecting.";

    public const string ShortNoKeys = "No sound keys yet";
    public const string ShortOff = "Sound keys: off until you go live";
    public const string ShortLive = "Sound keys: on (you're live)";
    public const string ShortGrace = "Sound keys: on for a minute (stream stopped)";

    /// <summary>Which keys make good sound keys, under the recorder.</summary>
    public const string Tip = "Tip: Ctrl + Alt + a number (like Ctrl + Alt + 1) makes a good sound key. Games rarely use those.";

    /// <summary>Shown under the recorder when a sound's key has no Ctrl, Alt, Shift or Win.</summary>
    public const string NoModifierWarning = "While your sound keys are on, your game won't get this key. Ctrl + Alt + a number is a safer choice.";

    /// <summary>The end of the tray balloon: where to pick other keys.</summary>
    public const string KeysProblemWayOut = "You can pick other keys on the Soundboard page with ✏️ Edit.";

    /// <summary>The line on the Soundboard page: whether her keys work right now, and why.</summary>
    /// <param name="hasKeys">At least one of her sounds has a key.</param>
    public static string Status(SoundKeysState state, DateTimeOffset now, bool hasKeys)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Live) return Live;
        if (state.TestEndsAt is { } end) return $"Testing your sound keys: {Countdown(end - now)} left. Viewers can't hear them, because you aren't live.";
        if (!hasKeys) return NoKeys;
        return state.InGrace ? Grace : Off;
    }

    /// <summary>The same, short enough for the pop-out soundboard.</summary>
    public static string ShortStatus(SoundKeysState state, DateTimeOffset now, bool hasKeys)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Live) return ShortLive;
        if (state.TestEndsAt is { } end) return $"Testing sound keys: {Countdown(end - now)} left";
        if (!hasKeys) return ShortNoKeys;
        return state.InGrace ? ShortGrace : ShortOff;
    }

    /// <summary>Whether the Test keys button shows: while she isn't live, and has a key to test or a test to stop.</summary>
    public static bool ShowsTest(SoundKeysState state, bool hasKeys)
    {
        ArgumentNullException.ThrowIfNull(state);
        return !state.Live && (hasKeys || state.Testing);
    }

    public static string TestButtonLabel(SoundKeysState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.Testing ? StopTestLabel : TestLabel;
    }

    /// <summary>Time left as m:ss, rounded up to the next second so it never shows 0:00 while the test is still on.</summary>
    public static string Countdown(TimeSpan left)
    {
        var seconds = (long)Math.Ceiling(Math.Max(0, left.TotalSeconds));
        return string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");
    }

    /// <summary>At least one sound on any board has a key she set.</summary>
    public static bool HasKeys(StudioState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.Soundboards.SelectMany(b => b.Sounds).Any(s => HotkeyGesture.TryParse(s.Hotkey, out _, out _));
    }

    /// <summary>
    /// The warning for a sound's key that has no Ctrl, Alt, Shift or Win (a keypad key or F13 to F24): while it's
    /// registered, only Stream Studio gets it. Null for other keys, and when it isn't set or can't be used.
    /// </summary>
    public static string? KeyWarning(string? hotkey) =>
        HotkeyGesture.TryParse(hotkey, out var gesture, out _) && !gesture.HasAnyModifier ? NoModifierWarning : null;

    /// <summary>
    /// The tray balloon when some sound keys couldn't be registered as her keys switched on (another app has them, say).
    /// The title fits a balloon's 63 characters, and the text its 255: names are cut short if they have to be, never the way out.
    /// </summary>
    public static (string Title, string Text) KeysProblem(IReadOnlyList<HotkeyBindingStatus> failed)
    {
        ArgumentNullException.ThrowIfNull(failed);
        if (failed.Count == 1)
        {
            var one = failed[0];
            var problem = string.IsNullOrWhiteSpace(one.Status.Message) ? "It can't be used." : Plain(one.Status.Message.Trim());
            return ("A sound key isn't working", Fit($"{one.Binding.Gesture.ToFriendlyString()} for “{Shorten(one.Binding.Name)}”: {problem}"));
        }

        var names = string.Join(", ", failed.Select(f => "“" + Shorten(f.Binding.Name) + "”"));
        return ("Some sound keys aren't working", Fit($"{failed.Count} sound keys can't be used, most likely because another app uses them: {names}."));
    }

    private static string Fit(string first)
    {
        var room = 255 - KeysProblemWayOut.Length - 1;
        if (first.Length > room) first = Cut(first, room - 1).TrimEnd() + "…";
        return first + " " + KeysProblemWayOut;
    }

    private static string Shorten(string name)
    {
        var plain = Plain(name).Trim();
        if (plain.Length == 0) return "Sound";
        return plain.Length <= 32 ? plain : Cut(plain, 31).TrimEnd() + "…";
    }

    // The first `length` characters, one fewer when the cut would split an emoji (a surrogate pair) in two.
    private static string Cut(string text, int length)
    {
        if (length > 0 && length < text.Length && char.IsHighSurrogate(text[length - 1])) length--;
        return text[..length];
    }

    // Line breaks and other control characters become spaces, so a name stays on one line.
    private static string Plain(string text)
    {
        if (!text.Any(char.IsControl)) return text;
        var plain = new StringBuilder(text.Length);
        foreach (var c in text) plain.Append(char.IsControl(c) ? ' ' : c);
        return plain.ToString();
    }
}
