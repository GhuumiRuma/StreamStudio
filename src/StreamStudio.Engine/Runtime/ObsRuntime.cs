using System.Collections.Frozen;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using StreamStudio.Engine.Contracts;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Runtime;

/// <summary>Where the pinned OBS runtime's files are. The engine executable lives in its <c>bin\64bit</c> folder, next to obs.dll.</summary>
internal sealed record RuntimeLayout(string Root)
{
    public string BinDirectory => Path.Combine(Root, "bin", "64bit");

    public string PluginBinDirectory => Path.Combine(Root, "obs-plugins", "64bit");

    public string PluginDataDirectory => Path.Combine(Root, "data", "obs-plugins");

    public string LibobsDataDirectory => Path.Combine(Root, "data", "libobs");

    public static RuntimeLayout FromBinDirectory(string binDirectory) =>
        new(Path.GetFullPath(Path.Combine(binDirectory, "..", "..")));

    public string ModuleBinary(string module) => Path.Combine(PluginBinDirectory, module + ".dll");

    public string ModuleData(string module) => Path.Combine(PluginDataDirectory, module);

    /// <summary>The first essential file that is missing, or null when the runtime looks complete.</summary>
    public string? FindMissingFile()
    {
        string[] required =
        [
            Path.Combine(BinDirectory, "obs.dll"),
            Path.Combine(BinDirectory, "libobs-d3d11.dll"),
            Path.Combine(LibobsDataDirectory, "default.effect"),
        ];
        return Array.Find(required, file => !File.Exists(file));
    }
}

/// <summary>The OBS plugins the engine loads. Everything else in the runtime folder is ignored.</summary>
internal static class ModuleAllowlist
{
    /// <summary>Loaded one by one, in the order OBS Studio itself loads them (alphabetical).</summary>
    public static readonly IReadOnlyList<string> Modules =
    [
        "image-source",
        "obs-browser",
        "obs-ffmpeg",
        "obs-filters",
        "obs-nvenc",
        "obs-outputs",
        "obs-text",
        "obs-transitions",
        "obs-x264",
        "text-freetype2",
        "win-capture",
        "win-dshow",
        "win-wasapi",
    ];

    /// <summary>
    /// Never loaded, whatever the list above says: OBS Studio's own UI and remote-control plugins (they expect
    /// OBS Studio's window and would open ports or windows), scripting, and the streaming-services catalogue
    /// (it downloads service updates from the internet).
    /// </summary>
    public static readonly FrozenSet<string> NeverLoad = new[]
    {
        "obs-websocket",
        "frontend-tools",
        "decklink-output-ui",
        "decklink-captions",
        "aja-output-ui",
        "obs-scripting",
        "obs-vst",
        "rtmp-services",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
}

internal sealed record ModuleLoadResult(string Name, int OpenCode, bool Initialized, double Milliseconds)
{
    public bool Loaded => OpenCode == ObsConst.ModuleSuccess && Initialized;

    public string Describe() => OpenCode switch
    {
        ObsConst.ModuleSuccess => Initialized ? "loaded" : "failed to initialise",
        ObsConst.ModuleFileNotFound => "file not found",
        ObsConst.ModuleMissingExports => "missing exports",
        ObsConst.ModuleIncompatibleVersion => "incompatible version",
        ObsConst.ModuleHardcodedSkip => "skipped",
        _ => $"error {OpenCode}",
    };
}

internal sealed record PropertyListItem(string Name, string Value, bool Disabled);

/// <summary>The canvas libobs renders: base (canvas) and output (stream) sizes and the frame rate.</summary>
internal sealed record VideoSettings(int BaseWidth, int BaseHeight, int OutputWidth, int OutputHeight, uint FpsNumerator, uint FpsDenominator)
{
    public static VideoSettings Default { get; } = new(1920, 1080, 1920, 1080, 30, 1);

    public double Fps => (double)FpsNumerator / FpsDenominator;
}

/// <summary>Raised when libobs can't be started; carries the engine exit code that explains why.</summary>
internal sealed class EngineStartupException(int exitCode, string message) : Exception(message)
{
    public int ExitCode { get; } = exitCode;
}

/// <summary>
/// Starts and stops libobs inside this process, the same way OBS Studio's own program does (frontend/obs-main.cpp
/// and OBSApp::OBSInit), minus everything to do with OBS Studio's window. Call everything here on the
/// <see cref="EngineDispatcher"/> thread.
/// </summary>
internal sealed unsafe class ObsRuntime
{
    private const string Category = "runtime";

    private static string? s_crashDirectory;
    private static nint s_rtwq;

    private readonly List<ModuleLoadResult> _modules = [];
    private readonly List<(string Step, double Milliseconds)> _timings = [];
    private readonly HashSet<string> _inputTypes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _encoderTypes = new(StringComparer.Ordinal);

    public ObsRuntime(RuntimeLayout layout, string moduleConfigDirectory, GameCaptureHooks? gameCaptureHooks = null)
    {
        Layout = layout;
        ModuleConfigDirectory = moduleConfigDirectory;
        GameCaptureHooks = gameCaptureHooks ?? GameCaptureHooks.ForWindows();
    }

    public RuntimeLayout Layout { get; }

    /// <summary>Keeps game capture's hook files safe (see <see cref="Runtime.GameCaptureHooks"/>).</summary>
    public GameCaptureHooks GameCaptureHooks { get; }

    /// <summary>What happened to game capture when the plugins loaded; null before then.</summary>
    public GameCaptureDecision? GameCapture { get; private set; }

    /// <summary>Where plugins keep their own files (obs-browser's cache, for example).</summary>
    public string ModuleConfigDirectory { get; }

    public bool Started { get; private set; }

    public VideoSettings Video { get; private set; } = VideoSettings.Default;

    public IReadOnlyList<ModuleLoadResult> Modules => _modules;

    public IReadOnlyList<(string Step, double Milliseconds)> Timings => _timings;

    public IReadOnlySet<string> InputTypes => _inputTypes;

    public IReadOnlySet<string> EncoderTypes => _encoderTypes;

    /// <summary>The folder of the engine executable: the runtime's <c>bin\64bit</c>, next to obs.dll.</summary>
    public static string EngineDirectory { get; } = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

    /// <summary>
    /// Process-wide setup that must happen before any DLL is loaded: safe DLL search order, no Windows error
    /// dialogs, libobs found next to this executable, and the working directory libobs expects (it finds its
    /// data files relative to it).
    /// </summary>
    public static void ConfigureProcess()
    {
        Win32.SetErrorMode(Win32.SEM_FAILCRITICALERRORS | Win32.SEM_NOGPFAULTERRORBOX);
        Win32.SetSearchPathMode(Win32.BASE_SEARCH_PATH_ENABLE_SAFE_SEARCHMODE | Win32.BASE_SEARCH_PATH_PERMANENT);
        Win32.SetDefaultDllDirectories(Win32.LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
        Win32.SetDllDirectoryW(string.Empty);
        Win32.SetProcessShutdownParameters(0x300, Win32.SHUTDOWN_NORETRY);
        Win32.CoInitializeEx(0, Win32.COINIT_MULTITHREADED);
        Environment.CurrentDirectory = EngineDirectory;

        var obsPath = Path.Combine(EngineDirectory, "obs.dll");
        NativeLibrary.SetDllImportResolver(typeof(ObsRuntime).Assembly, (name, _, _) =>
            string.Equals(name, Obs.Library, StringComparison.Ordinal) ? NativeLibrary.Load(obsPath) : 0);
    }

    /// <summary>The Visual C++ runtime libobs 32 was built against is 14.40 or later.</summary>
    public static bool HasRecentVisualCppRuntime(out string found)
    {
        var path = Path.Combine(Environment.SystemDirectory, "msvcp140.dll");
        if (!File.Exists(path))
        {
            found = "missing";
            return false;
        }

        var info = FileVersionInfo.GetVersionInfo(path);
        found = $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}";
        return info.FileMajorPart > 14 || (info.FileMajorPart == 14 && info.FileMinorPart >= 40);
    }

    /// <summary>Loads obs.dll and routes its log and crash reports to the engine log. Throws if obs.dll can't load.</summary>
    public static void InstallNativeHandlers(string crashDirectory)
    {
        s_crashDirectory = crashDirectory;
        Obs.obs_init_win32_crash_handler();
        Obs.base_set_crash_handler(&OnNativeCrash, 0);
        Obs.base_set_log_handler(&OnNativeLog, 0);
    }

    public static string LoadedVersion => Utf8.Read(Obs.obs_get_version_string());

    public void Start(VideoSettings video)
    {
        if (Started)
        {
            throw new InvalidOperationException("libobs is already running.");
        }

        var total = Stopwatch.StartNew();
        EngineLog.Current.Info(Category, $"Starting libobs {LoadedVersion} from {Layout.Root}");

        Time("rtwq", StartRealTimeWorkQueue);

        var moduleConfig = ModuleConfigDirectory.Replace('\\', '/');
        Directory.CreateDirectory(ModuleConfigDirectory);
        var ok = false;
        Time("obs_startup", () => ok = Obs.obs_startup("en-US", moduleConfig, 0));
        if (!ok)
        {
            throw new EngineStartupException(EngineExitCodes.StartupFailed, "obs_startup failed.");
        }

        Started = true;
        Obs.obs_set_ui_task_handler(EngineDispatcher.UiTaskHandler);
        ApplyPrivateData();

        Time("reset_audio", ResetAudio);
        Time("reset_video", () => ResetVideo(video));
        Time("modules", LoadModules);
        Obs.obs_log_loaded_modules();
        Time("post_load", Obs.obs_post_load_modules);
        RelayService.Register();
        MakeupFilter.Register();
        Obs.obs_hotkey_enable_background_press(false);

        CollectTypes();
        _timings.Add(("total", total.Elapsed.TotalMilliseconds));
        EngineLog.Current.Info(Category, string.Create(CultureInfo.InvariantCulture,
            $"libobs started in {total.Elapsed.TotalMilliseconds:0} ms; {_modules.Count(m => m.Loaded)}/{_modules.Count} plugins loaded, {_inputTypes.Count} source types, {_encoderTypes.Count} encoders."));
    }

    /// <summary>Changes the canvas size or frame rate. Fails while an output is active.</summary>
    public void ResetVideo(VideoSettings video)
    {
        var ovi = new ObsVideoInfo
        {
            GraphicsModule = Utf8.Permanent("libobs-d3d11.dll"),
            FpsNum = video.FpsNumerator,
            FpsDen = video.FpsDenominator,
            BaseWidth = (uint)video.BaseWidth,
            BaseHeight = (uint)video.BaseHeight,
            OutputWidth = (uint)video.OutputWidth,
            OutputHeight = (uint)video.OutputHeight,
            OutputFormat = VideoFormat.NV12,
            Adapter = 0,
            GpuConversion = 1,
            Colorspace = VideoColorSpace.Cs709,
            Range = VideoRangeType.Partial,
            ScaleType = ObsScaleType.Bicubic,
        };
        var result = Obs.obs_reset_video(&ovi);
        if (result != ObsConst.VideoSuccess)
        {
            throw new EngineStartupException(EngineExitCodes.VideoResetFailed, result switch
            {
                ObsConst.VideoNotSupported => "The graphics card doesn't support Direct3D 11.",
                ObsConst.VideoCurrentlyActive => "Video settings can't change while streaming.",
                ObsConst.VideoModuleNotFound => "libobs-d3d11.dll was not found.",
                _ => $"obs_reset_video failed ({result}).",
            });
        }

        Video = video;
    }

    /// <summary>Releases every source and shuts libobs down. Safe to call more than once.</summary>
    /// <returns>libobs allocations still alive afterwards (0 when nothing leaked), or -1 if libobs wasn't running.</returns>
    public int Shutdown()
    {
        if (!Started)
        {
            return -1;
        }

        Started = false;
        var watch = Stopwatch.StartNew();
        for (uint channel = 0; channel < ObsConst.MaxChannels; channel++)
        {
            Obs.obs_set_output_source(channel, 0);
        }

        Obs.obs_enum_scenes(&RemoveSource, 0);
        Obs.obs_enum_sources(&RemoveSource, 0);
        while (Obs.obs_wait_for_destroy_queue())
        {
        }

        EngineDispatcher.Instance?.BeginObsShutdown();
        Obs.obs_shutdown();
        var leaks = Obs.bnum_allocs();
        StopRealTimeWorkQueue();
        EngineLog.Current.Info(Category, string.Create(CultureInfo.InvariantCulture,
            $"libobs shut down in {watch.Elapsed.TotalMilliseconds:0} ms ({leaks} allocations left)."));
        return leaks;
    }

    /// <summary>The items of a list property of a source type (devices, windows, monitors), read without creating a source.</summary>
    public static List<PropertyListItem> GetListItems(string sourceTypeId, string propertyName)
    {
        var items = new List<PropertyListItem>();
        var props = Obs.obs_get_source_properties(sourceTypeId);
        if (props == 0)
        {
            return items;
        }

        try
        {
            AddListItems(Obs.obs_properties_get(props, propertyName), items);
        }
        finally
        {
            Obs.obs_properties_destroy(props);
        }

        return items;
    }

    /// <summary>The items of a list property of an existing source.</summary>
    public static List<PropertyListItem> GetListItems(nint source, string propertyName)
    {
        var items = new List<PropertyListItem>();
        var props = Obs.obs_source_properties(source);
        if (props == 0)
        {
            return items;
        }

        try
        {
            AddListItems(Obs.obs_properties_get(props, propertyName), items);
        }
        finally
        {
            Obs.obs_properties_destroy(props);
        }

        return items;
    }

    /// <summary>Headphone (monitoring) devices: name and id.</summary>
    public static List<(string Name, string Id)> GetMonitoringDevices()
    {
        var devices = new List<(string Name, string Id)>();
        var handle = GCHandle.Alloc(devices);
        try
        {
            Obs.obs_enum_audio_monitoring_devices(&OnMonitoringDevice, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return devices;
    }

    /// <summary>The newest registered version of a source type, for example <c>color_source</c> → <c>color_source_v3</c>.</summary>
    public static string? LatestInputType(string unversionedId) => Utf8.ReadOrNull(Obs.obs_get_latest_input_type_id(unversionedId));

    private static void AddListItems(nint property, List<PropertyListItem> items)
    {
        if (property == 0 || Obs.obs_property_get_type(property) != ObsPropertyType.List)
        {
            return;
        }

        var format = Obs.obs_property_list_format(property);
        var count = Obs.obs_property_list_item_count(property);
        for (nuint i = 0; i < count; i++)
        {
            var value = format switch
            {
                ObsComboFormat.String => Utf8.Read(Obs.obs_property_list_item_string(property, i)),
                ObsComboFormat.Int => Obs.obs_property_list_item_int(property, i).ToString(CultureInfo.InvariantCulture),
                _ => string.Empty,
            };
            items.Add(new PropertyListItem(Utf8.Read(Obs.obs_property_list_item_name(property, i)), value, Obs.obs_property_list_item_disabled(property, i)));
        }
    }

    private void Time(string step, Action action)
    {
        var watch = Stopwatch.StartNew();
        action();
        _timings.Add((step, watch.Elapsed.TotalMilliseconds));
    }

    private static void ApplyPrivateData()
    {
        var settings = Obs.obs_data_create();
        try
        {
            // Lets obs-browser draw pages on the graphics card and share them with libobs, as OBS Studio does by default.
            Obs.obs_data_set_bool(settings, "BrowserHWAccel", true);
            Obs.obs_apply_private_data(settings);
        }
        finally
        {
            Obs.obs_data_release(settings);
        }
    }

    /// <summary>
    /// Whether scenes created or loaded from now on keep item positions in pixels (collections saved by OBS before
    /// version 32) or relative to the canvas (OBS 32's format). libobs reads this as each scene is created or loaded.
    /// </summary>
    internal static void SetAbsoluteCoordinates(bool absolute)
    {
        var settings = Obs.obs_data_create();
        try
        {
            Obs.obs_data_set_bool(settings, "AbsoluteCoordinates", absolute);
            Obs.obs_apply_private_data(settings);
        }
        finally
        {
            Obs.obs_data_release(settings);
        }
    }

    private static void ResetAudio()
    {
        var oai = new ObsAudioInfo2
        {
            SamplesPerSec = 48000,
            Speakers = SpeakerLayout.Stereo,
            MaxBufferingMs = 0,
            FixedBuffering = 0,
        };
        if (!Obs.obs_reset_audio2(&oai))
        {
            throw new EngineStartupException(EngineExitCodes.AudioResetFailed, "obs_reset_audio2 failed.");
        }
    }

    private void LoadModules()
    {
        foreach (var name in ModuleAllowlist.Modules)
        {
            if (ModuleAllowlist.NeverLoad.Contains(name))
            {
                continue;
            }

            var watch = Stopwatch.StartNew();
            if (string.Equals(name, GameCaptureHooks.ModuleName, StringComparison.Ordinal) && !PrepareGameCapture())
            {
                var skipped = new ModuleLoadResult(name, ObsConst.ModuleHardcodedSkip, false, watch.Elapsed.TotalMilliseconds);
                _modules.Add(skipped);
                EngineLog.Current.Error(Category, $"Plugin {name}: skipped, so screen, window and game capture are off this time: {GameCapture?.Problem}.");
                continue;
            }

            nint module = 0;
            var path = Layout.ModuleBinary(name).Replace('\\', '/');
            var data = Layout.ModuleData(name).Replace('\\', '/');
            var code = File.Exists(Layout.ModuleBinary(name)) ? Obs.obs_open_module(&module, path, data) : ObsConst.ModuleFileNotFound;
            var initialized = code == ObsConst.ModuleSuccess && Obs.obs_init_module(module);
            var result = new ModuleLoadResult(name, code, initialized, watch.Elapsed.TotalMilliseconds);
            _modules.Add(result);
            EngineLog.Current.Write(result.Loaded ? EngineLogLevel.Info : EngineLogLevel.Warning, Category,
                string.Create(CultureInfo.InvariantCulture, $"Plugin {name}: {result.Describe()} ({result.Milliseconds:0} ms)"));
        }
    }

    /// <summary>Checks game capture's files just before win-capture loads (see <see cref="GameCaptureHooks"/>). False means don't load it.</summary>
    private bool PrepareGameCapture()
    {
        try
        {
            GameCapture = GameCaptureHooks.Prepare(Layout.Root, Environment.CurrentDirectory);
        }
        catch (Exception ex)
        {
            // Never load win-capture when its files couldn't be checked: it could otherwise change the shared hook folder.
            EngineLog.Current.Error(Category, "Game capture's files couldn't be checked.", ex);
            GameCapture = new GameCaptureDecision(false, [], "its files couldn't be checked");
            return false;
        }

        foreach (var bits in GameCapture.Bits)
        {
            EngineLog.Current.Info(Category, bits.Describe());
        }

        return GameCapture.LoadWinCapture;
    }

    private void CollectTypes()
    {
        nint id;
        nint unversioned;
        for (nuint i = 0; Obs.obs_enum_input_types2(i, &id, &unversioned); i++)
        {
            _inputTypes.Add(Utf8.Read(id));
        }

        for (nuint i = 0; Obs.obs_enum_encoder_types(i, &id); i++)
        {
            _encoderTypes.Add(Utf8.Read(id));
        }
    }

    /// <summary>OBS Studio starts the real-time work queue (used by win-wasapi) before libobs.</summary>
    private static void StartRealTimeWorkQueue()
    {
        if (NativeLibrary.TryLoad("RTWorkQ.dll", out s_rtwq) && NativeLibrary.TryGetExport(s_rtwq, "RtwqStartup", out var startup))
        {
            ((delegate* unmanaged<int>)startup)();
        }
    }

    private static void StopRealTimeWorkQueue()
    {
        if (s_rtwq != 0 && NativeLibrary.TryGetExport(s_rtwq, "RtwqShutdown", out var shutdown))
        {
            ((delegate* unmanaged<int>)shutdown)();
        }
    }

    [UnmanagedCallersOnly]
    private static byte RemoveSource(nint param, nint source)
    {
        Obs.obs_source_remove(source);
        return 1;
    }

    [UnmanagedCallersOnly]
    private static byte OnMonitoringDevice(nint data, byte* name, byte* id)
    {
        try
        {
            var devices = (List<(string Name, string Id)>)GCHandle.FromIntPtr(data).Target!;
            devices.Add((Utf8.Read(name), Utf8.Read(id)));
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, "Could not list a headphone device.", ex);
        }

        return 1;
    }

    // --- libobs log and crash reports ----------------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static void OnNativeLog(int level, byte* format, nint args, nint param)
    {
        try
        {
            var log = EngineLog.Current;
            if (level >= ObsConst.LogDebug && !log.Verbose)
            {
                return;
            }

            var (mapped, text) = KnownLibobsMessages.Annotate(MapLevel(level), FormatNative(format, args));
            log.Write(mapped, "libobs", text);
        }
        catch
        {
            // Never let an exception unwind into libobs.
        }
    }

    [UnmanagedCallersOnly]
    private static void OnNativeCrash(byte* format, nint args, nint param)
    {
        try
        {
            var log = EngineLog.Current;
            var text = log.Masker.Mask(FormatNative(format, args));
            log.Write(EngineLogLevel.Critical, "crash", "The video engine crashed:\n" + text);
            log.Flush();
            if (s_crashDirectory is not null)
            {
                Directory.CreateDirectory(s_crashDirectory);
                var file = Path.Combine(s_crashDirectory, string.Create(CultureInfo.InvariantCulture, $"{EngineLog.FilePrefix}-crash-{DateTime.Now:yyyyMMdd-HHmmss}.log"));
                File.WriteAllText(file, text);
            }
        }
        catch
        {
            // Nothing more can be done; the process ends below either way.
        }

        // libobs would exit with code 0, which looks like a normal stop to the app.
        Win32.TerminateProcess(Win32.GetCurrentProcess(), EngineExitCodes.Crashed);
    }

    internal static EngineLogLevel MapLevel(int level) => level switch
    {
        <= ObsConst.LogError => EngineLogLevel.Error,
        <= ObsConst.LogWarning => EngineLogLevel.Warning,
        <= ObsConst.LogInfo => EngineLogLevel.Info,
        _ => EngineLogLevel.Debug,
    };

    /// <summary>Formats a printf-style message with its <c>va_list</c> (UCRT vsnprintf), never truncating it.</summary>
    internal static string FormatNative(byte* format, nint args)
    {
        if (format == null)
        {
            return string.Empty;
        }

        const int StackBytes = 4096;
        var buffer = stackalloc byte[StackBytes];
        var length = Win32.__stdio_common_vsprintf(Win32.PrintfStandardSnprintfBehavior, buffer, (nuint)StackBytes, format, 0, args);
        if (length < 0)
        {
            return Utf8.Read(format);
        }

        if (length < StackBytes)
        {
            return Encoding.UTF8.GetString(buffer, length);
        }

        // On x64 a va_list is a plain pointer, so formatting twice with it is safe.
        var size = (nuint)length + 1;
        var large = (byte*)NativeMemory.Alloc(size);
        try
        {
            var written = Win32.__stdio_common_vsprintf(Win32.PrintfStandardSnprintfBehavior, large, size, format, 0, args);
            return written < 0 ? Utf8.Read(format) : Encoding.UTF8.GetString(large, Math.Min(written, length));
        }
        finally
        {
            NativeMemory.Free(large);
        }
    }
}
