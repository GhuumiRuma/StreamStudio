namespace StreamStudio.Engine.Makeup;

/// <summary>
/// Which of the face mesh's 478 points make up each part of the face. The mesh is MediaPipe's: its "right" is the
/// person's right, which is the left side of the picture when they face the camera.
/// </summary>
internal static class FaceRegions
{
    public const int RightEyeOuter = 33;
    public const int RightEyeInner = 133;
    public const int LeftEyeInner = 362;
    public const int LeftEyeOuter = 263;

    /// <summary>The widest points of the face, at the ears.</summary>
    public const int RightEdge = 234;

    public const int LeftEdge = 454;

    public const int Forehead = 10;
    public const int Chin = 152;
    public const int NoseBridge = 168;
    public const int NoseTip = 1;
    public const int NoseBase = 2;
    public const int MouthRight = 61;
    public const int MouthLeft = 291;
    public const int UpperLipTop = 0;
    public const int LowerLipBottom = 17;
    public const int UpperLipMiddle = 13;
    public const int LowerLipMiddle = 14;

    /// <summary>The line round the whole face, clockwise on screen from the top of the forehead.</summary>
    public static ReadOnlySpan<int> Oval =>
        [10, 338, 297, 332, 284, 251, 389, 356, 454, 323, 361, 288, 397, 365, 379, 378, 400, 377, 152, 148, 176, 149, 150, 136, 172, 58, 132, 93, 234, 127, 162, 21, 54, 103, 67, 109];

    /// <summary>The jaw from the ear down to the chin on the person's right, which is the left of the picture.</summary>
    public static ReadOnlySpan<int> JawRight =>
        [234, 93, 132, 58, 172, 136, 150, 149, 176, 148, 152];

    /// <summary>The jaw from the ear down to the chin on the person's left, which is the right of the picture.</summary>
    public static ReadOnlySpan<int> JawLeft =>
        [454, 323, 361, 288, 397, 365, 379, 378, 400, 377, 152];

    /// <summary>The edge of the face from the ear up past the temple toward the hairline on the person's right.</summary>
    public static ReadOnlySpan<int> TempleEdgeRight =>
        [234, 127, 162, 21, 54, 103, 67];

    /// <summary>The edge of the face from the ear up past the temple toward the hairline on the person's left.</summary>
    public static ReadOnlySpan<int> TempleEdgeLeft =>
        [454, 356, 389, 251, 284, 332, 297];

    public static ReadOnlySpan<int> LipsOuter =>
        [61, 185, 40, 39, 37, 0, 267, 269, 270, 409, 291, 375, 321, 405, 314, 17, 84, 181, 91, 146];

    public static ReadOnlySpan<int> LipsInner =>
        [78, 191, 80, 81, 82, 13, 312, 311, 310, 415, 308, 324, 318, 402, 317, 14, 87, 178, 88, 95];

    public static EyeLandmarks RightEye { get; } = new(
        Outer: 33,
        Inner: 133,
        Opening: [33, 7, 163, 144, 145, 153, 154, 155, 133, 173, 157, 158, 159, 160, 161, 246],
        UpperLid: [33, 246, 161, 160, 159, 158, 157, 173, 133],
        LowerLid: [33, 7, 163, 144, 145, 153, 154, 155, 133],
        Lid: [33, 246, 161, 160, 159, 158, 157, 173, 133, 189, 221, 222, 223, 224, 225, 113],
        Crease: [113, 225, 224, 223, 222, 221, 189],
        LowerShade: [130, 25, 110, 24, 23, 22, 26, 112, 243],
        UnderEyeEdge: [143, 111, 117, 118, 119, 120, 121, 128, 245],
        Iris: 468,
        IrisRing: [469, 470, 471, 472],
        BrowUpper: [70, 63, 105, 66, 107],
        BrowLower: [46, 53, 52, 65, 55]);

    public static EyeLandmarks LeftEye { get; } = new(
        Outer: 263,
        Inner: 362,
        Opening: [263, 249, 390, 373, 374, 380, 381, 382, 362, 398, 384, 385, 386, 387, 388, 466],
        UpperLid: [263, 466, 388, 387, 386, 385, 384, 398, 362],
        LowerLid: [263, 249, 390, 373, 374, 380, 381, 382, 362],
        Lid: [263, 466, 388, 387, 386, 385, 384, 398, 362, 413, 441, 442, 443, 444, 445, 342],
        Crease: [342, 445, 444, 443, 442, 441, 413],
        LowerShade: [359, 255, 339, 254, 253, 252, 256, 341, 463],
        UnderEyeEdge: [372, 340, 346, 347, 348, 349, 350, 357, 465],
        Iris: 473,
        IrisRing: [474, 475, 476, 477],
        BrowUpper: [300, 293, 334, 296, 336],
        BrowLower: [276, 283, 282, 295, 285]);

    public static IReadOnlyList<EyeLandmarks> Eyes { get; } = [RightEye, LeftEye];
}

/// <summary>The points that outline one eye and the brow above it.</summary>
/// <param name="Outer">The corner nearest the ear.</param>
/// <param name="Inner">The corner nearest the nose.</param>
/// <param name="Opening">A loop round the part you can see through, outer corner along the bottom lid first.</param>
/// <param name="UpperLid">The lash line along the top lid, outer corner to inner corner.</param>
/// <param name="LowerLid">The line along the bottom lid, outer corner to inner corner.</param>
/// <param name="Lid">The band of lid between the lash line and the crease, as a loop.</param>
/// <param name="Crease">The line of the crease, outer to inner.</param>
/// <param name="LowerShade">A line a little below the bottom lid, outer to inner.</param>
/// <param name="UnderEyeEdge">A line further below the bottom lid, where the under-eye area ends.</param>
/// <param name="Iris">The middle of the coloured part.</param>
/// <param name="IrisRing">Four points round the edge of it.</param>
/// <param name="BrowUpper">The top edge of the brow, ear side first.</param>
/// <param name="BrowLower">The bottom edge of the brow, ear side first.</param>
internal sealed record EyeLandmarks(
    int Outer,
    int Inner,
    int[] Opening,
    int[] UpperLid,
    int[] LowerLid,
    int[] Lid,
    int[] Crease,
    int[] LowerShade,
    int[] UnderEyeEdge,
    int Iris,
    int[] IrisRing,
    int[] BrowUpper,
    int[] BrowLower);
