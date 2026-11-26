using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Relay.Native;

namespace StreamStudio.Core.Engine;

/// <summary>How to start the engine host: the exe (inside the OBS runtime's bin\64bit), its folder and arguments.</summary>
internal sealed record EngineLaunch(string ExecutablePath, string WorkingDirectory, IReadOnlyList<string> Arguments);

/// <summary>Starts engine processes (swapped for an in-process fake in tests).</summary>
internal interface IEngineProcessLauncher
{
    IEngineProcess Start(EngineLaunch launch);
}

/// <summary>A started engine process.</summary>
internal interface IEngineProcess : IDisposable
{
    int Id { get; }

    bool HasExited { get; }

    /// <summary>Null while it's running (or when Windows can't say).</summary>
    int? ExitCode { get; }

    Task WaitForExitAsync(CancellationToken cancellationToken);

    /// <summary>The last few lines it printed to its error output (empty when it printed none).</summary>
    string ErrorTail => "";

    /// <summary>Ends it and everything it started (e.g. the browser source's helper processes).</summary>
    void Kill();

    /// <summary>Copies a handle into this process (same access rights); returns its value there.</summary>
    long DuplicateHandleInto(IntPtr handle);

    /// <summary>
    /// Closes a copy <see cref="DuplicateHandleInto"/> made that it was never told about. Best effort: one it can't
    /// close goes when it exits.
    /// </summary>
    void CloseHandleIn(long handle);
}

/// <summary>
/// Starts StreamStudio.Engine.exe with no window and ties it to Stream Studio with a Job Object, so it (and the
/// browser helpers it starts) can never outlive the app, even if the app is killed.
/// </summary>
internal sealed class Win32EngineProcessLauncher(HelperProcesses? helpers = null) : IEngineProcessLauncher, IDisposable
{
    private readonly JobObject _job = new();

    public IEngineProcess Start(EngineLaunch launch)
    {
        var info = new ProcessStartInfo(launch.ExecutablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            ErrorDialog = false,
            WorkingDirectory = launch.WorkingDirectory,
            RedirectStandardError = true,
        };
        foreach (var argument in launch.Arguments)
        {
            info.ArgumentList.Add(argument);
        }

        var process = Process.Start(info) ?? throw new EngineUnavailableException("The video engine couldn't be started.");
        var errors = new ErrorLines();
        process.ErrorDataReceived += (_, line) => errors.Add(line.Data);
        process.BeginErrorReadLine();
        if (helpers is not null)
        {
            helpers.Track(process, "video engine");
        }
        else
        {
            _job.Assign(process);
        }

        return new Win32EngineProcess(process, errors);
    }

    public void Dispose() => _job.Dispose();
}

/// <summary>The last lines a process printed to its error output.</summary>
internal sealed class ErrorLines
{
    private const int MaxLines = 40;
    private const int MaxLineLength = 500;
    private readonly Queue<string> _lines = new();

    public void Add(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        lock (_lines)
        {
            if (_lines.Count == MaxLines)
            {
                _lines.Dequeue();
            }

            _lines.Enqueue(line.Length > MaxLineLength ? line[..MaxLineLength] : line);
        }
    }

    public override string ToString()
    {
        lock (_lines)
        {
            return string.Join(Environment.NewLine, _lines);
        }
    }
}

internal sealed partial class Win32EngineProcess(Process process, ErrorLines? errors = null) : IEngineProcess
{
    public string ErrorTail => errors?.ToString() ?? "";

    private const uint DuplicateCloseSource = 0x00000001;
    private const uint DuplicateSameAccess = 0x00000002;

    public int Id => process.Id;

    public bool HasExited
    {
        get
        {
            try
            {
                return process.HasExited;
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                return true;
            }
        }
    }

    public int? ExitCode
    {
        get
        {
            try
            {
                return process.HasExited ? process.ExitCode : null;
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                return null;
            }
        }
    }

    // Process.WaitForExitAsync also waits for the error pipe to close, and helpers libobs starts (the file muxer) inherit
    // it and outlive the engine, so wait on the process itself.
    public Task WaitForExitAsync(CancellationToken cancellationToken)
    {
        if (process.HasExited)
        {
            return Task.CompletedTask;
        }

        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        process.Exited += (_, _) => exited.TrySetResult();
        process.EnableRaisingEvents = true;
        if (process.HasExited)
        {
            exited.TrySetResult();
        }

        return exited.Task.WaitAsync(cancellationToken);
    }

    public void Kill()
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // Already gone.
        }
    }

    public long DuplicateHandleInto(IntPtr handle)
    {
        if (!DuplicateHandle(GetCurrentProcess(), handle, process.SafeHandle, out var target, 0, false, DuplicateSameAccess))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        return target.ToInt64();
    }

    public void CloseHandleIn(long handle)
    {
        try
        {
            // With no target process, DUPLICATE_CLOSE_SOURCE just closes it there.
            _ = CloseRemoteHandle(process.SafeHandle, new IntPtr(handle), IntPtr.Zero, IntPtr.Zero, 0, false, DuplicateCloseSource);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or ObjectDisposedException)
        {
            // Already gone, and its handles with it.
        }
    }

    public void Dispose() => process.Dispose();

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetCurrentProcess();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DuplicateHandle(
        IntPtr sourceProcess,
        IntPtr sourceHandle,
        SafeProcessHandle targetProcess,
        out IntPtr targetHandle,
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint options);

    [LibraryImport("kernel32.dll", EntryPoint = "DuplicateHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseRemoteHandle(
        SafeProcessHandle sourceProcess,
        IntPtr sourceHandle,
        IntPtr targetProcess,
        IntPtr targetHandle,
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint options);
}
