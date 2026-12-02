using System.IO.Compression;
using System.Text;
using StreamStudio.Core.Common;

namespace StreamStudio.Core.Logging;

/// <summary>What went into a problem report.</summary>
public sealed record ProblemReportResult(int FilesIncluded, int FilesLeftOut);

/// <summary>Builds a local archive containing only masked diagnostic text.</summary>
public static class ProblemReportBuilder
{
    /// <summary>The maximum uncompressed text included in one report.</summary>
    public const long MaxTextBytes = 20L * 1024 * 1024;

    private const long LeftOutReserve = 256;
    private const string CutNote = "(older lines in this file were left out)";

    public static ProblemReportResult Write(
        string logsDirectory,
        int keepDays,
        DateTimeOffset now,
        string helpInfo,
        Func<string?, string> mask,
        string destinationPath,
        long maxTextBytes = MaxTextBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentNullException.ThrowIfNull(mask);
        ArgumentOutOfRangeException.ThrowIfNegative(keepDays);
        ArgumentOutOfRangeException.ThrowIfNegative(maxTextBytes);

        var oldest = now.UtcDateTime - TimeSpan.FromDays(keepDays);
        var temporary = destinationPath + "." + Guid.NewGuid().ToString("N") + ".part";
        var included = 0;
        var leftOut = 0;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                var reserve = Math.Min(LeftOutReserve, maxTextBytes / 2);
                var remaining = maxTextBytes - reserve;
                var help = FitFromStart(Lines(mask(helpInfo)), remaining);
                AddText(archive, "help-info.txt", help);
                remaining -= Bytes(help);

                var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var file in Candidates(logsDirectory, oldest))
                {
                    if (remaining <= 0)
                    {
                        leftOut++;
                        continue;
                    }

                    var text = ReadMasked(file.Path, remaining, mask);
                    if (text is null)
                    {
                        leftOut++;
                        continue;
                    }

                    numbers.TryGetValue(file.Kind, out var number);
                    numbers[file.Kind] = ++number;
                    AddText(archive, $"{file.Kind}/{number:D4}.txt", text);
                    remaining -= Bytes(text);
                    included++;
                }

                if (leftOut > 0)
                {
                    var note = $"{leftOut} file(s) or sections were left out to keep the report small.";
                    AddText(archive, "left-out.txt", FitFromStart([note], reserve));
                }
            }

            File.Move(temporary, destinationPath, overwrite: true);
        }
        finally
        {
            SafeFile.TryDelete(temporary);
        }

        return new ProblemReportResult(included, leftOut);
    }

    private sealed record Candidate(string Path, string Kind, long Length, DateTime Written);

    private static IEnumerable<(string Kind, string Directory, string Pattern)> Sources(string logs) =>
    [
        ("notes", Path.Combine(logs, CrashReportWriter.FolderName), "crash-*.txt"),
        ("app-logs", logs, "streamstudio-*.log"),
        ("engine-logs", logs, "engine-*.log"),
        ("engine-crashes", Path.Combine(logs, "engine-crashes"), "*.log"),
    ];

    private static List<Candidate> Candidates(string logs, DateTime oldest)
    {
        var found = new List<Candidate>();
        foreach (var (kind, directory, pattern) in Sources(logs))
        {
            if (!Directory.Exists(directory) || IsReparsePoint(directory)) continue;
            foreach (var info in new DirectoryInfo(directory).EnumerateFiles(pattern))
            {
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LastWriteTimeUtc < oldest) continue;
                found.Add(new Candidate(info.FullName, kind, info.Length, info.LastWriteTimeUtc));
            }
        }

        return [.. found.OrderByDescending(file => file.Written)];
    }

    private static bool IsReparsePoint(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    // Files still being written are read without locking them, only up to the length they had when opened.
    // Long files keep their newest whole lines, and every emitted byte counts against the report budget.
    private static string? ReadMasked(string path, long budget, Func<string?, string> mask)
    {
        try
        {
            string raw;
            var cut = false;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var length = stream.Length;
                var start = length > budget ? length - budget : 0;
                stream.Seek(start, SeekOrigin.Begin);
                var buffer = new byte[checked((int)(length - start))];
                var read = 0;
                while (read < buffer.Length)
                {
                    var count = stream.Read(buffer, read, buffer.Length - read);
                    if (count == 0) break;
                    read += count;
                }

                raw = Encoding.UTF8.GetString(buffer, 0, read);
                if (start > 0)
                {
                    cut = true;
                    var firstBreak = raw.IndexOf('\n');
                    raw = firstBreak < 0 ? "" : raw[(firstBreak + 1)..];
                }
            }

            var lines = Lines(raw).Select(line => mask(line)).ToList();
            var sizes = lines.Select(line => (long)Encoding.UTF8.GetByteCount(line) + 1).ToList();
            var total = sizes.Sum();
            var noteSize = (long)Encoding.UTF8.GetByteCount(CutNote) + 1;
            var first = 0;
            while (first < lines.Count && total + (cut ? noteSize : 0) > budget)
            {
                total -= sizes[first++];
                cut = true;
            }

            if (first >= lines.Count && lines.Count > 0) return null;
            var text = new StringBuilder();
            if (cut) text.Append(CutNote).Append('\n');
            for (var index = first; index < lines.Count; index++) text.Append(lines[index]).Append('\n');
            var result = text.ToString();
            return Bytes(result) <= budget ? result : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static IEnumerable<string> Lines(string text)
    {
        var parts = text.Split('\n');
        var count = parts.Length > 0 && parts[^1].Length == 0 ? parts.Length - 1 : parts.Length;
        for (var index = 0; index < count; index++) yield return parts[index].TrimEnd('\r');
    }

    private static string FitFromStart(IEnumerable<string> lines, long budget)
    {
        var text = new StringBuilder();
        long used = 0;
        foreach (var line in lines)
        {
            var size = (long)Encoding.UTF8.GetByteCount(line) + 1;
            if (used + size > budget) break;
            text.Append(line).Append('\n');
            used += size;
        }

        return text.ToString();
    }

    private static long Bytes(string text) => Encoding.UTF8.GetByteCount(text);

    private static void AddText(ZipArchive archive, string name, string text)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }
}
