using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using StreamStudio.Engine.Hosting;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Spike;

internal sealed partial class SpikeRunner
{
    private const int WindowMethodBitBlt = 1;
    private const int WindowMethodWgc = 2;
    private const int MonitorMethodDxgi = 1;
    private const int MonitorMethodWgc = 2;
    private const int PriorityTitle = 1;

    /// <summary>A screen is lit if more than 1% of it isn't black (a taskbar alone is more).</summary>
    private const double LitFraction = 0.01;

    private Process? _testWindow;
    private Dictionary<Screen, double>? _screenLight;

    // --- Step 4: window and monitor capture -----------------------------------------------------------------

    /// <summary>
    /// Captures a small magenta test window (in its own process, in a corner of a lit screen for a few seconds)
    /// with both window capture methods, first on top and then covered by another window. The pictures are saved:
    /// they only show the test window.
    /// </summary>
    private async Task WindowCaptureAsync()
    {
        var title = string.Create(CultureInfo.InvariantCulture, $"Stream Studio engine check {Environment.ProcessId}");
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(EngineArguments.TestWindowPrefix + title);
        start.ArgumentList.Add(EngineArguments.ParentPrefix + Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        if (await PickLitScreenAsync() is { HasGeometry: true } screen)
        {
            var (x, y) = screen.Center;
            start.ArgumentList.Add(EngineArguments.TestWindowAtPrefix + string.Create(CultureInfo.InvariantCulture, $"{x},{y}"));
        }

        _testWindow = Process.Start(start);
        if (_testWindow is null)
        {
            Check("Window capture works", false, "The test window couldn't start.");
            return;
        }

        string? window = null;
        var watch = Stopwatch.StartNew();
        while (window is null && watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            window = ObsRuntime.GetListItems("window_capture", "window")
                .Select(w => w.Value)
                .FirstOrDefault(v => v.Contains(TestWindow.ClassName, StringComparison.Ordinal));
            if (window is null)
            {
                await Task.Delay(250);
            }
        }

        if (window is null)
        {
            Check("Window capture works", false, "The test window never showed up in the window list.");
            StopTestWindow();
            return;
        }

        var results = new JsonObject();
        var methods = new[] { (WindowMethodWgc, "Windows 10+ capture", "wgc"), (WindowMethodBitBlt, "BitBlt", "bitblt") };
        foreach (var (method, label, file) in methods)
        {
            var (passed, detail) = await CaptureWindowAsync(window, method, $"window-{file}.png");
            results[label] = detail;
            Check($"Window capture works ({label})", passed, detail);
        }

        if (_config.ProbeWindows.Count > 0)
        {
            await ProbeWindowsAsync();
        }

        // A captured browser is usually behind Stream Studio's own window, so cover the test window and capture it again.
        var cover = Win32.FindWindowW(TestWindow.CoverClassName, TestWindow.CoverTitle(title));
        if (cover == 0 || !Win32.SetWindowPos(cover, Win32.HWND_TOP, 0, 0, 0, 0,
                Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW))
        {
            Check("Window capture works while another window covers it", false, "The cover window couldn't be shown.");
        }
        else
        {
            await Task.Delay(300);
            foreach (var (method, label, file) in methods)
            {
                var (passed, detail) = await CaptureWindowAsync(window, method, $"window-{file}-covered.png");
                results[label + ", covered"] = detail;
                Check($"Window capture works while another window covers it ({label})", passed, detail);
            }
        }

        _report["windowCapture"] = results;
        StopTestWindow();
    }

    /// <summary>
    /// Diagnostic (<see cref="SpikeConfig.ProbeWindows"/>): captures other windows with both methods and notes how
    /// much of each picture isn't black, plus how many magenta pixels each monitor shows (to tell whether a test
    /// window really reaches the screen). Only counts are reported; no picture is saved, and only each window's
    /// program and class are named.
    /// </summary>
    private async Task ProbeWindowsAsync()
    {
        var windows = ObsRuntime.GetListItems("window_capture", "window").Select(w => w.Value).ToList();
        Note("Probe: windows listed: " + string.Join(", ", windows.Select(DescribeWindow)));
        foreach (var match in _config.ProbeWindows)
        {
            var window = windows.FirstOrDefault(v => v.Contains(match, StringComparison.OrdinalIgnoreCase));
            if (window is null)
            {
                Note($"Probe \"{match}\": no window matches.");
                continue;
            }

            foreach (var (method, label) in new[] { (WindowMethodWgc, "Windows 10+ capture"), (WindowMethodBitBlt, "BitBlt") })
            {
                var source = CreateSource("window_capture", null, isPrivate: true, settings =>
                {
                    Obs.obs_data_set_string(settings, "window", window);
                    Obs.obs_data_set_int(settings, "method", method);
                    Obs.obs_data_set_int(settings, "priority", PriorityTitle);
                    Obs.obs_data_set_bool(settings, "cursor", false);
                    Obs.obs_data_set_bool(settings, "client_area", true);
                });
                Obs.obs_source_inc_showing(source);
                try
                {
                    await Task.Delay(2000);
                    var image = await SourceSnapshot.CaptureAsync(source, 640, 360);
                    var detail = image is null
                        ? "no picture"
                        : $"{Obs.obs_source_get_width(source)}x{Obs.obs_source_get_height(source)}, {Percent(ImageChecks.Fraction(image, ImageChecks.IsNotBlack))} not black, {Percent(ImageChecks.Fraction(image, ImageChecks.IsMagenta))} magenta";
                    Note($"Probe {DescribeWindow(window)} ({label}): {detail}.");
                }
                finally
                {
                    Obs.obs_source_dec_showing(source);
                    Obs.obs_source_release(source);
                }
            }
        }

        foreach (var screen in _screens)
        {
            var source = CreateSource("monitor_capture", null, isPrivate: true, settings =>
            {
                Obs.obs_data_set_int(settings, "method", MonitorMethodDxgi);
                Obs.obs_data_set_string(settings, "monitor_id", screen.Id);
                Obs.obs_data_set_bool(settings, "capture_cursor", false);
            });
            Obs.obs_source_inc_showing(source);
            try
            {
                await Task.Delay(1500);
                var image = await SourceSnapshot.CaptureAsync(source, 7680, 4320);
                var magenta = image is null ? 0 : (int)Math.Round(ImageChecks.Fraction(image, ImageChecks.IsMagenta) * image.Width * image.Height);
                Note(image is null
                    ? "Probe monitor: no picture."
                    : $"Probe monitor {image.Width}x{image.Height}: {Percent(ImageChecks.Fraction(image, ImageChecks.IsNotBlack))} not black, {magenta} magenta pixel(s).");
            }
            finally
            {
                Obs.obs_source_dec_showing(source);
                Obs.obs_source_release(source);
            }
        }
    }

    /// <summary>A window-list entry ("title:class:exe", with ':' written as "#3A") without its title.</summary>
    private static string DescribeWindow(string entry)
    {
        var parts = entry.Split(':');
        return parts.Length >= 3 ? $"{parts[^1].Replace("#3A", ":", StringComparison.Ordinal)} [{parts[^2].Replace("#3A", ":", StringComparison.Ordinal)}]" : "(unknown)";
    }

    /// <summary>
    /// How much of each screen isn't black, with DXGI capture (measured once). A screen that's asleep or switched
    /// off shows only black, and Windows doesn't draw windows on it either, so the capture checks use a lit one.
    /// No picture is saved.
    /// </summary>
    private async Task<IReadOnlyDictionary<Screen, double>> MeasureScreensAsync()
    {
        if (_screenLight is not null)
        {
            return _screenLight;
        }

        var light = new Dictionary<Screen, double>();
        foreach (var screen in _screens)
        {
            var source = CreateSource("monitor_capture", null, isPrivate: true, settings =>
            {
                Obs.obs_data_set_int(settings, "method", MonitorMethodDxgi);
                Obs.obs_data_set_string(settings, "monitor_id", screen.Id);
                Obs.obs_data_set_bool(settings, "capture_cursor", false);
            });
            Obs.obs_source_inc_showing(source);
            try
            {
                await Task.Delay(1000);
                double lit = 0;
                for (var attempt = 0; attempt < 3 && lit <= LitFraction; attempt++)
                {
                    var image = await SourceSnapshot.CaptureAsync(source, 320, 180);
                    lit = image is null ? 0 : ImageChecks.Fraction(image, ImageChecks.IsNotBlack);
                    if (lit <= LitFraction)
                    {
                        await Task.Delay(300);
                    }
                }

                light[screen] = lit;
            }
            finally
            {
                Obs.obs_source_dec_showing(source);
                Obs.obs_source_release(source);
            }
        }

        var dark = light.Where(p => p.Value <= LitFraction).Select(p => p.Key.Describe()).ToList();
        var used = light.Keys.Where(s => light[s] > LitFraction).OrderByDescending(s => s.IsMain).ThenByDescending(s => light[s]).FirstOrDefault();
        if (dark.Count > 0)
        {
            Note($"The {string.Join(" and ", dark)} showed only black during the check (asleep or switched off?). Windows doesn't draw windows on a screen like that, so "
                + (used is null ? "window and monitor capture had no lit screen to check." : $"window and monitor capture were checked on the {used.Describe()}."));
        }

        _screenLight = light;
        return light;
    }

    /// <summary>The main screen if it's lit, otherwise the most lit one; null if no screen was listed.</summary>
    private async Task<Screen?> PickLitScreenAsync()
    {
        var light = await MeasureScreensAsync();
        return light.Keys
            .OrderByDescending(s => light[s] > LitFraction)
            .ThenByDescending(s => s.IsMain)
            .ThenByDescending(s => light[s])
            .FirstOrDefault();
    }

    /// <summary>A screen from monitor capture's list. Its name reads "NAME: WxH @ X,Y", in physical pixels.</summary>
    private sealed partial record Screen(string Id, int X, int Y, int Width, int Height)
    {
        public bool HasGeometry => Width > 0 && Height > 0;

        /// <summary>The main screen's top-left corner is always at 0,0.</summary>
        public bool IsMain => HasGeometry && X == 0 && Y == 0;

        public (int X, int Y) Center => (X + (Width / 2), Y + (Height / 2));

        public string Describe() => HasGeometry
            ? string.Create(CultureInfo.InvariantCulture, $"{Width}x{Height} {(IsMain ? "main " : string.Empty)}screen")
            : "screen";

        public static Screen Parse(string id, string name)
        {
            var match = Geometry().Match(name);
            return match.Success
                ? new Screen(id, Int(match.Groups[3].Value), Int(match.Groups[4].Value), Int(match.Groups[1].Value), Int(match.Groups[2].Value))
                : new Screen(id, 0, 0, 0, 0);

            static int Int(string value) => int.Parse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        }

        [GeneratedRegex(@"(\d+)x(\d+) @ (-?\d+),(-?\d+)", RegexOptions.CultureInvariant)]
        private static partial Regex Geometry();
    }

    private async Task<(bool Passed, string Detail)> CaptureWindowAsync(string window, int method, string png)
    {
        var source = CreateSource("window_capture", null, isPrivate: true, settings =>
        {
            Obs.obs_data_set_string(settings, "window", window);
            Obs.obs_data_set_int(settings, "method", method);
            Obs.obs_data_set_int(settings, "priority", PriorityTitle);
            Obs.obs_data_set_bool(settings, "cursor", false);
            Obs.obs_data_set_bool(settings, "client_area", true);
        });

        // Window capture only works while its source is showing somewhere.
        Obs.obs_source_inc_showing(source);
        try
        {
            await Task.Delay(1500);
            SnapshotImage? image = null;
            double magenta = 0;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                image = await SourceSnapshot.CaptureAsync(source, TestWindow.Width, TestWindow.Height);
                magenta = image is null ? 0 : ImageChecks.Fraction(image, ImageChecks.IsMagenta);
                if (magenta >= 0.9)
                {
                    break;
                }

                await Task.Delay(500);
            }

            if (image is null)
            {
                return (false, "No picture.");
            }

            SavePng(png, image);
            var size = $"{Obs.obs_source_get_width(source)}x{Obs.obs_source_get_height(source)}";
            return (magenta >= 0.9, $"{size} (window is {TestWindow.Width}x{TestWindow.Height}), {Percent(magenta)} magenta (the test window's colour).");
        }
        finally
        {
            Obs.obs_source_dec_showing(source);
            Obs.obs_source_release(source);
        }
    }

    private void StopTestWindow()
    {
        if (_testWindow is null)
        {
            return;
        }

        try
        {
            if (!_testWindow.HasExited)
            {
                _testWindow.Kill();
                _testWindow.WaitForExit(2000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log.Warn(Category, "The test window couldn't be closed: " + ex.Message);
        }
        finally
        {
            _testWindow.Dispose();
            _testWindow = null;
        }
    }

    /// <summary>
    /// Captures a lit screen (the main one if it's on) with DXGI and with Windows 10+ capture. No picture is saved
    /// (it would show the owner's screen); the check only looks for a picture that isn't black.
    /// </summary>
    private async Task MonitorCaptureAsync()
    {
        if (await PickLitScreenAsync() is not { } screen)
        {
            Check("Monitor capture works", false, "No monitor was listed.");
            return;
        }

        var results = new JsonObject();
        var details = new List<string>();
        var anyPassed = false;
        foreach (var (method, label) in new[] { (MonitorMethodDxgi, "DXGI"), (MonitorMethodWgc, "Windows 10+ capture") })
        {
            var source = CreateSource("monitor_capture", null, isPrivate: true, settings =>
            {
                Obs.obs_data_set_int(settings, "method", method);
                Obs.obs_data_set_string(settings, "monitor_id", screen.Id);
                Obs.obs_data_set_bool(settings, "capture_cursor", false);
            });
            Obs.obs_source_inc_showing(source);
            try
            {
                await Task.Delay(1500);
                SnapshotImage? image = null;
                double lit = 0;
                for (var attempt = 0; attempt < 5; attempt++)
                {
                    image = await SourceSnapshot.CaptureAsync(source, 320, 180);
                    lit = image is null ? 0 : ImageChecks.Fraction(image, ImageChecks.IsNotBlack);
                    if (lit > 0.01)
                    {
                        break;
                    }

                    await Task.Delay(500);
                }

                var passed = lit > 0.01;
                anyPassed |= passed;
                var detail = image is null
                    ? $"{label}: no picture"
                    : $"{label}: {Obs.obs_source_get_width(source)}x{Obs.obs_source_get_height(source)}, {Percent(lit)} not black";
                results[label] = new JsonObject { ["passed"] = passed, ["detail"] = detail };
                details.Add(detail);
            }
            finally
            {
                Obs.obs_source_dec_showing(source);
                Obs.obs_source_release(source);
            }
        }

        _report["monitorCapture"] = results;
        Check("Monitor capture works", anyPassed, string.Join("; ", details) + " (no picture saved, for privacy).");
    }
}
