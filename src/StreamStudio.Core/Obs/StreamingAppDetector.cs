using System.Diagnostics;
using StreamStudio.Core.Processes;

namespace StreamStudio.Core.Obs;

public enum StreamingAppKind { ObsStudio, Streamlabs }

public sealed record StreamingAppStatus(bool ObsStudioOpen, bool StreamlabsOpen)
{
    public bool Any => ObsStudioOpen || StreamlabsOpen;
}

public interface IStreamingAppDetector
{
    StreamingAppStatus Detect();
}

public interface IProcessSnapshotProvider
{
    IReadOnlyList<ProcessSnapshot> Processes();
}

public sealed record ProcessSnapshot(string Name, string? Path);

/// <summary>
/// Whether OBS Studio or Streamlabs is open. Go Live and Studio ask while they draw (Go Live about once a second), so a
/// look at the running programs counts for <see cref="Fresh"/> before the next one is taken.
/// </summary>
public sealed class StreamingAppDetector(IProcessSnapshotProvider processes, TimeProvider? time = null) : IStreamingAppDetector
{
    /// <summary>How long one look counts for: opening or closing OBS or Streamlabs shows within this.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(3);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private StreamingAppStatus? _last;
    private long _lastAt;

    public StreamingAppStatus Detect()
    {
        lock (_gate)
        {
            if (_last is { } last && _time.GetElapsedTime(_lastAt) < Fresh)
            {
                return last;
            }

            var obs = false;
            var streamlabs = false;
            foreach (var process in processes.Processes())
            {
                var kind = Classify(process.Name, process.Path);
                obs |= kind == StreamingAppKind.ObsStudio;
                streamlabs |= kind == StreamingAppKind.Streamlabs;
            }

            _last = new StreamingAppStatus(obs, streamlabs);
            _lastAt = _time.GetTimestamp();
            return _last;
        }
    }

    /// <summary>Only OBS's own program is told apart by its folder: Streamlabs runs a copy of it too.</summary>
    public static bool NeedsPath(string? processName)
    {
        var name = System.IO.Path.GetFileName(processName ?? string.Empty);
        return name.Equals("obs64.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("obs32.exe", StringComparison.OrdinalIgnoreCase);
    }

    public static StreamingAppKind? Classify(string? processName, string? path)
    {
        var name = System.IO.Path.GetFileName(processName ?? string.Empty);
        if (name.Equals("StreamStudio.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("StreamStudio.Engine.exe", StringComparison.OrdinalIgnoreCase)) return null;
        if (name.Equals("Streamlabs Desktop.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("Streamlabs OBS.exe", StringComparison.OrdinalIgnoreCase)) return StreamingAppKind.Streamlabs;
        if (name.Equals("obs64.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("obs32.exe", StringComparison.OrdinalIgnoreCase))
        {
            return (path ?? string.Empty).Contains("Streamlabs Desktop", StringComparison.OrdinalIgnoreCase)
                || (path ?? string.Empty).Contains("obs-studio-node", StringComparison.OrdinalIgnoreCase)
                ? StreamingAppKind.Streamlabs
                : StreamingAppKind.ObsStudio;
        }

        return null;
    }
}

internal sealed class Win32ProcessSnapshotProvider : IProcessSnapshotProvider
{
    /// <summary>
    /// Every program's name comes with the list Windows gives, without opening any of them. Only a program that could
    /// be OBS or Streamlabs is looked at more closely, and OBS's folder is read with one quick call. Reading every
    /// program's modules instead took most of a second whenever one program was stuck starting (Windows answers
    /// "try again" and .NET retries 50 times), and that ran on the window's thread every time Go Live was drawn.
    /// </summary>
    public IReadOnlyList<ProcessSnapshot> Processes()
    {
        var all = Process.GetProcesses();
        var result = new List<ProcessSnapshot>(all.Length);
        foreach (var process in all)
        {
            using (process)
            {
                var name = process.ProcessName + ".exe";
                string? path = null;
                if (StreamingAppDetector.Classify(name, null) is not null)
                {
                    // One that has ended has no threads, even while Windows still lists it (another program holding it open).
                    if (HasEnded(process))
                    {
                        continue;
                    }

                    if (StreamingAppDetector.NeedsPath(name))
                    {
                        path = Win32ProcessInspector.Instance.Identify(process.Id)?.ExecutablePath;
                    }
                }

                result.Add(new ProcessSnapshot(name, path));
            }
        }

        return result;
    }

    private static bool HasEnded(Process process)
    {
        try
        {
            return process.Threads.Count == 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return false;
        }
    }
}
