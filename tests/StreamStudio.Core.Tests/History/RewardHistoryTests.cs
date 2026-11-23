using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
using StreamStudio.Core.Platforms.Twitch;

namespace StreamStudio.Core.Tests.History;

/// <summary>Undoing a deleted sound reward makes it again once, never twice, and never over a reward she made herself.</summary>
public sealed class RewardHistoryTests : IDisposable
{
    private readonly UndoHistory _history = new(new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero)), NullLogger<UndoHistory>.Instance, null);
    private readonly FakeRewards _twitch = new();
    private readonly RewardChanges _changes;

    public RewardHistoryTests() => _changes = new RewardChanges(_history, _twitch);

    public void Dispose() => _history.Dispose();

    private static SoundRewardView Deleted(bool paused = false) =>
        new("old-id", "Airhorn", 100, 30, true, paused, "sound-1", "Airhorn", 0.8, false, false);

    [Fact]
    public async Task Undo_makes_the_reward_again_with_its_old_values_and_Redo_deletes_the_new_one()
    {
        var token = TestContext.Current.CancellationToken;
        _changes.RecordDeleted(Deleted(paused: true));

        Assert.True((await _history.UndoAsync(token)).Done);
        var made = Assert.Single(_twitch.Rewards);
        Assert.Equal(("Airhorn", 100, 30), (made.Name, made.Cost, made.CooldownSeconds));
        Assert.True(made.Paused);

        Assert.True((await _history.RedoAsync(token)).Done);
        Assert.Empty(_twitch.Rewards);
    }

    [Fact]
    public async Task A_retry_after_the_answer_was_lost_adopts_the_reward_it_made_instead_of_making_a_second()
    {
        var token = TestContext.Current.CancellationToken;
        _changes.RecordDeleted(Deleted());
        _twitch.LoseTheAnswerToTheLookupOnce = true;

        Assert.False((await _history.UndoAsync(token)).Done);
        Assert.Equal(1, _twitch.Created);

        Assert.True((await _history.UndoAsync(token)).Done);
        Assert.Equal(1, _twitch.Created);
        Assert.Single(_twitch.Rewards);
    }

    [Fact]
    public async Task A_reward_she_made_herself_with_that_title_greys_the_entry_with_a_plain_reason()
    {
        var token = TestContext.Current.CancellationToken;
        _twitch.Add("hers", "Airhorn");
        _changes.RecordDeleted(Deleted());

        var result = await _history.UndoAsync(token);

        Assert.False(result.Done);
        Assert.Equal(0, _twitch.Created);
        Assert.Contains("already a reward", result.Blocked ?? string.Join(' ', _history.UndoItems.Select(i => i.Description)), StringComparison.Ordinal);
        Assert.Single(_twitch.Rewards);
    }

    [Fact]
    public void The_entry_keeps_its_sound_alive()
    {
        _changes.RecordDeleted(Deleted());

        Assert.True(_history.IsFileReferenced("sound-1"));
    }

    private sealed class FakeRewards : ITwitchSoundRewards
    {
        private readonly List<SoundRewardView> _all = [];
        private IReadOnlyList<SoundRewardView> _visible = [];
        private int _next;

        public int Created { get; private set; }
        public bool LoseTheAnswerToTheLookupOnce { get; set; }
        public IReadOnlyList<SoundRewardView> Rewards => _visible;

        public void Add(string id, string name)
        {
            _all.Add(new SoundRewardView(id, name, 1, null, true, false, null, null, 1, false, false));
            _visible = [.. _all];
        }

        public Task<SoundRewardResult> RefreshAsync(CancellationToken cancellationToken = default)
        {
            if (LoseTheAnswerToTheLookupOnce && Created > 0)
            {
                LoseTheAnswerToTheLookupOnce = false;
                return Task.FromResult(SoundRewardResult.Failed("Twitch didn't answer."));
            }

            _visible = [.. _all];
            return Task.FromResult(SoundRewardResult.Ok);
        }

        public Task<SoundRewardResult> CreateAsync(string name, int cost, int? cooldownSeconds, string soundMediaId, string? soundName, double volume, CancellationToken cancellationToken = default)
        {
            if (_all.Any(r => r.Name == name)) return Task.FromResult(SoundRewardResult.Failed("Twitch already has that."));
            Created++;
            _all.Add(new SoundRewardView("new-" + ++_next, name, cost, cooldownSeconds, true, false, soundMediaId, soundName, volume, false, false));
            return Task.FromResult(SoundRewardResult.Ok);
        }

        public Task<SoundRewardResult> UpdateAsync(string id, string name, int cost, int? cooldownSeconds, string soundMediaId, string? soundName, double volume, CancellationToken cancellationToken = default) =>
            Task.FromResult(SoundRewardResult.Ok);

        public Task<SoundRewardResult> PauseAsync(string id, bool paused, CancellationToken cancellationToken = default)
        {
            var i = _all.FindIndex(r => r.Id == id);
            _all[i] = _all[i] with { Paused = paused };
            _visible = [.. _all];
            return Task.FromResult(SoundRewardResult.Ok);
        }

        public Task<SoundRewardResult> DeleteAsync(string id, CancellationToken cancellationToken = default)
        {
            _all.RemoveAll(r => r.Id == id);
            _visible = [.. _all];
            return Task.FromResult(SoundRewardResult.Ok);
        }
    }
}
