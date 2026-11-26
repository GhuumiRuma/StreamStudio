using System.Reflection;
using System.Runtime.InteropServices;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Tests;

/// <summary>
/// What a stream and a recording do without libobs: before they start, when the stream can't have NVENC, and when
/// libobs raises their signals. These tests never load libobs, so any call into it would throw.
/// </summary>
public sealed unsafe class ObsOutputTests
{
    [Theory]
    [InlineData((int)VideoEncoderChoice.Auto, true, StreamOutput.NvencEncoderId)]
    [InlineData((int)VideoEncoderChoice.Auto, false, StreamOutput.X264EncoderId)]
    [InlineData((int)VideoEncoderChoice.Nvenc, true, StreamOutput.NvencEncoderId)]
    [InlineData((int)VideoEncoderChoice.Nvenc, false, StreamOutput.X264EncoderId)]
    [InlineData((int)VideoEncoderChoice.X264, true, StreamOutput.X264EncoderId)]
    [InlineData((int)VideoEncoderChoice.X264, false, StreamOutput.X264EncoderId)]
    public void The_video_encoder_is_NVENC_only_when_it_is_there_and_x264_was_not_chosen(int choice, bool nvenc, string expected)
    {
        var available = nvenc ? new HashSet<string> { StreamOutput.NvencEncoderId, StreamOutput.X264EncoderId } : new HashSet<string> { StreamOutput.X264EncoderId };

        Assert.Equal(expected, StreamOutput.PickVideoEncoder(available, (VideoEncoderChoice)choice));
    }

    [Fact]
    public void A_stream_that_must_use_NVENC_without_it_says_so_and_makes_nothing()
    {
        using var output = new StreamOutput();

        var started = output.Start(new StreamOutputOptions("rtmp://127.0.0.1:1935/live", "key", VideoEncoderChoice.Nvenc), new HashSet<string> { StreamOutput.X264EncoderId }, out var error);

        Assert.False(started);
        Assert.Equal("This PC's graphics card encoder (NVENC) isn't available.", error);
        Assert.False(output.IsActive);
        Assert.Equal((nint)0, output.AudioEncoder);
        Assert.Empty(output.History);
    }

    [Fact]
    public void Outputs_that_never_started_have_nothing_to_stop_or_let_go_of()
    {
        var stream = new StreamOutput();
        var recording = new RecordOutput();

        stream.Stop();
        stream.Stop(force: true);
        recording.Stop();

        Assert.Equal(default, stream.GetStats());
        Assert.False(recording.SetPaused(true));
        Assert.False(recording.IsPaused);
        Assert.False(recording.HasVoiceTrack);
        Assert.Equal(0UL, recording.TotalBytes);
        Assert.Equal(TimeSpan.Zero, recording.Recorded);
        stream.Dispose();
        stream.Dispose();
        recording.Dispose();
    }

    [Fact]
    public void A_streams_signals_are_kept_in_order_before_its_listeners_hear_them()
    {
        using var output = new StreamOutput();
        var heard = new List<(StreamOutputEventKind Kind, int Kept)>();
        output.Changed += e => heard.Add((e.Kind, output.History.Count));

        Signal(output, "OnStart");
        Signal(output, "OnReconnect");
        Signal(output, "OnReconnectSuccess");

        Assert.Equal([(StreamOutputEventKind.Started, 1), (StreamOutputEventKind.Reconnecting, 2), (StreamOutputEventKind.Reconnected, 3)], heard);
        Assert.Equal([StreamOutputEventKind.Started, StreamOutputEventKind.Reconnecting, StreamOutputEventKind.Reconnected], output.History.Select(e => e.Kind));
    }

    [Fact]
    public void A_recording_counts_its_time_from_its_start_signal()
    {
        using var output = new RecordOutput();
        var heard = new List<StreamOutputEventKind>();
        output.Changed += e => heard.Add(e.Kind);

        Signal(output, "OnStart");
        Thread.Sleep(20);

        Assert.Equal([StreamOutputEventKind.Started], heard);
        Assert.True(output.Recorded > TimeSpan.Zero);
    }

    [Fact]
    public void A_listener_that_throws_never_reaches_libobs_and_a_signal_without_its_output_does_nothing()
    {
        using var output = new StreamOutput();
        output.Changed += _ => throw new InvalidOperationException("A listener broke.");

        Signal(output, "OnStart");
        Call(typeof(StreamOutput), "OnReconnect", 0);
        Call(typeof(RecordOutput), "OnStart", 0);

        Assert.Equal([StreamOutputEventKind.Started], output.History.Select(e => e.Kind));
    }

    /// <summary>Calls one of an output's signal callbacks the way libobs does, with the handle it was connected with.</summary>
    private static void Signal(object output, string callback)
    {
        var self = GCHandle.Alloc(output);
        try
        {
            Call(output.GetType(), callback, GCHandle.ToIntPtr(self));
        }
        finally
        {
            self.Free();
        }
    }

    private static void Call(Type type, string callback, nint data)
    {
        for (var declaring = type; declaring is not null; declaring = declaring.BaseType)
        {
            if (declaring.GetMethod(callback, BindingFlags.NonPublic | BindingFlags.Static) is { } method)
            {
                ((delegate* unmanaged<nint, nint, void>)method.MethodHandle.GetFunctionPointer())(data, 0);
                return;
            }
        }

        throw new MissingMethodException(type.Name, callback);
    }
}
