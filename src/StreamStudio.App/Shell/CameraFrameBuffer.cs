using System.IO.MemoryMappedFiles;
using StreamStudio.Core.Engine;
using StreamStudio.Engine.Contracts.Preview;

namespace StreamStudio.App.Shell;

/// <summary>
/// The memory the engine draws the camera window's picture into (laid out like the main preview's, see
/// <see cref="PreviewBufferLayout"/>), and the event it sets after each frame. Neither has a name, so no other program
/// can open them; the engine is handed its own copies through <see cref="IEngineFrameFeed.SetBuffer"/>.
/// </summary>
internal sealed unsafe class CameraFrameBuffer : IDisposable
{
    /// <summary>The biggest picture the engine draws into it: 1080p, the most a stream shows.</summary>
    public const int CapacityWidth = 1920;
    public const int CapacityHeight = 1080;

    private readonly object _gate = new();
    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _view;
    private readonly EventWaitHandle _signal;
    private RegisteredWaitHandle? _watch;
    private bool _disposed;

    public CameraFrameBuffer()
    {
        var length = PreviewBufferLayout.TotalSize(CapacityWidth, CapacityHeight);
        MemoryMappedFile? file = null;
        MemoryMappedViewAccessor? view = null;
        EventWaitHandle? signal = null;
        var acquired = false;
        try
        {
            file = MemoryMappedFile.CreateNew(null, length, MemoryMappedFileAccess.ReadWrite);
            view = file.CreateViewAccessor(0, length, MemoryMappedFileAccess.Read);
            byte* pointer = null;
            view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
            acquired = true;
            signal = new EventWaitHandle(false, EventResetMode.AutoReset);
            Reader = new PreviewBufferReader(pointer + view.PointerOffset, length);
            Info = new FrameFeedBufferInfo(
                file.SafeMemoryMappedFileHandle.DangerousGetHandle(),
                length,
                CapacityWidth,
                CapacityHeight,
                signal.SafeWaitHandle.DangerousGetHandle());
        }
        catch
        {
            if (acquired)
            {
                view!.SafeMemoryMappedViewHandle.ReleasePointer();
            }

            view?.Dispose();
            file?.Dispose();
            signal?.Dispose();
            throw;
        }

        _file = file;
        _view = view;
        _signal = signal;
    }

    /// <summary>Reads the latest picture. Use it only while this is open.</summary>
    public PreviewBufferReader Reader { get; }

    /// <summary>The handles for <see cref="IEngineFrameFeed.SetBuffer"/>, valid while this is open.</summary>
    public FrameFeedBufferInfo Info { get; }

    /// <summary>Calls <paramref name="frameArrived"/>, on a pool thread, each time the engine finishes a frame.</summary>
    public void Watch(Action frameArrived)
    {
        ArgumentNullException.ThrowIfNull(frameArrived);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _watch?.Unregister(null);
            _watch = ThreadPool.RegisterWaitForSingleObject(_signal, (_, _) => frameArrived(), null, Timeout.Infinite, executeOnlyOnce: false);
        }
    }

    /// <summary>No more calls once this returns, apart from one that may already be running.</summary>
    public void StopWatching()
    {
        lock (_gate)
        {
            _watch?.Unregister(null);
            _watch = null;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _watch?.Unregister(null);
            _watch = null;
        }

        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _view.Dispose();
        _file.Dispose();
        _signal.Dispose();
    }
}
