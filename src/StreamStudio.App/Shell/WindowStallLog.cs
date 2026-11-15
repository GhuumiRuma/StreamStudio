using System.Diagnostics;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Shell;

namespace StreamStudio.App.Shell;

/// <summary>
/// Writes to the log when the window stops answering for five seconds or more (when Windows would call it "Not
/// responding") and when it answers again, so a freeze can be matched with what Stream Studio was doing at the time.
/// It asks the window for a moment of its time once a second, from a thread of its own.
/// </summary>
internal sealed class WindowStallLog : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Threshold = TimeSpan.FromSeconds(5);

    private readonly Dispatcher _dispatcher;
    private readonly ILogger _logger;
    private readonly StallWatch _watch = new(Threshold);
    private readonly ManualResetEventSlim _stop = new(false);
    private readonly Action _answer;

    private WindowStallLog(Dispatcher dispatcher, ILogger logger)
    {
        _dispatcher = dispatcher;
        _logger = logger;
        _answer = () => _watch.Answered(Stopwatch.GetTimestamp());
    }

    public static WindowStallLog Start(Dispatcher dispatcher, ILogger logger)
    {
        var log = new WindowStallLog(dispatcher, logger);
        new Thread(log.Watch) { IsBackground = true, Name = "Stream Studio window stall log" }.Start();
        return log;
    }

    public void Dispose() => _stop.Set();

    private void Watch()
    {
        try
        {
            while (!_stop.Wait(Interval) && !_dispatcher.HasShutdownStarted)
            {
                var check = _watch.Check(Stopwatch.GetTimestamp());
                if (check.StalledFor is { } stalled)
                {
                    _logger.LogWarning("The window hasn't answered for {Seconds:0.0} seconds (Windows calls this \"Not responding\").", stalled.TotalSeconds);
                }

                if (check.AnsweredAfter is { } after)
                {
                    _logger.LogWarning("The window answered again after {Seconds:0.0} seconds.", after.TotalSeconds);
                }

                if (check.Ask)
                {
                    _dispatcher.BeginInvoke(DispatcherPriority.Send, _answer);
                }
            }
        }
        catch (Exception ex)
        {
            // Nothing may escape this thread: that would end Stream Studio.
            _logger.LogDebug(ex, "Stopped watching whether the window answers");
        }
    }
}
