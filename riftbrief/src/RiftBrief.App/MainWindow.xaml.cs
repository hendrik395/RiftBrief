using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using RiftBrief.App.Services;
using RiftBrief.App.ViewModels;

namespace RiftBrief.App;

public partial class MainWindow : Window
{
    private const int SwShowNoActivate = 4;

    private readonly MainViewModel _viewModel;
    private readonly WindowStateService _windowStateService;

    public bool AllowClose { get; set; }

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    public MainWindow(
        MainViewModel viewModel,
        WindowStateService windowStateService)
    {
        InitializeComponent();

        _viewModel = viewModel;
        _windowStateService = windowStateService;

        DataContext = _viewModel;
        _windowStateService.Restore(this);

        _viewModel.BriefingUpdated += OnBriefingUpdated;
    }

    public void ShowFromTray()
    {
        ShowActivated = true;
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        ShowActivated = false;
    }

    public void ShowWithoutStealingFocus()
    {
        ShowActivated = false;
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != 0)
            {
                ShowWindow(hwnd, SwShowNoActivate);
            }
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _windowStateService.Save(this);

        if (!AllowClose && _viewModel.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        _viewModel.BriefingUpdated -= OnBriefingUpdated;
        base.OnClosing(e);
    }

    private void OnBriefingUpdated()
    {
        ShowWithoutStealingFocus();
    }
}
