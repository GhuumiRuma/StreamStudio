# src/StreamStudio.Engine

[All projects](README.md) · [Reading guide](../repository-guide.md)

## src/StreamStudio.Engine/Events

| File | How to read it |
|---|---|
| [EventBridge.Scenes.cs](../../src/StreamStudio.Engine/Events/EventBridge.Scenes.cs) | Scene items (obs-websocket's EventHandler\_SceneItems). Declares EventBridge. |
| [EventBridge.Sources.cs](../../src/StreamStudio.Engine/Events/EventBridge.Sources.cs) | Sources, inputs and filters (obs-websocket's EventHandler\_Inputs, \_Scenes and \_Filters). Declares EventBridge. |
| [EventBridge.cs](../../src/StreamStudio.Engine/Events/EventBridge.cs) | Turns libobs signals into obs-websocket 5 events (obs-websocket's EventHandler), so the app sees the same events whichever engine it drives. Signals arrive on libobs threads; events are sent from the dispatcher thread. Declares EventBridge. |
| [IEngineEvents.cs](../../src/StreamStudio.Engine/Events/IEngineEvents.cs) | Where the event bridge and the volume meters send what they see. The session implements it. Declares IEngineEvents. |
| [VolumeMeters.cs](../../src/StreamStudio.Engine/Events/VolumeMeters.cs) | obs-websocket's InputVolumeMeters event: every 50 ms, the levels of each active input with audio, as \[magnitude, peak, input peak\] per channel. libobs' volume meters do the measuring; they exist only while the app wants the event (a mixer is on screen). Declares VolumeMeters. |

## src/StreamStudio.Engine/Frontend

| File | How to read it |
|---|---|
| [AtomicSceneItem.cs](../../src/StreamStudio.Engine/Frontend/AtomicSceneItem.cs) | Adds a source to a scene with its visibility, transform and crop set before the scene draws it, the way obs-websocket does (so it never flashes in the wrong place). Declares AtomicSceneItem. |
| [CollectionStore.cs](../../src/StreamStudio.Engine/Frontend/CollectionStore.cs) | Keeps the scene collection file safe. Changes are saved a couple of seconds after they stop (and at least every ten seconds while they keep coming), written in the background through a temporary file so a crash mid-write never leaves half a file, and every ten minutes the... Declares CollectionStore, CollectionStoreOptions, CollectionReadResult. |
| [EngineSettings.cs](../../src/StreamStudio.Engine/Frontend/EngineSettings.cs) | The engine's own settings: picture size and frame rate, the stream's quality (kept as OBS profile parameters, so the app reads and changes them exactly as it does with OBS), the headphones device and Studio Mode. Declares StreamQuality, EngineSettings, MonitoringDevice, AtomicFile. |
| [ObsEnum.cs](../../src/StreamStudio.Engine/Frontend/ObsEnum.cs) | Lists libobs objects. Each entry carries its own reference, released when the list is disposed, so nothing in the list can disappear while it's being used. Declares ObsEnum. |
| [ObsJson.cs](../../src/StreamStudio.Engine/Frontend/ObsJson.cs) | Moves settings between libobs' obs\_data and System.Text.Json, as JSON text (no reflection). Declares ObsJson. |
| [ObsRef.cs](../../src/StreamStudio.Engine/Frontend/ObsRef.cs) | A libobs reference this code owns; releasing it is what Dispose is for. Declares IObsReleaser, ObsRef, ObsSource, ObsData, ObsDataArray, ObsScene, ObsSceneItem, RefList. |
| [SceneCollection.cs](../../src/StreamStudio.Engine/Frontend/SceneCollection.cs) | Stream Studio's scenes inside libobs, doing the job OBS Studio's main window does for its scene list: the scenes in her order, which one viewers see (program), which one she's preparing in "preview before viewers see it" mode, the transition between them, and loading and... Declares SceneCollection, CollectionLoadSummary. |
| [VerticalPicture.cs](../../src/StreamStudio.Engine/Frontend/VerticalPicture.cs) | TikTok's own picture. Each scene TikTok shows gets a private 1080x1920 twin scene holding the same sources, placed the way the owner arranged them for TikTok or, until she does, exactly where the old centre crop showed them. Declares VerticalPicture. |

## src/StreamStudio.Engine/Hosting

| File | How to read it |
|---|---|
| [EngineArguments.cs](../../src/StreamStudio.Engine/Hosting/EngineArguments.cs) | The engine's command line. The app starts it as StreamStudio.Engine.exe --ss-pipe=NAME --ss-parent=PID --ss-data=DIR --ss-logs=DIR ; the other switches are for checks and tests. Declares EngineArguments. |
| [EngineHost.cs](../../src/StreamStudio.Engine/Hosting/EngineHost.cs) | Serves Stream Studio over its named pipe until the app says goodbye, the pipe breaks or the app goes away. In the last two cases the engine still stops the stream, saves the scenes and shuts libobs down before it exits. Declares EngineHost. |

## src/StreamStudio.Engine/Interop

| File | How to read it |
|---|---|
| [Obs.Canvas.cs](../../src/StreamStudio.Engine/Interop/Obs.Canvas.cs) | Declares ObsCanvasFlags, Obs. Methods to explore: obs\_canvas\_create\_private, obs\_canvas\_release, obs\_canvas\_set\_channel. |
| [Obs.Core.cs](../../src/StreamStudio.Engine/Interop/Obs.Core.cs) | Minimal P/Invoke bindings for libobs 32.2.2 (obs.dll from the pinned OBS Studio 32.2.2 runtime). Every declaration was checked against the 32.2.2 headers; the struct layouts are pinned by tests. Declares Obs. |
| [Obs.Data.cs](../../src/StreamStudio.Engine/Interop/Obs.Data.cs) | Declares Obs. Methods to explore: obs\_data\_create, obs\_data\_create\_from\_json, obs\_data\_create\_from\_json\_file\_safe. |
| [Obs.Frontend.cs](../../src/StreamStudio.Engine/Interop/Obs.Frontend.cs) | Declares Obs. Methods to explore: obs\_source\_get\_monitoring\_type, obs\_source\_get\_audio\_mixers, obs\_source\_enabled. |
| [Obs.Graphics.cs](../../src/StreamStudio.Engine/Interop/Obs.Graphics.cs) | Declares GsBlendType, Obs. Methods to explore: obs\_enter\_graphics, obs\_leave\_graphics, obs\_add\_main\_rendered\_callback. |
| [Obs.Outputs.cs](../../src/StreamStudio.Engine/Interop/Obs.Outputs.cs) | Declares Obs. Methods to explore: obs\_video\_encoder\_create, obs\_audio\_encoder\_create, obs\_encoder\_release. |
| [Obs.Sources.cs](../../src/StreamStudio.Engine/Interop/Obs.Sources.cs) | Declares Obs. Methods to explore: obs\_source\_create, obs\_source\_create\_private, obs\_source\_release. |
| [ObsTypes.cs](../../src/StreamStudio.Engine/Interop/ObsTypes.cs) | Declares VideoFormat, VideoColorSpace, VideoRangeType, ObsScaleType, SpeakerLayout, ObsMonitoringType, ObsBoundsType, ObsPropertyType, ObsComboFormat, ObsComboType, ObsNumberType, ObsTextType, ObsTextInfoType, ObsPathType, ObsEditableListType, ObsGroupType, ObsSourceType, ObsOrderMovement, ObsFaderType, ObsPeakMeterType, ObsTaskType, ObsTransitionMode, ObsBlendingType, GsColorFormat, GsZStencilFormat, GsColorSpace, ObsAllowDirectRender, ObsConst, ObsVideoInfo, ObsAudioInfo2, Vec2, ObsTransformInfo, ObsSceneItemCrop, ObsServiceInfo, ObsSourceInfo. |
| [Utf8.cs](../../src/StreamStudio.Engine/Interop/Utf8.cs) | UTF-8 helpers for the libobs C API. Declares Utf8. |
| [Win32.GameCapture.cs](../../src/StreamStudio.Engine/Interop/Win32.GameCapture.cs) | The read-only registry and token checks game capture's hook-folder guard needs (see GameCaptureHooks). Declares Win32. |
| [Win32.cs](../../src/StreamStudio.Engine/Interop/Win32.cs) | The few Win32 and C runtime functions the engine host needs. Declares Win32. |

## src/StreamStudio.Engine/Makeup

| File | How to read it |
|---|---|
| [FaceAnalyser.cs](../../src/StreamStudio.Engine/Makeup/FaceAnalyser.cs) | Looks at one small picture and works out what the video effect needs to draw a look on the faces in it: it follows the faces, draws their masks into the shared pictures, and keeps a little of what it has learnt about each face from one look to the next (the colour of the... Declares FaceAnalyser. |
| [FaceCell.cs](../../src/StreamStudio.Engine/Makeup/FaceCell.cs) | The rectangle a face's masks are drawn in. It turns with the head, so a face always lands the same way up inside it whatever the tilt, and it is a little roomier than the face so the soft edge of a shape has space to fade out. Declares FaceCell. |
| [FaceFrame.cs](../../src/StreamStudio.Engine/Makeup/FaceFrame.cs) | One look at the picture, as the face thread hands it to the graphics thread: where the faces were, and which cell of the mask pictures holds the masks of each. It never changes once it is made, so both threads can hold the same one. Declares FaceEntry, FaceFrame. |
| [FaceGeometry.cs](../../src/StreamStudio.Engine/Makeup/FaceGeometry.cs) | Sums about the face mesh that the tracker and the masks both need. Declares FaceGeometry. |
| [FaceHandoff.cs](../../src/StreamStudio.Engine/Makeup/FaceHandoff.cs) | Hands the latest look at the picture, and the mask pictures that go with it, from the face thread to the graphics thread without either one waiting for the other or copying them. Declares FaceHandoff. |
| [FaceImageWarp.cs](../../src/StreamStudio.Engine/Makeup/FaceImageWarp.cs) | Turns a patch of the picture into the inputs the face models want. Declares FaceImageWarp. |
| [FaceMasks.cs](../../src/StreamStudio.Engine/Makeup/FaceMasks.cs) | Draws the parts of one face (skin, lips, eyelids, brows and the rest of MaskPlanes) as soft-edged pictures, one number from 0 to 1 per pixel. The video effect looks up each pixel of the camera picture in these to know how much of each touch-up or makeup belongs there. Declares FaceMasks. |
| [FaceModels.cs](../../src/StreamStudio.Engine/Makeup/FaceModels.cs) | The loaded face models. They are shared by every makeup filter, because running a model is safe from several threads and keeping a copy per filter would cost memory for nothing. Declares FaceModelFiles, FaceModels. |
| [FaceRegions.cs](../../src/StreamStudio.Engine/Makeup/FaceRegions.cs) | Which of the face mesh's 478 points make up each part of the face. The mesh is MediaPipe's: its "right" is the person's right, which is the left side of the picture when they face the camera. Declares FaceRegions, EyeLandmarks. |
| [FaceTightness.cs](../../src/StreamStudio.Engine/Makeup/FaceTightness.cs) | How tightly each number of the mesh is made to follow the model, against how still it is held. The eyes get the most slack to follow, because they are small, quick (a blink is over in a tenth of a second) and the places where makeup lagging behind shows most. Declares FaceTightness. |
| [FaceTracker.cs](../../src/StreamStudio.Engine/Makeup/FaceTracker.cs) | Finds the faces in each picture and follows them from one to the next. Declares TrackedFace, FaceTracker. |
| [FaceTypes.cs](../../src/StreamStudio.Engine/Makeup/FaceTypes.cs) | A rectangle in picture pixels. Declares FaceBox, FaceDetection, FaceRoi, FaceLandmarkLayout, IFaceDetector, IFaceLandmarker. |
| [FaceUniforms.cs](../../src/StreamStudio.Engine/Makeup/FaceUniforms.cs) | Turns the faces of the latest look at the picture into the numbers the video effect reads them from, each time the picture is drawn. Declares FaceUniforms. |
| [HoldBackAudio.cs](../../src/StreamStudio.Engine/Makeup/HoldBackAudio.cs) | Keeps speech in step with a camera the makeup holds back: while any makeup filter shows its camera a picture late, every microphone is moved later by the longest such hold-back, and each held camera's own sound by as long as that camera is held back. Declares HoldBackAudio. |
| [LookSchedule.cs](../../src/StreamStudio.Engine/Makeup/LookSchedule.cs) | Decides which of the pictures that get drawn to take a small copy from for the face thread, so that looks at the faces come as often as the rate setting asks, however the pictures happen to fall. Declares LookSchedule. |
| [LookStats.cs](../../src/StreamStudio.Engine/Makeup/LookStats.cs) | Counts how the face thread is keeping up, and says so in the log every few seconds while looks are coming: how many a second, how long each took, and how old the picture was by the time its answer was ready. Declares LookStats. |
| [MakeupEffect.cs](../../src/StreamStudio.Engine/Makeup/MakeupEffect.cs) | The video effect behind the makeup and touch-up filter: one shader that does every touch-up and every kind of makeup, so dragging a slider only changes numbers and never recompiles anything. Declares MakeupEffect, VertInOut. |
| [MakeupFilter.cs](../../src/StreamStudio.Engine/Makeup/MakeupFilter.cs) | The video filter streamstudio\_makeup , "Makeup and touch-up": it finds the faces in a camera (or any other picture) and draws a look on them, live. Declares MakeupFilter. |
| [MakeupInstance.cs](../../src/StreamStudio.Engine/Makeup/MakeupInstance.cs) | One makeup filter on one source. It draws the look with a video effect on the graphics thread, and every so often it takes a small copy of the picture for the face thread to find the faces in. Declares MakeupInstance. |
| [MakeupNotices.cs](../../src/StreamStudio.Engine/Makeup/MakeupNotices.cs) | Picks the makeup problems the owner should hear about out of the engine log. An error line means the effect has stopped or can't start, so her picture may be shown as it is; everything else is for the log only. Declares MakeupNotices. |
| [MakeupSettings.cs](../../src/StreamStudio.Engine/Makeup/MakeupSettings.cs) | What the filter needs from a saved look, worked out once when the look changes, so neither the graphics thread nor the face thread has to read the look itself. It never changes after it is made, so both can hold the same one. Declares MakeupSettings. |
| [MakeupUniforms.cs](../../src/StreamStudio.Engine/Makeup/MakeupUniforms.cs) | How a FaceLook reaches the video effect: one array of float4 registers, every colour in a register of its own and the numbers packed four to a register. The effect reads them through generated names such as L\_lips\_opacity , so a new setting in FaceLookSchema needs no change here. Declares MakeupUniforms. |
| [MakeupWorker.cs](../../src/StreamStudio.Engine/Makeup/MakeupWorker.cs) | The thread that finds the faces for one filter, so the graphics thread never waits for it. The graphics thread writes a small picture into Input when Busy is false and then calls Submit; the answer turns up in Handoff. Declares MakeupWorker. |
| [MaskAtlas.cs](../../src/StreamStudio.Engine/Makeup/MaskAtlas.cs) | The masks of every face in the picture, packed into the four small pictures the video effect reads them from. Declares MaskAtlas. |
| [MaskPlanes.cs](../../src/StreamStudio.Engine/Makeup/MaskPlanes.cs) | The parts of a face the video effect can work on. Each is one channel of one of four mask pictures, and a plane's bit number is its channel number: the first four are the red, green, blue and alpha of the first picture, and so on. The last picture has only two planes in it. Declares MaskPlanes, MaskNeeds, FaceShape, LashStyle, LashStyles. |
| [MaskRaster.cs](../../src/StreamStudio.Engine/Makeup/MaskRaster.cs) | Draws soft-edged shapes into a square mask, one number from 0 to 1 per pixel, and softens them. A shape's edge is worked out from how much of each pixel it really covers, so a thin line stays smooth and doesn't shimmer as the face moves. Declares MaskBlend, MaskRaster. |
| [OcclusionMap.cs](../../src/StreamStudio.Engine/Makeup/OcclusionMap.cs) | Turns the segmentation model's answer into a picture of what is in front of the face: a hand, clothes or an object. Declares OcclusionMap. |
| [OcclusionWorker.cs](../../src/StreamStudio.Engine/Makeup/OcclusionWorker.cs) | Works out what is covering the face, a few times a second, on its own thread so neither the faces nor the picture wait for it. The face thread offers it each picture; it takes one when it is free and enough time has passed. Declares OcclusionHandoff, OcclusionWorker. |
| [OneEuroFilter.cs](../../src/StreamStudio.Engine/Makeup/OneEuroFilter.cs) | Steadies a list of numbers that wobble from one picture to the next. Declares OneEuroFilter. |
| [OrtFaceDetector.cs](../../src/StreamStudio.Engine/Makeup/OrtFaceDetector.cs) | Finds faces with MediaPipe's short-range face detector (BlazeFace): the picture is fitted into a 128 by 128 square, the model proposes 896 boxes and six landmarks each, and overlapping proposals are merged. Declares OrtFaceDetector. |
| [OrtFaceLandmarker.cs](../../src/StreamStudio.Engine/Makeup/OrtFaceLandmarker.cs) | Places MediaPipe's 478-point face mesh on a face with the Face Landmarker model: a square patch around the face, turned so the eyes are level, is fitted into 256 by 256 and the model answers with every point and how sure it is. Declares OrtFaceLandmarker. |
| [OrtPrivacy.cs](../../src/StreamStudio.Engine/Makeup/OrtPrivacy.cs) | Microsoft's ONNX Runtime, which runs the face models, writes usage notes to Windows' diagnostics log (the name of each model it opens, timings, driver names) unless it is told not to. The model's note is written as the model opens, so this has to run before the first one does. Declares OrtPrivacy. |
| [OrtSegmenter.cs](../../src/StreamStudio.Engine/Makeup/OrtSegmenter.cs) | MediaPipe's multi-class selfie segmenter, running on ONNX Runtime. Declares ISegmenter, OrtSegmenter. |
| [SkinColour.cs](../../src/StreamStudio.Engine/Makeup/SkinColour.cs) | Reads the colour of a face's skin from the picture, so the video effect can tell skin from what its mask covers by mistake, such as a fringe, a beard or the rim of a pair of glasses. Declares SkinColour. |
| [TapImage.cs](../../src/StreamStudio.Engine/Makeup/TapImage.cs) | A small copy of the camera picture for the face models: tightly packed RGBA bytes, plus smaller versions made by averaging blocks of pixels, so shrinking a big picture down to the model's size doesn't leave jagged edges. Declares TapImage. |

## src/StreamStudio.Engine/Makeup/Models

| File | How to read it |
|---|---|
| [face_detection_short_range.onnx](../../src/StreamStudio.Engine/Makeup/Models/face_detection_short_range.onnx) | Embedded detector used to locate a face before landmark estimation. |
| [face_landmarker_Nx3x256x256.onnx](../../src/StreamStudio.Engine/Makeup/Models/face_landmarker_Nx3x256x256.onnx) | Embedded landmark model used by the makeup effect. |
| [selfie_multiclass_256x256.onnx](../../src/StreamStudio.Engine/Makeup/Models/selfie_multiclass_256x256.onnx) | See selfie\_multiclass\_256x256.onnx in src/StreamStudio.Engine/Makeup/Models. |

## src/StreamStudio.Engine

| File | How to read it |
|---|---|
| [Program.cs](../../src/StreamStudio.Engine/Program.cs) | The built-in video engine's entry point. It never shows a window: Stream Studio starts it, talks to it over a named pipe and shows its preview. The exit code tells the app what went wrong (EngineExitCodes). Declares Program. |
| [StreamStudio.Engine.csproj](../../src/StreamStudio.Engine/StreamStudio.Engine.csproj) | Build definition for StreamStudio.Engine. References: StreamStudio.Engine.Contracts.csproj. |
| [app.manifest](../../src/StreamStudio.Engine/app.manifest) | Windows process manifest; read alongside the owning project file. |

## src/StreamStudio.Engine/Requests

| File | How to read it |
|---|---|
| [ObsNames.cs](../../src/StreamStudio.Engine/Requests/ObsNames.cs) | The names and numbers obs-websocket 5 uses for libobs values, so the app reads them as it does from OBS. Declares ObsNames. |
| [ObsObjects.cs](../../src/StreamStudio.Engine/Requests/ObsObjects.cs) | libobs objects described the way obs-websocket 5 describes them in responses and events. Declares ObsObjects. |
| [RequestArgs.cs](../../src/StreamStudio.Engine/Requests/RequestArgs.cs) | A request's data, checked the way obs-websocket 5 checks it (Request.cpp): the same status codes and the same comments, so the app's OBS code sees no difference between the built-in engine and OBS itself. Declares RequestArgs. |
| [RequestFailure.cs](../../src/StreamStudio.Engine/Requests/RequestFailure.cs) | A request that couldn't be carried out. The code and comment go back to the app unchanged, and they match what obs-websocket 5 would say, so Stream Studio's OBS code reacts the same way on the built-in engine. Declares RequestFailure, SceneFilter. |
| [RequestRouter.cs](../../src/StreamStudio.Engine/Requests/RequestRouter.cs) | Finds the handler for each request type and runs it on the engine's main thread, turning failures into obs-websocket status codes. Also runs obs-websocket style request batches. Declares RouteFlags, BatchExecution, RequestOutcome, RequestRouter. |
| [TransformArgs.cs](../../src/StreamStudio.Engine/Requests/TransformArgs.cs) | The fields of an obs-websocket sceneItemTransform , applied onto a transform and crop with obs-websocket's ranges and messages. Fields that aren't given keep their current values. Declares TransformArgs. |

## src/StreamStudio.Engine/Runtime

| File | How to read it |
|---|---|
| [DShowDeviceBusyLog.cs](../../src/StreamStudio.Engine/Runtime/DShowDeviceBusyLog.cs) | Declares DShowDeviceBusyLog. Methods to explore: IsBusyLine, SourceName, SourcePrefix. |
| [EncoderSet.cs](../../src/StreamStudio.Engine/Runtime/EncoderSet.cs) | An output's encoders: one for the picture and one or two for the sound, let go of in that order. Use on the dispatcher thread. Declares EncoderSet. |
| [EngineDispatcher.cs](../../src/StreamStudio.Engine/Runtime/EngineDispatcher.cs) | The engine's main thread: one queue that runs our own work, async continuations and libobs "UI tasks" in order, like the Qt main thread in OBS Studio. Every call into libobs that OBS Studio would make from its UI thread is made from here. Declares EngineDispatcher. |
| [EngineLog.cs](../../src/StreamStudio.Engine/Runtime/EngineLog.cs) | The engine's log file ( engine-YYYYMMDD.log in Stream Studio's log folder), written the same way as the app's own logs: one masked line per entry, a new file each day or every 10 MB, files kept for up to 30 days (the app trims them to the number of days chosen in Settings). Declares EngineLogLevel, EngineLog. |
| [FrameFeedRenderer.cs](../../src/StreamStudio.Engine/Runtime/FrameFeedRenderer.cs) | The camera window's picture. After libobs draws each frame of the main canvas, this draws one source (her camera, even when it isn't in the live scene) or the whole picture into a BGRA render target no bigger than the window, copies that to the CPU one frame later (so... Declares FrameFeedRenderer. |
| [GameCaptureHooks.cs](../../src/StreamStudio.Engine/Runtime/GameCaptureHooks.cs) | Runs just before win-capture loads. win-capture's start-up code (init\_hook\_files) copies its hook to the folder it shares with OBS Studio and Streamlabs, and can register its Vulkan layer in the registry, but only when it finds the Vulkan layer file (obs-vulkanNN.json) next... Declares SharedHookPlan, RegistryLookup, IGameCaptureSystem, WindowsGameCaptureSystem, GameCaptureBits, GameCaptureDecision, GameCaptureHooks. |
| [GameCaptureLog.cs](../../src/StreamStudio.Engine/Runtime/GameCaptureLog.cs) | Reads win-capture's game capture log lines (game-capture.c: "\[game-capture: '&lt;source&gt;'\] ...") to tell when a game won't let itself be captured, which is usually anti-cheat, and when capture starts working again. Declares GameCaptureLog. |
| [KnownLibobsMessages.cs](../../src/StreamStudio.Engine/Runtime/KnownLibobsMessages.cs) | libobs warnings and errors that are expected in Stream Studio's engine, written as information with the reason, so the log's real problems stand out. Only exact messages are matched. Declares KnownLibobsMessages. |
| [LogMasker.cs](../../src/StreamStudio.Engine/Runtime/LogMasker.cs) | Hides stream keys and passwords in engine log lines. Mirrors StreamStudio.Core's SecretMasker: registered secrets (and their URL-encoded, path and query forms) are replaced with \*\*\*\* , as are key= , pass= -style query values and Twitch stream keys, wherever they appear. Declares LogMasker. |
| [MainRenderedHook.cs](../../src/StreamStudio.Engine/Runtime/MainRenderedHook.cs) | Something drawn on libobs's graphics thread after it draws each frame of the main canvas, through libobs's main-rendered callback: Attach hooks it and Detach unhooks it. Declares MainRenderedHook. |
| [ObsOutputBase.cs](../../src/StreamStudio.Engine/Runtime/ObsOutputBase.cs) | What a stream and a recording share: an obs\_output\_t and its EncoderSet, its signals raised as Changed, starting it, and letting go of everything in order: the output (its signals first), then the service, then the encoders. Create, start and stop on the dispatcher thread. Declares ObsOutputBase. |
| [ObsRuntime.cs](../../src/StreamStudio.Engine/Runtime/ObsRuntime.cs) | Starts and stops libobs inside this process, the same way OBS Studio's own program does (frontend/obs-main.cpp and OBSApp::OBSInit), minus everything to do with OBS Studio's window. Call everything here on the EngineDispatcher thread. Declares RuntimeLayout, ModuleAllowlist, ModuleLoadResult, PropertyListItem, VideoSettings, EngineStartupException, ObsRuntime. |
| [PngEncoder.cs](../../src/StreamStudio.Engine/Runtime/PngEncoder.cs) | Writes 8-bit RGBA pixels as a PNG file (no filtering, zlib-compressed). Declares PngEncoder. |
| [PreviewMemory.cs](../../src/StreamStudio.Engine/Runtime/PreviewMemory.cs) | A mapped block of shared memory that preview frames are written into. Declares PreviewMemory. |
| [PreviewRenderer.cs](../../src/StreamStudio.Engine/Runtime/PreviewRenderer.cs) | The live preview. After libobs draws each frame of the main canvas, this draws it again into a small RGBA render target (at most the buffer's capacity, normally 960x540), copies that to the CPU one preview frame later (so libobs's graphics thread never waits for the GPU) and... Declares PreviewStats, PreviewRenderer. |
| [RecordOutput.cs](../../src/StreamStudio.Engine/Runtime/RecordOutput.cs) | A recording to a local MP4 for editing later: a quality-based video encoder (NVENC or x264), the full sound on the first audio track and, when asked, a voice-only track made from the chosen microphones (libobs mix VoiceMixIndex). Declares RecordOutput. |
| [RelayService.cs](../../src/StreamStudio.Engine/Runtime/RelayService.cs) | A minimal libobs streaming service, streamstudio\_relay : it just hands rtmp\_output the server and key of Stream Studio's local relay. OBS Studio gets these from its rtmp-services plugin, which the engine never loads (it downloads service updates from the internet). Declares RelayService. |
| [SourceSnapshot.cs](../../src/StreamStudio.Engine/Runtime/SourceSnapshot.cs) | Renders one source on its own into CPU memory (for checks and thumbnails). Declares SnapshotImage, SourceSnapshot. |
| [StagingRing.cs](../../src/StreamStudio.Engine/Runtime/StagingRing.cs) | A picture drawn into a render target and copied to the CPU one frame later through a ring of staging surfaces, so libobs's graphics thread never waits for the graphics card, then written to a shared preview buffer. Declares StagingRing. |
| [StreamOutput.cs](../../src/StreamStudio.Engine/Runtime/StreamOutput.cs) | One live stream: a video encoder (NVENC or x264, constant bitrate, a keyframe every 2 seconds), an AAC audio encoder and an rtmp\_output sending to Stream Studio's relay. Declares VideoEncoderChoice, StreamOutputOptions, StreamOutputSource, StreamOutputEventKind, StreamOutputEvent, StreamOutputStats, StreamOutput. |
| [VerticalOutput.cs](../../src/StreamStudio.Engine/Runtime/VerticalOutput.cs) | TikTok's own stream: a private 1080x1920 canvas showing the TikTok picture of the scene on the air (through its own fade, so scene changes look the way they do on Twitch), encoded once and sent to the relay. Declares VerticalStreamPlan, VerticalOutput. |

## src/StreamStudio.Engine/Session

| File | How to read it |
|---|---|
| [EngineSession.Config.cs](../../src/StreamStudio.Engine/Session/EngineSession.Config.cs) | Config requests: the profile (quality), video size and frame rate, and where the stream goes. Declares EngineSession. |
| [EngineSession.Engine.cs](../../src/StreamStudio.Engine/Session/EngineSession.Engine.cs) | Requests of the engine's own (named "Engine…"): setting up, the preview and devices. Declares EngineSession. |
| [EngineSession.Filters.cs](../../src/StreamStudio.Engine/Session/EngineSession.Filters.cs) | Filter requests (noise suppression, noise gate, colour correction and the like). Declares EngineSession. |
| [EngineSession.FrameFeed.cs](../../src/StreamStudio.Engine/Session/EngineSession.FrameFeed.cs) | The camera window's picture: her camera, or the whole picture, drawn into memory the app shares, so a window in the app can show it for another app (TikTok LIVE Studio) to capture. The camera stays with this engine. Declares EngineSession. |
| [EngineSession.General.cs](../../src/StreamStudio.Engine/Session/EngineSession.General.cs) | General requests: version, stats and studio mode. Declares EngineSession. |
| [EngineSession.Inputs.cs](../../src/StreamStudio.Engine/Session/EngineSession.Inputs.cs) | Input requests: creating, naming and configuring sources, and their audio (mute, volume, listening in). Declares EngineSession. |
| [EngineSession.Outputs.cs](../../src/StreamStudio.Engine/Session/EngineSession.Outputs.cs) | Output requests: going live to Stream Studio's relay, and the outputs the engine doesn't have. Declares EngineSession. |
| [EngineSession.Properties.cs](../../src/StreamStudio.Engine/Session/EngineSession.Properties.cs) | Declares EngineSession. Methods to explore: RegisterProperties, GetSourcePropertiesForm, PressInputPropertiesButton. |
| [EngineSession.SceneItems.cs](../../src/StreamStudio.Engine/Session/EngineSession.SceneItems.cs) | Scene item requests: adding sources to scenes, and their position, size, crop, visibility, lock and order. Declares EngineSession. |
| [EngineSession.Scenes.cs](../../src/StreamStudio.Engine/Session/EngineSession.Scenes.cs) | Scene requests: the list, program and preview scenes, creating, renaming and removing scenes. Declares EngineSession. |
| [EngineSession.Sources.cs](../../src/StreamStudio.Engine/Session/EngineSession.Sources.cs) | Source requests: whether a source is showing, and still pictures of sources and scenes. Declares EngineSession. |
| [EngineSession.TikTok.cs](../../src/StreamStudio.Engine/Session/EngineSession.TikTok.cs) | TikTok's own picture: where each item sits on each scene's 1080x1920 TikTok picture and whether it shows there, a preview of it for arranging, and a second stream that sends it to the relay next to the normal one. Declares EngineSession. |
| [EngineSession.cs](../../src/StreamStudio.Engine/Session/EngineSession.cs) | One connection from Stream Studio. It answers the obs-websocket requests the app uses (plus a few of its own, named "Engine…") with libobs, and raises the matching events, so the app's Studio, mixer and Go Live screens work the same on the built-in engine as on her own OBS. Declares EngineSession. |
| [FakeDevices.cs](../../src/StreamStudio.Engine/Session/FakeDevices.cs) | Made-up cameras and capture cards, shaped like win-dshow's lists, for tests and screenshots of a test copy of the app. That copy has its camera and sound plugins switched off, so her real devices are never listed or opened; this stands in for them. Declares FakeDevices. |

## src/StreamStudio.Engine/Spike

| File | How to read it |
|---|---|
| [CpuMeter.cs](../../src/StreamStudio.Engine/Spike/CpuMeter.cs) | Spike only: CPU used by this engine process plus its web page helpers (obs-browser-page.exe from this runtime folder only, so another OBS's helpers are never counted). Declares CpuSample, CpuMeter. |
| [ImageChecks.cs](../../src/StreamStudio.Engine/Spike/ImageChecks.cs) | Spike only: simple pixel checks on RGBA pictures. Declares ImageChecks. |
| [LevelProbe.cs](../../src/StreamStudio.Engine/Spike/LevelProbe.cs) | Spike only: the loudest peak (dBFS) one source produced while this meter was attached. Declares LevelProbe. |
| [LiveGuard.cs](../../src/StreamStudio.Engine/Spike/LiveGuard.cs) | Spike only: makes sure the owner isn't live before the check streams (it may run on the PC the owner streams from). Same rules as the development live check, but stricter: an FFmpeg whose path can't be read counts as hers. Declares LiveState, LiveGuard. |
| [PreviewProbe.cs](../../src/StreamStudio.Engine/Spike/PreviewProbe.cs) | Spike only: plays the part of the app. It opens the preview block through a second mapping (as another process would), polls it every ~2 ms and measures what a viewer of the preview would get: frame rate, frames it never saw, how old each frame was when it was picked up, and... Declares PreviewProbeStats, PreviewProbe. |
| [SpikeConfig.cs](../../src/StreamStudio.Engine/Spike/SpikeConfig.cs) | What the M0 feasibility check does, read from the JSON file passed with --ss-spike= . Spike only: it proves libobs 32.2.2 works inside Stream Studio's own host before the real engine is built on it. Declares SpikeConfig. |
| [SpikeRunner.Capture.cs](../../src/StreamStudio.Engine/Spike/SpikeRunner.Capture.cs) | Declares SpikeRunner. Methods to explore: WindowCaptureAsync, ProbeWindowsAsync, DescribeWindow. |
| [SpikeRunner.Scene.cs](../../src/StreamStudio.Engine/Spike/SpikeRunner.Scene.cs) | Declares SpikeRunner. Methods to explore: BuildSceneAsync, CreateSource, AddItem. |
| [SpikeRunner.Shutdown.cs](../../src/StreamStudio.Engine/Spike/SpikeRunner.Shutdown.cs) | Declares SpikeRunner. Methods to explore: ShutdownAsync, ReleaseSource, CheckNoVisibleWindows. |
| [SpikeRunner.Stream.cs](../../src/StreamStudio.Engine/Spike/SpikeRunner.Stream.cs) | Declares SpikeRunner. Methods to explore: IdlePreviewAsync, StreamAsync, StopOutputAsync. |
| [SpikeRunner.cs](../../src/StreamStudio.Engine/Spike/SpikeRunner.cs) | The M0 feasibility check: proves that libobs 32.2.2 and its plugins run inside Stream Studio's own windowless host. Declares SpikeRunner. |
| [TestWindow.cs](../../src/StreamStudio.Engine/Spike/TestWindow.cs) | Spike only: a small magenta window for checking window capture ( --ss-testwindow=&lt;title&gt; ). It runs in its own process because window capture never captures its own process. Declares TestWindow. |
| [spike.html](../../src/StreamStudio.Engine/Spike/spike.html) | Development page for the engine spike; not published with the installer. |
