using StreamStudio.Core.Common;

namespace StreamStudio.Core.Obs;

/// <summary>Turns OBS failures into short, plain sentences for the Studio page.</summary>
public static class ObsErrors
{
    public static string Describe(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception switch
        {
            InvalidOperationException ex => ex.Message,
            ObsException ex => ex.Message,
            ObsRequestException { Code: ObsRequestException.ResourceAlreadyExists } => "Something in OBS already has that name. Pick another one.",
            ObsRequestException { Code: ObsRequestException.ResourceNotFound } => "OBS couldn't find that. It may have just been changed in OBS. Try again.",
            ObsRequestException { Code: ObsRequestException.UnknownRequestType } => "Your version of OBS can't do this yet. Updating OBS adds it.",
            ObsRequestException { Code: ObsRequestException.OutputRunning } => "Stop streaming or recording in OBS first.",
            ObsRequestException { Code: ObsRequestException.InvalidResourceState } => "OBS can't do that with this source.",
            ObsRequestException { Code: 605 or 607 } => "Your version of OBS doesn't have this kind of source or filter.",
            ObsRequestException { Code: 207 } => "OBS is still starting. Try again in a moment.",
            ObsRequestException ex when !string.IsNullOrWhiteSpace(ex.Message) => $"OBS said: {ex.Message}",
            TimeoutException => "OBS didn't answer in time. It may be busy; try again.",
            OperationCanceledException => "Cancelled.",
            _ => "Something went wrong while talking to OBS. Try again.",
        };
    }

    /// <summary>As <see cref="Describe(Exception)"/>, in built-in engine words when <paramref name="builtInEngine"/> is set.</summary>
    public static string Describe(Exception exception, bool builtInEngine) =>
        builtInEngine ? EngineWording.ForEngine(Describe(exception)) : Describe(exception);
}

/// <summary>Whether Stream Studio's window can be seen (not minimized or hidden in the tray). Live pictures pause when it can't.</summary>
public interface IAppVisibility : INotifyChanged
{
    bool IsVisible { get; }
}

/// <summary>Used when no window tracks visibility (tests, headless): always visible.</summary>
public sealed class AlwaysVisible : IAppVisibility
{
    public bool IsVisible => true;

    public event EventHandler? Changed { add { } remove { } }
}
