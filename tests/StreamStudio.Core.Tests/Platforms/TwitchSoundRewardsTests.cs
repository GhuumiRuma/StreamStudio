using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Platforms.Twitch;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Platforms;

public sealed class TwitchSoundRewardsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Creating_reward_enables_it_only_after_its_sound_is_saved(bool saveSucceeds)
    {
        using var rig = new TwitchRig(connected: true);
        var state = StudioService.Normalize(StudioState.CreateDefault());
        var studio = new RewardStudio(state) { SaveSucceeds = saveSucceeds };
        var handler = new RewardHandler();
        using var api = new TwitchApi(new TwitchApiOptions(), NullLogger<TwitchApi>.Instance, handler);
        var service = new TwitchSoundRewards(rig.Account, api, studio, new FakeRewardMedia(), NullLogger<TwitchSoundRewards>.Instance);
        var media = MediaIds.New(".wav");

        var result = await service.CreateAsync("Bell", 100, 60, media, "Bell sound", 0.8);

        Assert.Equal(saveSucceeds, result.Success);
        Assert.Equal(saveSucceeds ? 1 : 0, handler.EnableCount);
        Assert.Equal(saveSucceeds, handler.Enabled);
        var mapping = Assert.Single(studio.Current.Alerts.SoundRewards);
        Assert.Equal(FakeTwitchApi.UserId, mapping.BroadcasterId);
        Assert.Equal(TwitchSoundRewards.Fingerprint(FakeTwitchApi.ClientId), mapping.ClientIdFingerprint);
        Assert.DoesNotContain(FakeTwitchApi.ClientId, JsonSerializer.Serialize(mapping), StringComparison.Ordinal);
        Assert.Equal(media, mapping.SoundMediaId);
        if (!saveSucceeds) Assert.Contains("disabled", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_different_account_mapping_cannot_be_modified()
    {
        using var rig = new TwitchRig(connected: true);
        var state = StudioService.Normalize(StudioState.CreateDefault());
        state.Alerts.SoundRewards.Add(new SoundReward { BroadcasterId = "999", ClientIdFingerprint = TwitchSoundRewards.Fingerprint(FakeTwitchApi.ClientId), RewardId = "reward" });
        var studio = new RewardStudio(state);
        var handler = new RewardHandler();
        using var api = new TwitchApi(new TwitchApiOptions(), NullLogger<TwitchApi>.Instance, handler);
        var service = new TwitchSoundRewards(rig.Account, api, studio, new FakeRewardMedia(), NullLogger<TwitchSoundRewards>.Instance);

        var result = await service.DeleteAsync("reward");

        Assert.False(result.Success);
        Assert.Equal(0, handler.Requests);
        Assert.Single(studio.Current.Alerts.SoundRewards);
    }

    [Fact]
    public async Task Missing_sound_cannot_create_or_resume_a_reward()
    {
        using var rig = new TwitchRig(connected: true);
        var state = StudioService.Normalize(StudioState.CreateDefault());
        var sound = MediaIds.New(".wav");
        state.Alerts.SoundRewards.Add(new SoundReward { BroadcasterId = FakeTwitchApi.UserId, ClientIdFingerprint = TwitchSoundRewards.Fingerprint(FakeTwitchApi.ClientId), RewardId = "reward", SoundMediaId = sound });
        var studio = new RewardStudio(state) { SaveSucceeds = true };
        var handler = new RewardHandler();
        using var api = new TwitchApi(new TwitchApiOptions(), NullLogger<TwitchApi>.Instance, handler);
        var service = new TwitchSoundRewards(rig.Account, api, studio, new FakeRewardMedia { Missing = true }, NullLogger<TwitchSoundRewards>.Instance);

        Assert.False((await service.CreateAsync("Bell", 100, null, sound, "Bell", 1)).Success);
        Assert.False((await service.UpdateAsync("reward", "Bell", 100, null, sound, "Bell", 1)).Success);
        Assert.False((await service.PauseAsync("reward", false)).Success);
        Assert.Equal(0, handler.Requests);
    }

    [Fact]
    public async Task Successful_create_with_failed_refresh_reports_warning_without_inviting_duplicate_creation()
    {
        using var rig = new TwitchRig(connected: true);
        var studio = new RewardStudio(StudioService.Normalize(StudioState.CreateDefault())) { SaveSucceeds = true };
        var handler = new RewardHandler { FailRefresh = true };
        using var api = new TwitchApi(new TwitchApiOptions(), NullLogger<TwitchApi>.Instance, handler);
        var service = new TwitchSoundRewards(rig.Account, api, studio, new FakeRewardMedia(), NullLogger<TwitchSoundRewards>.Instance);

        var result = await service.CreateAsync("Bell", 100, null, MediaIds.New(".wav"), "Bell", 1);

        Assert.True(result.Success);
        Assert.NotNull(result.Warning);
        Assert.Equal(1, handler.EnableCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deleting_pauses_first_and_never_deletes_pending_redemptions(bool hasPending)
    {
        using var rig = new TwitchRig(connected: true);
        var state = StudioService.Normalize(StudioState.CreateDefault());
        state.Alerts.SoundRewards.Add(new SoundReward { BroadcasterId = FakeTwitchApi.UserId, ClientIdFingerprint = TwitchSoundRewards.Fingerprint(FakeTwitchApi.ClientId), RewardId = "reward", SoundMediaId = MediaIds.New(".wav") });
        var studio = new RewardStudio(state) { SaveSucceeds = true };
        var handler = new RewardHandler { HasPending = hasPending };
        using var api = new TwitchApi(new TwitchApiOptions(), NullLogger<TwitchApi>.Instance, handler);
        var service = new TwitchSoundRewards(rig.Account, api, studio, new FakeRewardMedia(), NullLogger<TwitchSoundRewards>.Instance);

        var result = await service.DeleteAsync("reward");

        Assert.True(handler.Paused);
        Assert.Equal(!hasPending, handler.Deleted);
        Assert.Equal(!hasPending, result.Success);
        Assert.Equal(hasPending ? 1 : 0, studio.Current.Alerts.SoundRewards.Count);
    }

    internal sealed class FakeRewardMedia : IMediaLibrary
    {
        public bool Missing { get; init; }
        public string? GetPath(string? mediaId) => !Missing && MediaIds.IsValid(mediaId) ? mediaId : null;
        public Task<MediaImportResult> ImportAsync(Stream content, string originalFileName, MediaKind? expected = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<MediaImportResult> ImportFileAsync(string path, MediaKind? expected = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void Delete(string? mediaId) => throw new NotSupportedException();
    }

    private sealed class RewardStudio(StudioState state) : IStudioService
    {
        public StudioState Current { get; private set; } = state;
        public string? LoadWarning => null;
        public bool SaveSucceeds { get; init; }
        public event EventHandler<StudioChangedEventArgs>? Changed;
        public StudioState Update(string area, Action<StudioState> mutate)
        {
            var next = StudioJson.DeepClone(Current);
            mutate(next);
            Current = StudioService.Normalize(next);
            Changed?.Invoke(this, new StudioChangedEventArgs(area));
            return Current;
        }
        public Task<bool> FlushAndConfirmAsync() => Task.FromResult(SaveSucceeds);
    }

    private sealed class RewardHandler : HttpMessageHandler
    {
        public bool Enabled { get; private set; }
        public bool Paused { get; private set; }
        public bool Deleted { get; private set; }
        public bool HasPending { get; init; }
        public bool FailRefresh { get; init; }
        public int EnableCount { get; private set; }
        public int Requests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            if (request.RequestUri!.AbsolutePath.EndsWith("/redemptions", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(HasPending ? """{"data":[{"id":"pending"}]}""" : """{"data":[]}""", Encoding.UTF8, "application/json") };
            if (request.Method == HttpMethod.Get && FailRefresh)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            if (request.Method == HttpMethod.Delete)
            {
                Deleted = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            if (request.Method == HttpMethod.Patch)
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                Enabled = body.RootElement.GetProperty("is_enabled").GetBoolean();
                Paused = body.RootElement.GetProperty("is_paused").GetBoolean();
                EnableCount++;
            }

            var json = JsonSerializer.Serialize(new { data = new[] { new { id = "reward", title = "Bell", cost = 100, is_enabled = Enabled, is_paused = Paused, should_redemptions_skip_request_queue = false, global_cooldown_setting = new { is_enabled = true, global_cooldown_seconds = 60 } } } });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }
}
