using RiftBrief.Core.Models;

namespace RiftBrief.Core.Lcu;

/// <summary>Riot game ID and queue of the running match.</summary>
public sealed record LcuMatchIdentity(long GameId, int QueueId);

public interface ILcuGameflowProvider
{
    Task<LcuSessionSnapshot?> TryGetGameflowSessionSnapshotAsync(
        int? fallbackLocalChampionId = null,
        CancellationToken ct = default);

    /// <summary>
    /// Reads only game ID and queue, independent of the strict roster checks above.
    /// Returns null while the LCU has not assigned both.
    /// </summary>
    Task<LcuMatchIdentity?> TryGetMatchIdentityAsync(CancellationToken ct = default);
}
