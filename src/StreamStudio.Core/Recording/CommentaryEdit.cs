using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Recording;

/// <summary>How to prepare a commentary video for editing.</summary>
/// <param name="CutPauses">Leave out the moments she isn't talking (jump cuts).</param>
/// <param name="MinPauseSeconds">Only pauses at least this long are cut.</param>
/// <param name="SplitAtMarks">Start a new piece at each moment she marked while recording.</param>
public sealed record CommentaryEditOptions(bool CutPauses = true, double MinPauseSeconds = 1.0, bool SplitAtMarks = true)
{
    public static IReadOnlyList<double> PauseChoices { get; } = [0.5, 1.0, 2.0];
}

/// <summary>A piece of the source video to keep, in seconds.</summary>
public readonly record struct EditSegment(double Start, double End)
{
    public double Length => End - Start;
}

/// <param name="Segments">The pieces to keep, in order; null means open the whole video as it is.</param>
/// <param name="Problem">Plain words when preparing failed (the video still opens, uncut).</param>
public sealed record CommentaryEditPlan(IReadOnlyList<EditSegment>? Segments, double Duration, double RemovedSeconds, string? Note, string? Problem = null)
{
    public static CommentaryEditPlan Unchanged(double duration, string? note = null, string? problem = null) => new(null, duration, 0, note, problem);
}

/// <summary>Works out the jump cuts for a commentary video from its voice track and marks.</summary>
public interface ICommentaryEditPlanner
{
    Task<CommentaryEditPlan> PlanAsync(string videoPath, CommentaryEditOptions options, CancellationToken cancellationToken = default);
}

public static class CommentaryCuts
{
    /// <summary>Talking keeps this much before it starts again, so words aren't clipped.</summary>
    public const double LeadIn = 0.15;

    /// <summary>And this much after it stops, so sentences don't end abruptly.</summary>
    public const double TailOut = 0.25;

    /// <summary>Pieces shorter than this aren't worth keeping on their own (a cough between two pauses).</summary>
    public const double ShortestPiece = 0.3;

    /// <summary>Quieter than this on the voice track counts as not talking.</summary>
    public const string SilenceThreshold = "-40dB";

    /// <summary>Reads FFmpeg's silencedetect lines; a silence still open at the end lasts until <paramref name="duration"/>.</summary>
    public static IReadOnlyList<EditSegment> ParseSilences(string ffmpegOutput, double duration)
    {
        var silences = new List<EditSegment>();
        double? start = null;
        foreach (var raw in ffmpegOutput.Split('\n'))
        {
            var line = raw.Trim();
            if (Number(line, "silence_start:") is { } s) start = Math.Max(0, s);
            else if (Number(line, "silence_end:") is { } e && start is { } open)
            {
                if (e > open) silences.Add(new EditSegment(open, e));
                start = null;
            }
        }

        if (start is { } last && duration > last) silences.Add(new EditSegment(last, duration));
        return silences;
    }

    /// <summary>
    /// The pieces to keep: the whole video minus the long pauses (each trimmed by <see cref="TailOut"/> and
    /// <see cref="LeadIn"/>), then split at her marks. Null when nothing would change.
    /// </summary>
    public static IReadOnlyList<EditSegment>? Build(double duration, IReadOnlyList<EditSegment> silences, IReadOnlyList<double> marks, CommentaryEditOptions options)
    {
        if (!double.IsFinite(duration) || duration <= 0) return null;
        var keep = new List<EditSegment> { new(0, duration) };
        if (options.CutPauses)
        {
            keep.Clear();
            var cursor = 0.0;
            foreach (var silence in MergeAcrossBlips(silences).Where(s => s.Length >= options.MinPauseSeconds))
            {
                var cutFrom = silence.Start <= 0 ? 0 : silence.Start + TailOut;
                var cutTo = silence.End >= duration ? duration : silence.End - LeadIn;
                if (cutTo - cutFrom < 0.2 || cutTo <= cursor) continue;
                if (cutFrom > cursor) keep.Add(new EditSegment(cursor, Math.Min(cutFrom, duration)));
                cursor = Math.Max(cursor, cutTo);
            }

            if (cursor < duration) keep.Add(new EditSegment(cursor, duration));
            keep = keep.Where(k => k.Length >= ShortestPiece).ToList();
            if (keep.Count == 0) return null;
        }

        if (options.SplitAtMarks)
        {
            foreach (var mark in marks.Where(m => double.IsFinite(m)).Order())
            {
                var index = keep.FindIndex(k => mark > k.Start + 0.1 && mark < k.End - 0.1);
                if (index < 0) continue;
                var piece = keep[index];
                keep[index] = piece with { End = mark };
                keep.Insert(index + 1, piece with { Start = mark });
            }
        }

        return keep.Count == 1 && keep[0].Start <= 0 && keep[0].End >= duration ? null : keep;
    }

    /// <summary>A click or cough shorter than <see cref="ShortestPiece"/> between two pauses doesn't count as talking.</summary>
    private static List<EditSegment> MergeAcrossBlips(IReadOnlyList<EditSegment> silences)
    {
        var merged = new List<EditSegment>();
        foreach (var silence in silences.OrderBy(s => s.Start))
        {
            if (merged.Count > 0 && silence.Start - merged[^1].End < ShortestPiece)
                merged[^1] = merged[^1] with { End = Math.Max(merged[^1].End, silence.End) };
            else merged.Add(silence);
        }

        return merged;
    }

    private static double? Number(string line, string label)
    {
        var at = line.IndexOf(label, StringComparison.Ordinal);
        if (at < 0) return null;
        var text = line[(at + label.Length)..].TrimStart();
        var end = text.IndexOfAny([' ', '|']);
        if (end >= 0) text = text[..end];
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
    }
}

internal sealed class CommentaryEditPlanner(IToolLocator tools, AppPaths paths, ILogger<CommentaryEditPlanner> logger, HelperProcesses? helpers = null, IProcessLauncher? launcher = null)
    : ICommentaryEditPlanner
{
    private readonly IProcessLauncher _launcher = launcher ?? new ProcessLauncher();

    public async Task<CommentaryEditPlan> PlanAsync(string videoPath, CommentaryEditOptions options, CancellationToken cancellationToken = default)
    {
        var details = RecordingDetails.Read(videoPath);
        if (!options.CutPauses && (!options.SplitAtMarks || details.Marks.Count == 0)) return CommentaryEditPlan.Unchanged(0);
        if (tools.FfmpegPath is not { } ffmpeg || tools.FfprobePath is not { } ffprobe)
            return CommentaryEditPlan.Unchanged(0, problem: "Streaming tools aren't installed, so the video opens without cuts.");
        try
        {
            var probe = await RunAsync(ffprobe, ["-v", "error", "-show_entries", "format=duration", "-of", "json", videoPath], readOutput: true, cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(probe);
            var durationText = document.RootElement.GetProperty("format").GetProperty("duration").GetString();
            if (!double.TryParse(durationText, NumberStyles.Float, CultureInfo.InvariantCulture, out var duration) || !double.IsFinite(duration) || duration <= 0)
                throw new InvalidDataException("The video has no length.");

            IReadOnlyList<EditSegment> silences = [];
            string? note = null;
            if (options.CutPauses)
            {
                // The voice-only track hears just her; without it, loud game moments count as talking.
                var track = details.VoiceTrack ? "0:a:1" : "0:a:0";
                if (!details.VoiceTrack) note = "This video has no separate voice track, so pauses are found in all its sound.";
                var seconds = options.MinPauseSeconds.ToString("0.###", CultureInfo.InvariantCulture);
                var output = await RunAsync(ffmpeg, ["-hide_banner", "-nostats", "-threads", "2", "-i", videoPath, "-map", track, "-vn",
                    "-af", $"silencedetect=noise={CommentaryCuts.SilenceThreshold}:d={seconds}", "-f", "null", "-"], readOutput: false, cancellationToken).ConfigureAwait(false);
                silences = CommentaryCuts.ParseSilences(output, duration);
            }

            var segments = CommentaryCuts.Build(duration, silences, details.Marks, options);
            var kept = segments?.Sum(s => s.Length) ?? duration;
            return new CommentaryEditPlan(segments, duration, Math.Max(0, duration - kept), note);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            logger.LogWarning(ex, "Could not prepare the commentary cuts");
            return CommentaryEditPlan.Unchanged(0, problem: "The pauses couldn't be found, so the video opens without cuts.");
        }
    }

    /// <summary>Runs a media tool; returns its standard output, or its messages (where silencedetect writes) when asked.</summary>
    private async Task<string> RunAsync(string program, IEnumerable<string> arguments, bool readOutput, CancellationToken ct)
    {
        using var process = _launcher.Start(program, arguments, paths.RuntimeDir);
        if (process.InnerProcess is { } inner) helpers?.Track(inner, "Finding pauses");
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try { await process.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        var output = await stdout.ConfigureAwait(false);
        var messages = await stderr.ConfigureAwait(false);
        if (process.ExitCode != 0) throw new InvalidDataException($"Media tool exited with {process.ExitCode}.");
        return readOutput ? output : messages;
    }
}
