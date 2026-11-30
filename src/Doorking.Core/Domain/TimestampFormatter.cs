using System.Globalization;

namespace Doorking.Core.Domain;

/// <summary>
/// Converts server UTC ISO-8601 timestamps into the local (or specified) timezone for display.
/// Plain <c>YYYY-MM-DD</c> date strings stay date-only without timezone shifting.
/// </summary>
public static class TimestampFormatter
{
    public static string FormatLocalDateTime(
        string? iso,
        TimeZoneInfo? timeZone = null,
        CultureInfo? culture = null) =>
        FormatCore(iso, dateTimeFormat: "g", timeZone, culture);

    public static string FormatLocalDate(
        string? iso,
        TimeZoneInfo? timeZone = null,
        CultureInfo? culture = null) =>
        FormatCore(iso, dateTimeFormat: "d", timeZone, culture);

    private static string FormatCore(
        string? iso,
        string dateTimeFormat,
        TimeZoneInfo? timeZone,
        CultureInfo? culture)
    {
        if (string.IsNullOrWhiteSpace(iso))
        {
            return string.Empty;
        }

        var trimmed = iso.Trim();
        var effectiveCulture = culture ?? CultureInfo.CurrentCulture;

        if (IsIsoDateOnly(trimmed)
            && DateOnly.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateOnly))
        {
            return dateOnly.ToString("d", effectiveCulture);
        }

        if (HasIsoDateAndTime(trimmed)
            && TryParseIsoTimestamp(trimmed, out var dto))
        {
            var local = TimeZoneInfo.ConvertTime(dto, timeZone ?? TimeZoneInfo.Local);
            return local.ToString(dateTimeFormat, effectiveCulture).Replace('\u202F', ' ');
        }

        return trimmed;
    }

    private static bool TryParseIsoTimestamp(string value, out DateTimeOffset result)
    {
        var styles = HasExplicitOffset(value)
            ? DateTimeStyles.RoundtripKind
            : DateTimeStyles.AssumeUniversal;
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, styles, out result);
    }

    private static bool IsIsoDateOnly(string value) =>
        value.Length == 10 && HasIsoDatePrefix(value);

    private static bool HasIsoDateAndTime(string value) =>
        value.Length >= 15
        && HasIsoDatePrefix(value)
        && value[10] is 'T' or 't' or ' '
        && value.IndexOf(':', 11) > 11;

    private static bool HasIsoDatePrefix(string value) =>
        value.Length >= 10
        && char.IsAsciiDigit(value[0])
        && char.IsAsciiDigit(value[1])
        && char.IsAsciiDigit(value[2])
        && char.IsAsciiDigit(value[3])
        && value[4] == '-'
        && char.IsAsciiDigit(value[5])
        && char.IsAsciiDigit(value[6])
        && value[7] == '-'
        && char.IsAsciiDigit(value[8])
        && char.IsAsciiDigit(value[9]);

    private static bool HasExplicitOffset(string value)
    {
        if (value.EndsWith('Z') || value.EndsWith('z'))
        {
            return true;
        }

        for (var i = value.Length - 1; i > 10; i--)
        {
            if (value[i] is '+' or '-')
            {
                return true;
            }
        }

        return false;
    }
}
