using StreamStudio.Core.History;

namespace StreamStudio.Core.Presentation.Changes;

/// <summary>The words for the header Undo and Redo buttons and the change bar: plain, short, and never jargon.</summary>
public static class HistoryWords
{
    public const string UndoLabel = "Undo";
    public const string RedoLabel = "Redo";
    public const string NothingToUndo = "Undo (Ctrl+Z): nothing to undo yet";
    public const string NothingToRedo = "Redo (Ctrl+Y): nothing to redo";
    public const string Busy = "Wait a moment, something is still being changed.";
    public const string TryAgain = "Try again";
    public const string Dismiss = "Dismiss";
    public const string CouldNotPutBack = "That change could not be put back this time.";

    // What the Recent changes list says for edits made on the pages.
    public const string MovedChatOverlay = "Moved the chat overlay";
    public const string AddedToGoal = "Added to a goal";
    public const string ChangedGoalProgress = "Changed a goal's progress";
    public const string MovedGoal = "Moved a goal";
    public const string AddedSoundboard = "Added a soundboard";
    public const string ChangedMainVolume = "Changed the main volume";
    public const string AddedStickerGroup = "Added a sticker group";
    public const string MovedText = "Moved a text";
    public const string MovedTimer = "Moved a timer";
    public const string MovedOrResizedItem = "Moved or resized an item";
    public const string MovedItem = "Moved an item";
    public const string MovedItemIntoSafeArea = "Moved an item into the vertical safe area";
    public const string ResizedOrMovedItem = "Resized or moved an item";
    public const string AddedSocialLink = "Added a social link";

    /// <summary>The tooltip for the Undo button: what it would take back, or why the next change can't be undone.</summary>
    public static string UndoTip(HistoryItem? next, bool busy)
    {
        if (busy) return Busy;
        if (next is null) return NothingToUndo;
        return next.Available ? $"Undo: {next.Description} (Ctrl+Z)" : $"Can't undo “{next.Description}”: {next.UnavailableReason}";
    }

    /// <summary>The tooltip for the Redo button.</summary>
    public static string RedoTip(HistoryItem? next, bool busy)
    {
        if (busy) return Busy;
        if (next is null) return NothingToRedo;
        return next.Available ? $"Redo: {next.Description} (Ctrl+Y)" : $"Can't redo “{next.Description}”: {next.UnavailableReason}";
    }

    public const string RecentLabel = "Recent changes";
    public const string RecentTip = "Recent changes: see what you changed and go back several steps at once";
    public const string RecentEmpty = "Nothing changed yet.";

    /// <summary>Plain name for where a change was made, shown beside it in the Recent changes list.</summary>
    public static string AreaName(string? area) => area switch
    {
        "soundboards" => "Sounds",
        "stickers" => "Stickers",
        "goals" => "Goals",
        "timers" => "Timers",
        "texts" => "Texts",
        "socials" => "Social links",
        "screens" => "Screens",
        "chat" => "Chat",
        "alerts" => "Alerts",
        "settings" => "Settings",
        "layout" => "Layout",
        "scenes" => "Scenes",
        "sources" => "Sources",
        _ => "Other",
    };

    public const string RecentHeading = "Pick a change to undo it and everything after it";

    /// <summary>One line of the Recent changes list: the change, where, and how long ago. A change that can't be undone says why.</summary>
    public static string RecentLine(HistoryItem item, DateTimeOffset now)
    {
        var line = $"{item.Description} · {AreaName(item.Area)} · {Ago(now - item.At)}";
        return item.Available ? line : $"{line}: can't undo. {item.UnavailableReason}";
    }

    /// <summary>What a screen reader says for a line: the action first, then the line.</summary>
    public static string RecentAccessibleName(HistoryItem item, DateTimeOffset now) =>
        item.Available ? $"Undo up to here: {RecentLine(item, now)}" : RecentLine(item, now);

    public static string Ago(TimeSpan age) => age.TotalSeconds < 60 ? "just now"
        : age.TotalMinutes < 60 ? $"{(int)age.TotalMinutes} min ago"
        : age.TotalHours < 24 ? $"{(int)age.TotalHours} h ago"
        : $"{(int)age.TotalDays} d ago";

    /// <summary>The note shown after a change is made.</summary>
    public static string Changed(string description) => description;

    public static string Moved(string name, bool up) => $"Moved “{name}” {(up ? "up" : "down")}";

    public static string AddedScene(string name) => $"Added the scene “{name}”";

    public static string RenamedScene(string from, string to) => $"Renamed the scene “{from}” to “{to}”";

    public static string DuplicatedScene(string name) => $"Duplicated the scene “{name}”";

    public static string DeletedScene(string name) => $"Deleted the scene “{name}”";

    public static string HidItem(string name) => $"Hid “{name}”";

    public static string ShowedItem(string name) => $"Showed “{name}”";

    public static string LockedItem(string name) => $"Locked “{name}”";

    public static string UnlockedItem(string name) => $"Unlocked “{name}”";

    public static string RemovedItem(string name) => $"Removed “{name}”";

    public static string AddedSource(string name) => $"Added “{name}”";

    public static string AddedOverlay(IReadOnlyList<string> scenes) => scenes.Count == 1 ? $"Added the overlay to “{scenes[0]}”" : $"Added the overlay to {scenes.Count} scenes";

    public static string RenamedSource(string from, string to) => $"Renamed “{from}” to “{to}”";

    public static string ChangedSource(string name) => $"Changed “{name}”";

    public static string AddedEffect(string effect, string source) => $"Added the effect “{effect}” to “{source}”";

    public static string RemovedEffect(string effect, string source) => $"Removed the effect “{effect}” from “{source}”";

    public static string EffectOn(string effect, string source) => $"Turned on “{effect}” for “{source}”";

    public static string EffectOff(string effect, string source) => $"Turned off “{effect}” for “{source}”";

    public static string MovedEffect(string effect, string source) => $"Moved the effect “{effect}” on “{source}”";

    public static string ChangedEffect(string effect, string source) => $"Changed the effect “{effect}” on “{source}”";

    public static string ChangedVolume(string name) => $"Changed the volume of “{name}”";

    public const string PrivateLinkNotKept = "Undo can't bring back a private link. Paste it again.";
    public const string ChangedTheme = "Changed the colour theme";
    public const string ChangedCloseBehaviour = "Changed what closing the window does";
    public const string ChangedVideoQuality = "Changed the video quality";
    public const string ChangedVerticalLook = "Changed the phone-screen layout";
    public const string ChangedEncoder = "Changed the video encoder";
    public const string ChangedPort = "Changed the port";
    public const string ChangedOtherPc = "Changed the other-PC setting";
    public const string SwitchedVideoEngine = "Switched the video engine";
    public const string ChangedSetting = "Changed a setting";
    public const string ChangedRecordingSetting = "Changed a recording setting";
    public const string ChangedShortcut = "Changed a shortcut";
    public const string ChangedDestination = "Changed a stream destination";
    public const string TurnedDestinationOnOff = "Turned a stream destination on or off";
    public const string ChangedServer = "Changed a destination's server";
    public const string ResetServer = "Put a destination's server back to normal";
    public const string RenamedDestination = "Renamed a stream destination";
    public const string ChangedStreamKey = "Changed a stream key";
    public static string DeletedReward(string name) => $"Deleted the reward “{name}”";
    public const string RewardTitleTaken = "There is already a reward with that title on Twitch, so this one can't be made again.";
    public const string RewardNotMade = "Couldn't make that reward again. Check Twitch is connected and try again.";
    public static string DeletedClip(string name) => $"Deleted the clip “{name}”";
    public const string ClipNameTaken = "Another file now has that clip's name. Move or rename it, then try again.";
    public const string ClipGone = "That clip isn't in the trash any more.";
    public const string ClipBusy = "The clip is being used by another program. Close it and try again.";
    public const string ChangedStreamRecording = "Changed how streams are recorded";
    public const string ChangedRecordingOnOff = "Changed whether streams are recorded";
    public const string ChangedRecordingCleanup = "Changed automatic clean-up of recordings";
    public const string ChangedRecordingKeepDays = "Changed how many days recordings are kept";
    public const string ChangedRecordingMaxStorage = "Changed how much space recordings can use";
    public const string ChangedRecordingVoiceClips = "Changed voice clips";
    public const string StopTheStreamFirst = "Stop the stream first, then try again.";
    public const string StopTheRecordingFirst = "Stop the recording first, then try again.";
    public const string NothingToPutBack = "There's nothing to put back for this one.";
    public static string LetViewersHear(string name) => $"Let viewers hear “{name}” too";
    public static string HearInHeadphones(string name, bool on) => on ? $"Turned on hearing “{name}” in your headphones" : $"Turned off hearing “{name}” in your headphones";

    public static string ChoseMainMic(string name) => $"Chose “{name}” as your main microphone";

    public static string ChoseHeadphones(string name) => $"Chose {name} for your headphones";

    public static string SavedLayout(string name) => $"Saved “{name}” to My layouts";

    public static string RenamedLayout(string from, string to) => $"Renamed the layout “{from}” to “{to}”";

    public static string DeletedLayout(string name) => $"Deleted “{name}” from My layouts";

    public const string ChangedLook = "Changed your makeup look";

    public static string UsedLook(string name) => $"Used the look “{name}”";

    public const string StartedLookAgain = "Started your makeup look again";

    public const string SwitchedLookOff = "Switched all your makeup off";

    public static string SavedLook(string name) => $"Saved “{name}” to My looks";

    public static string RenamedLook(string from, string to) => $"Renamed the look “{from}” to “{to}”";

    public static string DeletedLook(string name) => $"Deleted “{name}” from My looks";

    public static string OpenedLook(string name) => $"Opened the look “{name}”";

    public static string RenamedRecording(string from, string to) => $"Renamed the recording “{from}” to “{to}”";

    public static string DeletedRecording(string name) => $"Deleted the recording “{name}”";

    public static string AddedRecording(string name) => $"Added the recording “{name}”";

    public static string AddedRecordings(int count) => count == 1 ? "Added 1 sound to My recordings" : $"Added {count} sounds to My recordings";

    /// <summary>Marks a change to something viewers are watching right now.</summary>
    public static string NameTaken(string name) => $"Something else is called “{name}” now, so this can't be put back.";

    public static string OnStream(string description) => $"{description} (on stream)";

    public static string AddedSounds(int count) => count == 1 ? "Added a sound" : $"Added {count} sounds";

    public static string AddedStickers(int count) => count == 1 ? "Added a sticker" : $"Added {count} stickers";

    /// <summary>The note after Undo or Redo worked, with a way to go back.</summary>
    public static string Stepped(bool undo, string description) => $"{(undo ? "Undone" : "Redone")}: {description}";

    /// <summary>The note when a change can't be undone or redone for a lasting reason.</summary>
    public static string CannotBecause(bool undo, string? description, string reason) =>
        string.IsNullOrWhiteSpace(description) ? reason : $"Can't {(undo ? "undo" : "redo")} “{description}”: {reason}";

    /// <summary>The note shown when Undo or Redo couldn't put something back.</summary>
    public static string AlreadyBack(string description) => $"“{description}” was already back the way it was.";

    public static string StoppedAt(string? description, string? reason, int count) =>
        (count > 0 ? $"{(count == 1 ? "Undid 1 change" : $"Undid {count} changes")}. " : "") +
        (string.IsNullOrWhiteSpace(description) ? reason : $"Stopped at “{description}”: {reason}");

    public static string SkippedOne(string description, string reason) => $"“{description}”: {reason}";

    /// <summary>The words after "Undo up to here" left some changes as they were.</summary>
    public static string Skipped(IReadOnlyList<string> skipped) =>
        (skipped.Count == 1 ? "1 change couldn’t be undone: " : $"{skipped.Count} changes couldn’t be undone: ") + string.Join("; ", skipped);

    public static string UndoneMany(int count) => count == 1 ? "Undid 1 change" : $"Undid {count} changes";

    public static string CouldNot(bool undo, string? reason) =>
        string.IsNullOrWhiteSpace(reason) ? $"Couldn't {(undo ? "undo" : "redo")} that." : $"Couldn't {(undo ? "undo" : "redo")} that. {reason}";
}
