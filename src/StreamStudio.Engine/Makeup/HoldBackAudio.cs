using StreamStudio.Engine.Frontend;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// Keeps speech in step with a camera the makeup holds back: while any makeup filter shows its camera a picture late, every
/// microphone is moved later by the longest such hold-back, and each held camera's own sound by as long as that camera is
/// held back. The extra is added on top of whatever the source already had and taken off again when nothing is held back,
/// and it is never saved: a saved scene collection carries only the source's own offset, so a crash can't leave it behind.
/// </summary>
/// <remarks>
/// The filters report from the graphics thread; the sources are changed on the engine's main thread, as OBS Studio changes
/// them from its own.
/// </remarks>
internal static class HoldBackAudio
{
    private const string Category = "makeup";

    // Unversioned kinds of source that are a microphone.
    private static readonly HashSet<string> s_microphones = ["wasapi_input_capture", "coreaudio_input_capture", "pulse_input_capture"];

    // Checking again now and then, while something is held back, catches a microphone added since.
    private const long RecheckTicks = TimeSpan.TicksPerSecond * 2;

    // A filter that hasn't drawn for this long (switched off, or its camera no longer shown) holds nothing back.
    private const long StaleTicks = TimeSpan.TicksPerSecond / 2;

    private static readonly Lock s_gate = new();
    private static readonly Dictionary<object, (string Camera, long Delay, long Seen)> s_holders = [];
    private static Timer? s_timer;

    // Nanoseconds added to each source, by uuid. Main thread, and the save, which runs on the main thread too.
    private static readonly Dictionary<string, long> s_added = [];
    private static int s_queued;
    private static long s_lastCheck;

    /// <summary>
    /// Says that <paramref name="holder"/> holds back the source <paramref name="camera"/> (its uuid) by
    /// <paramref name="delay"/> nanoseconds, or with a delay of 0 that it no longer does. Any thread.
    /// </summary>
    public static void Report(object holder, string camera, long delay)
    {
        var now = DateTime.UtcNow.Ticks;
        var changed = false;
        lock (s_gate)
        {
            if (delay <= 0)
            {
                changed = s_holders.Remove(holder);
            }
            else
            {
                changed = !s_holders.TryGetValue(holder, out var was) || was.Camera != camera || was.Delay != delay
                    || now - Interlocked.Read(ref s_lastCheck) > RecheckTicks;
                s_holders[holder] = (camera, delay, now);
                s_timer ??= new Timer(static _ => Check(), null, 500, 500);
            }
        }

        if (changed)
        {
            Queue();
        }
    }

    // Now and then: a holder that has stopped drawing is let go of.
    private static void Check()
    {
        var now = DateTime.UtcNow.Ticks;
        lock (s_gate)
        {
            if (!s_holders.Values.Any(h => now - h.Seen > StaleTicks))
            {
                return;
            }
        }

        Queue();
    }

    private static void Queue()
    {
        if (Interlocked.Exchange(ref s_queued, 1) != 0)
        {
            return;
        }

        var dispatcher = EngineDispatcher.Instance;
        if (dispatcher is null)
        {
            Volatile.Write(ref s_queued, 0);
            return;
        }

        dispatcher.Post(static _ => Apply(), null);
    }

    /// <summary>A saved source's own sync offset: what libobs saved, less what this added. Main thread.</summary>
    public static void Unapply(nint saved)
    {
        if (saved == 0 || s_added.Count == 0)
        {
            return;
        }

        var uuid = Utf8.ReadOrNull(Obs.obs_data_get_string(saved, "uuid"));
        if (uuid is not null && s_added.TryGetValue(uuid, out var added) && added != 0)
        {
            Obs.obs_data_set_int(saved, "sync", Obs.obs_data_get_int(saved, "sync") - added);
        }
    }

    /// <summary>The same for every source in a saved list (a borrowed <c>obs_data_array_t</c>).</summary>
    public static void UnapplyAll(nint saved)
    {
        if (saved == 0 || s_added.Count == 0)
        {
            return;
        }

        var count = Obs.obs_data_array_count(saved);
        for (nuint i = 0; i < count; i++)
        {
            using var item = new DataRef(Obs.obs_data_array_item(saved, i));
            Unapply(item.Handle);
        }
    }

    /// <summary>
    /// How late the microphones go (the longest hold-back, as a microphone goes with whichever camera is shown) and how
    /// late each held camera's own sound goes (only as long as that camera is held back).
    /// </summary>
    internal static (long Microphones, Dictionary<string, long> Cameras) Delays(IEnumerable<(string Camera, long Delay)> holders)
    {
        long microphones = 0;
        var cameras = new Dictionary<string, long>();
        foreach (var (camera, delay) in holders)
        {
            microphones = Math.Max(microphones, delay);
            cameras[camera] = Math.Max(cameras.GetValueOrDefault(camera), delay);
        }

        return (microphones, cameras);
    }

    private static void Apply()
    {
        Volatile.Write(ref s_queued, 0);

        // A change queued while the engine closed can run after libobs has shut down, when there are no sources to touch.
        if (!Obs.obs_initialized())
        {
            return;
        }

        var now = DateTime.UtcNow.Ticks;
        Interlocked.Exchange(ref s_lastCheck, now);
        long delay;
        Dictionary<string, long> cameras;
        lock (s_gate)
        {
            foreach (var stale in s_holders.Where(h => now - h.Value.Seen > StaleTicks).Select(h => h.Key).ToList())
            {
                s_holders.Remove(stale);
            }

            (delay, cameras) = Delays(s_holders.Values.Select(h => (h.Camera, h.Delay)));
        }

        try
        {
            using var sources = ObsEnum.Sources();
            var seen = new HashSet<string>();
            var changed = 0;
            foreach (var source in sources)
            {
                var uuid = Utf8.ReadOrNull(Obs.obs_source_get_uuid(source));
                if (uuid is null)
                {
                    continue;
                }

                seen.Add(uuid);
                var kind = Utf8.ReadOrNull(Obs.obs_source_get_unversioned_id(source)) ?? "";
                var wanted = Math.Max(s_microphones.Contains(kind) ? delay : 0, cameras.GetValueOrDefault(uuid));
                var added = s_added.GetValueOrDefault(uuid);
                if (wanted == added)
                {
                    continue;
                }

                Obs.obs_source_set_sync_offset(source, Obs.obs_source_get_sync_offset(source) - added + wanted);
                changed++;
                if (wanted == 0)
                {
                    s_added.Remove(uuid);
                }
                else
                {
                    s_added[uuid] = wanted;
                }
            }

            if (changed > 0)
            {
                EngineLog.Current.Info(Category, delay > 0
                    ? $"A camera is held back up to {delay / 1_000_000} ms, so {changed} sound source(s) wait to match."
                    : $"Nothing is held back any more, so {changed} sound source(s) are back to their own timing.");
            }

            // A source that has gone took what was added with it.
            foreach (var uuid in s_added.Keys.Where(u => !seen.Contains(u)).ToList())
            {
                s_added.Remove(uuid);
            }
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, "Could not keep the microphones in step with the held-back camera.", ex);
        }
    }
}
