namespace RiftBrief.Core.Lcu;

public sealed record LcuCredentials(int Port, string AuthToken, string Protocol, int ProcessId);

public interface ILcuConnectionProvider
{
    Task<LcuCredentials?> TryGetCredentialsAsync(CancellationToken ct = default);
}
