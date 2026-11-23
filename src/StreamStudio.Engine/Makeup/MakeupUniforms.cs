using System.Globalization;
using System.Text;
using StreamStudio.Engine.Contracts.FaceLooks;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// How a <see cref="FaceLook"/> reaches the video effect: one array of <c>float4</c> registers, every colour in a
/// register of its own and the numbers packed four to a register. The effect reads them through generated names
/// such as <c>L_lips_opacity</c>, so a new setting in <see cref="FaceLookSchema"/> needs no change here.
/// </summary>
/// <remarks>
/// libobs uploads a uniform array as one block and refuses a block of the wrong size, so the array always holds
/// exactly <see cref="Registers"/> registers.
/// </remarks>
internal static class MakeupUniforms
{
    private static readonly (int Register, int Component)[] s_slots = new (int, int)[FaceLookSchema.FieldCount];

    static MakeupUniforms()
    {
        var register = 0;
        foreach (var feature in FaceLookSchema.Features)
        {
            foreach (var field in feature.Fields)
            {
                if (field.Kind == FaceLookFieldKind.Colour)
                {
                    s_slots[field.Index] = (register++, 0);
                }
            }
        }

        var component = 4;
        foreach (var feature in FaceLookSchema.Features)
        {
            foreach (var field in feature.Fields)
            {
                if (field.Kind == FaceLookFieldKind.Colour)
                {
                    continue;
                }

                if (component == 4)
                {
                    component = 0;
                    register++;
                }

                s_slots[field.Index] = (register - 1, component++);
            }
        }

        Registers = register;
    }

    /// <summary>How many <c>float4</c> registers the look array has.</summary>
    public static int Registers { get; }

    /// <summary>The number of floats in the look array.</summary>
    public static int Floats => Registers * 4;

    /// <summary>The register and component (0 to 3) a number is stored in, or the register of a colour.</summary>
    public static (int Register, int Component) SlotOf(FaceLookField field) => s_slots[field.Index];

    /// <summary>The name the effect uses for a setting.</summary>
    public static string NameOf(FaceLookField field) => $"L_{field.Feature.Key}_{field.Key}";

    /// <summary>
    /// Fills <paramref name="destination"/> (<see cref="Floats"/> long) with what the effect should draw for
    /// <paramref name="look"/>: strengths scaled by the master strength and zero for a setting that is switched off,
    /// colours as 0 to 1 red, green and blue, and a choice as its position in the list.
    /// </summary>
    public static void Pack(FaceLook look, Span<float> destination)
    {
        ArgumentNullException.ThrowIfNull(look);
        if (destination.Length != Floats)
        {
            throw new ArgumentException($"The look array holds {Floats} numbers, not {destination.Length}.", nameof(destination));
        }

        destination.Clear();
        foreach (var feature in FaceLookSchema.Features)
        {
            foreach (var field in feature.Fields)
            {
                var (register, component) = s_slots[field.Index];
                var at = register * 4 + component;
                switch (field.Kind)
                {
                    case FaceLookFieldKind.Colour:
                        if (FaceLook.TryParseColour(look.Text(field), out var red, out var green, out var blue))
                        {
                            destination[at] = red / 255f;
                            destination[at + 1] = green / 255f;
                            destination[at + 2] = blue / 255f;
                        }

                        destination[at + 3] = 1f;
                        break;
                    case FaceLookFieldKind.Choice:
                        destination[at] = look.IsOn(feature) ? FindChoice(field, look.Text(field)) : 0;
                        break;
                    default:
                        destination[at] = (float)look.Effective(field);
                        break;
                }
            }
        }
    }

    /// <summary>The <c>#define</c> lines that give every setting its name in the effect.</summary>
    public static string Defines()
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"#define LOOK_REGISTERS {Registers}\n");
        foreach (var feature in FaceLookSchema.Features)
        {
            foreach (var field in feature.Fields)
            {
                var (register, component) = s_slots[field.Index];
                var swizzle = field.Kind == FaceLookFieldKind.Colour ? "xyz" : "xyzw"[component].ToString();
                text.Append(CultureInfo.InvariantCulture, $"#define {NameOf(field)} look[{register}].{swizzle}\n");
            }
        }

        return text.ToString();
    }

    private static int FindChoice(FaceLookField field, string value)
    {
        for (var i = 0; i < field.Choices.Count; i++)
        {
            if (string.Equals(field.Choices[i], value, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return 0;
    }
}
