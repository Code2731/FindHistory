namespace FindHistory.Models;

public sealed record MonitorDiagnostics(
    bool IsStarted,
    bool IsStopping,
    bool IsWatcherActive,
    string RecentFolder,
    DateTimeOffset? StartedUtc,
    DateTimeOffset? LastScanCompletedUtc,
    TimeSpan? LastScanDuration,
    int LastScanItemCount,
    DateTimeOffset? LastCaptureUtc,
    long SessionCaptureCount,
    int WatcherRecoveryCount,
    DateTimeOffset? LastErrorUtc,
    string? LastErrorMessage,
    int PendingTaskCount,
    bool IsRecordingPaused = false,
    bool IsShellMruWatcherActive = false,
    bool IsEditorRecentWatcherActive = false);

public sealed record DatabaseDiagnostics(
    long UniqueItems,
    long TotalOpenCount,
    long StoredEvents,
    long EstimatedEvents);

public sealed record SourceDiagnostics(
    CollectionSource Source,
    long ItemCount,
    long ExactItems,
    long EstimatedItems,
    long OpenCount,
    long EventCount,
    long EstimatedEvents,
    long ExactOpenCount = 0,
    long EstimatedOpenCount = 0);

public sealed record ApplicationDiagnostics(
    string ApplicationName,
    long ItemCount,
    long ExactItems,
    long EstimatedItems,
    long OpenCount,
    DateTimeOffset LastSeen);
