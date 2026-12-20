using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using RiftBrief.Core.Models;

namespace RiftBrief.Core.Lcu;

public enum MatchSessionPhase
{
    Idle,
    InChampSelect,
    LoadingGame,
    InGame,
    PostGame
}

/// <summary>
/// Central match lifecycle coordinator across LCU Gameflow phases, Champ Select WAMP events,
/// and Live Client Data fallback.
///
/// Verified LCU event ordering (Ranked Flex capture):
/// - Dodge / Abbruch:  gameflow-phase -> Lobby (~8 ms BEFORE) champ-select Delete
/// - Normal GameStart: gameflow-phase -> GameStart (~1.36 s BEFORE) champ-select Delete
///                     gameflow-phase -> InProgress (~2 ms BEFORE) champ-select Delete
/// - Champ Select:     champ-select Create (~25 ms BEFORE) gameflow-phase -> ChampSelect
/// </summary>
public sealed class MatchSessionCoordinator : IDisposable
{
    private readonly ChampSelectStateMachine _champSelect;
    private readonly ILogger<MatchSessionCoordinator> _logger;
    private readonly object _gate = new();

    private CancellationTokenSource? _activeMatchCts;
    private MatchSessionPhase _currentPhase = MatchSessionPhase.Idle;
    private bool _gameStartDispatched;
    private string? _lastBriefedMatchKey;
    private int? _lastLocalChampionId;

    public MatchSessionPhase CurrentPhase
    {
        get
        {
            lock (_gate)
            {
                return _currentPhase;
            }
        }
    }

    public int? LastLocalChampionId
    {
        get
        {
            lock (_gate)
            {
                return _lastLocalChampionId;
            }
        }
    }

    public string? LastBriefedMatchKey
    {
        get
        {
            lock (_gate)
            {
                return _lastBriefedMatchKey;
            }
        }
    }

    public event Action<MatchSessionPhase>? OnPhaseChanged;
    public event Action<CancellationToken>? OnGameStartReached;
    public event Action<string>? OnMatchCancelled;
    public event Action? OnMatchEnded;

    public MatchSessionCoordinator(
        ChampSelectStateMachine champSelect,
        ILogger<MatchSessionCoordinator> logger)
    {
        _champSelect = champSelect;
        _logger = logger;
    }

    public void ProcessGameflowPhase(string? rawPhase)
    {
        var phase = rawPhase?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(phase))
        {
            return;
        }

        MatchSessionPhase? phaseToNotify = null;
        CancellationToken? gameStartToken = null;
        string? cancelReason = null;
        var shouldFireEnded = false;

        lock (_gate)
        {
            switch (phase.ToUpperInvariant())
            {
                case "CHAMPSELECT":
                    _gameStartDispatched = false;
                    _lastBriefedMatchKey = null;
                    if (_currentPhase != MatchSessionPhase.InChampSelect)
                    {
                        _currentPhase = MatchSessionPhase.InChampSelect;
                        phaseToNotify = _currentPhase;
                    }
                    break;

                case "GAMESTART":
                    if (_currentPhase != MatchSessionPhase.LoadingGame)
                    {
                        _currentPhase = MatchSessionPhase.LoadingGame;
                        phaseToNotify = _currentPhase;
                    }

                    if (!_gameStartDispatched)
                    {
                        _gameStartDispatched = true;
                        CancelActiveMatchLocked();
                        _activeMatchCts = new CancellationTokenSource();
                        gameStartToken = _activeMatchCts.Token;
                    }
                    break;

                case "INPROGRESS":
                    if (_currentPhase != MatchSessionPhase.InGame)
                    {
                        _currentPhase = MatchSessionPhase.InGame;
                        phaseToNotify = _currentPhase;
                    }

                    // If RiftBrief started mid-game or GameStart was missed, still trigger once.
                    if (!_gameStartDispatched)
                    {
                        _gameStartDispatched = true;
                        CancelActiveMatchLocked();
                        _activeMatchCts = new CancellationTokenSource();
                        gameStartToken = _activeMatchCts.Token;
                    }
                    break;

                case "WAITINGFORSTATS":
                case "PREENDOFGAME":
                case "ENDOFGAME":
                    var wasInMatch = _currentPhase is MatchSessionPhase.LoadingGame or MatchSessionPhase.InGame;
                    CancelActiveMatchLocked();
                    _gameStartDispatched = false;
                    _lastBriefedMatchKey = null;
                    _lastLocalChampionId = null;

                    if (_currentPhase != MatchSessionPhase.PostGame)
                    {
                        _currentPhase = MatchSessionPhase.PostGame;
                        phaseToNotify = _currentPhase;
                    }

                    if (wasInMatch)
                    {
                        shouldFireEnded = true;
                    }
                    break;

                case "LOBBY":
                case "MATCHMAKING":
                case "READYCHECK":
                case "NONE":
                    var prev = _currentPhase;
                    CancelActiveMatchLocked();
                    _gameStartDispatched = false;
                    _lastBriefedMatchKey = null;
                    _lastLocalChampionId = null;

                    if (_currentPhase != MatchSessionPhase.Idle)
                    {
                        _currentPhase = MatchSessionPhase.Idle;
                        phaseToNotify = _currentPhase;
                    }

                    if (prev is MatchSessionPhase.InChampSelect or MatchSessionPhase.LoadingGame)
                    {
                        cancelReason = "Champ Select abgebrochen (Dodge).";
                    }
                    else if (prev == MatchSessionPhase.InGame)
                    {
                        shouldFireEnded = true;
                    }
                    break;
            }
        }

        if (phaseToNotify.HasValue)
        {
            _logger.LogInformation("MatchSessionPhase -> {Phase} (LCU gameflow: {RawPhase}).", phaseToNotify.Value, phase);
            OnPhaseChanged?.Invoke(phaseToNotify.Value);
        }

        if (cancelReason is not null)
        {
            OnMatchCancelled?.Invoke(cancelReason);
        }

        if (shouldFireEnded)
        {
            OnMatchEnded?.Invoke();
        }

        if (gameStartToken.HasValue)
        {
            OnGameStartReached?.Invoke(gameStartToken.Value);
        }
    }

    public void ProcessChampSelectEvent(string eventType, LcuSessionSnapshot? snapshot)
    {
        if (snapshot is not null)
        {
            var local = snapshot.MyTeam.FirstOrDefault(m => m.CellId == snapshot.LocalPlayerCellId);
            var champId = local is null ? 0 : (local.ChampionId > 0 ? local.ChampionId : local.ChampionPickIntent);
            if (champId > 0)
            {
                lock (_gate)
                {
                    _lastLocalChampionId = champId;
                }
            }
        }

        MatchSessionPhase? phaseToNotify = null;
        string? cancelReason = null;

        if (string.Equals(eventType, "Delete", StringComparison.OrdinalIgnoreCase))
        {
            lock (_gate)
            {
                // Verified LCU ordering: GameStart / InProgress fires BEFORE champ-select Delete.
                // Never treat champ-select Delete as a Dodge once the game is already starting or running.
                if (_currentPhase is MatchSessionPhase.LoadingGame or MatchSessionPhase.InGame)
                {
                    _logger.LogDebug("Ignoring champ-select Delete while in phase {Phase}.", _currentPhase);
                }
                else if (_currentPhase == MatchSessionPhase.InChampSelect)
                {
                    CancelActiveMatchLocked();
                    _gameStartDispatched = false;
                    _lastBriefedMatchKey = null;
                    _lastLocalChampionId = null;
                    _currentPhase = MatchSessionPhase.Idle;
                    phaseToNotify = _currentPhase;
                    cancelReason = "Champ Select abgebrochen (Dodge).";
                }
            }
        }
        else if (snapshot is not null)
        {
            lock (_gate)
            {
                // champ-select Create often arrives ~25 ms before gameflow-phase -> ChampSelect.
                if (_currentPhase is MatchSessionPhase.Idle or MatchSessionPhase.PostGame)
                {
                    _gameStartDispatched = false;
                    _lastBriefedMatchKey = null;
                    _currentPhase = MatchSessionPhase.InChampSelect;
                    phaseToNotify = _currentPhase;
                }
            }
        }

        _champSelect.ProcessWampEvent(eventType, snapshot);

        if (phaseToNotify.HasValue)
        {
            OnPhaseChanged?.Invoke(phaseToNotify.Value);
        }

        if (cancelReason is not null)
        {
            OnMatchCancelled?.Invoke(cancelReason);
        }
    }

    /// <summary>
    /// Atomically claims briefing generation for a match using an order-independent canonical key
    /// so LCU GameStart and Port 2999 Live Client Data never trigger duplicate Gemini briefings.
    /// </summary>
    public bool TryClaimBriefing(LcuSessionSnapshot snapshot, out string matchKey)
    {
        matchKey = ComputeMatchKey(snapshot);
        lock (_gate)
        {
            if (string.Equals(_lastBriefedMatchKey, matchKey, StringComparison.Ordinal))
            {
                return false;
            }

            _lastBriefedMatchKey = matchKey;
            return true;
        }
    }

    /// <summary>
    /// Releases a claimed match key if briefing generation failed or was cancelled before completion,
    /// allowing fallback triggers (e.g. Port 2999) to retry.
    /// </summary>
    public void ReleaseBriefingClaim(string matchKey)
    {
        lock (_gate)
        {
            if (string.Equals(_lastBriefedMatchKey, matchKey, StringComparison.Ordinal))
            {
                _lastBriefedMatchKey = null;
            }
        }
    }

    public void HandleConnectionLost()
    {
        MatchSessionPhase? phaseToNotify = null;
        lock (_gate)
        {
            CancelActiveMatchLocked();
            _gameStartDispatched = false;
            _lastBriefedMatchKey = null;
            _lastLocalChampionId = null;
            if (_currentPhase != MatchSessionPhase.Idle)
            {
                _currentPhase = MatchSessionPhase.Idle;
                phaseToNotify = _currentPhase;
            }
        }

        _champSelect.HandleConnectionLost();

        if (phaseToNotify.HasValue)
        {
            OnPhaseChanged?.Invoke(phaseToNotify.Value);
        }
    }

    /// <summary>
    /// Order-independent match key based on local champion, both teams' sorted champion IDs,
    /// and normalized summoner spell pairs (independent of CellId order or Spell1/Spell2 order).
    /// </summary>
    public static string ComputeMatchKey(LcuSessionSnapshot snapshot)
    {
        var localChamp = snapshot.MyTeam
            .FirstOrDefault(m => m.CellId == snapshot.LocalPlayerCellId)?.ChampionId ?? 0;

        var sb = new StringBuilder();
        sb.Append("local:").Append(localChamp).Append("|my:");
        foreach (var entry in FormatCanonicalTeam(snapshot.MyTeam))
        {
            sb.Append(entry).Append(';');
        }

        sb.Append("|their:");
        foreach (var entry in FormatCanonicalTeam(snapshot.TheirTeam))
        {
            sb.Append(entry).Append(';');
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash)[..16];
    }

    private static IEnumerable<string> FormatCanonicalTeam(IReadOnlyList<LcuTeamMember> team)
    {
        return team
            .Select(p =>
            {
                var sMin = Math.Min(p.Spell1Id, p.Spell2Id);
                var sMax = Math.Max(p.Spell1Id, p.Spell2Id);
                return $"{p.ChampionId}:{sMin},{sMax}";
            })
            .OrderBy(s => s, StringComparer.Ordinal);
    }

    private void CancelActiveMatchLocked()
    {
        if (_activeMatchCts is null)
        {
            return;
        }

        try
        {
            if (!_activeMatchCts.IsCancellationRequested)
            {
                _activeMatchCts.Cancel();
            }
        }
        finally
        {
            _activeMatchCts.Dispose();
            _activeMatchCts = null;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            CancelActiveMatchLocked();
        }
    }
}
