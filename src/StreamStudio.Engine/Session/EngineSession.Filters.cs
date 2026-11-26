using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Frontend;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Requests;

namespace StreamStudio.Engine.Session;

/// <summary>Filter requests (noise suppression, noise gate, colour correction and the like).</summary>
internal sealed partial class EngineSession
{
    private void RegisterFilters()
    {
        _router.Add("GetSourceFilterKindList", GetSourceFilterKindList);
        _router.Add("GetSourceFilterList", GetSourceFilterList);
        _router.Add("GetSourceFilterDefaultSettings", GetSourceFilterDefaultSettings);
        _router.Add("CreateSourceFilter", CreateSourceFilter, RouteFlags.Mutates);
        _router.Add("RemoveSourceFilter", RemoveSourceFilter, RouteFlags.Mutates);
        _router.Add("SetSourceFilterName", SetSourceFilterName, RouteFlags.Mutates);
        _router.Add("GetSourceFilter", GetSourceFilter);
        _router.Add("SetSourceFilterIndex", SetSourceFilterIndex, RouteFlags.Mutates);
        _router.Add("SetSourceFilterSettings", SetSourceFilterSettings, RouteFlags.Mutates);
        _router.Add("SetSourceFilterEnabled", SetSourceFilterEnabled, RouteFlags.Mutates);
    }

    /// <summary>Every registered kind of filter.</summary>
    internal static unsafe List<string> FilterKinds()
    {
        var kinds = new List<string>();
        nint id = 0;
        for (nuint i = 0; Obs.obs_enum_filter_types(i, &id); i++)
        {
            kinds.Add(Utf8.Read(id));
        }

        return kinds;
    }

    /// <summary>
    /// obs-websocket numbers filters in the order they are applied (top of OBS's list first); libobs keeps them the
    /// other way round. This turns one into the other (it is its own inverse).
    /// </summary>
    internal static int FlipFilterIndex(int index, int count) => count <= 0 ? 0 : count - 1 - Math.Clamp(index, 0, count - 1);

    private JsonNode? GetSourceFilterKindList(RequestArgs args)
    {
        var kinds = new JsonArray();
        foreach (var kind in FilterKinds())
        {
            kinds.Add((JsonNode?)kind);
        }

        return new JsonObject { ["sourceFilterKinds"] = kinds };
    }

    private JsonNode? GetSourceFilterList(RequestArgs args)
    {
        using var source = args.Source("sourceName", "sourceUuid");
        return new JsonObject { ["filters"] = ObsObjects.Filters(source) };
    }

    private JsonNode? GetSourceFilterDefaultSettings(RequestArgs args)
    {
        var kind = args.String("filterKind");
        if (!FilterKinds().Contains(kind))
        {
            throw new RequestFailure(EngineStatus.InvalidFilterKind, string.Empty);
        }

        return new JsonObject { ["defaultFilterSettings"] = ObsJson.DefaultSettings(kind) };
    }

    private JsonNode? CreateSourceFilter(RequestArgs args)
    {
        using var source = args.Source("sourceName", "sourceUuid");
        var name = args.String("filterName");
        var kind = args.String("filterKind");
        using (var existing = new SourceRef(Obs.obs_source_get_filter_by_name(source, name)))
        {
            if (!existing.IsNull)
            {
                throw new RequestFailure(EngineStatus.ResourceAlreadyExists, "A filter already exists by that name.");
            }
        }

        if (!FilterKinds().Contains(kind))
        {
            throw new RequestFailure(EngineStatus.InvalidFilterKind,
                "Your specified filter kind is not supported by OBS. Check that any necessary plugins are loaded.");
        }

        // Checked before anything is attached, so a bad place can't leave a half-made filter on the source.
        var wantedIndex = args.OptionalNumber("filterIndex", 0, 8192);
        var wantedOn = args.OptionalBool("filterEnabled") ?? true;
        using var settings = args.OptionalObject("filterSettings", allowEmpty: true) is { } json ? ObsJson.ToData(json) : default;
        using var filter = new SourceRef(Obs.obs_source_create_private(kind, name, settings.Handle));
        if (filter.IsNull)
        {
            throw new RequestFailure(EngineStatus.ResourceCreationFailed, "Creation of the filter failed.");
        }

        // It joins the source switched off and is put in place before it is switched on, so no frame draws it in the wrong place or state.
        Obs.obs_source_set_enabled(filter, false);
        Obs.obs_source_filter_add(source, filter);
        if (wantedIndex is { } index)
        {
            var count = (int)Obs.obs_source_filter_count(source);
            Obs.obs_source_filter_set_index(source, filter, (nuint)FlipFilterIndex((int)index, count));
        }

        if (wantedOn) Obs.obs_source_set_enabled(filter, true);
        return null;
    }

    private JsonNode? RemoveSourceFilter(RequestArgs args)
    {
        var (source, filter) = args.Filter();
        using (source)
        using (filter)
        {
            Obs.obs_source_filter_remove(source, filter);
        }

        return null;
    }

    private JsonNode? SetSourceFilterName(RequestArgs args)
    {
        var (source, filter) = args.Filter();
        using (source)
        using (filter)
        {
            var newName = args.String("newFilterName");
            using (var existing = new SourceRef(Obs.obs_source_get_filter_by_name(source, newName)))
            {
                if (!existing.IsNull)
                {
                    throw new RequestFailure(EngineStatus.ResourceAlreadyExists, "A filter already exists by that new name.");
                }
            }

            Obs.obs_source_set_name(filter, newName);
        }

        return null;
    }

    private JsonNode? GetSourceFilter(RequestArgs args)
    {
        var (source, filter) = args.Filter();
        using (source)
        using (filter)
        {
            var count = (int)Obs.obs_source_filter_count(source);
            return new JsonObject
            {
                ["filterEnabled"] = Obs.obs_source_enabled(filter),
                ["filterIndex"] = FlipFilterIndex(Obs.obs_source_filter_get_index(source, filter), count),
                ["filterKind"] = ObsObjects.Kind(filter),
                ["filterSettings"] = ObsJson.SourceSettings(filter),
            };
        }
    }

    private JsonNode? SetSourceFilterIndex(RequestArgs args)
    {
        var (source, filter) = args.Filter();
        using (source)
        using (filter)
        {
            var index = (int)args.Number("filterIndex", 0, 8192);
            var count = (int)Obs.obs_source_filter_count(source);
            Obs.obs_source_filter_set_index(source, filter, (nuint)FlipFilterIndex(index, count));
        }

        return null;
    }

    private JsonNode? SetSourceFilterSettings(RequestArgs args)
    {
        var (source, filter) = args.Filter();
        using (source)
        using (filter)
        {
            var json = args.Object("filterSettings", allowEmpty: true);
            var overlay = args.OptionalBool("overlay") ?? true;
            using var settings = ObsJson.ToData(json);
            if (overlay)
            {
                Obs.obs_source_update(filter, settings);
            }
            else
            {
                Obs.obs_source_reset_settings(filter, settings);
            }
        }

        return null;
    }

    private JsonNode? SetSourceFilterEnabled(RequestArgs args)
    {
        var (source, filter) = args.Filter();
        using (source)
        using (filter)
        {
            Obs.obs_source_set_enabled(filter, args.Bool("filterEnabled"));
        }

        return null;
    }
}
