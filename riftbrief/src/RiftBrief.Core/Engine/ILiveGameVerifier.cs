namespace RiftBrief.Core.Engine;

public sealed record LiveGameVerificationResult(
    bool IsVerified,
    IReadOnlyList<string> Notes);

/// <summary>
/// v2 extension point for verifying flex picks and keystones against Riot's local Live Client Data API (127.0.0.1:2999).
/// Inactive in v1 unless EnableLiveClientVerification is enabled.
/// </summary>
public interface ILiveGameVerifier
{
    Task<LiveGameVerificationResult> VerifyAtGameStartAsync(CancellationToken ct = default);
}

public sealed class NoOpLiveGameVerifier : ILiveGameVerifier
{
    public Task<LiveGameVerificationResult> VerifyAtGameStartAsync(CancellationToken ct = default)
        => Task.FromResult(new LiveGameVerificationResult(false, []));
}
