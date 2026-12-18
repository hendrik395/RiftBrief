using System.Text.Json.Serialization;

namespace RiftBrief.Core.Config;

public sealed class MetaRulesConfig
{
    [JsonPropertyName("high_healing_champions")]
    public List<string> HighHealingChampions { get; set; } = [];

    [JsonPropertyName("moderate_healing_champions")]
    public List<string> ModerateHealingChampions { get; set; } = [];

    [JsonPropertyName("heavy_hard_cc_champions")]
    public List<string> HeavyHardCcChampions { get; set; } = [];

    [JsonPropertyName("damage_type_overrides")]
    public Dictionary<string, string> DamageTypeOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("lane_role_hints")]
    public Dictionary<string, List<string>> LaneRoleHints { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsHighHealing(string championName)
        => HighHealingChampions.Contains(championName, StringComparer.OrdinalIgnoreCase);

    public bool IsModerateHealing(string championName)
        => ModerateHealingChampions.Contains(championName, StringComparer.OrdinalIgnoreCase);

    public bool IsHeavyHardCc(string championName)
        => HeavyHardCcChampions.Contains(championName, StringComparer.OrdinalIgnoreCase);

    public bool TryGetDamageTypeOverride(string championName, out string damageType)
    {
        foreach (var kvp in DamageTypeOverrides)
        {
            if (string.Equals(kvp.Key, championName, StringComparison.OrdinalIgnoreCase))
            {
                damageType = kvp.Value;
                return true;
            }
        }

        damageType = string.Empty;
        return false;
    }
}
