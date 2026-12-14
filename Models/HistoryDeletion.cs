namespace FindHistory.Models;

public sealed record HistoryDeletionResult(
    long DeletedItems,
    long DeletedEvents,
    long DeletedSources,
    DateTimeOffset DeletedUtc);

public sealed record HistoryDeletionTombstone(
    string TargetPath,
    DateTimeOffset DeletedUtc);
