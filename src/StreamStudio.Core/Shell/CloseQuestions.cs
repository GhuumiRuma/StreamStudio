using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;

namespace StreamStudio.Core.Shell;

/// <summary>A question the window's X asks, shown by the window's close-question host.</summary>
/// <param name="Step"><see cref="CloseButtonStep.AskQuitOrTray"/> or <see cref="CloseButtonStep.AskLive"/>.</param>
/// <param name="LiveText">While live: where she's live, in plain words.</param>
public sealed record CloseQuestion(CloseButtonStep Step, string? LiveText);

/// <summary>What she picked, and whether "Remember my choice" was ticked.</summary>
public readonly record struct CloseQuestionResult(CloseButtonAnswer Answer, bool Remember);

/// <summary>
/// Asks what the window's X should do: once after the update (quit or keep running in the tray), and every time
/// while live. The question shows inside the window. Before the window has loaded, or if the question doesn't reach
/// the screen in time, a plain Windows message asks instead, so the X is never left dead.
/// </summary>
public sealed class CloseQuestions : INotifyChanged
{
    /// <summary>How long the window's own question has to get on screen before the message box takes over.</summary>
    public static readonly TimeSpan ShowDeadline = TimeSpan.FromSeconds(2);

    private readonly Func<CloseButtonStep, string?, CloseQuestionResult> _messageBox;
    private readonly TimeProvider _time;
    private readonly ILogger? _logger;
    private readonly object _gate = new();
    private TaskCompletionSource<CloseQuestionResult>? _pending;
    private ITimer? _deadline;
    private bool _shown;
    private int _hosts;

    /// <param name="messageBox">Asks with a Windows message box. Blocks until she answers, and may be called from any thread.</param>
    public CloseQuestions(Func<CloseButtonStep, string?, CloseQuestionResult> messageBox, TimeProvider? time = null, ILogger<CloseQuestions>? logger = null)
    {
        _messageBox = messageBox;
        _time = time ?? TimeProvider.System;
        _logger = logger;
    }

    /// <summary>The question being asked, or null.</summary>
    public CloseQuestion? Current { get; private set; }

    public bool IsAsking => Volatile.Read(ref _pending) is not null;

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

        Task<CloseQuestionResult>? task;
        lock (_gate)
        {
            if (_pending is not null)
            {
                return _pending.Task;
            }

            if (Volatile.Read(ref _hosts) == 0)
            {
                task = null;
            }
            else
            {
                _pending = new TaskCompletionSource<CloseQuestionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                Current = new CloseQuestion(step, liveText);
                StartDeadline();
                task = _pending.Task;
            }
        }

        if (task is null)
        {
            _logger?.LogInformation("The close question is asked with a Windows message, because the window's question isn't on the page.");
            return Task.FromResult(_messageBox(step, liveText));
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return task;
    }

    /// <summary>The X was pressed while a question is open: show it again, and give it a fresh 2 seconds to appear.</summary>
    public void AskAgain()
    {
        lock (_gate)
        {
            if (_pending is null)
            {
                return;
            }

            _shown = false;
            StartDeadline();
        }

        _logger?.LogInformation("The close button was pressed again while the close question was open, so it is shown again.");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The host's render that puts <paramref name="question"/> on screen has finished.</summary>
    public void MarkShown(CloseQuestion question)
    {
        lock (_gate)
        {
            if (_pending is null || !ReferenceEquals(question, Current))
            {
                return;
            }

            _shown = true;
            _deadline?.Dispose();
            _deadline = null;
        }

        _logger?.LogDebug("The close question is on screen.");
    }

    public void Answer(CloseButtonAnswer answer, bool remember) => Complete(new CloseQuestionResult(answer, remember));

    /// <summary>Stream Studio is quitting anyway: an open question goes away without doing anything.</summary>
    public void CancelPending() => Answer(CloseButtonAnswer.Cancel, remember: false);

    private void Complete(CloseQuestionResult result)
    {
        TaskCompletionSource<CloseQuestionResult>? pending;
        lock (_gate)
        {
            pending = _pending;
            if (pending is null)
            {
                return;
            }

            _pending = null;
            Current = null;
            _shown = false;
            _deadline?.Dispose();
            _deadline = null;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        pending.TrySetResult(result);
    }

    private void StartDeadline()
    {
        _deadline?.Dispose();
        var asked = _pending;
        _deadline = _time.CreateTimer(_ => _ = Task.Run(() => OnDeadline(asked)), null, ShowDeadline, Timeout.InfiniteTimeSpan);
    }

    private void OnDeadline(TaskCompletionSource<CloseQuestionResult>? asked)
    {
        CloseQuestion? question;
        lock (_gate)
        {
            if (_pending is null || !ReferenceEquals(_pending, asked) || _shown)
            {
                return;
            }

            question = Current;
            Current = null;
        }

        if (question is null)
        {
            return;
        }

        // The page's question goes away first, so a late one can't sit under the message box.
        Changed?.Invoke(this, EventArgs.Empty);

        _logger?.LogWarning("The close question did not reach the screen in time, so it is asked with a Windows message.");
        Complete(_messageBox(question.Step, question.LiveText));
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
