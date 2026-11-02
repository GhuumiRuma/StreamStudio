namespace StreamStudio.Engine.Requests;

/// <summary>
/// A request that couldn't be carried out. The code and comment go back to the app unchanged, and they match what
/// obs-websocket 5 would say, so Stream Studio's OBS code reacts the same way on the built-in engine.
/// </summary>
internal sealed class RequestFailure(int code, string comment) : Exception(comment)
{
    public int Code { get; } = code;
}

/// <summary>Which kinds of scene a request accepts (obs-websocket's ObsWebSocketSceneFilter).</summary>
internal enum SceneFilter
{
    SceneOnly,
    GroupOnly,
    SceneOrGroup,
}
