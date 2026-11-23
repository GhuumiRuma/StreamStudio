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

    // Kinds that build in no time and load nothing, so creating one inside a one-frame batch can't stall the picture.
    private static readonly HashSet<string> LightFilterKinds = new(StringComparer.Ordinal)
    {
        "color_filter", "crop_filter", "scale_filter", "scroll_filter", "sharpness_filter", "chroma_key_filter", "color_key_filter",
        "luma_key_filter", "mask_filter", "async_delay_filter", "render_delay_filter", "gain_filter", "noise_gate_filter",
        "compressor_filter", "limiter_filter", "expander_filter", "invert_polarity_filter", "eq_filter",
    };

    internal static bool IsLightFilterKind(string kind) => LightFilterKinds.Contains(ObsSources.Unversioned(kind));

    public async Task CreateSourceFilterAsync(string sourceName, string filterName, string filterKind, JsonObject? settings, int index, bool enabled, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var wantedIndex = Math.Max(0, index);
        var create = new JsonObject
        {
            ["sourceName"] = sourceName,
            ["filterName"] = filterName,
            ["filterKind"] = filterKind,
            ["filterSettings"] = settings?.DeepClone() ?? new JsonObject(),
            ["filterIndex"] = wantedIndex,
            ["filterEnabled"] = enabled,
        };
        List<ObsBatchRequest> place =
        [
            .. enabled ? [] : (ObsBatchRequest[])[new("SetSourceFilterEnabled", new JsonObject { ["sourceName"] = sourceName, ["filterName"] = filterName, ["filterEnabled"] = false })],
            new("SetSourceFilterIndex", new JsonObject { ["sourceName"] = sourceName, ["filterName"] = filterName, ["filterIndex"] = wantedIndex }),
        ];

        // The built-in engine attaches the effect off, places it, then switches it on, all inside the one request.
        if (_obs.Capabilities.Supports("SetSceneItemExtras"))
        {
            await _obs.RequestAsync("CreateSourceFilter", create, cancellationToken).ConfigureAwait(false);
            ScheduleRefresh();
            return;
        }

        IReadOnlyList<ObsBatchResult> results;
        IReadOnlyList<ObsBatchRequest> requests;
        if (IsLightFilterKind(filterKind))
        {
            // Her OBS ignores the place and on/off in the create, so they follow as steps of one frame batch: no frame draws it halfway.
            requests = [new("CreateSourceFilter", create), .. place];
            results = await _obs.RequestBatchInOneFrameAsync(requests, true, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // Effects that load a model when they are made (NVIDIA effects, background removal, unknown plugins) are made on their own first,
            // because creating one inside a one-frame batch would freeze the live picture while it loads.
            await _obs.RequestAsync("CreateSourceFilter", create, cancellationToken).ConfigureAwait(false);
            requests = place;
            try
            {
                results = await _obs.RequestBatchInOneFrameAsync(requests, true, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is ObsException or ObsRequestException or TimeoutException)
            {
                await TakeOffHalfMadeAsync(sourceName, filterName).ConfigureAwait(false);
                ScheduleRefresh();
                throw;
            }
        }

        ScheduleRefresh();
        var failed = results.FirstOrDefault(r => !r.Success);
        if (failed is null && results.Count >= requests.Count) return;
        if (IsLightFilterKind(filterKind) ? results.Count > 0 && results[0].Success : true) await TakeOffHalfMadeAsync(sourceName, filterName).ConfigureAwait(false);
        throw new InvalidOperationException("The effect could not be put back.");
    }

    // A half-made effect would make a retry refuse as "name taken", so it is taken off again.
    private async Task TakeOffHalfMadeAsync(string sourceName, string filterName)
    {
        try
        {
            await _obs.RequestAsync("RemoveSourceFilter", new JsonObject { ["sourceName"] = sourceName, ["filterName"] = filterName }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObsException or ObsRequestException or TimeoutException)
        {
            _logger.LogInformation("Couldn't take a half-made effect off again: {Message}", ex.Message);
        }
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
