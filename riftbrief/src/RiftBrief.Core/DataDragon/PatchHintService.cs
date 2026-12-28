using System.Text.Json;
using RiftBrief.Core.Cache;
using RiftBrief.Core.Config;

namespace RiftBrief.Core.DataDragon;

public sealed record PatchHint(string Patch, string Text, IReadOnlyList<string> BuildUrls);

/// <summary>
/// Reminds once per patch to check the champion pool on U.GG. The hint waits until build
/// statistics have settled and stays until it is acknowledged.
/// </summary>
public sealed class PatchHintService
{
    private static readonly TimeSpan SettleTime = TimeSpan.FromHours(36);

    private readonly string _filePath;
    private readonly ChampionPoolConfig _pool;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PatchHintService(ChampionPoolConfig pool, string? filePath = null)
    {
        _pool = pool;
        _filePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RiftBrief",
            "patch_hint.json");
    }

    /// <param name="version">Online Data Dragon version, e.g. "16.24.1". Hotfix digits are ignored.</param>
    public async Task<PatchHint?> CheckAsync(string version, DateTimeOffset now, CancellationToken ct = default)
    {
        var champions = _pool.Champions.Where(c => !string.IsNullOrWhiteSpace(c.Name)).ToList();
        if (ToPatch(version) is not { } patch || champions.Count == 0)
        {
            return null;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var state = Read();
            if (state is null || ToPatch(state.AcknowledgedPatch) is not { } acknowledged)
            {
                // First run: the current patch is the baseline, only later ones are news.
                await WriteAsync(new State(patch.ToString(), null, null), ct).ConfigureAwait(false);
                return null;
            }

            if (patch <= acknowledged)
            {
                return null;
            }

            if (state.SeenPatch != patch.ToString() || state.SeenUtc is not { } seenUtc)
            {
                seenUtc = now;
                await WriteAsync(state with { SeenPatch = patch.ToString(), SeenUtc = now }, ct).ConfigureAwait(false);
            }

            if (now - seenUtc < SettleTime)
            {
                return null;
            }

            return new PatchHint(
                patch.ToString(),
                $"Neuer Patch {patch} – {string.Join(", ", champions.Select(c => c.Name))} auf U.GG prüfen",
                champions.Select(c => BuildUrl(c.Name)).ToList());
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task AcknowledgeAsync(string patch, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await WriteAsync(new State(patch, null, null), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private string BuildUrl(string champion)
    {
        var slug = string.Concat(champion.Where(char.IsAsciiLetterOrDigit)).ToLowerInvariant();
        return $"https://u.gg/lol/champions/{slug}/build/{_pool.PrimaryRole.Trim().ToLowerInvariant()}";
    }

    private static Version? ToPatch(string? version)
        => Version.TryParse(version, out var parsed) ? new Version(parsed.Major, parsed.Minor) : null;

    private State? Read()
    {
        try
        {
            return File.Exists(_filePath) ? JsonSerializer.Deserialize<State>(File.ReadAllText(_filePath)) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private Task WriteAsync(State state, CancellationToken ct)
        => AtomicFileWriter.WriteTextAtomicallyAsync(_filePath, JsonSerializer.Serialize(state), ct);

    private sealed record State(string? AcknowledgedPatch, string? SeenPatch, DateTimeOffset? SeenUtc);
}
