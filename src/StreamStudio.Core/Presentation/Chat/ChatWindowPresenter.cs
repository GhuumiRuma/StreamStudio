using System.Text;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Presentation.Chat;

/// <summary>One message in the chat window, ready to draw. Everything in it is plain text: nothing is parsed or clickable.</summary>
/// <param name="Key">The message's identity, for keeping its drawing between redraws.</param>
/// <param name="NameColor">"#RRGGBB", light enough to read over a game.</param>
/// <param name="IsAction">A "/me" message: no colon after the name, and the words in the name's colour.</param>
public sealed record ChatWindowLine(string Key, string Name, string NameColor, IReadOnlyList<ChatBadgeView> Badges, bool IsAction, IReadOnlyList<ChatWindowPart> Parts);

/// <summary>A piece of a message: words, or an emote's picture with its words to show when the picture can't.</summary>
/// <param name="EmoteUrl">The picture on Twitch's emote server (its still version), or null for words.</param>
public sealed record ChatWindowPart(string Text, string? EmoteUrl = null)
{
    public bool IsEmote => EmoteUrl is not null;
}

/// <summary>The words and choices of the chat window over a game, and of the buttons that open it.</summary>
public static class ChatWindowPresenter
{
    public const string OpenLabel = "Open chat window";
    public const string CloseLabel = "Close chat window";
    public const string LockLabel = "Lock chat window";
    public const string UnlockLabel = "Unlock chat window";

    /// <summary>What the open button explains, on the Studio page and the Chat page.</summary>
    public const string OpenHint = "Pops your combined chat into a small window that stays on top of your game.";

    /// <summary>Dismissing the quit tip remembers this, with the chat panel's other notes.</summary>
    public const string QuitTipId = "chat-window-quit";

    public const string QuitTip = "The chat window closes when Stream Studio closes. Minimize Stream Studio instead of closing it.";

    /// <summary>Dismissing the note about viewers seeing the window remembers this, with the chat panel's other notes.</summary>
    public const string OnStreamNoteId = "chat-window-on-stream";

    public const string OnStreamNote = "Viewers can see the chat window, because a scene shows the whole screen it's on. Game capture and window capture leave it out.";

    /// <summary>The toolbar's hint when the shortcut can't be used: the Lock button locks it, and this says how to unlock it again.</summary>
    public const string LockHintWithoutShortcut = "Lock it so clicks go through. Unlock it from the tray or the chat in Studio.";

    /// <summary>The tray balloon's title when the open window's shortcut can't be registered (at most 63 characters).</summary>
    public const string ShortcutProblemTitle = "The chat window's shortcut isn't working";

    /// <summary>The ways to unlock it that don't need the shortcut, at the end of the tray balloon.</summary>
    public const string ShortcutProblemWayOut =
        "To unlock the window, right-click the Stream Studio icon next to the clock and choose Unlock chat window, or use the chat in Studio. You can pick other keys on the Shortcuts page.";

    /// <summary>The window's text colour, the same as the app's.</summary>
    public const string TextColor = "#F7F2FF";

    public const string NotSetUp = "Chat isn't set up yet. Add a Twitch channel on the Chat page, or connect YouTube or Kick.";
    public const string CantRead = "Can't read chat right now.";
    public const string Reconnecting = "Reconnecting to chat…";
    public const string NoMessages = "No chat messages yet.";
    public const string GettingReady = "Getting chat ready…";

    /// <summary>
    /// The one line that shows when chat isn't coming in, instead of an empty box, or null when there's nothing to say.
    /// </summary>
    public static string? Status(IReadOnlyList<ChatSourceStatus> sources, bool hasMessages)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Any(s => s.State == ChatConnectionState.Connected))
            return hasMessages ? null : NoMessages;
        if (sources.FirstOrDefault(s => s.State == ChatConnectionState.Reconnecting) is { } reconnecting)
            return Problem(Reconnecting, reconnecting.Problem);
        if (sources.FirstOrDefault(s => s.State == ChatConnectionState.Failed) is { } failed)
            return Problem(CantRead, failed.Problem);
        var anyNotSetUp = sources.Any(s => s.State == ChatConnectionState.NotSetUp);
        if (hasMessages) return null;
        if (anyNotSetUp && !sources.Any(s => s.State == ChatConnectionState.Connecting)) return NotSetUp;
        return sources.Any(s => s.State is ChatConnectionState.Connecting or ChatConnectionState.Off)
            ? GettingReady
            : NotSetUp;
    }

    private static string Problem(string text, string? problem) =>
        string.IsNullOrWhiteSpace(problem) ? text : $"{text} {Plain(problem.Trim())}";

    /// <summary>
    /// A name colour that reads well over a busy game: Twitch's colour softened toward the text colour the way the chat
    /// panel does it, then lightened while it's too dark to read.
    /// </summary>
    public static string ReadableNameColor(string? color)
    {
        var (r, g, b) = Parse(ChatPanelPresenter.NameColor(color));
        var text = Parse(TextColor);
        (r, g, b) = Mix((r, g, b), text, 0.28);
        for (var i = 0; i < 4 && Luminance(r, g, b) < 0.3; i++)
        {
            (r, g, b) = Mix((r, g, b), text, 0.3);
        }

        return $"#{r:X2}{g:X2}{b:X2}";
    }

    /// <summary>The text size after pressing A− (<paramref name="direction"/> below 0) or A+ (above 0).</summary>
    public static double TextSizeStep(double current, int direction)
    {
        var size = double.IsFinite(current) ? Math.Round(current) : ChatWindowSettings.DefaultTextSize;
        return Math.Clamp(size + 2 * Math.Sign(direction), ChatWindowSettings.MinTextSize, ChatWindowSettings.MaxTextSize);
    }

    /// <summary>How dark the background is, as a whole percent for the toolbar.</summary>
    public static int BackgroundPercent(double background)
    {
        var value = double.IsFinite(background) ? background : ChatWindowSettings.DefaultBackground;
        return (int)Math.Round(Math.Clamp(value, ChatWindowSettings.MinBackground, ChatWindowSettings.MaxBackground) * 100);
    }

    /// <summary>
    /// The toolbar's hint: "Press Ctrl + Alt + C to lock" while the shortcut works, or, when it's cleared or can't be
    /// registered (another app has its keys, say), how else to unlock it. Just after the window opens, before its shortcut
    /// is registered, it names the shortcut; it changes if registering it fails.
    /// </summary>
    /// <param name="shortcut">The chat window's shortcut in settings, like "Ctrl+Alt+KeyC", or null when it's cleared.</param>
    /// <param name="current">The shortcuts registered now, with how each went.</param>
    public static string LockHint(string? shortcut, IReadOnlyList<HotkeyBindingStatus> current)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (!HotkeyGesture.TryParse(shortcut, out var gesture, out _)) return LockHintWithoutShortcut;
        var registered = current.FirstOrDefault(s => s.Binding.Id == HotkeyBindingMapper.ChatWindowId && s.Binding.Gesture.Equals(gesture));
        return registered is null || registered.Status.Status == HotkeyStatusKind.Registered
            ? $"Press {gesture.ToFriendlyString()} to lock"
            : LockHintWithoutShortcut;
    }

    /// <summary>
    /// The tray balloon's words when the open window's shortcut can't be registered: what's wrong, then how else to unlock
    /// it. It fits a balloon (at most 255 characters): what's wrong is cut short if it has to be, never the way out.
    /// </summary>
    public static string ShortcutProblem(HotkeyBindingStatus shortcut)
    {
        ArgumentNullException.ThrowIfNull(shortcut);
        var problem = string.IsNullOrWhiteSpace(shortcut.Status.Message) ? "It can't be used." : shortcut.Status.Message.Trim();
        var keys = shortcut.Binding.Gesture.ToFriendlyString();
        var first = $"{keys}: {problem}";
        var room = 255 - ShortcutProblemWayOut.Length - 1;
        if (first.Length > room) first = first[..(room - 1)].TrimEnd() + "…";
        return first + " " + ShortcutProblemWayOut;
    }

    /// <summary>The quit tip shows while the window is open and the main window's X quits Stream Studio, until she dismisses it.</summary>
    public static bool ShowsQuitTip(AppSettings settings, bool open)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return open
            && settings.CloseWindow != CloseWindowAction.Tray
            && !(settings.ChatPanel?.DismissedNotes ?? []).Contains(QuitTipId, StringComparer.Ordinal);
    }

    /// <summary>
    /// The note about viewers seeing the window shows while it's open on a screen a scene shows whole (and Windows
    /// can't keep it out of screen captures), until she dismisses it.
    /// </summary>
    public static bool ShowsOnStreamNote(AppSettings settings, bool open, bool viewersCanSee)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return open
            && viewersCanSee
            && !(settings.ChatPanel?.DismissedNotes ?? []).Contains(OnStreamNoteId, StringComparer.Ordinal);
    }

    /// <summary>A message as the window draws it: badges, name and words like the chat panel, all as plain text.</summary>
    public static ChatWindowLine Line(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var badges = message.Badges.Select(ChatPanelPresenter.Badge).OfType<ChatBadgeView>().ToArray();
        var parts = new List<ChatWindowPart>(message.Fragments.Count);
        foreach (var fragment in message.Fragments)
        {
            var text = Plain(fragment.Text);
            if (fragment.IsEmote && fragment.EmoteUrl is { } url && EmoteImagePolicy.Still(url) is var still && EmoteImagePolicy.IsAllowed(still))
            {
                parts.Add(new ChatWindowPart(text, still));
            }
            else if (text.Length > 0)
            {
                parts.Add(new ChatWindowPart(text));
            }
        }

        var name = Plain(string.IsNullOrWhiteSpace(message.DisplayName) ? message.UserLogin : message.DisplayName);
        return new ChatWindowLine(Key(message), name, ReadableNameColor(message.Color), badges, message.IsAction, parts);
    }

    /// <summary>A message's identity in the window.</summary>
    public static string Key(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return $"{(int)message.Platform}:{message.Id}";
    }

    /// <summary>
    /// Text exactly as typed, except that line breaks, tabs and other control characters become spaces, so a message
    /// stays one paragraph and can't fill the window with empty lines.
    /// </summary>
    public static string Plain(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (!text.Any(IsBreak)) return text;
        var plain = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            plain.Append(IsBreak(c) ? ' ' : c);
        }

        return plain.ToString();
    }

    // WPF also starts a new line at Unicode's line and paragraph separators.
    private static bool IsBreak(char c) => char.IsControl(c) || c is '\u2028' or '\u2029';

    private static (int R, int G, int B) Parse(string hex) =>
        (Convert.ToInt32(hex.Substring(1, 2), 16), Convert.ToInt32(hex.Substring(3, 2), 16), Convert.ToInt32(hex.Substring(5, 2), 16));

    private static (int R, int G, int B) Mix((int R, int G, int B) from, (int R, int G, int B) toward, double amount)
    {
        return (Blend(from.R, toward.R), Blend(from.G, toward.G), Blend(from.B, toward.B));

        int Blend(int a, int b) => (int)Math.Round(a + (b - a) * amount, MidpointRounding.AwayFromZero);
    }

    /// <summary>WCAG relative luminance, 0 (black) to 1 (white).</summary>
    private static double Luminance(int r, int g, int b) => 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);

    private static double Linear(int channel)
    {
        var c = channel / 255.0;
        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }
}
