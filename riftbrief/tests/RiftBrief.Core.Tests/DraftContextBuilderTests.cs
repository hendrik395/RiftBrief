using Microsoft.Extensions.Logging.Abstractions;
using RiftBrief.Core.Config;
using RiftBrief.Core.DataDragon;
using RiftBrief.Core.Engine;
using RiftBrief.Core.Engine.RolePrediction;
using RiftBrief.Core.Knowledge;
using RiftBrief.Core.Mocks;
using RiftBrief.Core.Models;
using RiftBrief.Core.PreScoring;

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
    public void Build_UsesSoloQueueRankWhenProvided_OtherwiseFallsBackToSettingsDefaultSoloRank()
    {
        var configLoader = new ConfigLoader();
        var dataDragon = CreateMockDataDragon();
        var builder = new DraftContextBuilder(dataDragon, configLoader);
        var snapshot = new LcuSessionSnapshot
        {
            LocalPlayerCellId = 1,
            MyTeam = [new LcuTeamMember { CellId = 1, ChampionId = 106, Spell1Id = 4, Spell2Id = 11, AssignedPosition = "jungle" }],
            TheirTeam = [new LcuTeamMember { CellId = 6, ChampionId = 876, Spell1Id = 4, Spell2Id = 11 }]
        };
        var settings = new AppSettings { DefaultSoloRank = "EMERALD" };

        var withLiveRank = builder.Build(snapshot, settings, "DIAMOND IV");
        var withFallbackRank = builder.Build(snapshot, settings, soloQueueRank: null);

        Assert.Equal("DIAMOND IV", withLiveRank.MyElo);
        Assert.Equal("EMERALD", withFallbackRank.MyElo);
    }

    [Fact]
    public void LoadAppSettings_LocalOverride_AppliesDefaultSoloRank()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"riftbrief_cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(
                Path.Combine(tempDir, "appsettings.json"),
                """{"Region":"euw","DefaultSoloRank":"PLATINUM"}""");
            File.WriteAllText(
                Path.Combine(tempDir, "appsettings.local.json"),
                """{"DefaultSoloRank":"EMERALD II"}""");

            var loader = new ConfigLoader(tempDir);
            var settings = loader.LoadAppSettings();

            Assert.Equal("EMERALD II", settings.DefaultSoloRank);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task MockDraftLoader_LoadsAllMocks_ScoresDossiers_AndBuildsDegradedFiveBlockBriefings()
    {
        var configLoader = new ConfigLoader();
        var mockLoader = new MockDraftLoader();
        var dataDragon = CreateMockDataDragon();
        var roleEngine = new RolePredictionEngine(MerakiChampionPickRateProvider.CreateEmbeddedDefault());
        var builder = new DraftContextBuilder(dataDragon, configLoader, roleEngine);
        var catalog = ChampionProfileCatalog.LoadFromConfigDirectory(configLoader.ConfigDirectory);
        var knowledgeProvider = new LocalKnowledgeProvider(
            getEnvironmentVariable: _ => null,
            localAppDataDirectory: Path.Combine(Path.GetTempPath(), $"riftbrief_isolated_{Guid.NewGuid():N}"));
        var preScorer = new MatchPreScorer(catalog, knowledgeProvider: knowledgeProvider);

        var files = mockLoader.ListMockFiles();
        Assert.Equal(4, files.Count);

        for (var i = 1; i <= files.Count; i++)
        {
            var (_, snapshot) = await mockLoader.LoadMockAsync(i);
            var context = builder.Build(snapshot);
            var dossier = preScorer.Score(context);
            var briefing = FallbackBriefingBuilder.BuildFromDossier(dossier, knowledgeProvider.GetSnapshot());

            Assert.True(briefing.IsDegradedMode);
            Assert.False(string.IsNullOrWhiteSpace(briefing.OwnPathing.Direction));
            Assert.False(string.IsNullOrWhiteSpace(briefing.OwnPathing.StartRecommendation));
            Assert.False(string.IsNullOrWhiteSpace(briefing.OwnPathing.Rationale));
            Assert.False(string.IsNullOrWhiteSpace(briefing.EnemyPathing.EnemyJungler));
            Assert.Contains("2:55", briefing.EnemyPathing.Scuttle255Timing);
            Assert.False(string.IsNullOrWhiteSpace(briefing.StrategicMode.Mode));
            Assert.False(string.IsNullOrWhiteSpace(briefing.StrategicMode.Reasoning));
            Assert.Equal(3, briefing.LaneMatrix.Count);
            Assert.Equal(["TOP", "MID", "BOT"], briefing.LaneMatrix.Select(l => l.Lane).ToArray());
            Assert.InRange(briefing.PreGameChecklist.Count, 2, 4);
            Assert.Equal(context.IsOffRole, briefing.IsOffRole);
        }
    }

    [Fact]
    public async Task Build_OffRoleSupportMock_SetsOffRoleAndDoesNotAttachJunglePoolProfile()
    {
        var configLoader = new ConfigLoader();
        var mockLoader = new MockDraftLoader();
        var dataDragon = CreateMockDataDragon();
        var builder = new DraftContextBuilder(dataDragon, configLoader);
        var catalog = ChampionProfileCatalog.LoadFromConfigDirectory(configLoader.ConfigDirectory);
        var preScorer = new MatchPreScorer(catalog);

        var (_, snapshot) = await mockLoader.LoadMockAsync(4); // Thresh Support off-role
        var payload = builder.Build(snapshot);

        Assert.Equal("Thresh", payload.MyChampion);
        Assert.Equal("SUPPORT", payload.MyRole);
        Assert.Equal("JUNGLE", payload.MainRole);
        Assert.True(payload.IsOffRole);
        Assert.Null(payload.MyChampionProfile);

        var dossier = preScorer.Score(payload);
        var fallback = FallbackBriefingBuilder.BuildFromDossier(dossier);
        Assert.True(fallback.IsOffRole);
        Assert.Equal("SUPPORT", fallback.MyRole);
        Assert.Equal("Zac", fallback.EnemyPathing.EnemyJungler);
        Assert.Equal(3, fallback.LaneMatrix.Count);
    }

    [Fact]
    public void LoadChampionPool_Volibear_PreservesPrimaryRoleAndArchetypeWithoutBuildsOrStances()
    {
        var configLoader = new ConfigLoader();
        var pool = configLoader.LoadChampionPool();
        var volibear = pool.FindChampion("Volibear");

        Assert.Equal("JUNGLE", pool.PrimaryRole);
        Assert.NotNull(volibear);
        Assert.False(string.IsNullOrWhiteSpace(volibear!.Archetype));
        Assert.NotEmpty(volibear.Strengths);
        Assert.NotEmpty(volibear.Weaknesses);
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
