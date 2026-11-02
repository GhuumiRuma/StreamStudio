using System.ComponentModel;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Runtime;

/// <summary>A mapped block of shared memory that preview frames are written into.</summary>
internal sealed unsafe class PreviewMemory : IDisposable
{
    private readonly MemoryMappedFile? _file;
    private readonly MemoryMappedViewAccessor? _view;
    private nint _mapping;
    private byte* _pointer;

    private PreviewMemory(MemoryMappedFile file, long length)
    {
        _file = file;
        try
        {
            _view = file.CreateViewAccessor(0, length, MemoryMappedFileAccess.ReadWrite);
            _view.SafeMemoryMappedViewHandle.AcquirePointer(ref _pointer);
            _pointer += _view.PointerOffset;
            Length = length;
        }
        catch
        {
            _view?.Dispose();
            file.Dispose();
            throw;
        }
    }

    private PreviewMemory(nint mapping, byte* pointer, long length)
    {
        _mapping = mapping;
        _pointer = pointer;
        Length = length;
    }

    public byte* Pointer => _pointer;

    public long Length { get; }

    /// <summary>Creates a new named block in this Windows session. Fails if the name is taken.</summary>
    public static PreviewMemory CreateNew(string name, long length) =>
        new(MemoryMappedFile.CreateNew(name, length, MemoryMappedFileAccess.ReadWrite), length);

    /// <summary>Opens a block another process created.</summary>
    public static PreviewMemory OpenExisting(string name, long length) =>
        new(MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.ReadWrite), length);

    /// <summary>
    /// Maps a file-mapping handle the app duplicated into this process (the WebView2 shared buffer the preview
    /// canvas reads). Takes ownership of the handle: it is closed on failure and on <see cref="Dispose"/>.
    /// </summary>
    public static PreviewMemory FromHandle(nint mapping, long length)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        var view = Win32.MapViewOfFile(mapping, Win32.FILE_MAP_READ | Win32.FILE_MAP_WRITE, 0, 0, (nuint)length);
        if (view == 0)
        {
            var error = Marshal.GetLastPInvokeError();
            Win32.CloseHandle(mapping);
            throw new Win32Exception(error, "The preview's shared memory couldn't be mapped.");
        }

        return new PreviewMemory(mapping, (byte*)view, length);
    }

    public void Dispose()
    {
        if (_mapping != 0)
        {
            if (_pointer != null)
            {
                Win32.UnmapViewOfFile((nint)_pointer);
                _pointer = null;
            }

            Win32.CloseHandle(_mapping);
            _mapping = 0;
            return;
        }

        if (_pointer != null)
        {
            _pointer = null;
            _view?.SafeMemoryMappedViewHandle.ReleasePointer();
        }

        _view?.Dispose();
        _file?.Dispose();
    }
}
