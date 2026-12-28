namespace FindHistory.Services;

public sealed class FileExistenceMonitor(RecentDatabase database, AppLogService log) : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lifecycleLock = new();
    private readonly object _statusLock = new();
    private Task? _worker;
    private Task? _disposeTask;
    private bool _started;
    private DateTimeOffset? _lastCheckUtc;
    private bool? _lastCheckSucceeded;
    private int _lastCheckedItems;
    private int _lastChangedItems;
    private string? _lastFailureType;
    public event EventHandler? HistoryChanged;
    public event EventHandler? StatusChanged;

    public FileExistenceMonitorStatus GetStatus()
    {
        lock (_statusLock)
        {
            return new FileExistenceMonitorStatus(_started, _lastCheckUtc, _lastCheckSucceeded,
                _lastCheckedItems, _lastChangedItems, _lastFailureType);
        }
    }

    public void Start()
    {
        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(_disposeTask is not null, this);
            if (_worker is null)
            {
                lock (_statusLock)
                {
                    _started = true;
                }
                _worker = Task.Run(RunAsync);
            }
        }
    }

    private async Task RunAsync()
    {
        long cursor = 0;
        string? path = null;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            do
            {
                _stop.Token.ThrowIfCancellationRequested();
                var now = DateTimeOffset.Now;
                try
                {
                    if (!string.Equals(path, database.DatabasePath, StringComparison.OrdinalIgnoreCase)) cursor = 0;
                    var result = await database.RefreshExistenceBatchAsync(cursor, cancellationToken: _stop.Token);
                    path = result.DatabasePath;
                    cursor = result.NextId;
                    lock (_statusLock)
                    {
                        _lastCheckUtc = now;
                        _lastCheckSucceeded = true;
                        _lastCheckedItems = result.CheckedItems;
                        _lastChangedItems = result.ChangedItems;
                        _lastFailureType = null;
                    }
                    RaiseStatusChanged();
                    if (result.ChangedItems > 0) HistoryChanged?.Invoke(this, EventArgs.Empty);
                }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    lock (_statusLock)
                    {
                        _lastCheckUtc = now;
                        _lastCheckSucceeded = false;
                        _lastFailureType = ex.GetType().Name;
                    }
                    RaiseStatusChanged();
                    log.Error("Background file existence refresh failed.", ex);
                }
            } while (await timer.WaitForNextTickAsync(_stop.Token));
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
    }

    private void RaiseStatusChanged()
    {
        try
        {
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            log.Warning($"File existence status listener failed: {ex.GetType().Name}.");
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_lifecycleLock)
        {
            _disposeTask ??= StopAsync();
            return new ValueTask(_disposeTask);
        }
    }

    private async Task StopAsync()
    {
        _stop.Cancel();
        if (_worker is not null) await _worker.ConfigureAwait(false);
        lock (_statusLock)
        {
            _started = false;
        }
        _stop.Dispose();
    }
}

public sealed record FileExistenceMonitorStatus(
    bool Started,
    DateTimeOffset? LastCheckUtc,
    bool? LastCheckSucceeded,
    int LastCheckedItems,
    int LastChangedItems,
    string? LastFailureType);
