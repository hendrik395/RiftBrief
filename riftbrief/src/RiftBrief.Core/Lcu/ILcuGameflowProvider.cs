using RiftBrief.Core.Models;

namespace RiftBrief.Core.Lcu;

public interface ILcuGameflowProvider
{
    Task<LcuSessionSnapshot?> TryGetGameflowSessionSnapshotAsync(
        int? fallbackLocalChampionId = null,
        CancellationToken ct = default);
}
