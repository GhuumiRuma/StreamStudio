using System.Diagnostics;

namespace StreamStudio.Core.Relay;

internal interface IProcessLauncher
{
    IChildProcess Start(string fileName, IEnumerable<string> arguments, string workingDirectory);
}

internal interface IChildProcess : IDisposable
{
    int Id { get; }
    int ExitCode { get; }
    bool HasExited { get; }
    StreamReader StandardOutput { get; }
    StreamReader StandardError { get; }
    StreamWriter StandardInput { get; }
    Process? InnerProcess { get; }
    Task WaitForExitAsync(CancellationToken cancellationToken);
    void Kill(bool entireProcessTree);
}

internal sealed class ProcessLauncher : IProcessLauncher
{
    public IChildProcess Start(string fileName, IEnumerable<string> arguments, string workingDirectory)
    {
        Directory.CreateDirectory(workingDirectory);
        var start = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            RedirectStandardInput = true,
            WorkingDirectory = workingDirectory,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        process.Start();
        return new ProcessChild(process);
    }

    private sealed class ProcessChild(Process process) : IChildProcess
    {
        public int Id => process.Id;
        public int ExitCode => process.ExitCode;
        public bool HasExited => process.HasExited;
        public StreamReader StandardOutput => process.StandardOutput;
        public StreamReader StandardError => process.StandardError;
        public StreamWriter StandardInput => process.StandardInput;
        public Process? InnerProcess => process;
        public Task WaitForExitAsync(CancellationToken cancellationToken) => process.WaitForExitAsync(cancellationToken);
        public void Kill(bool entireProcessTree) => process.Kill(entireProcessTree);
        public void Dispose() => process.Dispose();
    }
}
