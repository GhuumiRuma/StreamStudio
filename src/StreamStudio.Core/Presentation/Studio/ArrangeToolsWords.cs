namespace StreamStudio.Core.Presentation.Studio;

/// <summary>What the arrange panel says when it tells her what happened (the labels and hints stay in the panel).</summary>
public static class ArrangeToolsWords
{
    public const string TikTokOrder = "TikTok shows things in the same front-to-back order as Twitch. Switch to Twitch to change it.";

    public const string CouldntCrop = "Couldn't crop it.";
    public const string CouldntChange = "Couldn't change it.";
    public const string CouldntMove = "Couldn't move it.";
    public const string CouldntMoveInBox = "Couldn't move the picture in its box.";
    public const string CouldntTurn = "Couldn't turn it.";
    public const string CouldntUseLayout = "Couldn't use that layout.";
    public const string CouldntUndo = "Couldn't undo that.";
    public const string CouldntRedo = "Couldn't redo that.";
    public const string CouldntUnlock = "Couldn't unlock it.";
    public const string CouldntChangeTikTok = "Couldn't change what TikTok shows.";
    public const string CouldntDelete = "Couldn't delete it.";
    public const string CouldntSave = "Couldn't save it.";
    public const string CouldntRename = "Couldn't rename it.";

    public const string TypeANumber = "Type a number.";
    public const string AlreadyDone = "That's already done.";
    public const string NothingToUndo = "Nothing to undo.";
    public const string NothingToRedo = "Nothing to redo.";
    public const string UnlockedThem = "Unlocked them.";
    public const string LayoutNothingChanged = "Nothing changed: it already looks like that, or nothing in this scene matches it.";

    public const string GiveItAName = "Give it a name.";
    public const string NameTooLong = "That name is too long.";
    public const string NameTaken = "You already have a layout called that. Pick another name.";
    public const string SceneGone = "That scene isn't there any more.";
    public const string LayoutGone = "That layout isn't in My layouts any more.";
    public const string NothingToSave = "There's nothing here to save yet: sounds and things that haven't sent a picture can't be saved in a layout.";

    public static string Failed(string failure, string reason) => $"{failure} {reason}";

    public static string Undone(string? description) => $"Undone: {description}.";

    public static string Redone(string? description) => $"Redone: {description}.";

    public static string Unlocked(string sourceName) => $"Unlocked “{sourceName}”.";

    public static string LayoutsFull(int count) => $"You have {count} layouts saved. Delete one to save another.";

    public static string Saved(string name) => $"Saved “{name}” to My layouts.";

    public static string Renamed(string name) => $"Renamed it “{name}”.";

    public static string Replaces(string name) => $"This replaces your layout “{name}”.";

    public static string NamingIntro(int count, string sceneName, string? firstSource) => count switch
    {
        0 => $"Saves where everything in “{sceneName}” is, so you can put it all back later, in this scene or another one with the same things.",
        1 => $"Saves the spot “{firstSource}” is in, with its size, turn and crop, so you can put anything in the same spot later.",
        _ => $"Saves where these {count} things are, so you can put them back later, in this scene or another one with the same things.",
    };

    public static string SpotName(string sourceName) => $"{sourceName} spot";

    public static string LayoutName(string sceneName) => $"{sceneName} layout";
}
