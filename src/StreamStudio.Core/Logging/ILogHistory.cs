namespace StreamStudio.Core.Logging;

/// <summary>Recent masked log lines kept in memory, for "Copy diagnostics" and the log viewer.</summary>
public interface ILogHistory
{
    IReadOnlyList<string> Recent(int maxLines = 500);

    /// <summary>Folder with the rolling log files (masked).</summary>
    string LogDirectory { get; }
}
