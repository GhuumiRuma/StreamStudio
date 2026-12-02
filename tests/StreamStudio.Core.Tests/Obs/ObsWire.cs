using System.Text.Json;

namespace StreamStudio.Core.Tests.Obs;

/// <summary>Checks what the fake OBS (or the built-in engine in front of it) received, request by request.</summary>
internal static class ObsWire
{
    /// <summary>
    /// Checks every request since the last check, in order: its type, then exactly what it asked, as it arrived. One
    /// request a line in <paramref name="expected"/>.
    /// </summary>
    public static void AssertSent(FakeObsServer server, string expected)
    {
        var sent = server.RequestsInOrder.Select(r => Line(r.Type, r.Payload)).ToArray();
        server.ClearRequests();
        Assert.Equal(expected.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), sent);
    }

    public static string Line(string type, JsonElement payload) => $"{type} {payload.GetRawText()}";
}
