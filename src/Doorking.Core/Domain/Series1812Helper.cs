using Doorking.Core.Models;

namespace Doorking.Core.Domain;

// Pure DoorKing 1812 board-family limits, labels, firmware notices, and relay-rename helpers.
public static class Series1812Helper
{
    public const int Series1812RelayNameMaxLength = 15;
    public const int Series30RelayNameMaxLength = 24;
    public const int Series1812MaxRelays = 8;
    public const int Series1812DefaultNetPort = 1500;
    public const int Series30DefaultNetPort = 1040;
    public const int Series1812ImageSizeBytes = 6144;
    public const int Series1812AccessCodeDigits = 5;
    public const int Series1812DirectorySlots = 100;

    public const string UnknownRelayCommErrorLabel = "Unknown (comm error)";
    public const string UnknownRelayCommErrorDetail = "Relay status unavailable (comm error); refresh to retry";

    public const string TcpEmailPauseNote =
        "Direct TCP connections briefly pause board email notifications while connected. Status is refreshed manually only (no background polling).";

    // Maximum editable relay name length for the given system family (15 on 1812, 24 on Series-30).
    public static int RelayNameMaxLength(string? systemFamily) =>
        SystemFamilies.IsSeries1812(systemFamily) ? Series1812RelayNameMaxLength : Series30RelayNameMaxLength;

    // Default direct TCP network port for the given system family (1500 on 1812, 1040 on Series-30).
    public static int DefaultNetPort(string? systemFamily) =>
        SystemFamilies.IsSeries1812(systemFamily) ? Series1812DefaultNetPort : Series30DefaultNetPort;

    // True when a relay status code indicates an expansion relay comm error ('2').
    public static bool IsUnknownRelay(string? code) =>
        string.Equals(code?.Trim(), "2", StringComparison.Ordinal);

    // Target board setting key for an 1812 relay name (relay0Name..relay7Name).
    public static string RelayNameSettingKey(int relay) => $"relay{relay}Name";

    // Trim and clamp an 1812 relay name to the 15-character limit; returns '' when cleared.
    public static string NormalizeRelayName(string? raw)
    {
        var trimmed = (raw ?? string.Empty).Trim();
        if (trimmed.Length > Series1812RelayNameMaxLength)
        {
            trimmed = trimmed[..Series1812RelayNameMaxLength].TrimEnd();
        }

        return trimmed;
    }

    // Build top-level firmware compatibility warnings for an 1812 board (matches web-ui firmwareBanners1812).
    public static IReadOnlyList<string> BoardFirmwareNotices(BoardInfoDto? boardInfo)
    {
        if (boardInfo is null)
        {
            return [];
        }

        var fwRev = boardInfo.FwRev;
        var notices = new List<string>(2);
        if (fwRev <= 5)
        {
            notices.Add($"Firmware revision {fwRev}: SMTP port is limited to 25.");
        }

        if (fwRev < 12)
        {
            notices.Add($"Firmware revision {fwRev}: speaker during dialing must stay on, and 192.168.* cellular email addresses require firmware 12 or newer.");
        }

        if (fwRev > 20)
        {
            notices.Add($"Firmware revision {fwRev} is above 20. Verify board compatibility before sending changes.");
        }

        return notices;
    }

    // Single combined firmware compatibility notice for an 1812 board, or null when compatible.
    public static string? BoardFirmwareNotice(BoardInfoDto? boardInfo)
    {
        var notices = BoardFirmwareNotices(boardInfo);
        return notices.Count == 0 ? null : string.Join(" ", notices);
    }

    // Plain-English firmware compatibility notice for an individual setting row, or null when compatible.
    public static string? SettingFirmwareNotice(GateSettingRowDto? setting, BoardInfoDto? boardInfo)
    {
        if (setting is null || boardInfo is null)
        {
            return null;
        }

        if (setting.MinFwRev is int minFwRev && boardInfo.FwRev < minFwRev)
        {
            return $"Requires firmware {minFwRev} or newer (board is on {boardInfo.FwRev}).";
        }

        if (setting.MaxFwRev is int maxFwRev && boardInfo.FwRev > maxFwRev)
        {
            return $"For firmware {maxFwRev} or older (board is on {boardInfo.FwRev}).";
        }

        return null;
    }

    // Summary line matching web-ui SystemFamilyCard.
    public static string? FormatBoardSummary(BoardInfoDto? boardInfo)
    {
        if (boardInfo is null)
        {
            return null;
        }

        var suffix = string.IsNullOrWhiteSpace(boardInfo.CompatSuffix) ? string.Empty : $" ({boardInfo.CompatSuffix})";
        return $"Board {boardInfo.BoardId}{suffix} · Firmware rev {boardInfo.FwRev}";
    }

    // Builds a PUT /settings patch containing only changed relay0Name..relay7Name keys ('' when cleared, never literal 'Relay N').
    public static IReadOnlyDictionary<string, string> ChangedRelayNameSettings(
        IReadOnlyDictionary<string, string>? previous,
        IReadOnlyDictionary<string, string>? current)
    {
        var patch = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var relay = 0; relay < Series1812MaxRelays; relay++)
        {
            var indexKey = relay.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var prev = NormalizeForPatch(relay, previous?.GetValueOrDefault(indexKey));
            var next = NormalizeForPatch(relay, current?.GetValueOrDefault(indexKey));
            if (!string.Equals(prev, next, StringComparison.Ordinal))
            {
                patch[RelayNameSettingKey(relay)] = next;
            }
        }

        return patch;
    }

    private static string NormalizeForPatch(int relay, string? raw)
    {
        var normalized = NormalizeRelayName(raw);
        return string.Equals(normalized, $"Relay {relay}", StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : normalized;
    }
}
