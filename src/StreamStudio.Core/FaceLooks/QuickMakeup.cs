using StreamStudio.Core.Obs;

namespace StreamStudio.Core.FaceLooks;

/// <summary>What a camera has: whether it holds a makeup and touch-up effect at all, and whether that effect is switched on.</summary>
public readonly record struct QuickMakeupState(bool Exists, bool On);

/// <summary>
/// The makeup switch on Go Live and Record: which cameras viewers can see right now, and switching a camera's makeup on or off
/// without opening the editor. Switching it off never deletes it, so the look and its settings are still there next time.
/// </summary>
public static class QuickMakeup
{
    /// <summary>The cameras that are switched on in the scene on air, including inside scenes shown in it, in the order the scene lists them.</summary>
    public static IReadOnlyList<string> CamerasOnAir(ObsStudioState studio)
    {
        ArgumentNullException.ThrowIfNull(studio);
        var cameras = new List<string>();
        foreach (var name in ObsAudioService.ReachableFrom(studio, studio.ProgramScene, enabledOnly: true))
        {
            if (!studio.IsDraft(name) && studio.FindInput(name) is { SourceKind: ObsSourceKind.Camera })
            {
                cameras.Add(name);
            }
        }

        return cameras;
    }

    /// <summary>Every camera Stream Studio has, on air or not (the Magic Mirror lets her try makeup on any of them).</summary>
    public static IReadOnlyList<string> AllCameras(ObsStudioState studio)
    {
        ArgumentNullException.ThrowIfNull(studio);
        return studio.Inputs.Where(i => i.SourceKind == ObsSourceKind.Camera && !studio.IsDraft(i.Name)).Select(i => i.Name).ToList();
    }

    public static async Task<QuickMakeupState> ReadAsync(IObsStudio studio, string camera, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(studio);
        var filters = await studio.GetSourceFiltersAsync(camera, cancellationToken).ConfigureAwait(false);
        return StateOf(filters);
    }

    /// <summary>
    /// Switches a camera's makeup on (switching on the one it already has, or adding it with the light starter look) or off
    /// (switching it off, never removing it).
    /// </summary>
    public static async Task SetAsync(IObsStudio studio, string camera, bool on, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(studio);
        var filters = await studio.GetSourceFiltersAsync(camera, cancellationToken).ConfigureAwait(false);
        var makeup = filters.Where(f => FaceLookFilter.IsMakeup(f.Kind)).ToList();
        if (!on)
        {
            foreach (var filter in makeup.Where(f => f.Enabled))
            {
                await studio.SetSourceFilterEnabledAsync(camera, filter.Name, false, cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        if (makeup.Any(f => f.Enabled))
        {
            return;
        }

        if (makeup.Count > 0)
        {
            await studio.SetSourceFilterEnabledAsync(camera, makeup[0].Name, true, cancellationToken).ConfigureAwait(false);
            return;
        }

        var name = ObsSources.UniqueName(FaceLookFilter.DefaultName, filters.Select(f => f.Name));
        await studio.CreateSourceFilterAsync(camera, name, FaceLookFilter.Kind, FaceLookFilter.NewSettings(), cancellationToken).ConfigureAwait(false);
    }

    private static QuickMakeupState StateOf(IReadOnlyList<ObsSourceFilterInfo> filters)
    {
        var makeup = filters.Where(f => FaceLookFilter.IsMakeup(f.Kind)).ToList();
        return new QuickMakeupState(makeup.Count > 0, makeup.Any(f => f.Enabled));
    }
}
