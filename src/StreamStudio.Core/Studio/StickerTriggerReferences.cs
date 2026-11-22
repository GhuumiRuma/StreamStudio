namespace StreamStudio.Core.Studio;

/// <summary>
/// Remembers which sound, alert, reward, goal and timer triggers pointed at a sticker or group before it was deleted
/// (normalizing drops them), so Undo can put them back without touching anything edited since.
/// </summary>
public sealed class StickerTriggerReferences
{
    private enum OwnerKind { Sound, Alert, Reward, Goal, Timer }

    private readonly record struct Owner(OwnerKind Kind, string Key);

    private readonly List<(Owner Owner, int? HideAfterSeconds)> _references = [];
    private readonly string _id;
    private readonly bool _isGroup;

    private StickerTriggerReferences(string id, bool isGroup) { _id = id; _isGroup = isGroup; }

    public int Count => _references.Count;

    public static StickerTriggerReferences ForSticker(StudioState state, string stickerId) => Capture(state, stickerId, isGroup: false);

    public static StickerTriggerReferences ForGroup(StudioState state, string groupId) => Capture(state, groupId, isGroup: true);

    /// <summary>Puts the id back on every captured owner that still exists and doesn't already have it.</summary>
    public void Restore(StudioState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var hideAfter = _references.ToDictionary(r => r.Owner, r => r.HideAfterSeconds);
        foreach (var (owner, get, set) in Owners(state))
        {
            if (!hideAfter.TryGetValue(owner, out var seconds)) continue;
            var trigger = get();
            if (trigger is null)
            {
                trigger = new StickerTrigger { HideAfterSeconds = seconds };
                set(trigger);
            }

            if (_isGroup)
            {
                if (string.IsNullOrEmpty(trigger.GroupId)) trigger.GroupId = _id;
            }
            else if (!trigger.StickerIds.Contains(_id))
            {
                trigger.StickerIds.Add(_id);
            }
        }
    }

    private static StickerTriggerReferences Capture(StudioState state, string id, bool isGroup)
    {
        ArgumentNullException.ThrowIfNull(state);
        var captured = new StickerTriggerReferences(id, isGroup);
        foreach (var (owner, get, _) in Owners(state))
        {
            var trigger = get();
            if (trigger is null) continue;
            if (isGroup ? trigger.GroupId == id : trigger.StickerIds.Contains(id)) captured._references.Add((owner, trigger.HideAfterSeconds));
        }

        return captured;
    }

    private static IEnumerable<(Owner Owner, Func<StickerTrigger?> Get, Action<StickerTrigger?> Set)> Owners(StudioState state)
    {
        foreach (var sound in state.Soundboards.SelectMany(b => b.Sounds))
            yield return (new Owner(OwnerKind.Sound, sound.Id), () => sound.Stickers, t => sound.Stickers = t);
        foreach (var rule in state.Alerts.Rules)
            yield return (new Owner(OwnerKind.Alert, rule.Kind.ToString()), () => rule.Stickers, t => rule.Stickers = t);
        foreach (var reward in state.Alerts.SoundRewards.Where(static r => r is not null))
            yield return (new Owner(OwnerKind.Reward, $"{reward.BroadcasterId}|{reward.ClientIdFingerprint}|{reward.RewardId}"), () => reward.Stickers, t => reward.Stickers = t);
        foreach (var goal in state.Goals)
            yield return (new Owner(OwnerKind.Goal, goal.Id), () => goal.CelebrationStickers, t => goal.CelebrationStickers = t);
        foreach (var timer in state.Timers)
            yield return (new Owner(OwnerKind.Timer, timer.Id), () => timer.EndStickers, t => timer.EndStickers = t);
    }
}
