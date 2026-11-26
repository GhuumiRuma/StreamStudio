using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;
using StreamStudio.Core.Common;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.Core.Engine;

/// <summary>The memory the camera window reads its picture from, and the event the engine sets after each frame.</summary>
/// <param name="Handle">
/// Its file-mapping handle in this process. <see cref="IEngineFrameFeed.SetBuffer"/> keeps its own copy, so the caller
/// may close this one any time after that call returns.
/// </param>
/// <param name="Length">Its size in bytes.</param>
/// <param name="CapacityWidth">The largest picture it holds (see PreviewBufferLayout).</param>
/// <param name="CapacityHeight">The largest picture it holds.</param>
/// <param name="Signal">An auto-reset event in this process, set by the engine after each frame. Copied the same way.</param>
public sealed record FrameFeedBufferInfo(IntPtr Handle, long Length, int CapacityWidth, int CapacityHeight, IntPtr Signal);

/// <summary>What the camera window shows: one input (her camera) by name, the whole picture viewers see, or nothing.</summary>
public sealed record FrameFeedChoice(string? SourceName, bool WholePicture)
{
    public static FrameFeedChoice Nothing { get; } = new(null, false);

    public static FrameFeedChoice Picture { get; } = new(null, true);

    public static FrameFeedChoice Source(string name) => new(name, false);
}

public enum FrameFeedStatus
{
    /// <summary>No camera window is open, or the built-in engine isn't running.</summary>
    Off,

    /// <summary>The engine is being given the window's memory.</summary>
    Starting,

    /// <summary>The engine draws into the window (black while what it shows has no picture).</summary>
    Running,

    /// <summary>
    /// The engine runs, but the chosen camera isn't one of its sources (it was deleted). The engine says when one by
    /// that name is back (Undo brings it back that way), and shows it.
    /// </summary>
    SourceMissing,

    /// <summary>
    /// The engine couldn't take the window's memory, or can't draw into it; opening the window again, or the next
    /// engine (after a restart), gets another try.
    /// </summary>
    Failed,
}

/// <summary>
/// The camera window's picture from the built-in engine: the engine draws her camera, or the whole picture,
/// into memory the window shares and sets an event after each frame, about 30 times a second and never bigger than
/// the window. The camera itself stays with the engine, so another app can show it by capturing the window.
/// <see cref="INotifyChanged.Changed"/> is raised (on any thread) when <see cref="Status"/> changes.
/// </summary>
public interface IEngineFrameFeed : INotifyChanged
{
    FrameFeedStatus Status { get; }

    /// <summary>For the window: its memory and event, or null once it closes. Keeps its own handles to both.</summary>
    void SetBuffer(FrameFeedBufferInfo? buffer);

    /// <summary>What the window shows. Safe to call often: the engine only hears about changes.</summary>
    void SetChoice(FrameFeedChoice choice);

    /// <summary>
    /// The window's picture area in screen pixels: the engine never sends a bigger picture. Sizes under 2 pixels are
    /// ignored, so a window that's briefly tiny keeps its last size.
    /// </summary>
    void SetMaxSize(int width, int height);
}

/// <summary>Hands the camera window's memory to each engine that starts and tells it what to draw there.</summary>
public sealed partial class EngineFrameFeedService : IEngineFrameFeed, IDisposable
{
    private const uint DuplicateSameAccess = 2;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly IEngineSupervisor _supervisor;
    private readonly ILogger<EngineFrameFeedService> _logger;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private SharedFeed? _buffer;
    private bool _bufferLost;
    private Wanted _wanted = new(FrameFeedChoice.Nothing, 0, 0);
    private bool _resend;
    private EngineConnection? _attachedTo;
    private SharedFeed? _attachedBuffer;
    private Wanted? _sent;
    private EngineConnection? _failedOn;
    private EngineChannel? _listening;
    private long _lastFeedId;
    private long _feedId;
    private EngineConnection? _feedOn;
    private SharedFeed? _feedBuffer;
    private FrameFeedStatus _status;
    private bool _queued;
    private bool _disposed;

    public EngineFrameFeedService(IEngineSupervisor supervisor, ILogger<EngineFrameFeedService> logger)
    {
        _supervisor = supervisor;
        _logger = logger;
        _supervisor.Connected += OnConnected;
        _supervisor.StatusChanged += OnStatusChanged;
    }

    public event EventHandler? Changed;

    public FrameFeedStatus Status { get { lock (_sync) return _status; } }

    /// <summary>Completes when the work queued so far has reached the engine (for tests).</summary>
    internal Task Settled { get; private set; } = Task.CompletedTask;

    public void SetBuffer(FrameFeedBufferInfo? buffer)
    {
        lock (_sync)
        {
            if (_disposed || Equals(_buffer?.Info, buffer))
            {
                return;
            }
        }

        SharedFeed? copy = null;
        if (buffer is not null)
        {
            SafeFileHandle? memory = null;
            try
            {
                memory = Duplicate(buffer.Handle);
                copy = new SharedFeed(buffer, memory, new SafeWaitHandle(DuplicateRaw(buffer.Signal), ownsHandle: true));
            }
            catch (Win32Exception ex)
            {
                memory?.Dispose();
                _logger.LogWarning(ex, "Couldn't keep the camera window's memory; it stays black.");
            }
        }

        SharedFeed? old;
        lock (_sync)
        {
            if (_disposed)
            {
                copy?.Dispose();
                return;
            }

            old = _buffer;
            _buffer = copy;
            _bufferLost = buffer is not null && copy is null;
            _failedOn = null;
        }

        // An engine being handed the old handles right now holds a reference, so they're closed once that finishes.
        old?.Dispose();
        QueueSync();
    }

    public void SetChoice(FrameFeedChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            if (_wanted.Choice == choice)
            {
                // The camera was missing: it may be back now (added again, or a copy brought over).
                if (_status != FrameFeedStatus.SourceMissing)
                {
                    return;
                }

                _resend = true;
            }
            else
            {
                _wanted = _wanted with { Choice = choice };
            }
        }

        QueueSync();
    }

    public void SetMaxSize(int width, int height)
    {
        if (width < 2 || height < 2)
        {
            return;
        }

        lock (_sync)
        {
            if (_disposed || (_wanted.MaxWidth == width && _wanted.MaxHeight == height))
            {
                return;
            }

            _wanted = _wanted with { MaxWidth = width, MaxHeight = height };
        }

        QueueSync();
    }

    private void OnConnected(object? sender, EngineConnection connection) => QueueSync();

    private void OnStatusChanged(object? sender, EventArgs e) => QueueSync();

    /// <summary>Runs one sync soon. Changes made before it starts are all picked up by it (a resize drag sends a few, not hundreds).</summary>
    private void QueueSync()
    {
        lock (_sync)
        {
            if (_disposed || _queued)
            {
                return;
            }

            _queued = true;
            Settled = Task.Run(SyncAsync);
        }
    }

    /// <summary>
    /// Brings the engine in line with the window: its memory handed over once per engine, told what to draw whenever
    /// that changes, and told to stop once the window closes.
    /// </summary>
    private async Task SyncAsync()
    {
        await _syncGate.WaitAsync().ConfigureAwait(false);
        try
        {
            EngineConnection? connection;
            SharedFeed? buffer;
            Wanted wanted;
            bool resend;
            bool lost;
            EngineConnection? stopOn = null;
            lock (_sync)
            {
                // Read after taking the gate and clearing the flag, so a change made from here on (the engine
                // connecting too) queues another sync.
                _queued = false;
                if (_disposed)
                {
                    return;
                }

                connection = _supervisor.Current;
                buffer = _buffer;
                wanted = _wanted;
                resend = _resend;
                _resend = false;
                lost = _bufferLost;
                if (_attachedTo is { } attached && (buffer is null || !ReferenceEquals(attached, connection) || !attached.IsOpen))
                {
                    if (buffer is null && ReferenceEquals(attached, connection) && attached.IsOpen)
                    {
                        stopOn = attached;
                    }

                    _attachedTo = null;
                    _attachedBuffer = null;
                    _sent = null;
                }
            }

            if (stopOn is not null)
            {
                await StopAsync(stopOn).ConfigureAwait(false);
            }

            if (buffer is null || connection is not { IsOpen: true })
            {
                SetStatus(lost ? FrameFeedStatus.Failed : FrameFeedStatus.Off);
                return;
            }

            if (ReferenceEquals(_failedOn, connection))
            {
                SetStatus(FrameFeedStatus.Failed);
                return;
            }

            if (!ReferenceEquals(_attachedTo, connection) || !ReferenceEquals(_attachedBuffer, buffer))
            {
                await StartAsync(connection, buffer, wanted).ConfigureAwait(false);
            }
            else if (resend || _sent != wanted)
            {
                await SendChoiceAsync(connection, wanted).ConfigureAwait(false);
            }
        }
        finally
        {
            _syncGate.Release();
        }
    }

    private async Task StartAsync(EngineConnection connection, SharedFeed buffer, Wanted wanted)
    {
        SetStatus(FrameFeedStatus.Starting);
        try
        {
            Listen(connection.Channel);
            var data = ChoiceData(wanted);
            var (memory, signal) = ShareWith(connection, buffer);
            data["handle"] = memory;
            data["signal"] = signal;
            data["width"] = buffer.Info.CapacityWidth;
            data["height"] = buffer.Info.CapacityHeight;
            data["length"] = buffer.Info.Length;
            long feed;
            lock (_sync)
            {
                // What the engine later says about this picture carries this number, so news about an older one is ignored.
                feed = ++_lastFeedId;
                _feedId = feed;
                _feedOn = connection;
                _feedBuffer = buffer;
            }

            data["feed"] = feed;
            var reply = await connection.Channel.RequestAsync(EngineProtocol.StartFrameFeed, data, RequestTimeout).ConfigureAwait(false);
            lock (_sync)
            {
                _attachedTo = connection;
                _attachedBuffer = buffer;
                _sent = wanted;
            }

            _logger.LogInformation("Shared the camera window's memory with the video engine.");
            SetStatus(Found(reply) ? FrameFeedStatus.Running : FrameFeedStatus.SourceMissing);
        }
        catch (Exception ex) when (IsEngineProblem(ex))
        {
            bool current;
            lock (_sync)
            {
                // A new engine (after a restart), or the window opened again, gets another try.
                current = ReferenceEquals(_buffer, buffer);
                if (current)
                {
                    _failedOn = connection;
                }
            }

            if (current)
            {
                _logger.LogWarning(ex, "Couldn't share the camera window with the video engine; it stays black.");
                SetStatus(FrameFeedStatus.Failed);
            }
        }
    }

    private async Task SendChoiceAsync(EngineConnection connection, Wanted wanted)
    {
        try
        {
            var reply = await connection.Channel.RequestAsync(EngineProtocol.SetFrameFeed, ChoiceData(wanted), RequestTimeout).ConfigureAwait(false);
            lock (_sync) _sent = wanted;
            SetStatus(Found(reply) ? FrameFeedStatus.Running : FrameFeedStatus.SourceMissing);
        }
        catch (Exception ex) when (IsEngineProblem(ex))
        {
            // The next change (another camera, a resize, the engine restarting) tries again.
            lock (_sync) _sent = null;
            _logger.LogWarning(ex, "Couldn't tell the video engine what the camera window shows.");
        }
    }

    private async Task StopAsync(EngineConnection connection)
    {
        try
        {
            await connection.Channel.RequestAsync(EngineProtocol.StopFrameFeed, null, RequestTimeout).ConfigureAwait(false);
            _logger.LogInformation("The camera window closed; the video engine stopped drawing it.");
        }
        catch (Exception ex) when (IsEngineProblem(ex))
        {
            _logger.LogWarning(ex, "Couldn't tell the video engine the camera window closed.");
        }
    }

    private void Listen(EngineChannel channel)
    {
        lock (_sync)
        {
            if (_disposed || ReferenceEquals(_listening, channel))
            {
                return;
            }

            if (_listening is not null)
            {
                _listening.EventReceived -= OnEngineEvent;
            }

            _listening = channel;
            channel.EventReceived += OnEngineEvent;
        }
    }

    /// <summary>
    /// On the engine's read loop: keep it quick. The engine says when her camera went or came back (the window then
    /// asks it again, so the answer is in step with what it was last told), or that it can't draw the window any more.
    /// </summary>
    private void OnEngineEvent(string type, JsonElement data)
    {
        if (!string.Equals(type, EngineProtocol.FrameFeedChanged, StringComparison.Ordinal)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("feed", out var feed)
            || feed.ValueKind != JsonValueKind.Number
            || !feed.TryGetInt64(out var id))
        {
            return;
        }

        var failed = data.TryGetProperty("failed", out var flag) && flag.ValueKind == JsonValueKind.True;
        lock (_sync)
        {
            // Not about a picture started before the latest one, nor (once it failed) a window that has closed since.
            if (_disposed || id != _feedId || (failed && !ReferenceEquals(_buffer, _feedBuffer)))
            {
                return;
            }

            if (failed)
            {
                _failedOn = _feedOn;
            }
            else
            {
                _resend = true;
            }
        }

        if (failed)
        {
            _logger.LogWarning("The video engine can't draw the camera window any more; it stays black.");
        }

        QueueSync();
    }

    private static JsonObject ChoiceData(Wanted wanted)
    {
        var data = new JsonObject { ["program"] = wanted.Choice.SourceName is null && wanted.Choice.WholePicture };
        if (wanted.Choice.SourceName is { } name)
        {
            data["sourceName"] = name;
        }

        if (wanted.MaxWidth >= 2 && wanted.MaxHeight >= 2)
        {
            data["maxWidth"] = wanted.MaxWidth;
            data["maxHeight"] = wanted.MaxHeight;
        }

        return data;
    }

    private static bool Found(JsonElement reply) =>
        reply.ValueKind == JsonValueKind.Object && reply.TryGetProperty("found", out var found) && found.ValueKind == JsonValueKind.True;

    private static bool IsEngineProblem(Exception ex) =>
        ex is EngineRequestException or TimeoutException or IOException or InvalidOperationException or ObjectDisposedException or Win32Exception or JsonException;

    private void SetStatus(FrameFeedStatus status)
    {
        lock (_sync)
        {
            if (_status == status || _disposed)
            {
                return;
            }

            _status = status;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        SharedFeed? buffer;
        EngineChannel? listening;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            buffer = _buffer;
            _buffer = null;
            listening = _listening;
            _listening = null;
        }

        _supervisor.Connected -= OnConnected;
        _supervisor.StatusChanged -= OnStatusChanged;
        if (listening is not null)
        {
            listening.EventReceived -= OnEngineEvent;
        }

        buffer?.Dispose();
    }

    /// <summary>
    /// Gives the engine its own copies of the window's memory and event, keeping ours open until both are copied (the
    /// window may close meanwhile). Both or neither: a copy made before the other fails is closed again there.
    /// </summary>
    private static (long Memory, long Signal) ShareWith(EngineConnection connection, SharedFeed buffer)
    {
        var memoryAdded = false;
        var signalAdded = false;
        try
        {
            buffer.Memory.DangerousAddRef(ref memoryAdded);
            buffer.Signal.DangerousAddRef(ref signalAdded);
            var memory = connection.ShareHandle(buffer.Memory.DangerousGetHandle());
            try
            {
                return (memory, connection.ShareHandle(buffer.Signal.DangerousGetHandle()));
            }
            catch
            {
                connection.UnshareHandle(memory);
                throw;
            }
        }
        finally
        {
            if (signalAdded)
            {
                buffer.Signal.DangerousRelease();
            }

            if (memoryAdded)
            {
                buffer.Memory.DangerousRelease();
            }
        }
    }

    private static SafeFileHandle Duplicate(IntPtr handle) => new(DuplicateRaw(handle), ownsHandle: true);

    private static IntPtr DuplicateRaw(IntPtr handle)
    {
        var self = GetCurrentProcess();
        if (!DuplicateHandle(self, handle, self, out var copy, 0, false, DuplicateSameAccess))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        return copy;
    }

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetCurrentProcess();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DuplicateHandle(
        IntPtr sourceProcess,
        IntPtr sourceHandle,
        IntPtr targetProcess,
        out IntPtr targetHandle,
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint options);

    /// <summary>What the window wants drawn: the choice, and its picture area (0 until it says).</summary>
    private sealed record Wanted(FrameFeedChoice Choice, int MaxWidth, int MaxHeight);

    /// <summary>Our own handles to the window's memory and event, and what the window said about them.</summary>
    private sealed record SharedFeed(FrameFeedBufferInfo Info, SafeHandle Memory, SafeHandle Signal) : IDisposable
    {
        public void Dispose()
        {
            Memory.Dispose();
            Signal.Dispose();
        }
    }
}
