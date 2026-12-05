using System.ComponentModel;
using Microsoft.Extensions.Logging;
using StreamStudio.CloudLibrary;
using StreamStudio.Core.Common;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Security;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.CloudLibrary;

/// <summary>What a file has to be turned into before the library keeps it. The library only keeps MP4, MP3, PNG, JPEG and GIF.</summary>
public enum CloudConversion
{
    /// <summary>It's kept as it is.</summary>
    None,

    /// <summary>A WebM video (a sticker) becomes an MP4.</summary>
    WebmToMp4,

    /// <summary>A WAV or Ogg sound becomes an MP3.</summary>
    SoundToMp3,

    /// <summary>A still WebP picture becomes a PNG.</summary>
    WebpToPng,

    /// <summary>An animated WebP picture becomes a GIF.</summary>
    WebpToGif,
}

/// <summary>Turns a file into a format the library keeps. The original is never touched: the result is a new file that the caller sends and then deletes.</summary>
public interface ICloudFileConverter
{
    /// <summary>False until the streaming tools (FFmpeg) are installed.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Makes the converted copy and returns where it is. A file that can't be converted throws a
    /// <see cref="CloudLibraryException"/> of kind Invalid; one that can't be converted yet, because the tools aren't there
    /// or won't start, throws kind NotReady. Both carry plain words.
    /// </summary>
    Task<string> ConvertAsync(string source, CloudConversion conversion, CancellationToken cancellationToken);

    /// <summary>Removes copies an earlier send left behind, for example when Stream Studio was closed part way through.</summary>
    void Sweep();
}

/// <summary>Which conversion a file needs, going by what its first bytes say it is.</summary>
internal static class CloudConversions
{
    /// <summary>The bytes the animation flag of a WebP is found in: its extended header ends at byte 21.</summary>
    internal const int HeaderBytes = 32;

    public static CloudConversion For(string sniffedMime, ReadOnlySpan<byte> header) => sniffedMime switch
    {
        "video/webm" => CloudConversion.WebmToMp4,
        "audio/wav" or "audio/ogg" => CloudConversion.SoundToMp3,
        "image/webp" => IsAnimatedWebp(header) ? CloudConversion.WebpToGif : CloudConversion.WebpToPng,
        _ => CloudConversion.None,
    };

    /// <summary>What the file is once converted. It's the same thing when nothing needs converting.</summary>
    public static string MimeAfter(CloudConversion conversion, string sniffedMime) => conversion switch
    {
        CloudConversion.WebmToMp4 => CloudFileFormats.Mp4,
        CloudConversion.SoundToMp3 => CloudFileFormats.Mp3,
        CloudConversion.WebpToPng => CloudFileFormats.Png,
        CloudConversion.WebpToGif => CloudFileFormats.Gif,
        _ => sniffedMime,
    };

    // Only a WebP with an extended header ("VP8X") can say it's animated. A plain one has a different chunk at that spot,
    // and its next bytes are picture data that can look like any flag.
    internal static bool IsAnimatedWebp(ReadOnlySpan<byte> h) =>
        h.Length >= 21 && h[12..16].SequenceEqual("VP8X"u8) && (h[20] & 0x02) != 0;
}

/// <inheritdoc cref="ICloudFileConverter"/>
internal sealed class CloudFileConverter(
    IToolLocator tools, AppPaths paths, IToolRunner runner, ISecretMasker masker, ILogger<CloudFileConverter> logger) : ICloudFileConverter
{
    // A sticker or a sound takes seconds. This only ends a program that has stopped making progress.
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(30);

    public bool IsAvailable => tools.FfmpegPath is not null;

    public async Task<string> ConvertAsync(string source, CloudConversion conversion, CancellationToken cancellationToken)
    {
        var (extension, mime, options) = Describe(conversion);
        if (tools.FfmpegPath is not { } ffmpeg)
            throw new CloudLibraryException(CloudProblemKind.NotReady, ToolsMissing);

        Directory.CreateDirectory(paths.CloudConvertDir);
        var output = Path.Combine(paths.CloudConvertDir, Guid.NewGuid().ToString("N") + extension);
        var finished = false;
        try
        {
            // The same settings every time give the same bytes, so a file that's sent again is recognised as already there.
            string[] arguments = ["-nostdin", "-hide_banner", "-loglevel", "error", "-y", "-i", source, "-map_metadata", "-1", "-fflags", "+bitexact", .. options, output];
            var run = new ToolRun(ffmpeg, arguments)
            {
                Folder = paths.RuntimeDir,
                TrackAs = "Cloud library",
                Timeout = Limit,
                OnCancel = ToolCancel.WaitForOutput,
            };

            ToolRunResult result;
            try
            {
                result = await runner.RunAsync(run, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("Converting a file for the cloud library took too long and was stopped.");
                throw CouldNotConvert();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
            {
                logger.LogWarning("The tool that converts files for the cloud library didn't start: {Detail}", masker.Mask(ex.Message));
                throw new CloudLibraryException(CloudProblemKind.NotReady, ToolsWontStart);
            }

            if (result.ExitCode != 0)
            {
                logger.LogWarning("A file couldn't be converted for the cloud library (the tool ended with {Code}): {Detail}", result.ExitCode, masker.Mask(result.Errors));
                throw CouldNotConvert();
            }

            if (!Is(output, mime))
            {
                logger.LogWarning("The tool that converts files for the cloud library made something other than {Mime}.", mime);
                throw CouldNotConvert();
            }

            finished = true;
            return output;
        }
        finally
        {
            if (!finished) SafeFile.TryDelete(output);
        }
    }

    public void Sweep()
    {
        try
        {
            if (!Directory.Exists(paths.CloudConvertDir)) return;
            foreach (var file in Directory.EnumerateFiles(paths.CloudConvertDir))
            {
                if (!SafeFile.TryDelete(file, out var problem))
                    logger.LogDebug("Left a converted copy in place: {Detail}", masker.Mask(problem.Message));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug("Couldn't look through the converted copies: {Detail}", masker.Mask(ex.Message));
        }
    }

    internal const string ToolsMissing = "The streaming tools need to be installed before this file can be sent.";
    internal const string ToolsWontStart = "The streaming tools didn't start, so this file can't be sent right now.";
    internal const string ConversionFailed = "That file couldn't be converted into a format the library keeps.";

    private static CloudLibraryException CouldNotConvert() => new(CloudProblemKind.Invalid, ConversionFailed);

    // What was made has to be the thing it was meant to be, or it's never sent.
    private static bool Is(string path, string mime)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var header = new byte[CloudConversions.HeaderBytes];
            var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            return read > 0 && CloudUploadEligibility.Sniff(header.AsSpan(0, read)) is var (_, found) && found == mime;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static (string Extension, string Mime, string[] Options) Describe(CloudConversion conversion) => conversion switch
    {
        // Sizes are kept even, which H.264 needs. A picture that carries transparency loses it.
        CloudConversion.WebmToMp4 => (".mp4", CloudFileFormats.Mp4, new[]
        {
            "-map", "0:v:0", "-map", "0:a:0?",
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-threads", "2", "-pix_fmt", "yuv420p",
            "-vf", "scale=trunc(iw/2)*2:trunc(ih/2)*2", "-flags:v", "+bitexact",
            "-c:a", "aac", "-b:a", "192k", "-flags:a", "+bitexact", "-movflags", "+faststart",
        }),
        CloudConversion.SoundToMp3 => (".mp3", CloudFileFormats.Mp3, new[] { "-vn", "-c:a", "libmp3lame", "-q:a", "2", "-flags:a", "+bitexact" }),
        CloudConversion.WebpToPng => (".png", CloudFileFormats.Png, new[] { "-frames:v", "1", "-c:v", "png" }),
        CloudConversion.WebpToGif => (".gif", CloudFileFormats.Gif, new[]
        {
            "-filter_complex", "[0:v]split[a][b];[a]palettegen=reserve_transparent=1[p];[b][p]paletteuse", "-loop", "0",
        }),
        _ => throw new ArgumentOutOfRangeException(nameof(conversion), conversion, "Nothing to convert."),
    };
}
