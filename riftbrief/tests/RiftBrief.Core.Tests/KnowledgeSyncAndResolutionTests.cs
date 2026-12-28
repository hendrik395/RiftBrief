using Microsoft.Extensions.Logging.Abstractions;
using RiftBrief.Core.Knowledge;

namespace RiftBrief.Core.Tests;

public sealed class KnowledgeSyncAndResolutionTests : IDisposable
{
    private readonly string _tempRoot;

    public KnowledgeSyncAndResolutionTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"riftbrief_knowledge_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public void LocalKnowledgeProvider_PrefersEnvVarDirOverLocalAppDataAndFallback()
    {
        var envRoot = Path.Combine(_tempRoot, "env_knowledge");
        var envProject = Path.Combine(envRoot, "LoL_Jungle");
        Directory.CreateDirectory(envProject);
        File.WriteAllText(Path.Combine(envProject, LocalKnowledgeProvider.PlaybookFileName), "# ENV_PLAYBOOK");

        var localAppData = Path.Combine(_tempRoot, "localappdata");
        var localProject = Path.Combine(localAppData, "AI_Knowledge", "LoL_Jungle");
        Directory.CreateDirectory(localProject);
        File.WriteAllText(Path.Combine(localProject, LocalKnowledgeProvider.PlaybookFileName), "# LOCALAPPDATA_PLAYBOOK");

        var fallbackBase = Path.Combine(_tempRoot, "repo");
        var fallbackKnowledge = Path.Combine(fallbackBase, "knowledge");
        Directory.CreateDirectory(fallbackKnowledge);
        File.WriteAllText(Path.Combine(fallbackKnowledge, LocalKnowledgeProvider.PlaybookFileName), "# FALLBACK_PLAYBOOK");

        var provider = new LocalKnowledgeProvider(
            getEnvironmentVariable: name => name == LocalKnowledgeProvider.KnowledgeDirEnvVar ? envRoot : null,
            localAppDataDirectory: localAppData,
            baseDirectory: fallbackBase);

        var snapshot = provider.GetSnapshot();

        Assert.True(snapshot.IsLoaded);
        Assert.Equal("# ENV_PLAYBOOK", snapshot.PlaybookMarkdown);
        Assert.Equal(envProject, snapshot.SourceDirectory);
    }

    [Fact]
    public void LocalKnowledgeProvider_UsesLocalAppDataWhenEnvVarUnset()
    {
        var localAppData = Path.Combine(_tempRoot, "localappdata");
        var localProject = Path.Combine(localAppData, "AI_Knowledge", "LoL_Jungle");
        Directory.CreateDirectory(localProject);
        File.WriteAllText(Path.Combine(localProject, LocalKnowledgeProvider.PlaybookFileName), "# LOCALAPPDATA_PLAYBOOK");

        var fallbackBase = Path.Combine(_tempRoot, "repo");
        var fallbackKnowledge = Path.Combine(fallbackBase, "knowledge");
        Directory.CreateDirectory(fallbackKnowledge);
        File.WriteAllText(Path.Combine(fallbackKnowledge, LocalKnowledgeProvider.PlaybookFileName), "# FALLBACK_PLAYBOOK");

        var provider = new LocalKnowledgeProvider(
            getEnvironmentVariable: _ => null,
            localAppDataDirectory: localAppData,
            baseDirectory: fallbackBase);

        var snapshot = provider.GetSnapshot();

        Assert.True(snapshot.IsLoaded);
        Assert.Equal("# LOCALAPPDATA_PLAYBOOK", snapshot.PlaybookMarkdown);
        Assert.Equal(localProject, snapshot.SourceDirectory);
    }

    [Fact]
    public void LocalKnowledgeProvider_FallsBackToRepoKnowledgeWhenPrimaryDirMissingOrEmpty()
    {
        var localAppData = Path.Combine(_tempRoot, "localappdata");
        // Create empty LoL_Jungle folder without markdown files yet
        Directory.CreateDirectory(Path.Combine(localAppData, "AI_Knowledge", "LoL_Jungle"));

        var fallbackBase = Path.Combine(_tempRoot, "repo", "bin", "Debug");
        Directory.CreateDirectory(fallbackBase);
        var fallbackKnowledge = Path.Combine(_tempRoot, "repo", "knowledge");
        Directory.CreateDirectory(fallbackKnowledge);
        File.WriteAllText(Path.Combine(fallbackKnowledge, LocalKnowledgeProvider.PlaybookFileName), "# FALLBACK_PLAYBOOK");

        var provider = new LocalKnowledgeProvider(
            getEnvironmentVariable: _ => null,
            localAppDataDirectory: localAppData,
            baseDirectory: fallbackBase);

        var snapshot = provider.GetSnapshot();

        Assert.True(snapshot.IsLoaded);
        Assert.Equal("# FALLBACK_PLAYBOOK", snapshot.PlaybookMarkdown);
        Assert.Equal(fallbackKnowledge, snapshot.SourceDirectory);
    }

    [Fact]
    public void LocalKnowledgeProvider_InvalidateCache_ReloadsUpdatedFiles()
    {
        var localAppData = Path.Combine(_tempRoot, "localappdata");
        var localProject = Path.Combine(localAppData, "AI_Knowledge", "LoL_Jungle");
        Directory.CreateDirectory(localProject);
        var playbookPath = Path.Combine(localProject, LocalKnowledgeProvider.PlaybookFileName);
        File.WriteAllText(playbookPath, "# V1");

        var provider = new LocalKnowledgeProvider(
            getEnvironmentVariable: _ => null,
            localAppDataDirectory: localAppData,
            baseDirectory: _tempRoot);

        Assert.Equal("# V1", provider.GetSnapshot().PlaybookMarkdown);

        File.WriteAllText(playbookPath, "# V2");
        // Still cached before invalidation
        Assert.Equal("# V1", provider.GetSnapshot().PlaybookMarkdown);

        provider.InvalidateCache();
        Assert.Equal("# V2", provider.GetSnapshot().PlaybookMarkdown);
    }

    [Fact]
    public async Task KnowledgeSyncService_UpdatedStatus_ParsesLastSyncInvokesCallbackAndFormatsStatus()
    {
        var updatedCallbackCount = 0;
        string? capturedExe = null;
        IReadOnlyList<string>? capturedArgs = null;

        var localAppData = Path.Combine(_tempRoot, "localappdata");
        var expectedScript = Path.Combine(localAppData, "AI_Knowledge", "sync_knowledge.py");

        var service = new KnowledgeSyncService(
            NullLogger<KnowledgeSyncService>.Instance,
            onKnowledgeUpdated: () => updatedCallbackCount++,
            processRunner: (exe, args, _) =>
            {
                capturedExe = exe;
                capturedArgs = args;
                return Task.FromResult(new KnowledgeSyncProcessResult(
                    ExitCode: 0,
                    StandardOutput: "{\"status\": \"updated\", \"last_sync\": \"2026-12-21T14:30:00\"}",
                    StandardError: string.Empty));
            },
            fileExists: path => string.Equals(path, expectedScript, StringComparison.OrdinalIgnoreCase),
            localAppDataDirectory: localAppData);

        var result = await service.SyncOnceAsync();

        Assert.Equal("python", capturedExe);
        Assert.NotNull(capturedArgs);
        Assert.Equal([expectedScript, "--project", "LoL_Jungle", "--json"], capturedArgs);
        Assert.Equal(KnowledgeSyncStatus.Updated, result.Status);
        Assert.NotNull(result.LastSync);
        Assert.Equal(1, updatedCallbackCount);
        Assert.Equal("Playbook: aktuell (21.12.)", KnowledgeSyncService.FormatStatusText(result));
    }

    [Fact]
    public async Task KnowledgeSyncService_UpToDateStatus_DoesNotInvalidateCacheAndFormatsStatus()
    {
        var updatedCallbackCount = 0;
        var service = new KnowledgeSyncService(
            NullLogger<KnowledgeSyncService>.Instance,
            onKnowledgeUpdated: () => updatedCallbackCount++,
            processRunner: (_, _, _) => Task.FromResult(new KnowledgeSyncProcessResult(
                ExitCode: 0,
                StandardOutput: "{\"status\": \"up_to_date\", \"last_sync\": \"2026-12-21\"}",
                StandardError: string.Empty)),
            fileExists: _ => true,
            scriptPathOverride: "C:\\fake\\sync_knowledge.py");

        var result = await service.SyncOnceAsync();

        Assert.Equal(KnowledgeSyncStatus.UpToDate, result.Status);
        Assert.Equal(0, updatedCallbackCount);
        Assert.Equal("Playbook: aktuell (21.12.)", KnowledgeSyncService.FormatStatusText(result));
    }

    [Fact]
    public async Task KnowledgeSyncService_FallbackAndErrors_DegradeSilentlyToOfflineStatus()
    {
        // 1. Missing script does not even invoke python
        var runnerInvoked = false;
        var missingScriptService = new KnowledgeSyncService(
            NullLogger<KnowledgeSyncService>.Instance,
            processRunner: (_, _, _) =>
            {
                runnerInvoked = true;
                return Task.FromResult(new KnowledgeSyncProcessResult(0, "{}", string.Empty));
            },
            fileExists: _ => false,
            scriptPathOverride: "C:\\missing\\sync_knowledge.py");

        var missingResult = await missingScriptService.SyncOnceAsync();
        Assert.False(runnerInvoked);
        Assert.Equal(KnowledgeSyncStatus.Fallback, missingResult.Status);
        Assert.Equal("Playbook: Offline-Stand", KnowledgeSyncService.FormatStatusText(missingResult));

        // 2. Python missing (process runner throws)
        var missingPythonService = new KnowledgeSyncService(
            NullLogger<KnowledgeSyncService>.Instance,
            processRunner: (_, _, _) => throw new System.ComponentModel.Win32Exception("python not found"),
            fileExists: _ => true,
            scriptPathOverride: "C:\\fake\\sync_knowledge.py");

        var pythonErrorResult = await missingPythonService.SyncOnceAsync();
        Assert.Equal(KnowledgeSyncStatus.Fallback, pythonErrorResult.Status);
        Assert.Equal("Playbook: Offline-Stand", KnowledgeSyncService.FormatStatusText(pythonErrorResult));

        // 3. Timeout
        var timeoutService = new KnowledgeSyncService(
            NullLogger<KnowledgeSyncService>.Instance,
            processRunner: async (_, _, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return new KnowledgeSyncProcessResult(0, "{\"status\":\"updated\"}", string.Empty);
            },
            fileExists: _ => true,
            scriptPathOverride: "C:\\fake\\sync_knowledge.py",
            timeout: TimeSpan.FromMilliseconds(50));

        var timeoutResult = await timeoutService.SyncOnceAsync();
        Assert.Equal(KnowledgeSyncStatus.Fallback, timeoutResult.Status);
        Assert.Equal("Timeout", timeoutResult.Reason);

        // 4. Non-zero exit code with invalid JSON
        var invalidOutputService = new KnowledgeSyncService(
            NullLogger<KnowledgeSyncService>.Instance,
            processRunner: (_, _, _) => Task.FromResult(new KnowledgeSyncProcessResult(1, "not json", "rclone missing")),
            fileExists: _ => true,
            scriptPathOverride: "C:\\fake\\sync_knowledge.py");

        var invalidResult = await invalidOutputService.SyncOnceAsync();
        Assert.Equal(KnowledgeSyncStatus.Fallback, invalidResult.Status);
    }

    [Fact]
    public async Task KnowledgeSyncService_SyncOnceAsync_ExecutesOnlyOnce()
    {
        var invocations = 0;
        var service = new KnowledgeSyncService(
            NullLogger<KnowledgeSyncService>.Instance,
            processRunner: async (_, _, _) =>
            {
                Interlocked.Increment(ref invocations);
                await Task.Delay(20);
                return new KnowledgeSyncProcessResult(0, "{\"status\": \"up_to_date\", \"last_sync\": \"2026-12-21\"}", string.Empty);
            },
            fileExists: _ => true,
            scriptPathOverride: "C:\\fake\\sync_knowledge.py");

        var results = await Task.WhenAll(service.SyncOnceAsync(), service.SyncOnceAsync(), service.SyncOnceAsync());

        Assert.Equal(1, invocations);
        Assert.All(results, r => Assert.Equal(KnowledgeSyncStatus.UpToDate, r.Status));
    }

    [Fact]
    public async Task KnowledgeSyncService_PrefersAiKnowledgeDirEnvVarOverLocalAppData()
    {
        var envRoot = Path.Combine(_tempRoot, "custom_ai_knowledge");
        var expectedEnvScript = Path.Combine(envRoot, "sync_knowledge.py");
        IReadOnlyList<string>? capturedArgs = null;

        var service = new KnowledgeSyncService(
            NullLogger<KnowledgeSyncService>.Instance,
            processRunner: (_, args, _) =>
            {
                capturedArgs = args;
                return Task.FromResult(new KnowledgeSyncProcessResult(
                    ExitCode: 0,
                    StandardOutput: "{\"status\": \"up_to_date\", \"last_sync\": \"2026-12-26\"}",
                    StandardError: string.Empty));
            },
            fileExists: path => string.Equals(path, expectedEnvScript, StringComparison.OrdinalIgnoreCase),
            localAppDataDirectory: Path.Combine(_tempRoot, "localappdata"),
            getEnvironmentVariable: name => name == LocalKnowledgeProvider.KnowledgeDirEnvVar ? envRoot : null);

        var result = await service.SyncOnceAsync();

        Assert.Equal(KnowledgeSyncStatus.UpToDate, result.Status);
        Assert.NotNull(capturedArgs);
        Assert.Equal(expectedEnvScript, capturedArgs![0]);
    }
}
