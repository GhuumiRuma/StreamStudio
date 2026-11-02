using System.Runtime.InteropServices;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Spike;

/// <summary>Spike only: the loudest peak (dBFS) one source produced while this meter was attached.</summary>
internal sealed unsafe class LevelProbe : IDisposable
{
    private readonly nint _volmeter;
    private GCHandle _self;
    private float _peak = float.NegativeInfinity;
    private long _updates;

    public LevelProbe(nint source)
    {
        _self = GCHandle.Alloc(this);
        _volmeter = Obs.obs_volmeter_create(ObsFaderType.Log);
        Obs.obs_volmeter_set_peak_meter_type(_volmeter, ObsPeakMeterType.Sample);
        Obs.obs_volmeter_add_callback(_volmeter, &OnLevels, GCHandle.ToIntPtr(_self));
        Obs.obs_volmeter_attach_source(_volmeter, source);
    }

    public float PeakDb => Volatile.Read(ref _peak);

    public long Updates => Interlocked.Read(ref _updates);

    public void Dispose()
    {
        Obs.obs_volmeter_remove_callback(_volmeter, &OnLevels, GCHandle.ToIntPtr(_self));
        Obs.obs_volmeter_detach_source(_volmeter);
        Obs.obs_volmeter_destroy(_volmeter);
        _self.Free();
    }

    /// <summary>Runs on libobs's audio thread.</summary>
    [UnmanagedCallersOnly]
    private static void OnLevels(nint param, float* magnitude, float* peak, float* inputPeak)
    {
        try
        {
            var probe = (LevelProbe)GCHandle.FromIntPtr(param).Target!;
            Interlocked.Increment(ref probe._updates);
            var loudest = Math.Max(peak[0], peak[1]);
            float current;
            do
            {
                current = Volatile.Read(ref probe._peak);
                if (!(loudest > current))
                {
                    break;
                }
            }
            while (Interlocked.CompareExchange(ref probe._peak, loudest, current) != current);
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error("spike", "A level update failed.", ex);
        }
    }
}
