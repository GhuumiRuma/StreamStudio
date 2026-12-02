using System.IO.Compression;
using System.Text;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Security;

namespace StreamStudio.Core.Tests.Logging;

public sealed class ProblemReportBuilderTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
    private const string FakeKey = "sk-live-abcdef1234567890";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-report-" + Guid.NewGuid().ToString("N"));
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

        var result = ProblemReportBuilder.Write(Logs, 7, Now, "help private-key-123", masker.Mask, Zip);
        using var archive = ZipFile.OpenRead(Zip);
        Assert.Equal(4, result.FilesIncluded);
        Assert.Equal(0, result.FilesLeftOut);
        Assert.Equal(5, archive.Entries.Count);
        Assert.Contains(archive.Entries, entry => entry.FullName == "notes/0001.txt");
        Assert.Contains(archive.Entries, entry => entry.FullName == "app-logs/0001.txt");
        Assert.Contains(archive.Entries, entry => entry.FullName == "engine-logs/0001.txt");
        Assert.Contains(archive.Entries, entry => entry.FullName == "engine-crashes/0001.txt");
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
    public void Keeps_only_the_selected_retention_period_and_writes_generic_entry_names()
    {
        Put("streamstudio-new.log", "new", daysOld: 6);
        Put("streamstudio-private-name-old.log", "old", daysOld: 8);

        ProblemReportBuilder.Write(Logs, 7, Now, "help", Mask, Zip);

        using var archive = ZipFile.OpenRead(Zip);
        Assert.NotNull(archive.GetEntry("app-logs/0001.txt"));
        Assert.DoesNotContain(archive.Entries, entry => entry.FullName.Contains("private-name", StringComparison.Ordinal));
        Assert.Equal("new\n", Read(archive, "app-logs/0001.txt"));
    }

    [Fact]
    public void Caps_uncompressed_utf8_and_keeps_newest_lines_first()
    {
        Put("streamstudio-new.log", string.Concat(Enumerable.Range(0, 1000).Select(i => $"line {i:D4} café\n")));
        Put("engine-old.log", new string('a', 10000), 1);
        ProblemReportBuilder.Write(Logs, 7, Now, "help", s => (s ?? "").Replace("café", "longer café"), Zip, 4096);

        using var archive = ZipFile.OpenRead(Zip);
        Assert.InRange(archive.Entries.Sum(entry => entry.Length), 1, 4096);
        Assert.NotNull(archive.GetEntry("left-out.txt"));
        var text = Read(archive, "app-logs/0001.txt");
        Assert.Contains("line 0999", text);
        Assert.DoesNotContain("line 0000", text);
    }

    [Fact]
    public void Reads_a_file_while_it_is_still_being_written()
    {
        Directory.CreateDirectory(Logs);
        using var writer = new FileStream(Path.Combine(Logs, "streamstudio-live.log"), FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        var bytes = Encoding.UTF8.GetBytes("still going\n");
        writer.Write(bytes);
        writer.Flush();

        ProblemReportBuilder.Write(Logs, 14, Now, "help", Mask, Zip);

        using var archive = ZipFile.OpenRead(Zip);
        Assert.Contains("still going", Read(archive, "app-logs/0001.txt"));
    }

    [Fact]
    public void A_file_that_grows_during_masking_stays_within_the_budget()
    {
        var path = Put("streamstudio-a.log", string.Concat(Enumerable.Repeat(new string('g', 99) + "\n", 1500)));
        var grown = false;
        string Grow(string? text)
        {
            if (!grown && text!.StartsWith('g'))
            {
                grown = true;
                using var more = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                var bytes = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(new string('h', 99) + "\n", 5000)));
                more.Write(bytes);
            }

            return text ?? "";
        }

        ProblemReportBuilder.Write(Logs, 14, Now, "help", Grow, Zip, maxTextBytes: 200_000);

        using var archive = ZipFile.OpenRead(Zip);
        Assert.InRange(archive.Entries.Sum(entry => entry.Length), 1, 200_000);
        Assert.DoesNotContain("hhhh", Read(archive, "app-logs/0001.txt"));
    }

    [Fact]
    public void A_mask_that_lengthens_lines_stays_within_the_budget()
    {
        Put("streamstudio-a.log", string.Concat(Enumerable.Repeat("key " + FakeKey + "\n", 3000)));
        static string Longer(string? text) => (text ?? "").Replace(FakeKey, new string('z', 200));

        ProblemReportBuilder.Write(Logs, 14, Now, "help " + FakeKey, Longer, Zip, maxTextBytes: 200_000);

        using var archive = ZipFile.OpenRead(Zip);
        Assert.InRange(archive.Entries.Sum(entry => entry.Length), 1, 200_000);
    }

    [Fact]
    public void A_failure_does_not_replace_the_destination_or_leave_a_partial_file()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Zip, "original");
        Put("streamstudio-one.log", "line");

        Assert.Throws<InvalidOperationException>(() => ProblemReportBuilder.Write(Logs, 7, Now, "help", _ => throw new InvalidOperationException(), Zip));

        Assert.Equal("original", File.ReadAllText(Zip));
        Assert.Empty(Directory.GetFiles(_root, "*.part"));
    }

    private string Put(string relative, string text, int daysOld = 0)
    {
        var path = Path.Combine(Logs, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, Encoding.UTF8);
        File.SetLastWriteTimeUtc(path, Now.UtcDateTime.AddDays(-daysOld));
        return path;
    }

    private static string Read(ZipArchive archive, string name)
    {
        using var reader = new StreamReader(archive.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    private static string Mask(string? text) => (text ?? "").Replace(FakeKey, "[hidden]");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
