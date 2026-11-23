namespace StreamStudio.Engine.Makeup;

/// <summary>
/// Hands the latest look at the picture, and the mask pictures that go with it, from the face thread to the graphics
/// thread without either one waiting for the other or copying them.
/// </summary>
/// <remarks>
/// There are three sets of mask pictures, and each is held by exactly one of: the face thread, which draws into its own;
/// the graphics thread, which reads from its own; and this, which holds the newest finished set between the two. Handing
/// over is a swap of two references under a short lock, so nobody ever reads a set somebody else is drawing into.
/// </remarks>
internal sealed class FaceHandoff
{
    private readonly object _gate = new();
    private MaskAtlas _ready = new();
    private FaceFrame _frame = FaceFrame.Empty;
    private int _version;

    /// <summary>
    /// The face thread has finished a look and its mask pictures. Returns the set to draw the next one into, which is
    /// no longer anybody's.
    /// </summary>
    public MaskAtlas Publish(FaceFrame frame, MaskAtlas written)
    {
        lock (_gate)
        {
            var spare = _ready;
            _ready = written;
            _frame = frame;
            _version++;
            return spare;
        }
    }

    /// <summary>
    /// The graphics thread asks for the newest look. The frame is always the newest one. When there has been a new one
    /// since <paramref name="seen"/>, this also swaps <paramref name="reading"/> for the newest finished set of mask
    /// pictures (the one that goes with the frame) and says so; otherwise <paramref name="reading"/> is already it.
    /// </summary>
    public bool Take(ref int seen, ref MaskAtlas reading, out FaceFrame frame)
    {
        lock (_gate)
        {
            frame = _frame;
            if (_version == seen)
            {
                return false;
            }

            (reading, _ready) = (_ready, reading);
            seen = _version;
            return true;
        }
    }
}
