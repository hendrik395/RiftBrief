using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RiftBrief.Core.PreScoring;

public sealed class MatchupOverridesDocument
{
    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; set; } = "1.0.0";

    [JsonPropertyName("overrides")]
    public List<MatchupOverrideEntry> Overrides { get; set; } = [];
}

public sealed class MatchupOverrideEntry
{
    [JsonPropertyName("lane")]
    public string Lane { get; set; } = string.Empty;

    [JsonPropertyName("ally_champion")]
    public string AllyChampion { get; set; } = string.Empty;

    [JsonPropertyName("enemy_champion")]
    public string EnemyChampion { get; set; } = string.Empty;

    [JsonPropertyName("early_prio_delta")]
    public double EarlyPrioDelta { get; set; }

    [JsonPropertyName("mid_prio_delta")]
    public double MidPrioDelta { get; set; }

    [JsonPropertyName("late_prio_delta")]
    public double LatePrioDelta { get; set; }

    [JsonPropertyName("note")]
    public string Note { get; set; } = string.Empty;
}

/// <summary>
/// Optional loader for curated matchup overrides (config/matchups.json).
/// Returns <see cref="Empty"/> cleanly whenever matchups.json is absent.
/// </summary>
public sealed class MatchupOverridesCatalog
{
    public const string FileName = "matchups.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly Dictionary<string, MatchupOverrideEntry> _entries;

    public static MatchupOverridesCatalog Empty { get; } = new([]);

    public int Count => _entries.Count;

    private MatchupOverridesCatalog(IEnumerable<MatchupOverrideEntry> entries)
    {
        _entries = new Dictionary<string, MatchupOverrideEntry>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry is null ||
                string.IsNullOrWhiteSpace(entry.Lane) ||
                string.IsNullOrWhiteSpace(entry.AllyChampion) ||
                string.IsNullOrWhiteSpace(entry.EnemyChampion))
            {
                continue;
            }

            var key = BuildLookupKey(entry.Lane, entry.AllyChampion, entry.EnemyChampion);
            _entries[key] = entry;
        }
    }

    public static MatchupOverridesCatalog LoadOptionalFromConfigDirectory(string? configDirectory)
    {
        if (string.IsNullOrWhiteSpace(configDirectory))
        {
            return Empty;
        }

        var path = Path.Combine(configDirectory.Trim(), FileName);
        if (!File.Exists(path))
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

    public static MatchupOverridesCatalog FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Empty;
        }

        var doc = JsonSerializer.Deserialize<MatchupOverridesDocument>(json, JsonOptions);
        if (doc is null || doc.Overrides.Count == 0)
        {
            return Empty;
        }

        return new MatchupOverridesCatalog(doc.Overrides);
    }

    public MatchupOverrideEntry? TryGetOverride(string lane, string? allyChampion, string? enemyChampion)
    {
        if (_entries.Count == 0 ||
            string.IsNullOrWhiteSpace(lane) ||
            string.IsNullOrWhiteSpace(allyChampion) ||
            string.IsNullOrWhiteSpace(enemyChampion))
        {
            return null;
        }

        var directKey = BuildLookupKey(lane, allyChampion, enemyChampion);
        if (_entries.TryGetValue(directKey, out var direct))
        {
            return direct;
        }

        var reverseKey = BuildLookupKey(lane, enemyChampion, allyChampion);
        if (_entries.TryGetValue(reverseKey, out var reverse))
        {
            return new MatchupOverrideEntry
            {
                Lane = lane.Trim().ToUpperInvariant(),
                AllyChampion = allyChampion.Trim(),
                EnemyChampion = enemyChampion.Trim(),
                EarlyPrioDelta = -reverse.EarlyPrioDelta,
                MidPrioDelta = -reverse.MidPrioDelta,
                LatePrioDelta = -reverse.LatePrioDelta,
                Note = reverse.Note
            };
        }

        return null;
    }

    private static string BuildLookupKey(string lane, string allyChampion, string enemyChampion)
    {
        var normLane = lane.Trim().ToUpperInvariant();
        var normAlly = ChampionProfileCatalog.NormalizeKey(allyChampion);
        var normEnemy = ChampionProfileCatalog.NormalizeKey(enemyChampion);
        return $"{normLane}|{normAlly}|{normEnemy}";
    }
}
