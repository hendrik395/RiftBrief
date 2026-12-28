using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using RiftBrief.Core.Lcu;

namespace RiftBrief.Core.PostGame;

public enum ReviewState
{
    Running,
    Ready,
    WaitingForRiot,
    KeyInvalid,
    Failed,
    Skipped
}

public sealed record ReviewStatus(ReviewState State, string Text, string? ReviewPath = null)
{
    public bool CanRetry => State is ReviewState.WaitingForRiot or ReviewState.KeyInvalid or ReviewState.Failed;
}

/// <summary>
/// Starts RiftReview automatically after ranked matches. The match is queued at game start (the only
/// moment the LCU reliably exposes its ID) and worked off after the match or on the next start.
/// </summary>
public sealed class PostGameReviewService : IDisposable
{
    private static readonly HashSet<int> RankedQueueIds = [420, 440]; // Solo/Duo, Flex
    private static readonly TimeSpan[] RiotIndexBackoff =
        [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(60)];
    private static readonly TimeSpan LateRetryInterval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan CaptureRetryDelay = TimeSpan.FromSeconds(2);
    private const int MaxCaptureAttempts = 15;

    // Aborted loading screens leave an ID that never gets a match at Riot.
    private static readonly TimeSpan MaxPendingAge = TimeSpan.FromDays(3);

    // Failures can come from the RiftReview setup, so they get more time to be fixed.
    private static readonly TimeSpan MaxFailedAge = TimeSpan.FromDays(14);

    private readonly MatchSessionCoordinator _coordinator;
    private readonly ILcuGameflowProvider _gameflowProvider;
    private readonly IRiftReviewRunner _runner;
    private readonly PendingReviewStore _store;
    private readonly string _platformId;
    private readonly ILogger<PostGameReviewService> _logger;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<bool> _isGameRunning;
    private readonly Channel<bool> _signal = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    private volatile string? _activeMatchId;
    private volatile string? _unopenedReviewPath;

    public event Action<ReviewStatus>? OnStatusChanged;

    public PostGameReviewService(
        MatchSessionCoordinator coordinator,
        ILcuGameflowProvider gameflowProvider,
        IRiftReviewRunner runner,
        PendingReviewStore store,
        string region,
        ILogger<PostGameReviewService> logger,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<bool>? isGameRunning = null)
    {
        _coordinator = coordinator;
        _gameflowProvider = gameflowProvider;
        _runner = runner;
        _store = store;
        _platformId = ToPlatformId(region);
        _logger = logger;
        _delay = delay ?? Task.Delay;
        _isGameRunning = isGameRunning ?? IsGameProcessRunning;

        _coordinator.OnGameStartReached += HandleGameStart;
        _coordinator.OnPhaseChanged += HandlePhaseChanged;
    }

    public static string ToPlatformId(string region) => region.Trim().ToUpperInvariant() switch
    {
        "EUW" => "EUW1",
        "EUNE" => "EUN1",
        "NA" => "NA1",
        "BR" => "BR1",
        "TR" => "TR1",
        "JP" => "JP1",
        "OCE" => "OC1",
        "LAN" => "LA1",
        "LAS" => "LA2",
        var other => other
    };

    /// <summary>Works off pending matches now, e.g. after the user renewed the Riot key.</summary>
    public void RequestProcessing() => _signal.Writer.TryWrite(true);

    /// <summary>Until this call, later status messages keep offering the finished review.</summary>
    public void MarkReviewOpened(string path)
    {
        if (_unopenedReviewPath == path)
        {
            _unopenedReviewPath = null;
        }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                var retryLater = false;
                try
                {
                    retryLater = await ProcessPendingAsync(ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Processing pending reviews failed.");
                }

                await WaitForSignalAsync(retryLater ? LateRetryInterval : Timeout.InfiniteTimeSpan, ct)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // App shutting down; unfinished matches stay queued.
        }
    }

    /// <summary>Returns true if a match is not available at Riot yet and should be retried later.</summary>
    public async Task<bool> ProcessPendingAsync(CancellationToken ct)
    {
        var pending = (await _store.LoadAsync(ct).ConfigureAwait(false))
            .OrderBy(r => r.CapturedUtc)
            .ToList();

        // Without a client connection the phase is Idle although the match may still be running.
        // No end-of-game event is guaranteed then, so that match is checked again later.
        var phase = _coordinator.CurrentPhase;
        var inMatch = phase is MatchSessionPhase.LoadingGame or MatchSessionPhase.InGame;
        var runsUnobserved = !inMatch && phase != MatchSessionPhase.PostGame && pending.Count > 0 && _isGameRunning();
        var retryLater = runsUnobserved;
        if (inMatch || runsUnobserved)
        {
            var runningMatchId = (inMatch ? _activeMatchId : null) ?? pending.LastOrDefault()?.MatchId;
            pending.RemoveAll(r => r.MatchId == runningMatchId);
        }

        if (pending.Count == 0)
        {
            return retryLater;
        }

        if (!_runner.IsAvailable)
        {
            Publish(ReviewState.Failed, "Review nicht möglich: RiftReview wurde nicht gefunden");
            return false;
        }

        foreach (var review in pending)
        {
            var matchId = review.MatchId;
            if (File.Exists(_runner.GetReviewPath(matchId)))
            {
                await _store.RemoveAsync(matchId, ct).ConfigureAwait(false);
                continue;
            }

            // Age only counts after another attempt: the Riot key may have been invalid until now.
            var age = DateTimeOffset.UtcNow - review.CapturedUtc;

            // Only the newest match can still be on its way into Riot's index.
            var backoff = ReferenceEquals(review, pending[^1]) && age <= MaxPendingAge ? RiotIndexBackoff : [];
            var outcome = await RunWithBackoffAsync(matchId, backoff, ct).ConfigureAwait(false);
            switch (outcome)
            {
                case ReviewRunOutcome.Completed:
                    await _store.RemoveAsync(matchId, ct).ConfigureAwait(false);
                    _unopenedReviewPath = _runner.GetReviewPath(matchId);
                    Publish(ReviewState.Ready, $"Review fertig: {_runner.DescribeMatch(matchId)}");
                    break;

                case ReviewRunOutcome.NotReviewable:
                    await _store.RemoveAsync(matchId, ct).ConfigureAwait(false);
                    Publish(ReviewState.Skipped, "Kein Review: Remake, nicht Jungle gespielt oder Daten unbrauchbar");
                    break;

                case ReviewRunOutcome.NotAvailableYet when age > MaxPendingAge:
                    await _store.RemoveAsync(matchId, ct).ConfigureAwait(false);
                    Publish(ReviewState.Skipped, $"Kein Review: {matchId} ist bei Riot nicht verfügbar");
                    break;

                case ReviewRunOutcome.NotAvailableYet:
                    retryLater = true;
                    Publish(ReviewState.WaitingForRiot, "Match bei Riot noch nicht verfügbar – neuer Versuch in 15 min");
                    break;

                case ReviewRunOutcome.KeyInvalid:
                    // Every further match would fail the same way.
                    Publish(ReviewState.KeyInvalid, "Riot API-Key in RiftReview erneuern (.env), dann erneut versuchen");
                    return false;

                default:
                    if (age > MaxFailedAge)
                    {
                        _logger.LogWarning("Dropping {MatchId}: still failing after {Days} days.", matchId, MaxFailedAge.Days);
                        await _store.RemoveAsync(matchId, ct).ConfigureAwait(false);
                    }

                    Publish(ReviewState.Failed, "Review fehlgeschlagen");
                    break;
            }
        }

        return retryLater;
    }

    /// <summary>Queues the running match if it is ranked. Public for tests.</summary>
    public async Task CaptureMatchAsync(CancellationToken ct)
    {
        for (var attempt = 1; attempt <= MaxCaptureAttempts; attempt++)
        {
            var identity = await _gameflowProvider.TryGetMatchIdentityAsync(ct).ConfigureAwait(false);
            if (identity is not null)
            {
                if (!RankedQueueIds.Contains(identity.QueueId))
                {
                    _logger.LogInformation("Queue {QueueId} is not ranked; no automatic review.", identity.QueueId);
                    return;
                }

                var matchId = $"{_platformId}_{identity.GameId}";
                _activeMatchId = matchId;
                await _store.AddAsync(new PendingReview(matchId, DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
                _logger.LogInformation("Queued {MatchId} for review.", matchId);
                return;
            }

            await _delay(CaptureRetryDelay, ct).ConfigureAwait(false);
        }

        _logger.LogWarning("LCU exposed no game ID; this match gets no automatic review.");
    }

    private async Task<ReviewRunOutcome> RunWithBackoffAsync(string matchId, TimeSpan[] backoff, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            Publish(ReviewState.Running, "Review wird erstellt...");
            var outcome = await _runner.RunAsync(matchId, ct).ConfigureAwait(false);
            if (outcome != ReviewRunOutcome.NotAvailableYet || attempt >= backoff.Length)
            {
                return outcome;
            }

            Publish(ReviewState.Running, "Review: warte auf Match-Daten von Riot...");
            await _delay(backoff[attempt], ct).ConfigureAwait(false);
        }
    }

    private async Task WaitForSignalAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            await _signal.Reader.ReadAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Interval elapsed: retry matches Riot had not indexed yet.
        }
    }

    private void HandleGameStart(CancellationToken matchCt)
    {
        _activeMatchId = null;
        _ = Task.Run(async () =>
        {
            try
            {
                await CaptureMatchAsync(matchCt).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Match ended or was aborted before the LCU exposed its ID.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not queue the match for review.");
            }
        }, CancellationToken.None);
    }

    private void HandlePhaseChanged(MatchSessionPhase phase)
    {
        // Idle covers matches whose end was missed because the client disconnected.
        if (phase is MatchSessionPhase.PostGame or MatchSessionPhase.Idle)
        {
            RequestProcessing();
        }
    }

    private void Publish(ReviewState state, string text)
    {
        var path = _unopenedReviewPath;
        if (path is not null && state != ReviewState.Ready)
        {
            text += " (letztes Review liegt bereit)";
        }

        OnStatusChanged?.Invoke(new ReviewStatus(state, text, path));
    }

    private static bool IsGameProcessRunning()
    {
        var processes = Process.GetProcessesByName("League of Legends");
        foreach (var process in processes)
        {
            process.Dispose();
        }

        return processes.Length > 0;
    }

    public void Dispose()
    {
        _coordinator.OnGameStartReached -= HandleGameStart;
        _coordinator.OnPhaseChanged -= HandlePhaseChanged;
    }
}
