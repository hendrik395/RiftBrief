using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using RiftBrief.Core.DataDragon;

namespace RiftBrief.Core.Tests;

public sealed class DataDragonSyncServiceTests : IDisposable
{
    private readonly string _tempCacheDir;

    public DataDragonSyncServiceTests()
    {
        _tempCacheDir = Path.Combine(Path.GetTempPath(), $"riftbrief_dd_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempCacheDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempCacheDir))
        {
            Directory.Delete(_tempCacheDir, recursive: true);
        }
    }

    [Fact]
    public async Task SyncAsync_ColdStart_DownloadsAndCachesChampionsAndSummoners()
    {
        var requestedUrls = new List<string>();
        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            requestedUrls.Add(url);

            if (url.EndsWith("/realms/euw.json", StringComparison.Ordinal))
            {
                return JsonResponse("""{"v":"26.1.1"}""");
            }

            if (url.EndsWith("/cdn/26.1.1/data/en_US/champion.json", StringComparison.Ordinal))
            {
                return JsonResponse("""
                {
                  "data": {
                    "Volibear": { "key": "106", "name": "Volibear", "tags": ["Fighter", "Tank"] },
                    "Lillia": { "key": "876", "name": "Lillia", "tags": ["Fighter", "Mage"] }
                  }
                }
                """);
            }

            if (url.EndsWith("/cdn/26.1.1/data/en_US/summoner.json", StringComparison.Ordinal))
            {
                return JsonResponse("""
                {
                  "data": {
                    "SummonerFlash": { "id": "SummonerFlash", "key": "4", "name": "Flash" },
                    "SummonerSmite": { "id": "SummonerSmite", "key": "11", "name": "Smite" },
                    "SummonerDot": { "id": "SummonerDot", "key": "14", "name": "Ignite" }
                  }
                }
                """);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var httpClient = new HttpClient(handler);
        var service = new DataDragonSyncService(httpClient, NullLogger<DataDragonSyncService>.Instance, _tempCacheDir);

        await service.SyncAsync("euw");

        Assert.False(service.IsOfflineCache);
        Assert.Equal("26.1.1", service.CurrentPatch);
        Assert.Equal("Volibear", service.GetChampionName(106));
        Assert.Equal(["Fighter", "Mage"], service.GetChampionTags(876));
        Assert.Equal("Smite", service.GetSummonerSpellName(11));
        Assert.Equal("Ignite", service.GetSummonerSpellName(14));
        Assert.True(File.Exists(Path.Combine(_tempCacheDir, "version.txt")));
        Assert.True(File.Exists(Path.Combine(_tempCacheDir, "champions.json")));
        Assert.True(File.Exists(Path.Combine(_tempCacheDir, "summoners.json")));
        Assert.Equal(3, requestedUrls.Count);
    }

    [Fact]
    public async Task SyncAsync_WhenCacheMatchesVersion_SkipsChampionAndSummonerDownloads()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempCacheDir, "version.txt"), "26.1.1");
        await File.WriteAllTextAsync(
            Path.Combine(_tempCacheDir, "champions.json"),
            """{"106":{"Id":106,"Name":"Volibear","Tags":["Fighter","Tank"]}}""");
        await File.WriteAllTextAsync(
            Path.Combine(_tempCacheDir, "summoners.json"),
            """{"4":"Flash","11":"Smite"}""");

        var requestedUrls = new List<string>();
        var handler = new StubHttpMessageHandler(req =>
        {
            requestedUrls.Add(req.RequestUri!.ToString());
            return JsonResponse("""{"v":"26.1.1"}""");
        });

        using var httpClient = new HttpClient(handler);
        var service = new DataDragonSyncService(httpClient, NullLogger<DataDragonSyncService>.Instance, _tempCacheDir);

        await service.SyncAsync("euw");

        Assert.False(service.IsOfflineCache);
        Assert.Equal("26.1.1", service.CurrentPatch);
        Assert.Equal("Volibear", service.GetChampionName(106));
        Assert.Single(requestedUrls);
    }

    [Fact]
    public async Task SyncAsync_WhenRealmFails_FallsBackToVersionsJson()
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("/realms/", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }

            if (url.EndsWith("/api/versions.json", StringComparison.Ordinal))
            {
                return JsonResponse("""["26.2.1","26.1.1"]""");
            }

            if (url.Contains("champion.json", StringComparison.Ordinal))
            {
                return JsonResponse("""{"data":{"Kindred":{"key":"203","name":"Kindred","tags":["Marksman"]}}}""");
            }

            if (url.Contains("summoner.json", StringComparison.Ordinal))
            {
                return JsonResponse("""{"data":{"SummonerSmite":{"id":"SummonerSmite","key":"11","name":"Smite"}}}""");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var httpClient = new HttpClient(handler);
        var service = new DataDragonSyncService(httpClient, NullLogger<DataDragonSyncService>.Instance, _tempCacheDir);

        await service.SyncAsync("euw");

        Assert.False(service.IsOfflineCache);
        Assert.Equal("26.2.1", service.CurrentPatch);
        Assert.Equal("Kindred", service.GetChampionName(203));
    }

    [Fact]
    public async Task SyncAsync_WhenOfflineAndCacheExists_LoadsLocalCacheWithoutThrowing()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempCacheDir, "version.txt"), "26.0.9");
        await File.WriteAllTextAsync(
            Path.Combine(_tempCacheDir, "champions.json"),
            """{"154":{"Id":154,"Name":"Zac","Tags":["Tank","Fighter"]}}""");
        await File.WriteAllTextAsync(
            Path.Combine(_tempCacheDir, "summoners.json"),
            """{"11":"Smite"}""");

        var handler = new StubHttpMessageHandler(_ => throw new HttpRequestException("Offline"));
        using var httpClient = new HttpClient(handler);
        var service = new DataDragonSyncService(httpClient, NullLogger<DataDragonSyncService>.Instance, _tempCacheDir);

        await service.SyncAsync("euw");

        Assert.True(service.IsOfflineCache);
        Assert.Equal("26.0.9 (Offline)", service.CurrentPatch);
        Assert.Equal("Zac", service.GetChampionName(154));
        Assert.Equal("Smite", service.GetSummonerSpellName(11));
    }

    [Fact]
    public async Task SyncAsync_WhenOfflineAndNoCache_UsesBuiltInFallbackGracefully()
    {
        var handler = new StubHttpMessageHandler(_ => throw new HttpRequestException("Offline"));
        using var httpClient = new HttpClient(handler);
        var service = new DataDragonSyncService(httpClient, NullLogger<DataDragonSyncService>.Instance, _tempCacheDir);

        await service.SyncAsync("euw");

        Assert.True(service.IsOfflineCache);
        Assert.Equal("Cache (Offline)", service.CurrentPatch);
        Assert.Equal("Volibear", service.GetChampionName(106));
        Assert.Equal("Flash", service.GetSummonerSpellName(4));
    }

    [Fact]
    public async Task EnsureChampionIconAsync_DownloadsOnceAndReusesLocalCache()
    {
        var iconRequests = 0;
        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.EndsWith("/realms/euw.json", StringComparison.Ordinal))
                return JsonResponse("""{"v":"16.24.1"}""");
            if (url.Contains("champion.json", StringComparison.Ordinal))
                return JsonResponse("""{"data":{"KogMaw":{"id":"KogMaw","key":"96","name":"Kog'Maw","tags":["Marksman"]}}}""");
            if (url.Contains("summoner.json", StringComparison.Ordinal))
                return JsonResponse("""{"data":{}}""");
            if (url.EndsWith("/img/champion/KogMaw.png", StringComparison.Ordinal))
            {
                iconRequests++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var httpClient = new HttpClient(handler);
        var service = new DataDragonSyncService(httpClient, NullLogger<DataDragonSyncService>.Instance, _tempCacheDir);
        await service.SyncAsync("euw");

        var firstPath = await service.EnsureChampionIconAsync("Kog'Maw");
        var secondPath = await service.EnsureChampionIconAsync("Kog'Maw");

        Assert.NotNull(firstPath);
        Assert.Equal(firstPath, secondPath);
        Assert.True(File.Exists(firstPath));
        Assert.Equal(1, iconRequests);
    }

    [Fact]
    public async Task EnsureChampionIconAsync_WhenHttpClientTimesOut_ReturnsNullInsteadOfThrowingTaskCanceled()
    {
        var handler = new AsyncStubHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        using var httpClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMilliseconds(50)
        };
        var service = new DataDragonSyncService(httpClient, NullLogger<DataDragonSyncService>.Instance, _tempCacheDir);

        // Caller token is NOT cancelled; internal HttpClient.Timeout expires -> must degrade to null, never throw.
        using var callerCts = new CancellationTokenSource();
        var iconPath = await service.EnsureChampionIconAsync("Volibear", callerCts.Token);

        Assert.Null(iconPath);
    }

    private static HttpResponseMessage JsonResponse(string json)
        => new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    private sealed class AsyncStubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
            => responder(request, cancellationToken);
    }
}
