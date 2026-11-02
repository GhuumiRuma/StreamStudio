using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace StreamStudio.Core.Obs;

/// <summary>
/// Many messages talk about OBS, because with "My own OBS" it does the video work. With the built-in engine she never
/// sees OBS, so <see cref="ForEngine"/> rewrites them in plain words about Stream Studio and its video engine. Known
/// phrases get hand-written replacements; any other "OBS" becomes "the video engine", so the name never shows.
/// </summary>
public static partial class EngineWording
{
    // Replaced everywhere in the message, in this order, so whole sentences come before the phrases inside them.
    private static readonly (string Obs, string Engine)[] Phrases =
    [
        ("Connect to OBS first.", "The video engine is still starting. Try again in a moment."),
        ("It may have just been changed in OBS.", "It may have just changed."),
        ("Your version of OBS can't do this yet. Updating OBS adds it.", "Stream Studio can't do this yet."),
        ("Stop streaming or recording in OBS first.", "Stop streaming or recording first."),
        ("Something in OBS already has that name.", "Something already has that name."),
        ("On stream needs the overlay in OBS with “Control audio via OBS”.", "On stream needs the Stream Studio overlay in your scene."),
        ("Asking OBS what it can add…", "Checking what you can add…"),
        (", or lower OBS's output resolution.", ", or pick a lighter stream quality on the Studio page."),
        ("OBS is below 1080p", "Your stream is below 1080p"),
        ("OBS has no scenes yet.", "There are no scenes yet."),
        ("OBS has no sound yet.", "There's no sound yet."),
        ("OBS only plays it in your headphones.", "It only plays in your headphones."),
        ("This is the video OBS sends to Stream Studio, and Stream Studio sends to each platform.", "This is the video Stream Studio sends to each platform."),
        ("Asking OBS…", "Looking…"),
        ("isn't in OBS any more", "isn't there any more"),
        ("Overlay in OBS:", "Overlay on stream:"),
        ("Add the overlay in OBS", "Add the overlay to a scene"),
        ("not in OBS.", "not on stream."),
        ("your OBS stream", "your stream"),
        ("once OBS is connected", "once the video engine is running"),
        ("OBS isn't connected", "the video engine isn't running"),
        ("Your version of OBS", "the video engine"),
        ("your version of OBS", "the video engine"),
        ("Your OBS", "Stream Studio"),
        ("OBS doesn't see", "Stream Studio doesn't see"),
        ("OBS doesn't know", "Stream Studio doesn't know"),
        ("OBS already hears", "Stream Studio already hears"),
        ("OBS shows", "Your stream shows"),
        ("OBS uses", "Stream Studio uses"),
        ("What OBS sends", "What Stream Studio sends"),
        (" from OBS…", "…"),
        (" for OBS.", "."),
    ];

    /// <summary>The message in built-in engine words. Messages that don't mention OBS come back unchanged.</summary>
    [return: NotNullIfNotNull(nameof(message))]
    public static string? ForEngine(string? message)
    {
        if (string.IsNullOrEmpty(message) || !message.Contains("OBS", StringComparison.Ordinal))
        {
            return message;
        }

        var text = message;
        foreach (var (obs, engine) in Phrases)
        {
            text = text.Replace(obs, engine, StringComparison.Ordinal);
        }

        text = AnyObs().Replace(text, "the video engine");
        return SentenceStart().Replace(text, m => m.Groups[1].Value + "The video engine");
    }

    [GeneratedRegex(@"\bOBS\b")]
    private static partial Regex AnyObs();

    [GeneratedRegex(@"(^|[.!?…]\s+)the video engine")]
    private static partial Regex SentenceStart();
}
