namespace RiftBrief.Core.Config;

public sealed class AppSettings
{
    public const string GeminiApiKeyEnvVar = "RIFTBRIEF_GEMINI_API_KEY";

    public GeminiSettings Gemini { get; set; } = new();
    public string Region { get; set; } = "euw";
    public string DefaultSoloRank { get; set; } = "PLATINUM";
    public FeatureFlags Features { get; set; } = new();

    public string? ResolveGeminiApiKey()
    {
        var fromEnv = Environment.GetEnvironmentVariable(GeminiApiKeyEnvVar);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return fromEnv.Trim();
        }

        return string.IsNullOrWhiteSpace(Gemini.ApiKey) ? null : Gemini.ApiKey.Trim();
    }
}

public sealed class GeminiSettings
{
    public string Model { get; set; } = "gemini-2.5-flash";
    public int TimeoutMs { get; set; } = 15000;
    public double Temperature { get; set; } = 0.2;
    public string? ApiKey { get; set; }
}

public sealed class FeatureFlags
{
    public bool EnableDraftAdvisor { get; set; }
    public bool EnableTts { get; set; }
    public bool EnableLiveClientVerification { get; set; }
    public bool MinimizeToTrayOnClose { get; set; } = true;
}
