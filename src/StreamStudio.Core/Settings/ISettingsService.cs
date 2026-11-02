namespace StreamStudio.Core.Settings;

/// <summary>
/// Owns settings.json. <see cref="Current"/> is an immutable snapshot (never modify it); every
/// <see cref="Update"/> clones, applies the change, saves atomically and then raises <see cref="Changed"/>.
/// </summary>
public interface ISettingsService
{
    AppSettings Current { get; }

    /// <summary>Plain-language problem found while loading (e.g. the file was corrupt and defaults were used), or null.</summary>
    string? LoadWarning { get; }

    /// <summary>Applies <paramref name="mutate"/> to a copy, saves it and publishes it. Thread-safe. Returns the new snapshot.</summary>
    AppSettings Update(Action<AppSettings> mutate);

    event EventHandler? Changed;
}
