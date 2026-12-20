using System.Text.Json.Serialization;

namespace RiftBrief.Core.Models;

public sealed class PreGameBriefing
{
    [JsonPropertyName("game_clock")]
    public GameClockSection GameClock { get; set; } = new();

    [JsonPropertyName("pathing")]
    public PathingSection Pathing { get; set; } = new();

    [JsonPropertyName("lane_triage")]
    public List<LaneTriageItem> LaneTriage { get; set; } = [];

    [JsonPropertyName("jungle_matchup")]
    public JungleMatchupSection JungleMatchup { get; set; } = new();

    [JsonPropertyName("red_flag")]
    public string RedFlag { get; set; } = string.Empty;

    /// <summary>True, wenn der Spieler nicht auf seiner Main-Rolle spielt (stiller Hinweis).</summary>
    [JsonIgnore]
    public bool IsOffRole { get; set; }

    /// <summary>Gespielte Rolle in diesem Match (TOP / JUNGLE / MID / BOT / SUPPORT).</summary>
    [JsonIgnore]
    public string MyRole { get; set; } = "JUNGLE";
}

public sealed class GameClockSection
{
    [JsonPropertyName("tempo_badge")]
    public string TempoBadge { get; set; } = "AUSGEGLICHEN";

    [JsonPropertyName("summary")]
    public string Summary { get; set; } = string.Empty;

    [JsonPropertyName("our_power_window")]
    public string OurPowerWindow { get; set; } = string.Empty;

    [JsonPropertyName("enemy_power_window")]
    public string EnemyPowerWindow { get; set; } = string.Empty;

    [JsonPropertyName("objective_priority")]
    public string ObjectivePriority { get; set; } = string.Empty;
}

public sealed class PathingSection
{
    [JsonPropertyName("direction_badge")]
    public string DirectionBadge { get; set; } = "TOP → BOT";

    [JsonPropertyName("start_camp_recommendation")]
    public string StartCampRecommendation { get; set; } = string.Empty;

    [JsonPropertyName("why")]
    public string Why { get; set; } = string.Empty;

    [JsonPropertyName("enemy_direction_badge")]
    public string EnemyDirectionBadge { get; set; } = "TOP → BOT";

    [JsonPropertyName("enemy_start_and_path")]
    public string EnemyStartAndPath { get; set; } = string.Empty;

    [JsonPropertyName("enemy_gank_target")]
    public string EnemyGankTarget { get; set; } = string.Empty;

    [JsonIgnore]
    public string MyChampionIcon { get; set; } = string.Empty;

    [JsonIgnore]
    public string EnemyJunglerIcon { get; set; } = string.Empty;
}

public sealed class LaneTriageItem
{
    [JsonPropertyName("lane")]
    public string Lane { get; set; } = string.Empty;

    [JsonPropertyName("matchup_verdict")]
    public string MatchupVerdict { get; set; } = string.Empty;

    [JsonPropertyName("gank_priority")]
    public string GankPriority { get; set; } = "MITTEL";

    [JsonPropertyName("lane_pressure")]
    public string LanePressure { get; set; } = "AUSGEGLICHEN ↔";

    [JsonPropertyName("note")]
    public string Note { get; set; } = string.Empty;

    [JsonIgnore]
    public string GankPriorityLabel => GankPriority.Trim().ToUpperInvariant() switch
    {
        "HOCH" => "GANK: HOCH",
        "MITTEL" => "GANK: MITTEL",
        "IGNORIEREN" => "WEAKSIDE",
        _ => GankPriority
    };

    [JsonIgnore]
    public List<string> AllyIcons { get; set; } = [];

    [JsonIgnore]
    public List<string> EnemyIcons { get; set; } = [];

    [JsonIgnore]
    public string MatchupChampionsLabel { get; set; } = string.Empty;
}

public sealed class JungleMatchupSection
{
    [JsonPropertyName("enemy_jungler")]
    public string EnemyJungler { get; set; } = string.Empty;

    [JsonPropertyName("early_duel_verdict")]
    public string EarlyDuelVerdict { get; set; } = "SKILL-MATCHUP";

    [JsonPropertyName("scuttle_badge")]
    public string ScuttleBadge { get; set; } = "NUR MIT PRIO";

    [JsonPropertyName("enemy_likely_start")]
    public string EnemyLikelyStart { get; set; } = string.Empty;

    [JsonPropertyName("scuttle_plan")]
    public string ScuttlePlan { get; set; } = string.Empty;

    [JsonPropertyName("enemy_plan")]
    public string EnemyPlan { get; set; } = string.Empty;

    [JsonPropertyName("counterplay")]
    public string Counterplay { get; set; } = string.Empty;

    [JsonIgnore]
    public string DuelHeaderBadge => $"1v1: {EarlyDuelVerdict}";

    [JsonIgnore]
    public string ScuttleHeaderBadge => $"KRABBE: {ScuttleBadge}";

    [JsonIgnore]
    public string MyChampionIcon { get; set; } = string.Empty;

    [JsonIgnore]
    public string EnemyJunglerIcon { get; set; } = string.Empty;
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
