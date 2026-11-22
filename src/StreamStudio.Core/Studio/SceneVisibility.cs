namespace StreamStudio.Core.Studio;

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

    /// <summary>Whether the text is on screen for viewers right now: switched on, and belonging to the scene they are looking at.</summary>
    public static bool IsOnStream(TextItem text, string? liveScene) => text.Visible && IsShownIn(text, liveScene);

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
}
