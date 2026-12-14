using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Core.Obs;
using StreamStudio.Engine.Contracts.FaceLooks;
using StreamStudio.Engine.Contracts.Json;

namespace StreamStudio.Core.FaceLooks;

/// <summary>
/// The makeup and touch-up video filter as the app talks to it. Its settings are the look and two tracking settings.
/// The filter only exists in Stream Studio's own video engine.
/// </summary>
public static class FaceLookFilter
{
    public const string Kind = MakeupFilterSettings.Kind;

    /// <summary>What a new filter is called in a source's list of effects.</summary>
    public const string DefaultName = "Makeup and touch-up";

    /// <summary>The preset a new filter starts with, so it shows a light touch-up straight away.</summary>
    public const string StarterPreset = "Natural";

    public const double DefaultSteadiness = MakeupFilterSettings.DefaultSteadiness;
    public const double DefaultRate = MakeupFilterSettings.DefaultRate;
    public const double SlowestRate = MakeupFilterSettings.SlowestRate;
    public const double FastestRate = MakeupFilterSettings.FastestRate;
    public const bool DefaultHoldBack = MakeupFilterSettings.DefaultHoldBack;

    public static bool IsMakeup(string? kind) => string.Equals(kind, Kind, StringComparison.Ordinal);

    /// <summary>The settings to give the filter, with the tracking settings kept in their ranges.</summary>
    public static JsonObject Settings(FaceLook look, double steadiness, double rate, bool holdBack = DefaultHoldBack)
    {
        ArgumentNullException.ThrowIfNull(look);
        return new JsonObject
        {
            [MakeupFilterSettings.LookKey] = look.ToJson(),
            [MakeupFilterSettings.SteadinessKey] = CleanSteadiness(steadiness),
            [MakeupFilterSettings.RateKey] = CleanRate(rate),
            [MakeupFilterSettings.HoldBackKey] = holdBack,
        };
    }

    /// <summary>The settings of a new filter: a light "Natural" look, with calm tracking at the usual rate.</summary>
    public static JsonObject NewSettings() =>
        Settings(FaceLookPresets.Create(StarterPreset) ?? new FaceLook(), DefaultSteadiness, DefaultRate);

    /// <summary>The look a filter holds. A filter without one, or with one that can't be read, holds a look with every effect off.</summary>
    public static FaceLook LookFrom(JsonElement settings) =>
        FaceLook.ParseOrDefault(JsonRead.Text(settings, MakeupFilterSettings.LookKey));

    public static double SteadinessFrom(JsonElement settings) =>
        CleanSteadiness(JsonRead.Double(settings, MakeupFilterSettings.SteadinessKey) ?? DefaultSteadiness);

    public static double RateFrom(JsonElement settings) =>
        CleanRate(JsonRead.Double(settings, MakeupFilterSettings.RateKey) ?? DefaultRate);

    /// <summary>Whether the camera is held back a picture; a filter saved before there was a choice holds it back.</summary>
    public static bool HoldBackFrom(JsonElement settings) =>
        settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty(MakeupFilterSettings.HoldBackKey, out var value)
            ? value.ValueKind != JsonValueKind.False
            : DefaultHoldBack;

    public static double CleanSteadiness(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : DefaultSteadiness;

    public static double CleanRate(double value) => double.IsFinite(value) && value > 0 ? Math.Clamp(value, SlowestRate, FastestRate) : DefaultRate;
}
