// Made once from the meshes of four public-domain portraits, lined up and averaged (see MeanFace.cs), so it is no one's face.
namespace StreamStudio.Engine.Tests;

internal static partial class MeanFace
{
    private const string Encoded =
        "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";
}
