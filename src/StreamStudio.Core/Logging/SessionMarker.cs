using System.Globalization;
using System.Text;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Logging;

/// <summary>
/// A small file that exists only while Stream Studio is running. If it is still there at the next start, the last run
/// did not end cleanly (a crash, Task Manager, a power cut).
/// </summary>
public sealed class SessionMarker
{
    private readonly string _path;
    private readonly TimeProvider _time;

    public SessionMarker(AppPaths paths, TimeProvider? time = null)
    {
        _path = Path.Combine(paths.LocalRoot, "session.marker");
        _time = time ?? TimeProvider.System;
    }

    /// <summary>True when the run before this one did not end cleanly. Set by <see cref="Begin"/>.</summary>
    public bool PreviousRunEndedUnexpectedly { get; private set; }

    /// <summary>When that run started, if the marker said.</summary>
    public DateTimeOffset? PreviousRunStartedAt { get; private set; }

    public void Begin()
    {
        try
        {
            if (File.Exists(_path))
            {
                PreviousRunEndedUnexpectedly = true;
                PreviousRunStartedAt = DateTimeOffset.TryParse(File.ReadAllText(_path).Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : null;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, _time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture), new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Without the marker the next start can't tell; that is better than failing to start.
        }
    }

    /// <summary>Call on every clean way out. Safe to call more than once.</summary>
    public void End()
    {
        try
        {
            File.Delete(_path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left behind, so the next start offers the report. Nothing else to do.
        }
    }
}
