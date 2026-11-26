using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;

namespace StreamStudio.Core.Tests.History;

public sealed class StreamKeyChangeTests : IDisposable
{
    private const string OldKey = "live_made_up_old_key";
    private const string NewKey = "live_made_up_new_key";
    private readonly UndoHistory _history = new(new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero)), NullLogger<UndoHistory>.Instance, null);
    private readonly Dictionary<string, string?> _keys = new() { ["twitch"] = OldKey };

    public void Dispose() => _history.Dispose();

    [Fact]
    public async Task Saving_a_new_key_undoes_to_the_old_one_and_redoes_the_new_one_without_the_key_in_the_words()
    {
        _keys["twitch"] = NewKey;
        _history.Record(StreamKeyChange.Entry("twitch", OldKey, NewKey, (id, value) => _keys[id] = value)!);

        var item = Assert.Single(_history.UndoItems);
        Assert.DoesNotContain(OldKey, item.Description);
        Assert.DoesNotContain(NewKey, item.Description);

        await _history.UndoAsync();
        Assert.Equal(OldKey, _keys["twitch"]);
        await _history.RedoAsync();
        Assert.Equal(NewKey, _keys["twitch"]);
    }

    [Fact]
    public async Task Clearing_a_key_can_be_undone()
    {
        _keys["twitch"] = null;
        _history.Record(StreamKeyChange.Entry("twitch", OldKey, null, (id, value) => _keys[id] = value)!);

        await _history.UndoAsync();

        Assert.Equal(OldKey, _keys["twitch"]);
    }

    [Fact]
    public void Saving_the_same_key_again_leaves_nothing_to_undo()
    {
        Assert.Null(StreamKeyChange.Entry("twitch", OldKey, OldKey, (_, _) => { }));
    }
}
