using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Security;
using StreamStudio.Core.Storage;
using System.Diagnostics;
using System.Globalization;

namespace StreamStudio.Core.Tests.Logging;

public sealed class LoggingTests
{
    [Fact]
    public async Task LoggerWritesMaskedHistoryAndFiles()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-runs", "ss-log-unit-" + Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        var services = new ServiceCollection();
        services.AddStreamStudioMasking();
        services.AddLogging(builder => builder.AddStreamStudioLogging(paths));
        var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<ISecretRegistry>();
        registry.Register("live_123456789_FAKEFAKEFAKE");
        var logger = provider.GetRequiredService<ILogger<LoggingTests>>();
        logger.LogInformation("Starting with key {Key}", "live_123456789_FAKEFAKEFAKE");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        var history = provider.GetRequiredService<ILogHistory>();
        Assert.DoesNotContain("live_123456789_FAKEFAKEFAKE", string.Join('\n', history.Recent(10)));
        await provider.DisposeAsync();
        var fileText = string.Join('\n', Directory.EnumerateFiles(paths.LogsDir, "*.log").Select(File.ReadAllText));
        Assert.DoesNotContain("live_123456789_FAKEFAKEFAKE", fileText);
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task StartingKeepsEveryLogTheLongestChoiceKeepsAndApplyTrimsAppAndEngineLogsToTheChoice()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-runs", "ss-log-keep-" + Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        paths.EnsureCreated();
        string Make(string name, int daysOld)
        {
            var file = Path.Combine(paths.LogsDir, name);
            File.WriteAllText(file, "x");
            File.SetLastWriteTime(file, DateTime.Now.AddDays(-daysOld));
            return file;
        }

        var app20 = Make("streamstudio-20200101.log", 20);
        var engine20 = Make("engine-20200101.log", 20);
        var app40 = Make("streamstudio-20190101.log", 40);
        await using (var provider = BuildProvider(paths))
        {
            var retention = provider.GetRequiredService<ILogRetention>();
            Assert.True(File.Exists(app20) && File.Exists(engine20));
            Assert.False(File.Exists(app40));
            retention.Apply(14);
            Assert.False(File.Exists(app20));
            Assert.False(File.Exists(engine20));
        }

        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task DebugLinesAreWrittenOnlyWhileExtraDetailIsOn()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-runs", "ss-log-detail-" + Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        await using (var provider = BuildProvider(paths))
        {
            var log = provider.GetRequiredService<ILogger<LoggingTests>>();
            log.LogDebug("quiet-line");
            provider.GetRequiredService<ILogRetention>().Detailed = true;
            log.LogDebug("detail-line");
        }

        var text = string.Concat(Directory.GetFiles(paths.LogsDir, "streamstudio-*.log").Select(File.ReadAllText));
        Assert.DoesNotContain("quiet-line", text, StringComparison.Ordinal);
        Assert.Contains("detail-line", text, StringComparison.Ordinal);
        Directory.Delete(root, recursive: true);
    }
    [Fact]
    public async Task RollsAtSizeLimit_CreatesDash1Dash2()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-runs", "ss-log-roll-" + Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        paths.EnsureCreated();
        var date = DateTimeOffset.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        await File.WriteAllBytesAsync(Path.Combine(paths.LogsDir, $"streamstudio-{date}.log"), new byte[10 * 1024 * 1024], TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(Path.Combine(paths.LogsDir, $"streamstudio-{date}-1.log"), new byte[10 * 1024 * 1024], TestContext.Current.CancellationToken);
        await using var provider = BuildProvider(paths);

        provider.GetRequiredService<ILogger<LoggingTests>>().LogInformation("rolled");
        await provider.DisposeAsync();

        Assert.True(File.Exists(Path.Combine(paths.LogsDir, $"streamstudio-{date}-2.log")));
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task A_file_that_fills_up_while_logging_continues_in_the_next_file()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-runs", "ss-log-fill-" + Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        paths.EnsureCreated();
        var date = DateTimeOffset.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var first = Path.Combine(paths.LogsDir, $"streamstudio-{date}.log");
        await File.WriteAllBytesAsync(first, new byte[(10 * 1024 * 1024) - 100], TestContext.Current.CancellationToken);
        await using var provider = BuildProvider(paths);
        var logger = provider.GetRequiredService<ILogger<LoggingTests>>();

        logger.LogInformation("fills the first file {Padding}", new string('x', 200));
        logger.LogInformation("starts the next file");
        await provider.DisposeAsync();

        Assert.Contains("fills the first file", File.ReadAllText(first));
        Assert.DoesNotContain("starts the next file", File.ReadAllText(first));
        Assert.Contains("starts the next file", File.ReadAllText(Path.Combine(paths.LogsDir, $"streamstudio-{date}-1.log")));
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task RetentionDeletesFilesOlderThanTheLongestChoice()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-runs", "ss-log-retention-" + Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        paths.EnsureCreated();
        var old = Path.Combine(paths.LogsDir, "streamstudio-20000101.log");
        await File.WriteAllTextAsync(old, "old", TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-31));

        await using var provider = BuildProvider(paths);
        _ = provider.GetRequiredService<ILogger<LoggingTests>>();
        await provider.DisposeAsync();

        Assert.False(File.Exists(old));
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task SlowDiskNeverBlocksCallers()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-runs", "ss-log-slow-" + Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        await using var provider = BuildProvider(paths);
        var logger = provider.GetRequiredService<ILogger<LoggingTests>>();

        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 10_000; i++)
        {
            logger.LogInformation("line {Index}", i);
        }

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2));
        await provider.DisposeAsync();
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task Disposing_the_file_logger_again_is_harmless_and_keeps_every_line()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-runs", "ss-log-twice-" + Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        await using var provider = BuildProvider(paths);
        var logger = provider.GetRequiredService<ILogger<LoggingTests>>();
        for (var i = 0; i < 2_000; i++)
        {
            logger.LogInformation("twice-line {Index}", i);
        }

        var file = provider.GetServices<ILoggerProvider>().OfType<MaskedFileLoggerProvider>().Single();
        Parallel.For(0, 4, _ => file.Dispose());
        file.Dispose();

        var text = string.Concat(Directory.GetFiles(paths.LogsDir, "streamstudio-*.log").Select(File.ReadAllText));
        Assert.Contains("twice-line 1999", text, StringComparison.Ordinal);
        await provider.DisposeAsync();
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task FileAndHistoryLinesAreMasked()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-runs", "ss-log-mask-" + Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        await using var provider = BuildProvider(paths);
        provider.GetRequiredService<ISecretRegistry>().Register("stream-123?sign=fake");
        provider.GetRequiredService<ILogger<LoggingTests>>().LogWarning("secret stream-123?sign=fake token=abc123");

        var history = string.Join('\n', provider.GetRequiredService<ILogHistory>().Recent(10));
        await provider.DisposeAsync();
        var files = string.Join('\n', Directory.EnumerateFiles(paths.LogsDir, "*.log").Select(File.ReadAllText));

        Assert.DoesNotContain("stream-123?sign=fake", history);
        Assert.DoesNotContain("stream-123?sign=fake", files);
        Assert.DoesNotContain("abc123", files);
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task FlushWaitsUntilEveryEarlierLineIsInTheFileAndLaterLinesNeverOverwriteIt()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-runs", "ss-log-flush-" + Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        var provider = BuildProvider(paths);
        var logger = provider.GetRequiredService<ILogger<LoggingTests>>();
        for (var i = 0; i < 2_000; i++)
        {
            logger.LogInformation("line {Index}", i);
        }

        logger.LogInformation("Shutdown cleanup completed");
        Assert.True(await provider.GetRequiredService<ILogFlushService>().FlushAsync(TimeSpan.FromSeconds(10)));

        var flushed = ReadLogs(paths);
        Assert.Contains("line 1999", flushed);
        Assert.Contains("Shutdown cleanup completed", flushed);

        logger.LogInformation("a late line");
        // Flush first: Dispose deliberately gives the writer only 500 ms, and this test is about order, not that cap.
        Assert.True(await provider.GetRequiredService<ILogFlushService>().FlushAsync(TimeSpan.FromSeconds(10)));
        await provider.DisposeAsync();
        var final = ReadLogs(paths);
        Assert.Contains("Shutdown cleanup completed", final);
        Assert.Contains("a late line", final);
        Assert.True(final.IndexOf("Shutdown cleanup completed", StringComparison.Ordinal) < final.IndexOf("a late line", StringComparison.Ordinal));
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task FlushWithNothingLoggedReturnsAtOnce()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-runs", "ss-log-flush-empty-" + Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        await using (var provider = BuildProvider(paths))
        {
            var sw = Stopwatch.StartNew();
            Assert.True(await provider.GetRequiredService<ILogFlushService>().FlushAsync(TimeSpan.FromSeconds(5)));
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1));
        }

        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void HistoryKeepsLast1000()
    {
        var history = new LogHistory("logs");

        for (var i = 0; i < 1_050; i++)
        {
            history.Add("line " + i.ToString(CultureInfo.InvariantCulture));
        }

        var recent = history.Recent(2_000);
        Assert.Equal(1_000, recent.Count);
        Assert.Equal("line 50", recent[0]);
        Assert.Equal("line 1049", recent[^1]);
    }

    private static ServiceProvider BuildProvider(AppPaths paths)
    {
        var services = new ServiceCollection();
        services.AddStreamStudioMasking();
        services.AddLogging(builder => builder.AddStreamStudioLogging(paths));
        return services.BuildServiceProvider();
    }

    // The logger keeps its file open (sharing it for reading and writing), so read it the same way.
    private static string ReadLogs(AppPaths paths) => string.Join('\n', Directory.EnumerateFiles(paths.LogsDir, "*.log").Order(StringComparer.Ordinal).Select(file =>
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }));
}
