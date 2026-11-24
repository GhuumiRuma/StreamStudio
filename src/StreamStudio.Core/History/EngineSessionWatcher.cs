using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StreamStudio.Core.History;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.History;

/// <summary>Lets the history say so at once when the engine reconnects or switches, so older engine changes grey out in the header.</summary>
internal sealed class EngineSessionWatcher(IServiceProvider services) : IHostedService
{
    private IObsStudio? _studio;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _studio = services.GetService<IObsStudio>();
        if (_studio is not null) _studio.StateChanged += OnStateChanged;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (_studio is not null) _studio.StateChanged -= OnStateChanged;
        return Task.CompletedTask;
    }

    private void OnStateChanged(object? sender, EventArgs e) => services.GetRequiredService<UndoHistory>().EngineSessionMayHaveChanged();
}