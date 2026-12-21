namespace RiftBrief.Core.Engine.RolePrediction;

/// <summary>
/// Input slot for the 5-player role prediction engine.
/// In Champ Select, <see cref="HasSmite"/> and <see cref="PinnedRole"/> are unset.
/// On Loading Screen transition, setting <see cref="HasSmite"/> (or <see cref="PinnedRole"/>)
/// constrains/pins the Jungle assignment deterministically while globally optimizing the remaining roles.
/// </summary>
public sealed record RolePredictionCandidate(
    int SlotIndex,
    int ChampionId,
    bool HasSmite = false,
    DraftRole? PinnedRole = null);

public sealed record PredictedRoleAssignment(
    int SlotIndex,
    int ChampionId,
    DraftRole AssignedRole,
    double RoleProbability,
    double LogProbability,
    bool IsPinned);

public sealed class RolePredictionResult
{
    public required IReadOnlyList<PredictedRoleAssignment> Assignments { get; init; }
    public required double TotalLogProbability { get; init; }
    public required double PosteriorConfidence { get; init; }
    public required int EvaluatedPermutations { get; init; }

    public PredictedRoleAssignment GetAssignmentForRole(DraftRole role)
        => Assignments.First(a => a.AssignedRole == role);

    public DraftRole GetRoleForSlot(int slotIndex)
        => Assignments.First(a => a.SlotIndex == slotIndex).AssignedRole;
}
