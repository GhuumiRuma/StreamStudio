using System.Diagnostics;
using System.Runtime.InteropServices;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Spike;

internal sealed partial class SpikeRunner
{
    // --- Step 8: shut down and leave nothing behind ---------------------------------------------------------

    private async Task ShutdownAsync()
    {
        StopTestWindow();
        if (_runtime?.Started == true)
        {
            CheckNoVisibleWindows();
        }

        _probe?.Dispose();
        _probe = null;
        _renderer?.Dispose();
        _renderer = null;

        if (_runtime?.Started == true)
        {
            Obs.obs_set_output_source(0, 0);
            ReleaseSource(ref _text);
            ReleaseSource(ref _browser);
            if (_scene != 0)
            {
                Obs.obs_scene_release(_scene);
                _scene = 0;
            }

            CheckLoadedDlls(atStart: false);
            var watch = Stopwatch.StartNew();
            var leaks = _runtime.Shutdown();
            Check("libobs shuts down cleanly", leaks == 0,
                $"obs_shutdown finished in {Text(watch.Elapsed.TotalMilliseconds, "0")} ms with {leaks} allocation(s) left over.");
        }

        _previewMemory?.Dispose();
        _previewMemory = null;

        if (_cpu is null)
        {
            return;
        }

        var left = 0;
        var waited = Stopwatch.StartNew();
        do
        {
            await Task.Delay(500);
            var helpers = _cpu.BrowserProcesses();
            left = helpers.Count;
            helpers.ForEach(p => p.Dispose());
        }
        while (left > 0 && waited.Elapsed < TimeSpan.FromSeconds(5));

        Check("No web page helper processes are left behind", left == 0,
            left == 0 ? $"All gone {Text(waited.Elapsed.TotalSeconds, "0.0")} s after shutdown." : $"{left} obs-browser-page process(es) still running 5 s after shutdown.");
    }

    private static void ReleaseSource(ref nint source)
    {
        if (source != 0)
        {
            Obs.obs_source_release(source);
            source = 0;
        }
    }

    /// <summary>Neither the engine nor its web page helpers may show a window (hidden helper windows are fine).</summary>
    private unsafe void CheckNoVisibleWindows()
    {
        var processIds = new HashSet<uint> { (uint)Environment.ProcessId };
        var helpers = _cpu?.BrowserProcesses() ?? [];
        foreach (var helper in helpers)
        {
            processIds.Add((uint)helper.Id);
            helper.Dispose();
        }

        var search = new WindowSearch(processIds);
        var handle = GCHandle.Alloc(search);
        try
        {
            Win32.EnumWindows(&OnWindow, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        Check("No window ever shows", search.Visible.Count == 0,
            search.Visible.Count == 0
                ? $"{processIds.Count} process(es) (the engine and {processIds.Count - 1} web page helper(s)) own {search.Hidden} hidden top-level window(s) and no visible ones."
                : "Visible: " + string.Join("; ", search.Visible));
    }

    [UnmanagedCallersOnly]
    private static unsafe int OnWindow(nint hwnd, nint param)
    {
        var search = (WindowSearch)GCHandle.FromIntPtr(param).Target!;
        uint processId;
        Win32.GetWindowThreadProcessId(hwnd, &processId);
        if (!search.ProcessIds.Contains(processId))
        {
            return 1;
        }

        if (Win32.IsWindowVisible(hwnd))
        {
            Win32.RECT rect;
            Win32.GetWindowRect(hwnd, &rect);
            search.Visible.Add($"process {processId}: {rect.Right - rect.Left}x{rect.Bottom - rect.Top} at ({rect.Left}, {rect.Top})");
        }
        else
        {
            search.Hidden++;
        }

        return 1;
    }

    private sealed class WindowSearch(HashSet<uint> processIds)
    {
        public HashSet<uint> ProcessIds { get; } = processIds;

        public List<string> Visible { get; } = [];

        public int Hidden { get; set; }
    }

    /// <summary>
    /// Nothing from the owner's installed OBS and none of OBS Studio's UI or remote-control plugins may be loaded.
    /// Listing cameras is the one exception Windows makes for us: it loads the camera drivers' own DLLs, and her
    /// OBS's virtual camera is one of them.
    /// </summary>
    private void CheckLoadedDlls(bool atStart)
    {
        var installedObs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "obs-studio") + Path.DirectorySeparatorChar;
        var fromInstalledObs = new List<string>();
        var cameraDrivers = new List<string>();
        var forbidden = new List<string>();
        var qt = new List<string>();
        var total = 0;
        var frontendApi = false;
        using (var self = Process.GetCurrentProcess())
        {
            foreach (ProcessModule module in self.Modules)
            {
                using (module)
                {
                    total++;
                    var path = module.FileName;
                    var name = Path.GetFileNameWithoutExtension(path);
                    if (path.StartsWith(installedObs, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!atStart && name.StartsWith("obs-virtualcam-module", StringComparison.OrdinalIgnoreCase))
                        {
                            cameraDrivers.Add(path);
                        }
                        else
                        {
                            fromInstalledObs.Add(path);
                        }
                    }

                    if (ModuleAllowlist.NeverLoad.Contains(name))
                    {
                        forbidden.Add(path);
                    }

                    frontendApi |= name.Equals("obs-frontend-api", StringComparison.OrdinalIgnoreCase);
                    if (name.StartsWith("Qt6", StringComparison.OrdinalIgnoreCase))
                    {
                        qt.Add(name);
                    }
                }
            }
        }

        var when = atStart ? "at start" : "at the end";
        Check($"Nothing from the installed OBS is loaded ({when})", fromInstalledObs.Count == 0,
            fromInstalledObs.Count == 0 ? $"{total} DLLs loaded, none from {installedObs}" : "Loaded: " + string.Join(", ", fromInstalledObs));
        Check($"No OBS Studio UI or remote-control plugin is loaded ({when})", forbidden.Count == 0,
            forbidden.Count == 0 ? "None of: " + string.Join(", ", ModuleAllowlist.NeverLoad.Order(StringComparer.Ordinal)) : "Loaded: " + string.Join(", ", forbidden));
        if (cameraDrivers.Count > 0)
        {
            Note("Listing cameras made Windows load the OBS Virtual Camera driver that the installed OBS registered ("
                + string.Join(", ", cameraDrivers) + "). Every app with a camera picker does the same; it doesn't use libobs.");
        }

        if (atStart && (qt.Count > 0 || frontendApi))
        {
            Note($"obs-browser links {qt.Count} Qt libraries ({string.Join(", ", qt)}) and obs-frontend-api{(frontendApi ? string.Empty : " (not loaded)")} for OBS Studio's browser docks. "
                + "Without OBS Studio's window they stay idle: no Qt window or event loop is created and every obs-frontend-api call returns nothing.");
        }
    }
}
