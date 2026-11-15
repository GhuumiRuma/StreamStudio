using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace StreamStudio.Engine.Interop;

/// <summary>UTF-8 helpers for the libobs C API.</summary>
internal static unsafe class Utf8
{
    private static readonly ConcurrentDictionary<string, nint> s_permanent = new(StringComparer.Ordinal);

    /// <summary>Reads a NUL-terminated UTF-8 string owned by libobs; null pointers read as an empty string.</summary>
    public static string Read(nint ptr) => ptr == 0 ? string.Empty : Marshal.PtrToStringUTF8(ptr) ?? string.Empty;

    public static string Read(byte* ptr) => Read((nint)ptr);

    /// <summary>A NUL-terminated UTF-8 string owned by libobs, without copying it; a null pointer is empty.</summary>
    public static ReadOnlySpan<byte> View(nint ptr) => ptr == 0 ? default : MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)ptr);

    /// <summary>Reads a string, keeping null pointers as null.</summary>
    public static string? ReadOrNull(nint ptr) => ptr == 0 ? null : Marshal.PtrToStringUTF8(ptr);

    /// <summary>
    /// Returns a native UTF-8 copy of <paramref name="value"/> that is never freed. Use it only for the handful
    /// of constant strings libobs keeps a pointer to (type ids, the graphics module name); copies are shared.
    /// </summary>
    public static nint Permanent(string value) => s_permanent.GetOrAdd(value, static v => Allocate(v));

    /// <summary>Allocates a native UTF-8 copy to free with <see cref="Free"/>.</summary>
    public static nint Allocate(string? value)
    {
        if (value is null)
        {
            return 0;
        }

        var length = Encoding.UTF8.GetByteCount(value);
        var buffer = (byte*)NativeMemory.Alloc((nuint)length + 1);
        Encoding.UTF8.GetBytes(value, new Span<byte>(buffer, length));
        buffer[length] = 0;
        return (nint)buffer;
    }

    public static void Free(nint ptr)
    {
        if (ptr != 0)
        {
            NativeMemory.Free((void*)ptr);
        }
    }
}
