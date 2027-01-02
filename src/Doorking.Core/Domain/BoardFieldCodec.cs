using System.Globalization;

namespace Doorking.Core.Domain;

/// <summary>
/// Pure parsing and formatting codecs for DoorKing board settings string representations
/// (hold times, weekday bitmasks, relay bitmasks/lists, hold-open row masks, holiday month/day, and APB re-sync slots).
/// </summary>
public static class BoardFieldCodec
{
    public const int DayCount = 7;
    public const int RelayCount = 19;
    public const int MaxApbRelays = 10;
    public const int HoldOpenRowCount = 8;
    public const int ResyncSlotCount = 5;

    /// <summary>
    /// Parses a 24-hour hold time (<c>"HH:MM"</c> or <c>"H:MM"</c>) into a <see cref="TimeSpan"/>,
    /// returning <see langword="null"/> when blank or invalid.
    /// </summary>
    public static TimeSpan? ParseHoldTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        var colon = trimmed.IndexOf(':');
        if (colon <= 0 || colon != trimmed.LastIndexOf(':'))
        {
            return null;
        }

        var hourPart = trimmed[..colon];
        var minutePart = trimmed[(colon + 1)..];
        if (hourPart.Length is < 1 or > 2 || minutePart.Length != 2)
        {
            return null;
        }

        if (!int.TryParse(hourPart, NumberStyles.None, CultureInfo.InvariantCulture, out var hour)
            || !int.TryParse(minutePart, NumberStyles.None, CultureInfo.InvariantCulture, out var minute))
        {
            return null;
        }

        if (hour is < 0 or > 23 || minute is < 0 or > 59)
        {
            return null;
        }

        return new TimeSpan(hour, minute, 0);
    }

    /// <summary>
    /// Formats a <see cref="TimeSpan"/> as 24-hour <c>"HH:MM"</c>, or <c>""</c> when <see langword="null"/>
    /// or outside <c>00:00..23:59</c>.
    /// </summary>
    public static string FormatHoldTime(TimeSpan? time)
    {
        if (time is null || time.Value < TimeSpan.Zero || time.Value >= TimeSpan.FromHours(24))
        {
            return string.Empty;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{time.Value.Hours:D2}:{time.Value.Minutes:D2}");
    }

    /// <summary>
    /// Parses a 7-character Sun..Sat day bitmask (<c>'0'</c>/<c>'1'</c>) into a 7-element boolean array.
    /// </summary>
    public static bool[] ParseDayMask(string? value)
    {
        var days = new bool[DayCount];
        if (string.IsNullOrEmpty(value) || IsUnrecognizedMask(value))
        {
            return days;
        }

        var len = Math.Min(DayCount, value.Length);
        for (var i = 0; i < len; i++)
        {
            days[i] = value[i] == '1';
        }

        return days;
    }

    /// <summary>
    /// Formats a Sun..Sat boolean list into a 7-character <c>'0'</c>/<c>'1'</c> bitmask
    /// (including <c>"0000000"</c> when all days are <see langword="false"/>), or <c>""</c>
    /// only when <paramref name="days"/> is <see langword="null"/> or empty (explicit unset).
    /// </summary>
    public static string FormatDayMask(IReadOnlyList<bool>? days)
    {
        if (days is null || days.Count == 0)
        {
            return string.Empty;
        }

        var chars = new char[DayCount];
        for (var i = 0; i < DayCount; i++)
        {
            chars[i] = i < days.Count && days[i] ? '1' : '0';
        }

        return new string(chars);
    }

    /// <summary>True for the API's raw <c>? (hex)</c> form, used for stored bytes it cannot decode.</summary>
    public static bool IsRawValue(string? value) =>
        value is not null && value.StartsWith("? (", StringComparison.Ordinal);

    /// <summary>
    /// True when a stored bitmask is not plain <c>'0'</c>/<c>'1'</c> text, such as the API's raw <c>? (hex)</c> form
    /// for bytes it cannot decode. Its characters must never be read as bit positions.
    /// </summary>
    public static bool IsUnrecognizedMask(string? value) =>
        !string.IsNullOrEmpty(value) && value.AsSpan().ContainsAnyExcept('0', '1');

    /// <summary>
    /// Parses a 19-character relay bitmask (<c>'0'</c>/<c>'1'</c>) into a set of active relay indices (<c>0..18</c>).
    /// Unrecognized masks yield no relays.
    /// </summary>
    public static HashSet<int> ParseRelayMask(string? value)
    {
        var relays = new HashSet<int>();
        if (string.IsNullOrEmpty(value) || IsUnrecognizedMask(value))
        {
            return relays;
        }

        var len = Math.Min(RelayCount, value.Length);
        for (var r = 0; r < len; r++)
        {
            if (value[r] == '1')
            {
                relays.Add(r);
            }
        }

        return relays;
    }

    /// <summary>
    /// Formats relay indices (<c>0..18</c>) into a 19-character <c>'0'</c>/<c>'1'</c> bitmask string.
    /// </summary>
    public static string FormatRelayMask(IEnumerable<int>? relays)
    {
        var chars = new char[RelayCount];
        Array.Fill(chars, '0');

        if (relays is not null)
        {
            foreach (var relay in relays)
            {
                if (relay is >= 0 and < RelayCount)
                {
                    chars[relay] = '1';
                }
            }
        }

        return new string(chars);
    }

    /// <summary>
    /// Clears only the given relay positions in a stored <c>'0'</c>/<c>'1'</c> relay bitmask and keeps every other bit.
    /// Blank or unrecognized (non-binary) values are returned unchanged.
    /// </summary>
    public static string ClearRelayMaskBits(string? value, IEnumerable<int> relays)
    {
        ArgumentNullException.ThrowIfNull(relays);
        if (string.IsNullOrEmpty(value) || IsUnrecognizedMask(value))
        {
            return value ?? string.Empty;
        }

        var chars = value.ToCharArray();
        foreach (var relay in relays)
        {
            if (relay >= 0 && relay < chars.Length)
            {
                chars[relay] = '0';
            }
        }

        return new string(chars);
    }

    /// <summary>Reads the relay number from a <c>relayNElevators</c> key.</summary>
    public static bool TryParseElevatorMaskRelay(string key, out int relay) =>
        TryParseRelayKey(key, "relay", "Elevators", out relay);

    private static bool TryParseRelayKey(string key, string prefix, string suffix, out int relay)
    {
        relay = -1;
        return key.Length > prefix.Length + suffix.Length
            && key.StartsWith(prefix, StringComparison.Ordinal)
            && key.EndsWith(suffix, StringComparison.Ordinal)
            && int.TryParse(
                key.AsSpan(prefix.Length, key.Length - prefix.Length - suffix.Length),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out relay);
    }

    /// <summary>
    /// Puts the saved selection of <paramref name="relays"/> back into an edited relay setting and keeps the rest of
    /// the edit. Returns <paramref name="draft"/> for keys that do not select relays 0-18. Returns
    /// <paramref name="saved"/> when nothing selected is left to replace a raw saved value, or when a restored APB
    /// list would exceed <see cref="MaxApbRelays"/>.
    /// </summary>
    public static string RestoreRelays(string key, string draft, string saved, IReadOnlySet<int> relays)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(relays);

        if (TryParseRelayKey(key, "holdOpenRelay", string.Empty, out var relay) || TryParseElevatorMaskRelay(key, out relay))
        {
            return relays.Contains(relay) ? saved : draft;
        }

        if (key is "apbRelaysIn" or "apbRelaysOut")
        {
            return RestoreRelayList(draft, saved, relays);
        }

        var isRelayMask = key is "relayPostalSwitch" or "relayRotaryDial9"
            || (key.StartsWith("sec", StringComparison.Ordinal) && key.EndsWith("Relays", StringComparison.Ordinal));
        return isRelayMask ? RestoreRelayMask(draft, saved, relays) : draft;
    }

    private static string RestoreRelayMask(string draft, string saved, IReadOnlySet<int> relays)
    {
        if (IsUnrecognizedMask(draft))
        {
            return draft;
        }

        var savedIsRaw = IsUnrecognizedMask(saved);
        var chars = draft.ToCharArray();
        foreach (var relay in relays)
        {
            if (relay >= 0 && relay < chars.Length)
            {
                chars[relay] = !savedIsRaw && relay < saved.Length ? saved[relay] : '0';
            }
        }

        var restored = new string(chars);
        return savedIsRaw
            && !restored.Contains('1', StringComparison.Ordinal)
            && !string.Equals(restored, draft, StringComparison.Ordinal)
                ? saved
                : restored;
    }

    private static string RestoreRelayList(string draft, string saved, IReadOnlySet<int> relays)
    {
        var picked = ParseRelayList(draft);
        var savedRelays = ParseRelayList(saved);
        var changed = false;
        foreach (var relay in relays)
        {
            changed |= savedRelays.Contains(relay) ? picked.Add(relay) : picked.Remove(relay);
        }

        if (!changed)
        {
            return draft;
        }

        return picked.Count > MaxApbRelays || (picked.Count == 0 && IsRawValue(saved))
            ? saved
            : FormatRelayList(picked);
    }

    /// <summary>
    /// Parses a comma-separated list of relay numbers (<c>0..18</c>) into a <see cref="HashSet{T}"/>.
    /// </summary>
    public static HashSet<int> ParseRelayList(string? value)
    {
        var relays = new HashSet<int>();
        if (string.IsNullOrWhiteSpace(value))
        {
            return relays;
        }

        foreach (var rawPart in value.Split(','))
        {
            var part = rawPart.Trim();
            if (int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var relay)
                && relay is >= 0 and < RelayCount)
            {
                relays.Add(relay);
            }
        }

        return relays;
    }

    /// <summary>
    /// Formats relay indices (<c>0..18</c>) as a sorted, deduplicated comma-separated list capped at 10 relays.
    /// </summary>
    public static string FormatRelayList(IEnumerable<int>? relays)
    {
        if (relays is null)
        {
            return string.Empty;
        }

        var sorted = new SortedSet<int>();
        foreach (var relay in relays)
        {
            if (relay is >= 0 and < RelayCount)
            {
                sorted.Add(relay);
            }
        }

        if (sorted.Count == 0)
        {
            return string.Empty;
        }

        return string.Join(
            ',',
            sorted.Take(MaxApbRelays).Select(static r => r.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>
    /// Parses an 8-character hold-open row mask (rows 1–7 + Holiday at index 7) into an 8-element boolean array.
    /// </summary>
    public static bool[] ParseHoldOpenRelayMask(string? value)
    {
        var rows = new bool[HoldOpenRowCount];
        if (string.IsNullOrEmpty(value))
        {
            return rows;
        }

        var len = Math.Min(HoldOpenRowCount, value.Length);
        for (var i = 0; i < len; i++)
        {
            rows[i] = value[i] == '1';
        }

        return rows;
    }

    /// <summary>
    /// Formats an 8-element hold-open row selection (rows 1–7 + Holiday) into an 8-character <c>'0'</c>/<c>'1'</c> string.
    /// </summary>
    public static string FormatHoldOpenRelayMask(IReadOnlyList<bool>? rows)
    {
        var chars = new char[HoldOpenRowCount];
        for (var i = 0; i < HoldOpenRowCount; i++)
        {
            chars[i] = rows is not null && i < rows.Count && rows[i] ? '1' : '0';
        }

        return new string(chars);
    }

    /// <summary>
    /// Parses a holiday <c>"M/D"</c> string into <c>(Month, Day)</c>, returning <see langword="null"/> when blank or invalid.
    /// Accepts leap day (<c>2/29</c>).
    /// </summary>
    public static (int Month, int Day)? ParseMonthDay(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        var slash = trimmed.IndexOf('/');
        if (slash <= 0 || slash != trimmed.LastIndexOf('/'))
        {
            return null;
        }

        var monthPart = trimmed[..slash];
        var dayPart = trimmed[(slash + 1)..];
        if (monthPart.Length is < 1 or > 2 || dayPart.Length is < 1 or > 2)
        {
            return null;
        }

        if (!int.TryParse(monthPart, NumberStyles.None, CultureInfo.InvariantCulture, out var month)
            || !int.TryParse(dayPart, NumberStyles.None, CultureInfo.InvariantCulture, out var day))
        {
            return null;
        }

        if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(2024, month))
        {
            return null;
        }

        return (month, day);
    }

    /// <summary>
    /// Formats a month and day as <c>"M/D"</c>, or <c>""</c> when out of calendar range (leap day <c>2/29</c> is valid).
    /// </summary>
    public static string FormatMonthDay(int month, int day)
    {
        if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(2024, month))
        {
            return string.Empty;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{month}/{day}");
    }

    /// <summary>
    /// Parses an APB re-sync list string into a fixed 5-element array of trimmed device ID strings.
    /// </summary>
    public static string[] ParseResyncSlots(string? value)
    {
        var slots = new string[ResyncSlotCount];
        Array.Fill(slots, string.Empty);

        if (string.IsNullOrWhiteSpace(value))
        {
            return slots;
        }

        var parts = value.Split(',');
        var count = Math.Min(ResyncSlotCount, parts.Length);
        for (var i = 0; i < count; i++)
        {
            slots[i] = parts[i].Trim();
        }

        return slots;
    }

    /// <summary>
    /// Formats up to 5 APB re-sync device ID slots into a 5-slot comma-separated string,
    /// or <c>""</c> when all slots are blank.
    /// </summary>
    public static string FormatResyncSlots(IReadOnlyList<string>? slots)
    {
        if (slots is null || slots.Count == 0)
        {
            return string.Empty;
        }

        var normalized = new string[ResyncSlotCount];
        var anyNonEmpty = false;
        for (var i = 0; i < ResyncSlotCount; i++)
        {
            var entry = i < slots.Count && slots[i] is not null ? slots[i].Trim() : string.Empty;
            normalized[i] = entry;
            if (entry.Length > 0)
            {
                anyNonEmpty = true;
            }
        }

        return anyNonEmpty ? string.Join(',', normalized) : string.Empty;
    }

    private static readonly int[] EntryCodeRelays = [0, 1, 2];

    private static bool IsFourDigitCode(string value) =>
        value.Length == 4
        && char.IsAsciiDigit(value[0])
        && char.IsAsciiDigit(value[1])
        && char.IsAsciiDigit(value[2])
        && char.IsAsciiDigit(value[3]);

    // Decision 3B: parses relays 0, 1, 2 as overlap peers even when hidden; emits errors only for visible touched relays.
    public static IReadOnlyDictionary<int, string> ValidateRelayEntryCodeRanges(
        IReadOnlyDictionary<string, string> effectiveValues,
        IReadOnlySet<int> touchedRelays,
        IReadOnlySet<int>? visibleRelays = null)
    {
        ArgumentNullException.ThrowIfNull(effectiveValues);
        ArgumentNullException.ThrowIfNull(touchedRelays);

        var parsed = new (int Relay, string From, string To, int FromNum, int ToNum, bool Valid)[EntryCodeRelays.Length];
        for (var i = 0; i < EntryCodeRelays.Length; i++)
        {
            var relay = EntryCodeRelays[i];
            var from = (effectiveValues.TryGetValue($"relay{relay}EntryCodeRangeFrom", out var rawFrom) ? rawFrom : string.Empty).Trim();
            var to = (effectiveValues.TryGetValue($"relay{relay}EntryCodeRangeTo", out var rawTo) ? rawTo : string.Empty).Trim();
            var isFromValid = IsFourDigitCode(from);
            var isToValid = IsFourDigitCode(to);
            var fromNum = isFromValid ? int.Parse(from, CultureInfo.InvariantCulture) : 0;
            var toNum = isToValid ? int.Parse(to, CultureInfo.InvariantCulture) : 0;
            parsed[i] = (relay, from, to, fromNum, toNum, isFromValid && isToValid && fromNum <= toNum);
        }

        var errors = new Dictionary<int, string>();
        for (var i = 0; i < parsed.Length; i++)
        {
            var range = parsed[i];
            if (!touchedRelays.Contains(range.Relay)
                || (visibleRelays is not null && !visibleRelays.Contains(range.Relay)))
            {
                continue;
            }

            if (range.From.Length == 0 && range.To.Length == 0)
            {
                continue;
            }

            var name = $"Relay {range.Relay} entry code range";
            if (!IsFourDigitCode(range.From) || !IsFourDigitCode(range.To))
            {
                errors[range.Relay] = $"{name}: set both from and to, or clear both";
                continue;
            }

            if (range.FromNum > range.ToNum)
            {
                errors[range.Relay] = $"{name}: from ({range.From}) is after to ({range.To})";
                continue;
            }

            for (var j = 0; j < parsed.Length; j++)
            {
                if (i == j)
                {
                    continue;
                }

                var other = parsed[j];
                if (other.Valid && range.FromNum <= other.ToNum && other.FromNum <= range.ToNum)
                {
                    errors[range.Relay] = $"{name} {range.From}-{range.To} overlaps relay {other.Relay}'s range {other.From}-{other.To}";
                    break;
                }
            }
        }

        return errors;
    }
}
