using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Undo;

namespace StreamStudio.Core.Tests.Undo;

public sealed class UndoServiceTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

    private UndoService Create() => new(_time, NullLogger<UndoService>.Instance);

    [Fact]
    public void Offer_ShowsNewestOffer_WithPendingCountAndExpiry()
    {
        using var undo = Create();
        var changes = 0;
        undo.Changed += (_, _) => changes++;

        undo.Offer("Deleted A", () => { });
        undo.Offer("Deleted B", () => { }, window: TimeSpan.FromSeconds(5));

        var current = Assert.IsType<UndoOffer>(undo.Current);
        Assert.Equal("Deleted B", current.Message);
        Assert.Equal(2, current.PendingCount);
        Assert.Equal(_time.GetUtcNow().AddSeconds(5), current.ExpiresAt);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Offer_SaysWhenItWasMade_SoCtrlZCanPickTheNewerOfItAndALayoutChange()
    {
        using var undo = Create();
        var first = _time.GetUtcNow();
        undo.Offer("Deleted A", () => { });
        _time.Advance(TimeSpan.FromSeconds(3));
        undo.Offer("Deleted B", () => { });

        Assert.Equal(first.AddSeconds(3), undo.Current?.OfferedAt);
        Assert.True(undo.UndoLatest());
        Assert.Equal(first, undo.Current?.OfferedAt);
    }

    [Fact]
    public void UndoLatest_RunsUndoOfNewestOnly_AndNeverCommitsIt()
    {
        using var undo = Create();
        var log = new List<string>();
        undo.Offer("A", () => log.Add("undo A"), () => log.Add("commit A"));
        undo.Offer("B", () => log.Add("undo B"), () => log.Add("commit B"));

        Assert.True(undo.UndoLatest());
        Assert.Equal(["undo B"], log);
        Assert.Equal("A", undo.Current?.Message);

        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(["undo B", "commit A"], log);
        Assert.Null(undo.Current);
    }

    [Fact]
    public void Expiry_CommitsAfterTheDefaultTenSeconds()
    {
        using var undo = Create();
        var committed = false;
        var undone = false;
        undo.Offer("A", () => undone = true, () => committed = true);

        _time.Advance(TimeSpan.FromSeconds(9.9));
        Assert.False(committed);
        Assert.NotNull(undo.Current);

        _time.Advance(TimeSpan.FromSeconds(0.2));
        Assert.True(committed);
        Assert.False(undone);
        Assert.Null(undo.Current);
        Assert.False(undo.UndoLatest());
        Assert.False(undone);
    }

    [Fact]
    public void Offers_ExpireIndependently_OldestFirst()
    {
        using var undo = Create();
        var commits = new List<string>();
        undo.Offer("A", () => { }, () => commits.Add("A"));
        _time.Advance(TimeSpan.FromSeconds(5));
        undo.Offer("B", () => { }, () => commits.Add("B"));

        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(["A"], commits);
        Assert.Equal("B", undo.Current?.Message);
        Assert.Equal(1, undo.Current?.PendingCount);

        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(["A", "B"], commits);
        Assert.Null(undo.Current);
    }

    [Fact]
    public void Dismiss_CommitsNewestImmediately()
    {
        using var undo = Create();
        var commits = new List<string>();
        undo.Offer("A", () => { }, () => commits.Add("A"));
        undo.Offer("B", () => { }, () => commits.Add("B"));

        undo.Dismiss();

        Assert.Equal(["B"], commits);
        Assert.Equal("A", undo.Current?.Message);
        _time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(["B", "A"], commits);
    }

    [Fact]
    public void ThrowingCallbacks_AreContained()
    {
        using var undo = Create();
        undo.Changed += (_, _) => throw new InvalidOperationException("listener");
        undo.Offer("A", () => throw new InvalidOperationException("undo"), () => throw new InvalidOperationException("commit"));
        undo.Offer("B", () => { }, () => throw new InvalidOperationException("commit"));

        undo.Dismiss();
        Assert.True(undo.UndoLatest());
        Assert.Null(undo.Current);
        Assert.False(undo.UndoLatest());
    }

    [Fact]
    public void Dispose_DropsPendingCommits_AndIgnoresNewOffers()
    {
        var undo = Create();
        var committed = false;
        undo.Offer("A", () => { }, () => committed = true);

        undo.Dispose();
        _time.Advance(TimeSpan.FromSeconds(20));
        undo.Offer("B", () => { }, () => committed = true);
        _time.Advance(TimeSpan.FromSeconds(20));

        Assert.False(committed);
        Assert.Null(undo.Current);
    }
}
