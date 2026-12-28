using FindHistory.Models;

namespace FindHistory.Services;

/// <summary>
/// Opt-in history retention. Removes whole items older than the configured local calendar-day
/// window or outside the newest item count, and records tombstones so unchanged sources are not
/// re-collected immediately.
/// </summary>
public sealed class AutoRetentionService : IAsyncDisposable
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(15);
    private readonly RecentDatabase _database;
    private readonly AppSettingsService _settings;
    private readonly AppLogService _log;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeZoneInfo _timeZone;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lifecycleLock = new();
    private readonly object _statusLock = new();
    private Task? _worker;
    private Task? _disposeTask;
    private int _disposed;
    private DateTimeOffset? _lastCheckUtc;
    private bool? _lastCheckSucceeded;
    private long _lastDeletedItems;
    private long _lastDeletedEvents;
    private string? _lastFailureType;

    public event EventHandler<HistoryDeletionResult>? HistoryPruned;
    public event EventHandler? StatusChanged;

    public AutoRetentionService(
        RecentDatabase database,
        AppSettingsService settings,
        AppLogService log,
        Func<DateTimeOffset>? clock = null,
        TimeZoneInfo? timeZone = null)
    {
        _database = database;
        _settings = settings;
        _log = log;
        _clock = clock ?? (() => DateTimeOffset.Now);
        _timeZone = timeZone ?? TimeZoneInfo.Local;
    }

    public AutoRetentionStatus GetStatus()
    {
        var policy = _settings.GetAutoRetentionSettings();
        lock (_statusLock)
        {
            return new AutoRetentionStatus(policy.Enabled, policy.Days, policy.MaxItems,
                _lastCheckUtc, _lastCheckSucceeded, _lastDeletedItems, _lastDeletedEvents,
                _lastFailureType);
        }
    }

    public void Start()
    {
        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            _worker ??= Task.Run(RunAsync);
        }
    }

    private async Task RunAsync()
    {
        if (_stop.IsCancellationRequested)
        {
            return;
        }

        using var timer = new PeriodicTimer(CheckInterval);
        try
        {
            do
            {
                try
                {
                    await CheckAsync(_stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _log.Error("Automatic history retention failed. Will retry on the next check.", ex);
                }
            } while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
    }

    public async Task<HistoryDeletionResult?> CheckAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        HistoryDeletionResult? result = null;
        var now = _clock();
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return null;
            }

            var policy = _settings.GetAutoRetentionSettings();
            if (!policy.Enabled)
            {
                return null;
            }

            DateTimeOffset? olderThanUtc = null;
            if (policy.Days > 0)
            {
                var localDate = TimeZoneInfo.ConvertTime(now, _timeZone).Date;
                var startLocal = localDate.AddDays(-(policy.Days - 1));
                olderThanUtc = HistoryDateRangeFactory.CreateLocalCalendarRange(
                    startLocal, startLocal.AddDays(1), "retention", _timeZone).StartUtc;
            }

            result = await _database.DeleteHistoryForRetentionAsync(
                olderThanUtc,
                policy.MaxItems,
                now.ToUniversalTime(),
                cancellationToken).ConfigureAwait(false);
            if (result.DeletedItems > 0)
            {
                _log.Information(
                    $"Automatic history retention pruned {result.DeletedItems:N0} items and " +
                    $"{result.DeletedEvents:N0} open events.");
            }
            lock (_statusLock)
            {
                _lastCheckUtc = now;
                _lastCheckSucceeded = true;
                _lastDeletedItems = result.DeletedItems;
                _lastDeletedEvents = result.DeletedEvents;
                _lastFailureType = null;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            lock (_statusLock)
            {
                _lastCheckUtc = now;
                _lastCheckSucceeded = false;
                _lastFailureType = ex.GetType().Name;
            }
            RaiseStatusChanged();
            throw;
        }
        finally
        {
            _gate.Release();
        }

        RaiseStatusChanged();
        if (result is { DeletedItems: > 0 })
        {
            HistoryPruned?.Invoke(this, result);
        }

        return result;
    }

    private void RaiseStatusChanged()
    {
        try
        {
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _log.Warning($"Automatic retention status listener failed: {ex.GetType().Name}.");
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_lifecycleLock)
        {
            if (_disposeTask is null)
            {
                Volatile.Write(ref _disposed, 1);
                _stop.Cancel();
                _disposeTask = StopAsync();
            }
            return new ValueTask(_disposeTask);
        }
    }

    private async Task StopAsync()
    {
        if (_worker is not null)
        {
            await _worker.ConfigureAwait(false);
        }
        await _gate.WaitAsync().ConfigureAwait(false);
        _gate.Release();
        _stop.Dispose();
        // Keep the semaphore alive so already queued checks can safely leave it.
    }
}

public sealed record AutoRetentionStatus(
    bool Enabled,
    int Days,
    int MaxItems,
    DateTimeOffset? LastCheckUtc,
    bool? LastCheckSucceeded,
    long LastDeletedItems,
    long LastDeletedEvents,
    string? LastFailureType);
