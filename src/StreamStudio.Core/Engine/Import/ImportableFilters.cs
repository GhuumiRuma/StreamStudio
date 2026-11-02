namespace StreamStudio.Core.Engine.Import;

/// <summary>Filters provided by the OBS plugins the built-in engine loads (obs-filters, OBS 32.2.2).</summary>
internal static class ImportableFilters
{
    public static readonly HashSet<string> Supported = new(StringComparer.Ordinal)
    {
        "mask_filter", "mask_filter_v2", "crop_filter", "gain_filter", "basic_eq_filter", "hdr_tonemap_filter",
        "color_filter", "color_filter_v2", "scale_filter", "scroll_filter", "gpu_delay", "color_key_filter",
        "color_key_filter_v2", "clut_filter", "sharpness_filter", "sharpness_filter_v2", "chroma_key_filter",
        "chroma_key_filter_v2", "async_delay_filter", "noise_suppress_filter", "noise_suppress_filter_v2",
        "invert_polarity_filter", "noise_gate_filter", "compressor_filter", "limiter_filter", "expander_filter",
        "upward_compressor_filter", "luma_key_filter", "luma_key_filter_v2",
    };

    public static bool Contains(string? kind) => kind is not null && Supported.Contains(kind);

    public static string Unversioned(string kind)
    {
        var index = kind.LastIndexOf("_v", StringComparison.Ordinal);
        return index > 0 && kind[(index + 2)..].All(char.IsDigit) ? kind[..index] : kind;
    }
}
