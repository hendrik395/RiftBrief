using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RiftBrief.Core.Models;

namespace RiftBrief.Core.Lcu;

/// <summary>
/// Reads Riot's local LCU /lol-gameflow/v1/session endpoint during GameStart / Loading Screen.
/// Unlike Champ Select, gameflow session exposes all 10 champions, confirmed lane positions
/// (teamOne/teamTwo.selectedPosition), and all 20 Summoner Spells (playerChampionSelections,
/// including enemy Smite) as soon as GameStart is reached.
/// </summary>
public sealed class LcuGameflowProvider : ILcuGameflowProvider, IDisposable
{
    private readonly ILcuConnectionProvider _connectionProvider;
    private readonly ILogger<LcuGameflowProvider> _logger;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly object _identityGate = new();

    private string? _cachedCredentialKey;
    private string? _cachedLocalPuuid;
    private long _cachedLocalSummonerId;

    public LcuGameflowProvider(
        ILcuConnectionProvider connectionProvider,
        ILogger<LcuGameflowProvider> logger,
        HttpClient? httpClient = null)
    {
        _connectionProvider = connectionProvider;
        _logger = logger;
        if (httpClient is not null)
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            _httpClient = new HttpClient(LcuWebSocketWatcher.CreateLocalLcuHttpHandler())
            {
                Timeout = TimeSpan.FromSeconds(3)
            };
            _ownsHttpClient = true;
        }
    }

    public async Task<LcuSessionSnapshot?> TryGetGameflowSessionSnapshotAsync(
        int? fallbackLocalChampionId = null,
        CancellationToken ct = default)
    {
        try
        {
            var credentials = await _connectionProvider.TryGetCredentialsAsync(ct).ConfigureAwait(false);
            if (credentials is null)
            {
                return null;
            }

            var basicAuth = Convert.ToBase64String(Encoding.ASCII.GetBytes($"riot:{credentials.AuthToken}"));
            var (localPuuid, localSummonerId) = await GetOrFetchLocalIdentityAsync(credentials, basicAuth, ct)
                .ConfigureAwait(false);

            var json = await FetchSessionJsonAsync(credentials, basicAuth, ct).ConfigureAwait(false);
            return json is null
                ? null
                : TryParseGameflowSessionJson(json, localPuuid, localSummonerId, fallbackLocalChampionId);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read LCU /lol-gameflow/v1/session.");
            return null;
        }
    }

    public async Task<LcuMatchIdentity?> TryGetMatchIdentityAsync(CancellationToken ct = default)
    {
        try
        {
            var credentials = await _connectionProvider.TryGetCredentialsAsync(ct).ConfigureAwait(false);
            if (credentials is null)
            {
                return null;
            }

            var basicAuth = Convert.ToBase64String(Encoding.ASCII.GetBytes($"riot:{credentials.AuthToken}"));
            var json = await FetchSessionJsonAsync(credentials, basicAuth, ct).ConfigureAwait(false);
            return json is null ? null : TryParseMatchIdentity(json);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read the match identity from the LCU.");
            return null;
        }
    }

    public static LcuMatchIdentity? TryParseMatchIdentity(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("gameData", out var gameData) ||
                gameData.ValueKind != JsonValueKind.Object ||
                !gameData.TryGetProperty("queue", out var queue) ||
                queue.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var gameId = GetInt64(gameData, "gameId");
            var queueId = GetInt32(queue, "id");
            return gameId > 0 && queueId > 0 ? new LcuMatchIdentity(gameId, queueId) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<string?> FetchSessionJsonAsync(LcuCredentials credentials, string basicAuth, CancellationToken ct)
    {
        var sessionUri = new Uri($"https://127.0.0.1:{credentials.Port}/lol-gameflow/v1/session");
        LcuWebSocketWatcher.EnsureLoopbackHost(sessionUri);

        using var request = new HttpRequestMessage(HttpMethod.Get, sessionUri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basicAuth);

        using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)
            : null;
    }

    private async Task<(string? Puuid, long SummonerId)> GetOrFetchLocalIdentityAsync(
        LcuCredentials credentials,
        string basicAuth,
        CancellationToken ct)
    {
        var credKey = $"{credentials.Port}:{credentials.AuthToken}";
        lock (_identityGate)
        {
            if (string.Equals(_cachedCredentialKey, credKey, StringComparison.Ordinal) &&
                (!string.IsNullOrWhiteSpace(_cachedLocalPuuid) || _cachedLocalSummonerId > 0))
            {
                return (_cachedLocalPuuid, _cachedLocalSummonerId);
            }
        }

        try
        {
            var summonerUri = new Uri($"https://127.0.0.1:{credentials.Port}/lol-summoner/v1/current-summoner");
            LcuWebSocketWatcher.EnsureLoopbackHost(summonerUri);

            using var request = new HttpRequestMessage(HttpMethod.Get, summonerUri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basicAuth);

            using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return (null, 0);
            }

            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, 0);
            }

            var puuid = GetString(root, "puuid");
            var summonerId = GetInt64(root, "summonerId");

            lock (_identityGate)
            {
                _cachedCredentialKey = credKey;
                _cachedLocalPuuid = string.IsNullOrWhiteSpace(puuid) ? null : puuid;
                _cachedLocalSummonerId = summonerId;
            }

            return (string.IsNullOrWhiteSpace(puuid) ? null : puuid, summonerId);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read LCU /lol-summoner/v1/current-summoner.");
            return (null, 0);
        }
    }

    /// <summary>
    /// Parses /lol-gameflow/v1/session into an LcuSessionSnapshot with verified champions,
    /// confirmed roles (with Smite-swap correction), and Summoner Spells for all 10 players.
    /// Returns null if the payload is incomplete or the local player / junglers cannot be verified.
    /// </summary>
    public static LcuSessionSnapshot? TryParseGameflowSessionJson(
        string json,
        string? localPuuid = null,
        long localSummonerId = 0,
        int? fallbackLocalChampionId = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }

        using (doc)
        {
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("gameData", out var gameData) ||
            gameData.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var gameId = GetInt64(gameData, "gameId");
        var gameMode = gameData.TryGetProperty("queue", out var queueProp) && queueProp.ValueKind == JsonValueKind.Object
            ? GetString(queueProp, "gameMode")
            : string.Empty;

        if (string.IsNullOrWhiteSpace(gameMode) &&
            root.TryGetProperty("map", out var mapProp) &&
            mapProp.ValueKind == JsonValueKind.Object)
        {
            gameMode = GetString(mapProp, "gameMode");
        }

        var selectionsByPuuid = new Dictionary<string, (int Spell1Id, int Spell2Id)>(StringComparer.OrdinalIgnoreCase);
        var selectionsByChamp = new Dictionary<int, List<(int Spell1Id, int Spell2Id)>>();

        if (gameData.TryGetProperty("playerChampionSelections", out var selsProp) &&
            selsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var sel in selsProp.EnumerateArray())
            {
                if (sel.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var champId = GetInt32(sel, "championId");
                var spell1 = GetInt32(sel, "spell1Id");
                var spell2 = GetInt32(sel, "spell2Id");
                var puuid = GetString(sel, "puuid");

                if (!string.IsNullOrWhiteSpace(puuid))
                {
                    selectionsByPuuid[puuid] = (spell1, spell2);
                }

                if (champId > 0)
                {
                    if (!selectionsByChamp.TryGetValue(champId, out var list))
                    {
                        list = [];
                        selectionsByChamp[champId] = list;
                    }

                    list.Add((spell1, spell2));
                }
            }
        }

        var teamOne = ParseTeam(gameData, "teamOne", selectionsByPuuid, selectionsByChamp);
        var teamTwo = ParseTeam(gameData, "teamTwo", selectionsByPuuid, selectionsByChamp);
        if (teamOne.Count == 0 || teamTwo.Count == 0)
        {
            return null;
        }

        if (teamOne.Any(p => p.ChampionId <= 0) || teamTwo.Any(p => p.ChampionId <= 0))
        {
            return null;
        }

        var (localPlayer, localInTeamOne) = FindLocalPlayer(teamOne, teamTwo, localPuuid, localSummonerId, fallbackLocalChampionId);
        if (localPlayer is null)
        {
            return null;
        }

        var myPlayers = localInTeamOne ? teamOne : teamTwo;
        var enemyPlayers = localInTeamOne ? teamTwo : teamOne;

        ReconcileSmiteRole(myPlayers);
        ReconcileSmiteRole(enemyPlayers);

        var isClassic5v5 = (string.IsNullOrWhiteSpace(gameMode) ||
                            string.Equals(gameMode, "CLASSIC", StringComparison.OrdinalIgnoreCase)) &&
                           myPlayers.Count == 5 &&
                           enemyPlayers.Count == 5;

        if (isClassic5v5)
        {
            var myHasJungle = myPlayers.Any(p => string.Equals(p.Position, "jungle", StringComparison.OrdinalIgnoreCase));
            var enemyHasJungle = enemyPlayers.Any(p => string.Equals(p.Position, "jungle", StringComparison.OrdinalIgnoreCase));
            var allHaveSpells = myPlayers.All(p => p.Spell1Id > 0 && p.Spell2Id > 0) &&
                                enemyPlayers.All(p => p.Spell1Id > 0 && p.Spell2Id > 0);
            if (!myHasJungle || !enemyHasJungle || !allHaveSpells)
            {
                return null;
            }
        }

        var myTeam = new List<LcuTeamMember>(myPlayers.Count);
        var localCellId = 0;
        for (var i = 0; i < myPlayers.Count; i++)
        {
            var p = myPlayers[i];
            if (ReferenceEquals(p, localPlayer))
            {
                localCellId = i;
            }

            myTeam.Add(new LcuTeamMember
            {
                CellId = i,
                ChampionId = p.ChampionId,
                Spell1Id = p.Spell1Id,
                Spell2Id = p.Spell2Id,
                AssignedPosition = p.Position
            });
        }

        var theirTeam = new List<LcuTeamMember>(enemyPlayers.Count);
        for (var i = 0; i < enemyPlayers.Count; i++)
        {
            var p = enemyPlayers[i];
            theirTeam.Add(new LcuTeamMember
            {
                CellId = myPlayers.Count + i,
                ChampionId = p.ChampionId,
                Spell1Id = p.Spell1Id,
                Spell2Id = p.Spell2Id,
                AssignedPosition = p.Position
            });
        }

        return new LcuSessionSnapshot
        {
            GameId = gameId,
            LocalPlayerCellId = localCellId,
            Timer = new LcuTimer { Phase = "GAME_START" },
            MyTeam = myTeam,
            TheirTeam = theirTeam
        };
        }
    }

    private static List<ParsedGameflowPlayer> ParseTeam(
        JsonElement gameData,
        string propertyName,
        IReadOnlyDictionary<string, (int Spell1Id, int Spell2Id)> selectionsByPuuid,
        IReadOnlyDictionary<int, List<(int Spell1Id, int Spell2Id)>> selectionsByChamp)
    {
        var result = new List<ParsedGameflowPlayer>();
        if (!gameData.TryGetProperty(propertyName, out var teamProp) ||
            teamProp.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var member in teamProp.EnumerateArray())
        {
            if (member.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var champId = GetInt32(member, "championId");
            var puuid = GetString(member, "puuid");
            var summonerId = GetInt64(member, "summonerId");
            var position = NormalizeGameflowPosition(GetString(member, "selectedPosition"));

            var spell1 = 0;
            var spell2 = 0;
            if (!string.IsNullOrWhiteSpace(puuid) && selectionsByPuuid.TryGetValue(puuid, out var byPuuid))
            {
                spell1 = byPuuid.Spell1Id;
                spell2 = byPuuid.Spell2Id;
            }
            else if (champId > 0 &&
                     selectionsByChamp.TryGetValue(champId, out var byChamp) &&
                     byChamp.Count == 1)
            {
                spell1 = byChamp[0].Spell1Id;
                spell2 = byChamp[0].Spell2Id;
            }

            result.Add(new ParsedGameflowPlayer
            {
                Puuid = puuid,
                SummonerId = summonerId,
                ChampionId = champId,
                Position = position,
                Spell1Id = spell1,
                Spell2Id = spell2
            });
        }

        return result;
    }

    private static (ParsedGameflowPlayer? Player, bool InTeamOne) FindLocalPlayer(
        IReadOnlyList<ParsedGameflowPlayer> teamOne,
        IReadOnlyList<ParsedGameflowPlayer> teamTwo,
        string? localPuuid,
        long localSummonerId,
        int? fallbackLocalChampionId)
    {
        if (!string.IsNullOrWhiteSpace(localPuuid))
        {
            var m1 = teamOne.FirstOrDefault(p => string.Equals(p.Puuid, localPuuid, StringComparison.OrdinalIgnoreCase));
            if (m1 is not null) return (m1, true);

            var m2 = teamTwo.FirstOrDefault(p => string.Equals(p.Puuid, localPuuid, StringComparison.OrdinalIgnoreCase));
            if (m2 is not null) return (m2, false);
        }

        if (localSummonerId > 0)
        {
            var m1 = teamOne.FirstOrDefault(p => p.SummonerId == localSummonerId);
            if (m1 is not null) return (m1, true);

            var m2 = teamTwo.FirstOrDefault(p => p.SummonerId == localSummonerId);
            if (m2 is not null) return (m2, false);
        }

        if (fallbackLocalChampionId is > 0)
        {
            var c1 = teamOne.Where(p => p.ChampionId == fallbackLocalChampionId.Value).ToList();
            var c2 = teamTwo.Where(p => p.ChampionId == fallbackLocalChampionId.Value).ToList();
            if (c1.Count == 1 && c2.Count == 0) return (c1[0], true);
            if (c2.Count == 1 && c1.Count == 0) return (c2[0], false);
        }

        return (null, false);
    }

    private static void ReconcileSmiteRole(List<ParsedGameflowPlayer> team)
    {
        var smiteHolders = team.Where(p => p.Spell1Id == 11 || p.Spell2Id == 11).ToList();
        if (smiteHolders.Count != 1)
        {
            return;
        }

        var smitePlayer = smiteHolders[0];
        if (string.Equals(smitePlayer.Position, "jungle", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var existingJungler = team.FirstOrDefault(p =>
            !ReferenceEquals(p, smitePlayer) &&
            string.Equals(p.Position, "jungle", StringComparison.OrdinalIgnoreCase));

        if (existingJungler is not null)
        {
            existingJungler.Position = smitePlayer.Position;
        }

        smitePlayer.Position = "jungle";
    }

    private static string NormalizeGameflowPosition(string position)
    {
        return position.Trim().ToUpperInvariant() switch
        {
            "TOP" => "top",
            "JUNGLE" => "jungle",
            "MIDDLE" or "MID" => "middle",
            "BOTTOM" or "BOT" => "bottom",
            "UTILITY" or "SUPPORT" => "utility",
            _ => string.Empty
        };
    }

    private static string GetString(JsonElement obj, string propertyName)
    {
        return obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString() ?? string.Empty
            : string.Empty;
    }

    private static int GetInt32(JsonElement obj, string propertyName)
    {
        return obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var val)
            ? val
            : 0;
    }

    private static long GetInt64(JsonElement obj, string propertyName)
    {
        return obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out var val)
            ? val
            : 0;
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private sealed class ParsedGameflowPlayer
    {
        public string Puuid { get; init; } = string.Empty;
        public long SummonerId { get; init; }
        public int ChampionId { get; init; }
        public string Position { get; set; } = string.Empty;
        public int Spell1Id { get; init; }
        public int Spell2Id { get; init; }
    }
}
