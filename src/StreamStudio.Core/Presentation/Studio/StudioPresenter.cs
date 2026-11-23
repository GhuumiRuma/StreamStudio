using System.Globalization;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Presentation.Studio;

public enum StudioTone { Neutral, Ok, Live, Busy, Warning, Error }

/// <summary>The sidebar status pill.</summary>
/// <param name="Uptime">How long she's been live ("12:04"), shown next to the text but not announced every second.</param>
/// <param name="CssClass">ready, busy, setup, problem or live.</param>
/// <param name="AccessibleText">What a screen reader says (no ticking clock).</param>
public sealed record NavPillView(string Text, string? Uptime, string CssClass, string Href, string AccessibleText);

/// <summary>"LIVE" / "Not live" over the live picture.</summary>
public sealed record LiveBadgeView(string Text, StudioTone Tone, bool IsLive, string? Detail);

/// <summary>A confirmation question. <see cref="CanConfirm"/> is false when the answer is "you can't" (then only Close shows).</summary>
public sealed record ConfirmView(string Title, string Message, string ConfirmText, bool CanConfirm = true);

/// <summary>A small label on a row in "What's in this scene".</summary>
/// <param name="Action">"pick-camera" when the label should open the camera picker, otherwise null.</param>
public sealed record ItemBadge(string Text, StudioTone Tone, string? Action = null);

public enum ObsBannerAction
{
    None,
    StartObs,
    Connect,
    OpenObsPage,

    /// <summary>Start the built-in video engine again after it failed.</summary>
    RetryEngine,

    /// <summary>Open the setup step that downloads the built-in video engine.</summary>
    OpenSetup,
}

/// <summary>Why the Studio page can't show OBS yet, and the one thing to click.</summary>
public sealed record ObsBannerView(StudioTone Tone, string Title, string Message, ObsBannerAction Action, string? ActionText, bool Working);

/// <summary>The small "Video engine: Ready" pill in the sidebar (built-in engine only; it replaces "OBS: Connected").</summary>
/// <param name="CssClass">connected, idle or problem, like the OBS pill.</param>
public sealed record EnginePillView(string Text, string CssClass, string AccessibleText);

/// <summary>A tile in the "Add a source" wizard.</summary>
public sealed record SourceTypeChoice(ObsNewSourceType Type, string Title, string Description, bool Available, string? UnavailableReason);

public sealed record LayoutChoice(ObsLayoutPreset Preset, string Title, string Description);

/// <summary>What a quality preset will change, shown before she agrees.</summary>
public sealed record QualityPlanView(string Title, string Intro, IReadOnlyList<string> Changes, IReadOnlyList<string> Notes, string ConfirmText, bool ClosesObs);

/// <summary>The "Fix the OBS sign-in popup" card.</summary>
public sealed record TwitchFixView(string Title, string Summary, string Explanation, string WhatHappens, string ButtonText, string? DisabledReason);

/// <summary>The "OBS in the background" card.</summary>
public sealed record ObsBackgroundView(string Status, StudioTone Tone, bool CanStart, bool CanShow, bool CanRestart, string? Folder, string? Problem);

/// <summary>The offer to put the Stream Studio overlay into scenes that don't have it.</summary>
/// <param name="Scenes">The scenes without the overlay (what "Not now" remembers).</param>
public sealed record OverlayOfferView(string Message, string ButtonText, IReadOnlyList<string> Scenes);

/// <summary>The one-time note after upgrading: Studio is new, and OBS now opens in the background.</summary>
/// <param name="OffersTurnOff">Whether to offer "Don't open OBS for me" (OBS opens automatically on this PC).</param>
public sealed record WhatsNewView(string Title, string Message, bool OffersTurnOff);

public static class StudioPresenter
{
    private const string OverlayTools = "your stickers, goals, timers and chat";

    // ---------- Sidebar pill ----------

    /// <summary>
    /// Only says "Live" when at least one platform really is live. While the relay runs but nothing is live yet it says
    /// "Connecting…", or "Not reaching Twitch" when a platform keeps failing (for example a rejected stream key).
    /// </summary>
    /// <param name="engine">The built-in video engine's status when Stream Studio makes the picture itself, else null (her own OBS).</param>
    public static NavPillView NavPill(RelayStatus relay, ToolsStatus tools, TimeProvider timeProvider, BuiltInEngineStatus? engine = null)
    {
        ArgumentNullException.ThrowIfNull(relay);
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (relay.Phase == RelayPhase.Live)
        {
            var live = relay.Destinations.Where(d => d.Phase == DestinationPhase.Live).ToList();
            var active = relay.Destinations.Where(IsActive).ToList();
            if (live.Count > 0)
            {
                var total = Math.Max(active.Count, live.Count);
                var since = live.Select(d => d.LiveSince).Where(d => d is not null).Select(d => d!.Value).DefaultIfEmpty(relay.LiveSince ?? default).Min();
                var uptime = since == default ? null : FormatDuration(timeProvider.GetUtcNow() - since);
                return new NavPillView($"● Live on {live.Count} of {total}", uptime, "live", "/", $"Live on {live.Count} of {total} platform{Plural(total)}. Open Go Live.");
            }

            var retrying = active.Where(d => d.Phase == DestinationPhase.Retrying).ToList();
            if (retrying.Count == 1)
            {
                return new NavPillView($"Not reaching {retrying[0].DisplayName}", null, "problem", "/", $"Not reaching {retrying[0].DisplayName}. You're not live. Open Go Live.");
            }

            if (retrying.Count > 1)
            {
                return new NavPillView($"Not reaching {retrying.Count} platforms", null, "problem", "/", $"Not reaching {retrying.Count} platforms. You're not live. Open Go Live.");
            }

            if (active.Count == 0)
            {
                return new NavPillView("No platform is on", null, "problem", "/", "No platform is turned on, so you're not live. Open Go Live.");
            }

            return new NavPillView("Connecting…", null, "busy", "/", "Connecting to your platforms. You're not live yet. Open Go Live.");
        }

        if (relay.Phase == RelayPhase.Error) return new NavPillView("Needs attention", null, "problem", "/", "Needs attention. Open Go Live.");
        if (tools.State != ToolsState.Ready) return new NavPillView("Setup needed", null, "setup", "/welcome?step=tools", "Setup needed. Open the setup steps.");
        if (engine is not null)
        {
            if (tools.EngineState == ToolsState.Installing) return new NavPillView("Downloading…", null, "busy", "/welcome?step=tools", "Downloading the video engine. Open the setup steps.");
            if (tools.EngineState != ToolsState.Ready) return new NavPillView("Setup needed", null, "setup", "/welcome?step=tools", "Setup needed: download the video engine. Open the setup steps.");
            if (engine.State == BuiltInEngineState.Failed) return new NavPillView("Needs attention", null, "problem", "/studio", "The video engine isn't working. Open Studio.");
            if (engine.State != BuiltInEngineState.Running || relay.Phase == RelayPhase.Starting) return new NavPillView("Getting ready…", null, "busy", "/", "Getting ready to go live. Open Go Live.");
            if (relay.Warnings.Count > 0) return new NavPillView("Needs attention", null, "problem", "/", "Needs attention. Open Go Live.");
            return new NavPillView("Ready", null, "ready", "/", "Ready to go live. Open Go Live.");
        }

        if (relay.Phase == RelayPhase.Starting) return new NavPillView("Getting ready…", null, "busy", "/", "Getting ready to go live. Open Go Live.");
        if (relay.Phase == RelayPhase.WaitingForObs) return new NavPillView("Waiting for OBS", null, "busy", "/", "Waiting for OBS to send the picture. Open Go Live.");
        if (relay.Warnings.Count > 0) return new NavPillView("Needs attention", null, "problem", "/", "Needs attention. Open Go Live.");
        return new NavPillView("Ready", null, "ready", "/", "Ready to go live. Open Go Live.");
    }

    // ---------- Live picture ----------

    /// <param name="builtInEngine">Stream Studio makes the picture itself, so there's no OBS to wait for.</param>
    public static LiveBadgeView LiveBadge(RelayStatus relay, bool builtInEngine = false)
    {
        ArgumentNullException.ThrowIfNull(relay);
        var live = relay.Destinations.Count(d => d.Phase == DestinationPhase.Live);
        if (relay.Phase == RelayPhase.Live)
        {
            if (live > 0)
            {
                var total = Math.Max(relay.Destinations.Count(IsActive), live);
                return new LiveBadgeView("LIVE", StudioTone.Live, true, $"Viewers on {live} of {total} platform{Plural(total)} see this.");
            }

            var retrying = relay.Destinations.Where(d => d.Phase == DestinationPhase.Retrying).ToList();
            return retrying.Count > 0
                ? new LiveBadgeView("Not live", StudioTone.Warning, false, retrying.Count == 1 ? $"Not reaching {retrying[0].DisplayName} yet." : $"Not reaching {retrying.Count} platforms yet.")
                : new LiveBadgeView("Connecting…", StudioTone.Busy, false, "Connecting to your platforms. Viewers don't see this yet.");
        }

        return relay.Phase == RelayPhase.WaitingForObs && !builtInEngine
            ? new LiveBadgeView("Not live", StudioTone.Busy, false, "Waiting for OBS to send the picture.")
            : new LiveBadgeView("Not live", StudioTone.Neutral, false, "Only you can see this until you go live.");
    }

    /// <summary>The label on a scene tile: whether viewers (or OBS's preview) show it.</summary>
    public static string? SceneTileStatus(ObsStudioState state, string sceneName, bool live, bool builtInEngine = false)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (string.Equals(state.ProgramScene, sceneName, StringComparison.Ordinal)) return live ? "On air" : "Showing";
        if (state.StudioMode && string.Equals(state.PreviewScene, sceneName, StringComparison.Ordinal)) return builtInEngine ? "In preview" : "In OBS's preview";
        return null;
    }

    public static string? StudioModeNote(ObsStudioState state, bool builtInEngine = false)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.StudioMode) return null;
        return builtInEngine
            ? "Preview mode is on. “Show to viewers” here still switches what viewers see straight away."
            : "Studio Mode is on in OBS. “Show to viewers” here still switches what viewers see straight away.";
    }

    /// <summary>What the Studio page can't do with this OBS, in plain words (empty when everything works).</summary>
    public static IReadOnlyList<string> MissingFeatures(ObsCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        var missing = new List<string>();
        if (capabilities.RpcVersion == 0) return missing;
        if (!capabilities.CanScreenshot) missing.Add("Your OBS can't send its picture to Stream Studio, so the live picture is off. Updating OBS fixes this.");
        if (!capabilities.Supports("SetSceneItemTransform")) missing.Add("Your OBS can't move sources from here. Updating OBS fixes this.");
        if (!capabilities.Supports("GetInputVolume")) missing.Add("Your OBS can't share its sound levels, so the mixer is off. Updating OBS fixes this.");
        return missing;
    }

    /// <summary>
    /// Offers to add the Stream Studio overlay to the scenes that don't have it. Null when every scene has it, while
    /// OBS is still loading, or when she said "Not now" to every scene that's missing it.
    /// </summary>
    public static OverlayOfferView? OverlayOffer(ObsStudioState state, IReadOnlyCollection<string>? dismissed = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.Connected || state.Loading || state.Scenes.Count == 0) return null;
        var missing = state.ScenesMissingOverlay;
        if (missing.Count == 0 || (dismissed is not null && missing.All(dismissed.Contains))) return null;

        if (missing.Count == state.Scenes.Count)
        {
            var nowhere = state.Scenes.Count == 1
                ? $"The Stream Studio overlay isn't in your scene yet, so viewers can't see {OverlayTools}."
                : $"The Stream Studio overlay isn't in any of your scenes yet, so viewers can't see {OverlayTools}.";
            return new OverlayOfferView(nowhere, state.Scenes.Count == 1 ? "Add the overlay" : "Add the overlay to every scene", missing);
        }

        var message = missing.Count == 1
            ? $"The Stream Studio overlay isn't in \"{missing[0]}\", so viewers don't see {OverlayTools} while that scene is on."
            : $"The Stream Studio overlay isn't in {JoinNames(missing)}, so viewers don't see {OverlayTools} while those scenes are on.";
        return new OverlayOfferView(message, "Add the overlay to every scene", missing);
    }

    // ---------- What's new ----------

    /// <summary>
    /// The one-time note for people who already finished setup (upgrading from 0.1): Studio is new, and OBS now opens
    /// in the background. Null once she has seen it, and during first-run setup (the welcome steps explain it).
    /// </summary>
    public static WhatsNewView? WhatsNew(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.FirstRunCompleted || settings.Obs.BackgroundObsNoticeShown) return null;

        const string Title = "New: change your stream right here";
        const string WhatStudioDoes = "Studio now shows what viewers see. Switch scenes, add your camera, screen or a picture, move things around and set your sound";
        if (settings.UsesBuiltInEngine())
        {
            return new WhatsNewView(Title, WhatStudioDoes + ". Stream Studio makes the picture itself now, so OBS doesn't need to be open.", false);
        }

        var background = settings.Obs.LaunchObsOnStart && IsLocalObs(settings.Obs.Host);
        return background
            ? new WhatsNewView(Title, WhatStudioDoes + ". OBS still does the work, so Stream Studio opens it for you in the background, in the tray next to the clock.", true)
            : new WhatsNewView(Title, WhatStudioDoes + ", without opening OBS.", false);
    }

    // ---------- Built-in video engine ----------

    /// <summary>
    /// The banner above the Studio page while the built-in video engine isn't ready (downloading, starting, restarting
    /// after a problem, or failed), or null when it is. Never mentions OBS: she doesn't need it.
    /// </summary>
    public static ObsBannerView? EngineBanner(BuiltInEngineStatus engine, ObsStatus obs, ToolsStatus tools)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(obs);
        ArgumentNullException.ThrowIfNull(tools);
        if (engine.State == BuiltInEngineState.Running && obs.State == ObsConnectionState.Connected) return null;

        if (tools.EngineState != ToolsState.Ready)
        {
            return tools.EngineState switch
            {
                ToolsState.Installing => new ObsBannerView(StudioTone.Busy, "Downloading the video engine…", "It's a one-time download of about 180 MB. Your scenes show up here when it's done.", ObsBannerAction.None, null, true),
                ToolsState.Failed => new ObsBannerView(StudioTone.Error, "The video engine couldn't be downloaded", tools.EngineError ?? "Check your internet connection and try again.", ObsBannerAction.OpenSetup, "Try again", false),
                _ => new ObsBannerView(StudioTone.Warning, "Download the video engine", "Stream Studio makes your picture itself with its built-in video engine. It's a one-time download of about 180 MB.", ObsBannerAction.OpenSetup, "Download it", false),
            };
        }

        return engine.State switch
        {
            BuiltInEngineState.Failed => new ObsBannerView(StudioTone.Error, "The video engine isn't working", engine.Message ?? "It stopped several times in a row, so Stream Studio stopped trying.", ObsBannerAction.RetryEngine, "Try again", false),
            BuiltInEngineState.Restarting => new ObsBannerView(StudioTone.Warning, RestartingTitle, Detail(engine.Message, RestartingTitle, "It stopped unexpectedly. Your scenes come back in a few seconds."), ObsBannerAction.None, null, true),
            BuiltInEngineState.Stopping => new ObsBannerView(StudioTone.Busy, "Closing the video engine…", "This takes a moment.", ObsBannerAction.None, null, true),
            BuiltInEngineState.Off when engine.Message is { Length: > 0 } reason => new ObsBannerView(StudioTone.Busy, reason, "Your scenes show up here when it's back.", ObsBannerAction.None, null, true),
            BuiltInEngineState.Running => new ObsBannerView(StudioTone.Busy, "Loading your scenes…", obs.State == ObsConnectionState.Failed && obs.Error is { Length: > 0 } error ? error : "This takes a moment.", ObsBannerAction.None, null, true),
            _ => new ObsBannerView(StudioTone.Busy, "Starting the video engine…", "This takes a few seconds.", ObsBannerAction.None, null, true),
        };

        static string Detail(string? message, string title, string fallback) =>
            string.IsNullOrWhiteSpace(message) || string.Equals(message, title, StringComparison.Ordinal) ? fallback : message;
    }

    private const string RestartingTitle = "Restarting the video engine…";

    /// <summary>The sidebar's "Video engine: Ready" pill.</summary>
    public static EnginePillView EnginePill(BuiltInEngineStatus engine, ObsStatus obs, ToolsStatus tools)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(obs);
        ArgumentNullException.ThrowIfNull(tools);
        var (text, css) = tools.EngineState switch
        {
            ToolsState.Installing => ("Downloading", "idle"),
            ToolsState.Failed => ("Not downloaded", "problem"),
            not ToolsState.Ready => ("Not downloaded", "idle"),
            _ => engine.State switch
            {
                BuiltInEngineState.Running when obs.State == ObsConnectionState.Connected => ("Ready", "connected"),
                BuiltInEngineState.Running or BuiltInEngineState.Starting => ("Starting", "idle"),
                BuiltInEngineState.Restarting => ("Restarting", "problem"),
                BuiltInEngineState.Stopping => ("Closing", "idle"),
                BuiltInEngineState.Failed => ("Not working", "problem"),
                _ => ("Off", "idle"),
            },
        };

        return new EnginePillView($"Video engine: {text}", css, $"Video engine: {text}. Open Studio.");
    }

    // ---------- OBS banner ----------

    /// <summary>The banner above the Studio page when OBS isn't ready, or null when it is connected.</summary>
    public static ObsBannerView? ObsBanner(ObsProcessStatus process, ObsStatus obs, bool localHost)
    {
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(obs);
        if (obs.State == ObsConnectionState.Connected) return null;

        if (process.Activity is { } activity)
        {
            return new ObsBannerView(StudioTone.Busy, activity, "This takes a few seconds.", ObsBannerAction.None, null, true);
        }

        if (!localHost)
        {
            return obs.State == ObsConnectionState.Connecting
                ? new ObsBannerView(StudioTone.Busy, "Connecting to OBS…", "OBS runs on another computer.", ObsBannerAction.None, null, true)
                : new ObsBannerView(StudioTone.Warning, "OBS isn't connected", obs.Error ?? "Open OBS on the other computer, then connect.", ObsBannerAction.OpenObsPage, "OBS setup", false);
        }

        if (process.State == ObsProcessState.NotFound)
        {
            return new ObsBannerView(StudioTone.Warning, "Stream Studio can't find OBS", process.Problem ?? "Install OBS Studio from obsproject.com, or show Stream Studio where it is.", ObsBannerAction.OpenObsPage, "Find OBS", false);
        }

        if (process.State == ObsProcessState.NotRunning)
        {
            return new ObsBannerView(StudioTone.Neutral, "OBS is closed", "Stream Studio uses OBS in the background to make your picture. Start it and your scenes show up here.", ObsBannerAction.StartObs, "Start OBS", false);
        }

        return obs.State switch
        {
            ObsConnectionState.Connecting => new ObsBannerView(StudioTone.Busy, "Connecting to OBS…", "OBS is open. This takes a moment.", ObsBannerAction.None, null, true),
            ObsConnectionState.Failed when obs.Error?.Contains("password", StringComparison.OrdinalIgnoreCase) == true =>
                new ObsBannerView(StudioTone.Error, "OBS needs its password", "Copy the password from OBS (Tools → WebSocket Server Settings → Show Connect Info) and paste it on the OBS page.", ObsBannerAction.OpenObsPage, "Fix it", false),
            ObsConnectionState.Failed => new ObsBannerView(StudioTone.Warning, "OBS is open, but Stream Studio can't reach it", obs.Error ?? "Turn on OBS's WebSocket server, then try again.", ObsBannerAction.Connect, "Try again", false),
            _ => new ObsBannerView(StudioTone.Neutral, "OBS is open", "Connect so you can run your stream from here.", ObsBannerAction.Connect, "Connect", false),
        };
    }

    // ---------- Scenes and sources ----------

    public static IReadOnlyList<ItemBadge> ItemBadges(ObsStudioState state, ObsSceneItem item)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(item);
        var badges = new List<ItemBadge>();
        if (state.SourceIssues.FirstOrDefault(i => string.Equals(i.SourceName, item.SourceName, StringComparison.Ordinal) && i.Kind == ObsSourceIssue.CameraBusy) is { } busy)
        {
            badges.Add(new ItemBadge(busy.LooksLikeCaptureCard ? "Capture card in use" : "Camera in use", StudioTone.Error, ObsSourceIssue.CameraBusy));
        }
        if (state.SourceIssues.Any(i => string.Equals(i.SourceName, item.SourceName, StringComparison.Ordinal) && i.Kind == ObsSourceIssue.GameBlocked))
        {
            badges.Add(new ItemBadge("Game blocks capture", StudioTone.Error));
        }
        if (state.MissingCameras.Contains(item.SourceName)) badges.Add(new ItemBadge("Camera not found: pick your camera", StudioTone.Error, "pick-camera"));
        if (!item.Enabled) badges.Add(new ItemBadge("Hidden", StudioTone.Neutral));
        if (item.Locked) badges.Add(new ItemBadge("Locked", StudioTone.Neutral));
        return badges;
    }

    /// <summary>The note for one camera or capture card added as several sources: plain about why only one can show it.</summary>
    public static string DuplicateDeviceMessage(ObsDuplicateDevice duplicate)
    {
        ArgumentNullException.ThrowIfNull(duplicate);
        var names = duplicate.AllNames.Select(n => $"“{n}”").ToArray();
        var list = names.Length == 2 ? names[0] + " and " + names[1] : string.Join(", ", names[..^1]) + " and " + names[^1];
        var thing = duplicate.LooksLikeCaptureCard ? "capture card" : "camera";
        var message = $"{list} {(names.Length == 2 ? "both" : "all")} use your {thing}. It works in only one source at a time.";
        if (duplicate.BlockedReason is { } blocked) return message + " " + blocked;
        return duplicate.SetupsMatch ? message : message + " Their effects or settings differ, so choose whose to keep. The others are not mixed in.";
    }

    public static string ShareDeviceLabel(ObsDuplicateDevice duplicate)
    {
        ArgumentNullException.ThrowIfNull(duplicate);
        return $"Share “{duplicate.KeepName}” in every scene";
    }

    public static string KeepSetupLabel(string sourceName) => $"Keep the set-up from “{sourceName}”";

    public static string DuplicateDismissKey(ObsDuplicateDevice duplicate)
    {
        ArgumentNullException.ThrowIfNull(duplicate);
        return string.Join("|", duplicate.AllNames.Order(StringComparer.Ordinal));
    }

    public static string ShareDeviceFailed(bool leftHalfDone) =>
        leftHalfDone
            ? "Couldn't share that camera, and some sources may be left half moved. Check your scenes."
            : "Couldn't share that camera. Nothing was changed.";

    public static string ShareDeviceDone(ObsDuplicateDevice duplicate, string? keepName = null)
    {
        ArgumentNullException.ThrowIfNull(duplicate);
        return $"Your {(duplicate.LooksLikeCaptureCard ? "capture card" : "camera")} now shows from “{keepName ?? duplicate.KeepName}” in every scene";
    }

    public static string CameraBusyMessage(ObsSourceIssue issue, StreamingAppStatus apps)
    {
        ArgumentNullException.ThrowIfNull(issue);
        var message = issue.LooksLikeCaptureCard ? "Your capture card is being used by another app." : "Your camera is being used by another app.";
        if (apps.StreamlabsOpen) return message + " Streamlabs is open and may be using it. Close it there, then press Try again.";
        if (apps.ObsStudioOpen) return message + " OBS Studio is open and may be using it. Close it there, then press Try again.";
        return message + " Close the other app, then press Try again.";
    }

    /// <summary>
    /// The Studio note for a game source the game won't let in (usually anti-cheat). <paramref name="knowsWindow"/> says
    /// whether the source is set to one window, so its window can be shown instead.
    /// </summary>
    public static string GameBlockedMessage(string sourceName, bool knowsWindow)
    {
        var message = $"“{sourceName}” isn't showing: this game blocks game capture, which is common with anti-cheat.";
        return knowsWindow
            ? message + " You can show the game's window or your whole screen instead."
            : message + " You can show your whole screen instead. To show just the game's window, add it with Add → A window or app.";
    }

    /// <summary>"Camera · in 2 scenes" for a row in "What's in this scene".</summary>
    public static string ItemDescription(ObsStudioState state, ObsSceneItem item)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(item);
        var kind = ObsSources.FriendlyKind(item.Kind);
        var uses = state.UsageCount(item.SourceName);
        return uses > 1 ? $"{kind} · in {uses} scenes" : kind;
    }

    /// <summary>
    /// Why a scene can't be deleted, shown under a greyed-out Delete button, or null when it can be: the last scene
    /// always stays, and so does the scene viewers are seeing.
    /// </summary>
    public static string? SceneDeleteBlock(ObsStudioState state, string sceneName)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Scenes.Count <= 1) return "You need at least one scene, so this one can't be deleted.";
        if (string.Equals(state.ProgramScene, sceneName, StringComparison.Ordinal))
        {
            return "Viewers are seeing this scene right now. Switch to another scene first, then delete it.";
        }

        return null;
    }

    /// <param name="builtInEngine">Stream Studio keeps the scenes itself, so nothing is said about OBS.</param>
    public static ConfirmView RemoveScene(ObsStudioState state, string sceneName, bool builtInEngine = false)
    {
        ArgumentNullException.ThrowIfNull(state);
        var title = $"Delete \"{sceneName}\"?";
        if (SceneDeleteBlock(state, sceneName) is { } block) return new ConfirmView(title, block, "Delete scene", false);

        var scene = state.FindScene(sceneName);
        var onlyHere = scene?.Items.Where(i => !i.IsGroup && state.UsageCount(i.SourceName) == 1).Select(i => i.SourceName).Distinct(StringComparer.Ordinal).ToList() ?? [];
        var message = builtInEngine ? $"The scene \"{sceneName}\" will be deleted." : $"The scene \"{sceneName}\" will be deleted from OBS.";
        if (onlyHere.Count > 0)
        {
            message += (onlyHere.Count, builtInEngine) switch
            {
                (1, true) => $" \"{onlyHere[0]}\" is only in this scene, so it's deleted too.",
                (1, false) => $" \"{onlyHere[0]}\" is only in this scene, so OBS deletes it too.",
                (_, true) => $" {JoinNames(onlyHere)} are only in this scene, so they're deleted too.",
                _ => $" {JoinNames(onlyHere)} are only in this scene, so OBS deletes them too.",
            };
        }

        return new ConfirmView(title, message + " You can undo this straight after.", "Delete scene");
    }

    public static ConfirmView RemoveItem(ObsStudioState state, string sceneName, ObsSceneItem item, bool builtInEngine = false)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(item);
        var title = $"Remove \"{item.SourceName}\"?";
        var message = state.UsageCount(item.SourceName) > 1
            ? $"It's taken out of \"{sceneName}\" and stays in your other scenes."
            : builtInEngine
            ? $"It's taken out of \"{sceneName}\". No other scene uses it, so it's deleted. You can undo this straight after."
            : $"It's taken out of \"{sceneName}\". No other scene uses it, so OBS deletes it. You can undo this straight after.";
        if (item.Kind == ObsSourceKind.Overlay) message += " Stickers, goals, timers and text won't show in this scene without it.";
        return new ConfirmView(title, message, "Remove");
    }

    /// <summary>
    /// How to open a source's settings in OBS itself, for when OBS can't be asked to open them (it isn't connected, or
    /// it doesn't offer that). Clicking a scene in OBS shows it to viewers unless Studio Mode is on, so that's said when
    /// it matters.
    /// </summary>
    public static string FindInObs(ObsStudioState state, string? sceneName, string sourceName)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (string.IsNullOrWhiteSpace(sceneName) || state.FindScene(sceneName) is null)
        {
            return $"In OBS, find \"{sourceName}\" in the Sources list and double-click it.";
        }

        var steps = $"In OBS, click \"{sceneName}\" in the Scenes list, then double-click \"{sourceName}\" in the Sources list.";
        if (!state.StudioMode && !string.Equals(state.ProgramScene, sceneName, StringComparison.Ordinal))
        {
            steps += " Clicking a scene in OBS also shows it to viewers, so do this when you're not live.";
        }

        return steps;
    }

    /// <param name="builtInEngine">The kinds come from Stream Studio's own video engine, so "update OBS" isn't the fix.</param>
    public static IReadOnlyList<SourceTypeChoice> SourceTypes(IReadOnlyCollection<string>? inputKinds, bool builtInEngine = false)
    {
        bool Has(ObsNewSourceType type) => inputKinds is null || inputKinds.Count == 0 || ObsSources.ResolveKind(ObsSources.UnversionedKindFor(type), inputKinds) is not null;
        SourceTypeChoice Choice(ObsNewSourceType type, string title, string description, string? reason = null)
        {
            var available = Has(type);
            if (available) return new SourceTypeChoice(type, title, description, true, null);
            if (builtInEngine)
            {
                return new SourceTypeChoice(type, title, description, false, type switch
                {
                    ObsNewSourceType.Screen => "Screen capture didn't start this time. Restarting Stream Studio usually fixes this.",
                    ObsNewSourceType.Window => "Window capture didn't start this time. Restarting Stream Studio usually fixes this.",
                    ObsNewSourceType.Game => "Game capture didn't start this time. Restarting Stream Studio usually fixes this.",
                    _ => "Stream Studio's video engine can't add this.",
                });
            }

            return new SourceTypeChoice(type, title, description, false, reason ?? "Your OBS doesn't have this. Updating OBS adds it.");
        }

        return
        [
            Choice(ObsNewSourceType.Camera, "Camera", "Your webcam, camera or capture card."),
            Choice(ObsNewSourceType.Screen, "Whole screen", "Everything on one of your monitors."),
            Choice(ObsNewSourceType.Window, "A window or app", "Just one window, like your browser."),
            Choice(ObsNewSourceType.Game, "Game", "A game, captured smoothly."),
            Choice(ObsNewSourceType.Picture, "Picture", "A picture from your media or your PC."),
            Choice(ObsNewSourceType.Video, "Video file", "A video that plays in the scene."),
            Choice(ObsNewSourceType.Text, "Text", "Words on screen, in your font and colour."),
            Choice(ObsNewSourceType.WebPage, "Web page", "A web page, like an alerts or chat widget."),
            Choice(ObsNewSourceType.Overlay, "Stream Studio overlay", "Your stickers, goals, timers and text."),
            Choice(ObsNewSourceType.Microphone, "Microphone", "Your voice."),
            Choice(ObsNewSourceType.DesktopAudio, "Desktop audio", "Sound from your PC: games, music, videos."),
            Choice(ObsNewSourceType.AppAudio, "App audio", "Sound from just one app.", "Your OBS can't capture one app's sound. OBS 28 or newer can."),
        ];
    }

    public static IReadOnlyList<LayoutChoice> Layouts(ObsSourceKind kind)
    {
        var all = new List<LayoutChoice>
        {
            new(ObsLayoutPreset.Fill, "Fill", "Cover the whole picture (edges may be cut off)."),
            new(ObsLayoutPreset.Fit, "Fit", "Show all of it, as big as it fits."),
            new(ObsLayoutPreset.Center, "Center", "Put it in the middle."),
            new(ObsLayoutPreset.CameraSmallBottomRight, "Small, bottom right", "A small box in the bottom-right corner."),
            new(ObsLayoutPreset.CameraSmallBottomLeft, "Small, bottom left", "A small box in the bottom-left corner."),
            new(ObsLayoutPreset.CameraSmallTopRight, "Small, top right", "A small box in the top-right corner."),
            new(ObsLayoutPreset.CameraSmallTopLeft, "Small, top left", "A small box in the top-left corner."),
            new(ObsLayoutPreset.CameraMediumBottomRight, "Medium, bottom right", "A bigger box in the bottom-right corner."),
            new(ObsLayoutPreset.CameraMediumBottomLeft, "Medium, bottom left", "A bigger box in the bottom-left corner."),
            new(ObsLayoutPreset.LeftHalf, "Left half", "Show all of it in the left half."),
            new(ObsLayoutPreset.RightHalf, "Right half", "Show all of it in the right half."),
            new(ObsLayoutPreset.TikTokSafeZone, "Keep it in the TikTok area", "Keep it inside the part TikTok's vertical video shows."),
        };

        // Cameras usually go in a corner, so the corners come first for them.
        return kind == ObsSourceKind.Camera
            ? all.OrderBy(c => c.Preset is ObsLayoutPreset.Fill or ObsLayoutPreset.Fit or ObsLayoutPreset.Center ? 1 : 0).ToArray()
            : all;
    }

    /// <summary>Quick layouts for TikTok's tall picture: halves stacked top and bottom instead of side by side, and no TikTok area (it's all TikTok).</summary>
    public static IReadOnlyList<LayoutChoice> TikTokLayouts(ObsSourceKind kind)
    {
        var all = new List<LayoutChoice>
        {
            new(ObsLayoutPreset.Fill, "Fill", "Cover the whole picture (edges may be cut off)."),
            new(ObsLayoutPreset.Fit, "Fit", "Show all of it, as big as it fits."),
            new(ObsLayoutPreset.Center, "Center", "Put it in the middle."),
            new(ObsLayoutPreset.TopHalf, "Top half", "Show all of it in the top half."),
            new(ObsLayoutPreset.BottomHalf, "Bottom half", "Show all of it in the bottom half."),
            new(ObsLayoutPreset.CameraSmallBottomRight, "Small, bottom right", "A small box in the bottom-right corner."),
            new(ObsLayoutPreset.CameraSmallBottomLeft, "Small, bottom left", "A small box in the bottom-left corner."),
            new(ObsLayoutPreset.CameraSmallTopRight, "Small, top right", "A small box in the top-right corner."),
            new(ObsLayoutPreset.CameraSmallTopLeft, "Small, top left", "A small box in the top-left corner."),
            new(ObsLayoutPreset.CameraMediumBottomRight, "Medium, bottom right", "A bigger box in the bottom-right corner."),
            new(ObsLayoutPreset.CameraMediumBottomLeft, "Medium, bottom left", "A bigger box in the bottom-left corner."),
        };

        // A camera on TikTok usually sits over the game, so the halves and corners come first for it.
        return kind == ObsSourceKind.Camera
            ? all.OrderBy(c => c.Preset is ObsLayoutPreset.Fill or ObsLayoutPreset.Fit or ObsLayoutPreset.Center ? 1 : 0).ToArray()
            : all;
    }

    /// <summary>
    /// Why TikTok viewers won't see what she arranges for TikTok, in plain words, or null when they will (or TikTok is
    /// off). The built-in engine makes TikTok's own picture only for “Vertical (crop)” and with an encoder it uses;
    /// otherwise TikTok gets the whole picture (fit or landscape) or the middle of it, as before.
    /// </summary>
    public static string? TikTokLayoutNotUsed(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var tiktok = settings.Destinations.FirstOrDefault(d => d.Kind == DestinationKind.TikTok && d.Enabled);
        if (tiktok is null) return null;
        const string PickCrop = " To use what you arrange here, pick “Vertical (crop)” there.";
        return tiktok.Mode switch
        {
            DestinationMode.VerticalFit => "TikTok is set to “Vertical (fit)” on Go Live, so TikTok viewers see your whole Twitch picture over a blurred copy instead." + PickCrop,
            DestinationMode.Copy => "TikTok is set to “Landscape (as-is)” on Go Live, so TikTok viewers see your Twitch picture as it is instead." + PickCrop,
            _ => settings.Relay.Encoder switch
            {
                EncoderPreference.Qsv => EncoderNote("Intel"),
                EncoderPreference.Amf => EncoderNote("AMD"),
                _ => null,
            },
        };

        static string EncoderNote(string name) =>
            $"The encoder in Settings is {name}, so TikTok viewers see the middle of your Twitch picture instead. To use what you arrange here, pick Auto, NVIDIA or CPU there.";
    }

    // ---------- Quality ----------

    /// <param name="builtInEngine">The preset changes Stream Studio's own video engine: no OBS files, no backup, nothing to close.</param>
    public static QualityPlanView QualityPlan(ObsQualityPlan plan, bool obsRunning, bool builtInEngine = false)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var preset = plan.Preset;
        const string TwitchNote = "Every platform gets this same video. Twitch's rules say Twitch must get the same or better quality, so Stream Studio passes it through unchanged.";

        // The processor making 1080p at 60 is said plainly before she agrees (a graphics card makes it easily).
        var caution = plan.Caution;
        if (builtInEngine)
        {
            return plan.NothingToDo
                ? new QualityPlanView($"{preset.Title} is already set", "Stream Studio already uses these settings.", [], [], "OK", false)
                : new QualityPlanView($"Use {preset.Title}?", $"Stream Studio will send {preset.Short} with a keyframe every 2 seconds. Here's what changes:", plan.Changes, caution is null ? [TwitchNote] : [caution, TwitchNote], "Apply", false);
        }

        if (plan.NothingToDo)
        {
            return new QualityPlanView($"{preset.Title} is already set", "OBS already uses these settings.", [], [], "OK", false);
        }

        var notes = new List<string> { "Stream Studio backs up OBS's settings first. \"Put back my old settings\" undoes this in one click." };
        if (caution is not null) notes.Insert(0, caution);
        if (plan.EncoderChange)
        {
            notes.Add(obsRunning
                ? "To save the encoder settings, Stream Studio closes OBS for a moment and opens it again in the background. Your scenes and sources stay as they are."
                : "Stream Studio saves the encoder settings straight into OBS's files while OBS is closed.");
        }

        notes.Add(TwitchNote);
        var closesObs = plan.EncoderChange && obsRunning;
        return new QualityPlanView($"Use {preset.Title}?", $"OBS will send {preset.Short} with a keyframe every 2 seconds. Here's what changes:", plan.Changes, notes, closesObs ? "Close OBS and apply" : "Apply", closesObs);
    }

    public static string? QualityDisabledReason(ObsStatus obs, RelayStatus relay, bool localHost)
    {
        ArgumentNullException.ThrowIfNull(obs);
        ArgumentNullException.ThrowIfNull(relay);
        if (obs.BuiltInEngine)
        {
            if (obs.State != ObsConnectionState.Connected) return "The video engine is starting. Try again in a moment.";
            return obs.Streaming || relay.Phase == RelayPhase.Live ? "Stop streaming first. Quality never changes while you're live." : null;
        }

        if (!localHost) return "Stream quality can only be changed when OBS is on this PC.";
        if (obs.State != ObsConnectionState.Connected) return "Connect to OBS first.";
        if (obs.Streaming || relay.Phase == RelayPhase.Live) return "Stop streaming first. Quality never changes while you're live.";
        return null;
    }

    // ---------- OBS in the background ----------

    public static ObsBackgroundView Background(ObsProcessStatus process, bool localHost, string host)
    {
        ArgumentNullException.ThrowIfNull(process);
        if (!localHost)
        {
            return new ObsBackgroundView($"OBS runs on another computer ({host}), so Stream Studio can't open or close it.", StudioTone.Neutral, false, false, false, null, null);
        }

        var folder = process.Install?.Folder;
        if (process.Activity is { } activity) return new ObsBackgroundView(activity, StudioTone.Busy, false, false, false, folder, process.Problem);
        return process.State switch
        {
            ObsProcessState.NotFound => new ObsBackgroundView("Stream Studio can't find OBS on this PC.", StudioTone.Warning, false, false, false, null, process.Problem ?? "Install OBS Studio from obsproject.com, or choose the folder you installed it in."),
            ObsProcessState.NotRunning => new ObsBackgroundView("OBS is closed.", StudioTone.Neutral, true, true, false, folder, process.Problem),
            _ when process.WindowVisible => new ObsBackgroundView("OBS is open on screen.", StudioTone.Ok, false, true, true, folder, process.Problem),
            _ => new ObsBackgroundView("OBS is running in the background (in the tray, next to the clock).", StudioTone.Ok, false, true, true, folder, process.Problem),
        };
    }

    public static TwitchFixView? TwitchFix(ObsProfileInfo profile, ObsProcessStatus process, ObsStatus obs, RelayStatus relay)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(obs);
        ArgumentNullException.ThrowIfNull(relay);
        if (!profile.StaleTwitchSignIn) return null;

        string? disabled = null;
        if (obs.Streaming || relay.Phase == RelayPhase.Live) disabled = "Stop streaming first. OBS is never closed while you're live.";
        else if (process.Busy) disabled = process.Activity;
        else if (process.IsRunning && obs.State != ObsConnectionState.Connected) disabled = "Connect to OBS first, so Stream Studio can check it isn't streaming or recording.";

        return new TwitchFixView(
            "Fix the OBS sign-in popup",
            "OBS says \"Failed to authenticate Twitch\" when it starts because of an old sign-in. Your stream isn't affected.",
            "When OBS starts, it may say \"Authentication Failure: Failed to authenticate Twitch … error: 400\". That's an old Twitch sign-in saved in OBS. It doesn't affect your stream: OBS sends your picture to Stream Studio, and Stream Studio sends it to Twitch with your stream key.",
            process.IsRunning
                ? "Stream Studio backs up OBS's settings, closes OBS for a moment (OBS saves the sign-in again when it closes), removes the old sign-in and opens OBS again."
                : "Stream Studio backs up OBS's settings and removes the old sign-in. OBS is closed, so nothing else needs to happen.",
            process.IsRunning ? "Close OBS and fix it" : "Fix it",
            disabled);
    }

    // ---------- Helpers ----------

    /// <summary>Whether OBS runs on this PC, so Stream Studio can open, close and change its files.</summary>
    public static bool IsLocalObs(string? host) => ObsProcessManager.IsLocalHost(host);

    public static string FormatDuration(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        return elapsed.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{elapsed.Minutes}:{elapsed.Seconds:00}");
    }

    private static bool IsActive(DestinationStatus destination) => destination.Phase is not DestinationPhase.Off and not DestinationPhase.Stopped;

    private static string Plural(int count) => count == 1 ? string.Empty : "s";

    private static string JoinNames(IReadOnlyList<string> names)
    {
        var quoted = names.Select(n => $"\"{n}\"").ToList();
        return quoted.Count switch
        {
            0 => string.Empty,
            1 => quoted[0],
            _ => string.Join(", ", quoted.Take(quoted.Count - 1)) + " and " + quoted[^1],
        };
    }
}
