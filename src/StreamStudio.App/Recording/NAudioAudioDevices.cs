using Microsoft.Extensions.Logging;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Sounds.Recorder;

namespace StreamStudio.App.Recording;

/// <summary>
/// The microphones and the speakers or headphones Windows has, and listening to them through Windows' audio system
/// (WASAPI, with NAudio). A microphone is listened to as it is. Speakers are listened to by "loopback": it hears what the
/// PC plays to them, without a microphone. Sound only passes through to the recorder; nothing here keeps or logs it.
/// </summary>
internal sealed class NAudioAudioDevices(TimeProvider time, ILogger<NAudioAudioDevices> logger) : IAudioDeviceCatalog, IAudioInputFactory
{
    // Windows' own error numbers, which are what NAudio's exceptions carry.
    private const int AccessDeniedCode = unchecked((int)0x80070005);
    private const int NotFoundCode = unchecked((int)0x80070490);
    private const int DeviceInUseCode = unchecked((int)0x8889000A);
    private const int DeviceInvalidatedCode = unchecked((int)0x88890004);
    private const int UnitsPerSecond = 10_000_000;

    /// <summary>A device's stamp is only trusted when it's this close to now (in tenths of a microsecond): speakers' are a fraction of a second ahead.</summary>
    private const long TrustedStampRange = 5L * UnitsPerSecond;

    private static readonly Guid FloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");

    public IReadOnlyList<AudioDeviceInfo> Microphones() => List(DataFlow.Capture);

    public IReadOnlyList<AudioDeviceInfo> Speakers() => List(DataFlow.Render);

    public IAudioInput Open(RecorderSource source, string? deviceId)
    {
        var flow = source == RecorderSource.Speakers ? DataFlow.Render : DataFlow.Capture;
        MMDevice? device = null;
        WasapiRecorder? recorder = null;
        try
        {
            device = Find(flow, deviceId);
            var builder = new WasapiRecorderBuilder().WithDevice(device);
            if (source == RecorderSource.Speakers)
            {
                builder = builder.WithLoopbackCapture();
            }

            recorder = builder.Build();
            var format = Describe(recorder.WaveFormat);
            if (!format.IsSupported)
            {
                throw new AudioInputException(AudioInputProblem.Failed, "The device hands over sound in a form that can't be recorded.");
            }

            var input = new NAudioInput(recorder, device, format, DeviceName(recorder), time, logger);
            recorder = null;
            device = null;
            return input;
        }
        catch (AudioInputException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var problem = Classify(ex) ?? AudioInputProblem.Failed;
            logger.LogWarning(ex, "Couldn't open the {Source} to record from it ({Problem}, code {Code:X8})", source, problem, ex.HResult);
            throw new AudioInputException(problem, null, ex);
        }
        finally
        {
            DisposeQuietly(recorder);
            DisposeQuietly(device);
        }
    }

    private IReadOnlyList<AudioDeviceInfo> List(DataFlow flow)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            string? defaultId = null;
            if (enumerator.TryGetDefaultAudioEndpoint(flow, Role.Multimedia, out var standard) && standard is not null)
            {
                using (standard)
                {
                    defaultId = standard.ID;
                }
            }

            using var devices = enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active);
            var list = new List<AudioDeviceInfo>(devices.Count);
            for (var i = 0; i < devices.Count; i++)
            {
                try
                {
                    using var device = devices[i];
                    var id = device.ID;
                    list.Add(new AudioDeviceInfo(id, device.FriendlyName, string.Equals(id, defaultId, StringComparison.Ordinal)));
                }
                catch (Exception ex)
                {
                    // One odd device shouldn't hide the others.
                    logger.LogDebug(ex, "Couldn't read one of the {Flow} devices", flow);
                }
            }

            return list;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Couldn't list the {Flow} devices", flow);
            return [];
        }
    }

    /// <summary>The device to listen to, which is the one Windows uses when <paramref name="deviceId"/> is null.</summary>
    private static MMDevice Find(DataFlow flow, string? deviceId)
    {
        using var enumerator = new MMDeviceEnumerator();
        if (string.IsNullOrEmpty(deviceId))
        {
            if (enumerator.TryGetDefaultAudioEndpoint(flow, Role.Multimedia, out var standard) && standard is not null)
            {
                return standard;
            }

            throw new AudioInputException(AudioInputProblem.NoDevice);
        }

        MMDevice device;
        try
        {
            device = enumerator.GetDevice(deviceId);
        }
        catch (Exception ex)
        {
            throw new AudioInputException(AudioInputProblem.NoDevice, null, ex);
        }

        try
        {
            if (device.State != DeviceState.Active || device.DataFlow != flow)
            {
                throw new AudioInputException(AudioInputProblem.NoDevice);
            }

            return device;
        }
        catch
        {
            DisposeQuietly(device);
            throw;
        }
    }

    private static CaptureFormat Describe(WaveFormat format)
    {
        var isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat
            || (format is WaveFormatExtensible extensible && extensible.SubFormat == FloatSubFormat);
        return new CaptureFormat(format.SampleRate, format.Channels, format.BitsPerSample, isFloat);
    }

    private static string DeviceName(WasapiRecorder recorder)
    {
        try
        {
            return recorder.DeviceFriendlyName ?? string.Empty;
        }
        catch (Exception)
        {
            // A device that has just gone has no name to read.
            return string.Empty;
        }
    }

    /// <summary>What went wrong, from Windows' own error, or null when it isn't one of the known ones.</summary>
    private static AudioInputProblem? Classify(Exception exception)
    {
        for (var ex = exception; ex is not null; ex = ex.InnerException)
        {
            switch (ex)
            {
                case AudioInputException known:
                    return known.Problem;
                case UnauthorizedAccessException:
                    return AudioInputProblem.AccessDenied;
                case AudioDeviceInUseException:
                    return AudioInputProblem.InUse;
            }

            switch (ex.HResult)
            {
                case AccessDeniedCode:
                    return AudioInputProblem.AccessDenied;
                case DeviceInUseCode:
                    return AudioInputProblem.InUse;
                case NotFoundCode or DeviceInvalidatedCode:
                    return AudioInputProblem.NoDevice;
            }
        }

        return null;
    }

    private static void DisposeQuietly(IDisposable? disposable, ILogger? logger = null)
    {
        try
        {
            disposable?.Dispose();
        }
        catch (Exception ex)
        {
            // Closing a device that's already gone isn't worth reporting.
            logger?.LogDebug(ex, "Couldn't close a device that was already gone");
        }
    }

    /// <summary>Tenths of a microsecond on the clock devices stamp their sound with.</summary>
    private static long Units(TimeProvider time) => (long)((Int128)time.GetTimestamp() * UnitsPerSecond / time.TimestampFrequency);

    /// <summary>One device being listened to. Its sound goes straight on to whoever asked for it.</summary>
    private sealed class NAudioInput : IAudioInput
    {
        private readonly object _gate = new();
        private readonly WasapiRecorder _recorder;
        private readonly MMDevice _device;
        private readonly TimeProvider _time;
        private readonly ILogger _logger;
        private bool _started;
        private bool _closed;
        private bool _disposed;

        // Not behind _gate: the device's own thread reads it while a stop here waits for that thread to finish.
        private volatile bool _stopRequested;

        public NAudioInput(WasapiRecorder recorder, MMDevice device, CaptureFormat format, string deviceName, TimeProvider time, ILogger logger)
        {
            _recorder = recorder;
            _device = device;
            _time = time;
            _logger = logger;
            Format = format;
            DeviceName = deviceName;
            _recorder.DataAvailable += OnData;
            _recorder.RecordingStopped += OnRecordingStopped;
        }

        public CaptureFormat Format { get; }

        public string DeviceName { get; }

        public event AudioPacketHandler? Packet;

        public event Action<AudioInputProblem?>? Stopped;

        public void Start()
        {
            lock (_gate)
            {
                if (_closed || _started)
                {
                    return;
                }

                try
                {
                    _recorder.StartRecording();
                    _started = true;
                }
                catch (Exception ex)
                {
                    _stopRequested = true;
                    var problem = Classify(ex) ?? AudioInputProblem.Failed;
                    throw new AudioInputException(problem, null, ex);
                }
            }
        }

        public void Stop()
        {
            lock (_gate)
            {
                if (_closed)
                {
                    return;
                }

                _closed = true;
                _stopRequested = true;
                StopQuietly();
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _closed = true;
                _stopRequested = true;
                StopQuietly();
                _recorder.DataAvailable -= OnData;
                _recorder.RecordingStopped -= OnRecordingStopped;
                DisposeQuietly(_recorder, _logger);
                DisposeQuietly(_device, _logger);
            }
        }

        private void StopQuietly()
        {
            if (!_started)
            {
                return;
            }

            _started = false;
            try
            {
                _recorder.StopRecording();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Couldn't stop listening to a device");
            }
        }

        /// <summary>A piece of sound, on the device's own thread. Windows calls this twice for every real piece; the second is empty.</summary>
        private void OnData(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)
        {
            if (_stopRequested || buffer.Length == 0)
            {
                return;
            }

            var handler = Packet;
            if (handler is null)
            {
                return;
            }

            try
            {
                var frames = AudioConverter.FrameCount(Format, buffer.Length);
                if (frames == 0)
                {
                    return;
                }

                var now = Units(_time);
                var length = (long)frames * UnitsPerSecond / Format.SampleRate;
                var stamped = qpcPosition != 0
                    && (flags & AudioClientBufferFlags.TimestampError) == 0
                    && Math.Abs(now - qpcPosition) < TrustedStampRange;

                // Windows says when each piece was heard; that keeps the speakers and the microphone lined up the way
                // they were heard. Without a usable stamp, it was heard about one piece ago.
                var at = stamped ? qpcPosition : now - length;
                handler(
                    buffer,
                    at,
                    (flags & AudioClientBufferFlags.Silent) != 0,
                    (flags & AudioClientBufferFlags.DataDiscontinuity) != 0);
            }
            catch (Exception ex)
            {
                // Never let anything escape onto the device's thread: that would end the program.
                _logger.LogDebug(ex, "Couldn't pass on some sound");
            }
        }

        private void OnRecordingStopped(object? sender, StoppedEventArgs e)
        {
            if (_stopRequested)
            {
                return;
            }

            try
            {
                var problem = e.Exception is null ? null : Classify(e.Exception);

                // A device that went away is "lost" here; the others keep what Windows said.
                var lost = problem is null or AudioInputProblem.NoDevice or AudioInputProblem.Failed;
                Stopped?.Invoke(lost ? AudioInputProblem.Lost : problem);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Couldn't pass on that a device stopped");
            }
        }
    }
}
