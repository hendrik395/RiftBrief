using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using RiftBrief.Core.Config;
using RiftBrief.Core.Lcu;
using RiftBrief.Core.Models;
using RiftBrief.Core.PostGame;

namespace RiftBrief.Core.Tests;

public sealed class PostGameReviewTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"riftbrief_review_{Guid.NewGuid():N}");
    private readonly ChampSelectStateMachine _champSelect = new(NullLogger<ChampSelectStateMachine>.Instance);
    private readonly MatchSessionCoordinator _coordinator;
    private readonly FakeGameflow _gameflow = new();
    private readonly FakeRunner _runner;
    private readonly PendingReviewStore _store;
    private readonly PostGameReviewService _service;
    private readonly List<ReviewStatus> _statuses = [];
    private readonly List<TimeSpan> _delays = [];
    private bool _gameRunning;

    public PostGameReviewTests()
    {
        Directory.CreateDirectory(_dir);
        _coordinator = new MatchSessionCoordinator(_champSelect, NullLogger<MatchSessionCoordinator>.Instance);
        _runner = new FakeRunner(_dir);
        _store = new PendingReviewStore(Path.Combine(_dir, "pending.json"));
        _service = new PostGameReviewService(
            _coordinator, _gameflow, _runner, _store, "euw",
            NullLogger<PostGameReviewService>.Instance,
            (delay, _) =>
            {
                _delays.Add(delay);
                return Task.CompletedTask;
            },
            () => _gameRunning);
        _service.OnStatusChanged += _statuses.Add;
    }

    [Fact]
    public void TryParseMatchIdentity_RealRankedFlexCapture_ReturnsGameIdAndQueue()
    {
        var json = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "Fixtures", "gameflow_session_gamestart_ranked_flex.json"));

        Assert.Equal(new LcuMatchIdentity(9999999999, 440), LcuGameflowProvider.TryParseMatchIdentity(json));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("""{"gameData":{"gameId":0,"queue":{"id":420}}}""")]
    [InlineData("""{"gameData":{"gameId":5}}""")]
    public void TryParseMatchIdentity_Incomplete_ReturnsNull(string json)
        => Assert.Null(LcuGameflowProvider.TryParseMatchIdentity(json));

    [Theory]
    [InlineData(420, true)]
    [InlineData(440, true)]
    [InlineData(400, false)]
    [InlineData(450, false)]
    public async Task Capture_QueuesOnlyRankedMatches(int queueId, bool expected)
    {
        _gameflow.Identity = new LcuMatchIdentity(123456, queueId);

        await _service.CaptureMatchAsync(CancellationToken.None);

        var ids = (await _store.LoadAsync()).Select(r => r.MatchId);
        Assert.Equal(expected ? ["EUW1_123456"] : [], ids);
    }

    [Fact]
    public async Task RunningMatchIsNotReviewed_ButIsAfterReconnectAtEndOfGame()
    {
        _gameflow.Identity = new LcuMatchIdentity(123456, 420);
        _coordinator.ProcessGameflowPhase("InProgress");
        await _service.CaptureMatchAsync(CancellationToken.None);

        await _service.ProcessPendingAsync(CancellationToken.None);
        Assert.Empty(_runner.Runs);

        // OnMatchEnded never fires in this sequence; the persisted ID must be enough.
        using var cts = new CancellationTokenSource();
        var ready = new TaskCompletionSource();
        _service.OnStatusChanged += s =>
        {
            if (s.State == ReviewState.Ready)
            {
                ready.TrySetResult();
            }
        };
        var loop = _service.RunAsync(cts.Token);
        _coordinator.HandleConnectionLost();
        _coordinator.ProcessGameflowPhase("EndOfGame");

        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await cts.CancelAsync();
        await loop;
        Assert.Equal(["EUW1_123456"], _runner.Runs);
        Assert.Empty(await _store.LoadAsync());
    }

    [Fact]
    public async Task NotIndexedYet_RetriesWithBackoffUntilReviewIsReady()
    {
        await AddAsync("EUW1_1");
        _runner.Outcomes.Enqueue(ReviewRunOutcome.NotAvailableYet);
        _runner.Outcomes.Enqueue(ReviewRunOutcome.NotAvailableYet);

        Assert.False(await _service.ProcessPendingAsync(CancellationToken.None));

        Assert.Equal(3, _runner.Runs.Count);
        Assert.Equal([10, 20], _delays.Select(d => (int)d.TotalSeconds));
        Assert.Equal(_runner.GetReviewPath("EUW1_1"), _statuses[^1].ReviewPath);
        Assert.Empty(await _store.LoadAsync());
    }

    [Fact]
    public async Task NeverIndexed_StaysQueuedAndAsksForLateRetry()
    {
        await AddAsync("EUW1_1");
        _runner.Default = ReviewRunOutcome.NotAvailableYet;

        Assert.True(await _service.ProcessPendingAsync(CancellationToken.None));

        Assert.Equal(5, _runner.Runs.Count);
        Assert.Single(await _store.LoadAsync());
        Assert.True(_statuses[^1].CanRetry);
    }

    [Fact]
    public async Task InvalidKey_StopsImmediatelyAndKeepsAllMatches()
    {
        await AddAsync("EUW1_1", hoursAgo: 2);
        await AddAsync("EUW1_2");
        _runner.Default = ReviewRunOutcome.KeyInvalid;

        Assert.False(await _service.ProcessPendingAsync(CancellationToken.None));

        Assert.Equal(["EUW1_1"], _runner.Runs);
        Assert.Equal(2, (await _store.LoadAsync()).Count);
        Assert.Equal(ReviewState.KeyInvalid, _statuses[^1].State);
    }

    [Theory]
    [InlineData(ReviewRunOutcome.NotReviewable, 0)]
    [InlineData(ReviewRunOutcome.Failed, 1)]
    public async Task OtherOutcomes_RunOnceAndDequeueOnlyIfFinal(ReviewRunOutcome outcome, int remaining)
    {
        await AddAsync("EUW1_1");
        _runner.Default = outcome;

        await _service.ProcessPendingAsync(CancellationToken.None);

        Assert.Single(_runner.Runs);
        Assert.Equal(remaining, (await _store.LoadAsync()).Count);
    }

    [Fact]
    public async Task ExistingReview_IsDroppedWithoutRun()
    {
        await AddAsync("EUW1_2");
        await File.WriteAllTextAsync(_runner.GetReviewPath("EUW1_2"), "done");

        await _service.ProcessPendingAsync(CancellationToken.None);

        Assert.Empty(_runner.Runs);
        Assert.Empty(await _store.LoadAsync());
    }

    [Theory]
    [InlineData(4, ReviewRunOutcome.Completed, 0)]
    [InlineData(4, ReviewRunOutcome.NotAvailableYet, 0)]
    [InlineData(4, ReviewRunOutcome.KeyInvalid, 1)]
    [InlineData(4, ReviewRunOutcome.Failed, 1)]
    [InlineData(15, ReviewRunOutcome.Failed, 0)]
    public async Task OldMatch_IsTriedOnceBeforeItMayBeDropped(int days, ReviewRunOutcome outcome, int remaining)
    {
        await AddAsync("EUW1_1", hoursAgo: 24 * days);
        _runner.Default = outcome;

        Assert.False(await _service.ProcessPendingAsync(CancellationToken.None));

        Assert.Single(_runner.Runs);
        Assert.Equal(remaining, (await _store.LoadAsync()).Count);
    }

    [Fact]
    public async Task FinishedReview_StaysAvailableUntilOpened()
    {
        await AddAsync("EUW1_1", hoursAgo: 1);
        await AddAsync("EUW1_2");
        _runner.Outcomes.Enqueue(ReviewRunOutcome.Failed);
        await _service.ProcessPendingAsync(CancellationToken.None);
        var path = _runner.GetReviewPath("EUW1_2");
        Assert.Equal(ReviewState.Ready, _statuses[^1].State);

        // The older match is retried and fails again.
        _runner.Default = ReviewRunOutcome.Failed;
        await _service.ProcessPendingAsync(CancellationToken.None);
        Assert.Equal(ReviewState.Failed, _statuses[^1].State);
        Assert.Equal(path, _statuses[^1].ReviewPath);

        _service.MarkReviewOpened(path);
        await _service.ProcessPendingAsync(CancellationToken.None);
        Assert.Null(_statuses[^1].ReviewPath);
    }

    [Fact]
    public async Task ConnectionLostOrRestartDuringMatch_WaitsUntilGameHasEnded()
    {
        await AddAsync("EUW1_1", hoursAgo: 1);
        await AddAsync("EUW1_2");
        _gameRunning = true;

        Assert.True(await _service.ProcessPendingAsync(CancellationToken.None));
        Assert.Equal(["EUW1_1"], _runner.Runs);

        _gameRunning = false;
        await _service.ProcessPendingAsync(CancellationToken.None);
        Assert.Equal(["EUW1_1", "EUW1_2"], _runner.Runs);
    }

    [Fact]
    public void Job_EndsProcessWhenHandleCloses()
    {
        using var process = Process.Start(new ProcessStartInfo("ping.exe", "-n 30 127.0.0.1") { CreateNoWindow = true })!;
        var job = new ChildProcessJob();
        Assert.True(job.TryAssign(process));
        Assert.False(process.HasExited);

        job.Dispose();

        Assert.True(process.WaitForExit(5000));
    }

    [Fact]
    public async Task Store_IgnoresDuplicatesAndDamagedFile()
    {
        await AddAsync("EUW1_1");
        await AddAsync("EUW1_1");
        Assert.Single(await _store.LoadAsync());

        await File.WriteAllTextAsync(Path.Combine(_dir, "pending.json"), "{ kaputt");
        Assert.Empty(await _store.LoadAsync());
    }

    [Theory]
    [InlineData(0, ReviewRunOutcome.Completed)]
    [InlineData(1, ReviewRunOutcome.Failed)]
    [InlineData(2, ReviewRunOutcome.Failed)]
    [InlineData(10, ReviewRunOutcome.KeyInvalid)]
    [InlineData(11, ReviewRunOutcome.NotAvailableYet)]
    [InlineData(12, ReviewRunOutcome.NotReviewable)]
    [InlineData(null, ReviewRunOutcome.Failed)]
    public void MapExitCode_MatchesRiftReviewContract(int? exitCode, ReviewRunOutcome expected)
        => Assert.Equal(expected, RiftReviewRunner.MapExitCode(exitCode));

    [Fact]
    public async Task RunProcess_ReturnsExitCodeAndStderr()
    {
        var (exitCode, error) = await RiftReviewRunner.RunProcessAsync(
            new ProcessStartInfo("cmd.exe", "/c echo kaputt 1>&2 & exit 11"),
            TimeSpan.FromSeconds(20),
            CancellationToken.None);

        Assert.Equal(11, exitCode);
        Assert.Equal("kaputt", error);
    }

    [Fact]
    public async Task RunProcess_KillsProcessOnTimeout()
    {
        var watch = Stopwatch.StartNew();
        var (exitCode, _) = await RiftReviewRunner.RunProcessAsync(
            new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1"),
            TimeSpan.FromMilliseconds(500),
            CancellationToken.None);

        Assert.Null(exitCode);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public void LocalSettings_OverrideRiftReviewDirectory()
    {
        File.WriteAllText(
            Path.Combine(_dir, "appsettings.local.json"),
            """{"RiftReview":{"Directory":"D:\\Tools\\RiftReview"}}""");

        Assert.Equal(@"D:\Tools\RiftReview", new ConfigLoader(_dir).LoadAppSettings().RiftReview.Directory);
    }

    private Task AddAsync(string matchId, double hoursAgo = 0)
        => _store.AddAsync(new PendingReview(matchId, DateTimeOffset.UtcNow.AddHours(-hoursAgo)));

    public void Dispose()
    {
        _service.Dispose();
        _coordinator.Dispose();
        _champSelect.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private sealed class FakeGameflow : ILcuGameflowProvider
    {
        public LcuMatchIdentity? Identity { get; set; }

        public Task<LcuSessionSnapshot?> TryGetGameflowSessionSnapshotAsync(int? fallbackLocalChampionId, CancellationToken ct)
            => Task.FromResult<LcuSessionSnapshot?>(null);

        public Task<LcuMatchIdentity?> TryGetMatchIdentityAsync(CancellationToken ct) => Task.FromResult(Identity);
    }

    private sealed class FakeRunner(string directory) : IRiftReviewRunner
    {
        public Queue<ReviewRunOutcome> Outcomes { get; } = new();
        public ReviewRunOutcome Default { get; set; } = ReviewRunOutcome.Completed;
        public List<string> Runs { get; } = [];
        public bool IsAvailable => true;
        public string GetReviewPath(string matchId) => Path.Combine(directory, $"{matchId}_review.md");
        public string DescribeMatch(string matchId) => matchId;

        public Task<ReviewRunOutcome> RunAsync(string matchId, CancellationToken ct)
        {
            Runs.Add(matchId);
            return Task.FromResult(Outcomes.TryDequeue(out var next) ? next : Default);
        }
    }
}
