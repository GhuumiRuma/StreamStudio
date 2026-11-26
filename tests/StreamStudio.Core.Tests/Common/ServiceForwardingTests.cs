using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StreamStudio.Core.Common;

namespace StreamStudio.Core.Tests.Common;

public sealed class ServiceForwardingTests
{
    [Fact]
    public void Every_forwarded_service_is_the_one_registered_object()
    {
        var services = new ServiceCollection().AddSingleton<Both>().AddSingletonAs<Both, IFirst, ISecond>();
        using var provider = services.BuildServiceProvider();

        var both = provider.GetRequiredService<Both>();
        Assert.Same(both, provider.GetRequiredService<IFirst>());
        Assert.Same(both, provider.GetRequiredService<ISecond>());
    }

    [Fact]
    public void A_service_registered_first_is_left_alone_by_a_try()
    {
        var first = new Other();
        var services = new ServiceCollection().AddSingleton<IFirst>(first).AddSingleton<Both>().TryAddSingletonAs<Both, IFirst, ISecond>();
        using var provider = services.BuildServiceProvider();

        Assert.Same(first, provider.GetRequiredService<IFirst>());
        Assert.Same(provider.GetRequiredService<Both>(), provider.GetRequiredService<ISecond>());
    }

    [Fact]
    public void The_registered_object_runs_as_a_hosted_service_once()
    {
        var services = new ServiceCollection().AddSingleton<Both>().AddHostedServiceAs<Both>().AddHostedServiceAs<Both>();
        using var provider = services.BuildServiceProvider();

        Assert.Same(provider.GetRequiredService<Both>(), Assert.Single(provider.GetServices<IHostedService>()));
    }

    public interface IFirst;

    public interface ISecond;

    private sealed class Other : IFirst;

    private sealed class Both : IFirst, ISecond, IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}