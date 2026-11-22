namespace StreamStudio.Core.Studio;

/// <summary>Plain-words list of everything that shows a sticker on its own, for the Stickers page.</summary>
public static class StickerTriggerSummary
{
    public static IReadOnlyList<string> For(StudioState state, string stickerId)
    {
        ArgumentNullException.ThrowIfNull(state);
        var groupIds = state.StickerGroups.Where(g => g.StickerIds.Contains(stickerId)).Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        bool Hits(StickerTrigger? trigger) => trigger is not null && (trigger.StickerIds.Contains(stickerId) || (trigger.GroupId is not null && groupIds.Contains(trigger.GroupId)));

        var found = new List<string>();
        foreach (var sound in state.Soundboards.SelectMany(b => b.Sounds).Where(s => Hits(s.Stickers)))
            found.Add($"Sound: {Name(sound.Name, "Sound")}");
        foreach (var rule in state.Alerts.Rules.Where(r => Hits(r.Stickers)))
            found.Add($"Alert: {AlertName(rule.Kind)}");
        foreach (var reward in state.Alerts.SoundRewards.Where(r => r is not null && Hits(r.Stickers)))
            found.Add($"Channel point reward: {Name(reward.SoundName, "Sound reward")}");
        foreach (var goal in state.Goals.Where(g => Hits(g.CelebrationStickers)))
            found.Add($"Goal reached: {Name(goal.Title, "Goal")}");
        foreach (var timer in state.Timers.Where(t => Hits(t.EndStickers)))
            found.Add($"Timer ends: {Name(timer.Label, "Timer")}");
        return found;
    }

    private static string Name(string? name, string fallback) => string.IsNullOrWhiteSpace(name) ? fallback : name;

    private static string AlertName(AlertKind kind) => kind switch
    {
        AlertKind.GiftSubs => "Gifted subs",
        AlertKind.HypeTrainStart => "Hype train starts",
        AlertKind.HypeTrainEnd => "Hype train ends",
        AlertKind.Redemption => "Channel point redemption",
        _ => kind.ToString(),
    };
}
