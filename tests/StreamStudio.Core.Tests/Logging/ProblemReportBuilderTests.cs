using System.IO.Compression;
using System.Text;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Security;

namespace StreamStudio.Core.Tests.Logging;

public sealed class ProblemReportBuilderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-report-" + Guid.NewGuid().ToString("N"));
    private readonly DateTimeOffset _now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
    private string Logs => Path.Combine(_root, "logs");
    private string Zip => Path.Combine(_root, "report.zip");

    [Fact]
    public void Exports_only_recent_diagnostics_and_masks_all_contents_and_filenames()
    {
        var masker = new SecretMasker(@"C:\Users\Example");
        masker.Register("private-key-123");
        Put(@"crashes\crash-private-key-123.txt", @"private-key-123 C:\Users\Example\file");
        Put("streamstudio-current.log", "key=private-key-123");
        Put("engine-current.log", "private-key-123");
        Put(@"engine-crashes\crash.log", "private-key-123");
        Put("streamstudio-old.log", "old", 8);
        Put("settings.json", "do not export");
        Put(@"crashes\other.txt", "do not export");

        ProblemReportBuilder.Write(Logs, 7, _now, "help private-key-123", masker.Mask, Zip);
        using var archive = ZipFile.OpenRead(Zip);
        Assert.Equal(5, archive.Entries.Count);
        Assert.Contains(archive.Entries, e => e.FullName.StartsWith("notes/", StringComparison.Ordinal));
        Assert.Contains(archive.Entries, e => e.FullName.StartsWith("app-logs/", StringComparison.Ordinal));
        Assert.Contains(archive.Entries, e => e.FullName.StartsWith("engine-logs/", StringComparison.Ordinal));
        Assert.Contains(archive.Entries, e => e.FullName.StartsWith("engine-crashes/", StringComparison.Ordinal));
        foreach (var entry in archive.Entries)
        {
            Assert.DoesNotContain("private-key-123", entry.FullName);
            using var reader = new StreamReader(entry.Open());
            var text = reader.ReadToEnd();
            Assert.DoesNotContain("private-key-123", text);
            Assert.DoesNotContain(@"C:\Users\Example", text);
            Assert.DoesNotContain("do not export", text);
            Assert.DoesNotContain("old", text);
        }
    }

    [Fact]
    public void Caps_uncompressed_utf8_and_keeps_newest_lines_first()
    {
        Put("streamstudio-new.log", string.Concat(Enumerable.Range(0, 1000).Select(i => $"line {i:D4} café\n")));
        Put("engine-old.log", new string('a', 10000), 1);
        ProblemReportBuilder.Write(Logs, 7, _now, "help", s => (s ?? "").Replace("café", "longer café"), Zip, 4096);
        using var archive = ZipFile.OpenRead(Zip);
        Assert.InRange(archive.Entries.Sum(e => e.Length), 1, 4096);
        Assert.NotNull(archive.GetEntry("left-out.txt"));
        using var reader = new StreamReader(archive.Entries.Single(e => e.FullName.StartsWith("app-logs/", StringComparison.Ordinal)).Open());
        var text = reader.ReadToEnd();
        Assert.Contains("line 0999", text);
        Assert.DoesNotContain("line 0000", text);
    }

    [Fact]
    public void Failure_does_not_replace_destination_or_leave_partial_file()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Zip, "original");
        Put("streamstudio-one.log", "line");
        Assert.Throws<InvalidOperationException>(() => ProblemReportBuilder.Write(Logs, 7, _now, "help", _ => throw new InvalidOperationException(), Zip));
        Assert.Equal("original", File.ReadAllText(Zip));
        Assert.Empty(Directory.GetFiles(_root, "*.part"));
    }

    private void Put(string relative, string text, int daysOld = 0)
    {
        var path = Path.Combine(Logs, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, Encoding.UTF8);
        File.SetLastWriteTimeUtc(path, _now.UtcDateTime.AddDays(-daysOld));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
