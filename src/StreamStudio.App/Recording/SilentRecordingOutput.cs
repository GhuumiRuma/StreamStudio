using StreamStudio.Core.Recording;

namespace StreamStudio.App.Recording;

/// <summary>
/// Plays nothing. A test copy of the app (the one that uses <see cref="FakeAudioDevices"/>) uses this instead of
/// <see cref="SoundPlayerOutput"/>, so pressing Play in My recordings there never makes a sound.
/// </summary>
internal sealed class SilentRecordingOutput : IRecordingOutput
{
    public bool CanPlay(string format) => string.Equals(format, "wav", StringComparison.OrdinalIgnoreCase);

    public void Play(byte[] data, string format)
    {
    }

    public void Stop()
    {
    }
}
