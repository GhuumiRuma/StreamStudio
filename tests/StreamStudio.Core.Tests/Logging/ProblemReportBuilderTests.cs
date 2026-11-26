using System.IO.Compression;
using StreamStudio.Core.Logging;

namespace StreamStudio.Core.Tests.Logging;

public sealed class ProblemReportBuilderTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
    private const string FakeKey = "sk-live-abcdef1234567890";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-report-" + Guid.NewGuid().ToString("N"));
    private readonly string _logs;
    private readonly string _zip;

    public ProblemReportBuilderTests()
    {
        _logs = Path.Combine(_root, "logs");
        _zip = Path.Combine(_root, "report.zip");
        Directory.CreateDirectory(Path.Combine(_logs, "crashes"));
        Directory.CreateDirectory(Path.Combine(_logs, "engine-crashes"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private static string Mask(string? text) => (text ?? "").Replace(FakeKey, "[hidden]");

    private string Put(string relative, string text, int daysOld = 0)
    {
        var path = Path.Combine(_logs, relative);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, Now.UtcDateTime.AddDays(-daysOld));
        return path;
    }

    private List<string> Names()
    {
        using var zip = ZipFile.OpenRead(_zip);
        return [.. zip.Entries.Select(e => e.FullName).Order()];
    }

    private string Read(string name)
    {
        using var zip = ZipFile.OpenRead(_zip);
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    [Fact]
    public void Only_notes_logs_engine_logs_engine_crashes_and_help_info_go_in()
    {
        Put(@"crashes\crash-20261120-101010.txt", "a note");
        Put("streamstudio-2026-11-24.log", "app");
        Put("engine-2026-11-24.log", "engine");
        Put(@"engine-crashes\engine-crash-20261120-101010.log", "native");
        Put("settings.json", "SECRET SETTINGS");
        Put("shallot.json", "PRIVATE SCRIPT");
        Put("scenes.json", "scenes");
        Put("clip.mp4", "media");
        Put(@"crashes\other.txt", "not a note");

        var result = ProblemReportBuilder.Write(_logs, 14, Now, "help text", Mask, _zip);

        Assert.Equal(
            ["engine-crashes/engine-crash-20261120-101010.log", "engine-logs/engine-2026-11-24.log", "help-info.txt", "logs/streamstudio-2026-11-24.log", "notes/crash-20261120-101010.txt"],
            Names());
        Assert.Equal(4, result.FilesIncluded);
        Assert.Equal(0, result.FilesLeftOut);
    }

    [Fact]
    public void Every_kind_of_file_and_the_help_info_are_masked_again()
    {
        Put(@"crashes\crash-1.txt", "a " + FakeKey);
        Put("streamstudio-1.log", "b " + FakeKey);
        Put("engine-1.log", "c " + FakeKey);
        Put(@"engine-crashes\engine-crash-1.log", "d " + FakeKey);

        ProblemReportBuilder.Write(_logs, 14, Now, "help " + FakeKey, Mask, _zip);

        foreach (var name in Names()) Assert.DoesNotContain(FakeKey, Read(name));
        Assert.Contains("[hidden]", Read("notes/crash-1.txt"));
    }

    [Fact]
    public void A_file_still_being_written_is_read_without_locking_it()
    {
        var path = Path.Combine(_logs, "streamstudio-live.log");
        using var writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        var bytes = System.Text.Encoding.UTF8.GetBytes("still going\n");
        writer.Write(bytes);
        writer.Flush();

        ProblemReportBuilder.Write(_logs, 14, Now, "h", Mask, _zip);

        Assert.Contains("still going", Read("logs/streamstudio-live.log"));
    }

    [Fact]
    public void Only_the_days_she_chose_to_keep_go_in()
    {
        Put("streamstudio-new.log", "new", daysOld: 6);
        Put("streamstudio-old.log", "old", daysOld: 8);

        ProblemReportBuilder.Write(_logs, 7, Now, "h", Mask, _zip);

        Assert.Contains("logs/streamstudio-new.log", Names());
        Assert.DoesNotContain("logs/streamstudio-old.log", Names());
    }

    [Fact]
    public void The_size_cap_keeps_the_newest_and_says_how_many_were_left_out()
    {
        var line = new string('x', 99) + "\n";
        Put("streamstudio-newest.log", string.Concat(Enumerable.Repeat(line, 1000)), daysOld: 0);
        Put("streamstudio-middle.log", string.Concat(Enumerable.Repeat(line, 1000)), daysOld: 1);
        Put("streamstudio-oldest.log", string.Concat(Enumerable.Repeat(line, 1000)), daysOld: 2);

        // Room for the newest file and a bit more: the rest is left out or cut at the old end.
        var result = ProblemReportBuilder.Write(_logs, 14, Now, "h", Mask, _zip, maxTextBytes: 150_000);

        Assert.Contains("logs/streamstudio-newest.log", Names());
        Assert.Contains("left-out.txt", Names());
        Assert.True(result.FilesLeftOut >= 1);
        Assert.Contains(new string('x', 99), Read("logs/streamstudio-newest.log"));
        Assert.DoesNotContain("logs/streamstudio-oldest.log", Names());
    }

    private long UncompressedTotal()
    {
        using var zip = ZipFile.OpenRead(_zip);
        return zip.Entries.Sum(e => e.Length);
    }

    [Fact]
    public void LF_only_lines_stay_within_the_budget()
    {
        var line = new string('a', 99) + "\n";
        Put("streamstudio-a.log", string.Concat(Enumerable.Repeat(line, 4000)));

        ProblemReportBuilder.Write(_logs, 14, Now, "h", Mask, _zip, maxTextBytes: 200_000);

        Assert.InRange(UncompressedTotal(), 1, 200_000);
    }

    [Fact]
    public void A_mask_that_lengthens_lines_stays_within_the_budget()
    {
        Put("streamstudio-a.log", string.Concat(Enumerable.Repeat("key " + FakeKey + "\n", 3000)));
        static string Longer(string? t) => (t ?? "").Replace(FakeKey, new string('z', 200));

        ProblemReportBuilder.Write(_logs, 14, Now, "help " + FakeKey, Longer, _zip, maxTextBytes: 200_000);

        Assert.InRange(UncompressedTotal(), 1, 200_000);
    }

    [Fact]
    public void A_file_that_grows_during_the_read_stays_within_the_budget()
    {
        var path = Put("streamstudio-a.log", string.Concat(Enumerable.Repeat(new string('g', 99) + "\n", 1500)));
        var grown = false;
        string Grow(string? t)
        {
            if (!grown && t!.StartsWith('g'))
            {
                grown = true;
                using var more = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                var bytes = System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(new string('h', 99) + "\n", 5000)));
                more.Write(bytes);
            }

            return t ?? "";
        }

        ProblemReportBuilder.Write(_logs, 14, Now, "h", Grow, _zip, maxTextBytes: 200_000);

        Assert.InRange(UncompressedTotal(), 1, 200_000);
        Assert.DoesNotContain("hhhh", Read("logs/streamstudio-a.log"));
    }

    [Fact]
    public void A_cut_file_adds_whole_lines_only_and_counts_its_note_and_left_out()
    {
        var text = string.Concat(Enumerable.Range(0, 3000).Select(i => $"line {i:D4} " + new string('q', 80) + "\n"));
        Put("streamstudio-a.log", text);
        Put("streamstudio-b.log", text, daysOld: 1);

        ProblemReportBuilder.Write(_logs, 14, Now, "h", Mask, _zip, maxTextBytes: 200_000);

        var body = Read("logs/streamstudio-a.log");
        Assert.StartsWith("(older lines", body);
        Assert.All(body.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1), l => Assert.Matches(@"^line \d{4} q{80}$", l));
        Assert.InRange(UncompressedTotal(), 1, 200_000);
    }

    [Fact]
    public void A_failure_leaves_no_partial_file()
    {
        Put("streamstudio-1.log", "x");
        var bad = Path.Combine(_root, "missing-folder", "report.zip");

        Assert.ThrowsAny<IOException>(() => ProblemReportBuilder.Write(_logs, 14, Now, "h", Mask, bad));

        Assert.False(File.Exists(bad));
        Assert.False(File.Exists(bad + ".part"));
    }
}
