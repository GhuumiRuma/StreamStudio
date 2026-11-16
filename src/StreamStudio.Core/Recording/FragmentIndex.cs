namespace StreamStudio.Core.Recording;

/// <summary>
/// What earlier clips learned about one recording that's still being written, so the next clip only reads the boxes
/// added since. Fragments older than any later clip can start at are dropped, so it only holds the last few minutes.
/// </summary>
/// <remarks>Not thread-safe: one clip at a time.</remarks>
internal sealed class FragmentIndex
{
    internal string? SourcePath { get; private set; }

    /// <summary>Every top-level box before this offset has been looked at.</summary>
    internal long ScannedTo { get; set; }

    /// <summary>The ftyp and moov boxes, which every clip starts with.</summary>
    internal List<FragmentedMp4.Box> Headers { get; } = [];

    /// <summary>Each moof with the first mdat after it, oldest first; not all of them have video timing.</summary>
    internal List<FragmentedMp4.Fragment> Fragments { get; } = [];

    /// <summary>A moof still waiting for its mdat.</summary>
    internal FragmentedMp4.Fragment? Pending { get; set; }

    internal bool HasMovie { get; set; }

    internal uint VideoId { get; set; }

    internal uint Timescale { get; set; }

    /// <summary>
    /// The cutoff (in seconds) that picked <c>Fragments[0]</c> when older fragments were dropped, and the timescale it
    /// was measured in. A clip with an earlier cutoff might need dropped fragments, so it starts over.
    /// </summary>
    internal (double Cutoff, uint Timescale)? KeptFrom { get; set; }

    internal bool IsFor(string sourcePath, long limit) =>
        string.Equals(SourcePath, sourcePath, StringComparison.OrdinalIgnoreCase) && ScannedTo <= limit;

    internal void Reset(string sourcePath)
    {
        SourcePath = sourcePath;
        ScannedTo = 0;
        Headers.Clear();
        Fragments.Clear();
        Pending = null;
        HasMovie = false;
        VideoId = 0;
        Timescale = 0;
        KeptFrom = null;
    }
}
