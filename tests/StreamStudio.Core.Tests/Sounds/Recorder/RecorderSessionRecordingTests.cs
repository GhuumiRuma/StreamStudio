using StreamStudio.Core.Presentation.Recording;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Sounds.Recorder;
using StreamStudio.Core.Tests.Recording;

namespace StreamStudio.Core.Tests.Sounds.Recorder;

/// <summary>What the recorder keeps while it records: both sources mixed, each in its right place in time.</summary>
public sealed class RecorderSessionRecordingTests
{
    private const int Rate = SessionRig.Rate;

    [Fact]
    public async Task Record_waits_until_a_device_is_being_listened_to()
    {
        using var rig = new SessionRig();

        rig.Session.Record();

        Assert.Equal(RecorderPhase.Ready, rig.Session.Phase);

        await rig.Session.StartAsync();
        rig.Record();

        Assert.Equal(RecorderPhase.Recording, rig.Session.Phase);
    }

    [Fact]
    public async Task While_recording_it_shows_the_time_and_offers_to_stop()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();

        rig.Record();
        rig.Time.Advance(TimeSpan.FromSeconds(7));
        rig.Session.Tick();

        Assert.Equal(RecorderPhase.Recording, rig.View.Phase);
        Assert.Equal("0:07 of 1:00", rig.View.TimeText);
        Assert.Equal("Stop", rig.View.RecordLabel);
        Assert.True(rig.View.CanRecord);
    }

    [Fact]
    public async Task Pressing_record_again_while_recording_does_not_start_over()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        rig.Record();
        rig.Time.Advance(TimeSpan.FromSeconds(1));

        rig.Session.Record();
        rig.Play(rig.Mic, 440, 0.3, 2);
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        rig.Session.Stop();
        rig.Session.Stop();

        Assert.Equal(RecorderPhase.Review, rig.Session.Phase);
        Assert.Equal(2000, rig.View.LengthMs);
    }

    [Fact]
    public async Task Both_sources_are_mixed_together()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        rig.Record();

        rig.Play(rig.Mic, 440, 0.3, 1);
        rig.Play(rig.Speakers, 880, 0.2, 1);
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        rig.Session.Stop();
        rig.KeepAll();
        var heard = SessionRig.Samples(rig.Session.RenderPreview()!);

        Assert.Equal(Rate, heard.Length / 2);
        AssertLevel(heard, 440, 4800, 0.3);
        AssertLevel(heard, 880, 4800, 0.2);
    }

    [Fact]
    public async Task A_device_with_another_sample_rate_is_converted()
    {
        using var rig = new SessionRig();
        rig.Factory.MicrophoneFormat = new CaptureFormat(44100, 2, 32, true);
        await rig.Session.StartAsync();
        rig.Record();

        rig.Play(rig.Mic, 1000, 0.4, 1, rate: 44100);
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        rig.Session.Stop();
        rig.KeepAll();
        var heard = SessionRig.Samples(rig.Session.RenderPreview()!);

        AssertLevel(heard, 1000, 4800, 0.4, 0.02);
    }

    [Fact]
    public async Task Only_the_sources_that_are_on_are_recorded()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        var speakers = rig.Speakers;
        await rig.Session.SetEnabledAsync(RecorderSource.Speakers, false);
        rig.Record();

        rig.Play(rig.Mic, 440, 0.3, 1);
        rig.Play(speakers, 880, 0.2, 1);
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        rig.Session.Stop();
        rig.KeepAll();
        var heard = SessionRig.Samples(rig.Session.RenderPreview()!);

        AssertLevel(heard, 440, 4800, 0.3);
        AssertLevel(heard, 880, 4800, 0);
    }

    [Fact]
    public async Task Sound_a_device_says_is_silence_is_left_out_whatever_it_holds()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        rig.Record();

        rig.Feed(rig.Mic, Tone.Constant(0.9f, Rate / 2), at: 0, silent: true);
        rig.Play(rig.Mic, 440, 0.3, 0.5, at: 0.5);
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        rig.Session.Stop();
        rig.KeepAll();
        var heard = SessionRig.Samples(rig.Session.RenderPreview()!);

        Assert.Equal(0f, heard.Take(Rate).Max(x => Math.Abs(x)));
        AssertLevel(heard, 440, 28800, 0.3);
    }

    [Fact]
    public async Task A_stall_is_left_as_a_stretch_of_quiet_and_the_sound_after_it_is_back_in_its_place()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        rig.Record();

        rig.Play(rig.Mic, 440, 0.3, 0.2, at: 0);
        rig.Play(rig.Mic, 440, 0.3, 0.3, at: 0.7);
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        rig.Session.Stop();
        rig.KeepAll();
        var heard = SessionRig.Samples(rig.Session.RenderPreview()!);

        AssertLevel(heard, 440, 2400, 0.3);
        Assert.Equal(0f, heard.Skip(12000 * 2).Take(19000 * 2).Max(x => Math.Abs(x)));
        AssertLevel(heard, 440, 36000, 0.3);
    }

    [Fact]
    public async Task Sound_is_put_in_the_right_place_on_a_clock_that_ticks_less_often_than_ten_million_times_a_second()
    {
        var clock = new SlowClock();
        clock.Advance(TimeSpan.FromHours(3));
        var factory = new FakeAudioInputFactory();
        using var session = new RecorderSession(
            factory,
            new FakeAudioCatalog(),
            new RecorderSettings(),
            Path.Combine(Path.GetTempPath(), "ss-recorder-" + Guid.NewGuid().ToString("N")),
            clock,
            _ => { });
        await session.StartAsync();
        var mic = factory.Latest(RecorderSource.Microphone);

        // Devices stamp their sound in tenths of a microsecond, whatever the clock's own tick is.
        var recordStart = clock.GetTimestamp() * 10;
        session.Record();
        var tone = Tone.Stereo(Rate, 440, 0.3, 0.5);
        for (var from = 0; from < Rate / 2; from += Rate / 100)
        {
            mic.Send(tone.AsSpan(from * 2, Rate / 100 * 2).ToArray(), recordStart + 5_000_000 + (long)from * 10_000_000 / Rate);
        }

        clock.Advance(TimeSpan.FromSeconds(1));
        session.Stop();
        session.SetStart(0);
        session.SetEnd(int.MaxValue);
        var preview = session.RenderPreview();
        Assert.NotNull(preview);
        var heard = SessionRig.Samples(preview);

        Assert.Equal(0f, heard.Take(Rate / 2 * 2 - 2).Max(x => Math.Abs(x)));
        AssertLevel(heard, 440, 28800, 0.3);
    }

    [Fact]
    public async Task Timestamps_that_wobble_a_little_do_not_leave_holes()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        rig.Record();

        rig.Feed(rig.Mic, Tone.Constant(0.3f, Rate), lateBy: i => i % 2 == 0 ? 0 : 200_000);
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        rig.Session.Stop();
        rig.KeepAll();
        var heard = SessionRig.Samples(rig.Session.RenderPreview()!);

        var kept = heard.Skip(4800 * 2).Take(38400 * 2).ToArray();
        Assert.InRange(kept.Min(), 0.299f, 0.301f);
        Assert.InRange(kept.Max(), 0.299f, 0.301f);
    }

    [Fact]
    public async Task A_device_that_says_it_lost_sound_is_put_back_in_time_even_by_a_little()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        rig.Record();

        rig.Feed(rig.Mic, Tone.Constant(0.3f, Rate), lateBy: i => i >= 50 ? 200_000 : 0, glitch: i => i == 50);
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        rig.Session.Stop();
        rig.KeepAll();
        var heard = SessionRig.Samples(rig.Session.RenderPreview()!);

        Assert.InRange(heard[20000 * 2], 0.299f, 0.301f);
        Assert.Equal(0f, heard[24480 * 2]);
        Assert.InRange(heard[30000 * 2], 0.299f, 0.301f);
    }

    [Fact]
    public async Task It_stops_by_itself_after_a_minute()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        rig.Record();

        rig.Play(rig.Mic, 440, 0.3, 1);
        rig.Time.Advance(TimeSpan.FromSeconds(60));
        rig.Session.Tick();

        Assert.Equal(RecorderPhase.Review, rig.Session.Phase);
        Assert.Equal(RecorderPresenter.StoppedAtLimit, rig.View.Message);
        Assert.False(rig.View.MessageIsProblem);
        Assert.Equal(60000, rig.View.LengthMs);
        Assert.InRange(rig.View.EndMs, 1000, 1300);
        Assert.True(rig.View.CanSave);
    }

    [Fact]
    public async Task Stopping_closes_the_devices()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        var (mic, speakers) = (rig.Mic, rig.Speakers);
        rig.Record();

        rig.Session.Stop();

        Assert.True(mic.IsDisposed);
        Assert.True(speakers.IsDisposed);
        Assert.Equal(RecorderPhase.Review, rig.Session.Phase);
    }

    [Fact]
    public async Task Stopping_when_not_recording_does_nothing()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();

        rig.Session.Stop();

        Assert.Equal(RecorderPhase.Ready, rig.Session.Phase);
        Assert.False(rig.Mic.IsDisposed);
    }

    [Fact]
    public async Task When_one_device_is_lost_the_other_keeps_recording()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        rig.Record();

        rig.Play(rig.Mic, 440, 0.3, 0.5);
        rig.Play(rig.Speakers, 880, 0.2, 1);
        rig.Time.Advance(TimeSpan.FromSeconds(0.5));
        var mic = rig.Mic;
        mic.Lose();
        SessionRig.WaitFor(() => mic.IsDisposed, "the lost microphone to be closed");
        rig.Time.Advance(TimeSpan.FromSeconds(0.5));
        rig.Session.Stop();
        rig.KeepAll();
        var heard = SessionRig.Samples(rig.Session.RenderPreview()!);

        Assert.Null(rig.View.Message);
        AssertLevel(heard, 440, 4800, 0.3);
        AssertLevel(heard, 880, 4800, 0.2);
        AssertLevel(heard, 440, 28800, 0);
        AssertLevel(heard, 880, 28800, 0.2);
    }

    [Fact]
    public async Task When_every_device_is_lost_what_was_heard_is_kept()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        rig.Record();

        rig.Play(rig.Mic, 440, 0.3, 0.5);
        rig.Time.Advance(TimeSpan.FromSeconds(0.5));
        rig.Mic.Lose();
        rig.Speakers.Lose();
        SessionRig.WaitFor(() => rig.View.Phase == RecorderPhase.Review, "the recording to stop");

        Assert.Equal(RecorderPresenter.DevicesLost, rig.View.Message);
        Assert.True(rig.View.MessageIsProblem);
        Assert.Equal(500, rig.View.LengthMs);
        Assert.True(rig.View.CanSave);
    }

    [Fact]
    public async Task When_every_device_is_lost_before_anything_was_heard_there_is_nothing_to_keep()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        rig.Record();

        rig.Time.Advance(TimeSpan.FromSeconds(1));
        rig.Mic.Lose();
        rig.Speakers.Lose();
        SessionRig.WaitFor(() => rig.View.Phase == RecorderPhase.Review, "the recording to stop");

        Assert.Equal(RecorderPresenter.Silent, rig.View.Message);
        Assert.False(rig.View.CanSave);
    }

    [Fact]
    public async Task A_recording_of_silence_cannot_be_saved()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        rig.Record();

        rig.Time.Advance(TimeSpan.FromSeconds(2));
        rig.Session.Stop();
        await rig.Session.SaveAsync();

        Assert.Equal(RecorderPhase.Review, rig.Session.Phase);
        Assert.Equal(RecorderPresenter.Silent, rig.View.Message);
        Assert.True(rig.View.MessageIsProblem);
        Assert.False(rig.View.CanSave);
        Assert.Null(rig.Session.RenderPreview());
        Assert.False(Directory.Exists(rig.Folder));
    }

    [Fact]
    public async Task A_recording_that_is_too_short_cannot_be_saved()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        rig.Record();

        rig.Play(rig.Mic, 440, 0.3, 0.05);
        rig.Time.Advance(TimeSpan.FromMilliseconds(50));
        rig.Session.Stop();

        Assert.Equal(RecorderPresenter.TooShort, rig.View.Message);
        Assert.False(rig.View.CanSave);
        Assert.Null(rig.Session.RenderPreview());
    }

    [Fact]
    public async Task Sound_from_before_record_was_pressed_is_not_kept()
    {
        using var rig = new SessionRig();
        await rig.Session.StartAsync();
        rig.Play(rig.Mic, 440, 0.5, 1);

        rig.Record();
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        rig.Session.Stop();

        Assert.Equal(RecorderPresenter.Silent, rig.View.Message);
    }

    private static void AssertLevel(float[] heard, double hz, int from, double expected, double tolerance = 0.01) =>
        Assert.InRange(Tone.Level(heard, Rate, hz, from, 4800), expected - tolerance, expected + tolerance);

    /// <summary>A clock that ticks a million times a second, not ten million, as some PCs' do.</summary>
    private sealed class SlowClock : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => 1_000_000;

        public override long GetTimestamp() => Interlocked.Read(ref _ticks);

        public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks / 10);
    }
}
