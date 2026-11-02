namespace StreamStudio.Core.Tests.Engine.Import;

/// <summary>
/// Every kind of Streamlabs widget, with a made-up token: the widget number Streamlabs saves next to it, its web
/// address shape, and the friendly name Stream Studio shows instead of the address.
/// </summary>
internal static class StreamlabsWidgetFixtures
{
    public const string FakeToken = "FAKE0TOKEN0abcdefghijklmnop0123456789";

    public static readonly (int Type, string Url, string Label)[] All =
    [
        (0, "https://streamlabs.com/alert-box/v3/" + FakeToken, "Streamlabs alert box"),
        (1, "https://streamlabs.com/widgets/donation-goal?token=" + FakeToken, "Streamlabs donation goal"),
        (2, "https://streamlabs.com/widgets/follower-goal?token=" + FakeToken, "Streamlabs follower goal"),
        (4, "https://streamlabs.com/widgets/bit-goal?token=" + FakeToken, "Streamlabs bits goal"),
        (5, "https://streamlabs.com/widgets/donation-ticker?token=" + FakeToken, "Streamlabs donation ticker"),
        (6, "https://streamlabs.com/widgets/chat-box/v1/" + FakeToken, "Streamlabs chat box"),
        (7, "https://streamlabs.com/widgets/event-list/v1/" + FakeToken, "Streamlabs event list"),
        (8, "https://streamlabs.com/widgets/tip-jar/v1/" + FakeToken, "Streamlabs tip jar"),
        (9, "https://streamlabs.com/widgets/viewer-count?token=" + FakeToken, "Streamlabs viewer count"),
        (10, "https://streamlabs.com/widgets/streamboss?token=" + FakeToken, "Streamlabs stream boss"),
        (11, "https://streamlabs.com/widgets/end-credits?token=" + FakeToken, "Streamlabs end credits"),
        (12, "https://streamlabs.com/widgets/wheel?token=" + FakeToken, "Streamlabs spin wheel"),
        (13, "https://streamlabs.com/widgets/sponsor-banner?token=" + FakeToken, "Streamlabs sponsor banner"),
        (14, "https://streamlabs.com/widgets/media/v1/" + FakeToken, "Streamlabs media share"),
        (15, "https://streamlabs.com/widgets/sub-goal?token=" + FakeToken, "Streamlabs sub goal"),
        (16, "https://streamlabs.com/widgets/stars-goal?token=" + FakeToken, "Streamlabs stars goal"),
        (17, "https://streamlabs.com/widgets/supporter-goal?token=" + FakeToken, "Streamlabs supporter goal"),
        (18, "https://streamlabs.com/widgets/charity-goal?token=" + FakeToken, "Streamlabs goal"),
        (19, "https://streamlabs.com/widgets/poll/" + FakeToken, "Streamlabs poll"),
        (20, "https://streamlabs.com/widgets/emote-wall?token=" + FakeToken, "Streamlabs emote wall"),
        (21, "https://streamlabs.com/widgets/chat-highlight?token=" + FakeToken, "Streamlabs chat highlight"),
        (22, "https://streamlabs.com/widgets/super-chat-goal?token=" + FakeToken, "Streamlabs goal"),
        (23, "https://streamlabs.com/widgets/game-widget?token=" + FakeToken, "Streamlabs game widget"),
        (24, "https://streamlabs.com/widgets/custom-widget?token=" + FakeToken, "Streamlabs custom widget"),
        (99, "https://streamlabs.com/widgets/brand-new-widget?token=" + FakeToken, "Streamlabs widget"),
    ];
}
