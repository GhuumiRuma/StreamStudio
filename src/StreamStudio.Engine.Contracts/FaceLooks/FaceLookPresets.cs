using System.Globalization;

namespace StreamStudio.Engine.Contracts.FaceLooks;

/// <summary>A ready-made look with a name and a short plain description.</summary>
public sealed record FaceLookPreset(string Name, string Description, FaceLook Look);

/// <summary>
/// The looks both apps ship. A preset replaces the whole look; anything it doesn't list is off with its defaults.
/// The figures match ReelForge's presets, apart from the lash styles, lower lashes and waterline, which only this app has.
/// </summary>
public static class FaceLookPresets
{
    public static IReadOnlyList<FaceLookPreset> All { get; } =
    [
        Preset("Natural", "A light touch-up with a hint of colour.",
            "smoothing amount=0.3 texture=0.7; tone amount=0.2; underEyes brighten=0.2 smooth=0.3; eyes brighten=0.15 sharpen=0.15",
            "blush color=#EFA09A opacity=0.2; lips color=#C98A8A opacity=0.35"),
        Preset("Soft glow", "Dewy skin and a glossy pink lip.",
            "smoothing amount=0.45 texture=0.5; tone amount=0.3; glow amount=0.45; underEyes brighten=0.3 smooth=0.4",
            "blush color=#F2A0A0 opacity=0.3 size=0.6 lift=0.6; highlight opacity=0.3; lips color=#D17A86 opacity=0.4 finish=gloss gloss=0.4"),
        Preset("Fresh face", "Clear, bright skin with a natural flush.",
            "smoothing amount=0.35 texture=0.6; tone amount=0.35; shine amount=0.5; underEyes brighten=0.35 smooth=0.35; eyes brighten=0.3 sharpen=0.25; teeth whiten=0.25",
            "blush color=#F29A8E opacity=0.35; lips color=#D98A84 opacity=0.4"),
        Preset("Everyday", "Polished and ready for any day.",
            "smoothing amount=0.4 texture=0.55; tone amount=0.3; underEyes brighten=0.3 smooth=0.4",
            "blush color=#E98C8C opacity=0.3; lashes opacity=0.35 length=0.4; brows opacity=0.3; lips color=#B9505F opacity=0.5"),
        Preset("Glam", "Full makeup with shimmer, liner and lashes.",
            "smoothing amount=0.55 texture=0.45; tone amount=0.4; glow amount=0.3; underEyes brighten=0.4 smooth=0.5; eyes brighten=0.3 sharpen=0.3",
            "foundation coverage=0.35; blush color=#E37A86 opacity=0.4; contour opacity=0.3; highlight opacity=0.35; "
            + "eyeshadow color=#9A6B5F color2=#E5C3A5 opacity=0.5 shimmer=0.5 spread=0.6; eyeliner opacity=0.75 thickness=0.45 wing=0.5; "
            + "lashes opacity=0.6 length=0.6 style=volume; lowerLashes opacity=0.45 length=0.4; waterline opacity=0.5 length=0.8; "
            + "brows opacity=0.5 thickness=0.55; browSides opacity=0.2; lips color=#B83A55 opacity=0.65 finish=gloss gloss=0.5"),
        Preset("Bold lip", "A strong red lip on clean skin.",
            "smoothing amount=0.3 texture=0.6; tone amount=0.25",
            "eyeliner opacity=0.6 thickness=0.3 wing=0.2; lashes opacity=0.4 length=0.4; brows opacity=0.4; lips color=#B5122E opacity=0.85 finish=matte liner=0.4 linerColor=#7F0D20"),
        Preset("Night out", "Dark, smoky eyes and a deep lip.",
            "smoothing amount=0.4 texture=0.5; tone amount=0.3; glow amount=0.2",
            "blush color=#B85A6B opacity=0.25; contour opacity=0.35; highlight opacity=0.4; "
            + "eyeshadow color=#3B2F3F color2=#7A5C6E opacity=0.65 shimmer=0.45 spread=0.7; eyeliner color=#120E12 opacity=0.85 thickness=0.6 wing=0.6; "
            + "lashes opacity=0.65 length=0.7 style=cat; lowerLashes opacity=0.5 length=0.4; waterline opacity=0.7; lips color=#7A1F3D opacity=0.7"),
        Preset("Matte & clean", "Shine-free skin and a soft matte lip.",
            "smoothing amount=0.35 texture=0.65; tone amount=0.35; shine amount=0.7",
            "foundation coverage=0.25; blush color=#D9958A opacity=0.2; lips color=#B87C74 opacity=0.45 finish=matte"),
        Preset("Studio", "Even, camera-ready skin for long streams.",
            "smoothing amount=0.5 texture=0.55; tone amount=0.4; shine amount=0.4; underEyes brighten=0.4 smooth=0.5; eyes brighten=0.35 sharpen=0.3; teeth whiten=0.3",
            "blush opacity=0.25; brows opacity=0.3; lips color=#C27A80 opacity=0.4"),
    ];

    /// <summary>A fresh copy of the preset with this name, or null.</summary>
    public static FaceLook? Create(string name)
    {
        foreach (var preset in All)
        {
            if (string.Equals(preset.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return preset.Look.Clone();
            }
        }

        return null;
    }

    private static FaceLookPreset Preset(string name, string description, string touchUp, string makeup)
    {
        var look = new FaceLook { Name = name };
        Apply(look, touchUp);
        Apply(look, makeup);
        return new FaceLookPreset(name, description, look);
    }

    // "feature field=value field=value; feature ..." turns the feature on and sets the listed fields.
    private static void Apply(FaceLook look, string statements)
    {
        foreach (var statement in statements.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var words = statement.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var feature = FaceLookSchema.Feature(words[0]) ?? throw new InvalidOperationException($"No look effect called '{words[0]}'.");
            look.SetOn(feature, true);
            foreach (var word in words.Skip(1))
            {
                var split = word.IndexOf('=', StringComparison.Ordinal);
                var field = feature.Field(word[..split]) ?? throw new InvalidOperationException($"'{feature.Key}' has no setting '{word}'.");
                var value = word[(split + 1)..];
                if (field.IsNumber)
                {
                    look.SetNumber(field, double.Parse(value, CultureInfo.InvariantCulture));
                }
                else if (!look.SetText(field, value))
                {
                    throw new InvalidOperationException($"'{value}' isn't allowed for {feature.Key}.{field.Key}.");
                }
            }
        }
    }
}
