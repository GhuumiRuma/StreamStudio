namespace StreamStudio.Core.Obs;

/// <summary>What a change refers to (a scene, source or item) isn't there any more, so the change can never apply.</summary>
public sealed class ObsGoneException(string message) : InvalidOperationException(message);
