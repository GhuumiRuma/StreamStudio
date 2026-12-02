using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;

namespace StreamStudio.Core.Obs;

/// <summary>
/// Follows <see cref="IObsStudio"/> for the live scene. It reaches the Studio service late, in <see cref="StartAsync"/>,
/// because the Studio service needs the overlay and the overlay needs this: asking for it in the constructor would be a loop.
/// </summary>
internal sealed class LiveSceneTracker : ILiveSceneInfo, IHostedService, IDisposable
{
    private readonly Func<IObsStudio> _studio;
    private readonly TimeProvider _time;
    private readonly ILogger<LiveSceneTracker> _logger;
    private readonly ObservableState<LiveSceneNow> _live;
    private IObsStudio? _source;

    public LiveSceneTracker(Func<IObsStudio> studio, TimeProvider time, ILogger<LiveSceneTracker> logger)
    {
        _studio = studio;
        _time = time;
        _logger = logger;
        _live = new ObservableState<LiveSceneNow>(new LiveSceneNow(null, null), this, ReferenceEqualityComparer.Instance);
    }

    public string? LiveScene => _live.Current.Scene;

    public DateTimeOffset? Since => _live.Current.Since;

    public event EventHandler? Changed
    {
        add => _live.Changed += value;
        remove => _live.Changed -= value;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            _source = _studio();
            _source.StateChanged += OnStateChanged;
            Observe(_source.State);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The live scene could not be followed. Texts that belong to one scene may not switch with it.");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Detach();
        return Task.CompletedTask;
    }

    public void Dispose() => Detach();

    private void Detach()
    {
        var source = Interlocked.Exchange(ref _source, null);
        if (source is not null)
        {
            source.StateChanged -= OnStateChanged;
        }
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        var source = _source;
        if (source is not null)
        {
            Observe(source.State);
        }
    }

    // A disconnect clears the program scene; that isn't a scene change, so only a named scene counts.
    private void Observe(ObsStudioState state)
    {
        var program = state.ProgramScene;
        if (string.IsNullOrEmpty(program))
        {
            return;
        }

        _live.Update(live => string.Equals(live.Scene, program, StringComparison.Ordinal) ? live : new LiveSceneNow(program, _time.GetUtcNow()));
    }

    /// <summary>The live scene and when it became live, changed together.</summary>
    private sealed record LiveSceneNow(string? Scene, DateTimeOffset? Since);
}
