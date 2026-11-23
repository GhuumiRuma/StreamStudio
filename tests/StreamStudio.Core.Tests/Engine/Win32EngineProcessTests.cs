using System.Diagnostics;
using StreamStudio.Core.Engine;

namespace StreamStudio.Core.Tests.Engine;

public sealed class Win32EngineProcessTests
{
    [Fact]
    public async Task The_exit_is_seen_even_while_a_helper_it_started_still_holds_the_error_pipe()
    {
        // The batch file starts a helper that inherits stderr and outlives it, like the file muxer libobs starts.
        var dir = Path.Combine(Path.GetTempPath(), "ss-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var script = Path.Combine(dir, "engine.cmd");
        File.WriteAllText(script, "@echo off\r\nstart \"\" /b ping -n 8 127.0.0.1 >nul\r\nexit /b 7\r\n");
        using var launcher = new Win32EngineProcessLauncher();
        var started = Stopwatch.StartNew();
        using var process = launcher.Start(new EngineLaunch(Environment.GetEnvironmentVariable("ComSpec")!, Path.GetTempPath(), ["/c", script]));
        try
        {
            await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(process.HasExited);
            Assert.Equal(7, process.ExitCode);
            Assert.True(started.Elapsed < TimeSpan.FromSeconds(6));
        }
        finally
        {
            process.Kill();
            // The helper outlives the script but runs from the temp folder, so it does not keep this folder open.
            Directory.Delete(dir, true);
        }
    }
}
