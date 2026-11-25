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
    /// <summary>The most text that goes into one report: 20 MB before zipping, newest files first.</summary>
    public const long MaxTextBytes = 20L * 1024 * 1024;

    private const long SmallestTail = 64 * 1024;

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
                AddText(zip, "help-info.txt", mask(helpInfo));
                var remaining = maxTextBytes - Encoding.UTF8.GetByteCount(helpInfo);

                foreach (var file in Candidates(logsDirectory, oldest))
                {
                    if (remaining < SmallestTail && file.Length > remaining)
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
                    remaining -= Encoding.UTF8.GetByteCount(text);
                    included++;
                }

                if (leftOut > 0)
                {
                    AddText(zip, "left-out.txt", $"{leftOut} older or oversized file(s) were left out to keep this report small.");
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

    // Files still being written are read without locking them; a long one keeps its newest end.
    private static string? ReadMasked(string path, long maxBytes, Func<string?, string> mask)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var tail = stream.Length > maxBytes;
            if (tail) stream.Seek(-maxBytes, SeekOrigin.End);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var text = new StringBuilder();
            if (tail)
            {
                reader.ReadLine();
                text.AppendLine("(older lines in this file were left out)");
            }

            while (reader.ReadLine() is { } line) text.AppendLine(mask(line));
            return text.ToString();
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

    private static void AddText(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text);
    }
}
