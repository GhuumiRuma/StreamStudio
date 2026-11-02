using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts;
using StreamStudio.Engine.Hosting;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Spike;

/// <summary>
/// The M0 feasibility check: proves that libobs 32.2.2 and its plugins run inside Stream Studio's own windowless
/// host. It builds a scene (colour, text and a web page with sound), publishes the preview through shared memory,
/// tries window, monitor and device capture, streams to a local test server with NVENC and with x264, and writes
/// what it saw to <c>spike-report.json</c>. Every step runs on the <see cref="EngineDispatcher"/> thread.
/// </summary>
internal sealed partial class SpikeRunner(SpikeConfig config, EngineArguments arguments)
{
    private const string Category = "spike";

    private readonly SpikeConfig _config = config;
    private readonly EngineArguments _arguments = arguments;
    private readonly JsonObject _report = [];
    private readonly JsonArray _checks = [];
    private readonly JsonArray _notes = [];
    private int _failures;
    private int? _exitCode;

    private ObsRuntime? _runtime;
    private CpuMeter? _cpu;
    private List<Screen> _screens = [];

    private static EngineLog Log => EngineLog.Current;

    public async Task<int> RunAsync()
    {
        Directory.CreateDirectory(_config.OutputDirectory);
        _report["started"] = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);
        _report["engine"] = ObsRuntime.EngineDirectory;
        _report["machine"] = new JsonObject
        {
            ["logicalProcessors"] = Environment.ProcessorCount,
            ["os"] = Environment.OSVersion.VersionString,
        };
        _report["checks"] = _checks;
        _report["notes"] = _notes;
        try
        {
            if (StartRuntime())
            {
                Enumerate();
                await BuildSceneAsync();
                if (_config.TestWindow)
                {
                    await WindowCaptureAsync();
                }
                else if (_config.ProbeWindows.Count > 0)
                {
                    await ProbeWindowsAsync();
                }

                if (_config.MonitorCapture)
                {
                    await MonitorCaptureAsync();
                }

                await IdlePreviewAsync();
                if (_config.Server is not null && _config.Key is not null)
                {
                    foreach (var encoder in _config.Encoders)
                    {
                        await StreamAsync(encoder);
                    }
                }
                else
                {
                    Note("No test server was given, so nothing was streamed.");
                }

                await PauseAsync();
            }
        }
        catch (Exception ex)
        {
            Check("The check ran to the end", false, ex.ToString());
        }
        finally
        {
            await ShutdownAsync();
        }

        _report["finished"] = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);
        _report["failures"] = _failures;
        SaveReport();
        Log.Info(Category, string.Create(CultureInfo.InvariantCulture, $"Engine check finished: {_checks.Count - _failures} passed, {_failures} failed."));
        return _exitCode ?? (_failures == 0 ? EngineExitCodes.Ok : 2);
    }

    // --- Report -------------------------------------------------------------------------------------------

    private bool Check(string name, bool passed, string detail)
    {
        _checks.Add((JsonNode)new JsonObject { ["name"] = name, ["passed"] = passed, ["detail"] = detail });
        if (!passed)
        {
            _failures++;
        }

        Log.Write(passed ? EngineLogLevel.Info : EngineLogLevel.Error, Category, $"{(passed ? "PASS" : "FAIL")} {name}: {detail}");
        SaveReport();
        return passed;
    }

    private void Note(string text)
    {
        _notes.Add((JsonNode?)JsonValue.Create(text));
        Log.Info(Category, "Note: " + text);
    }

    private void SaveReport()
    {
        var path = Path.Combine(_config.OutputDirectory, "spike-report.json");
        using var stream = File.Create(path);
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        _report.WriteTo(writer);
    }

    private void SavePng(string name, SnapshotImage image) =>
        File.WriteAllBytes(Path.Combine(_config.OutputDirectory, name), PngEncoder.Encode(image.Width, image.Height, image.Rgba));

    /// <summary>A rounded number for the report; NaN and infinity (silence in dB) become null.</summary>
    private static JsonNode? Number(double value, int digits = 1) =>
        double.IsFinite(value) ? JsonValue.Create(Math.Round(value, digits)) : null;

    private static string Text(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

    private static JsonArray Strings(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            array.Add((JsonNode?)JsonValue.Create(value));
        }

        return array;
    }

    private static async Task<bool> CompletesWithin(Task task, TimeSpan timeout) =>
        await Task.WhenAny(task, Task.Delay(timeout)) == task;

    // --- Step 1: start libobs -----------------------------------------------------------------------------

    private bool StartRuntime()
    {
        var layout = RuntimeLayout.FromBinDirectory(ObsRuntime.EngineDirectory);
        var missing = layout.FindMissingFile();
        if (missing is not null)
        {
            Check("The OBS runtime is complete", false, "Missing " + missing);
            return false;
        }

        _runtime = new ObsRuntime(layout, Path.Combine(_arguments.DataDirectory!, "plugin_config"));
        _cpu = new CpuMeter(layout.Root);
        try
        {
            _runtime.Start(VideoSettings.Default);
        }
        catch (EngineStartupException ex)
        {
            _exitCode = ex.ExitCode;
            Check("libobs starts", false, ex.Message);
            return false;
        }

        var timings = new JsonObject();
        foreach (var (step, milliseconds) in _runtime.Timings)
        {
            timings[step] = Number(milliseconds);
        }

        var modules = new JsonArray();
        foreach (var module in _runtime.Modules)
        {
            modules.Add((JsonNode)new JsonObject { ["name"] = module.Name, ["result"] = module.Describe(), ["ms"] = Number(module.Milliseconds) });
        }

        _report["runtime"] = new JsonObject
        {
            ["version"] = ObsRuntime.LoadedVersion,
            ["root"] = layout.Root,
            ["timingsMs"] = timings,
            ["modules"] = modules,
            ["inputTypes"] = Strings(_runtime.InputTypes.Order(StringComparer.Ordinal)),
            ["encoders"] = Strings(_runtime.EncoderTypes.Order(StringComparer.Ordinal)),
        };

        Check("libobs 32.2.2 is running", ObsRuntime.LoadedVersion.StartsWith(Obs.ExpectedVersionString, StringComparison.Ordinal),
            $"libobs {ObsRuntime.LoadedVersion}, started in {Text(_runtime.Timings[^1].Milliseconds, "0")} ms");
        var failed = _runtime.Modules.Where(m => !m.Loaded).ToList();
        Check("Every allowed plugin loaded", failed.Count == 0 && _runtime.Modules.Count == ModuleAllowlist.Modules.Count,
            failed.Count == 0
                ? $"{_runtime.Modules.Count} plugins: {string.Join(", ", _runtime.Modules.Select(m => m.Name))}"
                : string.Join("; ", failed.Select(m => $"{m.Name}: {m.Describe()}")));
        CheckLoadedDlls(atStart: true);
        CheckTypes();
        return true;
    }

    private void CheckTypes()
    {
        string[] inputs =
        [
            "color_source", "text_gdiplus", "text_ft2_source", "browser_source", "image_source", "ffmpeg_source",
            "window_capture", "monitor_capture", "game_capture", "dshow_input", "wasapi_input_capture", "wasapi_output_capture",
        ];
        var missingInputs = inputs.Where(id => ObsRuntime.LatestInputType(id) is null).ToList();
        Check("Every source type Stream Studio needs is there", missingInputs.Count == 0,
            missingInputs.Count == 0 ? string.Join(", ", inputs.Select(id => ObsRuntime.LatestInputType(id))) : "Missing: " + string.Join(", ", missingInputs));

        string[] others = ["noise_suppress_filter_v2", "noise_gate_filter", "gain_filter", "fade_transition", "cut_transition"];
        var missingOthers = others.Where(id => Obs.obs_get_source_output_flags(id) == 0).ToList();
        Check("Audio filters and transitions are there", missingOthers.Count == 0,
            missingOthers.Count == 0 ? string.Join(", ", others) : "Missing: " + string.Join(", ", missingOthers));

        var encoders = _runtime!.EncoderTypes;
        Check("x264 and AAC encoders are there", encoders.Contains(StreamOutput.X264EncoderId) && encoders.Contains(StreamOutput.AacEncoderId),
            string.Join(", ", encoders.Order(StringComparer.Ordinal)));
        Check("The graphics card's encoder (NVENC) is there", encoders.Contains(StreamOutput.NvencEncoderId),
            encoders.Contains(StreamOutput.NvencEncoderId) ? StreamOutput.NvencEncoderId : "obs-nvenc registered no encoders (its self-test failed?)");
        var game = _runtime.GameCapture;
        Note(game is null ? "Game capture wasn't checked."
            : game.LoadWinCapture ? string.Join(" ", game.Bits.Select(b => b.Describe()))
            : "Screen, window and game capture were skipped: " + game.Problem + ".");
    }

    // --- Step 2: list devices without opening them ---------------------------------------------------------

    private void Enumerate()
    {
        var watch = Stopwatch.StartNew();
        var cameras = ObsRuntime.GetListItems("dshow_input", "video_device_id");
        var cameraMs = watch.Elapsed.TotalMilliseconds;
        var microphones = ObsRuntime.GetListItems("wasapi_input_capture", "device_id");
        var speakers = ObsRuntime.GetListItems("wasapi_output_capture", "device_id");
        var monitors = ObsRuntime.GetListItems("monitor_capture", "monitor_id")
            .Where(m => !string.IsNullOrEmpty(m.Value) && !string.Equals(m.Value, "DUMMY", StringComparison.Ordinal))
            .ToList();
        var windows = ObsRuntime.GetListItems("window_capture", "window");
        var headphones = ObsRuntime.GetMonitoringDevices();
        _screens = [.. monitors.Select(m => Screen.Parse(m.Value, m.Name))];

        _report["devices"] = new JsonObject
        {
            ["cameras"] = Strings(cameras.Select(c => c.Name)),
            ["cameraListMs"] = Number(cameraMs),
            ["microphones"] = Strings(microphones.Select(m => m.Name)),
            ["speakers"] = Strings(speakers.Select(s => s.Name)),
            ["monitors"] = Strings(monitors.Select(m => m.Name)),
            ["headphones"] = Strings(headphones.Select(h => h.Name)),
            ["windows"] = windows.Count,
        };

        Check("Cameras can be listed without opening them", PropertyIsList("dshow_input", "video_device_id"),
            $"{cameras.Count} camera(s) in {Text(cameraMs, "0")} ms: {string.Join(", ", cameras.Select(c => c.Name))}");
        Check("Microphones and speakers can be listed", microphones.Count > 0 && speakers.Count > 0,
            $"{microphones.Count} microphone entries, {speakers.Count} speaker entries (both include \"Default\")");
        Check("Monitors and windows can be listed", monitors.Count > 0 && windows.Count > 0,
            $"{monitors.Count} monitor(s), {windows.Count} window(s)");
        Check("Headphone (monitoring) devices can be listed", headphones.Count > 0, $"{headphones.Count} device(s)");
        Note("Listing cameras asks Windows for each camera's driver object to read its formats (as every app's camera picker does). No camera is started and its light stays off.");
    }

    private static bool PropertyIsList(string sourceTypeId, string propertyName)
    {
        var props = Obs.obs_get_source_properties(sourceTypeId);
        if (props == 0)
        {
            return false;
        }

        try
        {
            var property = Obs.obs_properties_get(props, propertyName);
            return property != 0 && Obs.obs_property_get_type(property) == ObsPropertyType.List;
        }
        finally
        {
            Obs.obs_properties_destroy(props);
        }
    }
}
