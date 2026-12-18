namespace RiftBrief.Core.DataDragon;

public sealed record DataDragonChampionInfo(
    int Id,
    string Name,
    IReadOnlyList<string> Tags,
    string ImageId = "");

public interface IDataDragonService
{
    string CurrentPatch { get; }
    bool IsOfflineCache { get; }

    Task SyncAsync(string region = "euw", CancellationToken ct = default);
    string GetChampionName(int championId);
    int TryGetChampionId(string? championNameOrKey);
    IReadOnlyList<string> GetChampionTags(int championId);
    string GetSummonerSpellName(int spellId);
    string GetItemName(int itemId);
    string GetRuneName(int runeId);
    Task<string?> EnsureChampionIconAsync(string championName, CancellationToken ct = default);
    Task<string?> EnsureItemIconAsync(string itemNameOrId, CancellationToken ct = default);
    Task<string?> EnsureRuneIconAsync(string runeNameOrId, CancellationToken ct = default);
}
