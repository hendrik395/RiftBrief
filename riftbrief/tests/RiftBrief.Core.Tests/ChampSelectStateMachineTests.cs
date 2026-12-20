using Microsoft.Extensions.Logging.Abstractions;
using RiftBrief.Core.Lcu;
using RiftBrief.Core.Models;

namespace RiftBrief.Core.Tests;

public sealed class ChampSelectStateMachineTests
{
    [Fact]
    public void ProcessSnapshot_HoverUpdatesOutsideFinalization_DoNotTriggerBriefing()
    {
        var sm = new ChampSelectStateMachine(NullLogger<ChampSelectStateMachine>.Instance);
        var triggered = 0;
        sm.OnFinalizationReady += (_, _, _) => triggered++;

        var hoverSnapshot = CreateSnapshot("BAN_PICK", allyTopChamp: 516, completed: false);
        sm.ProcessSnapshot(hoverSnapshot);

        hoverSnapshot.MyTeam[0].ChampionId = 58;
        sm.ProcessSnapshot(hoverSnapshot);

        Assert.Equal(0, triggered);
        Assert.True(sm.IsInSession);
    }

    [Fact]
    public void ProcessSnapshot_LiveDraftUpdates_RaiseOnSessionUpdatedDuringBanPickHovers()
    {
        var sm = new ChampSelectStateMachine(NullLogger<ChampSelectStateMachine>.Instance);
        var liveUpdates = 0;
        var finalizationTriggers = 0;
        sm.OnSessionUpdated += _ => liveUpdates++;
        sm.OnFinalizationReady += (_, _, _) => finalizationTriggers++;

        var snap = CreateSnapshot("BAN_PICK", allyTopChamp: 516, completed: false);
        sm.ProcessSnapshot(snap);
        sm.ProcessSnapshot(snap);

        Assert.Equal(2, liveUpdates);
        Assert.Equal(0, finalizationTriggers);
    }

    [Fact]
    public void ProcessSnapshot_FinalizationPhase_TriggersExactlyOncePerFingerprint()
    {
        var sm = new ChampSelectStateMachine(NullLogger<ChampSelectStateMachine>.Instance);
        var triggers = new List<string>();
        sm.OnFinalizationReady += (_, fp, _) => triggers.Add(fp);

        var snap1 = CreateSnapshot("FINALIZATION", allyTopChamp: 516, completed: true);
        var snap2 = CreateSnapshot("FINALIZATION", allyTopChamp: 516, completed: true);
        snap2.Timer.AdjustedTimeLeftInPhase = 25000;

        sm.ProcessSnapshot(snap1);
        sm.ProcessSnapshot(snap2);

        Assert.Single(triggers);

        // Real swap changes fingerprint -> triggers again once
        var snap3 = CreateSnapshot("FINALIZATION", allyTopChamp: 58, completed: true);
        sm.ProcessSnapshot(snap3);

        Assert.Equal(2, triggers.Count);
        Assert.NotEqual(triggers[0], triggers[1]);
    }

    [Fact]
    public void ProcessWampEvent_Delete_CancelsActiveTokenAndEndsSession()
    {
        var sm = new ChampSelectStateMachine(NullLogger<ChampSelectStateMachine>.Instance);
        CancellationToken capturedToken = default;
        string? endedReason = null;

        sm.OnFinalizationReady += (_, _, ct) => capturedToken = ct;
        sm.OnSessionEnded += reason => endedReason = reason;

        var snap = CreateSnapshot("FINALIZATION", allyTopChamp: 516, completed: true);
        sm.ProcessWampEvent("Update", snap);

        Assert.True(capturedToken.CanBeCanceled);
        Assert.False(capturedToken.IsCancellationRequested);

        sm.ProcessWampEvent("Delete", null);

        Assert.True(capturedToken.IsCancellationRequested);
        Assert.False(sm.IsInSession);
        Assert.NotNull(endedReason);
        Assert.Null(sm.LastProcessedFingerprint);
    }

    [Fact]
    public void LcuLockfileProvider_ParsesLockfileAndCommandLine()
    {
        var okLock = LcuLockfileProvider.TryParseLockfileContent("LeagueClient:12345:54321:secretToken:https", out var creds);
        Assert.True(okLock);
        Assert.NotNull(creds);
        Assert.Equal(12345, creds!.ProcessId);
        Assert.Equal(54321, creds.Port);
        Assert.Equal("secretToken", creds.AuthToken);

        var okCli = LcuLockfileProvider.TryParseCommandLine(
            "\"C:\\Riot Games\\League of Legends\\LeagueClientUx.exe\" --app-port=61234 --remoting-auth-token=cliSecret_123",
            9999,
            out var cliCreds);
        Assert.True(okCli);
        Assert.NotNull(cliCreds);
        Assert.Equal(61234, cliCreds!.Port);
        Assert.Equal("cliSecret_123", cliCreds.AuthToken);
        Assert.Equal(9999, cliCreds.ProcessId);
    }

    private static LcuSessionSnapshot CreateSnapshot(
        string phase,
        int allyTopChamp,
        bool completed)
    {
        return new LcuSessionSnapshot
        {
            GameId = 42,
            LocalPlayerCellId = 1,
            Timer = new LcuTimer { Phase = phase, AdjustedTimeLeftInPhase = 30000 },
            MyTeam =
            [
                new LcuTeamMember { CellId = 0, ChampionId = allyTopChamp, Spell1Id = 4, Spell2Id = 12, AssignedPosition = "top" },
                new LcuTeamMember { CellId = 1, ChampionId = 106, Spell1Id = 4, Spell2Id = 11, AssignedPosition = "jungle" }
            ],
            TheirTeam =
            [
                new LcuTeamMember { CellId = 5, ChampionId = 86, Spell1Id = 4, Spell2Id = 14 },
                new LcuTeamMember { CellId = 6, ChampionId = 876, Spell1Id = 4, Spell2Id = 11 }
            ],
            Actions =
            [
                [
                    new LcuAction
                    {
                        Id = 100,
                        ActorCellId = 1,
                        ChampionId = 106,
                        Type = "pick",
                        IsInProgress = false,
                        Completed = completed
                    }
                ]
            ]
        };
    }
}
