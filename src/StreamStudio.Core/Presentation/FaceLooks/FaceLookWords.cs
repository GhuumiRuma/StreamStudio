using System.Globalization;
using StreamStudio.Core.FaceLooks;
using StreamStudio.Engine.Contracts.FaceLooks;

namespace StreamStudio.Core.Presentation.FaceLooks;

/// <summary>Plain words for makeup and touch-up: what it does, what each setting means and what happened to a saved look.</summary>
public static class FaceLookWords
{
    public const string Title = FaceLookFilter.DefaultName;

    public const string Intro =
        "Smooths and evens out your skin and adds makeup, and follows your face as you move. It all happens on this PC. Nothing is sent anywhere.";

    /// <summary>Shown beside the effects when Stream Studio isn't making the picture itself.</summary>
    public const string OwnObsNote =
        "Makeup and touch-up needs Stream Studio's own video engine, and you're using your own OBS. You can change this in Settings, under Video engine.";

    public const string NoChangeHint =
        "Can't see a change? Make sure your face is in view and well lit. Nothing shows while your face can't be found.";

    public const string CompareOff = "Show without";
    public const string CompareOn = "Show makeup again";
    public const string CompareHint = "See your picture with and without makeup. Your settings stay as they are.";
    public const string SwitchedOffInList = "This effect is switched off in your list of effects, so your picture shows without it.";

    public const string StrengthLabel = "Strength of the whole look";
    public const string StrengthHint = "Turn the whole look up or down without changing any single setting.";

    public const string WhoLabel = "Who gets makeup";

    public const string TrackingTitle = "Following your face";
    public const string SteadyLabel = "Keep it steady";
    public const string SteadyHint = "Higher keeps makeup from wobbling when you hold still. Lower follows quick head movements more closely.";
    public const string RateLabel = "How often it looks for your face";
    public const string RateHint = "Lower goes easier on your PC. Higher keeps up better when you move around a lot.";
    public const string HoldBackLabel = "Keep makeup on during quick moves";
    public const string HoldBackHint = "Shows your camera a moment later (one camera picture) so the makeup lands exactly on your face, even when you move fast. Your microphone waits just as long, so your voice still matches your lips.";
    public const string CostNote = "Makeup and touch-up uses some of your PC's power. If your stream or recording stutters, lower how often it looks for your face.";

    public const string PresetsTitle = "Ready-made looks";
    public const string SavedTitle = "My looks";
    public const string SavedNone = "None yet.";
    public const string SaveButton = "Save this look…";
    public const string ImportButton = "Open a look from a file…";
    public const string ExportButton = "Save this look to a file…";
    public const string ResetButton = "Start again with Natural";
    public const string SwitchOffButton = "Switch everything off";

    public const string TouchUpTitle = "Touch-up";
    public const string TouchUpHint = "Gentle fixes that keep you looking like you.";
    public const string MakeupTitle = "Makeup";
    public const string MakeupHint = "Colour for your lips, cheeks, eyes and brows.";

    public const string NamePlaceholder = "For example, Date night";
    public const string StartedAgain = "Started again with Natural.";
    public const string SwitchedOff = "Switched everything off.";
    public const string CantChange = "Couldn't change your look.";
    public const string CantCompare = "Couldn't switch your makeup off and on.";

    public const string QuickHelp =
        "Switch makeup and touch-up on or off for the cameras in your picture right now. Switching it off keeps your look, so it's ready next time. “Adjust…” opens every setting.";
    public const string QuickSwitch = "Makeup";
    public const string QuickAdjust = "Adjust…";
    public const string QuickCantChange = "Couldn't change your makeup.";

    public const string NameTaken = "You already have a look called that. Pick another name.";
    public const string NotThere = "That look isn't in My looks any more.";
    public const string NeedsName = "Give it a name.";
    public const string NameTooLong = "That name is too long.";

    public const string FileMissing = "That file isn't there any more.";
    public const string FileTooBig = "That file is too big to be a makeup look.";
    public const string FileNotALook = "That file isn't a makeup look Stream Studio can open.";
    public const string FileCantOpen = "Couldn't open that file. Check it isn't open in another app and try again.";
    public const string CantSaveFile = "Couldn't save the file. Check there's space on your PC and try again.";

    public static string WhoName(FaceLookWho who) => who == FaceLookWho.Main ? "Just the main face" : "Everyone in the picture";

    public static string WhoHint(FaceLookWho who) => who == FaceLookWho.Main
        ? "Only the biggest face gets makeup. Guests and people walking past stay as they are."
        : "Every face in the picture gets makeup.";

    /// <summary>A percentage like "40%".</summary>
    public static string Percent(double value) =>
        string.Create(CultureInfo.InvariantCulture, $"{(int)Math.Round((double.IsFinite(value) ? value : 0) * 100)}%");

    /// <summary>What a slider is set to, in words: "40%", or for a slider between two ends, "Warmer 30%".</summary>
    public static string FieldValue(FaceLookField field, double value)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (field.Kind != FaceLookFieldKind.Signed)
        {
            return Percent(value);
        }

        if (!double.IsFinite(value) || Math.Abs(value) < 0.005)
        {
            return "No change";
        }

        var (low, high) = Ends(field);
        return string.Create(CultureInfo.InvariantCulture, $"{(value < 0 ? low : high)} {Percent(Math.Abs(value))}");
    }

    /// <summary>"Cooler to warmer" gives ("Cooler", "Warmer").</summary>
    private static (string Low, string High) Ends(FaceLookField field)
    {
        var parts = field.Label.Split(" to ", 2, StringSplitOptions.TrimEntries);
        return parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0
            ? (parts[0], char.ToUpperInvariant(parts[1][0]) + parts[1][1..])
            : ("Less", "More");
    }

    public static string RateText(double rate) =>
        string.Create(CultureInfo.InvariantCulture, $"{(int)Math.Round(FaceLookFilter.CleanRate(rate))} times a second");

    public static string SteadyText(double steadiness)
    {
        var value = FaceLookFilter.CleanSteadiness(steadiness);
        return value < 0.25 ? "Quick to follow" : value < 0.75 ? "Balanced" : "Very steady";
    }

    /// <summary>One line about what's on in a look, for under its name.</summary>
    public static string Summary(FaceLook look)
    {
        ArgumentNullException.ThrowIfNull(look);
        var on = FaceLookSchema.Features.Where(f => look.IsOn(f)).ToList();
        if (on.Count == 0)
        {
            return "Nothing is switched on yet.";
        }

        if (look.Intensity <= 0)
        {
            return "Everything is turned all the way down, so nothing shows.";
        }

        var shown = string.Join(", ", on.Take(3).Select(f => f.Label));
        return on.Count <= 3 ? shown : string.Create(CultureInfo.InvariantCulture, $"{shown} and {on.Count - 3} more");
    }

    public static string LibraryFull(int count) =>
        string.Create(CultureInfo.InvariantCulture, $"You have {count} looks saved. Delete one to save another.");

    public static string WillReplace(string name) => $"This replaces your look “{name}”.";

    public static string Saved(string name) => $"Saved “{name}” to My looks.";

    public static string Renamed(string name) => $"Renamed it “{name}”.";

    public static string Deleted(string name) => $"Deleted “{name}” from My looks.";

    public static string Opened(string name) => $"Opened “{name}” and added it to My looks.";

    public static string Exported(string name) => $"Saved “{name}” to a file.";

    public static string Used(string name) => $"Using “{name}”.";
}
