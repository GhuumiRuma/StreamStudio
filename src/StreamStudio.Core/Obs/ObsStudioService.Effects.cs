using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace StreamStudio.Core.Obs;

internal sealed partial class ObsStudioService
{
    public async Task<ObsPropertyForm> GetSourcePropertiesFormAsync(string inputName, string? filterName = null, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var request = new JsonObject { ["sourceName"] = inputName };
        if (!string.IsNullOrEmpty(filterName)) request["filterName"] = filterName;
        var response = await _obs.RequestAsync("GetSourcePropertiesForm", request, cancellationToken).ConfigureAwait(false);
        return ObsPropertyForm.FromJson(response);
    }

    public async Task PressSourcePropertiesButtonAsync(string inputName, string propertyName, string? filterName = null, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var request = new JsonObject { ["sourceName"] = inputName, ["propertyName"] = propertyName };
        if (!string.IsNullOrEmpty(filterName)) request["filterName"] = filterName;
        await _obs.RequestAsync(filterName is null ? "PressInputPropertiesButton" : "PressSourceFilterPropertiesButton", request, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> GetSourceFilterKindsAsync(CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var response = await _obs.RequestAsync("GetSourceFilterKindList", null, cancellationToken).ConfigureAwait(false);
        return response.TryGetProperty("sourceFilterKinds", out var kinds) && kinds.ValueKind == JsonValueKind.Array
            ? kinds.EnumerateArray().Select(k => k.ValueKind == JsonValueKind.String ? k.GetString() ?? string.Empty : string.Empty).Where(k => k.Length > 0).ToArray()
            : [];
    }

    public async Task<IReadOnlyList<ObsSourceFilterInfo>> GetSourceFiltersAsync(string sourceName, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var response = await _obs.RequestAsync("GetSourceFilterList", new JsonObject { ["sourceName"] = sourceName }, cancellationToken).ConfigureAwait(false);
        return response.TryGetProperty("filters", out var filters) && filters.ValueKind == JsonValueKind.Array
            ? filters.EnumerateArray().Select(ObsSourceFilterInfo.FromJson).OrderBy(f => f.Index).ToArray()
            : [];
    }

    public async Task<JsonElement> GetSourceFilterDefaultSettingsAsync(string filterKind, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var response = await _obs.RequestAsync("GetSourceFilterDefaultSettings", new JsonObject { ["filterKind"] = filterKind }, cancellationToken).ConfigureAwait(false);
        return response.TryGetProperty("defaultFilterSettings", out var settings) ? settings.Clone() : JsonSerializer.SerializeToElement(new JsonObject());
    }

    public async Task CreateSourceFilterAsync(string sourceName, string filterName, string filterKind, JsonObject? settings = null, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        await _obs.RequestAsync("CreateSourceFilter", new JsonObject
        {
            ["sourceName"] = sourceName,
            ["filterName"] = filterName,
            ["filterKind"] = filterKind,
            ["filterSettings"] = settings?.DeepClone() ?? new JsonObject(),
        }, cancellationToken).ConfigureAwait(false);
        ScheduleRefresh();
    }

    public async Task CreateSourceFilterAsync(string sourceName, string filterName, string filterKind, JsonObject? settings, int index, bool enabled, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        // The built-in engine uses the place and on/off sent with CreateSourceFilter (attached off, placed, then switched on);
        // OBS itself ignores them, so they follow as steps of the same batch. It runs inside one frame, so no frame draws it halfway.
        var requests = new List<ObsBatchRequest>
        {
            new("CreateSourceFilter", new JsonObject
            {
                ["sourceName"] = sourceName,
                ["filterName"] = filterName,
                ["filterKind"] = filterKind,
                ["filterSettings"] = settings?.DeepClone() ?? new JsonObject(),
                ["filterIndex"] = Math.Max(0, index),
                ["filterEnabled"] = enabled,
            }),
        };
        if (!enabled) requests.Add(new ObsBatchRequest("SetSourceFilterEnabled", new JsonObject { ["sourceName"] = sourceName, ["filterName"] = filterName, ["filterEnabled"] = false }));
        requests.Add(new ObsBatchRequest("SetSourceFilterIndex", new JsonObject { ["sourceName"] = sourceName, ["filterName"] = filterName, ["filterIndex"] = Math.Max(0, index) }));
        var results = await _obs.RequestBatchInOneFrameAsync(requests, true, cancellationToken).ConfigureAwait(false);
        ScheduleRefresh();
        var failed = results.FirstOrDefault(r => !r.Success);
        if (failed is null && results.Count >= requests.Count) return;
        if (results.Count > 0 && results[0].Success)
        {
            // A half-made effect would make a retry refuse as "name taken", so it is taken off again.
            try
            {
                await _obs.RequestAsync("RemoveSourceFilter", new JsonObject { ["sourceName"] = sourceName, ["filterName"] = filterName }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is ObsException or ObsRequestException or TimeoutException)
            {
                _logger.LogInformation("Couldn't take a half-made effect off again: {Message}", ex.Message);
            }
        }

        throw new InvalidOperationException("The effect could not be put back.");
    }

    public async Task SetSourceFilterSettingsAsync(string sourceName, string filterName, JsonObject settings, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        await _obs.RequestAsync("SetSourceFilterSettings", new JsonObject
        {
            ["sourceName"] = sourceName,
            ["filterName"] = filterName,
            ["filterSettings"] = settings.DeepClone(),
            ["overlay"] = true,
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task SetSourceFilterEnabledAsync(string sourceName, string filterName, bool enabled, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        await _obs.RequestAsync("SetSourceFilterEnabled", new JsonObject { ["sourceName"] = sourceName, ["filterName"] = filterName, ["filterEnabled"] = enabled }, cancellationToken).ConfigureAwait(false);
    }

    public async Task SetSourceFilterIndexAsync(string sourceName, string filterName, int index, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        await _obs.RequestAsync("SetSourceFilterIndex", new JsonObject { ["sourceName"] = sourceName, ["filterName"] = filterName, ["filterIndex"] = index }, cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveSourceFilterAsync(string sourceName, string filterName, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        await _obs.RequestAsync("RemoveSourceFilter", new JsonObject { ["sourceName"] = sourceName, ["filterName"] = filterName }, cancellationToken).ConfigureAwait(false);
        ScheduleRefresh();
    }
}
