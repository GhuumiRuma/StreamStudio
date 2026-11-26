using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Security;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Logging;

public sealed class CrashReportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-crash-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly AppPaths _paths;

    public CrashReportTests()
    {
        _paths = new AppPaths(Path.Combine(_root, "roaming"), Path.Combine(_root, "local"));
        _paths.EnsureCreated();
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private CrashReportWriter Writer(ISecretMasker? masker = null, ILogHistory? history = null, Func<CrashReportOptions>? options = null) =>
        new(_paths, masker ?? new SecretMasker(), history, _time, options);

    [Fact]
    public void A_report_holds_the_masked_error_and_the_recent_log_lines()
    {
        var history = new Lines(["first line", "secret-value-1234 in a line"]);
        var masker = new SecretMasker();
        masker.Register("secret-value-1234");
        var writer = Writer(masker, history);
        writer.SetContext("Video engine", "built in");

        var path = writer.Write("window", new InvalidOperationException("went wrong"));

        Assert.NotNull(path);
        var text = File.ReadAllText(path);
        Assert.Contains("went wrong", text);
        Assert.Contains("first line", text);
        Assert.Contains("Video engine: built in", text);
        Assert.DoesNotContain("secret-value-1234", text);
        Assert.Contains(Path.Combine("logs", "crashes"), path);
    }

    [Fact]
    public void Writing_a_report_never_throws_even_when_the_masker_does()
    {
        var writer = Writer(new ThrowingMasker());

        var path = writer.Write(CrashReportWriter.FatalSource, new InvalidOperationException("x"));

        Assert.Null(path);
        // The guard is released, so the next report still works.
        var again = Writer().Write("window", null);
        Assert.NotNull(again);
    }

    [Fact]
    public void Writing_a_report_never_throws_when_the_error_cannot_describe_itself()
    {
        var path = Writer().Write("window", new BadMessage());

        Assert.Null(path);
    }

    [Fact]
    public void Reports_that_are_not_fatal_are_limited_but_fatal_ones_never_are()
    {
        var writer = Writer();

        Assert.NotNull(writer.Write("window", new InvalidOperationException("a")));
        Assert.Null(writer.Write("window", new InvalidOperationException("b")));
        Assert.Null(writer.Write("background task", new InvalidOperationException("c")));
        Assert.NotNull(writer.Write(CrashReportWriter.FatalSource, new InvalidOperationException("d")));

        _time.Advance(CrashReportWriter.QuietGap + TimeSpan.FromSeconds(1));
        Assert.NotNull(writer.Write("window", new InvalidOperationException("e")));
    }

    [Fact]
    public void Nothing_is_written_when_reports_are_switched_off()
    {
        var writer = Writer(options: () => new CrashReportOptions(Keep: false));

        Assert.Null(writer.Write(CrashReportWriter.FatalSource, new InvalidOperationException("x")));
        Assert.Empty(writer.List());
    }

    [Fact]
    public void Attaching_adds_the_log_lines_and_follows_the_saved_limits()
    {
        var writer = CrashReportWriter.CreateStandalone(_paths);
        writer.Attach(new SecretMasker(), new Lines(["a line from the log"]), () => new CrashReportOptions(Keep: true, KeepDays: 14, KeepFiles: 1));

        var first = writer.Write(CrashReportWriter.FatalSource, null);
        File.SetLastWriteTimeUtc(first!, _time.GetUtcNow().UtcDateTime.AddMinutes(-5));
        writer.Write(CrashReportWriter.FatalSource, null);

        Assert.Contains("a line from the log", File.ReadAllText(writer.Latest()!.Path));
        Assert.Single(writer.List());
    }

    [Fact]
    public void The_marker_says_the_last_run_ended_badly_only_when_it_was_left_behind()
    {
        var first = new SessionMarker(_paths, _time);
        first.Begin();
        Assert.False(first.PreviousRunEndedUnexpectedly);

        var second = new SessionMarker(_paths, _time);
        second.Begin();
        Assert.True(second.PreviousRunEndedUnexpectedly);
        second.End();
        second.End();

        var third = new SessionMarker(_paths, _time);
        third.Begin();
        Assert.False(third.PreviousRunEndedUnexpectedly);
        third.End();
    }

    private sealed class Lines(IReadOnlyList<string> lines) : ILogHistory
    {
        public string LogDirectory => "";

        public IReadOnlyList<string> Recent(int maxLines = 500) => lines;
    }

    private sealed class ThrowingMasker : ISecretMasker
    {
        public string Mask(string? text) => throw new InvalidCastException("masker broke");

        public void Register(string? secret) { }
    }

    private sealed class BadMessage : Exception
    {
        public override string Message => throw new InvalidOperationException("no message");

        public override string? StackTrace => throw new InvalidOperationException("no stack");
    }

    [Fact]
    public void Asking_for_the_reports_folder_creates_it()
    {
        var writer = CrashReportWriter.CreateStandalone(_paths);
        Assert.False(Directory.Exists(Path.Combine(_paths.LogsDir, "crashes")));
        Assert.True(Directory.Exists(writer.Directory));
    }
}
