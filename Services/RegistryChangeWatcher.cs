using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace FindHistory.Services;

/// <summary>
/// Receives notifications for a key and its subkeys through RegNotifyChangeKeyValue.
/// Notifications are one-shot, so the watcher re-arms after every change. A missing key
/// or a transient error is retried instead of stopping the background thread.
/// </summary>
public sealed class RegistryChangeWatcher : IRegistryChangeWatcher
{
    private const int RegNotifyChangeName = 0x00000001;
    private const int RegNotifyChangeLastSet = 0x00000004;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StopJoinTimeout = TimeSpan.FromSeconds(2);

    private readonly string _registryPath;
    private readonly Action<Exception>? _onError;
    private readonly object _gate = new();
    private CancellationTokenSource? _cancellation;
    private Thread? _thread;
    private volatile bool _active;
    private bool _disposed;
    private int _errorReported;

    public event EventHandler? Changed;

    public RegistryChangeWatcher(string registryPath, Action<Exception>? onError = null)
    {
        _registryPath = registryPath;
        _onError = onError;
    }

    public bool IsActive => _active;

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_thread is not null)
            {
                return;
            }

            var cancellation = new CancellationTokenSource();
            _cancellation = cancellation;
            var thread = new Thread(() => WatchLoop(cancellation.Token))
            {
                IsBackground = true,
                Name = "FindHistory.RegistryChangeWatcher"
            };
            _thread = thread;
            thread.Start();
        }
    }

    private void WatchLoop(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(
                    _registryPath,
                    RegistryKeyPermissionCheck.ReadSubTree,
                    RegistryRights.ReadKey | RegistryRights.Notify);
                if (key is null)
                {
                    _active = false;
                    WaitForRetry(cancellationToken);
                    continue;
                }

                using var changeEvent = new ManualResetEvent(false);
                var result = RegNotifyChangeKeyValue(
                    key.Handle,
                    watchSubtree: true,
                    RegNotifyChangeName | RegNotifyChangeLastSet,
                    changeEvent.SafeWaitHandle,
                    asynchronous: true);
                if (result != 0)
                {
                    _active = false;
                    throw new Win32Exception(result);
                }

                _active = true;
                var signaled = WaitHandle.WaitAny([changeEvent, cancellationToken.WaitHandle]);
                if (signaled == WaitHandle.WaitTimeout || signaled == 1 ||
                    cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                try
                {
                    Changed?.Invoke(this, EventArgs.Empty);
                }
                catch (Exception ex)
                {
                    ReportError(ex);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                           System.Security.SecurityException or Win32Exception)
            {
                _active = false;
                ReportError(ex);
                WaitForRetry(cancellationToken);
            }
        }

        _active = false;
    }

    private void WaitForRetry(CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.WaitHandle.WaitOne(RetryDelay);
        }
        catch (ObjectDisposedException)
        {
            // The owner disposed the watcher while it was retrying.
        }
    }

    private void ReportError(Exception exception)
    {
        if (Interlocked.Exchange(ref _errorReported, 1) != 0)
        {
            return;
        }

        try
        {
            _onError?.Invoke(exception);
        }
        catch (Exception)
        {
            // Error reporting must not terminate the watcher thread.
        }
    }

    public void Dispose()
    {
        Thread? thread;
        CancellationTokenSource? cancellation;
        lock (_gate)
        {
            _disposed = true;
            if (_cancellation is null)
            {
                return;
            }

            cancellation = _cancellation;
            thread = _thread;
            _cancellation = null;
            _thread = null;
        }

        cancellation.Cancel();
        var joined = thread is null ||
                     thread == Thread.CurrentThread ||
                     thread.Join(StopJoinTimeout);
        if (joined)
        {
            cancellation.Dispose();
        }

        _active = false;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern int RegNotifyChangeKeyValue(
        SafeRegistryHandle hKey,
        [MarshalAs(UnmanagedType.Bool)] bool watchSubtree,
        int notifyFilter,
        SafeWaitHandle hEvent,
        [MarshalAs(UnmanagedType.Bool)] bool asynchronous);
}
