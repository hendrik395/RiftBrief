using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using RiftBrief.Core.Ai;
using RiftBrief.Core.Config;
using RiftBrief.Core.Models;

namespace RiftBrief.Core.Tests;

public sealed class GeminiSchemaParsingTests
{
    private const string SampleBriefingJson = """
    {
      "game_clock": {
        "tempo_badge": "EARLY DRUCK",
        "summary": "Volibear und Draven müssen vor Jinx/Lulu-2-Item-Spike Tempo über Bot erzwingen.",
        "our_power_window": "Volibear Lv.3-9 + Draven/Nautilus Snowball",
        "enemy_power_window": "Jinx + Orianna + Lillia ab 2-Item-Teamfights",
        "objective_priority": "Bot-Drake 5:00 & Voidgrubs über Mid/Bot-Prio"
      },
      "pathing": {
        "direction_badge": "TOP → BOT",
        "start_camp_recommendation": "Topside-Buff → Full Clear Richtung Bot-Scuttle",
        "why": "Nautilus-CC + Draven-Damage garantieren Level-4-Dive gegen Jinx/Lulu.",
        "enemy_direction_badge": "BOT → TOP",
        "enemy_start_and_path": "Lillia: Bot-Start (Blue/Gromp)",
        "enemy_gank_target": "Top (Ornn) oder Bot-Countergank gegen Draven"
      },
      "lane_triage": [
        {
          "lane": "TOP",
          "gank_priority": "IGNORIEREN",
          "lane_pressure": "AUSGEGLICHEN ↔",
          "note": "Ornn skaliert als Weakside-Tank sicher bis Teamfights."
        },
        {
          "lane": "MID",
          "gank_priority": "MITTEL",
          "lane_pressure": "WIR DRÜCKEN →",
          "note": "Charm-Setup bei überextended Orianna für kurzen Flash-Trade."
        },
        {
          "lane": "BOT",
          "gank_priority": "HOCH",
          "lane_pressure": "WIR DRÜCKEN →",
          "note": "Jeden Wave-Bounce für Dive oder Drake-Prio nutzen."
        }
      ],
      "jungle_matchup": {
        "enemy_jungler": "Lillia",
        "early_duel_verdict": "MEIDEN",
        "scuttle_badge": "NUR MIT PRIO",
        "enemy_likely_start": "Raptors- oder Topside-Start mit Full-Clear Richtung Bot.",
        "scuttle_plan": "3:30-Krabbe nur mit Ahri-Prio contesten, sonst direkt Cross-Map.",
        "enemy_plan": "Lillia sucht schnellen Full-Clear auf Level 4 und weicht Skirmishes aus.",
        "counterplay": "Am Bot-Scuttle Q-E-Burst erzwingen bevor sie Passive-Speed aufbaut."
      },
      "champion_stance": {
        "stance_badge": "AGGRESSIV",
        "recommended_build_name": "Build 1: Dusk & Dawn Carry",
        "recommended_rune_page": "Lethal Tempo (Jack Of All Trades)",
        "power_spike_window": "Ab Dusk & Dawn + Navori Flickerblade massiver 1v1- und W-Reset-Spike.",
        "weak_until_note": "Bis Sheen / Mercs vorsichtig gegen Lillia-Q-Kiting und Orianna-Poke.",
        "key_components": [
          "Sheen (früher 1v1-Burst)",
          "Early Mercs (Lillia/Lulu CC)",
          "Navori Flickerblade (W-Resets)"
        ]
      },
      "red_flag": "Niemals ohne Flash-Q durch Lillia-Q-Stacks kiten lassen oder vor Draven-Wave-Bounce in Lulu-Polymorph diven."
    }
    """;

    [Fact]
    public void ParseBriefingJson_ValidPayload_DeserializesAllSections()
    {
        var briefing = GeminiCoachClient.ParseBriefingJson(SampleBriefingJson);

        Assert.Equal("EARLY DRUCK", briefing.GameClock.TempoBadge);
        Assert.Contains("Draven", briefing.GameClock.OurPowerWindow);
        Assert.Contains("Jinx", briefing.GameClock.EnemyPowerWindow);
        Assert.Contains("Voidgrubs", briefing.GameClock.ObjectivePriority);
        Assert.Equal("TOP → BOT", briefing.Pathing.DirectionBadge);
        Assert.Equal("BOT → TOP", briefing.Pathing.EnemyDirectionBadge);
        Assert.Contains("Bot-Start", briefing.Pathing.EnemyStartAndPath);
        Assert.Contains("Countergank", briefing.Pathing.EnemyGankTarget);
        Assert.Equal("1v1: MEIDEN", briefing.JungleMatchup.DuelHeaderBadge);
        Assert.Equal("KRABBE: NUR MIT PRIO", briefing.JungleMatchup.ScuttleHeaderBadge);
        Assert.Equal(3, briefing.LaneTriage.Count);
        Assert.Equal("BOT", briefing.LaneTriage[2].Lane);
        Assert.Equal("HOCH", briefing.LaneTriage[2].GankPriority);
        Assert.Equal("GANK: HOCH", briefing.LaneTriage[2].GankPriorityLabel);
        Assert.Equal("WIR DRÜCKEN →", briefing.LaneTriage[2].LanePressure);
        Assert.Equal("WEAKSIDE", briefing.LaneTriage[0].GankPriorityLabel);
        Assert.Equal("Lillia", briefing.JungleMatchup.EnemyJungler);
        Assert.Equal("MEIDEN", briefing.JungleMatchup.EarlyDuelVerdict);
        Assert.Equal("NUR MIT PRIO", briefing.JungleMatchup.ScuttleBadge);
        Assert.Contains("Topside-Start", briefing.JungleMatchup.EnemyLikelyStart);
        Assert.Contains("3:30-Krabbe", briefing.JungleMatchup.ScuttlePlan);
        Assert.Equal("AGGRESSIV", briefing.ChampionStance.StanceBadge);
        Assert.Equal("Build 1: Dusk & Dawn Carry", briefing.ChampionStance.RecommendedBuildName);
        Assert.Equal("Lethal Tempo (Jack Of All Trades)", briefing.ChampionStance.RecommendedRunePage);
        Assert.Contains("Navori Flickerblade", briefing.ChampionStance.PowerSpikeWindow);
        Assert.Contains("Mercs", briefing.ChampionStance.WeakUntilNote);
        Assert.Equal(3, briefing.ChampionStance.KeyComponents.Count);
        Assert.Contains("Polymorph", briefing.RedFlag);
    }

    [Fact]
    public void ParseGeminiResponse_CandidateEnvelopeWithMarkdownFence_ParsesSuccessfully()
    {
        var wrappedText = $"```json\n{SampleBriefingJson}\n```";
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

        Assert.Equal("TOP → BOT", briefing.Pathing.DirectionBadge);
        Assert.Equal("Lillia", briefing.JungleMatchup.EnemyJungler);
    }

    [Fact]
    public async Task GenerateBriefingAsync_WithoutApiKey_ReturnsOfflineFallback()
    {
        var originalEnv = Environment.GetEnvironmentVariable(AppSettings.GeminiApiKeyEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(AppSettings.GeminiApiKeyEnvVar, null);

            var handler = new StubHandler(_ => throw new InvalidOperationException("HTTP should not be called without key"));
            using var httpClient = new HttpClient(handler);
            var settings = new AppSettings();
            var client = new GeminiCoachClient(httpClient, new ConfigLoader(), NullLogger<GeminiCoachClient>.Instance, settings);

            var result = await client.GenerateBriefingAsync(CreateMinimalContext(), "fp123");

            Assert.True(result.IsOfflineFallback);
            Assert.NotNull(result.Briefing);
            Assert.Equal("Lillia", result.Briefing.JungleMatchup.EnemyJungler);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AppSettings.GeminiApiKeyEnvVar, originalEnv);
        }
    }

    [Fact]
    public async Task GenerateBriefingAsync_WhenApiReturnsHttp500_ReturnsOfflineFallback()
    {
        var handler = new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent("""{"error":"boom"}""", Encoding.UTF8, "application/json")
        }));

        using var httpClient = new HttpClient(handler);
        var settings = new AppSettings
        {
            Gemini = new GeminiSettings { ApiKey = "test-key", TimeoutMs = 3000 }
        };
        var client = new GeminiCoachClient(httpClient, new ConfigLoader(), NullLogger<GeminiCoachClient>.Instance, settings);

        var result = await client.GenerateBriefingAsync(CreateMinimalContext(), "fp500");

        Assert.True(result.IsOfflineFallback);
        Assert.Contains("500", result.FallbackReason);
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
            Gemini = new GeminiSettings { ApiKey = "test-key", TimeoutMs = 8000 }
        };
        var client = new GeminiCoachClient(httpClient, new ConfigLoader(), NullLogger<GeminiCoachClient>.Instance, settings);

        using var dodgeCts = new CancellationTokenSource();
        dodgeCts.CancelAfter(50);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.GenerateBriefingAsync(CreateMinimalContext(), "fpDodge", dodgeCts.Token));
    }

    [Fact]
    public async Task GenerateBriefingAsync_WhenApiSucceeds_ReturnsLiveBriefing()
    {
        var envelope = JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new
                {
                    content = new
                    {
                        parts = new[] { new { text = SampleBriefingJson } }
                    }
                }
            }
        });

        string? capturedKey = null;
        string? capturedBody = null;
        var handler = new StubHandler(async (req, ct) =>
        {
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
            Gemini = new GeminiSettings { ApiKey = "live-test-key", TimeoutMs = 5000 }
        };
        var client = new GeminiCoachClient(httpClient, new ConfigLoader(), NullLogger<GeminiCoachClient>.Instance, settings);

        var result = await client.GenerateBriefingAsync(CreateMinimalContext(), "fpLive");

        Assert.False(result.IsOfflineFallback);
        Assert.Equal("live-test-key", capturedKey);
        Assert.NotNull(capturedBody);
        Assert.Contains("\"thinkingConfig\"", capturedBody);
        Assert.Contains("\"thinkingBudget\":0", capturedBody);
        Assert.Equal("Lillia", result.Briefing.JungleMatchup.EnemyJungler);
        Assert.Equal("TOP → BOT", result.Briefing.Pathing.DirectionBadge);
    }

    [Fact]
    public async Task GenerateBriefingAsync_OffRoleSupport_UsesOffRolePromptAndParsesLaneFocus()
    {
        const string offRoleJson = """
        {
          "game_clock": {
            "tempo_badge": "AUSGEGLICHEN",
            "summary": "Mit Thresh Jinx sicher durch Draven/Leona bringen und Flay fuer Leona-E halten.",
            "our_power_window": "Jinx ab 2 Items & Teamfights mit Ornn",
            "enemy_power_window": "Draven/Leona Level 2-6 Snowball-Fenster",
            "objective_priority": "Drake nur mit Mid-/Bot-Prio und Vision"
          },
          "lane_focus": {
            "lane_verdict": "SICHER SPIELEN",
            "gank_danger": "GANK-GEFAHR HOCH",
            "early_plan": "Level 1 nicht pushen lassen, Flay fuer Leona-E bereit halten.",
            "trading_pattern": "Nur kurze E-AA-Trades wenn Leona Q oder E verfehlt.",
            "enemy_threat": "Leona E-Q-Ignite + Draven-Aexte toeten auf Level 2 sofort.",
            "jungle_note": "Zac springt ab 3:15 ueber Tri-Bush oder River – tief warden.",
            "teamplay_note": "Lantern fuer Jinx bei Zac-Gank; Roams erst nach Bot-Reset.",
            "watch_points": [
              "Flay (E) unterbricht Leona-E im Flug",
              "Lantern-Position immer leicht hinter Jinx",
              "Tri-Bush vor 3:00 gegen Zac warden"
            ]
          },
          "champion_stance": {
            "stance_badge": "DEFENSIV",
            "recommended_build_name": "Peel-Tank: Locket -> Knight's Vow",
            "recommended_rune_page": "Aftershock (Resolve / Inspiration)",
            "power_spike_window": "Ab Locket + Mercs starker Peel gegen Leona/Zac-Engage.",
            "weak_until_note": "Bis Level 6 fragil gegen Draven-All-ins ohne Aftershock.",
            "key_components": [
              "World Atlas (Quest schnell fertig)",
              "Early Mercs (Leona/Zac CC)",
              "Locket (Draven-Burst abfangen)"
            ]
          },
          "red_flag": "Niemals Flay offensiv verschwenden solange Leona E bereit hat."
        }
        """;

        string? capturedBody = null;
        var envelope = JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new { content = new { parts = new[] { new { text = offRoleJson } } } }
            }
        });

        var handler = new StubHandler(async (req, ct) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(envelope, Encoding.UTF8, "application/json")
            };
        });

        var settings = new AppSettings
        {
            Gemini = new GeminiSettings { ApiKey = "live-test-key", Model = "gemini-2.5-flash" }
        };
        var client = new GeminiCoachClient(
            new HttpClient(handler),
            new ConfigLoader(),
            NullLogger<GeminiCoachClient>.Instance,
            settings);

        var context = CreateMinimalContext();
        context.MyRole = "SUPPORT";
        context.MainRole = "JUNGLE";
        context.IsOffRole = true;
        context.MyChampion = "Thresh";

        var result = await client.GenerateBriefingAsync(context, "fp-offrole-1");

        Assert.False(result.IsOfflineFallback);
        Assert.True(result.Briefing.IsOffRole);
        Assert.Equal("SUPPORT", result.Briefing.MyRole);
        Assert.NotNull(capturedBody);
        Assert.Contains("lane_focus", capturedBody);
        Assert.Contains("Off-Role", capturedBody);
        Assert.Equal("SICHER SPIELEN", result.Briefing.LaneFocus.LaneVerdict);
        Assert.Equal("GANK-GEFAHR HOCH", result.Briefing.LaneFocus.GankDanger);
        Assert.Equal(3, result.Briefing.LaneFocus.WatchPoints.Count);
        Assert.Contains("Flay", result.Briefing.RedFlag);
    }

    private static DraftContextPayload CreateMinimalContext()
    {
        return new DraftContextPayload
        {
            Patch = "26.1.1",
            Region = "euw",
            MyRole = "JUNGLE",
            MyChampion = "Volibear",
            Allies =
            [
                new DraftPlayerEntry { Role = "JUNGLE", Champion = "Volibear", Summoners = ["Flash", "Smite"], IsLocalPlayer = true }
            ],
            Enemies =
            [
                new DraftPlayerEntry { Role = "JUNGLE", RoleConfidence = "estimated", Champion = "Lillia", Summoners = ["Flash", "Smite"] }
            ],
            ComputedFlags = new ComputedDraftFlags
            {
                AllyDamageProfile = "mixed_balanced",
                EnemyDamageProfile = "ap_heavy",
                AntiHealPriority = "low",
                EnemyHardCcCount = 1,
                TenacityValue = "low"
            }
        };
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
}
