using Microsoft.ML.OnnxRuntime;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// Places MediaPipe's 478-point face mesh on a face with the Face Landmarker model: a square patch around the face,
/// turned so the eyes are level, is fitted into 256 by 256 and the model answers with every point and how sure it is.
/// </summary>
internal sealed class OrtFaceLandmarker : IFaceLandmarker
{
    private const int Size = 256;

    private static readonly RunOptions s_run = new();

    private readonly InferenceSession _session;
    private readonly string _inputName;
    private readonly string[] _outputNames;
    private readonly float[] _input = new float[3 * Size * Size];

    public OrtFaceLandmarker(InferenceSession session)
    {
        _session = session;
        _inputName = session.InputNames[0];
        _outputNames = [.. session.OutputNames];
    }

    public float Landmarks(TapImage image, FaceRoi roi, Span<float> landmarks)
    {
        if (landmarks.Length < FaceLandmarkLayout.Length)
            throw new ArgumentException("There isn't room for every point.", nameof(landmarks));

        // A big face is read from a shrunken copy of the picture so the patch isn't sampled too sparsely.
        var factor = TapImage.FactorFor(roi.Side / Size);
        var level = image.Reduced(factor);
        var shrink = 1f / factor;
        var centreX = roi.CentreX * shrink;
        var centreY = roi.CentreY * shrink;
        var side = roi.Side * shrink;
        var (sin, cos) = MathF.SinCos(roi.Roll);
        var step = side / Size;
        FaceImageWarp.Sample(
            level,
            step * cos, -step * sin, centreX - side * 0.5f * (cos - sin),
            step * sin, step * cos, centreY - side * 0.5f * (sin + cos),
            Size, _input, 1f / 255f, 0f);

        using var tensor = OrtValue.CreateTensorValueFromMemory(_input, [1, 3, Size, Size]);
        using var outputs = _session.Run(s_run, [_inputName], [tensor], _outputNames);
        ReadOnlySpan<float> first = outputs[0].GetTensorDataAsSpan<float>();
        ReadOnlySpan<float> second = outputs[1].GetTensorDataAsSpan<float>();
        var swapped = first.Length != FaceLandmarkLayout.Length;
        var points = swapped ? second : first;
        var score = swapped ? first : second;
        if (points.Length != FaceLandmarkLayout.Length || score.Length != 1)
            throw new InvalidOperationException("The face landmark model isn't the one expected.");

        // Back from the patch to picture pixels: the patch is the square turned by the roll, centred on the face.
        var depthScale = roi.Side / Size;
        for (var i = 0; i < FaceLandmarkLayout.Points; i++)
        {
            var u = points[i * 3] / Size - 0.5f;
            var v = points[i * 3 + 1] / Size - 0.5f;
            landmarks[i * 3] = roi.CentreX + roi.Side * (u * cos - v * sin);
            landmarks[i * 3 + 1] = roi.CentreY + roi.Side * (u * sin + v * cos);
            landmarks[i * 3 + 2] = points[i * 3 + 2] * depthScale;
        }

        var logit = score[0];
        return logit >= 0f ? 1f / (1f + MathF.Exp(-logit)) : MathF.Exp(logit) / (1f + MathF.Exp(logit));
    }
}
