using StreamStudio.Core.Chat;
using StreamStudio.Core.Hotkeys;

namespace StreamStudio.Core.Tests.Chat;

/// <summary>When she's told that the chat window's shortcut isn't working: once each time the window opens.</summary>
public sealed class ChatShortcutWatchTests
{
    private static readonly HotkeyGesture CtrlAltC = new(true, true, false, false, "KeyC");
    private static readonly HotkeyGesture CtrlAltL = new(true, true, false, false, "KeyL");

    [Theory]
    [InlineData(HotkeyStatusKind.UsedByAnotherApp)]
    [InlineData(HotkeyStatusKind.DuplicateInApp)]
    [InlineData(HotkeyStatusKind.Invalid)]
    public void She_is_told_once_while_the_window_stays_open(HotkeyStatusKind status)
    {
        var watch = new ChatShortcutWatch();
        var failing = Chat(CtrlAltC, status);

        Assert.Same(failing, watch.Check([MuteMic(), failing]));
        Assert.Null(watch.Check([MuteMic(), failing]));
        Assert.Null(watch.Check([failing, MuteMic()]));
    }

    [Fact]
    public void She_is_told_again_after_the_window_closes_and_opens()
    {
        var watch = new ChatShortcutWatch();
        var failing = Chat(CtrlAltC, HotkeyStatusKind.UsedByAnotherApp);

        Assert.NotNull(watch.Check([failing]));
        Assert.Null(watch.Check([MuteMic()]));
        Assert.Same(failing, watch.Check([MuteMic(), failing]));
    }

    [Fact]
    public void Once_it_works_a_new_problem_is_told_again()
    {
        var watch = new ChatShortcutWatch();
        var failing = Chat(CtrlAltC, HotkeyStatusKind.UsedByAnotherApp);

        Assert.NotNull(watch.Check([failing]));
        Assert.Null(watch.Check([Chat(CtrlAltC, HotkeyStatusKind.Registered)]));
        Assert.Same(failing, watch.Check([failing]));
    }

    [Fact]
    public void Other_keys_that_dont_work_either_are_told_too()
    {
        var watch = new ChatShortcutWatch();
        var otherKeys = Chat(CtrlAltL, HotkeyStatusKind.UsedByAnotherApp);

        Assert.NotNull(watch.Check([Chat(CtrlAltC, HotkeyStatusKind.UsedByAnotherApp)]));
        Assert.Same(otherKeys, watch.Check([otherKeys]));
        Assert.Null(watch.Check([otherKeys]));
    }

    [Fact]
    public void Pausing_shortcuts_while_she_records_one_isnt_a_problem_and_doesnt_tell_her_again()
    {
        var watch = new ChatShortcutWatch();
        var failing = Chat(CtrlAltC, HotkeyStatusKind.UsedByAnotherApp);

        Assert.NotNull(watch.Check([failing]));
        Assert.Null(watch.Check([MuteMic(HotkeyStatusKind.NotSet), Chat(CtrlAltC, HotkeyStatusKind.NotSet)]));
        Assert.Null(watch.Check([failing]));
    }

    [Fact]
    public void Working_shortcuts_and_problems_with_her_other_shortcuts_arent_told_here()
    {
        var watch = new ChatShortcutWatch();

        Assert.Null(watch.Check([]));
        Assert.Null(watch.Check([MuteMic(HotkeyStatusKind.UsedByAnotherApp)]));
        Assert.Null(watch.Check([MuteMic(), Chat(CtrlAltC, HotkeyStatusKind.Registered)]));
    }

    [Fact]
    public void Bad_input_is_refused()
    {
        Assert.Throws<ArgumentNullException>(() => new ChatShortcutWatch().Check(null!));
    }

    private static HotkeyBindingStatus Chat(HotkeyGesture gesture, HotkeyStatusKind status) =>
        new(
            new HotkeyBinding(HotkeyBindingMapper.ChatWindowId, HotkeyBindingMapper.ChatWindowName, gesture, new HotkeyIntent(HotkeyIntentKind.ToggleChatWindow)),
            new HotkeyCheckResult(status, status == HotkeyStatusKind.Registered ? "Ready." : "Another app already uses that shortcut."));

    private static HotkeyBindingStatus MuteMic(HotkeyStatusKind status = HotkeyStatusKind.Registered) =>
        new(
            new HotkeyBinding("app:mute-mic", "Mute/unmute mic", new HotkeyGesture(true, false, false, false, "KeyM"), new HotkeyIntent(HotkeyIntentKind.ToggleMicMute)),
            new HotkeyCheckResult(status, status == HotkeyStatusKind.Registered ? "Ready." : "Another app already uses that shortcut."));
}
