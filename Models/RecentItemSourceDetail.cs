namespace FindHistory.Models;

public sealed record RecentItemSourceDetail(
    CollectionSource Source,
    long OpenCount,
    long ExactOpenCount,
    long EstimatedOpenCount,
    RecordConfidence Confidence,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    string? AppId,
    string? ApplicationName,
    string? ApplicationSource,
    string SourceLinkPath)
{
    public string SourceText => Source.DisplayName();
    public string ConfidenceText => Confidence.DisplayName();
    public string ApplicationText => ApplicationName ?? string.Empty;
}
