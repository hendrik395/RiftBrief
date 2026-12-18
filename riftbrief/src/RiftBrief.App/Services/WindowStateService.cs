using System.IO;
using System.Text.Json;
using System.Windows;

namespace RiftBrief.App.Services;

public sealed class WindowStateData
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; } = 980;
    public double Height { get; set; } = 700;
    public WindowState WindowState { get; set; } = WindowState.Normal;
}

public sealed class WindowStateService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _stateFilePath;

    public WindowStateService()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RiftBrief");
        _stateFilePath = Path.Combine(dir, "window_state.json");
    }

    public void Restore(Window window)
    {
        WindowStateData? state = null;
        try
        {
            if (File.Exists(_stateFilePath))
            {
                var json = File.ReadAllText(_stateFilePath);
                state = JsonSerializer.Deserialize<WindowStateData>(json);
            }
        }
        catch
        {
            state = null;
        }

        if (state is null)
        {
            CenterOnPrimaryWorkArea(window);
            return;
        }

        var width = Math.Clamp(state.Width, window.MinWidth > 0 ? window.MinWidth : 760, 2400);
        var height = Math.Clamp(state.Height, window.MinHeight > 0 ? window.MinHeight : 540, 1600);
        window.Width = width;
        window.Height = height;

        if (IsWithinVirtualScreen(state.Left, state.Top, width, height))
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = state.Left;
            window.Top = state.Top;
        }
        else
        {
            CenterOnPrimaryWorkArea(window);
        }

        window.WindowState = state.WindowState == WindowState.Maximized
            ? WindowState.Maximized
            : WindowState.Normal;
    }

    public void Save(Window window)
    {
        try
        {
            var dir = Path.GetDirectoryName(_stateFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var bounds = window.WindowState == WindowState.Normal
                ? new Rect(window.Left, window.Top, window.Width, window.Height)
                : window.RestoreBounds;

            var data = new WindowStateData
            {
                Left = bounds.Left,
                Top = bounds.Top,
                Width = bounds.Width,
                Height = bounds.Height,
                WindowState = window.WindowState == WindowState.Maximized
                    ? WindowState.Maximized
                    : WindowState.Normal
            };

            File.WriteAllText(_stateFilePath, JsonSerializer.Serialize(data, JsonOptions));
        }
        catch
        {
            // Persisting window coordinates is best-effort and must never crash the app.
        }
    }

    private static bool IsWithinVirtualScreen(double left, double top, double width, double height)
    {
        if (double.IsNaN(left) || double.IsNaN(top) || double.IsInfinity(left) || double.IsInfinity(top))
        {
            return false;
        }

        var vLeft = SystemParameters.VirtualScreenLeft;
        var vTop = SystemParameters.VirtualScreenTop;
        var vRight = vLeft + SystemParameters.VirtualScreenWidth;
        var vBottom = vTop + SystemParameters.VirtualScreenHeight;

        const double minVisibleMargin = 100;
        return left + width >= vLeft + minVisibleMargin &&
               left <= vRight - minVisibleMargin &&
               top + height >= vTop + minVisibleMargin &&
               top <= vBottom - minVisibleMargin;
    }

    private static void CenterOnPrimaryWorkArea(Window window)
    {
        var workArea = SystemParameters.WorkArea;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = workArea.Left + Math.Max(0, (workArea.Width - window.Width) / 2);
        window.Top = workArea.Top + Math.Max(0, (workArea.Height - window.Height) / 2);
    }
}
