using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Microsoft.Extensions.Logging;
using RiftBrief.App.Converters;
using RiftBrief.Core.Ai;
using RiftBrief.Core.Config;
using RiftBrief.Core.DataDragon;
using RiftBrief.Core.Engine;
using RiftBrief.Core.Lcu;
using RiftBrief.Core.Mocks;
using RiftBrief.Core.Models;

namespace RiftBrief.App.ViewModels;

public sealed class LiveDraftSlot
{
    public string Role { get; init; } = string.Empty;
    public string ChampionName { get; init; } = "—";
    public string IconPath { get; init; } = string.Empty;
    public bool IsLocked { get; init; }
    public bool IsLocalPlayer { get; init; }
    public bool IsHover => !IsLocked && !string.IsNullOrWhiteSpace(ChampionName) && ChampionName != "—";
}

public sealed record IconBadge(string Name, string IconPath);

public sealed class BuildOptionView : INotifyPropertyChanged
{
    private bool _isSelected;

    public string Name { get; init; } = string.Empty;
    public string SourceTag { get; init; } = string.Empty;
    public string Keystone { get; init; } = string.Empty;
    public IReadOnlyList<string> CoreItems { get; init; } = [];
    public IReadOnlyList<IconBadge> RuneIcons { get; init; } = [];
    public IReadOnlyList<IconBadge> ItemIcons { get; init; } = [];
    public bool HasItemIcons => ItemIcons.Count > 0;
    public string KeystoneIconPath => RuneIcons.FirstOrDefault()?.IconPath ?? string.Empty;
    public string CoreItemsText => CoreItems.Count > 0 ? string.Join(" → ", CoreItems) : string.Empty;
    public string WhenToPick { get; init; } = string.Empty;
    public string PowerSpikeNote { get; init; } = string.Empty;
    public string LcuSyncBadge { get; init; } = string.Empty;
    public string LcuSyncSummary { get; init; } = string.Empty;
    public bool IsRecommended { get; init; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly ConfigLoader _configLoader;
    private readonly IDataDragonService _dataDragon;
    private readonly IMetaRuneService _metaRunes;
    private readonly ILcuLoadoutProvider _loadoutProvider;
    private readonly LcuWebSocketWatcher _lcuWatcher;
    private readonly LiveClientGameWatcher _liveGameWatcher;
    private readonly ChampSelectStateMachine _stateMachine;
    private readonly DraftContextBuilder _contextBuilder;
    private readonly IBriefingCoachClient _coachClient;
    private readonly MockDraftLoader _mockLoader;
    private readonly ILiveGameVerifier _liveGameVerifier;
    private readonly ILogger<MainViewModel> _logger;
    private readonly SynchronizationContext? _uiContext;

    private CancellationTokenSource? _appCts;
    private CancellationTokenSource? _mockCts;
    private CancellationTokenSource? _liveDraftIconCts;
    private Task? _watcherTask;
    private Task? _liveGameWatcherTask;
    private Task? _metaRuneSyncTask;

    private CockpitStatusPhase _statusPhase = CockpitStatusPhase.Waiting;
    private string _statusText = "Warte auf League Client...";
    private string _patchText = "Patch ...";
    private string _soloRankText = "SoloQ: PLATINUM";
    private string _latencyText = "—";
    private string _activeSourceLabel = "Standby";
    private string? _bannerMessage;
    private bool _isBannerWarning;
    private PreGameBriefing? _briefing;

    private IReadOnlyList<LiveDraftSlot> _liveAllySlots = [];
    private IReadOnlyList<LiveDraftSlot> _liveEnemySlots = [];
    private string _liveDraftPhaseLabel = string.Empty;
    private IReadOnlyList<BuildOptionView> _buildOptions = [];
    private BuildOptionView? _selectedBuildOption;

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

    public IReadOnlyList<BuildOptionView> BuildOptions
    {
        get => _buildOptions;
        private set
        {
            if (SetProperty(ref _buildOptions, value))
            {
                OnPropertyChanged(nameof(HasBuildOptions));
            }
        }
    }

    public bool HasBuildOptions => BuildOptions.Count > 0;

    public BuildOptionView? SelectedBuildOption
    {
        get => _selectedBuildOption;
        private set => SetProperty(ref _selectedBuildOption, value);
    }

    public ICommand TestNextMockCommand { get; }
    public ICommand ReloadPatchCommand { get; }
    public ICommand SelectBuildCommand { get; }

    public MainViewModel(
        ConfigLoader configLoader,
        IDataDragonService dataDragon,
        IMetaRuneService metaRunes,
        ILcuLoadoutProvider loadoutProvider,
        LcuWebSocketWatcher lcuWatcher,
        LiveClientGameWatcher liveGameWatcher,
        ChampSelectStateMachine stateMachine,
        DraftContextBuilder contextBuilder,
        IBriefingCoachClient coachClient,
        MockDraftLoader mockLoader,
        ILiveGameVerifier liveGameVerifier,
        ILogger<MainViewModel> logger)
    {
        _configLoader = configLoader;
        _dataDragon = dataDragon;
        _metaRunes = metaRunes;
        _loadoutProvider = loadoutProvider;
        _lcuWatcher = lcuWatcher;
        _liveGameWatcher = liveGameWatcher;
        _stateMachine = stateMachine;
        _contextBuilder = contextBuilder;
        _coachClient = coachClient;
        _mockLoader = mockLoader;
        _liveGameVerifier = liveGameVerifier;
        _logger = logger;
        _uiContext = SynchronizationContext.Current;

        TestNextMockCommand = new RelayCommand(() => _ = RunMockAsync(null));
        ReloadPatchCommand = new RelayCommand(() => _ = ReloadPatchCacheAsync());
        SelectBuildCommand = new RelayCommand<BuildOptionView>(SelectBuildOption);

        _lcuWatcher.OnConnectionStatusChanged += HandleLcuConnectionChanged;
        _stateMachine.OnPhaseChanged += HandleChampSelectPhaseChanged;
        _stateMachine.OnSessionUpdated += HandleLiveSessionUpdated;
        _stateMachine.OnFinalizationReady += HandleFinalizationReady;
        _stateMachine.OnSessionEnded += HandleSessionEnded;
        _liveGameWatcher.OnLiveMatchReady += HandleLiveMatchReady;
        _liveGameWatcher.OnLiveMatchEnded += HandleLiveMatchEnded;
    }

    public async Task StartAsync(int? startupMockIndex = null)
    {
        _appCts = new CancellationTokenSource();

        await ReloadPatchCacheAsync().ConfigureAwait(false);

        _watcherTask = Task.Run(() => _lcuWatcher.RunAsync(_appCts.Token));
        _liveGameWatcherTask = Task.Run(() => _liveGameWatcher.RunAsync(_appCts.Token));

        if (startupMockIndex.HasValue)
        {
            await RunMockAsync(startupMockIndex.Value).ConfigureAwait(false);
        }
    }

    public async Task ReloadPatchCacheAsync()
    {
        try
        {
            var settings = _configLoader.LoadAppSettings();
            var ct = _appCts?.Token ?? CancellationToken.None;
            await _dataDragon.SyncAsync(settings.Region, ct).ConfigureAwait(false);

            // Sync Riot's CommunityDragon meta rune recommendations in tandem with patch check.
            var pool = _configLoader.LoadChampionPool();
            var poolIds = ResolvePoolChampionIds(pool);
            _metaRuneSyncTask = _metaRunes.SyncAsync(poolIds, ct);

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

            await Task.WhenAny(_metaRuneSyncTask, Task.Delay(TimeSpan.FromSeconds(4), ct)).ConfigureAwait(false);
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
                IsBannerWarning = true;
            });
        }
    }

    private void SelectBuildOption(BuildOptionView? option)
    {
        if (option is null)
        {
            return;
        }

        foreach (var item in BuildOptions)
        {
            item.IsSelected = ReferenceEquals(item, option);
        }

        SelectedBuildOption = option;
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
                    StatusPhase = CockpitStatusPhase.Connected;
                    StatusText = "Verbunden (Standby)";
                    _ = RefreshSoloRankAsync();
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
                    isLocked: completedCells.Contains(m.CellId) || string.Equals(phase, "FINALIZATION", StringComparison.OrdinalIgnoreCase),
                    iconCts.Token));

                var enemyTasks = snapshot.TheirTeam.Select(m => BuildLiveSlotAsync(
                    m,
                    isLocalPlayer: false,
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
            IsLocalPlayer = isLocalPlayer
        };
    }

    private void HandleFinalizationReady(LcuSessionSnapshot snapshot, string fingerprint, CancellationToken ct)
    {
        // Do NOT generate a briefing during Champ Select: Riot hides enemy roles and enemy Summoner Spells
        // (including Smite) until the game starts, which causes wrong enemy lane/jungler assignments.
        // Instead, switch LiveClientGameWatcher to fast polling and wait for confirmed roles from port 2999.
        _liveGameWatcher.NotifyGameLaunching();

        RunOnUi(() =>
        {
            StatusPhase = CockpitStatusPhase.Connected;
            StatusText = "Draft fertig – warte auf Spielstart & bestätigte Rollen...";
        });
    }

    private void HandleLiveMatchReady(LcuSessionSnapshot snapshot, string fingerprint, CancellationToken ct)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await ExecuteBriefingPipelineAsync(snapshot, fingerprint, "Live-Match", ct).ConfigureAwait(false);

                var settings = _configLoader.LoadAppSettings();
                if (settings.Features.EnableLiveClientVerification)
                {
                    await _liveGameVerifier.VerifyAtGameStartAsync(ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // App shutting down.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled error in live match briefing pipeline.");
                RunOnUi(() =>
                {
                    StatusPhase = CockpitStatusPhase.Error;
                    StatusText = "Live-Briefing Fehler";
                    BannerMessage = ex.Message;
                    IsBannerWarning = true;
                });
            }
        }, CancellationToken.None);
    }

    private void HandleLiveMatchEnded()
    {
        RunOnUi(() =>
        {
            StatusPhase = CockpitStatusPhase.Connected;
            StatusText = "Match beendet (Standby)";
        });
    }

    private void HandleSessionEnded(string reason)
    {
        // Champ Select ends both on Dodge AND on normal transition to Loading Screen.
        // Speed up Live Client Data polling so we catch game start immediately.
        _liveGameWatcher.NotifyGameLaunching();

        RunOnUi(() =>
        {
            if (StatusPhase == CockpitStatusPhase.Loading)
            {
                return;
            }

            StatusPhase = CockpitStatusPhase.Connected;
            StatusText = "Warte auf Spielstart & bestätigte Rollen...";
            BannerMessage = null;
            IsBannerWarning = false;
        });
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
            IsBannerWarning = false;
        });

        var settings = _configLoader.LoadAppSettings();
        var localMember = snapshot.MyTeam.FirstOrDefault(m => m.CellId == snapshot.LocalPlayerCellId);
        var localChampId = localMember is { ChampionId: > 0 } ? localMember.ChampionId : 106;

        // Ensure patch meta runes have finished syncing (with short cap) before reading them for Mock/Live.
        if (_metaRuneSyncTask is { IsCompleted: false })
        {
            await Task.WhenAny(_metaRuneSyncTask, Task.Delay(TimeSpan.FromSeconds(2), ct)).ConfigureAwait(false);
        }

        // Fetch user's LCU Item Sets & Rune Pages (if client is open) + Meta Rune Recommendations.
        var loadout = await _loadoutProvider.TryGetPlayerLoadoutAsync(localChampId, ct).ConfigureAwait(false);
        var pool = _configLoader.LoadChampionPool();
        var mainRole = DraftContextBuilder.NormalizeRole(pool.PrimaryRole) ?? "JUNGLE";
        var localRole = DraftContextBuilder.NormalizeRole(localMember?.AssignedPosition) ?? mainRole;
        var metaRunes = _metaRunes.GetRecommendedRunes(localChampId, localRole);

        // Off-Role champion (e.g. autofilled support) is usually not part of the synced pool:
        // fetch its Riot meta runes on demand (short cap so the briefing is never blocked).
        if (metaRunes.Count == 0 && localMember is { ChampionId: > 0 })
        {
            try
            {
                var syncIds = ResolvePoolChampionIds(pool);
                if (!syncIds.Contains(localChampId))
                {
                    syncIds.Add(localChampId);
                }

                await Task.WhenAny(_metaRunes.SyncAsync(syncIds, ct), Task.Delay(TimeSpan.FromSeconds(2.5), ct))
                    .ConfigureAwait(false);
                metaRunes = _metaRunes.GetRecommendedRunes(localChampId, localRole);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Sync timed out internally; continue without meta runes.
            }
        }

        var context = _contextBuilder.Build(snapshot, settings, loadout, metaRunes);
        var result = await _coachClient.GenerateBriefingAsync(context, fingerprint, ct).ConfigureAwait(false);

        ct.ThrowIfCancellationRequested();

        // Download & attach DataDragon square icons for all 10 champions in parallel.
        var iconMap = await ResolveMatchIconsAsync(context, ct).ConfigureAwait(false);
        EnrichBriefingWithIcons(result.Briefing, context, iconMap);

        var liveAllies = BuildSlotsFromContext(context.Allies, iconMap);
        var liveEnemies = BuildSlotsFromContext(context.Enemies, iconMap);
        var buildOptions = await BuildSelectableBuildOptionsAsync(context, result.Briefing, ct).ConfigureAwait(false);

        ct.ThrowIfCancellationRequested();

        RunOnUi(() =>
        {
            Briefing = result.Briefing;
            LiveDraftPhaseLabel = sourceLabel.StartsWith("Mock", StringComparison.OrdinalIgnoreCase)
                ? "MOCK-DRAFT · 5v5"
                : "LIVE-MATCH · BESTÄTIGTE ROLLEN";
            LiveAllySlots = liveAllies;
            LiveEnemySlots = liveEnemies;
            BuildOptions = buildOptions;
            SelectedBuildOption = buildOptions.FirstOrDefault(b => b.IsSelected) ?? buildOptions.FirstOrDefault();

            StatusPhase = CockpitStatusPhase.Ready;
            SoloRankText = $"SoloQ: {context.MyElo}";
            StatusText = result.IsOfflineFallback ? "Bereit (Offline-Fallback)" : "Bereit";
            LatencyText = result.IsOfflineFallback
                ? $"Fallback ({result.LatencyMs} ms)"
                : $"{result.LatencyMs} ms";
            ActiveSourceLabel = context.IsOffRole
                ? $"{sourceLabel} · {result.MyChampion} · {context.MyRole} (Off-Role)"
                : $"{sourceLabel} · {result.MyChampion}";

            if (result.IsOfflineFallback)
            {
                BannerMessage = $"Offline-Fallback: {result.FallbackReason}";
                IsBannerWarning = true;
            }
            else
            {
                BannerMessage = null;
                IsBannerWarning = false;
            }

            BriefingUpdated?.Invoke();
        });
    }

    private async Task<Dictionary<string, string>> ResolveMatchIconsAsync(DraftContextPayload context, CancellationToken ct)
    {
        var names = context.Allies
            .Concat(context.Enemies)
            .Select(p => p.Champion)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var pairs = await Task.WhenAll(names.Select(async name =>
        {
            var path = await _dataDragon.EnsureChampionIconAsync(name, ct).ConfigureAwait(false);
            return (name, path ?? string.Empty);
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
        DraftContextPayload context,
        IReadOnlyDictionary<string, string> iconMap)
    {
        string GetIcon(string champ) =>
            !string.IsNullOrWhiteSpace(champ) && iconMap.TryGetValue(champ, out var p) ? p : string.Empty;

        foreach (var item in briefing.LaneTriage)
        {
            var lane = item.Lane.Trim().ToUpperInvariant();
            var laneRoles = lane == "BOT" ? new[] { "BOT", "SUPPORT" } : new[] { lane };

            var allies = context.Allies.Where(a => laneRoles.Contains(a.Role, StringComparer.OrdinalIgnoreCase)).ToList();
            var enemies = context.Enemies.Where(e => laneRoles.Contains(e.Role, StringComparer.OrdinalIgnoreCase)).ToList();

            item.AllyIcons = allies.Select(a => GetIcon(a.Champion)).Where(p => !string.IsNullOrEmpty(p)).ToList();
            item.EnemyIcons = enemies.Select(e => GetIcon(e.Champion)).Where(p => !string.IsNullOrEmpty(p)).ToList();

            var allyNames = string.Join(" / ", allies.Select(a => a.Champion));
            var enemyNames = string.Join(" / ", enemies.Select(e => e.Champion));
            item.MatchupChampionsLabel = $"{allyNames} vs {enemyNames}".Trim();
        }

        var enemyJglIcon = GetIcon(briefing.JungleMatchup.EnemyJungler);
        var myJglIcon = GetIcon(context.MyChampion);
        briefing.Pathing.MyChampionIcon = myJglIcon;
        briefing.Pathing.EnemyJunglerIcon = enemyJglIcon;
        briefing.JungleMatchup.MyChampionIcon = myJglIcon;
        briefing.JungleMatchup.EnemyJunglerIcon = enemyJglIcon;

        if (briefing.IsOffRole)
        {
            var role = context.MyRole.Trim().ToUpperInvariant();
            var laneRoles = role is "BOT" or "SUPPORT" ? new[] { "BOT", "SUPPORT" } : new[] { role };

            // Local player first, then the lane partner.
            var laneAllies = context.Allies
                .Where(a => laneRoles.Contains(a.Role, StringComparer.OrdinalIgnoreCase))
                .OrderByDescending(a => a.IsLocalPlayer)
                .ToList();
            var laneEnemies = context.Enemies
                .Where(e => laneRoles.Contains(e.Role, StringComparer.OrdinalIgnoreCase))
                .ToList();

            var focus = briefing.LaneFocus;
            focus.AllyIcons = laneAllies.Select(a => GetIcon(a.Champion)).Where(p => !string.IsNullOrEmpty(p)).ToList();
            focus.EnemyIcons = laneEnemies.Select(e => GetIcon(e.Champion)).Where(p => !string.IsNullOrEmpty(p)).ToList();
            focus.MatchupChampionsLabel =
                $"{string.Join(" + ", laneAllies.Select(a => a.Champion))} vs {string.Join(" + ", laneEnemies.Select(e => e.Champion))}".Trim();

            var enemyJungler = context.Enemies.FirstOrDefault(e => e.Role == "JUNGLE")?.Champion ?? string.Empty;
            focus.EnemyJungler = enemyJungler;
            focus.EnemyJunglerIcon = GetIcon(enemyJungler);
        }
    }

    private static IReadOnlyList<LiveDraftSlot> BuildSlotsFromContext(
        IReadOnlyList<DraftPlayerEntry> entries,
        IReadOnlyDictionary<string, string> iconMap)
    {
        return entries
            .OrderBy(e => RoleSortOrder(e.Role))
            .Select(e => new LiveDraftSlot
            {
                Role = NormalizeShortRole(e.Role),
                ChampionName = e.Champion,
                IconPath = iconMap.TryGetValue(e.Champion, out var p) ? p : string.Empty,
                IsLocked = true,
                IsLocalPlayer = e.IsLocalPlayer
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

    private async Task<IReadOnlyList<BuildOptionView>> BuildSelectableBuildOptionsAsync(
        DraftContextPayload context,
        PreGameBriefing briefing,
        CancellationToken ct)
    {
        var rawOptions = new List<(string Name, string SourceTag, string Keystone, IReadOnlyList<string> Runes, IReadOnlyList<string> Items, string WhenToPick, string PowerSpikeNote, string LcuSyncBadge, string LcuSyncSummary)>();
        var recName = (briefing.ChampionStance.RecommendedBuildName ?? string.Empty).Trim();
        var normalizedRec = recName.StartsWith("Item-Set:", StringComparison.OrdinalIgnoreCase)
            ? recName["Item-Set:".Length..].Trim()
            : recName;

        if (context.MyChampionProfile is { Builds.Count: > 0 })
        {
            foreach (var build in context.MyChampionProfile.Builds)
            {
                var metaMatch = context.MetaRuneRecommendations.FirstOrDefault(r =>
                    !string.IsNullOrWhiteSpace(build.Keystone) &&
                    string.Equals(r.Keystone, build.Keystone, StringComparison.OrdinalIgnoreCase) &&
                    r.Runes.Count >= 4);

                var runes = build.Runes.Count > 0
                    ? build.Runes
                    : (metaMatch is not null
                        ? metaMatch.Runes
                        : (string.IsNullOrWhiteSpace(build.Keystone) ? [] : new List<string> { build.Keystone }));

                var sourceTag = build.WhenToPick.Contains("U.GG", StringComparison.OrdinalIgnoreCase)
                    ? "U.GG Platin · Meta-Build"
                    : "Meta-Build";

                var compat = LcuLoadoutCompatibilityEvaluator.Evaluate(
                    build,
                    context.MyItemSets,
                    context.MyRunePages);

                rawOptions.Add((
                    build.Name,
                    sourceTag,
                    build.Keystone,
                    runes,
                    build.CoreItems,
                    build.WhenToPick,
                    build.PowerSpikeNote,
                    compat.StatusBadge,
                    compat.Summary));
            }
        }
        else if (context.MyItemSets.Count > 0)
        {
            foreach (var set in context.MyItemSets)
            {
                var matchedRune = LcuLoadoutProvider.FindBestMatchingRunePage(
                    context.MyRunePages,
                    set.Title,
                    context.MyChampion);

                IReadOnlyList<string> runeList;
                string keystoneLabel;
                string sourceTag;

                if (matchedRune is { Runes.Count: > 0 })
                {
                    runeList = matchedRune.Runes;
                    keystoneLabel = $"{matchedRune.Name} ({matchedRune.Keystone})";
                    sourceTag = $"Mein Item-Set + Runenseite ({matchedRune.Name})";
                }
                else
                {
                    var isApStyle = set.Title.Contains("AP", StringComparison.OrdinalIgnoreCase) ||
                                    set.Title.Contains("Speed", StringComparison.OrdinalIgnoreCase) ||
                                    set.Title.Contains("Dusk", StringComparison.OrdinalIgnoreCase);

                    var metaFallback = isApStyle
                        ? (context.MetaRuneRecommendations.FirstOrDefault(r =>
                               r.Keystone.Contains("Lethal", StringComparison.OrdinalIgnoreCase))
                           ?? context.MetaRuneRecommendations.FirstOrDefault())
                        : (context.MetaRuneRecommendations.FirstOrDefault(r =>
                               r.Keystone.Contains("Press", StringComparison.OrdinalIgnoreCase))
                           ?? context.MetaRuneRecommendations.FirstOrDefault());

                    if (metaFallback is { Runes.Count: > 0 })
                    {
                        runeList = metaFallback.Runes;
                        keystoneLabel = metaFallback.Keystone;
                    }
                    else
                    {
                        runeList = [];
                        keystoneLabel = briefing.ChampionStance.RecommendedRunePage;
                    }

                    sourceTag = "Mein Item-Set (LCU) · Patch-Meta-Runen";
                }

                rawOptions.Add((
                    set.Title,
                    sourceTag,
                    keystoneLabel,
                    runeList,
                    set.CoreItems,
                    "Aus deinen eigenen League-Client Item-Sets geladen.",
                    string.Empty,
                    string.Empty,
                    string.Empty));
            }
        }
        else
        {
            // Champion not in pool and no own item sets (typical Off-Role pick): show Riot patch meta runes.
            foreach (var rec in context.MetaRuneRecommendations.Where(r => r.Runes.Count > 0).Take(2))
            {
                rawOptions.Add((
                    string.IsNullOrWhiteSpace(rec.Name) ? rec.Keystone : rec.Name,
                    $"Riot Patch-Meta-Runen · {context.MyChampion} {context.MyRole}",
                    rec.Keystone,
                    rec.Runes,
                    Array.Empty<string>(),
                    $"{rec.PrimaryStyle} + {rec.SecondaryStyle}",
                    string.Empty,
                    string.Empty,
                    string.Empty));
            }
        }

        var distinctRunes = rawOptions.SelectMany(o => o.Runes).Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var distinctItems = rawOptions.SelectMany(o => o.Items).Where(i => !string.IsNullOrWhiteSpace(i)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var runePairsTask = Task.WhenAll(distinctRunes.Select(async r => (r, await _dataDragon.EnsureRuneIconAsync(r, ct).ConfigureAwait(false) ?? string.Empty)));
        var itemPairsTask = Task.WhenAll(distinctItems.Select(async i => (i, await _dataDragon.EnsureItemIconAsync(i, ct).ConfigureAwait(false) ?? string.Empty)));

        await Task.WhenAll(runePairsTask, itemPairsTask).ConfigureAwait(false);

        var runeIconDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, path) in await runePairsTask.ConfigureAwait(false))
        {
            runeIconDict[name] = path;
        }

        var itemIconDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, path) in await itemPairsTask.ConfigureAwait(false))
        {
            itemIconDict[name] = path;
        }

        var recommendedIndex = ResolveSingleRecommendedIndex(rawOptions, normalizedRec);

        var list = rawOptions.Select((o, idx) => new BuildOptionView
        {
            Name = o.Name,
            SourceTag = o.SourceTag,
            Keystone = o.Keystone,
            CoreItems = o.Items,
            RuneIcons = o.Runes.Select(r => new IconBadge(r, runeIconDict.TryGetValue(r, out var p) ? p : string.Empty)).ToList(),
            ItemIcons = o.Items.Select(i => new IconBadge(i, itemIconDict.TryGetValue(i, out var p) ? p : string.Empty)).ToList(),
            WhenToPick = o.WhenToPick,
            PowerSpikeNote = o.PowerSpikeNote,
            LcuSyncBadge = o.LcuSyncBadge,
            LcuSyncSummary = o.LcuSyncSummary,
            IsRecommended = idx == recommendedIndex,
            IsSelected = idx == recommendedIndex
        }).ToList();

        return list;
    }

    private static int ResolveSingleRecommendedIndex(
        IReadOnlyList<(string Name, string SourceTag, string Keystone, IReadOnlyList<string> Runes, IReadOnlyList<string> Items, string WhenToPick, string PowerSpikeNote, string LcuSyncBadge, string LcuSyncSummary)> options,
        string normalizedRec)
    {
        if (options.Count == 0)
        {
            return -1;
        }

        if (!string.IsNullOrWhiteSpace(normalizedRec))
        {
            for (var i = 0; i < options.Count; i++)
            {
                if (string.Equals(options[i].Name.Trim(), normalizedRec, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            var bestIdx = -1;
            var bestLen = -1;
            for (var i = 0; i < options.Count; i++)
            {
                var candidate = options[i].Name.Trim();
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    continue;
                }

                if (normalizedRec.Contains(candidate, StringComparison.OrdinalIgnoreCase) ||
                    candidate.Contains(normalizedRec, StringComparison.OrdinalIgnoreCase))
                {
                    if (candidate.Length > bestLen)
                    {
                        bestLen = candidate.Length;
                        bestIdx = i;
                    }
                }
            }

            if (bestIdx >= 0)
            {
                return bestIdx;
            }
        }

        return 0;
    }

    private async Task RefreshSoloRankAsync()
    {
        try
        {
            var ct = _appCts?.Token ?? CancellationToken.None;
            var rank = await _loadoutProvider.TryGetSoloQueueRankAsync(ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(rank))
            {
                RunOnUi(() => SoloRankText = $"SoloQ: {rank}");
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

    private List<int> ResolvePoolChampionIds(ChampionPoolConfig pool)
    {
        var ids = new List<int>();
        foreach (var champ in pool.Champions)
        {
            // Match known pool champions by DataDragon name lookup (scan standard IDs 1..1200).
            for (var id = 1; id <= 1200; id++)
            {
                var name = _dataDragon.GetChampionName(id);
                if (string.Equals(name, champ.Name, StringComparison.OrdinalIgnoreCase))
                {
                    ids.Add(id);
                    break;
                }
            }
        }

        if (ids.Count == 0)
        {
            ids.Add(106); // Volibear default
        }

        return ids;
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
        _stateMachine.OnSessionEnded -= HandleSessionEnded;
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

    private sealed class RelayCommand<T>(Action<T?> execute) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute(parameter is T typed ? typed : default);
    }
}
