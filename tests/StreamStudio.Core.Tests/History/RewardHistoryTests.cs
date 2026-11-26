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
    public async Task A_reward_she_made_on_the_Twitch_website_is_found_before_creating_and_greys_the_entry()
    {
        var token = TestContext.Current.CancellationToken;
        _twitch.AddHidden("web", "Airhorn");
        _changes.RecordDeleted(Deleted());

        var result = await _history.UndoAsync(token);

        Assert.False(result.Done);
        Assert.Equal(0, _twitch.CreateCalls);
        Assert.False(Assert.Single(_history.UndoItems).Available);
    }

    [Fact]
    public async Task A_definite_refusal_is_not_counted_as_an_attempt_so_a_later_reward_of_that_title_is_not_ours()
    {
        var token = TestContext.Current.CancellationToken;
        _changes.RecordDeleted(Deleted());
        _twitch.RefuseCreate = true;

        Assert.False((await _history.UndoAsync(token)).Done);
        _twitch.RefuseCreate = false;
        _twitch.Add("hers", "Airhorn");

        Assert.False((await _history.UndoAsync(token)).Done);
        Assert.Equal(0, _twitch.Created);
    }

    [Fact]
    public async Task A_lost_create_answer_leaves_a_reward_that_the_retry_adopts_and_saves_its_sound_for()
    {
        var token = TestContext.Current.CancellationToken;
        _changes.RecordDeleted(Deleted());
        _twitch.LoseTheCreateAnswer = true;

        Assert.False((await _history.UndoAsync(token)).Done);
        Assert.Empty(_twitch.Rewards);

        Assert.True((await _history.UndoAsync(token)).Done);
        Assert.Equal(1, _twitch.Created);
        var made = Assert.Single(_twitch.Rewards);
        Assert.Equal(("sound-1", 0.8), (made.SoundMediaId, made.Volume));
    }

    [Fact]
    public async Task A_reward_she_made_on_the_Rewards_page_after_a_lost_create_is_never_adopted_or_deleted()
    {
        var token = TestContext.Current.CancellationToken;
        _changes.RecordDeleted(Deleted());
        _twitch.LoseTheCreateAnswer = true;
        _twitch.NothingWasReallyMade = true;
        Assert.False((await _history.UndoAsync(token)).Done);
        _twitch.Add("hers", "Airhorn");

        Assert.False((await _history.UndoAsync(token)).Done);
        Assert.False((await _history.RedoAsync(token)).Done);

        Assert.Equal("hers", Assert.Single(_twitch.Rewards).Id);
        Assert.Equal(1, _twitch.CreateCalls);
    }

    [Fact]
    public async Task An_adopted_reward_that_came_back_off_is_switched_on_like_the_deleted_one()
    {
        var token = TestContext.Current.CancellationToken;
        _changes.RecordDeleted(Deleted());
        _twitch.CreateLeavesItOffAndSaysSo = true;

        Assert.False((await _history.UndoAsync(token)).Done);
        Assert.True((await _history.UndoAsync(token)).Done);

        var made = Assert.Single(_twitch.Rewards);
        Assert.True(made.Enabled && !made.Paused);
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
        private readonly List<string> _hidden = [];
        public int CreateCalls { get; private set; }
        public bool RefuseCreate { get; set; }
        public bool CreateLeavesItOffAndSaysSo { get; set; }
        public bool LoseTheAnswerToTheLookupOnce { get; set; }
        public bool LoseTheCreateAnswer { get; set; }
        public bool NothingWasReallyMade { get; set; }
        private readonly List<SoundRewardView> _unmapped = [];

        public Task<SoundRewardResult> AdoptUnmappedAsync(string? rewardId, string title, string soundMediaId, string? soundName, double volume, CancellationToken cancellationToken = default)
        {
            var found = _unmapped.FirstOrDefault(r => rewardId is null ? r.Name == title : r.Id == rewardId);
            if (found is null) return Task.FromResult(SoundRewardResult.Ok);
            _unmapped.Remove(found);
            _all.Add(found with { SoundMediaId = soundMediaId, SoundName = soundName, Volume = volume });
            _visible = [.. _all];
            return Task.FromResult(SoundRewardResult.Ok with { RewardId = found.Id });
        }

        public void AddHidden(string id, string name) => _hidden.Add(name);

        public Task<bool?> TitleTakenByOtherAsync(string title, CancellationToken cancellationToken = default) =>
            Task.FromResult<bool?>(_hidden.Contains(title) || _all.Any(r => r.Name == title && r.Id == "hers"));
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
            CreateCalls++;
            if (RefuseCreate) return Task.FromResult(SoundRewardResult.Failed("Twitch said no."));
            if (_all.Any(r => r.Name == name)) return Task.FromResult(SoundRewardResult.Failed("Twitch already has that."));
            if (LoseTheCreateAnswer)
            {
                LoseTheCreateAnswer = false;
                if (!NothingWasReallyMade)
                {
                    Created++;
                    _unmapped.Add(new SoundRewardView("new-" + ++_next, name, cost, cooldownSeconds, true, false, null, null, 1, false, false));
                }

                return Task.FromResult(new SoundRewardResult(false, "Twitch didn't answer.", MayHaveBeenMade: true));
            }

            Created++;
            var off = CreateLeavesItOffAndSaysSo;
            CreateLeavesItOffAndSaysSo = false;
            _all.Add(new SoundRewardView("new-" + ++_next, name, cost, cooldownSeconds, !off, off, soundMediaId, soundName, volume, false, false));
            var id = _all[^1].Id;
            return Task.FromResult((off ? SoundRewardResult.MadeButFailed("Twitch didn't confirm.") : SoundRewardResult.Ok) with { RewardId = id });
        }

        public Task<SoundRewardResult> UpdateAsync(string id, string name, int cost, int? cooldownSeconds, string soundMediaId, string? soundName, double volume, CancellationToken cancellationToken = default) =>
            Task.FromResult(SoundRewardResult.Ok);

        public Task<SoundRewardResult> PauseAsync(string id, bool paused, CancellationToken cancellationToken = default)
        {
            var i = _all.FindIndex(r => r.Id == id);
            _all[i] = _all[i] with { Enabled = true, Paused = paused };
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
