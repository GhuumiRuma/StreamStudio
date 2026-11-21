using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Contracts.Preview;
using StreamStudio.Engine.Frontend;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Requests;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Session;

/// <summary>
/// The camera window's picture: her camera, or the whole picture, drawn into memory the app shares, so a
/// window in the app can show it for another app (TikTok LIVE Studio) to capture. The camera stays with this engine.
/// </summary>
internal sealed partial class EngineSession
{
    private PreviewMemory? _feedMemory;
    private PreviewBufferWriter? _feedWriter;
    private FrameFeedRenderer? _frameFeed;
    private nint _feedSignal;
    private string? _feedSourceName;
    private bool _feedProgram;
    private int _feedMaxWidth = int.MaxValue;
    private int _feedMaxHeight = int.MaxValue;
    private long _feedId;
    private bool _feedFound;

    private void RegisterFrameFeed()
    {
        _router.Add(EngineProtocol.StartFrameFeed, StartFrameFeed, RouteFlags.Hidden);
        _router.Add(EngineProtocol.SetFrameFeed, SetFrameFeed, RouteFlags.Hidden);
        _router.Add(EngineProtocol.StopFrameFeed, StopFrameFeed, RouteFlags.AnyTime | RouteFlags.Hidden);
    }

    private unsafe JsonNode? StartFrameFeed(RequestArgs args)
    {
        var handle = (nint)args.Long("handle", 1, long.MaxValue);
        nint signal;
        int width;
        int height;
        long length;
        long feedId;
        try
        {
            signal = (nint)args.Long("signal", 1, long.MaxValue);
        }
        catch
        {
            Win32.CloseHandle(handle);
            throw;
        }

        try
        {
            width = (int)args.Long("width", 16, 3840);
            height = (int)args.Long("height", 16, 2160);
            length = args.Long("length", 1, long.MaxValue);
            if (length < PreviewBufferLayout.TotalSize(width, height))
            {
                throw new RequestFailure(EngineStatus.InvalidRequestField, "The camera window's buffer is too small for that picture size.");
            }

            feedId = args.Contains("feed") ? args.Long("feed", 1, long.MaxValue) : 0;
            ReadFrameFeedChoice(args);
        }
        catch
        {
            Win32.CloseHandle(handle);
            Win32.CloseHandle(signal);
            throw;
        }

        DetachFrameFeed();
        _feedId = feedId;
        PreviewMemory memory;
        try
        {
            memory = PreviewMemory.FromHandle(handle, length);
        }
        catch
        {
            Win32.CloseHandle(signal);
            throw;
        }

        try
        {
            _feedWriter = new PreviewBufferWriter(memory.Pointer, memory.Length, width, height);
        }
        catch
        {
            memory.Dispose();
            Win32.CloseHandle(signal);
            throw;
        }

        _feedMemory = memory;
        _feedSignal = signal;
        if (_runtime is { Started: true })
        {
            ObsVideoInfo info;
            if (!Obs.obs_get_video_info(&info))
            {
                info = default;
            }

            var feed = new FrameFeedRenderer(_feedWriter, _feedSignal, info);
            feed.Failed += OnFrameFeedFailed;
            feed.Start();
            _frameFeed = feed;
        }

        _feedFound = ApplyFrameFeed();
        return new JsonObject { ["found"] = _feedFound };
    }

    private JsonNode? SetFrameFeed(RequestArgs args)
    {
        ReadFrameFeedChoice(args);
        _feedFound = ApplyFrameFeed();
        return new JsonObject { ["found"] = _feedFound };
    }

    private JsonNode? StopFrameFeed(RequestArgs args)
    {
        DetachFrameFeed();
        return null;
    }

    private void ReadFrameFeedChoice(RequestArgs args)
    {
        var name = args.OptionalString("sourceName");
        var program = args.OptionalBool("program") ?? false;
        var maxWidth = args.Contains("maxWidth") ? (int)args.Long("maxWidth", 2, int.MaxValue) : int.MaxValue;
        var maxHeight = args.Contains("maxHeight") ? (int)args.Long("maxHeight", 2, int.MaxValue) : int.MaxValue;
        _feedSourceName = string.IsNullOrEmpty(name) ? null : name;
        _feedProgram = _feedSourceName is null && program;
        _feedMaxWidth = maxWidth;
        _feedMaxHeight = maxHeight;
    }

    /// <summary>Points the picture at what the app chose. False when the chosen input isn't there (any more).</summary>
    private bool ApplyFrameFeed()
    {
        if (_frameFeed is not { } feed)
        {
            return false;
        }

        if (_feedSourceName is not { } name)
        {
            feed.SetSource(0, _feedProgram, _feedMaxWidth, _feedMaxHeight);
            return true;
        }

        using var source = new SourceRef(Obs.obs_get_source_by_name(name));
        var found = !source.IsNull && !Obs.obs_source_removed(source) && Obs.obs_source_get_type(source) == ObsSourceType.Input;
        feed.SetSource(found ? source.Handle : 0, false, _feedMaxWidth, _feedMaxHeight);
        return found;
    }

    /// <summary>
    /// A removed input (deleted, or freed with its last scene item) stops being drawn now, rather than when the app
    /// next says what to show, so the picture doesn't keep it counted as showing (a camera set to turn off when it
    /// isn't showing stays on while it's counted). The app hears that her camera is gone.
    /// </summary>
    private void ForgetFrameFeedInput(string name)
    {
        if (string.Equals(_feedSourceName, name, StringComparison.Ordinal))
        {
            RefreshFrameFeed();
        }
    }

    /// <summary>An input added under the chosen name (Undo brings a deleted camera back that way) shows at once.</summary>
    private void FrameFeedInputCreated(nint source)
    {
        if (_feedSourceName is { } name && string.Equals(ObsObjects.Name(source), name, StringComparison.Ordinal))
        {
            RefreshFrameFeed();
        }
    }

    /// <summary>
    /// A renamed input is still the same camera: the picture keeps showing it. One renamed to the chosen name (which
    /// is free, so that camera is gone) shows instead.
    /// </summary>
    private void RenameFrameFeedInput(string name, string newName)
    {
        if (string.Equals(_feedSourceName, name, StringComparison.Ordinal))
        {
            _feedSourceName = newName;
        }
        else if (string.Equals(_feedSourceName, newName, StringComparison.Ordinal))
        {
            RefreshFrameFeed();
        }
    }

    /// <summary>Looks for the chosen input again, and tells the app when that changes whether it's there.</summary>
    private void RefreshFrameFeed()
    {
        if (_frameFeed is null)
        {
            return;
        }

        var found = ApplyFrameFeed();
        if (found != _feedFound)
        {
            _feedFound = found;
            SendFrameFeedChanged(failed: false);
        }
    }

    /// <summary>On libobs's graphics thread, so it only queues telling the app.</summary>
    private void OnFrameFeedFailed(FrameFeedRenderer renderer) =>
        _dispatcher.Post(_ =>
        {
            // Not about a picture that's been replaced or stopped since, nor once the dispatcher has finished.
            if (_dispatcher.IsDispatcherThread && ReferenceEquals(renderer, _frameFeed))
            {
                SendFrameFeedChanged(failed: true);
            }
        }, null);

    /// <summary>What the app hears about the picture without asking (see <see cref="EngineProtocol.FrameFeedChanged"/>).</summary>
    private void SendFrameFeedChanged(bool failed)
    {
        if (_shuttingDown)
        {
            return;
        }

        var data = new JsonObject { ["feed"] = _feedId, ["found"] = _feedFound };
        if (_feedSourceName is { } name)
        {
            data["sourceName"] = name;
        }

        if (failed)
        {
            data["failed"] = true;
        }

        _channel.SendEvent(EngineProtocol.FrameFeedChanged, data);
    }

    /// <summary>After a video reset: how often frames go out follows the new frame rate.</summary>
    private unsafe void UpdateFrameFeedVideo()
    {
        ObsVideoInfo info;
        if (_frameFeed is { } feed && Obs.obs_get_video_info(&info))
        {
            feed.UpdateVideo(info);
        }
    }

    private void DetachFrameFeed()
    {
        _frameFeed?.Dispose();
        _frameFeed = null;
        _feedWriter = null;
        _feedMemory?.Dispose();
        _feedMemory = null;
        if (_feedSignal != 0)
        {
            Win32.CloseHandle(_feedSignal);
            _feedSignal = 0;
        }
    }
}
