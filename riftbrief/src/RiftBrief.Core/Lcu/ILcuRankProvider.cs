namespace RiftBrief.Core.Lcu;

public interface ILcuRankProvider
{
    Task<string?> TryGetSoloQueueRankAsync(CancellationToken ct = default);
}
