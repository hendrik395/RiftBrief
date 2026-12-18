using System.Text.Json.Serialization;

namespace RiftBrief.Core.Config;

public sealed class ChampionPoolConfig
{
    [JsonPropertyName("primary_role")]
    public string PrimaryRole { get; set; } = "JUNGLE";

    [JsonPropertyName("champions")]
    public List<ChampionProfile> Champions { get; set; } = [];

    public ChampionProfile? FindChampion(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        return Champions.FirstOrDefault(c =>
            string.Equals(c.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public ChampionProfile? FindOrDefault(string? name)
        => FindChampion(name) ?? Champions.FirstOrDefault();
}

public sealed class ChampionProfile
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("archetype")]
    public string Archetype { get; set; } = string.Empty;

    [JsonPropertyName("stances")]
    public ChampionStances Stances { get; set; } = new();

    [JsonPropertyName("builds")]
    public List<ChampionBuildOption> Builds { get; set; } = [];

    [JsonPropertyName("strengths")]
    public List<string> Strengths { get; set; } = [];

    [JsonPropertyName("weaknesses")]
    public List<string> Weaknesses { get; set; } = [];
}

public sealed class ChampionStances
{
    [JsonPropertyName("aggressive")]
    public string Aggressive { get; set; } = string.Empty;

    [JsonPropertyName("balanced")]
    public string Balanced { get; set; } = string.Empty;

    [JsonPropertyName("defensive")]
    public string Defensive { get; set; } = string.Empty;
}

public sealed class ChampionBuildOption
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("stance")]
    public string Stance { get; set; } = string.Empty;

    [JsonPropertyName("keystone")]
    public string Keystone { get; set; } = string.Empty;

    [JsonPropertyName("runes")]
    public List<string> Runes { get; set; } = [];

    [JsonPropertyName("core_items")]
    public List<string> CoreItems { get; set; } = [];

    [JsonPropertyName("when_to_pick")]
    public string WhenToPick { get; set; } = string.Empty;

    [JsonPropertyName("power_spike_note")]
    public string PowerSpikeNote { get; set; } = string.Empty;
}
