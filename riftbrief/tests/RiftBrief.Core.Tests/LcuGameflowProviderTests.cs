using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using RiftBrief.Core.Config;
using RiftBrief.Core.DataDragon;
using RiftBrief.Core.Engine;
using RiftBrief.Core.Lcu;

namespace RiftBrief.Core.Tests;

public sealed class LcuGameflowProviderTests
{
    private static string ReadFixture(string fileName)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", fileName));

    [Fact]
    public void TryParseGameflowSessionJson_RealRankedFlexFixture_ParsesAll10PlayersRolesAndEnemySmite()
    {
        var json = ReadFixture("gameflow_session_gamestart_ranked_flex.json");

        var snapshot = LcuGameflowProvider.TryParseGameflowSessionJson(
            json,
            localPuuid: "anon-puuid-05");

        Assert.NotNull(snapshot);
        Assert.Equal("GAME_START", snapshot!.Timer.Phase);
        Assert.Equal(5, snapshot.MyTeam.Count);
        Assert.Equal(5, snapshot.TheirTeam.Count);

        var local = snapshot.MyTeam.Single(m => m.CellId == snapshot.LocalPlayerCellId);
        Assert.Equal(106, local.ChampionId); // Volibear
        Assert.Equal("jungle", local.AssignedPosition);
        Assert.Contains(11, new[] { local.Spell1Id, local.Spell2Id }); // Smite

        var enemyJungler = snapshot.TheirTeam.Single(m => m.AssignedPosition == "jungle");
        Assert.Equal(113, enemyJungler.ChampionId); // Sejuani
        Assert.Contains(11, new[] { enemyJungler.Spell1Id, enemyJungler.Spell2Id }); // Enemy Smite verified!
        Assert.All(snapshot.MyTeam, m => Assert.True(m.Spell1Id > 0 && m.Spell2Id > 0));
        Assert.All(snapshot.TheirTeam, m => Assert.True(m.Spell1Id > 0 && m.Spell2Id > 0));

        // Verify full DraftContextBuilder integration: all 10 roles must be confirmed.
        var dataDragon = new DataDragonSyncService(
            new HttpClient(),
            NullLogger<DataDragonSyncService>.Instance,
            Path.Combine(Path.GetTempPath(), $"riftbrief_gf_test_{Guid.NewGuid():N}"));
        var builder = new DraftContextBuilder(dataDragon, new ConfigLoader());
        var context = builder.Build(snapshot);

        Assert.Equal("Volibear", context.MyChampion);
        Assert.Equal("JUNGLE", context.MyRole);
        Assert.False(context.IsOffRole);
        Assert.All(context.Allies, a => Assert.Equal("confirmed", a.RoleConfidence));
        Assert.All(context.Enemies, e => Assert.Equal("confirmed", e.RoleConfidence));
    }

    [Fact]
    public void TryParseGameflowSessionJson_FallbackByLocalChampionId_WorksWhenPuuidMissing()
    {
        var json = ReadFixture("gameflow_session_gamestart_ranked_flex.json");

        var snapshot = LcuGameflowProvider.TryParseGameflowSessionJson(
            json,
            localPuuid: null,
            localSummonerId: 0,
            fallbackLocalChampionId: 106);

        Assert.NotNull(snapshot);
        var local = snapshot!.MyTeam.Single(m => m.CellId == snapshot.LocalPlayerCellId);
        Assert.Equal(106, local.ChampionId);
    }

    [Fact]
    public void TryParseGameflowSessionJson_SmiteSwapInEnemyTeam_ReconcilesJunglerRole()
    {
        // Enemy Top (champ 8) took Smite(11) and Enemy Jungle (champ 113) took Ghost(6) -> swap roles.
        const string json = """
        {
          "gameData": {
            "gameId": 123,
            "queue": { "gameMode": "CLASSIC" },
            "playerChampionSelections": [
              { "puuid": "p1", "championId": 516, "spell1Id": 4, "spell2Id": 12 },
              { "puuid": "p2", "championId": 106, "spell1Id": 4, "spell2Id": 11 },
              { "puuid": "p3", "championId": 103, "spell1Id": 4, "spell2Id": 14 },
              { "puuid": "p4", "championId": 222, "spell1Id": 4, "spell2Id": 21 },
              { "puuid": "p5", "championId": 412, "spell1Id": 4, "spell2Id": 3 },
              { "puuid": "e1", "championId": 8,   "spell1Id": 4, "spell2Id": 11 },
              { "puuid": "e2", "championId": 113, "spell1Id": 4, "spell2Id": 6 },
              { "puuid": "e3", "championId": 59,  "spell1Id": 4, "spell2Id": 12 },
              { "puuid": "e4", "championId": 901, "spell1Id": 4, "spell2Id": 21 },
              { "puuid": "e5", "championId": 78,  "spell1Id": 4, "spell2Id": 14 }
            ],
            "teamOne": [
              { "puuid": "p1", "championId": 516, "selectedPosition": "TOP" },
              { "puuid": "p2", "championId": 106, "selectedPosition": "JUNGLE" },
              { "puuid": "p3", "championId": 103, "selectedPosition": "MIDDLE" },
              { "puuid": "p4", "championId": 222, "selectedPosition": "BOTTOM" },
              { "puuid": "p5", "championId": 412, "selectedPosition": "UTILITY" }
            ],
            "teamTwo": [
              { "puuid": "e1", "championId": 8,   "selectedPosition": "TOP" },
              { "puuid": "e2", "championId": 113, "selectedPosition": "JUNGLE" },
              { "puuid": "e3", "championId": 59,  "selectedPosition": "MIDDLE" },
              { "puuid": "e4", "championId": 901, "selectedPosition": "BOTTOM" },
              { "puuid": "e5", "championId": 78,  "selectedPosition": "UTILITY" }
            ]
          }
        }
        """;

        var snapshot = LcuGameflowProvider.TryParseGameflowSessionJson(json, localPuuid: "p2");

        Assert.NotNull(snapshot);
        Assert.Equal(8, snapshot!.TheirTeam.Single(m => m.AssignedPosition == "jungle").ChampionId);
        Assert.Equal(113, snapshot.TheirTeam.Single(m => m.AssignedPosition == "top").ChampionId);
    }

    [Fact]
    public async Task TryGetGameflowSessionSnapshotAsync_CachesCurrentSummonerIdentityAndReusesHttpClient()
    {
        var sessionJson = ReadFixture("gameflow_session_gamestart_ranked_flex.json");
        var creds = new LcuCredentials(55123, "tok-a", "https", 100);
        var summonerCalls = 0;
        var sessionCalls = 0;

        var handler = new StubHttpHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/lol-summoner/v1/current-summoner")
            {
                summonerCalls++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"puuid":"anon-puuid-05","summonerId":100002}""", Encoding.UTF8, "application/json")
                };
            }

            if (path == "/lol-gameflow/v1/session")
            {
                sessionCalls++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sessionJson, Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var httpClient = new HttpClient(handler);
        using var provider = new LcuGameflowProvider(
            new StubConnectionProvider(() => creds),
            NullLogger<LcuGameflowProvider>.Instance,
            httpClient);

        var snap1 = await provider.TryGetGameflowSessionSnapshotAsync();
        var snap2 = await provider.TryGetGameflowSessionSnapshotAsync();

        // Rotate credentials -> should re-fetch current-summoner once.
        creds = new LcuCredentials(55999, "tok-b", "https", 200);
        var snap3 = await provider.TryGetGameflowSessionSnapshotAsync();

        Assert.NotNull(snap1);
        Assert.NotNull(snap2);
        Assert.NotNull(snap3);
        Assert.Equal(2, summonerCalls); // 1 for tok-a (cached on 2nd call), 1 for tok-b
        Assert.Equal(3, sessionCalls);
    }

    [Fact]
    public void TryParseGameflowSessionJson_Classic5v5WithMissingSummonerSpells_ReturnsNull()
    {
        const string json = """
        {
          "gameData": {
            "gameId": 124,
            "queue": { "gameMode": "CLASSIC" },
            "playerChampionSelections": [],
            "teamOne": [
              { "puuid": "p1", "championId": 516, "selectedPosition": "TOP" },
              { "puuid": "p2", "championId": 106, "selectedPosition": "JUNGLE" },
              { "puuid": "p3", "championId": 103, "selectedPosition": "MIDDLE" },
              { "puuid": "p4", "championId": 222, "selectedPosition": "BOTTOM" },
              { "puuid": "p5", "championId": 412, "selectedPosition": "UTILITY" }
            ],
            "teamTwo": [
              { "puuid": "e1", "championId": 8,   "selectedPosition": "TOP" },
              { "puuid": "e2", "championId": 113, "selectedPosition": "JUNGLE" },
              { "puuid": "e3", "championId": 59,  "selectedPosition": "MIDDLE" },
              { "puuid": "e4", "championId": 901, "selectedPosition": "BOTTOM" },
              { "puuid": "e5", "championId": 78,  "selectedPosition": "UTILITY" }
            ]
          }
        }
        """;

        Assert.Null(LcuGameflowProvider.TryParseGameflowSessionJson(json, localPuuid: "p2"));
    }

    [Fact]
    public void TryParseGameflowSessionJson_MalformedJson_ReturnsNullWithoutThrowing()
    {
        Assert.Null(LcuGameflowProvider.TryParseGameflowSessionJson("{ not valid json"));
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
