using System.Text.Json.Serialization;

namespace RiftBrief.Core.PreScoring;

public sealed class ChampionProfilesDocument
{
    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; set; } = "1.0.0";

    [JsonPropertyName("source_patch")]
    public string SourcePatch { get; set; } = string.Empty;

    [JsonPropertyName("updated_at")]
    public string UpdatedAt { get; set; } = string.Empty;

    [JsonPropertyName("champions")]
    public Dictionary<string, ChampionTacticalProfile> Champions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ChampionPowerCurve
{
    [JsonPropertyName("early")]
    public string Early { get; set; } = "NEUTRAL";

    [JsonPropertyName("mid")]
    public string Mid { get; set; } = "NEUTRAL";

    [JsonPropertyName("late")]
    public string Late { get; set; } = "NEUTRAL";
}

/// <summary>
/// Layer-2 deterministic tactical profile for a single champion (loaded from champion_profiles.json).
/// </summary>
public sealed class ChampionTacticalProfile
{
    [JsonPropertyName("champion_id")]
    public int ChampionId { get; set; }

    [JsonPropertyName("key")]
    public string Key { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("primary_roles")]
    public List<string> PrimaryRoles { get; set; } = [];

    [JsonPropertyName("range_type")]
    public string RangeType { get; set; } = "MELEE";

    [JsonPropertyName("jungle_archetype")]
    public string JungleArchetype { get; set; } = "NONE";

    [JsonPropertyName("clear_pattern")]
    public string ClearPattern { get; set; } = "NONE";

    [JsonPropertyName("lane_prio_early")]
    public string LanePrioEarly { get; set; } = "MEDIUM";

    [JsonPropertyName("waveclear_early")]
    public string WaveclearEarly { get; set; } = "MEDIUM";

    [JsonPropertyName("volatility")]
    public string Volatility { get; set; } = "MEDIUM";

    [JsonPropertyName("gank_setup_cc")]
    public string GankSetupCc { get; set; } = "NONE";

    [JsonPropertyName("escape_mobility")]
    public string EscapeMobility { get; set; } = "MEDIUM";

    [JsonPropertyName("power_curve")]
    public ChampionPowerCurve PowerCurve { get; set; } = new();

    [JsonPropertyName("tags")]
    public List<string> Tags { get; set; } = [];

    public static ChampionTacticalProfile CreateNeutralFallback(int championId, string? nameOrKey, string? role = null)
    {
        var displayName = string.IsNullOrWhiteSpace(nameOrKey)
            ? (championId > 0 ? $"Champion_{championId}" : "Unknown")
            : nameOrKey.Trim();
        var normalizedRole = string.IsNullOrWhiteSpace(role) ? "MID" : role.Trim().ToUpperInvariant();
        var isJungle = string.Equals(normalizedRole, "JUNGLE", StringComparison.OrdinalIgnoreCase);

        return new ChampionTacticalProfile
        {
            ChampionId = championId,
            Key = displayName,
            Name = displayName,
            PrimaryRoles = [normalizedRole],
            RangeType = "MELEE",
            JungleArchetype = isJungle ? "FARM_TEMPO" : "NONE",
            ClearPattern = isJungle ? "FULL_CLEAR" : "NONE",
            LanePrioEarly = "MEDIUM",
            WaveclearEarly = "MEDIUM",
            Volatility = "MEDIUM",
            GankSetupCc = "NONE",
            EscapeMobility = "MEDIUM",
            PowerCurve = new ChampionPowerCurve
            {
                Early = "NEUTRAL",
                Mid = "NEUTRAL",
                Late = "NEUTRAL"
            },
            Tags = []
        };
    }
}
