using System.Diagnostics;
using StreamStudio.Engine.Contracts;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Runtime;
using StreamStudio.Engine.Session;

namespace StreamStudio.Engine.Hosting;

/// <summary>
/// Serves Stream Studio over its named pipe until the app says goodbye, the pipe breaks or the app goes away. In the
/// last two cases the engine still stops the stream, saves the scenes and shuts libobs down before it exits.
/// </summary>
internal static class EngineHost
{
    private const string Category = "host";
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    public static async Task<int> RunAsync(EngineArguments arguments, EngineLog log)
    {
        var dispatcher = EngineDispatcher.Instance ?? throw new InvalidOperationException("The engine must run on its dispatcher.");
        Stream pipe;
        try
        {
            pipe = await EnginePipe.ConnectAsync(arguments.PipeName!, arguments.ParentProcessId, ConnectTimeout, CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException)
        {
            log.Error(Category, "Stream Studio's pipe couldn't be reached.", ex);
            return EngineExitCodes.IpcFailed;
        }

        await using (pipe)
        {
            var channel = new EngineChannel(pipe);
            await using (channel)
            {
                var session = new EngineSession(channel, dispatcher, arguments);
                channel.Start();
                log.Info(Category, "Connected to Stream Studio.");

                var appExited = WaitForParentAsync(arguments.ParentProcessId);
                var ended = await Task.WhenAny(session.Finished, channel.Completion, appExited);
                if (ended != session.Finished)
                {
                    log.Warn(Category, ended == appExited
                        ? "Stream Studio went away without saying goodbye; shutting down."
                        : "The pipe to Stream Studio closed; shutting down.");
                    await session.CleanUpAsync();
                }

                channel.Close();
            }
        }

        return EngineExitCodes.Ok;
    }

    private static Task WaitForParentAsync(int processId)
    {
        try
        {
            var parent = Process.GetProcessById(processId);
            return WaitAsync(parent);
        }
        catch (ArgumentException)
        {
            // Already gone.
            return Task.CompletedTask;
        }

        static async Task WaitAsync(Process process)
        {
            using (process)
            {
                await process.WaitForExitAsync();
            }
        }
    }
}
