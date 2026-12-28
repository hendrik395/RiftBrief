using System.Text.Json;
using RiftBrief.Core.Cache;
using RiftBrief.Core.Knowledge;
using RiftBrief.Core.Models;
using RiftBrief.Core.PreScoring;

namespace RiftBrief.Core.Tests;

public sealed class PreScorerAndKnowledgeTests
{
    private static readonly HashSet<string> ValidRoles = ["TOP", "JUNGLE", "MID", "BOT", "SUPPORT"];
    private static readonly HashSet<string> ValidRangeTypes = ["MELEE", "RANGED", "HYBRID"];
    private static readonly HashSet<string> ValidJungleArchetypes =
        ["NONE", "FARM_TEMPO", "EARLY_SKIRMISHER", "TANK_ENGAGE", "ASSASSIN_PICK", "CONTROL_SPECIALIST"];
    private static readonly HashSet<string> ValidClearPatterns =
        ["NONE", "FULL_CLEAR", "THREE_CAMP_GANK", "FLEX_CLEAR"];
    private static readonly HashSet<string> ValidLmh = ["LOW", "MEDIUM", "HIGH"];
    private static readonly HashSet<string> ValidCc = ["NONE", "SOFT_CC", "HARD_CC"];
    private static readonly HashSet<string> ValidEarlyMid = ["WEAK", "NEUTRAL", "STRONG"];
    private static readonly HashSet<string> ValidLate = ["FALLS_OFF", "NEUTRAL", "HYPER_SCALE"];

    [Fact]
    public void ChampionProfileCatalog_LoadsGeneratedConfig_AndPassesSchemaAndPlausibilityChecks()
    {
        var catalog = ChampionProfileCatalog.LoadFromConfigDirectory();

        Assert.Equal("1.0.0", catalog.SchemaVersion);
        Assert.False(string.IsNullOrWhiteSpace(catalog.SourcePatch));
        Assert.True(catalog.Count >= 160, $"Expected >= 160 champions, got {catalog.Count}");

        foreach (var profile in catalog.All)
        {
            Assert.True(profile.ChampionId > 0);
            Assert.False(string.IsNullOrWhiteSpace(profile.Key));
            Assert.False(string.IsNullOrWhiteSpace(profile.Name));
            Assert.NotEmpty(profile.PrimaryRoles);
            Assert.All(profile.PrimaryRoles, r => Assert.Contains(r, ValidRoles));
            Assert.Contains(profile.RangeType, ValidRangeTypes);
            Assert.Contains(profile.JungleArchetype, ValidJungleArchetypes);
            Assert.Contains(profile.ClearPattern, ValidClearPatterns);
            Assert.Equal(profile.JungleArchetype == "NONE", profile.ClearPattern == "NONE");
            Assert.Contains(profile.LanePrioEarly, ValidLmh);
            Assert.Contains(profile.WaveclearEarly, ValidLmh);
            Assert.Contains(profile.Volatility, ValidLmh);
            Assert.Contains(profile.GankSetupCc, ValidCc);
            Assert.Contains(profile.EscapeMobility, ValidLmh);
            Assert.Contains(profile.PowerCurve.Early, ValidEarlyMid);
            Assert.Contains(profile.PowerCurve.Mid, ValidEarlyMid);
            Assert.Contains(profile.PowerCurve.Late, ValidLate);
        }

        // Hyper-scalers must be HYPER_SCALE late and must NOT have HIGH early lane prio
        foreach (var name in new[] { "Kayle", "Kassadin", "Smolder", "Veigar", "Kog'Maw" })
        {
            var p = catalog.TryGetByNameOrKey(name);
            Assert.NotNull(p);
            Assert.Equal("HYPER_SCALE", p!.PowerCurve.Late);
            Assert.NotEqual("HIGH", p.LanePrioEarly);
        }

        // Immobile champions must have LOW escape mobility
        foreach (var name in new[] { "Jinx", "Orianna", "Darius", "Soraka", "Viktor" })
        {
            var p = catalog.TryGetByNameOrKey(name);
            Assert.NotNull(p);
            Assert.Equal("LOW", p!.EscapeMobility);
        }

        // Zero-Hard-CC champions must NOT have HARD_CC
        foreach (var name in new[] { "Ezreal", "Lucian", "Master Yi", "Kai'Sa", "Nidalee" })
        {
            var p = catalog.TryGetByNameOrKey(name);
            Assert.NotNull(p);
            Assert.NotEqual("HARD_CC", p!.GankSetupCc);
        }

        // Lookup resilience: ID, Key, Name, and normalized alias
        var volibear = catalog.TryGetByNameOrKey("Volibear");
        Assert.NotNull(volibear);
        Assert.Same(volibear, catalog.TryGetById(volibear!.ChampionId));
        Assert.NotNull(catalog.TryGetByNameOrKey("kaisa"));
        Assert.NotNull(catalog.TryGetByNameOrKey("MonkeyKing"));
    }

    [Fact]
    public void MatchPreScorer_RangedOrEarlyBullyVsWeakEarlyScaler_ScoresEarlyAllyPrioAndLateEnemyPrio()
    {
        var catalog = ChampionProfileCatalog.LoadFromConfigDirectory();
        var cache = new StubCoreDataCache(
            new ChampionBaseStats(126, "Jayce", "Jayce", 500, 590, 109, 22, 5.0, 30, 1.3, 335, 59, 4.25, 0.658, ["Fighter", "Marksman"]),
            new ChampionBaseStats(10, "Kayle", "Kayle", 175, 670, 92, 26, 4.2, 22, 1.3, 335, 50, 2.5, 0.625, ["Mage", "Marksman"]),
            new ChampionBaseStats(61, "Orianna", "Orianna", 525, 585, 110, 20, 5.2, 26, 1.3, 325, 44, 2.6, 0.658, ["Mage", "Support"]),
            new ChampionBaseStats(38, "Kassadin", "Kassadin", 150, 646, 119, 21, 4.0, 30, 1.3, 335, 59, 3.9, 0.64, ["Assassin", "Mage"]));

        var scorer = new MatchPreScorer(catalog, cache);
        var request = new PreScoreRequest(
            Patch: catalog.SourcePatch,
            MyElo: "PLATINUM",
            MyRole: "JUNGLE",
            MainRole: "JUNGLE",
            IsOffRole: false,
            MyChampion: "Volibear",
            Allies:
            [
                new PreScoreParticipant("TOP", 126, "Jayce"),
                new PreScoreParticipant("JUNGLE", 106, "Volibear", IsLocalPlayer: true),
                new PreScoreParticipant("MID", 61, "Orianna"),
                new PreScoreParticipant("BOT", 119, "Draven"),
                new PreScoreParticipant("SUPPORT", 89, "Leona")
            ],
            Enemies:
            [
                new PreScoreParticipant("TOP", 10, "Kayle"),
                new PreScoreParticipant("JUNGLE", 876, "Lillia"),
                new PreScoreParticipant("MID", 38, "Kassadin"),
                new PreScoreParticipant("BOT", 222, "Jinx"),
                new PreScoreParticipant("SUPPORT", 16, "Soraka")
            ]);

        var dossier = scorer.Score(request);

        // TOP: Jayce (Early bully/Hybrid) vs Kayle (Weak early / Hyper-scale late)
        var top = dossier.Lanes["TOP"];
        Assert.False(top.UsedFallbackProfile);
        Assert.Equal("ALLY_PRIO", top.EarlyLvl1To3.Verdict);
        Assert.Equal("ENEMY_PRIO", top.LateLvl7Plus.Verdict);

        // MID: Orianna (Ranged strong early) vs Kassadin (Melee weak early / Hyper-scale late)
        var mid = dossier.Lanes["MID"];
        Assert.False(mid.UsedFallbackProfile);
        Assert.Equal("ALLY_PRIO", mid.EarlyLvl1To3.Verdict);
        Assert.Equal("ENEMY_PRIO", mid.LateLvl7Plus.Verdict);

        // BOT 2v2: Draven + Leona (Early engage bully) vs Jinx + Soraka (Scaling immobile duo)
        var bot = dossier.Lanes["BOT"];
        Assert.False(bot.UsedFallbackProfile);
        Assert.Equal("ALLY_PRIO", bot.EarlyLvl1To3.Verdict);
        Assert.Equal("ENEMY_PRIO", bot.LateLvl7Plus.Verdict);
        Assert.Equal("HARD_CC", bot.AllyGankSetupCc);
        Assert.Equal("LOW", bot.EnemyEscapeMobility);
        Assert.True(bot.GankabilityScore >= 85);

        // Jungle: Volibear (Early skirmisher) vs Lillia (Farm tempo)
        Assert.Equal("EARLY_SKIRMISHER", dossier.Jungle.AllyArchetype);
        Assert.Equal("FARM_TEMPO", dossier.Jungle.EnemyArchetype);
        Assert.Equal("ALLY_PRIO", dossier.Jungle.EarlyLvl1To3.Verdict);
        Assert.Equal("BOT", dossier.Jungle.PrimaryTargetLane);
    }

    [Fact]
    public void MatchPreScorer_OptionalMatchupsOverride_AppliesDeltaAndNote_AndMissingFileReturnsEmpty()
    {
        var catalog = ChampionProfileCatalog.LoadFromConfigDirectory();
        var missingOverrides = MatchupOverridesCatalog.LoadOptionalFromConfigDirectory(
            Path.Combine(Path.GetTempPath(), $"riftbrief_nonexistent_{Guid.NewGuid():N}"));
        Assert.Equal(0, missingOverrides.Count);

        const string overrideJson = """
            {
              "schema_version": "1.0.0",
              "overrides": [
                {
                  "lane": "TOP",
                  "ally_champion": "Garen",
                  "enemy_champion": "Aatrox",
                  "early_prio_delta": -3.5,
                  "mid_prio_delta": 0.0,
                  "late_prio_delta": 1.5,
                  "note": "Aatrox Q spacing denies Garen early waves"
                }
              ]
            }
            """;

        var overrides = MatchupOverridesCatalog.FromJson(overrideJson);
        Assert.Equal(1, overrides.Count);

        var scorer = new MatchPreScorer(catalog, coreDataCache: null, overrides: overrides);
        var request = new PreScoreRequest(
            Patch: "16.24.1",
            MyElo: "EMERALD",
            MyRole: "JUNGLE",
            MainRole: "JUNGLE",
            IsOffRole: false,
            MyChampion: "Volibear",
            Allies: [new PreScoreParticipant("TOP", 86, "Garen")],
            Enemies: [new PreScoreParticipant("TOP", 266, "Aatrox")]);

        var dossier = scorer.Score(request);
        var top = dossier.Lanes["TOP"];

        Assert.Equal("ENEMY_PRIO", top.EarlyLvl1To3.Verdict);
        Assert.Equal("Aatrox Q spacing denies Garen early waves", top.OverrideNote);
        Assert.Contains(top.EarlyLvl1To3.Drivers, d => d.Contains("Matchup override", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MatchPreScorer_UnknownChampionAndMissingBaseStats_UsesNeutralFallbackAndSerializesValidJson()
    {
        var catalog = ChampionProfileCatalog.LoadFromConfigDirectory();
        var scorer = new MatchPreScorer(catalog, coreDataCache: null);

        var request = new PreScoreRequest(
            Patch: "16.24.1",
            MyElo: "PLATINUM",
            MyRole: "JUNGLE",
            MainRole: "JUNGLE",
            IsOffRole: false,
            MyChampion: "UnknownHero",
            Allies:
            [
                new PreScoreParticipant("TOP", 999999, "MysteryTop"),
                new PreScoreParticipant("JUNGLE", 999998, "UnknownHero", IsLocalPlayer: true)
            ],
            Enemies:
            [
                new PreScoreParticipant("TOP", 999997, "MysteryEnemyTop"),
                new PreScoreParticipant("JUNGLE", 999996, "MysteryEnemyJg")
            ],
            ComputedFlags: new ComputedDraftFlags { AntiHealPriority = "low", TenacityValue = "low" });

        var dossier = scorer.Score(request);

        Assert.True(dossier.Lanes["TOP"].UsedFallbackProfile);
        Assert.Equal("EVEN", dossier.Lanes["TOP"].EarlyLvl1To3.Verdict);
        Assert.True(dossier.Jungle.UsedFallbackProfile);
        Assert.Equal("BOT", dossier.Jungle.PrimaryTargetLane);

        var json = JsonSerializer.Serialize(dossier);
        Assert.False(string.IsNullOrWhiteSpace(json));
        using var parsed = JsonDocument.Parse(json);
        Assert.Equal("1.0.0", parsed.RootElement.GetProperty("schema_version").GetString());
        Assert.True(parsed.RootElement.GetProperty("lanes").GetProperty("TOP").GetProperty("used_fallback_profile").GetBoolean());
        Assert.Equal("BOT", parsed.RootElement.GetProperty("jungle").GetProperty("primary_target_lane").GetString());
    }

    [Fact]
    public void LocalKnowledgeProvider_LoadsRealKnowledgeFiles_AndExtractsOtpChampionSections()
    {
        var isolatedLocalAppData = Path.Combine(Path.GetTempPath(), $"riftbrief_isolated_appdata_{Guid.NewGuid():N}");
        var provider = new LocalKnowledgeProvider(
            getEnvironmentVariable: _ => null,
            localAppDataDirectory: isolatedLocalAppData);
        var snapshot = provider.GetSnapshot();

        Assert.True(snapshot.IsLoaded);
        Assert.Contains("99_S16_Jungle_Playbook_Final", snapshot.PlaybookMarkdown);
        Assert.Contains("98_OTP_Champ_Profil", snapshot.OtpProfileMarkdown);

        var volibearSection = provider.TryGetOtpChampionSection("Volibear");
        Assert.NotNull(volibearSection);
        Assert.Contains("PRIMARY OTP: Volibear", volibearSection);

        var nocturneSection = provider.TryGetOtpChampionSection("Nocturne");
        Assert.NotNull(nocturneSection);
        Assert.Contains("Nocturne", nocturneSection);

        var amumuSection = provider.TryGetOtpChampionSection("amumu");
        Assert.NotNull(amumuSection);
        Assert.Contains("Amumu", amumuSection);

        Assert.Null(provider.TryGetOtpChampionSection("NonExistentChampion"));

        // Verify Google-Docs-exported bold headers (e.g. ## **PRIMARY OTP: Volibear** / ### **1\. Nocturne (...)**) also parse cleanly.
        var gdocsDir = Path.Combine(Path.GetTempPath(), $"riftbrief_gdocs_otp_{Guid.NewGuid():N}");
        Directory.CreateDirectory(gdocsDir);
        try
        {
            File.WriteAllText(
                Path.Combine(gdocsDir, LocalKnowledgeProvider.OtpProfileFileName),
                """
                ## **PRIMARY OTP: Volibear**
                - Clear: 02:58
                ### **1\. Nocturne (Level-6-Rush)**
                - Raptor-Start
                """);
            var gdocsProvider = new LocalKnowledgeProvider(gdocsDir);
            Assert.NotNull(gdocsProvider.TryGetOtpChampionSection("Volibear"));
            Assert.NotNull(gdocsProvider.TryGetOtpChampionSection("Nocturne"));
        }
        finally
        {
            if (Directory.Exists(gdocsDir))
            {
                Directory.Delete(gdocsDir, recursive: true);
            }
        }
    }

    [Fact]
    public void LocalKnowledgeProvider_MissingDirectory_DegradesCleanlyWithIsLoadedFalse()
    {
        var missingDir = Path.Combine(Path.GetTempPath(), $"riftbrief_missing_knowledge_{Guid.NewGuid():N}");
        var provider = new LocalKnowledgeProvider(missingDir);

        var snapshot = provider.GetSnapshot();

        Assert.False(snapshot.IsLoaded);
        Assert.Equal(string.Empty, snapshot.PlaybookMarkdown);
        Assert.Equal(string.Empty, snapshot.OtpProfileMarkdown);
        Assert.Empty(snapshot.OtpChampionSections);
        Assert.Null(provider.TryGetOtpChampionSection("Volibear"));
    }

    private sealed class StubCoreDataCache : ICoreDataCache
    {
        private readonly Dictionary<int, ChampionBaseStats> _byId;
        private readonly Dictionary<string, ChampionBaseStats> _byName;

        public StubCoreDataCache(params ChampionBaseStats[] stats)
        {
            _byId = stats.ToDictionary(s => s.ChampionId);
            _byName = new Dictionary<string, ChampionBaseStats>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in stats)
            {
                _byName[s.Name] = s;
                _byName[s.Key] = s;
            }
        }

        public CacheMetadata Metadata { get; } = new() { ActivePatch = "16.24.1", CoreCachePatch = "16.24.1" };
        public Task SyncOnStartupAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ChampionBaseStats? TryGetChampionBaseStats(int championId) =>
            _byId.TryGetValue(championId, out var s) ? s : null;
        public ChampionBaseStats? TryGetChampionBaseStatsByName(string? championNameOrKey) =>
            string.IsNullOrWhiteSpace(championNameOrKey)
                ? null
                : (_byName.TryGetValue(championNameOrKey.Trim(), out var s) ? s : null);
        public CachedItemSummary? TryGetItem(int itemId) => null;
    }
}
