using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace StreamStudio.Core.Common;

/// <summary>
/// Registering one singleton under more names. The implementation is registered on its own
/// (<c>AddSingleton&lt;T&gt;()</c>) and each name forwards to it, so they all get the same object. Forwards are added
/// where they're called, in the order given, so which registration wins when a service is registered twice stays as
/// written.
/// </summary>
public static class ServiceForwarding
{
    /// <summary>Adds <typeparamref name="TService"/> as the registered singleton <typeparamref name="TImplementation"/>.</summary>
    public static IServiceCollection AddSingletonAs<TImplementation, TService>(this IServiceCollection services)
        where TService : class
        where TImplementation : class, TService
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddSingleton<TService>(static sp => sp.GetRequiredService<TImplementation>());
    }

    /// <summary>Adds each service, in this order, as the registered singleton <typeparamref name="TImplementation"/>.</summary>
    public static IServiceCollection AddSingletonAs<TImplementation, TService1, TService2>(this IServiceCollection services)
        where TService1 : class
        where TService2 : class
        where TImplementation : class, TService1, TService2 =>
        services.AddSingletonAs<TImplementation, TService1>().AddSingletonAs<TImplementation, TService2>();

    /// <inheritdoc cref="AddSingletonAs{TImplementation, TService1, TService2}(IServiceCollection)"/>
    public static IServiceCollection AddSingletonAs<TImplementation, TService1, TService2, TService3>(this IServiceCollection services)
        where TService1 : class
        where TService2 : class
        where TService3 : class
        where TImplementation : class, TService1, TService2, TService3 =>
        services.AddSingletonAs<TImplementation, TService1, TService2>().AddSingletonAs<TImplementation, TService3>();

    /// <summary>
    /// Adds <typeparamref name="TService"/> as the registered singleton <typeparamref name="TImplementation"/>, unless
    /// something registered <typeparamref name="TService"/> first.
    /// </summary>
    public static IServiceCollection TryAddSingletonAs<TImplementation, TService>(this IServiceCollection services)
        where TService : class
        where TImplementation : class, TService
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<TService>(static sp => sp.GetRequiredService<TImplementation>());
        return services;
    }

    /// <summary>
    /// Adds each service, in this order, as the registered singleton <typeparamref name="TImplementation"/>, skipping any
    /// that something registered first.
    /// </summary>
    public static IServiceCollection TryAddSingletonAs<TImplementation, TService1, TService2>(this IServiceCollection services)
        where TService1 : class
        where TService2 : class
        where TImplementation : class, TService1, TService2 =>
        services.TryAddSingletonAs<TImplementation, TService1>().TryAddSingletonAs<TImplementation, TService2>();

    /// <inheritdoc cref="TryAddSingletonAs{TImplementation, TService1, TService2}(IServiceCollection)"/>
    public static IServiceCollection TryAddSingletonAs<TImplementation, TService1, TService2, TService3, TService4>(this IServiceCollection services)
        where TService1 : class
        where TService2 : class
        where TService3 : class
        where TService4 : class
        where TImplementation : class, TService1, TService2, TService3, TService4 =>
        services.TryAddSingletonAs<TImplementation, TService1, TService2>().TryAddSingletonAs<TImplementation, TService3, TService4>();

    /// <summary>Runs the registered singleton <typeparamref name="TImplementation"/> as a hosted service too.</summary>
    public static IServiceCollection AddHostedServiceAs<TImplementation>(this IServiceCollection services)
        where TImplementation : class, IHostedService
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddHostedService(static sp => sp.GetRequiredService<TImplementation>());
    }
}
