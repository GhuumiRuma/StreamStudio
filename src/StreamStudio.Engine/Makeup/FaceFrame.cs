using System.Numerics;

namespace StreamStudio.Engine.Makeup;

/// <summary>One face the video effect works on, as the face thread found it.</summary>
/// <param name="Id">Which face it is: the same number from one look to the next while it stays in view.</param>
/// <param name="Slot">Which cell of the mask pictures holds the masks of the face.</param>
/// <param name="Cell">Where the face is, as the frame its masks are drawn in.</param>
/// <param name="Visible">How sure the tracking is that the face is there, from 0 to 1.</param>
/// <param name="Skin">The colour of the skin, from 0 to 1 each of red, green and blue.</param>
/// <param name="Luma">How light the skin is, from 0 to 1.</param>
/// <param name="Velocity">How fast the face is moving, in pixels of the small picture a second.</param>
/// <param name="Spin">How fast the head is tilting, in radians a second, positive when it tilts clockwise on screen.</param>
/// <param name="LastSeen">When a temporarily missing face was last seen, or null for a current observation.</param>
/// <param name="Anchor">
/// The middle of the steady parts of the face, in pixels of the small picture, or null to use the middle of the cell. How
/// far it moves from one look to the next is how far the face really moved, whereas the cell's own middle is pushed about
/// by the noisy points at its edge.
/// </param>
internal readonly record struct FaceEntry(int Id, int Slot, FaceCell Cell, float Visible, Vector3 Skin, float Luma, Vector2 Velocity, float Spin = 0f, double? LastSeen = null, Vector2? Anchor = null)
{
    /// <summary>Where the face is, for measuring how far it moved between two looks.</summary>
    public Vector2 Place => Anchor ?? new Vector2(Cell.CentreX, Cell.CentreY);
}

/// <summary>
/// One look at the picture, as the face thread hands it to the graphics thread: where the faces were, and which cell of
/// the mask pictures holds the masks of each. It never changes once it is made, so both threads can hold the same one.
/// </summary>
internal sealed class FaceFrame
{
    /// <summary>A look that found nothing.</summary>
    public static FaceFrame Empty { get; } = new(0, 0, 0, 0, 0, 1, MaskPlanes.None, []);

    public FaceFrame(
        double capturedAt,
        int sourceWidth,
        int sourceHeight,
        int tapWidth,
        int tapHeight,
        int atlasColumns,
        MaskPlanes planes,
        IReadOnlyList<FaceEntry> faces)
    {
        CapturedAt = capturedAt;
        SourceWidth = sourceWidth;
        SourceHeight = sourceHeight;
        TapWidth = tapWidth;
        TapHeight = tapHeight;
        AtlasColumns = atlasColumns;
        Planes = planes;
        Faces = faces;
    }

    /// <summary>When the picture was taken, in seconds on the clock the graphics thread keeps.</summary>
    public double CapturedAt { get; }

    /// <summary>The size of the whole picture the small one was made from. A frame made for another size is no use.</summary>
    public int SourceWidth { get; }

    public int SourceHeight { get; }

    /// <summary>The size of the small picture the faces were found in, which is also the size the cells are placed in.</summary>
    public int TapWidth { get; }

    public int TapHeight { get; }

    /// <summary>How many cells there are across the mask pictures.</summary>
    public int AtlasColumns { get; }

    /// <summary>The parts of a face the mask pictures hold, so the graphics thread can leave out the pictures nobody reads.</summary>
    public MaskPlanes Planes { get; }

    public IReadOnlyList<FaceEntry> Faces { get; }
}
