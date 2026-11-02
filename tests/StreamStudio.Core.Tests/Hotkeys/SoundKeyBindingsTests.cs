using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Hotkeys;

/// <summary>
/// 0.10.0: her sounds' keys are only registered while her sound keys are on (she's live, or testing them). The rest of
/// the time they stand by: they're still in the list, so clashes with her other shortcuts show, but they're let go of so
/// her game gets those keys. Her other shortcuts (Mute mic, Stop all sounds, the chat window's, stickers and the rest) are
/// registered all the time, and are never let go of when her sound keys switch on or off.
/// </summary>
public sealed class SoundKeyBindingsTests
{
    private static readonly HotkeySettings HerShortcuts = new() { MuteMic = "Ctrl+KeyM", StopAllSounds = "Ctrl+Alt+Digit0", ChatWindow = "Ctrl+Alt+KeyC" };

    [Fact]
    public void Her_sound_keys_stand_by_unless_they_are_on_and_her_other_shortcuts_dont_change()
    {
        var state = HerBoards();

        var off = HotkeyBindingMapper.CreateBindings(state, HerShortcuts, chatWindowOpen: true);
        var on = HotkeyBindingMapper.CreateBindings(state, HerShortcuts, chatWindowOpen: true, soundKeysOn: true);

        string[] ids = ["app:stop-all-sounds", "app:mute-mic", "sound:s1", "sound:s3", "sound:s4", "sticker:st1", HotkeyBindingMapper.ChatWindowId];
        Assert.Equal(ids, off.Select(b => b.Id).ToArray());
        Assert.Equal(ids, on.Select(b => b.Id).ToArray());
        Assert.All(off, b => Assert.Equal(HotkeyBindingMapper.IsSoundBinding(b.Id), b.Standby));
        Assert.All(on, b => Assert.False(b.Standby));
        Assert.Equal(off.Where(b => !b.Standby).ToArray(), on.Where(b => !HotkeyBindingMapper.IsSoundBinding(b.Id)).ToArray());
    }

    [Fact]
    public void A_sound_key_still_plays_its_sound_and_keeps_its_name()
    {
        var bindings = HotkeyBindingMapper.CreateBindings(HerBoards(), HerShortcuts, soundKeysOn: true);

        var airHorn = bindings.Single(b => b.Id == "sound:s1");
        Assert.Equal("Air horn", airHorn.Name);
        Assert.Equal(new HotkeyIntent(HotkeyIntentKind.PlaySound, "s1"), airHorn.Intent);
        Assert.Equal("Ctrl+Alt+Digit1", airHorn.Gesture.ToCanonicalString());

        // A sound without a name is called "Sound"; sounds on every board get their keys, not just the one showing.
        Assert.Equal("Sound", bindings.Single(b => b.Id == "sound:s3").Name);
        Assert.Contains(bindings, b => b.Id == "sound:s4");
        Assert.DoesNotContain(bindings, b => b.Id == "sound:s2");
    }

    [Fact]
    public void Switching_her_sound_keys_on_or_off_changes_the_shortcuts_but_nothing_else_does()
    {
        var state = HerBoards();

        var off = HotkeyBindingMapper.CreateBindings(state, HerShortcuts);
        var offAgain = HotkeyBindingMapper.CreateBindings(StudioJson.DeepClone(state), HerShortcuts);
        var on = HotkeyBindingMapper.CreateBindings(state, HerShortcuts, soundKeysOn: true);

        // The shortcuts are only registered again when they differ.
        Assert.True(off.SequenceEqual(offAgain));
        Assert.False(off.SequenceEqual(on));
    }

    [Fact]
    public void A_sound_key_standing_by_says_so_and_isnt_a_problem()
    {
        var statuses = HotkeyBindingMapper.MarkDuplicates(HotkeyBindingMapper.CreateBindings(HerBoards(), HerShortcuts));

        var airHorn = statuses.Single(s => s.Binding.Id == "sound:s1").Status;
        Assert.Equal(HotkeyStatusKind.Standby, airHorn.Status);
        Assert.Equal("Works while you're live, or while you test your keys.", airHorn.Message);
        Assert.Equal(HotkeyBindingMapper.StandbyMessage, airHorn.Message);
        Assert.Null(airHorn.ConflictingBindingId);
        Assert.Equal(new HotkeyCheckResult(HotkeyStatusKind.Registered, "Ready."), statuses.Single(s => s.Binding.Id == "app:mute-mic").Status);
    }

    [Fact]
    public void Clashes_with_her_other_shortcuts_still_show_while_her_sound_keys_are_off()
    {
        var state = new StudioState
        {
            Soundboards =
            {
                new Soundboard
                {
                    Id = "b1",
                    Sounds =
                    {
                        new SoundItem { Id = "s1", Name = "Air horn", Hotkey = "Ctrl+KeyM" },
                        new SoundItem { Id = "s2", Name = "Applause", Hotkey = "Ctrl+Alt+Digit2" },
                        new SoundItem { Id = "s3", Name = "Drum roll", Hotkey = "Ctrl+Alt+Digit2" },
                    },
                },
            },
            Stickers = { new Sticker { Id = "st1", Name = "Hearts", Hotkey = "Ctrl+Alt+Digit2" } },
        };

        foreach (var soundKeysOn in new[] { false, true })
        {
            var statuses = HotkeyBindingMapper.MarkDuplicates(HotkeyBindingMapper.CreateBindings(state, HerShortcuts, soundKeysOn: soundKeysOn));

            // Mute mic was there first, so the sound recorded with its keys is the one that says so.
            Assert.Equal(new HotkeyCheckResult(HotkeyStatusKind.DuplicateInApp, "Already used by Mute/unmute mic.", "app:mute-mic"), Status(statuses, "sound:s1"));
            Assert.Equal(new HotkeyCheckResult(HotkeyStatusKind.Registered, "Ready."), Status(statuses, "app:mute-mic"));
            Assert.Equal(new HotkeyCheckResult(HotkeyStatusKind.DuplicateInApp, "Already used by Applause.", "sound:s2"), Status(statuses, "sound:s3"));

            // A sound's key keeps winning its keys while it stands by, so which one wins doesn't change when she goes live.
            Assert.Equal(new HotkeyCheckResult(HotkeyStatusKind.DuplicateInApp, "Already used by Applause.", "sound:s2"), Status(statuses, "sticker:st1"));
            Assert.Equal(soundKeysOn ? HotkeyStatusKind.Registered : HotkeyStatusKind.Standby, Status(statuses, "sound:s2").Status);
        }
    }

    [Fact]
    public void Going_live_registers_her_sound_keys_and_keeps_her_other_shortcuts_as_they_are()
    {
        var state = HerBoards();
        var plan = HotkeyRegistrationPlan.Create(
            Held(("app:stop-all-sounds", "Ctrl+Alt+Digit0"), ("app:mute-mic", "Ctrl+KeyM"), ("sticker:st1", "Ctrl+Alt+KeyH")),
            HotkeyBindingMapper.CreateBindings(state, HerShortcuts, soundKeysOn: true));

        Assert.Empty(plan.Release);
        Assert.Equal(
            [
                ("app:stop-all-sounds", HotkeyPlanAction.Keep),
                ("app:mute-mic", HotkeyPlanAction.Keep),
                ("sound:s1", HotkeyPlanAction.Register),
                ("sound:s3", HotkeyPlanAction.Register),
                ("sound:s4", HotkeyPlanAction.Register),
                ("sticker:st1", HotkeyPlanAction.Keep),
            ],
            Actions(plan));
    }

    [Fact]
    public void When_her_sound_keys_go_off_only_they_are_let_go_of()
    {
        var state = HerBoards();
        var plan = HotkeyRegistrationPlan.Create(
            Held(("app:stop-all-sounds", "Ctrl+Alt+Digit0"), ("app:mute-mic", "Ctrl+KeyM"), ("sound:s1", "Ctrl+Alt+Digit1"), ("sound:s3", "Ctrl+Alt+Digit3"), ("sound:s4", "Ctrl+Alt+Digit4"), ("sticker:st1", "Ctrl+Alt+KeyH")),
            HotkeyBindingMapper.CreateBindings(state, HerShortcuts));

        Assert.Equal(["sound:s1", "sound:s3", "sound:s4"], plan.Release.ToArray());
        Assert.Equal(
            [
                ("app:stop-all-sounds", HotkeyPlanAction.Keep),
                ("app:mute-mic", HotkeyPlanAction.Keep),
                ("sound:s1", HotkeyPlanAction.Standby),
                ("sound:s3", HotkeyPlanAction.Standby),
                ("sound:s4", HotkeyPlanAction.Standby),
                ("sticker:st1", HotkeyPlanAction.Keep),
            ],
            Actions(plan));
        Assert.All(plan.Items, i => Assert.Null(i.Duplicate));
    }

    [Fact]
    public void While_she_isnt_live_her_sound_keys_are_never_asked_for()
    {
        var plan = HotkeyRegistrationPlan.Create(Held(), HotkeyBindingMapper.CreateBindings(HerBoards(), HerShortcuts));

        Assert.Empty(plan.Release);
        Assert.DoesNotContain(plan.Items, i => HotkeyBindingMapper.IsSoundBinding(i.Binding.Id) && i.Action != HotkeyPlanAction.Standby);
        Assert.Equal(["app:stop-all-sounds", "app:mute-mic", "sticker:st1"], plan.Items.Where(i => i.Action == HotkeyPlanAction.Register).Select(i => i.Binding.Id).ToArray());
    }

    [Fact]
    public void A_sound_key_that_clashes_is_skipped_rather_than_standing_by()
    {
        var state = new StudioState
        {
            Soundboards = { new Soundboard { Id = "b1", Sounds = { new SoundItem { Id = "s1", Name = "Air horn", Hotkey = "Ctrl+KeyM" } } } },
        };

        var plan = HotkeyRegistrationPlan.Create(Held(("app:mute-mic", "Ctrl+KeyM")), HotkeyBindingMapper.CreateBindings(state, HerShortcuts));

        var sound = plan.Items.Single(i => i.Binding.Id == "sound:s1");
        Assert.Equal(HotkeyPlanAction.Skip, sound.Action);
        Assert.Equal("Already used by Mute/unmute mic.", sound.Duplicate!.Message);
        Assert.Equal(HotkeyPlanAction.Keep, plan.Items.Single(i => i.Binding.Id == "app:mute-mic").Action);
    }

    [Fact]
    public void The_chat_windows_key_still_comes_and_goes_with_the_window_whatever_her_sound_keys_do()
    {
        foreach (var soundKeysOn in new[] { false, true })
        {
            Assert.DoesNotContain(HotkeyBindingMapper.CreateBindings(HerBoards(), HerShortcuts, soundKeysOn: soundKeysOn), b => b.Id == HotkeyBindingMapper.ChatWindowId);
            var open = HotkeyBindingMapper.CreateBindings(HerBoards(), HerShortcuts, chatWindowOpen: true, soundKeysOn: soundKeysOn);
            Assert.False(open.Single(b => b.Id == HotkeyBindingMapper.ChatWindowId).Standby);
        }
    }

    // Three boards like hers, with a few sounds: one without a key, one without a name, one on another board.
    private static StudioState HerBoards() => new()
    {
        Soundboards =
        {
            new Soundboard
            {
                Id = "b1",
                Name = "Soundboard",
                Sounds =
                {
                    new SoundItem { Id = "s1", Name = "Air horn", Hotkey = "Ctrl+Alt+Digit1" },
                    new SoundItem { Id = "s2", Name = "Applause" },
                    new SoundItem { Id = "s3", Name = " ", Hotkey = "Ctrl+Alt+Digit3" },
                },
            },
            new Soundboard { Id = "b2", Name = "Raid", Sounds = { new SoundItem { Id = "s4", Name = "Drum roll", Hotkey = "Ctrl+Alt+Digit4" } } },
            new Soundboard { Id = "b3", Name = "Empty" },
        },
        Stickers = { new Sticker { Id = "st1", Name = "Hearts", Hotkey = "Ctrl+Alt+KeyH" } },
    };

    private static HotkeyCheckResult Status(IReadOnlyList<HotkeyBindingStatus> statuses, string id) => statuses.Single(s => s.Binding.Id == id).Status;

    private static List<(string Id, HotkeyPlanAction Action)> Actions(HotkeyRegistrationPlan plan) =>
        plan.Items.Select(i => (i.Binding.Id, i.Action)).ToList();

    private static Dictionary<string, HotkeyGesture> Held(params (string Id, string Keys)[] held) =>
        held.ToDictionary(h => h.Id, h => Parse(h.Keys), StringComparer.Ordinal);

    private static HotkeyGesture Parse(string keys)
    {
        Assert.True(HotkeyGesture.TryParse(keys, out var gesture, out var reason), reason);
        return gesture;
    }
}
