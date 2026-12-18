using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RiftBrief.Core.DataDragon;
using RiftBrief.Core.Models;

namespace RiftBrief.Core.Lcu;

/// <summary>
/// Polls Riot's official, read-only local Live Client Data API (https://127.0.0.1:2999/liveclientdata/allgamedata).
/// Unlike Champ Select (where Riot hides enemy roles and enemy Summoner Spells), the Live Client Data API
/// exposes final post-swap champions, Riot-confirmed lane positions, and all Summoner Spells (including Smite)
/// for all 10 players as soon as the game loads.
/// </summary>
public sealed class LiveClientGameWatcher : IDisposable
{
    private const string AllGameDataUrl = "https://127.0.0.1:2999/liveclientdata/allgamedata";
    private static readonly TimeSpan FastPollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan IdlePollInterval = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan InGamePollInterval = TimeSpan.FromSeconds(5);

    private readonly IDataDragonService _dataDragon;
    private readonly ILogger<LiveClientGameWatcher> _logger;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    private string? _lastBriefedFingerprint;
    private bool _isInLiveGame;
    private DateTimeOffset _fastPollUntilUtc = DateTimeOffset.MinValue;

    public event Action<LcuSessionSnapshot, string, CancellationToken>? OnLiveMatchReady;
    public event Action? OnLiveMatchEnded;

    public LiveClientGameWatcher(
        IDataDragonService dataDragon,
        ILogger<LiveClientGameWatcher> logger,
        HttpClient? httpClient = null)
    {
        _dataDragon = dataDragon;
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
                Timeout = TimeSpan.FromSeconds(2)
            };
            _ownsHttpClient = true;
        }
    }

    /// <summary>
    /// Hints that Champ Select just finished and the game is loading, so we poll every 1s for a short window.
    /// </summary>
    public void NotifyGameLaunching()
    {
        _fastPollUntilUtc = DateTimeOffset.UtcNow.AddSeconds(120);
    }

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await PollOnceAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Live Client Data poll skipped.");
            }

            var delay = _isInLiveGame
                ? InGamePollInterval
                : DateTimeOffset.UtcNow < _fastPollUntilUtc
                    ? FastPollInterval
                    : IdlePollInterval;

            try
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
        }
    }

    internal async Task PollOnceAsync(CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await _httpClient.GetAsync(AllGameDataUrl, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            HandleNoActiveGame();
            return;
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            HandleNoActiveGame();
            return;
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound || !response.IsSuccessStatusCode)
            {
                // Port 2999 returns 404 during Loading Screen until the game enters Summoner's Rift.
                return;
            }

            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var snapshot = TryParseAllGameData(json, _dataDragon);
            if (snapshot is null)
            {
                return;
            }

            _isInLiveGame = true;

            var fingerprint = ChampSelectStateMachine.ComputeDraftFingerprint(snapshot);
            if (string.Equals(fingerprint, _lastBriefedFingerprint, StringComparison.Ordinal))
            {
                return;
            }

            _lastBriefedFingerprint = fingerprint;
            _logger.LogInformation(
                "Live Client Data ready with confirmed roles & summoners. Triggering briefing for fingerprint {Fingerprint}.",
                fingerprint);
            OnLiveMatchReady?.Invoke(snapshot, fingerprint, ct);
        }
    }

    private void HandleNoActiveGame()
    {
        if (!_isInLiveGame && _lastBriefedFingerprint is null)
        {
            return;
        }

        _isInLiveGame = false;
        _lastBriefedFingerprint = null;
        _logger.LogInformation("Live game ended (port 2999 closed). Ready for next match.");
        OnLiveMatchEnded?.Invoke();
    }

    /// <summary>
    /// Parses /liveclientdata/allgamedata into an LcuSessionSnapshot with verified champions,
    /// confirmed roles for both teams (with Smite-swap correction), and real Summoner Spells.
    /// Returns null if the payload is incomplete or champions/roles cannot yet be verified.
    /// </summary>
    public static LcuSessionSnapshot? TryParseAllGameData(string json, IDataDragonService dataDragon)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (!root.TryGetProperty("allPlayers", out var allPlayersProp) ||
            allPlayersProp.ValueKind != JsonValueKind.Array ||
            allPlayersProp.GetArrayLength() == 0)
        {
            return null;
        }

        if (!root.TryGetProperty("activePlayer", out var activePlayerProp) ||
            activePlayerProp.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var activeRiotId = GetString(activePlayerProp, "riotId");
        var activeGameName = GetString(activePlayerProp, "riotIdGameName");
        var activeSummonerName = GetString(activePlayerProp, "summonerName");

        var gameMode = root.TryGetProperty("gameData", out var gameDataProp) && gameDataProp.ValueKind == JsonValueKind.Object
            ? GetString(gameDataProp, "gameMode")
            : string.Empty;

        var parsedPlayers = new List<ParsedLivePlayer>();
        foreach (var p in allPlayersProp.EnumerateArray())
        {
            var rawChamp = StripChampionPrefix(GetString(p, "rawChampionName"));
            var displayChamp = GetString(p, "championName");
            var champId = dataDragon.TryGetChampionId(rawChamp);
            if (champId <= 0)
            {
                champId = dataDragon.TryGetChampionId(displayChamp);
            }

            if (champId <= 0)
            {
                // DataDragon hasn't synced or champion unknown -> wait and retry rather than emitting garbage.
                return null;
            }

            var team = GetString(p, "team").Trim().ToUpperInvariant();
            var position = NormalizeLivePosition(GetString(p, "position"));

            var spell1Id = 0;
            var spell2Id = 0;
            if (p.TryGetProperty("summonerSpells", out var spellsProp) && spellsProp.ValueKind == JsonValueKind.Object)
            {
                if (spellsProp.TryGetProperty("summonerSpellOne", out var s1))
                {
                    spell1Id = ResolveSummonerSpellId(s1);
                }

                if (spellsProp.TryGetProperty("summonerSpellTwo", out var s2))
                {
                    spell2Id = ResolveSummonerSpellId(s2);
                }
            }

            parsedPlayers.Add(new ParsedLivePlayer
            {
                RiotId = GetString(p, "riotId"),
                RiotIdGameName = GetString(p, "riotIdGameName"),
                SummonerName = GetString(p, "summonerName"),
                Team = team,
                ChampionId = champId,
                Position = position,
                Spell1Id = spell1Id,
                Spell2Id = spell2Id
            });
        }

        var localPlayer = FindLocalPlayer(parsedPlayers, activeRiotId, activeGameName, activeSummonerName);
        if (localPlayer is null)
        {
            return null;
        }

        var myPlayers = parsedPlayers.Where(p => string.Equals(p.Team, localPlayer.Team, StringComparison.OrdinalIgnoreCase)).ToList();
        var enemyPlayers = parsedPlayers.Where(p => !string.Equals(p.Team, localPlayer.Team, StringComparison.OrdinalIgnoreCase)).ToList();

        if (myPlayers.Count == 0 || enemyPlayers.Count == 0)
        {
            return null;
        }

        // Apply Smite-swap correction on BOTH teams: whoever actually carries Smite IS the Jungler.
        ReconcileSmiteRole(myPlayers);
        ReconcileSmiteRole(enemyPlayers);

        // In standard 5v5 Summoner's Rift (CLASSIC), verify we actually know who plays where
        // (at minimum both Junglers must be unambiguously known via confirmed position or Smite).
        var isClassic5v5 = (string.IsNullOrWhiteSpace(gameMode) ||
                            string.Equals(gameMode, "CLASSIC", StringComparison.OrdinalIgnoreCase)) &&
                           myPlayers.Count == 5 &&
                           enemyPlayers.Count == 5;

        if (isClassic5v5)
        {
            var myHasJungle = myPlayers.Any(p => string.Equals(p.Position, "jungle", StringComparison.OrdinalIgnoreCase));
            var enemyHasJungle = enemyPlayers.Any(p => string.Equals(p.Position, "jungle", StringComparison.OrdinalIgnoreCase));
            if (!myHasJungle || !enemyHasJungle)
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
            LocalPlayerCellId = localCellId,
            Timer = new LcuTimer { Phase = "IN_PROGRESS" },
            MyTeam = myTeam,
            TheirTeam = theirTeam
        };
    }

    private static ParsedLivePlayer? FindLocalPlayer(
        IReadOnlyList<ParsedLivePlayer> players,
        string activeRiotId,
        string activeGameName,
        string activeSummonerName)
    {
        if (!string.IsNullOrWhiteSpace(activeRiotId))
        {
            var match = players.FirstOrDefault(p =>
                string.Equals(p.RiotId, activeRiotId, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        if (!string.IsNullOrWhiteSpace(activeSummonerName))
        {
            var match = players.FirstOrDefault(p =>
                string.Equals(p.SummonerName, activeSummonerName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.RiotId, activeSummonerName, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        if (!string.IsNullOrWhiteSpace(activeGameName))
        {
            var match = players.FirstOrDefault(p =>
                string.Equals(p.RiotIdGameName, activeGameName, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private static void ReconcileSmiteRole(List<ParsedLivePlayer> team)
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
            // Swap positions between the actual Smite holder and the originally assigned jungler.
            existingJungler.Position = smitePlayer.Position;
        }

        smitePlayer.Position = "jungle";
    }

    internal static int ResolveSummonerSpellId(JsonElement spellElement)
    {
        if (spellElement.ValueKind != JsonValueKind.Object)
        {
            return 0;
        }

        var rawDisplay = GetString(spellElement, "rawDisplayName");
        var rawDesc = GetString(spellElement, "rawDescription");
        var display = GetString(spellElement, "displayName");
        var combined = $"{rawDisplay} {rawDesc} {display}";

        if (ContainsAny(combined, "SummonerSmite", "Smite", "Zerschmettern")) return 11;
        if (ContainsAny(combined, "SummonerFlash", "Flash", "Blitz")) return 4;
        if (ContainsAny(combined, "SummonerTeleport", "Teleport")) return 12;
        if (ContainsAny(combined, "SummonerDot", "Ignite", "Entzünden", "Entzuenden")) return 14;
        if (ContainsAny(combined, "SummonerExhaust", "Exhaust", "Erschöpfen", "Erschoepfen")) return 3;
        if (ContainsAny(combined, "SummonerHeal", "Heal", "Heilen")) return 7;
        if (ContainsAny(combined, "SummonerBarrier", "Barrier", "Barriere")) return 21;
        if (ContainsAny(combined, "SummonerHaste", "Ghost", "Geist")) return 6;
        if (ContainsAny(combined, "SummonerBoost", "Cleanse", "Läuterung", "Laeuterung")) return 1;
        if (ContainsAny(combined, "SummonerSnowball", "Mark", "Markieren")) return 32;

        return 0;
    }

    private static bool ContainsAny(string haystack, params string[] needles)
    {
        foreach (var needle in needles)
        {
            if (haystack.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string StripChampionPrefix(string rawChampionName)
    {
        const string prefix = "game_character_displayname_";
        if (rawChampionName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return rawChampionName[prefix.Length..].Trim();
        }

        return rawChampionName.Trim();
    }

    private static string NormalizeLivePosition(string position)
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

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private sealed class ParsedLivePlayer
    {
        public string RiotId { get; init; } = string.Empty;
        public string RiotIdGameName { get; init; } = string.Empty;
        public string SummonerName { get; init; } = string.Empty;
        public string Team { get; init; } = string.Empty;
        public int ChampionId { get; init; }
        public string Position { get; set; } = string.Empty;
        public int Spell1Id { get; init; }
        public int Spell2Id { get; init; }
    }
}
