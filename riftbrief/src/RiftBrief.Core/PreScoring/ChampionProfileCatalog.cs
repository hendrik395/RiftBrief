using System.Text;
using System.Text.Json;

namespace RiftBrief.Core.PreScoring;

public interface IChampionProfileCatalog
{
    string SchemaVersion { get; }
    string SourcePatch { get; }
    string UpdatedAt { get; }
    int Count { get; }
    IReadOnlyCollection<ChampionTacticalProfile> All { get; }
    ChampionTacticalProfile? TryGetById(int championId);
    ChampionTacticalProfile? TryGetByNameOrKey(string? nameOrKey);
}

/// <summary>
/// Read-only in-memory catalog deserialized from champion_profiles.json with resilient ID, Key, and Name lookup.
/// </summary>
public sealed class ChampionProfileCatalog : IChampionProfileCatalog
{
    public const string FileName = "champion_profiles.json";
    private const int MaxParentWalkLevels = 6;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly Dictionary<int, ChampionTacticalProfile> _byId;
    private readonly Dictionary<string, ChampionTacticalProfile> _byExact;
    private readonly Dictionary<string, ChampionTacticalProfile> _byNormalized;
    private readonly List<ChampionTacticalProfile> _all;

    public static ChampionProfileCatalog Empty { get; } = new(
        "1.0.0",
        string.Empty,
        string.Empty,
        []);

    public string SchemaVersion { get; }
    public string SourcePatch { get; }
    public string UpdatedAt { get; }
    public int Count => _all.Count;
    public IReadOnlyCollection<ChampionTacticalProfile> All => _all;

    private ChampionProfileCatalog(
        string schemaVersion,
        string sourcePatch,
        string updatedAt,
        IEnumerable<ChampionTacticalProfile> profiles)
    {
        SchemaVersion = schemaVersion;
        SourcePatch = sourcePatch;
        UpdatedAt = updatedAt;

        _all = [];
        _byId = [];
        _byExact = new Dictionary<string, ChampionTacticalProfile>(StringComparer.OrdinalIgnoreCase);
        _byNormalized = new Dictionary<string, ChampionTacticalProfile>(StringComparer.Ordinal);

        foreach (var profile in profiles)
        {
            if (profile is null)
            {
                continue;
            }

            _all.Add(profile);
            if (profile.ChampionId > 0)
            {
                _byId[profile.ChampionId] = profile;
            }

            RegisterAlias(profile.Key, profile);
            RegisterAlias(profile.Name, profile);
        }
    }

    public ChampionTacticalProfile? TryGetById(int championId)
    {
        if (championId <= 0)
        {
            return null;
        }

        return _byId.TryGetValue(championId, out var profile) ? profile : null;
    }

    public ChampionTacticalProfile? TryGetByNameOrKey(string? nameOrKey)
    {
        if (string.IsNullOrWhiteSpace(nameOrKey))
        {
            return null;
        }

        var trimmed = nameOrKey.Trim();
        if (_byExact.TryGetValue(trimmed, out var exact))
        {
            return exact;
        }

        var normalized = NormalizeKey(trimmed);
        if (normalized.Length > 0 && _byNormalized.TryGetValue(normalized, out var normMatch))
        {
            return normMatch;
        }

        return null;
    }

    public static ChampionProfileCatalog FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Empty;
        }

        var doc = JsonSerializer.Deserialize<ChampionProfilesDocument>(json, JsonOptions);
        if (doc is null || doc.Champions.Count == 0)
        {
            return Empty;
        }

        return new ChampionProfileCatalog(
            doc.SchemaVersion,
            doc.SourcePatch,
            doc.UpdatedAt,
            doc.Champions.Values);
    }

    public static ChampionProfileCatalog LoadFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return Empty;
        }

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            return FromJson(json);
        }
        catch (IOException)
        {
            return Empty;
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    public static ChampionProfileCatalog LoadFromConfigDirectory(string? configDirectory = null)
    {
        var path = ResolveFilePath(configDirectory);
        return path is null ? Empty : LoadFromFile(path);
    }

    private static string? ResolveFilePath(string? explicitConfigDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitConfigDirectory))
        {
            var direct = Path.Combine(explicitConfigDirectory.Trim(), FileName);
            return File.Exists(direct) ? direct : null;
        }

        var baseConfig = Path.Combine(AppContext.BaseDirectory, "config", FileName);
        if (File.Exists(baseConfig))
        {
            return baseConfig;
        }

        var current = new DirectoryInfo(AppContext.BaseDirectory).Parent;
        for (var level = 0; level < MaxParentWalkLevels && current is not null; level++)
        {
            var candidates = new[]
            {
                Path.Combine(current.FullName, "config", FileName),
                Path.Combine(current.FullName, "riftbrief", "config", FileName),
                Path.Combine(current.FullName, "data", FileName)
            };

            foreach (var candidate in candidates)
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            current = current.Parent;
        }

        return null;
    }

    private void RegisterAlias(string? alias, ChampionTacticalProfile profile)
    {
        if (string.IsNullOrWhiteSpace(alias))
        {
            return;
        }

        var trimmed = alias.Trim();
        _byExact.TryAdd(trimmed, profile);

        var normalized = NormalizeKey(trimmed);
        if (normalized.Length > 0)
        {
            _byNormalized.TryAdd(normalized, profile);
        }
    }

    internal static string NormalizeKey(string input)
    {
        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return sb.ToString();
    }
}
