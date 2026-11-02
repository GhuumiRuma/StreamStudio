using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Hotkeys;

/// <summary>
/// Which global shortcuts are let go of and which are registered when the set changes: opening or closing the chat
/// window adds or removes its shortcut without letting go of her other shortcuts, even for a moment.
/// </summary>
public sealed class HotkeyRegistrationPlanTests
{
    private static readonly HotkeySettings HerShortcuts = new() { MuteMic = "Ctrl+KeyM", ChatWindow = "Ctrl+Alt+KeyC" };

    [Fact]
    public void Opening_and_closing_the_chat_window_never_lets_go_of_her_other_shortcuts()
    {
        var closed = HotkeyBindingMapper.CreateBindings(new StudioState(), HerShortcuts);
        var open = HotkeyBindingMapper.CreateBindings(new StudioState(), HerShortcuts, chatWindowOpen: true);

        var atStart = HotkeyRegistrationPlan.Create(Held(), closed);
        var opening = HotkeyRegistrationPlan.Create(Held(("app:mute-mic", "Ctrl+KeyM")), open);
        var closing = HotkeyRegistrationPlan.Create(Held(("app:mute-mic", "Ctrl+KeyM"), (HotkeyBindingMapper.ChatWindowId, "Ctrl+Alt+KeyC")), closed);

        Assert.Empty(atStart.Release);
        Assert.Equal([("app:mute-mic", HotkeyPlanAction.Register)], Actions(atStart));
        Assert.Empty(opening.Release);
        Assert.Equal([("app:mute-mic", HotkeyPlanAction.Keep), (HotkeyBindingMapper.ChatWindowId, HotkeyPlanAction.Register)], Actions(opening));
        Assert.Equal([HotkeyBindingMapper.ChatWindowId], closing.Release.ToArray());
        Assert.Equal([("app:mute-mic", HotkeyPlanAction.Keep)], Actions(closing));
    }

    [Fact]
    public void Nothing_changes_when_the_shortcuts_are_the_same()
    {
        var plan = HotkeyRegistrationPlan.Create(
            Held(("app:mute-mic", "Ctrl+KeyM"), (HotkeyBindingMapper.ChatWindowId, "Ctrl+Alt+KeyC")),
            HotkeyBindingMapper.CreateBindings(new StudioState(), HerShortcuts, chatWindowOpen: true));

        Assert.Empty(plan.Release);
        Assert.All(plan.Items, i => Assert.Equal(HotkeyPlanAction.Keep, i.Action));
    }

    [Fact]
    public void A_shortcut_given_other_keys_is_let_go_and_registered_again()
    {
        var plan = HotkeyRegistrationPlan.Create(Held(("app:mute-mic", "Ctrl+KeyM")), [Binding("app:mute-mic", "Ctrl+Shift+KeyM")]);

        Assert.Equal(["app:mute-mic"], plan.Release.ToArray());
        Assert.Equal([("app:mute-mic", HotkeyPlanAction.Register)], Actions(plan));
    }

    [Fact]
    public void Keys_swapped_between_two_shortcuts_are_let_go_of_before_either_is_registered()
    {
        var plan = HotkeyRegistrationPlan.Create(
            Held(("one", "Ctrl+Alt+Digit1"), ("two", "Ctrl+Alt+Digit2")),
            [Binding("one", "Ctrl+Alt+Digit2"), Binding("two", "Ctrl+Alt+Digit1")]);

        Assert.Equal(["one", "two"], plan.Release.ToArray());
        Assert.Equal([("one", HotkeyPlanAction.Register), ("two", HotkeyPlanAction.Register)], Actions(plan));
    }

    [Fact]
    public void When_an_earlier_shortcut_takes_its_keys_the_later_one_is_let_go_and_says_why()
    {
        var settings = new HotkeySettings { ClearScreen = "Ctrl+Alt+KeyC", ChatWindow = "Ctrl+Alt+KeyC" };

        var plan = HotkeyRegistrationPlan.Create(
            Held((HotkeyBindingMapper.ChatWindowId, "Ctrl+Alt+KeyC")),
            HotkeyBindingMapper.CreateBindings(new StudioState(), settings, chatWindowOpen: true));

        Assert.Equal([HotkeyBindingMapper.ChatWindowId], plan.Release.ToArray());
        Assert.Equal([("app:clear-screen", HotkeyPlanAction.Register), (HotkeyBindingMapper.ChatWindowId, HotkeyPlanAction.Skip)], Actions(plan));
        var skipped = plan.Items[1].Duplicate!;
        Assert.Equal(HotkeyStatusKind.DuplicateInApp, skipped.Status);
        Assert.Equal("Already used by Clear screen.", skipped.Message);
        Assert.Equal("app:clear-screen", skipped.ConflictingBindingId);
        Assert.Null(plan.Items[0].Duplicate);
    }

    [Fact]
    public void One_that_couldnt_be_registered_before_is_tried_again()
    {
        // Another app had its keys, so it isn't held.
        var plan = HotkeyRegistrationPlan.Create(
            Held(("app:mute-mic", "Ctrl+KeyM")),
            HotkeyBindingMapper.CreateBindings(new StudioState(), HerShortcuts, chatWindowOpen: true));

        Assert.Empty(plan.Release);
        Assert.Equal(HotkeyPlanAction.Register, plan.Items.Single(i => i.Binding.Id == HotkeyBindingMapper.ChatWindowId).Action);
    }

    [Fact]
    public void A_shortcut_that_only_changed_its_name_keeps_its_keys_and_takes_the_new_name()
    {
        var renamed = Binding("scene:Gaming", "Ctrl+Alt+Digit1") with { Name = "Switch to Gaming (new)" };

        var plan = HotkeyRegistrationPlan.Create(Held(("scene:Gaming", "Ctrl+Alt+Digit1")), [renamed]);

        Assert.Empty(plan.Release);
        var item = Assert.Single(plan.Items);
        Assert.Equal(HotkeyPlanAction.Keep, item.Action);
        Assert.Same(renamed, item.Binding);
    }

    [Fact]
    public void Shortcuts_no_longer_wanted_are_let_go_of_in_a_steady_order()
    {
        var plan = HotkeyRegistrationPlan.Create(Held(("b", "Ctrl+Alt+KeyB"), ("a", "Ctrl+Alt+KeyA"), ("c", "Ctrl+Alt+KeyD")), []);

        Assert.Equal(["a", "b", "c"], plan.Release.ToArray());
        Assert.Empty(plan.Items);
    }

    [Fact]
    public void Bad_input_is_refused()
    {
        Assert.Throws<ArgumentNullException>(() => HotkeyRegistrationPlan.Create(null!, []));
        Assert.Throws<ArgumentNullException>(() => HotkeyRegistrationPlan.Create(Held(), null!));
    }

    private static List<(string Id, HotkeyPlanAction Action)> Actions(HotkeyRegistrationPlan plan) =>
        plan.Items.Select(i => (i.Binding.Id, i.Action)).ToList();

    private static Dictionary<string, HotkeyGesture> Held(params (string Id, string Keys)[] held) =>
        held.ToDictionary(h => h.Id, h => Parse(h.Keys), StringComparer.Ordinal);

    private static HotkeyBinding Binding(string id, string keys) =>
        new(id, id, Parse(keys), new HotkeyIntent(HotkeyIntentKind.StopAllSounds));

    private static HotkeyGesture Parse(string keys)
    {
        Assert.True(HotkeyGesture.TryParse(keys, out var gesture, out var reason), reason);
        return gesture;
    }
}
