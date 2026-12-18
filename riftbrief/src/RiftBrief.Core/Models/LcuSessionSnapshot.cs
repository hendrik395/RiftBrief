using System.Text.Json.Serialization;

namespace RiftBrief.Core.Models;

public sealed class LcuSessionSnapshot
{
    [JsonPropertyName("gameId")]
    public long GameId { get; set; }

    [JsonPropertyName("localPlayerCellId")]
    public int LocalPlayerCellId { get; set; }

    [JsonPropertyName("timer")]
    public LcuTimer Timer { get; set; } = new();

    [JsonPropertyName("myTeam")]
    public List<LcuTeamMember> MyTeam { get; set; } = [];

    [JsonPropertyName("theirTeam")]
    public List<LcuTeamMember> TheirTeam { get; set; } = [];

    [JsonPropertyName("actions")]
    public List<List<LcuAction>> Actions { get; set; } = [];

    [JsonPropertyName("bans")]
    public LcuBans Bans { get; set; } = new();
}

public sealed class LcuTimer
{
    [JsonPropertyName("phase")]
    public string Phase { get; set; } = string.Empty;

    [JsonPropertyName("adjustedTimeLeftInPhase")]
    public long AdjustedTimeLeftInPhase { get; set; }

    [JsonPropertyName("isInfinite")]
    public bool IsInfinite { get; set; }
}

public sealed class LcuTeamMember
{
    [JsonPropertyName("cellId")]
    public int CellId { get; set; }

    [JsonPropertyName("championId")]
    public int ChampionId { get; set; }

    [JsonPropertyName("championPickIntent")]
    public int ChampionPickIntent { get; set; }

    [JsonPropertyName("spell1Id")]
    public int Spell1Id { get; set; }

    [JsonPropertyName("spell2Id")]
    public int Spell2Id { get; set; }

    [JsonPropertyName("assignedPosition")]
    public string AssignedPosition { get; set; } = string.Empty;
}

public sealed class LcuAction
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("actorCellId")]
    public int ActorCellId { get; set; }

    [JsonPropertyName("championId")]
    public int ChampionId { get; set; }

    [JsonPropertyName("completed")]
    public bool Completed { get; set; }

    [JsonPropertyName("isInProgress")]
    public bool IsInProgress { get; set; }

    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;
}

public sealed class LcuBans
{
    [JsonPropertyName("myTeamBans")]
    public List<int> MyTeamBans { get; set; } = [];

    [JsonPropertyName("theirTeamBans")]
    public List<int> TheirTeamBans { get; set; } = [];
}
