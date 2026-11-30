using System.Globalization;

namespace Doorking.Core.Domain;

/// <summary>
/// A named US federal holiday with its month/day string (<c>"M/D"</c>) for DoorKing board holiday slots.
/// Uses get-only properties (not a record with <c>init</c>) for WinUI XAML codegen compatibility.
/// </summary>
public sealed class UsHolidayOption
{
    public UsHolidayOption(string name, string monthDay)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        MonthDay = monthDay ?? throw new ArgumentNullException(nameof(monthDay));
    }

    public string Name { get; }

    public string MonthDay { get; }
}

/// <summary>
/// Computes the 11 standard US federal holidays as <c>"M/D"</c> dates for a given calendar year.
/// Mirrors <c>api/src/holidays.ts</c> and <c>android/BoardSettingsScreen.kt</c>.
/// </summary>
public static class HolidayHelper
{
    /// <summary>
    /// Returns all 11 US federal holidays for <paramref name="year"/> in chronological order as <c>"M/D"</c> strings.
    /// </summary>
    public static IReadOnlyList<UsHolidayOption> GetUsHolidays(int year)
    {
        if (year < 1 || year > 9999)
        {
            throw new ArgumentOutOfRangeException(nameof(year), year, "Year must be between 1 and 9999.");
        }

        return
        [
            new UsHolidayOption("New Year's Day", "1/1"),
            new UsHolidayOption("MLK Day", FormatMonthDay(NthWeekday(year, 1, DayOfWeek.Monday, 3))),
            new UsHolidayOption("Presidents' Day", FormatMonthDay(NthWeekday(year, 2, DayOfWeek.Monday, 3))),
            new UsHolidayOption("Memorial Day", FormatMonthDay(LastWeekday(year, 5, DayOfWeek.Monday))),
            new UsHolidayOption("Juneteenth", "6/19"),
            new UsHolidayOption("Independence Day", "7/4"),
            new UsHolidayOption("Labor Day", FormatMonthDay(NthWeekday(year, 9, DayOfWeek.Monday, 1))),
            new UsHolidayOption("Columbus Day", FormatMonthDay(NthWeekday(year, 10, DayOfWeek.Monday, 2))),
            new UsHolidayOption("Veterans Day", "11/11"),
            new UsHolidayOption("Thanksgiving", FormatMonthDay(NthWeekday(year, 11, DayOfWeek.Thursday, 4))),
            new UsHolidayOption("Christmas Day", "12/25"),
        ];
    }

    private static DateOnly NthWeekday(int year, int month, DayOfWeek dayOfWeek, int occurrence)
    {
        var first = new DateOnly(year, month, 1);
        var offset = ((int)dayOfWeek - (int)first.DayOfWeek + 7) % 7;
        return first.AddDays(offset + ((occurrence - 1) * 7));
    }

    private static DateOnly LastWeekday(int year, int month, DayOfWeek dayOfWeek)
    {
        var last = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        var offset = ((int)last.DayOfWeek - (int)dayOfWeek + 7) % 7;
        return last.AddDays(-offset);
    }

    private static string FormatMonthDay(DateOnly date) =>
        string.Create(CultureInfo.InvariantCulture, $"{date.Month}/{date.Day}");
}
