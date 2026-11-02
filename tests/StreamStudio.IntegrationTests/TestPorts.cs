using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace StreamStudio.IntegrationTests;

/// <summary>
/// Ports for the newer end-to-end tests: 127.0.0.1 only, inside 19600-19699 by default, so Windows Firewall never asks
/// and nothing is reachable from the network. When several test runs share a PC, STREAMSTUDIO_TEST_PORT_BASE moves a
/// run into another block up to 19999 (19800-19899 is the chat stand-in's) and STREAMSTUDIO_TEST_PORT_COUNT narrows its
/// range; a run never leaves its block of 100.
/// </summary>
public static class TestPorts
{
    public const int First = 19600;
    public const int Last = 19699;
    public const int Highest = 19999;
    private const int Block = 100;

    public static int Next(ISet<int> used)
    {
        ArgumentNullException.ThrowIfNull(used);
        var start = Math.Clamp(Read("STREAMSTUDIO_TEST_PORT_BASE", First), First, Highest);
        var blockEnd = First + ((start - First) / Block * Block) + Block - 1;
        var count = Read("STREAMSTUDIO_TEST_PORT_COUNT", blockEnd - start + 1);
        var end = Math.Clamp(start + count - 1, start, blockEnd);
        for (var port = start; port <= end; port++)
        {
            if (used.Contains(port) || !IsFree(port)) continue;
            used.Add(port);
            return port;
        }

        throw new InvalidOperationException($"No free 127.0.0.1 port between {start} and {end}.");
    }

    private static bool IsFree(int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static int Read(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
}
