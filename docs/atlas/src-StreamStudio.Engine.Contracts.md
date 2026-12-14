# src/StreamStudio.Engine.Contracts

[All projects](README.md) · [Reading guide](../repository-guide.md)

## src/StreamStudio.Engine.Contracts

| File | How to read it |
|---|---|
| [EngineExitCodes.cs](../../src/StreamStudio.Engine.Contracts/EngineExitCodes.cs) | Exit codes of StreamStudio.Engine.exe, so the app can explain what went wrong in plain words. Declares EngineExitCodes. |
| [StreamStudio.Engine.Contracts.csproj](../../src/StreamStudio.Engine.Contracts/StreamStudio.Engine.Contracts.csproj) | Build definition for StreamStudio.Engine.Contracts. |

## src/StreamStudio.Engine.Contracts/FaceLooks

| File | How to read it |
|---|---|
| [FaceLook.cs](../../src/StreamStudio.Engine.Contracts/FaceLooks/FaceLook.cs) | A makeup and touch-up look: which effects are on and how each one is set. It reads and writes the same JSON file as ReelForge's editor ( kind "face-look", version 1), so a look made in one app works in the other. Declares FaceLookWho, FaceLook. |
| [FaceLookPresets.cs](../../src/StreamStudio.Engine.Contracts/FaceLooks/FaceLookPresets.cs) | The looks both apps ship. A preset replaces the whole look; anything it doesn't list is off with its defaults. The figures match ReelForge's presets, apart from the lash styles, lower lashes and waterline, which only this app has. Declares FaceLookPreset, FaceLookPresets. |
| [FaceLookSchema.cs](../../src/StreamStudio.Engine.Contracts/FaceLooks/FaceLookSchema.cs) | Every setting of a face look. The look file, the controls in both apps and the live video effect are all built from this one list, so a setting only has to be described here. The names are the keys of the shared JSON file. Declares FaceLookGroup, FaceLookFieldKind, FaceLookField, FaceLookFeature, FaceLookSchema. |
| [MakeupFilterSettings.cs](../../src/StreamStudio.Engine.Contracts/FaceLooks/MakeupFilterSettings.cs) | The makeup filter's own settings in the video engine: the video-filter kind, the names of its settings and what they may be. The app writes them and the engine reads them, so both use these. Declares MakeupFilterSettings. |

## src/StreamStudio.Engine.Contracts/GameCapture

| File | How to read it |
|---|---|
| [GameCaptureFilePins.cs](../../src/StreamStudio.Engine.Contracts/GameCapture/GameCaptureFilePins.cs) | Game capture's hook files from the official OBS Studio 32.2.2 Windows zip (the one the built-in engine already downloads). Declares GameCaptureFile, GameCaptureFilePins. |

## src/StreamStudio.Engine.Contracts/Ipc

| File | How to read it |
|---|---|
| [EngineChannel.cs](../../src/StreamStudio.Engine.Contracts/Ipc/EngineChannel.cs) | One end of the app ↔ engine connection, used the same way on both sides: send requests and await their answers, answer the other side's requests, and send or receive events. Declares EngineChannel, EngineIncomingRequest. |
| [EngineExceptions.cs](../../src/StreamStudio.Engine.Contracts/Ipc/EngineExceptions.cs) | The engine answered a request with an error. Code is an EngineStatus value. Declares EngineRequestException, EngineDisconnectedException. |
| [EngineFrames.cs](../../src/StreamStudio.Engine.Contracts/Ipc/EngineFrames.cs) | How messages travel over the engine pipe: a 4-byte little-endian length, then that many bytes of UTF-8 JSON. Declares EngineFrames. |
| [EngineMessages.cs](../../src/StreamStudio.Engine.Contracts/Ipc/EngineMessages.cs) | Encodes and decodes the three message shapes. Everything is written with Utf8JsonWriter and read as JsonElement, never with reflection-based serialization, because the engine is trimmed. Declares EngineMessages, EngineMessageKind, EngineMessage. |
| [EnginePipe.cs](../../src/StreamStudio.Engine.Contracts/Ipc/EnginePipe.cs) | The named pipe between the app and the engine. The app creates it (only the current Windows user can open it, and only one connection is allowed) and starts the engine with its name; each side then checks the process at the other end is the one it expects, so nothing else on... Declares EnginePipe. |
| [EngineProtocol.cs](../../src/StreamStudio.Engine.Contracts/Ipc/EngineProtocol.cs) | The app ↔ engine protocol. The engine answers the same requests (and raises the same events) as obs-websocket 5, for the subset Stream Studio uses, so the app's OBS screens run unchanged on either engine. Declares EngineProtocol, EngineEventSubscription. |
| [EngineStatus.cs](../../src/StreamStudio.Engine.Contracts/Ipc/EngineStatus.cs) | Result codes for engine requests. They are obs-websocket 5's RequestStatus values, so the app's existing OBS code (which already understands them) works the same against the built-in engine. Declares EngineStatus. |

## src/StreamStudio.Engine.Contracts/Json

| File | How to read it |
|---|---|
| [JsonRead.cs](../../src/StreamStudio.Engine.Contracts/Json/JsonRead.cs) | Reads one field of a JSON object, never throwing for a field that's missing or holds something unexpected. The readers differ in what they give back then, so each caller picks the one whose answer it relies on. Anything that isn't an object has no fields. Declares JsonRead. |

## src/StreamStudio.Engine.Contracts/Preview

| File | How to read it |
|---|---|
| [PreviewBufferLayout.cs](../../src/StreamStudio.Engine.Contracts/Preview/PreviewBufferLayout.cs) | Layout of the shared-memory block the engine writes preview frames into. The app hands the same block to the page (WebView2 shared buffer), which draws the latest frame on a canvas. Every header field is a little-endian uint so the page can read them with a Uint32Array . Declares PreviewBufferLayout. |
| [PreviewBufferReader.cs](../../src/StreamStudio.Engine.Contracts/Preview/PreviewBufferReader.cs) | Reads the latest preview frame from a block written by PreviewBufferWriter. Declares PreviewFrame, PreviewBufferReader. |
| [PreviewBufferWriter.cs](../../src/StreamStudio.Engine.Contracts/Preview/PreviewBufferWriter.cs) | Writes preview frames into a shared-memory block laid out as PreviewBufferLayout. Declares PreviewBufferWriter. |
| [PreviewClock.cs](../../src/StreamStudio.Engine.Contracts/Preview/PreviewClock.cs) | The clock preview frames are stamped with (see PreviewBufferLayout.FrameTimeMsOffset). Declares PreviewClock. |

## src/StreamStudio.Engine.Contracts/Secrets

| File | How to read it |
|---|---|
| [WebAddressSecrets.cs](../../src/StreamStudio.Engine.Contracts/Secrets/WebAddressSecrets.cs) | Keeps private web addresses (a Streamlabs widget's link carries her account token) out of plain text in the engine's scenes.json, logs and screens. Declares WebAddressSecrets. |

## src/StreamStudio.Engine.Contracts/Sources

| File | How to read it |
|---|---|
| [WebPageSources.cs](../../src/StreamStudio.Engine.Contracts/Sources/WebPageSources.cs) | Web pages in her scenes that TikTok's own picture treats differently from the normal picture. Declares WebPageSources. |
