using FindHistory.Localization;

namespace FindHistory.Models;

/// <summary>
/// Where a history record came from. The storage value is stable and language-neutral.
/// </summary>
public enum CollectionSource
{
    Recent,
    JumpList,
    RecentDocs,
    OpenSave
}

/// <summary>
/// How directly a record was observed. Estimated records are derived from older
/// snapshots or aggregate counters and should never be presented as exact opens.
/// </summary>
public enum RecordConfidence
{
    Exact,
    Estimated
}

public static class HistorySource
{
    public static string ToStorageValue(this CollectionSource source) => source switch
    {
        CollectionSource.JumpList => "jumplist",
        CollectionSource.RecentDocs => "recentdocs",
        CollectionSource.OpenSave => "opensave",
        _ => "recent"
    };

    public static CollectionSource ParseCollectionSource(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "jumplist" => CollectionSource.JumpList,
            "recentdocs" => CollectionSource.RecentDocs,
            "opensave" => CollectionSource.OpenSave,
            _ => CollectionSource.Recent
        };

    public static string ToStorageValue(this RecordConfidence confidence) =>
        confidence == RecordConfidence.Estimated ? "estimated" : "exact";

    public static RecordConfidence ParseConfidence(string? value) =>
        string.Equals(value?.Trim(), "estimated", StringComparison.OrdinalIgnoreCase)
            ? RecordConfidence.Estimated
            : RecordConfidence.Exact;

    public static string DisplayName(this CollectionSource source) =>
        LocalizationManager.Instance.Translate(source switch
        {
            CollectionSource.JumpList => "Jump List",
            CollectionSource.RecentDocs => "최근 문서",
            CollectionSource.OpenSave => "열기/저장 MRU",
            _ => "최근 항목"
        });

    public static string DisplayName(this RecordConfidence confidence) =>
        LocalizationManager.Instance.Translate(
            confidence == RecordConfidence.Estimated ? "추정" : "정확");

    /// <summary>
    /// A record-level source is kept authoritative: a live Recent Items observation
    /// outranks shell MRU data, which outranks aggregate Jump List entries.
    /// </summary>
    public static int AuthorityRank(this CollectionSource source) => source switch
    {
        CollectionSource.Recent => 4,
        CollectionSource.OpenSave => 3,
        CollectionSource.RecentDocs => 2,
        _ => 1
    };
}
