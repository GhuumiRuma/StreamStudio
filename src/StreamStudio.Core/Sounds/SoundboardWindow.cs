using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;

namespace StreamStudio.Core.Sounds;

/// <summary>
/// The pop-out soundboard (0.10.0): her sound buttons in a small window that stays on top of a game. Clicking a sound
/// plays it the same way the Soundboard page does, without taking the keyboard from the game.
/// <see cref="INotifyChanged.Changed"/> is raised on any thread when it opens or closes.
/// </summary>
public interface ISoundboardWindow : IPopOutWindow
{
}

/// <summary>The window itself, drawn by the app.</summary>
public interface ISoundboardWindowHost : IPopOutWindowHost<bool>
{
}

/// <summary>
/// What the pop-out soundboard does, apart from drawing it: it opens and closes, and remembers whether it was open for
/// next time. Where it is and which board it shows are remembered by the window.
/// </summary>
public sealed class SoundboardWindowController(ISettingsService settings, ISoundboardWindowHost host, ILogger<SoundboardWindowController> logger)
    : PopOutWindowController<bool>(settings, host, logger, "soundboard window", closed: false), ISoundboardWindow
{
    protected override bool IsOpenIn(bool state) => state;

    protected override bool Opened(bool state) => true;

    protected override bool Closed(bool state) => false;

    protected override bool Saved(AppSettings settings) => settings.SoundboardWindow.Open;

    protected override void Save(AppSettings settings, bool state) => settings.SoundboardWindow.Open = state;
}
