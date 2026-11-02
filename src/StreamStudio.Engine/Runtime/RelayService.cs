using System.Runtime.InteropServices;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Runtime;

/// <summary>
/// A minimal libobs streaming service, <c>streamstudio_relay</c>: it just hands <c>rtmp_output</c> the server
/// and key of Stream Studio's local relay. OBS Studio gets these from its rtmp-services plugin, which the engine
/// never loads (it downloads service updates from the internet).
/// </summary>
/// <remarks>
/// libobs copies the type info when it's registered; the strings it points to are permanent. Create a new
/// service for each stream rather than updating one in use: rtmp-stream reads the connect info on its own thread.
/// </remarks>
internal static unsafe class RelayService
{
    public const string Id = "streamstudio_relay";
    private const string Category = "relay-service";

    private static bool s_registered;

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceData
    {
        public nint Server;
        public nint Key;
    }

    /// <summary>Registers the service type with libobs. Call once, after the plugins have loaded.</summary>
    public static void Register()
    {
        if (s_registered)
        {
            return;
        }

        var info = new ObsServiceInfo
        {
            Id = Utf8.Permanent(Id),
            GetName = (nint)(delegate* unmanaged<nint, nint>)&OnGetName,
            Create = (nint)(delegate* unmanaged<nint, nint, nint>)&OnCreate,
            Destroy = (nint)(delegate* unmanaged<nint, void>)&OnDestroy,
            Update = (nint)(delegate* unmanaged<nint, nint, void>)&OnUpdate,
            GetOutputType = (nint)(delegate* unmanaged<nint, nint>)&OnGetOutputType,
            GetProtocol = (nint)(delegate* unmanaged<nint, nint>)&OnGetProtocol,
            GetConnectInfo = (nint)(delegate* unmanaged<nint, uint, nint>)&OnGetConnectInfo,
            CanTryToConnect = (nint)(delegate* unmanaged<nint, byte>)&OnCanTryToConnect,
        };
        Obs.obs_register_service_s(&info, (nuint)sizeof(ObsServiceInfo));
        s_registered = true;
    }

    /// <summary>
    /// Creates a service pointing at <paramref name="server"/> with <paramref name="key"/>. Returns a new reference
    /// (release with <c>obs_service_release</c>). The key is registered with the log masker first.
    /// </summary>
    public static nint Create(string server, string key)
    {
        RegisterSecret(key);
        var settings = Obs.obs_data_create();
        try
        {
            Obs.obs_data_set_string(settings, "server", server);
            Obs.obs_data_set_string(settings, "key", key);
            return Obs.obs_service_create(Id, "Stream Studio relay", settings, 0);
        }
        finally
        {
            Obs.obs_data_release(settings);
        }
    }

    /// <summary>Masks the secret part of a relay key (<c>live?user=…&amp;pass=SECRET</c>) or the whole key.</summary>
    internal static void RegisterSecret(string key)
    {
        var masker = EngineLog.Current.Masker;
        var pass = key.IndexOf("pass=", StringComparison.OrdinalIgnoreCase);
        if (pass >= 0)
        {
            var value = key[(pass + 5)..];
            var end = value.IndexOf('&');
            masker.Register(end >= 0 ? value[..end] : value);
        }
        else
        {
            masker.Register(key);
        }
    }

    [UnmanagedCallersOnly]
    private static nint OnGetName(nint typeData) => Utf8.Permanent("Stream Studio relay");

    [UnmanagedCallersOnly]
    private static nint OnCreate(nint settings, nint service)
    {
        try
        {
            var data = (ServiceData*)NativeMemory.AllocZeroed((nuint)sizeof(ServiceData));
            Apply(data, settings);
            return (nint)data;
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, "Could not create the relay service.", ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static void OnDestroy(nint data)
    {
        if (data == 0)
        {
            return;
        }

        var service = (ServiceData*)data;
        Utf8.Free(service->Server);
        Utf8.Free(service->Key);
        NativeMemory.Free(service);
    }

    [UnmanagedCallersOnly]
    private static void OnUpdate(nint data, nint settings)
    {
        try
        {
            if (data != 0)
            {
                Apply((ServiceData*)data, settings);
            }
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, "Could not update the relay service.", ex);
        }
    }

    [UnmanagedCallersOnly]
    private static nint OnGetOutputType(nint data) => Utf8.Permanent("rtmp_output");

    [UnmanagedCallersOnly]
    private static nint OnGetProtocol(nint data) => Utf8.Permanent("RTMP");

    [UnmanagedCallersOnly]
    private static nint OnGetConnectInfo(nint data, uint type)
    {
        if (data == 0)
        {
            return 0;
        }

        var service = (ServiceData*)data;
        return type switch
        {
            ObsConst.ConnectInfoServerUrl => service->Server,
            ObsConst.ConnectInfoStreamKey => service->Key,
            _ => 0,
        };
    }

    [UnmanagedCallersOnly]
    private static byte OnCanTryToConnect(nint data) =>
        data != 0 && ((ServiceData*)data)->Server != 0 && *(byte*)((ServiceData*)data)->Server != 0 ? (byte)1 : (byte)0;

    private static void Apply(ServiceData* data, nint settings)
    {
        var server = Utf8.Read(Obs.obs_data_get_string(settings, "server")).Trim();
        var key = Utf8.Read(Obs.obs_data_get_string(settings, "key")).Trim();
        if (key.Length > 0)
        {
            RegisterSecret(key);
        }

        var oldServer = data->Server;
        var oldKey = data->Key;
        data->Server = Utf8.Allocate(server);
        data->Key = Utf8.Allocate(key);
        Utf8.Free(oldServer);
        Utf8.Free(oldKey);
    }
}
