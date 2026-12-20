using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using RiftBrief.Core.Lcu;

namespace RiftBrief.Core.Tests;

public sealed class LcuRankProviderTests
{
    [Fact]
    public void ParseSoloQueueRankJson_ParsesRankedSoloStats_FromQueueMapAndQueuesArray()
    {
        const string queueMapJson = """
        {
          "queueMap": {
            "RANKED_SOLO_5x5": {
              "queueType": "RANKED_SOLO_5x5",
              "tier": "PLATINUM",
              "division": "II"
            }
          }
        }
        """;

        const string queuesArrayJson = """
        {
          "queues": [
            { "queueType": "RANKED_FLEX_SR", "tier": "GOLD", "division": "IV" },
            { "queueType": "RANKED_SOLO_5x5", "tier": "EMERALD", "division": "IV" }
          ]
        }
        """;

        const string unrankedJson = """
        {
          "queueMap": {
            "RANKED_SOLO_5x5": { "tier": "NONE", "division": "NA" }
          }
        }
        """;

        const string nullQueueMapFallbackToArrayJson = """
        {
          "queueMap": {
            "RANKED_SOLO_5x5": null
          },
          "queues": [
            { "queueType": "RANKED_SOLO_5x5", "tier": "DIAMOND", "division": "III" }
          ]
        }
        """;

        Assert.Equal("PLATINUM II", LcuRankProvider.ParseSoloQueueRankJson(queueMapJson));
        Assert.Equal("EMERALD IV", LcuRankProvider.ParseSoloQueueRankJson(queuesArrayJson));
        Assert.Equal("DIAMOND III", LcuRankProvider.ParseSoloQueueRankJson(nullQueueMapFallbackToArrayJson));
        Assert.Null(LcuRankProvider.ParseSoloQueueRankJson(unrankedJson));
    }

    [Fact]
    public async Task TryGetSoloQueueRankAsync_ReusesPooledHttpClientWithPerRequestAuth()
    {
        LcuCredentials? currentCreds = new(51111, "token-1", "https", 1001);
        var connProvider = new StubConnectionProvider(() => currentCreds);

        var seenUris = new List<string>();
        var seenAuthParams = new List<string?>();
        var handler = new StubHttpHandler(req =>
        {
            seenUris.Add(req.RequestUri!.ToString());
            seenAuthParams.Add(req.Headers.Authorization?.Parameter);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"queueMap":{"RANKED_SOLO_5x5":{"tier":"PLATINUM","division":"I"}}}""",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        using var httpClient = new HttpClient(handler);
        using var provider = new LcuRankProvider(connProvider, NullLogger<LcuRankProvider>.Instance, httpClient);

        var rank1 = await provider.TryGetSoloQueueRankAsync();

        currentCreds = new LcuCredentials(52222, "token-2", "https", 1002);
        var rank2 = await provider.TryGetSoloQueueRankAsync();

        currentCreds = null;
        var rank3 = await provider.TryGetSoloQueueRankAsync();

        Assert.Equal("PLATINUM I", rank1);
        Assert.Equal("PLATINUM I", rank2);
        Assert.Null(rank3);

        Assert.Equal(2, seenUris.Count);
        Assert.Equal("https://127.0.0.1:51111/lol-ranked/v1/current-ranked-stats", seenUris[0]);
        Assert.Equal("https://127.0.0.1:52222/lol-ranked/v1/current-ranked-stats", seenUris[1]);
        Assert.Equal(Convert.ToBase64String(Encoding.ASCII.GetBytes("riot:token-1")), seenAuthParams[0]);
        Assert.Equal(Convert.ToBase64String(Encoding.ASCII.GetBytes("riot:token-2")), seenAuthParams[1]);
    }

    private sealed class StubConnectionProvider(Func<LcuCredentials?> getter) : ILcuConnectionProvider
    {
        public Task<LcuCredentials?> TryGetCredentialsAsync(CancellationToken ct = default)
            => Task.FromResult(getter());
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
