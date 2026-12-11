namespace FindHistory.Models;

public sealed record HistoryExportSelection(
    string SearchText,
    HistoryDateRange? DateRange,
    HistoryFilters? Filters);

public sealed record HistoryExportItem(
    long Id,
    string TargetPath,
    string DisplayName,
    string Extension,
    string ItemKind,
    string SourceLinkPath,
    DateTimeOffset FirstSeenUtc,
    DateTimeOffset LastSeenUtc,
    DateTimeOffset LastLinkWriteUtc,
    int OpenCount,
    bool Exists,
    IReadOnlyList<HistoryExportEvent> Events,
    string CollectionSource = "recent",
    string Confidence = "exact",
    string AppId = "",
    string ApplicationName = "",
    string ApplicationSource = "",
    IReadOnlyList<string>? CollectionSources = null,
    IReadOnlyList<HistoryExportSource>? CollectionSourceDetails = null);

public sealed record HistoryExportSource(
    string Source,
    int OpenCount,
    int Exact,
    int Estimated,
    DateTimeOffset FirstSeenUtc,
    DateTimeOffset LastSeenUtc,
    string AppId = "",
    string ApplicationName = "",
    string ApplicationSource = "",
    string SourceLinkPath = "");

public sealed record HistoryExportEvent(
    DateTimeOffset OpenedUtc,
    string SourceLinkPath,
    bool IsEstimated,
    string CollectionSource = "recent",
    string Confidence = "exact",
    string AppId = "",
    string ApplicationName = "",
    string ApplicationSource = "");
