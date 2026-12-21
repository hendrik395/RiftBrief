using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using RiftBrief.Core.Cache;
using RiftBrief.Core.Engine.RolePrediction;

namespace RiftBrief.Core.Tests;

public sealed class CoreCacheSyncServiceTests : IDisposable
{
    private readonly string _tempDir;

    public CoreCacheSyncServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"riftbrief-corecache-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public async Task SyncOnStartupAsync_ColdStart_ValidatesAndWritesAllFilesAtomicallyAndUpdatesMetadata()
    {
        const string patch = "16.25.1";
        var handler = new StubHttpMessageHandler(CreatePatchResponses(patch, aatroxHp: 650, cleaverGold: 3000));
        using var httpClient = new HttpClient(handler);

        var service = new CoreCacheSyncService(
            httpClient,
            NullLogger<CoreCacheSyncService>.Instance,
            cacheDirectory: _tempDir,
            profilesVersion: "1.2.3");

        await service.SyncOnStartupAsync();

        // All 5 files exist and zero .tmp leftovers remain.
        Assert.True(File.Exists(Path.Combine(_tempDir, CoreCacheSyncService.MetadataFileName)));
        Assert.True(File.Exists(Path.Combine(_tempDir, CoreCacheSyncService.DataDragonChampionsFileName)));
        Assert.True(File.Exists(Path.Combine(_tempDir, CoreCacheSyncService.DataDragonItemsFileName)));
        Assert.True(File.Exists(Path.Combine(_tempDir, CoreCacheSyncService.MerakiChampionRatesFileName)));
        Assert.True(File.Exists(Path.Combine(_tempDir, CoreCacheSyncService.MerakiChampionsFileName)));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));

        // Verify metadata.json schema keys & values.
        var metadataJson = await File.ReadAllTextAsync(Path.Combine(_tempDir, CoreCacheSyncService.MetadataFileName));
        using var doc = JsonDocument.Parse(metadataJson);
        var root = doc.RootElement;

        Assert.Equal(patch, root.GetProperty("active_patch").GetString());
        Assert.Equal(patch, root.GetProperty("core_cache_patch").GetString());
        Assert.Equal("1.2.3", root.GetProperty("profiles_version").GetString());
        Assert.True(root.TryGetProperty("last_checked_utc", out var checkedProp) && checkedProp.GetDateTimeOffset() > DateTimeOffset.MinValue);
        Assert.False(root.GetProperty("fallback_active").GetBoolean());
        var sources = root.GetProperty("sources");
        Assert.Equal(4, sources.EnumerateObject().Count());

        // Verify in-memory lookups (by ID, Key, Name, and alphanumeric normalized name).
        var leeById = service.TryGetChampionBaseStats(64);
        Assert.NotNull(leeById);
        Assert.Equal("LeeSin", leeById.Key);
        Assert.Equal("Lee Sin", leeById.Name);
        Assert.Equal("Energy", leeById.ResourceType);
        Assert.Equal(125, leeById.AttackRange);

        Assert.Equal(64, service.TryGetChampionBaseStatsByName("LeeSin")?.ChampionId);
        Assert.Equal(64, service.TryGetChampionBaseStatsByName("Lee Sin")?.ChampionId);
        Assert.Equal(64, service.TryGetChampionBaseStatsByName("lee-sin")?.ChampionId);

        // Verify Meraki resource fallback when DataDragon partype is empty (Aatrox).
        var aatrox = service.TryGetChampionBaseStats(266);
        Assert.NotNull(aatrox);
        Assert.Equal("BLOOD_WELL", aatrox.ResourceType);
        Assert.Equal(650, aatrox.BaseHp);

        // Verify item lookup.
        var cleaver = service.TryGetItem(3071);
        Assert.NotNull(cleaver);
        Assert.Equal("Black Cleaver", cleaver.Name);
        Assert.Equal(3000, cleaver.TotalGold);
        Assert.True(cleaver.Purchasable);

        // Verify IChampionPickRateProvider + RolePredictionEngine integration.
        var leeRates = service.TryGetRates(64);
        Assert.NotNull(leeRates);
        Assert.True(leeRates.Jungle > 90.0);

        var prediction = RolePredictionEngine.Predict(new[] { 266, 64, 103, 222, 412 }, service);
        Assert.Equal(DraftRole.Top, prediction.Assignments[0].AssignedRole);
        Assert.Equal(DraftRole.Jungle, prediction.Assignments[1].AssignedRole);
        Assert.Equal(DraftRole.Mid, prediction.Assignments[2].AssignedRole);
        Assert.Equal(DraftRole.Adc, prediction.Assignments[3].AssignedRole);
        Assert.Equal(DraftRole.Support, prediction.Assignments[4].AssignedRole);
    }

    [Fact]
    public async Task SyncOnStartupAsync_WhenPatchUnchanged_SkipsPayloadDownloadsAndUpdatesLastChecked()
    {
        const string patch = "16.25.1";

        // Initial cold start populates cache on disk.
        var seedHandler = new StubHttpMessageHandler(CreatePatchResponses(patch, aatroxHp: 650, cleaverGold: 3000));
        using var seedHttpClient = new HttpClient(seedHandler);
        var seedService = new CoreCacheSyncService(seedHttpClient, NullLogger<CoreCacheSyncService>.Instance, _tempDir);
        await seedService.SyncOnStartupAsync();
        var firstCheckedUtc = seedService.Metadata.LastCheckedUtc;

        await Task.Delay(25);

        // Restart with a handler that only serves versions.json (any payload download would fail).
        var restartHandler = new StubHttpMessageHandler(new Dictionary<string, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>>
        {
            [CoreCacheSyncService.VersionsUrl] = (_, _) => Task.FromResult(JsonResponse($"[\"{patch}\", \"16.24.1\"]"))
        });
        using var restartHttpClient = new HttpClient(restartHandler);
        var restartedService = new CoreCacheSyncService(restartHttpClient, NullLogger<CoreCacheSyncService>.Instance, _tempDir);

        await restartedService.SyncOnStartupAsync();

        var requestedUrls = restartHandler.RequestedUrls.ToArray();
        Assert.Single(requestedUrls);
        Assert.Equal(CoreCacheSyncService.VersionsUrl, requestedUrls[0]);
        Assert.Equal(patch, restartedService.Metadata.ActivePatch);
        Assert.Equal(patch, restartedService.Metadata.CoreCachePatch);
        Assert.False(restartedService.Metadata.FallbackActive);
        Assert.True(restartedService.Metadata.LastCheckedUtc >= firstCheckedUtc);
        Assert.Equal(650, restartedService.TryGetChampionBaseStats(266)?.BaseHp);
        Assert.Equal(3000, restartedService.TryGetItem(3071)?.TotalGold);
    }

    [Fact]
    public async Task SyncOnStartupAsync_PatchChangeDetected_UpgradesCacheFromNMinus1ToN()
    {
        // Populate N-1 cache (16.24.1).
        var nMinus1Handler = new StubHttpMessageHandler(CreatePatchResponses("16.24.1", aatroxHp: 650, cleaverGold: 3000));
        using var nMinus1Client = new HttpClient(nMinus1Handler);
        var nMinus1Service = new CoreCacheSyncService(nMinus1Client, NullLogger<CoreCacheSyncService>.Instance, _tempDir);
        await nMinus1Service.SyncOnStartupAsync();
        Assert.Equal("16.24.1", nMinus1Service.Metadata.CoreCachePatch);
        Assert.Equal(650, nMinus1Service.TryGetChampionBaseStats(266)?.BaseHp);

        // Upgrade to N (16.25.1).
        var nHandler = new StubHttpMessageHandler(CreatePatchResponses("16.25.1", aatroxHp: 685, cleaverGold: 3100));
        using var nClient = new HttpClient(nHandler);
        var upgradedService = new CoreCacheSyncService(nClient, NullLogger<CoreCacheSyncService>.Instance, _tempDir);
        await upgradedService.SyncOnStartupAsync();

        Assert.Equal("16.25.1", upgradedService.Metadata.ActivePatch);
        Assert.Equal("16.25.1", upgradedService.Metadata.CoreCachePatch);
        Assert.False(upgradedService.Metadata.FallbackActive);
        Assert.Equal(685, upgradedService.TryGetChampionBaseStats(266)?.BaseHp);
        Assert.Equal(3100, upgradedService.TryGetItem(3071)?.TotalGold);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact]
    public async Task SyncOnStartupAsync_CorruptMerakiJsonOnPatchDay_PreservesNMinus1CacheAndSetsFallbackActive()
    {
        // Seed valid N-1 cache (16.24.1).
        var nMinus1Handler = new StubHttpMessageHandler(CreatePatchResponses("16.24.1", aatroxHp: 650, cleaverGold: 3000));
        using var nMinus1Client = new HttpClient(nMinus1Handler);
        var seedService = new CoreCacheSyncService(nMinus1Client, NullLogger<CoreCacheSyncService>.Instance, _tempDir);
        await seedService.SyncOnStartupAsync();

        var ddChampionsBefore = await File.ReadAllTextAsync(Path.Combine(_tempDir, CoreCacheSyncService.DataDragonChampionsFileName));
        var ddItemsBefore = await File.ReadAllTextAsync(Path.Combine(_tempDir, CoreCacheSyncService.DataDragonItemsFileName));
        var merakiRatesBefore = await File.ReadAllTextAsync(Path.Combine(_tempDir, CoreCacheSyncService.MerakiChampionRatesFileName));
        var merakiChampsBefore = await File.ReadAllTextAsync(Path.Combine(_tempDir, CoreCacheSyncService.MerakiChampionsFileName));

        // Patch day (16.25.1): Meraki championrates.json is truncated/corrupt.
        var patchDayResponses = CreatePatchResponses("16.25.1", aatroxHp: 700, cleaverGold: 3200);
        patchDayResponses[CoreCacheSyncService.MerakiChampionRatesUrl] =
            (_, _) => Task.FromResult(JsonResponse("{\"patch\": \"16.25.1\", \"data\": { \"266\": { \"TOP\": "));

        var patchDayHandler = new StubHttpMessageHandler(patchDayResponses);
        using var patchDayClient = new HttpClient(patchDayHandler);
        var service = new CoreCacheSyncService(patchDayClient, NullLogger<CoreCacheSyncService>.Instance, _tempDir);

        // Must never throw.
        await service.SyncOnStartupAsync();

        // N-1 data files on disk must remain byte-for-byte untouched.
        Assert.Equal(ddChampionsBefore, await File.ReadAllTextAsync(Path.Combine(_tempDir, CoreCacheSyncService.DataDragonChampionsFileName)));
        Assert.Equal(ddItemsBefore, await File.ReadAllTextAsync(Path.Combine(_tempDir, CoreCacheSyncService.DataDragonItemsFileName)));
        Assert.Equal(merakiRatesBefore, await File.ReadAllTextAsync(Path.Combine(_tempDir, CoreCacheSyncService.MerakiChampionRatesFileName)));
        Assert.Equal(merakiChampsBefore, await File.ReadAllTextAsync(Path.Combine(_tempDir, CoreCacheSyncService.MerakiChampionsFileName)));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));

        // In-memory data must still reflect N-1 (16.24.1).
        Assert.Equal(650, service.TryGetChampionBaseStats(266)?.BaseHp);
        Assert.Equal(3000, service.TryGetItem(3071)?.TotalGold);
        Assert.NotNull(service.TryGetRates(266));

        // Metadata must report active_patch = 16.25.1, core_cache_patch = 16.24.1, fallback_active = true.
        Assert.Equal("16.25.1", service.Metadata.ActivePatch);
        Assert.Equal("16.24.1", service.Metadata.CoreCachePatch);
        Assert.True(service.Metadata.FallbackActive);

        var metadataJson = await File.ReadAllTextAsync(Path.Combine(_tempDir, CoreCacheSyncService.MetadataFileName));
        using var doc = JsonDocument.Parse(metadataJson);
        Assert.Equal("16.25.1", doc.RootElement.GetProperty("active_patch").GetString());
        Assert.Equal("16.24.1", doc.RootElement.GetProperty("core_cache_patch").GetString());
        Assert.True(doc.RootElement.GetProperty("fallback_active").GetBoolean());
    }

    [Fact]
    public async Task SyncOnStartupAsync_OfflineStart_WithExistingCacheAndWithoutCache_NeverBlocksOrThrows()
    {
        // 1. Cold start offline (network error) -> falls back to embedded seed without throwing.
        var emptyDir = Path.Combine(_tempDir, "cold-offline");
        var offlineHandler = new StubHttpMessageHandler(new Dictionary<string, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>>
        {
            [CoreCacheSyncService.VersionsUrl] = (_, _) => throw new HttpRequestException("Network unreachable")
        });
        using var offlineClient = new HttpClient(offlineHandler);
        var coldOfflineService = new CoreCacheSyncService(offlineClient, NullLogger<CoreCacheSyncService>.Instance, emptyDir);

        await coldOfflineService.SyncOnStartupAsync();

        Assert.Equal(CoreCacheSyncService.EmbeddedSeedPatchLabel, coldOfflineService.Metadata.CoreCachePatch);
        Assert.True(coldOfflineService.Metadata.FallbackActive);
        Assert.NotNull(coldOfflineService.TryGetRates(64)); // Embedded seed remains active.

        // 2. Cold start with hanging endpoint -> per-request timeout prevents blocking.
        var timeoutDir = Path.Combine(_tempDir, "cold-timeout");
        var slowHandler = new StubHttpMessageHandler(new Dictionary<string, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>>
        {
            [CoreCacheSyncService.VersionsUrl] = async (_, token) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(10), token);
                return JsonResponse("[\"16.25.1\"]");
            }
        });
        using var slowClient = new HttpClient(slowHandler);
        var timeoutService = new CoreCacheSyncService(
            slowClient,
            NullLogger<CoreCacheSyncService>.Instance,
            timeoutDir,
            requestTimeout: TimeSpan.FromMilliseconds(150));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await timeoutService.SyncOnStartupAsync();
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"Expected bounded timeout, elapsed={sw.Elapsed}");
        Assert.Equal(CoreCacheSyncService.EmbeddedSeedPatchLabel, timeoutService.Metadata.CoreCachePatch);
        Assert.True(timeoutService.Metadata.FallbackActive);

        // 3. Offline start with existing N-1 disk cache -> keeps N-1 cache intact and sets FallbackActive.
        var warmDir = Path.Combine(_tempDir, "warm-offline");
        var seedHandler = new StubHttpMessageHandler(CreatePatchResponses("16.24.1", aatroxHp: 650, cleaverGold: 3000));
        using var seedClient = new HttpClient(seedHandler);
        var seedService = new CoreCacheSyncService(seedClient, NullLogger<CoreCacheSyncService>.Instance, warmDir);
        await seedService.SyncOnStartupAsync();

        var warmOfflineService = new CoreCacheSyncService(offlineClient, NullLogger<CoreCacheSyncService>.Instance, warmDir);
        await warmOfflineService.SyncOnStartupAsync();

        Assert.Equal("16.24.1", warmOfflineService.Metadata.CoreCachePatch);
        Assert.True(warmOfflineService.Metadata.FallbackActive);
        Assert.Equal(650, warmOfflineService.TryGetChampionBaseStats(266)?.BaseHp);
        Assert.Equal(3000, warmOfflineService.TryGetItem(3071)?.TotalGold);
    }

    private static Dictionary<string, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> CreatePatchResponses(
        string patch,
        double aatroxHp,
        int cleaverGold)
    {
        var ddChampUrl = string.Format(CoreCacheSyncService.DataDragonChampionsUrlTemplate, patch);
        var ddItemUrl = string.Format(CoreCacheSyncService.DataDragonItemsUrlTemplate, patch);

        return new Dictionary<string, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>>(StringComparer.Ordinal)
        {
            [CoreCacheSyncService.VersionsUrl] = (_, _) => Task.FromResult(JsonResponse($"[\"{patch}\", \"16.24.0\"]")),
            [ddChampUrl] = (_, _) => Task.FromResult(JsonResponse(BuildDataDragonChampionsJson(patch, aatroxHp))),
            [ddItemUrl] = (_, _) => Task.FromResult(JsonResponse(BuildDataDragonItemsJson(cleaverGold))),
            [CoreCacheSyncService.MerakiChampionRatesUrl] = (_, _) => Task.FromResult(JsonResponse(BuildMerakiRatesJson(patch))),
            [CoreCacheSyncService.MerakiChampionsUrl] = (_, _) => Task.FromResult(JsonResponse(BuildMerakiChampionsJson()))
        };
    }

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK) => new(status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private static string BuildDataDragonChampionsJson(string patch, double aatroxHp) => $$"""
    {
      "type": "champion",
      "version": "{{patch}}",
      "data": {
        "Aatrox": {
          "id": "Aatrox",
          "key": "266",
          "name": "Aatrox",
          "partype": "",
          "tags": ["Fighter"],
          "stats": {
            "hp": {{aatroxHp.ToString(CultureInfo.InvariantCulture)}},
            "hpperlevel": 114,
            "armor": 38,
            "armorperlevel": 4.8,
            "spellblock": 32,
            "spellblockperlevel": 2.05,
            "movespeed": 345,
            "attackrange": 175,
            "attackdamage": 60,
            "attackdamageperlevel": 5,
            "attackspeed": 0.651
          }
        },
        "LeeSin": {
          "id": "LeeSin",
          "key": "64",
          "name": "Lee Sin",
          "partype": "Energy",
          "tags": ["Fighter", "Assassin"],
          "stats": {
            "hp": 645,
            "hpperlevel": 105,
            "armor": 36,
            "armorperlevel": 4.9,
            "spellblock": 32,
            "spellblockperlevel": 2.05,
            "movespeed": 345,
            "attackrange": 125,
            "attackdamage": 66,
            "attackdamageperlevel": 3.7,
            "attackspeed": 0.651
          }
        },
        "Ahri": {
          "id": "Ahri",
          "key": "103",
          "name": "Ahri",
          "partype": "Mana",
          "tags": ["Mage", "Assassin"],
          "stats": {
            "hp": 590,
            "hpperlevel": 104,
            "armor": 21,
            "armorperlevel": 4.7,
            "spellblock": 30,
            "spellblockperlevel": 1.3,
            "movespeed": 330,
            "attackrange": 550,
            "attackdamage": 53,
            "attackdamageperlevel": 3,
            "attackspeed": 0.668
          }
        },
        "Jinx": {
          "id": "Jinx",
          "key": "222",
          "name": "Jinx",
          "partype": "Mana",
          "tags": ["Marksman"],
          "stats": {
            "hp": 630,
            "hpperlevel": 105,
            "armor": 26,
            "armorperlevel": 4.7,
            "spellblock": 30,
            "spellblockperlevel": 1.3,
            "movespeed": 325,
            "attackrange": 525,
            "attackdamage": 59,
            "attackdamageperlevel": 3.15,
            "attackspeed": 0.625
          }
        },
        "Thresh": {
          "id": "Thresh",
          "key": "412",
          "name": "Thresh",
          "partype": "Mana",
          "tags": ["Support", "Tank"],
          "stats": {
            "hp": 620,
            "hpperlevel": 120,
            "armor": 33,
            "armorperlevel": 0,
            "spellblock": 30,
            "spellblockperlevel": 1.55,
            "movespeed": 330,
            "attackrange": 450,
            "attackdamage": 56,
            "attackdamageperlevel": 2.2,
            "attackspeed": 0.625
          }
        }
      }
    }
    """;

    private static string BuildDataDragonItemsJson(int cleaverGold) => $$"""
    {
      "type": "item",
      "data": {
        "3071": {
          "name": "Black Cleaver",
          "gold": { "total": {{cleaverGold}}, "purchasable": true },
          "tags": ["Health", "Damage", "ArmorPenetration"]
        },
        "3157": {
          "name": "Zhonya's Hourglass",
          "gold": { "total": 3250, "purchasable": true },
          "tags": ["SpellDamage", "Armor"]
        }
      }
    }
    """;

    private static string BuildMerakiRatesJson(string patch) => $$"""
    {
      "patch": "{{patch}}",
      "data": {
        "266": { "TOP": { "playRate": 95.0 }, "MID": { "playRate": 5.0 } },
        "64":  { "JUNGLE": { "playRate": 96.0 }, "TOP": { "playRate": 4.0 } },
        "103": { "MIDDLE": { "playRate": 97.0 }, "SUPPORT": { "playRate": 3.0 } },
        "222": { "BOTTOM": { "playRate": 99.0 }, "MID": { "playRate": 1.0 } },
        "412": { "UTILITY": { "playRate": 98.0 }, "TOP": { "playRate": 2.0 } }
      }
    }
    """;

    private static string BuildMerakiChampionsJson() => """
    {
      "Aatrox": { "id": 266, "key": "Aatrox", "name": "Aatrox", "resource": "BLOOD_WELL" },
      "LeeSin": { "id": 64, "key": "LeeSin", "name": "Lee Sin", "resource": "ENERGY" },
      "Ahri":   { "id": 103, "key": "Ahri", "name": "Ahri", "resource": "MANA" },
      "Jinx":   { "id": 222, "key": "Jinx", "name": "Jinx", "resource": "MANA" },
      "Thresh": { "id": 412, "key": "Thresh", "name": "Thresh", "resource": "MANA" }
    }
    """;

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _routes;
        public ConcurrentQueue<string> RequestedUrls { get; } = new();

        public StubHttpMessageHandler(Dictionary<string, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> routes)
        {
            _routes = routes;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri?.ToString() ?? string.Empty;
            RequestedUrls.Enqueue(url);

            if (_routes.TryGetValue(url, out var handler))
            {
                return handler(request, cancellationToken);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
