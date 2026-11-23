using Microsoft.ML.OnnxRuntime;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// Microsoft's ONNX Runtime, which runs the face models, writes usage notes to Windows' diagnostics log (the name of
/// each model it opens, timings, driver names) unless it is told not to. The model's note is written as the model
/// opens, so this has to run before the first one does. A few notes about the runtime itself, with no model in them,
/// are written while it starts up, before it can be told anything; there is no way to stop those.
/// </summary>
internal static class OrtPrivacy
{
    private static readonly Lock s_gate = new();

    /// <summary>Whether the runtime has been told to stop reporting in this process.</summary>
    public static bool Applied { get; private set; }

    public static void Apply()
    {
        lock (s_gate)
        {
            if (Applied)
                return;

            // Runtime builds that report over the network read this when they start; the one we ship ignores it.
            Environment.SetEnvironmentVariable("ORT_DISABLE_TELEMETRY", "1");
            OrtEnv.Instance().DisableTelemetryEvents();
            Applied = true;
        }
    }
}
