using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using RiftBrief.Core.Ai;
using RiftBrief.Core.Config;
using RiftBrief.Core.DataDragon;
using RiftBrief.Core.Engine;
using RiftBrief.Core.Formatting;
using RiftBrief.Core.Knowledge;
using RiftBrief.Core.Mocks;
using RiftBrief.Core.Models;
using RiftBrief.Core.PreScoring;

namespace RiftBrief.Core.Tests;

public sealed class GeminiSchemaParsingTests
{
    private const string SampleFiveBlockBriefingJson = """
    {
      "own_pathing": {
        "direction": "TOP -> BOT",
        "start_recommendation": "Topside-Buff-Start → Full Clear (02:58) zum 2:55-Bot-Scuttle",
        "target_lane": "BOT",
        "rationale": "BOT hat höchste Volatilität (HIGH) + HARD_CC gegen immobile Jinx/Soraka (Gankability 95)."
      },
      "enemy_pathing": {
        "enemy_jungler": "Lillia",
        "expected_direction": "TOP -> BOT",
        "start_and_clear_pattern": "Topside-/Raptors-Start · FULL_CLEAR (FARM_TEMPO)",
        "scuttle_255_timing": "Ankunft ~2:55 am Bot-Scuttle; vermeidet direktes 1v1 gegen Volibear.",
        "scuttle_verdict": "CONTEST"
      },
      "strategic_mode": {
        "mode": "VOLATILE_LANE_SNOWBALL",
        "reasoning": "Volibear gewinnt frühes 1v1 und Draven/Leona bieten mit ALLY_PRIO + HARD_CC sicheres Kill-/Dive-Setup vor Jinx-Scaling.",
        "power_window_note": "Lvl 1-6 ALLY_PRIO für Dragon > Grubs nutzen, bevor Jinx/Kayle Lvl 7+ hyper-scalen."
      },
      "lane_matrix": [
        {
          "lane": "BOT",
          "early_priority": "ALLY_PRIO",
          "kill_dive_potential": "Sehr hoch (Gank 95): Leona HARD_CC + Volibear-R deaktiviert Turm ab Lvl 6.",
          "biggest_risk": "Jinx Late-Hyper-Scaling, falls Bot ohne Druck frei farmt."
        },
        {
          "lane": "TOP",
          "early_priority": "ALLY_PRIO",
          "kill_dive_potential": "Mittel: Jayce drückt Kayle ein, Wave-Crash-Dive ab Lvl 6 möglich.",
          "biggest_risk": "Kayle Lvl 7+ Hyper-Scaling und Lillia-Counter-Gank bei Überextension."
        },
        {
          "lane": "MID",
          "early_priority": "EVEN",
          "kill_dive_potential": "Situativ: Orianna SOFT_CC nur bei gezogener Gegner-Mobilität (≥80%-Regel).",
          "biggest_risk": "Kein Force unter <80%-Chance – Clear-Tempo nicht verlieren."
        }
      ],
      "pre_game_checklist": [
        {
          "source": "OTP_PROFILE",
          "trigger": "Volibear-Clear (Ref 02:58) sauber durchziehen; ab Lvl 6 Wave-Rebounds auf Bot für R-Tower-Dive prüfen."
        },
        {
          "source": "PLAYBOOK",
          "trigger": "80-%-Regel & Quadranten-Sync: Clear niemals für <80%-Ganks abbrechen; Quadranten immer fertig clearen."
        },
        {
          "source": "PLAYBOOK",
          "trigger": "Lvl-1-Raptor-Ward & Tab-CS-Check (4 CS = 1 Camp) für 2:55-Scuttle-Tracking; Dragon > Void Grubs."
        }
      ]
    }
    """;

    [Fact]
    public void BuildUserPrompt_EmbedsExclusivelyDossierAndKnowledge_AndSanitizesChatAppendix()
    {
        var dossier = CreateSampleDossier();
        var knowledge = new KnowledgeSnapshot(
            IsLoaded: true,
            PlaybookMarkdown: "# 99_S16_Jungle_Playbook_Final\n- 2:55-Scuttle & Dragon > Grubs\nMöchtest du dieses 1-Seiten-Playbook als PDF?",
            OtpProfileMarkdown: "# 98_OTP_Champ_Profil\n## PRIMARY OTP: Volibear\n- Clear: 02:58",
            OtpChampionSections: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Volibear"] = "## PRIMARY OTP: Volibear\n- Clear: 02:58"
            });

        var userPrompt = CoachPromptTemplates.BuildUserPrompt(dossier, knowledge);
        var systemPrompt = CoachPromptTemplates.GetSystemPrompt();

        // Must contain exclusively the Phase 4 Match-Dossier + the 2 /knowledge/ files
        Assert.Contains("<match_dossier_json>", userPrompt);
        Assert.Contains("\"schema_version\":\"1.0.0\"", userPrompt);
        Assert.Contains("\"primary_target_lane\":\"BOT\"", userPrompt);
        Assert.Contains("<s16_jungle_playbook>", userPrompt);
        Assert.Contains("99_S16_Jungle_Playbook_Final", userPrompt);
        Assert.Contains("<otp_champ_profile>", userPrompt);
        Assert.Contains("98_OTP_Champ_Profil", userPrompt);

        // Trailing chat appendix from Playbook must be stripped per otp_champ_profile rule
        Assert.DoesNotContain("Möchtest du dieses 1-Seiten-Playbook", userPrompt);

        // Must NOT leak legacy DraftContextPayload / non-dossier fields
        Assert.DoesNotContain("patch_delta_context", userPrompt);
        Assert.DoesNotContain("personal_matchup_notes", userPrompt);
        Assert.DoesNotContain("my_champion_profile", userPrompt);

        // System prompt must enforce strict grounding, S16 2:55 timing, and placeholder protection
        Assert.Contains("STRIKTES GROUNDING", systemPrompt);
        Assert.Contains("Winrates", systemPrompt);
        Assert.Contains("2:55", systemPrompt);
        Assert.Contains("[noch eintragen]", systemPrompt);
    }

    [Fact]
    public void BuildUserPrompt_WhenKnowledgeNotLoaded_MarksSectionsExplicitlyAsNotLoaded()
    {
        var dossier = CreateSampleDossier(withKnowledge: false);
        var emptyKnowledge = new KnowledgeSnapshot(
            IsLoaded: false,
            PlaybookMarkdown: string.Empty,
            OtpProfileMarkdown: string.Empty,
            OtpChampionSections: new Dictionary<string, string>());

        var prompt = CoachPromptTemplates.BuildUserPrompt(dossier, emptyKnowledge);

        Assert.Contains("<s16_jungle_playbook>\n[NICHT GELADEN]\n</s16_jungle_playbook>", prompt.Replace("\r\n", "\n"));
        Assert.Contains("<otp_champ_profile>\n[NICHT GELADEN]\n</otp_champ_profile>", prompt.Replace("\r\n", "\n"));
    }

    [Fact]
    public void ParseBriefingJson_ValidFiveBlockPayload_DeserializesAndOrdersLanesCanonically()
    {
        var briefing = GeminiCoachClient.ParseBriefingJson(SampleFiveBlockBriefingJson);

        // Block 1: Own Pathing
        Assert.Equal("TOP -> BOT", briefing.OwnPathing.Direction);
        Assert.Equal("TOP → BOT", briefing.OwnPathing.DirectionDisplay);
        Assert.Equal("BOT", briefing.OwnPathing.TargetLane);
        Assert.Equal("ZIEL: BOT", briefing.OwnPathing.TargetLaneBadge);
        Assert.Contains("02:58", briefing.OwnPathing.StartRecommendation);

        // Block 2: Enemy Pathing
        Assert.Equal("Lillia", briefing.EnemyPathing.EnemyJungler);
        Assert.Equal("TOP → BOT", briefing.EnemyPathing.ExpectedDirectionDisplay);
        Assert.Equal("CONTEST", briefing.EnemyPathing.ScuttleVerdict);
        Assert.Equal("2:55 CONTESTEN", briefing.EnemyPathing.ScuttleBadgeLabel);
        Assert.Contains("2:55", briefing.EnemyPathing.Scuttle255Timing);

        // Block 3: Strategic Mode
        Assert.Equal("VOLATILE_LANE_SNOWBALL", briefing.StrategicMode.Mode);
        Assert.Equal("VOLATILE-LANE-SNOWBALL", briefing.StrategicMode.ModeBadgeLabel);
        Assert.Contains("Dragon > Grubs", briefing.StrategicMode.PowerWindowNote);

        // Block 4: Lane Matrix (input was BOT, TOP, MID -> parser must normalize to TOP, MID, BOT)
        Assert.Equal(3, briefing.LaneMatrix.Count);
        Assert.Equal(["TOP", "MID", "BOT"], briefing.LaneMatrix.Select(l => l.Lane).ToArray());
        Assert.Equal("◀ WIR", briefing.LaneMatrix[0].EarlyPriorityLabel);
        Assert.Equal("EVEN", briefing.LaneMatrix[1].EarlyPriorityLabel);
        Assert.Equal("◀ WIR", briefing.LaneMatrix[2].EarlyPriorityLabel);

        // Block 5: Pre-Game Checklist (2-3 triggers)
        Assert.Equal(3, briefing.PreGameChecklist.Count);
        Assert.Equal("OTP", briefing.PreGameChecklist[0].SourceBadgeLabel);
        Assert.Equal("PLAYBOOK", briefing.PreGameChecklist[1].SourceBadgeLabel);
    }

    [Fact]
    public void ParseGeminiResponse_CandidateEnvelopeWithMarkdownFence_ParsesSuccessfully()
    {
        var wrappedText = $"```json\n{SampleFiveBlockBriefingJson}\n```";
        var envelope = JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new
                {
                    content = new
                    {
                        parts = new[] { new { text = wrappedText } }
                    }
                }
            }
        });

        var briefing = GeminiCoachClient.ParseGeminiResponse(envelope);

        Assert.Equal("TOP → BOT", briefing.OwnPathing.DirectionDisplay);
        Assert.Equal("Lillia", briefing.EnemyPathing.EnemyJungler);
        Assert.Equal(3, briefing.LaneMatrix.Count);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"own_pathing":{"direction":"INVALID"}}""")]
    public void ParseBriefingJson_InvalidOrIncompleteBlocks_ThrowsInvalidDataException(string badJson)
    {
        Assert.ThrowsAny<Exception>(() => GeminiCoachClient.ParseBriefingJson(badJson));
    }

    [Fact]
    public void ConfigLoader_StripsApiKeyFromTrackedAppsettingsJson_ButAcceptsLocalAndEnvVar()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"riftbrief_keysec_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // Simulate accidental API key inside tracked appsettings.json
            File.WriteAllText(
                Path.Combine(tempDir, "appsettings.json"),
                """{"Gemini":{"Model":"gemini-2.5-flash","TimeoutMs":2000,"ApiKey":"LEAKED_REPO_KEY"}}""");

            var loader = new ConfigLoader(tempDir);
            var settingsFromTrackedOnly = loader.LoadAppSettings();
            Assert.Null(settingsFromTrackedOnly.Gemini.ApiKey);
            Assert.Null(settingsFromTrackedOnly.ResolveGeminiApiKey(_ => null));

            // Now provide local gitignored appsettings.local.json
            File.WriteAllText(
                Path.Combine(tempDir, "appsettings.local.json"),
                """{"Gemini":{"ApiKey":"LOCAL_SECRET_KEY"}}""");

            var settingsWithLocal = loader.LoadAppSettings();
            Assert.Equal("LOCAL_SECRET_KEY", settingsWithLocal.ResolveGeminiApiKey(_ => null));

            // Environment variable takes precedence over local file
            Assert.Equal(
                "ENV_SECRET_KEY",
                settingsWithLocal.ResolveGeminiApiKey(name => name == AppSettings.GeminiApiKeyEnvVar ? "ENV_SECRET_KEY" : null));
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
    public async Task GenerateBriefingAsync_WithoutApiKey_ReturnsDeterministicDossierDegradedModeWithoutNetworkCall()
    {
        var handler = new StubHandler(_ => throw new InvalidOperationException("HTTP must not be called without API key"));
        using var httpClient = new HttpClient(handler);
        var client = new GeminiCoachClient(
            httpClient,
            new ConfigLoader(),
            NullLogger<GeminiCoachClient>.Instance,
            knowledgeProvider: new StubKnowledgeProvider(CreateSampleKnowledge()),
            overrideSettings: new AppSettings(),
            getEnvironmentVariable: _ => null);

        var dossier = CreateSampleDossier();
        var result = await client.GenerateBriefingAsync(dossier, "fp-nokey");

        Assert.True(result.IsOfflineFallback);
        Assert.True(result.Briefing.IsDegradedMode);
        Assert.Equal("TOP -> BOT", result.Briefing.OwnPathing.Direction);
        Assert.Equal("Lillia", result.Briefing.EnemyPathing.EnemyJungler);
        Assert.Equal("CONTEST", result.Briefing.EnemyPathing.ScuttleVerdict);
        Assert.Equal("VOLATILE_LANE_SNOWBALL", result.Briefing.StrategicMode.Mode);
        Assert.Equal(["TOP", "MID", "BOT"], result.Briefing.LaneMatrix.Select(l => l.Lane).ToArray());
        Assert.InRange(result.Briefing.PreGameChecklist.Count, 2, 4);
    }

    [Fact]
    public void GeminiSettings_DefaultsUseFlashLiteAnd4500MsTimeout()
    {
        var settings = new GeminiSettings();
        Assert.Equal("gemini-3.5-flash-lite", settings.Model);
        Assert.Equal(4500, settings.TimeoutMs);
        Assert.Equal(4500, GeminiSettings.DefaultTimeoutMs);
    }

    [Fact]
    public async Task GenerateBriefingAsync_OnTransient503_RetriesOnceAndSucceeds()
    {
        var envelope = JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new { content = new { parts = new[] { new { text = SampleFiveBlockBriefingJson } } } }
            }
        });

        var callCount = 0;
        var handler = new StubHandler((_, _) =>
        {
            callCount++;
            if (callCount == 1)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                {
                    Content = new StringContent("""{"error":"overloaded"}""", Encoding.UTF8, "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(envelope, Encoding.UTF8, "application/json")
            });
        });

        using var httpClient = new HttpClient(handler);
        var settings = new AppSettings
        {
            Gemini = new GeminiSettings { ApiKey = "test-key", TimeoutMs = 4500 }
        };
        var client = new GeminiCoachClient(
            httpClient,
            new ConfigLoader(),
            NullLogger<GeminiCoachClient>.Instance,
            knowledgeProvider: new StubKnowledgeProvider(CreateSampleKnowledge()),
            overrideSettings: settings,
            getEnvironmentVariable: _ => null);

        var result = await client.GenerateBriefingAsync(CreateSampleDossier(), "fp-503-retry-ok");

        Assert.Equal(2, callCount);
        Assert.False(result.IsOfflineFallback);
        Assert.False(result.Briefing.IsDegradedMode);
    }

    [Fact]
    public async Task GenerateBriefingAsync_OnTransient503_DisposesFirstResponseBeforeRetryDelay()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        DisposeTrackingResponse? firstResponse = null;
        TimeSpan? retryStartedAt = null;
        using var httpClient = new HttpClient(new StubHandler((_, _) =>
        {
            if (firstResponse is null)
            {
                firstResponse = new DisposeTrackingResponse(HttpStatusCode.ServiceUnavailable, clock)
                {
                    Content = new StringContent("overloaded")
                };
                return Task.FromResult<HttpResponseMessage>(firstResponse);
            }

            retryStartedAt = clock.Elapsed;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{}") });
        }));
        var client = new GeminiCoachClient(
            httpClient,
            new ConfigLoader(),
            NullLogger<GeminiCoachClient>.Instance,
            overrideSettings: new AppSettings { Gemini = new GeminiSettings { ApiKey = "test-key", TimeoutMs = 10_000 } },
            getEnvironmentVariable: _ => null);

        await client.GenerateBriefingAsync(CreateSampleDossier(), "fp-503-dispose");

        Assert.NotNull(retryStartedAt);
        Assert.NotNull(firstResponse!.DisposedAt);
        // The 300 ms delay must lie between disposal and retry (tolerance for timer granularity).
        Assert.True(
            retryStartedAt.Value - firstResponse.DisposedAt.Value >= TimeSpan.FromMilliseconds(200),
            $"Disposed at {firstResponse.DisposedAt}, retry started at {retryStartedAt}.");
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task GenerateBriefingAsync_OnNonRetryableErrorStatus_DoesNotRetryAndDegradesImmediately(HttpStatusCode statusCode)
    {
        var callCount = 0;
        var handler = new StubHandler((_, _) =>
        {
            callCount++;
            return Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent("""{"error":"non-retryable"}""", Encoding.UTF8, "application/json")
            });
        });

        using var httpClient = new HttpClient(handler);
        var settings = new AppSettings
        {
            Gemini = new GeminiSettings { ApiKey = "test-key", TimeoutMs = 4500 }
        };
        var client = new GeminiCoachClient(
            httpClient,
            new ConfigLoader(),
            NullLogger<GeminiCoachClient>.Instance,
            overrideSettings: settings,
            getEnvironmentVariable: _ => null);

        var result = await client.GenerateBriefingAsync(CreateSampleDossier(), "fp-no-retry");

        Assert.Equal(1, callCount);
        Assert.True(result.IsOfflineFallback);
        Assert.True(result.Briefing.IsDegradedMode);
    }

    [Fact]
    public async Task ScuttlePathing_Mock01SameSide_ProducesSameSideContestVerdict()
    {
        var mockLoader = new MockDraftLoader();
        var (_, snapshot) = await mockLoader.LoadMockAsync(1);
        var configLoader = new ConfigLoader();
        var settings = configLoader.LoadAppSettings();
        var ddragon = new StubDataDragonService();
        var contextBuilder = new DraftContextBuilder(ddragon, configLoader);
        var context = contextBuilder.Build(snapshot, settings, "PLATINUM");
        var scorer = new MatchPreScorer(ChampionProfileCatalog.LoadFromConfigDirectory());

        var dossier = scorer.Score(context);
        var briefing = FallbackBriefingBuilder.BuildFromDossier(dossier);

        Assert.Equal("TOP -> BOT", dossier.Jungle.OwnExpectedDirection);
        Assert.Equal("BOT", dossier.Jungle.OwnEndSide);
        Assert.Equal("TOP -> BOT", dossier.Jungle.EnemyExpectedDirection);
        Assert.Equal("BOT", dossier.Jungle.EnemyEndSide);
        Assert.Equal("SAME_SIDE", dossier.Jungle.ScuttlePathingRelation);

        Assert.Equal("TOP -> BOT", briefing.OwnPathing.Direction);
        Assert.Equal("TOP -> BOT", briefing.EnemyPathing.ExpectedDirection);
        Assert.Equal("CONTEST", briefing.EnemyPathing.ScuttleVerdict);
        Assert.Equal("2:55 CONTESTEN", briefing.EnemyPathing.ScuttleBadgeLabel);
    }

    [Fact]
    public async Task ScuttlePathing_Mock02CrossMap_ProducesCrossMapFreeVerdictAndGrounding()
    {
        var mockLoader = new MockDraftLoader();
        var (_, snapshot) = await mockLoader.LoadMockAsync(2);
        var configLoader = new ConfigLoader();
        var settings = configLoader.LoadAppSettings();
        var ddragon = new StubDataDragonService();
        var contextBuilder = new DraftContextBuilder(ddragon, configLoader);
        var context = contextBuilder.Build(snapshot, settings, "PLATINUM");
        var scorer = new MatchPreScorer(ChampionProfileCatalog.LoadFromConfigDirectory());

        var dossier = scorer.Score(context);
        var briefing = FallbackBriefingBuilder.BuildFromDossier(dossier);

        // Own pathing TOP -> BOT (BOT end), Enemy pathing BOT -> TOP (TOP end) => Cross-Map
        Assert.Equal("TOP -> BOT", dossier.Jungle.OwnExpectedDirection);
        Assert.Equal("BOT", dossier.Jungle.OwnEndSide);
        Assert.Equal("BOT -> TOP", dossier.Jungle.EnemyExpectedDirection);
        Assert.Equal("TOP", dossier.Jungle.EnemyEndSide);
        Assert.Equal("CROSS_MAP", dossier.Jungle.ScuttlePathingRelation);

        Assert.Equal("CROSS_MAP_FREE", briefing.EnemyPathing.ScuttleVerdict);
        Assert.Equal("CROSS-MAP · FREE BOT", briefing.EnemyPathing.ScuttleBadgeLabel);
        Assert.Contains("Kein 2:55-Contest", briefing.EnemyPathing.Scuttle255Timing);
        Assert.Contains("Topside-Gank-Warnung", briefing.EnemyPathing.Scuttle255Timing);
        Assert.DoesNotContain("spiegeln", briefing.StrategicMode.Reasoning, StringComparison.OrdinalIgnoreCase);

        // Prompt grounding must explicitly include CROSS_MAP relation and forbid contest/spiegeln
        var userPrompt = CoachPromptTemplates.BuildUserPrompt(dossier);
        Assert.Contains("<scuttle_255_context>", userPrompt);
        Assert.Contains("relation=CROSS_MAP", userPrompt);
        Assert.Contains("CROSS_MAP", CoachPromptTemplates.GetSystemPrompt());

        // Even if LLM erroneously returns CONTEST on opposite directions, GenerateBriefingAsync clamps to CROSS_MAP_FREE
        var driftedLiveJson = SampleFiveBlockBriefingJson
            .Replace("\"expected_direction\": \"TOP -> BOT\"", "\"expected_direction\": \"BOT -> TOP\"");
        var envelope = JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new { content = new { parts = new[] { new { text = driftedLiveJson } } } }
            }
        });
        using var httpClient = new HttpClient(new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(envelope, Encoding.UTF8, "application/json")
        })));
        var client = new GeminiCoachClient(
            httpClient,
            configLoader,
            NullLogger<GeminiCoachClient>.Instance,
            overrideSettings: new AppSettings { Gemini = new GeminiSettings { ApiKey = "test-key", TimeoutMs = 4500 } },
            getEnvironmentVariable: _ => null);

        var liveResult = await client.GenerateBriefingAsync(dossier, "fp-mock02-live");
        Assert.False(liveResult.IsOfflineFallback);
        Assert.Equal("CROSS_MAP_FREE", liveResult.Briefing.EnemyPathing.ScuttleVerdict);
        Assert.Equal("CROSS-MAP · FREE BOT", liveResult.Briefing.EnemyPathing.ScuttleBadgeLabel);
    }

    [Fact]
    public void UiLabelFormatter_FormatsRawEnumsDeltasAndContextuallyMapsNone()
    {
        // CC & Archetypes & LMH
        Assert.Equal("Setup: Hard-CC · Volatilität: Hoch", UiLabelFormatter.FormatText("Setup: HARD_CC · Volatilität: HIGH"));
        Assert.Equal("Setup: Soft-CC · Volatilität: Mittel", UiLabelFormatter.FormatText("Setup: SOFT_CC · Volatilität: MEDIUM"));
        Assert.Equal("Setup: Kein CC · Volatilität: Niedrig", UiLabelFormatter.FormatText("Setup: NONE · Volatilität: LOW"));
        Assert.Equal("Engage-Tank vs Farm/Tempo", UiLabelFormatter.FormatText("TANK_ENGAGE vs FARM_TEMPO"));

        // Non-CC "NONE" must NOT become "Kein CC"
        Assert.Equal("Status: NONE", UiLabelFormatter.FormatText("Status: NONE"));

        // Signed and neutral deltas
        Assert.Equal("1v1: ▲ Vorteil (+3.8)", UiLabelFormatter.FormatText("1v1: (+3.78)"));
        Assert.Equal("1v1: ▼ Nachteil (-1.8)", UiLabelFormatter.FormatText("1v1: (-1.83)"));
        Assert.Equal("1v1: Ausgeglichen (0.0)", UiLabelFormatter.FormatText("1v1: (0.00)"));

        // Driver translations
        Assert.Equal("Reichweitenvorteil", UiLabelFormatter.FormatText("Range advantage (RANGED vs RANGED)"));
        Assert.Equal("Schwächeres Stat-Scaling", UiLabelFormatter.FormatText("Inferior per-level stat growth"));

        // Degraded header chips
        Assert.Equal("⚠ Rohdaten (Timeout)", UiLabelFormatter.FormatDegradedChip("Timeout > 4500 ms"));
        Assert.Equal("⚠ Rohdaten (HTTP 503)", UiLabelFormatter.FormatDegradedChip("Gemini HTTP 503"));
        Assert.Equal("⚠ Rohdaten (Kein API-Key)", UiLabelFormatter.FormatDegradedChip("Kein Gemini API-Key gesetzt"));
    }

    [Theory]
    [InlineData("Early curve mismatch (Jayce STRONG vs Kayle WEAK)", "Früher Kurven-Unterschied (Jayce Stark vs Kayle Schwach)")]
    [InlineData("Mid-game spike (Ahri STRONG vs Lux NEUTRAL)", "Midgame-Spike (Ahri Stark vs Lux Neutral)")]
    [InlineData("Enemy falls off late (Draven)", "Gegner fällt spät ab (Draven)")]
    [InlineData("Ally falls off late (Draven)", "Eigener Champion fällt spät ab (Draven)")]
    [InlineData("Stronger Lvl 4-6 stat scaling", "Stärkeres Lvl-4–6-Scaling")]
    [InlineData("Weaker Lvl 4-6 stat scaling", "Schwächeres Lvl-4–6-Scaling")]
    [InlineData("Archetype matchup (TANK_ENGAGE vs FARM_TEMPO)", "Archetyp-Matchup (Engage-Tank vs Farm/Tempo)")]
    [InlineData("Matchup override (-0.5)", "Matchup-Anpassung ▼ Nachteil (-0.5)")]
    public void UiLabelFormatter_TranslatesRemainingPreScorerDrivers(string raw, string expected) =>
        Assert.Equal(expected, UiLabelFormatter.FormatText(raw));

    [Theory]
    [InlineData("Lillia", "Volibear: Full Clear (02:58), Q/E halten, ab Lvl 6 Tower-Dive prüfen.")]
    [InlineData("Warwick", "Volibear: Full Clear (02:58), Q/E halten, Warwick-1v1 strikt meiden (Cross-Map).")]
    public void BuildFromDossier_VolibearOtpTrigger_IsConciseAndKeepsWarwickWarning(string enemyJungler, string expected)
    {
        var dossier = CreateSampleDossier();
        dossier.Jungle.EnemyChampion = enemyJungler;

        var otp = FallbackBriefingBuilder.BuildFromDossier(dossier).PreGameChecklist.Single(i => i.Source == "OTP_PROFILE");

        Assert.Equal(expected, otp.Trigger);
    }

    [Fact]
    public async Task GenerateBriefingAsync_FlexEnemyDirection_ClampsHallucinatedCrossMapFreeToPrioDependent()
    {
        var flexCrossMapJson = SampleFiveBlockBriefingJson
            .Replace("\"expected_direction\": \"TOP -> BOT\"", "\"expected_direction\": \"FLEX\"")
            .Replace("\"scuttle_verdict\": \"CONTEST\"", "\"scuttle_verdict\": \"CROSS_MAP_FREE\"");

        var envelope = JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new { content = new { parts = new[] { new { text = flexCrossMapJson } } } }
            }
        });

        using var httpClient = new HttpClient(new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(envelope, Encoding.UTF8, "application/json")
        })));
        var client = new GeminiCoachClient(
            httpClient,
            new ConfigLoader(),
            NullLogger<GeminiCoachClient>.Instance,
            overrideSettings: new AppSettings { Gemini = new GeminiSettings { ApiKey = "test-key", TimeoutMs = 4500 } },
            getEnvironmentVariable: _ => null);

        var dossier = CreateSampleDossier();
        dossier.Jungle.EnemyClearPattern = "FLEX_CLEAR";
        var result = await client.GenerateBriefingAsync(dossier, "fp-flex-clamp");
        Assert.False(result.IsOfflineFallback);
        Assert.Equal("FLEX", result.Briefing.EnemyPathing.ExpectedDirection);
        Assert.Equal("PRIO_DEPENDENT", result.Briefing.EnemyPathing.ScuttleVerdict);
        Assert.Contains("nur mit angrenzender Lane-Prio", result.Briefing.EnemyPathing.Scuttle255Timing);
    }

    [Theory]
    [InlineData("TOP -> BOT", "CONTEST")]
    [InlineData("TOP -> BOT", "CROSS_MAP_FREE")]
    [InlineData("FLEX", "PRIO_DEPENDENT")]
    [InlineData("BOT -> TOP", "CONTEST")]
    public async Task GenerateBriefingAsync_CrossMapDossier_OverridesLlmEnemyDirectionAndReplacesTimingText(
        string llmDirection,
        string llmVerdict)
    {
        // Volatile TOP + even BOT => Dossier expects the enemy to path BOT -> TOP while we path TOP -> BOT.
        var dossier = CreateSampleDossier();
        dossier.Lanes["TOP"].Volatility = "HIGH";
        dossier.Lanes["BOT"].Volatility = "MEDIUM";

        var llmJson = SampleFiveBlockBriefingJson
            .Replace("\"expected_direction\": \"TOP -> BOT\"", $"\"expected_direction\": \"{llmDirection}\"")
            .Replace("\"scuttle_verdict\": \"CONTEST\"", $"\"scuttle_verdict\": \"{llmVerdict}\"")
            .Replace("Ankunft ~2:55 am Bot-Scuttle; vermeidet direktes 1v1 gegen Volibear.", "LLM: aktiv contesten");
        Assert.Contains("LLM: aktiv contesten", llmJson);
        var envelope = JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new { content = new { parts = new[] { new { text = llmJson } } } }
            }
        });

        using var httpClient = new HttpClient(new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(envelope, Encoding.UTF8, "application/json")
        })));
        var client = new GeminiCoachClient(
            httpClient,
            new ConfigLoader(),
            NullLogger<GeminiCoachClient>.Instance,
            overrideSettings: new AppSettings { Gemini = new GeminiSettings { ApiKey = "test-key", TimeoutMs = 4500 } },
            getEnvironmentVariable: _ => null);

        var result = await client.GenerateBriefingAsync(dossier, "fp-dossier-direction");

        Assert.False(result.IsOfflineFallback);
        var enemy = result.Briefing.EnemyPathing;
        Assert.Equal("BOT -> TOP", enemy.ExpectedDirection);
        Assert.Equal("CROSS_MAP_FREE", enemy.ScuttleVerdict);
        Assert.Equal("CROSS-MAP · FREE BOT", enemy.ScuttleBadgeLabel);
        Assert.Contains("Kein 2:55-Contest", enemy.Scuttle255Timing);
        Assert.DoesNotContain("aktiv contesten", enemy.Scuttle255Timing);
    }

    [Fact]
    public void BuildFromDossier_EnemyPrioLane_NeverCitesOwnAdvantageAsRisk()
    {
        var dossier = CreateSampleDossier();
        dossier.Lanes["BOT"].EarlyLvl1To3 = new PhasePriorityVerdict
        {
            Verdict = "ENEMY_PRIO",
            Score = -1.6,
            Drivers = ["Ally engage support threat (Thresh)", "Enemy engage support threat (Leona)"]
        };
        string BotRisk() => FallbackBriefingBuilder.BuildFromDossier(dossier).LaneMatrix.Single(l => l.Lane == "BOT").BiggestRisk;

        Assert.Contains("Enemy engage support threat (Leona)", BotRisk());

        dossier.Lanes["BOT"].EarlyLvl1To3.Drivers = ["Ally engage support threat (Thresh)"];
        Assert.DoesNotContain("Thresh", BotRisk());
        Assert.Contains("kein Force ohne Wave", BotRisk());
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "429")]
    [InlineData(HttpStatusCode.InternalServerError, "500")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "503")]
    public async Task GenerateBriefingAsync_WhenApiReturnsErrorStatus_DegradesCleanlyToDossierSummary(
        HttpStatusCode statusCode,
        string expectedReasonSubstring)
    {
        var handler = new StubHandler(_ => Task.FromResult(new HttpResponseMessage(statusCode)
        {
            Content = new StringContent("""{"error":"quota or server failure"}""", Encoding.UTF8, "application/json")
        }));

        using var httpClient = new HttpClient(handler);
        var settings = new AppSettings
        {
            Gemini = new GeminiSettings { ApiKey = "test-key", TimeoutMs = 2000 }
        };
        var client = new GeminiCoachClient(
            httpClient,
            new ConfigLoader(),
            NullLogger<GeminiCoachClient>.Instance,
            overrideSettings: settings,
            getEnvironmentVariable: _ => null);

        var result = await client.GenerateBriefingAsync(CreateSampleDossier(), "fp-http-err");

        Assert.True(result.IsOfflineFallback);
        Assert.True(result.Briefing.IsDegradedMode);
        Assert.NotNull(result.FallbackReason);
        Assert.Contains(expectedReasonSubstring, result.FallbackReason!);
        Assert.Equal(3, result.Briefing.LaneMatrix.Count);
    }

    [Fact]
    public async Task GenerateBriefingAsync_WhenApiTimesOut_DegradesImmediatelyToDossierSummary()
    {
        var handler = new StubHandler(async ct =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        using var httpClient = new HttpClient(handler);
        var settings = new AppSettings
        {
            Gemini = new GeminiSettings { ApiKey = "test-key", TimeoutMs = 80 }
        };
        var client = new GeminiCoachClient(
            httpClient,
            new ConfigLoader(),
            NullLogger<GeminiCoachClient>.Instance,
            overrideSettings: settings,
            getEnvironmentVariable: _ => null);

        var result = await client.GenerateBriefingAsync(CreateSampleDossier(), "fp-timeout");

        Assert.True(result.IsOfflineFallback);
        Assert.True(result.Briefing.IsDegradedMode);
        Assert.NotNull(result.FallbackReason);
        Assert.Contains("Timeout", result.FallbackReason!);
    }

    [Fact]
    public async Task GenerateBriefingAsync_WhenNetworkOffline_DegradesCleanlyWithoutCrash()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("No such host is known"));
        using var httpClient = new HttpClient(handler);
        var settings = new AppSettings
        {
            Gemini = new GeminiSettings { ApiKey = "test-key", TimeoutMs = 2000 }
        };
        var client = new GeminiCoachClient(
            httpClient,
            new ConfigLoader(),
            NullLogger<GeminiCoachClient>.Instance,
            overrideSettings: settings,
            getEnvironmentVariable: _ => null);

        var result = await client.GenerateBriefingAsync(CreateSampleDossier(), "fp-offline");

        Assert.True(result.IsOfflineFallback);
        Assert.True(result.Briefing.IsDegradedMode);
        Assert.Equal("Offline / Netzwerkfehler", result.FallbackReason);
    }

    [Fact]
    public async Task GenerateBriefingAsync_WhenMalformedJsonReturned_DegradesCleanlyToDossierSummary()
    {
        var badEnvelope = JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new { content = new { parts = new[] { new { text = "{\"own_pathing\":{}}" } } } }
            }
        });

        var handler = new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(badEnvelope, Encoding.UTF8, "application/json")
        }));

        using var httpClient = new HttpClient(handler);
        var settings = new AppSettings
        {
            Gemini = new GeminiSettings { ApiKey = "test-key", TimeoutMs = 2000 }
        };
        var client = new GeminiCoachClient(
            httpClient,
            new ConfigLoader(),
            NullLogger<GeminiCoachClient>.Instance,
            overrideSettings: settings,
            getEnvironmentVariable: _ => null);

        var result = await client.GenerateBriefingAsync(CreateSampleDossier(), "fp-badjson");

        Assert.True(result.IsOfflineFallback);
        Assert.True(result.Briefing.IsDegradedMode);
        Assert.Contains("Synthese-Fehler", result.FallbackReason!);
    }

    [Fact]
    public async Task GenerateBriefingAsync_WhenSessionCancelledOnDodge_PropagatesOperationCanceled()
    {
        var handler = new StubHandler(async ct =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        using var httpClient = new HttpClient(handler);
        var settings = new AppSettings
        {
            Gemini = new GeminiSettings { ApiKey = "test-key", TimeoutMs = 2000 }
        };
        var client = new GeminiCoachClient(
            httpClient,
            new ConfigLoader(),
            NullLogger<GeminiCoachClient>.Instance,
            overrideSettings: settings,
            getEnvironmentVariable: _ => null);

        using var dodgeCts = new CancellationTokenSource();
        dodgeCts.CancelAfter(40);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.GenerateBriefingAsync(CreateSampleDossier(), "fp-dodge", dodgeCts.Token));
    }

    [Fact]
    public async Task GenerateBriefingAsync_WhenApiSucceeds_SendsOnlyDossierAndKnowledge_AndClampsGroundingToDossier()
    {
        // Intentionally inject a drifting early_priority ("ENEMY_PRIO" on TOP where Dossier has "ALLY_PRIO")
        // and wrong enemy_jungler ("Lee Sin" where Dossier has "Lillia") to verify post-parse Dossier grounding clamp.
        var driftedJson = SampleFiveBlockBriefingJson
            .Replace("\"enemy_jungler\": \"Lillia\"", "\"enemy_jungler\": \"Lee Sin\"")
            .Replace("\"lane\": \"MID\",\n          \"early_priority\": \"EVEN\"", "\"lane\": \"MID\",\n          \"early_priority\": \"ENEMY_PRIO\"");

        var envelope = JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new { content = new { parts = new[] { new { text = driftedJson } } } }
            }
        });

        string? capturedKey = null;
        string? capturedUri = null;
        string? capturedBody = null;
        var handler = new StubHandler(async (req, ct) =>
        {
            capturedUri = req.RequestUri?.ToString();
            capturedKey = req.Headers.TryGetValues("x-goog-api-key", out var vals) ? vals.FirstOrDefault() : null;
            capturedBody = req.Content is not null ? await req.Content.ReadAsStringAsync(ct) : null;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(envelope, Encoding.UTF8, "application/json")
            };
        });

        using var httpClient = new HttpClient(handler);
        var settings = new AppSettings
        {
            Gemini = new GeminiSettings { ApiKey = "header-only-secret", TimeoutMs = 2000 }
        };
        var client = new GeminiCoachClient(
            httpClient,
            new ConfigLoader(),
            NullLogger<GeminiCoachClient>.Instance,
            knowledgeProvider: new StubKnowledgeProvider(CreateSampleKnowledge()),
            overrideSettings: settings,
            getEnvironmentVariable: _ => null);

        var dossier = CreateSampleDossier();
        var result = await client.GenerateBriefingAsync(dossier, "fp-live");

        Assert.False(result.IsOfflineFallback);
        Assert.False(result.Briefing.IsDegradedMode);
        Assert.Equal("header-only-secret", capturedKey);
        Assert.NotNull(capturedUri);
        Assert.Contains("gemini-3.5-flash-lite", capturedUri!);
        Assert.DoesNotContain("header-only-secret", capturedUri!);
        Assert.NotNull(capturedBody);
        Assert.DoesNotContain("thinkingConfig", capturedBody!);
        Assert.DoesNotContain("thinkingBudget", capturedBody!);
        using var reqDoc = JsonDocument.Parse(capturedBody!);
        var userPromptText = reqDoc.RootElement
            .GetProperty("contents")[0]
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString();
        Assert.NotNull(userPromptText);
        Assert.Contains("<match_dossier_json>", userPromptText!);
        Assert.Contains("<s16_jungle_playbook>", userPromptText!);
        Assert.Contains("<otp_champ_profile>", userPromptText!);
        Assert.DoesNotContain("patch_delta_context", userPromptText!);
        Assert.DoesNotContain("personal_matchup_notes", userPromptText!);

        // Hard Dossier grounding assertions: drifted LLM fields were clamped back to Dossier truth
        Assert.Equal("Lillia", result.Briefing.EnemyPathing.EnemyJungler);
        var mid = result.Briefing.LaneMatrix.Single(l => l.Lane == "MID");
        Assert.Equal("EVEN", mid.EarlyPriority);
        Assert.Equal("Orianna vs Viktor", mid.MatchupChampionsLabel);
    }

    [Fact]
    public async Task GenerateBriefingAsync_NonOtpChampionWithLoadedOtpProfileFile_ClampsHallucinatedOtpSourceAndContradictoryDirection()
    {
        // Model returns contradictory direction ("TOP -> BOT" with target_lane "TOP")
        // AND claims source="OTP_PROFILE" even though MyChampion is "Lee Sin" (who has NO section in otp_champ_profile.md).
        var ungroundedJson = SampleFiveBlockBriefingJson
            .Replace("\"target_lane\": \"BOT\"", "\"target_lane\": \"TOP\"");

        var envelope = JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new { content = new { parts = new[] { new { text = ungroundedJson } } }, finishReason = "STOP" }
            }
        });

        string? capturedBody = null;
        var handler = new StubHandler(async (req, ct) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(envelope, Encoding.UTF8, "application/json")
            };
        });

        using var httpClient = new HttpClient(handler);
        var settings = new AppSettings
        {
            Gemini = new GeminiSettings { ApiKey = "test-key", TimeoutMs = 2000 }
        };
        var client = new GeminiCoachClient(
            httpClient,
            new ConfigLoader(),
            NullLogger<GeminiCoachClient>.Instance,
            knowledgeProvider: new StubKnowledgeProvider(CreateSampleKnowledge()), // Contains Volibear OTP, NOT Lee Sin
            overrideSettings: settings,
            getEnvironmentVariable: _ => null);

        var dossier = CreateSampleDossier(withKnowledge: false);
        dossier.MyChampion = "Lee Sin";
        dossier.Jungle.AllyChampion = "Lee Sin";
        dossier.Knowledge = new KnowledgeDossierContext
        {
            IsLoaded = true,
            HasPlaybook = true,
            HasOtpChampionSection = false,
            MatchedOtpChampion = null,
            OtpChampionSection = string.Empty
        };

        var result = await client.GenerateBriefingAsync(dossier, "fp-leesin");

        Assert.False(result.IsOfflineFallback);
        Assert.NotNull(capturedBody);
        Assert.Contains("\"maxOutputTokens\":1500", capturedBody!);

        // 1. target_lane == "TOP" must clamp direction to "BOT -> TOP"
        Assert.Equal("TOP", result.Briefing.OwnPathing.TargetLane);
        Assert.Equal("BOT -> TOP", result.Briefing.OwnPathing.Direction);

        // 2. Lee Sin has no OTP section -> hallucinated "OTP_PROFILE" source must be clamped to "PLAYBOOK"
        Assert.DoesNotContain(result.Briefing.PreGameChecklist, item => item.Source == "OTP_PROFILE");
        Assert.Equal("PLAYBOOK", result.Briefing.PreGameChecklist[0].Source);
    }

    private static KnowledgeSnapshot CreateSampleKnowledge() =>
        new(
            IsLoaded: true,
            PlaybookMarkdown: "# 99_S16_Jungle_Playbook_Final\n- 80-%-Regel\n- 2:55-Scuttle",
            OtpProfileMarkdown: "# 98_OTP_Champ_Profil\n## PRIMARY OTP: Volibear\n- Clear: 02:58",
            OtpChampionSections: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Volibear"] = "## PRIMARY OTP: Volibear\n- Clear: 02:58"
            });

    private static MatchDossier CreateSampleDossier(bool withKnowledge = true)
    {
        return new MatchDossier
        {
            SchemaVersion = "1.0.0",
            Patch = "16.24.1",
            MyElo = "PLATINUM",
            MyRole = "JUNGLE",
            MainRole = "JUNGLE",
            IsOffRole = false,
            MyChampion = "Volibear",
            Lanes = new Dictionary<string, LaneMatchupDossier>(StringComparer.OrdinalIgnoreCase)
            {
                ["TOP"] = new()
                {
                    Lane = "TOP",
                    AllyChampions = ["Jayce"],
                    EnemyChampions = ["Kayle"],
                    EarlyLvl1To3 = new PhasePriorityVerdict { Verdict = "ALLY_PRIO", Score = 2.4, Drivers = ["Range advantage"] },
                    MidLvl4To6 = new PhasePriorityVerdict { Verdict = "ALLY_PRIO", Score = 1.5 },
                    LateLvl7Plus = new PhasePriorityVerdict { Verdict = "ENEMY_PRIO", Score = -2.1, Drivers = ["Enemy late hyper-scaling (Kayle)"] },
                    Volatility = "MEDIUM",
                    AllyGankSetupCc = "SOFT_CC",
                    EnemyEscapeMobility = "LOW",
                    GankabilityScore = 80
                },
                ["MID"] = new()
                {
                    Lane = "MID",
                    AllyChampions = ["Orianna"],
                    EnemyChampions = ["Viktor"],
                    EarlyLvl1To3 = new PhasePriorityVerdict { Verdict = "EVEN", Score = 0.1 },
                    MidLvl4To6 = new PhasePriorityVerdict { Verdict = "EVEN", Score = 0.0 },
                    LateLvl7Plus = new PhasePriorityVerdict { Verdict = "EVEN", Score = 0.0 },
                    Volatility = "LOW",
                    AllyGankSetupCc = "SOFT_CC",
                    EnemyEscapeMobility = "LOW",
                    GankabilityScore = 65
                },
                ["BOT"] = new()
                {
                    Lane = "BOT",
                    AllyChampions = ["Draven", "Leona"],
                    EnemyChampions = ["Jinx", "Soraka"],
                    EarlyLvl1To3 = new PhasePriorityVerdict { Verdict = "ALLY_PRIO", Score = 2.8, Drivers = ["Ally engage support threat (Leona)"] },
                    MidLvl4To6 = new PhasePriorityVerdict { Verdict = "ALLY_PRIO", Score = 1.8 },
                    LateLvl7Plus = new PhasePriorityVerdict { Verdict = "ENEMY_PRIO", Score = -1.7, Drivers = ["Enemy late hyper-scaling (Jinx)"] },
                    Volatility = "HIGH",
                    AllyGankSetupCc = "HARD_CC",
                    EnemyEscapeMobility = "LOW",
                    GankabilityScore = 95
                }
            },
            Jungle = new JungleMatchupDossier
            {
                AllyChampion = "Volibear",
                EnemyChampion = "Lillia",
                AllyArchetype = "EARLY_SKIRMISHER",
                EnemyArchetype = "FARM_TEMPO",
                AllyClearPattern = "FULL_CLEAR",
                EnemyClearPattern = "FULL_CLEAR",
                EarlyLvl1To3 = new PhasePriorityVerdict { Verdict = "ALLY_PRIO", Score = 1.9 },
                MidLvl4To6 = new PhasePriorityVerdict { Verdict = "ALLY_PRIO", Score = 0.9 },
                LateLvl7Plus = new PhasePriorityVerdict { Verdict = "ENEMY_PRIO", Score = -1.2 },
                PrimaryTargetLane = "BOT",
                PrimaryTargetReason = "Gankability 95/100, Volatility HIGH, Ally CC HARD_CC, Enemy Mobility LOW"
            },
            TeamPowerCurve = new TeamPowerCurveDossier
            {
                EarlyLvl1To3 = new PhasePriorityVerdict { Verdict = "ALLY_PRIO", Score = 1.6 },
                MidLvl4To6 = new PhasePriorityVerdict { Verdict = "ALLY_PRIO", Score = 0.8 },
                LateLvl7Plus = new PhasePriorityVerdict { Verdict = "ENEMY_PRIO", Score = -1.4 },
                AllyScalingSummary = "EarlyStrong=3, HyperScalers=0",
                EnemyScalingSummary = "EarlyStrong=0, HyperScalers=2"
            },
            ComputedFlags = new ComputedDraftFlags
            {
                AllyDamageProfile = "mixed_balanced",
                EnemyDamageProfile = "ap_heavy",
                AntiHealPriority = "medium",
                EnemyHardCcCount = 1,
                TenacityValue = "low"
            },
            Knowledge = withKnowledge
                ? new KnowledgeDossierContext
                {
                    IsLoaded = true,
                    HasPlaybook = true,
                    HasOtpChampionSection = true,
                    MatchedOtpChampion = "Volibear",
                    OtpChampionSection = "## PRIMARY OTP: Volibear\n- Eigene Clear-Referenz: 02:58\n- 1. Core-Item: Dusk and Dawn"
                }
                : new KnowledgeDossierContext()
        };
    }

    private sealed class StubKnowledgeProvider(KnowledgeSnapshot snapshot) : IKnowledgeProvider
    {
        public KnowledgeSnapshot GetSnapshot() => snapshot;
        public string? TryGetOtpChampionSection(string? championName) =>
            !string.IsNullOrWhiteSpace(championName) && snapshot.OtpChampionSections.TryGetValue(championName, out var s)
                ? s
                : null;
    }

    private sealed class DisposeTrackingResponse(HttpStatusCode statusCode, System.Diagnostics.Stopwatch clock)
        : HttpResponseMessage(statusCode)
    {
        public TimeSpan? DisposedAt { get; private set; }

        protected override void Dispose(bool disposing)
        {
            DisposedAt ??= clock.Elapsed;
            base.Dispose(disposing);
        }
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public StubHandler(Func<CancellationToken, Task<HttpResponseMessage>> responder)
            => _responder = (_, ct) => responder(ct);

        public StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
            => _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _responder(request, cancellationToken);
    }

    private sealed class StubDataDragonService : IDataDragonService
    {
        private readonly ChampionProfileCatalog _catalog = ChampionProfileCatalog.LoadFromConfigDirectory();

        public string CurrentPatch => _catalog.SourcePatch;
        public bool IsOfflineCache => true;
        public Task SyncAsync(string region = "euw", CancellationToken ct = default) => Task.CompletedTask;
        public string GetChampionName(int championId) => _catalog.TryGetById(championId)?.Name ?? $"Champion {championId}";
        public int TryGetChampionId(string? championNameOrKey) => _catalog.TryGetByNameOrKey(championNameOrKey ?? string.Empty)?.ChampionId ?? 0;
        public IReadOnlyList<string> GetChampionTags(int championId) => [];
        public string GetSummonerSpellName(int spellId) => spellId == 11 ? "Smite" : $"Spell{spellId}";
        public Task<string?> EnsureChampionIconAsync(string championName, CancellationToken ct = default) => Task.FromResult<string?>(null);
    }
}
