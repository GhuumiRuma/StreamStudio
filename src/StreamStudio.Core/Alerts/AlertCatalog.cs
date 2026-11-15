using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Alerts;

/// <summary>The permissions Stream Studio can ask Twitch for, by Twitch's names for them.</summary>
public static class TwitchScopes
{
    /// <summary>Changing her stream title (0.11.0). Always asked for.</summary>
    public const string Broadcast = "channel:manage:broadcast";

    public const string Followers = "moderator:read:followers";
    public const string Subscriptions = "channel:read:subscriptions";
    public const string Bits = "bits:read";
    public const string Redemptions = "channel:read:redemptions";
    public const string ManageRedemptions = "channel:manage:redemptions";
    public const string HypeTrain = "channel:read:hype_train";
    public const string Charity = "channel:read:charity";

    /// <summary>The permissions as Twitch takes them: each once, space-separated, the stream title's first.</summary>
    public static string Join(IEnumerable<string> scopes)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        var set = new SortedSet<string>(scopes.Where(static scope => !string.IsNullOrWhiteSpace(scope)), StringComparer.Ordinal);
        var first = set.Remove(Broadcast);
        return string.Join(' ', first ? set.Prepend(Broadcast) : set);
    }

    /// <summary>What a permission lets Stream Studio do, in her words ("see your new followers").</summary>
    public static string Words(string scope) => scope switch
    {
        Broadcast => "change your stream title",
        Followers => "see your new followers",
        Subscriptions => "see your subs and gifted subs",
        Bits => "see your cheers",
        Redemptions => "see your channel point rewards",
        ManageRedemptions => "manage your channel point rewards",
        HypeTrain => "see your hype trains",
        Charity => "see your charity donations",
        _ => "see more of your channel",
    };
}

/// <summary>What Stream Studio knows about one kind of alert.</summary>
/// <param name="Name">Its name in plain words, for the Alerts page.</param>
/// <param name="EventType">The Twitch event behind it (EventSub).</param>
/// <param name="EventVersion">The version of that event Stream Studio reads.</param>
/// <param name="Scope">The permission Twitch asks her for before it sends that event, or null when it needs none.</param>
/// <param name="DefaultText">The popup's words until she changes them.</param>
/// <param name="OnByDefault">On in a new studio file; she turns each kind on or off on the Alerts page.</param>
/// <param name="MinimumLabel">What her minimum counts ("Fewest bits"), or null when there's no amount.</param>
/// <param name="HasMessage">The viewer can send words with it (a cheer, a resub, a reward that asks for text).</param>
/// <param name="Words">The words in braces her popup's words can use, for the hint under the box.</param>
public sealed record AlertKindInfo(
    AlertKind Kind,
    string Name,
    string Emoji,
    string Description,
    string EventType,
    string EventVersion,
    string? Scope,
    string DefaultText,
    bool OnByDefault,
    string? MinimumLabel,
    bool HasMessage,
    string Words);

public static class AlertCatalog
{
    /// <summary>Every kind, in the order the Alerts page shows them.</summary>
    public static IReadOnlyList<AlertKindInfo> All { get; } =
    [
        new(AlertKind.Follow, "Follows", "💜", "Someone follows your channel.", "channel.follow", "2", TwitchScopes.Followers,
            "{name} just followed!", true, null, false, "{name}"),
        new(AlertKind.Subscribe, "New subs", "⭐", "Someone subscribes for the first time.", "channel.subscribe", "1", TwitchScopes.Subscriptions,
            "{name} just subscribed!", true, null, false, "{name}, {tier}"),
        new(AlertKind.Resubscribe, "Resubs", "🔁", "A subscriber shares their resub in chat.", "channel.subscription.message", "1", TwitchScopes.Subscriptions,
            "{name} resubscribed for {months} months!", true, "Fewest months", true, "{name}, {months}, {tier}"),
        new(AlertKind.GiftSubs, "Gifted subs", "🎁", "Someone gifts subs to your viewers.", "channel.subscription.gift", "1", TwitchScopes.Subscriptions,
            "{name} gifted {amount} subs!", true, "Fewest gifted subs", false, "{name}, {amount}, {tier}"),
        new(AlertKind.Cheer, "Cheers", "💎", "Someone cheers with bits.", "channel.cheer", "1", TwitchScopes.Bits,
            "{name} cheered {amount} bits!", true, "Fewest bits", true, "{name}, {amount}"),
        new(AlertKind.Raid, "Raids", "🚀", "Another streamer raids you.", "channel.raid", "1", null,
            "{name} is raiding with {amount} viewers!", true, "Fewest viewers", false, "{name}, {amount}"),
        new(AlertKind.Redemption, "Channel point rewards", "🏆", "Someone redeems one of your channel point rewards.", "channel.channel_points_custom_reward_redemption.add", "1", TwitchScopes.Redemptions,
            "{name} redeemed {reward}!", false, null, true, "{name}, {reward}"),
        new(AlertKind.HypeTrainStart, "Hype train starts", "🚂", "A hype train starts.", "channel.hype_train.begin", "2", TwitchScopes.HypeTrain,
            "A hype train has started!", true, null, false, "{level}"),
        new(AlertKind.HypeTrainEnd, "Hype train ends", "🏁", "A hype train ends.", "channel.hype_train.end", "2", TwitchScopes.HypeTrain,
            "The hype train reached level {level}!", true, null, false, "{level}"),
        new(AlertKind.Charity, "Charity donations", "💝", "Someone donates to your Twitch charity campaign.", "channel.charity_campaign.donate", "1", TwitchScopes.Charity,
            "{name} donated {amount} to {charity}!", false, "Smallest donation", false, "{name}, {amount}, {charity}"),
    ];

    public static AlertKindInfo Of(AlertKind kind) => All.FirstOrDefault(info => info.Kind == kind) ?? throw new ArgumentOutOfRangeException(nameof(kind), kind, null);

    /// <summary>The kind behind a Twitch event type, or null when it isn't one Stream Studio reads.</summary>
    public static AlertKindInfo? ForEvent(string? eventType) => All.FirstOrDefault(info => string.Equals(info.EventType, eventType, StringComparison.Ordinal));

    /// <summary>A rule as it starts out: its default words, and on or off as <see cref="AlertKindInfo.OnByDefault"/> says.</summary>
    public static AlertRule NewRule(AlertKind kind)
    {
        var info = Of(kind);
        return new AlertRule { Kind = kind, Enabled = info.OnByDefault, Text = info.DefaultText };
    }

    /// <summary>The permissions her alerts need: none while alerts are off, otherwise one for each kind that's on.</summary>
    public static IReadOnlyList<string> ScopesNeeded(AlertSettings? alerts)
    {
        if (alerts is not { Enabled: true }) return [];
        return (alerts.Rules ?? [])
            .Where(static rule => rule.Enabled)
            .Select(static rule => Of(rule.Kind).Scope)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>The kinds Twitch will send with these permissions (null: Twitch hasn't said what she approved yet).</summary>
    public static IReadOnlyList<AlertKind> Allowed(IReadOnlySet<string>? granted) =>
        granted is null
            ? []
            : All.Where(info => info.Scope is null || granted.Contains(info.Scope)).Select(static info => info.Kind).ToArray();
}
