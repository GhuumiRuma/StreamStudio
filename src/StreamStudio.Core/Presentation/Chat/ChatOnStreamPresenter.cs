using StreamStudio.Core.Chat;
using StreamStudio.Core.Presentation.GoLive;
using StreamStudio.Core.Presentation.Tools;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Presentation.Chat;

/// <summary>What TikTok viewers get, as far as chat on the picture goes.</summary>
public enum TikTokPictureKind
{
    /// <summary>TikTok isn't turned on in Go Live.</summary>
    Off,

    /// <summary>TikTok's own picture, which Stream Studio makes and keeps Twitch chat off.</summary>
    Own,

    /// <summary>The middle of the Twitch picture: with her own OBS, or with an encoder TikTok's own picture doesn't use.</summary>
    Middle,

    /// <summary>The whole Twitch picture: “Vertical (fit)” or “Landscape (as-is)”.</summary>
    Whole,
}

/// <summary>
/// The words about chat on stream. Each picture shows only its own platform's chat, so Twitch chat stays off TikTok's
/// picture. Where Stream Studio can't keep it off, these say so plainly before she goes live.
/// </summary>
public static class ChatOnStreamPresenter
{
    /// <summary>Under “Also show on TikTok” while it's on.</summary>
    public const string ShowAnywayWarning = "Twitch chat shows on your TikTok picture too. TikTok's rules for going live don't allow chat from other sites, so TikTok may limit your stream.";

    /// <summary>The Go Live checklist row about Twitch chat on TikTok.</summary>
    public const string TikTokItemId = "tiktok-chat";

    /// <summary>The Go Live checklist row about other sites that get the Twitch picture.</summary>
    public const string OthersItemId = "other-chat";

    private const string Rules = " TikTok's rules for going live don't allow chat from other sites.";
    private const string KeptOff = "Twitch chat stays off your TikTok picture.";

    // Words for her own OBS only: the built-in engine never shows these.
    private const string OwnObsWholeNote = "With your own OBS, TikTok gets your whole OBS picture, so a chat box on it shows on TikTok too. To keep chat off TikTok, pick “Vertical (crop)” for TikTok on Go Live and keep chat boxes near the left or right edge.";
    private const string OwnObsMiddleNote = "With your own OBS, TikTok shows the middle of your OBS picture. Keep any chat box near the left or right edge so it stays off TikTok.";
    private const string OwnObsWholeWarning = "Twitch chat shows on TikTok, because TikTok gets your whole OBS picture.";

    /// <summary>What TikTok viewers get with her Go Live and Settings choices.</summary>
    public static TikTokPictureKind TikTokPicture(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var tiktok = TikTok(settings);
        if (tiktok is null)
        {
            return TikTokPictureKind.Off;
        }

        return tiktok.Mode switch
        {
            DestinationMode.Vertical => MakesOwnPicture(settings) ? TikTokPictureKind.Own : TikTokPictureKind.Middle,
            _ => TikTokPictureKind.Whole,
        };
    }

    /// <summary>
    /// True when “Also show on TikTok” does something: the built-in engine makes TikTok's own picture (or TikTok is
    /// off for now). Otherwise <see cref="ChatPageNote"/> says what happens instead.
    /// </summary>
    public static bool OffersShowOnTikTok(AppSettings settings) =>
        settings.UsesBuiltInEngine() && TikTokPicture(settings) is TikTokPictureKind.Own or TikTokPictureKind.Off;

    /// <summary>What the Chat page says about TikTok with her own OBS, where Stream Studio can't keep chat off TikTok.</summary>
    public static string OwnObsNote(AppSettings settings) =>
        TikTokPicture(settings) == TikTokPictureKind.Whole ? OwnObsWholeNote : OwnObsMiddleNote;

    /// <summary>
    /// The Go Live checklist rows about chat on stream: whether Twitch chat reaches TikTok, and which other sites get
    /// the Twitch picture with its chat. None when there's no chat on stream to keep off.
    /// </summary>
    /// <param name="chat">Stream Studio's chat box.</param>
    /// <param name="report">Chat boxes in her scenes, from the video engine, or null when that isn't known.</param>
    public static IReadOnlyList<PreflightItem> GoLiveItems(AppSettings settings, ChatOverlaySettings chat, SceneChatReport? report)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(chat);
        var items = new List<PreflightItem>();
        if (TikTokItem(settings, chat, report) is { } tiktok)
        {
            items.Add(tiktok);
        }

        if ((OurChat(chat) || report?.AnyVisible == true) && OthersItem(settings, chat, report) is { } others)
        {
            items.Add(others);
        }

        return items;
    }

    /// <summary>
    /// What the Chat page says about TikTok when “Also show on TikTok” doesn't apply (her own OBS, or TikTok gets the
    /// middle or the whole of the Twitch picture), or null.
    /// </summary>
    public static PreflightItem? ChatPageNote(AppSettings settings, ChatOverlaySettings chat, SceneChatReport? report)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(chat);
        return OffersShowOnTikTok(settings) ? null : TikTokItem(settings, chat, report);
    }

    private static PreflightItem? TikTokItem(AppSettings settings, ChatOverlaySettings chat, SceneChatReport? report)
    {
        var picture = TikTokPicture(settings);
        if (picture == TikTokPictureKind.Off)
        {
            return null;
        }

        var ourChat = OurChat(chat);
        var chatBoxes = report?.AnyVisible == true;
        if (!settings.UsesBuiltInEngine())
        {
            // Her own OBS makes the picture: Stream Studio can't see or hide the chat boxes in it.
            if (picture == TikTokPictureKind.Middle && ourChat && SafeZone.Overlaps(chat.Box))
            {
                return Warning("Your Twitch chat box is in the middle of your picture, so it shows on TikTok." + Rules + " Move it near the left or right edge.", "Move chat", "/chat");
            }

            if (picture == TikTokPictureKind.Whole && ourChat)
            {
                return Warning(OwnObsWholeWarning + Rules + " To keep chat off TikTok, pick “Vertical (crop)” for TikTok.");
            }

            return new PreflightItem(TikTokItemId, PreflightState.Info, OwnObsNote(settings));
        }

        switch (picture)
        {
            case TikTokPictureKind.Own:
                if (ourChat && chat.ShowOnTikTok)
                {
                    return Warning("Twitch chat shows on your TikTok picture, because you chose to show it there." + Rules, "Chat settings", "/chat");
                }

                if (report?.ShownOnTikTok is [var box, ..])
                {
                    return Warning($"The chat box “{box.SourceName}” shows on your TikTok picture, because you chose to show it there." + Rules, "Open Studio", "/studio");
                }

                return ourChat || chatBoxes ? new PreflightItem(TikTokItemId, PreflightState.Ok, KeptOff) : null;

            case TikTokPictureKind.Middle:
                var why = $"TikTok shows the middle of your Twitch picture, because the encoder in Settings is {EncoderName(settings.Relay.Encoder)}.";
                if (ourChat && SafeZone.Overlaps(chat.Box))
                {
                    return Warning(why + " Your Twitch chat box is in the middle, so it shows on TikTok." + Rules + " Move it near the left or right edge, or pick Auto, NVIDIA or CPU there.", "Settings", "/settings");
                }

                if (chatBoxes)
                {
                    return Warning(why + " Any chat box in the middle of a scene shows on TikTok too." + Rules + " To keep chat off TikTok, pick Auto, NVIDIA or CPU there.", "Settings", "/settings");
                }

                return ourChat ? new PreflightItem(TikTokItemId, PreflightState.Ok, KeptOff) : null;

            default:
                if (!ourChat && !chatBoxes)
                {
                    return null;
                }

                var gets = TikTok(settings)!.Mode == DestinationMode.VerticalFit
                    ? "TikTok is set to “Vertical (fit)”, so it gets your whole Twitch picture"
                    : "TikTok is set to “Landscape (as-is)”, so it gets your Twitch picture as it is";
                return Warning($"Twitch chat shows on TikTok, because {gets}." + Rules + " To keep chat off TikTok, pick “Vertical (crop)” for TikTok on Go Live.");
        }
    }

    /// <summary>
    /// Other sites that get the Twitch picture, and with it Twitch chat: the whole picture, or its middle when they're
    /// set to “Vertical (crop)” but Stream Studio can't make TikTok's own picture for them to share.
    /// </summary>
    private static PreflightItem? OthersItem(AppSettings settings, ChatOverlaySettings chat, SceneChatReport? report)
    {
        var others = settings.Destinations
            .Where(d => d.Enabled && d.Kind is not DestinationKind.Twitch and not DestinationKind.TikTok)
            .ToList();
        var sentences = new List<string>();
        if (Who(others.Where(d => d.Mode != DestinationMode.Vertical), "gets", "get") is { } whole)
        {
            sentences.Add(whole + " your Twitch picture, so Twitch chat on it shows there too.");
        }

        var chatInMiddle = (OurChat(chat) && SafeZone.Overlaps(chat.Box)) || report?.AnyVisible == true;
        if (chatInMiddle && !MakesOwnPicture(settings)
            && Who(others.Where(d => d.Mode == DestinationMode.Vertical), "shows", "show") is { } middle)
        {
            sentences.Add(middle + " the middle of your Twitch picture, so Twitch chat in the middle shows there too.");
        }

        return sentences.Count == 0 ? null : new PreflightItem(OthersItemId, PreflightState.Info, string.Join(" ", sentences));
    }

    /// <summary>“YouTube gets” or “YouTube and Kick get”, or null when there are none.</summary>
    private static string? Who(IEnumerable<DestinationSettings> destinations, string one, string many)
    {
        var names = destinations
            .Select(d => string.IsNullOrWhiteSpace(d.DisplayName) ? "your other site" : d.DisplayName.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (names.Count == 0)
        {
            return null;
        }

        var who = names.Count == 1 ? $"{names[0]} {one}" : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]} {many}";
        return char.ToUpperInvariant(who[0]) + who[1..];
    }

    /// <summary>
    /// True when the built-in engine makes TikTok's own picture, which every “Vertical (crop)” site shares. The same
    /// choices decide whether the relay asks the engine for it.
    /// </summary>
    private static bool MakesOwnPicture(AppSettings settings) =>
        settings.UsesBuiltInEngine() && settings.Relay.Encoder is EncoderPreference.Auto or EncoderPreference.Nvenc or EncoderPreference.X264;

    private static bool OurChat(ChatOverlaySettings chat) => chat.Enabled && chat.Visible;

    private static DestinationSettings? TikTok(AppSettings settings) =>
        settings.Destinations.FirstOrDefault(d => d.Kind == DestinationKind.TikTok && d.Enabled);

    private static PreflightItem Warning(string text, string? actionText = null, string? actionRoute = null) =>
        new(TikTokItemId, PreflightState.Warning, text, actionText, actionRoute);

    private static string EncoderName(EncoderPreference encoder) => encoder switch
    {
        EncoderPreference.Qsv => "Intel",
        EncoderPreference.Amf => "AMD",
        _ => encoder.ToString(),
    };
}