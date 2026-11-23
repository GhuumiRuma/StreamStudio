using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace StreamStudio.Core.Obs;

internal sealed partial class ObsStudioService
{
    public async Task<IReadOnlyList<ObsDuplicateDevice>> FindDuplicateDevicesAsync(CancellationToken cancellationToken = default)
    {
        var state = State;
        var byDevice = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var input in state.Inputs.Where(i => i.SourceKind == ObsSourceKind.Camera && !state.IsDraft(i.Name)).ToArray())
        {
            try
            {
                var settings = await GetInputSettingsAsync(input.Name, cancellationToken).ConfigureAwait(false);
                if (DeviceIdentity.OfCamera(settings) is not { } device) continue;
                if (!byDevice.TryGetValue(device, out var names)) byDevice[device] = names = [];
                names.Add(input.Name);
            }
            catch (ObsRequestException)
            {
                // Removed meanwhile: it isn't using a device then.
            }
        }

        var result = new List<ObsDuplicateDevice>();
        foreach (var (device, names) in byDevice)
        {
            if (names.Count < 2) continue;
            var keep = names.OrderByDescending(n => state.UsageCount(n)).First();
            var name = CaptureDevices.NameFromDeviceId(device[(device.IndexOf('|', StringComparison.Ordinal) + 1)..]);
            result.Add(new ObsDuplicateDevice(keep, names.Where(n => n != keep).ToArray(), CaptureDevices.LooksLikeCaptureCard(name)));
        }

        return result;
    }

    public async Task<ObsDeviceShare> ShareDeviceAsync(ObsDuplicateDevice duplicate, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(duplicate);
        RequireConnected();
        var removed = new List<ObsItemRecipe>();
        var added = new List<(string SceneName, int ItemId)>();
        var filtersAdded = new List<string>();
        try
        {
            var keep = duplicate.KeepName;
            var keepFilters = (await GetSourceFiltersAsync(keep, cancellationToken).ConfigureAwait(false)).Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            var scenesWithKeep = State.Scenes.Where(s => s.Contains(keep)).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var other in duplicate.DuplicateNames)
            {
                foreach (var filter in await GetSourceFiltersAsync(other, cancellationToken).ConfigureAwait(false))
                {
                    if (!keepFilters.Add(filter.Name)) continue;
                    await CreateSourceFilterAsync(keep, filter.Name, filter.Kind, JsonNode.Parse(filter.Settings.GetRawText()) as JsonObject, cancellationToken).ConfigureAwait(false);
                    filtersAdded.Add(filter.Name);
                    if (!filter.Enabled) await SetSourceFilterEnabledAsync(keep, filter.Name, false, cancellationToken).ConfigureAwait(false);
                }

                var items = State.Scenes.SelectMany(s => s.Items.Where(i => string.Equals(i.SourceName, other, StringComparison.Ordinal)).Select(i => (Scene: s.Name, Item: i))).ToArray();
                foreach (var (scene, item) in items)
                {
                    var newId = 0;
                    if (scenesWithKeep.Add(scene))
                    {
                        // Hidden until it's in place, so viewers never see it jump.
                        var created = await _obs.RequestAsync("CreateSceneItem", new JsonObject { ["sceneName"] = scene, ["sourceName"] = keep, ["sceneItemEnabled"] = false }, cancellationToken).ConfigureAwait(false);
                        newId = ObsSources.ReadInt(created, "sceneItemId") ?? 0;
                        if (newId > 0)
                        {
                            added.Add((scene, newId));
                            await _obs.RequestAsync("SetSceneItemTransform", new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = newId, ["sceneItemTransform"] = item.Transform.ToRequestJson() }, cancellationToken).ConfigureAwait(false);
                        }
                    }

                    removed.Add(await RemoveItemAsync(scene, item.Id, cancellationToken).ConfigureAwait(false));
                    if (newId <= 0) continue;
                    await _obs.RequestAsync("SetSceneItemIndex", new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = newId, ["sceneItemIndex"] = item.Index }, cancellationToken).ConfigureAwait(false);
                    if (item.Locked) await _obs.RequestAsync("SetSceneItemLocked", new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = newId, ["sceneItemLocked"] = true }, cancellationToken).ConfigureAwait(false);
                    if (item.Enabled) await _obs.RequestAsync("SetSceneItemEnabled", new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = newId, ["sceneItemEnabled"] = true }, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch
        {
            await UnshareDeviceAsync(new ObsDeviceShare(duplicate.KeepName, removed, added, filtersAdded), CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        await RefreshAsync(cancellationToken).ConfigureAwait(false);
        return new ObsDeviceShare(duplicate.KeepName, removed, added, filtersAdded);
    }

    public async Task UnshareDeviceAsync(ObsDeviceShare share, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(share);
        RequireConnected();

        // The recipe that carries the input recreates it, so it goes first.
        foreach (var recipe in share.Removed.OrderBy(r => r.Input is null ? 1 : 0))
        {
            await RestoreItemAsync(recipe, cancellationToken).ConfigureAwait(false);
        }

        foreach (var (scene, id) in share.Added)
        {
            try { await _obs.RequestAsync("RemoveSceneItem", new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = id }, cancellationToken).ConfigureAwait(false); }
            catch (ObsRequestException ex) { _logger.LogInformation("Couldn't take the shared source out of a scene: {Message}", ex.Message); }
        }

        foreach (var filter in share.FiltersAdded)
        {
            try { await RemoveSourceFilterAsync(share.KeepName, filter, cancellationToken).ConfigureAwait(false); }
            catch (ObsRequestException ex) { _logger.LogInformation("Couldn't take a filter off the shared source: {Message}", ex.Message); }
        }

        await RefreshAsync(cancellationToken).ConfigureAwait(false);
    }
}
