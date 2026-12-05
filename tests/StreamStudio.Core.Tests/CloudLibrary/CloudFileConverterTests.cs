using System.ComponentModel;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.CloudLibrary;
using StreamStudio.Core.CloudLibrary;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Security;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Tests.CloudLibrary;

public sealed class CloudFileConverterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-convert-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;
    private readonly FakeTools _tools = new() { FfmpegPath = @"C:\tools\ffmpeg.exe" };
    private readonly FakeFfmpeg _runner = new();
    private readonly CloudFileConverter _converter;

    public CloudFileConverterTests()
    {
        _paths = AppPaths.ForRoot(_root);
        _converter = new CloudFileConverter(_tools, _paths, _runner, new SecretMasker(), NullLogger<CloudFileConverter>.Instance);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }

    private string WriteSource()
    {
        var folder = Path.Combine(_root, "in");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "sticker.webm");
        File.WriteAllBytes(path, CloudSampleFiles.Webm());
        return path;
    }

    private Task<string> ConvertAsync(string source, CloudConversion conversion) =>
        _converter.ConvertAsync(source, conversion, CancellationToken.None);

    [Theory]
    [InlineData(CloudConversion.SoundToMp3, ".mp3", "libmp3lame")]
    [InlineData(CloudConversion.WebmToMp4, ".mp4", "libx264")]
    [InlineData(CloudConversion.WebpToPng, ".png", "png")]
    [InlineData(CloudConversion.WebpToGif, ".gif", "-filter_complex")]
    public async Task A_file_is_converted_into_a_new_copy_and_the_original_is_left_alone(
        CloudConversion conversion, string extension, string expectedArgument)
    {
        var source = WriteSource();
        var before = File.ReadAllBytes(source);

        var output = await ConvertAsync(source, conversion);

        Assert.Equal(extension, Path.GetExtension(output));
        Assert.Equal(_paths.CloudConvertDir, Path.GetDirectoryName(output));
        Assert.Equal(FakeFfmpeg.SampleFor(output), File.ReadAllBytes(output));
        Assert.Equal(before, File.ReadAllBytes(source));

        var run = Assert.Single(_runner.Runs);
        var arguments = run.Arguments.ToArray();
        Assert.Equal(_tools.FfmpegPath, run.Program);
        Assert.Equal(output, arguments[^1]);
        Assert.Equal(source, arguments[Array.IndexOf(arguments, "-i") + 1]);
        Assert.Contains(expectedArgument, arguments);
        Assert.Contains("-y", arguments);
        Assert.Contains("-nostdin", arguments);
        // The same settings give the same bytes every time, so a file sent again is recognised as already stored.
        Assert.Equal("-1", arguments[Array.IndexOf(arguments, "-map_metadata") + 1]);
        Assert.Equal("+bitexact", arguments[Array.IndexOf(arguments, "-fflags") + 1]);
        Assert.Equal((_paths.RuntimeDir, "Cloud library", TimeSpan.FromMinutes(30), ToolCancel.WaitForOutput),
            (run.Folder, run.TrackAs, run.Timeout, run.OnCancel));
    }

    [Fact]
    public async Task Each_conversion_makes_its_own_copy()
    {
        var source = WriteSource();

        var first = await ConvertAsync(source, CloudConversion.SoundToMp3);
        var second = await ConvertAsync(source, CloudConversion.SoundToMp3);

        Assert.NotEqual(first, second);
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));
    }

    [Fact]
    public async Task Without_the_streaming_tools_nothing_is_run_and_the_file_waits()
    {
        _tools.FfmpegPath = null;
        var source = WriteSource();

        var problem = await Assert.ThrowsAsync<CloudLibraryException>(() => ConvertAsync(source, CloudConversion.WebmToMp4));

        Assert.Equal((CloudProblemKind.NotReady, CloudFileConverter.ToolsMissing), (problem.Kind, problem.Message));
        Assert.Empty(_runner.Runs);
        Assert.False(Directory.Exists(_paths.CloudConvertDir));
    }

    [Fact]
    public void The_converter_is_available_once_FFmpeg_is_installed()
    {
        _tools.FfmpegPath = null;
        Assert.False(_converter.IsAvailable);

        _tools.FfmpegPath = @"C:\tools\ffmpeg.exe";
        Assert.True(_converter.IsAvailable);
    }

    [Fact]
    public async Task A_file_that_is_kept_as_it_is_has_nothing_to_convert()
    {
        var source = WriteSource();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ConvertAsync(source, CloudConversion.None));
        _tools.FfmpegPath = null;
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ConvertAsync(source, CloudConversion.None));

        Assert.Empty(_runner.Runs);
    }

    [Theory]
    [InlineData("io")]
    [InlineData("access")]
    [InlineData("operation")]
    [InlineData("win32")]
    public async Task A_tool_that_will_not_start_is_not_ready_yet_and_leaves_nothing_behind(string failure)
    {
        _runner.Throw = failure switch
        {
            "io" => new IOException("busy"),
            "access" => new UnauthorizedAccessException("no"),
            "operation" => new InvalidOperationException("no"),
            _ => new Win32Exception(2, "not found"),
        };
        var source = WriteSource();

        var problem = await Assert.ThrowsAsync<CloudLibraryException>(() => ConvertAsync(source, CloudConversion.SoundToMp3));

        Assert.Equal((CloudProblemKind.NotReady, CloudFileConverter.ToolsWontStart), (problem.Kind, problem.Message));
        Assert.Empty(Directory.EnumerateFiles(_paths.CloudConvertDir));
    }

    [Fact]
    public async Task A_conversion_that_ends_with_an_error_is_a_failure_and_leaves_nothing_behind()
    {
        _runner.ExitCode = 1;
        var source = WriteSource();

        var problem = await Assert.ThrowsAsync<CloudLibraryException>(() => ConvertAsync(source, CloudConversion.WebpToPng));

        Assert.Equal((CloudProblemKind.Invalid, CloudFileConverter.ConversionFailed), (problem.Kind, problem.Message));
        Assert.Empty(Directory.EnumerateFiles(_paths.CloudConvertDir));
    }

    [Theory]
    [InlineData("png")]
    [InlineData("junk")]
    [InlineData("empty")]
    [InlineData("nothing")]
    public async Task Something_other_than_what_was_asked_for_is_never_passed_on(string made)
    {
        _runner.Make = _ => made switch
        {
            "png" => CloudSampleFiles.Png(),
            "junk" => "not a sound"u8.ToArray(),
            "empty" => [],
            _ => null,
        };
        var source = WriteSource();

        var problem = await Assert.ThrowsAsync<CloudLibraryException>(() => ConvertAsync(source, CloudConversion.SoundToMp3));

        Assert.Equal((CloudProblemKind.Invalid, CloudFileConverter.ConversionFailed), (problem.Kind, problem.Message));
        Assert.Empty(Directory.EnumerateFiles(_paths.CloudConvertDir));
    }

    [Fact]
    public async Task A_run_that_takes_too_long_is_a_failed_conversion()
    {
        _runner.Throw = new OperationCanceledException();
        var source = WriteSource();

        var problem = await Assert.ThrowsAsync<CloudLibraryException>(() => ConvertAsync(source, CloudConversion.WebmToMp4));

        Assert.Equal((CloudProblemKind.Invalid, CloudFileConverter.ConversionFailed), (problem.Kind, problem.Message));
        Assert.Empty(Directory.EnumerateFiles(_paths.CloudConvertDir));
    }

    [Fact]
    public async Task A_cancel_by_the_caller_is_passed_on_and_leaves_nothing_behind()
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        _runner.Throw = new OperationCanceledException(cancel.Token);
        var source = WriteSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _converter.ConvertAsync(source, CloudConversion.SoundToMp3, cancel.Token));

        Assert.Empty(Directory.EnumerateFiles(_paths.CloudConvertDir));
    }

    [Fact]
    public void Sweeping_removes_copies_an_earlier_run_left_behind_and_leaves_one_that_is_in_use()
    {
        Directory.CreateDirectory(_paths.CloudConvertDir);
        var old = Path.Combine(_paths.CloudConvertDir, "old.mp3");
        var busy = Path.Combine(_paths.CloudConvertDir, "busy.mp4");
        File.WriteAllBytes(old, [1]);
        File.WriteAllBytes(busy, [2]);
        using var open = new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.None);

        _converter.Sweep();

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(busy));
    }

    [Fact]
    public void Sweeping_when_there_is_nothing_to_sweep_does_nothing()
    {
        _converter.Sweep();

        Assert.False(Directory.Exists(_paths.CloudConvertDir));
    }

    [Theory]
    [InlineData("video/webm", CloudConversion.WebmToMp4)]
    [InlineData("audio/wav", CloudConversion.SoundToMp3)]
    [InlineData("audio/ogg", CloudConversion.SoundToMp3)]
    [InlineData("video/mp4", CloudConversion.None)]
    [InlineData("audio/mpeg", CloudConversion.None)]
    [InlineData("image/png", CloudConversion.None)]
    [InlineData("image/jpeg", CloudConversion.None)]
    [InlineData("image/gif", CloudConversion.None)]
    public void What_a_file_needs_follows_from_what_it_is(string sniffed, CloudConversion expected) =>
        Assert.Equal(expected, CloudConversions.For(sniffed, []));

    [Fact]
    public void A_WebP_becomes_a_picture_or_an_animation_by_its_flag()
    {
        Assert.Equal(CloudConversion.WebpToPng, CloudConversions.For("image/webp", CloudSampleFiles.WebpStill()));
        Assert.Equal(CloudConversion.WebpToGif, CloudConversions.For("image/webp", CloudSampleFiles.WebpAnimated()));
    }

    [Theory]
    [InlineData(CloudConversion.WebmToMp4, "video/webm", "video/mp4")]
    [InlineData(CloudConversion.SoundToMp3, "audio/wav", "audio/mpeg")]
    [InlineData(CloudConversion.SoundToMp3, "audio/ogg", "audio/mpeg")]
    [InlineData(CloudConversion.WebpToPng, "image/webp", "image/png")]
    [InlineData(CloudConversion.WebpToGif, "image/webp", "image/gif")]
    [InlineData(CloudConversion.None, "image/jpeg", "image/jpeg")]
    [InlineData(CloudConversion.None, "audio/mpeg", "audio/mpeg")]
    public void A_converted_file_is_a_format_the_library_keeps(CloudConversion conversion, string sniffed, string expected) =>
        Assert.Equal(expected, CloudConversions.MimeAfter(conversion, sniffed));

    private sealed class FakeTools : IToolLocator
    {
        public string? MediaMtxPath => null;
        public string? FfmpegPath { get; set; }
        public string? FfprobePath => null;
        public bool IsReady => FfmpegPath is not null;
        public event EventHandler? Changed { add { } remove { } }
    }

    /// <summary>A stand-in for FFmpeg: it writes what <see cref="Make"/> says at the output path, which is the last argument.</summary>
    private sealed class FakeFfmpeg : IToolRunner
    {
        public List<ToolRun> Runs { get; } = [];
        public int ExitCode { get; set; }
        public Exception? Throw { get; set; }

        /// <summary>The bytes to leave at the output path, or null to leave nothing.</summary>
        public Func<string, byte[]?> Make { get; set; } = SampleFor;

        public Task<ToolRunResult> RunAsync(ToolRun run, CancellationToken cancellationToken)
        {
            Runs.Add(run);
            var output = run.Arguments.Last();
            if (Make(output) is { } bytes) File.WriteAllBytes(output, bytes);
            if (Throw is not null) throw Throw;
            return Task.FromResult(new ToolRunResult(ExitCode, "", ExitCode == 0 ? "" : "Something went wrong."));
        }

        public static byte[]? SampleFor(string output) => Path.GetExtension(output) switch
        {
            ".mp3" => CloudSampleFiles.Mp3(),
            ".mp4" => CloudSampleFiles.Mp4(),
            ".png" => CloudSampleFiles.Png(),
            ".gif" => CloudSampleFiles.Gif(),
            _ => null,
        };
    }
}
