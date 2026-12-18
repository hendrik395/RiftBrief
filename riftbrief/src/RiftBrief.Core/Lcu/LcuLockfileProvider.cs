using System.Diagnostics;
using System.Management;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace RiftBrief.Core.Lcu;

public sealed partial class LcuLockfileProvider : ILcuConnectionProvider
{
    private readonly ILogger<LcuLockfileProvider> _logger;

    [GeneratedRegex(@"--app-port=(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex AppPortRegex();

    [GeneratedRegex(@"--remoting-auth-token=([^\s""']+)", RegexOptions.IgnoreCase)]
    private static partial Regex AuthTokenRegex();

    [GeneratedRegex(@"--install-directory=(?:""([^""]+)""|([^\s]+))", RegexOptions.IgnoreCase)]
    private static partial Regex InstallDirRegex();

    public LcuLockfileProvider(ILogger<LcuLockfileProvider> logger)
    {
        _logger = logger;
    }

    public Task<LcuCredentials?> TryGetCredentialsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult<LcuCredentials?>(null);
        }

        var processes = Process.GetProcessesByName("LeagueClientUx");
        try
        {
            foreach (var process in processes)
            {
                ct.ThrowIfCancellationRequested();

                string? commandLine = null;
                var installDir = TryGetProcessDirectory(process);
                if (string.IsNullOrWhiteSpace(installDir))
                {
                    commandLine = TryGetCommandLineWindows(process.Id);
                    installDir = ExtractInstallDirectory(commandLine);
                }

                if (!string.IsNullOrWhiteSpace(installDir))
                {
                    var lockfilePath = Path.Combine(installDir, "lockfile");
                    if (File.Exists(lockfilePath))
                    {
                        try
                        {
                            using var stream = new FileStream(
                                lockfilePath,
                                FileMode.Open,
                                FileAccess.Read,
                                FileShare.ReadWrite | FileShare.Delete);
                            using var reader = new StreamReader(stream);
                            var content = reader.ReadToEnd();
                            if (TryParseLockfileContent(content, out var lockCredentials))
                            {
                                return Task.FromResult<LcuCredentials?>(lockCredentials);
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            _logger.LogDebug(ex, "Could not read LCU lockfile at {Path}; falling back to command line.", lockfilePath);
                        }
                    }
                }

                commandLine ??= TryGetCommandLineWindows(process.Id);
                if (!string.IsNullOrWhiteSpace(commandLine) &&
                    TryParseCommandLine(commandLine, process.Id, out var cliCredentials))
                {
                    return Task.FromResult<LcuCredentials?>(cliCredentials);
                }
            }
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }

        return Task.FromResult<LcuCredentials?>(null);
    }

    public static bool TryParseLockfileContent(string? content, out LcuCredentials? credentials)
    {
        credentials = null;
        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        var parts = content.Trim().Split(':');
        if (parts.Length < 5)
        {
            return false;
        }

        if (!int.TryParse(parts[1], out var pid) ||
            !int.TryParse(parts[2], out var port) ||
            port <= 0 ||
            string.IsNullOrWhiteSpace(parts[3]))
        {
            return false;
        }

        var protocol = string.IsNullOrWhiteSpace(parts[4]) ? "https" : parts[4].Trim();
        credentials = new LcuCredentials(port, parts[3].Trim(), protocol, pid);
        return true;
    }

    public static bool TryParseCommandLine(string? commandLine, int processId, out LcuCredentials? credentials)
    {
        credentials = null;
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return false;
        }

        var portMatch = AppPortRegex().Match(commandLine);
        var tokenMatch = AuthTokenRegex().Match(commandLine);
        if (!portMatch.Success || !tokenMatch.Success)
        {
            return false;
        }

        if (!int.TryParse(portMatch.Groups[1].Value, out var port) || port <= 0)
        {
            return false;
        }

        var token = tokenMatch.Groups[1].Value.Trim();
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        credentials = new LcuCredentials(port, token, "https", processId);
        return true;
    }

    private string? TryGetProcessDirectory(Process process)
    {
        try
        {
            var fileName = process.MainModule?.FileName;
            return string.IsNullOrWhiteSpace(fileName) ? null : Path.GetDirectoryName(fileName);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Unable to read MainModule for LeagueClientUx PID {Pid}.", process.Id);
            return null;
        }
    }

    private string? TryGetCommandLineWindows(int processId)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using var searcher = new ManagementObjectSearcher(
                $"SELECT CommandLine FROM Win32_Process WHERE ProcessId = {processId}");
            using var results = searcher.Get();
            foreach (var obj in results)
            {
                var cmd = obj["CommandLine"]?.ToString();
                if (!string.IsNullOrWhiteSpace(cmd))
                {
                    return cmd;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "WMI CommandLine query failed for PID {Pid}.", processId);
        }

        return null;
    }

    private static string? ExtractInstallDirectory(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return null;
        }

        var match = InstallDirRegex().Match(commandLine);
        if (!match.Success)
        {
            return null;
        }

        var dir = !string.IsNullOrWhiteSpace(match.Groups[1].Value)
            ? match.Groups[1].Value
            : match.Groups[2].Value;
        return string.IsNullOrWhiteSpace(dir) ? null : dir.Trim();
    }
}
