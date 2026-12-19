using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Doorking.Core.Domain;
using Doorking.Core.Models;

namespace Doorking.Core.ViewModels;

// Pure DoorKing 1812 directory slot, validation, and access-code helpers mirroring web-ui/src/panes/resident1812.ts.
public static partial class Series1812ResidentHelper
{
    public const int DirSlots = 50;
    public const int SlotCount = 100;
    public const int PhoneMinDirCode = 24;
    public const int PhoneMinSlot = PhoneMinDirCode - 1;
    public const int PhoneMaxLength = 20;
    public const int NameMaxLength = 15;
    public const int DefaultEntryCodeDigits = 5;

    public static readonly IReadOnlyList<string> DevTypes = ["card", "transmitter", "access_code", "other"];
    public static readonly IReadOnlyList<string> RelayModes = ["momentary", "hold"];

    private static readonly HashSet<string> WeakFiveDigitCodes = new(StringComparer.Ordinal)
    {
        "00001", "10000", "20000", "12340", "54321",
        "13579", "24680", "02468", "97531", "12121", "01010",
    };

    [GeneratedRegex(@"^dev-(\d{1,3})$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DevSlotRegex();

    [GeneratedRegex(@"^(\d{1,2})$", RegexOptions.CultureInvariant)]
    private static partial Regex DirSlotRegex();

    [GeneratedRegex(@"^[0-9*#,\-()]*$", RegexOptions.CultureInvariant)]
    private static partial Regex PhoneRegex();

    [GeneratedRegex(@"^\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex DigitsOnlyRegex();

    [GeneratedRegex(@"\D+", RegexOptions.CultureInvariant)]
    private static partial Regex NonDigitsRegex();

    // Formats a canonical 1812 slot key ('01'..'50' for 0..49, 'dev-51'..'dev-100' for 50..99).
    public static string FormatSlotKey(int slotIndex)
    {
        if (slotIndex < 0 || slotIndex >= SlotCount)
        {
            throw new ArgumentOutOfRangeException(nameof(slotIndex), slotIndex, "1812 slot index must be 0..99.");
        }

        return slotIndex < DirSlots
            ? (slotIndex + 1).ToString("D2", CultureInfo.InvariantCulture)
            : $"dev-{slotIndex + 1}";
    }

    // Parses a 1812 slot key ('01'..'50', '1'..'50', 'dev-51'..'dev-100') to 0..99, or null when invalid.
    public static int? ParseSlotKey(string? raw)
    {
        var text = (raw ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return null;
        }

        var devMatch = DevSlotRegex().Match(text);
        if (devMatch.Success)
        {
            var number = int.Parse(devMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            return number is >= DirSlots + 1 and <= SlotCount ? number - 1 : null;
        }

        var dirMatch = DirSlotRegex().Match(text);
        if (dirMatch.Success)
        {
            var number = int.Parse(dirMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            return number is >= 1 and <= DirSlots ? number - 1 : null;
        }

        return null;
    }

    // True when a slot key refers to a device-only slot (dev-51..dev-100).
    public static bool IsDeviceOnlySlot(string? slotKey) =>
        ParseSlotKey(slotKey) is int slot && slot >= DirSlots;

    // True when a populated 1812 resident slot's raw DirCode byte does not match slotIndex + 1.
    public static bool HasDirCodeAnomaly(ResidentRowDto? row) =>
        row is not null
        && row.DeviceOnly != true
        && row.SlotIndex is int slotIndex
        && row.DirCodeByte is int dirCodeByte
        && dirCodeByte != slotIndex + 1;

    // True when a slot key allows a phone number (DirCode 24..50 only).
    public static bool PhoneAllowedForSlot(string? slotKey) =>
        ParseSlotKey(slotKey) is int slot && slot >= PhoneMinSlot && slot < DirSlots;

    // Human-readable label for a 1812 device type.
    public static string FormatDevTypeLabel(string? devType) => devType?.Trim().ToLowerInvariant() switch
    {
        "card" => "Card",
        "transmitter" => "Transmitter",
        "access_code" => "Access code",
        "other" => "Other",
        _ => "None",
    };

    // Maximum numeric device number allowed for the given devType.
    public static int DeviceNumberMax(string? devType) =>
        (int)SettingValue1812.DeviceNumberMax(devType);

    // Validates a 1812 resident/device name (max 15 chars; required for directory slots).
    public static string? ValidateName(string? name, bool deviceOnly)
    {
        var value = name ?? string.Empty;
        if (value.Length > NameMaxLength)
        {
            return $"Name must be at most {NameMaxLength} characters.";
        }

        if (!deviceOnly && string.IsNullOrWhiteSpace(value))
        {
            return "A name is required.";
        }

        return null;
    }

    // Validates a 1812 phone number against the DirCode 24..50 rule, max length 20, and allowed chars.
    public static string? ValidatePhone(string? phone, string? slotKey)
    {
        var trimmed = (phone ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        var slot = ParseSlotKey(slotKey);
        if (slot is null)
        {
            return $"Invalid 1812 directory code \"{slotKey}\". Use 01..50 or dev-51..dev-100.";
        }

        if (slot >= DirSlots)
        {
            return $"Device-only slot {FormatSlotKey(slot.Value)} cannot store a phone number.";
        }

        if (slot < PhoneMinSlot)
        {
            return $"Phone numbers are only supported on directory codes {PhoneMinDirCode}..{DirSlots} (slot {FormatSlotKey(slot.Value)} cannot have a phone number).";
        }

        if (trimmed.Length > PhoneMaxLength)
        {
            return $"Phone number must be at most {PhoneMaxLength} characters.";
        }

        return PhoneRegex().IsMatch(trimmed)
            ? null
            : "Phone number may only contain digits and * # , - ( ).";
    }

    // Validates a 1812 device number string against its devType range.
    public static string? ValidateDeviceNumber(string? devType, string? raw)
    {
        var type = (devType ?? string.Empty).Trim();
        var trimmed = (raw ?? string.Empty).Trim();
        if (type.Length == 0 || trimmed.Length == 0)
        {
            return null;
        }

        if (!DigitsOnlyRegex().IsMatch(trimmed))
        {
            return $"Device number \"{trimmed}\" must be digits only.";
        }

        if (!long.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        {
            return $"Device number for {type} is out of range.";
        }

        var max = DeviceNumberMax(type);
        return value >= 0 && value <= max
            ? null
            : $"Device number for {type} must be 0..{max} (got {trimmed}).";
    }

    // Formats a valid 1812 device number (access_code/other zero-padded to entryCodeDigits).
    public static string FormatDeviceNumber(string? devType, string? raw, int entryCodeDigits = DefaultEntryCodeDigits)
    {
        var type = (devType ?? string.Empty).Trim();
        var trimmed = (raw ?? string.Empty).Trim();
        if (type.Length == 0 || trimmed.Length == 0 || !DigitsOnlyRegex().IsMatch(trimmed))
        {
            return trimmed;
        }

        if (string.Equals(type, "access_code", StringComparison.OrdinalIgnoreCase)
            || string.Equals(type, "other", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed.PadLeft(Math.Max(1, entryCodeDigits), '0');
        }

        return long.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var numeric)
            ? numeric.ToString(CultureInfo.InvariantCulture)
            : trimmed;
    }

    // Validates 1812 T0..T6 mutual exclusion (T0 excludes T1..T6; T1/T2 excludes T3..T6).
    public static string? ValidateTimeZones(IReadOnlyCollection<int>? timeZones)
    {
        if (timeZones is null || timeZones.Count == 0)
        {
            return null;
        }

        var seen = new HashSet<int>();
        foreach (var tz in timeZones)
        {
            if (tz is < 0 or > 6)
            {
                return $"Time zone index must be 0..6 (got {tz}).";
            }

            if (!seen.Add(tz))
            {
                return $"Duplicate time zone index T{tz}.";
            }
        }

        if (seen.Contains(0) && seen.Count > 1)
        {
            return "T0 cannot be combined with T1..T6.";
        }

        var hasT12 = seen.Contains(1) || seen.Contains(2);
        var hasT36 = seen.Contains(3) || seen.Contains(4) || seen.Contains(5) || seen.Contains(6);
        return hasT12 && hasT36 ? "T1/T2 cannot be combined with T3..T6." : null;
    }

    // Toggles a T0..T6 index while clearing mutually exclusive zones.
    public static IReadOnlyList<int> ToggleTimeZone(IReadOnlyList<int>? current, int tz)
    {
        var list = current is null ? new List<int>() : new List<int>(current);
        if (list.Contains(tz))
        {
            list.Remove(tz);
            list.Sort();
            return list;
        }

        if (tz == 0)
        {
            return [0];
        }

        if (tz is 1 or 2)
        {
            list.RemoveAll(item => item is not (1 or 2));
            list.Add(tz);
            list.Sort();
            return list;
        }

        list.RemoveAll(item => item is < 3 or > 6);
        list.Add(tz);
        list.Sort();
        return list;
    }

    // Returns vacant 1812 slot keys across 01..50 and dev-51..dev-100 based on existing rows.
    public static IReadOnlyList<string> ComputeEmptySlotKeys(IReadOnlyList<ResidentRowDto>? rows)
    {
        var occupied = new HashSet<int>();
        if (rows is not null)
        {
            foreach (var row in rows)
            {
                var hasContent = !string.IsNullOrWhiteSpace(row.Name)
                    || !string.IsNullOrWhiteSpace(row.Phone)
                    || !string.IsNullOrWhiteSpace(row.EntryCode)
                    || !string.IsNullOrWhiteSpace(row.DevType)
                    || !string.IsNullOrWhiteSpace(row.DeviceNumber)
                    || (row.Cards is { Count: > 0 });
                if (!hasContent)
                {
                    continue;
                }

                var slot = row.SlotIndex is >= 0 and < SlotCount
                    ? row.SlotIndex
                    : ParseSlotKey(row.DirectoryCode);
                if (slot is int idx)
                {
                    occupied.Add(idx);
                }
            }
        }

        var empty = new List<string>(SlotCount - occupied.Count);
        for (var i = 0; i < SlotCount; i++)
        {
            if (!occupied.Contains(i))
            {
                empty.Add(FormatSlotKey(i));
            }
        }

        return empty;
    }

    // True when a generated access code of the given length is weak or predictable.
    public static bool IsWeakEntryCode(string? code, int digits = DefaultEntryCodeDigits)
    {
        if (string.IsNullOrEmpty(code) || code.Length != digits || !DigitsOnlyRegex().IsMatch(code))
        {
            return true;
        }

        if (digits == 5 && WeakFiveDigitCodes.Contains(code))
        {
            return true;
        }

        if (code.Distinct().Count() == 1)
        {
            return true;
        }

        var reversed = new string(code.Reverse().ToArray());
        if (string.Equals(code, reversed, StringComparison.Ordinal))
        {
            return true;
        }

        if (digits >= 4)
        {
            for (var i = 0; i <= code.Length - 4; i++)
            {
                if (code[i] == code[i + 1] && code[i + 1] == code[i + 2] && code[i + 2] == code[i + 3])
                {
                    return true;
                }
            }
        }

        var ascending = true;
        var descending = true;
        for (var i = 1; i < code.Length; i++)
        {
            if (code[i] != code[i - 1] + 1)
            {
                ascending = false;
            }

            if (code[i] != code[i - 1] - 1)
            {
                descending = false;
            }
        }

        return ascending || descending;
    }

    // Generates a random non-colliding access code of the requested digit count (default 5 for 1812).
    public static string GenerateEntryCode(IEnumerable<string> usedCodes, int digits = DefaultEntryCodeDigits)
    {
        ArgumentNullException.ThrowIfNull(usedCodes);
        var width = Math.Max(1, digits);
        var space = (int)Math.Pow(10, width);
        var format = $"D{width}";

        var taken = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in usedCodes)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var clean = NonDigitsRegex().Replace(raw, string.Empty);
            if (clean.Length > 0)
            {
                taken.Add(clean.PadLeft(width, '0'));
            }
        }

        for (var attempt = 0; attempt < 500; attempt++)
        {
            var candidate = RandomNumberGenerator.GetInt32(0, space).ToString(format, CultureInfo.InvariantCulture);
            if (!taken.Contains(candidate) && !IsWeakEntryCode(candidate, width))
            {
                return candidate;
            }
        }

        for (var n = 0; n < space; n++)
        {
            var candidate = n.ToString(format, CultureInfo.InvariantCulture);
            if (!taken.Contains(candidate) && !IsWeakEntryCode(candidate, width))
            {
                return candidate;
            }
        }

        for (var n = 0; n < space; n++)
        {
            var candidate = n.ToString(format, CultureInfo.InvariantCulture);
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException($"No unused {width}-digit entry codes remain.");
    }
}
