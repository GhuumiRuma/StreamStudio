using System.Globalization;
using System.Text.Json;
using StreamStudio.Engine.Contracts;
using StreamStudio.Engine.Hosting;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Runtime;
using StreamStudio.Engine.Spike;

namespace StreamStudio.Engine;

/// <summary>
/// The built-in video engine's entry point. It never shows a window: Stream Studio starts it, talks to it over a
/// named pipe and shows its preview. The exit code tells the app what went wrong (<see cref="EngineExitCodes"/>).
/// </summary>
internal static class Program
{
    private const string Category = "engine";

    [MTAThread]
    private static int Main(string[] args)
    {
        if (!EngineArguments.TryParse(args, out var arguments, out var error))
        {
            // There is no log folder yet: the app sees the exit code (and stderr, when it captures it).
            Console.Error.WriteLine(error);
            return EngineExitCodes.BadArguments;
        }

        if (arguments.TestWindowTitle is not null)
        {
            return TestWindow.Run(arguments.TestWindowTitle, arguments.ParentProcessId, arguments.TestWindowAt);
        }

        Win32.MakeStandardHandlesPrivate();
        ObsRuntime.ConfigureProcess();
        using var log = EngineLog.Open(arguments.LogsDirectory!, arguments.Verbose);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            log.Error(Category, "The engine crashed.", e.ExceptionObject as Exception ?? new InvalidOperationException(e.ExceptionObject?.ToString()));
            log.Flush();
            Win32.TerminateProcess(Win32.GetCurrentProcess(), (uint)EngineExitCodes.Crashed);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            log.Error(Category, "A background task failed.", e.Exception);
            e.SetObserved();
        };

        log.Info(Category, string.Create(CultureInfo.InvariantCulture,
            $"Stream Studio engine {typeof(Program).Assembly.GetName().Version} (process {Environment.ProcessId}, .NET {Environment.Version}) in {ObsRuntime.EngineDirectory}"));

        var code = Start(arguments, log);
        log.Info(Category, $"Engine exiting: {EngineExitCodes.Describe(code)} ({code}).");
        log.Flush();
        return code;
    }

    private static int Start(EngineArguments arguments, EngineLog log)
    {
        if (!ObsRuntime.HasRecentVisualCppRuntime(out var vcFound))
        {
            log.Error(Category, $"The Microsoft Visual C++ runtime is too old for libobs 32 (found {vcFound}, need 14.40 or later).");
            return EngineExitCodes.VisualCppRuntimeTooOld;
        }

        try
        {
            ObsRuntime.InstallNativeHandlers(Path.Combine(arguments.LogsDirectory!, "engine-crashes"));
            var version = Obs.obs_get_version();
            if (version != Obs.ExpectedVersion)
            {
                log.Error(Category, $"Found libobs {ObsRuntime.LoadedVersion}, but this engine is built for exactly {Obs.ExpectedVersionString}.");
                return EngineExitCodes.VersionMismatch;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            log.Error(Category, $"libobs couldn't be loaded from {ObsRuntime.EngineDirectory}.", ex);
            return EngineExitCodes.LibobsLoadFailed;
        }

        if (arguments.SpikeConfigFile is not null)
        {
            return RunSpike(arguments, log);
        }

        var code = EngineExitCodes.Ok;
        try
        {
            new EngineDispatcher().Run(async () => code = await EngineHost.RunAsync(arguments, log));
        }
        catch (EngineStartupException ex)
        {
            log.Error(Category, ex.Message);
            code = ex.ExitCode;
        }

        return code;
    }

    private static int RunSpike(EngineArguments arguments, EngineLog log)
    {
        SpikeConfig config;
        try
        {
            config = SpikeConfig.Load(arguments.SpikeConfigFile!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or FormatException or InvalidOperationException)
        {
            log.Error(Category, "The engine check settings couldn't be read.", ex);
            return EngineExitCodes.BadArguments;
        }

        if (config.Key is not null)
        {
            RelayService.RegisterSecret(config.Key);
        }

        var code = EngineExitCodes.Ok;
        try
        {
            new EngineDispatcher().Run(async () => code = await new SpikeRunner(config, arguments).RunAsync());
        }
        catch (EngineStartupException ex)
        {
            log.Error(Category, ex.Message);
            code = ex.ExitCode;
        }

        return code;
    }
}
