using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace RiftBrief.Core.DataDragon;

public sealed class DataDragonSyncService : IDataDragonService
{
    private const string BaseUrl = "https://ddragon.leagueoflegends.com";
    private const string DefaultIconPatchFallback = "16.24.1";

    private readonly HttpClient _httpClient;
    private readonly ILogger<DataDragonSyncService> _logger;
    private readonly string _cacheDirectory;

    private readonly ConcurrentDictionary<int, DataDragonChampionInfo> _champions = new();
    private readonly ConcurrentDictionary<int, string> _summoners = new();
    private readonly ConcurrentDictionary<string, string> _nameToImageId = new(StringComparer.OrdinalIgnoreCase);

    private string _rawVersion = string.Empty;

    private static readonly IReadOnlyDictionary<int, DataDragonChampionInfo> BuiltInChampionFallbacks =
        new Dictionary<int, DataDragonChampionInfo>
        {
            [16] = new(16, "Soraka", ["Support", "Mage"], "Soraka"),
            [22] = new(22, "Ashe", ["Marksman", "Support"], "Ashe"),
            [38] = new(38, "Kassadin", ["Assassin", "Mage"], "Kassadin"),
            [58] = new(58, "Renekton", ["Fighter", "Tank"], "Renekton"),
            [61] = new(61, "Orianna", ["Mage", "Support"], "Orianna"),
            [75] = new(75, "Nasus", ["Fighter", "Tank"], "Nasus"),
            [86] = new(86, "Garen", ["Fighter", "Tank"], "Garen"),
            [89] = new(89, "Leona", ["Tank", "Support"], "Leona"),
            [96] = new(96, "Kog'Maw", ["Marksman", "Mage"], "KogMaw"),
            [103] = new(103, "Ahri", ["Mage", "Assassin"], "Ahri"),
            [106] = new(106, "Volibear", ["Fighter", "Tank"], "Volibear"),
            [111] = new(111, "Nautilus", ["Tank", "Support"], "Nautilus"),
            [112] = new(112, "Viktor", ["Mage"], "Viktor"),
            [117] = new(117, "Lulu", ["Support", "Mage"], "Lulu"),
            [119] = new(119, "Draven", ["Marksman"], "Draven"),
            [122] = new(122, "Darius", ["Fighter", "Tank"], "Darius"),
            [134] = new(134, "Syndra", ["Mage"], "Syndra"),
            [145] = new(145, "Kai'Sa", ["Marksman", "Mage"], "Kaisa"),
            [154] = new(154, "Zac", ["Tank", "Fighter"], "Zac"),
            [203] = new(203, "Kindred", ["Marksman"], "Kindred"),
            [222] = new(222, "Jinx", ["Marksman"], "Jinx"),
            [236] = new(236, "Lucian", ["Marksman"], "Lucian"),
            [266] = new(266, "Aatrox", ["Fighter"], "Aatrox"),
            [267] = new(267, "Nami", ["Support", "Mage"], "Nami"),
            [412] = new(412, "Thresh", ["Support", "Tank"], "Thresh"),
            [516] = new(516, "Ornn", ["Tank", "Fighter"], "Ornn"),
            [517] = new(517, "Sylas", ["Mage", "Assassin"], "Sylas"),
            [876] = new(876, "Lillia", ["Fighter", "Mage"], "Lillia")
        };

    private static readonly IReadOnlyDictionary<int, string> BuiltInSummonerFallbacks =
        new Dictionary<int, string>
        {
            [1] = "Cleanse",
            [3] = "Exhaust",
            [4] = "Flash",
            [6] = "Ghost",
            [7] = "Heal",
            [11] = "Smite",
            [12] = "Teleport",
            [14] = "Ignite",
            [21] = "Barrier",
            [32] = "Mark"
        };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    public string CurrentPatch { get; private set; } = "Cache (Offline)";
    public bool IsOfflineCache { get; private set; }

    public DataDragonSyncService(
        HttpClient httpClient,
        ILogger<DataDragonSyncService> logger,
        string? cacheDirectory = null)
    {
        _httpClient = httpClient;
        _logger = logger;
        _cacheDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "cache")
            : cacheDirectory;
    }

    public async Task SyncAsync(string region = "euw", CancellationToken ct = default)
    {
        Directory.CreateDirectory(_cacheDirectory);

        var versionPath = Path.Combine(_cacheDirectory, "version.txt");
        var championsPath = Path.Combine(_cacheDirectory, "champions.json");
        var summonersPath = Path.Combine(_cacheDirectory, "summoners.json");

        try
        {
            var latestVersion = await FetchLatestVersionAsync(region, ct).ConfigureAwait(false);
            var cachedVersion = File.Exists(versionPath)
                ? (await File.ReadAllTextAsync(versionPath, ct).ConfigureAwait(false)).Trim()
                : null;

            if (string.Equals(latestVersion, cachedVersion, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(championsPath) &&
                File.Exists(summonersPath))
            {
                await LoadFromCacheAsync(championsPath, summonersPath, ct).ConfigureAwait(false);
                _rawVersion = latestVersion;
                CurrentPatch = latestVersion;
                IsOfflineCache = false;
                _logger.LogInformation("DataDragon cache up to date for patch {Patch}.", latestVersion);
                return;
            }

            var champUrl = $"{BaseUrl}/cdn/{latestVersion}/data/en_US/champion.json";
            var summonerUrl = $"{BaseUrl}/cdn/{latestVersion}/data/en_US/summoner.json";

            var champJson = await _httpClient.GetStringAsync(champUrl, ct).ConfigureAwait(false);
            var summonerJson = await _httpClient.GetStringAsync(summonerUrl, ct).ConfigureAwait(false);

            var champMap = ParseChampions(champJson);
            var summonerMap = ParseSummoners(summonerJson);

            await File.WriteAllTextAsync(
                championsPath,
                JsonSerializer.Serialize(champMap, JsonOptions),
                ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(
                summonersPath,
                JsonSerializer.Serialize(summonerMap, JsonOptions),
                ct).ConfigureAwait(false);

            ApplyMaps(champMap, summonerMap);
            await File.WriteAllTextAsync(versionPath, latestVersion, ct).ConfigureAwait(false);

            _rawVersion = latestVersion;
            CurrentPatch = latestVersion;
            IsOfflineCache = false;
            _logger.LogInformation(
                "Synced DataDragon patch {Patch} ({ChampionCount} champions, {SummonerCount} summoners).",
                latestVersion,
                champMap.Count,
                summonerMap.Count);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "DataDragon online sync failed; falling back to local cache.");
            IsOfflineCache = true;

            if (File.Exists(championsPath) && File.Exists(summonersPath))
            {
                try
                {
                    await LoadFromCacheAsync(championsPath, summonersPath, ct).ConfigureAwait(false);
                    var cachedVersion = File.Exists(versionPath)
                        ? (await File.ReadAllTextAsync(versionPath, ct).ConfigureAwait(false)).Trim()
                        : string.Empty;
                    _rawVersion = cachedVersion;
                    CurrentPatch = string.IsNullOrWhiteSpace(cachedVersion)
                        ? "Cache (Offline)"
                        : $"{cachedVersion} (Offline)";
                    return;
                }
                catch (Exception cacheEx)
                {
                    _logger.LogWarning(cacheEx, "Failed reading local DataDragon cache.");
                }
            }

            CurrentPatch = "Cache (Offline)";
        }
    }

    public string GetChampionName(int championId)
    {
        if (championId <= 0)
        {
            return "Unknown";
        }

        if (_champions.TryGetValue(championId, out var info))
        {
            return info.Name;
        }

        if (BuiltInChampionFallbacks.TryGetValue(championId, out var fallback))
        {
            return fallback.Name;
        }

        return $"Champion#{championId}";
    }

    public int TryGetChampionId(string? championNameOrKey)
    {
        if (string.IsNullOrWhiteSpace(championNameOrKey))
        {
            return 0;
        }

        var trimmed = championNameOrKey.Trim();
        var normalized = NormalizeAlphaNumeric(trimmed);

        foreach (var info in _champions.Values)
        {
            if (MatchesChampion(info, trimmed, normalized))
            {
                return info.Id;
            }
        }

        foreach (var fallback in BuiltInChampionFallbacks.Values)
        {
            if (MatchesChampion(fallback, trimmed, normalized))
            {
                return fallback.Id;
            }
        }

        return 0;
    }

    private static bool MatchesChampion(DataDragonChampionInfo info, string raw, string normalized)
    {
        if (string.Equals(info.Name, raw, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(info.ImageId, raw, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.IsNullOrEmpty(normalized))
        {
            return false;
        }

        return string.Equals(NormalizeAlphaNumeric(info.Name), normalized, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(NormalizeAlphaNumeric(info.ImageId), normalized, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeAlphaNumeric(string value)
    {
        var chars = new char[value.Length];
        var len = 0;
        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch))
            {
                chars[len++] = char.ToLowerInvariant(ch);
            }
        }

        return new string(chars, 0, len);
    }

    public IReadOnlyList<string> GetChampionTags(int championId)
    {
        if (_champions.TryGetValue(championId, out var info))
        {
            return info.Tags;
        }

        if (BuiltInChampionFallbacks.TryGetValue(championId, out var fallback))
        {
            return fallback.Tags;
        }

        return [];
    }

    public string GetSummonerSpellName(int spellId)
    {
        if (spellId <= 0)
        {
            return "None";
        }

        if (_summoners.TryGetValue(spellId, out var name))
        {
            return name;
        }

        if (BuiltInSummonerFallbacks.TryGetValue(spellId, out var fallback))
        {
            return fallback;
        }

        return $"Spell#{spellId}";
    }

    public async Task<string?> EnsureChampionIconAsync(string championName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(championName) ||
            string.Equals(championName, "Unknown", StringComparison.OrdinalIgnoreCase) ||
            championName.StartsWith("Champion#", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var imageId = ResolveChampionImageId(championName.Trim());
        if (string.IsNullOrWhiteSpace(imageId))
        {
            return null;
        }

        var iconsDir = Path.Combine(_cacheDirectory, "icons");
        Directory.CreateDirectory(iconsDir);
        var localPath = Path.Combine(iconsDir, $"{imageId}.png");

        if (File.Exists(localPath) && new FileInfo(localPath).Length > 0)
        {
            return localPath;
        }

        try
        {
            var version = !string.IsNullOrWhiteSpace(_rawVersion) ? _rawVersion : await ResolveVersionForIconsAsync(ct).ConfigureAwait(false);
            var url = $"{BaseUrl}/cdn/{version}/img/champion/{imageId}.png";
            using var response = await _httpClient.GetAsync(url, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (bytes.Length == 0)
            {
                return null;
            }

            await File.WriteAllBytesAsync(localPath, bytes, ct).ConfigureAwait(false);
            return localPath;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not fetch DataDragon icon for {Champion} ({ImageId}).", championName, imageId);
            return null;
        }
    }

    private async Task<string> ResolveVersionForIconsAsync(CancellationToken ct)
    {
        var versionPath = Path.Combine(_cacheDirectory, "version.txt");
        if (File.Exists(versionPath))
        {
            var cached = (await File.ReadAllTextAsync(versionPath, ct).ConfigureAwait(false)).Trim();
            if (!string.IsNullOrWhiteSpace(cached))
            {
                _rawVersion = cached;
                return cached;
            }
        }

        return DefaultIconPatchFallback;
    }

    private string ResolveChampionImageId(string championName)
    {
        if (_nameToImageId.TryGetValue(championName, out var cachedId) && !string.IsNullOrWhiteSpace(cachedId))
        {
            return cachedId;
        }

        foreach (var entry in BuiltInChampionFallbacks.Values)
        {
            if (string.Equals(entry.Name, championName, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(entry.ImageId))
            {
                return entry.ImageId;
            }
        }

        return NormalizeChampionImageId(championName);
    }

    private static string NormalizeChampionImageId(string championName)
    {
        return championName switch
        {
            "Wukong" => "MonkeyKing",
            "Nunu & Willump" => "Nunu",
            "Renata Glasc" => "Renata",
            "LeBlanc" => "Leblanc",
            "Cho'Gath" => "Chogath",
            "Kai'Sa" => "Kaisa",
            "Kha'Zix" => "Khazix",
            "Kog'Maw" => "KogMaw",
            "Rek'Sai" => "RekSai",
            "Vel'Koz" => "Velkoz",
            "Bel'Veth" => "Belveth",
            "K'Sante" => "KSante",
            _ => new string(championName.Where(char.IsLetterOrDigit).ToArray())
        };
    }

    private async Task<string> FetchLatestVersionAsync(string region, CancellationToken ct)
    {
        var normalizedRegion = string.IsNullOrWhiteSpace(region) ? "euw" : region.Trim().ToLowerInvariant();
        try
        {
            var realmJson = await _httpClient
                .GetStringAsync($"{BaseUrl}/realms/{normalizedRegion}.json", ct)
                .ConfigureAwait(false);

            using var doc = JsonDocument.Parse(realmJson);
            if (doc.RootElement.TryGetProperty("v", out var vProp))
            {
                var v = vProp.GetString();
                if (!string.IsNullOrWhiteSpace(v))
                {
                    return v.Trim();
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Realm endpoint failed for region {Region}; trying versions.json fallback.", normalizedRegion);
        }

        var versionsJson = await _httpClient
            .GetStringAsync($"{BaseUrl}/api/versions.json", ct)
            .ConfigureAwait(false);
        var versions = JsonSerializer.Deserialize<List<string>>(versionsJson, JsonOptions);
        if (versions is { Count: > 0 } && !string.IsNullOrWhiteSpace(versions[0]))
        {
            return versions[0].Trim();
        }

        throw new InvalidOperationException("DataDragon versions list was empty.");
    }

    private async Task LoadFromCacheAsync(
        string championsPath,
        string summonersPath,
        CancellationToken ct)
    {
        var champJson = await File.ReadAllTextAsync(championsPath, ct).ConfigureAwait(false);
        var summonerJson = await File.ReadAllTextAsync(summonersPath, ct).ConfigureAwait(false);

        var champMap = JsonSerializer.Deserialize<Dictionary<int, DataDragonChampionInfo>>(champJson, JsonOptions) ?? [];
        var summonerMap = JsonSerializer.Deserialize<Dictionary<int, string>>(summonerJson, JsonOptions) ?? [];
        ApplyMaps(champMap, summonerMap);
    }

    private void ApplyMaps(
        Dictionary<int, DataDragonChampionInfo> champMap,
        Dictionary<int, string> summonerMap)
    {
        _champions.Clear();
        _nameToImageId.Clear();
        foreach (var kvp in champMap)
        {
            var imageId = !string.IsNullOrWhiteSpace(kvp.Value.ImageId)
                ? kvp.Value.ImageId
                : NormalizeChampionImageId(kvp.Value.Name);
            _champions[kvp.Key] = kvp.Value with { ImageId = imageId };
            if (!string.IsNullOrWhiteSpace(kvp.Value.Name))
            {
                _nameToImageId[kvp.Value.Name] = imageId;
            }
        }

        _summoners.Clear();
        foreach (var kvp in summonerMap)
        {
            _summoners[kvp.Key] = kvp.Value;
        }
    }

    private static Dictionary<int, DataDragonChampionInfo> ParseChampions(string json)
    {
        var result = new Dictionary<int, DataDragonChampionInfo>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var dataElement))
        {
            return result;
        }

        foreach (var prop in dataElement.EnumerateObject())
        {
            var entry = prop.Value;
            if (!entry.TryGetProperty("key", out var keyProp) ||
                !int.TryParse(keyProp.GetString(), out var id))
            {
                continue;
            }

            var name = entry.TryGetProperty("name", out var nameProp)
                ? nameProp.GetString() ?? prop.Name
                : prop.Name;

            var imageId = entry.TryGetProperty("id", out var idProp)
                ? idProp.GetString() ?? prop.Name
                : prop.Name;

            var tags = new List<string>();
            if (entry.TryGetProperty("tags", out var tagsProp) && tagsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var tag in tagsProp.EnumerateArray())
                {
                    var t = tag.GetString();
                    if (!string.IsNullOrWhiteSpace(t))
                    {
                        tags.Add(t);
                    }
                }
            }

            result[id] = new DataDragonChampionInfo(id, name, tags, imageId);
        }

        return result;
    }

    private static Dictionary<int, string> ParseSummoners(string json)
    {
        var result = new Dictionary<int, string>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var dataElement))
        {
            return result;
        }

        foreach (var prop in dataElement.EnumerateObject())
        {
            var entry = prop.Value;
            if (!entry.TryGetProperty("key", out var keyProp) ||
                !int.TryParse(keyProp.GetString(), out var id))
            {
                continue;
            }

            var idString = entry.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
            var name = entry.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
            var normalized = NormalizeSummonerName(idString, name);
            if (!string.IsNullOrWhiteSpace(normalized))
            {
                result[id] = normalized;
            }
        }

        return result;
    }

    private static string NormalizeSummonerName(string? idString, string? displayName)
    {
        return idString switch
        {
            "SummonerFlash" => "Flash",
            "SummonerSmite" => "Smite",
            "SummonerDot" => "Ignite",
            "SummonerTeleport" => "Teleport",
            "SummonerExhaust" => "Exhaust",
            "SummonerBoost" => "Cleanse",
            "SummonerHaste" => "Ghost",
            "SummonerHeal" => "Heal",
            "SummonerBarrier" => "Barrier",
            _ => !string.IsNullOrWhiteSpace(displayName) ? displayName : (idString ?? "Unknown")
        };
    }
}
