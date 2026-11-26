using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Security;

namespace StreamStudio.Core.Relay;

internal sealed partial class RelayEngine
{
    private sealed class DestinationSupervisor
    {
        private readonly RelayEngine _owner;
        private FfmpegDestinationPlan _plan;
        private readonly string _ffmpegPath;
        private readonly TimeProvider _time;
        private readonly ILogger _logger;
        private readonly ISecretMasker _masker;
        private readonly CancellationTokenSource _cts = new();
        private readonly ObservableState<DestinationStatus> _status;
        private Task? _task;
        private DateTimeOffset? _attemptLiveSince;
        private DateTimeOffset? _slowSince;
        private readonly List<string> _warnings = [];
        private bool _usedCpuFallback;
        private bool _usesPicture;

        public DestinationSupervisor(RelayEngine owner, DestinationSettingsSnapshot snapshot, FfmpegDestinationPlan plan, bool usesPicture, string ffmpegPath, TimeProvider time, ILogger logger, ISecretMasker masker)
        {
            _owner = owner;
            Snapshot = snapshot;
            _plan = plan;
            _usesPicture = usesPicture;
            _ffmpegPath = ffmpegPath;
            _time = time;
            _logger = logger;
            _masker = masker;
            // Every change makes a new status, and each one is announced.
            _status = new ObservableState<DestinationStatus>(
                new DestinationStatus(snapshot.Id, snapshot.DisplayName, snapshot.Kind, snapshot.Mode, DestinationPhase.Connecting, null, null, null, 0, null, null, null, false, plan.Encoder, FfmpegArgs.IsSecureTarget(plan.TargetUrl)),
                this,
                ReferenceEqualityComparer.Instance);
        }

        public event EventHandler? Changed
        {
            add => _status.Changed += value;
            remove => _status.Changed -= value;
        }

        public DestinationSettingsSnapshot Snapshot { get; }
        public DestinationStatus Status => _status.Current;
        public IReadOnlyList<string> Warnings => _warnings;
        public int? ProcessId { get; private set; }

        /// <summary>True while it forwards TikTok's own picture from the built-in engine (rather than re-encoding).</summary>
        public bool UsesPicture => Volatile.Read(ref _usesPicture);

        public void Start() => _task = Task.Run(RunAsync);

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            _cts.Cancel();
            if (_task is not null) await WaitNoThrowAsync(_task).ConfigureAwait(false);
            _cts.Dispose();
        }

        private async Task RunAsync()
        {
            var backoffs = new[] { 2, 5, 10, 20, 30 };
            var attempt = 0;
            string? previousError = null;
            string? previousDetail = null;
            while (!_cts.IsCancellationRequested)
            {
                attempt++;
                _attemptLiveSince = null;
                var started = _time.GetUtcNow();
                var encoder = _plan.Encoder;
                _status.Update(s => s with { Phase = DestinationPhase.Connecting, Attempt = attempt, NextRetryAt = null, LastError = previousError, LastErrorDetail = previousDetail, Encoder = encoder });
                if (UsesPicture)
                {
                    try
                    {
                        if (!await _owner.EnsureVerticalPictureAsync(_cts.Token).ConfigureAwait(false))
                        {
                            await SwitchToReencodeAsync().ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException) when (_cts.IsCancellationRequested)
                    {
                        break;
                    }
                }

                var arguments = _plan.Arguments;
                if (FfmpegArgs.IsSecureTarget(_plan.TargetUrl))
                {
                    var refused = await CheckSecureConnectionAsync().ConfigureAwait(false);
                    if (_cts.IsCancellationRequested) break;
                    if (refused is { } problem)
                    {
                        previousError = problem.Error;
                        previousDetail = problem.Detail;
                        attempt = await RetryDelayAsync(backoffs, attempt, previousError, previousDetail, liveLongEnough: false).ConfigureAwait(false);
                        continue;
                    }

                    // Read again for each start: it picks up a root certificate Windows may just have fetched for this server.
                    if (CurrentTrustedRoots() is not { } trustedRoots)
                    {
                        previousError = RelayErrorMapper.TrustedListUnavailable(Snapshot);
                        previousDetail = "Stream Studio couldn't get its list of trusted certificates ready, so FFmpeg wasn't started and nothing was sent.";
                        _logger.LogWarning("{Destination}: {Detail}", Snapshot.DisplayName, previousDetail);
                        attempt = await RetryDelayAsync(backoffs, attempt, previousError, previousDetail, liveLongEnough: false).ConfigureAwait(false);
                        continue;
                    }

                    arguments = FfmpegArgs.WithTrustedRoots(arguments, trustedRoots);
                }

                List<string> stderr = [];
                IChildProcess? process = null;
                try
                {
                    process = _owner._processLauncher.Start(_ffmpegPath, arguments, _owner._paths.RuntimeDir);
                    ProcessId = process.Id;
                    _owner.Adopt(process, "FFmpeg");
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    previousError = $"Couldn't start FFmpeg for {Snapshot.DisplayName}. Check the streaming tools in Settings.";
                    previousDetail = _masker.Mask(ex.Message);
                    attempt = await RetryDelayAsync(backoffs, attempt, previousError, previousDetail, liveLongEnough: false).ConfigureAwait(false);
                    continue;
                }

                using (process)
                {
                    var parser = new FfmpegProgressParser();
                    var stdoutTask = ReadProcessLinesAsync(process.StandardOutput, line =>
                    {
                        var progress = parser.AddLine(line);
                        if (progress is not null) OnProgress(progress);
                    }, _cts.Token);
                    var stderrTask = ReadProcessLinesAsync(process.StandardError, line =>
                    {
                        var masked = _masker.Mask(line);
                        lock (stderr)
                        {
                            stderr.Add(masked);
                            if (stderr.Count > 20) stderr.RemoveAt(0);
                        }
                        _logger.LogWarning("FFmpeg {Destination}: {Line}", Snapshot.DisplayName, masked);
                    }, _cts.Token);

                    try
                    {
                        await process.WaitForExitAsync(_cts.Token).ConfigureAwait(false);
                        try { await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); } catch (TimeoutException) { }
                    }
                    catch (OperationCanceledException)
                    {
                        await StopProcessAsync(process, CancellationToken.None).ConfigureAwait(false);
                        break;
                    }

                    if (_cts.IsCancellationRequested) break;
                    string[] lines;
                    lock (stderr) lines = [.. stderr];
                    var detail = lines.LastOrDefault(static s => !string.IsNullOrWhiteSpace(s)) ?? $"FFmpeg exited with code {process.ExitCode}.";
                    var liveLongEnough = _attemptLiveSince is not null && _time.GetUtcNow() - _attemptLiveSince >= TimeSpan.FromSeconds(30);
                    if (ShouldFallbackToCpu(detail))
                    {
                        _usedCpuFallback = true;
                        var warning = "Your graphics card couldn't encode the vertical video, so Stream Studio switched to the CPU.";
                        if (!_warnings.Contains(warning, StringComparer.Ordinal)) _warnings.Add(warning);
                        _plan = _owner.BuildCpuFallbackPlan(Snapshot, _plan.TargetUrl);
                        previousError = warning;
                        previousDetail = detail;
                        attempt--;
                        continue;
                    }

                    previousError = RelayErrorMapper.Map(Snapshot, detail, _time.GetUtcNow() - started, lines);
                    previousDetail = RelayErrorMapper.FindSecureProblem(lines) ?? detail;
                    attempt = await RetryDelayAsync(backoffs, attempt, previousError, previousDetail, liveLongEnough).ConfigureAwait(false);
                }
            }
            ProcessId = null;
            _status.Update(s => s with { Phase = DestinationPhase.Stopped, NextRetryAt = null });
        }

        /// <summary>
        /// Asks Windows whether the platform's secure server can be trusted, before FFmpeg sends it anything. Returns what
        /// to show when it can't; null to go ahead (FFmpeg checks the certificate itself too).
        /// </summary>
        private async Task<(string Error, string Detail)?> CheckSecureConnectionAsync()
        {
            var check = _owner._secureCheck;
            // The address holds the key: only its server name and port are used, and it's never logged.
            if (check is null || !Uri.TryCreate(_plan.TargetUrl, UriKind.Absolute, out var target) || string.IsNullOrEmpty(target.IdnHost)) return null;
            SecureConnectionResult result;
            try
            {
                result = await check.CheckAsync(target.IdnHost, target.Port > 0 ? target.Port : 443, _cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Couldn't check the secure connection to {Destination}; FFmpeg still checks it.", Snapshot.DisplayName);
                return null;
            }

            if (result.Outcome != SecureConnectionOutcome.CertificateRejected) return null;
            var detail = "Windows didn't trust the server's certificate: " + _masker.Mask(result.Detail ?? "no reason given") + ".";
            _logger.LogWarning("{Destination}: {Detail} Nothing was sent.", Snapshot.DisplayName, detail);
            return (RelayErrorMapper.SecureConnectionFailed(Snapshot, result.ClockLooksWrong), detail);
        }

        /// <summary>
        /// The list of certificate authorities FFmpeg checks the platform's server against, as FFmpeg can open it; null
        /// when there's no current list, and FFmpeg isn't started.
        /// </summary>
        private string? CurrentTrustedRoots()
        {
            string? path;
            try
            {
                path = _owner._trustedRoots?.Refresh();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Couldn't get the list of trusted certificates ready for {Destination}.", Snapshot.DisplayName);
                return null;
            }

            return FfmpegArgs.TrustedRootsArgument(path, _owner._paths.RuntimeDir);
        }

        /// <summary>
        /// TikTok's own picture isn't coming: for the rest of this stream it re-encodes the middle of the normal
        /// picture, as before 0.5.
        /// </summary>
        private async Task SwitchToReencodeAsync()
        {
            await _owner.GiveUpVerticalPictureAsync().ConfigureAwait(false);
            Volatile.Write(ref _usesPicture, false);
            var warning = $"{Snapshot.DisplayName} shows the middle of your picture for the rest of this stream, including any chat in it, because your TikTok layout couldn't start.";
            if (!_warnings.Contains(warning, StringComparer.Ordinal)) _warnings.Add(warning);
            _plan = await _owner.BuildVerticalReencodePlanAsync(Snapshot, _plan.TargetUrl, _cts.Token).ConfigureAwait(false);
            var encoder = _plan.Encoder;
            _status.Update(s => s with { Encoder = encoder });
        }

        private async Task<int> RetryDelayAsync(int[] backoffs, int attempt, string error, string detail, bool liveLongEnough)
        {
            if (liveLongEnough)
            {
                attempt = 1;
            }
            var backoff = backoffs[Math.Min(attempt - 1, backoffs.Length - 1)];
            var nextRetry = _time.GetUtcNow().AddSeconds(backoff);
            _status.Update(s => s with { Phase = DestinationPhase.Retrying, Attempt = attempt, NextRetryAt = nextRetry, LastError = error, LastErrorDetail = detail });
            try { await Task.Delay(TimeSpan.FromSeconds(backoff), _time, _cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            return attempt;
        }

        private bool ShouldFallbackToCpu(string detail)
        {
            if (_usedCpuFallback || string.Equals(_plan.Encoder, FfmpegArgs.CopyEncoder, StringComparison.Ordinal) || string.Equals(_plan.Encoder, "libx264", StringComparison.OrdinalIgnoreCase)) return false;
            return detail.Contains("Error while opening encoder", StringComparison.OrdinalIgnoreCase)
                || detail.Contains("No capable devices found", StringComparison.OrdinalIgnoreCase)
                || detail.Contains("Cannot load nvcuda.dll", StringComparison.OrdinalIgnoreCase)
                || detail.Contains("OpenEncodeSessionEx failed", StringComparison.OrdinalIgnoreCase)
                || detail.Contains("No device available for encoder", StringComparison.OrdinalIgnoreCase)
                || detail.Contains("Could not open encoder", StringComparison.OrdinalIgnoreCase);
        }

        private void OnProgress(FfmpegProgress progress)
        {
            if (progress.OutputTime > TimeSpan.Zero && Status.Phase != DestinationPhase.Live)
            {
                var liveSince = _attemptLiveSince = _time.GetUtcNow();
                _status.Update(s => s with { Phase = DestinationPhase.Live, LiveSince = liveSince, LastError = null, LastErrorDetail = null });
            }
            _status.Update(s => s.Phase == DestinationPhase.Live ? s with { BitrateKbps = progress.BitrateKbps ?? s.BitrateKbps, Speed = progress.Speed ?? s.Speed } : s);
            if (!string.Equals(_plan.Encoder, FfmpegArgs.CopyEncoder, StringComparison.Ordinal) && progress.Speed is < 0.95)
            {
                _slowSince ??= _time.GetUtcNow();
                if (_time.GetUtcNow() - _slowSince > TimeSpan.FromSeconds(10))
                {
                    var warning = $"Your PC can't keep up with the vertical video for {Snapshot.DisplayName}. Try the Light preset in Settings, or lower OBS's output resolution.";
                    if (!_warnings.Contains(warning, StringComparer.Ordinal)) _warnings.Add(warning);
                }
            }
            else _slowSince = null;
        }
    }
}




