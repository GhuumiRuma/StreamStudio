using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

public sealed class FaceTightnessTests
{
    private static float Weight(int point) => FaceTightness.PerValue[point * FaceLandmarkLayout.Stride];

    [Fact]
    public void Every_number_of_the_mesh_has_a_weight_and_the_eyes_have_the_most()
    {
        Assert.Equal(FaceLandmarkLayout.Length, FaceTightness.PerValue.Length);
        Assert.True(FaceTightness.Eyes > FaceTightness.Features);
        Assert.True(Math.Min(FaceTightness.Features, FaceTightness.Eyes) > 1f);
        Assert.True(FaceTightness.Rest < 1f);
    }

    [Fact]
    public void The_whole_of_each_eye_is_held_at_the_eye_weight_and_the_skin_and_brow_round_it_at_the_feature_weight()
    {
        foreach (var eye in FaceRegions.Eyes)
        {
            int[] inside = [.. eye.Opening, .. eye.UpperLid, .. eye.LowerLid, .. eye.Lid, .. eye.Crease, .. eye.IrisRing, eye.Outer, eye.Inner, eye.Iris];
            foreach (var point in inside)
                Assert.True(Weight(point) == FaceTightness.Eyes, $"point {point} is {Weight(point)}");

            int[] around = [.. eye.LowerShade, .. eye.UnderEyeEdge, .. eye.BrowUpper, .. eye.BrowLower];
            foreach (var point in around)
                Assert.True(Weight(point) == FaceTightness.Features, $"point {point} is {Weight(point)}");
        }
    }

    [Fact]
    public void The_lips_are_held_at_the_feature_weight_and_the_rest_of_the_face_a_little_stiller()
    {
        foreach (var point in FaceRegions.LipsOuter.ToArray().Concat(FaceRegions.LipsInner.ToArray()))
            Assert.True(Weight(point) == FaceTightness.Features, $"point {point} is {Weight(point)}");

        foreach (var point in new[] { FaceRegions.NoseTip, FaceRegions.NoseBridge, FaceRegions.Chin, FaceRegions.Forehead, FaceRegions.RightEdge, FaceRegions.LeftEdge })
            Assert.True(Weight(point) == FaceTightness.Rest, $"point {point} is {Weight(point)}");
    }

    [Fact]
    public void Depth_is_held_calmer_than_the_rest_for_every_point()
    {
        for (var point = 0; point < FaceLandmarkLayout.Points; point++)
            Assert.Equal(FaceTightness.Depth, FaceTightness.PerValue[point * FaceLandmarkLayout.Stride + 2]);
    }
}
