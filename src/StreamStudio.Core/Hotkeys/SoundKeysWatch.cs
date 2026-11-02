namespace StreamStudio.Core.Hotkeys;

/// <summary>
/// Decides when to tell her that some of her sounds' keys didn't work (another app has those keys, say): once each time
/// her sound keys switch on (she went live, or started a test), since she'll be in her game where nothing else would tell
/// her. Keys she changes while they're on are told about once too. Safe to use from any thread.
/// </summary>
public sealed class SoundKeysWatch
{
    private readonly object _gate = new();
    private HashSet<string>? _toldAbout;

    /// <summary>
    /// The sounds whose keys couldn't be registered and that she hasn't been told about since her keys switched on;
    /// otherwise empty.
    /// </summary>
    /// <param name="current">The shortcuts now, with how each went.</param>
    /// <param name="soundKeysOn">Her sounds' keys should be registered (<see cref="SoundKeysState.On"/>).</param>
    public IReadOnlyList<HotkeyBindingStatus> Check(IReadOnlyList<HotkeyBindingStatus> current, bool soundKeysOn)
    {
        ArgumentNullException.ThrowIfNull(current);
        var sounds = current.Where(s => HotkeyBindingMapper.IsSoundBinding(s.Binding.Id)).ToList();
        lock (_gate)
        {
            if (!soundKeysOn)
            {
                _toldAbout = null;
                return [];
            }

            // Still catching up (standing by from before), or paused while she records a shortcut: it comes back by itself.
            if (sounds.Any(s => s.Status.Status is HotkeyStatusKind.Standby or HotkeyStatusKind.NotSet)) return [];

            _toldAbout ??= new HashSet<string>(StringComparer.Ordinal);
            var told = _toldAbout;
            return sounds
                .Where(s => s.Status.Status is HotkeyStatusKind.UsedByAnotherApp or HotkeyStatusKind.Invalid)
                .Where(s => told.Add(s.Binding.Id + "=" + s.Binding.Gesture.ToCanonicalString()))
                .ToList();
        }
    }
}
