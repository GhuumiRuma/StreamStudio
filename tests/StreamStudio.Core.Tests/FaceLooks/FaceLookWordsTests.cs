using System.Reflection;
using StreamStudio.Core.FaceLooks;
using StreamStudio.Core.Presentation.FaceLooks;
using StreamStudio.Engine.Contracts.FaceLooks;

namespace StreamStudio.Core.Tests.FaceLooks;

/// <summary>Makeup and touch-up's words: plain, short and true. Every line on screen for this feature is checked here.</summary>
public sealed class FaceLookWordsTests
{
    private static readonly string[] s_jargon =
    [
        "error", "exception", "http", "oauth", "token", "scope", "401", "null", "json",
        "onnx", "landmark", "mesh", "shader", "gpu", "cpu", "algorithm", "neural",
    ];

    [Fact]
    public void Every_line_is_plain_words()
    {
        var words = AllWords().ToList();

        Assert.True(words.Count > 100, "Expected the schema, the presets and every fixed line to be checked.");
        Assert.All(words, line =>
        {
            Assert.False(string.IsNullOrWhiteSpace(line));
            Assert.Equal(line.Trim(), line);
            Assert.All(s_jargon, word => Assert.DoesNotContain(word, line, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain("://", line, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Only_the_own_OBS_note_names_OBS()
    {
        Assert.Contains("OBS", FaceLookWords.OwnObsNote, StringComparison.Ordinal);
        Assert.All(AllWords().Where(line => line != FaceLookWords.OwnObsNote), line =>
            Assert.DoesNotContain("OBS", line, StringComparison.Ordinal));
    }

    [Fact]
    public void Sliders_read_out_as_percentages_and_the_warmth_slider_says_which_way()
    {
        var amount = FaceLookSchema.Field("smoothing", "amount")!;
        var warmth = FaceLookSchema.Field("warmth", "amount")!;

        Assert.Equal("40%", FaceLookWords.FieldValue(amount, 0.4));
        Assert.Equal("0%", FaceLookWords.FieldValue(amount, double.NaN));
        Assert.Equal("100%", FaceLookWords.Percent(1));
        Assert.Equal("No change", FaceLookWords.FieldValue(warmth, 0));
        Assert.Equal("Cooler 30%", FaceLookWords.FieldValue(warmth, -0.3));
        Assert.Equal("Warmer 30%", FaceLookWords.FieldValue(warmth, 0.3));
    }

    [Fact]
    public void Tracking_settings_read_out_in_words()
    {
        Assert.Equal("20 times a second", FaceLookWords.RateText(20));
        Assert.Equal("4 times a second", FaceLookWords.RateText(0.1));
        Assert.Equal("30 times a second", FaceLookWords.RateText(9000));
        Assert.Equal("Quick to follow", FaceLookWords.SteadyText(0.1));
        Assert.Equal("Balanced", FaceLookWords.SteadyText(FaceLookFilter.DefaultSteadiness));
        Assert.Equal("Very steady", FaceLookWords.SteadyText(0.9));
    }

    [Fact]
    public void A_look_is_summed_up_in_a_line()
    {
        var natural = FaceLookPresets.Create("Natural")!;
        var two = new FaceLook();
        two.SetOn("lips", true);
        two.SetOn("blush", true);
        var off = FaceLookPresets.Create("Glam")!;
        off.Intensity = 0;

        Assert.Equal("Nothing is switched on yet.", FaceLookWords.Summary(new FaceLook()));
        Assert.Equal("Blush, Lipstick", FaceLookWords.Summary(two));
        Assert.Equal("Smooth skin, Even out skin tone, Under eyes and 3 more", FaceLookWords.Summary(natural));
        Assert.Equal("Everything is turned all the way down, so nothing shows.", FaceLookWords.Summary(off));
    }

    [Fact]
    public void Messages_about_saved_looks_use_the_looks_name()
    {
        Assert.Equal("Just the main face", FaceLookWords.WhoName(FaceLookWho.Main));
        Assert.Equal("Everyone in the picture", FaceLookWords.WhoName(FaceLookWho.Everyone));
        Assert.Equal("You have 100 looks saved. Delete one to save another.", FaceLookWords.LibraryFull(100));
        Assert.Equal("This replaces your look “Glam”.", FaceLookWords.WillReplace("Glam"));
        Assert.Equal("Saved “Glam” to My looks.", FaceLookWords.Saved("Glam"));
        Assert.Equal("Deleted “Glam” from My looks.", FaceLookWords.Deleted("Glam"));
    }

    // Every fixed line, the lines made from a name or a number, and the schema's and presets' own words.
    private static IEnumerable<string> AllWords()
    {
        foreach (var field in typeof(FaceLookWords).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.IsLiteral && field.FieldType == typeof(string)) yield return (string)field.GetRawConstantValue()!;
        }

        foreach (var who in Enum.GetValues<FaceLookWho>())
        {
            yield return FaceLookWords.WhoName(who);
            yield return FaceLookWords.WhoHint(who);
        }

        yield return FaceLookWords.LibraryFull(100);
        yield return FaceLookWords.WillReplace("Glam");
        yield return FaceLookWords.Saved("Glam");
        yield return FaceLookWords.Renamed("Glam");
        yield return FaceLookWords.Deleted("Glam");
        yield return FaceLookWords.Opened("Glam");
        yield return FaceLookWords.Exported("Glam");
        yield return FaceLookWords.Used("Glam");
        yield return FaceLookWords.RateText(FaceLookFilter.DefaultRate);
        foreach (var steady in new[] { 0, 0.5, 1 }) yield return FaceLookWords.SteadyText(steady);
        yield return FaceLookWords.Summary(new FaceLook());

        foreach (var preset in FaceLookPresets.All)
        {
            yield return preset.Name;
            yield return preset.Description;
            yield return FaceLookWords.Summary(preset.Look);
        }

        foreach (var feature in FaceLookSchema.Features)
        {
            yield return feature.Label;
            yield return feature.Help;
            foreach (var field in feature.Fields)
            {
                yield return field.Label;
                yield return field.Help;
                foreach (var choice in field.ChoiceLabels) yield return choice;
                if (field.Kind is FaceLookFieldKind.Amount or FaceLookFieldKind.Signed)
                {
                    foreach (var value in new[] { field.Min, field.Default, field.Max }) yield return FaceLookWords.FieldValue(field, value);
                }
            }
        }
    }
}
