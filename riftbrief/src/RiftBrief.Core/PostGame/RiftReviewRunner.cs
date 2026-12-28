using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace RiftBrief.Core.PostGame;

public enum ReviewRunOutcome
{
    Completed,
    Failed,
    KeyInvalid,
    NotAvailableYet,
    NotReviewable
}

public interface IRiftReviewRunner
{
    /// <summary>False if the RiftReview checkout or its virtual environment is missing.</summary>
    bool IsAvailable { get; }

    string GetReviewPath(string matchId);

    /// <summary>Short label such as "Volibear vs. Sejuani", or the match ID if no dossier exists.</summary>
    string DescribeMatch(string matchId);

    Task<ReviewRunOutcome> RunAsync(string matchId, CancellationToken ct = default);
}

/// <summary>
/// Runs RiftReview's run_review.py (fetch, parse, review) as a subprocess. The result is read from
/// data/reviews/ and the exit code, never from console output.
/// </summary>
public sealed class RiftReviewRunner : IRiftReviewRunner
{
    // RiftReview may wait 2 x 120 s for Riot rate limits, plus knowledge sync and Gemini.
    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(6);

    // Never disposed: Windows closes the handle with RiftBrief and thereby ends a running review.
    private static readonly Lazy<ChildProcessJob> Job = new();

    private readonly string _directory;
    private readonly string _pythonPath;
    private readonly string _scriptPath;
    private readonly ILogger<RiftReviewRunner> _logger;

    public RiftReviewRunner(string directory, ILogger<RiftReviewRunner> logger)
    {
        _directory = Environment.ExpandEnvironmentVariables(directory);
        _pythonPath = Path.Combine(_directory, ".venv", "Scripts", "python.exe");
        _scriptPath = Path.Combine(_directory, "scripts", "run_review.py");
        _logger = logger;
    }

    public bool IsAvailable => File.Exists(_pythonPath) && File.Exists(_scriptPath);

    public string GetReviewPath(string matchId)
        => Path.Combine(_directory, "data", "reviews", $"{matchId}_review.md");

    public string DescribeMatch(string matchId)
    {
        try
        {
            var path = Path.Combine(_directory, "data", "dossiers", $"{matchId}.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var hero = doc.RootElement.GetProperty("hero_champion").GetString();
            var enemy = doc.RootElement.GetProperty("enemy_jungle_champion").GetString();
            return $"{hero} vs. {enemy}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or KeyNotFoundException or InvalidOperationException)
        {
            return matchId;
        }
    }

    public async Task<ReviewRunOutcome> RunAsync(string matchId, CancellationToken ct = default)
    {
        var startInfo = new ProcessStartInfo(_pythonPath) { WorkingDirectory = _directory };
        startInfo.ArgumentList.Add(_scriptPath);
        startInfo.ArgumentList.Add("--match-id");
        startInfo.ArgumentList.Add(matchId);
        startInfo.Environment["PYTHONUTF8"] = "1";

        var (exitCode, error) = await RunProcessAsync(startInfo, RunTimeout, ct).ConfigureAwait(false);
        var outcome = MapExitCode(exitCode);
        if (outcome == ReviewRunOutcome.Completed && !File.Exists(GetReviewPath(matchId)))
        {
            outcome = ReviewRunOutcome.Failed;
            error = "RiftReview reported success but wrote no review file.";
        }

        if (outcome == ReviewRunOutcome.Completed)
        {
            _logger.LogInformation("RiftReview finished for {MatchId}.", matchId);
        }
        else
        {
            _logger.LogWarning("RiftReview for {MatchId}: {Outcome} (exit code {ExitCode}). {Error}", matchId, outcome, exitCode, error);
        }

        return outcome;
    }

    /// <summary>Exit codes defined in RiftReview's scripts/run_review.py.</summary>
    public static ReviewRunOutcome MapExitCode(int? exitCode) => exitCode switch
    {
        0 => ReviewRunOutcome.Completed,
        10 => ReviewRunOutcome.KeyInvalid,
        11 => ReviewRunOutcome.NotAvailableYet,
        12 => ReviewRunOutcome.NotReviewable,
        _ => ReviewRunOutcome.Failed
    };

    /// <summary>Runs a hidden process; the exit code is null if it could not start or timed out.</summary>
    public static async Task<(int? ExitCode, string Error)> RunProcessAsync(
        ProcessStartInfo startInfo,
        TimeSpan timeout,
        CancellationToken ct)
    {
        startInfo.UseShellExecute = false;
        startInfo.CreateNoWindow = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.StandardOutputEncoding = Encoding.UTF8;
        startInfo.StandardErrorEncoding = Encoding.UTF8;

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
            Job.Value.TryAssign(process);
        }
        catch (Win32Exception ex)
        {
            return (null, ex.Message);
        }

        // Both pipes must be drained, otherwise a full buffer blocks the child process.
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            ct.ThrowIfCancellationRequested();
            return (null, $"Timed out after {timeout}.");
        }

        await stdout.ConfigureAwait(false);
        return (process.ExitCode, (await stderr.ConfigureAwait(false)).Trim());
    }
}
