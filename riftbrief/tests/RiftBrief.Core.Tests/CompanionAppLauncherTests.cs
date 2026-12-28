using Microsoft.Extensions.Logging.Abstractions;
using RiftBrief.Core.Lcu;

namespace RiftBrief.Core.Tests;

public sealed class CompanionAppLauncherTests
{
    [Fact]
    public void MissingApp_IsIgnored()
        => Assert.False(CompanionAppLauncher.StartIfNeeded(@"C:\does\not\exist.exe", NullLogger.Instance));

    [Fact]
    public void RunningApp_IsNotStartedAgain()
        => Assert.False(CompanionAppLauncher.StartIfNeeded(Environment.ProcessPath!, NullLogger.Instance));

    [Fact]
    public void UnstartableApp_DoesNotThrow()
    {
        var path = Path.Combine(Path.GetTempPath(), $"riftbrief_{Guid.NewGuid():N}.exe");
        File.WriteAllText(path, "");
        try
        {
            Assert.False(CompanionAppLauncher.StartIfNeeded(path, NullLogger.Instance));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
