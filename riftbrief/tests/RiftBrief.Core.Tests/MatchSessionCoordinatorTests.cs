using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using RiftBrief.Core.Lcu;
using RiftBrief.Core.Models;

namespace RiftBrief.Core.Tests;

public sealed class MatchSessionCoordinatorTests
{
    private static string[] ReadEventFixtureLines()
        => File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "events_dodge_and_gamestart.jsonl"));

    [Fact]
    public void ReplayRealRecordedEvents_DodgeCancelsOnceAndGameStartIgnoresSubsequentChampSelectDelete()
    {
        using var cs = new ChampSelectStateMachine(NullLogger<ChampSelectStateMachine>.Instance);
        using var coordinator = new MatchSessionCoordinator(cs, NullLogger<MatchSessionCoordinator>.Instance);

        var gameStartTokens = new List<CancellationToken>();
        var cancelReasons = new List<string>();
        var endedCount = 0;

        coordinator.OnGameStartReached += ct => gameStartTokens.Add(ct);
        coordinator.OnMatchCancelled += r => cancelReasons.Add(r);
        coordinator.OnMatchEnded += () => endedCount++;

        var lines = ReadEventFixtureLines();
        Assert.Equal(20, lines.Length);

        // Lines 1..7: Lobby -> Matchmaking -> CS Create -> ChampSelect -> FINALIZATION -> Lobby (Dodge) -> CS Delete
        for (var i = 0; i < 7; i++)
        {
            ReplayLine(coordinator, lines[i]);
        }

        Assert.Equal(MatchSessionPhase.Idle, coordinator.CurrentPhase);
        Assert.Empty(gameStartTokens);
        Assert.Single(cancelReasons); // Fired once on Lobby, NOT duplicated on Delete 8 ms later!
        Assert.Equal(0, endedCount);

        // Lines 8..16: Matchmaking -> ReadyCheck -> CS Create -> ChampSelect -> FINALIZATION -> GameStart -> InProgress -> CS Delete
        for (var i = 7; i < 16; i++)
        {
            ReplayLine(coordinator, lines[i]);
        }

        Assert.Equal(MatchSessionPhase.InGame, coordinator.CurrentPhase);
        Assert.Single(gameStartTokens); // Fired once on GameStart, NOT duplicated on InProgress!
        Assert.False(gameStartTokens[0].IsCancellationRequested); // CS Delete after GameStart/InProgress MUST NOT cancel!
        Assert.Single(cancelReasons); // Still only the earlier Dodge!
        Assert.Equal(0, endedCount);

        // Lines 17..20: WaitingForStats -> PreEndOfGame -> EndOfGame -> None
        for (var i = 16; i < lines.Length; i++)
        {
            ReplayLine(coordinator, lines[i]);
        }

        Assert.Equal(MatchSessionPhase.Idle, coordinator.CurrentPhase);
        Assert.True(gameStartTokens[0].IsCancellationRequested);
        Assert.Equal(1, endedCount);
        Assert.Single(cancelReasons);
    }

    [Fact]
    public void ChampSelectDeleteBeforeLobby_CancelsActiveChampSelectOnceWithoutDuplicateOnLobby()
    {
        using var cs = new ChampSelectStateMachine(NullLogger<ChampSelectStateMachine>.Instance);
        using var coordinator = new MatchSessionCoordinator(cs, NullLogger<MatchSessionCoordinator>.Instance);

        var cancels = 0;
        coordinator.OnMatchCancelled += _ => cancels++;

        coordinator.ProcessChampSelectEvent("Create", CreateSnapshot("BAN_PICK"));
        Assert.Equal(MatchSessionPhase.InChampSelect, coordinator.CurrentPhase);

        coordinator.ProcessChampSelectEvent("Delete", null);
        Assert.Equal(MatchSessionPhase.Idle, coordinator.CurrentPhase);
        Assert.Equal(1, cancels);

        // Subsequent Lobby update must not duplicate cancellation.
        coordinator.ProcessGameflowPhase("Lobby");
        Assert.Equal(1, cancels);
    }

    [Fact]
    public void TryClaimBriefing_DeduplicatesGameStartAndPort2999SnapshotsRegardlessOfPlayerOrSpellOrder()
    {
        using var cs = new ChampSelectStateMachine(NullLogger<ChampSelectStateMachine>.Instance);
        using var coordinator = new MatchSessionCoordinator(cs, NullLogger<MatchSessionCoordinator>.Instance);

        var gameStartSnapshot = new LcuSessionSnapshot
        {
            LocalPlayerCellId = 1,
            MyTeam =
            [
                new LcuTeamMember { CellId = 0, ChampionId = 98, Spell1Id = 14, Spell2Id = 4, AssignedPosition = "top" },
                new LcuTeamMember { CellId = 1, ChampionId = 106, Spell1Id = 4, Spell2Id = 11, AssignedPosition = "jungle" }
            ],
            TheirTeam =
            [
                new LcuTeamMember { CellId = 2, ChampionId = 8, Spell1Id = 4, Spell2Id = 6, AssignedPosition = "top" },
                new LcuTeamMember { CellId = 3, ChampionId = 113, Spell1Id = 4, Spell2Id = 11, AssignedPosition = "jungle" }
            ]
        };

        // Port 2999 snapshot with reversed player order, different CellIds, and swapped Spell1Id/Spell2Id.
        var port2999Snapshot = new LcuSessionSnapshot
        {
            LocalPlayerCellId = 0,
            MyTeam =
            [
                new LcuTeamMember { CellId = 0, ChampionId = 106, Spell1Id = 11, Spell2Id = 4, AssignedPosition = "jungle" },
                new LcuTeamMember { CellId = 1, ChampionId = 98, Spell1Id = 4, Spell2Id = 14, AssignedPosition = "top" }
            ],
            TheirTeam =
            [
                new LcuTeamMember { CellId = 2, ChampionId = 113, Spell1Id = 11, Spell2Id = 4, AssignedPosition = "jungle" },
                new LcuTeamMember { CellId = 3, ChampionId = 8, Spell1Id = 6, Spell2Id = 4, AssignedPosition = "top" }
            ]
        };

        Assert.True(coordinator.TryClaimBriefing(gameStartSnapshot, out var key1));
        Assert.False(coordinator.TryClaimBriefing(port2999Snapshot, out var key2));
        Assert.Equal(key1, key2);

        // Releasing claim (e.g. on failure) allows Port 2999 fallback to claim and retry.
        coordinator.ReleaseBriefingClaim(key1);
        Assert.True(coordinator.TryClaimBriefing(port2999Snapshot, out _));
    }

    [Fact]
    public void LcuWebSocketWatcher_HandleWampMessage_RoutesGameflowPhaseAndChampSelectToCoordinator()
    {
        using var cs = new ChampSelectStateMachine(NullLogger<ChampSelectStateMachine>.Instance);
        using var coordinator = new MatchSessionCoordinator(cs, NullLogger<MatchSessionCoordinator>.Instance);
        using var watcher = new LcuWebSocketWatcher(
            new NullConnectionProvider(),
            coordinator,
            NullLogger<LcuWebSocketWatcher>.Instance);

        var gameStartTriggered = 0;
        var connectionStatuses = new List<LcuConnectionStatus>();
        coordinator.OnGameStartReached += _ => gameStartTriggered++;
        watcher.OnConnectionStatusChanged += s => connectionStatuses.Add(s);

        watcher.HandleWampMessage("""[8, "OnJsonApiEvent_lol-gameflow_v1_gameflow-phase", {"eventType":"Update","data":"ChampSelect"}]""");
        Assert.Equal(MatchSessionPhase.InChampSelect, coordinator.CurrentPhase);

        watcher.HandleWampMessage("""[8, "OnJsonApiEvent_lol-gameflow_v1_gameflow-phase", {"eventType":"Update","data":"GameStart"}]""");
        Assert.Equal(MatchSessionPhase.LoadingGame, coordinator.CurrentPhase);
        Assert.Equal(1, gameStartTriggered);

        watcher.HandleWampMessage("""[8, "OnJsonApiEvent_lol-champ-select_v1_session", {"eventType":"Delete","data":null}]""");
        Assert.Equal(MatchSessionPhase.LoadingGame, coordinator.CurrentPhase);
        Assert.DoesNotContain(LcuConnectionStatus.Connected, connectionStatuses);
    }

    private static void ReplayLine(MatchSessionCoordinator coordinator, string jsonLine)
    {
        using var doc = JsonDocument.Parse(jsonLine);
        var root = doc.RootElement;
        var topic = root.GetProperty("topic").GetString();
        var eventType = root.GetProperty("eventType").GetString() ?? "Update";

        if (topic == "gameflow-phase")
        {
            var phase = root.GetProperty("phase").GetString();
            coordinator.ProcessGameflowPhase(phase);
        }
        else if (topic == "champ-select")
        {
            var timerPhase = root.TryGetProperty("timerPhase", out var tp) ? tp.GetString() ?? string.Empty : string.Empty;
            var snapshot = string.Equals(eventType, "Delete", StringComparison.OrdinalIgnoreCase)
                ? null
                : CreateSnapshot(timerPhase);
            coordinator.ProcessChampSelectEvent(eventType, snapshot);
        }
    }

    private static LcuSessionSnapshot CreateSnapshot(string timerPhase)
    {
        return new LcuSessionSnapshot
        {
            GameId = 9999999999,
            LocalPlayerCellId = 1,
            Timer = new LcuTimer { Phase = timerPhase },
            MyTeam =
            [
                new LcuTeamMember { CellId = 1, ChampionId = 106, Spell1Id = 4, Spell2Id = 11, AssignedPosition = "jungle" }
            ],
            TheirTeam = []
        };
    }

    private sealed class NullConnectionProvider : ILcuConnectionProvider
    {
        public Task<LcuCredentials?> TryGetCredentialsAsync(CancellationToken ct = default)
            => Task.FromResult<LcuCredentials?>(null);
    }
}
