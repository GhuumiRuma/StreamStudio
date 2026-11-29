using System.IO.Compression;
using System.Text;

namespace StreamStudio.Core.Logging;

/// <summary>Creates a local, masked archive containing only diagnostic text.</summary>
public static class ProblemReportBuilder
{
    public const int MaxTextBytes = 20 * 1024 * 1024;
    private const int NoticeReserve = 256;
    private const string CutNotice = "(Older lines were left out.)\n";

    public static void Write(string logsDirectory, int keepDays, DateTimeOffset now, string helpInfo,
        Func<string?, string> mask, string destination, int maxTextBytes = MaxTextBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxTextBytes, NoticeReserve);
        ArgumentNullException.ThrowIfNull(mask);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".part";
        var created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
                var remaining = maxTextBytes - NoticeReserve;
                var help = Fit(mask(helpInfo), remaining, fromEnd: false, out var helpCut);
                Add(archive, "help-info.txt", help);
                remaining -= Encoding.UTF8.GetByteCount(help);
                var omitted = helpCut ? 1 : 0;
                var number = 0;
                foreach (var file in Candidates(logsDirectory, now.UtcDateTime.AddDays(-keepDays)))
                {
                    if (remaining <= Encoding.UTF8.GetByteCount(CutNotice))
                    {
                        omitted++;
                        continue;
                    }

                    using var input = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    var length = input.Length;
                    var start = Math.Max(0, length - remaining);
                    input.Position = start;
                    var bytes = new byte[(int)(length - start)];
                    var read = input.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
                    var raw = Encoding.UTF8.GetString(bytes, 0, read);
                    if (start > 0)
                    {
                        var newline = raw.IndexOf('\n');
                        raw = newline < 0 ? "" : raw[(newline + 1)..];
                    }
                    var masked = mask(raw);
                    var text = Fit(masked, remaining, fromEnd: true, out var cut);
                    if (start > 0 || cut)
                    {
                        omitted++;
                        text = CutNotice + Fit(masked, remaining - Encoding.UTF8.GetByteCount(CutNotice), fromEnd: true, out _);
                    }
                    Add(archive, $"{file.Kind}/{++number:D4}.txt", text);
                    remaining -= Encoding.UTF8.GetByteCount(text);
                }

                if (omitted > 0)
                    Add(archive, "left-out.txt", $"{omitted} file(s) or sections were left out to keep the report small.\n");
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            if (created && File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static IEnumerable<(string Path, string Kind, DateTime Written)> Candidates(string logs, DateTime oldest)
    {
        (string Kind, string Directory, string Pattern)[] sources =
        [
            ("notes", Path.Combine(logs, CrashReportWriter.FolderName), "crash-*.txt"),
            ("app-logs", logs, "streamstudio-*.log"),
            ("engine-logs", logs, "engine-*.log"),
            ("engine-crashes", Path.Combine(logs, "engine-crashes"), "*.log"),
        ];
        return sources.Where(s => Directory.Exists(s.Directory))
            .SelectMany(s => new DirectoryInfo(s.Directory).EnumerateFiles(s.Pattern)
                .Where(f => f.LastWriteTimeUtc >= oldest && (f.Attributes & FileAttributes.ReparsePoint) == 0)
                .Select(f => (f.FullName, s.Kind, f.LastWriteTimeUtc)))
            .OrderByDescending(f => f.LastWriteTimeUtc);
    }

    private static string Fit(string text, int budget, bool fromEnd, out bool cut)
    {
        var lines = text.Split('\n');
        var selected = new List<string>();
        var used = 0;
        foreach (var line in fromEnd ? lines.Reverse() : lines)
        {
            var value = line.TrimEnd('\r');
            var size = Encoding.UTF8.GetByteCount(value) + 1;
            if (used + size > budget) break;
            selected.Add(value);
            used += size;
        }
        cut = selected.Count < lines.Length;
        if (fromEnd) selected.Reverse();
        return string.Concat(selected.Select(line => line + "\n"));
    }

    private static void Add(ZipArchive archive, string name, string text)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }
}
