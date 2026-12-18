using Microsoft.Extensions.Logging.Abstractions;
using RiftBrief.Core.Config;
using RiftBrief.Core.DataDragon;
using RiftBrief.Core.Engine;
using RiftBrief.Core.Lcu;

namespace RiftBrief.Core.Tests;

public sealed class LiveClientGameWatcherTests
{
    [Fact]
    public void TryParseAllGameData_ResolvesConfirmedRolesAndFixesEnemySmiteSwap()
    {
        // Enemy team has Zac assigned TOP with Smite (German "Zerschmettern") and Darius assigned JUNGLE with Ghost.
        // LiveClientGameWatcher must detect the Smite swap so Zac is JUNGLE and Darius is TOP.
        const string json = """
        {
          "activePlayer": {
            "riotId": "Hendrik#EUW",
            "riotIdGameName": "Hendrik",
            "summonerName": "Hendrik#EUW"
          },
          "gameData": {
            "gameMode": "CLASSIC"
          },
          "allPlayers": [
            {
              "riotId": "TopAlly#EUW",
              "team": "ORDER",
              "rawChampionName": "game_character_displayname_Ornn",
              "championName": "Ornn",
              "position": "TOP",
              "summonerSpells": {
                "summonerSpellOne": { "displayName": "Blitz", "rawDisplayName": "GeneratedTip_SummonerSpell_SummonerFlash_DisplayName" },
                "summonerSpellTwo": { "displayName": "Teleport", "rawDisplayName": "GeneratedTip_SummonerSpell_SummonerTeleport_DisplayName" }
              }
            },
            {
              "riotId": "Hendrik#EUW",
              "team": "ORDER",
              "rawChampionName": "game_character_displayname_Volibear",
              "championName": "Volibear",
              "position": "JUNGLE",
              "summonerSpells": {
                "summonerSpellOne": { "displayName": "Blitz", "rawDisplayName": "GeneratedTip_SummonerSpell_SummonerFlash_DisplayName" },
                "summonerSpellTwo": { "displayName": "Zerschmettern", "rawDisplayName": "GeneratedTip_SummonerSpell_SummonerSmite_DisplayName" }
              }
            },
            {
              "riotId": "MidAlly#EUW",
              "team": "ORDER",
              "rawChampionName": "game_character_displayname_Ahri",
              "championName": "Ahri",
              "position": "MIDDLE",
              "summonerSpells": {
                "summonerSpellOne": { "displayName": "Blitz", "rawDisplayName": "GeneratedTip_SummonerSpell_SummonerFlash_DisplayName" },
                "summonerSpellTwo": { "displayName": "Entzünden", "rawDisplayName": "GeneratedTip_SummonerSpell_SummonerDot_DisplayName" }
              }
            },
            {
              "riotId": "BotAlly#EUW",
              "team": "ORDER",
              "rawChampionName": "game_character_displayname_Jinx",
              "championName": "Jinx",
              "position": "BOTTOM",
              "summonerSpells": {
                "summonerSpellOne": { "displayName": "Blitz", "rawDisplayName": "GeneratedTip_SummonerSpell_SummonerFlash_DisplayName" },
                "summonerSpellTwo": { "displayName": "Barriere", "rawDisplayName": "GeneratedTip_SummonerSpell_SummonerBarrier_DisplayName" }
              }
            },
            {
              "riotId": "SupAlly#EUW",
              "team": "ORDER",
              "rawChampionName": "game_character_displayname_Thresh",
              "championName": "Thresh",
              "position": "UTILITY",
              "summonerSpells": {
                "summonerSpellOne": { "displayName": "Blitz", "rawDisplayName": "GeneratedTip_SummonerSpell_SummonerFlash_DisplayName" },
                "summonerSpellTwo": { "displayName": "Erschöpfen", "rawDisplayName": "GeneratedTip_SummonerSpell_SummonerExhaust_DisplayName" }
              }
            },
            {
              "riotId": "Enemy1#EUW",
              "team": "CHAOS",
              "rawChampionName": "game_character_displayname_Zac",
              "championName": "Zac",
              "position": "TOP",
              "summonerSpells": {
                "summonerSpellOne": { "displayName": "Blitz", "rawDisplayName": "GeneratedTip_SummonerSpell_SummonerFlash_DisplayName" },
                "summonerSpellTwo": { "displayName": "Zerschmettern", "rawDisplayName": "GeneratedTip_SummonerSpell_SummonerSmite_DisplayName" }
              }
            },
            {
              "riotId": "Enemy2#EUW",
              "team": "CHAOS",
              "rawChampionName": "game_character_displayname_Darius",
              "championName": "Darius",
              "position": "JUNGLE",
              "summonerSpells": {
                "summonerSpellOne": { "displayName": "Blitz", "rawDisplayName": "GeneratedTip_SummonerSpell_SummonerFlash_DisplayName" },
                "summonerSpellTwo": { "displayName": "Geist", "rawDisplayName": "GeneratedTip_SummonerSpell_SummonerHaste_DisplayName" }
              }
            },
            {
              "riotId": "Enemy3#EUW",
              "team": "CHAOS",
              "rawChampionName": "game_character_displayname_Orianna",
              "championName": "Orianna",
              "position": "MIDDLE",
              "summonerSpells": {
                "summonerSpellOne": { "displayName": "Blitz", "rawDisplayName": "GeneratedTip_SummonerSpell_SummonerFlash_DisplayName" },
                "summonerSpellTwo": { "displayName": "Teleport", "rawDisplayName": "GeneratedTip_SummonerSpell_SummonerTeleport_DisplayName" }
              }
            },
            {
              "riotId": "Enemy4#EUW",
              "team": "CHAOS",
              "rawChampionName": "game_character_displayname_Draven",
              "championName": "Draven",
              "position": "BOTTOM",
              "summonerSpells": {
                "summonerSpellOne": { "displayName": "Blitz", "rawDisplayName": "GeneratedTip_SummonerSpell_SummonerFlash_DisplayName" },
                "summonerSpellTwo": { "displayName": "Heilen", "rawDisplayName": "GeneratedTip_SummonerSpell_SummonerHeal_DisplayName" }
              }
            },
            {
              "riotId": "Enemy5#EUW",
              "team": "CHAOS",
              "rawChampionName": "game_character_displayname_Leona",
              "championName": "Leona",
              "position": "UTILITY",
              "summonerSpells": {
                "summonerSpellOne": { "displayName": "Blitz", "rawDisplayName": "GeneratedTip_SummonerSpell_SummonerFlash_DisplayName" },
                "summonerSpellTwo": { "displayName": "Entzünden", "rawDisplayName": "GeneratedTip_SummonerSpell_SummonerDot_DisplayName" }
              }
            }
          ]
        }
        """;

        var dataDragon = new DataDragonSyncService(
            new HttpClient(),
            NullLogger<DataDragonSyncService>.Instance,
            Path.Combine(Path.GetTempPath(), $"riftbrief_live_test_{Guid.NewGuid():N}"));

        var snapshot = LiveClientGameWatcher.TryParseAllGameData(json, dataDragon);
        Assert.NotNull(snapshot);

        var builder = new DraftContextBuilder(dataDragon, new ConfigLoader());
        var context = builder.Build(snapshot!);

        Assert.Equal("Volibear", context.MyChampion);
        Assert.Equal("JUNGLE", context.MyRole);
        Assert.False(context.IsOffRole);

        // All 10 players must be marked confirmed (no heuristic guessing!)
        Assert.All(context.Allies, a => Assert.Equal("confirmed", a.RoleConfidence));
        Assert.All(context.Enemies, e => Assert.Equal("confirmed", e.RoleConfidence));

        // Smite swap fixed: Zac is JUNGLE, Darius is TOP!
        Assert.Equal("Zac", context.Enemies.First(e => e.Role == "JUNGLE").Champion);
        Assert.Equal("Darius", context.Enemies.First(e => e.Role == "TOP").Champion);
        Assert.Equal("Orianna", context.Enemies.First(e => e.Role == "MID").Champion);
        Assert.Equal("Draven", context.Enemies.First(e => e.Role == "BOT").Champion);
        Assert.Equal("Leona", context.Enemies.First(e => e.Role == "SUPPORT").Champion);
    }

    [Fact]
    public void TryParseAllGameData_MissingEnemyJunglerAndPositions_ReturnsNullInsteadOfGuessing()
    {
        const string incompleteJson = """
        {
          "activePlayer": { "riotId": "Hendrik#EUW" },
          "gameData": { "gameMode": "CLASSIC" },
          "allPlayers": [
            { "riotId": "A1", "team": "ORDER", "rawChampionName": "game_character_displayname_Ornn", "position": "TOP", "summonerSpells": {} },
            { "riotId": "Hendrik#EUW", "team": "ORDER", "rawChampionName": "game_character_displayname_Volibear", "position": "JUNGLE", "summonerSpells": {} },
            { "riotId": "A3", "team": "ORDER", "rawChampionName": "game_character_displayname_Ahri", "position": "MIDDLE", "summonerSpells": {} },
            { "riotId": "A4", "team": "ORDER", "rawChampionName": "game_character_displayname_Jinx", "position": "BOTTOM", "summonerSpells": {} },
            { "riotId": "A5", "team": "ORDER", "rawChampionName": "game_character_displayname_Thresh", "position": "UTILITY", "summonerSpells": {} },
            { "riotId": "E1", "team": "CHAOS", "rawChampionName": "game_character_displayname_Darius", "position": "", "summonerSpells": {} },
            { "riotId": "E2", "team": "CHAOS", "rawChampionName": "game_character_displayname_Zac", "position": "", "summonerSpells": {} },
            { "riotId": "E3", "team": "CHAOS", "rawChampionName": "game_character_displayname_Orianna", "position": "", "summonerSpells": {} },
            { "riotId": "E4", "team": "CHAOS", "rawChampionName": "game_character_displayname_Draven", "position": "", "summonerSpells": {} },
            { "riotId": "E5", "team": "CHAOS", "rawChampionName": "game_character_displayname_Leona", "position": "", "summonerSpells": {} }
          ]
        }
        """;

        var dataDragon = new DataDragonSyncService(
            new HttpClient(),
            NullLogger<DataDragonSyncService>.Instance,
            Path.Combine(Path.GetTempPath(), $"riftbrief_live_test_{Guid.NewGuid():N}"));

        var snapshot = LiveClientGameWatcher.TryParseAllGameData(incompleteJson, dataDragon);
        Assert.Null(snapshot);
    }
}
