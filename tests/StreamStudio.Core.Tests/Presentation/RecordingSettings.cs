using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tests.Presentation;

/// <summary>Settings kept in memory, remembering the description of each change.</summary>
internal sealed class RecordingSettings : ISettingsService
{
    public AppSettings Current { get; } = new() { FirstRunCompleted = true };
    public List<string?> Descriptions { get; } = [];
    public string? LoadWarning => null;
    public event EventHandler? Changed;
    public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
    public AppSettings Update(Action<AppSettings> mutate) => Update(mutate, null, null);

    public AppSettings Update(Action<AppSettings> mutate, string? description, string? mergeKey = null)
    {
        mutate(Current);
        Descriptions.Add(description);
        Changed?.Invoke(this, EventArgs.Empty);
        return Current;
    }
}
