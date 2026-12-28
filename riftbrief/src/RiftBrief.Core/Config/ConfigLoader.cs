using System.Text.Json;

namespace RiftBrief.Core.Config;

public sealed class ConfigLoader
{
    public const int MaxPatchDeltaChars = 1500;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public string ConfigDirectory { get; }

    public ConfigLoader(string? configDirectory = null)
    {
        ConfigDirectory = ResolveConfigDirectory(configDirectory);
    }

    public AppSettings LoadAppSettings()
    {
        var basePath = Path.Combine(ConfigDirectory, "appsettings.json");
        var settings = File.Exists(basePath)
            ? DeserializeFile<AppSettings>(basePath) ?? new AppSettings()
            : new AppSettings();

        // Security invariant: never accept an API key from tracked appsettings.json.
        // API keys may only originate from gitignored appsettings.local.json or environment variables.
        settings.Gemini.ApiKey = null;

        var localPath = Path.Combine(ConfigDirectory, "appsettings.local.json");
        if (File.Exists(localPath))
        {
            var local = DeserializeFile<AppSettingsOverride>(localPath);
            if (local is not null)
            {
                if (!string.IsNullOrWhiteSpace(local.Region))
                {
                    settings.Region = local.Region.Trim();
                }

                if (!string.IsNullOrWhiteSpace(local.DefaultSoloRank))
                {
                    settings.DefaultSoloRank = local.DefaultSoloRank.Trim();
                }

                if (local.Gemini is not null)
                {
                    if (!string.IsNullOrWhiteSpace(local.Gemini.Model))
                        settings.Gemini.Model = local.Gemini.Model.Trim();
                    if (local.Gemini.TimeoutMs is > 0)
                        settings.Gemini.TimeoutMs = local.Gemini.TimeoutMs.Value;
                    if (local.Gemini.Temperature is >= 0)
                        settings.Gemini.Temperature = local.Gemini.Temperature.Value;
                    if (!string.IsNullOrWhiteSpace(local.Gemini.ApiKey))
                        settings.Gemini.ApiKey = local.Gemini.ApiKey.Trim();
                }

                if (!string.IsNullOrWhiteSpace(local.RiftReview?.Directory))
                {
                    settings.RiftReview.Directory = local.RiftReview.Directory.Trim();
                }

                if (local.Features is not null)
                {
                    if (local.Features.MinimizeToTrayOnClose.HasValue)
                        settings.Features.MinimizeToTrayOnClose = local.Features.MinimizeToTrayOnClose.Value;
                }
            }
        }

        return settings;
    }

    public ChampionPoolConfig LoadChampionPool()
    {
        var path = Path.Combine(ConfigDirectory, "champion_pool.json");
        return File.Exists(path)
            ? DeserializeFile<ChampionPoolConfig>(path) ?? new ChampionPoolConfig()
            : new ChampionPoolConfig();
    }

    public MetaRulesConfig LoadMetaRules()
    {
        var path = Path.Combine(ConfigDirectory, "meta_rules.json");
        return File.Exists(path)
            ? DeserializeFile<MetaRulesConfig>(path) ?? new MetaRulesConfig()
            : new MetaRulesConfig();
    }

    public string LoadPatchDelta(int maxChars = MaxPatchDeltaChars)
    {
        var path = Path.Combine(ConfigDirectory, "patch_delta.md");
        if (!File.Exists(path))
        {
            return string.Empty;
        }

        var content = File.ReadAllText(path).Trim();
        if (content.Length <= maxChars)
        {
            return content;
        }

        return content[..maxChars].TrimEnd();
    }

    public List<MatchupMemoryEntry> LoadMatchupMemory()
    {
        var path = Path.Combine(ConfigDirectory, "matchup_memory.json");
        return File.Exists(path)
            ? DeserializeFile<List<MatchupMemoryEntry>>(path) ?? []
            : [];
    }

    private static T? DeserializeFile<T>(string path)
    {
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<T>(json, JsonOptions);
    }

    private static string ResolveConfigDirectory(string? explicitDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
        {
            return explicitDirectory;
        }

        var baseCandidate = Path.Combine(AppContext.BaseDirectory, "config");
        if (Directory.Exists(baseCandidate))
        {
            return baseCandidate;
        }

        var currentCandidate = Path.Combine(Directory.GetCurrentDirectory(), "config");
        if (Directory.Exists(currentCandidate))
        {
            return currentCandidate;
        }

        return baseCandidate;
    }

    private sealed class AppSettingsOverride
    {
        public GeminiOverride? Gemini { get; set; }
        public string? Region { get; set; }
        public string? DefaultSoloRank { get; set; }
        public FeatureFlagsOverride? Features { get; set; }
        public RiftReviewOverride? RiftReview { get; set; }
    }

    private sealed class GeminiOverride
    {
        public string? Model { get; set; }
        public int? TimeoutMs { get; set; }
        public double? Temperature { get; set; }
        public string? ApiKey { get; set; }
    }

    private sealed class RiftReviewOverride
    {
        public string? Directory { get; set; }
    }

    private sealed class FeatureFlagsOverride
    {
        public bool? MinimizeToTrayOnClose { get; set; }
    }
}
