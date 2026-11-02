using StreamStudio.Core.Hotkeys;

namespace StreamStudio.Core.Chat;

/// <summary>
/// Decides when to tell her that the chat window's shortcut isn't working (another app has its keys, say): once each
/// time the window opens, since its shortcut is only registered while it's open, and again if other keys she picks don't
/// work either. Safe to use from any thread.
/// </summary>
public sealed class ChatShortcutWatch
{
    private readonly object _gate = new();
    private string? _toldAbout;

    /// <summary>
    /// The chat window's shortcut when registering it has just failed and she hasn't been told about those keys yet;
    /// otherwise null.
    /// </summary>
    /// <param name="current">The shortcuts registered now, with how each went.</param>
    public HotkeyBindingStatus? Check(IReadOnlyList<HotkeyBindingStatus> current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var chat = current.FirstOrDefault(s => s.Binding.Id == HotkeyBindingMapper.ChatWindowId);
        lock (_gate)
        {
            switch (chat?.Status.Status)
            {
                // The window is closed (or its shortcut cleared), or the shortcut works: a new problem is worth telling.
                case null or HotkeyStatusKind.Registered:
                    _toldAbout = null;
                    return null;

                // Paused while she records a shortcut on the Shortcuts page: it comes back by itself.
                case HotkeyStatusKind.NotSet:
                    return null;
            }

            var keys = chat!.Binding.Gesture.ToCanonicalString();
            if (string.Equals(keys, _toldAbout, StringComparison.Ordinal)) return null;
            _toldAbout = keys;
            return chat;
        }
    }
}
