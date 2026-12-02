using StreamStudio.Core.Common;

namespace StreamStudio.Core.Tests.Common;

public sealed class ObservableStateTests
{
    private sealed record Status(string Phase, int Count = 0);

    [Fact]
    public void A_change_is_in_place_before_listeners_hear_of_it_and_they_see_who_changed()
    {
        var owner = new object();
        var state = new ObservableState<Status>(new Status("Idle"), owner);
        var seen = new List<Status>();
        state.Changed += (sender, _) =>
        {
            Assert.Same(owner, sender);
            seen.Add(state.Current);
        };

        Assert.True(state.Update(s => s with { Phase = "Live" }, out var current));

        Assert.Equal(new Status("Live"), current);
        Assert.Equal([new Status("Live")], seen);
    }

    [Fact]
    public void A_value_equal_to_the_current_one_changes_nothing_unless_the_comparer_says_otherwise()
    {
        var byValue = new ObservableState<Status>(new Status("Idle"), this);
        var before = byValue.Current;
        var raised = 0;
        byValue.Changed += (_, _) => raised++;

        Assert.False(byValue.Update(s => s with { Phase = "Idle" }));
        Assert.Same(before, byValue.Current);
        Assert.Equal(0, raised);

        var byInstance = new ObservableState<Status>(new Status("Idle"), this, ReferenceEqualityComparer.Instance);
        byInstance.Changed += (_, _) => raised++;

        Assert.False(byInstance.Update(s => s));
        Assert.True(byInstance.Update(s => s with { }));
        Assert.Equal(1, raised);
    }

    [Fact]
    public void Changes_from_many_threads_at_once_are_never_lost()
    {
        var state = new ObservableState<int>(0, this);
        var raised = 0;
        state.Changed += (_, _) => Interlocked.Increment(ref raised);

        Parallel.For(0, 8, _ =>
        {
            for (var i = 0; i < 1000; i++) state.Update(n => n + 1);
        });

        Assert.Equal(8000, state.Current);
        Assert.Equal(8000, Volatile.Read(ref raised));
    }

    [Fact]
    public void Listeners_are_called_after_the_lock_is_let_go_and_a_quiet_change_waits_for_the_owner()
    {
        var gate = new object();
        var state = new ObservableState<int>(0, this, gate: gate);
        var heldDuringRaise = new List<bool>();
        state.Changed += (_, _) => heldDuringRaise.Add(Monitor.IsEntered(gate));

        state.Update(n => n + 1);
        lock (gate)
        {
            Assert.True(state.UpdateQuietly(n => n + 1));
        }

        Assert.Equal([false], heldDuringRaise);
        state.RaiseChanged();
        Assert.Equal([false, false], heldDuringRaise);
        Assert.Equal(2, state.Current);
    }

    [Fact]
    public void A_change_that_would_be_announced_inside_the_lock_is_refused_before_anything_changes()
    {
        var gate = new object();
        var state = new ObservableState<int>(0, this, gate: gate);

        lock (gate)
        {
            Assert.Throws<InvalidOperationException>(() => state.Update(n => n + 1));
            Assert.Throws<InvalidOperationException>(state.RaiseChanged);
        }

        Assert.Equal(0, state.Current);
    }

    [Fact]
    public void A_listener_that_throws_reaches_the_caller_unless_someone_takes_the_failure()
    {
        var plain = new ObservableState<int>(0, this);
        plain.Changed += (_, _) => throw new InvalidOperationException("The page broke.");

        Assert.Throws<InvalidOperationException>(() => plain.Update(n => n + 1));
        Assert.Equal(1, plain.Current);

        var failures = new List<Exception>();
        var guarded = new ObservableState<int>(0, this, listenerFailed: failures.Add);
        var later = 0;
        guarded.Changed += (_, _) => throw new InvalidOperationException("The page broke.");
        guarded.Changed += (_, _) => later++;

        Assert.True(guarded.Update(n => n + 1));
        Assert.Equal("The page broke.", Assert.Single(failures).Message);
        Assert.Equal(0, later);
    }
}
