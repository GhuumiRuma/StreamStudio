# src/StreamStudio.KickWebhook

[All projects](README.md) · [Reading guide](../repository-guide.md)

## src/StreamStudio.KickWebhook

| File | How to read it |
|---|---|
| [.gitignore](../../src/StreamStudio.KickWebhook/.gitignore) | Names and paths Git should leave out of the working tree index. |
| [KickDelivery.cs](../../src/StreamStudio.KickWebhook/KickDelivery.cs) | Declares IKickDeliveryLease, IKickDeliveryStore, IKickMessageSender, KickDelivery. Methods to explore: SendAsync. |
| [KickDeliveryStore.cs](../../src/StreamStudio.KickWebhook/KickDeliveryStore.cs) | Declares KickDeliveryStore. Methods to explore: AcquireAsync, Receipt. |
| [KickEvent.cs](../../src/StreamStudio.KickWebhook/KickEvent.cs) | Declares KickEventDecision, KickEvent. Methods to explore: Check. |
| [KickNegotiate.cs](../../src/StreamStudio.KickWebhook/KickNegotiate.cs) | Declares KickNegotiate. Methods to explore: NegotiateAsync. |
| [KickPublicKey.cs](../../src/StreamStudio.KickWebhook/KickPublicKey.cs) | Declares KickPublicKey. Methods to explore: GetAsync, KeyResponse, KeyData. |
| [KickSignalRSender.cs](../../src/StreamStudio.KickWebhook/KickSignalRSender.cs) | Declares KickSignalRSender. Methods to explore: SendAsync, DisposeAsync. |
| [KickSignature.cs](../../src/StreamStudio.KickWebhook/KickSignature.cs) | Declares KickSignature. Methods to explore: Verify. |
| [KickWebhook.cs](../../src/StreamStudio.KickWebhook/KickWebhook.cs) | Declares KickWebhook. Methods to explore: ReceiveAsync, Header, Result. |
| [Program.cs](../../src/StreamStudio.KickWebhook/Program.cs) | Starts the Azure Functions host and registers its services. |
| [StreamStudio.KickWebhook.csproj](../../src/StreamStudio.KickWebhook/StreamStudio.KickWebhook.csproj) | Build definition for StreamStudio.KickWebhook. |
| [host.json](../../src/StreamStudio.KickWebhook/host.json) | Runtime configuration for the Azure Functions host. |

## src/StreamStudio.KickWebhook/Properties

| File | How to read it |
|---|---|
| [launchSettings.json](../../src/StreamStudio.KickWebhook/Properties/launchSettings.json) | Local launch profile for the webhook project. |
