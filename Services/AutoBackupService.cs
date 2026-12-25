using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FindHistory.Services;

/// <summary>Opt-in daily snapshots. Retention applies only to this database's managed backups.</summary>
public sealed class AutoBackupService : IAsyncDisposable
{
    private readonly RecentDatabase _database;
    private readonly AppSettingsService _settings;
    private readonly AppLogService _log;
    private readonly Func<DateTimeOffset> _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lifecycleLock = new();
    private readonly object _statusLock = new();
    private Task? _worker;
    private Task? _disposeTask;
    private int _disposed;
    private int _managedBackupCount;
    private DateTimeOffset? _lastBackupUtc;
    private DateTimeOffset? _lastCheckUtc;
    private bool? _lastCheckSucceeded;
    private string? _lastFailureType;

    public event EventHandler? StatusChanged;

    public AutoBackupService(RecentDatabase database, AppSettingsService settings,
        AppLogService log, string? backupDirectory = null, Func<DateTimeOffset>? clock = null)
    {
        _database = database;
        _settings = settings;
        _log = log;
        _clock = clock ?? (() => DateTimeOffset.Now);
        BackupDirectory = Path.GetFullPath(backupDirectory ?? AppPaths.AutoBackupDirectory);
    }

    public string BackupDirectory { get; }

    public AutoBackupStatus GetStatus()
    {
        var settings = _settings.GetAutoBackupSettings();
        lock (_statusLock)
        {
            return new AutoBackupStatus(settings.Enabled, settings.Retention,
                Volatile.Read(ref _managedBackupCount), _lastBackupUtc, _lastCheckUtc,
                _lastCheckSucceeded, _lastFailureType);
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
        if (_stop.IsCancellationRequested) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            do
            {
                try { await CheckAsync(_stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
                catch (Exception ex) { _log.Error("Automatic backup failed. Will retry on the next check.", ex); }
            } while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
    }

    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            var settings = _settings.GetAutoBackupSettings();
            if (!settings.Enabled) return;

            var now = _clock();
            try
            {
                var databasePath = _database.DatabasePath;
                var identity = Convert.ToHexString(SHA256.HashData(
                    Encoding.UTF8.GetBytes(Path.GetFullPath(databasePath).ToUpperInvariant())))[..16];
                var prefix = $"FindHistory-auto-{identity}-";
                // Only exact generated names qualify. Manual backups and safety copies are never pruned.
                var pattern = new Regex("^" + Regex.Escape(prefix) +
                    @"(?<stamp>\d{8}T\d{9}Z)-[a-f0-9]{32}\.fhbackup$", RegexOptions.CultureInvariant);
                Directory.CreateDirectory(BackupDirectory);
                var backups = new List<(string Path, DateTimeOffset Time)>();
                foreach (var path in Directory.EnumerateFiles(BackupDirectory, prefix + "*.fhbackup"))
                {
                    var match = pattern.Match(Path.GetFileName(path));
                    if (match.Success && DateTimeOffset.TryParseExact(match.Groups["stamp"].Value,
                            "yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time) &&
                        (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                        backups.Add((path, time));
                }

                if (!backups.Any(backup => backup.Time.ToOffset(now.Offset).Date == now.Date))
                {
                    var destination = Path.Combine(BackupDirectory,
                        $"{prefix}{now.UtcDateTime:yyyyMMdd'T'HHmmssfff'Z'}-{Guid.NewGuid():N}.fhbackup");
                    await _database.BackupToAsync(destination, cancellationToken, databasePath).ConfigureAwait(false);
                    backups.Add((destination, now));
                    _log.Information("Automatic backup saved.");
                }

                // Prune only after a successful backup, or when today's backup is already present.
                foreach (var backup in backups.OrderByDescending(backup => backup.Time)
                             .ThenBy(backup => backup.Path, StringComparer.Ordinal)
                             .Skip(settings.Retention).ToArray())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    File.Delete(backup.Path);
                    backups.Remove(backup);
                    _log.Information("Expired automatic backup removed.");
                }

                lock (_statusLock)
                {
                    Volatile.Write(ref _managedBackupCount, backups.Count);
                    _lastBackupUtc = backups.Count == 0
                        ? null
                        : backups.Max(backup => backup.Time);
                    _lastCheckUtc = now;
                    _lastCheckSucceeded = true;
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
            RaiseStatusChanged();
        }
        finally { _gate.Release(); }
    }

    private void RaiseStatusChanged()
    {
        try
        {
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _log.Warning($"Automatic backup status listener failed: {ex.GetType().Name}.");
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
        if (_worker is not null) await _worker.ConfigureAwait(false);
        await _gate.WaitAsync().ConfigureAwait(false);
        _gate.Release();
        _stop.Dispose();
        // Keep the semaphore alive so already queued checks can safely leave it.
    }
}

public sealed record AutoBackupStatus(
    bool Enabled,
    int Retention,
    int BackupCount,
    DateTimeOffset? LastBackupUtc,
    DateTimeOffset? LastCheckUtc,
    bool? LastCheckSucceeded,
    string? LastFailureType);
