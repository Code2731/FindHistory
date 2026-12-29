namespace FindHistory.Services;

public sealed class SingleInstanceActivation : IDisposable
{
    private readonly Semaphore _activateSemaphore;
    private readonly ManualResetEvent _stopEvent = new(false);
    private readonly Thread _listenerThread;

    public SingleInstanceActivation(string eventName, Action onActivated)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        ArgumentNullException.ThrowIfNull(onActivated);
        _activateSemaphore = new Semaphore(0, int.MaxValue, eventName, out _);
        _listenerThread = new Thread(() => Listen(onActivated))
        {
            IsBackground = true,
            Name = "FindHistory activation listener"
        };
        _listenerThread.Start();
    }

    private void Listen(Action onActivated)
    {
        var handles = new WaitHandle[] { _activateSemaphore, _stopEvent };
        while (true)
        {
            int index;
            try
            {
                index = WaitHandle.WaitAny(handles);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            if (index != 0)
            {
                return;
            }
            try
            {
                onActivated();
            }
            catch
            {
                // Activation must never terminate the application.
            }
        }
    }

    public static bool Signal(string eventName)
    {
        if (string.IsNullOrWhiteSpace(eventName))
        {
            return false;
        }
        try
        {
            using var activationSemaphore = Semaphore.OpenExisting(eventName);
            activationSemaphore.Release();
            return true;
        }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or
                                       UnauthorizedAccessException or SemaphoreFullException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        try
        {
            _stopEvent.Set();
            _listenerThread.Join(1000);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or ThreadStateException)
        {
            // Disposal is best-effort during shutdown.
        }
        _activateSemaphore.Dispose();
        _stopEvent.Dispose();
    }
}
