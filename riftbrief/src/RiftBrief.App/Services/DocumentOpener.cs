using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace RiftBrief.App.Services;

/// <summary>Opens a text file in its default app, or in Notepad if Windows has none for its type.</summary>
public static class DocumentOpener
{
    private const int IgnoreUnknown = 0x400; // ASSOCF_INIT_IGNOREUNKNOWN
    private const int ExecutableString = 2; // ASSOCSTR_EXECUTABLE

    public static void Open(string path)
    {
        // Without this check Windows shows its "Open with" dialog instead of reporting an error.
        if (HasDefaultApp(Path.GetExtension(path)))
        {
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                return;
            }
            catch (Win32Exception)
            {
                // The registered app is broken or gone.
            }
        }

        Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { path } });
    }

    public static bool HasDefaultApp(string extension)
    {
        uint length = 0;
        // With an empty buffer, S_FALSE (1) reports the needed length; errors are negative.
        return AssocQueryString(IgnoreUnknown, ExecutableString, extension, null, null, ref length) >= 0 && length > 1;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(
        int flags, int kind, string association, string? extra, char[]? result, ref uint length);
}
