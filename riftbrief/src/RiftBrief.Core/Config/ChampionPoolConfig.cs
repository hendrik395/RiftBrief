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

    [JsonPropertyName("strengths")]
    public List<string> Strengths { get; set; } = [];

    [JsonPropertyName("weaknesses")]
    public List<string> Weaknesses { get; set; } = [];
}
