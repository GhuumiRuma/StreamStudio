using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace StreamStudio.Engine.Contracts.Ipc;

/// <summary>
/// The named pipe between the app and the engine. The app creates it (only the current Windows user can open it,
/// and only one connection is allowed) and starts the engine with its name; each side then checks the process at
/// the other end is the one it expects, so nothing else on the PC can drive the engine or pose as it.
/// </summary>
[SupportedOSPlatform("windows")]
public static partial class EnginePipe
{
    /// <summary>A fresh, unguessable pipe name.</summary>
    public static string NewName() => $"StreamStudio.Engine.{Environment.ProcessId}.{Guid.NewGuid():N}";

    /// <summary>The app's end. Fails if a pipe with this name already exists.</summary>
    public static NamedPipeServerStream CreateServer(string name) => new(
        name,
        PipeDirection.InOut,
        1,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);

    /// <summary>Waits for the engine to connect and checks it's the process the app started.</summary>
    /// <exception cref="UnauthorizedAccessException">A different process connected.</exception>
    public static async Task AcceptAsync(NamedPipeServerStream server, int expectedClientProcessId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(server);
        await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
        var actual = GetClientProcessId(server);
        if (actual != expectedClientProcessId)
        {
            server.Disconnect();
            throw new UnauthorizedAccessException($"An unexpected program (process {actual}) connected to the video engine pipe.");
        }
    }

    /// <summary>The engine's end: connects and checks the pipe belongs to the app that started it.</summary>
    /// <exception cref="UnauthorizedAccessException">The pipe belongs to a different process.</exception>
    public static async Task<NamedPipeClientStream> ConnectAsync(string name, int expectedServerProcessId, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await client.ConnectAsync(timeout, cancellationToken).ConfigureAwait(false);
            var actual = GetServerProcessId(client);
            if (actual != expectedServerProcessId)
            {
                throw new UnauthorizedAccessException($"The video engine pipe belongs to an unexpected program (process {actual}).");
            }

            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public static int GetClientProcessId(NamedPipeServerStream server) =>
        GetNamedPipeClientProcessId(server.SafePipeHandle, out var id) ? checked((int)id) : throw new Win32Exception(Marshal.GetLastPInvokeError());

    public static int GetServerProcessId(NamedPipeClientStream client) =>
        GetNamedPipeServerProcessId(client.SafePipeHandle, out var id) ? checked((int)id) : throw new Win32Exception(Marshal.GetLastPInvokeError());

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);
}
