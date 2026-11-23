using Microsoft.FluentUI.AspNetCore.Components;
using StreamStudio.App.Components.Shared;
using StreamStudio.Core.History;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Undo;
using Icons = Microsoft.FluentUI.AspNetCore.Components.Icons;

namespace StreamStudio.App.Components.Studio;

/// <summary>Small view helpers shared by the Studio components.</summary>
internal static class StudioUi
{
    public static ChipKind Chip(StudioTone tone) => tone switch
    {
        StudioTone.Ok => ChipKind.Ok,
        StudioTone.Live => ChipKind.Live,
        StudioTone.Busy => ChipKind.Busy,
        StudioTone.Warning => ChipKind.Warning,
        StudioTone.Error => ChipKind.Error,
        _ => ChipKind.Neutral,
    };

    public static Icon KindIcon(ObsSourceKind kind) => kind switch
    {
        ObsSourceKind.Camera => new Icons.Regular.Size20.Camera(),
        ObsSourceKind.Screen => new Icons.Regular.Size20.Desktop(),
        ObsSourceKind.Window => new Icons.Regular.Size20.Window(),
        ObsSourceKind.Game => new Icons.Regular.Size20.Games(),
        ObsSourceKind.Picture => new Icons.Regular.Size20.Image(),
        ObsSourceKind.Slideshow => new Icons.Regular.Size20.ImageMultiple(),
        ObsSourceKind.Video => new Icons.Regular.Size20.VideoClip(),
        ObsSourceKind.Text => new Icons.Regular.Size20.TextT(),
        ObsSourceKind.WebPage => new Icons.Regular.Size20.Globe(),
        ObsSourceKind.Overlay => new Icons.Regular.Size20.SlideTextSparkle(),
        ObsSourceKind.Microphone => new Icons.Regular.Size20.Mic(),
        ObsSourceKind.DesktopAudio => new Icons.Regular.Size20.Speaker2(),
        ObsSourceKind.AppAudio => new Icons.Regular.Size20.WindowPlay(),
        ObsSourceKind.Color => new Icons.Regular.Size20.Color(),
        ObsSourceKind.Scene => new Icons.Regular.Size20.SlideMultiple(),
        ObsSourceKind.Group => new Icons.Regular.Size20.Group(),
        _ => new Icons.Regular.Size20.Apps(),
    };

    public static Icon TypeIcon(ObsNewSourceType type) => KindIcon(ObsSources.KindFor(type));

    public static string DeviceLabel(ObsNewSourceType type) => type switch
    {
        ObsNewSourceType.Camera => "Which camera",
        ObsNewSourceType.Screen => "Which screen",
        ObsNewSourceType.Window => "Which window",
        ObsNewSourceType.Game => "Which game",
        ObsNewSourceType.Microphone => "Which microphone",
        ObsNewSourceType.DesktopAudio => "Sound from which speakers or headphones",
        ObsNewSourceType.AppAudio => "Which app",
        _ => "Which one",
    };

    /// <summary>The empty first choice, for lists where "none picked" means something.</summary>
    public static string? DevicePlaceholder(ObsNewSourceType type) => type switch
    {
        ObsNewSourceType.Window or ObsNewSourceType.AppAudio => "Pick one…",
        ObsNewSourceType.Game => "Any full-screen game (recommended)",
        _ => null,
    };

    public static string DeviceLoadingText(ObsNewSourceType type) => type switch
    {
        ObsNewSourceType.Camera => "Looking for cameras…",
        ObsNewSourceType.Screen => "Looking for screens…",
        ObsNewSourceType.Microphone => "Looking for microphones…",
        ObsNewSourceType.DesktopAudio => "Looking for speakers and headphones…",
        _ => "Looking for open windows…",
    };

    public static string? DeviceEmptyText(ObsNewSourceType type) => Say(type switch
    {
        ObsNewSourceType.Camera => "OBS doesn't see a camera. Plug it in (and close other apps using it), then press Look again.",
        ObsNewSourceType.Screen => "OBS doesn't see a screen. Press Look again.",
        ObsNewSourceType.Window or ObsNewSourceType.AppAudio => "OBS doesn't see any open windows. Open the app first, then press Look again.",
        ObsNewSourceType.Microphone => "OBS doesn't see a microphone. Plug one in, then press Look again.",
        ObsNewSourceType.DesktopAudio => "OBS doesn't see any speakers or headphones. Press Look again.",
        _ => null,
    });

    public static string? DeviceHint(ObsNewSourceType type) => type switch
    {
        ObsNewSourceType.Screen => "Everything on this screen is shown, including pop-ups and messages. To show just one app, add a window instead.",
        ObsNewSourceType.Window => "Only this window is shown, even when other windows are on top of it. Minimized windows can't be shown.",
        ObsNewSourceType.Game => "Start your game first to pick it from the list, or leave it on any full-screen game.",
        ObsNewSourceType.Microphone => "“Default” follows the microphone Windows uses.",
        ObsNewSourceType.DesktopAudio => "“Default” follows the speakers or headphones Windows uses.",
        ObsNewSourceType.AppAudio => "Only this app's sound is heard. Open the app first if it isn't listed.",
        _ => null,
    };

    /// <summary>Every name OBS already uses: scenes and sources share one list of names.</summary>
    public static IReadOnlyCollection<string> AllNames(ObsStudioState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scene in state.Scenes)
        {
            names.Add(scene.Name);
            foreach (var item in scene.Items) names.Add(item.SourceName);
        }

        foreach (var input in state.Inputs) names.Add(input.Name);
        return names;
    }

    /// <summary>
    /// Whether the built-in video engine does the video work, so messages say "the video engine" or "Stream Studio"
    /// instead of "OBS". The main window points this at the settings when it opens.
    /// </summary>
    public static Func<bool> BuiltInEngine { get; set; } = static () => false;

    /// <summary>A short, plain description of an error from OBS or the video engine (never a stack trace).</summary>
    public static string Describe(Exception exception) => ObsErrors.Describe(exception, BuiltInEngine());

    /// <summary>A message that mentions OBS, reworded when the built-in video engine is in use.</summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(message))]
    public static string? Say(string? message) => BuiltInEngine() ? EngineWording.ForEngine(message) : message;

    /// <summary>Asks before something destructive. When the answer is "you can't", says why and returns false.</summary>
    public static async Task<bool> ConfirmAsync(IDialogService dialogs, ConfirmView view)
    {
        ArgumentNullException.ThrowIfNull(dialogs);
        ArgumentNullException.ThrowIfNull(view);
        if (!view.CanConfirm)
        {
            var info = await dialogs.ShowInfoAsync(view.Message, view.Title);
            await info.Result;
            return false;
        }

        var dialog = await dialogs.ShowConfirmationAsync(view.Message, view.ConfirmText, "Cancel", view.Title);
        var result = await dialog.Result;
        return !result.Cancelled;
    }

    /// <summary>Offers Undo for an OBS change. The undo runs in the background and says so if OBS refuses.</summary>
    public static void OfferUndo(IUndoService undo, IToastService toasts, string message, Func<Task> restore, TimeSpan? window = null, bool usesEngine = true)
    {
        ArgumentNullException.ThrowIfNull(undo);
        ArgumentNullException.ThrowIfNull(restore);
        undo.OfferAsync(message, () => RunUndoAsync(restore), usesEngine: usesEngine, window: window ?? TimeSpan.FromSeconds(15));
    }

    private static async Task RunUndoAsync(Func<Task> restore)
    {
        try
        {
            await restore();
        }
        catch (Exception ex)
        {
            throw new HistoryCannotApplyException("Couldn't undo that. " + Describe(ex), ex);
        }
    }

    /// <summary>
    /// Copies a picture from Stream Studio's media into the folder OBS shows pictures from, so OBS keeps showing it even
    /// if the sticker is deleted. Returns the copy's path; throws with a plain message when it can't.
    /// </summary>
    public static async Task<string> CopyPictureForObsAsync(IMediaLibrary media, AppPaths paths, string mediaId)
    {
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(paths);
        var path = media.GetPath(mediaId) ?? throw new InvalidOperationException("That picture isn't in your media any more. Pick another one.");
        var folder = paths.ObsPicturesDir;
        try
        {
            return await Task.Run(() => ObsPictureFiles.CopyForObs(path, folder));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(Say("Couldn't copy the picture for OBS. Check there's space on your PC and try again."), ex);
        }
    }
}

/// <summary>A picture chosen in <see cref="PicturePicker"/>: from the media (MediaId) or a file on the PC (FilePath).</summary>
public sealed record PicturePick(string? MediaId, string? FilePath, string Name);
