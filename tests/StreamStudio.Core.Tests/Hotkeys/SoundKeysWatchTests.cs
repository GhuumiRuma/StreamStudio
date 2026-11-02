using StreamStudio.Core.Hotkeys;

namespace StreamStudio.Core.Tests.Hotkeys;

/// <summary>
/// When a sound's key can't be registered as her sound keys switch on (another app has it), she's told once with a tray
/// balloon, because she'll be in her game. Not again while they stay on, and not while they're off.
/// </summary>
public sealed class SoundKeysWatchTests
{
    [Fact]
    public void She_is_told_once_each_time_her_keys_switch_on()
    {
        var watch = new SoundKeysWatch();
        var live = new[] { Taken("s1", "Air horn", "Ctrl+Alt+Digit1"), Status("app:mute-mic", "Mute/unmute mic", "Ctrl+KeyM", HotkeyStatusKind.Registered) };
        var off = new[] { Status("sound:s1", "Air horn", "Ctrl+Alt+Digit1", HotkeyStatusKind.Standby), live[1] };

        var first = watch.Check(live, soundKeysOn: true);
        var again = watch.Check(live, soundKeysOn: true);
        var stopped = watch.Check(off, soundKeysOn: false);
        var nextStream = watch.Check(live, soundKeysOn: true);

        Assert.Equal("sound:s1", Assert.Single(first).Binding.Id);
        Assert.Empty(again);
        Assert.Empty(stopped);
        Assert.Equal("sound:s1", Assert.Single(nextStream).Binding.Id);
    }

    [Fact]
    public void Nothing_is_said_while_her_keys_are_off()
    {
        var watch = new SoundKeysWatch();

        Assert.Empty(watch.Check([Taken("s1", "Air horn", "Ctrl+Alt+Digit1")], soundKeysOn: false));
    }

    [Fact]
    public void It_waits_while_her_keys_are_still_being_registered()
    {
        var watch = new SoundKeysWatch();
        var catchingUp = new[] { Status("sound:s1", "Air horn", "Ctrl+Alt+Digit1", HotkeyStatusKind.Standby), Taken("s2", "Applause", "Ctrl+Alt+Digit2") };
        var recording = new[] { Status("sound:s1", "Air horn", "Ctrl+Alt+Digit1", HotkeyStatusKind.NotSet), Taken("s2", "Applause", "Ctrl+Alt+Digit2") };
        var done = new[] { Status("sound:s1", "Air horn", "Ctrl+Alt+Digit1", HotkeyStatusKind.Registered), Taken("s2", "Applause", "Ctrl+Alt+Digit2") };

        Assert.Empty(watch.Check(catchingUp, soundKeysOn: true));
        Assert.Empty(watch.Check(recording, soundKeysOn: true));
        Assert.Equal("sound:s2", Assert.Single(watch.Check(done, soundKeysOn: true)).Binding.Id);
    }

    [Fact]
    public void Only_keys_another_app_has_or_that_cant_be_used_are_told_about()
    {
        var watch = new SoundKeysWatch();
        var current = new[]
        {
            Status("sound:s1", "Air horn", "Ctrl+Alt+Digit1", HotkeyStatusKind.Registered),
            Status("sound:s2", "Applause", "Ctrl+Alt+Digit1", HotkeyStatusKind.DuplicateInApp, "Already used by Air horn."),
            Status("sound:s3", "Drum roll", "Ctrl+Alt+Digit3", HotkeyStatusKind.Invalid, "That key can't be used for a global shortcut."),
            Taken("s4", "Sad trombone", "Ctrl+Alt+Digit4"),
            Status("app:stop-all-sounds", "Stop all sounds", "Ctrl+Alt+Digit0", HotkeyStatusKind.UsedByAnotherApp, "Another app is using this shortcut."),
        };

        var told = watch.Check(current, soundKeysOn: true);

        Assert.Equal(["sound:s3", "sound:s4"], told.Select(s => s.Binding.Id).ToArray());
    }

    [Fact]
    public void A_key_she_changes_while_they_are_on_is_told_about_once_too()
    {
        var watch = new SoundKeysWatch();

        var first = watch.Check([Taken("s1", "Air horn", "Ctrl+Alt+Digit1")], soundKeysOn: true);
        var changed = watch.Check([Taken("s1", "Air horn", "Ctrl+Alt+Digit2")], soundKeysOn: true);
        var again = watch.Check([Taken("s1", "Air horn", "Ctrl+Alt+Digit2")], soundKeysOn: true);

        Assert.Single(first);
        Assert.Equal("Ctrl+Alt+Digit2", Assert.Single(changed).Binding.Gesture.ToCanonicalString());
        Assert.Empty(again);
    }

    [Fact]
    public void Bad_input_is_refused()
    {
        Assert.Throws<ArgumentNullException>(() => new SoundKeysWatch().Check(null!, soundKeysOn: true));
    }

    private static HotkeyBindingStatus Taken(string soundId, string name, string keys) =>
        Status(HotkeyBindingMapper.SoundBindingId(soundId), name, keys, HotkeyStatusKind.UsedByAnotherApp, "Another app is using this shortcut.");

    private static HotkeyBindingStatus Status(string id, string name, string keys, HotkeyStatusKind kind, string? message = "Ready.")
    {
        Assert.True(HotkeyGesture.TryParse(keys, out var gesture, out var reason), reason);
        var intent = HotkeyBindingMapper.IsSoundBinding(id)
            ? new HotkeyIntent(HotkeyIntentKind.PlaySound, id[HotkeyBindingMapper.SoundIdPrefix.Length..])
            : new HotkeyIntent(HotkeyIntentKind.StopAllSounds);
        return new HotkeyBindingStatus(new HotkeyBinding(id, name, gesture, intent), new HotkeyCheckResult(kind, message));
    }
}
