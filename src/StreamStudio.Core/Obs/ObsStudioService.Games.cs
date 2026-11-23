using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace StreamStudio.Core.Obs;

internal sealed partial class ObsStudioService
{
    private const int MaxStandInBaseName = 100;

    public async Task<ObsGameFallback> ShowGameAnotherWayAsync(string gameSourceName, ObsNewSourceType instead, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(gameSourceName);
        if (instead is not (ObsNewSourceType.Window or ObsNewSourceType.Screen))
        {
            throw new ArgumentOutOfRangeException(nameof(instead), instead, "A game can only be swapped for its window or the whole screen.");
        }

        RequireConnected();
        if (State.FindInput(gameSourceName) is { SourceKind: not ObsSourceKind.Game })
        {
            throw new InvalidOperationException($"“{gameSourceName}” isn't a game.");
        }

        var games = State.Scenes
            .SelectMany(s => s.Items.Where(i => !i.IsGroup && string.Equals(i.SourceName, gameSourceName, StringComparison.Ordinal)).Select(i => (Scene: s.Name, Item: i)))
            .ToArray();
        if (games.Length == 0)
        {
            throw new ObsGoneException($"“{gameSourceName}” isn't in any scene any more.");
        }

        var gameSettings = await GetInputSettingsAsync(gameSourceName, cancellationToken).ConfigureAwait(false);
        var shortName = gameSourceName.Length > MaxStandInBaseName ? gameSourceName[..MaxStandInBaseName].TrimEnd() : gameSourceName;
        JsonObject settings;
        string baseName;
        if (instead == ObsNewSourceType.Window)
        {
            var window = ObsSources.GameWindowTarget(gameSettings)
                ?? throw new InvalidOperationException($"“{gameSourceName}” shows any full-screen game, so it isn't set to one window. To show just the game's window, add it with Add → A window or app.");
            settings = ObsSources.WindowSettingsForGame(gameSettings, window);
            baseName = $"{shortName} (window)";
        }
        else
        {
            settings = new JsonObject { ["capture_cursor"] = ObsSources.ReadBool(gameSettings, "capture_cursor") ?? true };
            baseName = $"{shortName} (whole screen)";
        }

        var kind = ObsSources.ResolveKind(ObsSources.UnversionedKindFor(instead), await GetInputKindsAsync(cancellationToken).ConfigureAwait(false))
            ?? throw new InvalidOperationException(instead == ObsNewSourceType.Window
                ? "Window capture isn't available right now. Restarting Stream Studio usually fixes this."
                : "Screen capture isn't available right now. Restarting Stream Studio usually fixes this.");
        var name = ObsSources.UniqueName(baseName, AllNames(State));

        // Made hidden in the first scene that has the game; nothing shows until it's in the game's spot.
        var created = await _obs.RequestAsync("CreateInput", new JsonObject
        {
            ["sceneName"] = games[0].Scene,
            ["inputName"] = name,
            ["inputKind"] = kind,
            ["inputSettings"] = settings,
            ["sceneItemEnabled"] = false,
        }, cancellationToken).ConfigureAwait(false);
        var firstId = ObsSources.ReadInt(created, "sceneItemId") ?? 0;
        var places = new List<ObsGameFallbackPlace>();
        if (firstId > 0)
        {
            places.Add(new ObsGameFallbackPlace(games[0].Scene, games[0].Item.Id, games[0].Item.Enabled, firstId));
        }

        try
        {
            if (firstId <= 0)
            {
                throw new ObsException("Couldn't tell where the new source was put.");
            }

            if (instead == ObsNewSourceType.Screen)
            {
                // Display capture starts on no screen at all, so the main one is picked for it.
                var monitors = await GetListItemsAsync(name, "monitor_id", cancellationToken).ConfigureAwait(false);
                var monitor = ObsSources.PrimaryMonitor(monitors) ?? throw new InvalidOperationException("Couldn't find a screen to show.");
                await _obs.RequestAsync("SetInputSettings", new JsonObject
                {
                    ["inputName"] = name,
                    ["inputSettings"] = new JsonObject { ["monitor_id"] = monitor.Value },
                    ["overlay"] = true,
                }, cancellationToken).ConfigureAwait(false);
            }

            var others = games.Skip(1).ToArray();
            if (others.Length > 0)
            {
                var results = await _obs.RequestBatchAsync(
                    others.Select(g => new ObsBatchRequest("CreateSceneItem", new JsonObject { ["sceneName"] = g.Scene, ["sourceName"] = name, ["sceneItemEnabled"] = false })).ToArray(),
                    false,
                    cancellationToken).ConfigureAwait(false);
                for (var i = 0; i < others.Length && i < results.Count; i++)
                {
                    if (results[i].Success && ObsSources.ReadInt(results[i].ResponseData, "sceneItemId") is { } id && id > 0)
                    {
                        places.Add(new ObsGameFallbackPlace(others[i].Scene, others[i].Item.Id, others[i].Item.Enabled, id));
                    }
                }

                // A scene that didn't get its stand-in would keep showing the broken game, so that is a failure, not a success.
                var failed = results.FirstOrDefault(r => !r.Success);
                if (failed is not null || results.Count < others.Length) throw new ObsRequestException("CreateSceneItem", failed?.Code ?? 0, failed?.Comment);
            }

            // One place at a time, so a scene with the game in it twice still gets each stand-in right above its game.
            foreach (var place in places)
            {
                await PutInGameSpotAsync(place, cancellationToken).ConfigureAwait(false);
            }

            // Shown before the game is hidden, so viewers never see a gap.
            var swaps = places.Where(p => p.GameWasEnabled).SelectMany(p => new[]
            {
                new ObsBatchRequest("SetSceneItemEnabled", new JsonObject { ["sceneName"] = p.SceneName, ["sceneItemId"] = p.NewItemId, ["sceneItemEnabled"] = true }),
                new ObsBatchRequest("SetSceneItemEnabled", new JsonObject { ["sceneName"] = p.SceneName, ["sceneItemId"] = p.GameItemId, ["sceneItemEnabled"] = false }),
            }).ToArray();
            if (swaps.Length > 0)
            {
                await RequireAllAsync(swaps, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // Nothing half-done is left behind.
            await TakeOutStandInQuietlyAsync(name, places).ConfigureAwait(false);
            throw;
        }

        // Hidden game sources stop trying to get into the game, so the problem is over.
        RemoveSourceIssue(gameSourceName, ObsSourceIssue.GameBlocked);
        ScheduleRefresh();
        return new ObsGameFallback(gameSourceName, name, instead, places);
    }

    public async Task PutGameBackAsync(ObsGameFallback fallback, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        RequireConnected();
        var show = fallback.Places.Where(p => p.GameWasEnabled)
            .Select(p => new ObsBatchRequest("SetSceneItemEnabled", new JsonObject { ["sceneName"] = p.SceneName, ["sceneItemId"] = p.GameItemId, ["sceneItemEnabled"] = true }))
            .ToArray();
        if (show.Length > 0)
        {
            await RequireAllAsync(show, cancellationToken).ConfigureAwait(false);
        }

        // By item, so it still works if the stand-in was renamed meanwhile. Taking out its last item deletes it.
        var remove = fallback.Places
            .Select(p => new ObsBatchRequest("RemoveSceneItem", new JsonObject { ["sceneName"] = p.SceneName, ["sceneItemId"] = p.NewItemId }))
            .ToArray();
        if (remove.Length > 0)
        {
            await RequireAllAsync(remove, cancellationToken).ConfigureAwait(false);
        }

        ScheduleRefresh();
    }

    /// <summary>Gives the stand-in the game's position and size, and puts it right above the game.</summary>
    private async Task PutInGameSpotAsync(ObsGameFallbackPlace place, CancellationToken cancellationToken)
    {
        try
        {
            var spot = await GetItemTransformAsync(place.SceneName, place.GameItemId, cancellationToken).ConfigureAwait(false);
            await _obs.RequestAsync("SetSceneItemTransform", new JsonObject
            {
                ["sceneName"] = place.SceneName,
                ["sceneItemId"] = place.NewItemId,
                ["sceneItemTransform"] = spot.ToRequestJson(),
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (ObsRequestException ex)
        {
            _logger.LogInformation("Couldn't copy where the game is: {Message}", ex.Message);
        }

        // Read fresh: the stand-in isn't in the state yet, and the engine's order is what counts.
        var list = await _obs.RequestAsync("GetSceneItemList", new JsonObject { ["sceneName"] = place.SceneName }, cancellationToken).ConfigureAwait(false);
        var items = ParseItems(list, State.OverlaySourceName);
        var game = items.FirstOrDefault(i => i.Id == place.GameItemId);
        var standIn = items.FirstOrDefault(i => i.Id == place.NewItemId);
        if (game is null || standIn is null)
        {
            return;
        }

        // Moving an item takes it out of the stack first, which shifts everything above it down by one.
        var target = standIn.Index > game.Index ? game.Index + 1 : game.Index;
        if (target != standIn.Index)
        {
            await _obs.RequestAsync("SetSceneItemIndex", new JsonObject
            {
                ["sceneName"] = place.SceneName,
                ["sceneItemId"] = place.NewItemId,
                ["sceneItemIndex"] = target,
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task TakeOutStandInQuietlyAsync(string name, IReadOnlyList<ObsGameFallbackPlace> places)
    {
        try
        {
            var show = places.Where(p => p.GameWasEnabled)
                .Select(p => new ObsBatchRequest("SetSceneItemEnabled", new JsonObject { ["sceneName"] = p.SceneName, ["sceneItemId"] = p.GameItemId, ["sceneItemEnabled"] = true }))
                .ToArray();
            if (show.Length > 0)
            {
                await _obs.RequestBatchAsync(show, false, CancellationToken.None).ConfigureAwait(false);
            }

            await _obs.RequestAsync("RemoveInput", new JsonObject { ["inputName"] = name }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObsException or ObsRequestException or InvalidOperationException or OperationCanceledException or ObjectDisposedException)
        {
            _logger.LogInformation("Couldn't tidy up after a game swap that didn't finish: {Message}", ex.Message);
        }

        ScheduleRefresh();
    }
}
