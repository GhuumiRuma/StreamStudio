using System.Numerics;
using StreamStudio.Engine.Contracts.FaceLooks;
using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

public sealed class MaskNeedsTests
{
    private static FaceLook With(params string[] features)
    {
        var look = new FaceLook();
        foreach (var feature in features)
        {
            look.SetOn(feature, true);
        }

        return look;
    }

    [Fact]
    public void A_look_with_nothing_switched_on_needs_no_masks()
    {
        Assert.Equal(MaskPlanes.None, MaskNeeds.For(new FaceLook()));
    }

    [Fact]
    public void A_look_turned_right_down_needs_no_masks_whatever_is_on()
    {
        var look = With("lips", "smoothing");
        look.Intensity = 0d;

        Assert.Equal(MaskPlanes.None, MaskNeeds.For(look));
    }

    [Fact]
    public void Each_feature_draws_on_its_own_planes_and_the_planes_of_those_on_add_up()
    {
        Assert.Equal(MaskPlanes.Lips | MaskPlanes.LipLiner | MaskPlanes.LipGloss | MaskPlanes.LipFull, MaskNeeds.For(With("lips")));
        Assert.Equal(MaskPlanes.Lid | MaskPlanes.Crease | MaskPlanes.InnerCorner | MaskPlanes.OuterCorner, MaskNeeds.For(With("eyeshadow")));
        Assert.Equal(MaskPlanes.EyeWhites | MaskPlanes.EyeZone, MaskNeeds.For(With("eyes")));
        Assert.Equal(MaskPlanes.Skin, MaskNeeds.For(With("smoothing", "tone", "glow", "shine", "warmth", "foundation")));
        Assert.Equal(MaskPlanes.Skin | MaskPlanes.Teeth | MaskPlanes.Brows, MaskNeeds.For(With("tone", "teeth", "brows")));
    }

    [Fact]
    public void Every_feature_has_planes_and_every_plane_has_a_feature_that_wants_it()
    {
        var wanted = MaskPlanes.None;
        foreach (var feature in FaceLookSchema.Features)
        {
            var planes = MaskNeeds.For(feature.Key);
            Assert.True(planes != MaskPlanes.None, $"{feature.Key} draws on no planes, so it could never show");
            wanted |= planes;
        }

        Assert.Equal(MaskPlanes.All, wanted);
        Assert.Equal(MaskNeeds.Count, BitOperations.PopCount((uint)MaskPlanes.All));
    }

    [Fact]
    public void The_skin_is_drawn_first_for_anything_that_is_cut_to_it_and_for_anything_that_reads_its_colour()
    {
        Assert.True(MaskNeeds.NeedsSkin(MaskPlanes.Blush));
        Assert.True(MaskNeeds.NeedsSkin(MaskPlanes.Contour | MaskPlanes.Lips));
        Assert.True(MaskNeeds.NeedsSkin(MaskPlanes.Highlight));
        Assert.True(MaskNeeds.NeedsSkin(MaskPlanes.UnderEye));
        Assert.False(MaskNeeds.NeedsSkin(MaskPlanes.Lips | MaskPlanes.Brows | MaskPlanes.Lid));
        Assert.False(MaskNeeds.NeedsSkin(MaskPlanes.None));

        Assert.True(MaskNeeds.NeedsSkinColour(MaskPlanes.Skin));
        Assert.True(MaskNeeds.NeedsSkinColour(MaskPlanes.UnderEye));
        Assert.True(MaskNeeds.NeedsSkinColour(MaskPlanes.Blush));
        Assert.True(MaskNeeds.NeedsSkinColour(MaskPlanes.Contour | MaskPlanes.Lips));
        Assert.True(MaskNeeds.NeedsSkinColour(MaskPlanes.Highlight));
        Assert.False(MaskNeeds.NeedsSkinColour(MaskPlanes.Lips | MaskPlanes.Brows | MaskPlanes.Lid));
        Assert.False(MaskNeeds.NeedsSkinColour(MaskPlanes.EyeWhites | MaskPlanes.EyeZone | MaskPlanes.Teeth));
        Assert.False(MaskNeeds.NeedsSkinColour(MaskPlanes.None));
    }

    [Fact]
    public void The_shape_comes_from_the_settings_that_change_it()
    {
        var look = new FaceLook();
        look.SetNumber("blush", "size", 0.11d);
        look.SetNumber("blush", "lift", 0.22d);
        look.SetNumber("eyeshadow", "spread", 0.33d);
        look.SetNumber("eyeliner", "thickness", 0.44d);
        look.SetNumber("eyeliner", "wing", 0.55d);
        look.SetNumber("eyeliner", "wingAngle", 0.45d);
        look.SetNumber("lashes", "length", 0.66d);
        look.SetNumber("brows", "thickness", 0.77d);
        look.SetNumber("highlight", "softness", 0.88d);

        var shape = FaceShape.From(look);

        Assert.Equal(0.11f, shape.BlushSize, 0.0001f);
        Assert.Equal(0.22f, shape.BlushLift, 0.0001f);
        Assert.Equal(0.33f, shape.ShadowSpread, 0.0001f);
        Assert.Equal(0.44f, shape.LinerThickness, 0.0001f);
        Assert.Equal(0.55f, shape.LinerWing, 0.0001f);
        Assert.Equal(0.45f, shape.LinerWingAngle, 0.0001f);
        Assert.Equal(0.66f, shape.LashLength, 0.0001f);
        Assert.Equal(0.77f, shape.BrowThickness, 0.0001f);
        Assert.Equal(0.88f, shape.HighlightSoftness, 0.0001f);
    }
}
