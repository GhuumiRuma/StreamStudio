using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using StreamStudio.Engine.Contracts.Json;

namespace StreamStudio.Core.Obs;

internal sealed partial class ObsStudioService
{
    private static readonly string[] DeviceSettingKeys = ["video_device_id", "audio_device_id", "last_video_device_id", "device_id"];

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

        var groups = byDevice.Values.Where(n => n.Count >= 2).ToArray();
        if (groups.Length == 0) return [];

        var inGroups = await SourcesUsedInGroupsAsync(state, cancellationToken).ConfigureAwait(false);
        var result = new List<ObsDuplicateDevice>();
        foreach (var (device, names) in byDevice.Where(p => p.Value.Count >= 2))
        {
            var keep = names.OrderByDescending(n => state.UsageCount(n)).First();
            var deviceName = CaptureDevices.NameFromDeviceId(device[(device.IndexOf('|', StringComparison.Ordinal) + 1)..]);
            string? blocked = null;
            if (inGroups is null || names.Any(inGroups.Contains))
            {
                blocked = inGroups is null ? ObsSharingWords.GroupsUnknown : ObsSharingWords.UsedInGroup;
            }

            var setupsMatch = true;
            if (blocked is null)
            {
                setupsMatch = await SetupsMatchAsync(names, cancellationToken).ConfigureAwait(false);
            }

            result.Add(new ObsDuplicateDevice(keep, names.Where(n => n != keep).ToArray(), CaptureDevices.LooksLikeCaptureCard(deviceName), setupsMatch, blocked));
        }

        return result;
    }

    public async Task<ObsDeviceShare> ShareDeviceAsync(ObsDuplicateDevice duplicate, string? keepName = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(duplicate);
        RequireConnected();
        if (duplicate.BlockedReason is { } blocked) throw new InvalidOperationException(blocked);
        var keep = keepName ?? duplicate.KeepName;
        if (!duplicate.Involves(keep)) throw new ArgumentException("That source isn't one of the copies.", nameof(keepName));

        var removed = new List<ObsItemRecipe>();
        var oldIds = new List<int>();
        var added = new List<(string SceneName, int ItemId)>();
        try
        {
            var remaining = duplicate.AllNames.Where(n => n != keep).ToDictionary(n => n, n => State.UsageCount(n), StringComparer.Ordinal);
            foreach (var other in remaining.Keys.ToArray())
            {
                var items = State.Scenes
                    .SelectMany(s => s.Items.Where(i => string.Equals(i.SourceName, other, StringComparison.Ordinal)).Select(i => (Scene: s.Name, Item: i)))
                    .ToArray();
                foreach (var (scene, item) in items)
                {
                    var recipe = await CaptureItemSettingsAsync(new ObsItemRecipe(scene, other, item.Index, item.Enabled, item.Locked, item.Transform, null), item.Id, cancellationToken).ConfigureAwait(false);

                    // The new item goes in hidden and in place first, so viewers never see a gap or a jump.
                    var created = await _obs.RequestAsync("CreateSceneItem", new JsonObject { ["sceneName"] = scene, ["sourceName"] = keep, ["sceneItemEnabled"] = false }, cancellationToken).ConfigureAwait(false);
                    var newId = JsonRead.RoundedInt(created, "sceneItemId") ?? throw new ObsException("OBS didn't say where it put the source.");
                    added.Add((scene, newId));
                    await ApplyItemSettingsAsync(recipe with { SourceName = keep }, newId, cancellationToken).ConfigureAwait(false);
                    await _obs.RequestAsync("SetSceneItemTransform", new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = newId, ["sceneItemTransform"] = item.Transform.ToRequestJson() }, cancellationToken).ConfigureAwait(false);
                    await _obs.RequestAsync("SetSceneItemIndex", new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = newId, ["sceneItemIndex"] = item.Index }, cancellationToken).ConfigureAwait(false);
                    if (item.Locked) await _obs.RequestAsync("SetSceneItemLocked", new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = newId, ["sceneItemLocked"] = true }, cancellationToken).ConfigureAwait(false);
                    if (item.Enabled) await _obs.RequestAsync("SetSceneItemEnabled", new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = newId, ["sceneItemEnabled"] = true }, cancellationToken).ConfigureAwait(false);

                    // The last item of a copy takes the copy itself with it, so keep enough to bring it back.
                    // The last item of a copy takes the copy itself with it; OBS is asked, not the local picture.
                    var captured = (await CaptureInputsAsync([other], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(other);
                    await _obs.RequestAsync("RemoveSceneItem", new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = item.Id }, cancellationToken).ConfigureAwait(false);
                    recipe = recipe with { Backup = captured, Input = captured is not null && await IsGoneAsync(other, cancellationToken).ConfigureAwait(false) ? captured : null };
                    removed.Add(recipe);
                    oldIds.Add(item.Id);
                }
            }
        }
        catch (Exception original)
        {
            try
            {
                await UnshareDeviceAsync(new ObsDeviceShare(keep, removed, added), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception rollback)
            {
                _logger.LogError(rollback, "Couldn't put the sources back after sharing a camera failed.");
                original.Data[ObsDeviceShare.LeftHalfDoneKey] = true;
            }

            throw;
        }

        await RefreshAsync(cancellationToken).ConfigureAwait(false);
        return new ObsDeviceShare(keep, removed, added) { OldIds = oldIds.ToArray() };
    }

    public async Task UnshareDeviceAsync(ObsDeviceShare share, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(share);
        RequireConnected();

        // The copies go back first (the one that carries the input recreates it, so it goes first), and only then do the
        // shared items come out, so there is never a gap.
        var order = Enumerable.Range(0, share.Removed.Count).OrderBy(i => share.Removed[i].Input is null).ToArray();
        foreach (var i in order)
        {
            if (share.NewIds[i] > 0) continue;
            // A copy made but not finished stays in Parts, so a retry completes it.
            share.NewIds[i] = await RestoreItemAsync(share.Removed[i], share.Parts[i], cancellationToken).ConfigureAwait(false);
        }

        // Keep going after a failure so as much as possible is put back, then report the first one.
        ObsRequestException? failure = null;
        for (var a = 0; a < share.Added.Count; a++)
        {
            if (share.AddedTakenOut[a]) continue;
            var (scene, id) = share.Added[a];
            try
            {
                await _obs.RequestAsync("RemoveSceneItem", new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = id }, cancellationToken).ConfigureAwait(false);
                share.AddedTakenOut[a] = true;
            }
            catch (ObsRequestException ex) when (ex.Code == ObsRequestException.ResourceNotFound)
            {
                share.AddedTakenOut[a] = true;
            }
            catch (ObsRequestException ex)
            {
                _logger.LogWarning("Couldn't take the shared source out of a scene: {Message}", ex.Message);
                failure ??= ex;
            }
        }

        await RefreshAsync(cancellationToken).ConfigureAwait(false);
        if (failure is not null) throw failure;
    }

    /// <summary>Names of the sources used inside groups (their items aren't in the scene lists); null when that couldn't be checked.</summary>
    private async Task<HashSet<string>?> SourcesUsedInGroupsAsync(ObsStudioState state, CancellationToken cancellationToken)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in state.Scenes.SelectMany(s => s.Items).Where(i => i.IsGroup).Select(i => i.SourceName).Distinct(StringComparer.Ordinal))
        {
            try
            {
                var response = await _obs.RequestAsync("GetGroupSceneItemList", new JsonObject { ["sceneName"] = group }, cancellationToken).ConfigureAwait(false);
                if (response.ValueKind == JsonValueKind.Object && response.TryGetProperty("sceneItems", out var items) && items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in items.EnumerateArray())
                    {
                        if (JsonRead.Text(item, "sourceName") is { } name) used.Add(name);
                    }
                }
            }
            catch (ObsRequestException ex)
            {
                _logger.LogInformation("Couldn't look inside a group: {Message}", ex.Message);
                return null;
            }
        }

        return used;
    }

    /// <summary>True when the copies have the same filters (names, kinds, settings, order, on or off) and device settings.</summary>
    private async Task<bool> SetupsMatchAsync(IReadOnlyList<string> names, CancellationToken cancellationToken)
    {
        var captured = await CaptureInputsAsync(names, cancellationToken).ConfigureAwait(false);
        var signatures = new List<string>();
        foreach (var name in names)
        {
            if (!captured.TryGetValue(name, out var input)) return false;
            var offset = "";
            if (_obs.Capabilities.Supports("GetInputAudioSyncOffset"))
            {
                try
                {
                    var response = await _obs.RequestAsync("GetInputAudioSyncOffset", new JsonObject { ["inputName"] = name }, cancellationToken).ConfigureAwait(false);
                    offset = JsonRead.RoundedInt(response, "inputAudioSyncOffset")?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
                }
                catch (ObsRequestException)
                {
                    // Not readable: counts the same for every copy.
                }
            }

            signatures.Add(SetupSignature(input, offset));
        }

        return signatures.Distinct(StringComparer.Ordinal).Count() == 1;
    }

    internal static string SetupSignature(ObsInputRecipe input, string syncOffset = "")
    {
        var filters = new JsonArray();
        foreach (var filter in input.Filters)
        {
            filters.Add(new JsonObject
            {
                ["name"] = filter.Name,
                ["kind"] = filter.Kind,
                ["on"] = filter.Enabled,
                ["settings"] = CanonicalSettings(filter.Settings, stripDevice: false),
            });
        }

        return new JsonObject
        {
            ["kind"] = input.Kind,
            ["settings"] = CanonicalSettings(input.Settings, stripDevice: true),
            ["filters"] = filters,
            ["volume"] = input.VolumeMul is { } v ? Math.Round(v, 4) : null,
            ["muted"] = input.Muted,
            ["monitor"] = input.MonitorType,
            ["sync"] = syncOffset,
        }.ToJsonString();
    }

    /// <summary>Settings as text that doesn't depend on the order of keys; the device itself is left out (it's the same on purpose).</summary>
    private static JsonNode? CanonicalSettings(JsonElement settings, bool stripDevice)
    {
        if (settings.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return new JsonObject();
        return Canonical(settings, stripDevice);
    }

    private static JsonNode? Canonical(JsonElement element, bool stripDevice) => element.ValueKind switch
    {
        JsonValueKind.Object => new JsonObject(element.EnumerateObject()
            .Where(p => !(stripDevice && DeviceSettingKeys.Contains(p.Name, StringComparer.Ordinal)))
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .Select(p => KeyValuePair.Create(p.Name, Canonical(p.Value, false)))),
        JsonValueKind.Array => new JsonArray(element.EnumerateArray().Select(e => Canonical(e, false)).ToArray()),
        _ => JsonNode.Parse(element.GetRawText()),
    };
}
