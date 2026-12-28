namespace RiftBrief.Core.Config;

public sealed class AppSettings
{
    public const string GeminiApiKeyEnvVar = "RIFTBRIEF_GEMINI_API_KEY";

    public GeminiSettings Gemini { get; set; } = new();
    public string Region { get; set; } = "euw";
    public string DefaultSoloRank { get; set; } = "PLATINUM";
    public FeatureFlags Features { get; set; } = new();

    public string? ResolveGeminiApiKey(Func<string, string?>? getEnvironmentVariable = null)
    {
        var envReader = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        var fromEnv = envReader(GeminiApiKeyEnvVar);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return fromEnv.Trim();
        }

        return string.IsNullOrWhiteSpace(Gemini.ApiKey) ? null : Gemini.ApiKey.Trim();
    }
}

public sealed class GeminiSettings
{
    public const string DefaultModel = "gemini-3.5-flash-lite";
    public const int DefaultTimeoutMs = 4500;

    public string Model { get; set; } = DefaultModel;
    public int TimeoutMs { get; set; } = DefaultTimeoutMs;
    public double Temperature { get; set; } = 0.1;
    public string? ApiKey { get; set; }
}

public sealed class FeatureFlags
{
    public bool MinimizeToTrayOnClose { get; set; } = true;
}
