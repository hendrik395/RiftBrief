using System.Text.Json;
using RiftBrief.Core.Models;

namespace RiftBrief.Core.Mocks;

public sealed class MockDraftLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private int _cycleIndex;

    public string MocksDirectory { get; }

    public MockDraftLoader(string? mocksDirectory = null)
    {
        MocksDirectory = ResolveMocksDirectory(mocksDirectory);
    }

    public IReadOnlyList<string> ListMockFiles()
    {
        if (!Directory.Exists(MocksDirectory))
        {
            return [];
        }

        return Directory
            .GetFiles(MocksDirectory, "mock_*.json")
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<(string FileName, LcuSessionSnapshot Snapshot)> LoadMockAsync(
        int oneBasedIndex,
        CancellationToken ct = default)
    {
        var files = ListMockFiles();
        if (files.Count == 0)
        {
            throw new FileNotFoundException($"No mock_*.json files found in '{MocksDirectory}'.");
        }

        var safeIndex = Math.Clamp(oneBasedIndex - 1, 0, files.Count - 1);
        var path = files[safeIndex];
        var json = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        var snapshot = JsonSerializer.Deserialize<LcuSessionSnapshot>(json, JsonOptions)
            ?? throw new InvalidDataException($"Mock draft '{path}' could not be deserialized.");

        return (Path.GetFileName(path), snapshot);
    }

    public Task<(string FileName, LcuSessionSnapshot Snapshot)> LoadNextMockAsync(CancellationToken ct = default)
    {
        var files = ListMockFiles();
        if (files.Count == 0)
        {
            throw new FileNotFoundException($"No mock_*.json files found in '{MocksDirectory}'.");
        }

        var current = (_cycleIndex++ % files.Count) + 1;
        return LoadMockAsync(current, ct);
    }

    private static string ResolveMocksDirectory(string? explicitDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
        {
            return explicitDirectory;
        }

        var baseCandidate = Path.Combine(AppContext.BaseDirectory, "mocks");
        if (Directory.Exists(baseCandidate))
        {
            return baseCandidate;
        }

        var currentCandidate = Path.Combine(Directory.GetCurrentDirectory(), "mocks");
        if (Directory.Exists(currentCandidate))
        {
            return currentCandidate;
        }

        return baseCandidate;
    }
}
