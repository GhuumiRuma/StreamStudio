using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;

namespace StreamStudio.Overlay;

public static class OverlayRegistration
{
    internal static int SelectedPort { get; private set; }

    /// <summary>Registers the overlay hub (<see cref="IStudioEvents"/>, <see cref="IOverlayInfo"/>) and its background services.</summary>
    public static IServiceCollection AddStreamStudioOverlay(this IServiceCollection services)
    {
        services.TryAddSingleton<OverlayHub>();
        services.TryAddSingleton<IStudioEvents>(sp => sp.GetRequiredService<OverlayHub>());
        services.TryAddSingleton<IConfirmedSoundPlayback>(sp => sp.GetRequiredService<OverlayHub>());
        services.TryAddSingleton<IOverlayInfo>(sp => sp.GetRequiredService<OverlayHub>());
        services.TryAddSingleton<IOverlayFeed>(sp => sp.GetRequiredService<OverlayHub>());
        services.AddHostedService(sp => sp.GetRequiredService<OverlayHub>());
        return services;
    }

    /// <summary>Picks the overlay port at startup: the saved one when it is free, otherwise a free loopback port.</summary>
    public static int SelectPort(IServiceProvider services)
    {
        var preferredPort = services.GetService<ISettingsService>()?.Current.Overlay.Port ?? new OverlaySettings().Port;
        SelectedPort = SelectPort(preferredPort);
        return SelectedPort;
    }

    /// <summary>Picks the overlay port at startup: the saved one when it is free, otherwise a free loopback port.</summary>
    public static int SelectPort(int preferredPort)
    {
        if (IsLoopbackPortFree(preferredPort))
        {
            SelectedPort = preferredPort;
            return SelectedPort;
        }

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        SelectedPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        return SelectedPort;
    }

    private static bool IsLoopbackPortFree(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }
}
