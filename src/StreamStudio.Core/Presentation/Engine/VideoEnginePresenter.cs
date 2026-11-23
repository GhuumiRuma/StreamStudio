using System.Globalization;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Engine.Import;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Presentation.Engine;

/// <summary>The "Stream without OBS" card on Go Live.</summary>
public sealed record EngineOfferView(string Title, string Message, string ActionText);

/// <summary>What a button on the video engine setup page does.</summary>
public enum EngineSetupAction
{
    /// <summary>Copy her OBS scenes into the built-in engine and switch to it.</summary>
    CopyAndSwitch,

    /// <summary>Switch to the built-in engine without copying (it keeps its own scenes, or starts with a simple one).</summary>
    SwitchOnly,
}

public sealed record EngineSetupButton(EngineSetupAction Action, string Text);

/// <summary>The first screen of the video engine setup.</summary>
/// <param name="Steps">What happens when she presses the main button, in order.</param>
/// <param name="Warning">Something to know first (the scenes in Stream Studio get replaced), or null.</param>
/// <param name="Primary">The main button, or null when there's nothing to do here.</param>
/// <param name="Secondary">The other way forward, or null.</param>
/// <param name="DisabledReason">Why the buttons can't be used right now, or null.</param>
public sealed record EngineSetupIntroView(
    string Title,
    string Message,
    IReadOnlyList<string> Steps,
    string? Warning,
    EngineSetupButton? Primary,
    EngineSetupButton? Secondary,
    string? DisabledReason);

/// <summary>A group of notes in the "what was copied" report.</summary>
/// <param name="Id">A stable id for the heading (needs-you, changed or not-copied).</param>
public sealed record EngineReportGroupView(string Id, string Title, string Hint, IReadOnlyList<string> Items);

/// <summary>What happened when her OBS scenes were copied.</summary>
/// <param name="AllGood">"Everything came across as it was." when nothing needs saying, otherwise null.</param>
public sealed record EngineReportView(
    string Title,
    string Summary,
    string? Picture,
    string Copied,
    IReadOnlyList<EngineReportGroupView> Groups,
    string? AllGood,
    string Reassurance);

/// <summary>Settings → Video engine.</summary>
/// <param name="Selected">The engine shown as chosen. Nothing chosen yet shows as her own OBS, which is what runs then.</param>
/// <param name="Status">How the built-in engine is doing ("Ready"), or null with her own OBS.</param>
/// <param name="Details">The engine's version, what makes the video, or what's wrong; null when there's nothing to say.</param>
/// <param name="Copied">When her OBS scenes were copied, or null.</param>
/// <param name="CopyText">The "copy my scenes" button.</param>
/// <param name="LockedReason">Why the choice can't be changed right now (she's live), or null.</param>
public sealed record VideoEngineCardView(
    VideoEngineKind Selected,
    string? Status,
    StudioTone Tone,
    string? Details,
    string? Copied,
    string CopyText,
    bool CanSeeReport,
    string? LockedReason);

/// <summary>A notice from the video engine in the banner at the top of every page.</summary>
/// <param name="CssClass">ss-problem, ss-warning or ss-note.</param>
/// <param name="Role">alert for problems (read out at once), status otherwise.</param>
public sealed record EngineNoticeView(string Text, StudioTone Tone, string CssClass, string Role, string Icon, DateTimeOffset At);

/// <summary>The banner at the top of every page with the built-in engine.</summary>
/// <param name="Restarting">The engine stopped and is starting again, or null.</param>
/// <param name="Failed">The engine stopped and Stream Studio gave up starting it (she can try again), or null.</param>
/// <param name="Notices">Messages she hasn't dismissed yet, newest first.</param>
public sealed record EngineBannerView(string? Restarting, string? Failed, IReadOnlyList<EngineNoticeView> Notices)
{
    public bool IsEmpty => Restarting is null && Failed is null && Notices.Count == 0;
}

/// <summary>The note under the engine choice in the welcome steps.</summary>
/// <param name="Copied">Her scenes were already copied (the action shows what was copied); otherwise the action copies them.</param>
/// <param name="ActionText">The button, or null when there's nothing to do.</param>
public sealed record EngineWelcomeNoteView(string Text, bool Copied, string? ActionText);

/// <summary>
/// Words and choices for setting up and switching the video engine: the offer on Go Live, the setup page, the
/// "what was copied" report, Settings → Video engine and the notices banner. No I/O.
/// </summary>
public static class VideoEnginePresenter
{
    public const string BuiltInTitle = "Built-in (recommended)";

    public const string BuiltInDescription =
        "Stream Studio makes your picture and sound itself. No extra video app needs to be installed or open.";

    public const string OwnObsTitle = "My own OBS (advanced)";

    public const string OwnObsDescription =
        "Stream Studio controls OBS Studio on this PC in the background. Choose this if you rely on OBS plugins.";

    /// <summary>The same choice explained without naming the app again, for screens that use the built-in wording.</summary>
    public const string OwnObsBriefDescription =
        "Stream Studio runs it in the background instead of the built-in engine. Choose this only if you rely on its plugins.";

    public const string LockedWhileLive = "You can change this after you stop streaming.";
    public const string LockedWhileRecording = "You can change this after you stop recording.";

    public const string SetupWhileLive = "You're live right now. Stop streaming first, then come back here.";

    /// <summary>After switching to the built-in engine while her own OBS is still open (it could be holding the camera).</summary>
    public const string ObsStillOpen =
        "OBS is still open (in the tray next to the clock). Close it before you go live, so your camera is free for Stream Studio.";

    /// <summary>How many engine notices the banner shows at once.</summary>
    public const int MaxBannerNotices = 3;

    public const string Cancelled = "Cancelled. Nothing was changed.";

    public const string DownloadFailed = "The video engine couldn't be downloaded. Check your internet connection and try again.";

    public const string SwitchedTitle = "Stream Studio uses its built-in engine now";

    public const string SwitchedToOwnObs = "Stream Studio uses your own OBS again. If it doesn't connect, open OBS setup.";

    public const string SwitchBackNote = "You can switch back to your own OBS any time in Settings.";

    private const string CopyStep = "Copy your scenes, sound and picture quality from OBS. Your OBS stays exactly as it is.";
    private const string SwitchBack = SwitchBackNote;
    private const string NotFoundFallback = "Stream Studio couldn't find OBS's scenes on this PC.";

    // ---------- Go Live offer ----------

    /// <summary>
    /// The "Stream without OBS" card on Go Live, for people who finished setup before the built-in engine existed and
    /// haven't chosen an engine yet. Null once she chose or said "Not now", while she's live (no distractions), and
    /// while the "What's new" note is showing (one note at a time).
    /// </summary>
    public static EngineOfferView? EngineOffer(AppSettings settings, bool live)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (live || !settings.FirstRunCompleted || settings.VideoEngine is not null || settings.BuiltInEngine.SetupOfferDismissed) return null;
        if (StudioPresenter.WhatsNew(settings) is not null) return null;

        return new EngineOfferView(
            "New: stream without OBS",
            "Stream Studio can now make your picture and sound itself. "
            + "It can copy your scenes when you want, and your current setup stays just as it is. " + SwitchBack,
            "Set it up");
    }

    // ---------- Setup page ----------

    /// <summary>The setup page's first screen, once Stream Studio has looked for her OBS scenes.</summary>
    /// <param name="availability">Her OBS scenes, from <see cref="IObsImport.CheckAsync"/>.</param>
    /// <param name="engineHasScenes">Stream Studio's video engine already has scenes of its own (copying replaces them).</param>
    public static EngineSetupIntroView SetupIntro(ObsImportAvailability availability, AppSettings settings, ToolsStatus tools, bool engineHasScenes, bool live)
    {
        ArgumentNullException.ThrowIfNull(availability);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(tools);
        var builtIn = settings.UsesBuiltInEngine();
        var download = tools.EngineState == ToolsState.Ready
            ? null
            : "Download Stream Studio's video engine (about 180 MB). It's checked before it runs.";
        var disabled = live ? SetupWhileLive : null;
        var replaces = engineHasScenes
            ? "This replaces the scenes in Stream Studio with the ones from OBS, so changes you made in Studio are replaced. A backup copy is kept."
            : null;

        if (availability.Found)
        {
            var found = string.Create(
                CultureInfo.InvariantCulture,
                $"Stream Studio found your OBS scenes: “{availability.CollectionName}”, with {Count(availability.Scenes, "scene")} and {Count(availability.Sources, "source")}.");
            if (builtIn)
            {
                var again = settings.BuiltInEngine.ImportedFromObsAt is not null;
                return new EngineSetupIntroView(
                    again ? "Copy your scenes from OBS again" : "Copy your scenes from OBS",
                    found + (again ? " Copy them again if you changed them in OBS." : " Stream Studio can copy them into its video engine."),
                    Steps(download, CopyStep, "Restart the video engine with your scenes."),
                    replaces,
                    new EngineSetupButton(EngineSetupAction.CopyAndSwitch, again ? "Copy them again" : "Copy my scenes"),
                    null,
                    disabled);
            }

            return new EngineSetupIntroView(
                "Stream without OBS",
                found + " Stream Studio can copy them into its built-in video engine, so OBS doesn't need to be open. " + SwitchBack,
                Steps(download, CopyStep, "Switch Stream Studio to its video engine and start it with your scenes."),
                replaces,
                new EngineSetupButton(EngineSetupAction.CopyAndSwitch, "Copy my scenes and switch"),
                new EngineSetupButton(EngineSetupAction.SwitchOnly, engineHasScenes ? "Switch without copying" : "Start fresh instead"),
                disabled);
        }

        var problem = string.IsNullOrWhiteSpace(availability.Problem) ? NotFoundFallback : availability.Problem.Trim();
        if (builtIn)
        {
            return new EngineSetupIntroView("No OBS scenes to copy", problem + " Add your camera, screen and sound in Studio instead.", [], null, null, null, null);
        }

        return new EngineSetupIntroView(
            "Stream without OBS",
            problem + " You can start fresh: Stream Studio makes a simple scene, and you add your camera, screen and sound in Studio. " + SwitchBack,
            Steps(download, "Switch Stream Studio to its video engine and start it.", "Add your camera, screen and sound in Studio."),
            null,
            new EngineSetupButton(EngineSetupAction.SwitchOnly, engineHasScenes ? "Switch to the built-in engine" : "Start fresh"),
            null,
            disabled);
    }

    /// <summary>What she's told when switching without copying worked.</summary>
    public static string Switched(bool engineHasScenes) => engineHasScenes
        ? "Stream Studio switched to its built-in video engine, with the scenes it had before."
        : "Stream Studio switched to its built-in video engine. Add your camera, screen and sound in Studio.";

    /// <summary>The line above the steps, naming the button they belong to.</summary>
    public static string StepsLead(EngineSetupButton button)
    {
        ArgumentNullException.ThrowIfNull(button);
        return $"What happens when you press “{button.Text}”:";
    }

    /// <summary>The heading while a setup button's work runs.</summary>
    public static string WorkingTitle(EngineSetupAction action) => action == EngineSetupAction.CopyAndSwitch
        ? "Copying your scenes from OBS"
        : "Switching to the built-in engine";

    /// <summary>When something unexpected went wrong (the details go to the log).</summary>
    public static string Failed(EngineSetupAction action) => action == EngineSetupAction.CopyAndSwitch
        ? "Stream Studio couldn't copy your scenes. Nothing was changed. Try again in a moment."
        : "Stream Studio couldn't switch to its video engine. Nothing was changed. Try again in a moment.";

    /// <summary>The heading above a problem.</summary>
    public static string FailedTitle(EngineSetupAction action) => action == EngineSetupAction.CopyAndSwitch
        ? "Your scenes weren't copied"
        : "Stream Studio didn't switch";

    /// <summary>A toast for when the setup finished after she left the page.</summary>
    public static string FinishedElsewhere(EngineSetupAction action, bool engineHadScenes) => action == EngineSetupAction.CopyAndSwitch
        ? "Your scenes were copied, and Stream Studio uses its built-in video engine now."
        : Switched(engineHadScenes);

    // ---------- Welcome ----------

    public const string WelcomeQuestion = "How should Stream Studio make your picture?";

    public const string WelcomeHint = "You can change this later in Settings.";

    /// <summary>
    /// The note under the engine choice in the welcome steps: copy her OBS scenes, or that they were copied. Null
    /// unless the built-in engine is chosen.
    /// </summary>
    /// <param name="obsScenes">Her OBS scenes, or null while Stream Studio is still looking.</param>
    public static EngineWelcomeNoteView? WelcomeNote(AppSettings settings, bool obsScenesFound, CultureInfo? culture = null, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.UsesBuiltInEngine()) return null;
        if (settings.BuiltInEngine.ImportedFromObsAt is { } at)
        {
            return new EngineWelcomeNoteView($"Your scenes were copied on {Date(at, culture, zone)}.", true, "See what was copied");
        }

        return obsScenesFound ? null : new EngineWelcomeNoteView("You'll add your camera, screen and sound in Studio after setup.", false, null);
    }

    public static EngineWelcomeNoteView? WelcomeNote(AppSettings settings, ObsImportAvailability? obsScenes, CultureInfo? culture = null, TimeZoneInfo? zone = null) =>
        obsScenes is null ? null : WelcomeNote(settings, obsScenes.Found, culture, zone);

    // ---------- Report ----------

    /// <summary>The "what was copied" report: the summary first, then what needs her, what changed and what didn't come across.</summary>
    public static EngineReportView Report(ObsImportReport report, CultureInfo? culture = null, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        var groups = new List<EngineReportGroupView>();
        Add(ObsImportNoteKind.Action, "needs-you", "Needs you", "Do these in Studio before you go live.");
        Add(ObsImportNoteKind.Changed, "changed", "Changed so it works here", "Stream Studio adjusted these for you.");
        Add(ObsImportNoteKind.NotImported, "not-copied", "Didn't come across", "These stay in OBS but aren't in Stream Studio.");

        return new EngineReportView(
            "Your scenes are in Stream Studio",
            string.Create(
                CultureInfo.InvariantCulture,
                $"Stream Studio copied {Count(report.Scenes, "scene")} and {Count(report.Sources, "source")} from “{report.CollectionName}” and switched to its built-in video engine."),
            string.IsNullOrWhiteSpace(report.Picture) ? null : $"Picture and quality: {report.Picture.Trim()}.",
            $"Copied on {Date(report.ImportedAt, culture, zone)}.",
            groups,
            report.Complete ? "Everything came across as it was." : null,
            "Your OBS is unchanged. To use it again, choose My own OBS in Settings, under Video engine.");

        void Add(ObsImportNoteKind kind, string id, string title, string hint)
        {
            var items = report.Notes.Where(n => n.Kind == kind && !string.IsNullOrWhiteSpace(n.Text)).Select(n => n.Text.Trim()).ToList();
            if (items.Count > 0) groups.Add(new EngineReportGroupView(id, title, hint, items));
        }
    }

    // ---------- Settings ----------

    /// <summary>Settings → Video engine.</summary>
    /// <param name="hasReport">There's a "what was copied" report to look at again.</param>
    public static VideoEngineCardView Card(
        AppSettings settings,
        BuiltInEngineStatus engine,
        ObsStatus obs,
        ToolsStatus tools,
        bool hasReport,
        bool live,
        CultureInfo? culture = null,
        TimeZoneInfo? zone = null,
        bool recording = false)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(obs);
        ArgumentNullException.ThrowIfNull(tools);
        var imported = settings.BuiltInEngine.ImportedFromObsAt;
        var copyText = imported is null ? "Copy my scenes from OBS" : "Copy my scenes from OBS again";
        var locked = live ? (recording ? LockedWhileRecording : LockedWhileLive) : null;
        var selected = settings.VideoEngine ?? VideoEngineKind.OwnObs;
        if (selected != VideoEngineKind.BuiltIn)
        {
            return new VideoEngineCardView(selected, null, StudioTone.Neutral, null, null, copyText, false, locked);
        }

        var pill = StudioPresenter.EnginePill(engine, obs, tools);
        const string Prefix = "Video engine: ";
        var status = pill.Text.StartsWith(Prefix, StringComparison.Ordinal) ? pill.Text[Prefix.Length..] : pill.Text;
        var tone = pill.CssClass switch
        {
            "connected" => StudioTone.Ok,
            "problem" => StudioTone.Error,
            _ when tools.EngineState == ToolsState.Installing
                || (tools.EngineState == ToolsState.Ready && engine.State is BuiltInEngineState.Starting or BuiltInEngineState.Stopping or BuiltInEngineState.Running) => StudioTone.Busy,
            _ => StudioTone.Neutral,
        };

        return new VideoEngineCardView(
            selected,
            status,
            tone,
            Details(engine, tools),
            imported is { } at ? $"Your scenes were copied on {Date(at, culture, zone)}." : null,
            copyText,
            hasReport,
            locked);
    }

    /// <summary>The question before going back to her own OBS.</summary>
    public static ConfirmView SwitchToOwnObs(bool live, bool recording = false) => live
        ? new ConfirmView("Use your own OBS again?", recording ? LockedWhileRecording : LockedWhileLive, "Close", CanConfirm: false)
        : new ConfirmView(
            "Use your own OBS again?",
            "Stream Studio closes its video engine and connects to OBS on this PC instead, so OBS needs to be open. "
            + "Your scenes in Stream Studio are kept, so you can switch back any time.",
            "Use my own OBS");

    // ---------- Notices ----------

    /// <summary>
    /// The engine notices to show in the banner: newest first, at most <paramref name="max"/>, and only those raised
    /// after she last dismissed the banner.
    /// </summary>
    /// <param name="notices">Notices in the order they were raised (oldest first); repeats are shown once.</param>
    public static IReadOnlyList<EngineNoticeView> Notices(IEnumerable<EngineNotice> notices, DateTimeOffset? dismissedAt, int max = MaxBannerNotices)
    {
        ArgumentNullException.ThrowIfNull(notices);
        return notices
            .Where(n => n is not null && !string.IsNullOrWhiteSpace(n.Message) && (dismissedAt is null || n.At > dismissedAt))
            .Distinct()
            .Reverse()
            .Take(Math.Max(0, max))
            .Select(View)
            .ToList();
    }

    public static EngineNoticeView View(EngineNotice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        return notice.Level switch
        {
            EngineNoticeLevel.Error => new EngineNoticeView(notice.Message, StudioTone.Error, "ss-problem", "alert", "⚠", notice.At),
            EngineNoticeLevel.Warning => new EngineNoticeView(notice.Message, StudioTone.Warning, "ss-warning", "status", "⚠", notice.At),
            _ => new EngineNoticeView(notice.Message, StudioTone.Neutral, "ss-note", "status", "ℹ", notice.At),
        };
    }

    /// <summary>Whether a notice is worth a tray balloon when Stream Studio's window isn't in front (problems only).</summary>
    public static bool WorthABalloon(EngineNotice notice) =>
        notice is not null && notice.Level is EngineNoticeLevel.Warning or EngineNoticeLevel.Error && !string.IsNullOrWhiteSpace(notice.Message);

    /// <summary>The tray balloon's title for a notice.</summary>
    public static string BalloonTitle(EngineNoticeLevel level) => level == EngineNoticeLevel.Error
        ? "The video engine needs you"
        : "Video engine";

    /// <summary>The line in the banner while the engine is starting again after it stopped, or null otherwise.</summary>
    public static string? Restarting(BuiltInEngineStatus engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        if (engine.State != BuiltInEngineState.Restarting) return null;
        return string.IsNullOrWhiteSpace(engine.Message) ? "The video engine stopped. Starting it again…" : engine.Message.Trim();
    }

    /// <summary>
    /// The banner: the engine starting again or given up on (which stay until that's over), then notices she hasn't
    /// dismissed. The notice saying it gave up isn't repeated under the line that says so.
    /// </summary>
    public static EngineBannerView Banner(BuiltInEngineStatus engine, IEnumerable<EngineNotice> notices, DateTimeOffset? dismissedAt, int max = MaxBannerNotices)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(notices);
        var failed = engine.State != BuiltInEngineState.Failed ? null
            : string.IsNullOrWhiteSpace(engine.Message) ? "The video engine stopped and Stream Studio couldn't start it again. Press Try again."
            : engine.Message.Trim();
        var shown = notices.Where(n => n is not null && (failed is null || !string.Equals(n.Message?.Trim(), failed, StringComparison.Ordinal)));
        return new EngineBannerView(Restarting(engine), failed, Notices(shown, dismissedAt, max));
    }

    // ---------- Helpers ----------

    /// <summary>
    /// How the downloaded tools are doing, in one line: MediaMTX and FFmpeg (the relay), plus the video engine when
    /// it's the chosen one.
    /// </summary>
    public static string ToolsSummary(ToolsStatus status, bool builtIn)
    {
        ArgumentNullException.ThrowIfNull(status);
        var relay = status.State == ToolsState.Ready
            ? $"MediaMTX {status.MediaMtxVersion}, FFmpeg {status.FfmpegVersion}{(status.UsingCustomFfmpeg ? " (your FFmpeg)" : string.Empty)}"
            : null;
        if (!builtIn)
        {
            return relay is not null ? "Ready — " + relay : Text(status.Error) ?? "MediaMTX and FFmpeg aren't downloaded yet.";
        }

        if (relay is not null && status.EngineState == ToolsState.Ready)
        {
            return $"Ready — video engine {status.EngineVersion}, {relay}";
        }

        if (status.State == ToolsState.Failed && Text(status.Error) is { } error) return error;
        if (status.EngineState == ToolsState.Failed && Text(status.EngineError) is { } engineError) return engineError;
        if (status.State == ToolsState.Installing || status.EngineState == ToolsState.Installing) return "Downloading…";
        return status.State == ToolsState.Ready
            ? "MediaMTX and FFmpeg are ready. The video engine isn't downloaded yet."
            : "The video engine, MediaMTX and FFmpeg aren't downloaded yet.";

        static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>"1 scene", "3 scenes".</summary>
    public static string Count(int count, string noun) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {noun}{(count == 1 ? string.Empty : "s")}");

    /// <summary>The day in her own time zone and words, e.g. "Sunday, October 4, 2026".</summary>
    public static string Date(DateTimeOffset at, CultureInfo? culture = null, TimeZoneInfo? zone = null)
    {
        var local = TimeZoneInfo.ConvertTime(at, zone ?? TimeZoneInfo.Local);
        return local.ToString("D", culture ?? CultureInfo.CurrentCulture);
    }

    private static string? Details(BuiltInEngineStatus engine, ToolsStatus tools)
    {
        if (tools.EngineState == ToolsState.Failed) return tools.EngineError;
        if (tools.EngineState != ToolsState.Ready) return null;
        if (engine.State == BuiltInEngineState.Failed) return engine.Message;

        var version = engine.ObsVersion ?? tools.EngineVersion;
        var family = ObsQuality.FamilyOf(engine.VideoEncoder);
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(version)) parts.Add($"Video engine {version}.");
        if (family != ObsEncoderFamily.Unknown) parts.Add($"Makes the video with {ObsQuality.EncoderName(family)}.");
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    private static string[] Steps(params string?[] steps) => [.. steps.Where(s => s is not null).Select(s => s!)];
}
