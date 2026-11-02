using System.Globalization;

namespace StreamStudio.Engine.Hosting;

/// <summary>
/// The engine's command line. The app starts it as
/// <c>StreamStudio.Engine.exe --ss-pipe=NAME --ss-parent=PID --ss-data=DIR --ss-logs=DIR</c>; the other switches
/// are for checks and tests.
/// </summary>
internal sealed record EngineArguments
{
    public const string PipePrefix = "--ss-pipe=";
    public const string ParentPrefix = "--ss-parent=";
    public const string DataPrefix = "--ss-data=";
    public const string LogsPrefix = "--ss-logs=";
    public const string SpikePrefix = "--ss-spike=";
    public const string TestWindowPrefix = "--ss-testwindow=";
    public const string TestWindowAtPrefix = "--ss-testwindow-at=";
    public const string VerboseSwitch = "--ss-verbose";

    /// <summary>The named pipe to serve (the app creates the name; see M1).</summary>
    public string? PipeName { get; init; }

    /// <summary>The app's process id; the engine exits when that process does.</summary>
    public int ParentProcessId { get; init; }

    /// <summary>Where the engine keeps its own files (plugin settings, the browser cache).</summary>
    public string? DataDirectory { get; init; }

    /// <summary>Stream Studio's log folder.</summary>
    public string? LogsDirectory { get; init; }

    /// <summary>Runs the feasibility check described by this JSON file instead of serving the app.</summary>
    public string? SpikeConfigFile { get; init; }

    /// <summary>Shows only the window-capture test window with this title (feasibility check).</summary>
    public string? TestWindowTitle { get; init; }

    /// <summary>A point ("x,y", physical pixels) on the screen the test window should use; the main screen if null.</summary>
    public (int X, int Y)? TestWindowAt { get; init; }

    /// <summary>Also log libobs debug lines.</summary>
    public bool Verbose { get; init; }

    public static bool TryParse(IReadOnlyList<string> args, out EngineArguments result, out string? error)
    {
        result = new EngineArguments();
        error = null;
        foreach (var arg in args)
        {
            if (TryValue(arg, PipePrefix, out var value))
            {
                result = result with { PipeName = value };
            }
            else if (TryValue(arg, ParentPrefix, out value))
            {
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid <= 0)
                {
                    error = $"Not a process id: {value}";
                    return false;
                }

                result = result with { ParentProcessId = pid };
            }
            else if (TryValue(arg, DataPrefix, out value))
            {
                result = result with { DataDirectory = value };
            }
            else if (TryValue(arg, LogsPrefix, out value))
            {
                result = result with { LogsDirectory = value };
            }
            else if (TryValue(arg, SpikePrefix, out value))
            {
                result = result with { SpikeConfigFile = value };
            }
            else if (TryValue(arg, TestWindowPrefix, out value))
            {
                result = result with { TestWindowTitle = value };
            }
            else if (TryValue(arg, TestWindowAtPrefix, out value))
            {
                var parts = value.Split(',');
                if (parts.Length != 2
                    || !int.TryParse(parts[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var x)
                    || !int.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var y))
                {
                    error = $"Not a point (x,y): {value}";
                    return false;
                }

                result = result with { TestWindowAt = (x, y) };
            }
            else if (string.Equals(arg, VerboseSwitch, StringComparison.Ordinal))
            {
                result = result with { Verbose = true };
            }
            else
            {
                error = $"Unknown argument: {arg}";
                return false;
            }
        }

        if (result.TestWindowTitle is not null)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(result.DataDirectory) || string.IsNullOrWhiteSpace(result.LogsDirectory))
        {
            error = "--ss-data and --ss-logs are required.";
            return false;
        }

        if (result.SpikeConfigFile is null && (string.IsNullOrWhiteSpace(result.PipeName) || result.ParentProcessId == 0))
        {
            error = "--ss-pipe and --ss-parent are required.";
            return false;
        }

        return true;
    }

    private static bool TryValue(string arg, string prefix, out string value)
    {
        if (arg.StartsWith(prefix, StringComparison.Ordinal) && arg.Length > prefix.Length)
        {
            value = arg[prefix.Length..].Trim('"');
            return true;
        }

        value = string.Empty;
        return false;
    }
}
