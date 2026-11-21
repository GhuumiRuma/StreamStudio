namespace StreamStudio.Engine.Contracts.Ipc;

/// <summary>
/// The app ↔ engine protocol. The engine answers the same requests (and raises the same events) as obs-websocket 5,
/// for the subset Stream Studio uses, so the app's OBS screens run unchanged on either engine. The names here are
/// what the engine adds on top: starting it up, the shared-memory preview, devices and saving.
/// </summary>
public static class EngineProtocol
{
    /// <summary>Bumped whenever a message changes shape. The app and the engine are built together, so a mismatch
    /// means a stale engine file was left in the OBS runtime folder. 2 added TikTok's own picture; 3 kept chat off it;
    /// 4 added the camera window's picture.</summary>
    public const int Version = 4;

    public const string OpRequest = "req";
    public const string OpResponse = "res";
    public const string OpEvent = "evt";

    /// <summary>
    /// Starts libobs and loads the scene collection. Request: <c>protocolVersion</c>, <c>collection</c>
    /// {<c>path</c>, <c>backupDirectory</c>}, <c>settingsPath</c>, <c>defaults</c> {<c>video</c>, <c>profile</c>},
    /// <c>stream</c> {<c>server</c>, <c>key</c>}, <c>audio</c> {<c>createDefaults</c>}, <c>eventSubscriptions</c>.
    /// Response: <c>obsVersion</c>, <c>protocolVersion</c>, <c>modules</c>, <c>videoEncoder</c>, <c>notes</c>.
    /// </summary>
    public const string Initialize = "EngineInitialize";

    /// <summary>Saves, stops any output and shuts libobs down; the engine process exits afterwards.</summary>
    public const string Shutdown = "EngineShutdown";

    /// <summary>Request: <c>eventSubscriptions</c> (the <see cref="EngineEventSubscription"/> bits).</summary>
    public const string SetEventSubscriptions = "EngineSetEventSubscriptions";

    /// <summary>
    /// Request: <c>handle</c> (a file-mapping handle already duplicated into the engine process), <c>width</c>,
    /// <c>height</c>, <c>length</c>. The engine writes preview frames into it (see PreviewBufferLayout).
    /// </summary>
    public const string AttachPreview = "EngineAttachPreview";

    /// <summary>Request: <c>active</c>. Pauses or resumes preview frames (they stop while the window is hidden).</summary>
    public const string SetPreviewActive = "EngineSetPreviewActive";

    /// <summary>
    /// The camera window's picture, replacing any before it. Request: <c>handle</c> (a file-mapping handle
    /// already duplicated into the engine process), <c>length</c>, <c>width</c> and <c>height</c> (the most it holds),
    /// <c>signal</c> (an event handle already duplicated into the engine process, set after each frame), <c>feed</c>
    /// (optional: a number the app picks, sent back in <see cref="FrameFeedChanged"/>), then what to show as for
    /// <see cref="SetFrameFeed"/>. Frames use the preview's layout (see PreviewBufferLayout), in BGRA.
    /// Response: <c>found</c>.
    /// </summary>
    public const string StartFrameFeed = "EngineStartFrameFeed";

    /// <summary>
    /// What the camera window shows. Request: <c>sourceName</c> (an input, shown on its own even when it isn't in the
    /// live scene), or <c>program</c> true (the whole picture), or neither (nothing); <c>maxWidth</c> and
    /// <c>maxHeight</c> (the window's picture area, in pixels). Response: <c>found</c> (false when the input is gone).
    /// </summary>
    public const string SetFrameFeed = "EngineSetFrameFeed";

    /// <summary>Stops the camera window's picture and lets go of its memory and event.</summary>
    public const string StopFrameFeed = "EngineStopFrameFeed";

    /// <summary>
    /// The camera window's picture changed without being asked. Data: <c>feed</c> (the number
    /// <see cref="StartFrameFeed"/> was given), <c>found</c> (false once the chosen input is removed, true again when
    /// an input with its name comes back, which it then shows), <c>sourceName</c> (the chosen input, when there is
    /// one) and <c>failed</c> (true, sent once, when the engine can't draw the picture any more: the window stays
    /// black until the next <see cref="StartFrameFeed"/>). Not raised for what a response already says.
    /// </summary>
    public const string FrameFeedChanged = "EngineFrameFeedChanged";

    /// <summary>Writes the scene collection now instead of waiting for the debounce.</summary>
    public const string SaveCollection = "EngineSaveCollection";

    /// <summary>
    /// Lists devices without opening them. Request: <c>kind</c> (camera, microphone, speakers, monitoring,
    /// screen, window). Response: <c>devices</c> [{<c>id</c>, <c>name</c>}].
    /// </summary>
    public const string GetDevices = "EngineGetDevices";

    /// <summary>Request: <c>deviceId</c>, <c>deviceName</c>. Where "listen in headphones" audio plays.</summary>
    public const string SetMonitoringDevice = "EngineSetMonitoringDevice";

    /// <summary>Response: <c>deviceId</c>, <c>deviceName</c>.</summary>
    public const string GetMonitoringDevice = "EngineGetMonitoringDevice";

    /// <summary>
    /// A scene's TikTok picture. Request: <c>sceneName</c> or <c>sceneUuid</c>. Response: <c>canvasWidth</c> and
    /// <c>canvasHeight</c> (1080x1920), <c>wholePicture</c> (the scene has a group, so TikTok shows the middle of the
    /// normal picture), <c>items</c> [{<c>sceneItemId</c>, <c>sourceName</c>, <c>sceneItemEnabled</c>, <c>shown</c>,
    /// <c>chat</c>, <c>custom</c>, <c>sceneItemTransform</c>}], bottom first. Items that aren't <c>custom</c> sit where
    /// the middle of the normal picture shows them. <c>chat</c> marks a chat box from another site (a Streamlabs chat
    /// box page): those stay off TikTok unless she chose to show them there.
    /// </summary>
    public const string GetTikTokLayout = "EngineGetTikTokLayout";

    /// <summary>
    /// Changes a scene's TikTok picture. Request: <c>sceneName</c> or <c>sceneUuid</c>, <c>items</c>
    /// [{<c>sceneItemId</c>, <c>reset</c>?, <c>shown</c>?, <c>sceneItemTransform</c>?}], applied in that order:
    /// <c>reset</c> makes the item follow the normal picture again (its <c>shown</c> stays), <c>shown</c> false hides
    /// it on TikTok only and true shows it there (for a chat box, even though chat stays off TikTok by default), and
    /// <c>sceneItemTransform</c> (obs-websocket's fields) places it. Nothing changes unless every item is valid.
    /// Response: like <see cref="GetTikTokLayout"/>. Raises <see cref="TikTokLayoutChanged"/>.
    /// </summary>
    public const string SetTikTokLayout = "EngineSetTikTokLayout";

    /// <summary>
    /// TikTok's own stream, which goes to the relay next to the normal one while live. Request: <c>enabled</c>, and
    /// when enabled <c>key</c>, <c>width</c>, <c>height</c>, <c>bitrateKbps</c>, <c>maxFps</c> (1-240, optional: the
    /// most frames a second, by skipping frames of the normal picture), <c>encoder</c> (optional: <c>auto</c>, the
    /// default, for the graphics card's when there is one, or <c>nvenc</c> or <c>x264</c>). Turning it off stops it at
    /// once; turning it on while live starts it, and otherwise when the normal stream next starts. Response:
    /// <c>active</c>.
    /// </summary>
    public const string SetTikTokStream = "EngineSetTikTokStream";

    /// <summary>
    /// Request: <c>enabled</c>, and when enabled <c>sceneName</c> or <c>sceneUuid</c>. Shows that scene's TikTok
    /// picture (1080x1920) in the preview instead of the normal picture. Response: <c>width</c>, <c>height</c>.
    /// </summary>
    public const string SetTikTokPreview = "EngineSetTikTokPreview";

    /// <summary>A scene's TikTok picture was changed. Data: <c>sceneName</c>, <c>sceneUuid</c>.</summary>
    public const string TikTokLayoutChanged = "EngineTikTokLayoutChanged";

    /// <summary>
    /// Keeps Stream Studio's own chat box off TikTok's picture. Request: <c>overlayPort</c> (the port of Stream
    /// Studio's overlay page, which is how the engine knows it) and <c>overlayChat</c>: {<c>x</c>, <c>y</c>,
    /// <c>width</c>, <c>height</c>, <c>rotation</c>} on the 1920x1080 overlay stage, or null when there's no chat box
    /// to keep off (it's off, or she chose to show it on TikTok). TikTok's picture shows the overlay page without that
    /// part, in every scene and in scenes inside scenes. Until this arrives, the engine shows the whole page there.
    /// </summary>
    public const string SetTikTokChat = "EngineSetTikTokChat";

    /// <summary>
    /// Where chat boxes from other sites are in her scenes, for the notes before she goes live. Response:
    /// <c>chatBoxes</c> [{<c>sceneName</c>, <c>sourceName</c>, <c>visible</c>, <c>shownOnTikTok</c>}]: one for each
    /// time one is in a scene (or in a group in it), with whether it shows in that scene and whether she chose to show
    /// it on TikTok anyway. Web addresses are never sent.
    /// </summary>
    public const string GetTikTokChat = "EngineGetTikTokChat";

    /// <summary>
    /// For tests only, when the engine runs with STREAMSTUDIO_TEST_TIKTOK_HOOKS=1: a PNG of a scene's TikTok
    /// picture as it is now. Request: <c>sceneName</c>. Response: <c>imageData</c> (base64 PNG), <c>width</c>,
    /// <c>height</c>.
    /// </summary>
    public const string TestTikTokScreenshot = "EngineTestTikTokScreenshot";

    /// <summary>
    /// Where a scene item keeps its TikTok arrangement in its private settings, so it's saved with her scenes:
    /// {<c>transform</c>? (obs-websocket's <c>sceneItemTransform</c> fields, over where the middle of the normal
    /// picture shows the item; crop fields only when TikTok crops it differently), <c>shown</c>? (false hides it on
    /// TikTok only; true shows a chat box from another site there, which is otherwise kept off TikTok)}. The engine
    /// reads and writes it; the app writes it when it copies a Streamlabs vertical layout.
    /// </summary>
    public const string TikTokArrangementKey = "streamStudio.tiktok";

    /// <summary>A plain-language notice for the owner. Data: <c>level</c> (info, warning, error), <c>message</c>.</summary>
    public const string NoticeEvent = "EngineNotice";

    /// <summary>The device kinds <see cref="GetDevices"/> understands.</summary>
    public static class DeviceKinds
    {
        public const string Camera = "camera";
        public const string Microphone = "microphone";
        public const string Speakers = "speakers";
        public const string Monitoring = "monitoring";
        public const string Screen = "screen";
        public const string Window = "window";
    }
}

/// <summary>obs-websocket 5's EventSubscription bits, which the engine honours the same way.</summary>
public static class EngineEventSubscription
{
    public const int None = 0;
    public const int General = 1 << 0;
    public const int Config = 1 << 1;
    public const int Scenes = 1 << 2;
    public const int Inputs = 1 << 3;
    public const int Transitions = 1 << 4;
    public const int Filters = 1 << 5;
    public const int Outputs = 1 << 6;
    public const int SceneItems = 1 << 7;
    public const int MediaInputs = 1 << 8;
    public const int Vendors = 1 << 9;
    public const int Ui = 1 << 10;
    public const int All = General | Config | Scenes | Inputs | Transitions | Filters | Outputs | SceneItems | MediaInputs | Vendors | Ui;

    /// <summary>High volume: levels for every audio input, 20 times a second.</summary>
    public const int InputVolumeMeters = 1 << 16;

    /// <summary>High volume: fires continuously while something is being dragged.</summary>
    public const int SceneItemTransformChanged = 1 << 19;

    /// <summary>Which subscription bit an event needs, or <see cref="None"/> for engine events that always go out.</summary>
    public static int For(string eventType) => eventType switch
    {
        "ExitStarted" => General,
        "CurrentSceneCollectionChanging" or "CurrentSceneCollectionChanged" or "SceneCollectionListChanged"
            or "CurrentProfileChanging" or "CurrentProfileChanged" or "ProfileListChanged" => Config,
        "SceneCreated" or "SceneRemoved" or "SceneNameChanged" or "CurrentProgramSceneChanged"
            or "CurrentPreviewSceneChanged" or "SceneListChanged" => Scenes,
        "InputCreated" or "InputRemoved" or "InputNameChanged" or "InputSettingsChanged" or "InputMuteStateChanged"
            or "InputVolumeChanged" or "InputAudioMonitorTypeChanged" => Inputs,
        "CurrentSceneTransitionChanged" or "SceneTransitionStarted" or "SceneTransitionEnded" => Transitions,
        "SourceFilterListReindexed" or "SourceFilterCreated" or "SourceFilterRemoved" or "SourceFilterNameChanged"
            or "SourceFilterSettingsChanged" or "SourceFilterEnableStateChanged" => Filters,
        "StreamStateChanged" or "RecordStateChanged" => Outputs,
        "SceneItemCreated" or "SceneItemRemoved" or "SceneItemListReindexed" or "SceneItemEnableStateChanged"
            or "SceneItemLockStateChanged" => SceneItems,
        "StudioModeStateChanged" => Ui,
        "InputVolumeMeters" => InputVolumeMeters,
        "SceneItemTransformChanged" => SceneItemTransformChanged,
        _ => None,
    };

    /// <summary>True when a client with <paramref name="subscriptions"/> should receive <paramref name="eventType"/>.</summary>
    public static bool Wants(int subscriptions, string eventType)
    {
        var bit = For(eventType);
        return bit == None || (subscriptions & bit) != 0;
    }
}
