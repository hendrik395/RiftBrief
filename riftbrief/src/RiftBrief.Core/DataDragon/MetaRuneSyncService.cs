using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RiftBrief.Core.Lcu;

namespace RiftBrief.Core.DataDragon;

public interface IMetaRuneService
{
    Task SyncAsync(IReadOnlyCollection<int> targetChampionIds, CancellationToken ct = default);
    IReadOnlyList<LcuRunePageSummary> GetRecommendedRunes(int championId, string role);
}

public sealed class MetaRuneSyncService : IMetaRuneService
{
    private const string RecommendationsUrl =
        "https://raw.communitydragon.org/latest/plugins/rcp-be-lol-game-data/global/default/v1/champion-rune-recommendations.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    private readonly HttpClient _httpClient;
    private readonly IDataDragonService _dataDragon;
    private readonly ILogger<MetaRuneSyncService> _logger;
    private readonly string _cacheDirectory;

    private readonly ConcurrentDictionary<int, List<CachedRuneRec>> _byChampion = new();

    public MetaRuneSyncService(
        HttpClient httpClient,
        IDataDragonService dataDragon,
        ILogger<MetaRuneSyncService> logger,
        string? cacheDirectory = null)
    {
        _httpClient = httpClient;
        _dataDragon = dataDragon;
        _logger = logger;
        _cacheDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "cache")
            : cacheDirectory;
    }

    public async Task SyncAsync(IReadOnlyCollection<int> targetChampionIds, CancellationToken ct = default)
    {
        if (targetChampionIds.Count == 0)
        {
            return;
        }

        Directory.CreateDirectory(_cacheDirectory);
        var cachePath = Path.Combine(_cacheDirectory, "meta_runes.json");

        try
        {
            // Load cache first so data is immediately available even if network is slow.
            if (File.Exists(cachePath))
            {
                var cachedJson = await File.ReadAllTextAsync(cachePath, ct).ConfigureAwait(false);
                var cachedMap = JsonSerializer.Deserialize<Dictionary<int, List<CachedRuneRec>>>(cachedJson, JsonOptions);
                if (cachedMap is not null)
                {
                    Apply(cachedMap);
                }
            }

            using var stream = await _httpClient.GetStreamAsync(RecommendationsUrl, ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var parsed = ParseRuneRecommendations(doc.RootElement, targetChampionIds);

            if (parsed.Count > 0)
            {
                Apply(parsed);
                await File.WriteAllTextAsync(cachePath, JsonSerializer.Serialize(parsed, JsonOptions), ct)
                    .ConfigureAwait(false);
                _logger.LogInformation("Synced CommunityDragon rune recommendations for {Count} champion(s).", parsed.Count);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "CommunityDragon meta rune sync skipped; using cached/pool builds.");
        }
    }

    public IReadOnlyList<LcuRunePageSummary> GetRecommendedRunes(int championId, string role)
    {
        if (championId <= 0 || !_byChampion.TryGetValue(championId, out var recs))
        {
            return [];
        }

        var normalizedRole = role.Trim().ToUpperInvariant();
        var filtered = recs
            .Where(r => string.IsNullOrWhiteSpace(r.Position) ||
                        string.Equals(r.Position, normalizedRole, StringComparison.OrdinalIgnoreCase) ||
                        (normalizedRole == "MID" && string.Equals(r.Position, "MIDDLE", StringComparison.OrdinalIgnoreCase)) ||
                        (normalizedRole == "BOT" && string.Equals(r.Position, "BOTTOM", StringComparison.OrdinalIgnoreCase)) ||
                        (normalizedRole == "SUPPORT" && string.Equals(r.Position, "UTILITY", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var source = filtered.Count > 0 ? filtered : recs;

        return source
            .Take(3)
            .Select(r =>
            {
                var runeNames = r.PerkIds
                    .Select(id => _dataDragon.GetRuneName(id))
                    .Where(n => !string.IsNullOrWhiteSpace(n) && !n.StartsWith("Rune#", StringComparison.Ordinal))
                    .ToList();

                var keystone = runeNames.Count > 0 ? runeNames[0] : r.Name;
                return new LcuRunePageSummary(
                    string.IsNullOrWhiteSpace(r.Name) ? keystone : r.Name,
                    StyleIdToName(r.PrimaryStyleId),
                    StyleIdToName(r.SubStyleId),
                    keystone,
                    IsActive: false,
                    runeNames.Take(6).ToList());
            })
            .ToList();
    }

    public static Dictionary<int, List<CachedRuneRec>> ParseRuneRecommendations(
        JsonElement root,
        IReadOnlyCollection<int> targetChampionIds)
    {
        var result = new Dictionary<int, List<CachedRuneRec>>();
        var targets = targetChampionIds.ToHashSet();

        IEnumerable<JsonElement> entries = root.ValueKind switch
        {
            JsonValueKind.Array => root.EnumerateArray(),
            JsonValueKind.Object => root.EnumerateObject().Select(p => p.Value),
            _ => []
        };

        foreach (var entry in entries)
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (!entry.TryGetProperty("championId", out var champIdProp))
            {
                continue;
            }

            var champId = champIdProp.GetInt32();
            if (targets.Count > 0 && !targets.Contains(champId))
            {
                continue;
            }

            if (!entry.TryGetProperty("runeRecommendations", out var recsProp) ||
                recsProp.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var list = new List<CachedRuneRec>();
            foreach (var rec in recsProp.EnumerateArray())
            {
                var pos = rec.TryGetProperty("position", out var posProp) ? posProp.GetString() ?? string.Empty : string.Empty;
                var name = rec.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? string.Empty : string.Empty;
                var primaryId = rec.TryGetProperty("primaryPerkStyleId", out var p1) ? p1.GetInt32()
                    : (rec.TryGetProperty("primaryStyleId", out var p2) ? p2.GetInt32() : 0);
                var subId = rec.TryGetProperty("subStyleId", out var s1) ? s1.GetInt32()
                    : (rec.TryGetProperty("secondaryPerkStyleId", out var s2) ? s2.GetInt32() : 0);

                var perks = new List<int>();
                var perkPropName = rec.TryGetProperty("selectedPerkIds", out var sp1) ? sp1
                    : (rec.TryGetProperty("perkIds", out var sp2) ? sp2 : default);

                if (perkPropName.ValueKind == JsonValueKind.Array)
                {
                    foreach (var p in perkPropName.EnumerateArray())
                    {
                        perks.Add(p.GetInt32());
                    }
                }

                list.Add(new CachedRuneRec(name, pos, primaryId, subId, perks));
            }

            if (list.Count > 0)
            {
                result[champId] = list;
            }
        }

        return result;
    }

    private void Apply(Dictionary<int, List<CachedRuneRec>> map)
    {
        foreach (var kvp in map)
        {
            _byChampion[kvp.Key] = kvp.Value;
        }
    }

    private static string StyleIdToName(int styleId) => styleId switch
    {
        8000 => "Precision",
        8100 => "Domination",
        8200 => "Sorcery",
        8300 => "Inspiration",
        8400 => "Resolve",
        _ => string.Empty
    };

    public sealed record CachedRuneRec(
        string Name,
        string Position,
        int PrimaryStyleId,
        int SubStyleId,
        List<int> PerkIds);
}
