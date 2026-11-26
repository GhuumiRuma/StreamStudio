using StreamStudio.Core.Common;

namespace StreamStudio.Core.Obs;

/// <summary>Which scene viewers are looking at right now, so the overlay can show a text in some scenes and not others.</summary>
public interface ILiveSceneInfo : INotifyChanged
{
    /// <summary>The scene that is live, or null until one is known. It keeps the last scene while OBS is away, so the overlay doesn't flicker.</summary>
    string? LiveScene { get; }

    /// <summary>When <see cref="LiveScene"/> last changed to another scene, or null until a scene is known.</summary>
    DateTimeOffset? Since { get; }
}
