using System.Diagnostics;
using System.Globalization;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Spike;

/// <param name="Live">The owner is streaming: Stream Studio's relay (its FFmpeg) is running, or her OBS is running and the graphics card is encoding.</param>
/// <param name="EncoderSessions">NVENC sessions open on the graphics card, or null if nvidia-smi couldn't tell.</param>
internal sealed record LiveState(bool Live, int? EncoderSessions, string Reason)
{
    /// <summary>Safe to start an NVENC encode of our own: not live and nobody else is using NVENC.</summary>
    public bool NvencFree => !Live && EncoderSessions == 0;
}

/// <summary>
/// Spike only: makes sure the owner isn't live before the check streams (it may run on the PC the owner streams from). Same rules
/// as the development live check, but stricter: an FFmpeg whose path can't be read counts as hers.
/// </summary>
internal static class LiveGuard
{
    private const string ObsPath = @"C:\Program Files\obs-studio\bin\64bit\obs64.exe";
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    /// <param name="ownNvencSessions">NVENC sessions this engine has open itself (while it streams with NVENC), not counted as hers.</param>
    public static LiveState Check(int ownNvencSessions = 0)
    {
        var studioFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StreamStudio") + Path.DirectorySeparatorChar;
        var relayRunning = AnyProcess("ffmpeg", path => path is null || path.StartsWith(studioFolder, StringComparison.OrdinalIgnoreCase));
        var obsRunning = AnyProcess("obs64", path => string.Equals(path, ObsPath, StringComparison.OrdinalIgnoreCase));
        var sessions = ReadEncoderSessions() is { } total ? Math.Max(0, total - ownNvencSessions) : (int?)null;

        if (relayRunning)
        {
            return new LiveState(true, sessions, "Stream Studio's relay is running.");
        }

        if (obsRunning && sessions is not 0)
        {
            return new LiveState(true, sessions, sessions is null
                ? "OBS is running and the graphics card's encoder use couldn't be read."
                : "OBS is running and the graphics card is encoding.");
        }

        return new LiveState(false, sessions, sessions is null ? "Not live (NVENC use unknown)." : "Not live.");
    }

    /// <summary>Waits (re-checking every 30 seconds) until it's safe, or until <paramref name="maxWait"/> has passed.</summary>
    public static async Task<(bool Safe, LiveState State)> WaitUntilSafeAsync(bool needsNvenc, TimeSpan maxWait, Action<string> log)
    {
        var waited = Stopwatch.StartNew();
        while (true)
        {
            var state = await Task.Run(() => Check()).ConfigureAwait(true);
            var safe = needsNvenc ? state.NvencFree : !state.Live;
            if (safe || waited.Elapsed + RetryDelay > maxWait)
            {
                return (safe, state);
            }

            log(string.Create(CultureInfo.InvariantCulture, $"Waiting before streaming: {state.Reason} (NVENC sessions: {state.EncoderSessions?.ToString(CultureInfo.InvariantCulture) ?? "unknown"})."));
            await Task.Delay(RetryDelay).ConfigureAwait(true);
        }
    }

    private static bool AnyProcess(string name, Func<string?, bool> matches)
    {
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                if (matches(Win32.GetProcessImagePath(process.Id)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static int? ReadEncoderSessions()
    {
        var tool = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
        if (!File.Exists(tool))
        {
            return null;
        }

        try
        {
            var start = new ProcessStartInfo(tool, "--query-gpu=encoder.stats.sessionCount --format=csv,noheader,nounits")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(10_000) || process.ExitCode != 0)
            {
                return null;
            }

            var total = 0;
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!int.TryParse(line, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count))
                {
                    return null;
                }

                total += count;
            }

            return total;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            return null;
        }
    }
}
