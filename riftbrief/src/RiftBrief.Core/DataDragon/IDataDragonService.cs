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
    Task<string?> EnsureChampionIconAsync(string championName, CancellationToken ct = default);
}
