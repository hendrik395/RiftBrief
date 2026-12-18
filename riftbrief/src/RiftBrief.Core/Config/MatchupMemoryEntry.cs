using System.Text.Json.Serialization;

namespace RiftBrief.Core.Config;

public sealed class MatchupMemoryEntry
{
    [JsonPropertyName("champion")]
    public string Champion { get; set; } = string.Empty;

    [JsonPropertyName("my_champion")]
    public string MyChampion { get; set; } = string.Empty;

    [JsonPropertyName("note")]
    public string Note { get; set; } = string.Empty;
}
