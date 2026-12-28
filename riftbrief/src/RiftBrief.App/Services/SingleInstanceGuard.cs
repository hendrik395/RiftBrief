namespace RiftBrief.App.Services;

/// <summary>
/// Ensures one RiftBrief per user session. A second start (easy to do while the window is hidden
/// in the tray) brings the running instance to the front instead.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private const string MutexName = @"Local\RiftBrief.App.SingleInstance";
    private const string ShowEventName = @"Local\RiftBrief.App.ShowWindow";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showEvent;
    private RegisteredWaitHandle? _registration;

    public bool IsFirstInstance { get; }

    public SingleInstanceGuard()
    {
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _mutex = new Mutex(initiallyOwned: false, MutexName, out var createdNew);
        IsFirstInstance = createdNew;
    }

    public void ShowRunningInstance() => _showEvent.Set();

    /// <summary>Invokes the callback on a pool thread whenever another start was attempted.</summary>
    public void OnShowRequested(Action callback)
        => _registration = ThreadPool.RegisterWaitForSingleObject(
            _showEvent, (_, _) => callback(), null, Timeout.Infinite, executeOnlyOnce: false);

    public void Dispose()
    {
        _registration?.Unregister(null);
        _showEvent.Dispose();
        _mutex.Dispose();
    }
}
