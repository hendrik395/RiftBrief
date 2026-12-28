using System.Text.Json.Serialization;

namespace RiftBrief.Core.Models;

/// <summary>
/// Phase 5 Loading-Screen Briefing covering the exact 5 tactical core blocks:
/// 1. Own Pathing Direction &amp; Start Recommendation
/// 2. Expected Enemy Pathing &amp; 2:55-Scuttle Timing
/// 3. Strategic Mode &amp; Reasoning
/// 4. Lane Matrix (Top / Mid / Bot: Early Priority, Kill/Dive Potential, Biggest Risk)
/// 5. Pre-Game Checklist (2–3 hard triggers grounded in /knowledge/)
/// </summary>
public sealed class PreGameBriefing
{
    [JsonPropertyName("own_pathing")]
    public OwnPathingSection OwnPathing { get; set; } = new();

    [JsonPropertyName("enemy_pathing")]
    public EnemyPathingSection EnemyPathing { get; set; } = new();

    [JsonPropertyName("strategic_mode")]
    public StrategicModeSection StrategicMode { get; set; } = new();

    [JsonPropertyName("lane_matrix")]
    public List<LaneMatrixItem> LaneMatrix { get; set; } = [];

    [JsonPropertyName("pre_game_checklist")]
    public List<ChecklistTriggerItem> PreGameChecklist { get; set; } = [];

    /// <summary>True when the local player is playing off-role in this match.</summary>
    [JsonIgnore]
    public bool IsOffRole { get; set; }

    /// <summary>Role played in this match (TOP / JUNGLE / MID / BOT / SUPPORT).</summary>
    [JsonIgnore]
    public string MyRole { get; set; } = "JUNGLE";

    /// <summary>True when rendered via deterministic Dossier fallback (Degraded Mode).</summary>
    [JsonIgnore]
    public bool IsDegradedMode { get; set; }
}

public sealed class OwnPathingSection
{
    /// <summary>"TOP -> BOT" | "BOT -> TOP"</summary>
    [JsonPropertyName("direction")]
    public string Direction { get; set; } = "TOP -> BOT";

    [JsonPropertyName("start_recommendation")]
    public string StartRecommendation { get; set; } = string.Empty;

    /// <summary>"TOP" | "MID" | "BOT"</summary>
    [JsonPropertyName("target_lane")]
    public string TargetLane { get; set; } = "BOT";

    [JsonPropertyName("rationale")]
    public string Rationale { get; set; } = string.Empty;

    [JsonIgnore]
    public string DirectionDisplay => FormatArrowDirection(Direction);

    [JsonIgnore]
    public string TargetLaneBadge => string.IsNullOrWhiteSpace(TargetLane)
        ? "ZIEL: BOT"
        : $"ZIEL: {TargetLane.Trim().ToUpperInvariant()}";

    [JsonIgnore]
    public string MyChampionName { get; set; } = string.Empty;

    [JsonIgnore]
    public string MyChampionIcon { get; set; } = string.Empty;

    internal static string FormatArrowDirection(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "TOP → BOT";
        }

        return raw.Trim().ToUpperInvariant() switch
        {
            "TOP -> BOT" or "TOP->BOT" or "TOP → BOT" => "TOP → BOT",
            "BOT -> TOP" or "BOT->TOP" or "BOT → TOP" => "BOT → TOP",
            "FLEX" or "FLEX / INVADE" => "FLEX",
            _ => raw.Trim().Replace("->", "→", StringComparison.Ordinal)
        };
    }
}

public sealed class EnemyPathingSection
{
    [JsonPropertyName("enemy_jungler")]
    public string EnemyJungler { get; set; } = string.Empty;

    /// <summary>"TOP -> BOT" | "BOT -> TOP" | "FLEX"</summary>
    [JsonPropertyName("expected_direction")]
    public string ExpectedDirection { get; set; } = "TOP -> BOT";

    [JsonPropertyName("start_and_clear_pattern")]
    public string StartAndClearPattern { get; set; } = string.Empty;

    [JsonPropertyName("scuttle_255_timing")]
    public string Scuttle255Timing { get; set; } = string.Empty;

    /// <summary>"CONTEST" | "PRIO_DEPENDENT" | "AVOID_CROSSMAP" | "CROSS_MAP_FREE"</summary>
    [JsonPropertyName("scuttle_verdict")]
    public string ScuttleVerdict { get; set; } = "PRIO_DEPENDENT";

    /// <summary>Own expected 2:55 Scuttle side ("TOP" | "BOT") used for Cross-Map badge rendering.</summary>
    [JsonIgnore]
    public string OwnScuttleSide { get; set; } = "BOT";

    [JsonIgnore]
    public string ExpectedDirectionDisplay => OwnPathingSection.FormatArrowDirection(ExpectedDirection);

    [JsonIgnore]
    public string ScuttleBadgeLabel => ScuttleVerdict.Trim().ToUpperInvariant() switch
    {
        "CROSS_MAP_FREE" => string.Equals(OwnScuttleSide, "TOP", StringComparison.OrdinalIgnoreCase)
            ? "CROSS-MAP · FREE TOP"
            : "CROSS-MAP · FREE BOT",
        "CONTEST" => "2:55 CONTESTEN",
        "AVOID_CROSSMAP" => "2:55 AVOID/TRADE",
        _ => "2:55 NUR MIT PRIO"
    };

    [JsonIgnore]
    public string EnemyJunglerIcon { get; set; } = string.Empty;
}

public sealed class StrategicModeSection
{
    /// <summary>"MIRROR_COUNTER_GANK" | "VOLATILE_LANE_SNOWBALL" | "INVADE" | "CROSS_MAP_DRAGON"</summary>
    [JsonPropertyName("mode")]
    public string Mode { get; set; } = "VOLATILE_LANE_SNOWBALL";

    [JsonPropertyName("reasoning")]
    public string Reasoning { get; set; } = string.Empty;

    [JsonPropertyName("power_window_note")]
    public string PowerWindowNote { get; set; } = string.Empty;

    [JsonIgnore]
    public string ModeBadgeLabel => Mode.Trim().ToUpperInvariant() switch
    {
        "MIRROR_COUNTER_GANK" => "MIRROR / COUNTER-GANK",
        "VOLATILE_LANE_SNOWBALL" => "VOLATILE-LANE-SNOWBALL",
        "INVADE" => "INVADE",
        "CROSS_MAP_DRAGON" => "CROSS-MAP / DRAGON",
        _ => Mode.Trim().ToUpperInvariant()
    };
}

public sealed class LaneMatrixItem
{
    /// <summary>"TOP" | "MID" | "BOT"</summary>
    [JsonPropertyName("lane")]
    public string Lane { get; set; } = string.Empty;

    /// <summary>"ALLY_PRIO" | "EVEN" | "ENEMY_PRIO"</summary>
    [JsonPropertyName("early_priority")]
    public string EarlyPriority { get; set; } = "EVEN";

    [JsonPropertyName("kill_dive_potential")]
    public string KillDivePotential { get; set; } = string.Empty;

    [JsonPropertyName("biggest_risk")]
    public string BiggestRisk { get; set; } = string.Empty;

    [JsonIgnore]
    public string EarlyPriorityLabel => EarlyPriority.Trim().ToUpperInvariant() switch
    {
        "ALLY_PRIO" => "◀ WIR",
        "ENEMY_PRIO" => "GEGNER ▶",
        _ => "EVEN"
    };

    [JsonIgnore]
    public bool IsTargetLane { get; set; }

    [JsonIgnore]
    public int GankabilityScore { get; set; } = 50;

    [JsonIgnore]
    public string EnemyEscapeMobility { get; set; } = "MEDIUM";

    [JsonIgnore]
    public string EscapePipsText => (EnemyEscapeMobility ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "HIGH" => "●●●",
        "LOW" => "●○○",
        _ => "●●○"
    };

    [JsonIgnore]
    public string EscapeMobilityLabel => (EnemyEscapeMobility ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "HIGH" => "Hoch",
        "LOW" => "Niedrig",
        _ => "Mittel"
    };

    [JsonIgnore]
    public string BiggestRiskDisplay
    {
        get
        {
            var trimmed = (BiggestRisk ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return string.Empty;
            }

            return trimmed.StartsWith('⚠') ? trimmed : $"⚠ {trimmed}";
        }
    }

    [JsonIgnore]
    public List<string> AllyIcons { get; set; } = [];

    [JsonIgnore]
    public List<string> EnemyIcons { get; set; } = [];

    [JsonIgnore]
    public string MatchupChampionsLabel { get; set; } = string.Empty;

    [JsonIgnore]
    public string VolatilityBadge { get; set; } = string.Empty;
}

public sealed class ChecklistTriggerItem
{
    /// <summary>"PLAYBOOK" | "OTP_PROFILE" | "DOSSIER"</summary>
    [JsonPropertyName("source")]
    public string Source { get; set; } = "PLAYBOOK";

    [JsonPropertyName("trigger")]
    public string Trigger { get; set; } = string.Empty;

    [JsonIgnore]
    public string SourceBadgeLabel => Source.Trim().ToUpperInvariant() switch
    {
        "OTP_PROFILE" or "OTP" => "OTP",
        "PLAYBOOK" => "PLAYBOOK",
        _ => "DOSSIER"
    };
}

public sealed class BriefingResult
{
    public required PreGameBriefing Briefing { get; init; }
    public bool IsOfflineFallback { get; init; }
    public string? FallbackReason { get; init; }
    public long LatencyMs { get; init; }
    public string Patch { get; init; } = string.Empty;
    public string MyChampion { get; init; } = string.Empty;
    public string DraftFingerprint { get; init; } = string.Empty;
    public DateTimeOffset GeneratedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}
