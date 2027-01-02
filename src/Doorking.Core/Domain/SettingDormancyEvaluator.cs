using System.Globalization;
using System.Text.RegularExpressions;
using Doorking.Core.Models;

namespace Doorking.Core.Domain;

/// <summary>Pure input context for evaluating board setting dormancy (<c>protocol/src/dormancy.ts</c> parity).</summary>
public sealed record SettingDormancyContext(
    string SystemFamily,
    IReadOnlyDictionary<string, string> Settings,
    GateCapabilities Capabilities,
    GateTrackerDto? Tracker = null,
    bool? PortalAntiPassBackEnabled = null);

/// <summary>
/// Pure C# port of <c>@rouing/doorking-protocol</c> <c>dormancy.ts</c> (<c>contractVersion</c> 1.7.0).
/// Precedence: field-level capability -&gt; parent switch -&gt; per-relay availability (Relay 0 before Tracker).
/// Secret keys always return <see langword="null"/>; <see cref="SettingDormancyDto.StoredValue"/> is set ONLY for
/// <c>relay1Time</c> and <c>relay2Time</c>.
/// </summary>
public static partial class SettingDormancyEvaluator
{
    public const string RawZeroApb = "? (0x0)";
    public const string RawZeroHoliday = "? (0000)";

    private static readonly HashSet<string> SecretKeys = new(StringComparer.Ordinal)
    {
        "masterCode",
        "password",
        "dslPassword",
    };

    private static readonly HashSet<string> Relay0OnlyKeys = new(StringComparer.Ordinal)
    {
        "relay0Time",
        "relay0ToneMomentary",
        "relay0ToneHold",
        "relay0ToneRelease",
        "relay0ToneHold1Hr",
        "relay0EntryCodeRangeFrom",
        "relay0EntryCodeRangeTo",
    };

    private static readonly HashSet<string> ApbKeys = new(StringComparer.Ordinal)
    {
        "apbMode",
        "apbRelaysIn",
        "apbRelaysOut",
        "apbCounterEvery",
        "apbCounterReset",
        "apbResyncAll",
        "apbResyncList",
        "apbScheduleEnabled",
        "apbScheduleDays",
        "apbScheduleTime",
    };

    private static readonly HashSet<string> Email1812Keys = new(StringComparer.Ordinal)
    {
        "emailName",
        "emailOtherInfo",
        "emailAddress",
        "emailSmtp",
        "emailDns1",
        "emailSmtpPort",
        "emailGmtOffset",
        "emailAuthEnabled",
        "dslUserId",
    };

    private static readonly HashSet<string> CallForwardAllKeys = new(StringComparer.Ordinal)
    {
        "callForwardName",
        "callForwardNumber",
        "callForwardTime",
        "callForwardDays",
        "callForwardHoliday",
    };

    private static readonly HashSet<string> CallForwardScheduleKeys = new(StringComparer.Ordinal)
    {
        "callForwardTime",
        "callForwardDays",
        "callForwardHoliday",
    };

    private static readonly HashSet<string> DndChildKeys = new(StringComparer.Ordinal)
    {
        "dndTime",
        "dndDays",
        "dndHoliday",
    };

    [GeneratedRegex(@"^facilityCode([1-9]|10)$", RegexOptions.CultureInvariant)]
    private static partial Regex FacilityCodeRegex();

    [GeneratedRegex(@"^holiday([1-9]|[12]\d|3[0-2])$", RegexOptions.CultureInvariant)]
    private static partial Regex HolidayS30Regex();

    [GeneratedRegex(@"^holdOpen([1-7]|Hol)(Begin|End|Days)$", RegexOptions.CultureInvariant)]
    private static partial Regex HoldOpenRowRegex();

    [GeneratedRegex(@"^holdOpenRelay([0-9]|1[0-8])$", RegexOptions.CultureInvariant)]
    private static partial Regex HoldOpenRelayRegex();

    [GeneratedRegex(@"^elevator([1-8])(Time|Elevators)$", RegexOptions.CultureInvariant)]
    private static partial Regex ElevatorRefRegex();

    [GeneratedRegex(@"^relay([0-9]|1[0-8])Elevators$", RegexOptions.CultureInvariant)]
    private static partial Regex RelayElevatorsRegex();

    [GeneratedRegex(@"^sec([2-9]|[12]\d|30)tz([1-4])(Begin|End|Days|Relays|Floors)$", RegexOptions.CultureInvariant)]
    private static partial Regex SecurityRowRegex();

    [GeneratedRegex(@"^timeZone([1-4])(Time|Days|Holiday|Relays)$", RegexOptions.CultureInvariant)]
    private static partial Regex Tz1812ChildRegex();

    [GeneratedRegex(@"^holdOpen([1-4])(Time|Days|Holiday|Relays)$", RegexOptions.CultureInvariant)]
    private static partial Regex HoldOpen1812ChildRegex();

    [GeneratedRegex(@"^notifyTx([0-2][0-9a-f]|3[0-4])$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex NotifyTx1812Regex();

    [GeneratedRegex(@"^devNotify([1-9]|1\d|20)$", RegexOptions.CultureInvariant)]
    private static partial Regex DevNotify1812Regex();

    [GeneratedRegex(@"^0+$", RegexOptions.CultureInvariant)]
    private static partial Regex AllZerosRegex();

    [GeneratedRegex(@"^[01]+$", RegexOptions.CultureInvariant)]
    private static partial Regex BinaryMaskRegex();

    [GeneratedRegex(@"^\d{1,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex ShortRelayNumberRegex();

    /// <summary>Evaluates dormancy for <paramref name="key"/> in <paramref name="ctx"/>, or <see langword="null"/> when active.</summary>
    public static SettingDormancyDto? Evaluate(string key, SettingDormancyContext ctx)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(ctx);

        if (SecretKeys.Contains(key))
        {
            return null;
        }

        return string.Equals(ctx.SystemFamily, SystemFamilies.Series1812, StringComparison.Ordinal)
            ? EvaluateSeries1812(key, ctx)
            : EvaluateSeries30Or4e(key, ctx);
    }

    /// <summary>Non-allocating check whether any note in <paramref name="notes"/> has a non-blank message.</summary>
    public static bool HasAnyNoteMessage(IEnumerable<DormantNoteDto>? notes)
    {
        if (notes is null)
        {
            return false;
        }

        foreach (var note in notes)
        {
            if (note is not null && !string.IsNullOrWhiteSpace(note.Message))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Returns notes matching the exact API <paramref name="scope"/> (e.g. <c>"tracker"</c>, <c>"gateConfig"</c>, <c>"portal"</c>).</summary>
    public static List<DormantNoteDto> FilterNotesByScope(IEnumerable<DormantNoteDto>? notes, string scope)
    {
        if (notes is null || string.IsNullOrWhiteSpace(scope))
        {
            return [];
        }

        var result = new List<DormantNoteDto>();
        foreach (var note in notes)
        {
            if (note is not null && string.Equals(note.Scope, scope, StringComparison.Ordinal))
            {
                result.Add(note);
            }
        }

        return result;
    }

    /// <summary>
    /// Aggregates concise, deduplicated <see cref="DormantNoteDto"/> notes for all dormant non-empty stored settings in <paramref name="ctx"/>.
    /// Exact C# port of <c>collectSettingDormancyNotes</c> in <c>protocol/src/dormancy.ts</c>.
    /// Never includes secret values or entry-code range values.
    /// </summary>
    public static List<DormantNoteDto> CollectNotes(SettingDormancyContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var buckets = new Dictionary<string, NoteBucket>(StringComparer.Ordinal);
        var bucketOrder = new List<NoteBucket>();

        foreach (var key in ctx.Settings.Keys)
        {
            var dormant = Evaluate(key, ctx);
            if (dormant is null)
            {
                continue;
            }

            if (string.Equals(dormant.Code, "TRACKER_LOCKED", StringComparison.Ordinal)
                && dormant.StoredValue is null)
            {
                continue;
            }

            var (groupKey, label) = NoteGroupFor(key, dormant, ctx);
            var bucketId = $"{groupKey}:{dormant.Code}";
            if (!buckets.TryGetValue(bucketId, out var bucket))
            {
                bucket = new NoteBucket(groupKey, label, dormant.Code, dormant.Reason, dormant.StoredValue);
                buckets[bucketId] = bucket;
                bucketOrder.Add(bucket);
            }

            bucket.Keys.Add(key);
            bucket.Rows.Add(dormant.ControlledBy);
            if (dormant.DormantRelays is not null)
            {
                foreach (var relay in dormant.DormantRelays)
                {
                    bucket.Relays.Add(relay);
                }
            }
        }

        var notes = new List<DormantNoteDto>(bucketOrder.Count);
        foreach (var bucket in bucketOrder)
        {
            notes.Add(new DormantNoteDto
            {
                Scope = "setting",
                Code = bucket.Code,
                Key = bucket.GroupKey,
                Label = bucket.Label,
                Message = BuildBucketMessage(bucket),
                Keys = bucket.Keys,
            });
        }

        return notes;
    }

    private sealed class NoteBucket(
        string groupKey,
        string label,
        string code,
        string sampleReason,
        string? storedValue)
    {
        public string GroupKey { get; } = groupKey;
        public string Label { get; } = label;
        public string Code { get; } = code;
        public List<string> Keys { get; } = [];
        public SortedSet<int> Relays { get; } = [];
        public HashSet<string> Rows { get; } = new(StringComparer.Ordinal);
        public string SampleReason { get; } = sampleReason;
        public string? StoredValue { get; } = storedValue;
    }

    private static (string GroupKey, string Label) NoteGroupFor(
        string key,
        SettingDormancyDto dormant,
        SettingDormancyContext ctx)
    {
        if (string.Equals(ctx.SystemFamily, SystemFamilies.Series1812, StringComparison.Ordinal))
        {
            var tzMatch = Tz1812ChildRegex().Match(key);
            if (tzMatch.Success)
            {
                var n = tzMatch.Groups[1].Value;
                return ($"timeZone{n}", $"Time Zone {n}");
            }

            var hoMatch = HoldOpen1812ChildRegex().Match(key);
            if (hoMatch.Success)
            {
                var n = hoMatch.Groups[1].Value;
                return ($"holdOpen{n}", $"Hold Open {n}");
            }

            if (CallForwardAllKeys.Contains(key))
            {
                return string.Equals(GetSetting(ctx, "callForwardMode"), "1", StringComparison.Ordinal)
                    ? ("callForwardSchedule", "Call Forward Schedule")
                    : ("callForward", "Call Forward");
            }

            if (DndChildKeys.Contains(key))
            {
                return ("dnd", "Do Not Disturb");
            }

            if (key == "dslUserId" && string.Equals(dormant.ControlledBy, "emailAuthEnabled", StringComparison.Ordinal))
            {
                return ("emailAuth", "SMTP Authentication");
            }

            return ("boardEmail", "Board Email");
        }

        if (key == "relay1Time")
        {
            return ("relay1Time", "Relay 1 Strike Time");
        }

        if (key == "relay2Time")
        {
            return ("relay2Time", "Relay 2 Strike Time");
        }

        if (key == "outsideLineDigit")
        {
            return ("outsideLineDigit", "Outside Line Digit");
        }

        if (key == "relayPostalSwitch")
        {
            return ("relayPostalSwitch", "Postal Switch Relays");
        }

        if (key == "relayRotaryDial9")
        {
            return ("relayRotaryDial9", "Rotary Dial 9 Relays");
        }

        if (string.Equals(dormant.ControlledBy, "supportsRelay0", StringComparison.Ordinal)
            && (Relay0OnlyKeys.Contains(key) || key is "holdOpenRelay0" or "relay0Elevators"))
        {
            return ("relay0", "Relay 0");
        }

        if (FacilityCodeRegex().IsMatch(key))
        {
            return ("facilityCodes", "Facility Codes");
        }

        if (HolidayS30Regex().IsMatch(key))
        {
            return string.Equals(dormant.Code, "RAW_UNRECOGNIZED", StringComparison.Ordinal)
                ? ("holidaysRaw", "Holidays")
                : ("holidays", "Holidays");
        }

        if (ApbKeys.Contains(key))
        {
            if (key == "apbMode" && string.Equals(dormant.Code, "RAW_UNRECOGNIZED", StringComparison.Ordinal))
            {
                return ("apbMode", "Anti-Pass Back Mode");
            }

            if (string.Equals(dormant.ControlledBy, "apbCounterEvery", StringComparison.Ordinal))
            {
                return ("apbCounterReset", "APB Facility Counter");
            }

            if (string.Equals(dormant.ControlledBy, "apbScheduleEnabled", StringComparison.Ordinal))
            {
                return ("apbSchedule", "APB Scheduled Re-Sync");
            }

            if (key is "apbRelaysIn" or "apbRelaysOut" && dormant.DormantRelays is not null)
            {
                return ("apbRelays", "Anti-Pass Back Relays");
            }

            return ("apb", "Anti-Pass Back");
        }

        if (key == "holidaysForSecurity" || SecurityRowRegex().IsMatch(key))
        {
            if (string.Equals(dormant.Code, "CAPABILITY_UNSUPPORTED", StringComparison.Ordinal)
                && string.Equals(dormant.ControlledBy, "supportsSecurityLevels", StringComparison.Ordinal))
            {
                return ("security", "Security Levels");
            }

            if (string.Equals(dormant.Code, "SLOT_INAPPLICABLE", StringComparison.Ordinal))
            {
                return ("securitySchedules", "Security Schedules");
            }

            return ("securityRelays", "Security Relays");
        }

        var holdOpenRelayMatch = HoldOpenRelayRegex().Match(key);
        if (holdOpenRelayMatch.Success)
        {
            return int.Parse(holdOpenRelayMatch.Groups[1].Value, CultureInfo.InvariantCulture) <= 10
                ? ("holdOpenTracker2", "Hold Open (Tracker 2)")
                : ("holdOpenTracker1", "Hold Open (Tracker 1)");
        }

        if (HoldOpenRowRegex().IsMatch(key))
        {
            return ("holdOpenSchedules", "Hold Open Schedules");
        }

        var relayElevMatch = RelayElevatorsRegex().Match(key);
        if (ElevatorRefRegex().IsMatch(key) || relayElevMatch.Success)
        {
            if (string.Equals(dormant.Code, "CAPABILITY_UNSUPPORTED", StringComparison.Ordinal))
            {
                return ("elevators", "Elevators");
            }

            var relayNum = relayElevMatch.Success
                ? int.Parse(relayElevMatch.Groups[1].Value, CultureInfo.InvariantCulture)
                : 0;
            return relayNum <= 10
                ? ("elevatorTracker2", "Relay Elevators (Tracker 2)")
                : ("elevatorTracker1", "Relay Elevators (Tracker 1)");
        }

        return (key, key);
    }

    private static string BuildBucketMessage(NoteBucket bucket)
    {
        if (bucket.GroupKey is "relay1Time" or "relay2Time" && bucket.StoredValue is not null)
        {
            var relay = bucket.GroupKey == "relay1Time" ? 1 : 2;
            return $"Relay {relay} strike time ({bucket.StoredValue}s) is stored, not in use while Tracker {relay} locks it to 0s.";
        }

        var count = bucket.Keys.Count;
        if (bucket.GroupKey is "securitySchedules" or "holdOpenSchedules")
        {
            if (bucket.Rows.Count > 1)
            {
                var kind = bucket.GroupKey == "securitySchedules" ? "Security" : "Hold Open";
                return $"{count} {kind} schedule settings are in {bucket.Rows.Count} incomplete rows (stored, not in use).";
            }

            return bucket.SampleReason;
        }

        if (count == 1)
        {
            return bucket.SampleReason;
        }

        if (bucket.Relays.Count > 0)
        {
            var sorted = new List<int>(bucket.Relays);
            return $"{count} settings reference inactive {FormatRelayList(sorted).ToLowerInvariant()} (stored, not in use).";
        }

        return $"{count} {bucket.Label.ToLowerInvariant()} settings are stored, not in use: {bucket.SampleReason}";
    }

    /// <summary>Formats one or more <see cref="DormantNoteDto"/> items into plain operator-facing lines.</summary>
    public static string FormatNotesMessage(IEnumerable<DormantNoteDto>? notes)
    {
        if (notes is null)
        {
            return string.Empty;
        }

        var lines = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var note in notes)
        {
            if (note is null || string.IsNullOrWhiteSpace(note.Message))
            {
                continue;
            }

            var message = note.Message.Trim();
            var label = note.Label?.Trim();
            var formatted = !string.IsNullOrEmpty(label)
                && !message.StartsWith(label, StringComparison.OrdinalIgnoreCase)
                ? $"{label}: {message}"
                : message;

            if (seen.Add(formatted))
            {
                lines.Add(formatted);
            }
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string GetSetting(SettingDormancyContext ctx, string key) =>
        ctx.Settings.TryGetValue(key, out var val) && val is not null ? val : string.Empty;

    private static bool IsAllZeros(string value) => AllZerosRegex().IsMatch(value);

    private static bool IsEmptyMask(string value) => value.Length == 0 || IsAllZeros(value);

    private static bool IsEmptyBool(string value) =>
        value.Length == 0 || string.Equals(value, "No", StringComparison.Ordinal);

    private static bool IsTracker1Active(SettingDormancyContext ctx) =>
        ctx.Capabilities.SupportsTracker
        && ctx.Tracker is { Enabled: true, Tracker1: true };

    private static bool IsTracker2Active(SettingDormancyContext ctx) =>
        ctx.Capabilities.SupportsTracker
        && ctx.Tracker is { Enabled: true, Tracker2: true };

    private static bool IsRelayAvailable(int relay, SettingDormancyContext ctx) => relay switch
    {
        0 => ctx.Capabilities.SupportsRelay0,
        1 or 2 => true,
        >= 3 and <= 10 => IsTracker2Active(ctx),
        >= 11 and <= 18 => IsTracker1Active(ctx),
        _ => false,
    };

    private static string FormatRelayList(List<int> relays) =>
        relays.Count == 1
            ? $"Relay {relays[0]}"
            : $"Relays {string.Join(", ", relays)}";

    private static (string ControlledBy, string Reason) DescribeUnavailableTrackerRelays(
        List<int> trackerRelays,
        SettingDormancyContext ctx)
    {
        var relayText = FormatRelayList(trackerRelays);
        var single = trackerRelays.Count == 1;
        var hasT2 = trackerRelays.Any(static r => r is >= 3 and <= 10);
        var hasT1 = trackerRelays.Any(static r => r is >= 11 and <= 18);

        if (!ctx.Capabilities.SupportsTracker)
        {
            return (
                "supportsTracker",
                $"{relayText} {(single ? "requires" : "require")} Tracker expansion, which is not supported on this gate.");
        }

        if (ctx.Tracker?.Enabled != true)
        {
            return (
                "tracker.enabled",
                $"{relayText} {(single ? "is" : "are")} inactive while Tracker expansion is off.");
        }

        if (hasT1 && hasT2)
        {
            return (
                "tracker",
                $"{relayText} are inactive while Tracker 1 and Tracker 2 are off.");
        }

        if (hasT2)
        {
            return (
                "tracker.tracker2",
                $"{relayText} {(single ? "is" : "are")} inactive while Tracker 2 (relays 3–10) is off.");
        }

        return (
            "tracker.tracker1",
            $"{relayText} {(single ? "is" : "are")} inactive while Tracker 1 (relays 11–18) is off.");
    }

    private static List<int> DecodeCsvRelays(string value)
    {
        if (value.Length == 0 || value.StartsWith("? (", StringComparison.Ordinal))
        {
            return [];
        }

        var seen = new SortedSet<int>();
        foreach (var part in value.Split(','))
        {
            var trimmed = part.Trim();
            if (!ShortRelayNumberRegex().IsMatch(trimmed))
            {
                continue;
            }

            if (int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var relay)
                && relay is >= 0 and <= 18)
            {
                seen.Add(relay);
            }
        }

        return [.. seen];
    }

    private static List<int> DecodePositionMaskRelays(string value, int maxLen)
    {
        if (value.Length == 0 || value.Length > maxLen || !BinaryMaskRegex().IsMatch(value))
        {
            return [];
        }

        var relays = new List<int>();
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '1')
            {
                relays.Add(i);
            }
        }

        return relays;
    }

    private static SettingDormancyDto? EvaluateSelectedRelays(
        List<int> selectedRelays,
        SettingDormancyContext ctx)
    {
        if (selectedRelays.Count == 0)
        {
            return null;
        }

        var unavailable = new List<int>();
        foreach (var relay in selectedRelays)
        {
            if (!IsRelayAvailable(relay, ctx))
            {
                unavailable.Add(relay);
            }
        }

        if (unavailable.Count == 0)
        {
            return null;
        }

        var extent = unavailable.Count == selectedRelays.Count ? "whole" : "partial";
        if (unavailable.Contains(0))
        {
            var trackerRelays = unavailable.Where(static r => r >= 3).ToList();
            var reason = trackerRelays.Count > 0
                ? $"Relay 0 is not supported on this gate; {DescribeUnavailableTrackerRelays(trackerRelays, ctx).Reason}"
                : "Relay 0 is not supported on this gate.";
            return new SettingDormancyDto
            {
                Code = "CAPABILITY_UNSUPPORTED",
                Extent = extent,
                ControlledBy = "supportsRelay0",
                DormantRelays = unavailable,
                Reason = reason,
            };
        }

        var (controlledBy, trackerReason) = DescribeUnavailableTrackerRelays(unavailable, ctx);
        return new SettingDormancyDto
        {
            Code = "TRACKER_OFF",
            Extent = extent,
            ControlledBy = controlledBy,
            DormantRelays = unavailable,
            Reason = trackerReason,
        };
    }

    private static bool HasAvailableHoldOpenRelay(int rowIndex, SettingDormancyContext ctx)
    {
        for (var relay = 0; relay <= 18; relay++)
        {
            if (!IsRelayAvailable(relay, ctx))
            {
                continue;
            }

            var mask = GetSetting(ctx, $"holdOpenRelay{relay}");
            if (mask.Length == 8 && BinaryMaskRegex().IsMatch(mask) && mask[rowIndex] == '1')
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsHoldOpenHolidayInUse(SettingDormancyContext ctx)
    {
        var hasTime = GetSetting(ctx, "holdOpenHolBegin").Length > 0
            || GetSetting(ctx, "holdOpenHolEnd").Length > 0;
        return hasTime && HasAvailableHoldOpenRelay(7, ctx);
    }

    private static bool IsNonEmptyApbValue(string key, string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        if (key is "apbMode" or "apbCounterEvery")
        {
            return !string.Equals(value, "Off", StringComparison.Ordinal);
        }

        if (key is "apbResyncAll" or "apbScheduleEnabled")
        {
            return !string.Equals(value, "No", StringComparison.Ordinal);
        }

        if (key == "apbScheduleDays")
        {
            return !IsAllZeros(value);
        }

        return true;
    }

    private static SettingDormancyDto? EvaluateApbSetting(string key, string value, SettingDormancyContext ctx)
    {
        if (!IsNonEmptyApbValue(key, value))
        {
            return null;
        }

        if (!ctx.Capabilities.SupportsApb)
        {
            return new SettingDormancyDto
            {
                Code = "CAPABILITY_UNSUPPORTED",
                Extent = "whole",
                ControlledBy = "supportsApb",
                Reason = "Anti-Pass Back is not supported on this gate.",
            };
        }

        if (ctx.PortalAntiPassBackEnabled == false)
        {
            return new SettingDormancyDto
            {
                Code = "PORTAL_CAPABILITY_OFF",
                Extent = "whole",
                ControlledBy = "portalAntiPassBackEnabled",
                Reason = "Anti-Pass Back is disabled for this system in DK Cloud.",
            };
        }

        if (key == "apbMode")
        {
            if (string.Equals(value, RawZeroApb, StringComparison.Ordinal))
            {
                return new SettingDormancyDto
                {
                    Code = "RAW_UNRECOGNIZED",
                    Extent = "whole",
                    ControlledBy = "apbMode",
                    Reason = "Anti-Pass Back mode holds raw zero byte (? (0x0)) and is treated as Off.",
                };
            }

            return null;
        }

        var apbMode = GetSetting(ctx, "apbMode");
        if (string.Equals(apbMode, "Off", StringComparison.Ordinal)
            || string.Equals(apbMode, RawZeroApb, StringComparison.Ordinal))
        {
            return new SettingDormancyDto
            {
                Code = "PARENT_DISABLED",
                Extent = "whole",
                ControlledBy = "apbMode",
                Reason = "Anti-Pass Back is off.",
            };
        }

        if (key == "apbCounterReset")
        {
            if (string.Equals(GetSetting(ctx, "apbCounterEvery"), "Off", StringComparison.Ordinal))
            {
                return new SettingDormancyDto
                {
                    Code = "PARENT_DISABLED",
                    Extent = "whole",
                    ControlledBy = "apbCounterEvery",
                    Reason = "Record Facility Counter Every is off.",
                };
            }

            return null;
        }

        if (key is "apbScheduleDays" or "apbScheduleTime")
        {
            if (!string.Equals(GetSetting(ctx, "apbScheduleEnabled"), "Yes", StringComparison.Ordinal))
            {
                return new SettingDormancyDto
                {
                    Code = "PARENT_DISABLED",
                    Extent = "whole",
                    ControlledBy = "apbScheduleEnabled",
                    Reason = "Scheduled Re-Sync All is off.",
                };
            }

            return null;
        }

        if (key is "apbRelaysIn" or "apbRelaysOut")
        {
            return EvaluateSelectedRelays(DecodeCsvRelays(value), ctx);
        }

        return null;
    }

    private static List<string> MissingScheduleParts(bool hasBegin, bool hasEnd, bool hasDays)
    {
        var missing = new List<string>(2);
        if (!hasBegin && !hasEnd)
        {
            missing.Add("begin and end times");
        }
        else if (!hasBegin)
        {
            missing.Add("begin time");
        }
        else if (!hasEnd)
        {
            missing.Add("end time");
        }

        if (!hasDays)
        {
            missing.Add("days");
        }

        return missing;
    }

    private static SettingDormancyDto? EvaluateHoldOpenRow(
        string label,
        string field,
        string value,
        SettingDormancyContext ctx)
    {
        if (field == "Days" ? IsEmptyMask(value) : value.Length == 0)
        {
            return null;
        }

        var rowIndex = label == "Hol" ? 7 : int.Parse(label, CultureInfo.InvariantCulture) - 1;
        var hasBegin = GetSetting(ctx, $"holdOpen{label}Begin").Length > 0;
        var hasEnd = GetSetting(ctx, $"holdOpen{label}End").Length > 0;
        var hasDays = !IsEmptyMask(GetSetting(ctx, $"holdOpen{label}Days"));
        var hasRelay = HasAvailableHoldOpenRelay(rowIndex, ctx);
        var missing = MissingScheduleParts(hasBegin, hasEnd, hasDays);
        if (!hasRelay)
        {
            missing.Add("an active relay");
        }

        if (missing.Count == 0)
        {
            return null;
        }

        return new SettingDormancyDto
        {
            Code = "SLOT_INAPPLICABLE",
            Extent = "whole",
            ControlledBy = $"holdOpen{label}",
            Reason = $"Hold Open row {label} is incomplete (missing {string.Join(", ", missing)}).",
        };
    }

    private static SettingDormancyDto? EvaluateSecurityRow(
        string level,
        string tz,
        string field,
        string value,
        SettingDormancyContext ctx)
    {
        var empty = field is "Days" or "Relays" ? IsEmptyMask(value) : value.Length == 0;
        if (empty)
        {
            return null;
        }

        if (!ctx.Capabilities.SupportsSecurityLevels)
        {
            return new SettingDormancyDto
            {
                Code = "CAPABILITY_UNSUPPORTED",
                Extent = "whole",
                ControlledBy = "supportsSecurityLevels",
                Reason = "Security levels are not supported on this gate.",
            };
        }

        var prefix = $"sec{level}tz{tz}";
        var hasBegin = GetSetting(ctx, $"{prefix}Begin").Length > 0;
        var hasEnd = GetSetting(ctx, $"{prefix}End").Length > 0;
        var hasDays = !IsEmptyMask(GetSetting(ctx, $"{prefix}Days"));
        var missing = MissingScheduleParts(hasBegin, hasEnd, hasDays);
        if (missing.Count > 0)
        {
            return new SettingDormancyDto
            {
                Code = "SLOT_INAPPLICABLE",
                Extent = "whole",
                ControlledBy = prefix,
                Reason = $"Security level {level} TZ{tz} is incomplete (missing {string.Join(", ", missing)}).",
            };
        }

        var relaysValue = GetSetting(ctx, $"{prefix}Relays");
        var selectedRelays = DecodePositionMaskRelays(relaysValue, 19);
        if (field == "Relays")
        {
            return EvaluateSelectedRelays(selectedRelays, ctx);
        }

        var hasAvailableRelays = selectedRelays.Any(r => IsRelayAvailable(r, ctx));
        var hasFloors = !string.IsNullOrWhiteSpace(GetSetting(ctx, $"{prefix}Floors"));
        if (!hasAvailableRelays && !hasFloors)
        {
            return new SettingDormancyDto
            {
                Code = "SLOT_INAPPLICABLE",
                Extent = "whole",
                ControlledBy = prefix,
                Reason = $"Security level {level} TZ{tz} has no active relays or floors selected.",
            };
        }

        return null;
    }

    private static SettingDormancyDto? EvaluateTrackerLockedStrikeTime(
        int relay,
        string value,
        SettingDormancyContext ctx)
    {
        var locked = relay == 1 ? IsTracker1Active(ctx) : IsTracker2Active(ctx);
        if (!locked)
        {
            return null;
        }

        var hasStored = value.Length > 0 && !string.Equals(value, "0", StringComparison.Ordinal);
        return new SettingDormancyDto
        {
            Code = "TRACKER_LOCKED",
            Extent = "whole",
            ControlledBy = relay == 1 ? "tracker.tracker1" : "tracker.tracker2",
            Reason = hasStored
                ? $"Tracker {relay} locks Relay {relay} strike time to 0s; the saved value is restored when Tracker {relay} is turned off."
                : $"Tracker {relay} locks Relay {relay} strike time to 0s.",
            StoredValue = hasStored ? value : null,
        };
    }

    private static SettingDormancyDto? EvaluateSeries30Or4e(string key, SettingDormancyContext ctx)
    {
        var value = GetSetting(ctx, key);

        if (key == "relay1Time")
        {
            return EvaluateTrackerLockedStrikeTime(1, value, ctx);
        }

        if (key == "relay2Time")
        {
            return EvaluateTrackerLockedStrikeTime(2, value, ctx);
        }

        if (key == "outsideLineDigit")
        {
            if (value.Length == 0 || ctx.Capabilities.SupportsOutsideLineDigit)
            {
                return null;
            }

            return new SettingDormancyDto
            {
                Code = "CAPABILITY_UNSUPPORTED",
                Extent = "whole",
                ControlledBy = "supportsOutsideLineDigit",
                Reason = "Outside line digit is not supported on this gate.",
            };
        }

        if (Relay0OnlyKeys.Contains(key))
        {
            var empty = key == "relay0Time"
                ? value.Length == 0 || string.Equals(value, "0", StringComparison.Ordinal)
                : value.Length == 0;
            if (empty || ctx.Capabilities.SupportsRelay0)
            {
                return null;
            }

            return new SettingDormancyDto
            {
                Code = "CAPABILITY_UNSUPPORTED",
                Extent = "whole",
                ControlledBy = "supportsRelay0",
                DormantRelays = [0],
                Reason = "Relay 0 is not supported on this gate.",
            };
        }

        if (key is "relayPostalSwitch" or "relayRotaryDial9")
        {
            return EvaluateSelectedRelays(DecodePositionMaskRelays(value, 8), ctx);
        }

        if (key == "holidaysForSecurity")
        {
            if (IsEmptyBool(value) || ctx.Capabilities.SupportsSecurityLevels)
            {
                return null;
            }

            return new SettingDormancyDto
            {
                Code = "CAPABILITY_UNSUPPORTED",
                Extent = "whole",
                ControlledBy = "supportsSecurityLevels",
                Reason = "Security levels are not supported on this gate.",
            };
        }

        if (ApbKeys.Contains(key))
        {
            return EvaluateApbSetting(key, value, ctx);
        }

        if (FacilityCodeRegex().IsMatch(key))
        {
            if (value.Length == 0 || string.Equals(GetSetting(ctx, "facilityEnabled"), "Yes", StringComparison.Ordinal))
            {
                return null;
            }

            return new SettingDormancyDto
            {
                Code = "PARENT_DISABLED",
                Extent = "whole",
                ControlledBy = "facilityEnabled",
                Reason = "Facility codes are disabled.",
            };
        }

        if (HolidayS30Regex().IsMatch(key))
        {
            if (value.Length == 0)
            {
                return null;
            }

            if (string.Equals(value, RawZeroHoliday, StringComparison.Ordinal))
            {
                return new SettingDormancyDto
                {
                    Code = "RAW_UNRECOGNIZED",
                    Extent = "whole",
                    ControlledBy = key,
                    Reason = "Holiday slot holds raw zero bytes (? (0000)) and is ignored by the gate.",
                };
            }

            var secHolidaysOn = ctx.Capabilities.SupportsSecurityLevels
                && string.Equals(GetSetting(ctx, "holidaysForSecurity"), "Yes", StringComparison.Ordinal);
            if (secHolidaysOn || IsHoldOpenHolidayInUse(ctx))
            {
                return null;
            }

            return new SettingDormancyDto
            {
                Code = "PARENT_DISABLED",
                Extent = "whole",
                ControlledBy = "holidaysForSecurity",
                Reason = "Neither Holidays for Security Levels nor Hold Open holiday row is active.",
            };
        }

        var holdOpenRelayMatch = HoldOpenRelayRegex().Match(key);
        if (holdOpenRelayMatch.Success)
        {
            if (IsEmptyMask(value))
            {
                return null;
            }

            return EvaluateSelectedRelays([int.Parse(holdOpenRelayMatch.Groups[1].Value, CultureInfo.InvariantCulture)], ctx);
        }

        var holdOpenRowMatch = HoldOpenRowRegex().Match(key);
        if (holdOpenRowMatch.Success)
        {
            return EvaluateHoldOpenRow(holdOpenRowMatch.Groups[1].Value, holdOpenRowMatch.Groups[2].Value, value, ctx);
        }

        var elevatorRefMatch = ElevatorRefRegex().Match(key);
        if (elevatorRefMatch.Success)
        {
            var empty = elevatorRefMatch.Groups[2].Value == "Elevators" ? IsEmptyMask(value) : value.Length == 0;
            if (empty || ctx.Capabilities.SupportsElevators)
            {
                return null;
            }

            return new SettingDormancyDto
            {
                Code = "CAPABILITY_UNSUPPORTED",
                Extent = "whole",
                ControlledBy = "supportsElevators",
                Reason = "Elevator control is not supported on this gate.",
            };
        }

        var relayElevMatch = RelayElevatorsRegex().Match(key);
        if (relayElevMatch.Success)
        {
            if (IsEmptyMask(value))
            {
                return null;
            }

            var relay = int.Parse(relayElevMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            if (relay == 0 && !ctx.Capabilities.SupportsRelay0)
            {
                return EvaluateSelectedRelays([0], ctx);
            }

            if (!ctx.Capabilities.SupportsElevators)
            {
                return new SettingDormancyDto
                {
                    Code = "CAPABILITY_UNSUPPORTED",
                    Extent = "whole",
                    ControlledBy = "supportsElevators",
                    Reason = "Elevator control is not supported on this gate.",
                };
            }

            return relay >= 3 ? EvaluateSelectedRelays([relay], ctx) : null;
        }

        var secMatch = SecurityRowRegex().Match(key);
        if (secMatch.Success)
        {
            return EvaluateSecurityRow(
                secMatch.Groups[1].Value,
                secMatch.Groups[2].Value,
                secMatch.Groups[3].Value,
                value,
                ctx);
        }

        return null;
    }

    private static bool IsEmpty1812ScheduleField(string field, string value)
    {
        if (field == "Days")
        {
            return value.Length == 0 || string.Equals(value, "-------", StringComparison.Ordinal) || IsAllZeros(value);
        }

        if (field == "Holiday")
        {
            return IsEmptyBool(value);
        }

        return value.Length == 0;
    }

    private static bool? IsEmpty1812EmailChild(string key, string value)
    {
        if (Email1812Keys.Contains(key))
        {
            if (value.Length == 0)
            {
                return true;
            }

            if (key == "emailDns1")
            {
                return string.Equals(value, "0.0.0.0", StringComparison.Ordinal);
            }

            if (key is "emailSmtpPort" or "emailGmtOffset")
            {
                return string.Equals(value, "0", StringComparison.Ordinal);
            }

            if (key == "emailAuthEnabled")
            {
                return string.Equals(value, "No", StringComparison.Ordinal);
            }

            return false;
        }

        if (NotifyTx1812Regex().IsMatch(key))
        {
            return IsEmptyBool(value);
        }

        if (DevNotify1812Regex().IsMatch(key))
        {
            return value.Length == 0;
        }

        return null;
    }

    private static SettingDormancyDto? EvaluateSeries1812(string key, SettingDormancyContext ctx)
    {
        var value = GetSetting(ctx, key);

        var tzMatch = Tz1812ChildRegex().Match(key);
        if (tzMatch.Success)
        {
            if (IsEmpty1812ScheduleField(tzMatch.Groups[2].Value, value))
            {
                return null;
            }

            var parent = $"timeZone{tzMatch.Groups[1].Value}Active";
            if (string.Equals(GetSetting(ctx, parent), "Yes", StringComparison.Ordinal))
            {
                return null;
            }

            return new SettingDormancyDto
            {
                Code = "PARENT_DISABLED",
                Extent = "whole",
                ControlledBy = parent,
                Reason = $"Time Zone {tzMatch.Groups[1].Value} is inactive.",
            };
        }

        var hoMatch = HoldOpen1812ChildRegex().Match(key);
        if (hoMatch.Success)
        {
            if (IsEmpty1812ScheduleField(hoMatch.Groups[2].Value, value))
            {
                return null;
            }

            var parent = $"holdOpen{hoMatch.Groups[1].Value}Active";
            if (string.Equals(GetSetting(ctx, parent), "Yes", StringComparison.Ordinal))
            {
                return null;
            }

            return new SettingDormancyDto
            {
                Code = "PARENT_DISABLED",
                Extent = "whole",
                ControlledBy = parent,
                Reason = $"Hold Open {hoMatch.Groups[1].Value} is inactive.",
            };
        }

        if (CallForwardAllKeys.Contains(key))
        {
            var suffix = key["callForward".Length..];
            if (IsEmpty1812ScheduleField(suffix, value))
            {
                return null;
            }

            var mode = GetSetting(ctx, "callForwardMode");
            if (string.Equals(mode, "0", StringComparison.Ordinal))
            {
                return new SettingDormancyDto
                {
                    Code = "PARENT_DISABLED",
                    Extent = "whole",
                    ControlledBy = "callForwardMode",
                    Reason = "Call forward is off.",
                };
            }

            if (string.Equals(mode, "1", StringComparison.Ordinal) && CallForwardScheduleKeys.Contains(key))
            {
                return new SettingDormancyDto
                {
                    Code = "PARENT_DISABLED",
                    Extent = "whole",
                    ControlledBy = "callForwardMode",
                    Reason = "Call forward is set to Always, so schedule settings are not used.",
                };
            }

            return null;
        }

        if (DndChildKeys.Contains(key))
        {
            var suffix = key["dnd".Length..];
            if (IsEmpty1812ScheduleField(suffix, value))
            {
                return null;
            }

            if (string.Equals(GetSetting(ctx, "dndEnabled"), "Yes", StringComparison.Ordinal))
            {
                return null;
            }

            return new SettingDormancyDto
            {
                Code = "PARENT_DISABLED",
                Extent = "whole",
                ControlledBy = "dndEnabled",
                Reason = "Do Not Disturb is off.",
            };
        }

        var emailChildEmpty = IsEmpty1812EmailChild(key, value);
        if (emailChildEmpty is not null)
        {
            if (emailChildEmpty.Value)
            {
                return null;
            }

            if (string.Equals(GetSetting(ctx, "emailDisabled"), "1", StringComparison.Ordinal))
            {
                return new SettingDormancyDto
                {
                    Code = "PARENT_DISABLED",
                    Extent = "whole",
                    ControlledBy = "emailDisabled",
                    Reason = "Board email is disabled.",
                };
            }

            if (key == "dslUserId" && !string.Equals(GetSetting(ctx, "emailAuthEnabled"), "Yes", StringComparison.Ordinal))
            {
                return new SettingDormancyDto
                {
                    Code = "PARENT_DISABLED",
                    Extent = "whole",
                    ControlledBy = "emailAuthEnabled",
                    Reason = "SMTP authentication is disabled.",
                };
            }

            return null;
        }

        return null;
    }
}
