using Microsoft.Extensions.Logging;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Presentation.Obs;

/// <summary>Whether she tapped "Not now" on the compact fix offer. It lasts until Stream Studio starts again.</summary>
public interface ITwitchFixOffer
{
    bool HiddenUntilRestart { get; }

    void HideUntilRestart();
}

public sealed class TwitchFixOffer : ITwitchFixOffer
{
    private volatile bool _hidden;

    public bool HiddenUntilRestart => _hidden;

    public void HideUntilRestart() => _hidden = true;
}

/// <summary>Everything the "old Twitch sign-in" card shows that changes: the offer, the running fix and its result.</summary>
public sealed record TwitchFixState(TwitchFixView? View, bool Working, string? Progress, string? Message, bool MessageOk);

/// <summary>
/// What the "old Twitch sign-in" card shows and does. Its picture is worked out again whenever OBS's files, OBS or the
/// relay change; the state changes under one lock because those changes and the running fix arrive on different threads.
/// </summary>
public sealed class TwitchFixModel : PageModel<TwitchFixState>, IDisposable
{
    private readonly IObsProfile _profile;
    private readonly IObsProcess _process;
    private readonly IObsController _obs;
    private readonly IRelayEngine _relay;
    private readonly ISettingsService _settings;
    private readonly ITwitchFixOffer _offer;
    private readonly TimeProvider _time;
    private readonly ILogger<TwitchFixModel> _logger;

    public TwitchFixModel(IObsProfile profile, IObsProcess process, IObsController obs, IRelayEngine relay, ISettingsService settings, ITwitchFixOffer offer, TimeProvider time, ILogger<TwitchFixModel> logger)
        : base(new TwitchFixState(null, false, null, null, false))
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(obs);
        ArgumentNullException.ThrowIfNull(relay);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(offer);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _profile = profile;
        _process = process;
        _obs = obs;
        _relay = relay;
        _settings = settings;
        _offer = offer;
        _time = time;
        _logger = logger;
        profile.Changed += OnChanged;
        process.StatusChanged += OnChanged;
        obs.StatusChanged += OnChanged;
        relay.StatusChanged += OnChanged;
        var view = Work();
        UpdateQuietly(s => s with { View = view });
    }

    /// <summary>The compact offer was dismissed with "Not now" and isn't back yet.</summary>
    public bool Hidden => _offer.HiddenUntilRestart;

    public void HideUntilRestart() => _offer.HideUntilRestart();

    public void DismissMessage() => UpdateWhileOpen(s => s with { Message = null });

    /// <summary>Reads OBS's files again. Reading is best effort: when it fails, the card just doesn't change.</summary>
    public async Task RefreshAsync()
    {
        try
        {
            await _profile.RefreshAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Couldn't read the video program's settings files for the sign-in card");
        }

        Recalculate();
    }

    /// <summary>
    /// Asks <paramref name="confirm"/> first, then removes the old sign-in. Does nothing while a fix is running or when
    /// the card has no fix to offer.
    /// </summary>
    public async Task FixAsync(Func<ConfirmView, Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);
        var state = State;
        if (state.Working || state.View is not { DisabledReason: null } view) return;
        var ask = new ConfirmView(
            view.Title + "?",
            view.WhatHappens + TwitchFixWords.ConfirmNote,
            view.ButtonText);
        if (!await confirm(ask).ConfigureAwait(false)) return;

        UpdateWhileOpen(s => s with { Working = true, Message = null, Progress = TwitchFixWords.BackingUp });
        var progress = new InOrderProgress<string>(text => UpdateWhileOpen(s => s.Working ? s with { Progress = text } : s));
        try
        {
            var result = await _profile.FixTwitchSignInAsync(progress).ConfigureAwait(false);
            UpdateWhileOpen(s => s with { MessageOk = result.Ok, Message = result.Message });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Removing the old Twitch sign-in didn't finish");
            var text = ObsErrors.Describe(ex, _settings.Current.UsesBuiltInEngine());
            UpdateWhileOpen(s => s with { MessageOk = false, Message = text });
        }
        finally
        {
            var view2 = Work();
            UpdateWhileOpen(s => s with { Working = false, Progress = null, View = view2 });
        }
    }

    private TwitchFixView? Work() => StudioPresenter.TwitchFix(_profile.Current, _process.Status, _obs.Status, _relay.Status);

    private void Recalculate()
    {
        var view = Work();
        UpdateWhileOpen(s => s with { View = view });
    }

    private void OnChanged(object? sender, EventArgs e) => Recalculate();

    public void Dispose()
    {
        _profile.Changed -= OnChanged;
        _process.StatusChanged -= OnChanged;
        _obs.StatusChanged -= OnChanged;
        _relay.StatusChanged -= OnChanged;
        Close();
    }
}
