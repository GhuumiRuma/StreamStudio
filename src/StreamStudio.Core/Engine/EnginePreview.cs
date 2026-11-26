using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;
using StreamStudio.Core.Common;
using StreamStudio.Core.Obs;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.Core.Engine;

/// <summary>The shared memory the page reads the engine's picture from (the window creates it as a WebView2 shared buffer).</summary>
/// <param name="Handle">
/// Its file-mapping handle in this process. <see cref="IEnginePreview.SetBuffer"/> keeps its own copy, so the caller
/// may close this one any time after that call returns.
/// </param>
/// <param name="Length">Its size in bytes.</param>
/// <param name="CapacityWidth">The largest picture it holds (see PreviewBufferLayout).</param>
/// <param name="CapacityHeight">The largest picture it holds.</param>
public sealed record PreviewBufferInfo(IntPtr Handle, long Length, int CapacityWidth, int CapacityHeight);

/// <summary>What the page and the window say to each other about the live picture (see wwwroot/js/engine-preview.js).</summary>
public static class EnginePreviewMessages
{
    /// <summary>The page asks for the shared memory (it has a canvas and no memory yet).</summary>
    public const string Ready = "ss-preview:ready";

    /// <summary>The page reports how drawing went (JSON after the prefix), about every 30 seconds while it draws.</summary>
    public const string StatsPrefix = "ss-preview:stats:";

    /// <summary>The window's shared buffer carries this as its <c>additionalData.kind</c>.</summary>
    public const string BufferKind = "ss-preview";
}

/// <summary>Which live pictures the engine's own picture can stand in for.</summary>
public static class EnginePicture
{
    /// <summary>
    /// True when the engine's picture is what a live picture of <paramref name="sceneName"/> (null = what viewers see)
    /// should show: the engine draws what viewers see, or in "preview before viewers see it" mode the scene being
    /// prepared. Any other scene is pictured with snapshots.
    /// </summary>
    public static bool Shows(ObsStudioState state, string? sceneName)
    {
        if (!state.Connected)
        {
            return false;
        }

        if (state.StudioMode)
        {
            return sceneName is not null && string.Equals(sceneName, state.PreviewScene, StringComparison.Ordinal);
        }

        return state.ProgramScene is not null && (sceneName is null || string.Equals(sceneName, state.ProgramScene, StringComparison.Ordinal));
    }
}

/// <summary>
/// The built-in engine's live picture, drawn by the page on a canvas about 30 times a second straight from shared
/// memory (no screenshots, no network). The engine only draws it while a canvas is on screen and the window is
/// visible, and drawing it never slows the stream: it's a separate small copy of the picture.
/// <see cref="INotifyChanged.Changed"/> is raised (on any thread) when <see cref="Available"/> may have changed.
/// </summary>
public interface IEnginePreview : INotifyChanged
{
    /// <summary>True when the page can draw the engine's picture: the built-in engine runs and has the shared memory.</summary>
    bool Available { get; }

    /// <summary>A canvas showing the picture is on the page. Dispose it when the canvas goes away.</summary>
    IDisposable Show();

    /// <summary>For the window: the shared memory the page reads, or null once it's gone. Keeps its own handle to it.</summary>
    void SetBuffer(PreviewBufferInfo? buffer);
}

/// <summary>Hands the page's shared memory to each engine that starts and tells it when to draw.</summary>
public sealed partial class EnginePreviewService : IEnginePreview, IDisposable
{
    private const uint DuplicateSameAccess = 2;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly IEngineSupervisor _supervisor;
    private readonly IAppVisibility _visibility;
    private readonly ILogger<EnginePreviewService> _logger;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private SharedMemory? _buffer;
    private EngineConnection? _attachedTo;
    private SharedMemory? _attachedBuffer;
    private bool? _sentActive;
    private EngineConnection? _failedOn;
    private int _viewers;
    private bool _available;
    private bool _disposed;

    public EnginePreviewService(IEngineSupervisor supervisor, IAppVisibility visibility, ILogger<EnginePreviewService> logger)
    {
        _supervisor = supervisor;
        _visibility = visibility;
        _logger = logger;
        _supervisor.Connected += OnConnected;
        _supervisor.StatusChanged += OnStateChanged;
        _visibility.Changed += OnStateChanged;
    }

    public event EventHandler? Changed;

    public bool Available { get { lock (_sync) return _available; } }

    /// <summary>Completes when the work queued so far has reached the engine (for tests).</summary>
    internal Task Settled { get; private set; } = Task.CompletedTask;

    public IDisposable Show()
    {
        bool first;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            first = ++_viewers == 1;
        }

        if (first)
        {
            QueueSync();
        }

        return new Viewer(this);
    }

    public void SetBuffer(PreviewBufferInfo? buffer)
    {
        lock (_sync)
        {
            if (_disposed || Equals(_buffer?.Info, buffer))
            {
                return;
            }
        }

        SharedMemory? copy = null;
        if (buffer is not null)
        {
            try
            {
                copy = new SharedMemory(buffer, Duplicate(buffer.Handle));
            }
            catch (Win32Exception ex)
            {
                _logger.LogWarning(ex, "Couldn't keep the live picture's memory; Studio shows slower snapshots instead.");
            }
        }

        SharedMemory? old;
        lock (_sync)
        {
            if (_disposed)
            {
                copy?.Handle.Dispose();
                return;
            }

            old = _buffer;
            _buffer = copy;
            _failedOn = null;
        }

        // An engine being handed the old memory right now holds a reference, so it's closed once that finishes.
        old?.Handle.Dispose();
        QueueSync();
    }

    private void Hide()
    {
        bool last;
        lock (_sync)
        {
            if (_viewers == 0)
            {
                return;
            }

            last = --_viewers == 0;
        }

        if (last)
        {
            QueueSync();
        }
    }

    private void OnConnected(object? sender, EngineConnection connection) => QueueSync();

    private void OnStateChanged(object? sender, EventArgs e) => QueueSync();

    private void QueueSync()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            Settled = Task.Run(SyncAsync);
        }
    }

    /// <summary>Brings the engine in line with what the page needs: the memory attached once per engine, drawing only while seen.</summary>
    private async Task SyncAsync()
    {
        await _syncGate.WaitAsync().ConfigureAwait(false);
        EngineConnection? connection = null;
        SharedMemory? buffer = null;
        try
        {
            connection = _supervisor.Current;
            bool active;
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                buffer = _buffer;
                active = _viewers > 0 && _visibility.IsVisible;
                if (!ReferenceEquals(_attachedTo, connection) || connection is not { IsOpen: true })
                {
                    _attachedTo = null;
                    _attachedBuffer = null;
                    _sentActive = null;
                }
            }

            if (connection is not { IsOpen: true } || buffer is null || ReferenceEquals(_failedOn, connection))
            {
                SetAvailable(false);
                return;
            }

            if (!ReferenceEquals(_attachedTo, connection) || !ReferenceEquals(_attachedBuffer, buffer))
            {
                var handle = ShareWith(connection, buffer.Handle);
                await connection.Channel.RequestAsync(
                    EngineProtocol.AttachPreview,
                    new JsonObject { ["handle"] = handle, ["width"] = buffer.Info.CapacityWidth, ["height"] = buffer.Info.CapacityHeight, ["length"] = buffer.Info.Length },
                    RequestTimeout).ConfigureAwait(false);
                lock (_sync)
                {
                    _attachedTo = connection;
                    _attachedBuffer = buffer;
                    _sentActive = null;
                }

                _logger.LogInformation("Shared the live picture's memory with the video engine.");
            }

            if (_sentActive != active)
            {
                await connection.Channel.RequestAsync(EngineProtocol.SetPreviewActive, new JsonObject { ["active"] = active }, RequestTimeout).ConfigureAwait(false);
                lock (_sync) _sentActive = active;
            }

            SetAvailable(connection.IsOpen);
        }
        catch (Exception ex) when (ex is EngineRequestException or TimeoutException or IOException or InvalidOperationException or ObjectDisposedException or Win32Exception or JsonException)
        {
            bool attached;
            bool current;
            lock (_sync)
            {
                attached = connection is not null && ReferenceEquals(_attachedTo, connection);
                current = ReferenceEquals(_buffer, buffer);
                if (attached)
                {
                    // Only pausing or resuming failed: the next change (a canvas, the window) tries again.
                    _sentActive = null;
                }
                else if (current)
                {
                    // The picture falls back to snapshots; a new engine (after a restart) gets another try.
                    _failedOn = connection;
                }
            }

            if (attached)
            {
                _logger.LogWarning(ex, "Couldn't pause or resume the live picture in the video engine.");
                SetAvailable(connection!.IsOpen);
            }
            else if (current)
            {
                _logger.LogWarning(ex, "Couldn't share the live picture with the video engine; Studio shows slower snapshots instead.");
                SetAvailable(false);
            }
        }
        finally
        {
            _syncGate.Release();
        }
    }

    private void SetAvailable(bool available)
    {
        lock (_sync)
        {
            if (_available == available)
            {
                return;
            }

            _available = available;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        SharedMemory? buffer;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            buffer = _buffer;
            _buffer = null;
        }

        _supervisor.Connected -= OnConnected;
        _supervisor.StatusChanged -= OnStateChanged;
        _visibility.Changed -= OnStateChanged;
        buffer?.Handle.Dispose();
    }

    /// <summary>Gives the engine its own handle to the memory, keeping ours open while it's copied.</summary>
    private static long ShareWith(EngineConnection connection, SafeHandle handle)
    {
        var added = false;
        try
        {
            handle.DangerousAddRef(ref added);
            return connection.ShareHandle(handle.DangerousGetHandle());
        }
        finally
        {
            if (added)
            {
                handle.DangerousRelease();
            }
        }
    }

    private static SafeFileHandle Duplicate(IntPtr handle)
    {
        var self = GetCurrentProcess();
        if (!DuplicateHandle(self, handle, self, out var copy, 0, false, DuplicateSameAccess))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        return new SafeFileHandle(copy, ownsHandle: true);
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

    /// <summary>Our own handle to the page's memory, and what the window said about it.</summary>
    private sealed record SharedMemory(PreviewBufferInfo Info, SafeHandle Handle);

    private sealed class Viewer(EnginePreviewService owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.Hide();
            }
        }
    }
}
