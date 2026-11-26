using StreamStudio.Core.Audio;
using StreamStudio.Core.Presentation.Recording;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Sounds.Recorder;

namespace StreamStudio.Core.Tests.Presentation.Recording;

/// <summary>The words, numbers and buttons of the recorder window.</summary>
public sealed class RecorderPresenterTests
{
    [Fact]
    public void Before_recording_it_offers_to_record_and_says_how_long_it_can_be()
    {
        var view = RecorderPresenter.View(State());

        Assert.Equal(RecorderPhase.Ready, view.Phase);
        Assert.Equal("Record", view.RecordLabel);
        Assert.True(view.CanRecord);
        Assert.Equal("Up to 1 minute", view.TimeText);
        Assert.Null(view.Message);
        Assert.False(view.MessageIsProblem);
        Assert.Equal(string.Empty, view.SelectionText);
        Assert.False(view.Confirming);
        Assert.True(view.Microphone.CanChange);
        Assert.True(view.Speakers.CanChange);
        Assert.Equal("Microphone (input)", view.Microphone.Label);
        Assert.Equal("Speakers or headphones (output)", view.Speakers.Label);
    }

    [Fact]
    public void While_recording_it_shows_the_time_and_offers_to_stop()
    {
        var view = RecorderPresenter.View(State(RecorderPhase.Recording, elapsedMs: 7000));

        Assert.Equal("0:07 of 1:00", view.TimeText);
        Assert.Equal("Stop", view.RecordLabel);
        Assert.True(view.CanRecord);
        Assert.False(view.Microphone.CanChange);
        Assert.False(view.Speakers.CanChange);
        Assert.Equal("Keep recording", view.KeepLabel);
    }

    [Fact]
    public void After_recording_it_says_how_much_is_kept()
    {
        var view = RecorderPresenter.View(State(RecorderPhase.Review, lengthMs: 3000, startMs: 900, endMs: 2100, canSave: true));

        Assert.Equal("Keeping 1.2 of 3.0 seconds", view.SelectionText);
        Assert.Equal("0:00.9", view.StartText);
        Assert.Equal("0:02.1", view.EndText);
        Assert.Equal(string.Empty, view.TimeText);
        Assert.Equal("Record", view.RecordLabel);
        Assert.False(view.CanRecord);
        Assert.True(view.CanSave);
        Assert.Equal("Keep it", view.KeepLabel);
        Assert.False(view.Microphone.CanChange);
    }

    [Fact]
    public void While_saving_it_still_shows_what_is_kept()
    {
        var view = RecorderPresenter.View(State(RecorderPhase.Saving, lengthMs: 3000, startMs: 0, endMs: 3000, canSave: false));

        Assert.Equal("Keeping 3.0 of 3.0 seconds", view.SelectionText);
        Assert.False(view.CanSave);
        Assert.False(view.CanRecord);
    }

    [Theory]
    [InlineData(RecorderConfirm.Close)]
    [InlineData(RecorderConfirm.RecordAgain)]
    public void When_it_asks_before_throwing_a_recording_away_it_says_so(RecorderConfirm confirm)
    {
        var review = RecorderPresenter.View(State(RecorderPhase.Review, lengthMs: 2000, endMs: 2000, canSave: true, confirm: confirm));
        var recording = RecorderPresenter.View(State(RecorderPhase.Recording, elapsedMs: 2000, confirm: confirm));

        Assert.True(review.Confirming);
        Assert.Equal("Keep it", review.KeepLabel);
        Assert.True(recording.Confirming);
        Assert.Equal("Keep recording", recording.KeepLabel);
        Assert.False(RecorderPresenter.View(State()).Confirming);
    }

    [Fact]
    public void With_both_sources_off_it_says_to_turn_one_on()
    {
        var view = RecorderPresenter.View(State(
            mic: Source(RecorderSource.Microphone, on: false, open: false),
            speakers: Source(RecorderSource.Speakers, on: false, open: false)));

        Assert.Equal(RecorderPresenter.NothingOn, view.Message);
        Assert.False(view.MessageIsProblem);
        Assert.False(view.CanRecord);
        Assert.False(view.ShowsHeadphonesHint);
    }

    [Fact]
    public void With_one_source_off_there_is_nothing_to_say_and_no_need_for_headphones()
    {
        var view = RecorderPresenter.View(State(speakers: Source(RecorderSource.Speakers, on: false, open: false)));

        Assert.Null(view.Message);
        Assert.True(view.CanRecord);
        Assert.False(view.ShowsHeadphonesHint);
        Assert.True(RecorderPresenter.View(State()).ShowsHeadphonesHint);
    }

    [Fact]
    public void Recording_needs_a_source_that_is_on_and_being_listened_to()
    {
        var opening = RecorderPresenter.View(State(
            mic: Source(RecorderSource.Microphone, opening: true, open: false),
            speakers: Source(RecorderSource.Speakers, on: false, open: false)));
        var offButOpen = RecorderPresenter.View(State(
            mic: Source(RecorderSource.Microphone, on: false, open: true),
            speakers: Source(RecorderSource.Speakers, on: false, open: true)));
        var oneOfTwo = RecorderPresenter.View(State(mic: Source(RecorderSource.Microphone, open: false, problem: AudioInputProblem.NoDevice)));

        Assert.False(opening.CanRecord);
        Assert.False(offButOpen.CanRecord);
        Assert.True(oneOfTwo.CanRecord);
    }

    [Theory]
    [InlineData(RecorderNotice.Silent, true)]
    [InlineData(RecorderNotice.TooShort, true)]
    [InlineData(RecorderNotice.DevicesLost, true)]
    [InlineData(RecorderNotice.SaveFailed, true)]
    [InlineData(RecorderNotice.StoppedAtLimit, false)]
    [InlineData(RecorderNotice.Trimmed, false)]
    public void A_notice_is_shown_as_a_problem_or_as_a_hint(RecorderNotice notice, bool problem)
    {
        var view = RecorderPresenter.View(State(RecorderPhase.Review, notice: notice));
        var (text, isProblem) = RecorderPresenter.NoticeText(notice);

        Assert.NotNull(view.Message);
        Assert.Equal(text, view.Message);
        Assert.Equal(problem, view.MessageIsProblem);
        Assert.Equal(problem, isProblem);
    }

    [Fact]
    public void Without_a_notice_there_is_no_message()
    {
        var (text, isProblem) = RecorderPresenter.NoticeText(RecorderNotice.None);

        Assert.Null(text);
        Assert.False(isProblem);
    }

    [Fact]
    public void Each_notice_has_words_of_its_own()
    {
        var notices = Enum.GetValues<RecorderNotice>().Where(n => n != RecorderNotice.None).ToList();

        var words = notices.Select(n => RecorderPresenter.NoticeText(n).Text).ToList();

        Assert.All(words, w => Assert.False(string.IsNullOrWhiteSpace(w)));
        Assert.Equal(notices.Count, words.Distinct().Count());
    }

    [Fact]
    public void A_source_that_is_off_shows_no_problem_and_cannot_be_retried()
    {
        var mic = RecorderPresenter.View(State(mic: Source(RecorderSource.Microphone, on: false, open: false, problem: AudioInputProblem.AccessDenied))).Microphone;

        Assert.Null(mic.Problem);
        Assert.False(mic.CanOpenPrivacySettings);
        Assert.False(mic.CanRetry);
    }

    [Fact]
    public void A_blocked_microphone_offers_the_privacy_settings_and_another_try()
    {
        var mic = RecorderPresenter.View(State(mic: Source(RecorderSource.Microphone, open: false, problem: AudioInputProblem.AccessDenied))).Microphone;

        Assert.Equal("Windows is blocking microphone access for Stream Studio.", mic.Problem);
        Assert.True(mic.CanOpenPrivacySettings);
        Assert.True(mic.CanRetry);
        Assert.Equal(0, mic.Level);
    }

    [Fact]
    public void Blocked_speakers_do_not_point_to_the_microphone_settings()
    {
        var speakers = RecorderPresenter.View(State(speakers: Source(RecorderSource.Speakers, open: false, problem: AudioInputProblem.AccessDenied))).Speakers;

        Assert.Equal(RecorderPresenter.ProblemText(RecorderSource.Speakers, AudioInputProblem.Failed), speakers.Problem);
        Assert.False(speakers.CanOpenPrivacySettings);
        Assert.True(speakers.CanRetry);
    }

    [Fact]
    public void A_device_another_app_is_using_can_be_tried_again_but_has_no_settings_button()
    {
        var mic = RecorderPresenter.View(State(mic: Source(RecorderSource.Microphone, open: false, problem: AudioInputProblem.InUse))).Microphone;

        Assert.False(mic.CanOpenPrivacySettings);
        Assert.True(mic.CanRetry);
    }

    [Fact]
    public void A_source_that_is_still_opening_cannot_be_retried()
    {
        var mic = RecorderPresenter.View(State(mic: Source(RecorderSource.Microphone, opening: true, open: false, problem: AudioInputProblem.Failed))).Microphone;

        Assert.NotNull(mic.Problem);
        Assert.False(mic.CanRetry);
    }

    [Fact]
    public void A_device_lost_while_recording_is_reported_but_cannot_be_retried_until_she_is_done()
    {
        var mic = RecorderPresenter.View(State(RecorderPhase.Recording, mic: Source(RecorderSource.Microphone, open: false, problem: AudioInputProblem.Lost))).Microphone;

        Assert.Equal("This device was disconnected.", mic.Problem);
        Assert.False(mic.CanChange);
        Assert.False(mic.CanRetry);
    }

    [Theory]
    [InlineData(true, 0.5f, 90)]
    [InlineData(false, 0.5f, 0)]
    public void The_level_is_only_shown_for_a_source_that_is_being_listened_to(bool open, float peak, int expected)
    {
        var view = RecorderPresenter.View(State(mic: Source(RecorderSource.Microphone, open: open, peak: peak)));

        Assert.Equal(expected, view.Microphone.Level);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("dev-1", 1)]
    [InlineData("dev-2", 2)]
    [InlineData("gone", 0)]
    public void The_device_in_use_is_the_one_selected_in_the_list(string? selectedId, int expected)
    {
        var devices = new[] { new AudioDeviceInfo("dev-1", "Device 1", true), new AudioDeviceInfo("dev-2", "Device 2", false) };

        var view = RecorderPresenter.View(State(mic: Source(RecorderSource.Microphone, devices: devices, selectedId: selectedId)));

        Assert.Equal(expected, view.Microphone.SelectedIndex);
    }

    [Fact]
    public void The_list_starts_with_the_device_Windows_uses_now()
    {
        var devices = new[] { new AudioDeviceInfo("mic-a", "Mic A", true), new AudioDeviceInfo("mic-b", "Mic B", false) };

        var choices = RecorderPresenter.Choices(Source(RecorderSource.Microphone, devices: devices));

        Assert.Equal(
            new[] { new DeviceChoice(null, "Default: Mic A"), new DeviceChoice("mic-a", "Mic A"), new DeviceChoice("mic-b", "Mic B") },
            choices.ToArray());
    }

    [Fact]
    public void Without_a_default_device_the_first_choice_is_just_default()
    {
        var devices = new[] { new AudioDeviceInfo("mic-b", "Mic B", false) };

        var choices = RecorderPresenter.Choices(Source(RecorderSource.Microphone, devices: devices));

        Assert.Equal(new[] { new DeviceChoice(null, "Default"), new DeviceChoice("mic-b", "Mic B") }, choices.ToArray());
    }

    [Fact]
    public void Device_names_in_the_list_are_made_safe_to_show()
    {
        var devices = new[] { new AudioDeviceInfo("mic-a", "Mic\r\n  A", true) };

        var choices = RecorderPresenter.Choices(Source(RecorderSource.Microphone, devices: devices));

        Assert.Equal(new[] { new DeviceChoice(null, "Default: Mic A"), new DeviceChoice("mic-a", "Mic A") }, choices.ToArray());
    }

    [Fact]
    public void With_no_devices_the_list_says_why()
    {
        var none = Array.Empty<AudioDeviceInfo>();

        var noMicrophone = RecorderPresenter.Choices(Source(RecorderSource.Microphone, devices: none, problem: AudioInputProblem.NoDevice));
        var noSpeakers = RecorderPresenter.Choices(Source(RecorderSource.Speakers, devices: none, problem: AudioInputProblem.NoDevice));
        var notListed = RecorderPresenter.Choices(Source(RecorderSource.Speakers, devices: none));

        Assert.Equal(new[] { new DeviceChoice(null, "No microphone found") }, noMicrophone.ToArray());
        Assert.Equal(new[] { new DeviceChoice(null, "No speakers or headphones found") }, noSpeakers.ToArray());
        Assert.Equal(new[] { new DeviceChoice(null, "Default") }, notListed.ToArray());
    }

    [Fact]
    public void Device_names_are_made_to_fit_on_one_line()
    {
        Assert.Equal("Realtek (R) Audio", RecorderPresenter.DeviceName("Realtek\r\n(R)\tAudio"));
        Assert.Equal("Mic", RecorderPresenter.DeviceName("  Mic  "));
        Assert.Equal("a b", RecorderPresenter.DeviceName("a\u0007b"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\r\n\t")]
    public void A_device_without_a_name_is_called_unnamed(string? name)
    {
        Assert.Equal("Unnamed device", RecorderPresenter.DeviceName(name));
    }

    [Fact]
    public void A_long_device_name_is_cut_short_without_splitting_a_character()
    {
        Assert.Equal(new string('a', 80), RecorderPresenter.DeviceName(new string('a', 80)));
        Assert.Equal(new string('a', 79) + "…", RecorderPresenter.DeviceName(new string('a', 81)));
        Assert.Equal(new string('a', 78) + "…", RecorderPresenter.DeviceName(new string('a', 78) + "😀bbb"));
        Assert.Equal(new string('a', 78) + "…", RecorderPresenter.DeviceName(new string('a', 78) + " " + new string('b', 10)));
    }

    [Theory]
    [InlineData(RecorderSource.Microphone, AudioInputProblem.NoDevice, "No microphone found.")]
    [InlineData(RecorderSource.Speakers, AudioInputProblem.NoDevice, "No speakers or headphones found.")]
    [InlineData(RecorderSource.Microphone, AudioInputProblem.AccessDenied, "Windows is blocking microphone access for Stream Studio.")]
    [InlineData(RecorderSource.Speakers, AudioInputProblem.AccessDenied, "Couldn't listen to this device. Try another one.")]
    [InlineData(RecorderSource.Microphone, AudioInputProblem.InUse, "Another app is using this device on its own, so Stream Studio can't listen to it.")]
    [InlineData(RecorderSource.Speakers, AudioInputProblem.InUse, "Another app is using this device on its own, so Stream Studio can't listen to it.")]
    [InlineData(RecorderSource.Microphone, AudioInputProblem.Lost, "This device was disconnected.")]
    [InlineData(RecorderSource.Speakers, AudioInputProblem.Failed, "Couldn't listen to this device. Try another one.")]
    public void Each_problem_is_put_in_plain_words(RecorderSource source, AudioInputProblem problem, string expected)
    {
        Assert.Equal(expected, RecorderPresenter.ProblemText(source, problem));
    }

    [Theory]
    [InlineData(0f, 0)]
    [InlineData(0.001f, 0)]
    [InlineData(float.NaN, 0)]
    [InlineData(-0.5f, 0)]
    [InlineData(0.01f, 33)]
    [InlineData(0.1f, 67)]
    [InlineData(0.5f, 90)]
    [InlineData(1f, 100)]
    [InlineData(2f, 100)]
    public void The_level_bar_follows_decibels_from_minus_60_to_0(float peak, int expected)
    {
        Assert.Equal(expected, RecorderPresenter.Level(peak));
    }

    [Theory]
    [InlineData(-5, "0:00")]
    [InlineData(0, "0:00")]
    [InlineData(999, "0:00")]
    [InlineData(7000, "0:07")]
    [InlineData(59999, "0:59")]
    [InlineData(60000, "1:00")]
    public void A_length_is_shown_as_minutes_and_seconds(int milliseconds, string expected)
    {
        Assert.Equal(expected, RecorderPresenter.Clock(milliseconds));
    }

    [Theory]
    [InlineData(-5, "0:00.0")]
    [InlineData(0, "0:00.0")]
    [InlineData(99, "0:00.0")]
    [InlineData(7300, "0:07.3")]
    [InlineData(59999, "0:59.9")]
    [InlineData(60000, "1:00.0")]
    public void A_place_in_the_recording_is_shown_to_a_tenth_of_a_second(int milliseconds, string expected)
    {
        Assert.Equal(expected, RecorderPresenter.Stamp(milliseconds));
    }

    [Theory]
    [InlineData(-5, "0.0")]
    [InlineData(0, "0.0")]
    [InlineData(99, "0.0")]
    [InlineData(1250, "1.2")]
    [InlineData(7300, "7.3")]
    [InlineData(60000, "60.0")]
    public void A_stretch_of_time_is_shown_in_seconds_to_a_tenth(int milliseconds, string expected)
    {
        Assert.Equal(expected, RecorderPresenter.Seconds(milliseconds));
    }

    [Fact]
    public void Two_views_of_the_same_state_are_equal()
    {
        var a = RecorderPresenter.View(State(RecorderPhase.Review, lengthMs: 3000, endMs: 3000, canSave: true, waveformVersion: 1));
        var b = RecorderPresenter.View(State(RecorderPhase.Review, lengthMs: 3000, endMs: 3000, canSave: true, waveformVersion: 1));

        Assert.Equal(a, b);
        Assert.True(a.Equals(b));
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.Equal(a.Microphone, b.Microphone);
        Assert.Equal(a.Microphone.GetHashCode(), b.Microphone.GetHashCode());
    }

    [Fact]
    public void A_new_picture_makes_a_new_view_but_what_is_in_the_picture_is_not_compared()
    {
        var a = RecorderPresenter.View(State(waveform: new float[Waveform.Bars], waveformVersion: 3));
        var sameVersion = RecorderPresenter.View(State(waveform: Enumerable.Repeat(0.5f, Waveform.Bars).ToArray(), waveformVersion: 3));
        var newVersion = RecorderPresenter.View(State(waveform: new float[Waveform.Bars], waveformVersion: 4));

        Assert.Equal(a, sameVersion);
        Assert.NotEqual(a, newVersion);
    }

    [Fact]
    public void Anything_she_can_see_changing_makes_the_view_different()
    {
        var baseline = RecorderPresenter.View(Review());
        var changes = new[]
        {
            Review(phase: RecorderPhase.Saving),
            Review(endMs: 2900),
            Review(startMs: 100),
            Review(canSave: false),
            Review(name: "Other"),
            Review(notice: RecorderNotice.Trimmed),
            Review(confirm: RecorderConfirm.Close),
            Review(mic: Source(RecorderSource.Microphone, peak: 0.5f)),
            Review(speakers: Source(RecorderSource.Speakers, open: false, problem: AudioInputProblem.Lost)),
            Review(mic: Source(RecorderSource.Microphone, devices: [new AudioDeviceInfo("other", "Other", true)])),
            Review(mic: Source(RecorderSource.Microphone, selectedId: "dev-1")),
            Review(mic: Source(RecorderSource.Microphone, on: false, open: false)),
        };

        foreach (var changed in changes)
        {
            Assert.NotEqual(baseline, RecorderPresenter.View(changed));
        }
    }

    [Fact]
    public void A_level_that_does_not_move_a_whole_step_does_not_make_a_new_view()
    {
        var a = RecorderPresenter.View(State(mic: Source(RecorderSource.Microphone, peak: 0.5f)));
        var b = RecorderPresenter.View(State(mic: Source(RecorderSource.Microphone, peak: 0.5001f)));

        Assert.Equal(a, b);
    }

    [Fact]
    public void The_limits_match_what_a_recording_can_hold()
    {
        Assert.Equal(RecordingTimeline.MaxSeconds * 1000, RecorderPresenter.MaxMs);
        Assert.Equal(60000, RecorderPresenter.MaxMs);
        Assert.Equal(100, RecorderPresenter.MinSaveMs);
        Assert.Equal(1000, RecorderPresenter.ConfirmAfterMs);
    }

    [Fact]
    public void The_privacy_settings_address_is_one_fixed_Windows_settings_page()
    {
        Assert.Equal("ms-settings:privacy-microphone", RecorderPresenter.PrivacyUri);
    }

    [Fact]
    public void It_needs_something_to_show()
    {
        Assert.Throws<ArgumentNullException>(() => RecorderPresenter.View(null!));
        Assert.Throws<ArgumentNullException>(() => RecorderPresenter.Choices(null!));
    }

    private static RecorderSourceState Source(
        RecorderSource source,
        bool on = true,
        bool opening = false,
        bool open = true,
        IReadOnlyList<AudioDeviceInfo>? devices = null,
        string? selectedId = null,
        float peak = 0f,
        AudioInputProblem? problem = null) =>
        new(source, on, opening, open, devices ?? new[] { new AudioDeviceInfo("dev-1", "Device 1", true) }, selectedId, peak, problem);

    private static RecorderState State(
        RecorderPhase phase = RecorderPhase.Ready,
        RecorderSourceState? mic = null,
        RecorderSourceState? speakers = null,
        int elapsedMs = 0,
        float[]? waveform = null,
        int waveformVersion = 0,
        int lengthMs = 0,
        int startMs = 0,
        int endMs = 0,
        string name = "My recording",
        bool canSave = false,
        RecorderNotice notice = RecorderNotice.None,
        RecorderConfirm confirm = RecorderConfirm.None) =>
        new(
            phase,
            mic ?? Source(RecorderSource.Microphone),
            speakers ?? Source(RecorderSource.Speakers),
            elapsedMs,
            waveform ?? new float[Waveform.Bars],
            waveformVersion,
            lengthMs,
            startMs,
            endMs,
            name,
            canSave,
            notice,
            confirm);

    /// <summary>A recording of 3 seconds, all of it kept, that can be saved.</summary>
    private static RecorderState Review(
        RecorderPhase phase = RecorderPhase.Review,
        RecorderSourceState? mic = null,
        RecorderSourceState? speakers = null,
        int startMs = 0,
        int endMs = 3000,
        string name = "My recording",
        bool canSave = true,
        RecorderNotice notice = RecorderNotice.None,
        RecorderConfirm confirm = RecorderConfirm.None) =>
        State(phase, mic, speakers, lengthMs: 3000, startMs: startMs, endMs: endMs, name: name, canSave: canSave, notice: notice, confirm: confirm);
}
