using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using RiftBrief.Core.Config;
using RiftBrief.Core.Models;

namespace RiftBrief.Core.Lcu;

public sealed class ChampSelectStateMachine : IDisposable
{
    private readonly FeatureFlags _features;
    private readonly ILogger<ChampSelectStateMachine> _logger;
    private readonly object _gate = new();

    private CancellationTokenSource? _activeSessionCts;
    private string? _lastProcessedFingerprint;
    private long? _lastNotifiedPickActionId;
    private string _lastPhase = string.Empty;

    public bool IsInSession { get; private set; }
    public bool IsLocalPlayerActivePickTurn { get; private set; }
    public string? LastProcessedFingerprint => _lastProcessedFingerprint;

    public event Action<LcuSessionSnapshot, string, CancellationToken>? OnFinalizationReady;
    public event Action<LcuSessionSnapshot>? OnSessionUpdated;
    public event Action<string>? OnSessionEnded;
    public event Action<LcuSessionSnapshot>? OnMyTurnToPick;
    public event Action<string>? OnPhaseChanged;

    public ChampSelectStateMachine(
        FeatureFlags features,
        ILogger<ChampSelectStateMachine> logger)
    {
        _features = features;
        _logger = logger;
    }

    public void ProcessWampEvent(string eventType, LcuSessionSnapshot? snapshot)
    {
        if (string.Equals(eventType, "Delete", StringComparison.OrdinalIgnoreCase))
        {
            EndSession("Champ Select abgebrochen (Dodge).");
            return;
        }

        ProcessSnapshot(snapshot);
    }

    public void ProcessSnapshot(LcuSessionSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return;
        }

        LcuSessionSnapshot? pickTurnSnapshot = null;
        LcuSessionSnapshot? finalizationSnapshot = null;
        string? finalizationFingerprint = null;
        CancellationToken finalizationToken = default;
        string? phaseChanged = null;

        lock (_gate)
        {
            IsInSession = true;
            var phase = snapshot.Timer.Phase?.Trim() ?? string.Empty;
            if (!string.Equals(phase, _lastPhase, StringComparison.OrdinalIgnoreCase))
            {
                _lastPhase = phase;
                phaseChanged = phase;
            }

            var activePickAction = FindLocalActivePickAction(snapshot);
            IsLocalPlayerActivePickTurn = activePickAction is not null;

            if (_features.EnableDraftAdvisor &&
                activePickAction is not null &&
                _lastNotifiedPickActionId != activePickAction.Id)
            {
                _lastNotifiedPickActionId = activePickAction.Id;
                pickTurnSnapshot = snapshot;
            }

            // Ignore pure hover updates and all non-FINALIZATION phases for briefing generation.
            if (!string.Equals(phase, "FINALIZATION", StringComparison.OrdinalIgnoreCase))
            {
                goto RaiseEvents;
            }

            var fingerprint = ComputeDraftFingerprint(snapshot);
            if (string.Equals(fingerprint, _lastProcessedFingerprint, StringComparison.Ordinal))
            {
                _logger.LogDebug("Ignoring duplicate FINALIZATION update for fingerprint {Fingerprint}.", fingerprint);
                goto RaiseEvents;
            }

            CancelActiveSessionLocked();
            _activeSessionCts = new CancellationTokenSource();
            _lastProcessedFingerprint = fingerprint;

            finalizationSnapshot = snapshot;
            finalizationFingerprint = fingerprint;
            finalizationToken = _activeSessionCts.Token;
        }

    RaiseEvents:
        OnSessionUpdated?.Invoke(snapshot);

        if (!string.IsNullOrWhiteSpace(phaseChanged))
        {
            OnPhaseChanged?.Invoke(phaseChanged);
        }

        if (pickTurnSnapshot is not null)
        {
            OnMyTurnToPick?.Invoke(pickTurnSnapshot);
        }

        if (finalizationSnapshot is not null && finalizationFingerprint is not null)
        {
            _logger.LogInformation("FINALIZATION reached. Triggering briefing for fingerprint {Fingerprint}.", finalizationFingerprint);
            OnFinalizationReady?.Invoke(finalizationSnapshot, finalizationFingerprint, finalizationToken);
        }
    }

    public void HandleConnectionLost()
    {
        EndSession("Verbindung zum League Client getrennt.");
    }

    public static string ComputeDraftFingerprint(LcuSessionSnapshot snapshot)
    {
        var sb = new StringBuilder();
        sb.Append("local:").Append(snapshot.LocalPlayerCellId).Append('|');

        sb.Append("my:");
        foreach (var p in snapshot.MyTeam.OrderBy(x => x.CellId))
        {
            sb.Append(p.CellId).Append(':')
              .Append(p.ChampionId).Append(':')
              .Append(p.Spell1Id).Append(':')
              .Append(p.Spell2Id).Append(';');
        }

        sb.Append("|their:");
        foreach (var p in snapshot.TheirTeam.OrderBy(x => x.CellId))
        {
            sb.Append(p.CellId).Append(':')
              .Append(p.ChampionId).Append(':')
              .Append(p.Spell1Id).Append(':')
              .Append(p.Spell2Id).Append(';');
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash)[..16];
    }

    public void Dispose()
    {
        lock (_gate)
        {
            CancelActiveSessionLocked();
        }
    }

    private void EndSession(string reason)
    {
        bool shouldNotify;
        lock (_gate)
        {
            shouldNotify = IsInSession || _activeSessionCts is not null;
            CancelActiveSessionLocked();
            IsInSession = false;
            IsLocalPlayerActivePickTurn = false;
            _lastProcessedFingerprint = null;
            _lastNotifiedPickActionId = null;
            _lastPhase = string.Empty;
        }

        if (shouldNotify)
        {
            _logger.LogInformation("Champ Select session ended: {Reason}", reason);
            OnSessionEnded?.Invoke(reason);
        }
    }

    private void CancelActiveSessionLocked()
    {
        if (_activeSessionCts is null)
        {
            return;
        }

        try
        {
            if (!_activeSessionCts.IsCancellationRequested)
            {
                _activeSessionCts.Cancel();
            }
        }
        finally
        {
            _activeSessionCts.Dispose();
            _activeSessionCts = null;
        }
    }

    private static LcuAction? FindLocalActivePickAction(LcuSessionSnapshot snapshot)
    {
        foreach (var turn in snapshot.Actions)
        {
            foreach (var action in turn)
            {
                if (action.ActorCellId == snapshot.LocalPlayerCellId &&
                    string.Equals(action.Type, "pick", StringComparison.OrdinalIgnoreCase) &&
                    action.IsInProgress &&
                    !action.Completed)
                {
                    return action;
                }
            }
        }

        return null;
    }
}
