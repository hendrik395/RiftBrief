using System.Text.Json.Serialization;
using RiftBrief.Core.Config;
using RiftBrief.Core.Lcu;

namespace RiftBrief.Core.Models;

public sealed class DraftContextPayload
{
    [JsonPropertyName("patch")]
    public string Patch { get; set; } = string.Empty;

    [JsonPropertyName("region")]
    public string Region { get; set; } = "euw";

    [JsonPropertyName("my_elo")]
    public string MyElo { get; set; } = "PLATINUM";

    [JsonPropertyName("my_role")]
    public string MyRole { get; set; } = "JUNGLE";

    /// <summary>Die eigentliche Main-Rolle des Spielers (aus champion_pool.json, z. B. JUNGLE).</summary>
    [JsonPropertyName("main_role")]
    public string MainRole { get; set; } = "JUNGLE";

    /// <summary>True, wenn der Spieler in diesem Match nicht auf seiner Main-Rolle spielt (Autofill / Off-Role).</summary>
    [JsonPropertyName("is_off_role")]
    public bool IsOffRole { get; set; }

    [JsonPropertyName("my_champion")]
    public string MyChampion { get; set; } = string.Empty;

    [JsonPropertyName("my_champion_profile")]
    public ChampionProfile? MyChampionProfile { get; set; }

    [JsonPropertyName("allies")]
    public List<DraftPlayerEntry> Allies { get; set; } = [];

    [JsonPropertyName("enemies")]
    public List<DraftPlayerEntry> Enemies { get; set; } = [];

    [JsonPropertyName("computed_flags")]
    public ComputedDraftFlags ComputedFlags { get; set; } = new();

    [JsonPropertyName("patch_delta_context")]
    public string PatchDeltaContext { get; set; } = string.Empty;

    [JsonPropertyName("personal_matchup_notes")]
    public List<MatchupMemoryEntry> PersonalMatchupNotes { get; set; } = [];

    [JsonPropertyName("my_item_sets")]
    public List<LcuItemSetSummary> MyItemSets { get; set; } = [];

    [JsonPropertyName("my_rune_pages")]
    public List<LcuRunePageSummary> MyRunePages { get; set; } = [];

    [JsonPropertyName("meta_rune_recommendations")]
    public List<LcuRunePageSummary> MetaRuneRecommendations { get; set; } = [];
}

public sealed class DraftPlayerEntry
{
    [JsonPropertyName("role")]
    public string Role { get; set; } = "UNKNOWN";

    [JsonPropertyName("role_confidence")]
    public string RoleConfidence { get; set; } = "confirmed";

    [JsonPropertyName("champion")]
    public string Champion { get; set; } = string.Empty;

    [JsonPropertyName("summoners")]
    public List<string> Summoners { get; set; } = [];

    [JsonPropertyName("is_local_player")]
    public bool IsLocalPlayer { get; set; }
}
