namespace StreamStudio.Engine.Contracts.FaceLooks;

public enum FaceLookGroup
{
    TouchUp,
    Makeup,
}

public enum FaceLookFieldKind
{
    /// <summary>A number from 0 to 1.</summary>
    Amount,

    /// <summary>A number from -1 to 1.</summary>
    Signed,

    /// <summary>A colour written as <c>#RRGGBB</c>.</summary>
    Colour,

    /// <summary>One of a short list of words.</summary>
    Choice,
}

/// <summary>One setting of a look, such as how strongly skin is smoothed.</summary>
public sealed class FaceLookField
{
    internal FaceLookField(
        FaceLookFeature feature, int index, string key, string label, string help, FaceLookFieldKind kind,
        double number, double min, double max, string text, string[] choices, string[] choiceLabels, bool strength)
    {
        Feature = feature;
        Index = index;
        Key = key;
        Label = label;
        Help = help;
        Kind = kind;
        Default = number;
        Min = min;
        Max = max;
        DefaultText = text;
        Choices = choices;
        ChoiceLabels = choiceLabels;
        ScalesWithIntensity = strength;
    }

    public FaceLookFeature Feature { get; }

    /// <summary>Position among every field of every feature; stable, and usable as an array index.</summary>
    public int Index { get; }

    public string Key { get; }

    public string Label { get; }

    public string Help { get; }

    public FaceLookFieldKind Kind { get; }

    public bool IsNumber => Kind is FaceLookFieldKind.Amount or FaceLookFieldKind.Signed;

    public double Default { get; }

    public double Min { get; }

    public double Max { get; }

    public string DefaultText { get; }

    public IReadOnlyList<string> Choices { get; }

    public IReadOnlyList<string> ChoiceLabels { get; }

    /// <summary>
    /// True for strengths (opacity, amount, coverage, and also a lip's shine and liner, the eyeshadow's sparkle and the
    /// skin's warmth), which the look's master intensity scales so that intensity 0 changes nothing. Sizes, heights,
    /// reaches, thicknesses, wings and lengths stay as they are. ReelForge scales exactly the same ones.
    /// </summary>
    public bool ScalesWithIntensity { get; }
}

/// <summary>One thing a look can do, such as smoothing skin or lipstick. It does nothing unless it's on.</summary>
public sealed class FaceLookFeature
{
    internal FaceLookFeature(int index, string key, string label, string help, FaceLookGroup group, int firstField, FieldSpec[] specs)
    {
        Index = index;
        Key = key;
        Label = label;
        Help = help;
        Group = group;
        var fields = new FaceLookField[specs.Length];
        for (var i = 0; i < specs.Length; i++)
        {
            var s = specs[i];
            fields[i] = new FaceLookField(this, firstField + i, s.Key, s.Label, s.Help, s.Kind, s.Number, s.Min, s.Max, s.Text, s.Choices, s.ChoiceLabels, s.Strength);
        }

        Fields = fields;
    }

    public int Index { get; }

    public string Key { get; }

    public string Label { get; }

    public string Help { get; }

    public FaceLookGroup Group { get; }

    public IReadOnlyList<FaceLookField> Fields { get; }

    public FaceLookField? Field(string key)
    {
        foreach (var field in Fields)
        {
            if (string.Equals(field.Key, key, StringComparison.Ordinal))
            {
                return field;
            }
        }

        return null;
    }

    internal readonly record struct FieldSpec(
        string Key, string Label, string Help, FaceLookFieldKind Kind, double Number, double Min, double Max, string Text,
        string[] Choices, string[] ChoiceLabels, bool Strength);
}

/// <summary>
/// Every setting of a face look. The look file, the controls in both apps and the live video effect are all built
/// from this one list, so a setting only has to be described here. The names are the keys of the shared JSON file.
/// </summary>
public static class FaceLookSchema
{
    private static readonly string[] s_noChoices = [];

    public static IReadOnlyList<FaceLookFeature> Features { get; }

    public static int FieldCount { get; }

    static FaceLookSchema()
    {
        var specs = new (string Key, string Label, string Help, FaceLookGroup Group, FaceLookFeature.FieldSpec[] Fields)[]
        {
            ("smoothing", "Smooth skin", "Softens skin and blemishes.", FaceLookGroup.TouchUp,
            [
                Strength("amount", "Smoothing", "How much the skin is softened.", 0.4),
                Amount("texture", "Keep skin texture", "How much fine skin detail stays.", 0.5),
            ]),
            ("tone", "Even out skin tone", "Calms redness and blotches.", FaceLookGroup.TouchUp,
            [
                Strength("amount", "Amount", "How much the colour of your skin is evened out.", 0.3),
            ]),
            ("glow", "Soft glow", "A soft, luminous haze on your skin.", FaceLookGroup.TouchUp,
            [
                Strength("amount", "Amount", "How strong the glow is.", 0.25),
            ]),
            ("shine", "Reduce shine", "Tames shiny, oily highlights.", FaceLookGroup.TouchUp,
            [
                Strength("amount", "Amount", "How much shine is toned down.", 0.4),
            ]),
            ("underEyes", "Under eyes", "Brightens and smooths the area under your eyes.", FaceLookGroup.TouchUp,
            [
                Strength("brighten", "Brighten", "How much lighter the area under your eyes gets.", 0.3),
                Strength("smooth", "Smooth", "How much the area under your eyes is softened.", 0.4),
            ]),
            ("eyes", "Eyes", "Makes your eyes look brighter and clearer.", FaceLookGroup.TouchUp,
            [
                Strength("brighten", "Brighten whites", "How white the whites of your eyes get.", 0.25),
                Strength("sharpen", "Sharpen", "Adds clarity around your eyes.", 0.2),
            ]),
            ("teeth", "Whiten teeth", "Whitens your teeth and nothing else.", FaceLookGroup.TouchUp,
            [
                Strength("whiten", "Amount", "How white your teeth get.", 0.35),
            ]),
            ("warmth", "Skin warmth", "Makes your skin cooler or warmer. Nothing else changes.", FaceLookGroup.TouchUp,
            [
                Signed("amount", "Cooler to warmer", "Slide left for cooler skin, right for warmer skin.", 0),
            ]),
            ("foundation", "Foundation", "Tints your skin toward a colour and keeps the detail.", FaceLookGroup.Makeup,
            [
                Colour("color", "Colour", "The colour of the foundation.", "#E2B79A"),
                Strength("coverage", "Coverage", "How much of your skin colour it covers.", 0.3),
            ]),
            ("blush", "Blush", "Colour on the cheeks.", FaceLookGroup.Makeup,
            [
                Colour("color", "Colour", "The colour of the blush.", "#EE8B8B"),
                Strength("opacity", "Strength", "How strong the blush is.", 0.3),
                Amount("size", "Size", "How big the patch of blush is.", 0.5),
                Amount("lift", "Height", "Where it sits on the cheek, from low to high.", 0.5),
            ]),
            ("contour", "Contour", "Shades under the cheekbones, along the jaw and beside the nose.", FaceLookGroup.Makeup,
            [
                Colour("color", "Colour", "The colour of the shading.", "#8B5E4B"),
                Strength("opacity", "Strength", "How strong the shading is.", 0.25),
            ]),
            ("highlight", "Highlight", "Lights up the tops of the cheekbones, the nose bridge and the brow bone.", FaceLookGroup.Makeup,
            [
                Colour("color", "Colour", "The colour of the highlight.", "#FFF0D9"),
                Strength("opacity", "Strength", "How strong the highlight is.", 0.25),
                Amount("softness", "Softness", "How softly the highlight fades into the skin around it.", 0.6),
            ]),
            ("browSides", "Brow sides", "Tints the skin at the sides of your eyebrows, where face tints often go.", FaceLookGroup.Makeup,
            [
                Colour("color", "Colour", "The colour of the tint.", "#D99C8A"),
                Strength("opacity", "Strength", "How strong the tint is.", 0.25),
            ]),
            ("lips", "Lipstick", "Colour on the lips.", FaceLookGroup.Makeup,
            [
                Colour("color", "Colour", "The colour of the lipstick.", "#C4475D"),
                Strength("opacity", "Strength", "How strong the colour is.", 0.55),
                Choice("finish", "Finish", "How the lipstick looks.", "satin",
                    ["matte", "satin", "gloss", "metallic"], ["Matte", "Satin", "Gloss", "Metallic"]),
                Strength("gloss", "Shine", "How glossy the lips are.", 0.3),
                Strength("liner", "Lip liner", "How defined the edge of the lips is.", 0),
                Colour("linerColor", "Lip liner colour", "The colour of the line around the lips.", "#9E3347"),
                Strength("fullness", "Fuller lips", "Colours just past the edge of your lips so they look fuller.", 0),
            ]),
            ("eyeshadow", "Eyeshadow", "Colour on the eyelids.", FaceLookGroup.Makeup,
            [
                Colour("color", "Lid colour", "The colour on the eyelid.", "#8E6B5B"),
                Colour("color2", "Crease colour", "The colour in the crease and the outer corner.", "#D8B89C"),
                Strength("opacity", "Strength", "How strong the eyeshadow is.", 0.4),
                Strength("shimmer", "Sparkle", "How much it shimmers.", 0.3),
                Amount("spread", "Reach", "How far it reaches over the eye.", 0.5),
                Colour("innerColor", "Inner corner colour", "The colour in the inner corner of the eye, next to your nose.", "#F1E3D3"),
                Strength("innerAmount", "Inner corner", "How strong the colour in the inner corner is.", 0),
                Colour("cornerColor", "Outer corner colour", "The colour in the outer corner of the eye.", "#5A3F4A"),
                Strength("cornerAmount", "Outer corner", "How strong the colour in the outer corner is.", 0),
            ]),
            ("eyeliner", "Eyeliner", "A line along the lashes.", FaceLookGroup.Makeup,
            [
                Colour("color", "Colour", "The colour of the liner.", "#1E1718"),
                Strength("opacity", "Strength", "How dark the liner is.", 0.7),
                Amount("thickness", "Thickness", "How thick the line is.", 0.4),
                Amount("wing", "Wing", "How long the flick at the outer corner is.", 0.3),
                Amount("wingAngle", "Wing angle", "How steeply the flick points up: low sweeps out flat, high lifts it toward the end of your eyeshadow.", 0.25),
            ]),
            ("waterline", "Waterline", "A line of colour along the inner edge of your lower lid.", FaceLookGroup.Makeup,
            [
                Colour("color", "Colour", "The colour of the line.", "#2B2022"),
                Strength("opacity", "Strength", "How strong the line is.", 0.6),
                Amount("length", "Length", "How much of the lower lid it covers, from the outer corner. Short lines fade away at the end.", 1),
            ]),
            ("lashes", "Lashes", "Longer, darker upper lashes.", FaceLookGroup.Makeup,
            [
                Colour("color", "Colour", "The colour of the lashes.", "#121010"),
                Strength("opacity", "Strength", "How dark the lashes are.", 0.5),
                Amount("length", "Length", "How long the lashes are.", 0.4),
                Choice("style", "Style", "The kind of lashes, like the ones you can buy.", "natural",
                    ["natural", "wispy", "doll", "cat", "volume"], ["Natural", "Wispy", "Doll", "Cat eye", "Volume"]),
            ]),
            ("lowerLashes", "Lower lashes", "Lashes along the bottom lid.", FaceLookGroup.Makeup,
            [
                Colour("color", "Colour", "The colour of the lower lashes.", "#121010"),
                Strength("opacity", "Strength", "How dark the lower lashes are.", 0.45),
                Amount("length", "Length", "How long the lower lashes are.", 0.4),
            ]),
            ("brows", "Eyebrows", "Fuller, darker eyebrows.", FaceLookGroup.Makeup,
            [
                Colour("color", "Colour", "The colour of the eyebrows.", "#4B3A31"),
                Strength("opacity", "Strength", "How dark the eyebrows are.", 0.4),
                Amount("thickness", "Thickness", "How full the eyebrows are.", 0.5),
            ]),
        };

        var features = new FaceLookFeature[specs.Length];
        var fieldIndex = 0;
        for (var i = 0; i < specs.Length; i++)
        {
            var s = specs[i];
            features[i] = new FaceLookFeature(i, s.Key, s.Label, s.Help, s.Group, fieldIndex, s.Fields);
            fieldIndex += s.Fields.Length;
        }

        Features = features;
        FieldCount = fieldIndex;
    }

    public static FaceLookFeature? Feature(string key)
    {
        foreach (var feature in Features)
        {
            if (string.Equals(feature.Key, key, StringComparison.Ordinal))
            {
                return feature;
            }
        }

        return null;
    }

    public static IEnumerable<FaceLookFeature> In(FaceLookGroup group) => Features.Where(f => f.Group == group);

    public static FaceLookField? Field(string feature, string field) => Feature(feature)?.Field(field);

    /// <summary>The key of a group in the look file.</summary>
    public static string GroupKey(FaceLookGroup group) => group == FaceLookGroup.TouchUp ? "touchUp" : "makeup";

    private static FaceLookFeature.FieldSpec Amount(string key, string label, string help, double value) =>
        new(key, label, help, FaceLookFieldKind.Amount, value, 0, 1, string.Empty, s_noChoices, s_noChoices, false);

    private static FaceLookFeature.FieldSpec Strength(string key, string label, string help, double value) =>
        new(key, label, help, FaceLookFieldKind.Amount, value, 0, 1, string.Empty, s_noChoices, s_noChoices, true);

    private static FaceLookFeature.FieldSpec Signed(string key, string label, string help, double value) =>
        new(key, label, help, FaceLookFieldKind.Signed, value, -1, 1, string.Empty, s_noChoices, s_noChoices, true);

    private static FaceLookFeature.FieldSpec Colour(string key, string label, string help, string value) =>
        new(key, label, help, FaceLookFieldKind.Colour, 0, 0, 0, value, s_noChoices, s_noChoices, false);

    private static FaceLookFeature.FieldSpec Choice(string key, string label, string help, string value, string[] choices, string[] labels) =>
        new(key, label, help, FaceLookFieldKind.Choice, 0, 0, 0, value, choices, labels, false);
}
