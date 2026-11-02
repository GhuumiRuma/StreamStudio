using Microsoft.Extensions.DependencyInjection;

namespace StreamStudio.Core.Undo;

public static class UndoRegistration
{
    /// <summary>Registers <see cref="IUndoService"/> (the app-wide "Deleted. Undo" bar).</summary>
    public static IServiceCollection AddStreamStudioUndo(this IServiceCollection services)
    {
        services.AddSingleton<UndoService>();
        services.AddSingleton<IUndoService>(sp => sp.GetRequiredService<UndoService>());
        return services;
    }
}
