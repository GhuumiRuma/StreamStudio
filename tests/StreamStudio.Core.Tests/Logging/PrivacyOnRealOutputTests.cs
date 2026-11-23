using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Security;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Logging;

/// <summary>Real log files and a real report, read back from disk: a key she registered never appears in either.</summary>
public sealed class PrivacyOnRealOutputTests
{
    private const string Key = "live_987654321_FAKEKEYFORTESTS";

    [Fact]
    public async Task LogFilesAndReportsKeepKeysOut()
    {
        var root = Path.Combine(Path.GetTempPath(), "ss-privacy", Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        paths.EnsureCreated();
        var crashes = CrashReportWriter.CreateStandalone(paths);
        var services = new ServiceCollection();
        services.AddStreamStudioMasking();
        services.AddLogging(builder => builder.AddStreamStudioLogging(paths));
        var provider = services.BuildServiceProvider();
        try
        {
            provider.GetRequiredService<ISecretRegistry>().Register(Key);
            crashes.Attach(provider.GetRequiredService<ISecretMasker>(), provider.GetRequiredService<ILogHistory>(), () => CrashReportOptions.Default);
            var logger = provider.GetRequiredService<ILogger<PrivacyOnRealOutputTests>>();
            logger.LogInformation("Connecting with {Key}", Key);
            logger.LogError(new InvalidOperationException("Rejected " + Key), "Failed using {Key}", Key);
            var script = new ScriptProblemLog(logger);
            script.TryLog("{\"kind\":\"error\",\"message\":\"bad " + Key + " at https://example.test/?k=" + Key + "\",\"file\":\"https://example.test/app.js?k=" + Key + "\",\"line\":1,\"column\":1}");

            var reportPath = crashes.Write("window", new InvalidOperationException("Rejected " + Key));
            await provider.DisposeAsync();

            Assert.NotNull(reportPath);
            var logs = string.Join('\n', Directory.EnumerateFiles(paths.LogsDir, "*.log").Select(File.ReadAllText));
            Assert.Contains("Connecting", logs, StringComparison.Ordinal);
            Assert.DoesNotContain(Key, logs, StringComparison.Ordinal);
            var report = File.ReadAllText(reportPath);
            Assert.DoesNotContain(Key, report, StringComparison.Ordinal);
            Assert.DoesNotContain("example.test", logs + report, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
