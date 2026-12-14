using System.Collections.Concurrent;
using System.Globalization;

namespace CodexTokenMonitor.History;

// Personal view preference; source timestamps always retain occurrence time.
public static class UsageCalendar
{
    public const string SourceDay = "2025-11-03", TargetDay = "2026-04-19";
    private static readonly DateOnly SourceDate = DateOnly.ParseExact(SourceDay, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static readonly DateOnly TargetDate = DateOnly.ParseExact(TargetDay, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static readonly long SourceStart = new DateTimeOffset(SourceDate.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
    private const long DayMilliseconds = 86_400_000;
    private const long ShanghaiOffsetMilliseconds = 8L * 3_600_000L;
    private static readonly int UnixEpochDayNumber = new DateOnly(1970, 1, 1).DayNumber;
    private static readonly long Shift = (long)(TargetDate.DayNumber - SourceDate.DayNumber) * DayMilliseconds;
    internal static DateTimeOffset HistoricalTargetStart => DateTimeOffset.FromUnixTimeMilliseconds(SourceStart + Shift)
        .ToOffset(TimeSpan.FromHours(8));
    private static readonly ConcurrentDictionary<int, string> DayTextCache = new();

    public static long? StatisticsAt(long? at, HistorySettings? settings = null) =>
        at is long value ? StatisticsAt(value, settings?.UseHistoricalDateMerge == true) : null;

    internal static long StatisticsAt(long at, bool historicalMerge) =>
        historicalMerge && at >= SourceStart && at < SourceStart + DayMilliseconds ? at + Shift : at;

    internal static int DayNumberFromMs(long utcMs)
    {
        long shanghai = utcMs + ShanghaiOffsetMilliseconds;
        long days = shanghai >= 0 ? shanghai / DayMilliseconds : (shanghai - DayMilliseconds + 1) / DayMilliseconds;
        return UnixEpochDayNumber + (int)days;
    }

    internal static int StatisticsDayNumber(long at, bool historicalMerge) =>
        DayNumberFromMs(StatisticsAt(at, historicalMerge));

    internal static string DayString(int dayNumber) =>
        DayTextCache.GetOrAdd(dayNumber, static n => DateOnly.FromDayNumber(n).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    internal static bool TryParseDayBounds(string? firstDay, string? lastDay, out long? firstMs, out long? lastExclusiveMs)
    {
        firstMs = null;
        lastExclusiveMs = null;
        if (firstDay is not null)
        {
            if (!DateOnly.TryParseExact(firstDay, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return false;
            firstMs = (long)(d.DayNumber - UnixEpochDayNumber) * DayMilliseconds - ShanghaiOffsetMilliseconds;
        }
        if (lastDay is not null)
        {
            if (!DateOnly.TryParseExact(lastDay, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return false;
            lastExclusiveMs = (long)(d.DayNumber + 1 - UnixEpochDayNumber) * DayMilliseconds - ShanghaiOffsetMilliseconds;
        }
        return true;
    }

    public static string? StatisticsDay(long? at, HistorySettings? settings = null) =>
        at is long value ? DayString(StatisticsDayNumber(value, settings?.UseHistoricalDateMerge == true)) : null;

    public static bool OmitEmptyDate(DateOnly day, HistorySettings? settings = null) =>
        settings?.UseHistoricalDateMerge == true && day >= SourceDate && day < TargetDate;
}
