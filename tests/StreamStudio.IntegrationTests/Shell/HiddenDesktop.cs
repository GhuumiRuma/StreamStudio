using System.Collections.Concurrent;
using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// A desktop of the test's own that is never shown: the copies of Stream Studio (and OBS) under test open their windows
/// there, so nothing appears, takes focus or makes a sound on the real desktop, which may be captured live. Window
/// messages are sent from a thread that sits on this desktop.
/// </summary>
internal sealed class HiddenDesktop : IDisposable
{
    private readonly nint _handle;
    private readonly Thread _thread;
    private readonly BlockingCollection<Action> _work = [];
    private bool _disposed;

    public HiddenDesktop()
    {
        Name = "ss031-e2e-" + Guid.NewGuid().ToString("N")[..12];
        _handle = E2ENative.CreateDesktop(Name, 0, 0, 0, E2ENative.DesktopAccess, 0);
        if (_handle == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Couldn't create the test's hidden desktop.");
        }

        FullName = E2ENative.WindowStationName() + "\\" + Name;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() =>
        {
            if (!E2ENative.SetThreadDesktop(_handle))
            {
                ready.TrySetException(new Win32Exception(Marshal.GetLastPInvokeError(), "Couldn't move the test's thread to its hidden desktop."));
                return;
            }

            ready.TrySetResult();
            foreach (var item in _work.GetConsumingEnumerable())
            {
                item();
            }
        })
        {
            IsBackground = true,
            Name = "Hidden test desktop",
        };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
        ready.Task.GetAwaiter().GetResult();
    }

    public string Name { get; }

    /// <summary>"WinSta0\name", for STARTUPINFO.lpDesktop.</summary>
    public string FullName { get; }

    public IReadOnlyList<nint> Windows() => E2ENative.DesktopWindows(_handle);

    /// <summary>Runs <paramref name="work"/> on the thread that sits on this desktop.</summary>
    public Task<T> RunAsync<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _work.Add(() =>
        {
            try
            {
                done.TrySetResult(work());
            }
            catch (Exception ex)
            {
                done.TrySetException(ex);
            }
        });
        return done.Task;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _work.CompleteAdding();
        _thread.Join(TimeSpan.FromSeconds(15));
        E2ENative.CloseDesktop(_handle);
        _work.Dispose();
    }
}

/// <summary>Ports for the test's copies, only ever from 127.0.0.1:19500-19599 and never one in use.</summary>
internal static class TestPorts
{
    public const int First = 19500;
    public const int Last = 19599;
    private static readonly Lock Gate = new();
    private static int _cursor = Random.Shared.Next(First, Last + 1);

    public static int Next()
    {
        lock (Gate)
        {
            var properties = IPGlobalProperties.GetIPGlobalProperties();
            var busy = new HashSet<int>(properties.GetActiveTcpListeners().Select(e => e.Port));
            busy.UnionWith(properties.GetActiveTcpConnections().Select(c => c.LocalEndPoint.Port));
            busy.UnionWith(properties.GetActiveUdpListeners().Select(e => e.Port));
            for (var tried = 0; tried <= Last - First; tried++)
            {
                var port = _cursor;
                _cursor = _cursor >= Last ? First : _cursor + 1;
                if (!busy.Contains(port) && CanListen(port))
                {
                    return port;
                }
            }

            throw new InvalidOperationException("No free port in 127.0.0.1:19500-19599.");
        }
    }

    private static bool CanListen(int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
