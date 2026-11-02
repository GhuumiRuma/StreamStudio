using Microsoft.Extensions.Logging;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Recording;

/// <summary>
/// Records a sound for the page she's on (0.13.0): the small recorder window opens, she records, trims and saves, and the
/// sound comes back as a WAV file for the page to add the way it adds any sound she picks.
/// </summary>
public interface ISoundRecorder
{
    /// <summary>The recorder window is open.</summary>
    bool IsOpen { get; }

    /// <summary>The recorder window opened or closed. Raised on any thread.</summary>
    event EventHandler? Changed;

    /// <summary>
    /// Opens the recorder and finishes when it closes: with the sound she saved (call <see cref="RecordedSound.Discard"/>
    /// when done with it), or null when she closed it without saving, it was already open (it's brought to the front), or
    /// <paramref name="cancellationToken"/> was cancelled. Throws when the window couldn't be opened.
    /// </summary>
    Task<RecordedSound?> RecordAsync(CancellationToken cancellationToken = default);

    /// <summary>Stream Studio is quitting: the recorder closes straight away and nothing is saved.</summary>
    void CloseForQuit();
}

/// <summary>The recorder window itself, drawn by the app.</summary>
public interface IRecorderWindowHost
{
    /// <summary>
    /// Shows the window for a recording session. It can be called on any thread and returns straight away. When the window
    /// is closed from outside the session, the host calls <see cref="RecorderSession.RequestClose"/> (or
    /// <see cref="RecorderSession.Cancel"/> when it has to go).
    /// </summary>
    void Open(RecorderSession session);

    /// <summary>Closes the window. It can be called on any thread, and when no window is open it does nothing.</summary>
    void Close();

    /// <summary>Brings the window to the front, for when she asks for it while it's open.</summary>
    void BringToFront();
}

/// <summary>
/// The recorder: one window at a time, listening to the devices she chose last time. What she records is kept in a
/// temporary folder until the page has added it to her library.
/// </summary>
public sealed class SoundRecorder : ISoundRecorder
{
    private static readonly TimeSpan LeftoverAge = TimeSpan.FromDays(1);

    private readonly IAudioInputFactory _factory;
    private readonly IAudioDeviceCatalog _catalog;
    private readonly IRecorderWindowHost _host;
    private readonly ISettingsService _settings;
    private readonly AppPaths _paths;
    private readonly TimeProvider _time;
    private readonly ILogger<SoundRecorder> _logger;
    private readonly object _gate = new();
    private RecorderSession? _session;
    private bool _stopped;

    public SoundRecorder(
        IAudioInputFactory factory,
        IAudioDeviceCatalog catalog,
        IRecorderWindowHost host,
        ISettingsService settings,
        AppPaths paths,
        TimeProvider time,
        ILogger<SoundRecorder> logger)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _factory = factory;
        _catalog = catalog;
        _host = host;
        _settings = settings;
        _paths = paths;
        _time = time;
        _logger = logger;
    }

    /// <summary>Where recordings wait to be added to her library. Each one has a folder of its own in here.</summary>
    public string RecordingsFolder => Path.Combine(_paths.RuntimeDir, "recordings");

    public bool IsOpen
    {
        get { lock (_gate) return _session is not null; }
    }

    public event EventHandler? Changed;

    public async Task<RecordedSound?> RecordAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        RecorderSession? session = null;
        lock (_gate)
        {
            if (_stopped)
            {
                return null;
            }

            if (_session is null)
            {
                var saved = _settings.Current.Recorder;
                session = _session = new RecorderSession(
                    _factory,
                    _catalog,
                    new RecorderSettings
                    {
                        MicrophoneId = saved.MicrophoneId,
                        SpeakersId = saved.SpeakersId,
                        UseMicrophone = saved.UseMicrophone,
                        UseSpeakers = saved.UseSpeakers,
                    },
                    RecordingsFolder,
                    _time,
                    Remember,
                    _logger);
            }
        }

        if (session is null)
        {
            BringToFront();
            return null;
        }

        try
        {
            using var registration = cancellationToken.Register(session.Cancel);
            _ = Task.Run(CleanUpOldRecordings, CancellationToken.None);
            _logger.LogInformation("Recorder opened");
            Changed?.Invoke(this, EventArgs.Empty);
            _host.Open(session);
            _ = StartAsync(session);
            return await session.Completion.ConfigureAwait(false);
        }
        finally
        {
            session.Dispose();
            try
            {
                _host.Close();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Couldn't close the recorder window");
            }

            // Only now can another recording begin, so its window can't be closed by the end of this one.
            lock (_gate)
            {
                if (ReferenceEquals(_session, session))
                {
                    _session = null;
                }
            }

            _logger.LogInformation("Recorder closed");
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public void CloseForQuit()
    {
        RecorderSession? session;
        lock (_gate)
        {
            _stopped = true;
            session = _session;
        }

        if (session is null)
        {
            return;
        }

        session.Cancel();
        try
        {
            _host.Close();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't close the recorder window while quitting");
        }
    }

    private async Task StartAsync(RecorderSession session)
    {
        try
        {
            await session.StartAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The recorder couldn't start listening");
        }
    }

    private void BringToFront()
    {
        try
        {
            _host.BringToFront();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't bring the recorder window to the front");
        }
    }

    /// <summary>Remembers which devices she chose, and whether each is on, for next time.</summary>
    private void Remember(RecorderSettings choices)
    {
        var saved = _settings.Current.Recorder;
        if (saved.MicrophoneId == choices.MicrophoneId
            && saved.SpeakersId == choices.SpeakersId
            && saved.UseMicrophone == choices.UseMicrophone
            && saved.UseSpeakers == choices.UseSpeakers)
        {
            return;
        }

        _settings.Update(s => s.Recorder = choices);
    }

    /// <summary>
    /// A recording is deleted as soon as the page has added it, so only ones left behind by Stream Studio stopping in the
    /// middle are still here after a day. Only folders this recorder made are looked at, and only their .wav files are
    /// removed.
    /// </summary>
    private void CleanUpOldRecordings()
    {
        try
        {
            if (!Directory.Exists(RecordingsFolder))
            {
                return;
            }

            var cutoff = _time.GetUtcNow().UtcDateTime - LeftoverAge;
            foreach (var folder in Directory.EnumerateDirectories(RecordingsFolder))
            {
                if (!IsRecordingFolderName(Path.GetFileName(folder)) || Directory.GetLastWriteTimeUtc(folder) > cutoff)
                {
                    continue;
                }

                try
                {
                    foreach (var file in Directory.EnumerateFiles(folder, "*.wav"))
                    {
                        File.Delete(file);
                    }

                    Directory.Delete(folder, recursive: false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Couldn't tidy up old recordings");
        }
    }

    internal static bool IsRecordingFolderName(string name) =>
        name.Length == 32 && name.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
