using System.Text.Json;
using RiftBrief.Core.Cache;

namespace RiftBrief.Core.PostGame;

public sealed record PendingReview(string MatchId, DateTimeOffset CapturedUtc);

/// <summary>
/// Matches waiting for a RiftReview run. Persisted at game start, so neither a client exit,
/// an LCU reconnect nor a RiftBrief restart loses the match.
/// </summary>
public sealed class PendingReviewStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _filePath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PendingReviewStore(string? filePath = null)
    {
        _filePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RiftBrief",
            "pending_reviews.json");
    }

    public async Task<IReadOnlyList<PendingReview>> LoadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return Read();
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task AddAsync(PendingReview review, CancellationToken ct = default)
        => UpdateAsync(
            list => list.Any(r => r.MatchId == review.MatchId) ? list : [.. list, review],
            ct);

    public Task RemoveAsync(string matchId, CancellationToken ct = default)
        => UpdateAsync(list => list.Where(r => r.MatchId != matchId).ToList(), ct);

    private async Task UpdateAsync(
        Func<List<PendingReview>, List<PendingReview>> update,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = Read();
            var updated = update(current);
            if (updated.Count != current.Count)
            {
                await AtomicFileWriter
                    .WriteTextAtomicallyAsync(_filePath, JsonSerializer.Serialize(updated, JsonOptions), ct)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private List<PendingReview> Read()
    {
        if (!File.Exists(_filePath))
        {
            return [];
        }

        try
        {
            var entries = JsonSerializer.Deserialize<List<PendingReview?>>(File.ReadAllText(_filePath)) ?? [];
            return entries.OfType<PendingReview>().Where(r => !string.IsNullOrWhiteSpace(r.MatchId)).ToList();
        }
        catch (JsonException)
        {
            // A damaged queue must not disable the feature; at worst one review has to be started by hand.
            return [];
        }
    }
}
