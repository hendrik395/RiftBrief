using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RiftBrief.Core.Models;

namespace RiftBrief.Core.Lcu;

public enum LcuConnectionStatus
{
    WaitingForClient,
    Connected,
    InChampSelect,
    Error
}

public sealed class LcuWebSocketWatcher : IDisposable
{
    private const string ChampSelectEventTopic = "OnJsonApiEvent_lol-champ-select_v1_session";
    private const string GameflowPhaseEventTopic = "OnJsonApiEvent_lol-gameflow_v1_gameflow-phase";
    private static readonly TimeSpan ReconnectPollInterval = TimeSpan.FromSeconds(5);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly ILcuConnectionProvider _connectionProvider;
    private readonly MatchSessionCoordinator _coordinator;
    private readonly ILogger<LcuWebSocketWatcher> _logger;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    public event Action<LcuConnectionStatus>? OnConnectionStatusChanged;

    public LcuWebSocketWatcher(
        ILcuConnectionProvider connectionProvider,
        MatchSessionCoordinator coordinator,
        ILogger<LcuWebSocketWatcher> logger,
        HttpClient? httpClient = null)
    {
        _connectionProvider = connectionProvider;
        _coordinator = coordinator;
        _logger = logger;
        if (httpClient is not null)
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            _httpClient = new HttpClient(CreateLocalLcuHttpHandler())
            {
                Timeout = TimeSpan.FromSeconds(4)
            };
            _ownsHttpClient = true;
        }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        OnConnectionStatusChanged?.Invoke(LcuConnectionStatus.WaitingForClient);

        while (!ct.IsCancellationRequested)
        {
            LcuCredentials? credentials = null;
            try
            {
                credentials = await _connectionProvider.TryGetCredentialsAsync(ct).ConfigureAwait(false);
                if (credentials is null)
                {
                    OnConnectionStatusChanged?.Invoke(LcuConnectionStatus.WaitingForClient);
                    await Task.Delay(ReconnectPollInterval, ct).ConfigureAwait(false);
                    continue;
                }

                await ConnectAndListenAsync(credentials, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "LCU WebSocket session interrupted (Port {Port}). Reconnecting in 5s.", credentials?.Port);
                _coordinator.HandleConnectionLost();
                OnConnectionStatusChanged?.Invoke(LcuConnectionStatus.WaitingForClient);
                try
                {
                    await Task.Delay(ReconnectPollInterval, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    private async Task ConnectAndListenAsync(LcuCredentials credentials, CancellationToken ct)
    {
        var authBytes = Encoding.ASCII.GetBytes($"riot:{credentials.AuthToken}");
        var basicAuth = Convert.ToBase64String(authBytes);

        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Authorization", $"Basic {basicAuth}");
        ws.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true; // Only connects to 127.0.0.1 below.

        var wsUri = new Uri($"wss://127.0.0.1:{credentials.Port}/");
        EnsureLoopbackHost(wsUri);

        await ws.ConnectAsync(wsUri, ct).ConfigureAwait(false);
        OnConnectionStatusChanged?.Invoke(LcuConnectionStatus.Connected);
        _logger.LogInformation("Connected to LCU WebSocket on port {Port}.", credentials.Port);

        await SubscribeTopicAsync(ws, GameflowPhaseEventTopic, ct).ConfigureAwait(false);
        await SubscribeTopicAsync(ws, ChampSelectEventTopic, ct).ConfigureAwait(false);

        await ProbeInitialGameflowPhaseAsync(credentials, basicAuth, ct).ConfigureAwait(false);
        await ProbeInitialSessionAsync(credentials, basicAuth, ct).ConfigureAwait(false);

        var buffer = new byte[16 * 1024];
        using var messageStream = new MemoryStream();

        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            messageStream.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    _coordinator.HandleConnectionLost();
                    OnConnectionStatusChanged?.Invoke(LcuConnectionStatus.WaitingForClient);
                    return;
                }

                messageStream.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            if (result.MessageType != WebSocketMessageType.Text || messageStream.Length == 0)
            {
                continue;
            }

            var messageText = Encoding.UTF8.GetString(messageStream.GetBuffer(), 0, (int)messageStream.Length);
            HandleWampMessage(messageText);
        }

        _coordinator.HandleConnectionLost();
        OnConnectionStatusChanged?.Invoke(LcuConnectionStatus.WaitingForClient);
    }

    private static Task SubscribeTopicAsync(ClientWebSocket ws, string topic, CancellationToken ct)
    {
        var subscribePayload = Encoding.UTF8.GetBytes($"[5, \"{topic}\"]");
        return ws.SendAsync(subscribePayload, WebSocketMessageType.Text, true, ct);
    }

    private async Task ProbeInitialGameflowPhaseAsync(LcuCredentials credentials, string basicAuth, CancellationToken ct)
    {
        var phaseUri = new Uri($"https://127.0.0.1:{credentials.Port}/lol-gameflow/v1/gameflow-phase");
        EnsureLoopbackHost(phaseUri);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, phaseUri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basicAuth);

            using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return;
            }

            var raw = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var phase = JsonSerializer.Deserialize<string>(raw, JsonOptions);
            if (!string.IsNullOrWhiteSpace(phase))
            {
                _coordinator.ProcessGameflowPhase(phase);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Initial LCU gameflow-phase probe skipped.");
        }
    }

    private async Task ProbeInitialSessionAsync(LcuCredentials credentials, string basicAuth, CancellationToken ct)
    {
        var sessionUri = new Uri($"https://127.0.0.1:{credentials.Port}/lol-champ-select/v1/session");
        EnsureLoopbackHost(sessionUri);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, sessionUri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basicAuth);

            using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return;
            }

            if (response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var snapshot = JsonSerializer.Deserialize<LcuSessionSnapshot>(json, JsonOptions);
                if (snapshot is not null)
                {
                    OnConnectionStatusChanged?.Invoke(LcuConnectionStatus.InChampSelect);
                    _coordinator.ProcessChampSelectEvent("Update", snapshot);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Initial LCU champ-select session probe skipped or inactive.");
        }
    }

    public void HandleWampMessage(string rawMessage)
    {
        if (string.IsNullOrWhiteSpace(rawMessage))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(rawMessage);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() < 3)
            {
                return;
            }

            if (root[0].GetInt32() != 8)
            {
                return;
            }

            var topic = root[1].GetString();
            var payload = root[2];

            if (string.Equals(topic, GameflowPhaseEventTopic, StringComparison.Ordinal))
            {
                if (payload.TryGetProperty("data", out var phaseProp) &&
                    phaseProp.ValueKind == JsonValueKind.String)
                {
                    var phase = phaseProp.GetString();
                    if (!string.IsNullOrWhiteSpace(phase))
                    {
                        _coordinator.ProcessGameflowPhase(phase);
                    }
                }

                return;
            }

            if (!string.Equals(topic, ChampSelectEventTopic, StringComparison.Ordinal))
            {
                return;
            }

            var eventType = payload.TryGetProperty("eventType", out var eventTypeProp)
                ? eventTypeProp.GetString() ?? "Update"
                : "Update";

            LcuSessionSnapshot? snapshot = null;
            if (payload.TryGetProperty("data", out var dataProp) &&
                dataProp.ValueKind == JsonValueKind.Object)
            {
                snapshot = JsonSerializer.Deserialize<LcuSessionSnapshot>(dataProp.GetRawText(), JsonOptions);
            }

            _coordinator.ProcessChampSelectEvent(eventType, snapshot);

            if (string.Equals(eventType, "Delete", StringComparison.OrdinalIgnoreCase))
            {
                if (_coordinator.CurrentPhase is not (MatchSessionPhase.LoadingGame or MatchSessionPhase.InGame))
                {
                    OnConnectionStatusChanged?.Invoke(LcuConnectionStatus.Connected);
                }
            }
            else if (snapshot is not null)
            {
                OnConnectionStatusChanged?.Invoke(LcuConnectionStatus.InChampSelect);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to parse LCU WAMP frame.");
        }
    }

    public static HttpClientHandler CreateLocalLcuHttpHandler()
    {
        return new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = ValidateLocalhostCertificate
        };
    }

    private static bool ValidateLocalhostCertificate(
        HttpRequestMessage request,
        X509Certificate2? certificate,
        X509Chain? chain,
        SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        var host = request.RequestUri?.Host;
        return string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase);
    }

    internal static void EnsureLoopbackHost(Uri uri)
    {
        if (!string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Refusing self-signed LCU connection to non-loopback host '{uri.Host}'.");
        }
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
