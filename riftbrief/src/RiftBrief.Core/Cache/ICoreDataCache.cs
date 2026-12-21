using System.Text.Json.Serialization;

namespace RiftBrief.Core.Cache;

/// <summary>
/// Layer-1 objective base stats for a champion on the active or N-1 fallback patch (DataDragon + Meraki).
/// </summary>
public sealed record ChampionBaseStats(
    int ChampionId,
    string Key,
    string Name,
    double AttackRange,
    double BaseHp,
    double HpPerLevel,
    double BaseArmor,
    double ArmorPerLevel,
    double BaseSpellBlock,
    double SpellBlockPerLevel,
    double BaseMoveSpeed,
    double BaseAttackDamage,
    double AttackDamagePerLevel,
    double BaseAttackSpeed,
    IReadOnlyList<string> Tags,
    string ResourceType = "");

public sealed record CachedItemSummary(
    int ItemId,
    string Name,
    int TotalGold,
    bool Purchasable,
    IReadOnlyList<string> Tags);

public sealed class CacheMetadata
{
    [JsonPropertyName("active_patch")]
    public string ActivePatch { get; set; } = string.Empty;

    [JsonPropertyName("core_cache_patch")]
    public string CoreCachePatch { get; set; } = string.Empty;

    [JsonPropertyName("profiles_version")]
    public string ProfilesVersion { get; set; } = "1.0.0";

    [JsonPropertyName("last_checked_utc")]
    public DateTimeOffset LastCheckedUtc { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("fallback_active")]
    public bool FallbackActive { get; set; }

    [JsonPropertyName("sources")]
    public Dictionary<string, string> Sources { get; set; } = new();
}

public interface ICoreDataCache
{
    CacheMetadata Metadata { get; }
    Task SyncOnStartupAsync(CancellationToken ct = default);
    ChampionBaseStats? TryGetChampionBaseStats(int championId);
    ChampionBaseStats? TryGetChampionBaseStatsByName(string? championNameOrKey);
    CachedItemSummary? TryGetItem(int itemId);
}
