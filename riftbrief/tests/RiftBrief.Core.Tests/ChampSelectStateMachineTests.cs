using Microsoft.Extensions.Logging.Abstractions;
using RiftBrief.Core.Config;
using RiftBrief.Core.Lcu;
using RiftBrief.Core.Models;

namespace RiftBrief.Core.Tests;

public sealed class ChampSelectStateMachineTests
{
    [Fact]
    public void ProcessSnapshot_HoverUpdatesOutsideFinalization_DoNotTriggerBriefing()
    {
        var sm = new ChampSelectStateMachine(new FeatureFlags(), NullLogger<ChampSelectStateMachine>.Instance);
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
        var sm = new ChampSelectStateMachine(new FeatureFlags(), NullLogger<ChampSelectStateMachine>.Instance);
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
    public void LcuLoadoutProvider_ParsesItemSetsAndRunePages()
    {
        var dd = new RiftBrief.Core.DataDragon.DataDragonSyncService(
            new HttpClient(),
            NullLogger<RiftBrief.Core.DataDragon.DataDragonSyncService>.Instance,
            Path.Combine(Path.GetTempPath(), $"riftbrief_loadout_{Guid.NewGuid():N}"));

        const string itemSetsJson = """
        {
          "itemSets": [
            {
              "title": "Voli AP Speed",
              "associatedChampions": [106],
              "blocks": [
                { "type": "Core", "items": [{ "id": "4629" }, { "id": "6675" }] }
              ]
            },
            {
              "title": "Other Champ Set",
              "associatedChampions": [86],
              "blocks": []
            }
          ]
        }
        """;

        const string runePagesJson = """
        [
          {
            "name": "Voli Lethal Tempo",
            "isDeletable": true,
            "isActive": true,
            "primaryStyleId": 8000,
            "subStyleId": 8300,
            "selectedPerkIds": [8008, 9111]
          }
        ]
        """;

        var sets = LcuLoadoutProvider.ParseItemSetsJson(itemSetsJson, 106, dd);
        var runes = LcuLoadoutProvider.ParseRunePagesJson(runePagesJson, dd);

        Assert.Single(sets);
        Assert.Equal("Voli AP Speed", sets[0].Title);
        Assert.True(sets[0].MatchesChampion);
        Assert.Single(runes);
        Assert.Equal("Voli Lethal Tempo", runes[0].Name);
        Assert.Equal("Precision", runes[0].PrimaryStyle);
        Assert.Equal("Inspiration", runes[0].SecondaryStyle);
    }

    [Fact]
    public void LcuLoadoutProvider_FindBestMatchingRunePage_NeverAssignsUnrelatedActiveMagePage()
    {
        var pages = new List<LcuRunePageSummary>
        {
            new("Lux Comet", "Sorcery", "Inspiration", "Arcane Comet", true, ["Arcane Comet", "Manaflow Band"]),
            new("Volibear", "Precision", "Sorcery", "Press the Attack", false, ["Press the Attack", "Triumph"]),
            new("AP Volibear", "Precision", "Inspiration", "Lethal Tempo", false, ["Lethal Tempo", "Triumph"])
        };

        var apMatch = LcuLoadoutProvider.FindBestMatchingRunePage(pages, "AP Volibear", "Volibear");
        var baseMatch = LcuLoadoutProvider.FindBestMatchingRunePage(pages, "Volibear", "Volibear");
        var onlyMageMatch = LcuLoadoutProvider.FindBestMatchingRunePage([pages[0]], "AP Volibear", "Volibear");

        Assert.NotNull(apMatch);
        Assert.Equal("AP Volibear", apMatch!.Name);
        Assert.Equal("Lethal Tempo", apMatch.Keystone);

        Assert.NotNull(baseMatch);
        Assert.Equal("Volibear", baseMatch!.Name);
        Assert.Equal("Press the Attack", baseMatch.Keystone);

        Assert.Null(onlyMageMatch);
    }

    [Fact]
    public void LcuLoadoutProvider_ParsesRankedSoloStats_FromQueueMapAndQueuesArray()
    {
        const string queueMapJson = """
        {
          "queueMap": {
            "RANKED_SOLO_5x5": {
              "queueType": "RANKED_SOLO_5x5",
              "tier": "PLATINUM",
              "division": "II"
            }
          }
        }
        """;

        const string queuesArrayJson = """
        {
          "queues": [
            { "queueType": "RANKED_FLEX_SR", "tier": "GOLD", "division": "IV" },
            { "queueType": "RANKED_SOLO_5x5", "tier": "EMERALD", "division": "IV" }
          ]
        }
        """;

        const string unrankedJson = """
        {
          "queueMap": {
            "RANKED_SOLO_5x5": { "tier": "NONE", "division": "NA" }
          }
        }
        """;

        Assert.Equal("PLATINUM II", LcuLoadoutProvider.ParseSoloQueueRankJson(queueMapJson));
        Assert.Equal("EMERALD IV", LcuLoadoutProvider.ParseSoloQueueRankJson(queuesArrayJson));
        Assert.Null(LcuLoadoutProvider.ParseSoloQueueRankJson(unrankedJson));
    }

    [Fact]
    public void LcuLoadoutProvider_ParseItemSetsJson_FiltersStartersConsumablesAndTrinkets()
    {
        var dd = new StubDataDragon(new Dictionary<int, string>
        {
            [2003] = "Health Potion",
            [1102] = "Gustwalker Hatchling",
            [3340] = "Stealth Ward",
            [3364] = "Oracle Lens",
            [2055] = "Control Ward",
            [1082] = "Dark Seal",
            [1001] = "Boots",
            [2510] = "Dusk and Dawn",
            [6675] = "Navori Flickerblade",
            [3111] = "Mercury's Treads",
            [3065] = "Spirit Visage"
        });

        const string itemSetsJson = """
        {
          "itemSets": [
            {
              "title": "Volibear",
              "associatedChampions": [106],
              "blocks": [
                { "type": "Starter", "items": [{ "id": "2003" }, { "id": "1102" }, { "id": "3340" }, { "id": "3364" }, { "id": "2055" }, { "id": "1082" }, { "id": "1001" }] },
                { "type": "Core", "items": [{ "id": "2510" }, { "id": "3111" }, { "id": "6675" }] },
                { "type": "Late", "items": [{ "id": "3065" }] }
              ]
            }
          ]
        }
        """;

        var sets = LcuLoadoutProvider.ParseItemSetsJson(itemSetsJson, 106, dd);

        Assert.Single(sets);
        Assert.Equal(
            ["Dusk and Dawn", "Mercury's Treads", "Navori Flickerblade", "Spirit Visage"],
            sets[0].CoreItems);
    }

    [Fact]
    public void LcuLoadoutCompatibilityEvaluator_ChecksItemsRegardlessOfOrderAndRunes()
    {
        var duskBuild = new ChampionBuildOption
        {
            Name = "Build 1: Dusk & Dawn Carry",
            Keystone = "Lethal Tempo",
            Runes = ["Lethal Tempo", "Triumph", "Legend: Haste", "Last Stand", "Magical Footwear", "Jack Of All Trades"],
            CoreItems = ["Dusk and Dawn", "Mercury's Treads", "Navori Flickerblade", "Spirit Visage", "Dead Man's Plate"]
        };

        var apBuild = new ChampionBuildOption
        {
            Name = "Build 2: AP Burst (U.GG)",
            Keystone = "Press the Attack",
            Runes = ["Press the Attack", "Triumph", "Legend: Haste", "Last Stand", "Celerity", "Waterwalking"],
            CoreItems = ["Statikk Shiv", "Sorcerer's Shoes", "Hextech Gunblade", "Spirit Visage", "Shadowflame"]
        };

        // User put Spirit Visage -> Navori Flickerblade -> Dusk and Dawn in a different block order.
        var lcuSets = new List<LcuItemSetSummary>
        {
            new("Volibear", ["Spirit Visage", "Navori Flickerblade", "Dusk and Dawn", "Plated Steelcaps"], true)
        };

        var lcuRunes = new List<LcuRunePageSummary>
        {
            new("Volibear", "Precision", "Inspiration", "Lethal Tempo", true,
                ["Lethal Tempo", "Triumph", "Legend: Haste", "Last Stand", "Magical Footwear", "Jack Of All Trades"])
        };

        var okResult = LcuLoadoutCompatibilityEvaluator.Evaluate(duskBuild, lcuSets, lcuRunes);
        Assert.Equal("LCU OK", okResult.StatusBadge);
        Assert.Contains("Volibear", okResult.Summary);

        var checkResult = LcuLoadoutCompatibilityEvaluator.Evaluate(apBuild, lcuSets, lcuRunes);
        Assert.Equal("LCU PRÜFEN", checkResult.StatusBadge);
        Assert.Contains("Statikk Shiv", checkResult.Summary);

        var offlineResult = LcuLoadoutCompatibilityEvaluator.Evaluate(duskBuild, [], []);
        Assert.Equal("LCU OFFLINE", offlineResult.StatusBadge);
    }

    [Fact]
    public void ProcessSnapshot_FinalizationPhase_TriggersExactlyOncePerFingerprint()
    {
        var sm = new ChampSelectStateMachine(new FeatureFlags(), NullLogger<ChampSelectStateMachine>.Instance);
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
        var sm = new ChampSelectStateMachine(new FeatureFlags(), NullLogger<ChampSelectStateMachine>.Instance);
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
    public void ProcessSnapshot_OnMyTurnToPick_OnlyFiresWhenDraftAdvisorEnabled()
    {
        var disabledSm = new ChampSelectStateMachine(
            new FeatureFlags { EnableDraftAdvisor = false },
            NullLogger<ChampSelectStateMachine>.Instance);
        var disabledCalls = 0;
        disabledSm.OnMyTurnToPick += _ => disabledCalls++;

        var activePickSnap = CreateSnapshot("BAN_PICK", allyTopChamp: 516, completed: false, localPickInProgress: true);
        disabledSm.ProcessSnapshot(activePickSnap);

        Assert.True(disabledSm.IsLocalPlayerActivePickTurn);
        Assert.Equal(0, disabledCalls);

        var enabledSm = new ChampSelectStateMachine(
            new FeatureFlags { EnableDraftAdvisor = true },
            NullLogger<ChampSelectStateMachine>.Instance);
        var enabledCalls = 0;
        enabledSm.OnMyTurnToPick += _ => enabledCalls++;

        enabledSm.ProcessSnapshot(activePickSnap);
        enabledSm.ProcessSnapshot(activePickSnap); // same action id should not duplicate

        Assert.Equal(1, enabledCalls);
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
        bool completed,
        bool localPickInProgress = false)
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
                        IsInProgress = localPickInProgress,
                        Completed = completed
                    }
                ]
            ]
        };
    }

    private sealed class StubDataDragon(IReadOnlyDictionary<int, string> items) : RiftBrief.Core.DataDragon.IDataDragonService
    {
        public string CurrentPatch => "16.24.1";
        public bool IsOfflineCache => false;
        public Task SyncAsync(string region = "euw", CancellationToken ct = default) => Task.CompletedTask;
        public string GetChampionName(int championId) => $"Champion#{championId}";
        public int TryGetChampionId(string? championNameOrKey) => 0;
        public IReadOnlyList<string> GetChampionTags(int championId) => [];
        public string GetSummonerSpellName(int spellId) => $"Spell#{spellId}";
        public string GetItemName(int itemId) => items.TryGetValue(itemId, out var name) ? name : $"Item#{itemId}";
        public string GetRuneName(int runeId) => $"Rune#{runeId}";
        public Task<string?> EnsureChampionIconAsync(string championName, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<string?> EnsureItemIconAsync(string itemNameOrId, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<string?> EnsureRuneIconAsync(string runeNameOrId, CancellationToken ct = default) => Task.FromResult<string?>(null);
    }
}
