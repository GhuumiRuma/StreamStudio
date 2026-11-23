namespace StreamStudio.Core.Studio;

/// <summary>Where a text is for viewers right now, as its card says it.</summary>
public enum TextOnStream
{
    /// <summary>Switched off.</summary>
    Hidden,

    /// <summary>On stream now.</summary>
    Showing,

    /// <summary>Switched on, but not in the scene viewers are in, or that scene isn't known yet.</summary>
    WaitsForScene,

    /// <summary>It shows only at scene start, and its seconds in the scene viewers are in are over.</summary>
    ShownAtSceneStart,

    /// <summary>A social media bar with no account to show, so it stays off stream.</summary>
    NothingToShow,
}

/// <summary>
/// Which scenes a text or banner belongs to. <see cref="TextItem.Scenes"/> is null for "every scene",
/// so an item made for one scene still shows in scenes created later only if it was never narrowed down.
/// </summary>
public static class SceneVisibility
{
    /// <summary>Whether the text shows while <paramref name="scene"/> is the scene to look at. An unknown scene (null) shows only the items that belong to every scene.</summary>
    public static bool IsShownIn(TextItem text, string? scene)
    {
        if (text.Scenes is null)
        {
            return true;
        }

        return scene is not null && text.Scenes.Contains(scene, StringComparer.Ordinal);
    }

    /// <summary>
    /// Where the text is for viewers right now, by the stream overlay's rules: switched on, in the scene they're looking at,
    /// within its seconds at scene start if it has them, and for a social media bar, with an account to show.
    /// </summary>
    /// <param name="socials">Her social media accounts, which a social media bar shows.</param>
    /// <param name="sceneSince">When <paramref name="liveScene"/> went on air, or null while that isn't known.</param>
    public static TextOnStream OnStream(TextItem text, IEnumerable<SocialLink> socials, string? liveScene, DateTimeOffset? sceneSince, DateTimeOffset now)
    {
        if (!text.Visible)
        {
            return TextOnStream.Hidden;
        }

        if (text.Kind == TextKind.Socials && !SocialLinks.ForOverlay(socials).Any(account => SocialLinks.IsPicked(text, account.Id)))
        {
            return TextOnStream.NothingToShow;
        }

        // Like the overlay, a text for the start of a scene waits until it knows when the scene started.
        if (!IsShownIn(text, liveScene) || (text.SceneIntroSeconds is > 0 && sceneSince is null))
        {
            return TextOnStream.WaitsForScene;
        }

        return IntroEnd(text, sceneSince) is { } end && now >= end ? TextOnStream.ShownAtSceneStart : TextOnStream.Showing;
    }

    /// <summary>The first moment after <paramref name="now"/> when a text that is on stream goes because its seconds at scene start are over, or null when none will.</summary>
    public static DateTimeOffset? NextIntroEnd(IEnumerable<TextItem> texts, string? liveScene, DateTimeOffset? sceneSince, DateTimeOffset now) =>
        texts.Where(text => text.Visible && IsShownIn(text, liveScene)).Select(text => IntroEnd(text, sceneSince)).Where(end => end > now).Min();

    private static DateTimeOffset? IntroEnd(TextItem text, DateTimeOffset? sceneSince) =>
        text.SceneIntroSeconds is int seconds and > 0 && sceneSince is { } since ? since.AddSeconds(seconds) : null;

    /// <summary>Switches the text on or off for one scene. Once every scene is on again, it goes back to "every scene" so scenes made later get it too.</summary>
    public static void Set(TextItem text, string scene, bool shown, IEnumerable<string> allScenes) =>
        text.Scenes = ListSelection.Set(text.Scenes, scene, shown, allScenes);

    /// <summary>Makes the text belong to exactly one scene.</summary>
    public static void OnlyIn(TextItem text, string scene) => text.Scenes = [scene];

    /// <summary>A short phrase for the item's card: "Every scene", "No scene", a scene's name, or "3 scenes".</summary>
    public static string Summary(TextItem text, IReadOnlyCollection<string> allScenes)
    {
        if (text.Scenes is null)
        {
            return "Every scene";
        }

        var named = allScenes.Count == 0
            ? text.Scenes
            : text.Scenes.Where(s => allScenes.Contains(s, StringComparer.Ordinal)).ToList();
        return named.Count switch
        {
            0 => "No scene",
            1 => $"“{named[0]}”",
            var n => $"{n} scenes",
        };
    }

    /// <summary>Whether any text names this scene, so a rename or copy only saves when there's something to move.</summary>
    public static bool IsUsed(StudioState state, string scene) =>
        state.Texts.Any(t => t.Scenes is not null && t.Scenes.Contains(scene, StringComparer.Ordinal));

    /// <summary>A copy of a scene has the same things in the same places, so it shows the same texts as the original. Returns whether anything changed.</summary>
    public static bool CopyScene(StudioState state, string source, string copy)
    {
        if (string.Equals(source, copy, StringComparison.Ordinal))
        {
            return false;
        }

        var changed = false;
        foreach (var text in state.Texts)
        {
            if (text.Scenes is null || !text.Scenes.Contains(source, StringComparer.Ordinal) || text.Scenes.Contains(copy, StringComparer.Ordinal))
            {
                continue;
            }

            text.Scenes.Add(copy);
            changed = true;
        }

        return changed;
    }

    /// <summary>Keeps every text pointing at a scene that was renamed. Returns whether anything changed.</summary>
    public static bool RenameScene(StudioState state, string oldName, string newName)
    {
        if (string.Equals(oldName, newName, StringComparison.Ordinal))
        {
            return false;
        }

        var changed = false;
        foreach (var text in state.Texts)
        {
            if (text.Scenes is null || !text.Scenes.Contains(oldName, StringComparer.Ordinal))
            {
                continue;
            }

            var renamed = text.Scenes.Select(s => string.Equals(s, oldName, StringComparison.Ordinal) ? newName : s).Distinct(StringComparer.Ordinal).ToList();
            text.Scenes = renamed;
            changed = true;
        }

        return changed;
    }

    /// <summary>Whether two texts can be on screen at the same time, because they have a scene in common. A text in no scene has none in common with anything.</summary>
    public static bool ShareAScene(TextItem a, TextItem b)
    {
        if (a.Scenes is null)
        {
            return b.Scenes is null || b.Scenes.Count > 0;
        }

        return b.Scenes is null ? a.Scenes.Count > 0 : a.Scenes.Intersect(b.Scenes, StringComparer.Ordinal).Any();
    }
}
