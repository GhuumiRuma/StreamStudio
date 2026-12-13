using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.ML.OnnxRuntime;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// The three models inside the engine: Google's MediaPipe face detector and face landmarker, as ONNX files from
/// yakhyo/mediapipe-face-mesh-onnx (Apache-2.0), and MediaPipe's multi-class selfie segmenter, which tells hands and
/// objects from the face. Each is checked against the file it was taken from before it is loaded.
/// </summary>
internal static class FaceModelFiles
{
    public const string Detector = "face_detection_short_range.onnx";
    public const string Landmarker = "face_landmarker_Nx3x256x256.onnx";
    public const string Segmenter = "selfie_multiclass_256x256.onnx";

    internal const string DetectorSha256 = "2f2689b040becf555706d2cb978d2f0e3296ea82413734fba9a856c66c5f2b17";
    internal const string LandmarkerSha256 = "111795f8703cdeb6d0c68a9f3cc966a0f23f8786bb00f4577a11f461fc4276ac";
    internal const string SegmenterSha256 = "35ec1ecd9ee7f85073c99c00020b7f6751b69506eeacf683bc8665f6117f85b0";

    /// <summary>The bytes of a model, or null if it isn't there or isn't the file it should be.</summary>
    public static byte[]? Read(string name, string sha256)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        if (stream is null)
            return null;
        using var memory = new MemoryStream(checked((int)stream.Length));
        stream.CopyTo(memory);
        var bytes = memory.ToArray();
        return Convert.ToHexStringLower(SHA256.HashData(bytes)) == sha256 ? bytes : null;
    }
}

/// <summary>
/// The loaded face models. They are shared by every makeup filter, because running a model is safe from several threads
/// and keeping a copy per filter would cost memory for nothing.
/// </summary>
internal sealed class FaceModels : IDisposable
{
    private static readonly Lazy<(FaceModels? Models, string? Problem)> s_shared = new(Create, LazyThreadSafetyMode.ExecutionAndPublication);

    private FaceModels(InferenceSession detector, InferenceSession landmarker, InferenceSession? segmenter)
    {
        Detector = detector;
        Landmarker = landmarker;
        Segmenter = segmenter;
    }

    public InferenceSession Detector { get; }
    public InferenceSession Landmarker { get; }

    /// <summary>Tells the face, hair and background from hands, clothes and objects. Null when it couldn't be loaded; faces are found without it.</summary>
    public InferenceSession? Segmenter { get; }

    /// <summary>The models every filter uses, loaded the first time they are needed. <paramref name="problem"/> says why not, if they can't be.</summary>
    public static FaceModels? GetShared(out string? problem)
    {
        var (models, why) = s_shared.Value;
        problem = why;
        return models;
    }

    /// <summary>Loads the models. Only the segmenter is optional.</summary>
    public static FaceModels Load()
    {
        var detector = FaceModelFiles.Read(FaceModelFiles.Detector, FaceModelFiles.DetectorSha256)
            ?? throw new InvalidOperationException("The face detector model is missing or damaged.");
        var landmarker = FaceModelFiles.Read(FaceModelFiles.Landmarker, FaceModelFiles.LandmarkerSha256)
            ?? throw new InvalidOperationException("The face landmark model is missing or damaged.");
        var segmenterBytes = FaceModelFiles.Read(FaceModelFiles.Segmenter, FaceModelFiles.SegmenterSha256);
        OrtPrivacy.Apply();
        InferenceSession? first = null;
        InferenceSession? second = null;
        try
        {
            first = new InferenceSession(detector, Options());
            second = new InferenceSession(landmarker, Options());
            InferenceSession? third = null;
            if (segmenterBytes is null)
            {
                EngineLog.Current.Warn("makeup", "The segmentation model is missing or damaged, so makeup will not hide behind hands.");
            }
            else
            {
                try
                {
                    third = new InferenceSession(segmenterBytes, Options());
                }
                catch (Exception ex)
                {
                    EngineLog.Current.Warn("makeup", $"The segmentation model couldn't be loaded, so makeup will not hide behind hands: {ex.Message}");
                }
            }

            return new FaceModels(first, second, third);
        }
        catch
        {
            first?.Dispose();
            second?.Dispose();
            throw;
        }
    }

    private static (FaceModels? Models, string? Problem) Create()
    {
        try
        {
            var started = Stopwatch.GetTimestamp();
            var models = Load();
            EngineLog.Current.Info("makeup", $"The face models loaded in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms.");
            return (models, null);
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error("makeup", "The face models couldn't be loaded.", ex);
            return (null, ex.Message);
        }
    }

    // Two threads for a look, never idle-spinning: the answer comes sooner, and between looks they cost nothing.
    private static SessionOptions Options()
    {
        var options = new SessionOptions
        {
            IntraOpNumThreads = 2,
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
        };
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        options.AddSessionConfigEntry("session.inter_op.allow_spinning", "0");
        return options;
    }

    public void Dispose()
    {
        Detector.Dispose();
        Landmarker.Dispose();
        Segmenter?.Dispose();
    }
}
