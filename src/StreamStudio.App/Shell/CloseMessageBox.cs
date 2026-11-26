using System.Windows;
using StreamStudio.Core.Shell;

namespace StreamStudio.App.Shell;

/// <summary>The plain Windows message that asks what the X should do when the window's own question can't.</summary>
internal static class CloseMessageBox
{
    /// <summary>It never remembers, so she gets the proper question next time.</summary>
    public static CloseQuestionResult Ask(CloseButtonStep step, string? liveText)
    {
        var dispatcher = Application.Current?.Dispatcher;
        return dispatcher is null || dispatcher.CheckAccess() ? Show(step, liveText) : dispatcher.Invoke(() => Show(step, liveText));
    }

    private static CloseQuestionResult Show(CloseButtonStep step, string? liveText)
    {
        var owner = Application.Current?.MainWindow is { IsVisible: true } window ? window : null;
        var (text, title, safeDefault) = step == CloseButtonStep.AskLive
            ? ((liveText ?? "You're live.") + "\n\nYes: end the stream and quit.\nNo: keep streaming, with Stream Studio in the tray.", "End stream and quit?", MessageBoxResult.No)
            : ("Do you want to quit Stream Studio?\n\nYes: quit, and close everything Stream Studio started.\nNo: keep it running in the tray.", "Quit Stream Studio?", MessageBoxResult.Yes);
        var result = owner is null
            ? MessageBox.Show(text, title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question, safeDefault)
            : MessageBox.Show(owner, text, title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question, safeDefault);
        var answer = result switch
        {
            MessageBoxResult.Yes => CloseButtonAnswer.Quit,
            MessageBoxResult.No => CloseButtonAnswer.KeepInTray,
            _ => CloseButtonAnswer.Cancel,
        };
        return new CloseQuestionResult(answer, Remember: false);
    }
}
