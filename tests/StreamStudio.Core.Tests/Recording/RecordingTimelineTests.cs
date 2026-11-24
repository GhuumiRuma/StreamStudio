using StreamStudio.Core.Audio;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Sounds.Recorder;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Recording;

/// <summary>The recording itself: sources added in at the moment they were heard, never longer than a minute.</summary>
public sealed class RecordingTimelineTests
{
    private static float[] Frames(params float[] mono)
    {
        var stereo = new float[mono.Length * 2];
        for (var i = 0; i < mono.Length; i++)
        {
            stereo[i * 2] = mono[i];
            stereo[i * 2 + 1] = -mono[i];
        }

        return stereo;
    }

    [Fact]
    public void Sound_lands_at_the_frame_it_was_heard()
    {
        var timeline = new RecordingTimeline();

        timeline.Mix(3, Frames(1, 2));
        var result = timeline.Finish(6);

        Assert.Equal([0f, 0f, 0f, 0f, 0f, 0f, 1f, -1f, 2f, -2f, 0f, 0f], result);
    }

    [Fact]
    public void Two_sources_at_the_same_time_are_added_up()
    {
        var timeline = new RecordingTimeline();

        timeline.Mix(0, Frames(0.25f, 0.25f, 0.25f));
        timeline.Mix(1, Frames(0.5f, 0.5f));
        var result = timeline.Finish(3);

        Assert.Equal([0.25f, -0.25f, 0.75f, -0.75f, 0.75f, -0.75f], result);
    }

    [Fact]
    public void A_source_that_said_nothing_for_a_while_leaves_silence()
    {
        var timeline = new RecordingTimeline();

        timeline.Mix(0, Frames(1));
        timeline.Mix(48000, Frames(2));
        var result = timeline.Finish(48001);

        Assert.Equal(1f, result[0]);
        Assert.All(result[2..96000], sample => Assert.Equal(0f, sample));
        Assert.Equal(2f, result[96000]);
    }

    [Fact]
    public void What_came_before_the_start_is_left_out()
    {
        var timeline = new RecordingTimeline();

        timeline.Mix(-2, Frames(1, 2, 3, 4));
        timeline.Mix(-10, Frames(9, 9, 9, 9));
        timeline.Mix(-4, Frames(9, 9, 9, 9));
        var result = timeline.Finish(4);

        Assert.Equal([3f, -3f, 4f, -4f, 0f, 0f, 0f, 0f], result);
    }

    [Fact]
    public void What_runs_past_the_longest_allowed_is_cut_off()
    {
        var timeline = new RecordingTimeline(capFrames: 4);

        timeline.Mix(2, Frames(1, 2, 3, 4));
        timeline.Mix(4, Frames(9));
        timeline.Mix(1000, Frames(9));
        var result = timeline.Finish(100);

        Assert.Equal([0f, 0f, 0f, 0f, 1f, -1f, 2f, -2f], result);
        Assert.Equal(4, timeline.CapFrames);
    }

    [Fact]
    public void It_grows_as_the_recording_does()
    {
        var timeline = new RecordingTimeline();

        timeline.Mix(100000, Frames(0.5f));
        timeline.Mix(2_000_000, Frames(0.25f));
        var result = timeline.Finish(2_000_001);

        Assert.Equal(0.5f, result[200000]);
        Assert.Equal(0.25f, result[4_000_000]);
        Assert.Equal(-0.25f, result[4_000_001]);
    }

    [Fact]
    public void The_very_last_frame_allowed_still_fits()
    {
        var timeline = new RecordingTimeline();

        timeline.Mix(RecordingTimeline.MaxFrames - 1, Frames(1, 2));
        var result = timeline.Finish(RecordingTimeline.MaxFrames + 500);

        Assert.Equal(RecordingTimeline.MaxFrames * 2, result.Length);
        Assert.Equal(1f, result[^2]);
        Assert.Equal(-1f, result[^1]);
    }

    [Fact]
    public void Finishing_pads_with_silence_or_cuts_short()
    {
        var timeline = new RecordingTimeline();
        timeline.Mix(0, Frames(1, 2, 3));

        Assert.Equal([1f, -1f], timeline.Finish(1));
        Assert.Equal(8, timeline.Finish(4).Length);
        Assert.Equal([1f, -1f, 2f, -2f, 3f, -3f, 0f, 0f], timeline.Finish(4));
        Assert.Empty(timeline.Finish(0));
        Assert.Empty(timeline.Finish(-5));
    }

    [Fact]
    public void A_minute_is_what_the_media_library_can_take()
    {
        Assert.Equal(60, RecordingTimeline.MaxSeconds);
        Assert.Equal(48000 * 60, RecordingTimeline.MaxFrames);
        Assert.True(WavFile.SizeOf(RecordingTimeline.MaxFrames) < IMediaLibrary.MaxAudioBytes);
    }

    [Fact]
    public void A_stretch_with_nothing_in_it_is_a_no_op()
    {
        var timeline = new RecordingTimeline();

        timeline.Mix(5, []);
        timeline.Mix(5, new float[1]);

        Assert.All(timeline.Finish(10), sample => Assert.Equal(0f, sample));
    }
}
