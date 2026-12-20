using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace RiftBrief.Core.Lcu;

public sealed class LcuRankProvider : ILcuRankProvider, IDisposable
{
    private readonly ILcuConnectionProvider _connectionProvider;
    private readonly ILogger<LcuRankProvider> _logger;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    public LcuRankProvider(
        ILcuConnectionProvider connectionProvider,
        ILogger<LcuRankProvider> logger,
        HttpClient? httpClient = null)
    {
        _connectionProvider = connectionProvider;
        _logger = logger;
        if (httpClient is not null)
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            _httpClient = new HttpClient(LcuWebSocketWatcher.CreateLocalLcuHttpHandler())
            {
                Timeout = TimeSpan.FromSeconds(2)
            };
            _ownsHttpClient = true;
        }
    }

    public async Task<string?> TryGetSoloQueueRankAsync(CancellationToken ct = default)
    {
        try
        {
            var credentials = await _connectionProvider.TryGetCredentialsAsync(ct).ConfigureAwait(false);
            if (credentials is null)
            {
                return null;
            }

            var requestUri = new Uri($"https://127.0.0.1:{credentials.Port}/lol-ranked/v1/current-ranked-stats");
            LcuWebSocketWatcher.EnsureLoopbackHost(requestUri);

            var basicAuth = Convert.ToBase64String(Encoding.ASCII.GetBytes($"riot:{credentials.AuthToken}"));
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basicAuth);

            using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseSoloQueueRankJson(json);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read LCU SoloQ rank.");
            return null;
        }
    }

    public static string? ParseSoloQueueRankJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("queueMap", out var queueMap) &&
            queueMap.ValueKind == JsonValueKind.Object &&
            queueMap.TryGetProperty("RANKED_SOLO_5x5", out var soloObj))
        {
            var formatted = FormatTierDivision(soloObj);
            if (!string.IsNullOrWhiteSpace(formatted))
            {
                return formatted;
            }
        }

        if (root.TryGetProperty("queues", out var queues) && queues.ValueKind == JsonValueKind.Array)
        {
            foreach (var q in queues.EnumerateArray())
            {
                if (q.TryGetProperty("queueType", out var typeProp) &&
                    string.Equals(typeProp.GetString(), "RANKED_SOLO_5x5", StringComparison.OrdinalIgnoreCase))
                {
                    var formatted = FormatTierDivision(q);
                    if (!string.IsNullOrWhiteSpace(formatted))
                    {
                        return formatted;
                    }
                }
            }
        }

        return null;
    }

    private static string? FormatTierDivision(JsonElement queueElement)
    {
        if (queueElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var tier = queueElement.TryGetProperty("tier", out var tierProp) && tierProp.ValueKind == JsonValueKind.String
            ? tierProp.GetString()?.Trim().ToUpperInvariant()
            : null;

        if (string.IsNullOrWhiteSpace(tier) ||
            tier is "NONE" or "UNRANKED")
        {
            return null;
        }

        var division = queueElement.TryGetProperty("division", out var divProp) && divProp.ValueKind == JsonValueKind.String
            ? divProp.GetString()?.Trim().ToUpperInvariant()
            : null;

        return string.IsNullOrWhiteSpace(division) || division == "NA"
            ? tier
            : $"{tier} {division}";
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
