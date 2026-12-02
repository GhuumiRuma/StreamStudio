namespace StreamStudio.Core.Storage;

/// <summary>
/// When a <see cref="JsonStateStore{TState}"/> writes its file. <see cref="Immediate"/> writes each change before
/// listeners hear about it (settings). <see cref="Debounced"/> writes a burst of changes once, half a second after the
/// last one and one write at a time, and flushing writes them at once (the studio, ShallotStudio).
/// </summary>
internal sealed class SavePolicy
{
    /// <summary>How long a debounced store waits after the last change before it writes.</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(500);

    private SavePolicy(TimeProvider? time) => Time = time;

    public static SavePolicy Immediate { get; } = new(null);

    /// <summary>The clock a debounced store waits on; null when each change is written straight away.</summary>
    public TimeProvider? Time { get; }

    public static SavePolicy Debounced(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        return new SavePolicy(time);
    }
}
