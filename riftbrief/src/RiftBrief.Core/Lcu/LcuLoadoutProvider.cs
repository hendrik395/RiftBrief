using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RiftBrief.Core.DataDragon;

namespace RiftBrief.Core.Lcu;

public sealed class LcuLoadoutProvider : ILcuLoadoutProvider
{
    private readonly ILcuConnectionProvider _connectionProvider;
    private readonly IDataDragonService _dataDragon;
    private readonly ILogger<LcuLoadoutProvider> _logger;

    public LcuLoadoutProvider(
        ILcuConnectionProvider connectionProvider,
        IDataDragonService dataDragon,
        ILogger<LcuLoadoutProvider> logger)
    {
        _connectionProvider = connectionProvider;
        _dataDragon = dataDragon;
        _logger = logger;
    }

    public async Task<LcuPlayerLoadout?> TryGetPlayerLoadoutAsync(int championId, CancellationToken ct = default)
    {
        try
        {
            var credentials = await _connectionProvider.TryGetCredentialsAsync(ct).ConfigureAwait(false);
            if (credentials is null)
            {
                return null;
            }

            var basicAuth = Convert.ToBase64String(Encoding.ASCII.GetBytes($"riot:{credentials.AuthToken}"));
            using var handler = LcuWebSocketWatcher.CreateLocalLcuHttpHandler();
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(2) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", basicAuth);

            var baseUri = $"https://127.0.0.1:{credentials.Port}";
            var runePagesTask = FetchRunePagesAsync(http, baseUri, ct);
            var itemSetsTask = FetchItemSetsAsync(http, baseUri, championId, ct);
            var soloRankTask = FetchSoloQueueRankAsync(http, baseUri, ct);

            await Task.WhenAll(runePagesTask, itemSetsTask, soloRankTask).ConfigureAwait(false);

            var runePages = await runePagesTask.ConfigureAwait(false);
            var itemSets = await itemSetsTask.ConfigureAwait(false);
            var soloRank = await soloRankTask.ConfigureAwait(false);

            return new LcuPlayerLoadout(itemSets, runePages, soloRank);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read LCU item sets / rune pages.");
            return null;
        }
    }

    public async Task<string?> TryGetSoloQueueRankAsync(CancellationToken ct = default)
    {
        try
        {
            var credentials = await _connectionProvider.TryGetCredentialsAsync(ct).ConfigureAwait(false);
            if (credentials is null)
            {
                return null;
            }

            var basicAuth = Convert.ToBase64String(Encoding.ASCII.GetBytes($"riot:{credentials.AuthToken}"));
            using var handler = LcuWebSocketWatcher.CreateLocalLcuHttpHandler();
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(2) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", basicAuth);

            return await FetchSoloQueueRankAsync(http, $"https://127.0.0.1:{credentials.Port}", ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read LCU SoloQ rank.");
            return null;
        }
    }

    private async Task<string?> FetchSoloQueueRankAsync(
        HttpClient http,
        string baseUri,
        CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync($"{baseUri}/lol-ranked/v1/current-ranked-stats", ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseSoloQueueRankJson(json);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed reading /lol-ranked/v1/current-ranked-stats.");
            return null;
        }
    }

    public static string? ParseSoloQueueRankJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("queueMap", out var queueMap) &&
            queueMap.ValueKind == JsonValueKind.Object &&
            queueMap.TryGetProperty("RANKED_SOLO_5x5", out var soloObj))
        {
            var formatted = FormatTierDivision(soloObj);
            if (!string.IsNullOrWhiteSpace(formatted))
            {
                return formatted;
            }
        }

        if (root.TryGetProperty("queues", out var queues) && queues.ValueKind == JsonValueKind.Array)
        {
            foreach (var q in queues.EnumerateArray())
            {
                if (q.TryGetProperty("queueType", out var typeProp) &&
                    string.Equals(typeProp.GetString(), "RANKED_SOLO_5x5", StringComparison.OrdinalIgnoreCase))
                {
                    var formatted = FormatTierDivision(q);
                    if (!string.IsNullOrWhiteSpace(formatted))
                    {
                        return formatted;
                    }
                }
            }
        }

        return null;
    }

    private static string? FormatTierDivision(JsonElement queueElement)
    {
        var tier = queueElement.TryGetProperty("tier", out var tierProp)
            ? tierProp.GetString()?.Trim().ToUpperInvariant()
            : null;

        if (string.IsNullOrWhiteSpace(tier) ||
            tier is "NONE" or "UNRANKED")
        {
            return null;
        }

        var division = queueElement.TryGetProperty("division", out var divProp)
            ? divProp.GetString()?.Trim().ToUpperInvariant()
            : null;

        return string.IsNullOrWhiteSpace(division) || division == "NA"
            ? tier
            : $"{tier} {division}";
    }

    private async Task<IReadOnlyList<LcuRunePageSummary>> FetchRunePagesAsync(
        HttpClient http,
        string baseUri,
        CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync($"{baseUri}/lol-perks/v1/pages", ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return [];
            }

            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseRunePagesJson(json, _dataDragon);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed reading /lol-perks/v1/pages.");
            return [];
        }
    }

    private async Task<IReadOnlyList<LcuItemSetSummary>> FetchItemSetsAsync(
        HttpClient http,
        string baseUri,
        int championId,
        CancellationToken ct)
    {
        try
        {
            using var summonerResp = await http
                .GetAsync($"{baseUri}/lol-summoner/v1/current-summoner", ct)
                .ConfigureAwait(false);
            if (!summonerResp.IsSuccessStatusCode)
            {
                return [];
            }

            var summonerJson = await summonerResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var summonerDoc = JsonDocument.Parse(summonerJson);
            if (!summonerDoc.RootElement.TryGetProperty("summonerId", out var idProp))
            {
                return [];
            }

            var summonerId = idProp.GetInt64();
            if (summonerId <= 0)
            {
                return [];
            }

            using var setsResp = await http
                .GetAsync($"{baseUri}/lol-item-sets/v1/item-sets/{summonerId}/sets", ct)
                .ConfigureAwait(false);
            if (!setsResp.IsSuccessStatusCode)
            {
                return [];
            }

            var setsJson = await setsResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseItemSetsJson(setsJson, championId, _dataDragon);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed reading /lol-item-sets/v1/item-sets.");
            return [];
        }
    }

    public static IReadOnlyList<LcuRunePageSummary> ParseRunePagesJson(string json, IDataDragonService dataDragon)
    {
        var result = new List<LcuRunePageSummary>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var page in doc.RootElement.EnumerateArray())
        {
            var isDeletable = !page.TryGetProperty("isDeletable", out var delProp) || delProp.GetBoolean();
            var isActive = page.TryGetProperty("isActive", out var actProp) && actProp.GetBoolean();
            if (!isDeletable && !isActive)
            {
                continue;
            }

            var name = page.TryGetProperty("name", out var nameProp)
                ? nameProp.GetString() ?? "Runenseite"
                : "Runenseite";

            var primaryId = page.TryGetProperty("primaryStyleId", out var pProp) ? pProp.GetInt32() : 0;
            var subId = page.TryGetProperty("subStyleId", out var sProp) ? sProp.GetInt32() : 0;

            var runeNames = new List<string>();
            if (page.TryGetProperty("selectedPerkIds", out var perksProp) &&
                perksProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var perk in perksProp.EnumerateArray())
                {
                    var perkId = perk.GetInt32();
                    var resolved = dataDragon.GetRuneName(perkId);
                    if (!string.IsNullOrWhiteSpace(resolved) &&
                        !resolved.StartsWith("Rune#", StringComparison.Ordinal))
                    {
                        runeNames.Add(resolved);
                    }
                }
            }

            var keystone = runeNames.Count > 0 ? runeNames[0] : string.Empty;
            var primaryStyle = ResolveStyleName(primaryId, dataDragon);
            var secondaryStyle = ResolveStyleName(subId, dataDragon);

            result.Add(new LcuRunePageSummary(
                name.Trim(),
                primaryStyle,
                secondaryStyle,
                keystone,
                isActive,
                runeNames.Take(6).ToList()));
        }

        return result
            .OrderByDescending(p => p.IsActive)
            .Take(25)
            .ToList();
    }

    public static IReadOnlyList<LcuRunePageSummary> FilterPagesForChampion(
        IReadOnlyList<LcuRunePageSummary> pages,
        string championName)
    {
        if (pages.Count == 0 || string.IsNullOrWhiteSpace(championName))
        {
            return [];
        }

        var shortPrefix = championName.Length >= 4 ? championName[..4] : championName;
        return pages
            .Where(p => !string.IsNullOrWhiteSpace(p.Name) &&
                        (p.Name.Contains(championName, StringComparison.OrdinalIgnoreCase) ||
                         (shortPrefix.Length >= 4 && p.Name.Contains(shortPrefix, StringComparison.OrdinalIgnoreCase))))
            .ToList();
    }

    public static LcuRunePageSummary? FindBestMatchingRunePage(
        IReadOnlyList<LcuRunePageSummary> pages,
        string itemSetTitle,
        string championName)
    {
        if (pages.Count == 0)
        {
            return null;
        }

        var title = itemSetTitle?.Trim() ?? string.Empty;

        // 1. Exact title match (e.g., Item Set "AP Volibear" -> Rune Page "AP Volibear").
        if (!string.IsNullOrWhiteSpace(title))
        {
            var exact = pages.FirstOrDefault(p =>
                string.Equals(p.Name.Trim(), title, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                return exact;
            }
        }

        // 2. Champion-filtered pages, preferring style keyword alignment (e.g., "AP", "Tank", "Bruiser").
        var champPages = FilterPagesForChampion(pages, championName);
        if (champPages.Count == 0)
        {
            return null;
        }

        var styleTokens = new[] { "AP", "TANK", "BRUISER", "AD", "SPEED", "LETHAL", "PTA" };
        var titleTokens = styleTokens
            .Where(t => title.Contains(t, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (titleTokens.Count > 0)
        {
            var styled = champPages.FirstOrDefault(p =>
                titleTokens.Any(t => p.Name.Contains(t, StringComparison.OrdinalIgnoreCase)));
            if (styled is not null)
            {
                return styled;
            }
        }
        else
        {
            // When the Item Set is generic (e.g. "Volibear"), avoid picking a specialized "AP Volibear" page over "Volibear".
            var unspecialized = champPages.FirstOrDefault(p =>
                !styleTokens.Any(t => p.Name.Contains(t, StringComparison.OrdinalIgnoreCase)));
            if (unspecialized is not null)
            {
                return unspecialized;
            }
        }

        // 3. Longest shared substring among champion-matching pages.
        if (!string.IsNullOrWhiteSpace(title))
        {
            var subMatch = champPages
                .Where(p => p.Name.Contains(title, StringComparison.OrdinalIgnoreCase) ||
                            title.Contains(p.Name, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.Name.Length)
                .FirstOrDefault();
            if (subMatch is not null)
            {
                return subMatch;
            }
        }

        return champPages.FirstOrDefault();
    }

    public static IReadOnlyList<LcuItemSetSummary> ParseItemSetsJson(
        string json,
        int championId,
        IDataDragonService dataDragon)
    {
        var result = new List<LcuItemSetSummary>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("itemSets", out var setsProp) ||
            setsProp.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var set in setsProp.EnumerateArray())
        {
            var title = set.TryGetProperty("title", out var titleProp)
                ? titleProp.GetString() ?? "Item-Set"
                : "Item-Set";

            var associated = new List<int>();
            if (set.TryGetProperty("associatedChampions", out var assocProp) &&
                assocProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in assocProp.EnumerateArray())
                {
                    associated.Add(c.GetInt32());
                }
            }

            var matchesChampion = championId <= 0 || associated.Count == 0 || associated.Contains(championId);
            if (!matchesChampion)
            {
                continue;
            }

            var items = new List<string>();
            if (set.TryGetProperty("blocks", out var blocksProp) &&
                blocksProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var block in blocksProp.EnumerateArray())
                {
                    if (!block.TryGetProperty("items", out var itemsProp) ||
                        itemsProp.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    foreach (var item in itemsProp.EnumerateArray())
                    {
                        if (!item.TryGetProperty("id", out var idProp))
                        {
                            continue;
                        }

                        var rawId = idProp.ValueKind == JsonValueKind.String
                            ? idProp.GetString()
                            : idProp.GetRawText();

                        if (int.TryParse(rawId, out var itemId))
                        {
                            var itemName = dataDragon.GetItemName(itemId);
                            if (!string.IsNullOrWhiteSpace(itemName) &&
                                !itemName.StartsWith("Item#", StringComparison.Ordinal) &&
                                !IsNonCoreStarterOrUtilityItem(itemId, itemName) &&
                                !items.Contains(itemName, StringComparer.OrdinalIgnoreCase))
                            {
                                items.Add(itemName);
                            }
                        }
                    }
                }
            }

            result.Add(new LcuItemSetSummary(
                title.Trim(),
                items.Take(20).ToList(),
                associated.Contains(championId)));
        }

        return result
            .OrderByDescending(s => s.MatchesChampion)
            .Take(5)
            .ToList();
    }

    private static readonly HashSet<int> ExcludedStarterAndUtilityItemIds =
    [
        1001, // Boots
        1054, // Doran's Shield
        1055, // Doran's Blade
        1056, // Doran's Ring
        1082, // Dark Seal
        1083, // Cull
        1101, // Scorchclaw Pup
        1102, // Gustwalker Hatchling
        1103, // Mosstomper Seedling
        2003, // Health Potion
        2031, // Refillable Potion
        2033, // Corrupting Potion
        2055, // Control Ward
        2138, // Elixir of Iron
        2139, // Elixir of Sorcery
        2140, // Elixir of Wrath
        3340, // Stealth Ward
        3363, // Farsight Alteration
        3364  // Oracle Lens
    ];

    private static readonly HashSet<string> ExcludedStarterAndUtilityItemNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Boots",
        "Control Ward",
        "Corrupting Potion",
        "Cull",
        "Dark Seal",
        "Doran's Blade",
        "Doran's Ring",
        "Doran's Shield",
        "Farsight Alteration",
        "Gustwalker Hatchling",
        "Health Potion",
        "Mosstomper Seedling",
        "Oracle Lens",
        "Refillable Potion",
        "Scorchclaw Pup",
        "Stealth Ward"
    };

    private static bool IsNonCoreStarterOrUtilityItem(int itemId, string itemName)
    {
        if (ExcludedStarterAndUtilityItemIds.Contains(itemId))
        {
            return true;
        }

        var trimmed = itemName.Trim();
        return ExcludedStarterAndUtilityItemNames.Contains(trimmed) ||
               trimmed.StartsWith("Elixir of ", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveStyleName(int styleId, IDataDragonService dataDragon)
    {
        var fromDd = dataDragon.GetRuneName(styleId);
        if (!string.IsNullOrWhiteSpace(fromDd) && !fromDd.StartsWith("Rune#", StringComparison.Ordinal))
        {
            return fromDd;
        }

        return styleId switch
        {
            8000 => "Precision",
            8100 => "Domination",
            8200 => "Sorcery",
            8300 => "Inspiration",
            8400 => "Resolve",
            _ => string.Empty
        };
    }
}
