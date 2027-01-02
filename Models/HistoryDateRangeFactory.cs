using FindHistory.Localization;

namespace FindHistory.Models;

public static class HistoryDateRangeFactory
{
    private static readonly DateTime MinSafeCalendarDate = new(2, 1, 1);
    private static readonly DateTime MaxSafeCalendarDate = new(9998, 12, 31);

    public static bool IsSafeCalendarDate(DateTime date)
    {
        var normalized = date.Date;
        return normalized >= MinSafeCalendarDate && normalized <= MaxSafeCalendarDate;
    }

    public static DateTime NormalizeCalendarDate(DateTime? date)
    {
        if (date is not { } value)
        {
            return DateTime.Today;
        }
        var normalized = value.Date;
        return IsSafeCalendarDate(normalized) ? normalized : DateTime.Today;
    }

    public static HistoryDateRange CreateLocalCalendarRange(
        DateTime startLocal,
        DateTime endLocal,
        string label,
        TimeZoneInfo? timeZone = null)
    {
        var start = DateTime.SpecifyKind(startLocal, DateTimeKind.Unspecified);
        var end = DateTime.SpecifyKind(endLocal, DateTimeKind.Unspecified);
        if (end <= start)
        {
            throw new ArgumentOutOfRangeException(nameof(endLocal),
                LocalizationManager.Instance.Translate("종료 시각은 시작 시각보다 늦어야 합니다."));
        }

        var zone = timeZone ?? TimeZoneInfo.Local;
        var startUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(start, zone));
        var endUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(end, zone));
        return new HistoryDateRange(startUtc, endUtc, label);
    }
}
