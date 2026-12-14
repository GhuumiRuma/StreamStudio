using System.Runtime.InteropServices;
using StreamStudio.Engine.Contracts.FaceLooks;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// The video filter <c>streamstudio_makeup</c>, "Makeup and touch-up": it finds the faces in a camera (or any other
/// picture) and draws a look on them, live. Its settings are the look itself, as text (<c>look</c>, see
/// <see cref="FaceLook"/>), and two for the tracking: how steady it holds a face (<c>steadiness</c>) and how often it
/// looks for the faces (<c>rate</c>).
/// </summary>
/// <remarks>
/// libobs copies the type info when it is registered; the strings it points to are permanent. Nothing in here may let an
/// exception reach libobs.
/// </remarks>
internal static unsafe class MakeupFilter
{
    public const string Id = MakeupFilterSettings.Kind;
    private const string DisplayName = "Makeup and touch-up";
    private const string Category = "makeup";

    private static bool s_registered;
    private static int s_failures;

    /// <summary>Registers the filter type with libobs. Call once, after the plugins have loaded.</summary>
    public static void Register()
    {
        if (s_registered)
        {
            return;
        }

        try
        {
            var info = new ObsSourceInfo
            {
                Id = Utf8.Permanent(Id),
                Type = ObsSourceType.Filter,
                OutputFlags = ObsConst.SourceVideo,
                GetName = (nint)(delegate* unmanaged<nint, nint>)&OnGetName,
                Create = (nint)(delegate* unmanaged<nint, nint, nint>)&OnCreate,
                Destroy = (nint)(delegate* unmanaged<nint, void>)&OnDestroy,
                GetDefaults = (nint)(delegate* unmanaged<nint, void>)&OnGetDefaults,
                Update = (nint)(delegate* unmanaged<nint, nint, void>)&OnUpdate,
                VideoRender = (nint)(delegate* unmanaged<nint, nint, void>)&OnVideoRender,
                FilterVideo = (nint)(delegate* unmanaged<nint, nint, nint>)&OnFilterVideo,
            };
            Obs.obs_register_source_s(&info, (nuint)sizeof(ObsSourceInfo));
            s_registered = true;
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, "Could not register the makeup filter.", ex);
        }
    }

    [UnmanagedCallersOnly]
    private static nint OnGetName(nint typeData) => Utf8.Permanent(DisplayName);

    [UnmanagedCallersOnly]
    private static nint OnCreate(nint settings, nint source)
    {
        MakeupInstance? instance = null;
        try
        {
            instance = new MakeupInstance(source);
            instance.Update(settings);
            return GCHandle.ToIntPtr(GCHandle.Alloc(instance));
        }
        catch (Exception ex)
        {
            instance?.Dispose();
            EngineLog.Current.Error(Category, "Could not create the makeup filter.", ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static void OnDestroy(nint data)
    {
        try
        {
            if (data == 0)
            {
                return;
            }

            var handle = GCHandle.FromIntPtr(data);
            try
            {
                (handle.Target as MakeupInstance)?.Dispose();
            }
            finally
            {
                handle.Free();
            }
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, "Could not close the makeup filter cleanly.", ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnGetDefaults(nint settings)
    {
        try
        {
            Obs.obs_data_set_default_string(settings, MakeupFilterSettings.LookKey, new FaceLook().ToJson());
            Obs.obs_data_set_default_double(settings, MakeupFilterSettings.SteadinessKey, MakeupSettings.DefaultSteadiness);
            Obs.obs_data_set_default_double(settings, MakeupFilterSettings.RateKey, MakeupSettings.DefaultRate);
            Obs.obs_data_set_default_bool(settings, MakeupFilterSettings.HoldBackKey, MakeupFilterSettings.DefaultHoldBack);
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, "Could not set the makeup filter's defaults.", ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnUpdate(nint data, nint settings)
    {
        try
        {
            Instance(data)?.Update(settings);
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, "Could not change the makeup filter's settings.", ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnVideoRender(nint data, nint effect)
    {
        try
        {
            Instance(data)?.Render();
        }
        catch (Exception ex)
        {
            // This runs for every picture, so say so for the first one and then now and then.
            if (Interlocked.Increment(ref s_failures) % 1000 == 1)
            {
                EngineLog.Current.Error(Category, "The makeup filter failed while drawing.", ex);
            }
        }
    }

    // libobs hands a camera's (or any other source that makes its own pictures) newest picture to each filter on it once, on
    // the graphics thread, just before it is first drawn. The picture is passed on untouched; the filter only counts it.
    [UnmanagedCallersOnly]
    private static nint OnFilterVideo(nint data, nint frame)
    {
        try
        {
            Instance(data)?.NewPicture();
        }
        catch (Exception ex)
        {
            if (Interlocked.Increment(ref s_failures) % 1000 == 1)
            {
                EngineLog.Current.Error(Category, "The makeup filter failed while taking a new picture.", ex);
            }
        }

        return frame;
    }

    private static MakeupInstance? Instance(nint data) =>
        data == 0 ? null : GCHandle.FromIntPtr(data).Target as MakeupInstance;
}
