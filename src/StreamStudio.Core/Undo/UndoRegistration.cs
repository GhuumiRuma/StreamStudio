using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.History;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Undo;

public static class UndoRegistration
{
    /// <summary>
    /// Registers the one undo history (<see cref="IUndoHistory"/>), its file clean-up, and <see cref="IUndoService"/>
    /// (the app-wide "Deleted. Undo" bar, now a front for the history).
    /// </summary>
    public static IServiceCollection AddStreamStudioUndo(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        // The engine is looked up only when an entry is stamped or checked: it needs the stores, and the stores need the history.
        services.AddSingleton<UndoHistory>(sp => new UndoHistory(
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<UndoHistory>>(),
            () => sp.GetService<IObsStudio>()?.SessionGeneration ?? 0));
        services.AddSingleton<IUndoHistory>(sp => sp.GetRequiredService<UndoHistory>());
        services.AddSingleton(sp => new EngineMap(() => sp.GetService<IObsStudio>()?.SessionGeneration ?? 0));
        services.AddSingleton<EngineChanges>();
        services.AddSingleton<LayoutLibraryChanges>();
        services.AddSingleton<FaceLookLibraryChanges>();
        services.AddSingleton<RecordingLibraryChanges>();
        services.AddSingleton<RewardChanges>();
        services.AddSingleton(sp => new ClipChanges(sp.GetRequiredService<IUndoHistory>(), sp.GetRequiredService<ILogger<ClipChanges>>(), sp.GetRequiredService<StreamStudio.Core.Storage.AppPaths>().StreamRecordingsDir));
        services.AddSingleton<HistoryFileJanitor>();
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<HistoryFileJanitor>());
        services.AddSingleton<IHostedService, EngineSessionWatcher>();
        services.AddSingleton<ChangeFeedback>();
        services.AddSingleton<UndoService>();
        services.AddSingleton<IUndoService>(sp => sp.GetRequiredService<UndoService>());
        return services;
    }
}