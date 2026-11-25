using System.Diagnostics;
using StreamStudio.Core.Processes;

namespace StreamStudio.Core.Tools;

internal sealed record ToolProcessResult(int ExitCode, string Output);

internal interface IToolProcessRunner
{
    Task<ToolProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>Runs a tool's quick check (for example ffmpeg -version); the tool is tied to Stream Studio while it runs.</summary>
internal sealed class ProcessToolRunner(HelperProcesses? helpers = null) : IToolProcessRunner
{
    public async Task<ToolProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        var psi = new ProcessStartInfo(fileName) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in arguments) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Couldn't start the tool.");
        helpers?.Track(process, "tool check");
        var outputTask = process.StandardOutput.ReadToEndAsync(cts.Token);
        var errorTask = process.StandardError.ReadToEndAsync(cts.Token);
        try
        {
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        return new ToolProcessResult(process.ExitCode, await outputTask.ConfigureAwait(false) + await errorTask.ConfigureAwait(false));
    }
}
