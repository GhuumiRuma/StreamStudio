using System.Buffers.Binary;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Tests.Recording;

public sealed class StreamRecordingTests
{
    [Theory]
    [InlineData("CLIP THAT", .9f, true)]
    [InlineData(" clip that ", .7f, true)]
    [InlineData("clip that", .69f, false)]
    [InlineData("please clip that", .9f, false)]
    [InlineData(null, .9f, false)]
    [InlineData("clip that", float.NaN, false)]
    public void Only_the_requested_phrase_with_confident_recognition_triggers_a_clip(string? text, float confidence, bool expected)
        => Assert.Equal(expected, ClipPhrase.Matches(text, confidence));

    [Fact]
    public async Task Turning_recording_off_never_starts_a_capture_and_clipping_explains_why_it_cannot_run()
    {
        var root = Path.Combine(Path.GetTempPath(), "ss-stream-record-off-" + Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        settings.Update(s => s.StreamRecording.AutoRecord = false);
        var recorder = new StreamRecording(settings, new MissingTools(), paths, new SecretMasker(), NullLogger<StreamRecording>.Instance, launcher: new NoProcesses());
        try
        {
            await recorder.StartAsync("rtmp://127.0.0.1/live?pass=not-real", CancellationToken.None);
            Assert.Equal(StreamRecordingPhase.Idle, recorder.Status.Phase);
            Assert.False(Directory.Exists(recorder.Folder));
            var clip = await recorder.ClipAsync();
            Assert.False(clip.Success);
            Assert.Contains("recording turned on", clip.Problem);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Missing_capture_tools_surface_a_recording_failure_instead_of_claiming_to_record()
    {
        var root = Path.Combine(Path.GetTempPath(), "ss-stream-record-fail-" + Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        var recorder = new StreamRecording(settings, new MissingTools(), paths, new SecretMasker(), NullLogger<StreamRecording>.Instance, launcher: new NoProcesses());
        await recorder.StartAsync("rtmp://127.0.0.1/live?pass=not-real", CancellationToken.None);
        Assert.Equal(StreamRecordingPhase.Failed, recorder.Status.Phase);
        Assert.NotNull(recorder.Status.Problem);
        Assert.Null(recorder.Status.FilePath);
    }

    [Theory]
    [InlineData("tkhd")]
    [InlineData("mdhd")]
    public async Task Empty_track_headers_are_reported_as_invalid_recordings(string emptyHeader)
    {
        var root = Path.Combine(Path.GetTempPath(), "ss-stream-metadata-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var track = new byte[16];
            BinaryPrimitives.WriteUInt32BigEndian(track.AsSpan(12), 1);
            var media = new byte[16];
            BinaryPrimitives.WriteUInt32BigEndian(media.AsSpan(12), 10);
            var handler = new byte[12];
            "vide"u8.CopyTo(handler.AsSpan(8));
            var movie = MovieBox("moov", MovieBox("trak",
                MovieBox("tkhd", emptyHeader == "tkhd" ? [] : track),
                MovieBox("mdia", MovieBox("hdlr", handler), MovieBox("mdhd", emptyHeader == "mdhd" ? [] : media))));
            var file = Path.Combine(root, "invalid.mp4");
            await File.WriteAllBytesAsync(file, movie);
            await Assert.ThrowsAsync<InvalidDataException>(() => FragmentedMp4.SnapshotTailAsync(file,
                Path.Combine(root, "clip.mp4"), TimeSpan.FromMinutes(5), CancellationToken.None));
            Assert.False(File.Exists(Path.Combine(root, "clip.mp4")));
        }
        finally { Directory.Delete(root, true); }
    }

    private static byte[] MovieBox(string name, params byte[][] parts)
    {
        var box = new byte[8 + parts.Sum(p => p.Length)];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        Encoding.ASCII.GetBytes(name).CopyTo(box, 4);
        var offset = 8;
        foreach (var part in parts)
        {
            part.CopyTo(box, offset);
            offset += part.Length;
        }
        return box;
    }

    private sealed class MissingTools : IToolLocator
    {
        public string? MediaMtxPath => null;
        public string? FfmpegPath => null;
        public string? FfprobePath => null;
        public bool IsReady => false;
        public event EventHandler? Changed { add { } remove { } }
    }
    private sealed class NoProcesses : IProcessLauncher
    {
        public IChildProcess Start(string fileName, IEnumerable<string> arguments, string workingDirectory)
            => throw new Xunit.Sdk.XunitException("Recording was off or unavailable but a process was started.");
    }
}
