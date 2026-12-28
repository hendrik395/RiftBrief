using RiftBrief.Core.Config;
using RiftBrief.Core.DataDragon;

namespace RiftBrief.Core.Tests;

public sealed class PatchHintServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"riftbrief_patch_{Guid.NewGuid():N}.json");

    // A new instance per call proves that the state survives a restart.
    private Task<PatchHint?> CheckAsync(string version, double hours)
        => Create("Volibear").CheckAsync(version, Now.AddHours(hours));

    private PatchHintService Create(params string[] champions)
        => new(new ChampionPoolConfig { Champions = champions.Select(n => new ChampionProfile { Name = n }).ToList() }, _file);

    [Fact]
    public async Task NewPatch_IsHintedAfterSettleTimeUntilAcknowledged()
    {
        Assert.Null(await CheckAsync("16.24.1", 0)); // Baseline
        Assert.Null(await CheckAsync("17.1.1", 100)); // First seen
        Assert.Null(await CheckAsync("17.1.1", 135));

        var hint = await CheckAsync("17.1.2", 136); // A hotfix does not restart the waiting time
        Assert.NotNull(hint);
        Assert.Equal("Neuer Patch 17.1 – Volibear auf U.GG prüfen", hint.Text);
        Assert.Equal(["https://u.gg/lol/champions/volibear/build/jungle"], hint.BuildUrls);
        Assert.NotNull(await CheckAsync("17.1.1", 200));

        await Create("Volibear").AcknowledgeAsync(hint.Patch);
        Assert.Null(await CheckAsync("17.1.1", 300));
    }

    [Theory]
    [InlineData("16.24.2")]
    [InlineData("16.9.1")]
    [InlineData("Cache (Offline)")]
    [InlineData("17.1.1 (Offline)")]
    public async Task HotfixOlderOrOfflineVersion_IsNoNewPatch(string version)
    {
        await CheckAsync("16.24.1", 0);
        await CheckAsync(version, 1);

        Assert.Null(await CheckAsync(version, 1000));
    }

    [Fact]
    public async Task EmptyPool_GivesNoHint()
    {
        await CheckAsync("16.24.1", 0);
        await CheckAsync("17.1.1", 1);

        Assert.Null(await Create().CheckAsync("17.1.1", Now.AddHours(100)));
    }

    [Fact]
    public async Task DamagedState_StartsWithNewBaseline()
    {
        await File.WriteAllTextAsync(_file, "{ kaputt");

        Assert.Null(await CheckAsync("17.1.1", 0));
        Assert.Null(await CheckAsync("17.1.1", 1000));
    }

    public void Dispose() => File.Delete(_file);
}
