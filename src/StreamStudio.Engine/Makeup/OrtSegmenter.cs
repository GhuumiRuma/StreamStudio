using Microsoft.ML.OnnxRuntime;

namespace StreamStudio.Engine.Makeup;

/// <summary>Sorts every pixel of a small picture into what it shows: background, hair, skin, clothes or something else.</summary>
internal interface ISegmenter
{
    /// <summary>
    /// Reads <paramref name="input"/> (<see cref="OcclusionMap.ModelSize"/> squared pixels of red, green and blue from 0 to
    /// 1) and writes each pixel's <see cref="OcclusionMap.Classes"/> scores into <paramref name="logits"/>.
    /// </summary>
    void Run(float[] input, float[] logits);
}

/// <summary>MediaPipe's multi-class selfie segmenter, running on ONNX Runtime.</summary>
internal sealed class OrtSegmenter : ISegmenter
{
    private static readonly RunOptions s_run = new();

    private readonly InferenceSession _session;
    private readonly string _inputName;
    private readonly string[] _outputNames;

    public OrtSegmenter(InferenceSession session)
    {
        _session = session;
        _inputName = session.InputNames[0];
        _outputNames = [.. session.OutputNames];
    }

    public void Run(float[] input, float[] logits)
    {
        using var tensor = OrtValue.CreateTensorValueFromMemory(input, [1, OcclusionMap.ModelSize, OcclusionMap.ModelSize, 3]);
        using var outputs = _session.Run(s_run, [_inputName], [tensor], _outputNames);
        var answer = outputs[0].GetTensorDataAsSpan<float>();
        if (answer.Length != logits.Length)
            throw new InvalidOperationException("The segmentation model isn't the one expected.");
        answer.CopyTo(logits);
    }
}
