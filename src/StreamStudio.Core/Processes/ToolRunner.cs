using StreamStudio.Core.Relay;

namespace StreamStudio.Core.Processes;

/// <summary>What happens to a helper program when waiting for it is cancelled or runs out of time.</summary>
internal enum ToolCancel
{
    /// <summary>It's ended (a failure to end it is ignored) and let go straight away, without waiting for it or its output.</summary>
    Abandon,

    /// <summary>It's ended and waited for. A failure to end it reaches the caller.</summary>
    WaitForExit,

    /// <summary>It's ended and waited for, and so is the rest of its output. A failure to end it reaches the caller.</summary>
    WaitForOutput,
}

/// <summary>One run of a helper program (FFmpeg, FFprobe, MediaMTX) that Stream Studio waits for.</summary>
/// <param name="Program">The program's path.</param>
internal sealed record ToolRun(string Program, IEnumerable<string> Arguments)
{
    /// <summary>
    /// The folder it runs in, made when it's missing; its input is a pipe. Null runs it in the folder Stream Studio runs
    /// in, with no input.
    /// </summary>
    public string? Folder { get; init; }

    /// <summary>Its name in the list of helper programs that close with Stream Studio; null leaves it off the list.</summary>
    public string? TrackAs { get; init; }

    /// <summary>How long it may run; null waits as long as the caller does.</summary>
    public TimeSpan? Timeout { get; init; }

    public ToolCancel OnCancel { get; init; } = ToolCancel.WaitForExit;
}

/// <param name="Output">Everything it wrote to its output.</param>
/// <param name="Errors">Everything it wrote to its error output.</param>
internal sealed record ToolRunResult(int ExitCode, string Output, string Errors);

/// <summary>Runs a helper program and waits for it to end.</summary>
internal interface IToolRunner
{
    /// <summary>
    /// Starts <paramref name="run"/> and waits for it to end and for all of its output. When cancelled or out of time it
    /// does what <see cref="ToolRun.OnCancel"/> says and throws <see cref="OperationCanceledException"/>. A program that
    /// ends with an error code isn't an exception here: the caller decides what that means.
    /// </summary>
    Task<ToolRunResult> RunAsync(ToolRun run, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IToolRunner"/>
internal sealed class ToolRunner(HelperProcesses? helpers = null, IProcessLauncher? launcher = null) : IToolRunner
{
    private readonly IProcessLauncher _launcher = launcher ?? new ProcessLauncher();

    public async Task<ToolRunResult> RunAsync(ToolRun run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        // Only a run with a time limit gets a token of its own, so a cancel from the caller keeps the caller's token.
        using var limit = run.Timeout is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (run.Timeout is { } timeout) limit!.CancelAfter(timeout);
        var token = limit?.Token ?? cancellationToken;

        using var process = run.Folder is { } folder
            ? _launcher.Start(run.Program, run.Arguments, folder)
            : ProcessLauncher.StartInPlace(run.Program, run.Arguments);
        if (run.TrackAs is { } name && process.InnerProcess is { } inner) helpers?.Track(inner, name);

        // Output that's abandoned with the program stops being read with it; otherwise it's read to the end.
        var readToken = run.OnCancel == ToolCancel.Abandon ? token : CancellationToken.None;
        var output = process.StandardOutput.ReadToEndAsync(readToken);
        var errors = process.StandardError.ReadToEndAsync(readToken);
        try
        {
            await process.WaitForExitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await EndAsync(process, run.OnCancel, output, errors).ConfigureAwait(false);
            throw;
        }

        return new ToolRunResult(process.ExitCode, await output.ConfigureAwait(false), await errors.ConfigureAwait(false));
    }

    private static async Task EndAsync(IChildProcess process, ToolCancel onCancel, Task<string> output, Task<string> errors)
    {
        if (onCancel == ToolCancel.Abandon)
        {
            ProcessKill.TryKillTree(process, static _ => true);
            return;
        }

        if (!process.HasExited) process.Kill(entireProcessTree: true);
        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        if (onCancel == ToolCancel.WaitForOutput) await Task.WhenAll(output, errors).ConfigureAwait(false);
    }
}
