using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RiftBrief.Core.Config;
using RiftBrief.Core.Engine;
using RiftBrief.Core.Knowledge;
using RiftBrief.Core.Models;
using RiftBrief.Core.PreScoring;

namespace RiftBrief.Core.Ai;

public sealed class GeminiCoachClient : IBriefingCoachClient
{
    private const string EndpointTemplate = "https://generativelanguage.googleapis.com/v1beta/models/{0}:generateContent";
    private const int MaxOutputTokens = 1500;
    private const int Retry503DelayMs = 300;
    private const int MinRetryHeadroomMs = 200;

    private static readonly string[] RequiredLanes = ["TOP", "MID", "BOT"];
    private static readonly HashSet<string> ValidDirections = new(StringComparer.OrdinalIgnoreCase)
    {
        "TOP -> BOT", "BOT -> TOP"
    };
    private static readonly HashSet<string> ValidEnemyDirections = new(StringComparer.OrdinalIgnoreCase)
    {
        "TOP -> BOT", "BOT -> TOP", "FLEX"
    };
    private static readonly HashSet<string> ValidModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "MIRROR_COUNTER_GANK", "VOLATILE_LANE_SNOWBALL", "INVADE", "CROSS_MAP_DRAGON"
    };
    private static readonly HashSet<string> ValidScuttleVerdicts = new(StringComparer.OrdinalIgnoreCase)
    {
        "CONTEST", "PRIO_DEPENDENT", "AVOID_CROSSMAP", "CROSS_MAP_FREE"
    };
    private static readonly HashSet<string> ValidPriorities = new(StringComparer.OrdinalIgnoreCase)
    {
        "ALLY_PRIO", "EVEN", "ENEMY_PRIO"
    };
    private static readonly HashSet<string> ValidChecklistSources = new(StringComparer.OrdinalIgnoreCase)
    {
        "PLAYBOOK", "OTP_PROFILE", "DOSSIER"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly ConfigLoader _configLoader;
    private readonly ILogger<GeminiCoachClient> _logger;
    private readonly IKnowledgeProvider? _knowledgeProvider;
    private readonly AppSettings? _overrideSettings;
    private readonly Func<string, string?>? _getEnvironmentVariable;

    public GeminiCoachClient(
        HttpClient httpClient,
        ConfigLoader configLoader,
        ILogger<GeminiCoachClient> logger,
        IKnowledgeProvider? knowledgeProvider = null,
        AppSettings? overrideSettings = null,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _configLoader = configLoader ?? throw new ArgumentNullException(nameof(configLoader));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _knowledgeProvider = knowledgeProvider;
        _overrideSettings = overrideSettings;
        _getEnvironmentVariable = getEnvironmentVariable;
    }

    public async Task<BriefingResult> GenerateBriefingAsync(
        MatchDossier dossier,
        string draftFingerprint,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dossier);

        var sw = Stopwatch.StartNew();
        var knowledge = _knowledgeProvider?.GetSnapshot();
        var settings = _overrideSettings ?? _configLoader.LoadAppSettings();
        var apiKey = settings.ResolveGeminiApiKey(_getEnvironmentVariable);

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _logger.LogInformation("No Gemini API key configured; returning deterministic Dossier Degraded-Mode summary.");
            return CreateFallbackResult(
                dossier,
                knowledge,
                draftFingerprint,
                sw.ElapsedMilliseconds,
                $"Kein Gemini API-Key gesetzt ({AppSettings.GeminiApiKeyEnvVar} / appsettings.local.json)");
        }

        var timeoutMs = settings.Gemini.TimeoutMs > 0
            ? settings.Gemini.TimeoutMs
            : GeminiSettings.DefaultTimeoutMs;
        var model = string.IsNullOrWhiteSpace(settings.Gemini.Model)
            ? GeminiSettings.DefaultModel
            : settings.Gemini.Model.Trim();
        var url = string.Format(EndpointTemplate, Uri.EscapeDataString(model));

        var generationConfig = new Dictionary<string, object>
        {
            ["temperature"] = settings.Gemini.Temperature,
            ["maxOutputTokens"] = MaxOutputTokens,
            ["responseMimeType"] = "application/json",
            ["responseSchema"] = CoachPromptTemplates.GetResponseSchema()
        };

        var requestBody = new
        {
            systemInstruction = new
            {
                parts = new[] { new { text = CoachPromptTemplates.GetSystemPrompt() } }
            },
            contents = new[]
            {
                new
                {
                    role = "user",
                    parts = new[] { new { text = CoachPromptTemplates.BuildUserPrompt(dossier, knowledge) } }
                }
            },
            generationConfig
        };

        var payloadJson = JsonSerializer.Serialize(requestBody);

        using var timeoutCts = new CancellationTokenSource(timeoutMs);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

        try
        {
            HttpStatusCode lastStatusCode = 0;
            bool isSuccessStatusCode = false;
            string responseBody = string.Empty;

            for (var attempt = 0; attempt < 2; attempt++)
            {
                bool shouldRetry503 = false;

                using (var request = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    request.Headers.Add("x-goog-api-key", apiKey);
                    request.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");

                    using var response = await _httpClient.SendAsync(request, linkedCts.Token).ConfigureAwait(false);
                    lastStatusCode = response.StatusCode;
                    isSuccessStatusCode = response.IsSuccessStatusCode;
                    responseBody = await response.Content.ReadAsStringAsync(linkedCts.Token).ConfigureAwait(false);

                    if (lastStatusCode == HttpStatusCode.ServiceUnavailable && attempt == 0)
                    {
                        var remainingMs = timeoutMs - sw.ElapsedMilliseconds;
                        if (remainingMs > Retry503DelayMs + MinRetryHeadroomMs)
                        {
                            _logger.LogWarning(
                                "Gemini API returned transient HTTP 503; retrying once after {DelayMs} ms (remaining budget: {RemainingMs} ms).",
                                Retry503DelayMs,
                                remainingMs);
                            shouldRetry503 = true;
                        }
                    }
                }

                if (shouldRetry503)
                {
                    await Task.Delay(Retry503DelayMs, linkedCts.Token).ConfigureAwait(false);
                    continue;
                }

                break;
            }

            if (!isSuccessStatusCode)
            {
                var statusCode = (int)lastStatusCode;
                _logger.LogWarning(
                    "Gemini API returned HTTP {StatusCode}; switching to Dossier Degraded-Mode: {Body}",
                    statusCode,
                    Truncate(responseBody, 240));

                var reason = lastStatusCode == HttpStatusCode.TooManyRequests
                    ? "Rate-Limit erreicht (HTTP 429)"
                    : $"Gemini HTTP {statusCode}";

                return CreateFallbackResult(
                    dossier,
                    knowledge,
                    draftFingerprint,
                    sw.ElapsedMilliseconds,
                    reason);
            }

            var briefing = ParseGeminiResponse(responseBody);
            ApplyDossierGrounding(briefing, dossier, knowledge);
            sw.Stop();

            return new BriefingResult
            {
                Briefing = briefing,
                IsOfflineFallback = false,
                LatencyMs = sw.ElapsedMilliseconds,
                Patch = dossier.Patch,
                MyChampion = dossier.MyChampion,
                DraftFingerprint = draftFingerprint,
                GeneratedAtUtc = DateTimeOffset.UtcNow
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Match dodge or app shutdown cancelled this synthesis intentionally.
            throw;
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Gemini request timed out after {TimeoutMs} ms; returning Dossier Degraded-Mode.", timeoutMs);
            return CreateFallbackResult(
                dossier,
                knowledge,
                draftFingerprint,
                sw.ElapsedMilliseconds,
                $"Timeout > {timeoutMs} ms");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Gemini network error (offline/unreachable); returning Dossier Degraded-Mode.");
            return CreateFallbackResult(
                dossier,
                knowledge,
                draftFingerprint,
                sw.ElapsedMilliseconds,
                "Offline / Netzwerkfehler");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Gemini synthesis failed; returning Dossier Degraded-Mode.");
            return CreateFallbackResult(
                dossier,
                knowledge,
                draftFingerprint,
                sw.ElapsedMilliseconds,
                $"Synthese-Fehler ({ex.GetType().Name})");
        }
    }

    public static PreGameBriefing ParseGeminiResponse(string envelopeJson)
    {
        if (string.IsNullOrWhiteSpace(envelopeJson))
        {
            throw new InvalidDataException("Gemini response body was empty.");
        }

        using var doc = JsonDocument.Parse(envelopeJson);
        if (!doc.RootElement.TryGetProperty("candidates", out var candidates) ||
            candidates.ValueKind != JsonValueKind.Array ||
            candidates.GetArrayLength() == 0)
        {
            throw new InvalidDataException("Gemini response contained no candidates.");
        }

        var firstCandidate = candidates[0];
        var finishReason = firstCandidate.TryGetProperty("finishReason", out var finishReasonProp) &&
                           finishReasonProp.ValueKind == JsonValueKind.String
            ? finishReasonProp.GetString()
            : null;

        if (!firstCandidate.TryGetProperty("content", out var content) ||
            !content.TryGetProperty("parts", out var parts) ||
            parts.ValueKind != JsonValueKind.Array ||
            parts.GetArrayLength() == 0)
        {
            throw new InvalidDataException($"Gemini candidate contained no content parts (finishReason={finishReason ?? "unknown"}).");
        }

        var text = parts[0].TryGetProperty("text", out var textProp)
            ? textProp.GetString()
            : null;

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidDataException($"Gemini response text part was empty (finishReason={finishReason ?? "unknown"}).");
        }

        try
        {
            return ParseBriefingJson(text);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            throw new InvalidDataException(
                $"Failed to parse Gemini briefing JSON (finishReason={finishReason ?? "unknown"}): {ex.Message}",
                ex);
        }
    }

    public static PreGameBriefing ParseBriefingJson(string briefingJson)
    {
        if (string.IsNullOrWhiteSpace(briefingJson))
        {
            throw new InvalidDataException("Briefing JSON was empty.");
        }

        var cleaned = StripMarkdownFences(briefingJson);
        var briefing = JsonSerializer.Deserialize<PreGameBriefing>(cleaned, JsonOptions)
            ?? throw new InvalidDataException("Deserialized PreGameBriefing was null.");

        ValidateAndNormalizeBriefing(briefing);
        return briefing;
    }

    private static void ValidateAndNormalizeBriefing(PreGameBriefing briefing)
    {
        if (briefing.OwnPathing is null)
        {
            throw new InvalidDataException("Missing own_pathing block.");
        }

        if (briefing.EnemyPathing is null)
        {
            throw new InvalidDataException("Missing enemy_pathing block.");
        }

        if (briefing.StrategicMode is null)
        {
            throw new InvalidDataException("Missing strategic_mode block.");
        }

        if (briefing.LaneMatrix is null || briefing.LaneMatrix.Count == 0)
        {
            throw new InvalidDataException("Missing lane_matrix block.");
        }

        if (briefing.PreGameChecklist is null || briefing.PreGameChecklist.Count is < 2 or > 3)
        {
            throw new InvalidDataException("pre_game_checklist must contain 2 to 3 triggers.");
        }

        // Block 1: Own Pathing (enforce logical consistency between target_lane and pathing direction)
        briefing.OwnPathing.Direction = NormalizeOwnDirection(briefing.OwnPathing.Direction);
        briefing.OwnPathing.TargetLane = FallbackBriefingBuilder.NormalizeLane(briefing.OwnPathing.TargetLane);
        briefing.OwnPathing.Direction = AlignDirectionWithTargetLane(
            briefing.OwnPathing.Direction,
            briefing.OwnPathing.TargetLane);
        RequireNonEmpty(briefing.OwnPathing.StartRecommendation, "own_pathing.start_recommendation");
        RequireNonEmpty(briefing.OwnPathing.Rationale, "own_pathing.rationale");

        // Block 2: Enemy Pathing
        briefing.EnemyPathing.ExpectedDirection = NormalizeEnemyDirection(briefing.EnemyPathing.ExpectedDirection);
        briefing.EnemyPathing.ScuttleVerdict = NormalizeEnum(
            briefing.EnemyPathing.ScuttleVerdict,
            ValidScuttleVerdicts,
            "enemy_pathing.scuttle_verdict");
        RequireNonEmpty(briefing.EnemyPathing.EnemyJungler, "enemy_pathing.enemy_jungler");
        RequireNonEmpty(briefing.EnemyPathing.StartAndClearPattern, "enemy_pathing.start_and_clear_pattern");
        RequireNonEmpty(briefing.EnemyPathing.Scuttle255Timing, "enemy_pathing.scuttle_255_timing");

        // Block 3: Strategic Mode
        briefing.StrategicMode.Mode = NormalizeEnum(
            briefing.StrategicMode.Mode,
            ValidModes,
            "strategic_mode.mode");
        RequireNonEmpty(briefing.StrategicMode.Reasoning, "strategic_mode.reasoning");
        RequireNonEmpty(briefing.StrategicMode.PowerWindowNote, "strategic_mode.power_window_note");

        // Block 4: Lane Matrix (must contain TOP, MID, BOT)
        var byLane = new Dictionary<string, LaneMatrixItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in briefing.LaneMatrix)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Lane))
            {
                throw new InvalidDataException("lane_matrix contained an item with empty lane.");
            }

            var laneKey = item.Lane.Trim().ToUpperInvariant();
            if (!RequiredLanes.Contains(laneKey, StringComparer.Ordinal))
            {
                throw new InvalidDataException($"Unexpected lane '{item.Lane}' in lane_matrix.");
            }

            item.Lane = laneKey;
            item.EarlyPriority = NormalizeEnum(item.EarlyPriority, ValidPriorities, $"lane_matrix[{laneKey}].early_priority");
            RequireNonEmpty(item.KillDivePotential, $"lane_matrix[{laneKey}].kill_dive_potential");
            RequireNonEmpty(item.BiggestRisk, $"lane_matrix[{laneKey}].biggest_risk");
            byLane[laneKey] = item;
        }

        if (byLane.Count != RequiredLanes.Length)
        {
            throw new InvalidDataException("lane_matrix must cover TOP, MID, and BOT.");
        }

        briefing.LaneMatrix = RequiredLanes.Select(l => byLane[l]).ToList();

        // Block 5: Pre-Game Checklist (2–3 items)
        foreach (var triggerItem in briefing.PreGameChecklist)
        {
            if (triggerItem is null)
            {
                throw new InvalidDataException("pre_game_checklist contained a null item.");
            }

            triggerItem.Source = NormalizeEnum(triggerItem.Source, ValidChecklistSources, "pre_game_checklist.source");
            RequireNonEmpty(triggerItem.Trigger, "pre_game_checklist.trigger");
        }
    }

    internal static void ApplyDossierGrounding(
        PreGameBriefing briefing,
        MatchDossier dossier,
        KnowledgeSnapshot? knowledge)
    {
        briefing.IsOffRole = dossier.IsOffRole;
        briefing.MyRole = string.IsNullOrWhiteSpace(dossier.MyRole) ? "JUNGLE" : dossier.MyRole;
        briefing.IsDegradedMode = false;
        briefing.OwnPathing.MyChampionName = dossier.MyChampion;
        briefing.OwnPathing.TargetLane = FallbackBriefingBuilder.NormalizeLane(briefing.OwnPathing.TargetLane);
        briefing.OwnPathing.Direction = AlignDirectionWithTargetLane(
            briefing.OwnPathing.Direction,
            briefing.OwnPathing.TargetLane);

        if (!string.IsNullOrWhiteSpace(dossier.Jungle.EnemyChampion) &&
            !string.Equals(dossier.Jungle.EnemyChampion, "Unknown", StringComparison.OrdinalIgnoreCase))
        {
            briefing.EnemyPathing.EnemyJungler = dossier.Jungle.EnemyChampion;
        }

        var ownEndSide = ResolveEndSideFromDirection(briefing.OwnPathing.Direction);
        briefing.EnemyPathing.OwnScuttleSide = ownEndSide;

        // Hard grounding invariant: the enemy pathing direction always comes from the Dossier, never from the LLM.
        var pathing = MatchPreScorer.ComputeScuttlePathing(
            dossier.Jungle.PrimaryTargetLane,
            dossier.Jungle.EnemyClearPattern,
            dossier.Lanes);
        var enemyEndSide = pathing.EnemyEndSide;
        var llmScuttleVerdict = briefing.EnemyPathing.ScuttleVerdict;
        var directionCorrected = !string.Equals(
            briefing.EnemyPathing.ExpectedDirection,
            pathing.EnemyDirection,
            StringComparison.Ordinal);
        if (directionCorrected)
        {
            briefing.EnemyPathing.ExpectedDirection = pathing.EnemyDirection;
            briefing.EnemyPathing.StartAndClearPattern =
                FallbackBriefingBuilder.BuildEnemyStartAndClearPattern(dossier, pathing.EnemyDirection);
        }

        // Hard grounding invariant: opposite pathing ends at 2:55 are always Cross-Map (never a direct Scuttle contest).
        if (ownEndSide != "FLEX" && enemyEndSide != "FLEX" && !string.Equals(ownEndSide, enemyEndSide, StringComparison.Ordinal))
        {
            briefing.EnemyPathing.ScuttleVerdict = "CROSS_MAP_FREE";
        }
        else if (string.Equals(briefing.EnemyPathing.ScuttleVerdict, "CROSS_MAP_FREE", StringComparison.OrdinalIgnoreCase) &&
                 (string.Equals(ownEndSide, enemyEndSide, StringComparison.Ordinal) || enemyEndSide == "FLEX"))
        {
            briefing.EnemyPathing.ScuttleVerdict = "PRIO_DEPENDENT";
        }

        // LLM timing text was written for the uncorrected direction/verdict and may contradict the badge.
        if (directionCorrected ||
            !string.Equals(llmScuttleVerdict, briefing.EnemyPathing.ScuttleVerdict, StringComparison.Ordinal))
        {
            briefing.EnemyPathing.Scuttle255Timing = FallbackBriefingBuilder.BuildScuttleTiming(
                dossier,
                briefing.EnemyPathing.ScuttleVerdict,
                ownEndSide,
                enemyEndSide);
        }

        foreach (var item in briefing.LaneMatrix)
        {
            item.IsTargetLane = string.Equals(item.Lane, briefing.OwnPathing.TargetLane, StringComparison.OrdinalIgnoreCase);

            if (dossier.Lanes.TryGetValue(item.Lane, out var dossierLane))
            {
                // Hard grounding invariant: early lane priority must never contradict the deterministic Dossier verdict.
                item.EarlyPriority = FallbackBriefingBuilder.NormalizePriorityVerdict(dossierLane.EarlyLvl1To3.Verdict);
                item.MatchupChampionsLabel = FallbackBriefingBuilder.FormatMatchupLabel(dossierLane);
                item.VolatilityBadge = $"GANK {dossierLane.GankabilityScore} · VOL {dossierLane.Volatility}";
                item.GankabilityScore = dossierLane.GankabilityScore;
                item.EnemyEscapeMobility = dossierLane.EnemyEscapeMobility;
            }
        }

        var hasPlaybook = dossier.Knowledge.HasPlaybook || !string.IsNullOrWhiteSpace(knowledge?.PlaybookMarkdown);
        var hasOtp = dossier.Knowledge.HasOtpChampionSection ||
                     HasMatchingOtpChampionSection(knowledge, dossier.MyChampion);
        foreach (var item in briefing.PreGameChecklist)
        {
            if (string.Equals(item.Source, "PLAYBOOK", StringComparison.OrdinalIgnoreCase) && !hasPlaybook)
            {
                item.Source = "DOSSIER";
            }
            else if (string.Equals(item.Source, "OTP_PROFILE", StringComparison.OrdinalIgnoreCase) && !hasOtp)
            {
                item.Source = hasPlaybook ? "PLAYBOOK" : "DOSSIER";
            }
        }
    }

    private static string AlignDirectionWithTargetLane(string normalizedDirection, string normalizedTargetLane) =>
        normalizedTargetLane switch
        {
            "TOP" => "BOT -> TOP",
            "BOT" => "TOP -> BOT",
            _ => normalizedDirection
        };

    private static string ResolveEndSideFromDirection(string? direction) =>
        (direction ?? string.Empty).Trim().ToUpperInvariant().Replace("→", "->", StringComparison.Ordinal) switch
        {
            "BOT -> TOP" or "BOT->TOP" => "TOP",
            "TOP -> BOT" or "TOP->BOT" => "BOT",
            _ => "FLEX"
        };

    private static bool HasMatchingOtpChampionSection(KnowledgeSnapshot? knowledge, string? myChampion)
    {
        if (knowledge is not { IsLoaded: true } ||
            knowledge.OtpChampionSections.Count == 0 ||
            string.IsNullOrWhiteSpace(myChampion))
        {
            return false;
        }

        var trimmed = myChampion.Trim();
        if (knowledge.OtpChampionSections.ContainsKey(trimmed))
        {
            return true;
        }

        var normalizedQuery = NormalizeAlphanumeric(trimmed);
        return knowledge.OtpChampionSections.Keys.Any(
            key => string.Equals(NormalizeAlphanumeric(key), normalizedQuery, StringComparison.Ordinal));
    }

    private static string NormalizeAlphanumeric(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return sb.ToString();
    }

    private static string NormalizeOwnDirection(string? raw)
    {
        var normalized = (raw ?? string.Empty).Trim().ToUpperInvariant().Replace("→", "->", StringComparison.Ordinal);
        if (normalized == "TOP->BOT") normalized = "TOP -> BOT";
        if (normalized == "BOT->TOP") normalized = "BOT -> TOP";
        if (!ValidDirections.Contains(normalized))
        {
            throw new InvalidDataException($"Invalid own_pathing.direction '{raw}'.");
        }

        return normalized;
    }

    private static string NormalizeEnemyDirection(string? raw)
    {
        var normalized = (raw ?? string.Empty).Trim().ToUpperInvariant().Replace("→", "->", StringComparison.Ordinal);
        if (normalized == "TOP->BOT") normalized = "TOP -> BOT";
        if (normalized == "BOT->TOP") normalized = "BOT -> TOP";
        if (!ValidEnemyDirections.Contains(normalized))
        {
            throw new InvalidDataException($"Invalid enemy_pathing.expected_direction '{raw}'.");
        }

        return normalized;
    }

    private static string NormalizeEnum(string? raw, HashSet<string> allowed, string fieldName)
    {
        var normalized = (raw ?? string.Empty).Trim().ToUpperInvariant();
        if (!allowed.Contains(normalized))
        {
            throw new InvalidDataException($"Invalid value '{raw}' for {fieldName}.");
        }

        return normalized;
    }

    private static void RequireNonEmpty(string? value, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidDataException($"Required field '{fieldName}' was empty.");
        }
    }

    private static string StripMarkdownFences(string text)
    {
        var trimmed = text.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var firstNewLine = trimmed.IndexOf('\n');
        if (firstNewLine < 0)
        {
            return trimmed;
        }

        var inner = trimmed[(firstNewLine + 1)..];
        var lastFence = inner.LastIndexOf("```", StringComparison.Ordinal);
        if (lastFence >= 0)
        {
            inner = inner[..lastFence];
        }

        return inner.Trim();
    }

    private static BriefingResult CreateFallbackResult(
        MatchDossier dossier,
        KnowledgeSnapshot? knowledge,
        string draftFingerprint,
        long latencyMs,
        string reason)
    {
        return new BriefingResult
        {
            Briefing = FallbackBriefingBuilder.BuildFromDossier(dossier, knowledge),
            IsOfflineFallback = true,
            FallbackReason = reason,
            LatencyMs = latencyMs,
            Patch = dossier.Patch,
            MyChampion = dossier.MyChampion,
            DraftFingerprint = draftFingerprint,
            GeneratedAtUtc = DateTimeOffset.UtcNow
        };
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];
}
