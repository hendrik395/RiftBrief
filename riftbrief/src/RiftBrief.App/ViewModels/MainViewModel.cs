using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Microsoft.Extensions.Logging;
using RiftBrief.App.Converters;
using RiftBrief.App.Services;
using RiftBrief.Core.Ai;
using RiftBrief.Core.Cache;
using RiftBrief.Core.Config;
using RiftBrief.Core.DataDragon;
using RiftBrief.Core.Engine;
using RiftBrief.Core.Formatting;
using RiftBrief.Core.Knowledge;
using RiftBrief.Core.Lcu;
using RiftBrief.Core.Mocks;
using RiftBrief.Core.Models;
using RiftBrief.Core.PostGame;
using RiftBrief.Core.PreScoring;

namespace RiftBrief.App.ViewModels;

public sealed class LiveDraftSlot
{
    public string Role { get; init; } = string.Empty;
    public string ChampionName { get; init; } = "—";
    public string IconPath { get; init; } = string.Empty;
    public bool IsLocked { get; init; }
    public bool IsLocalPlayer { get; init; }
    public bool IsOwnJungler { get; init; }
    public bool IsEnemyJungler { get; init; }
    public bool IsTargetLane { get; init; }
    public bool IsHover => !IsLocked && !string.IsNullOrWhiteSpace(ChampionName) && ChampionName != "—";
}

public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly TimeSpan PatchHintInterval = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan PatchReloadInterval = TimeSpan.FromHours(6);

    private readonly ConfigLoader _configLoader;
    private readonly IDataDragonService _dataDragon;
    private readonly ILcuRankProvider _rankProvider;
    private readonly ILcuGameflowProvider _gameflowProvider;
    private readonly MatchSessionCoordinator _coordinator;
    private readonly LcuWebSocketWatcher _lcuWatcher;
    private readonly LiveClientGameWatcher _liveGameWatcher;
    private readonly ChampSelectStateMachine _stateMachine;
    private readonly DraftContextBuilder _contextBuilder;
    private readonly MatchPreScorer _preScorer;
    private readonly IBriefingCoachClient _coachClient;
    private readonly MockDraftLoader _mockLoader;
    private readonly ICoreDataCache? _coreDataCache;
    private readonly IKnowledgeSyncService? _knowledgeSyncService;
    private readonly PostGameReviewService? _reviewService;
    private readonly PatchHintService? _patchHintService;
    private readonly ILogger<MainViewModel> _logger;
    private readonly SynchronizationContext? _uiContext;

    private CancellationTokenSource? _appCts;
    private CancellationToken _appToken = CancellationToken.None;
    private CancellationTokenSource? _mockCts;
    private CancellationTokenSource? _liveDraftIconCts;
    private Task? _watcherTask;
    private Task? _liveGameWatcherTask;
    private Task? _knowledgeSyncTask;
    private Task? _reviewTask;
    private Task? _patchHintTask;

    private CockpitStatusPhase _statusPhase = CockpitStatusPhase.Waiting;
    private string _statusText = "Warte auf League Client...";
    private string _patchText = "Patch ...";
    private string _soloRankText = "SoloQ: PLATINUM";
    private volatile string? _cachedSoloRank;
    private string _knowledgeStatusText = KnowledgeSyncService.OfflineStatusText;
    private string _latencyText = "—";
    private string _activeSourceLabel = "Standby";
    private string? _bannerMessage;
    private bool _isBannerWarning;
    private bool _isDegradedMode;
    private string? _degradedChipText;
    private PreGameBriefing? _briefing;
    private ReviewStatus? _reviewStatus;
    private PatchHint? _patchHint;
    private bool _isInMatch;

    private IReadOnlyList<LiveDraftSlot> _liveAllySlots = [];
    private IReadOnlyList<LiveDraftSlot> _liveEnemySlots = [];
    private string _liveDraftPhaseLabel = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? BriefingUpdated;

    public CockpitStatusPhase StatusPhase
    {
        get => _statusPhase;
        private set => SetProperty(ref _statusPhase, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string PatchText
    {
        get => _patchText;
        private set => SetProperty(ref _patchText, value);
    }

    public string SoloRankText
    {
        get => _soloRankText;
        private set => SetProperty(ref _soloRankText, value);
    }

    public string KnowledgeStatusText
    {
        get => _knowledgeStatusText;
        private set => SetProperty(ref _knowledgeStatusText, value);
    }

    public string LatencyText
    {
        get => _latencyText;
        private set => SetProperty(ref _latencyText, value);
    }

    public string ActiveSourceLabel
    {
        get => _activeSourceLabel;
        private set => SetProperty(ref _activeSourceLabel, value);
    }

    public string? BannerMessage
    {
        get => _bannerMessage;
        private set
        {
            if (SetProperty(ref _bannerMessage, value))
            {
                OnPropertyChanged(nameof(HasBanner));
            }
        }
    }

    public bool HasBanner => !string.IsNullOrWhiteSpace(BannerMessage);

    public bool IsBannerWarning
    {
        get => _isBannerWarning;
        private set => SetProperty(ref _isBannerWarning, value);
    }

    public bool IsDegradedMode
    {
        get => _isDegradedMode;
        private set => SetProperty(ref _isDegradedMode, value);
    }

    public string? DegradedChipText
    {
        get => _degradedChipText;
        private set
        {
            if (SetProperty(ref _degradedChipText, value))
            {
                OnPropertyChanged(nameof(HasDegradedChip));
            }
        }
    }

    public bool HasDegradedChip => !string.IsNullOrWhiteSpace(DegradedChipText);

    public PreGameBriefing? Briefing
    {
        get => _briefing;
        private set
        {
            if (SetProperty(ref _briefing, value))
            {
                OnPropertyChanged(nameof(HasBriefing));
            }
        }
    }

    public bool HasBriefing => Briefing is not null;

    public IReadOnlyList<LiveDraftSlot> LiveAllySlots
    {
        get => _liveAllySlots;
        private set
        {
            if (SetProperty(ref _liveAllySlots, value))
            {
                OnPropertyChanged(nameof(HasLiveDraft));
            }
        }
    }

    public IReadOnlyList<LiveDraftSlot> LiveEnemySlots
    {
        get => _liveEnemySlots;
        private set => SetProperty(ref _liveEnemySlots, value);
    }

    public string LiveDraftPhaseLabel
    {
        get => _liveDraftPhaseLabel;
        private set => SetProperty(ref _liveDraftPhaseLabel, value);
    }

    public bool HasLiveDraft => LiveAllySlots.Count > 0;

    public bool MinimizeToTrayOnClose => _configLoader.LoadAppSettings().Features.MinimizeToTrayOnClose;

    public ReviewStatus? ReviewStatus
    {
        get => _reviewStatus;
        private set
        {
            if (SetProperty(ref _reviewStatus, value))
            {
                OnPropertyChanged(nameof(HasReviewStatus));
                OnPropertyChanged(nameof(CanOpenReview));
            }
        }
    }

    /// <summary>Hidden during a match: the loading screen belongs to the briefing.</summary>
    public bool HasReviewStatus => ReviewStatus is not null && !_isInMatch;
    public bool CanOpenReview => ReviewStatus?.ReviewPath is not null;

    public PatchHint? PatchHint
    {
        get => _patchHint;
        private set
        {
            if (SetProperty(ref _patchHint, value))
            {
                OnPropertyChanged(nameof(HasPatchHint));
            }
        }
    }

    public bool HasPatchHint => PatchHint is not null && !_isInMatch;

    public ICommand OpenPatchBuildsCommand { get; }
    public ICommand AcknowledgePatchCommand { get; }
    public ICommand OpenReviewCommand { get; }
    public ICommand RetryReviewCommand { get; }
    public ICommand TestNextMockCommand { get; }
    public ICommand ReloadPatchCommand { get; }

    public MainViewModel(
        ConfigLoader configLoader,
        IDataDragonService dataDragon,
        ILcuRankProvider rankProvider,
        ILcuGameflowProvider gameflowProvider,
        MatchSessionCoordinator coordinator,
        LcuWebSocketWatcher lcuWatcher,
        LiveClientGameWatcher liveGameWatcher,
        ChampSelectStateMachine stateMachine,
        DraftContextBuilder contextBuilder,
        MatchPreScorer preScorer,
        IBriefingCoachClient coachClient,
        MockDraftLoader mockLoader,
        ILogger<MainViewModel> logger,
        ICoreDataCache? coreDataCache = null,
        IKnowledgeSyncService? knowledgeSyncService = null,
        PostGameReviewService? reviewService = null,
        PatchHintService? patchHintService = null)
    {
        _configLoader = configLoader;
        _dataDragon = dataDragon;
        _rankProvider = rankProvider;
        _gameflowProvider = gameflowProvider;
        _coordinator = coordinator;
        _lcuWatcher = lcuWatcher;
        _liveGameWatcher = liveGameWatcher;
        _stateMachine = stateMachine;
        _contextBuilder = contextBuilder;
        _preScorer = preScorer;
        _coachClient = coachClient;
        _mockLoader = mockLoader;
        _coreDataCache = coreDataCache;
        _knowledgeSyncService = knowledgeSyncService;
        _reviewService = reviewService;
        _patchHintService = patchHintService;
        _logger = logger;
        _uiContext = SynchronizationContext.Current;
        _knowledgeStatusText = _knowledgeSyncService is not null
            ? KnowledgeSyncService.CheckingStatusText
            : KnowledgeSyncService.OfflineStatusText;

        OpenPatchBuildsCommand = new RelayCommand(OpenPatchBuilds);
        AcknowledgePatchCommand = new RelayCommand(() => _ = AcknowledgePatchAsync());
        OpenReviewCommand = new RelayCommand(OpenReview);
        RetryReviewCommand = new RelayCommand(() => _reviewService?.RequestProcessing());
        TestNextMockCommand = new RelayCommand(() => _ = RunMockAsync(null));
        ReloadPatchCommand = new RelayCommand(() => _ = ReloadPatchCacheAsync());

        _lcuWatcher.OnConnectionStatusChanged += HandleLcuConnectionChanged;
        _stateMachine.OnPhaseChanged += HandleChampSelectPhaseChanged;
        _stateMachine.OnSessionUpdated += HandleLiveSessionUpdated;
        _stateMachine.OnFinalizationReady += HandleFinalizationReady;
        _coordinator.OnGameStartReached += HandleGameStartReached;
        _coordinator.OnMatchCancelled += HandleMatchCancelled;
        _coordinator.OnMatchEnded += HandleLiveMatchEnded;
        _coordinator.OnPhaseChanged += HandleMatchPhaseChanged;
        if (_reviewService is not null)
        {
            _reviewService.OnStatusChanged += HandleReviewStatusChanged;
        }

        _liveGameWatcher.OnLiveMatchReady += HandleLiveMatchReady;
        _liveGameWatcher.OnLiveMatchEnded += HandleLiveMatchEnded;
    }

    public async Task StartAsync(int? startupMockIndex = null)
    {
        _appCts = new CancellationTokenSource();
        _appToken = _appCts.Token;

        if (_knowledgeSyncService is not null)
        {
            _knowledgeSyncTask = Task.Run(() => SyncKnowledgeOnStartupAsync(_appToken));
        }

        await ReloadPatchCacheAsync().ConfigureAwait(false);

        _watcherTask = Task.Run(() => _lcuWatcher.RunAsync(_appToken));
        _liveGameWatcherTask = Task.Run(() => _liveGameWatcher.RunAsync(_appToken));

        // A mock instance may run next to the installed app and must not start reviews twice.
        if (_reviewService is not null && startupMockIndex is null)
        {
            _reviewTask = Task.Run(() => _reviewService.RunAsync(_appToken));
        }

        if (_patchHintService is not null && startupMockIndex is null)
        {
            _patchHintTask = Task.Run(() => RunPatchHintLoopAsync(_patchHintService, _appToken));
        }

        if (startupMockIndex.HasValue)
        {
            await RunMockAsync(startupMockIndex.Value).ConfigureAwait(false);
        }
    }

    private async Task SyncKnowledgeOnStartupAsync(CancellationToken ct)
    {
        if (_knowledgeSyncService is null)
        {
            return;
        }

        try
        {
            var result = await _knowledgeSyncService.SyncOnceAsync(ct).ConfigureAwait(false);
            var statusText = KnowledgeSyncService.FormatStatusText(result);
            RunOnUi(() => KnowledgeStatusText = statusText);
        }
        catch (OperationCanceledException)
        {
            // App shutting down.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Knowledge startup sync failed; continuing with offline playbook.");
            RunOnUi(() => KnowledgeStatusText = KnowledgeSyncService.OfflineStatusText);
        }
    }

    public async Task ReloadPatchCacheAsync()
    {
        try
        {
            var settings = _configLoader.LoadAppSettings();
            var ct = _appCts?.Token ?? CancellationToken.None;
            var ddragonTask = _dataDragon.SyncAsync(settings.Region, ct);
            var coreCacheTask = _coreDataCache is not null
                ? SyncCoreCacheSafeAsync(ct)
                : Task.CompletedTask;
            await Task.WhenAll(ddragonTask, coreCacheTask).ConfigureAwait(false);

            RunOnUi(() =>
            {
                PatchText = _dataDragon.IsOfflineCache
                    ? _dataDragon.CurrentPatch
                    : $"Patch {_dataDragon.CurrentPatch}";
                if (!string.IsNullOrWhiteSpace(settings.DefaultSoloRank))
                {
                    SoloRankText = $"SoloQ: {settings.DefaultSoloRank.Trim().ToUpperInvariant()}";
                }
            });

            await RefreshSoloRankAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // App shutting down.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Patch reload failed.");
            RunOnUi(() => PatchText = "Cache (Offline)");
        }
    }

    private async Task SyncCoreCacheSafeAsync(CancellationToken ct)
    {
        if (_coreDataCache is null)
        {
            return;
        }

        try
        {
            await _coreDataCache.SyncOnStartupAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // App shutting down.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Core cache startup sync failed; continuing with N-1 fallback.");
        }
    }

    public async Task RunMockAsync(int? mockIndex)
    {
        CancellationTokenSource localCts;
        lock (this)
        {
            _mockCts?.Cancel();
            _mockCts?.Dispose();
            _mockCts = CancellationTokenSource.CreateLinkedTokenSource(_appCts?.Token ?? CancellationToken.None);
            localCts = _mockCts;
        }

        try
        {
            var (fileName, snapshot) = mockIndex.HasValue
                ? await _mockLoader.LoadMockAsync(mockIndex.Value, localCts.Token).ConfigureAwait(false)
                : await _mockLoader.LoadNextMockAsync(localCts.Token).ConfigureAwait(false);

            var fingerprint = ChampSelectStateMachine.ComputeDraftFingerprint(snapshot);
            await ExecuteBriefingPipelineAsync(snapshot, fingerprint, $"Mock: {fileName}", localCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Replaced by newer mock run or shutdown.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Mock draft execution failed.");
            RunOnUi(() =>
            {
                StatusPhase = CockpitStatusPhase.Error;
                StatusText = "Mock-Fehler";
                BannerMessage = ex.Message;
                DegradedChipText = "⚠ Mock-Fehler";
                IsDegradedMode = true;
                IsBannerWarning = true;
            });
        }
    }

    private void HandleLcuConnectionChanged(LcuConnectionStatus status)
    {
        RunOnUi(() =>
        {
            if (StatusPhase == CockpitStatusPhase.Loading)
            {
                return;
            }

            switch (status)
            {
                case LcuConnectionStatus.WaitingForClient:
                    StatusPhase = CockpitStatusPhase.Waiting;
                    StatusText = "Warte auf League Client...";
                    break;
                case LcuConnectionStatus.Connected:
                    _ = RefreshSoloRankAsync();
                    if (_coordinator.CurrentPhase is not (MatchSessionPhase.LoadingGame or MatchSessionPhase.InGame) &&
                        StatusPhase != CockpitStatusPhase.Ready)
                    {
                        StatusPhase = CockpitStatusPhase.Connected;
                        StatusText = "Verbunden (Standby)";
                    }
                    break;
                case LcuConnectionStatus.InChampSelect:
                    StatusPhase = CockpitStatusPhase.Connected;
                    StatusText = "Champ Select aktiv...";
                    break;
                case LcuConnectionStatus.Error:
                    StatusPhase = CockpitStatusPhase.Error;
                    StatusText = "LCU-Verbindungsfehler";
                    break;
            }
        });
    }

    private void HandleChampSelectPhaseChanged(string phase)
    {
        RunOnUi(() =>
        {
            if (StatusPhase != CockpitStatusPhase.Loading)
            {
                StatusPhase = CockpitStatusPhase.Connected;
                StatusText = $"Champ Select ({phase})";
            }
        });
    }

    private void HandleLiveSessionUpdated(LcuSessionSnapshot snapshot)
    {
        CancellationTokenSource iconCts;
        lock (this)
        {
            _liveDraftIconCts?.Cancel();
            _liveDraftIconCts?.Dispose();
            _liveDraftIconCts = CancellationTokenSource.CreateLinkedTokenSource(_appCts?.Token ?? CancellationToken.None);
            iconCts = _liveDraftIconCts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var phase = string.IsNullOrWhiteSpace(snapshot.Timer.Phase) ? "CHAMP SELECT" : snapshot.Timer.Phase.Trim();
                var completedCells = snapshot.Actions
                    .SelectMany(turn => turn)
                    .Where(a => string.Equals(a.Type, "pick", StringComparison.OrdinalIgnoreCase) && a.Completed)
                    .Select(a => a.ActorCellId)
                    .ToHashSet();

                var allyTasks = snapshot.MyTeam.Select(m => BuildLiveSlotAsync(
                    m,
                    isLocalPlayer: m.CellId == snapshot.LocalPlayerCellId,
                    isEnemyTeam: false,
                    isLocked: completedCells.Contains(m.CellId) || string.Equals(phase, "FINALIZATION", StringComparison.OrdinalIgnoreCase),
                    iconCts.Token));

                var enemyTasks = snapshot.TheirTeam.Select(m => BuildLiveSlotAsync(
                    m,
                    isLocalPlayer: false,
                    isEnemyTeam: true,
                    isLocked: completedCells.Contains(m.CellId) || string.Equals(phase, "FINALIZATION", StringComparison.OrdinalIgnoreCase),
                    iconCts.Token));

                var allies = await Task.WhenAll(allyTasks).ConfigureAwait(false);
                var enemies = await Task.WhenAll(enemyTasks).ConfigureAwait(false);

                iconCts.Token.ThrowIfCancellationRequested();

                RunOnUi(() =>
                {
                    LiveDraftPhaseLabel = $"LIVE · {phase}";
                    LiveAllySlots = allies;
                    LiveEnemySlots = enemies;
                });
            }
            catch (OperationCanceledException)
            {
                // Newer live draft update superseded this one.
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Live draft preview update skipped.");
            }
        }, CancellationToken.None);
    }

    private async Task<LiveDraftSlot> BuildLiveSlotAsync(
        LcuTeamMember member,
        bool isLocalPlayer,
        bool isEnemyTeam,
        bool isLocked,
        CancellationToken ct)
    {
        var champId = member.ChampionId > 0 ? member.ChampionId : member.ChampionPickIntent;
        var champName = champId > 0 ? _dataDragon.GetChampionName(champId) : "—";
        var iconPath = champId > 0
            ? await _dataDragon.EnsureChampionIconAsync(champName, ct).ConfigureAwait(false) ?? string.Empty
            : string.Empty;

        var role = NormalizeShortRole(member.AssignedPosition);
        var actuallyLocked = member.ChampionId > 0 && isLocked;

        return new LiveDraftSlot
        {
            Role = role,
            ChampionName = champName,
            IconPath = iconPath,
            IsLocked = actuallyLocked,
            IsLocalPlayer = isLocalPlayer,
            IsOwnJungler = !isEnemyTeam && role == "JGL",
            IsEnemyJungler = isEnemyTeam && role == "JGL"
        };
    }

    private void HandleFinalizationReady(LcuSessionSnapshot snapshot, string fingerprint, CancellationToken ct)
    {
        // Wait for LCU GameStart (Loading Screen) where /lol-gameflow/v1/session exposes confirmed
        // enemy roles and all 20 Summoner Spells (including enemy Smite); also speed up Port 2999 fallback.
        _liveGameWatcher.NotifyGameLaunching();

        RunOnUi(() =>
        {
            StatusPhase = CockpitStatusPhase.Connected;
            StatusText = "Draft fertig – warte auf Ladebildschirm (GameStart)...";
        });
    }

    private void HandleGameStartReached(CancellationToken matchCt)
    {
        _liveGameWatcher.NotifyGameLaunching();
        var appToken = _appToken;

        _ = Task.Run(async () =>
        {
            string? claimedKey = null;

            try
            {
                if (matchCt.IsCancellationRequested || appToken.IsCancellationRequested)
                {
                    return;
                }

                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(matchCt, appToken);
                var ct = linkedCts.Token;

                RunOnUi(() =>
                {
                    StatusPhase = CockpitStatusPhase.Loading;
                    StatusText = "Ladebildschirm – lade bestätigte Rollen & Briefing...";
                });

                LcuSessionSnapshot? snapshot = null;
                const int maxAttempts = 5;
                for (var attempt = 1; attempt <= maxAttempts; attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    snapshot = await _gameflowProvider
                        .TryGetGameflowSessionSnapshotAsync(_coordinator.LastLocalChampionId, ct)
                        .ConfigureAwait(false);
                    if (snapshot is not null)
                    {
                        break;
                    }

                    if (attempt < maxAttempts)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(450), ct).ConfigureAwait(false);
                    }
                }

                if (snapshot is null)
                {
                    _logger.LogInformation("LCU gameflow session incomplete at GameStart after {Attempts} attempts; waiting for Live Client Data fallback.", maxAttempts);
                    RunOnUi(() =>
                    {
                        StatusPhase = CockpitStatusPhase.Connected;
                        StatusText = "Ladebildschirm – warte auf bestätigte Rollen...";
                    });
                    return;
                }

                if (!_coordinator.TryClaimBriefing(snapshot, out var matchKey))
                {
                    _logger.LogDebug("Briefing already claimed for match key {MatchKey}.", matchKey);
                    return;
                }

                claimedKey = matchKey;
                await ExecuteBriefingPipelineAsync(snapshot, matchKey, "Loading Screen", ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (claimedKey is not null)
                {
                    _coordinator.ReleaseBriefingClaim(claimedKey);
                }
            }
            catch (Exception ex)
            {
                if (claimedKey is not null)
                {
                    _coordinator.ReleaseBriefingClaim(claimedKey);
                }

                _logger.LogError(ex, "Unhandled error in GameStart loading-screen briefing pipeline.");
                RunOnUi(() =>
                {
                    StatusPhase = CockpitStatusPhase.Error;
                    StatusText = "Loading-Screen-Briefing Fehler";
                    BannerMessage = ex.Message;
                    DegradedChipText = "⚠ Briefing-Fehler";
                    IsDegradedMode = true;
                    IsBannerWarning = true;
                });
            }
        }, CancellationToken.None);
    }

    private void HandleLiveMatchReady(LcuSessionSnapshot snapshot, string fingerprint, CancellationToken ct)
    {
        if (!_coordinator.TryClaimBriefing(snapshot, out var matchKey))
        {
            _logger.LogDebug("Live Client Data fallback skipped; match {MatchKey} already briefed during GameStart.", matchKey);
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await ExecuteBriefingPipelineAsync(snapshot, matchKey, "Live-Match", ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                _coordinator.ReleaseBriefingClaim(matchKey);
            }
            catch (Exception ex)
            {
                _coordinator.ReleaseBriefingClaim(matchKey);
                _logger.LogError(ex, "Unhandled error in live match briefing pipeline.");
                RunOnUi(() =>
                {
                    StatusPhase = CockpitStatusPhase.Error;
                    StatusText = "Live-Briefing Fehler";
                    BannerMessage = ex.Message;
                    DegradedChipText = "⚠ Briefing-Fehler";
                    IsDegradedMode = true;
                    IsBannerWarning = true;
                });
            }
        }, CancellationToken.None);
    }

    private void HandleMatchCancelled(string reason)
    {
        RunOnUi(() =>
        {
            LiveAllySlots = [];
            LiveEnemySlots = [];
            LiveDraftPhaseLabel = string.Empty;
            StatusPhase = CockpitStatusPhase.Connected;
            StatusText = "Champ Select abgebrochen (Standby)";
            BannerMessage = null;
            DegradedChipText = null;
            IsDegradedMode = false;
            IsBannerWarning = false;
        });
    }

    private void HandleLiveMatchEnded()
    {
        RunOnUi(() =>
        {
            StatusPhase = CockpitStatusPhase.Connected;
            StatusText = "Match beendet (Standby)";
        });
    }

    private void HandleMatchPhaseChanged(MatchSessionPhase phase)
    {
        RunOnUi(() =>
        {
            _isInMatch = phase is MatchSessionPhase.LoadingGame or MatchSessionPhase.InGame;
            OnPropertyChanged(nameof(HasReviewStatus));
            OnPropertyChanged(nameof(HasPatchHint));
        });
    }

    private void HandleReviewStatusChanged(ReviewStatus status) => RunOnUi(() =>
    {
        ReviewStatus = status;

        // Never cover champ select or a match; the button stays available there.
        if (status.State == ReviewState.Ready &&
            _coordinator.CurrentPhase is MatchSessionPhase.Idle or MatchSessionPhase.PostGame)
        {
            OpenReview();
        }
    });

    /// <summary>The app may run in the tray for days, so patches are also checked after startup.</summary>
    private async Task RunPatchHintLoopAsync(PatchHintService service, CancellationToken ct)
    {
        var lastReload = DateTimeOffset.UtcNow; // StartAsync has just synced the patch.
        try
        {
            while (true)
            {
                try
                {
                    if (_coordinator.CurrentPhase is MatchSessionPhase.Idle or MatchSessionPhase.PostGame)
                    {
                        if (DateTimeOffset.UtcNow - lastReload >= PatchReloadInterval)
                        {
                            await ReloadPatchCacheAsync().ConfigureAwait(false);
                            lastReload = DateTimeOffset.UtcNow;
                        }

                        if (!_dataDragon.IsOfflineCache)
                        {
                            var hint = await service
                                .CheckAsync(_dataDragon.CurrentPatch, DateTimeOffset.UtcNow, ct)
                                .ConfigureAwait(false);
                            RunOnUi(() => PatchHint = hint);
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Patch hint check failed.");
                }

                await Task.Delay(PatchHintInterval, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // App shutting down.
        }
    }

    private void OpenPatchBuilds()
    {
        foreach (var url in PatchHint?.BuildUrls ?? [])
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }

    private async Task AcknowledgePatchAsync()
    {
        if (_patchHintService is null || PatchHint is not { } hint)
        {
            return;
        }

        PatchHint = null;
        try
        {
            await _patchHintService.AcknowledgeAsync(hint.Patch, _appToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not save the patch acknowledgement; the hint will return.");
        }
    }

    private void OpenReview()
    {
        if (ReviewStatus?.ReviewPath is not { } path)
        {
            return;
        }

        DocumentOpener.Open(path);
        _reviewService?.MarkReviewOpened(path);
    }

    private async Task ExecuteBriefingPipelineAsync(
        LcuSessionSnapshot snapshot,
        string fingerprint,
        string sourceLabel,
        CancellationToken ct)
    {
        RunOnUi(() =>
        {
            StatusPhase = CockpitStatusPhase.Loading;
            StatusText = "Lade Briefing...";
            ActiveSourceLabel = sourceLabel;
            BannerMessage = null;
            DegradedChipText = null;
            IsDegradedMode = false;
            IsBannerWarning = false;
        });

        var settings = _configLoader.LoadAppSettings();
        var soloRank = await TryResolveSoloRankFastAsync(ct).ConfigureAwait(false);
        var context = _contextBuilder.Build(snapshot, settings, soloRank);
        var dossier = _preScorer.Score(context);

        // Run Gemini Flash synthesis and bounded DataDragon champion icon resolution concurrently.
        var briefingTask = _coachClient.GenerateBriefingAsync(dossier, fingerprint, ct);
        var iconsTask = ResolveMatchIconsAsync(context, ct);
        await Task.WhenAll(briefingTask, iconsTask).ConfigureAwait(false);

        var result = await briefingTask.ConfigureAwait(false);
        var iconMap = await iconsTask.ConfigureAwait(false);

        ct.ThrowIfCancellationRequested();

        EnrichBriefingWithIcons(result.Briefing, dossier, iconMap);
        UiLabelFormatter.FormatBriefing(result.Briefing);

        var targetLane = result.Briefing.OwnPathing.TargetLane;
        var liveAllies = BuildSlotsFromContext(context.Allies, iconMap, isEnemyTeam: false, targetLane);
        var liveEnemies = BuildSlotsFromContext(context.Enemies, iconMap, isEnemyTeam: true, targetLane);

        ct.ThrowIfCancellationRequested();

        RunOnUi(() =>
        {
            Briefing = result.Briefing;
            LiveDraftPhaseLabel = sourceLabel.StartsWith("Mock", StringComparison.OrdinalIgnoreCase)
                ? "MOCK · 5v5"
                : "LIVE · 5v5";
            LiveAllySlots = liveAllies;
            LiveEnemySlots = liveEnemies;

            StatusPhase = CockpitStatusPhase.Ready;
            SoloRankText = $"SoloQ: {dossier.MyElo}";
            StatusText = result.IsOfflineFallback ? "Bereit (Rohdaten)" : "Bereit";
            LatencyText = $"{result.LatencyMs} ms";
            ActiveSourceLabel = dossier.IsOffRole
                ? $"{sourceLabel} · {result.MyChampion} · {dossier.MyRole} (Off-Role)"
                : $"{sourceLabel} · {result.MyChampion}";

            if (result.IsOfflineFallback)
            {
                BannerMessage = $"Degraded Mode (Dossier-Rohdaten): {result.FallbackReason}";
                DegradedChipText = UiLabelFormatter.FormatDegradedChip(result.FallbackReason);
                IsDegradedMode = true;
                IsBannerWarning = true;
            }
            else
            {
                BannerMessage = null;
                DegradedChipText = null;
                IsDegradedMode = false;
                IsBannerWarning = false;
            }

            BriefingUpdated?.Invoke();
        });
    }

    private async Task<string?> TryResolveSoloRankFastAsync(CancellationToken ct)
    {
        var cached = _cachedSoloRank;
        if (!string.IsNullOrWhiteSpace(cached))
        {
            // Return cached rank in 0 ms and refresh non-blockingly in the background.
            _ = RefreshSoloRankAsync();
            return cached;
        }

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        try
        {
            var rank = await _rankProvider.TryGetSoloQueueRankAsync(linkedCts.Token).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(rank))
            {
                _cachedSoloRank = rank.Trim();
                return _cachedSoloRank;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Fast SoloQ rank lookup timed out or failed; falling back to DefaultSoloRank.");
        }

        return _cachedSoloRank;
    }

    private async Task<Dictionary<string, string>> ResolveMatchIconsAsync(DraftContextPayload context, CancellationToken ct)
    {
        var names = context.Allies
            .Concat(context.Enemies)
            .Select(p => p.Champion)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        using var iconBudgetCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1200));
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, iconBudgetCts.Token);
        var iconToken = linkedCts.Token;

        var pairs = await Task.WhenAll(names.Select(async name =>
        {
            try
            {
                var path = await _dataDragon.EnsureChampionIconAsync(name, iconToken).ConfigureAwait(false);
                return (name, path ?? string.Empty);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return (name, string.Empty);
            }
        })).ConfigureAwait(false);

        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, path) in pairs)
        {
            dict[name] = path;
        }

        return dict;
    }

    private static void EnrichBriefingWithIcons(
        PreGameBriefing briefing,
        MatchDossier dossier,
        IReadOnlyDictionary<string, string> iconMap)
    {
        string GetIcon(string champ) =>
            !string.IsNullOrWhiteSpace(champ) && iconMap.TryGetValue(champ, out var p) ? p : string.Empty;

        foreach (var item in briefing.LaneMatrix)
        {
            var laneKey = item.Lane.Trim().ToUpperInvariant();
            if (dossier.Lanes.TryGetValue(laneKey, out var dossierLane))
            {
                item.AllyIcons = dossierLane.AllyChampions
                    .Select(GetIcon)
                    .Where(p => !string.IsNullOrEmpty(p))
                    .ToList();
                item.EnemyIcons = dossierLane.EnemyChampions
                    .Select(GetIcon)
                    .Where(p => !string.IsNullOrEmpty(p))
                    .ToList();

                if (string.IsNullOrWhiteSpace(item.MatchupChampionsLabel))
                {
                    item.MatchupChampionsLabel = $"{string.Join(" / ", dossierLane.AllyChampions)} vs {string.Join(" / ", dossierLane.EnemyChampions)}".Trim();
                }

                if (string.IsNullOrWhiteSpace(item.VolatilityBadge))
                {
                    item.VolatilityBadge = $"GANK {dossierLane.GankabilityScore} · VOL {dossierLane.Volatility}";
                }
            }
        }

        briefing.OwnPathing.MyChampionName = dossier.MyChampion;
        briefing.OwnPathing.MyChampionIcon = GetIcon(dossier.MyChampion);
        briefing.EnemyPathing.EnemyJunglerIcon = GetIcon(briefing.EnemyPathing.EnemyJungler);
    }

    private static IReadOnlyList<LiveDraftSlot> BuildSlotsFromContext(
        IReadOnlyList<DraftPlayerEntry> entries,
        IReadOnlyDictionary<string, string> iconMap,
        bool isEnemyTeam,
        string? targetLane)
    {
        var normalizedTarget = (targetLane ?? string.Empty).Trim().ToUpperInvariant();
        return entries
            .OrderBy(e => RoleSortOrder(e.Role))
            .Select(e =>
            {
                var shortRole = NormalizeShortRole(e.Role);
                var isTarget = normalizedTarget switch
                {
                    "TOP" => shortRole == "TOP",
                    "MID" => shortRole == "MID",
                    "BOT" => shortRole is "BOT" or "SUP",
                    _ => false
                };

                return new LiveDraftSlot
                {
                    Role = shortRole,
                    ChampionName = e.Champion,
                    IconPath = iconMap.TryGetValue(e.Champion, out var p) ? p : string.Empty,
                    IsLocked = true,
                    IsLocalPlayer = e.IsLocalPlayer,
                    IsOwnJungler = !isEnemyTeam && shortRole == "JGL",
                    IsEnemyJungler = isEnemyTeam && shortRole == "JGL",
                    IsTargetLane = isTarget
                };
            }).ToList();
    }

    private static int RoleSortOrder(string? role) => (role ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "TOP" => 0,
        "JUNGLE" => 1,
        "MID" or "MIDDLE" => 2,
        "BOT" or "BOTTOM" => 3,
        "SUPPORT" or "UTILITY" => 4,
        _ => 5
    };

    private async Task RefreshSoloRankAsync()
    {
        try
        {
            var ct = _appCts?.Token ?? CancellationToken.None;
            var rank = await _rankProvider.TryGetSoloQueueRankAsync(ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(rank))
            {
                var trimmed = rank.Trim();
                _cachedSoloRank = trimmed;
                RunOnUi(() => SoloRankText = $"SoloQ: {trimmed}");
            }
        }
        catch (OperationCanceledException)
        {
            // App shutting down.
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Live SoloQ rank refresh skipped.");
        }
    }

    private static string NormalizeShortRole(string? role)
    {
        if (string.IsNullOrWhiteSpace(role))
        {
            return "FLEX";
        }

        return role.Trim().ToUpperInvariant() switch
        {
            "TOP" => "TOP",
            "JUNGLE" => "JGL",
            "MIDDLE" or "MID" => "MID",
            "BOTTOM" or "BOT" => "BOT",
            "UTILITY" or "SUPPORT" => "SUP",
            _ => "FLEX"
        };
    }

    private void RunOnUi(Action action)
    {
        if (_uiContext is null || SynchronizationContext.Current == _uiContext)
        {
            action();
            return;
        }

        _uiContext.Post(_ => action(), null);
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        _lcuWatcher.OnConnectionStatusChanged -= HandleLcuConnectionChanged;
        _stateMachine.OnPhaseChanged -= HandleChampSelectPhaseChanged;
        _stateMachine.OnSessionUpdated -= HandleLiveSessionUpdated;
        _stateMachine.OnFinalizationReady -= HandleFinalizationReady;
        _coordinator.OnGameStartReached -= HandleGameStartReached;
        _coordinator.OnMatchCancelled -= HandleMatchCancelled;
        _coordinator.OnMatchEnded -= HandleLiveMatchEnded;
        _coordinator.OnPhaseChanged -= HandleMatchPhaseChanged;
        if (_reviewService is not null)
        {
            _reviewService.OnStatusChanged -= HandleReviewStatusChanged;
        }

        _liveGameWatcher.OnLiveMatchReady -= HandleLiveMatchReady;
        _liveGameWatcher.OnLiveMatchEnded -= HandleLiveMatchEnded;

        _liveDraftIconCts?.Cancel();
        _liveDraftIconCts?.Dispose();
        _mockCts?.Cancel();
        _mockCts?.Dispose();
        _appCts?.Cancel();
        _appCts?.Dispose();
    }

    private sealed class RelayCommand(Action execute) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute();
    }
}
