using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RiftBrief.Core.Engine.RolePrediction;

namespace RiftBrief.Core.Cache;

/// <summary>
/// Layer-1 automatic core cache synchronizing objective DataDragon &amp; Meraki datasets
/// with strict in-RAM schema validation, atomic disk writes, and N-1 / embedded-seed fallback.
/// </summary>
public sealed class CoreCacheSyncService : ICoreDataCache, IChampionPickRateProvider
{
    public const string VersionsUrl = "https://ddragon.leagueoflegends.com/api/versions.json";
    public const string DataDragonChampionsUrlTemplate = "https://ddragon.leagueoflegends.com/cdn/{0}/data/en_US/champion.json";
    public const string DataDragonItemsUrlTemplate = "https://ddragon.leagueoflegends.com/cdn/{0}/data/en_US/item.json";
    public const string MerakiChampionRatesUrl = "https://cdn.merakianalytics.com/riot/lol/resources/latest/en-US/championrates.json";
    public const string MerakiChampionsUrl = "https://cdn.merakianalytics.com/riot/lol/resources/latest/en-US/champions.json";

    public const string MetadataFileName = "metadata.json";
    public const string DataDragonChampionsFileName = "ddragon_champions.json";
    public const string DataDragonItemsFileName = "ddragon_items.json";
    public const string MerakiChampionRatesFileName = "meraki_championrates.json";
    public const string MerakiChampionsFileName = "meraki_champions.json";

    public const string EmbeddedSeedPatchLabel = "embedded-seed";

    private static readonly JsonSerializerOptions MetadataJsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly HttpClient _httpClient;
    private readonly ILogger<CoreCacheSyncService> _logger;
    private readonly string _cacheDirectory;
    private readonly string _profilesVersion;
    private readonly TimeSpan _requestTimeout;
    private readonly SemaphoreSlim _syncGate = new(1, 1);

    private volatile CacheState _state;

    public CoreCacheSyncService(
        HttpClient httpClient,
        ILogger<CoreCacheSyncService> logger,
        string? cacheDirectory = null,
        string profilesVersion = "1.0.0",
        TimeSpan? requestTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(logger);

        _httpClient = httpClient;
        _logger = logger;
        _cacheDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "cache", "core")
            : cacheDirectory;
        _profilesVersion = string.IsNullOrWhiteSpace(profilesVersion)
            ? "1.0.0"
            : profilesVersion.Trim();
        _requestTimeout = requestTimeout.HasValue && requestTimeout.Value > TimeSpan.Zero
            ? requestTimeout.Value
            : TimeSpan.FromSeconds(6);

        var embeddedRates = MerakiChampionPickRateProvider.CreateEmbeddedDefault();
        _state = new CacheState
        {
            Metadata = new CacheMetadata
            {
                ActivePatch = EmbeddedSeedPatchLabel,
                CoreCachePatch = EmbeddedSeedPatchLabel,
                ProfilesVersion = _profilesVersion,
                LastCheckedUtc = DateTimeOffset.UtcNow,
                FallbackActive = true,
                Sources = new Dictionary<string, string>(StringComparer.Ordinal)
            },
            ChampionsById = new Dictionary<int, ChampionBaseStats>(),
            ChampionsByKey = new Dictionary<string, ChampionBaseStats>(StringComparer.OrdinalIgnoreCase),
            ChampionsByName = new Dictionary<string, ChampionBaseStats>(StringComparer.OrdinalIgnoreCase),
            ChampionsByNormalized = new Dictionary<string, ChampionBaseStats>(StringComparer.OrdinalIgnoreCase),
            ItemsById = new Dictionary<int, CachedItemSummary>(),
            PickRates = embeddedRates,
            HasDiskSnapshot = false
        };
    }

    public CacheMetadata Metadata => CloneMetadata(_state.Metadata);

    public string? Patch
    {
        get
        {
            var state = _state;
            return state.PickRates.Patch ?? state.Metadata.CoreCachePatch;
        }
    }

    public ChampionRoleRates? TryGetRates(int championId)
        => _state.PickRates.TryGetRates(championId);

    public ChampionBaseStats? TryGetChampionBaseStats(int championId)
        => championId > 0 && _state.ChampionsById.TryGetValue(championId, out var stats)
            ? stats
            : null;

    public ChampionBaseStats? TryGetChampionBaseStatsByName(string? championNameOrKey)
    {
        if (string.IsNullOrWhiteSpace(championNameOrKey))
        {
            return null;
        }

        var trimmed = championNameOrKey.Trim();
        var state = _state;

        if (state.ChampionsByKey.TryGetValue(trimmed, out var byKey))
        {
            return byKey;
        }

        if (state.ChampionsByName.TryGetValue(trimmed, out var byName))
        {
            return byName;
        }

        var normalized = NormalizeLookupKey(trimmed);
        if (normalized.Length > 0 && state.ChampionsByNormalized.TryGetValue(normalized, out var byNorm))
        {
            return byNorm;
        }

        return null;
    }

    public CachedItemSummary? TryGetItem(int itemId)
        => itemId > 0 && _state.ItemsById.TryGetValue(itemId, out var item)
            ? item
            : null;

    public async Task SyncOnStartupAsync(CancellationToken ct = default)
    {
        await _syncGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await SyncOnStartupCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _syncGate.Release();
        }
    }

    private async Task SyncOnStartupCoreAsync(CancellationToken ct)
    {
        // 1. Load & validate existing local disk snapshot (N or N-1) before any network call.
        var diskState = await TryLoadValidDiskSnapshotAsync(ct).ConfigureAwait(false);
        if (diskState is not null)
        {
            _state = diskState;
        }

        // 2. Fetch latest patch from DataDragon versions.json.
        string latestPatch;
        try
        {
            var versionsJson = await FetchStringWithTimeoutAsync(VersionsUrl, ct).ConfigureAwait(false);
            latestPatch = ParseLatestPatch(versionsJson);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Core cache sync could not fetch or parse versions.json. Keeping active cache patch '{CoreCachePatch}' in fallback mode.",
                _state.Metadata.CoreCachePatch);

            var current = _state;
            var fallbackMetadata = CloneMetadata(current.Metadata);
            fallbackMetadata.ProfilesVersion = _profilesVersion;
            fallbackMetadata.LastCheckedUtc = DateTimeOffset.UtcNow;
            fallbackMetadata.FallbackActive = true;

            _state = current.WithMetadata(fallbackMetadata);
            await TryWriteMetadataBestEffortAsync(fallbackMetadata, ct).ConfigureAwait(false);
            return;
        }

        // 3. Fast path: local disk cache already matches latestPatch and is not in fallback.
        var currentState = _state;
        if (currentState.HasDiskSnapshot &&
            string.Equals(currentState.Metadata.CoreCachePatch, latestPatch, StringComparison.OrdinalIgnoreCase) &&
            !currentState.Metadata.FallbackActive)
        {
            var refreshedMetadata = CloneMetadata(currentState.Metadata);
            refreshedMetadata.ActivePatch = latestPatch;
            refreshedMetadata.ProfilesVersion = _profilesVersion;
            refreshedMetadata.LastCheckedUtc = DateTimeOffset.UtcNow;
            refreshedMetadata.FallbackActive = false;

            _state = currentState.WithMetadata(refreshedMetadata);
            await TryWriteMetadataBestEffortAsync(refreshedMetadata, ct).ConfigureAwait(false);
            return;
        }

        // 4. Patch change, cold start, or previous fallback: download & strictly validate all 4 payloads in RAM first.
        var ddChampionsUrl = string.Format(CultureInfo.InvariantCulture, DataDragonChampionsUrlTemplate, Uri.EscapeDataString(latestPatch));
        var ddItemsUrl = string.Format(CultureInfo.InvariantCulture, DataDragonItemsUrlTemplate, Uri.EscapeDataString(latestPatch));

        try
        {
            var ddChampionsTask = FetchStringWithTimeoutAsync(ddChampionsUrl, ct);
            var ddItemsTask = FetchStringWithTimeoutAsync(ddItemsUrl, ct);
            var merakiRatesTask = FetchStringWithTimeoutAsync(MerakiChampionRatesUrl, ct);
            var merakiChampionsTask = FetchStringWithTimeoutAsync(MerakiChampionsUrl, ct);

            await Task.WhenAll(ddChampionsTask, ddItemsTask, merakiRatesTask, merakiChampionsTask).ConfigureAwait(false);

            var ddChampionsJson = await ddChampionsTask.ConfigureAwait(false);
            var ddItemsJson = await ddItemsTask.ConfigureAwait(false);
            var merakiRatesJson = await merakiRatesTask.ConfigureAwait(false);
            var merakiChampionsJson = await merakiChampionsTask.ConfigureAwait(false);

            // Strict in-RAM validation of all 4 payloads BEFORE touching any file on disk.
            var parsed = ValidateAndBuildPayloadSnapshot(
                ddChampionsJson,
                ddItemsJson,
                merakiRatesJson,
                merakiChampionsJson);

            // All 4 payloads are valid: atomically write all 4 data files first, then metadata.json.
            await AtomicFileWriter.WriteTextAtomicallyAsync(GetFilePath(DataDragonChampionsFileName), ddChampionsJson, ct).ConfigureAwait(false);
            await AtomicFileWriter.WriteTextAtomicallyAsync(GetFilePath(DataDragonItemsFileName), ddItemsJson, ct).ConfigureAwait(false);
            await AtomicFileWriter.WriteTextAtomicallyAsync(GetFilePath(MerakiChampionRatesFileName), merakiRatesJson, ct).ConfigureAwait(false);
            await AtomicFileWriter.WriteTextAtomicallyAsync(GetFilePath(MerakiChampionsFileName), merakiChampionsJson, ct).ConfigureAwait(false);

            var newMetadata = new CacheMetadata
            {
                ActivePatch = latestPatch,
                CoreCachePatch = latestPatch,
                ProfilesVersion = _profilesVersion,
                LastCheckedUtc = DateTimeOffset.UtcNow,
                FallbackActive = false,
                Sources = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ddragon_champions"] = ddChampionsUrl,
                    ["ddragon_items"] = ddItemsUrl,
                    ["meraki_championrates"] = MerakiChampionRatesUrl,
                    ["meraki_champions"] = MerakiChampionsUrl
                }
            };

            var metadataJson = JsonSerializer.Serialize(newMetadata, MetadataJsonOptions);
            await AtomicFileWriter.WriteTextAtomicallyAsync(GetFilePath(MetadataFileName), metadataJson, ct).ConfigureAwait(false);

            _state = CreateCacheState(newMetadata, parsed, hasDiskSnapshot: true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Core cache sync failed for patch '{LatestPatch}'. Preserving N-1 cache '{CoreCachePatch}' without overwriting data files.",
                latestPatch,
                currentState.Metadata.CoreCachePatch);

            var fallbackMetadata = CloneMetadata(currentState.Metadata);
            fallbackMetadata.ActivePatch = latestPatch;
            fallbackMetadata.ProfilesVersion = _profilesVersion;
            fallbackMetadata.LastCheckedUtc = DateTimeOffset.UtcNow;
            fallbackMetadata.FallbackActive = true;

            _state = currentState.WithMetadata(fallbackMetadata);
            await TryWriteMetadataBestEffortAsync(fallbackMetadata, ct).ConfigureAwait(false);
        }
    }

    private async Task<CacheState?> TryLoadValidDiskSnapshotAsync(CancellationToken ct)
    {
        var metadataPath = GetFilePath(MetadataFileName);
        var ddChampionsPath = GetFilePath(DataDragonChampionsFileName);
        var ddItemsPath = GetFilePath(DataDragonItemsFileName);
        var merakiRatesPath = GetFilePath(MerakiChampionRatesFileName);
        var merakiChampionsPath = GetFilePath(MerakiChampionsFileName);

        if (!File.Exists(metadataPath) ||
            !File.Exists(ddChampionsPath) ||
            !File.Exists(ddItemsPath) ||
            !File.Exists(merakiRatesPath) ||
            !File.Exists(merakiChampionsPath))
        {
            return null;
        }

        try
        {
            var metadataJson = await File.ReadAllTextAsync(metadataPath, ct).ConfigureAwait(false);
            var metadata = JsonSerializer.Deserialize<CacheMetadata>(metadataJson);
            if (metadata is null || string.IsNullOrWhiteSpace(metadata.CoreCachePatch))
            {
                return null;
            }

            var ddChampionsJson = await File.ReadAllTextAsync(ddChampionsPath, ct).ConfigureAwait(false);
            var ddItemsJson = await File.ReadAllTextAsync(ddItemsPath, ct).ConfigureAwait(false);
            var merakiRatesJson = await File.ReadAllTextAsync(merakiRatesPath, ct).ConfigureAwait(false);
            var merakiChampionsJson = await File.ReadAllTextAsync(merakiChampionsPath, ct).ConfigureAwait(false);

            var parsed = ValidateAndBuildPayloadSnapshot(
                ddChampionsJson,
                ddItemsJson,
                merakiRatesJson,
                merakiChampionsJson);

            metadata.Sources ??= new Dictionary<string, string>(StringComparer.Ordinal);
            metadata.ProfilesVersion = _profilesVersion;

            return CreateCacheState(metadata, parsed, hasDiskSnapshot: true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Local core cache in '{CacheDirectory}' is missing or invalid; falling back to embedded seed until sync succeeds.", _cacheDirectory);
            return null;
        }
    }

    private async Task<string> FetchStringWithTimeoutAsync(string url, CancellationToken ct)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linkedCts.CancelAfter(_requestTimeout);

        using var response = await _httpClient
            .GetAsync(url, HttpCompletionOption.ResponseContentRead, linkedCts.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadAsStringAsync(linkedCts.Token).ConfigureAwait(false);
    }

    private async Task TryWriteMetadataBestEffortAsync(CacheMetadata metadata, CancellationToken ct)
    {
        try
        {
            var json = JsonSerializer.Serialize(metadata, MetadataJsonOptions);
            await AtomicFileWriter.WriteTextAtomicallyAsync(GetFilePath(MetadataFileName), json, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist core cache metadata.json to '{CacheDirectory}'.", _cacheDirectory);
        }
    }

    private string GetFilePath(string fileName) => Path.Combine(_cacheDirectory, fileName);

    private static string ParseLatestPatch(string versionsJson)
    {
        if (string.IsNullOrWhiteSpace(versionsJson))
        {
            throw new FormatException("DataDragon versions.json payload is empty.");
        }

        using var doc = JsonDocument.Parse(versionsJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
        {
            throw new FormatException("DataDragon versions.json must be a non-empty JSON array.");
        }

        var first = doc.RootElement[0];
        if (first.ValueKind != JsonValueKind.String)
        {
            throw new FormatException("DataDragon versions.json first entry must be a string.");
        }

        var latestPatch = first.GetString()?.Trim();
        if (string.IsNullOrWhiteSpace(latestPatch))
        {
            throw new FormatException("DataDragon versions.json first entry is empty.");
        }

        return latestPatch;
    }

    private static ParsedPayloadSnapshot ValidateAndBuildPayloadSnapshot(
        string ddChampionsJson,
        string ddItemsJson,
        string merakiRatesJson,
        string merakiChampionsJson)
    {
        var merakiResources = ParseAndValidateMerakiChampions(merakiChampionsJson);
        var champions = ParseAndValidateDataDragonChampions(ddChampionsJson, merakiResources);
        var items = ParseAndValidateDataDragonItems(ddItemsJson);
        var pickRates = ParseAndValidateMerakiChampionRates(merakiRatesJson);

        return new ParsedPayloadSnapshot(champions, items, pickRates);
    }

    private static MerakiResourceLookup ParseAndValidateMerakiChampions(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new FormatException("Meraki champions.json payload is empty.");
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("Meraki champions.json root must be a JSON object.");
        }

        var byId = new Dictionary<int, string>();
        var byKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var validCount = 0;

        foreach (var entry in root.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var champObj = entry.Value;
            var name = TryGetNonEmptyString(champObj, "name");
            if (name is null)
            {
                continue;
            }

            var hasId = TryGetChampionId(champObj, "id", out var champId);
            var key = TryGetNonEmptyString(champObj, "key");
            if (!hasId && key is null)
            {
                continue;
            }

            validCount++;

            var resource = TryGetNonEmptyString(champObj, "resource");
            if (resource is not null)
            {
                if (hasId)
                {
                    byId[champId] = resource;
                }

                if (key is not null)
                {
                    byKey[key] = resource;
                }
            }
        }

        if (validCount < 1)
        {
            throw new FormatException("Meraki champions.json must contain at least one valid champion entry.");
        }

        return new MerakiResourceLookup(byId, byKey);
    }

    private static List<ChampionBaseStats> ParseAndValidateDataDragonChampions(
        string json,
        MerakiResourceLookup merakiResources)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new FormatException("DataDragon champion.json payload is empty.");
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("data", out var dataElement) ||
            dataElement.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("DataDragon champion.json must contain a root 'data' object.");
        }

        var champions = new List<ChampionBaseStats>();

        foreach (var entry in dataElement.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var champObj = entry.Value;
            if (!TryGetChampionId(champObj, "key", out var championId))
            {
                continue;
            }

            var id = TryGetNonEmptyString(champObj, "id");
            var name = TryGetNonEmptyString(champObj, "name");
            if (id is null || name is null)
            {
                continue;
            }

            if (!champObj.TryGetProperty("stats", out var statsObj) || statsObj.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (!TryGetFiniteDouble(statsObj, "hp", out var baseHp) || baseHp <= 0.0 ||
                !TryGetFiniteDouble(statsObj, "attackrange", out var attackRange) || attackRange <= 0.0)
            {
                continue;
            }

            var hpPerLevel = GetFiniteDoubleOrDefault(statsObj, "hpperlevel");
            var baseArmor = GetFiniteDoubleOrDefault(statsObj, "armor");
            var armorPerLevel = GetFiniteDoubleOrDefault(statsObj, "armorperlevel");
            var baseSpellBlock = GetFiniteDoubleOrDefault(statsObj, "spellblock");
            var spellBlockPerLevel = GetFiniteDoubleOrDefault(statsObj, "spellblockperlevel");
            var baseMoveSpeed = GetFiniteDoubleOrDefault(statsObj, "movespeed");
            var baseAttackDamage = GetFiniteDoubleOrDefault(statsObj, "attackdamage");
            var attackDamagePerLevel = GetFiniteDoubleOrDefault(statsObj, "attackdamageperlevel");
            var baseAttackSpeed = GetFiniteDoubleOrDefault(statsObj, "attackspeed");
            var tags = ReadStringArray(champObj, "tags");

            var resourceType = TryGetNonEmptyString(champObj, "partype");
            if (resourceType is null)
            {
                if (!merakiResources.ById.TryGetValue(championId, out resourceType))
                {
                    merakiResources.ByKey.TryGetValue(id, out resourceType);
                }
            }

            champions.Add(new ChampionBaseStats(
                ChampionId: championId,
                Key: id,
                Name: name,
                AttackRange: attackRange,
                BaseHp: baseHp,
                HpPerLevel: hpPerLevel,
                BaseArmor: baseArmor,
                ArmorPerLevel: armorPerLevel,
                BaseSpellBlock: baseSpellBlock,
                SpellBlockPerLevel: spellBlockPerLevel,
                BaseMoveSpeed: baseMoveSpeed,
                BaseAttackDamage: baseAttackDamage,
                AttackDamagePerLevel: attackDamagePerLevel,
                BaseAttackSpeed: baseAttackSpeed,
                Tags: tags,
                ResourceType: resourceType ?? string.Empty));
        }

        if (champions.Count < 1)
        {
            throw new FormatException("DataDragon champion.json must contain at least one valid champion entry.");
        }

        return champions;
    }

    private static Dictionary<int, CachedItemSummary> ParseAndValidateDataDragonItems(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new FormatException("DataDragon item.json payload is empty.");
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("data", out var dataElement) ||
            dataElement.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("DataDragon item.json must contain a root 'data' object.");
        }

        var items = new Dictionary<int, CachedItemSummary>();

        foreach (var entry in dataElement.EnumerateObject())
        {
            if (!int.TryParse(entry.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var itemId) ||
                itemId <= 0 ||
                entry.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var itemObj = entry.Value;
            var name = TryGetNonEmptyString(itemObj, "name");
            if (name is null)
            {
                continue;
            }

            var totalGold = 0;
            var purchasable = false;
            if (itemObj.TryGetProperty("gold", out var goldObj) && goldObj.ValueKind == JsonValueKind.Object)
            {
                if (goldObj.TryGetProperty("total", out var totalProp) &&
                    totalProp.ValueKind == JsonValueKind.Number &&
                    totalProp.TryGetInt32(out var parsedTotal))
                {
                    totalGold = parsedTotal;
                }

                if (goldObj.TryGetProperty("purchasable", out var purchasableProp) &&
                    (purchasableProp.ValueKind == JsonValueKind.True || purchasableProp.ValueKind == JsonValueKind.False))
                {
                    purchasable = purchasableProp.GetBoolean();
                }
            }

            var tags = ReadStringArray(itemObj, "tags");
            items[itemId] = new CachedItemSummary(
                ItemId: itemId,
                Name: name,
                TotalGold: totalGold,
                Purchasable: purchasable,
                Tags: tags);
        }

        if (items.Count < 1)
        {
            throw new FormatException("DataDragon item.json must contain at least one valid item entry.");
        }

        return items;
    }

    private static MerakiChampionPickRateProvider ParseAndValidateMerakiChampionRates(string json)
    {
        var provider = MerakiChampionPickRateProvider.FromJson(json);

        using var doc = JsonDocument.Parse(json);
        var dataElement = doc.RootElement.GetProperty("data");
        var hasPositiveRate = false;

        foreach (var champProp in dataElement.EnumerateObject())
        {
            if (int.TryParse(champProp.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var championId) &&
                championId > 0)
            {
                var rates = provider.TryGetRates(championId);
                if (rates is not null && rates.TotalRate > 0.0)
                {
                    hasPositiveRate = true;
                    break;
                }
            }
        }

        if (!hasPositiveRate)
        {
            throw new FormatException("Meraki championrates.json must contain at least one champion with TotalRate > 0.");
        }

        return provider;
    }

    private static CacheState CreateCacheState(
        CacheMetadata metadata,
        ParsedPayloadSnapshot parsed,
        bool hasDiskSnapshot)
    {
        var byId = new Dictionary<int, ChampionBaseStats>(parsed.Champions.Count);
        var byKey = new Dictionary<string, ChampionBaseStats>(parsed.Champions.Count, StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, ChampionBaseStats>(parsed.Champions.Count, StringComparer.OrdinalIgnoreCase);
        var byNormalized = new Dictionary<string, ChampionBaseStats>(parsed.Champions.Count * 2, StringComparer.OrdinalIgnoreCase);

        foreach (var champ in parsed.Champions)
        {
            byId[champ.ChampionId] = champ;
            byKey[champ.Key] = champ;
            byName[champ.Name] = champ;

            var normalizedKey = NormalizeLookupKey(champ.Key);
            if (normalizedKey.Length > 0)
            {
                byNormalized[normalizedKey] = champ;
            }

            var normalizedName = NormalizeLookupKey(champ.Name);
            if (normalizedName.Length > 0)
            {
                byNormalized[normalizedName] = champ;
            }
        }

        return new CacheState
        {
            Metadata = CloneMetadata(metadata),
            ChampionsById = byId,
            ChampionsByKey = byKey,
            ChampionsByName = byName,
            ChampionsByNormalized = byNormalized,
            ItemsById = parsed.Items,
            PickRates = parsed.PickRates,
            HasDiskSnapshot = hasDiskSnapshot
        };
    }

    private static CacheMetadata CloneMetadata(CacheMetadata source)
    {
        return new CacheMetadata
        {
            ActivePatch = source.ActivePatch,
            CoreCachePatch = source.CoreCachePatch,
            ProfilesVersion = source.ProfilesVersion,
            LastCheckedUtc = source.LastCheckedUtc,
            FallbackActive = source.FallbackActive,
            Sources = source.Sources is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(source.Sources, StringComparer.Ordinal)
        };
    }

    private static string NormalizeLookupKey(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return sb.ToString();
    }

    private static bool TryGetChampionId(JsonElement obj, string propertyName, out int championId)
    {
        championId = 0;
        if (!obj.TryGetProperty(propertyName, out var prop))
        {
            return false;
        }

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var numId) && numId > 0)
        {
            championId = numId;
            return true;
        }

        if (prop.ValueKind == JsonValueKind.String &&
            int.TryParse(prop.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var strId) &&
            strId > 0)
        {
            championId = strId;
            return true;
        }

        return false;
    }

    private static string? TryGetNonEmptyString(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var value = prop.GetString()?.Trim();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static bool TryGetFiniteDouble(JsonElement obj, string propertyName, out double value)
    {
        value = 0.0;
        if (!obj.TryGetProperty(propertyName, out var prop) ||
            prop.ValueKind != JsonValueKind.Number ||
            !prop.TryGetDouble(out var parsed) ||
            !double.IsFinite(parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static double GetFiniteDoubleOrDefault(JsonElement obj, string propertyName)
        => TryGetFiniteDouble(obj, propertyName, out var value) ? value : 0.0;

    private static IReadOnlyList<string> ReadStringArray(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        var list = new List<string>();
        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var str = item.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(str))
                {
                    list.Add(str);
                }
            }
        }

        return list.Count == 0 ? Array.Empty<string>() : list.ToArray();
    }

    private sealed record MerakiResourceLookup(
        IReadOnlyDictionary<int, string> ById,
        IReadOnlyDictionary<string, string> ByKey);

    private sealed record ParsedPayloadSnapshot(
        List<ChampionBaseStats> Champions,
        Dictionary<int, CachedItemSummary> Items,
        MerakiChampionPickRateProvider PickRates);

    private sealed class CacheState
    {
        public required CacheMetadata Metadata { get; init; }
        public required IReadOnlyDictionary<int, ChampionBaseStats> ChampionsById { get; init; }
        public required IReadOnlyDictionary<string, ChampionBaseStats> ChampionsByKey { get; init; }
        public required IReadOnlyDictionary<string, ChampionBaseStats> ChampionsByName { get; init; }
        public required IReadOnlyDictionary<string, ChampionBaseStats> ChampionsByNormalized { get; init; }
        public required IReadOnlyDictionary<int, CachedItemSummary> ItemsById { get; init; }
        public required MerakiChampionPickRateProvider PickRates { get; init; }
        public required bool HasDiskSnapshot { get; init; }

        public CacheState WithMetadata(CacheMetadata metadata) => new()
        {
            Metadata = CloneMetadata(metadata),
            ChampionsById = ChampionsById,
            ChampionsByKey = ChampionsByKey,
            ChampionsByName = ChampionsByName,
            ChampionsByNormalized = ChampionsByNormalized,
            ItemsById = ItemsById,
            PickRates = PickRates,
            HasDiskSnapshot = HasDiskSnapshot
        };
    }
}
