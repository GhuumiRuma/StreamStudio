using System.Windows;
using StreamStudio.Core.Shell;

namespace StreamStudio.App.Shell;

/// <summary>A question the window's X asks, shown by <c>CloseChoiceHost</c> inside the window.</summary>
/// <param name="Step"><see cref="CloseButtonStep.AskQuitOrTray"/> or <see cref="CloseButtonStep.AskLive"/>.</param>
/// <param name="LiveText">While live: where she's live, in plain words.</param>
internal sealed record CloseQuestion(CloseButtonStep Step, string? LiveText);

/// <summary>What she picked, and whether "Remember my choice" was ticked.</summary>
internal readonly record struct CloseQuestionResult(CloseButtonAnswer Answer, bool Remember);

/// <summary>
/// Asks what the window's X should do: once after the update (quit or keep running in the tray), and every time
/// while live. The question shows inside the window; before the window has loaded, a plain Windows message asks.
/// </summary>
internal sealed class CloseQuestions
{
    private TaskCompletionSource<CloseQuestionResult>? _pending;
    private int _hosts;

    /// <summary>The question being asked, or null.</summary>
    public CloseQuestion? Current { get; private set; }

    public bool IsAsking => _pending is not null;

    /// <summary>The window's own question is on the page; without it, a Windows message box asks.</summary>
    public bool HasHost => Volatile.Read(ref _hosts) > 0;

    public event EventHandler? Changed;

    /// <summary>The window's question is ready to show; dispose when it goes.</summary>
    public IDisposable AttachHost()
    {
        Interlocked.Increment(ref _hosts);
        return new HostLease(this);
    }

    public Task<CloseQuestionResult> AskAsync(CloseButtonStep step, string? liveText = null)
    {
        if (step is not (CloseButtonStep.AskQuitOrTray or CloseButtonStep.AskLive))
        {
            throw new ArgumentOutOfRangeException(nameof(step), step, "Only the two close questions can be asked.");
        }

        if (_pending is not null)
        {
            return _pending.Task;
        }

        if (Volatile.Read(ref _hosts) == 0)
        {
            return Task.FromResult(AskWithMessageBox(step, liveText));
        }

        _pending = new TaskCompletionSource<CloseQuestionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Current = new CloseQuestion(step, liveText);
        var task = _pending.Task;
        Changed?.Invoke(this, EventArgs.Empty);
        return task;
    }

    public void Answer(CloseButtonAnswer answer, bool remember)
    {
        var pending = _pending;
        if (pending is null)
        {
            return;
        }

        _pending = null;
        Current = null;
        Changed?.Invoke(this, EventArgs.Empty);
        pending.TrySetResult(new CloseQuestionResult(answer, remember));
    }

    /// <summary>Stream Studio is quitting anyway: an open question goes away without doing anything.</summary>
    public void CancelPending() => Answer(CloseButtonAnswer.Cancel, remember: false);

    /// <summary>Only before the window has loaded. It never remembers, so she gets the proper question next time.</summary>
    private static CloseQuestionResult AskWithMessageBox(CloseButtonStep step, string? liveText)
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

    private sealed class HostLease(CloseQuestions owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Interlocked.Decrement(ref owner._hosts);
                // With the window's question gone, an open question can't be answered any more.
                if (Volatile.Read(ref owner._hosts) == 0)
                {
                    owner.CancelPending();
                }
            }
        }
    }
}
