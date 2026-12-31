using Doorking.Core.Models;

namespace Doorking.Core.Domain;

/// <summary>
/// One selectable gate connection type: wire value, display name, short helper text, whether it is a direct link
/// from the server (no DKS Cloud login).
/// </summary>
public sealed record ConnTypeOption(
    string Value,
    string Label,
    string Description,
    bool IsDirect = false);

/// <summary>
/// Gate connection type labels, helper text and capability checks.
/// Mirrors the <c>ConnType</c> / <c>GateCapabilities</c> schemas in <c>api/docs7/openapi.json</c>.
/// </summary>
public static class ConnTypeHelper
{
    public const string LiveRelaysUnavailableNote =
        "Live relay control is not available for IM Server Modem connections.";

    public const string Rs232LiveRelaysUnavailableNote =
        "Live relay control is not supported over RS-232 Direct for this gate.";

    public const string Rs232Series1812LiveRelaysUnavailableNote =
        "Live relay control is not supported over RS-232 Direct for DoorKing 1812 gates. Use DKS Cellular or Network (TCP) for live relays.";

    public const string LocalSerialLiveRelaysUnavailableNote =
        "Server-side live relays are not available for Local RS-232 gates. Plug in via Web Serial from a desktop browser to test relays on-site.";

    public const string LocalSerialSyncNote =
        "Synced via desktop browser Web Serial";

    public const string LocalSerialSchedulesNote =
        "Gate transfers require desktop browser Web Serial. Only camera snapshot schedules run from the server.";

    public const string LocalSerialMasterCodeError =
        "Master code changes for Local RS-232 gates must be verified on-site via desktop browser Web Serial.";

    public const string FullImageSyncNote =
        "This connection type syncs the full board image (131 KB) on send.";

    public const string FullImageSyncNote1812 =
        "This connection type syncs the full board image (6 KB) on send.";

    public const int DefaultNetPort = 1040;

    public const string NoSerialBaudAvailableError = "No baud rate is available for this gate.";

    public static IReadOnlyList<ConnTypeOption> Options { get; } =
    [
        new(ConnTypes.DksCellular, "DKS Cellular", string.Empty),
        new(
            ConnTypes.DksDataIp,
            "DKS Data over IP",
            "Pulls and sends move the full board image (131 KB) at once."),
        new(
            ConnTypes.DksVoip,
            "DKS VoIP Voice + Data",
            "Pulls and sends move the full board image (131 KB) at once."),
        new(
            ConnTypes.ImServerModem,
            "IM Server Modem",
            "No live relay control or Buzz Me In. Transaction pulls fetch only new events."),
        new(
            ConnTypes.NetworkTcp,
            "Network (TCP)",
            "Direct link from the server to the gate's network port. No DKS Cloud login. Pulls and sends move the full board image (131 KB) at once.",
            IsDirect: true),
        new(
            ConnTypes.Rs232,
            "RS-232 Direct",
            "Direct serial link from the server to the gate. No DKS Cloud login. Pulls and sends move the full board image (131 KB) at once.",
            IsDirect: true),
        new(
            ConnTypes.SerialBridge,
            "Serial Bridge",
            "ESP32-P4 bridge on the gate's RS-232 port, linked to this server. No DKS Cloud login. Pulls and sends move the full board image (131 KB) at once.",
            IsDirect: true),
        new(
            ConnTypes.LocalSerial,
            "Local RS-232 (Web Serial)",
            "Synced via desktop Chromium browser over a local USB-to-RS-232 cable. No DKS Cloud login."),
    ];

    /// <summary>
    /// The connection types this server offers: the DKS Cloud types always, <c>network_tcp</c> / <c>rs232</c> only when
    /// <paramref name="transports"/> enables them, <c>local_serial</c> only when it is already the gate's saved type,
    /// plus <paramref name="currentConnType"/> so a gate's saved type stays selectable.
    /// </summary>
    // Returns selectable connection types filtered by server transports and server-published allowedConnTypes.
    public static IReadOnlyList<ConnTypeOption> GetAvailableOptions(
        TransportsInfo? transports,
        string? currentConnType = null,
        IReadOnlyList<string>? allowedConnTypes = null)
    {
        var current = string.IsNullOrWhiteSpace(currentConnType) ? null : Normalize(currentConnType);
        var available = new List<ConnTypeOption>(Options.Count);
        foreach (var option in Options)
        {
            var isCurrent = option.Value == current;
            if (allowedConnTypes is not null && !isCurrent && !allowedConnTypes.Contains(option.Value))
            {
                continue;
            }

            var allowed = option.Value switch
            {
                ConnTypes.NetworkTcp => transports?.NetworkEnabled == true,
                ConnTypes.Rs232 => transports?.SerialEnabled == true,
                ConnTypes.SerialBridge => transports?.BridgeEnabled == true,
                ConnTypes.LocalSerial => false,
                _ => true,
            };
            if (allowed || isCurrent)
            {
                available.Add(option);
            }
        }

        return available;
    }

    public static bool IsDirect(string? connType) => GetOption(connType)?.IsDirect == true;

    public static bool IsClient(string? connType) =>
        string.Equals(Normalize(connType), ConnTypes.LocalSerial, StringComparison.Ordinal);

    // Returns the plain-English reason live relay control is unavailable for a connection type, family, or board revision.
    public static string GetLiveRelaysUnavailableNote(
        string? connType,
        string? systemFamily = null,
        string? liveRelaysReason = null,
        string? boardRevision = null,
        string? liveRelaysMessage = null)
    {
        if (!string.IsNullOrWhiteSpace(liveRelaysMessage))
        {
            return liveRelaysMessage.Trim();
        }

        if (string.Equals(liveRelaysReason, "boardRevision", StringComparison.Ordinal))
        {
            return !string.IsNullOrWhiteSpace(boardRevision)
                ? $"Live relay control is unavailable for board revision {boardRevision.Trim()}. Update the board revision under Gate connection in System Settings if the hardware was upgraded."
                : "Live relay control is not available on this gate.";
        }

        if (string.Equals(liveRelaysReason, "family", StringComparison.Ordinal))
        {
            var label = SystemFamilies.FamilyShortLabel(systemFamily);
            return !string.IsNullOrEmpty(label)
                ? $"Live relay control is not supported on {label} gates."
                : "Live relay control is not supported on this gate.";
        }

        var normalized = Normalize(connType);
        if (normalized == ConnTypes.LocalSerial)
        {
            return LocalSerialLiveRelaysUnavailableNote;
        }

        if (normalized == ConnTypes.Rs232)
        {
            return SystemFamilies.IsSeries1812(systemFamily)
                ? Rs232Series1812LiveRelaysUnavailableNote
                : Rs232LiveRelaysUnavailableNote;
        }

        return normalized == ConnTypes.ImServerModem
            ? LiveRelaysUnavailableNote
            : "Live relay control is not available for this gate.";
    }

    // Resident portal Buzz Me In note never exposes board revision letters or admin settings copy.
    public static string GetResidentBuzzUnavailableNote(GateCapabilities? capabilities)
    {
        if (string.Equals(capabilities?.LiveRelaysReason, "boardRevision", StringComparison.Ordinal))
        {
            return "Live relay control is not available on this gate.";
        }

        if (string.Equals(capabilities?.LiveRelaysReason, "family", StringComparison.Ordinal))
        {
            var label = SystemFamilies.FamilyShortLabel(capabilities?.SystemFamily);
            return !string.IsNullOrEmpty(label)
                ? $"Live relay control is not supported on {label} gates."
                : "Live relay control is not supported on this gate.";
        }

        return "Remote Buzz Me In is not available for this gate's connection type.";
    }

    // Advisory-only notice for a profileCheck mismatch without decoding chip.
    public static string? FormatProfileMismatchNotice(string? systemFamily, ProfileCheckDto? profileCheck)
    {
        if (!string.Equals(profileCheck?.State, "mismatch", StringComparison.Ordinal))
        {
            return null;
        }

        return SystemFamilies.Normalize(systemFamily) switch
        {
            SystemFamilies.Series4e =>
                "The last pull reports a different MemPLUS setting than the profile saved here. This notice is advisory only and does not block pulls or sends.",
            SystemFamilies.Series30 =>
                "The last pull reports a different board model than the profile saved here. This notice is advisory only and does not block pulls or sends.",
            _ =>
                "The last pull reports a different board profile than the one saved here. This notice is advisory only and does not block pulls or sends.",
        };
    }

    // Three-state profile diff: null omits/keeps, empty string clears, non-empty sets.
    public static (string? BoardModel, string? BoardRevision, string? MemPlus) BuildBoardProfileDiff(
        string? storedModel,
        string? storedRevision,
        string? storedMemPlus,
        string? nextModel,
        string? nextRevision,
        string? nextMemPlus,
        bool supportsMemPlus)
    {
        static string Norm(string? value) => (value ?? string.Empty).Trim();

        var oldModel = Norm(storedModel);
        var oldRevision = Norm(storedRevision);
        var oldMemPlus = Norm(storedMemPlus);
        var newModel = Norm(nextModel);
        var newRevision = Norm(nextRevision);
        var newMemPlus = Norm(nextMemPlus);

        string? modelDiff = string.Equals(newModel, oldModel, StringComparison.Ordinal) ? null : newModel;
        string? revisionDiff;
        if (newModel.Length == 0)
        {
            revisionDiff = oldRevision.Length > 0 ? string.Empty : null;
        }
        else
        {
            revisionDiff = string.Equals(newRevision, oldRevision, StringComparison.Ordinal) ? null : newRevision;
        }

        string? memPlusDiff = !supportsMemPlus
            ? null
            : (string.Equals(newMemPlus, oldMemPlus, StringComparison.Ordinal) ? null : newMemPlus);

        return (modelDiff, revisionDiff, memPlusDiff);
    }

    /// <summary>Returns only positive baud rates, or an empty list when none are provided or valid.</summary>
    public static IReadOnlyList<int> NormalizeSerialBauds(IReadOnlyList<int>? serialBauds) =>
        serialBauds?.Where(static rate => rate > 0).ToArray() ?? [];

    /// <summary>Picks <paramref name="selected"/> if allowed, otherwise the highest allowed rate, or null when empty.</summary>
    public static int? ResolveSerialBaud(IReadOnlyList<int> allowed, int? selected)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        if (selected is int value && allowed.Contains(value))
        {
            return value;
        }

        return allowed.Count > 0 ? allowed.Max() : null;
    }


    // Returns the full-image sync copy for the given board family (6 KB on 1812, 131 KB on Series-30).
    public static string GetFullImageSyncNote(string? systemFamily = null) =>
        SystemFamilies.IsSeries1812(systemFamily) ? FullImageSyncNote1812 : FullImageSyncNote;

    /// <summary>Index of <paramref name="connType"/> in <paramref name="options"/>, or 0 when absent.</summary>
    public static int IndexOf(IReadOnlyList<ConnTypeOption> options, string? connType)
    {
        ArgumentNullException.ThrowIfNull(options);
        var value = Normalize(connType);
        for (var i = 0; i < options.Count; i++)
        {
            if (options[i].Value == value)
            {
                return i;
            }
        }

        return 0;
    }

    /// <summary>Helper text listing the TCP ports the server allows, or empty when unknown.</summary>
    // Helper text listing the TCP ports the server allows, or the family default port when unknown.
    public static string FormatAllowedPortsHint(TransportsInfo? transports, string? systemFamily = null) =>
        transports is { AllowedPorts.Count: > 0 }
            ? "Allowed ports: " + string.Join(", ", transports.AllowedPorts)
            : $"Default port: {Series1812Helper.DefaultNetPort(systemFamily)}";

    /// <summary>
    /// Returns the known wire value, or <see cref="ConnTypes.DksCellular"/> for blank input. An unknown non-blank
    /// type name is preserved as typed (trimmed) so a newer server's type is never coerced (<c>UD-B10</c>).
    /// </summary>
    public static string Normalize(string? connType)
    {
        var value = (connType ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return ConnTypes.DksCellular;
        }

        foreach (var option in Options)
        {
            if (string.Equals(option.Value, value, StringComparison.OrdinalIgnoreCase))
            {
                return option.Value;
            }
        }

        return value;
    }

    /// <summary>True for blank (the DKS Cellular default) or a connection type this app knows. Unknown types are read-only.</summary>
    public static bool IsKnown(string? connType)
    {
        var value = (connType ?? string.Empty).Trim();
        return value.Length == 0 || Options.Any(o => string.Equals(o.Value, value, StringComparison.OrdinalIgnoreCase));
    }

    // Unknown connection types never inherit another type's metadata.
    public static ConnTypeOption? GetOption(string? connType)
    {
        var value = connType?.Trim();
        return Options.FirstOrDefault(option => string.Equals(option.Value, value, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Display name; an unknown type shows its raw name.</summary>
    public static string GetLabel(string? connType) =>
        GetOption(connType)?.Label ?? connType?.Trim() ?? string.Empty;

    /// <summary>Formats an ESP32-P4 bridge board variant for display.</summary>
    public static string FormatBoardVariant(string? variant) =>
        variant switch
        {
            BridgeWire.BoardP4Eth => "ESP32-P4-ETH",
            BridgeWire.BoardP4Wifi6 => "ESP32-P4-NANO-WIFI6-DB",
            BridgeWire.BoardP4Nano => "ESP32-P4-NANO",
            _ => string.IsNullOrWhiteSpace(variant) ? "Unknown" : variant.Trim(),
        };

    /// <summary>Formats a bridge P-256 identity key source for display.</summary>
    public static string FormatKeySource(string? keySource) =>
        keySource switch
        {
            BridgeWire.KeyEcdsaEfuse => "ECDSA eFuse",
            BridgeWire.KeyNvsSw => "Software NVS",
            _ => string.IsNullOrWhiteSpace(keySource) ? "Unknown" : keySource.Trim(),
        };

    /// <summary>True for a bridge device ID: 16 hexadecimal characters.</summary>
    public static bool IsValidBridgeDeviceId(string? id) =>
        id is { Length: 16 } && id.All(char.IsAsciiHexDigit);

    /// <summary>
    /// True when <paramref name="candidate"/> is a higher <c>major.minor.patch</c> than <paramref name="current"/>.
    /// A leading <c>v</c> and any <c>-pre</c> / <c>+build</c> suffix are ignored; unparsable input is never newer.
    /// </summary>
    public static bool IsNewerSemver(string? candidate, string? current)
    {
        if (!TryParseSemver(candidate, out var a) || !TryParseSemver(current, out var b))
        {
            return false;
        }

        for (var i = 0; i < 3; i++)
        {
            if (a[i] != b[i])
            {
                return a[i] > b[i];
            }
        }

        return false;
    }

    private static bool TryParseSemver(string? value, out long[] parts)
    {
        parts = [0, 0, 0];
        var text = (value ?? string.Empty).Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
        {
            text = text[1..];
        }

        var end = text.IndexOfAny(['-', '+']);
        if (end >= 0)
        {
            text = text[..end];
        }

        var pieces = text.Split('.');
        if (pieces.Length is < 1 or > 3)
        {
            return false;
        }

        for (var i = 0; i < pieces.Length; i++)
        {
            if (!long.TryParse(pieces[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out parts[i]))
            {
                return false;
            }
        }

        return true;
    }

    public static string Label(string? connType) => GetLabel(connType);

    public static string GetDescription(string? connType) => GetOption(connType)?.Description ?? string.Empty;

    public static int IndexOf(string? connType) => IndexOf(Options, connType);

}
