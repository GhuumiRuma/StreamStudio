using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Recording;

/// <summary>The recorder as a page uses it: ask for a sound, get a file back or nothing.</summary>
public sealed class SoundRecorderTests : IDisposable
{
    private const int Rate = RecordingTimeline.Rate;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-recorder-root-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly FakeAudioInputFactory _factory = new();
    private readonly FakeAudioCatalog _catalog = new();
    private readonly FakeRecorderHost _host = new();
    private readonly RecorderTestSettings _settings = new();
    private readonly AppPaths _paths;
    private readonly SoundRecorder _recorder;

    public SoundRecorderTests()
    {
        _paths = AppPaths.ForRoot(_root);
        _recorder = NewRecorder();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task A_recording_goes_from_the_window_to_the_page_as_a_file()
    {
        var changes = 0;
        _recorder.Changed += (_, _) => Interlocked.Increment(ref changes);
        var (recording, session) = Open();
        Assert.True(_recorder.IsOpen);
        Assert.Equal(1, _host.Opens);
        var mic = ListeningToMicrophone();

        session.Record();
        Hear(mic, 1);
        _time.Advance(TimeSpan.FromSeconds(1));
        session.Stop();
        await session.SaveAsync();
        var sound = await recording;

        Assert.NotNull(sound);
        try
        {
            Assert.StartsWith(_recorder.RecordingsFolder + Path.DirectorySeparatorChar, sound.FilePath);
            Assert.True(File.Exists(sound.FilePath));
            Assert.False(_recorder.IsOpen);
            Assert.Equal(1, _host.Closed);
            Assert.Equal(2, Volatile.Read(ref changes));
        }
        finally
        {
            sound.Discard();
        }

        Assert.False(File.Exists(sound.FilePath));
    }

    [Fact]
    public async Task Asking_again_while_the_recorder_is_open_brings_it_to_the_front()
    {
        var (first, session) = Open();

        var second = await _recorder.RecordAsync();

        Assert.Null(second);
        Assert.Equal(1, _host.BroughtToFront);
        Assert.Equal(1, _host.Opens);
        Assert.True(_recorder.IsOpen);

        session.Cancel();

        Assert.Null(await first);
    }

    [Fact]
    public async Task Closing_the_window_without_saving_gives_nothing_back()
    {
        var (recording, session) = Open();

        Assert.True(session.RequestClose());

        Assert.Null(await recording);
        Assert.False(_recorder.IsOpen);
        Assert.Equal(1, _host.Closed);
    }

    [Fact]
    public async Task Cancelling_closes_the_recorder_and_gives_nothing_back()
    {
        using var cancel = new CancellationTokenSource();
        var (recording, _) = Open(cancel.Token);
        Assert.True(_recorder.IsOpen);

        await cancel.CancelAsync();

        Assert.Null(await recording);
        Assert.False(_recorder.IsOpen);
        Assert.Equal(1, _host.Closed);
    }

    [Fact]
    public async Task A_request_that_is_already_cancelled_opens_nothing()
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        Assert.Null(await _recorder.RecordAsync(cancel.Token));

        Assert.Equal(0, _host.Opens);
        Assert.False(_recorder.IsOpen);
    }

    [Fact]
    public async Task Quitting_closes_the_recorder_at_once_and_it_does_not_open_again()
    {
        var (recording, _) = Open();

        _recorder.CloseForQuit();

        Assert.Null(await recording);
        Assert.True(_host.Closed >= 1);
        var opens = _host.Opens;

        Assert.Null(await _recorder.RecordAsync());

        Assert.Equal(opens, _host.Opens);
    }

    [Fact]
    public async Task Quitting_before_the_recorder_was_opened_stops_it_opening()
    {
        _recorder.CloseForQuit();

        Assert.Null(await _recorder.RecordAsync());

        Assert.Equal(0, _host.Opens);
        Assert.False(_recorder.IsOpen);
    }

    [Fact]
    public async Task Her_choices_are_remembered_and_used_next_time()
    {
        var (first, session) = Open();
        SessionRig.WaitFor(() => session.View.CanRecord, "the recorder to be listening");
        Assert.Equal(0, _settings.Updates);

        await session.SetEnabledAsync(RecorderSource.Speakers, false);
        await session.SelectDeviceAsync(RecorderSource.Microphone, "mic-b");

        Assert.False(_settings.Current.Recorder.UseSpeakers);
        Assert.Equal("mic-b", _settings.Current.Recorder.MicrophoneId);
        Assert.Equal(2, _settings.Updates);
        Assert.True(session.RequestClose());
        Assert.Null(await first);

        var (second, next) = Open();
        SessionRig.WaitFor(() => next.View.CanRecord, "the recorder to be listening again");

        Assert.False(next.View.Speakers.On);
        Assert.Equal("mic-b", _factory.Latest(RecorderSource.Microphone).DeviceId);
        Assert.Equal(1, _factory.Opened(RecorderSource.Speakers));
        Assert.Equal(2, _host.Opens);

        next.Cancel();

        Assert.Null(await second);
    }

    [Fact]
    public async Task Turning_a_source_back_on_is_remembered_too()
    {
        var (recording, session) = Open();
        SessionRig.WaitFor(() => session.View.CanRecord, "the recorder to be listening");

        await session.SetEnabledAsync(RecorderSource.Microphone, false);
        await session.SetEnabledAsync(RecorderSource.Microphone, true);

        Assert.True(_settings.Current.Recorder.UseMicrophone);
        Assert.Equal(2, _settings.Updates);

        session.Cancel();
        await recording;
    }

    [Fact]
    public async Task The_session_gets_a_copy_of_her_choices_not_the_settings_themselves()
    {
        _settings.Current.Recorder.MicrophoneId = "mic-b";
        var saved = _settings.Current.Recorder;
        var (recording, session) = Open();
        SessionRig.WaitFor(() => session.View.CanRecord, "the recorder to be listening");

        await session.SetEnabledAsync(RecorderSource.Speakers, false);

        Assert.NotSame(saved, _settings.Current.Recorder);
        Assert.True(saved.UseSpeakers);
        Assert.Equal("mic-b", saved.MicrophoneId);

        session.Cancel();
        await recording;
    }

    [Fact]
    public async Task A_window_that_cannot_open_is_reported_and_the_recorder_can_be_used_again()
    {
        _host.OpenFails = new InvalidOperationException("No window.");

        await Assert.ThrowsAsync<InvalidOperationException>(() => _recorder.RecordAsync());

        Assert.False(_recorder.IsOpen);
        Assert.Equal(1, _host.Closed);

        _host.OpenFails = null;
        var (recording, session) = Open();

        Assert.True(_recorder.IsOpen);

        session.Cancel();

        Assert.Null(await recording);
        Assert.False(_recorder.IsOpen);
    }

    [Fact]
    public void Recordings_wait_in_the_runtime_folder()
    {
        Assert.Equal(Path.Combine(_paths.RuntimeDir, "recordings"), _recorder.RecordingsFolder);
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef", true)]
    [InlineData("0123456789ABCDEF0123456789ABCDEF", false)]
    [InlineData("0123456789abcdef0123456789abcde", false)]
    [InlineData("0123456789abcdef0123456789abcdef0", false)]
    [InlineData("g123456789abcdef0123456789abcdef", false)]
    [InlineData("", false)]
    [InlineData("my recordings", false)]
    public void Only_folders_the_recorder_made_are_recognised(string name, bool expected)
    {
        Assert.Equal(expected, SoundRecorder.IsRecordingFolderName(name));
    }

    [Fact]
    public async Task Recordings_left_behind_for_more_than_a_day_are_tidied_up_and_nothing_else_is_touched()
    {
        var folder = _recorder.RecordingsFolder;
        var old = Leftover(folder, Guid.NewGuid().ToString("N"), TimeSpan.FromDays(2), "a.wav");
        var recent = Leftover(folder, Guid.NewGuid().ToString("N"), TimeSpan.FromHours(2), "b.wav");
        var hers = Leftover(folder, "my-own-folder", TimeSpan.FromDays(30), "c.wav");
        var mixed = Leftover(folder, Guid.NewGuid().ToString("N"), TimeSpan.FromDays(2), "d.wav", "keep.txt");

        var (recording, session) = Open();
        SessionRig.WaitFor(() => !Directory.Exists(old) && !File.Exists(Path.Combine(mixed, "d.wav")), "the old recordings to be tidied up");

        Assert.True(File.Exists(Path.Combine(recent, "b.wav")));
        Assert.True(File.Exists(Path.Combine(hers, "c.wav")));
        Assert.True(File.Exists(Path.Combine(mixed, "keep.txt")));

        session.Cancel();
        await recording;
    }

    [Fact]
    public void Every_part_it_needs_must_be_given()
    {
        var log = NullLogger<SoundRecorder>.Instance;

        Assert.Throws<ArgumentNullException>(() => new SoundRecorder(null!, _catalog, _host, _settings, _paths, _time, log));
        Assert.Throws<ArgumentNullException>(() => new SoundRecorder(_factory, null!, _host, _settings, _paths, _time, log));
        Assert.Throws<ArgumentNullException>(() => new SoundRecorder(_factory, _catalog, null!, _settings, _paths, _time, log));
        Assert.Throws<ArgumentNullException>(() => new SoundRecorder(_factory, _catalog, _host, null!, _paths, _time, log));
        Assert.Throws<ArgumentNullException>(() => new SoundRecorder(_factory, _catalog, _host, _settings, null!, _time, log));
        Assert.Throws<ArgumentNullException>(() => new SoundRecorder(_factory, _catalog, _host, _settings, _paths, null!, log));
        Assert.Throws<ArgumentNullException>(() => new SoundRecorder(_factory, _catalog, _host, _settings, _paths, _time, null!));
    }

    private SoundRecorder NewRecorder() =>
        new(_factory, _catalog, _host, _settings, _paths, _time, NullLogger<SoundRecorder>.Instance);

    /// <summary>Opens the recorder; the window is opened by the time the call returns.</summary>
    private (Task<RecordedSound?> Recording, RecorderSession Session) Open(CancellationToken cancellationToken = default)
    {
        var recording = _recorder.RecordAsync(cancellationToken);
        return (recording, _host.Last);
    }

    private FakeAudioInput ListeningToMicrophone()
    {
        FakeAudioInput? mic = null;
        SessionRig.WaitFor(
            () =>
            {
                mic = _factory.Inputs.LastOrDefault(i => i.Source == RecorderSource.Microphone);
                return mic is { StartCalls: > 0 };
            },
            "the microphone to be listened to");
        return mic!;
    }

    /// <summary>A second of a tone, in pieces of 10 milliseconds, starting now.</summary>
    private void Hear(FakeAudioInput input, double seconds)
    {
        var start = _time.GetTimestamp();
        var stereo = Tone.Stereo(Rate, 440, 0.3, seconds);
        var chunk = Rate / 100;
        for (var from = 0; from < stereo.Length / 2; from += chunk)
        {
            var count = Math.Min(chunk, stereo.Length / 2 - from);
            input.Send(stereo.AsSpan(from * 2, count * 2).ToArray(), start + (long)from * 10_000_000 / Rate);
        }
    }

    /// <summary>A recording folder with files in it, last touched <paramref name="age"/> ago.</summary>
    private static string Leftover(string recordings, string name, TimeSpan age, params string[] files)
    {
        var folder = Path.Combine(recordings, name);
        Directory.CreateDirectory(folder);
        foreach (var file in files)
        {
            File.WriteAllText(Path.Combine(folder, file), "left behind");
        }

        Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow - age);
        return folder;
    }
}
