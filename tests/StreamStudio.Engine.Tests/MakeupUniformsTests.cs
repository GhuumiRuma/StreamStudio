using StreamStudio.Engine.Contracts.FaceLooks;
using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

/// <summary>How a look is packed for the makeup effect: every setting in its own place, scaled and switched correctly.</summary>
public sealed class MakeupUniformsTests
{
    private static IEnumerable<FaceLookField> Fields() => FaceLookSchema.Features.SelectMany(f => f.Fields);

    [Fact]
    public void Every_setting_has_a_place_of_its_own_inside_the_array()
    {
        var places = new HashSet<(int, int)>();
        foreach (var field in Fields())
        {
            var (register, component) = MakeupUniforms.SlotOf(field);
            Assert.InRange(register, 0, MakeupUniforms.Registers - 1);
            Assert.InRange(component, 0, 3);
            Assert.True(places.Add((register, field.Kind == FaceLookFieldKind.Colour ? -1 : component)), $"{field.Key} shares a place.");
        }

        Assert.Equal(MakeupUniforms.Registers * 4, MakeupUniforms.Floats);
    }

    [Fact]
    public void A_colour_never_shares_a_register_with_anything_else()
    {
        var colours = Fields().Where(f => f.Kind == FaceLookFieldKind.Colour).Select(f => MakeupUniforms.SlotOf(f).Register).ToList();
        var others = Fields().Where(f => f.Kind != FaceLookFieldKind.Colour).Select(f => MakeupUniforms.SlotOf(f).Register).ToHashSet();
        Assert.Equal(colours.Count, colours.Distinct().Count());
        Assert.DoesNotContain(colours, others.Contains);
    }

    [Fact]
    public void Pack_scales_strengths_by_the_master_strength_and_leaves_the_rest_alone()
    {
        var look = new FaceLook { Intensity = 0.5 };
        look.SetOn("lips", true);
        look.SetOn("blush", true);
        look.SetNumber("lips", "opacity", 0.8);
        look.SetNumber("blush", "size", 0.7);
        var packed = new float[MakeupUniforms.Floats];

        MakeupUniforms.Pack(look, packed);

        Assert.Equal(0.4f, Value(packed, "lips", "opacity"), 3);
        Assert.Equal(0.7f, Value(packed, "blush", "size"), 3);
    }

    [Fact]
    public void Pack_zeroes_every_number_of_a_setting_that_is_switched_off()
    {
        var look = new FaceLook();
        look.SetOn("lips", true);
        var packed = new float[MakeupUniforms.Floats];

        MakeupUniforms.Pack(look, packed);

        Assert.True(Value(packed, "lips", "opacity") > 0);
        Assert.Equal(0f, Value(packed, "eyeshadow", "opacity"));
        Assert.Equal(0f, Value(packed, "eyeshadow", "shimmer"));
        Assert.Equal(0f, Value(packed, "smoothing", "amount"));
    }

    [Fact]
    public void Pack_writes_a_colour_as_zero_to_one_red_green_blue()
    {
        var look = new FaceLook();
        look.SetOn("lips", true);
        Assert.True(look.SetText("lips", "color", "#FF8000"));
        var packed = new float[MakeupUniforms.Floats];

        MakeupUniforms.Pack(look, packed);

        var (register, _) = MakeupUniforms.SlotOf(Field("lips", "color"));
        Assert.Equal(1f, packed[register * 4], 3);
        Assert.Equal(128 / 255f, packed[register * 4 + 1], 3);
        Assert.Equal(0f, packed[register * 4 + 2], 3);
    }

    [Fact]
    public void Pack_writes_a_finish_as_its_place_in_the_list_and_matte_when_the_lips_are_off()
    {
        var packed = new float[MakeupUniforms.Floats];
        var look = new FaceLook();
        look.SetOn("lips", true);
        Assert.True(look.SetText("lips", "finish", "gloss"));
        MakeupUniforms.Pack(look, packed);
        Assert.Equal(2f, Value(packed, "lips", "finish"));

        look.SetOn("lips", false);
        MakeupUniforms.Pack(look, packed);
        Assert.Equal(0f, Value(packed, "lips", "finish"));
    }

    [Fact]
    public void Pack_refuses_an_array_of_the_wrong_size()
    {
        Assert.Throws<ArgumentException>(() => MakeupUniforms.Pack(new FaceLook(), new float[MakeupUniforms.Floats - 1]));
    }

    [Fact]
    public void Defines_name_every_setting_once()
    {
        var text = MakeupUniforms.Defines();
        Assert.StartsWith($"#define LOOK_REGISTERS {MakeupUniforms.Registers}", text, StringComparison.Ordinal);
        foreach (var field in Fields())
        {
            Assert.Equal(1, Count(text, $"#define {MakeupUniforms.NameOf(field)} "));
        }
    }

    private static float Value(float[] packed, string feature, string field)
    {
        var (register, component) = MakeupUniforms.SlotOf(Field(feature, field));
        return packed[register * 4 + component];
    }

    private static FaceLookField Field(string feature, string field) =>
        FaceLookSchema.Field(feature, field) ?? throw new InvalidOperationException($"There is no {feature}.{field}.");

    private static int Count(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
