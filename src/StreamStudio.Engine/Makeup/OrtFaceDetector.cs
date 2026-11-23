using Microsoft.ML.OnnxRuntime;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// Finds faces with MediaPipe's short-range face detector (BlazeFace): the picture is fitted into a 128 by 128 square,
/// the model proposes 896 boxes and six landmarks each, and overlapping proposals are merged.
/// </summary>
internal sealed class OrtFaceDetector : IFaceDetector
{
    private const int Size = 128;
    private const int Proposals = 896;
    private const int Values = 16;
    private const float MinScore = 0.5f;
    private const float MergeOverlap = 0.3f;

    private static readonly RunOptions s_run = new();
    private static readonly (float X, float Y)[] s_anchors = BuildAnchors();

    private readonly InferenceSession _session;
    private readonly string _inputName;
    private readonly string[] _outputNames;
    private readonly float[] _input = new float[3 * Size * Size];
    private readonly List<Proposal> _kept = new(64);

    public OrtFaceDetector(InferenceSession session)
    {
        _session = session;
        _inputName = session.InputNames[0];
        _outputNames = [.. session.OutputNames];
    }

    public IReadOnlyList<FaceDetection> Detect(TapImage image)
    {
        var factor = TapImage.FactorFor(Math.Max(image.Width, image.Height) / (float)Size);
        var level = image.Reduced(factor);
        var scale = Size / (float)Math.Max(level.Width, level.Height);
        var padX = (Size - level.Width * scale) * 0.5f;
        var padY = (Size - level.Height * scale) * 0.5f;
        var inverse = 1f / scale;
        FaceImageWarp.Sample(level, inverse, 0f, -padX * inverse, 0f, inverse, -padY * inverse, Size, _input, 1f / 127.5f, -1f);

        using var tensor = OrtValue.CreateTensorValueFromMemory(_input, [1, 3, Size, Size]);
        using var outputs = _session.Run(s_run, [_inputName], [tensor], _outputNames);
        ReadOnlySpan<float> first = outputs[0].GetTensorDataAsSpan<float>();
        ReadOnlySpan<float> second = outputs[1].GetTensorDataAsSpan<float>();
        // The two outputs come in either order, so go by how many numbers each has.
        var swapped = first.Length != Proposals * Values;
        var boxes = swapped ? second : first;
        var scores = swapped ? first : second;
        if (boxes.Length != Proposals * Values || scores.Length != Proposals)
            throw new InvalidOperationException("The face detector model isn't the one expected.");

        _kept.Clear();
        for (var i = 0; i < Proposals; i++)
        {
            var score = Sigmoid(scores[i]);
            if (score < MinScore)
                continue;
            var row = boxes.Slice(i * Values, Values);
            var (ax, ay) = s_anchors[i];
            var proposal = new Proposal
            {
                Score = score,
                X = row[0] / Size + ax,
                Y = row[1] / Size + ay,
                W = row[2] / Size,
                H = row[3] / Size,
            };
            for (var k = 0; k < 6; k++)
            {
                proposal.Keypoints[2 * k] = row[4 + 2 * k] / Size + ax;
                proposal.Keypoints[2 * k + 1] = row[5 + 2 * k] / Size + ay;
            }

            _kept.Add(proposal);
        }

        return Merge(_kept, scale, padX, padY, factor);
    }

    private static List<FaceDetection> Merge(List<Proposal> proposals, float scale, float padX, float padY, int factor)
    {
        proposals.Sort(static (a, b) => b.Score.CompareTo(a.Score));
        var found = new List<FaceDetection>(4);
        var taken = new bool[proposals.Count];
        // Back to level pixels, then to full picture pixels.
        var toPicture = factor / scale;
        Span<float> keypoints = stackalloc float[12];
        for (var i = 0; i < proposals.Count; i++)
        {
            if (taken[i])
                continue;
            var top = proposals[i];
            float total = 0f, x = 0f, y = 0f, w = 0f, h = 0f;
            keypoints.Clear();
            for (var j = i; j < proposals.Count; j++)
            {
                if (taken[j])
                    continue;
                var other = proposals[j];
                if (j != i && Overlap(top, other) <= MergeOverlap)
                    continue;
                taken[j] = true;
                var weight = other.Score;
                total += weight;
                x += other.X * weight;
                y += other.Y * weight;
                w += other.W * weight;
                h += other.H * weight;
                for (var k = 0; k < 12; k++)
                    keypoints[k] += other.Keypoints[k] * weight;
            }

            var centreX = (x / total * Size - padX) * toPicture;
            var centreY = (y / total * Size - padY) * toPicture;
            var halfW = w / total * Size * toPicture * 0.5f;
            var halfH = h / total * Size * toPicture * 0.5f;
            var points = new float[12];
            for (var k = 0; k < 6; k++)
            {
                points[2 * k] = (keypoints[2 * k] / total * Size - padX) * toPicture;
                points[2 * k + 1] = (keypoints[2 * k + 1] / total * Size - padY) * toPicture;
            }

            found.Add(new FaceDetection(top.Score, new FaceBox(centreX - halfW, centreY - halfH, centreX + halfW, centreY + halfH), points));
        }

        return found;
    }

    private static float Overlap(Proposal a, Proposal b) =>
        FaceBox.Overlap(
            new FaceBox(a.X - a.W / 2, a.Y - a.H / 2, a.X + a.W / 2, a.Y + a.H / 2),
            new FaceBox(b.X - b.W / 2, b.Y - b.H / 2, b.X + b.W / 2, b.Y + b.H / 2));

    private static float Sigmoid(float value) =>
        value >= 0f ? 1f / (1f + MathF.Exp(-value)) : MathF.Exp(value) / (1f + MathF.Exp(value));

    // Strides 8, 16, 16, 16: a 16 by 16 grid with two anchors per cell, then an 8 by 8 grid with six.
    private static (float X, float Y)[] BuildAnchors()
    {
        var anchors = new List<(float, float)>(Proposals);
        foreach (var (cells, repeats) in new[] { (16, 2), (8, 6) })
        {
            for (var y = 0; y < cells; y++)
            {
                for (var x = 0; x < cells; x++)
                {
                    for (var r = 0; r < repeats; r++)
                        anchors.Add(((x + 0.5f) / cells, (y + 0.5f) / cells));
                }
            }
        }

        return [.. anchors];
    }

    private sealed class Proposal
    {
        public float Score;
        public float X;
        public float Y;
        public float W;
        public float H;
        public readonly float[] Keypoints = new float[12];
    }
}
