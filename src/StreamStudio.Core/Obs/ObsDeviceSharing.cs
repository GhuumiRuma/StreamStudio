namespace StreamStudio.Core.Obs;

/// <summary>
/// One camera or capture card added as several sources. Each copy opens the device, so only one can show it.
/// <see cref="KeepName"/> is the suggested one to keep; the <see cref="DuplicateNames"/> get folded into it.
/// Sharing never mixes the copies' effects: the kept source keeps its own set-up, whichever copy is chosen.
/// </summary>
/// <param name="SetupsMatch">True when every copy has the same filters and device settings, so the choice makes no difference.</param>
/// <param name="BlockedReason">Plain words saying why it can't be shared in one click (null when it can).</param>
public sealed record ObsDuplicateDevice(
    string KeepName,
    IReadOnlyList<string> DuplicateNames,
    bool LooksLikeCaptureCard,
    bool SetupsMatch = true,
    string? BlockedReason = null)
{
    public IReadOnlyList<string> AllNames => [KeepName, .. DuplicateNames];

    public bool Involves(string sourceName) => AllNames.Contains(sourceName, StringComparer.Ordinal);
}

/// <summary>What sharing changed, so undo can put every copy back where it was.</summary>
public sealed record ObsDeviceShare(
    string KeepName,
    IReadOnlyList<ObsItemRecipe> Removed,
    IReadOnlyList<(string SceneName, int ItemId)> Added)
{
    /// <summary>The ids the removed items had, in the same order as <see cref="Removed"/> (filled by sharing).</summary>
    public int[] OldIds { get; init; } = [];

    /// <summary>The ids the copies got when put back, in the same order as <see cref="Removed"/> (filled by unsharing; 0 until then).</summary>
    public int[] NewIds { get; } = new int[Removed.Count];

    /// <summary>How far putting each copy back got, so a retry finishes a half-made copy instead of making another.</summary>
    public ObsItemRestore[] Parts { get; } = Enumerable.Range(0, Removed.Count).Select(_ => new ObsItemRestore()).ToArray();

    /// <summary>Which of the shared items have already come out, so a retry never greys on one that is already gone.</summary>
    public bool[] AddedTakenOut { get; } = new bool[Added.Count];

    /// <summary>Set in an exception's Data when sharing failed and putting things back failed too, so something may be left half done.</summary>
    public const string LeftHalfDoneKey = "streamstudio.share-half-done";
}

internal static class ObsSharingWords
{
    public const string UsedInGroup = "One of these is inside a group, so it can't be shared in one click.";
    public const string GroupsUnknown = "Couldn't look inside your groups, so it can't be shared in one click.";
}