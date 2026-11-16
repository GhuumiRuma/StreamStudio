using System.Globalization;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Tests;

public sealed class EngineRuntimeTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ss-engine-tests", Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void LogMasker_masks_registered_secrets_and_query_values()
    {
        var masker = new LogMasker();
        masker.Register("abcdef-secret");
        masker.Register("rtmp://localhost/live/pathpart?user=me&pass=query-secret&token=url-token");
        masker.Register("short");

        var masked = masker.Mask("abcdef-secret pathpart query-secret url-token short pass=visible key=abc token=xyz live_123_abcdEF");

        Assert.DoesNotContain("abcdef-secret", masked, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("pathpart", masked, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("query-secret", masked, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("url-token", masked, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("short", masked, StringComparison.Ordinal);
        Assert.Contains("pass=****", masked, StringComparison.Ordinal);
        Assert.Contains("key=****", masked, StringComparison.Ordinal);
        Assert.Contains("token=****", masked, StringComparison.Ordinal);
        Assert.DoesNotContain("live_123_abcdEF", masked, StringComparison.Ordinal);
    }

    [Fact]
    public void LogMasker_masks_overlapping_secrets_longest_first()
    {
        var masker = new LogMasker();
        masker.Register("abcdef");
        masker.Register("abcdefghi");

        Assert.Equal("****", masker.Mask("abcdefghi"));
    }

    [Fact]
    public void EngineLog_writes_masked_lines_and_level_text()
    {
        using var log = EngineLog.Open(_directory, verbose: true);
        log.Masker.Register("super-secret");

        log.Info("cat", "hello\nsuper-secret");
        log.Flush();

        var file = Assert.Single(Directory.EnumerateFiles(_directory, "engine-*.log"));
        using var read = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(read);
        var text = reader.ReadToEnd();
        Assert.Contains(" INF cat: hello", text, StringComparison.Ordinal);
        Assert.Contains("\n    ****", text.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret", text, StringComparison.Ordinal);
        Assert.Equal("DBG", EngineLog.LevelText(EngineLogLevel.Debug));
        Assert.Equal("CRT", EngineLog.LevelText(EngineLogLevel.Critical));
    }

    [Fact]
    public void EngineLog_rotates_to_numbered_file_when_base_is_full()
    {
        Directory.CreateDirectory(_directory);
        var today = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var full = Path.Combine(_directory, "engine-" + today + ".log");
        File.WriteAllBytes(full, new byte[EngineLog.MaxFileBytes]);

        var chosen = EngineLog.GetLogFile(_directory, DateTime.Now);

        Assert.EndsWith("-1.log", chosen, StringComparison.Ordinal);
    }

    [Fact]
    public void EngineLog_deletes_only_old_engine_logs()
    {
        Directory.CreateDirectory(_directory);
        var old = Path.Combine(_directory, "engine-20000101.log");
        var other = Path.Combine(_directory, "other-20000101.log");
        File.WriteAllText(old, "old");
        File.WriteAllText(other, "old");
        File.SetLastWriteTime(old, DateTime.Now - EngineLog.Retention - TimeSpan.FromDays(1));
        File.SetLastWriteTime(other, DateTime.Now - EngineLog.Retention - TimeSpan.FromDays(1));

        EngineLog.DeleteOldFiles(_directory, DateTime.Now);

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(other));
    }

    [Theory]
    [InlineData(0u, 1u, 30, 1)]
    [InlineData(60u, 1u, 30, 2)]
    [InlineData(30000u, 1001u, 30, 1)]
    [InlineData(120u, 1u, 30, 4)]
    public void FrameDivisor_rounds_to_nearest_canvas_frame(uint numerator, uint denominator, double target, int expected) =>
        Assert.Equal(expected, PreviewRenderer.FrameDivisor(numerator, denominator, target));

    [Theory]
    [InlineData("CoInitializeEx failed: 0x80010106", (int)EngineLogLevel.Error)]
    [InlineData("Tried to call obs_frontend_add_event_callback with no callbacks!", (int)EngineLogLevel.Error)]
    [InlineData("update_hook_file: source graphics-hook64.dll missing", (int)EngineLogLevel.Warning)]
    [InlineData("update_hook_file: source obs-vulkan64.json missing", (int)EngineLogLevel.Warning)]
    [InlineData("update_hook_file: source obs-vulkan32.json missing", (int)EngineLogLevel.Warning)]
    [InlineData("load_graphics_offsets: Failed to start 'get-graphics-offsets64.exe'", (int)EngineLogLevel.Info)]
    public void KnownLibobsMessages_are_logged_as_information_with_the_reason(string message, int level)
    {
        var (annotatedLevel, text) = KnownLibobsMessages.Annotate((EngineLogLevel)level, message);

        Assert.Equal(EngineLogLevel.Info, annotatedLevel);
        Assert.StartsWith(message + " (expected: ", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CreateProcessW failed: 87", (int)EngineLogLevel.Error)]
    [InlineData("CoInitializeEx failed: 0x80004005", (int)EngineLogLevel.Error)]
    [InlineData("update_hook_file: source graphics-hook64.dll missing", (int)EngineLogLevel.Debug)]
    public void KnownLibobsMessages_leave_other_messages_and_levels_alone(string message, int level) =>
        Assert.Equal((EngineLogLevel)level, KnownLibobsMessages.Annotate((EngineLogLevel)level, message).Level);


    [Theory]
    [InlineData("Camera: HDevice::ConnectFilters: RenderStream failed (0x800705AA): Insufficient system resources exist to complete the requested service.", "Camera")]
    [InlineData("Capture Card: Run failed, device already in use (0x8007001F): A device attached to the system is not functioning.", "Capture Card")]
    [InlineData("DShow: HDevice::ConnectFilters: RenderStream failed (0x800705AA): Insufficient system resources exist to complete the requested service.", "DShow")]
    public void DShowDeviceBusyLog_recognizes_busy_lines_and_source_names(string message, string source)
    {
        Assert.True(DShowDeviceBusyLog.IsBusyLine(message));
        Assert.Equal(source, DShowDeviceBusyLog.SourceName(message));
    }

    [Theory]
    [InlineData("Camera: data.GetDevice failed")]
    [InlineData("Camera: Video configuration failed")]
    [InlineData("DShow: HDevice::ConnectFilters: RenderStream failed (0x80004005): Unspecified error")]
    public void DShowDeviceBusyLog_ignores_unrelated_lines(string message)
    {
        Assert.False(DShowDeviceBusyLog.IsBusyLine(message));
        Assert.Null(DShowDeviceBusyLog.SourceName(message));
    }

    [Fact]
    public void PickVideoEncoder_prefers_nvenc_for_auto_when_available()
    {
        Assert.Equal(StreamOutput.NvencEncoderId, StreamOutput.PickVideoEncoder(new HashSet<string> { StreamOutput.NvencEncoderId }, VideoEncoderChoice.Auto));
        Assert.Equal(StreamOutput.X264EncoderId, StreamOutput.PickVideoEncoder(new HashSet<string>(), VideoEncoderChoice.Auto));
        Assert.Equal(StreamOutput.X264EncoderId, StreamOutput.PickVideoEncoder(new HashSet<string> { StreamOutput.NvencEncoderId }, VideoEncoderChoice.X264));
    }

    [Fact]
    public void VideoEncoderSettings_use_cbr_bitrate_and_keyframe_interval()
    {
        var options = new StreamOutputOptions("rtmp://localhost/live", "secret", VideoBitrateKbps: 4500, KeyframeIntervalSeconds: 2);

        var nvenc = StreamOutput.VideoEncoderSettings(StreamOutput.NvencEncoderId, options).ToDictionary(p => p.Name, p => p.Value);
        var x264 = StreamOutput.VideoEncoderSettings(StreamOutput.X264EncoderId, options).ToDictionary(p => p.Name, p => p.Value);

        Assert.Equal("CBR", nvenc["rate_control"]);
        Assert.Equal(4500L, nvenc["bitrate"]);
        Assert.Equal(4500L, nvenc["max_bitrate"]);
        Assert.Equal(2L, nvenc["keyint_sec"]);
        Assert.Equal("p5", nvenc["preset"]);
        Assert.Equal("CBR", x264["rate_control"]);
        Assert.Equal(4500L, x264["bitrate"]);
        Assert.Equal(2L, x264["keyint_sec"]);
        Assert.Equal("scenecut=0", x264["x264opts"]);
    }

    [Fact]
    public void Recording_voice_track_holds_only_the_chosen_microphones()
    {
        var changes = new Dictionary<string, uint>();
        var other = (1u << 0) | RecordOutput.VoiceMixBit;
        var sources = new (string Name, uint Flags, uint Mixers, Action<uint> SetMixers)[]
        {
            ("Mic", ObsConst.SourceAudio, 1u, m => changes["Mic"] = m),
            ("Desktop Audio", ObsConst.SourceAudio, other, m => changes["Desktop Audio"] = m),
            ("Game capture", ObsConst.SourceVideo, other, m => changes["Game capture"] = m),
        };

        var count = RecordOutput.AssignVoiceSources(new HashSet<string> { "Mic" }, sources);

        Assert.Equal(1, count);
        Assert.Equal(1u | RecordOutput.VoiceMixBit, changes["Mic"]);
        Assert.Equal(1u, changes["Desktop Audio"]);
        Assert.False(changes.ContainsKey("Game capture"));
    }

    [Theory]
    [InlineData(StreamOutput.NvencEncoderId, "CQP")]
    [InlineData(StreamOutput.X264EncoderId, "CRF")]
    public void Recording_uses_constant_quality_with_regular_keyframes_for_editing(string encoder, string rateControl)
    {
        var settings = RecordOutput.VideoEncoderSettings(encoder).ToDictionary(p => p.Name, p => p.Value);

        Assert.Equal(rateControl, settings["rate_control"]);
        Assert.Equal(2L, settings["keyint_sec"]);
        Assert.False(settings.ContainsKey("bitrate"));
    }

    [Theory]
    [InlineData(ObsConst.OutputSuccess, "normally")]
    [InlineData(ObsConst.OutputConnectFailed, "connect")]
    [InlineData(ObsConst.OutputEncodeError, "encoder")]
    [InlineData(1234, "error 1234")]
    public void DescribeStopCode_explains_obs_stop_codes(int code, string text) =>
        Assert.Contains(text, StreamOutput.DescribeStopCode(code), StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void StreamOutputOptions_ToString_never_contains_key()
    {
        var options = new StreamOutputOptions("rtmp://localhost/live", "super-secret-key");

        Assert.DoesNotContain("super-secret-key", options.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void RelayService_RegisterSecret_masks_only_pass_value_when_present()
    {
        using var log = EngineLog.Open(_directory, verbose: false);

        RelayService.RegisterSecret("live?user=abc&pass=relay-secret&other=keep");

        var masked = log.Masker.Mask("relay-secret abc keep");
        Assert.DoesNotContain("relay-secret", masked, StringComparison.Ordinal);
        Assert.Contains("abc", masked, StringComparison.Ordinal);
        Assert.Contains("keep", masked, StringComparison.Ordinal);
    }
}

