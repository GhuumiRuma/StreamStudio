namespace StreamStudio.Core.Engine;

/// <summary>The video engine ended without being asked to. Only used to put it in a problem report.</summary>
internal sealed class EngineStoppedException(string message, Exception? inner) : Exception(message, inner);
