using StreamStudio.Core.Obs;

namespace StreamStudio.App.Components.Studio;

/// <summary>One change to a setting, reported by <see cref="PropertyFieldRenderer"/> to the form that owns the values.</summary>
/// <param name="Field">The setting that was edited.</param>
/// <param name="Value">What was typed or picked; the raw JSON text when <paramref name="Raw"/> is set.</param>
/// <param name="Debounce">True for keystrokes and slider drags, which are sent after a short pause.</param>
/// <param name="Raw">True when <paramref name="Value"/> is JSON text to parse as it is.</param>
public sealed record PropertyEdit(ObsPropertyField Field, object? Value, bool Debounce, bool Raw);
