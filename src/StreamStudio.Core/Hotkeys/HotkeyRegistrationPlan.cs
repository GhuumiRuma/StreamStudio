namespace StreamStudio.Core.Hotkeys;

/// <summary>What to do with one shortcut when the set of shortcuts changes.</summary>
public enum HotkeyPlanAction
{
    /// <summary>It's already registered with the same keys: leave it alone.</summary>
    Keep,

    /// <summary>Ask Windows for its keys.</summary>
    Register,

    /// <summary>Another of her shortcuts has its keys (<see cref="HotkeyStatusKind.DuplicateInApp"/>), so it isn't registered.</summary>
    Skip,

    /// <summary>
    /// A sound's key while she isn't live or testing (<see cref="HotkeyBinding.Standby"/>): it isn't registered, and is
    /// let go of if it was, so her game gets its keys back.
    /// </summary>
    Standby,
}

/// <summary>One shortcut in a <see cref="HotkeyRegistrationPlan"/>, with its status when it's skipped.</summary>
public sealed record HotkeyPlanItem(HotkeyBinding Binding, HotkeyPlanAction Action, HotkeyCheckResult? Duplicate = null);

/// <summary>
/// Which global shortcuts to let go of and which to ask Windows for when the set of shortcuts changes. A shortcut that's
/// already registered with the same keys is kept as it is, so opening or closing the chat window (which adds or removes
/// its shortcut) never lets go of her other shortcuts, even for a moment. Let go of <see cref="Release"/> first, then
/// register the <see cref="Items"/> marked <see cref="HotkeyPlanAction.Register"/>, so keys that moved from one shortcut
/// to another are free by the time they're asked for.
/// </summary>
/// <param name="Release">The ids of registered shortcuts to let go of: gone, given other keys, now a duplicate, or standing by.</param>
/// <param name="Items">Every wanted shortcut, in the order given.</param>
public sealed record HotkeyRegistrationPlan(IReadOnlyList<string> Release, IReadOnlyList<HotkeyPlanItem> Items)
{
    /// <param name="held">The shortcuts registered now: binding id → keys.</param>
    /// <param name="wanted">The shortcuts wanted, earlier ones winning a clash (see <see cref="HotkeyBindingMapper.MarkDuplicates"/>).</param>
    public static HotkeyRegistrationPlan Create(IReadOnlyDictionary<string, HotkeyGesture> held, IEnumerable<HotkeyBinding> wanted)
    {
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(wanted);
        var items = new List<HotkeyPlanItem>();
        var kept = new HashSet<string>(StringComparer.Ordinal);
        foreach (var status in HotkeyBindingMapper.MarkDuplicates(wanted))
        {
            var binding = status.Binding;
            if (status.Status.Status == HotkeyStatusKind.DuplicateInApp)
            {
                items.Add(new HotkeyPlanItem(binding, HotkeyPlanAction.Skip, status.Status));
            }
            else if (status.Status.Status == HotkeyStatusKind.Standby)
            {
                items.Add(new HotkeyPlanItem(binding, HotkeyPlanAction.Standby));
            }
            else if (held.TryGetValue(binding.Id, out var keys) && keys.Equals(binding.Gesture) && kept.Add(binding.Id))
            {
                items.Add(new HotkeyPlanItem(binding, HotkeyPlanAction.Keep));
            }
            else
            {
                items.Add(new HotkeyPlanItem(binding, HotkeyPlanAction.Register));
            }
        }

        var release = held.Keys.Where(id => !kept.Contains(id)).Order(StringComparer.Ordinal).ToList();
        return new HotkeyRegistrationPlan(release, items);
    }
}
