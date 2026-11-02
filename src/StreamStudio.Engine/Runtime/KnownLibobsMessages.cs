namespace StreamStudio.Engine.Runtime;

/// <summary>
/// libobs warnings and errors that are expected in Stream Studio's engine, written as information with the reason,
/// so the log's real problems stand out. Only exact messages are matched.
/// </summary>
internal static class KnownLibobsMessages
{
    private const string FilesNotDownloaded = "expected: game capture's files aren't downloaded yet";

    private const string OwnHook = "expected: Stream Studio uses its own copy of the game capture hook, so the shared hook folder and the Vulkan setting in Windows are left as they are";

    public static (EngineLogLevel Level, string Message) Annotate(EngineLogLevel level, string message)
    {
        var reason = message switch
        {
            // libobs asks for a single-threaded apartment; the engine's main thread is deliberately multi-threaded,
            // because it doesn't run a window message loop.
            "CoInitializeEx failed: 0x80010106" => "expected: the engine's main thread already uses multi-threaded COM",
            "Tried to call obs_frontend_add_event_callback with no callbacks!" => "expected: obs-browser looks for the OBS Studio window, which the engine doesn't have",
            "update_hook_file: source graphics-hook64.dll missing" or "update_hook_file: source graphics-hook32.dll missing" => FilesNotDownloaded,
            // GameCaptureHooks takes the Vulkan file away when win-capture mustn't use the shared hook folder.
            "update_hook_file: source obs-vulkan64.json missing" or "update_hook_file: source obs-vulkan32.json missing" => OwnHook,
            // win-capture tries to start the missing helper (logged just before as "CreateProcessW failed: 87").
            "load_graphics_offsets: Failed to start 'get-graphics-offsets64.exe'" or "load_graphics_offsets: Failed to start 'get-graphics-offsets32.exe'" => FilesNotDownloaded + ", so the CreateProcessW error above is harmless",
            _ => null,
        };

        return reason is null ? (level, message) : (level > EngineLogLevel.Info ? EngineLogLevel.Info : level, $"{message} ({reason})");
    }
}
