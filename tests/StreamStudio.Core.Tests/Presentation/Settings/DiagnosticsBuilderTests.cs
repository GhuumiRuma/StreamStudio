using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Settings;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Tests.Presentation.Settings;

public sealed class DiagnosticsBuilderTests
{
    [Fact]
    public void DiagnosticsMasksSecretsEverywhere()
    {
        const string fakeKey = "live_123456789_FAKEFAKEFAKE";
        var settings = new AppSettings();
        settings.Destinations[0].Enabled = true;
        settings.Destinations[0].ServerUrl = "rtmp://example.test/app";
        var relay = new RelayStatus(RelayPhase.Live, DateTimeOffset.UtcNow, null,
        [
            new DestinationStatus("twitch", "Twitch", DestinationKind.Twitch, DestinationMode.Copy, DestinationPhase.Retrying, null, null, null, 1, null, "bad key " + fakeKey, "ffmpeg says " + fakeKey, true, null),
        ], "problem " + fakeKey, ["warning " + fakeKey]);

        var text = DiagnosticsBuilder.Build(new DiagnosticsSnapshot("1", "Windows", new ToolsStatus(ToolsState.Ready, "m", "f", false, null), relay, ObsStatus.Disconnected, 0, 0, settings, ["log " + fakeKey]), s => (s ?? string.Empty).Replace(fakeKey, "****", StringComparison.Ordinal));

        Assert.DoesNotContain(fakeKey, text, StringComparison.Ordinal);
        Assert.Contains("****", text, StringComparison.Ordinal);
    }
}
