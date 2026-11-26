using System.IO.Compression;
using System.Text;

namespace StreamStudio.Core.Logging;

/// <summary>What went into a problem report.</summary>
public sealed record ProblemReportResult(int FilesIncluded, int FilesLeftOut);

/// <summary>
/// Builds the zip she can save and send to someone helping her. Only four kinds of text go in: the notes saved when something
/// stopped unexpectedly, the app logs, the video engine's logs and crash files, and the help info. Never settings, keys,
/// scenes, media or ShallotStudio's file. Every line is masked again here, as a second layer after the loggers' own masking.
/// Nothing is sent anywhere: the zip is written only to the path she picked.
/// </summary>
public static class ProblemReportBuilder
{
    /// <summary>The most text that goes into one report: 20 MB before zipping, newest files first. Every byte written counts, including newlines, the cut-off notes and left-out.txt.</summary>
    public const long MaxTextBytes = 20L * 1024 * 1024;

    private const long SmallestTail = 64 * 1024;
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
        var oldest = now.UtcDateTime - TimeSpan.FromDays(keepDays);
        var temp = destinationPath + ".part";
        var included = 0;
        var leftOut = 0;
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                // One budget for what is really written: room is kept for left-out.txt, and the help info comes first.
                var reserve = Math.Min(LeftOutReserve, maxTextBytes / 2);
                var remaining = maxTextBytes - reserve;
                var help = FitFromStart(Lines(mask(helpInfo)), remaining);
                AddText(zip, "help-info.txt", help);
                remaining -= Bytes(help);

                foreach (var file in Candidates(logsDirectory, oldest))
                {
                    if (remaining <= 0 || (remaining < SmallestTail && file.Length > remaining))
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

                    AddText(zip, file.EntryName, text);
                    remaining -= Bytes(text);
                    included++;
                }

                if (leftOut > 0)
                {
                    var note = $"{leftOut} older or oversized file(s) were left out to keep this report small.";
                    AddText(zip, "left-out.txt", FitFromStart([note], reserve));
                }
            }

            File.Move(temp, destinationPath, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }

        return new ProblemReportResult(included, leftOut);
    }

    private sealed record Candidate(string Path, string EntryName, long Length, DateTime Written);

    private static IEnumerable<(string Folder, string Directory, string Pattern)> Sources(string logs) =>
    [
        ("notes", Path.Combine(logs, CrashReportWriter.FolderName), "crash-*.txt"),
        ("logs", logs, "streamstudio-*.log"),
        ("engine-logs", logs, "engine-*.log"),
        ("engine-crashes", Path.Combine(logs, "engine-crashes"), "*.log"),
    ];

    private static List<Candidate> Candidates(string logs, DateTime oldest)
    {
        var found = new List<Candidate>();
        foreach (var (folder, directory, pattern) in Sources(logs))
        {
            if (!Directory.Exists(directory)) continue;
            foreach (var info in new DirectoryInfo(directory).EnumerateFiles(pattern))
            {
                if (info.LastWriteTimeUtc < oldest) continue;
                found.Add(new Candidate(info.FullName, folder + "/" + info.Name, info.Length, info.LastWriteTimeUtc));
            }
        }

        return [.. found.OrderByDescending(f => f.Written)];
    }

    // Files still being written are read without locking them, only up to the length they had when opened.
    // A long one keeps its newest end, and whole lines only, so what is written never goes over the budget.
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
                var buffer = new byte[length - start];
                var read = 0;
                while (read < buffer.Length)
                {
                    var n = stream.Read(buffer, read, buffer.Length - read);
                    if (n == 0) break;
                    read += n;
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
            for (var i = first; i < lines.Count; i++) text.Append(lines[i]).Append('\n');
            return text.Length > budget ? null : text.ToString();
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
        for (var i = 0; i < count; i++) yield return parts[i].TrimEnd('\r');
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

    private static void AddText(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text);
    }
}
