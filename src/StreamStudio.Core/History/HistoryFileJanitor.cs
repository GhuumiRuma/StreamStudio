using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.History;

/// <summary>
/// Deletes media files once nothing needs them: the saved studio no longer refers to them AND no undo entry could bring
/// them back. It runs as part of the one-at-a-time queue, and only after the state that dropped them has been saved.
/// Anything left at shutdown is removed by the clean-up at the next start.
/// </summary>
internal sealed class HistoryFileJanitor : IHostedService
{
    private readonly IUndoHistory _history;
    private readonly IStudioService _studio;
    private readonly IMediaLibrary _media;
    private readonly ILogger<HistoryFileJanitor> _logger;
    private readonly object _lock = new();
    private readonly HashSet<string> _pending = new(StringComparer.Ordinal);
    private int _running;

    public HistoryFileJanitor(IUndoHistory history, IStudioService studio, IMediaLibrary media, ILogger<HistoryFileJanitor> logger)
    {
        _history = history;
        _studio = studio;
        _media = media;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _history.FilesReleased += OnReleased;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _history.FilesReleased -= OnReleased;
        return Task.CompletedTask;
    }

    /// <summary>Runs one clean-up pass now (used by the event, and by tests).</summary>
    public Task SweepAsync(CancellationToken cancellationToken = default) =>
        _history.RunAsync(async ct =>
        {
            string[] ids;
            lock (_lock) ids = [.. _pending];
            if (ids.Length == 0) return 0;
            if (!await _studio.FlushAndConfirmAsync().ConfigureAwait(false)) return 0;

            var inUse = MediaReferences.ReferencedIds(_studio.Current).ToHashSet(StringComparer.Ordinal);
            foreach (var id in ids)
            {
                if (inUse.Contains(id) || _history.IsFileReferenced(id)) continue;
                try
                {
                    _media.Delete(id);
                    lock (_lock) _pending.Remove(id);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "A file nothing uses any more could not be removed yet. It will be removed the next time Stream Studio starts.");
                }
            }

            return ids.Length;
        }, cancellationToken);

    private void OnReleased(object? sender, FilesReleasedEventArgs e)
    {
        lock (_lock)
        {
            foreach (var id in e.Files) _pending.Add(id);
        }

        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        // The sweep is its own work: it must not inherit this step's place in the queue or its action group.
        using var _ = ExecutionContext.SuppressFlow();
        Task.Run(async () =>
        {
            try
            {
                await SweepAsync().ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref _running, 0);
            }
        }).FireAndLog(_logger, "file clean-up");
    }
}
