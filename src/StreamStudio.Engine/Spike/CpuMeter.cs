using System.Diagnostics;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Spike;

/// <summary>CPU use over a stretch of time, in cores (1.0 = one core fully busy).</summary>
internal readonly record struct CpuSample(double Seconds, double EngineCores, double BrowserCores, int BrowserProcesses, long EngineWorkingSet, long BrowserWorkingSet)
{
    public double TotalCores => EngineCores + BrowserCores;

    /// <summary>Share of the whole machine (all logical processors), 0 to 100.</summary>
    public double MachinePercent => TotalCores * 100 / Environment.ProcessorCount;
}

/// <summary>
/// Spike only: CPU used by this engine process plus its web page helpers (obs-browser-page.exe from this
/// runtime folder only, so another OBS's helpers are never counted).
/// </summary>
internal sealed class CpuMeter(string runtimeRoot)
{
    private readonly string _root = Path.TrimEndingDirectorySeparator(runtimeRoot) + Path.DirectorySeparatorChar;
    private long _startWall;
    private long _lastWall;
    private TimeSpan _startEngine;
    private TimeSpan _startBrowser;
    private TimeSpan _lastEngine;
    private TimeSpan _lastBrowser;

    public void Reset()
    {
        var (engine, browser, _, _, _) = Read();
        _startEngine = _lastEngine = engine;
        _startBrowser = _lastBrowser = browser;
        _startWall = _lastWall = Stopwatch.GetTimestamp();
    }

    /// <summary>Since the previous sample (or reset).</summary>
    public CpuSample Sample()
    {
        var (engine, browser, count, engineMemory, browserMemory) = Read();
        var now = Stopwatch.GetTimestamp();
        var sample = Make(engine - _lastEngine, browser - _lastBrowser, now - _lastWall, count, engineMemory, browserMemory);
        _lastEngine = engine;
        _lastBrowser = browser;
        _lastWall = now;
        return sample;
    }

    /// <summary>Since the last reset.</summary>
    public CpuSample Total()
    {
        var (engine, browser, count, engineMemory, browserMemory) = Read();
        return Make(engine - _startEngine, browser - _startBrowser, Stopwatch.GetTimestamp() - _startWall, count, engineMemory, browserMemory);
    }

    /// <summary>The obs-browser-page.exe processes started from this runtime folder.</summary>
    public List<Process> BrowserProcesses()
    {
        var found = new List<Process>();
        foreach (var process in Process.GetProcessesByName("obs-browser-page"))
        {
            var path = Win32.GetProcessImagePath(process.Id);
            if (path is not null && path.StartsWith(_root, StringComparison.OrdinalIgnoreCase))
            {
                found.Add(process);
            }
            else
            {
                process.Dispose();
            }
        }

        return found;
    }

    private static CpuSample Make(TimeSpan engine, TimeSpan browser, long wallTicks, int count, long engineMemory, long browserMemory)
    {
        var seconds = (double)wallTicks / Stopwatch.Frequency;
        return seconds <= 0
            ? new CpuSample(0, 0, 0, count, engineMemory, browserMemory)
            : new CpuSample(seconds, engine.TotalSeconds / seconds, Math.Max(0, browser.TotalSeconds) / seconds, count, engineMemory, browserMemory);
    }

    private (TimeSpan Engine, TimeSpan Browser, int Count, long EngineMemory, long BrowserMemory) Read()
    {
        using var self = Process.GetCurrentProcess();
        var browser = TimeSpan.Zero;
        long browserMemory = 0;
        var processes = BrowserProcesses();
        foreach (var process in processes)
        {
            using (process)
            {
                try
                {
                    browser += process.TotalProcessorTime;
                    browserMemory += process.WorkingSet64;
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // It exited in the meantime.
                }
            }
        }

        return (self.TotalProcessorTime, browser, processes.Count, self.WorkingSet64, browserMemory);
    }
}
