using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RiftBrief.Core.Config;
using RiftBrief.Core.Engine;
using RiftBrief.Core.Models;

namespace RiftBrief.Core.Ai;

public sealed class GeminiCoachClient : IBriefingCoachClient
{
    private const string EndpointTemplate = "https://generativelanguage.googleapis.com/v1beta/models/{0}:generateContent";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly ConfigLoader _configLoader;
    private readonly ILogger<GeminiCoachClient> _logger;
    private readonly AppSettings? _overrideSettings;

    public GeminiCoachClient(
        HttpClient httpClient,
        ConfigLoader configLoader,
        ILogger<GeminiCoachClient> logger,
        AppSettings? overrideSettings = null)
    {
        _httpClient = httpClient;
        _configLoader = configLoader;
        _logger = logger;
        _overrideSettings = overrideSettings;
    }

    public async Task<BriefingResult> GenerateBriefingAsync(
        DraftContextPayload context,
        string draftFingerprint,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var settings = _overrideSettings ?? _configLoader.LoadAppSettings();
        var apiKey = settings.ResolveGeminiApiKey();

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _logger.LogInformation("No Gemini API key configured; returning deterministic Offline-Fallback.");
            return CreateFallbackResult(
                context,
                draftFingerprint,
                sw.ElapsedMilliseconds,
                "Kein Gemini API-Key gesetzt (RIFTBRIEF_GEMINI_API_KEY)");
        }

        var timeoutMs = settings.Gemini.TimeoutMs > 0 ? settings.Gemini.TimeoutMs : 15000;
        var model = string.IsNullOrWhiteSpace(settings.Gemini.Model) ? "gemini-2.5-flash" : settings.Gemini.Model.Trim();
        var url = string.Format(EndpointTemplate, Uri.EscapeDataString(model));

        var generationConfig = new Dictionary<string, object>
        {
            ["temperature"] = settings.Gemini.Temperature,
            ["responseMimeType"] = "application/json",
            ["responseSchema"] = CoachPromptTemplates.GetResponseSchema(context)
        };

        if (model.StartsWith("gemini-2.5-flash", StringComparison.OrdinalIgnoreCase))
        {
            generationConfig["thinkingConfig"] = new { thinkingBudget = 0 };
        }

        var requestBody = new
        {
            systemInstruction = new
            {
                parts = new[] { new { text = CoachPromptTemplates.GetSystemPrompt(context) } }
            },
            contents = new[]
            {
                new
                {
                    role = "user",
                    parts = new[] { new { text = CoachPromptTemplates.BuildUserPrompt(context) } }
                }
            },
            generationConfig
        };

        var payloadJson = JsonSerializer.Serialize(requestBody);

        using var timeoutCts = new CancellationTokenSource(timeoutMs);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Add("x-goog-api-key", apiKey);
            request.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");

            using var response = await _httpClient.SendAsync(request, linkedCts.Token).ConfigureAwait(false);
            var responseBody = await response.Content.ReadAsStringAsync(linkedCts.Token).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "Gemini API returned HTTP {StatusCode}: {Body}",
                    (int)response.StatusCode,
                    Truncate(responseBody, 300));
                return CreateFallbackResult(
                    context,
                    draftFingerprint,
                    sw.ElapsedMilliseconds,
                    $"Gemini HTTP {(int)response.StatusCode}");
            }

            var briefing = ParseGeminiResponse(responseBody);
            briefing.IsOffRole = context.IsOffRole;
            briefing.MyRole = context.MyRole;
            sw.Stop();

            return new BriefingResult
            {
                Briefing = briefing,
                IsOfflineFallback = false,
                LatencyMs = sw.ElapsedMilliseconds,
                Patch = context.Patch,
                MyChampion = context.MyChampion,
                DraftFingerprint = draftFingerprint,
                GeneratedAtUtc = DateTimeOffset.UtcNow
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Dodge or app shutdown cancelled this draft immediately.
            throw;
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Gemini request timed out after {TimeoutMs} ms; returning Offline-Fallback.", timeoutMs);
            return CreateFallbackResult(
                context,
                draftFingerprint,
                sw.ElapsedMilliseconds,
                $"Timeout > {timeoutMs} ms");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Gemini request failed; returning Offline-Fallback.");
            return CreateFallbackResult(
                context,
                draftFingerprint,
                sw.ElapsedMilliseconds,
                $"API-Fehler: {ex.GetType().Name}");
        }
    }

    public static PreGameBriefing ParseGeminiResponse(string envelopeJson)
    {
        using var doc = JsonDocument.Parse(envelopeJson);
        if (!doc.RootElement.TryGetProperty("candidates", out var candidates) ||
            candidates.ValueKind != JsonValueKind.Array ||
            candidates.GetArrayLength() == 0)
        {
            throw new InvalidDataException("Gemini response contained no candidates.");
        }

        var firstCandidate = candidates[0];
        if (!firstCandidate.TryGetProperty("content", out var content) ||
            !content.TryGetProperty("parts", out var parts) ||
            parts.ValueKind != JsonValueKind.Array ||
            parts.GetArrayLength() == 0)
        {
            throw new InvalidDataException("Gemini candidate contained no content parts.");
        }

        var text = parts[0].TryGetProperty("text", out var textProp)
            ? textProp.GetString()
            : null;

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidDataException("Gemini response text part was empty.");
        }

        return ParseBriefingJson(text);
    }

    public static PreGameBriefing ParseBriefingJson(string briefingJson)
    {
        var cleaned = StripMarkdownFences(briefingJson);
        var briefing = JsonSerializer.Deserialize<PreGameBriefing>(cleaned, JsonOptions)
            ?? throw new InvalidDataException("Deserialized PreGameBriefing was null.");

        return briefing;
    }

    private static string StripMarkdownFences(string text)
    {
        var trimmed = text.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var firstNewLine = trimmed.IndexOf('\n');
        if (firstNewLine < 0)
        {
            return trimmed;
        }

        var inner = trimmed[(firstNewLine + 1)..];
        var lastFence = inner.LastIndexOf("```", StringComparison.Ordinal);
        if (lastFence >= 0)
        {
            inner = inner[..lastFence];
        }

        return inner.Trim();
    }

    private static BriefingResult CreateFallbackResult(
        DraftContextPayload context,
        string draftFingerprint,
        long latencyMs,
        string reason)
    {
        return new BriefingResult
        {
            Briefing = FallbackBriefingBuilder.Build(context),
            IsOfflineFallback = true,
            FallbackReason = reason,
            LatencyMs = latencyMs,
            Patch = context.Patch,
            MyChampion = context.MyChampion,
            DraftFingerprint = draftFingerprint,
            GeneratedAtUtc = DateTimeOffset.UtcNow
        };
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];
}
