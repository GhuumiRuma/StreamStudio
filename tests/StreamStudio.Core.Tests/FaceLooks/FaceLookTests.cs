using System.Text.Json;
using StreamStudio.Engine.Contracts.FaceLooks;

namespace StreamStudio.Core.Tests.FaceLooks;

/// <summary>
/// The makeup and touch-up look file. ReelForge reads and writes the same JSON, so the shape pinned here is a
/// promise to the other app: change it and a look saved in one stops opening in the other.
/// </summary>
public sealed class FaceLookTests
{
    // group.feature: its keys in the shared file, "on" first.
    private static readonly string[] s_contract =
    [
        "touchUp.smoothing: amount texture",
        "touchUp.tone: amount",
        "touchUp.glow: amount",
        "touchUp.shine: amount",
        "touchUp.underEyes: brighten smooth",
        "touchUp.eyes: brighten sharpen",
        "touchUp.teeth: whiten",
        "touchUp.warmth: amount",
        "makeup.foundation: color coverage",
        "makeup.blush: color opacity size lift",
        "makeup.contour: color opacity",
        "makeup.highlight: color opacity softness",
        "makeup.browSides: color opacity",
        "makeup.lips: color opacity finish gloss liner linerColor fullness",
        "makeup.eyeshadow: color color2 opacity shimmer spread innerColor innerAmount cornerColor cornerAmount",
        "makeup.eyeliner: color opacity thickness wing wingAngle",
        "makeup.waterline: color opacity length",
        "makeup.lashes: color opacity length style",
        "makeup.lowerLashes: color opacity length",
        "makeup.brows: color opacity thickness",
    ];

    [Fact]
    public void A_new_look_does_nothing_and_every_setting_has_its_default()
    {
        var look = new FaceLook();

        Assert.True(look.IsNeutral);
        Assert.Equal(1, look.Intensity);
        Assert.Equal(FaceLookWho.Everyone, look.Who);
        Assert.Equal(string.Empty, look.Name);
        Assert.All(FaceLookSchema.Features, feature => Assert.False(look.IsOn(feature)));
        Assert.Equal(0.4, look.Number("smoothing", "amount"));
        Assert.Equal(0.5, look.Number("smoothing", "texture"));
        Assert.Equal(0, look.Number("warmth", "amount"));
        Assert.Equal("#C4475D", look.Text("lips", "color"));
        Assert.Equal("satin", look.Text("lips", "finish"));
        Assert.Equal("#D8B89C", look.Text("eyeshadow", "color2"));
    }

    [Fact]
    public void The_file_has_exactly_the_shared_shape()
    {
        using var document = JsonDocument.Parse(FullLook().ToJson());
        var root = document.RootElement;

        Assert.Equal(["kind", "version", "name", "intensity", "who", "touchUp", "makeup"], root.EnumerateObject().Select(p => p.Name));
        Assert.Equal("face-look", root.GetProperty("kind").GetString());
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.Equal("Mine", root.GetProperty("name").GetString());
        Assert.Equal(1, root.GetProperty("intensity").GetDouble());
        Assert.Equal("everyone", root.GetProperty("who").GetString());

        var actual = new List<string>();
        foreach (var group in new[] { "touchUp", "makeup" })
        {
            foreach (var feature in root.GetProperty(group).EnumerateObject())
            {
                Assert.False(feature.Value.GetProperty("on").GetBoolean());
                actual.Add($"{group}.{feature.Name}: {string.Join(' ', feature.Value.EnumerateObject().Skip(1).Select(p => p.Name))}");
                Assert.Equal("on", feature.Value.EnumerateObject().First().Name);
            }
        }

        Assert.Equal(s_contract, actual);

        var lips = root.GetProperty("makeup").GetProperty("lips");
        Assert.Equal("#C4475D", lips.GetProperty("color").GetString());
        Assert.Equal(0.55, lips.GetProperty("opacity").GetDouble());
        Assert.Equal("satin", lips.GetProperty("finish").GetString());
        Assert.Equal(0.3, lips.GetProperty("gloss").GetDouble());
        Assert.Equal(0, lips.GetProperty("liner").GetDouble());
        Assert.Equal(0.4, root.GetProperty("touchUp").GetProperty("smoothing").GetProperty("amount").GetDouble());
    }

    [Fact]
    public void Numbers_stay_inside_their_range()
    {
        var look = new FaceLook();

        look.SetNumber("smoothing", "amount", 5);
        Assert.Equal(1, look.Number("smoothing", "amount"));
        look.SetNumber("smoothing", "amount", -3);
        Assert.Equal(0, look.Number("smoothing", "amount"));
        look.SetNumber("warmth", "amount", -5);
        Assert.Equal(-1, look.Number("warmth", "amount"));
        look.SetNumber("warmth", "amount", 0.25);
        Assert.Equal(0.25, look.Number("warmth", "amount"));
        look.SetNumber("tone", "amount", double.NaN);
        Assert.Equal(0.3, look.Number("tone", "amount"));
        look.SetNumber("tone", "amount", double.PositiveInfinity);
        Assert.Equal(1, look.Number("tone", "amount"));
        look.SetNumber("tone", "amount", double.NegativeInfinity);
        Assert.Equal(0, look.Number("tone", "amount"));

        look.Intensity = 9;
        Assert.Equal(1, look.Intensity);
        look.Intensity = -1;
        Assert.Equal(0, look.Intensity);
        look.Intensity = double.NaN;
        Assert.Equal(1, look.Intensity);
    }

    [Fact]
    public void Numbers_are_kept_to_four_decimals_a_half_going_up_like_ReelForge()
    {
        var look = new FaceLook();

        look.SetNumber("tone", "amount", 0.1 + 0.2);
        Assert.Equal(0.3, look.Number("tone", "amount"));
        look.SetNumber("tone", "amount", 0.123456);
        Assert.Equal(0.1235, look.Number("tone", "amount"));
        look.SetNumber("tone", "amount", 0.12344);
        Assert.Equal(0.1234, look.Number("tone", "amount"));
        look.SetNumber("warmth", "amount", -0.00015);
        Assert.Equal(-0.0001, look.Number("warmth", "amount"));
        look.SetNumber("warmth", "amount", -0.00005);
        Assert.Equal(0, look.Number("warmth", "amount"));
        Assert.False(double.IsNegative(look.Number("warmth", "amount")));
        look.Intensity = 0.66666;
        Assert.Equal(0.6667, look.Intensity);

        Assert.True(FaceLook.TryParse("""{"kind":"face-look","intensity":0.123456,"touchUp":{"glow":{"amount":0.33333}}}""", out var read));
        Assert.Equal(0.1235, read.Intensity);
        Assert.Equal(0.3333, read.Number("glow", "amount"));
        Assert.Contains("\"intensity\":0.1235", read.ToJson());
    }

    [Fact]
    public void Colours_and_choices_are_checked_and_a_bad_one_changes_nothing()
    {
        var look = new FaceLook();

        Assert.True(look.SetText("lips", "color", " #b5122e "));
        Assert.Equal("#B5122E", look.Text("lips", "color"));
        Assert.True(look.SetText("lips", "color", "#a2f"));
        Assert.Equal("#AA22FF", look.Text("lips", "color"));
        Assert.False(look.SetText("lips", "color", "red"));
        Assert.False(look.SetText("lips", "color", "#12345"));
        Assert.False(look.SetText("lips", "color", "#1234"));
        Assert.False(look.SetText("lips", "color", "#GGGGGG"));
        Assert.False(look.SetText("lips", "color", "B5122E"));
        Assert.False(look.SetText("lips", "color", null));
        Assert.Equal("#AA22FF", look.Text("lips", "color"));

        // A choice has to be written exactly, as ReelForge reads it.
        Assert.True(look.SetText("lips", "finish", "gloss"));
        Assert.Equal("gloss", look.Text("lips", "finish"));
        Assert.False(look.SetText("lips", "finish", "GLOSS"));
        Assert.False(look.SetText("lips", "finish", " gloss "));
        Assert.False(look.SetText("lips", "finish", "shiny"));
        Assert.Equal("gloss", look.Text("lips", "finish"));

        Assert.Throws<ArgumentException>(() => look.SetNumber(FaceLookSchema.Field("lips", "color")!, 1));
        Assert.Throws<ArgumentException>(() => look.IsOn("nonsense"));
        Assert.Throws<ArgumentException>(() => look.Number("lips", "nonsense"));
    }

    [Fact]
    public void Names_are_cleaned_and_kept_short_the_way_ReelForge_does_it()
    {
        Assert.Equal("Hi there", new FaceLook { Name = "  Hi\u0000 there\r\n" }.Name);
        Assert.Equal(string.Empty, new FaceLook { Name = "   " }.Name);
        Assert.Equal(new string('a', FaceLook.MaxNameLength), new FaceLook { Name = new string('a', FaceLook.MaxNameLength) }.Name);
        Assert.Equal(new string('a', FaceLook.MaxNameLength), new FaceLook { Name = new string('a', 80) }.Name);

        // A control character is a gap, not nothing, and any run of gaps is one space.
        Assert.Equal("Hi there", new FaceLook { Name = "Hi\u0000there" }.Name);
        Assert.Equal("a b c", new FaceLook { Name = "a \t\u00a0  b\u2003\u3000c" }.Name);
        Assert.Equal("x", new FaceLook { Name = "\ufeff x \u2028" }.Name);
        Assert.Equal("a b", new FaceLook { Name = "a\u007fb" }.Name);

        // Cut short, the end is trimmed again.
        Assert.Equal(new string('a', FaceLook.MaxNameLength - 1), new FaceLook { Name = new string('a', FaceLook.MaxNameLength - 1) + " bbb" }.Name);

        // A two-part character that would be cut in half goes whole.
        var emoji = new FaceLook { Name = new string('a', FaceLook.MaxNameLength - 1) + "\U0001F600" }.Name;
        Assert.Equal(new string('a', FaceLook.MaxNameLength - 1), emoji);
        Assert.Equal(new string('a', FaceLook.MaxNameLength - 2) + "\U0001F600", new FaceLook { Name = new string('a', FaceLook.MaxNameLength - 2) + "\U0001F600" }.Name);
    }

    [Fact]
    public void Half_an_emoji_on_its_own_can_never_make_reading_or_saving_throw()
    {
        var named = new FaceLook { Name = "a\ud800b" };

        Assert.Equal("a\ufffdb", named.Name);
        Assert.True(FaceLook.TryParse(named.ToJson(), out var back));
        Assert.Equal(named.Name, back.Name);

        Assert.True(FaceLook.ParseOrDefault("""{"kind":"face-look","name":"a\udc00b"}""").IsNeutral);
    }

    [Fact]
    public void Half_an_emoji_written_as_an_escape_is_left_out_like_any_other_value_that_cant_be_used()
    {
        // ReelForge keeps such a value but matches no colour or choice with it, so each setting stays as it was.
        var json = """
            {
              "kind": "face-look", "name": "a\ud800b", "who": "\ud83d",
              "makeup": {
                "lips": { "on": true, "color": "\udc00#B5122E", "finish": "gl\ud800oss", "opacity": 0.9 }
              }
            }
            """;

        Assert.True(FaceLook.TryParse(json, out var look));

        Assert.Equal(string.Empty, look.Name);
        Assert.Equal(FaceLookWho.Everyone, look.Who);
        Assert.True(look.IsOn("lips"));
        Assert.Equal(FaceLookSchema.Field("lips", "color")!.DefaultText, look.Text("lips", "color"));
        Assert.Equal("satin", look.Text("lips", "finish"));
        Assert.Equal(0.9, look.Number("lips", "opacity"));

        // The kind is the one thing it must read: a half in it is not "face-look".
        Assert.False(FaceLook.TryParse("""{"kind":"face-\ud800look"}""", out _));
    }

    [Theory]
    [InlineData(70)]
    [InlineData(5000)]
    [InlineData(30000)]
    public void Parts_of_a_file_nobody_reads_may_nest_as_deeply_as_the_file_has_room_for(int depth)
    {
        var json = """{"kind":"face-look","name":"Deep","unused":""" + new string('[', depth) + new string(']', depth) + "}";

        Assert.True(json.Length <= FaceLook.MaxJsonLength);
        Assert.True(FaceLook.TryParse(json, out var look));
        Assert.Equal("Deep", look.Name);
    }

    [Fact]
    public void The_master_strength_scales_strengths_and_nothing_else()
    {
        var look = new FaceLook { Intensity = 0.5 };
        look.SetOn("smoothing", true);
        look.SetOn("warmth", true);
        look.SetOn("lips", true);
        look.SetOn("eyeshadow", true);
        look.SetNumber("warmth", "amount", -0.6);
        look.SetNumber("lips", "liner", 0.4);

        Assert.Equal(0.2, look.Effective(FaceLookSchema.Field("smoothing", "amount")!), 9);
        Assert.Equal(0.5, look.Effective(FaceLookSchema.Field("smoothing", "texture")!), 9);
        Assert.Equal(-0.3, look.Effective(FaceLookSchema.Field("warmth", "amount")!), 9);
        Assert.Equal(0.275, look.Effective(FaceLookSchema.Field("lips", "opacity")!), 9);
        Assert.Equal(0.15, look.Effective(FaceLookSchema.Field("lips", "gloss")!), 9);
        Assert.Equal(0.2, look.Effective(FaceLookSchema.Field("lips", "liner")!), 9);
        Assert.Equal(0.15, look.Effective(FaceLookSchema.Field("eyeshadow", "shimmer")!), 9);
        Assert.Equal(0.5, look.Effective(FaceLookSchema.Field("eyeshadow", "spread")!), 9);

        // An effect that's off contributes nothing.
        Assert.Equal(0, look.Effective(FaceLookSchema.Field("tone", "amount")!));

        look.Intensity = 0;
        Assert.True(look.IsNeutral);
        Assert.Equal(0, look.Effective(FaceLookSchema.Field("smoothing", "amount")!));
        Assert.Equal(0, look.Effective(FaceLookSchema.Field("lips", "gloss")!));
    }

    [Fact]
    public void The_master_strength_leaves_alone_exactly_the_sizes_and_shapes_that_ReelForge_leaves_alone()
    {
        // The same rule in both apps, so a look shows the same in each.
        string[] unscaled =
        [
            "smoothing.texture", "blush.size", "blush.lift", "eyeshadow.spread",
            "eyeliner.thickness", "eyeliner.wing", "eyeliner.wingAngle", "lashes.length", "brows.thickness", "highlight.softness",
            "waterline.length", "lowerLashes.length",
        ];

        var plain = FaceLookSchema.Features
            .SelectMany(f => f.Fields)
            .Where(f => f.IsNumber && !f.ScalesWithIntensity)
            .Select(f => $"{f.Feature.Key}.{f.Key}");

        Assert.Equal(unscaled.Order(), plain.Order());
    }

    [Fact]
    public void A_look_survives_being_saved_and_read_back()
    {
        var look = FaceLookPresets.Create("Glam")!;
        look.Name = "Show night";
        look.Intensity = 0.65;
        look.Who = FaceLookWho.Main;
        look.SetText("lips", "color", "#aa2244");

        Assert.True(FaceLook.TryParse(look.ToJson(), out var again));
        Assert.True(look.SameSettingsAs(again));
        Assert.Equal("Show night", again.Name);
        Assert.Equal(FaceLookWho.Main, again.Who);
        Assert.Equal("#AA2244", again.Text("lips", "color"));
        Assert.True(FaceLook.TryParse(look.ToJson(indented: true), out var indented));
        Assert.True(look.SameSettingsAs(indented));

        var copy = look.Clone();
        copy.SetOn("tone", !copy.IsOn("tone"));
        Assert.False(look.SameSettingsAs(copy));
    }

    [Fact]
    public void Reading_takes_what_it_can_make_sense_of_and_defaults_the_rest()
    {
        var json = """
            {
              "kind": "face-look", "version": 7, "name": "Odd", "intensity": 4, "who": "MAIN", "extra": [1, 2],
              "touchUp": {
                "smoothing": { "on": true, "amount": -2, "texture": 9, "sparkle": 1 },
                "tone": { "on": "yes", "amount": "lots" },
                "teeth": { "amount": 0.9 },
                "mystery": { "on": true }
              },
              "makeup": {
                "lips": { "on": true, "color": "#abcdef", "opacity": 0.9, "finish": "GLOSS" },
                "blush": { "on": true, "color": "red", "lift": 0.8 },
                "brows": [1]
              }
            }
            """;

        Assert.True(FaceLook.TryParse(json, out var look));

        Assert.Equal("Odd", look.Name);
        Assert.Equal(1, look.Intensity);
        Assert.Equal(FaceLookWho.Everyone, look.Who);

        Assert.True(look.IsOn("smoothing"));
        Assert.Equal(0, look.Number("smoothing", "amount"));
        Assert.Equal(1, look.Number("smoothing", "texture"));

        // Things it can't make sense of keep their defaults.
        Assert.False(look.IsOn("tone"));
        Assert.Equal(0.3, look.Number("tone", "amount"));
        Assert.False(look.IsOn("teeth"));
        Assert.Equal(0.35, look.Number("teeth", "whiten"));
        Assert.False(look.IsOn("brows"));

        Assert.True(look.IsOn("lips"));
        Assert.Equal("#ABCDEF", look.Text("lips", "color"));
        Assert.Equal(0.9, look.Number("lips", "opacity"));
        Assert.Equal("satin", look.Text("lips", "finish"));
        Assert.Equal(0.3, look.Number("lips", "gloss"));

        Assert.True(look.IsOn("blush"));
        Assert.Equal("#EE8B8B", look.Text("blush", "color"));
        Assert.Equal(0.8, look.Number("blush", "lift"));
        Assert.Equal(0.5, look.Number("blush", "size"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"name":"No kind"}""")]
    [InlineData("""{"kind":"overlay","name":"Wrong kind"}""")]
    [InlineData("""{"kind":5}""")]
    [InlineData("""{"kind":"face-look",}""")]
    [InlineData("// from a friend\n{\"kind\":\"face-look\"}")]
    [InlineData("""{"kind":"face-look"} {}""")]
    public void Something_that_isnt_a_look_is_refused(string? json)
    {
        Assert.False(FaceLook.TryParse(json, out var look));
        Assert.Null(look);
    }

    [Fact]
    public void A_file_with_no_kind_is_taken_when_it_holds_look_settings_as_ReelForge_takes_it()
    {
        Assert.True(FaceLook.TryParse("""{"makeup":{"lips":{"on":true,"color":"#abc"}}}""", out var makeup));
        Assert.True(makeup.IsOn("lips"));
        Assert.Equal("#AABBCC", makeup.Text("lips", "color"));
        Assert.True(FaceLook.TryParse("""{"touchUp":{}}""", out _));
        Assert.True(FaceLook.TryParse("""{"kind":"face-look"}""", out var empty));
        Assert.True(empty.IsNeutral);

        Assert.False(FaceLook.TryParse("""{"touchUp":[1]}""", out _));
        Assert.False(FaceLook.TryParse("""{"touchUp":5,"name":"x"}""", out _));
        Assert.False(FaceLook.TryParse("""{"kind":"overlay","makeup":{}}""", out _));
        Assert.False(FaceLook.TryParse("""{"kind":null,"makeup":{}}""", out _));
    }

    [Fact]
    public void A_huge_file_is_refused_without_reading_it()
    {
        var json = "{\"kind\":\"face-look\",\"name\":\"" + new string('x', 70_000) + "\"}";

        Assert.False(FaceLook.TryParse(json, out _));
        Assert.True(FaceLook.ParseOrDefault(json).IsNeutral);
    }

    [Fact]
    public void Settings_the_app_wrote_itself_never_throw_when_read_back()
    {
        Assert.True(FaceLook.ParseOrDefault(null).IsNeutral);
        Assert.True(FaceLook.ParseOrDefault("{{{").IsNeutral);
        Assert.True(FaceLook.ParseOrDefault("""{"kind":"overlay"}""").IsNeutral);

        var look = FaceLook.ParseOrDefault("""{"makeup":{"lips":{"on":true}}}""");
        Assert.True(look.IsOn("lips"));
        Assert.False(look.IsNeutral);
    }

    // A look with a liner colour of its own, which is the only way every key of the file is written.
    private static FaceLook FullLook()
    {
        var look = new FaceLook { Name = "Mine" };
        look.SetText("lips", "linerColor", "#9E3347");
        return look;
    }

    [Fact]
    public void A_look_saved_before_the_liner_had_a_colour_still_draws_the_lipstick_at_70_percent()
    {
        const string Old = """{"kind":"face-look","version":1,"makeup":{"lips":{"on":true,"color":"#B5122E","opacity":0.85,"finish":"matte","gloss":0.3,"liner":0.4}}}""";
        var look = FaceLook.ParseOrDefault(Old);
        Assert.Equal("#7F0D20", look.Text("lips", "linerColor"));

        look.SetText("lips", "color", "#FF0000");
        Assert.Equal("#B30000", look.Text("lips", "linerColor"));
        Assert.DoesNotContain("linerColor", look.ToJson(), StringComparison.Ordinal);

        look.SetText("lips", "linerColor", "#112233");
        var saved = FaceLook.ParseOrDefault(look.ToJson());
        Assert.Equal("#112233", saved.Text("lips", "linerColor"));
        Assert.True(saved.SameSettingsAs(look));
        Assert.False(saved.SameSettingsAs(FaceLook.ParseOrDefault(Old)));
        Assert.Equal("#112233", saved.Clone().Text("lips", "linerColor"));
    }

    [Fact]
    public void Bold_lip_pins_the_liner_colour_it_always_had()
    {
        var look = FaceLookPresets.Create("Bold lip")!;
        Assert.Equal("#7F0D20", look.Text("lips", "linerColor"));
        Assert.Contains("\"linerColor\":\"#7F0D20\"", look.ToJson(), StringComparison.Ordinal);
    }

    [Fact]
    public void Every_preset_is_a_complete_look_with_its_own_name()
    {
        Assert.Equal(
            ["Natural", "Soft glow", "Fresh face", "Everyday", "Glam", "Bold lip", "Night out", "Matte & clean", "Studio"],
            FaceLookPresets.All.Select(p => p.Name));
        Assert.Equal(FaceLookPresets.All.Count, FaceLookPresets.All.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        foreach (var preset in FaceLookPresets.All)
        {
            Assert.Equal(preset.Name, preset.Look.Name);
            Assert.False(string.IsNullOrWhiteSpace(preset.Description));
            Assert.False(preset.Look.IsNeutral);
            Assert.Equal(1, preset.Look.Intensity);
            Assert.True(FaceLook.TryParse(preset.Look.ToJson(), out var again));
            Assert.True(preset.Look.SameSettingsAs(again));
        }

        // Asking for one gives a copy, so editing it can't change the preset.
        var natural = FaceLookPresets.Create("natural")!;
        natural.Intensity = 0.1;
        Assert.Equal(1, FaceLookPresets.Create("Natural")!.Intensity);
        Assert.Null(FaceLookPresets.Create("Nope"));
    }

    [Fact]
    public void The_presets_use_the_shared_figures()
    {
        var natural = FaceLookPresets.Create("Natural")!;
        Assert.Equal(["smoothing", "tone", "underEyes", "eyes", "blush", "lips"], FaceLookSchema.Features.Where(natural.IsOn).Select(f => f.Key));
        Assert.Equal(0.3, natural.Number("smoothing", "amount"));
        Assert.Equal(0.7, natural.Number("smoothing", "texture"));
        Assert.Equal(0.15, natural.Number("eyes", "sharpen"));
        Assert.Equal("#EFA09A", natural.Text("blush", "color"));
        Assert.Equal(0.2, natural.Number("blush", "opacity"));
        Assert.Equal("#C98A8A", natural.Text("lips", "color"));
        Assert.Equal("satin", natural.Text("lips", "finish"));

        var boldLip = FaceLookPresets.Create("Bold lip")!;
        Assert.Equal("matte", boldLip.Text("lips", "finish"));
        Assert.Equal(0.85, boldLip.Number("lips", "opacity"));
        Assert.Equal(0.4, boldLip.Number("lips", "liner"));
        Assert.False(boldLip.IsOn("blush"));

        var glam = FaceLookPresets.Create("Glam")!;
        Assert.All(FaceLookSchema.Features.Where(f => f.Key is not ("tone" or "glow" or "shine" or "teeth" or "warmth" or "smoothing" or "underEyes" or "eyes")), f => Assert.True(glam.IsOn(f)));
        Assert.Equal("#E5C3A5", glam.Text("eyeshadow", "color2"));
        Assert.Equal(0.6, glam.Number("eyeshadow", "spread"));
        Assert.Equal(0.5, glam.Number("lips", "gloss"));

        var nightOut = FaceLookPresets.Create("Night out")!;
        Assert.Equal("#120E12", nightOut.Text("eyeliner", "color"));
        Assert.Equal("#7A1F3D", nightOut.Text("lips", "color"));
    }

    [Fact]
    public void Every_setting_is_described_consistently()
    {
        Assert.Equal(8, FaceLookSchema.In(FaceLookGroup.TouchUp).Count());
        Assert.Equal(12, FaceLookSchema.In(FaceLookGroup.Makeup).Count());
        Assert.Equal(FaceLookSchema.FieldCount, FaceLookSchema.Features.SelectMany(f => f.Fields).Select(f => f.Index).Distinct().Count());
        Assert.Equal(Enumerable.Range(0, FaceLookSchema.FieldCount), FaceLookSchema.Features.SelectMany(f => f.Fields).Select(f => f.Index));
        Assert.Equal(FaceLookSchema.Features.Count, FaceLookSchema.Features.Select(f => f.Key).Distinct().Count());

        foreach (var field in FaceLookSchema.Features.SelectMany(f => f.Fields))
        {
            switch (field.Kind)
            {
                case FaceLookFieldKind.Colour:
                    Assert.True(FaceLook.TryParseColour(field.DefaultText, out _, out _, out _), field.Key);
                    break;
                case FaceLookFieldKind.Choice:
                    Assert.Contains(field.DefaultText, field.Choices);
                    Assert.Equal(field.Choices.Count, field.ChoiceLabels.Count);
                    break;
                default:
                    Assert.InRange(field.Default, field.Min, field.Max);
                    break;
            }
        }
    }

    [Fact]
    public void Every_word_the_screen_shows_is_plain()
    {
        var words = new List<string>();
        foreach (var feature in FaceLookSchema.Features)
        {
            words.Add(feature.Label);
            words.Add(feature.Help);
            foreach (var field in feature.Fields)
            {
                words.Add(field.Label);
                words.Add(field.Help);
                words.AddRange(field.ChoiceLabels);
            }
        }

        foreach (var preset in FaceLookPresets.All)
        {
            words.Add(preset.Name);
            words.Add(preset.Description);
        }

        string[] jargon = ["error", "exception", "http", "oauth", "token", "scope", "null", "json", "landmark", "mesh", "algorithm", "401"];
        Assert.All(words, line =>
        {
            Assert.False(string.IsNullOrWhiteSpace(line));
            Assert.All(jargon, word => Assert.DoesNotContain(word, line, StringComparison.OrdinalIgnoreCase));
        });
    }
}
