using FindHistory.Localization;
using System.Globalization;

namespace FindHistory.Models;

public sealed record RecentItemCandidate(
    string TargetPath,
    string DisplayName,
    string Extension,
    string ItemKind,
    string SourceLinkPath,
    DateTimeOffset LinkWriteTime,
    bool Exists,
    CollectionSource Source = CollectionSource.Recent,
    RecordConfidence Confidence = RecordConfidence.Exact,
    string? AppId = null,
    string? ApplicationName = null,
    string? ApplicationSource = null,
    int? EstimatedAccessCount = null,
    bool RecordsOpenEvent = true);

public sealed record RecentItem(
    long Id,
    string TargetPath,
    string DisplayName,
    string Extension,
    string ItemKind,
    string SourceLinkPath,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    int OpenCount,
    bool Exists,
    bool IsEstimatedHistory = false,
    CollectionSource Source = CollectionSource.Recent,
    RecordConfidence Confidence = RecordConfidence.Exact,
    string? AppId = null,
    string? ApplicationName = null,
    string? ApplicationSource = null,
    IReadOnlyList<CollectionSource>? Sources = null)
{
    public string LastSeenText => LastSeen.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);
    public string FolderGroupName => FolderGrouping.GetFolderName(TargetPath);
    public string ApplicationGroupName => ApplicationGrouping.GetGroupName(ApplicationName);
    public string ItemKindText => LocalizationManager.Instance.Translate(ItemKind);
    public string CountText => LocalizationManager.Instance.Format("{0:N0}회", "{0:N0} opens", OpenCount);
    public string ExistsText => Exists ? string.Empty : LocalizationManager.Instance.Translate("찾을 수 없음");
    private IReadOnlyList<CollectionSource> SourceList =>
        Sources is { Count: > 0 } ? Sources : [Source];
    public string SourceText => SourceList[0].DisplayName();
    public string ConfidenceText => Confidence.DisplayName();
    public string SourceSummaryText
    {
        get
        {
            var sources = SourceList;
            var text = sources[0].DisplayName();
            if (sources.Count > 1)
            {
                text += $" +{sources.Count - 1}";
            }
            return Confidence == RecordConfidence.Estimated
                ? $"{text} · {ConfidenceText}"
                : text;
        }
    }

    public string SourceToolTipText
    {
        get
        {
            var text = string.Join(" + ", SourceList.Select(source => source.DisplayName()));
            return Confidence == RecordConfidence.Estimated
                ? $"{text} · {ConfidenceText}"
                : text;
        }
    }
    public string ApplicationText => ApplicationName ?? string.Empty;
    public string ApplicationToolTip => string.IsNullOrWhiteSpace(ApplicationName)
        ? string.Empty
        : string.IsNullOrWhiteSpace(ApplicationSource)
            ? ApplicationName
            : $"{ApplicationName} · {TranslateApplicationSource(ApplicationSource)}";

    private static string TranslateApplicationSource(string source) => source switch
    {
        "catalog" => LocalizationManager.Instance.Translate("내장 카탈로그"),
        "registry" => LocalizationManager.Instance.Translate("레지스트리"),
        "aumid" => LocalizationManager.Instance.Translate("Appx 패키지"),
        "executable" => LocalizationManager.Instance.Translate("실행 파일"),
        "editor" => LocalizationManager.Instance.Translate("편집기"),
        _ => source
    };
}

public sealed record HistoryStats(long UniqueItems, long TotalOpenCount);

public sealed record HistoryFilters(
    string Extension = "",
    bool? Exists = null,
    string Folder = "",
    CollectionSource? CollectionSource = null,
    string ApplicationName = "",
    bool NoApplication = false);
public sealed record ExistenceOption(string Label, bool? Exists)
{
    public override string ToString() => Label;
}
public sealed record CollectionSourceOption(string Label, CollectionSource? Source)
{
    public override string ToString() => Label;
}
public sealed record ApplicationFilterOption(string Label, string Value, bool NoApplication = false)
{
    public override string ToString() => Label;
}
public sealed record RetentionLimitOption(int Value, string Label)
{
    public override string ToString() => Label;
}
public sealed record FilterChip(string Key, string Label);

public sealed record SearchSnapshot(
    IReadOnlyList<RecentItem> Items,
    HistoryStats Stats);

public sealed record SearchPageCursor(DateTimeOffset LastSeen, long Id);

public sealed record SearchPage(
    IReadOnlyList<RecentItem> Items,
    HistoryStats Stats,
    long TotalMatches,
    bool HasNext,
    SearchPageCursor? NextCursor,
    long TotalRangeOpenCount = 0,
    bool ContainsEstimated = false);

public sealed record DailyActivity(
    DateTime Date,
    int OpenCount,
    bool ContainsEstimated);

public sealed record ActivityDay(
    DateTime Date,
    int OpenCount,
    int Level,
    bool ContainsEstimated,
    bool IsToday,
    bool IsSelected,
    bool CanSelect)
{
    public string ToolTipText => !CanSelect
        ? Date.ToString("yyyy-MM-dd")
        : LocalizationManager.Instance.Format(
              "{0:yyyy-MM-dd} · {1:N0}회", "{0:yyyy-MM-dd} · {1:N0} opens", Date, OpenCount) +
          (ContainsEstimated
              ? " · " + LocalizationManager.Instance.Translate("일부 추정")
              : string.Empty);
}

public sealed record ActivityWeek(IReadOnlyList<ActivityDay> Days);

public sealed record HistoryDateRange(
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    string Label);

public sealed record DateRangeOption(
    string Label,
    int? CalendarDayCount = null,
    bool IsSpecificDate = false)
{
    public override string ToString() => Label;
}
