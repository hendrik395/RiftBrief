using System.Text.Json.Serialization;

namespace RiftBrief.Core.Models;

public sealed class ComputedDraftFlags
{
    [JsonPropertyName("ally_damage_profile")]
    public string AllyDamageProfile { get; set; } = "mixed_balanced";

    [JsonPropertyName("enemy_damage_profile")]
    public string EnemyDamageProfile { get; set; } = "mixed_balanced";

    [JsonPropertyName("anti_heal_priority")]
    public string AntiHealPriority { get; set; } = "low";

    [JsonPropertyName("enemy_hard_cc_count")]
    public int EnemyHardCcCount { get; set; }

    [JsonPropertyName("tenacity_value")]
    public string TenacityValue { get; set; } = "low";

    [JsonPropertyName("high_healing_enemies")]
    public List<string> HighHealingEnemies { get; set; } = [];

    [JsonPropertyName("hard_cc_enemies")]
    public List<string> HardCcEnemies { get; set; } = [];
}
