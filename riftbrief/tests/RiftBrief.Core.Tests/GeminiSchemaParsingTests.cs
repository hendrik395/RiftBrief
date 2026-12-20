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
        "summary": "Volibear und Draven müssen vor Jinx/Lulu-Midgame-Spike Tempo über Bot erzwingen.",
        "our_power_window": "Volibear Lv.3-9 + Draven/Nautilus Snowball",
        "enemy_power_window": "Jinx + Orianna + Lillia ab Midgame-Teamfights",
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
        var originalEnv = Environment.GetEnvironmentVariable(AppSettings.GeminiApiKeyEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(AppSettings.GeminiApiKeyEnvVar, null);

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
        finally
        {
            Environment.SetEnvironmentVariable(AppSettings.GeminiApiKeyEnvVar, originalEnv);
        }
    }

    [Fact]
    public async Task GenerateBriefingAsync_WhenSessionCancelledOnDodge_PropagatesOperationCanceled()
    {
        var originalEnv = Environment.GetEnvironmentVariable(AppSettings.GeminiApiKeyEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(AppSettings.GeminiApiKeyEnvVar, null);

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
        finally
        {
            Environment.SetEnvironmentVariable(AppSettings.GeminiApiKeyEnvVar, originalEnv);
        }
    }

    [Fact]
    public async Task GenerateBriefingAsync_WhenApiSucceeds_ReturnsLiveBriefing()
    {
        var originalEnv = Environment.GetEnvironmentVariable(AppSettings.GeminiApiKeyEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(AppSettings.GeminiApiKeyEnvVar, null);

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
            Assert.DoesNotContain("champion_stance", capturedBody);
            Assert.Equal("Lillia", result.Briefing.JungleMatchup.EnemyJungler);
            Assert.Equal("TOP → BOT", result.Briefing.Pathing.DirectionBadge);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AppSettings.GeminiApiKeyEnvVar, originalEnv);
        }
    }

    [Fact]
    public async Task GenerateBriefingAsync_CustomModelName_StillSetsThinkingBudgetZero()
    {
        var originalEnv = Environment.GetEnvironmentVariable(AppSettings.GeminiApiKeyEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(AppSettings.GeminiApiKeyEnvVar, null);

            var envelope = JsonSerializer.Serialize(new
            {
                candidates = new[]
                {
                    new { content = new { parts = new[] { new { text = SampleBriefingJson } } } }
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
                Gemini = new GeminiSettings { ApiKey = "live-test-key", Model = "gemini-2.5-pro" }
            };
            var client = new GeminiCoachClient(httpClient, new ConfigLoader(), NullLogger<GeminiCoachClient>.Instance, settings);

            var result = await client.GenerateBriefingAsync(CreateMinimalContext(), "fpPro");

            Assert.False(result.IsOfflineFallback);
            Assert.NotNull(capturedBody);
            Assert.Contains("\"thinkingConfig\"", capturedBody);
            Assert.Contains("\"thinkingBudget\":0", capturedBody);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AppSettings.GeminiApiKeyEnvVar, originalEnv);
        }
    }

    [Fact]
    public async Task GenerateBriefingAsync_OffRoleSupport_UsesUnifiedSchemaAndKeepsSilentOffRolePayloadFields()
    {
        var originalEnv = Environment.GetEnvironmentVariable(AppSettings.GeminiApiKeyEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(AppSettings.GeminiApiKeyEnvVar, null);

            string? capturedBody = null;
            var envelope = JsonSerializer.Serialize(new
            {
                candidates = new[]
                {
                    new { content = new { parts = new[] { new { text = SampleBriefingJson } } } }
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
            using var httpClient = new HttpClient(handler);
            var client = new GeminiCoachClient(
                httpClient,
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
            Assert.DoesNotContain("lane_focus", capturedBody);
            Assert.DoesNotContain("champion_stance", capturedBody);
            using var reqDoc = JsonDocument.Parse(capturedBody!);
            var userPromptText = reqDoc.RootElement
                .GetProperty("contents")[0]
                .GetProperty("parts")[0]
                .GetProperty("text")
                .GetString();
            Assert.NotNull(userPromptText);
            Assert.Contains("\"is_off_role\":true", userPromptText);
            Assert.Contains("\"main_role\":\"JUNGLE\"", userPromptText);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AppSettings.GeminiApiKeyEnvVar, originalEnv);
        }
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
