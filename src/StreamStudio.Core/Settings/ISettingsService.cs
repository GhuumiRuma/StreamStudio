using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Settings;

/// <summary>
/// Owns settings.json. <see cref="IStateSource{TState}.Current"/> is an immutable snapshot (never modify it); every
/// update clones, applies the change, saves atomically and then raises <see cref="Common.INotifyChanged.Changed"/>.
/// </summary>
public interface ISettingsService : IStateStore<AppSettings>
{
    /// <summary>
    /// Same as <see cref="IStateStore{TState}.Update"/>, and records what changed (only for settings the user chose, never
    /// window spots or dismissed notes) in the undo history under <paramref name="description"/>. Changes with the same
    /// <paramref name="mergeKey"/> within a moment become one entry.
    /// </summary>
    AppSettings Update(Action<AppSettings> mutate, string? description, string? mergeKey = null) => Update(mutate);
}
