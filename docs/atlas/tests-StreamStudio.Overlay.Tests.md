# tests/StreamStudio.Overlay.Tests

[All projects](README.md) · [Reading guide](../repository-guide.md)

## tests/StreamStudio.Overlay.Tests

| File | How to read it |
|---|---|
| [OverlayAlertTests.cs](../../tests/StreamStudio.Overlay.Tests/OverlayAlertTests.cs) | Alerts on the overlay (0.12.0): the popup goes to the stream page and the in-app preview; the sound goes where soundboard sounds go (on stream, or only in the app), under the alert's id so skipping it stops it. Declares OverlayAlertTests. |
| [OverlayFeedTests.cs](../../tests/StreamStudio.Overlay.Tests/OverlayFeedTests.cs) | The in-app listeners of the overlay feed: the previews and the preview's sound player. Each hears its own feed from the moment it subscribes until it lets go or keeps failing. Declares OverlayFeedTests. |
| [OverlayTests.cs](../../tests/StreamStudio.Overlay.Tests/OverlayTests.cs) | Declares OverlayEndpointTests, OverlayFixture, TestWebSocket, FakeSecretStore, FakeRuntimeInfo, FakeLiveScene, FakeChatFeed, FakeMediaLibrary. Methods to explore: OverlayPageRequiresLocalHostTokenAndStrictHeaders, AssetsAreAllowListedAndTyped, PlatformLogosAreServedAndTwitchEmotesAreAllowed. |
| [PreviewAudioQueueTests.cs](../../tests/StreamStudio.Overlay.Tests/PreviewAudioQueueTests.cs) | Declares PreviewAudioQueueTests. Methods to explore: Queue, A\_message\_before\_the\_player\_is\_ready\_plays\_once\_it\_is\_and\_in\_order, Messages\_after\_it\_is\_ready\_play\_straight\_away. |
| [StreamStudio.Overlay.Tests.csproj](../../tests/StreamStudio.Overlay.Tests/StreamStudio.Overlay.Tests.csproj) | Build definition for StreamStudio.Overlay.Tests. References: StreamStudio.Overlay.csproj. |
