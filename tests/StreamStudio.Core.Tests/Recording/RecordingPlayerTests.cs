using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Tests.Engine;

namespace StreamStudio.Core.Tests.Recording;

/// <summary>
/// Playing a recording for a preview: one at a time, the first ends when another starts, a sound ends by itself when it is
/// over, and nothing ever throws into the page. The speaker is a pretend one, so none of this makes a sound.
/// </summary>
public sealed class RecordingPlayerTests : IDisposable
{
    private static readonly byte[] Data = [1, 2, 3, 4];

    private readonly FakeRecordingLibrary _library = new();
    private readonly FakeRecordingOutput _output = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2025, 3, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly CaptureLogger<RecordingPlayer> _log = new();
    private readonly List<SavedRecording> _items = [];
    private readonly List<string?> _seen = [];
    private readonly RecordingPlayer _player;

    public RecordingPlayerTests()
    {
        _player = new RecordingPlayer(_library, _output, _time, _log);
        _player.Changed += (_, _) =>
        {
            lock (_seen)
            {
                _seen.Add(_player.PlayingId);
            }
        };
    }

    public void Dispose() => _player.Dispose();

    private void Have(string id, int? durationMs = 2000, string format = "wav")
    {
        _items.RemoveAll(item => item.Id == id);
        _items.Add(FakeRecordingLibrary.Item(id, "Sound " + id, durationMs, format));
        _library.Set(_items.ToArray());
        _library.Audio[id] = new RecordingAudio(Data, format, durationMs, null);
    }

    /// <summary>What was playing each time the player said something changed: an id, or null for "nothing now".</summary>
    private string?[] Seen()
    {
        lock (_seen)
        {
            return _seen.ToArray();
        }
    }

    [Fact]
    public async Task Playing_a_recording_starts_it_and_says_which_one_is_playing()
    {
        Have("a");

        var result = await _player.PlayAsync("a");

        Assert.True(result.Ok);
        Assert.Equal("a", result.Recording?.Id);
        Assert.Equal("a", _player.PlayingId);
        Assert.Equal(new[] { "stop", "play wav 4" }, _output.Calls.ToArray());
        Assert.Equal(new string?[] { "a" }, Seen());
    }

    [Fact]
    public async Task Starting_another_recording_ends_the_first_one_first()
    {
        Have("a");
        Have("b");
        await _player.PlayAsync("a");

        var result = await _player.PlayAsync("b");

        Assert.True(result.Ok);
        Assert.Equal("b", _player.PlayingId);
        Assert.Equal(new[] { "stop", "play wav 4", "stop", "play wav 4" }, _output.Calls.ToArray());
        Assert.Equal(new string?[] { "a", null, "b" }, Seen());
    }

    [Fact]
    public async Task Playing_the_same_recording_again_starts_it_over()
    {
        Have("a", durationMs: 2000);
        await _player.PlayAsync("a");
        _time.Advance(TimeSpan.FromMilliseconds(2000));

        var result = await _player.PlayAsync("a");
        _time.Advance(TimeSpan.FromMilliseconds(2299));

        Assert.True(result.Ok);
        Assert.Equal("a", _player.PlayingId);
        Assert.Equal(new[] { "stop", "play wav 4", "stop", "play wav 4" }, _output.Calls.ToArray());

        _time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Null(_player.PlayingId);
        Assert.Equal(new string?[] { "a", null, "a", null }, Seen());
    }

    [Fact]
    public async Task Stop_ends_the_sound_says_so_and_its_end_is_not_announced_again_later()
    {
        Have("a");
        await _player.PlayAsync("a");

        _player.Stop();
        _time.Advance(TimeSpan.FromSeconds(30));

        Assert.Null(_player.PlayingId);
        Assert.Equal(new[] { "stop", "play wav 4", "stop" }, _output.Calls.ToArray());
        Assert.Equal(new string?[] { "a", null }, Seen());
    }

    [Fact]
    public void Stop_with_nothing_playing_still_quietens_the_speaker_but_tells_nobody()
    {
        _player.Stop();

        Assert.Null(_player.PlayingId);
        Assert.Equal(1, _output.Stops);
        Assert.Empty(Seen());
    }

    [Fact]
    public async Task A_recording_ends_by_itself_a_moment_after_its_length()
    {
        Have("a", durationMs: 2000);
        await _player.PlayAsync("a");

        _time.Advance(TimeSpan.FromMilliseconds(2299));

        Assert.Equal("a", _player.PlayingId);
        Assert.Equal(new string?[] { "a" }, Seen());

        _time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Null(_player.PlayingId);
        Assert.Equal(new string?[] { "a", null }, Seen());
        Assert.Equal(1, _output.Stops);
    }

    [Fact]
    public async Task The_end_of_an_earlier_recording_does_not_end_the_one_playing_now()
    {
        Have("a", durationMs: 1000);
        Have("b", durationMs: 5000);
        await _player.PlayAsync("a");
        _time.Advance(TimeSpan.FromMilliseconds(500));
        await _player.PlayAsync("b");

        _time.Advance(TimeSpan.FromMilliseconds(1000));

        Assert.Equal("b", _player.PlayingId);

        _time.Advance(TimeSpan.FromMilliseconds(4300));

        Assert.Null(_player.PlayingId);
        Assert.Equal(new string?[] { "a", null, "b", null }, Seen());
    }

    [Fact]
    public async Task A_recording_that_is_not_in_the_list_is_not_found_and_nothing_changes()
    {
        Have("a");
        await _player.PlayAsync("a");

        var result = await _player.PlayAsync("gone");

        Assert.Equal(RecordingProblem.NotFound, result.Problem);
        Assert.Equal("a", _player.PlayingId);
        Assert.Equal(new[] { "stop", "play wav 4" }, _output.Calls.ToArray());
    }

    [Fact]
    public async Task A_kind_of_sound_the_speaker_cannot_preview_is_refused_and_what_is_playing_carries_on()
    {
        Have("a");
        Have("song", format: "mp3");
        await _player.PlayAsync("a");

        var result = await _player.PlayAsync("song");

        Assert.Equal(RecordingProblem.CannotPreview, result.Problem);
        Assert.Equal("a", _player.PlayingId);
        Assert.Equal(1, _output.Plays);
        Assert.True(_player.CanPlay(_library.List().Single(item => item.Id == "a")));
        Assert.False(_player.CanPlay(_library.List().Single(item => item.Id == "song")));
    }

    [Fact]
    public async Task A_kind_of_sound_the_speaker_can_play_is_handed_over_as_it_is()
    {
        Have("song", format: "mp3");
        _output.Formats.Add("mp3");

        var result = await _player.PlayAsync("song");

        Assert.True(result.Ok);
        Assert.Equal("song", _player.PlayingId);
        Assert.Equal(new[] { "stop", "play mp3 4" }, _output.Calls.ToArray());
    }

    [Fact]
    public async Task A_speaker_that_cannot_play_gives_a_plain_problem_and_the_log_says_nothing_about_the_sound()
    {
        Have("a");
        _output.PlayFails = new InvalidOperationException("Secret sound name");

        var result = await _player.PlayAsync("a");

        Assert.Equal(RecordingProblem.CouldNotPlay, result.Problem);
        Assert.Null(_player.PlayingId);
        Assert.Empty(Seen());
        Assert.Contains("couldn't be played", _log.AllText, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", _log.AllText, StringComparison.OrdinalIgnoreCase);

        _output.PlayFails = null;
        var again = await _player.PlayAsync("a");

        Assert.True(again.Ok);
        Assert.Equal("a", _player.PlayingId);
    }

    [Theory]
    [InlineData(RecordingProblem.TooBig)]
    [InlineData(RecordingProblem.NotFound)]
    [InlineData(RecordingProblem.CouldNotAccess)]
    public async Task A_problem_reading_the_recording_is_passed_on_and_nothing_plays(RecordingProblem problem)
    {
        Have("a");
        _library.Audio["a"] = RecordingAudio.Failure(problem);

        var result = await _player.PlayAsync("a");

        Assert.Equal(problem, result.Problem);
        Assert.Equal(0, _output.Plays);
        Assert.Null(_player.PlayingId);
    }

    [Fact]
    public async Task A_recording_with_no_sound_or_no_length_cannot_be_previewed()
    {
        Have("a");
        _library.Audio["a"] = new RecordingAudio(null, "wav", 2000, null);
        var noSound = await _player.PlayAsync("a");
        _library.Audio["a"] = new RecordingAudio(Data, "wav", null, null);
        var noLength = await _player.PlayAsync("a");

        Assert.Equal(RecordingProblem.CannotPreview, noSound.Problem);
        Assert.Equal(RecordingProblem.CannotPreview, noLength.Problem);
        Assert.Equal(0, _output.Plays);
        Assert.Null(_player.PlayingId);
    }

    [Fact]
    public async Task A_library_that_throws_while_reading_gives_a_plain_problem_and_the_log_says_nothing_about_the_sound()
    {
        Have("a");
        _library.ReadingAudio = _ => throw new IOException("Secret sound name");

        var result = await _player.PlayAsync("a");

        Assert.Equal(RecordingProblem.CouldNotPlay, result.Problem);
        Assert.Null(_player.PlayingId);
        Assert.Contains("couldn't be played", _log.AllText, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", _log.AllText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Stopping_while_a_recording_is_still_being_read_means_it_never_starts()
    {
        Have("a");
        var gate = new TaskCompletionSource();
        _library.ReadingAudio = _ => gate.Task;
        var playing = _player.PlayAsync("a");

        _player.Stop();
        gate.SetResult();
        var result = await playing;

        Assert.True(result.Ok);
        Assert.Equal(0, _output.Plays);
        Assert.Null(_player.PlayingId);
        Assert.Empty(Seen());
    }

    [Fact]
    public async Task Starting_another_recording_while_one_is_still_being_read_wins()
    {
        Have("a");
        Have("b");
        var gate = new TaskCompletionSource();
        _library.ReadingAudio = id => id == "a" ? gate.Task : Task.CompletedTask;
        var first = _player.PlayAsync("a");

        var second = await _player.PlayAsync("b");
        gate.SetResult();
        var firstResult = await first;

        Assert.True(second.Ok);
        Assert.True(firstResult.Ok);
        Assert.Equal("b", _player.PlayingId);
        Assert.Equal(1, _output.Plays);
        Assert.Equal(new[] { "stop", "stop", "play wav 4" }, _output.Calls.ToArray());
        Assert.Equal(new string?[] { "b" }, Seen());
    }

    [Fact]
    public async Task Disposing_while_a_recording_is_still_being_read_means_it_never_starts()
    {
        Have("a");
        var gate = new TaskCompletionSource();
        _library.ReadingAudio = _ => gate.Task;
        var playing = _player.PlayAsync("a");

        _player.Dispose();
        gate.SetResult();
        var result = await playing;

        Assert.True(result.Ok);
        Assert.Equal(0, _output.Plays);
        Assert.Null(_player.PlayingId);
    }

    [Fact]
    public async Task Disposing_the_player_stops_the_sound_and_later_plays_are_refused()
    {
        Have("a");
        await _player.PlayAsync("a");

        _player.Dispose();
        var stopsAfterFirstDispose = _output.Stops;
        _player.Dispose();
        var result = await _player.PlayAsync("a");
        _time.Advance(TimeSpan.FromSeconds(30));

        Assert.Null(_player.PlayingId);
        Assert.Equal(2, stopsAfterFirstDispose);
        Assert.Equal(stopsAfterFirstDispose, _output.Stops);
        Assert.Equal(RecordingProblem.CouldNotPlay, result.Problem);
        Assert.Equal(1, _output.Plays);
        Assert.Equal(new string?[] { "a" }, Seen());
    }

    [Fact]
    public async Task A_listener_that_fails_does_not_stop_the_others_or_the_sound()
    {
        Have("a");
        var heard = 0;
        _player.Changed += (_, _) => throw new InvalidOperationException("Secret listener");
        _player.Changed += (_, _) => Interlocked.Increment(ref heard);

        var result = await _player.PlayAsync("a");

        Assert.True(result.Ok);
        Assert.Equal("a", _player.PlayingId);
        Assert.Equal(1, heard);
        Assert.Contains("listening", _log.AllText, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", _log.AllText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_speaker_that_cannot_stop_breaks_nothing_and_the_log_says_nothing_about_the_sound()
    {
        Have("a");
        _output.StopFails = new IOException("Secret sound name");

        var result = await _player.PlayAsync("a");
        var playingBetween = _player.PlayingId;
        _player.Stop();

        Assert.True(result.Ok);
        Assert.Equal("a", playingBetween);
        Assert.Null(_player.PlayingId);
        Assert.Contains("couldn't be stopped", _log.AllText, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", _log.AllText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_speaker_that_cannot_say_what_it_plays_means_nothing_can_be_previewed()
    {
        Have("a");
        _output.CanPlayFails = new InvalidOperationException("Secret");

        var canPlay = _player.CanPlay(_library.List().Single());
        var result = await _player.PlayAsync("a");

        Assert.False(canPlay);
        Assert.Equal(RecordingProblem.CannotPreview, result.Problem);
        Assert.Equal(0, _output.Plays);
    }

    [Fact]
    public async Task Playing_and_stopping_from_many_threads_never_leaves_two_sounds_playing_together()
    {
        Have("a");
        Have("b");

        await Task.WhenAll(Enumerable.Range(0, 60).Select(i => Task.Run(async () =>
        {
            if (i % 5 == 4)
            {
                _player.Stop();
            }
            else
            {
                var result = await _player.PlayAsync(i % 2 == 0 ? "a" : "b");
                Assert.True(result.Ok);
            }
        })));
        _player.Stop();

        Assert.Null(_player.PlayingId);
        var calls = _output.Calls;
        Assert.Equal("stop", calls[calls.Count - 1]);
        for (var i = 1; i < calls.Count; i++)
        {
            Assert.False(
                calls[i].StartsWith("play", StringComparison.Ordinal) && calls[i - 1].StartsWith("play", StringComparison.Ordinal),
                "A second sound started without the first one being stopped.");
        }
    }

    [Fact]
    public void The_player_needs_everything_it_is_given_and_a_recording_to_ask_about()
    {
        Assert.Throws<ArgumentNullException>(() => new RecordingPlayer(null!, _output, _time, _log));
        Assert.Throws<ArgumentNullException>(() => new RecordingPlayer(_library, null!, _time, _log));
        Assert.Throws<ArgumentNullException>(() => new RecordingPlayer(_library, _output, null!, _log));
        Assert.Throws<ArgumentNullException>(() => new RecordingPlayer(_library, _output, _time, null!));
        Assert.Throws<ArgumentNullException>(() => _player.CanPlay(null!));
    }
}
