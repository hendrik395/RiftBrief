namespace RiftBrief.Core.Knowledge;

public enum KnowledgeSyncStatus
{
    Updated,
    UpToDate,
    Fallback
}

public sealed record KnowledgeSyncResult(
    KnowledgeSyncStatus Status,
    string? LastSyncRaw,
    DateTimeOffset? LastSync,
    string? Reason = null);

public sealed record KnowledgeSyncProcessResult(
    int ExitCode,
    string StandardOutput,
    string StandardError);

/// <summary>
/// Non-blocking startup sync hook for external LoL_Jungle knowledge files.
/// Never throws on errors and always degrades cleanly to offline fallback.
/// </summary>
public interface IKnowledgeSyncService
{
    Task<KnowledgeSyncResult> SyncOnceAsync(CancellationToken ct = default);
}
