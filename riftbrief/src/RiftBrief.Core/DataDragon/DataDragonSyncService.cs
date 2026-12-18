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
    private readonly ConcurrentDictionary<int, string> _items = new();
    private readonly ConcurrentDictionary<string, int> _itemNameToId = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<int, string> _runes = new();
    private readonly ConcurrentDictionary<int, string> _runeIconPaths = new();
    private readonly ConcurrentDictionary<string, int> _runeNameToId = new(StringComparer.OrdinalIgnoreCase);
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

    private static readonly IReadOnlyDictionary<string, int> BuiltInItemFallbacks =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["Dusk and Dawn"] = 2510,
            ["Trinity Force"] = 3078,
            ["Cosmic Drive"] = 4629,
            ["Navori Flickerblade"] = 6675,
            ["Flickerblade"] = 6675,
            ["Riftmaker"] = 4633,
            ["Sundered Sky"] = 6610,
            ["Iceborn Gauntlet"] = 6662,
            ["Dead Man's Plate"] = 3742,
            ["Spirit Visage"] = 3065,
            ["Unending Despair"] = 2502,
            ["Frozen Heart"] = 3110,
            ["Mercury's Treads"] = 3111,
            ["Plated Steelcaps"] = 3047,
            ["Ionian Boots of Lucidity"] = 3158,
            ["Bramble Vest"] = 3076,
            ["Thornmail"] = 3075,
            ["Sterak's Gage"] = 3053,
            ["Rod of Ages"] = 6657,
            ["Black Cleaver"] = 3071
        };

    private static readonly IReadOnlyDictionary<string, int> BuiltInRuneNameFallbacks =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["Precision"] = 8000,
            ["Domination"] = 8100,
            ["Sorcery"] = 8200,
            ["Inspiration"] = 8300,
            ["Resolve"] = 8400,
            ["Lethal Tempo"] = 8008,
            ["Press the Attack"] = 8005,
            ["Conqueror"] = 8010,
            ["Triumph"] = 9111,
            ["Legend: Haste"] = 9105,
            ["Legend: Alacrity"] = 9104,
            ["Last Stand"] = 8299,
            ["Magical Footwear"] = 8304,
            ["Cosmic Insight"] = 8347,
            ["Jack Of All Trades"] = 8316,
            ["Waterwalking"] = 8232,
            ["Celerity"] = 8234,
            ["Second Wind"] = 8444,
            ["Bone Plating"] = 8473,
            ["Overgrowth"] = 8451,
            ["Revitalize"] = 8453
        };

    private static readonly IReadOnlyDictionary<int, string> BuiltInRuneIconFallbacks =
        new Dictionary<int, string>
        {
            [8000] = "perk-images/Styles/7201_Precision.png",
            [8100] = "perk-images/Styles/7200_Domination.png",
            [8200] = "perk-images/Styles/7202_Sorcery.png",
            [8300] = "perk-images/Styles/7203_Whimsy.png",
            [8400] = "perk-images/Styles/7204_Resolve.png",
            [8008] = "perk-images/Styles/Precision/LethalTempo/LethalTempoTemp.png",
            [8005] = "perk-images/Styles/Precision/PressTheAttack/PressTheAttack.png",
            [8010] = "perk-images/Styles/Precision/Conqueror/Conqueror.png",
            [9111] = "perk-images/Styles/Precision/Triumph.png",
            [9105] = "perk-images/Styles/Precision/LegendHaste/LegendHaste.png",
            [9104] = "perk-images/Styles/Precision/LegendAlacrity/LegendAlacrity.png",
            [8299] = "perk-images/Styles/Sorcery/LastStand/LastStand.png",
            [8304] = "perk-images/Styles/Inspiration/MagicalFootwear/MagicalFootwear.png",
            [8347] = "perk-images/Styles/Inspiration/CosmicInsight/CosmicInsight.png",
            [8316] = "perk-images/Styles/Inspiration/JackOfAllTrades/JackofAllTrades2.png",
            [8232] = "perk-images/Styles/Sorcery/Waterwalking/Waterwalking.png",
            [8234] = "perk-images/Styles/Sorcery/Celerity/CelerityTemp.png",
            [8444] = "perk-images/Styles/Resolve/SecondWind/SecondWind.png",
            [8473] = "perk-images/Styles/Resolve/BonePlating/BonePlating.png",
            [8451] = "perk-images/Styles/Resolve/Overgrowth/Overgrowth.png",
            [8453] = "perk-images/Styles/Resolve/Revitalize/Revitalize.png"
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
        var itemsPath = Path.Combine(_cacheDirectory, "items.json");
        var itemNameIdsPath = Path.Combine(_cacheDirectory, "item_name_ids.json");
        var runesPath = Path.Combine(_cacheDirectory, "runes.json");
        var runeIconsPath = Path.Combine(_cacheDirectory, "rune_icons.json");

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
                await LoadFromCacheAsync(championsPath, summonersPath, itemsPath, itemNameIdsPath, runesPath, runeIconsPath, ct).ConfigureAwait(false);
                _rawVersion = latestVersion;
                CurrentPatch = latestVersion;
                IsOfflineCache = false;

                // Top up item/rune caches seamlessly if upgrading from older cache version.
                if (!File.Exists(itemsPath) || !File.Exists(itemNameIdsPath) || !File.Exists(runesPath) || !File.Exists(runeIconsPath))
                {
                    await TrySyncItemsAndRunesAsync(latestVersion, itemsPath, itemNameIdsPath, runesPath, runeIconsPath, ct).ConfigureAwait(false);
                }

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
            await TrySyncItemsAndRunesAsync(latestVersion, itemsPath, itemNameIdsPath, runesPath, runeIconsPath, ct).ConfigureAwait(false);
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
        catch (OperationCanceledException)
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
                    await LoadFromCacheAsync(championsPath, summonersPath, itemsPath, itemNameIdsPath, runesPath, runeIconsPath, ct).ConfigureAwait(false);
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

    public string GetItemName(int itemId)
    {
        if (itemId <= 0)
        {
            return string.Empty;
        }

        return _items.TryGetValue(itemId, out var name) ? name : $"Item#{itemId}";
    }

    public string GetRuneName(int runeId)
    {
        if (runeId <= 0)
        {
            return string.Empty;
        }

        return _runes.TryGetValue(runeId, out var name) ? name : $"Rune#{runeId}";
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
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not fetch DataDragon icon for {Champion} ({ImageId}).", championName, imageId);
            return null;
        }
    }

    public async Task<string?> EnsureItemIconAsync(string itemNameOrId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(itemNameOrId))
        {
            return null;
        }

        var clean = itemNameOrId.Split('/')[0].Trim();
        if (!int.TryParse(clean, out var itemId))
        {
            if (_itemNameToId.TryGetValue(clean, out var cachedId))
            {
                // Prefer standard Summoner's Rift item IDs (< 10000) if cache held an Arena/special variant.
                itemId = cachedId >= 10000 && BuiltInItemFallbacks.TryGetValue(clean, out var stdId)
                    ? stdId
                    : cachedId;
            }
            else if (!BuiltInItemFallbacks.TryGetValue(clean, out itemId))
            {
                return null;
            }
        }

        if (itemId <= 0)
        {
            return null;
        }

        var iconsDir = Path.Combine(_cacheDirectory, "icons", "items");
        Directory.CreateDirectory(iconsDir);
        var localPath = Path.Combine(iconsDir, $"{itemId}.png");

        if (File.Exists(localPath) && new FileInfo(localPath).Length > 0)
        {
            return localPath;
        }

        try
        {
            var version = !string.IsNullOrWhiteSpace(_rawVersion) ? _rawVersion : await ResolveVersionForIconsAsync(ct).ConfigureAwait(false);
            var url = $"{BaseUrl}/cdn/{version}/img/item/{itemId}.png";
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
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not fetch DataDragon item icon for {Item} ({ItemId}).", clean, itemId);
            return null;
        }
    }

    public async Task<string?> EnsureRuneIconAsync(string runeNameOrId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(runeNameOrId))
        {
            return null;
        }

        var clean = runeNameOrId.Trim();
        var parenIdx = clean.IndexOf('(');
        if (parenIdx > 0)
        {
            clean = clean[..parenIdx].Trim();
        }

        if (!int.TryParse(clean, out var runeId))
        {
            if (!_runeNameToId.TryGetValue(clean, out runeId) &&
                !BuiltInRuneNameFallbacks.TryGetValue(clean, out runeId))
            {
                return null;
            }
        }

        if (runeId <= 0)
        {
            return null;
        }

        var iconsDir = Path.Combine(_cacheDirectory, "icons", "runes");
        Directory.CreateDirectory(iconsDir);
        var localPath = Path.Combine(iconsDir, $"{runeId}.png");

        if (File.Exists(localPath) && new FileInfo(localPath).Length > 0)
        {
            return localPath;
        }

        if (!_runeIconPaths.TryGetValue(runeId, out var relPath) &&
            !BuiltInRuneIconFallbacks.TryGetValue(runeId, out relPath))
        {
            return null;
        }

        try
        {
            var url = $"{BaseUrl}/cdn/img/{relPath.TrimStart('/')}";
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
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not fetch DataDragon rune icon for {Rune} ({RuneId}).", clean, runeId);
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

    private async Task TrySyncItemsAndRunesAsync(
        string version,
        string itemsPath,
        string itemNameIdsPath,
        string runesPath,
        string runeIconsPath,
        CancellationToken ct)
    {
        try
        {
            var itemJson = await _httpClient
                .GetStringAsync($"{BaseUrl}/cdn/{version}/data/en_US/item.json", ct)
                .ConfigureAwait(false);
            var (itemMap, nameToIdMap) = ParseItemsAndNameMap(itemJson);
            if (itemMap.Count > 0)
            {
                await File.WriteAllTextAsync(itemsPath, JsonSerializer.Serialize(itemMap, JsonOptions), ct).ConfigureAwait(false);
                await File.WriteAllTextAsync(itemNameIdsPath, JsonSerializer.Serialize(nameToIdMap, JsonOptions), ct).ConfigureAwait(false);
                ApplyItemMap(itemMap, nameToIdMap);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Optional item.json sync skipped.");
        }

        try
        {
            var runeJson = await _httpClient
                .GetStringAsync($"{BaseUrl}/cdn/{version}/data/en_US/runesReforged.json", ct)
                .ConfigureAwait(false);
            var (runeMap, runeIconMap) = ParseRunesAndIcons(runeJson);
            if (runeMap.Count > 0)
            {
                await File.WriteAllTextAsync(runesPath, JsonSerializer.Serialize(runeMap, JsonOptions), ct).ConfigureAwait(false);
                await File.WriteAllTextAsync(runeIconsPath, JsonSerializer.Serialize(runeIconMap, JsonOptions), ct).ConfigureAwait(false);
                ApplyRuneMap(runeMap, runeIconMap);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Optional runesReforged.json sync skipped.");
        }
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
        catch (OperationCanceledException)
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
        string itemsPath,
        string itemNameIdsPath,
        string runesPath,
        string runeIconsPath,
        CancellationToken ct)
    {
        var champJson = await File.ReadAllTextAsync(championsPath, ct).ConfigureAwait(false);
        var summonerJson = await File.ReadAllTextAsync(summonersPath, ct).ConfigureAwait(false);

        var champMap = JsonSerializer.Deserialize<Dictionary<int, DataDragonChampionInfo>>(champJson, JsonOptions) ?? [];
        var summonerMap = JsonSerializer.Deserialize<Dictionary<int, string>>(summonerJson, JsonOptions) ?? [];
        ApplyMaps(champMap, summonerMap);

        if (File.Exists(itemsPath))
        {
            var itemJson = await File.ReadAllTextAsync(itemsPath, ct).ConfigureAwait(false);
            var itemMap = JsonSerializer.Deserialize<Dictionary<int, string>>(itemJson, JsonOptions) ?? [];
            Dictionary<string, int>? nameToIdMap = null;
            if (File.Exists(itemNameIdsPath))
            {
                var nameJson = await File.ReadAllTextAsync(itemNameIdsPath, ct).ConfigureAwait(false);
                nameToIdMap = JsonSerializer.Deserialize<Dictionary<string, int>>(nameJson, JsonOptions);
            }
            ApplyItemMap(itemMap, nameToIdMap);
        }

        if (File.Exists(runesPath))
        {
            var runeJson = await File.ReadAllTextAsync(runesPath, ct).ConfigureAwait(false);
            var runeMap = JsonSerializer.Deserialize<Dictionary<int, string>>(runeJson, JsonOptions) ?? [];
            Dictionary<int, string>? iconMap = null;
            if (File.Exists(runeIconsPath))
            {
                var iconJson = await File.ReadAllTextAsync(runeIconsPath, ct).ConfigureAwait(false);
                iconMap = JsonSerializer.Deserialize<Dictionary<int, string>>(iconJson, JsonOptions);
            }
            ApplyRuneMap(runeMap, iconMap);
        }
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

    private void ApplyItemMap(Dictionary<int, string> itemMap, Dictionary<string, int>? nameToIdMap = null)
    {
        _items.Clear();
        _itemNameToId.Clear();
        foreach (var kvp in itemMap)
        {
            _items[kvp.Key] = kvp.Value;
            if (nameToIdMap is null && !string.IsNullOrWhiteSpace(kvp.Value))
            {
                _itemNameToId.TryAdd(kvp.Value, kvp.Key);
            }
        }

        if (nameToIdMap is not null)
        {
            foreach (var kvp in nameToIdMap)
            {
                _itemNameToId[kvp.Key] = kvp.Value;
            }
        }
    }

    private void ApplyRuneMap(Dictionary<int, string> runeMap, Dictionary<int, string>? iconMap = null)
    {
        _runes.Clear();
        _runeNameToId.Clear();
        foreach (var kvp in runeMap)
        {
            _runes[kvp.Key] = kvp.Value;
            if (!string.IsNullOrWhiteSpace(kvp.Value))
            {
                _runeNameToId[kvp.Value] = kvp.Key;
            }
        }

        _runeIconPaths.Clear();
        if (iconMap is not null)
        {
            foreach (var kvp in iconMap)
            {
                _runeIconPaths[kvp.Key] = kvp.Value;
            }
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

    private static (Dictionary<int, string> IdToName, Dictionary<string, int> NameToId) ParseItemsAndNameMap(string json)
    {
        var idToName = new Dictionary<int, string>();
        var nameToId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var dataElement))
        {
            return (idToName, nameToId);
        }

        foreach (var prop in dataElement.EnumerateObject())
        {
            if (!int.TryParse(prop.Name, out var id))
            {
                continue;
            }

            if (!prop.Value.TryGetProperty("name", out var nameProp))
            {
                continue;
            }

            var name = nameProp.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            idToName[id] = name;

            var isSrMap = !prop.Value.TryGetProperty("maps", out var mapsProp) ||
                          !mapsProp.TryGetProperty("11", out var srProp) ||
                          srProp.GetBoolean();
            var isPurchasable = !prop.Value.TryGetProperty("gold", out var goldProp) ||
                                !goldProp.TryGetProperty("purchasable", out var purchProp) ||
                                purchProp.GetBoolean();
            var isOrnnOrSpecial = prop.Value.TryGetProperty("requiredAlly", out _);

            if (isSrMap && isPurchasable && !isOrnnOrSpecial)
            {
                if (!nameToId.TryGetValue(name, out var existingId) ||
                    (id < 10000 && existingId >= 10000) ||
                    (id < 10000 && existingId < 10000))
                {
                    nameToId[name] = id;
                }
            }
            else if (!nameToId.ContainsKey(name))
            {
                nameToId[name] = id;
            }
        }

        return (idToName, nameToId);
    }

    private static (Dictionary<int, string> IdToName, Dictionary<int, string> IdToIcon) ParseRunesAndIcons(string json)
    {
        var idToName = new Dictionary<int, string>();
        var idToIcon = new Dictionary<int, string>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return (idToName, idToIcon);
        }

        foreach (var style in doc.RootElement.EnumerateArray())
        {
            if (style.TryGetProperty("id", out var styleIdProp) &&
                style.TryGetProperty("name", out var styleNameProp))
            {
                var styleId = styleIdProp.GetInt32();
                var styleName = styleNameProp.GetString();
                if (!string.IsNullOrWhiteSpace(styleName))
                {
                    idToName[styleId] = styleName.Trim();
                }

                if (style.TryGetProperty("icon", out var styleIconProp))
                {
                    var icon = styleIconProp.GetString();
                    if (!string.IsNullOrWhiteSpace(icon))
                    {
                        idToIcon[styleId] = icon.Trim();
                    }
                }
            }

            if (!style.TryGetProperty("slots", out var slots) || slots.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var slot in slots.EnumerateArray())
            {
                if (!slot.TryGetProperty("runes", out var runes) || runes.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var rune in runes.EnumerateArray())
                {
                    if (rune.TryGetProperty("id", out var runeIdProp) &&
                        rune.TryGetProperty("name", out var runeNameProp))
                    {
                        var runeId = runeIdProp.GetInt32();
                        var runeName = runeNameProp.GetString();
                        if (!string.IsNullOrWhiteSpace(runeName))
                        {
                            idToName[runeId] = runeName.Trim();
                        }

                        if (rune.TryGetProperty("icon", out var runeIconProp))
                        {
                            var icon = runeIconProp.GetString();
                            if (!string.IsNullOrWhiteSpace(icon))
                            {
                                idToIcon[runeId] = icon.Trim();
                            }
                        }
                    }
                }
            }
        }

        return (idToName, idToIcon);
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
