using RiftBrief.Core.Models;
using RiftBrief.Core.PreScoring;

namespace RiftBrief.Core.Ai;

public interface IBriefingCoachClient
{
    Task<BriefingResult> GenerateBriefingAsync(
        MatchDossier dossier,
        string draftFingerprint,
        CancellationToken ct = default);
}
