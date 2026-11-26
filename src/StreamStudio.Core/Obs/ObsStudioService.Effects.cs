using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Obs.Requests;

namespace StreamStudio.Core.Obs;

internal sealed partial class ObsStudioService
{
    public async Task<ObsPropertyForm> GetSourcePropertiesFormAsync(string inputName, string? filterName = null, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var response = await _obs.SendAsync(new GetSourcePropertiesForm(inputName, string.IsNullOrEmpty(filterName) ? null : filterName), cancellationToken).ConfigureAwait(false);
        return ObsPropertyForm.FromJson(response);
    }

    public async Task PressSourcePropertiesButtonAsync(string inputName, string propertyName, string? filterName = null, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        ObsRequest press = filterName is null
            ? new PressInputPropertiesButton(inputName, propertyName)
            : new PressSourceFilterPropertiesButton(inputName, propertyName, filterName.Length > 0 ? filterName : null);
        await _obs.SendAsync(press, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> GetSourceFilterKindsAsync(CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var response = await _obs.SendAsync(new GetSourceFilterKindList(), cancellationToken).ConfigureAwait(false);
        return response.TryGetProperty("sourceFilterKinds", out var kinds) && kinds.ValueKind == JsonValueKind.Array
            ? kinds.EnumerateArray().Select(k => k.ValueKind == JsonValueKind.String ? k.GetString() ?? string.Empty : string.Empty).Where(k => k.Length > 0).ToArray()
            : [];
    }

    public async Task<IReadOnlyList<ObsSourceFilterInfo>> GetSourceFiltersAsync(string sourceName, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        return await _obs.ListFiltersAsync(sourceName, cancellationToken).ConfigureAwait(false);
    }

    public async Task<JsonElement> GetSourceFilterDefaultSettingsAsync(string filterKind, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var response = await _obs.SendAsync(new GetSourceFilterDefaultSettings(filterKind), cancellationToken).ConfigureAwait(false);
        return response.TryGetProperty("defaultFilterSettings", out var settings) ? settings.Clone() : JsonSerializer.SerializeToElement(new JsonObject());
    }

    public async Task CreateSourceFilterAsync(string sourceName, string filterName, string filterKind, JsonObject? settings = null, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        await _obs.CreateFilterAsync(sourceName, filterName, filterKind, settings, cancellationToken).ConfigureAwait(false);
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
        var create = new CreateSourceFilter(sourceName, filterName, filterKind, settings ?? new JsonObject(), wantedIndex, enabled);
        List<ObsBatchRequest> place =
        [
            .. enabled ? [] : (ObsBatchRequest[])[new SetSourceFilterEnabled(sourceName, filterName, false)],
            new SetSourceFilterIndex(sourceName, filterName, wantedIndex),
        ];

        // The built-in engine attaches the effect off, places it, then switches it on, all inside the one request.
        if (_obs.Capabilities.HasEngineSceneItemExtras)
        {
            await _obs.SendAsync(create, cancellationToken).ConfigureAwait(false);
            ScheduleRefresh();
            return;
        }

        // Her OBS ignores the place and on/off in the create, so they follow as steps of one batch.
        // A light effect runs it in one frame, so no frame draws it halfway. One that loads a model when it is made (NVIDIA effects,
        // background removal, unknown plugins) runs as a normal batch instead: a one-frame batch would freeze the live picture while it loads.
        IReadOnlyList<ObsBatchRequest> requests = [create, .. place];
        IReadOnlyList<ObsBatchResult> results;
        try
        {
            results = IsLightFilterKind(filterKind)
                ? await _obs.RequestBatchInOneFrameAsync(requests, true, cancellationToken).ConfigureAwait(false)
                : await _obs.RequestBatchAsync(requests, true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObsException or ObsRequestException or TimeoutException)
        {
            await TakeOffHalfMadeAsync(sourceName, filterName).ConfigureAwait(false);
            ScheduleRefresh();
            throw;
        }

        ScheduleRefresh();
        if (results.All(r => r.Success) && results.Count >= requests.Count) return;
        if (results.Count > 0 && results[0].Success) await TakeOffHalfMadeAsync(sourceName, filterName).ConfigureAwait(false);
        throw new InvalidOperationException("The effect could not be put back.");
    }

    // A half-made effect would make a retry refuse as "name taken", so it is taken off again.
    private async Task TakeOffHalfMadeAsync(string sourceName, string filterName)
    {
        try
        {
            await _obs.RemoveFilterAsync(sourceName, filterName, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObsException or ObsRequestException or TimeoutException)
        {
            _logger.LogInformation("Couldn't take a half-made effect off again: {Message}", ex.Message);
        }
    }

    public async Task SetSourceFilterSettingsAsync(string sourceName, string filterName, JsonObject settings, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        await _obs.SendAsync(new SetSourceFilterSettings(sourceName, filterName, settings, true), cancellationToken).ConfigureAwait(false);
    }

    public async Task SetSourceFilterEnabledAsync(string sourceName, string filterName, bool enabled, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        await _obs.SetFilterEnabledAsync(sourceName, filterName, enabled, cancellationToken).ConfigureAwait(false);
    }

    public async Task SetSourceFilterIndexAsync(string sourceName, string filterName, int index, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        await _obs.MoveFilterAsync(sourceName, filterName, index, cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveSourceFilterAsync(string sourceName, string filterName, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        await _obs.RemoveFilterAsync(sourceName, filterName, cancellationToken).ConfigureAwait(false);
        ScheduleRefresh();
    }
}
