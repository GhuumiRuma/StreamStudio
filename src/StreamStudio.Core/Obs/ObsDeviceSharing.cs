namespace StreamStudio.Core.Obs;

/// <summary>
/// One camera or capture card added as several sources. Each copy opens the device, so only one can show it.
/// <see cref="KeepName"/> is the one to keep; the <see cref="DuplicateNames"/> get folded into it.
/// </summary>
public sealed record ObsDuplicateDevice(string KeepName, IReadOnlyList<string> DuplicateNames, bool LooksLikeCaptureCard)
{
    public bool Involves(string sourceName) =>
        string.Equals(sourceName, KeepName, StringComparison.Ordinal) || DuplicateNames.Contains(sourceName, StringComparer.Ordinal);
}

/// <summary>What sharing changed, so undo can put every copy back where it was.</summary>
public sealed record ObsDeviceShare(
    string KeepName,
    IReadOnlyList<ObsItemRecipe> Removed,
    IReadOnlyList<(string SceneName, int ItemId)> Added,
    IReadOnlyList<string> FiltersAdded);
