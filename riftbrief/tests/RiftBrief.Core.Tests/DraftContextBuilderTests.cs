using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RiftBrief.Core.Config;
using RiftBrief.Core.DataDragon;
using RiftBrief.Core.Engine;
using RiftBrief.Core.Mocks;
using RiftBrief.Core.Models;

namespace RiftBrief.Core.Tests;

public sealed class DraftContextBuilderTests
{
    [Fact]
    public async Task Build_Mock02HeavyCcAntiHeal_ComputesHighAntiHealAndHighTenacity()
    {
        var configLoader = new ConfigLoader();
        var mockLoader = new MockDraftLoader();
        var dataDragon = CreateMockDataDragon();
        var builder = new DraftContextBuilder(dataDragon, configLoader);

        var (_, snapshot) = await mockLoader.LoadMockAsync(2); // Aatrox, Zac, Sylas, Ashe, Leona
        var payload = builder.Build(snapshot);

        Assert.Equal("Volibear", payload.MyChampion);
        Assert.Equal("JUNGLE", payload.MyRole);
        Assert.Equal("high", payload.ComputedFlags.AntiHealPriority);
        Assert.True(payload.ComputedFlags.EnemyHardCcCount >= 3);
        Assert.Equal("high", payload.ComputedFlags.TenacityValue);
        Assert.Contains("Aatrox", payload.ComputedFlags.HighHealingEnemies);
        Assert.Contains("Zac", payload.ComputedFlags.HighHealingEnemies);
        Assert.Contains("Sylas", payload.ComputedFlags.HighHealingEnemies);
    }

    [Fact]
    public void Build_ComputesAllyAndEnemyDamageProfilesCorrectly()
    {
        var dataDragon = CreateMockDataDragon();
        var configLoader = new ConfigLoader();
        var builder = new DraftContextBuilder(dataDragon, configLoader);

        var snapshot = new LcuSessionSnapshot
        {
            LocalPlayerCellId = 1,
            Timer = new LcuTimer { Phase = "FINALIZATION" },
            MyTeam =
            [
                new LcuTeamMember { CellId = 0, ChampionId = 58, Spell1Id = 4, Spell2Id = 12, AssignedPosition = "top" },      // Renekton (AD)
                new LcuTeamMember { CellId = 1, ChampionId = 106, Spell1Id = 4, Spell2Id = 11, AssignedPosition = "jungle" }, // Volibear (MIXED)
                new LcuTeamMember { CellId = 2, ChampionId = 236, Spell1Id = 4, Spell2Id = 14, AssignedPosition = "middle" }, // Lucian (AD)
                new LcuTeamMember { CellId = 3, ChampionId = 119, Spell1Id = 4, Spell2Id = 7, AssignedPosition = "bottom" },  // Draven (AD)
                new LcuTeamMember { CellId = 4, ChampionId = 86, Spell1Id = 4, Spell2Id = 14, AssignedPosition = "utility" }  // Garen (AD)
            ],
            TheirTeam =
            [
                new LcuTeamMember { CellId = 5, ChampionId = 876, Spell1Id = 4, Spell2Id = 11 }, // Lillia (AP)
                new LcuTeamMember { CellId = 6, ChampionId = 61, Spell1Id = 4, Spell2Id = 12 },  // Orianna (AP)
                new LcuTeamMember { CellId = 7, ChampionId = 134, Spell1Id = 4, Spell2Id = 12 }, // Syndra (AP)
                new LcuTeamMember { CellId = 8, ChampionId = 112, Spell1Id = 4, Spell2Id = 12 }, // Viktor (AP)
                new LcuTeamMember { CellId = 9, ChampionId = 16, Spell1Id = 4, Spell2Id = 7 }    // Soraka (AP)
            ]
        };

        var payload = builder.Build(snapshot);

        Assert.Equal("ad_heavy", payload.ComputedFlags.AllyDamageProfile);
        Assert.Equal("ap_heavy", payload.ComputedFlags.EnemyDamageProfile);
    }

    [Fact]
    public async Task Build_FiltersMatchupMemoryToCurrentMatchChampionsOnly()
    {
        var configLoader = new ConfigLoader();
        var mockLoader = new MockDraftLoader();
        var dataDragon = CreateMockDataDragon();
        var builder = new DraftContextBuilder(dataDragon, configLoader);

        var (_, mock1) = await mockLoader.LoadMockAsync(1); // Contains Lillia, not Kindred
        var memory = new List<MatchupMemoryEntry>
        {
            new() { Champion = "Lillia", MyChampion = "Volibear", Note = "Lillia note" },
            new() { Champion = "Kindred", MyChampion = "Volibear", Note = "Kindred note" },
            new() { Champion = "Garen", MyChampion = "Lee Sin", Note = "Wrong my_champion" }
        };

        var payload = builder.Build(
            mock1,
            new AppSettings(),
            configLoader.LoadChampionPool(),
            configLoader.LoadMetaRules(),
            "patch note",
            memory);

        Assert.Single(payload.PersonalMatchupNotes);
        Assert.Equal("Lillia", payload.PersonalMatchupNotes[0].Champion);
    }

    [Fact]
    public async Task Build_HeuristicallyAssignsEnemyRolesAndMarksEstimated()
    {
        var configLoader = new ConfigLoader();
        var mockLoader = new MockDraftLoader();
        var dataDragon = CreateMockDataDragon();
        var builder = new DraftContextBuilder(dataDragon, configLoader);

        var (_, mock1) = await mockLoader.LoadMockAsync(1); // Enemy has empty assignedPosition
        var payload = builder.Build(mock1);

        Assert.All(payload.Enemies, e => Assert.Equal("estimated", e.RoleConfidence));
        Assert.Equal("Lillia", payload.Enemies.First(e => e.Role == "JUNGLE").Champion);
        Assert.Equal("Jinx", payload.Enemies.First(e => e.Role == "BOT").Champion);
        Assert.Equal("Lulu", payload.Enemies.First(e => e.Role == "SUPPORT").Champion);
    }

    [Fact]
    public void Build_CapsPatchDeltaAt1500Characters()
    {
        var configLoader = new ConfigLoader();
        var dataDragon = CreateMockDataDragon();
        var builder = new DraftContextBuilder(dataDragon, configLoader);
        var longDelta = new string('X', 2500);

        var payload = builder.Build(
            new LcuSessionSnapshot
            {
                LocalPlayerCellId = 1,
                MyTeam = [new LcuTeamMember { CellId = 1, ChampionId = 106, Spell1Id = 4, Spell2Id = 11, AssignedPosition = "jungle" }],
                TheirTeam = [new LcuTeamMember { CellId = 6, ChampionId = 876, Spell1Id = 4, Spell2Id = 11 }]
            },
            new AppSettings(),
            configLoader.LoadChampionPool(),
            configLoader.LoadMetaRules(),
            longDelta,
            []);

        Assert.Equal(1500, payload.PatchDeltaContext.Length);
    }

    [Fact]
    public async Task MockDraftLoader_LoadsAllMocksAndBuildsFallbackBriefings()
    {
        var configLoader = new ConfigLoader();
        var mockLoader = new MockDraftLoader();
        var dataDragon = CreateMockDataDragon();
        var builder = new DraftContextBuilder(dataDragon, configLoader);

        var files = mockLoader.ListMockFiles();
        Assert.Equal(4, files.Count);

        for (var i = 1; i <= files.Count; i++)
        {
            var (_, snapshot) = await mockLoader.LoadMockAsync(i);
            var context = builder.Build(snapshot);
            var briefing = FallbackBriefingBuilder.Build(context);

            Assert.NotNull(briefing.GameClock);
            Assert.False(string.IsNullOrWhiteSpace(briefing.GameClock.OurPowerWindow));
            Assert.False(string.IsNullOrWhiteSpace(briefing.GameClock.EnemyPowerWindow));
            Assert.False(string.IsNullOrWhiteSpace(briefing.GameClock.ObjectivePriority));
            Assert.False(string.IsNullOrWhiteSpace(briefing.ChampionStance.PowerSpikeWindow));
            Assert.False(string.IsNullOrWhiteSpace(briefing.ChampionStance.WeakUntilNote));
            Assert.NotEmpty(briefing.ChampionStance.KeyComponents);
            Assert.False(string.IsNullOrWhiteSpace(briefing.RedFlag));

            if (context.IsOffRole)
            {
                Assert.True(briefing.IsOffRole);
                Assert.False(string.IsNullOrWhiteSpace(briefing.LaneFocus.EarlyPlan));
                Assert.False(string.IsNullOrWhiteSpace(briefing.LaneFocus.TradingPattern));
                Assert.False(string.IsNullOrWhiteSpace(briefing.LaneFocus.EnemyThreat));
                Assert.False(string.IsNullOrWhiteSpace(briefing.LaneFocus.JungleNote));
                Assert.NotEmpty(briefing.LaneFocus.WatchPoints);
                Assert.Empty(briefing.LaneTriage);
            }
            else
            {
                Assert.False(briefing.IsOffRole);
                Assert.NotNull(briefing.Pathing);
                Assert.Equal(3, briefing.LaneTriage.Count);
                Assert.False(string.IsNullOrWhiteSpace(briefing.JungleMatchup.EnemyJungler));
                Assert.False(string.IsNullOrWhiteSpace(briefing.JungleMatchup.EnemyLikelyStart));
                Assert.False(string.IsNullOrWhiteSpace(briefing.JungleMatchup.ScuttlePlan));
            }
        }
    }

    [Fact]
    public async Task Build_OffRoleSupportMock_SetsOffRoleAndDoesNotAttachJunglePoolProfile()
    {
        var configLoader = new ConfigLoader();
        var mockLoader = new MockDraftLoader();
        var dataDragon = CreateMockDataDragon();
        var builder = new DraftContextBuilder(dataDragon, configLoader);

        var (_, snapshot) = await mockLoader.LoadMockAsync(4); // Thresh Support off-role
        var payload = builder.Build(snapshot);

        Assert.Equal("Thresh", payload.MyChampion);
        Assert.Equal("SUPPORT", payload.MyRole);
        Assert.Equal("JUNGLE", payload.MainRole);
        Assert.True(payload.IsOffRole);
        Assert.Null(payload.MyChampionProfile);

        var fallback = FallbackBriefingBuilder.Build(payload);
        Assert.True(fallback.IsOffRole);
        Assert.Equal("SUPPORT", fallback.MyRole);
        Assert.Equal("SUPPORT", fallback.MyRoleLabel);
        Assert.Contains("Jinx", fallback.GameClock.Summary);
        Assert.Contains("Leona", fallback.LaneFocus.EnemyThreat);
        Assert.Contains("Zac", fallback.LaneFocus.JungleNote);
        Assert.Empty(fallback.LaneTriage);
    }

    [Fact]
    public void LoadChampionPool_Volibear_ContainsUggPlatinumMainAndApBuildsWithPowerSpikes()
    {
        var configLoader = new ConfigLoader();
        var pool = configLoader.LoadChampionPool();
        var volibear = pool.FindChampion("Volibear");

        Assert.NotNull(volibear);
        Assert.Equal(3, volibear.Builds.Count);

        var mainBuild = volibear.Builds[0];
        Assert.Equal("Lethal Tempo", mainBuild.Keystone);
        Assert.Contains("Dusk and Dawn", mainBuild.CoreItems);
        Assert.Contains("Mercury's Treads", mainBuild.CoreItems);
        Assert.Contains("Navori Flickerblade", mainBuild.CoreItems);
        Assert.False(string.IsNullOrWhiteSpace(mainBuild.PowerSpikeNote));

        var apBuild = volibear.Builds[1];
        Assert.Equal("Press the Attack", apBuild.Keystone);
        Assert.Contains("Celerity", apBuild.Runes);
        Assert.Contains("Waterwalking", apBuild.Runes);
        Assert.Contains("Statikk Shiv", apBuild.CoreItems);
        Assert.Contains("Sorcerer's Shoes", apBuild.CoreItems);
        Assert.Contains("Hextech Gunblade", apBuild.CoreItems);
        Assert.False(string.IsNullOrWhiteSpace(apBuild.PowerSpikeNote));
    }

    private static IDataDragonService CreateMockDataDragon()
    {
        // DataDragonSyncService built-in fallbacks already cover all mock champions and summoners.
        return new DataDragonSyncService(
            new HttpClient(),
            NullLogger<DataDragonSyncService>.Instance,
            Path.Combine(Path.GetTempPath(), $"riftbrief_unused_{Guid.NewGuid():N}"));
    }
}
