using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace RiftBrief.Core.Lcu;

/// <summary>Starts BananaSmite together with RiftBrief, so one manual start is enough to play.</summary>
public static class CompanionAppLauncher
{
    public static readonly string BananaSmitePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BananaSmite",
        "bananasmite.exe");

    /// <summary>Returns true if the app was started; false if it is missing, already running or failed.</summary>
    public static bool StartIfNeeded(string path, ILogger logger)
    {
        if (!File.Exists(path))
        {
            logger.LogInformation("{Path} is not installed; nothing to start.", path);
            return false;
        }

        var running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path));
        foreach (var process in running)
        {
            process.Dispose();
        }

        if (running.Length > 0)
        {
            return false;
        }

        try
        {
            using var started = Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(path)
            });
            logger.LogInformation("Started {Path}.", path);
            return true;
        }
        catch (Win32Exception ex)
        {
            logger.LogWarning(ex, "Could not start {Path}.", path);
            return false;
        }
    }
}
