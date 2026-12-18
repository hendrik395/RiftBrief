using RiftBrief.Core.Models;

namespace RiftBrief.Core.Ai;

public interface IBriefingCoachClient
{
    Task<BriefingResult> GenerateBriefingAsync(
        DraftContextPayload context,
        string draftFingerprint,
        CancellationToken ct = default);
}
