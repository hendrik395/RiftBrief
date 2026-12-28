using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace RiftBrief.Core.Knowledge;

/// <summary>
/// Executes the external AI_Knowledge Python sync script once at startup with a 15-second timeout.
/// All failures (missing Python/rclone, missing script, offline, timeout, invalid JSON) are caught
/// silently and logged as fallback so app startup is never blocked or disrupted.
/// </summary>
public sealed class KnowledgeSyncService : IKnowledgeSyncService
{
    public const string ProjectName = "LoL_Jungle";
    public const string SyncScriptFileName = "sync_knowledge.py";
    public const string OfflineStatusText = "Playbook: Offline-Stand";
    public const string CheckingStatusText = "Playbook: Prüfe...";
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private readonly ILogger<KnowledgeSyncService> _logger;
    private readonly Action? _onKnowledgeUpdated;
    private readonly Func<string, IReadOnlyList<string>, CancellationToken, Task<KnowledgeSyncProcessResult>> _processRunner;
    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, string?> _getEnvironmentVariable;
    private readonly string? _scriptPathOverride;
    private readonly string? _localAppDataDirectory;
    private readonly TimeSpan _timeout;

    private readonly object _syncLock = new();
    private Task<KnowledgeSyncResult>? _syncTask;

    public KnowledgeSyncService(
        ILogger<KnowledgeSyncService> logger,
        Action? onKnowledgeUpdated = null,
        Func<string, IReadOnlyList<string>, CancellationToken, Task<KnowledgeSyncProcessResult>>? processRunner = null,
        Func<string, bool>? fileExists = null,
        string? scriptPathOverride = null,
        string? localAppDataDirectory = null,
        TimeSpan? timeout = null,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        _logger = logger;
        _onKnowledgeUpdated = onKnowledgeUpdated;
        _processRunner = processRunner ?? RunProcessAsync;
        _fileExists = fileExists ?? SafeFileExists;
        _getEnvironmentVariable = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        _scriptPathOverride = string.IsNullOrWhiteSpace(scriptPathOverride) ? null : scriptPathOverride.Trim();
        _localAppDataDirectory = localAppDataDirectory;
        _timeout = timeout is { TotalMilliseconds: > 0 } ? timeout.Value : DefaultTimeout;
    }

    public Task<KnowledgeSyncResult> SyncOnceAsync(CancellationToken ct = default)
    {
        lock (_syncLock)
        {
            _syncTask ??= ExecuteSyncSafeAsync(ct);
            return _syncTask;
        }
    }

    public static string FormatStatusText(KnowledgeSyncResult? result)
    {
        if (result is null || result.Status == KnowledgeSyncStatus.Fallback)
        {
            return OfflineStatusText;
        }

        if (result.LastSync.HasValue)
        {
            var dateText = result.LastSync.Value.ToLocalTime().ToString("dd.MM.", CultureInfo.InvariantCulture);
            return $"Playbook: aktuell ({dateText})";
        }

        return "Playbook: aktuell";
    }

    internal string? ResolveScriptPath()
    {
        if (_scriptPathOverride is not null)
        {
            return _scriptPathOverride;
        }

        var envRoot = _getEnvironmentVariable(LocalKnowledgeProvider.KnowledgeDirEnvVar);
        if (!string.IsNullOrWhiteSpace(envRoot))
        {
            return Path.Combine(envRoot.Trim(), SyncScriptFileName);
        }

        var localAppData = _localAppDataDirectory
            ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            return null;
        }

        return Path.Combine(localAppData.Trim(), "AI_Knowledge", SyncScriptFileName);
    }

    private async Task<KnowledgeSyncResult> ExecuteSyncSafeAsync(CancellationToken ct)
    {
        var scriptPath = ResolveScriptPath();
        if (string.IsNullOrWhiteSpace(scriptPath) || !_fileExists(scriptPath))
        {
            _logger.LogInformation(
                "Knowledge sync fallback: script not found at {ScriptPath}.",
                scriptPath ?? "<null>");
            return new KnowledgeSyncResult(KnowledgeSyncStatus.Fallback, null, null, "Script not found");
        }

        try
        {
            using var timeoutCts = new CancellationTokenSource(_timeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

            try
            {
                IReadOnlyList<string> args = [scriptPath, "--project", ProjectName, "--json"];
                var processResult = await _processRunner("python", args, linkedCts.Token).ConfigureAwait(false);

                var parsed = TryParseJsonResponse(processResult.StandardOutput);
                if (parsed is null)
                {
                    _logger.LogWarning(
                        "Knowledge sync fallback: unparseable output (exit code {ExitCode}). StdErr: {StdErr}",
                        processResult.ExitCode,
                        Truncate(processResult.StandardError, 240));
                    return new KnowledgeSyncResult(
                        KnowledgeSyncStatus.Fallback,
                        null,
                        null,
                        $"Invalid JSON output (exit {processResult.ExitCode})");
                }

                if (processResult.ExitCode != 0 && parsed.Status != KnowledgeSyncStatus.Fallback)
                {
                    _logger.LogWarning(
                        "Knowledge sync fallback: non-zero exit code {ExitCode}. StdErr: {StdErr}",
                        processResult.ExitCode,
                        Truncate(processResult.StandardError, 240));
                    return new KnowledgeSyncResult(
                        KnowledgeSyncStatus.Fallback,
                        parsed.LastSyncRaw,
                        parsed.LastSync,
                        $"Process exited with code {processResult.ExitCode}");
                }

                if (parsed.Status == KnowledgeSyncStatus.Updated)
                {
                    try
                    {
                        _onKnowledgeUpdated?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Knowledge cache invalidation callback failed after update.");
                    }
                }

                _logger.LogInformation(
                    "Knowledge sync completed with status {Status} (last_sync: {LastSync}).",
                    parsed.Status,
                    parsed.LastSyncRaw ?? "none");

                return parsed;
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                _logger.LogWarning(
                    "Knowledge sync fallback: timed out after {TimeoutSeconds:F0}s.",
                    _timeout.TotalSeconds);
                return new KnowledgeSyncResult(KnowledgeSyncStatus.Fallback, null, null, "Timeout");
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Knowledge sync cancelled during shutdown.");
            return new KnowledgeSyncResult(KnowledgeSyncStatus.Fallback, null, null, "Cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Knowledge sync fallback: failed to execute sync script.");
            return new KnowledgeSyncResult(KnowledgeSyncStatus.Fallback, null, null, ex.Message);
        }
    }

    internal static KnowledgeSyncResult? TryParseJsonResponse(string? stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout))
        {
            return null;
        }

        var trimmed = stdout.Trim();
        if (TryParseJsonObject(trimmed, out var result))
        {
            return result;
        }

        // Fallback: if the script printed log lines before the JSON line, try scanning lines from the end.
        var lines = trimmed.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            if (lines[i].StartsWith('{') && TryParseJsonObject(lines[i], out result))
            {
                return result;
            }
        }

        return null;
    }

    private static bool TryParseJsonObject(string json, out KnowledgeSyncResult? result)
    {
        result = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            string? statusRaw = null;
            string? lastSyncRaw = null;
            string? reason = null;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name.Equals("status", StringComparison.OrdinalIgnoreCase) &&
                    prop.Value.ValueKind == JsonValueKind.String)
                {
                    statusRaw = prop.Value.GetString();
                }
                else if (prop.Name.Equals("last_sync", StringComparison.OrdinalIgnoreCase) &&
                         prop.Value.ValueKind == JsonValueKind.String)
                {
                    lastSyncRaw = prop.Value.GetString();
                }
                else if (prop.Name.Equals("reason", StringComparison.OrdinalIgnoreCase) &&
                         prop.Value.ValueKind == JsonValueKind.String)
                {
                    reason = prop.Value.GetString();
                }
            }

            if (string.IsNullOrWhiteSpace(statusRaw))
            {
                return false;
            }

            var status = statusRaw.Trim().ToLowerInvariant() switch
            {
                "updated" => KnowledgeSyncStatus.Updated,
                "up_to_date" or "up-to-date" or "uptodate" => KnowledgeSyncStatus.UpToDate,
                "fallback" => KnowledgeSyncStatus.Fallback,
                _ => KnowledgeSyncStatus.Fallback
            };

            DateTimeOffset? parsedLastSync = TryParseLastSync(lastSyncRaw);
            result = new KnowledgeSyncResult(status, lastSyncRaw, parsedLastSync, reason);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static DateTimeOffset? TryParseLastSync(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        if (DateTimeOffset.TryParseExact(
                trimmed,
                ["dd.MM.yyyy", "dd.MM.yyyy HH:mm", "dd.MM.yyyy HH:mm:ss"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal,
                out var parsed))
        {
            return parsed;
        }

        if (DateTimeOffset.TryParse(
                trimmed,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal,
                out parsed))
        {
            return parsed;
        }

        return null;
    }

    private static async Task<KnowledgeSyncProcessResult> RunProcessAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var arg in arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process '{fileName}'.");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            return new KnowledgeSyncProcessResult(process.ExitCode, stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            try
            {
                await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            }
            catch
            {
                // Observe stream read cancellation/exceptions before disposing process.
            }

            throw;
        }
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Best-effort cleanup of timed-out or cancelled child process.
        }
    }

    private static bool SafeFileExists(string path)
    {
        try
        {
            return File.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static string Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength] + "...";
    }
}
