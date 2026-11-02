using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Tests.Presentation.Studio;

public sealed class StudioPresenterTests
{
    [Fact]
    public void NavPillDoesNotSayLiveWhenOnlyDestinationIsRetrying()
    {
        var relay = new RelayStatus(RelayPhase.Live, null, null, [Destination("twitch", "Twitch", DestinationPhase.Retrying, null)], null, []);
        var pill = StudioPresenter.NavPill(relay, ReadyTools(), TimeProvider.System);

        Assert.Equal("Not reaching Twitch", pill.Text);
        Assert.Equal("problem", pill.CssClass);
        Assert.Null(pill.Uptime);
    }

    [Fact]
    public void NavPillCountsLiveDestinationsAndUsesEarliestLiveUptime()
    {
        var now = new DateTimeOffset(2026, 10, 2, 12, 0, 0, TimeSpan.Zero);
        var time = new FakeTimeProvider(now);
        var relay = new RelayStatus(RelayPhase.Live, now.AddMinutes(-5), null,
        [
            Destination("twitch", "Twitch", DestinationPhase.Live, now.AddMinutes(-12).AddSeconds(-4)),
            Destination("youtube", "YouTube", DestinationPhase.Live, now.AddMinutes(-5)),
        ], null, []);

        var pill = StudioPresenter.NavPill(relay, ReadyTools(), time);

        Assert.Equal("● Live on 2 of 2", pill.Text);
        Assert.Equal("12:04", pill.Uptime);
        Assert.Equal("live", pill.CssClass);
    }

    [Theory]
    [InlineData(5, "0:05")]
    [InlineData(724, "12:04")]
    [InlineData(3723, "1:02:03")]
    public void FormatDurationUsesClockLikeText(int seconds, string expected) =>
        Assert.Equal(expected, StudioPresenter.FormatDuration(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void NavPillCoversConnectingAndNoPlatformBranches()
    {
        var connecting = new RelayStatus(RelayPhase.Live, null, null, [Destination("twitch", "Twitch", DestinationPhase.Connecting, null)], null, []);
        Assert.Equal("Connecting…", StudioPresenter.NavPill(connecting, ReadyTools(), TimeProvider.System).Text);

        var none = new RelayStatus(RelayPhase.Live, null, null, [Destination("twitch", "Twitch", DestinationPhase.Off, null)], null, []);
        Assert.Equal("No platform is on", StudioPresenter.NavPill(none, ReadyTools(), TimeProvider.System).Text);
    }

    private static DestinationStatus Destination(string id, string name, DestinationPhase phase, DateTimeOffset? liveSince) =>
        new(id, name, DestinationKind.Twitch, DestinationMode.Copy, phase, liveSince, null, null, 0, null, null, null, false, null);

    [Fact]
    public void OverlayOfferNamesTheOneSceneWithoutTheOverlay()
    {
        var state = OverlayState(("Just Chatting", true), ("Browser", false));

        var offer = StudioPresenter.OverlayOffer(state);

        Assert.NotNull(offer);
        Assert.Contains("\"Browser\"", offer.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Just Chatting", offer.Message, StringComparison.Ordinal);
        Assert.Equal("Add the overlay to every scene", offer.ButtonText);
        Assert.Equal(["Browser"], offer.Scenes);
    }

    [Fact]
    public void OverlayOfferSaysWhenNoSceneHasTheOverlay()
    {
        var offer = StudioPresenter.OverlayOffer(OverlayState(("Gaming", false), ("Starting soon", false)));
        Assert.NotNull(offer);
        Assert.Contains("any of your scenes", offer.Message, StringComparison.Ordinal);

        var single = StudioPresenter.OverlayOffer(OverlayState(("Scene", false)));
        Assert.NotNull(single);
        Assert.Contains("your scene yet", single.Message, StringComparison.Ordinal);
        Assert.Equal("Add the overlay", single.ButtonText);
    }

    [Fact]
    public void OverlayOfferListsSeveralScenesAndHidesWhenNotWanted()
    {
        var state = OverlayState(("Live", true), ("Browser", false), ("Game", false));

        var offer = StudioPresenter.OverlayOffer(state);
        Assert.NotNull(offer);
        Assert.Contains("\"Browser\" and \"Game\"", offer.Message, StringComparison.Ordinal);

        Assert.Null(StudioPresenter.OverlayOffer(state, ["Browser", "Game"]));
        Assert.NotNull(StudioPresenter.OverlayOffer(state, ["Browser"]));
        Assert.Null(StudioPresenter.OverlayOffer(OverlayState(("Live", true), ("Browser", true))));
        Assert.Null(StudioPresenter.OverlayOffer(state with { Loading = true }));
        Assert.Null(StudioPresenter.OverlayOffer(state with { Connected = false }));
    }

    [Fact]
    public void WhatsNewShowsOnceAfterSetupAndOffersToStopOpeningObs()
    {
        var upgraded = new AppSettings { FirstRunCompleted = true };

        var view = StudioPresenter.WhatsNew(upgraded);
        Assert.NotNull(view);
        Assert.True(view.OffersTurnOff);
        Assert.Contains("in the background", view.Message, StringComparison.Ordinal);

        Assert.Null(StudioPresenter.WhatsNew(new AppSettings { FirstRunCompleted = false }));
        Assert.Null(StudioPresenter.WhatsNew(new AppSettings { FirstRunCompleted = true, Obs = new ObsSettings { BackgroundObsNoticeShown = true } }));
    }

    [Theory]
    [InlineData(false, "127.0.0.1")]
    [InlineData(true, "192.168.1.20")]
    public void WhatsNewDoesNotPromiseToOpenObsWhenItWont(bool launch, string host)
    {
        var settings = new AppSettings { FirstRunCompleted = true, Obs = new ObsSettings { LaunchObsOnStart = launch, Host = host } };

        var view = StudioPresenter.WhatsNew(settings);

        Assert.NotNull(view);
        Assert.False(view.OffersTurnOff);
        Assert.DoesNotContain("background", view.Message, StringComparison.Ordinal);
    }

    private static ObsStudioState OverlayState(params (string Name, bool HasOverlay)[] scenes)
    {
        const string overlay = "Stream Studio Overlay";
        var list = scenes.Select((s, index) => new ObsScene(s.Name, index, s.HasOverlay
            ? [new ObsSceneItem(1, overlay, "browser_source", ObsSourceKind.Overlay, 0, true, true, false, ObsTransform.Identity)]
            : [])).ToArray();
        return ObsStudioState.Disconnected(overlay) with { Connected = true, Scenes = list, ProgramScene = list[0].Name };
    }

    private static ToolsStatus ReadyTools() => new(ToolsState.Ready, "mediamtx", "ffmpeg", false, null);
}

