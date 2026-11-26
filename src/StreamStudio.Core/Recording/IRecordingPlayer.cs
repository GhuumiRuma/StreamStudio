using StreamStudio.Core.Common;

namespace StreamStudio.Core.Recording;

/// <summary>
/// Plays one sound out loud on this PC. Stream Studio's Windows app supplies the real one; tests supply a pretend one,
/// so nothing is ever played out loud while they run.
/// </summary>
public interface IRecordingOutput
{
    /// <summary>Whether this kind of sound ("wav", "mp3" or "ogg") can be played.</summary>
    bool CanPlay(string format);

    /// <summary>Starts the sound and returns straight away, ending any sound already playing. Throws if it can't be played.</summary>
    void Play(byte[] data, string format);

    /// <summary>Ends whatever is playing and lets go of it. Does nothing when nothing is playing.</summary>
    void Stop();
}

/// <summary>
/// The Play and Stop buttons in My recordings. One recording plays at a time, for the whole app: starting another ends the
/// first. Nothing here throws: a recording that can't be played comes back as a problem to show in plain words.
/// <see cref="INotifyChanged.Changed"/> is raised, on any thread, when a recording starts or stops playing.
/// </summary>
public interface IRecordingPlayer : INotifyChanged
{
    /// <summary>The recording playing right now, or null.</summary>
    string? PlayingId { get; }

    /// <summary>Whether Stream Studio can play this kind of recording. It can always still be used.</summary>
    bool CanPlay(SavedRecording item);

    /// <summary>Plays a recording, ending any other that is playing.</summary>
    Task<RecordingResult> PlayAsync(string id);

    /// <summary>Ends whatever is playing. Does nothing when nothing is playing.</summary>
    void Stop();
}
