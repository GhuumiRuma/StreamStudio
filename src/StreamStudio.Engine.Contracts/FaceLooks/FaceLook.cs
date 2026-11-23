using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace StreamStudio.Engine.Contracts.FaceLooks;

public enum FaceLookWho
{
    /// <summary>Every face in the picture.</summary>
    Everyone,

    /// <summary>Only the largest face, kept steady while others come and go.</summary>
    Main,
}

/// <summary>
/// A makeup and touch-up look: which effects are on and how each one is set. It reads and writes the same JSON
/// file as ReelForge's editor (<c>kind</c> "face-look", <c>version</c> 1), so a look made in one app works in the
/// other. Unknown keys are ignored, missing keys take their defaults and every value is kept within its range.
/// </summary>
public sealed class FaceLook
{
    public const string KindName = "face-look";
    public const int CurrentVersion = 1;
    public const int MaxNameLength = 40;

    /// <summary>The most characters a look file may hold. Longer text isn't read.</summary>
    public const int MaxJsonLength = 64 * 1024;

    // Strict JSON, as JSON.parse reads it in ReelForge: a file one app opens, the other opens. JSON.parse has no limit
    // on how deeply an unused part may nest, so neither does this beyond the length of the text.
    private static readonly JsonDocumentOptions s_parseOptions = new() { MaxDepth = MaxJsonLength };

    private readonly bool[] _on = new bool[FaceLookSchema.Features.Count];
    private readonly double[] _numbers = new double[FaceLookSchema.FieldCount];
    private readonly string[] _texts = new string[FaceLookSchema.FieldCount];
    private static readonly FaceLookField s_linerColour = FaceLookSchema.Field("lips", "linerColor")!;
    private static readonly FaceLookField s_lipColour = FaceLookSchema.Field("lips", "color")!;
    private bool _linerColourSet;
    private string _name = string.Empty;
    private double _intensity = 1;

    /// <summary>A look with every effect off and every setting at its default.</summary>
    public FaceLook()
    {
        foreach (var feature in FaceLookSchema.Features)
        {
            foreach (var field in feature.Fields)
            {
                _numbers[field.Index] = field.Default;
                _texts[field.Index] = field.DefaultText;
            }
        }
    }

    public string Name
    {
        get => _name;
        set => _name = CleanName(value);
    }

    /// <summary>The master strength, 0 to 1. At 0 nothing shows. It is kept to four decimals, as ReelForge keeps it.</summary>
    public double Intensity
    {
        get => _intensity;
        set => _intensity = double.IsNaN(value) ? 1 : Round(Clamp(value, 0, 1));
    }

    public FaceLookWho Who { get; set; }

    /// <summary>True when the look would change nothing: no effect is on, or the master strength is 0.</summary>
    public bool IsNeutral => _intensity <= 0 || Array.IndexOf(_on, true) < 0;

    public bool IsOn(FaceLookFeature feature) => _on[feature.Index];

    public bool IsOn(string feature) => _on[RequireFeature(feature).Index];

    public void SetOn(FaceLookFeature feature, bool on) => _on[feature.Index] = on;

    public void SetOn(string feature, bool on) => _on[RequireFeature(feature).Index] = on;

    public double Number(FaceLookField field) => _numbers[field.Index];

    public double Number(string feature, string field) => _numbers[RequireField(feature, field).Index];

    /// <summary>
    /// Sets a number, keeping it within the field's range and to four decimals, as ReelForge does. Something that
    /// isn't a number takes the field's default.
    /// </summary>
    public void SetNumber(FaceLookField field, double value)
    {
        if (!field.IsNumber)
        {
            throw new ArgumentException($"{field.Feature.Key}.{field.Key} isn't a number.", nameof(field));
        }

        _numbers[field.Index] = double.IsNaN(value) ? field.Default : Round(Clamp(value, field.Min, field.Max));
    }

    public void SetNumber(string feature, string field, double value) => SetNumber(RequireField(feature, field), value);

    /// <summary>The value of a colour (<c>#RRGGBB</c>) or choice field.</summary>
    public string Text(FaceLookField field) => field.Index == s_linerColour.Index && !_linerColourSet ? FollowLipstick(_texts[s_lipColour.Index]) : _texts[field.Index];

    public string Text(string feature, string field) => Text(RequireField(feature, field));

    /// <summary>
    /// Sets a colour or choice. Returns false, leaving the old value, when it isn't a colour like <c>#C4475D</c>
    /// (or <c>#C47</c>) or exactly one of the field's choices.
    /// </summary>
    public bool SetText(FaceLookField field, string? value)
    {
        var clean = Normalise(field, value);
        if (clean is null)
        {
            return false;
        }

        _texts[field.Index] = clean;
        _linerColourSet |= field.Index == s_linerColour.Index;
        return true;
    }

    public bool SetText(string feature, string field, string? value) => SetText(RequireField(feature, field), value);

    /// <summary>
    /// What the effect should use for a number: zero while its effect is off, and strengths scaled by the master
    /// <see cref="Intensity"/>.
    /// </summary>
    public double Effective(FaceLookField field)
    {
        if (!field.IsNumber || !_on[field.Feature.Index])
        {
            return 0;
        }

        var value = _numbers[field.Index];
        return field.ScalesWithIntensity ? value * _intensity : value;
    }

    public FaceLook Clone()
    {
        var copy = new FaceLook();
        copy.CopyFrom(this);
        return copy;
    }

    public void CopyFrom(FaceLook other)
    {
        _name = other._name;
        _intensity = other._intensity;
        Who = other.Who;
        other._on.CopyTo(_on, 0);
        other._numbers.CopyTo(_numbers, 0);
        other._texts.CopyTo(_texts, 0);
        _linerColourSet = other._linerColourSet;
    }

    /// <summary>True when both looks do the same thing; their names don't matter.</summary>
    public bool SameSettingsAs(FaceLook other) =>
        _intensity == other._intensity
        && Who == other.Who
        && _on.AsSpan().SequenceEqual(other._on)
        && _numbers.AsSpan().SequenceEqual(other._numbers)
        && _linerColourSet == other._linerColourSet
        && _texts.AsSpan().SequenceEqual(other._texts);

    /// <summary>
    /// Reads a look from its JSON file. Returns false when the text isn't a look file: not JSON, too long, or
    /// not a <c>face-look</c> object. Like ReelForge, it also takes a file with no <c>kind</c> when it holds
    /// <c>touchUp</c> or <c>makeup</c> settings.
    /// </summary>
    public static bool TryParse(string? json, [NotNullWhen(true)] out FaceLook? look)
    {
        look = Parse(json, requireKind: true);
        return look is not null;
    }

    /// <summary>
    /// Reads a look leniently, for settings the app wrote itself: anything unreadable gives a look with every
    /// effect off. Never throws.
    /// </summary>
    public static FaceLook ParseOrDefault(string? json) => Parse(json, requireKind: false) ?? new FaceLook();

    public string ToJson(bool indented = false)
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = indented }))
        {
            Write(writer);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public void Write(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteString("kind", KindName);
        writer.WriteNumber("version", CurrentVersion);
        writer.WriteString("name", _name);
        writer.WriteNumber("intensity", Round(_intensity));
        writer.WriteString("who", Who == FaceLookWho.Main ? "main" : "everyone");
        foreach (var group in new[] { FaceLookGroup.TouchUp, FaceLookGroup.Makeup })
        {
            writer.WriteStartObject(FaceLookSchema.GroupKey(group));
            foreach (var feature in FaceLookSchema.In(group))
            {
                writer.WriteStartObject(feature.Key);
                writer.WriteBoolean("on", _on[feature.Index]);
                foreach (var field in feature.Fields)
                {
                    if (field.IsNumber)
                    {
                        writer.WriteNumber(field.Key, Round(_numbers[field.Index]));
                    }
                    else if (field.Index != s_linerColour.Index || _linerColourSet)
                    {
                        writer.WriteString(field.Key, _texts[field.Index]);
                    }
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    /// <summary>Reads <c>#RRGGBB</c> (any letter case) into its three channels.</summary>
    public static bool TryParseColour(string? text, out byte red, out byte green, out byte blue)
    {
        red = green = blue = 0;
        if (text is not { Length: 7 } || text[0] != '#')
        {
            return false;
        }

        return byte.TryParse(text.AsSpan(1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out red)
            && byte.TryParse(text.AsSpan(3, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out green)
            && byte.TryParse(text.AsSpan(5, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out blue);
    }

    /// <summary>
    /// A look saved before the lip liner had a colour of its own drew the liner as the lipstick at 70%, so a look with no
    /// liner colour still does (and stays that way when the lipstick changes) until one is picked.
    /// </summary>
    private static string FollowLipstick(string lipstick)
    {
        if (!TryParseColour(lipstick, out var red, out var green, out var blue))
        {
            return lipstick;
        }

        return string.Create(CultureInfo.InvariantCulture, $"#{(int)Math.Round(red * 0.7, MidpointRounding.AwayFromZero):X2}{(int)Math.Round(green * 0.7, MidpointRounding.AwayFromZero):X2}{(int)Math.Round(blue * 0.7, MidpointRounding.AwayFromZero):X2}");
    }

    private static FaceLook? Parse(string? json, bool requireKind)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxJsonLength)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json, s_parseOptions);
            var look = new FaceLook();
            return look.Read(document.RootElement, requireKind) ? look : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            // Text that isn't valid UTF-16 (a lone half of an emoji, say) is as unreadable as text that isn't JSON.
            return null;
        }
    }

    private bool Read(JsonElement root, bool requireKind)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (root.TryGetProperty("kind", out var kind))
        {
            if (ReadText(kind) != KindName)
            {
                return false;
            }
        }
        else if (requireKind && !HasGroup(root, "touchUp") && !HasGroup(root, "makeup"))
        {
            return false;
        }

        if (root.TryGetProperty("name", out var name) && ReadText(name) is { } text)
        {
            Name = text;
        }

        if (root.TryGetProperty("intensity", out var intensity) && intensity.ValueKind == JsonValueKind.Number && intensity.TryGetDouble(out var strength))
        {
            Intensity = strength;
        }

        if (root.TryGetProperty("who", out var who) && ReadText(who) is { } whoText)
        {
            Who = whoText == "main" ? FaceLookWho.Main : FaceLookWho.Everyone;
        }

        foreach (var group in new[] { FaceLookGroup.TouchUp, FaceLookGroup.Makeup })
        {
            if (!root.TryGetProperty(FaceLookSchema.GroupKey(group), out var groupElement) || groupElement.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (var feature in FaceLookSchema.In(group))
            {
                if (groupElement.TryGetProperty(feature.Key, out var featureElement) && featureElement.ValueKind == JsonValueKind.Object)
                {
                    ReadFeature(feature, featureElement);
                }
            }
        }

        return true;
    }

    private void ReadFeature(FaceLookFeature feature, JsonElement element)
    {
        if (element.TryGetProperty("on", out var on) && on.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            _on[feature.Index] = on.GetBoolean();
        }

        foreach (var field in feature.Fields)
        {
            if (!element.TryGetProperty(field.Key, out var value))
            {
                continue;
            }

            if (field.IsNumber)
            {
                if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number))
                {
                    SetNumber(field, number);
                }
            }
            else if (ReadText(value) is { } text)
            {
                SetText(field, text);
            }
        }
    }

    // The text of a JSON string, or null when it isn't one or can't be read as text. Half an emoji written out as an
    // escape (\ud83d) has no text form, and in ReelForge it matches no colour or choice either, so it says nothing.
    private static string? ReadText(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        try
        {
            return element.GetString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static string? Normalise(FaceLookField field, string? value)
    {
        if (value is null)
        {
            return null;
        }

        switch (field.Kind)
        {
            case FaceLookFieldKind.Colour:
                return NormaliseColour(value);
            case FaceLookFieldKind.Choice:
                // Exactly as written, the way ReelForge reads it: "Gloss" isn't "gloss".
                foreach (var choice in field.Choices)
                {
                    if (string.Equals(choice, value, StringComparison.Ordinal))
                    {
                        return choice;
                    }
                }

                return null;
            default:
                return null;
        }
    }

    /// <summary><c>#RRGGBB</c> in capitals from <c>#RRGGBB</c> or <c>#RGB</c> in any letter case, spaces around it allowed; null when it isn't a colour.</summary>
    public static string? NormaliseColour(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var start = 0;
        var end = text.Length;
        while (start < end && IsSpace(text[start]))
        {
            start++;
        }

        while (end > start && IsSpace(text[end - 1]))
        {
            end--;
        }

        var trimmed = text.AsSpan(start, end - start);
        if (trimmed is not { Length: 4 or 7 } || trimmed[0] != '#')
        {
            return null;
        }

        var digits = trimmed[1..];
        foreach (var digit in digits)
        {
            if (!char.IsAsciiHexDigit(digit))
            {
                return null;
            }
        }

        Span<char> full = stackalloc char[7];
        full[0] = '#';
        for (var i = 0; i < 6; i++)
        {
            var digit = digits.Length == 3 ? digits[i / 2] : digits[i];
            full[i + 1] = char.ToUpperInvariant(digit);
        }

        return new string(full);
    }

    /// <summary>
    /// A look's name as it is kept, by the same rules as ReelForge: control characters become spaces, runs of
    /// spaces become one, the ends are trimmed and at most <see cref="MaxNameLength"/> characters stay, never
    /// half an emoji. A name with nothing left stays empty.
    /// </summary>
    public static string CleanName(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(value.Length, MaxNameLength + 8));
        var gap = false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c <= '\u001f' || c == '\u007f' || IsSpace(c))
            {
                gap = builder.Length > 0;
                continue;
            }

            if (gap)
            {
                builder.Append(' ');
                gap = false;
            }

            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                builder.Append(c).Append(value[++i]);
            }
            else
            {
                // Half an emoji on its own can't be written to a file.
                builder.Append(char.IsSurrogate(c) ? '\uFFFD' : c);
            }
        }

        var clean = builder.ToString();
        if (clean.Length > MaxNameLength)
        {
            var length = char.IsHighSurrogate(clean[MaxNameLength - 1]) ? MaxNameLength - 1 : MaxNameLength;
            clean = clean[..length].TrimEnd(' ');
        }

        return clean;
    }

    // The spaces JavaScript's trim() and \s know (not the ones .NET adds), so text is tidied the same way in both apps.
    private static bool IsSpace(char c) =>
        c is (>= '\t' and <= '\r') or ' ' or '\u00a0' or '\u1680' or (>= '\u2000' and <= '\u200a') or '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000' or '\ufeff';

    private static bool HasGroup(JsonElement root, string key) =>
        root.TryGetProperty(key, out var group) && group.ValueKind == JsonValueKind.Object;

    private static FaceLookFeature RequireFeature(string key) =>
        FaceLookSchema.Feature(key) ?? throw new ArgumentException($"There's no look effect called '{key}'.", nameof(key));

    private static FaceLookField RequireField(string feature, string field) =>
        RequireFeature(feature).Field(field) ?? throw new ArgumentException($"'{feature}' has no setting called '{field}'.", nameof(field));

    private static double Clamp(double value, double min, double max) => double.IsNaN(value) ? min : Math.Min(max, Math.Max(min, value));

    // Four decimals, a half going up, like JavaScript's Math.round, so the same number is kept in both apps.
    private static double Round(double value)
    {
        var scaled = value * 10000;
        var floor = Math.Floor(scaled);
        var rounded = (scaled - floor >= 0.5 ? floor + 1 : floor) / 10000;
        return rounded == 0 ? 0 : rounded;
    }
}
