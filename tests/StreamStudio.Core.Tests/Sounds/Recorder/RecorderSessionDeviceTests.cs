using StreamStudio.Core.Presentation.Recording;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Sounds.Recorder;
using StreamStudio.Core.Tests.Recording;

namespace StreamStudio.Core.Tests.Sounds.Recorder;

/// <summary>Which devices the recorder listens to, and what it says when it can't.</summary>
public sealed class RecorderSessionDeviceTests
{
    [Fact]
    public void Before_it_starts_both_sources_are_getting_ready()
    {
        using var rig = new SessionRig();

        var view = rig.View;

        Assert.Equal(RecorderPhase.Ready, view.Phase);
        Assert.True(view.Microphone.On);
        Assert.True(view.Speakers.On);
        Assert.False(view.CanRecord);
        Assert.Equal("Up to 1 minute", view.TimeText);
        Assert.Null(view.Message);
        Assert.Null(view.Microphone.Problem);
        Assert.False(view.Microphone.CanRetry);
    }

    [Fact]
    public async Task Starting_listens_to_the_devices_Windows_uses()
    {
        using var rig = new SessionRig();

        await rig.Session.StartAsync();

        Assert.Equal(1, rig.Factory.Opened(RecorderSource.Microphone));
        Assert.Equal(1, rig.Factory.Opened(RecorderSource.Speakers));
        Assert.Null(rig.Mic.DeviceId);
        Assert.Null(rig.Speakers.DeviceId);
        Assert.Equal(1, rig.Mic.StartCalls);
        Assert.Equal(1, rig.Speakers.StartCalls);
        Assert.True(rig.View.CanRecord);
        Assert.Equal(new[] { "Default: Mic A", "Mic A", "Mic B" }, rig.View.Microphone.Choices.Select(c => c.Name).ToArray());
        Assert.Equal(new[] { "Default: Speakers A", "Speakers A" }, rig.View.Speakers.Choices.Select(c => c.Name).ToArray());
        Assert.Equal(0, rig.View.Microphone.SelectedIndex);
        Assert.Empty(rig.Remembered);
    }

    [Fact]
    public async Task The_devices_she_chose_last_time_are_used()
    {
        using var rig = new SessionRig(new RecorderSettings { MicrophoneId = "mic-b", SpeakersId = "spk-a" });

        await rig.Session.StartAsync();

        Assert.Equal("mic-b", rig.Mic.DeviceId);
        Assert.Equal("spk-a", rig.Speakers.DeviceId);
        Assert.Equal(2, rig.View.Microphone.SelectedIndex);
        Assert.Equal(1, rig.View.Speakers.SelectedIndex);
    }

    [Fact]
    public async Task A_source_she_turned_off_last_time_stays_off()
    {
        using var rig = new SessionRig(new RecorderSettings { UseSpeakers = false });

        await rig.Session.StartAsync();

        Assert.Equal(0, rig.Factory.Opened(RecorderSource.Speakers));
        Assert.False(rig.View.Speakers.On);
        Assert.True(rig.View.CanRecord);
    }

    [Fact]
    public async Task A_device_she_chose_that_is_gone_is_replaced_for_now_and_used_again_when_it_is_back()
    {
        using var rig = new SessionRig(new RecorderSettings { MicrophoneId = "old-mic" });

        await rig.Session.StartAsync();

        Assert.Null(rig.Mic.DeviceId);
        Assert.Equal(0, rig.View.Microphone.SelectedIndex);
        Assert.Empty(rig.Remembered);

        rig.Catalog.MicrophoneList.Add(new AudioDeviceInfo("old-mic", "Old mic", false));
        await rig.Session.RefreshDevicesAsync();

        Assert.Equal(2, rig.Factory.Opened(RecorderSource.Microphone));
        Assert.Equal("old-mic", rig.Mic.DeviceId);
        Assert.True(rig.Factory.Inputs.First(i => i.Source == RecorderSource.Microphone).IsDisposed);
        Assert.Empty(rig.Remembered);
    }

    [Fact]
    public async Task A_device_list_that_cannot_be_read_still_lets_the_default_devices_be_listened_to()
    {
        using var rig = new SessionRig();
        rig.Catalog.Fails = new InvalidOperationException("no list");

        await rig.Session.StartAsync();

        Assert.Equal(1, rig.Factory.Opened(RecorderSource.Microphone));
        Assert.True(rig.View.CanRecord);
        Assert.Equal("Default", Assert.Single(rig.View.Microphone.Choices).Name);
    }

    [Fact]
    public async Task Turning_a_source_off_closes_it_and_is_remembered()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        var speakers = rig.Speakers;

        await rig.Session.SetEnabledAsync(RecorderSource.Speakers, false);

        Assert.True(speakers.IsDisposed);
        Assert.False(rig.View.Speakers.On);
        Assert.True(rig.View.CanRecord);
        var saved = Assert.Single(rig.Remembered);
        Assert.False(saved.UseSpeakers);
        Assert.True(saved.UseMicrophone);

        await rig.Session.SetEnabledAsync(RecorderSource.Speakers, true);

        Assert.Equal(2, rig.Factory.Opened(RecorderSource.Speakers));
        Assert.True(rig.View.Speakers.On);
        Assert.True(rig.Remembered[^1].UseSpeakers);
    }

    [Fact]
    public async Task With_both_sources_off_there_is_nothing_to_record()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        var (mic, speakers) = (rig.Mic, rig.Speakers);

        await rig.Session.SetEnabledAsync(RecorderSource.Microphone, false);
        await rig.Session.SetEnabledAsync(RecorderSource.Speakers, false);
        rig.Session.Record();

        Assert.True(mic.IsDisposed);
        Assert.True(speakers.IsDisposed);
        Assert.False(rig.View.CanRecord);
        Assert.Equal(RecorderPresenter.NothingOn, rig.View.Message);
        Assert.Equal(RecorderPhase.Ready, rig.Session.Phase);

        await rig.Session.SetEnabledAsync(RecorderSource.Microphone, true);

        Assert.True(rig.View.CanRecord);
        Assert.Null(rig.View.Message);
    }

    [Fact]
    public async Task Choosing_a_device_listens_to_it_instead_and_is_remembered()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        var first = rig.Mic;

        await rig.Session.SelectDeviceAsync(RecorderSource.Microphone, "mic-b");

        Assert.True(first.IsDisposed);
        Assert.Equal(2, rig.Factory.Opened(RecorderSource.Microphone));
        Assert.Equal("mic-b", rig.Mic.DeviceId);
        Assert.Equal(2, rig.View.Microphone.SelectedIndex);
        Assert.Equal("mic-b", Assert.Single(rig.Remembered).MicrophoneId);

        await rig.Session.SelectDeviceAsync(RecorderSource.Microphone, null);

        Assert.Null(rig.Mic.DeviceId);
        Assert.Equal(0, rig.View.Microphone.SelectedIndex);
        Assert.Null(rig.Remembered[^1].MicrophoneId);
        Assert.Equal(3, rig.Factory.Opened(RecorderSource.Microphone));
    }

    [Fact]
    public async Task Choosing_what_is_already_chosen_does_nothing()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();

        await rig.Session.SelectDeviceAsync(RecorderSource.Microphone, null);
        await rig.Session.SelectDeviceAsync(RecorderSource.Microphone, "mic-b");
        await rig.Session.SelectDeviceAsync(RecorderSource.Microphone, "mic-b");

        Assert.Equal(2, rig.Factory.Opened(RecorderSource.Microphone));
        Assert.Single(rig.Remembered);
    }

    [Fact]
    public async Task A_device_that_was_not_listed_cannot_be_chosen()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();

        await rig.Session.SelectDeviceAsync(RecorderSource.Microphone, "not-a-device");

        Assert.Equal(1, rig.Factory.Opened(RecorderSource.Microphone));
        Assert.Empty(rig.Remembered);
    }

    [Fact]
    public async Task Choosing_the_device_Windows_uses_in_place_of_a_missing_one_keeps_listening()
    {
        using var rig = new SessionRig(new RecorderSettings { MicrophoneId = "gone" });
        await rig.Session.StartAsync();

        await rig.Session.SelectDeviceAsync(RecorderSource.Microphone, null);

        Assert.Equal(1, rig.Factory.Opened(RecorderSource.Microphone));
        Assert.False(rig.Mic.IsDisposed);
        Assert.Null(Assert.Single(rig.Remembered).MicrophoneId);
    }

    [Fact]
    public async Task Choosing_a_device_for_a_source_that_is_off_is_remembered_and_used_when_it_is_turned_on()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        await rig.Session.SetEnabledAsync(RecorderSource.Microphone, false);

        await rig.Session.SelectDeviceAsync(RecorderSource.Microphone, "mic-b");

        Assert.Equal(1, rig.Factory.Opened(RecorderSource.Microphone));
        Assert.Equal("mic-b", rig.Remembered[^1].MicrophoneId);
        Assert.False(rig.Remembered[^1].UseMicrophone);

        await rig.Session.SetEnabledAsync(RecorderSource.Microphone, true);

        Assert.Equal("mic-b", rig.Mic.DeviceId);
    }

    [Fact]
    public async Task Devices_cannot_be_changed_once_recording_has_started()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        rig.Record();

        await rig.Session.SetEnabledAsync(RecorderSource.Speakers, false);
        await rig.Session.SelectDeviceAsync(RecorderSource.Microphone, "mic-b");

        Assert.False(rig.Speakers.IsDisposed);
        Assert.Equal(1, rig.Factory.Opened(RecorderSource.Microphone));
        Assert.True(rig.View.Speakers.On);
        Assert.False(rig.View.Microphone.CanChange);
        Assert.False(rig.View.Speakers.CanChange);
        Assert.Empty(rig.Remembered);
    }

    [Fact]
    public async Task A_missing_microphone_says_so_and_the_speakers_can_still_be_recorded()
    {
        using var rig = new SessionRig();
        rig.Catalog.MicrophoneList = [];
        rig.Factory.Fails = (source, _) => source == RecorderSource.Microphone ? new AudioInputException(AudioInputProblem.NoDevice) : null;

        await rig.Session.StartAsync();

        Assert.Equal("No microphone found.", rig.View.Microphone.Problem);
        Assert.Equal("No microphone found", Assert.Single(rig.View.Microphone.Choices).Name);
        Assert.True(rig.View.Microphone.CanRetry);
        Assert.True(rig.View.CanRecord);
        Assert.Null(rig.View.Speakers.Problem);
    }

    [Fact]
    public async Task Windows_blocking_the_microphone_offers_to_open_its_settings()
    {
        using var rig = new SessionRig();
        rig.Factory.Fails = (source, _) => source == RecorderSource.Microphone ? new AudioInputException(AudioInputProblem.AccessDenied) : null;

        await rig.Session.StartAsync();

        Assert.Equal("Windows is blocking microphone access for Stream Studio.", rig.View.Microphone.Problem);
        Assert.True(rig.View.Microphone.CanOpenPrivacySettings);
        Assert.True(rig.View.Microphone.CanRetry);
        Assert.True(rig.View.CanRecord);
    }

    [Fact]
    public async Task Trying_again_listens_once_the_problem_is_fixed()
    {
        using var rig = new SessionRig();
        rig.Factory.Fails = (source, _) => source == RecorderSource.Microphone ? new AudioInputException(AudioInputProblem.AccessDenied) : null;
        await rig.Session.StartAsync();
        Assert.NotNull(rig.View.Microphone.Problem);

        rig.Factory.Fails = null;
        await rig.Session.RetryAsync(RecorderSource.Microphone);

        Assert.Null(rig.View.Microphone.Problem);
        Assert.False(rig.View.Microphone.CanRetry);
        Assert.Equal(1, rig.Factory.Opened(RecorderSource.Microphone));
        Assert.Equal(1, rig.Mic.StartCalls);
    }

    [Fact]
    public async Task Trying_again_when_the_device_is_fine_does_nothing()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();

        await rig.Session.RetryAsync(RecorderSource.Microphone);

        Assert.Equal(1, rig.Factory.Opened(RecorderSource.Microphone));
        Assert.False(rig.Mic.IsDisposed);
    }

    [Fact]
    public async Task An_unexpected_failure_is_a_failed_device_that_can_be_tried_again()
    {
        using var rig = new SessionRig();
        rig.Factory.Fails = (source, _) => source == RecorderSource.Speakers ? new InvalidOperationException("driver trouble") : null;

        await rig.Session.StartAsync();

        Assert.Equal("Couldn't listen to this device. Try another one.", rig.View.Speakers.Problem);
        Assert.True(rig.View.Speakers.CanRetry);
        Assert.True(rig.View.CanRecord);
    }

    [Fact]
    public async Task A_sound_format_the_recorder_cannot_use_is_a_failed_device()
    {
        using var rig = new SessionRig();
        rig.Factory.MicrophoneFormat = new CaptureFormat(1_000_000, 2, 32, true);

        await rig.Session.StartAsync();

        Assert.Equal("Couldn't listen to this device. Try another one.", rig.View.Microphone.Problem);
        Assert.True(rig.Mic.IsDisposed);
        Assert.Equal(0, rig.Mic.StartCalls);
    }

    [Fact]
    public async Task A_device_that_opens_but_cannot_start_is_closed_and_reported()
    {
        using var rig = new SessionRig();
        rig.Factory.StartFails = (source, _) => source == RecorderSource.Microphone ? new InvalidOperationException("won't start") : null;

        await rig.Session.StartAsync();

        Assert.True(rig.Mic.IsDisposed);
        Assert.Equal(1, rig.Mic.StartCalls);
        Assert.NotNull(rig.View.Microphone.Problem);
        Assert.True(rig.View.CanRecord);
    }

    [Fact]
    public async Task When_nothing_can_be_listened_to_there_is_nothing_to_record()
    {
        using var rig = new SessionRig();
        rig.Factory.Fails = (_, _) => new AudioInputException(AudioInputProblem.NoDevice);

        await rig.Session.StartAsync();
        rig.Session.Record();

        Assert.False(rig.View.CanRecord);
        Assert.Equal(RecorderPhase.Ready, rig.Session.Phase);
    }

    [Fact]
    public async Task A_device_that_finishes_opening_after_it_was_turned_off_is_closed_unused()
    {
        using var rig = new SessionRig();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        rig.Factory.Opening = (source, _) =>
        {
            if (source == RecorderSource.Microphone)
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(5));
            }
        };

        var start = rig.Session.StartAsync();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        await rig.Session.SetEnabledAsync(RecorderSource.Microphone, false);
        release.Set();
        await start;

        var late = Assert.Single(rig.Factory.Inputs, i => i.Source == RecorderSource.Microphone);
        Assert.True(late.IsDisposed);
        Assert.Equal(0, late.StartCalls);
        Assert.False(rig.View.Microphone.On);
    }

    [Fact]
    public async Task A_device_that_finishes_opening_after_the_recorder_closed_is_closed_unused()
    {
        using var rig = new SessionRig();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        rig.Factory.Opening = (source, _) =>
        {
            if (source == RecorderSource.Speakers)
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(5));
            }
        };

        var start = rig.Session.StartAsync();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        rig.Session.Cancel();
        release.Set();
        await start;

        var late = Assert.Single(rig.Factory.Inputs, i => i.Source == RecorderSource.Speakers);
        Assert.True(late.IsDisposed);
        Assert.Equal(0, late.StartCalls);
    }

    [Fact]
    public async Task Sound_from_a_device_that_was_replaced_is_ignored()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        var old = rig.Mic;
        await rig.Session.SelectDeviceAsync(RecorderSource.Microphone, "mic-b");
        rig.Record();

        rig.Play(old, 440, 0.5, 1);
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        rig.Session.Stop();

        Assert.Equal(RecorderPresenter.Silent, rig.View.Message);
        Assert.False(rig.View.CanSave);
    }

    [Fact]
    public async Task A_device_that_goes_away_while_waiting_is_opened_again_a_few_times()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();

        for (var round = 1; round <= 3; round++)
        {
            var lost = rig.Listening(RecorderSource.Microphone, round);
            lost.Lose();
            rig.Listening(RecorderSource.Microphone, round + 1);
            SessionRig.WaitFor(() => lost.IsDisposed, "the lost device to be closed");
        }

        var last = rig.Listening(RecorderSource.Microphone, 4);
        last.Lose();
        SessionRig.WaitFor(() => last.IsDisposed, "the last lost device to be closed");
        Thread.Sleep(150);

        Assert.Equal(4, rig.Factory.Opened(RecorderSource.Microphone));
        Assert.Equal("This device was disconnected.", rig.View.Microphone.Problem);
        Assert.True(rig.View.Microphone.CanRetry);

        await rig.Session.RetryAsync(RecorderSource.Microphone);

        Assert.Equal(5, rig.Factory.Opened(RecorderSource.Microphone));
        Assert.Null(rig.View.Microphone.Problem);
    }

    [Fact]
    public async Task Closing_the_recorder_closes_the_devices_and_finishes_with_nothing()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        var (mic, speakers) = (rig.Mic, rig.Speakers);

        rig.Session.Cancel();
        rig.Session.Cancel();
        rig.Session.Dispose();

        Assert.True(mic.IsDisposed);
        Assert.True(speakers.IsDisposed);
        Assert.Equal(RecorderPhase.Done, rig.Session.Phase);
        Assert.Null(await rig.Session.Completion);
    }

    [Fact]
    public async Task Nothing_starts_once_the_recorder_has_closed()
    {
        using var rig = new SessionRig();
        rig.Session.Cancel();

        await rig.Session.StartAsync();
        rig.Session.Record();

        Assert.Empty(rig.Factory.Inputs);
        Assert.Equal(RecorderPhase.Done, rig.Session.Phase);
    }

    [Fact]
    public async Task The_window_is_told_only_when_what_it_shows_has_changed()
    {
        using var rig = new SessionRig();
        var raised = 0;
        rig.Session.Changed += (_, _) => Interlocked.Increment(ref raised);
        await rig.Session.StartAsync();
        var afterStart = Volatile.Read(ref raised);

        rig.Session.Tick();
        rig.Session.Tick();

        Assert.True(afterStart > 0);
        Assert.Equal(afterStart, Volatile.Read(ref raised));

        rig.Mic.Send(Tone.Constant(0.5f, 480), 0);
        rig.Session.Tick();

        Assert.Equal(afterStart + 1, Volatile.Read(ref raised));

        rig.Session.Tick();

        Assert.Equal(afterStart + 1, Volatile.Read(ref raised));
    }

    [Fact]
    public async Task The_level_follows_the_sound_and_falls_back_when_it_stops()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        Assert.Equal(0, rig.View.Microphone.Level);

        rig.Mic.Send(Tone.Constant(0.5f, 480), 0);
        rig.Session.Tick();

        Assert.Equal(90, rig.View.Microphone.Level);
        Assert.Equal(0, rig.View.Speakers.Level);

        // Each look shows how loud it was at the one before, then lets it fall.
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        rig.Session.Tick();
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        rig.Session.Tick();

        Assert.InRange(rig.View.Microphone.Level, 1, 89);

        rig.Time.Advance(TimeSpan.FromSeconds(1));
        rig.Session.Tick();

        Assert.Equal(0, rig.View.Microphone.Level);
    }
}
