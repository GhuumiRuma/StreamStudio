using System.Text.Json;
using System.Text.Json.Nodes;

namespace StreamStudio.Engine.Events;

/// <summary>Where the event bridge and the volume meters send what they see. The session implements it.</summary>
/// <remarks><see cref="Wants"/> may be called from any thread; everything else runs on the dispatcher thread.</remarks>
internal interface IEngineEvents
{
    /// <summary>Whether the app wants this event now (its subscriptions, and not while a collection is loading).</summary>
    bool Wants(string eventType);

    /// <summary>Sends an obs-websocket event to the app. Droppable events may be skipped when the pipe is busy.</summary>
    void Emit(string eventType, JsonNode? data, bool droppable = false);

    /// <summary>
    /// Like <see cref="Emit(string, JsonNode?, bool)"/>, with the data written straight to JSON by
    /// <paramref name="writeData"/> (before this returns, and only when the event is sent).
    /// </summary>
    void Emit<TState>(string eventType, TState state, Action<Utf8JsonWriter, TState> writeData, bool droppable = false);

    /// <summary>Something saved in the scene collection changed.</summary>
    void MarkDirty();

    /// <summary>A scene was renamed, which changes the scene list.</summary>
    void SceneRenamed();

    /// <summary>A public input was created (the volume meters, or the camera window, may want it).</summary>
    void InputCreated(nint source);

    /// <summary>A public input was removed, or freed with its last scene item.</summary>
    void InputRemoved(string name);
}
