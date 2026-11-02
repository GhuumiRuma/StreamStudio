using System.Diagnostics;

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

public sealed class StreamingAppDetector(IProcessSnapshotProvider processes) : IStreamingAppDetector
{
    public StreamingAppStatus Detect()
    {
        var obs = false;
        var streamlabs = false;
        foreach (var process in processes.Processes())
        {
            var kind = Classify(process.Name, process.Path);
            obs |= kind == StreamingAppKind.ObsStudio;
            streamlabs |= kind == StreamingAppKind.Streamlabs;
        }

        return new StreamingAppStatus(obs, streamlabs);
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
    public IReadOnlyList<ProcessSnapshot> Processes()
    {
        var result = new List<ProcessSnapshot>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                string? path = null;
                try { path = process.MainModule?.FileName; }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
                result.Add(new ProcessSnapshot(process.ProcessName + ".exe", path));
            }
        }

        return result;
    }
}
