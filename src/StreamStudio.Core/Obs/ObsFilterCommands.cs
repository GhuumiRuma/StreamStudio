using System.Text.Json.Nodes;
using StreamStudio.Core.Obs.Requests;

namespace StreamStudio.Core.Obs;

/// <summary>A source's filters, listed, made, switched, moved and removed the same way for the mixer's mic helpers and the effects.</summary>
internal static class ObsFilterCommands
{
    public static Task<IReadOnlyList<ObsSourceFilterInfo>> ListFiltersAsync(this IObsConnection obs, string sourceName, CancellationToken cancellationToken) =>
        obs.SendAsync(new GetSourceFilterList(sourceName), cancellationToken);

    /// <summary>Makes a filter, with no settings of its own when <paramref name="settings"/> is null.</summary>
    public static Task CreateFilterAsync(this IObsConnection obs, string sourceName, string filterName, string filterKind, JsonObject? settings, CancellationToken cancellationToken) =>
        obs.SendAsync(new CreateSourceFilter(sourceName, filterName, filterKind, settings ?? new JsonObject()), cancellationToken);

    public static Task SetFilterEnabledAsync(this IObsConnection obs, string sourceName, string filterName, bool enabled, CancellationToken cancellationToken) =>
        obs.SendAsync(new SetSourceFilterEnabled(sourceName, filterName, enabled), cancellationToken);

    public static Task MoveFilterAsync(this IObsConnection obs, string sourceName, string filterName, int index, CancellationToken cancellationToken) =>
        obs.SendAsync(new SetSourceFilterIndex(sourceName, filterName, index), cancellationToken);

    public static Task RemoveFilterAsync(this IObsConnection obs, string sourceName, string filterName, CancellationToken cancellationToken) =>
        obs.SendAsync(new RemoveSourceFilter(sourceName, filterName), cancellationToken);
}
