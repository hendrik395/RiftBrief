using System.Text.Json.Serialization;
using RiftBrief.Core.Models;

namespace RiftBrief.Core.PreScoring;

/// <summary>
/// Deterministic, JSON-serializable pre-scored match dossier combining Layer 1 (base stats),
/// Layer 2 (champion tactical profiles + optional matchup overrides), and Layer 3 (local knowledge).
/// Serves as the grounded input for Phase 5 Gemini Flash synthesis.
/// </summary>
public sealed class MatchDossier
{
    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; set; } = "1.0.0";

    [JsonPropertyName("patch")]
    public string Patch { get; set; } = string.Empty;

    [JsonPropertyName("my_elo")]
    public string MyElo { get; set; } = "PLATINUM";

    [JsonPropertyName("my_role")]
    public string MyRole { get; set; } = "JUNGLE";

    [JsonPropertyName("main_role")]
    public string MainRole { get; set; } = "JUNGLE";

    [JsonPropertyName("is_off_role")]
    public bool IsOffRole { get; set; }

    [JsonPropertyName("my_champion")]
    public string MyChampion { get; set; } = string.Empty;

    [JsonPropertyName("lanes")]
    public Dictionary<string, LaneMatchupDossier> Lanes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("jungle")]
    public JungleMatchupDossier Jungle { get; set; } = new();

    [JsonPropertyName("team_power_curve")]
    public TeamPowerCurveDossier TeamPowerCurve { get; set; } = new();

    [JsonPropertyName("computed_flags")]
    public ComputedDraftFlags ComputedFlags { get; set; } = new();

    [JsonPropertyName("knowledge")]
    public KnowledgeDossierContext Knowledge { get; set; } = new();
}

public sealed class PhasePriorityVerdict
{
    /// <summary>"ALLY_PRIO" | "EVEN" | "ENEMY_PRIO"</summary>
    [JsonPropertyName("verdict")]
    public string Verdict { get; set; } = "EVEN";

    [JsonPropertyName("score")]
    public double Score { get; set; }

    [JsonPropertyName("drivers")]
    public List<string> Drivers { get; set; } = [];
}

public sealed class LaneMatchupDossier
{
    [JsonPropertyName("lane")]
    public string Lane { get; set; } = string.Empty;

    [JsonPropertyName("ally_champions")]
    public List<string> AllyChampions { get; set; } = [];

    [JsonPropertyName("enemy_champions")]
    public List<string> EnemyChampions { get; set; } = [];

    [JsonPropertyName("early_lvl_1_to_3")]
    public PhasePriorityVerdict EarlyLvl1To3 { get; set; } = new();

    [JsonPropertyName("mid_lvl_4_to_6")]
    public PhasePriorityVerdict MidLvl4To6 { get; set; } = new();

    [JsonPropertyName("late_lvl_7_plus")]
    public PhasePriorityVerdict LateLvl7Plus { get; set; } = new();

    /// <summary>"LOW" | "MEDIUM" | "HIGH"</summary>
    [JsonPropertyName("volatility")]
    public string Volatility { get; set; } = "MEDIUM";

    /// <summary>"NONE" | "SOFT_CC" | "HARD_CC"</summary>
    [JsonPropertyName("ally_gank_setup_cc")]
    public string AllyGankSetupCc { get; set; } = "NONE";

    /// <summary>"LOW" | "MEDIUM" | "HIGH"</summary>
    [JsonPropertyName("enemy_escape_mobility")]
    public string EnemyEscapeMobility { get; set; } = "MEDIUM";

    [JsonPropertyName("gankability_score")]
    public int GankabilityScore { get; set; }

    [JsonPropertyName("override_note")]
    public string? OverrideNote { get; set; }

    [JsonPropertyName("used_fallback_profile")]
    public bool UsedFallbackProfile { get; set; }
}

public sealed class JungleMatchupDossier
{
    [JsonPropertyName("ally_champion")]
    public string AllyChampion { get; set; } = string.Empty;

    [JsonPropertyName("enemy_champion")]
    public string EnemyChampion { get; set; } = string.Empty;

    [JsonPropertyName("ally_archetype")]
    public string AllyArchetype { get; set; } = "NONE";

    [JsonPropertyName("enemy_archetype")]
    public string EnemyArchetype { get; set; } = "NONE";

    [JsonPropertyName("ally_clear_pattern")]
    public string AllyClearPattern { get; set; } = "NONE";

    [JsonPropertyName("enemy_clear_pattern")]
    public string EnemyClearPattern { get; set; } = "NONE";

    [JsonPropertyName("early_lvl_1_to_3")]
    public PhasePriorityVerdict EarlyLvl1To3 { get; set; } = new();

    [JsonPropertyName("mid_lvl_4_to_6")]
    public PhasePriorityVerdict MidLvl4To6 { get; set; } = new();

    [JsonPropertyName("late_lvl_7_plus")]
    public PhasePriorityVerdict LateLvl7Plus { get; set; } = new();

    /// <summary>"TOP" | "MID" | "BOT" (defaults to "BOT" on tie per S16 Playbook).</summary>
    [JsonPropertyName("primary_target_lane")]
    public string PrimaryTargetLane { get; set; } = "BOT";

    [JsonPropertyName("primary_target_reason")]
    public string PrimaryTargetReason { get; set; } = string.Empty;

    /// <summary>"TOP -> BOT" | "BOT -> TOP"</summary>
    [JsonPropertyName("own_expected_direction")]
    public string OwnExpectedDirection { get; set; } = "TOP -> BOT";

    /// <summary>"TOP" | "BOT"</summary>
    [JsonPropertyName("own_end_side")]
    public string OwnEndSide { get; set; } = "BOT";

    /// <summary>"TOP -> BOT" | "BOT -> TOP" | "FLEX"</summary>
    [JsonPropertyName("enemy_expected_direction")]
    public string EnemyExpectedDirection { get; set; } = "TOP -> BOT";

    /// <summary>"TOP" | "BOT" | "FLEX"</summary>
    [JsonPropertyName("enemy_end_side")]
    public string EnemyEndSide { get; set; } = "BOT";

    /// <summary>"SAME_SIDE" | "CROSS_MAP" | "FLEX"</summary>
    [JsonPropertyName("scuttle_pathing_relation")]
    public string ScuttlePathingRelation { get; set; } = "SAME_SIDE";

    [JsonPropertyName("override_note")]
    public string? OverrideNote { get; set; }

    [JsonPropertyName("used_fallback_profile")]
    public bool UsedFallbackProfile { get; set; }
}

public sealed class TeamPowerCurveDossier
{
    [JsonPropertyName("early_lvl_1_to_3")]
    public PhasePriorityVerdict EarlyLvl1To3 { get; set; } = new();

    [JsonPropertyName("mid_lvl_4_to_6")]
    public PhasePriorityVerdict MidLvl4To6 { get; set; } = new();

    [JsonPropertyName("late_lvl_7_plus")]
    public PhasePriorityVerdict LateLvl7Plus { get; set; } = new();

    [JsonPropertyName("ally_scaling_summary")]
    public string AllyScalingSummary { get; set; } = string.Empty;

    [JsonPropertyName("enemy_scaling_summary")]
    public string EnemyScalingSummary { get; set; } = string.Empty;
}

public sealed class KnowledgeDossierContext
{
    [JsonPropertyName("is_loaded")]
    public bool IsLoaded { get; set; }

    [JsonPropertyName("has_playbook")]
    public bool HasPlaybook { get; set; }

    [JsonPropertyName("has_otp_champion_section")]
    public bool HasOtpChampionSection { get; set; }

    [JsonPropertyName("matched_otp_champion")]
    public string? MatchedOtpChampion { get; set; }

    [JsonPropertyName("otp_champion_section")]
    public string OtpChampionSection { get; set; } = string.Empty;
}
