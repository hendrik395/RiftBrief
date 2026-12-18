using System.Runtime.InteropServices;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;
using WpfApplication = System.Windows.Application;

namespace RiftBrief.App.Services;

public sealed class TrayIconService : IDisposable
{
    private WinForms.NotifyIcon? _notifyIcon;
    private WinForms.ContextMenuStrip? _menu;
    private Drawing.Icon? _icon;
    private bool _disposed;

    public event Action? ShowWindowRequested;
    public event Action<int>? TestMockRequested;
    public event Action? ReloadPatchRequested;
    public event Action? ExitRequested;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(nint hIcon);

    public void Initialize()
    {
        if (_notifyIcon is not null)
        {
            return;
        }

        _icon = LoadBrandIcon() ?? CreateBrandIcon();

        _menu = new WinForms.ContextMenuStrip();
        _menu.Items.Add("Fenster anzeigen", null, (_, _) => ShowWindowRequested?.Invoke());

        var mockMenu = new WinForms.ToolStripMenuItem("Mock-Draft testen");
        mockMenu.DropDownItems.Add("1: Bot-Snowball", null, (_, _) => TestMockRequested?.Invoke(1));
        mockMenu.DropDownItems.Add("2: Heavy CC & Anti-Heal", null, (_, _) => TestMockRequested?.Invoke(2));
        mockMenu.DropDownItems.Add("3: Enemy Hyper-Scaling", null, (_, _) => TestMockRequested?.Invoke(3));
        _menu.Items.Add(mockMenu);

        _menu.Items.Add("Patch-Cache neu laden", null, (_, _) => ReloadPatchRequested?.Invoke());
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add("Beenden", null, (_, _) => ExitRequested?.Invoke());

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _icon,
            Text = "RiftBrief – Pre-Game Jungle Coach",
            ContextMenuStrip = _menu,
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => ShowWindowRequested?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }

        _menu?.Dispose();
        _menu = null;

        _icon?.Dispose();
        _icon = null;
    }

    private static Drawing.Icon? LoadBrandIcon()
    {
        try
        {
            var streamInfo = WpfApplication.GetResourceStream(
                new Uri("pack://application:,,,/Assets/riftbrief.ico", UriKind.Absolute));
            if (streamInfo?.Stream is not null)
            {
                using (streamInfo.Stream)
                {
                    return new Drawing.Icon(streamInfo.Stream);
                }
            }
        }
        catch
        {
            // Fall back to programmatic icon if WPF resource stream is unavailable.
        }

        return null;
    }

    private static Drawing.Icon CreateBrandIcon()
    {
        using var bmp = new Drawing.Bitmap(32, 32);
        using var g = Drawing.Graphics.FromImage(bmp);
        g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Drawing.Color.FromArgb(15, 20, 25));

        using var borderPen = new Drawing.Pen(Drawing.Color.FromArgb(56, 189, 248), 2f);
        g.DrawRectangle(borderPen, 2, 2, 27, 27);

        using var font = new Drawing.Font("Segoe UI", 16f, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Pixel);
        using var brush = new Drawing.SolidBrush(Drawing.Color.FromArgb(56, 189, 248));
        using var format = new Drawing.StringFormat
        {
            Alignment = Drawing.StringAlignment.Center,
            LineAlignment = Drawing.StringAlignment.Center
        };
        g.DrawString("R", font, brush, new Drawing.RectangleF(0, 1, 32, 32), format);

        var hIcon = bmp.GetHicon();
        try
        {
            return (Drawing.Icon)Drawing.Icon.FromHandle(hIcon).Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }
}
