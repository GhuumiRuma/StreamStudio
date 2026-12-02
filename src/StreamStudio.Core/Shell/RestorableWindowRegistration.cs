using Microsoft.Extensions.DependencyInjection;

namespace StreamStudio.Core.Shell;

public static class RestorableWindowRegistration
{
    /// <summary>
    /// Lists the registered singleton <typeparamref name="TWindow"/> as an <see cref="IRestorableWindow"/> called
    /// <paramref name="name"/>. Reading the list doesn't make the window: it's made only when it's opened again or
    /// closed, so one that can't be made fails then, under its own name, and doesn't keep the others from opening again
    /// or closing.
    /// </summary>
    /// <param name="name">What the log calls it: the name the window gives itself ("chat window").</param>
    public static IServiceCollection AddRestorableWindow<TWindow>(this IServiceCollection services, string name)
        where TWindow : class, IRestorableWindow
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrEmpty(name);
        return services.AddSingleton<IRestorableWindow>(sp => new Listed(name, () => sp.GetRequiredService<TWindow>()));
    }

    /// <summary>The window's place in the list. It finds the window itself each time it's used.</summary>
    private sealed class Listed(string name, Func<IRestorableWindow> window) : IRestorableWindow
    {
        public string Name => name;

        public void RestoreAtStart() => window().RestoreAtStart();

        public void CloseForQuit() => window().CloseForQuit();
    }
}
