using System.Globalization;
using System.Text.RegularExpressions;
using Doorking.Core.Models;

namespace Doorking.Core.Domain;

// Pure DoorKing 1812 schema setting parsers, formatters, secret-mask guards, and validators.
// Mirrors web-ui/src/settings/setting-value-1812.ts.
public static partial class SettingValue1812
{
    public const char MaskChar = '\u2022';

    public static readonly char[] DayMaskLetters = ['S', 'M', 'T', 'W', 'T', 'F', 'S'];
    public static readonly string[] DayMaskNames =
    [
        "Sunday",
        "Monday",
        "Tuesday",
        "Wednesday",
        "Thursday",
        "Friday",
        "Saturday",
    ];

    private static readonly int[] DaysInMonth = [31, 29, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31];
    private static readonly HashSet<string> ValidDevTypes = new(StringComparer.Ordinal)
    {
        "card",
        "transmitter",
        "access_code",
        "other",
    };

    [GeneratedRegex(@"^\u2022+$")]
    private static partial Regex AllBulletsRegex();

    [GeneratedRegex(@"^-?\d+$")]
    private static partial Regex IntRegex();

    [GeneratedRegex(@"^\d+$")]
    private static partial Regex DigitsRegex();

    [GeneratedRegex(@"^(\d{2}):(\d{2})-(\d{2}):(\d{2})$")]
    private static partial Regex TimeRangeRegex();

    [GeneratedRegex(@"^(\d{1,2}):(\d{2})$")]
    private static partial Regex TimeRegex();

    [GeneratedRegex(@"^(\d{2})-(\d{2})$")]
    private static partial Regex DateRegex();

    [GeneratedRegex(@"^(\d{1,2})/(\d{1,2})$")]
    private static partial Regex MonthDayRegex();

    [GeneratedRegex(@"^[01]+$")]
    private static partial Regex BitMaskRegex();

    // True when a string contains only bullet mask characters (U+2022).
    public static bool IsMaskedSecret(string? value) =>
        !string.IsNullOrEmpty(value) && AllBulletsRegex().IsMatch(value);

    // True when an edit should be kept in the unsaved map; blocks masked or blank secret edits.
    public static bool ShouldSubmitSecretEdit(GateSettingRowDto? setting, string? nextValue)
    {
        var next = nextValue ?? string.Empty;
        if (setting is { Secret: true } && (IsMaskedSecret(next) || string.IsNullOrWhiteSpace(next)))
        {
            return false;
        }

        return !string.Equals(next, setting?.Value ?? string.Empty, StringComparison.Ordinal);
    }

    // Returns a copy of edits with any all-bullet or blank secret values stripped out.
    public static Dictionary<string, string> StripMaskedSecretEdits(
        IEnumerable<GateSettingRowDto> fields,
        IReadOnlyDictionary<string, string> edits)
    {
        var secretKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (field.Secret)
            {
                secretKeys.Add(field.Key);
            }
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in edits)
        {
            if (secretKeys.Contains(key) && (IsMaskedSecret(value) || string.IsNullOrWhiteSpace(value)))
            {
                continue;
            }

            result[key] = value;
        }

        return result;
    }

    // Parse a board boolean string ('Yes'/'No') into a bool.
    public static bool ParseBool(string? value) =>
        string.Equals(value?.Trim(), "yes", StringComparison.OrdinalIgnoreCase);

    // Format a bool into the locked wire encoding ('Yes'/'No').
    public static string FormatBool(bool value) => value ? "Yes" : "No";

    // Parse 'HH:MM-HH:MM' into start and end time strings.
    public static (string Start, string End) ParseTimeRange(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return (string.Empty, string.Empty);
        }

        var match = TimeRangeRegex().Match(trimmed);
        return match.Success
            ? ($"{match.Groups[1].Value}:{match.Groups[2].Value}", $"{match.Groups[3].Value}:{match.Groups[4].Value}")
            : (string.Empty, string.Empty);
    }

    // Format start and end time strings into 'HH:MM-HH:MM' (or '' when both blank).
    public static string FormatTimeRange(string? start, string? end)
    {
        var s = (start ?? string.Empty).Trim();
        var e = (end ?? string.Empty).Trim();
        if (s.Length == 0 && e.Length == 0)
        {
            return string.Empty;
        }

        return $"{s}-{e}";
    }

    // Validate a 'HH:MM-HH:MM' 24-hour time range string.
    public static string? ValidateTimeRange(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        var match = TimeRangeRegex().Match(trimmed);
        if (!match.Success)
        {
            return "Enter both start and end times (HH:MM-HH:MM).";
        }

        var sh = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var sm = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        var eh = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        var em = int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture);
        if (sh > 23 || sm > 59 || eh > 23 || em > 59)
        {
            return "Times must be between 00:00 and 23:59.";
        }

        return null;
    }

    // Parse a 7-char 'SMTWTFS' mask (with '-' for clear) into 7 booleans.
    public static bool[] ParseDayMask(string? value)
    {
        var text = value ?? string.Empty;
        var days = new bool[7];
        for (var i = 0; i < 7; i++)
        {
            days[i] = i < text.Length && text[i] == DayMaskLetters[i];
        }

        return days;
    }

    // Format 7 booleans into the locked 7-char 'SMTWTFS' mask (using '-' for clear).
    public static string FormatDayMask(IReadOnlyList<bool> days)
    {
        var chars = new char[7];
        for (var i = 0; i < 7; i++)
        {
            chars[i] = i < days.Count && days[i] ? DayMaskLetters[i] : '-';
        }

        return new string(chars);
    }

    // Toggle a single day (0=Sunday..6=Saturday) in a 'SMTWTFS' mask.
    public static string ToggleDayMask(string? value, int dayIndex)
    {
        var days = ParseDayMask(value);
        if (dayIndex >= 0 && dayIndex < days.Length)
        {
            days[dayIndex] = !days[dayIndex];
        }

        return FormatDayMask(days);
    }

    // Validate a 'SMTWTFS' 7-char day mask string.
    public static string? ValidateDayMask(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Length == 0)
        {
            return null;
        }

        if (text.Length != 7)
        {
            return "Day mask must have 7 characters (SMTWTFS).";
        }

        for (var i = 0; i < 7; i++)
        {
            if (text[i] != '-' && text[i] != DayMaskLetters[i])
            {
                return $"Invalid day flag at position {i + 1}; expected \"{DayMaskLetters[i]}\" or \"-\".";
            }
        }

        return null;
    }

    // Parse comma-separated relay indices (e.g. '0,2,5') into sorted unique numbers.
    public static int[] ParseRelayMask(string? value, int maxRelays = Series1812Helper.Series1812MaxRelays)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return [];
        }

        var seen = new SortedSet<int>();
        foreach (var part in trimmed.Split(','))
        {
            var token = part.Trim();
            if (!IntRegex().IsMatch(token))
            {
                continue;
            }

            if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index)
                && index >= 0
                && index < maxRelays)
            {
                seen.Add(index);
            }
        }

        return [.. seen];
    }

    // Format relay indices into ascending comma-separated string ('' for none).
    public static string FormatRelayMask(IEnumerable<int> relays, int maxRelays = Series1812Helper.Series1812MaxRelays)
    {
        var seen = new SortedSet<int>();
        foreach (var index in relays)
        {
            if (index >= 0 && index < maxRelays)
            {
                seen.Add(index);
            }
        }

        return string.Join(',', seen);
    }

    // Toggle a relay index in a relayMask string.
    public static string ToggleRelayMask(string? value, int relay, int maxRelays = Series1812Helper.Series1812MaxRelays)
    {
        var set = new HashSet<int>(ParseRelayMask(value, maxRelays));
        if (!set.Remove(relay))
        {
            set.Add(relay);
        }

        return FormatRelayMask(set, maxRelays);
    }

    // Validate a relayMask string against maxRelays.
    public static string? ValidateRelayMask(string? value, int maxRelays = Series1812Helper.Series1812MaxRelays)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        foreach (var part in trimmed.Split(','))
        {
            var token = part.Trim();
            if (!IntRegex().IsMatch(token)
                || !int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
            {
                return $"Relays must be numbers from 0 to {maxRelays - 1}.";
            }

            if (index < 0 || index >= maxRelays)
            {
                return $"Relay {index} is out of range (0–{maxRelays - 1}).";
            }
        }

        return null;
    }

    // Validate a recurring holiday/flash date string ('MM-DD' or blank).
    public static string? ValidateDate(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        var match = DateRegex().Match(trimmed);
        if (!match.Success)
        {
            return "Use MM-DD format (for example, 07-04).";
        }

        var month = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var day = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        if (month < 1 || month > 12)
        {
            return "Month must be between 01 and 12.";
        }

        var maxDay = DaysInMonth[month - 1];
        if (day < 1 || day > maxDay)
        {
            return $"Day must be between 01 and {maxDay} for month {match.Groups[1].Value}.";
        }

        return null;
    }

    // Validate a 24-hour 'HH:MM' time string (or blank).
    public static string? ValidateTime(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        var match = TimeRegex().Match(trimmed);
        if (!match.Success)
        {
            return "Use HH:MM format (00:00–23:59).";
        }

        var hour = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var minute = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        if (hour > 23 || minute > 59)
        {
            return "Time must be between 00:00 and 23:59.";
        }

        return null;
    }

    // Validate a 'M/D' month/day string (or blank).
    public static string? ValidateMonthDay(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        var match = MonthDayRegex().Match(trimmed);
        if (!match.Success)
        {
            return "Use M/D format (for example, 7/4).";
        }

        var month = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var day = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        if (month < 1 || month > 12 || day < 1 || day > 31)
        {
            return "Month must be 1–12 and day must be 1–31.";
        }

        return null;
    }

    // Validate a binary bitMask string of '0'/'1' characters (or blank).
    public static string? ValidateBitMask(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Length == 0)
        {
            return null;
        }

        return BitMaskRegex().IsMatch(text) ? null : "Use only 0 and 1 characters.";
    }

    // Validate a comma-separated list of floor numbers in 1..64 (or blank).
    public static string? ValidateFloorMask(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        foreach (var part in trimmed.Split(','))
        {
            var token = part.Trim();
            if (token.Length == 0)
            {
                continue;
            }

            if (!IntRegex().IsMatch(token)
                || !int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var floor))
            {
                return "Floors must be numbers from 1 to 64.";
            }

            if (floor < 1 || floor > 64)
            {
                return $"Floor {floor} is out of range (1–64).";
            }
        }

        return null;
    }

    // Maximum allowed device number for a given 1812 device type.
    public static long DeviceNumberMax(string? devType) =>
        string.Equals(devType, "card", StringComparison.OrdinalIgnoreCase)
        || string.Equals(devType, "transmitter", StringComparison.OrdinalIgnoreCase)
            ? 65_535L
            : 16_777_214L;

    // Parse '<devType>:<deviceNumber>' (or '') into structured fields.
    public static (string DevType, string DeviceNumber) ParseDevice(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return (string.Empty, string.Empty);
        }

        var colon = trimmed.IndexOf(':');
        if (colon <= 0)
        {
            return (string.Empty, trimmed);
        }

        var rawType = trimmed[..colon].Trim();
        var number = trimmed[(colon + 1)..].Trim();
        return ValidDevTypes.Contains(rawType)
            ? (rawType, number)
            : (string.Empty, number);
    }

    // Format a device type and number into '<devType>:<deviceNumber>' (or '' when blank).
    public static string FormatDevice(string? devType, string? deviceNumber)
    {
        var type = (devType ?? string.Empty).Trim();
        var number = (deviceNumber ?? string.Empty).Trim();
        if (type.Length == 0 && number.Length == 0)
        {
            return string.Empty;
        }

        return $"{type}:{number}";
    }

    // Validate a '<devType>:<deviceNumber>' string (or '').
    public static string? ValidateDevice(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        var colon = trimmed.IndexOf(':');
        if (colon <= 0)
        {
            return "Choose a device type and enter a device number.";
        }

        var rawType = trimmed[..colon].Trim();
        var number = trimmed[(colon + 1)..].Trim();
        if (!ValidDevTypes.Contains(rawType))
        {
            return $"Unknown device type \"{rawType}\".";
        }

        if (!DigitsRegex().IsMatch(number)
            || !long.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
        {
            return "Device number must be a whole number.";
        }

        var max = DeviceNumberMax(rawType);
        if (parsed < 0 || parsed > max)
        {
            return $"Device number must be between 0 and {max} for {rawType.Replace('_', ' ')}.";
        }

        return null;
    }

    // Validate any schema-driven GateSettingRowDto value according to its kind and bounds.
    public static string? ValidateSettingValue(
        GateSettingRowDto? setting,
        string? value,
        int maxRelays = Series1812Helper.Series1812MaxRelays)
    {
        if (setting is null || !setting.Editable)
        {
            return null;
        }

        var text = value ?? string.Empty;
        if (setting.Secret && IsMaskedSecret(text))
        {
            return null;
        }

        // Unedited raw board bytes stay valid so unrelated saves are not blocked.
        if (string.Equals(text, setting.Value, StringComparison.Ordinal)
            && text.StartsWith("? (", StringComparison.Ordinal))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(setting.Kind))
        {
            return null;
        }

        switch (setting.Kind.Trim().ToLowerInvariant())
        {
            case "text":
                if (setting.MaxLength is int maxLength && text.Length > maxLength)
                {
                    return $"Must be at most {maxLength} characters.";
                }

                return null;

            case "number":
                var trimmed = text.Trim();
                if (trimmed.Length == 0)
                {
                    return null;
                }

                if (!IntRegex().IsMatch(trimmed)
                    || !int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num))
                {
                    return "Enter a whole number.";
                }

                if (string.Equals(text, setting.Value, StringComparison.Ordinal))
                {
                    return null;
                }

                if (setting.Min is int min && num < min)
                {
                    return $"Must be at least {min}.";
                }

                if (setting.Max is int max && num > max)
                {
                    return $"Must be at most {max}.";
                }

                return null;

            case "bool":
                var lower = text.Trim().ToLowerInvariant();
                return lower is "yes" or "no" ? null : "Must be Yes or No.";

            case "enum":
                if (setting.Options is null || setting.Options.Count == 0)
                {
                    return null;
                }

                return setting.Options.Any(option => string.Equals(option.Value, text, StringComparison.Ordinal))
                    ? null
                    : "Choose one of the listed options.";

            case "timerange":
                return ValidateTimeRange(text);

            case "time":
                return ValidateTime(text);

            case "daymask":
                return ValidateDayMask(text);

            case "relaymask":
                return ValidateRelayMask(text, maxRelays);

            case "date":
                return ValidateDate(text);

            case "monthday":
                return ValidateMonthDay(text);

            case "bitmask":
                return ValidateBitMask(text);

            case "floormask":
                return ValidateFloorMask(text);

            case "device":
                return ValidateDevice(text);

            default:
                return null;
        }
    }
}
