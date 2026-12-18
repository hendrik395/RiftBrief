using System.Text.Json.Serialization;

namespace RiftBrief.Core.Lcu;

public sealed record LcuItemSetSummary(
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("core_items")] IReadOnlyList<string> CoreItems,
    [property: JsonPropertyName("matches_champion")] bool MatchesChampion);

public sealed record LcuRunePageSummary(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("primary_style")] string PrimaryStyle,
    [property: JsonPropertyName("secondary_style")] string SecondaryStyle,
    [property: JsonPropertyName("keystone")] string Keystone,
    [property: JsonPropertyName("is_active")] bool IsActive,
    [property: JsonPropertyName("runes")] IReadOnlyList<string> Runes);

public sealed record LcuPlayerLoadout(
    IReadOnlyList<LcuItemSetSummary> ItemSets,
    IReadOnlyList<LcuRunePageSummary> RunePages,
    string? SoloQueueRank = null);

public interface ILcuLoadoutProvider
{
    Task<LcuPlayerLoadout?> TryGetPlayerLoadoutAsync(int championId, CancellationToken ct = default);
    Task<string?> TryGetSoloQueueRankAsync(CancellationToken ct = default);
}
