using System.Text.Json.Nodes;

namespace StreamStudio.Core.History;

/// <summary>A makeup look that Undo or Redo just set back on a camera.</summary>
public sealed class LookReplayedEventArgs(string source, string effect, JsonObject settings) : EventArgs
{
    public string Source { get; } = source;

    public string Effect { get; } = effect;

    /// <summary>The whole look, as the effect's settings.</summary>
    public JsonObject Settings { get; } = settings;
}
