using Doorking.Core.Models;

namespace Doorking.Core.Domain;

/// <summary>
/// One selectable gate connection type: wire value, display name, short helper text, whether it is a direct link
/// from the server (no DKS Cloud login) and its default capabilities.
/// </summary>
public sealed record ConnTypeOption(
    string Value,
    string Label,
    string Description,
    bool IsDirect = false,
    bool SupportsLiveRelays = true,
    bool FullImageSync = false,
    bool IncrementalTransactions = false,
    bool ServerInitiated = true)
{
    public GateCapabilities DefaultCapabilities =>
        new(
            liveRelays: SupportsLiveRelays,
            fullImageSync: FullImageSync,
            incrementalTransactions: IncrementalTransactions,
            serverInitiated: ServerInitiated);
}

/// <summary>
/// Gate connection type labels, helper text and capability checks.
/// Mirrors the <c>ConnType</c> / <c>GateCapabilities</c> schemas in <c>api/docs/openapi.json</c>.
/// </summary>
public static class ConnTypeHelper
{
    public const string LiveRelaysUnavailableNote =
        "Live relay control is not available for IM Server Modem connections.";

    public const string Rs232LiveRelaysUnavailableNote =
        "Live relay control is not supported over RS-232 Direct for this gate.";

    public const string Rs232Series1812LiveRelaysUnavailableNote =
        "Live relay control is not supported over RS-232 Direct for DoorKing 1812 gates. Use DKS Cellular or Network (TCP) for live relays.";

    public const string BoardRevisionLiveRelaysUnavailableNote =
        "Live relay control is not supported for this gate's board revision.";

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

    public const int DefaultSerialBaud = 19200;

    public static IReadOnlyList<int> SerialBaudRates { get; } = [9600, 19200];

    public static IReadOnlyList<ConnTypeOption> Options { get; } =
    [
        new(ConnTypes.DksCellular, "DKS Cellular", string.Empty),
        new(
            ConnTypes.DksDataIp,
            "DKS Data over IP",
            "Pulls and sends move the full board image (131 KB) at once.",
            FullImageSync: true),
        new(
            ConnTypes.DksVoip,
            "DKS VoIP Voice + Data",
            "Pulls and sends move the full board image (131 KB) at once.",
            FullImageSync: true),
        new(
            ConnTypes.ImServerModem,
            "IM Server Modem",
            "No live relay control or Buzz Me In. Transaction pulls fetch only new events.",
            SupportsLiveRelays: false,
            IncrementalTransactions: true),
        new(
            ConnTypes.NetworkTcp,
            "Network (TCP)",
            "Direct link from the server to the gate's network port. No DKS Cloud login. Pulls and sends move the full board image (131 KB) at once.",
            IsDirect: true,
            FullImageSync: true),
        new(
            ConnTypes.Rs232,
            "RS-232 Direct",
            "Direct serial link from the server to the gate. No DKS Cloud login. Pulls and sends move the full board image (131 KB) at once.",
            IsDirect: true,
            FullImageSync: true),
        new(
            ConnTypes.SerialBridge,
            "Serial Bridge",
            "ESP32-P4 bridge on the gate's RS-232 port, linked to this server. No DKS Cloud login. Pulls and sends move the full board image (131 KB) at once.",
            IsDirect: true,
            FullImageSync: true),
        new(
            ConnTypes.LocalSerial,
            "Local RS-232 (Web Serial)",
            "Synced via desktop Chromium browser over a local USB-to-RS-232 cable. No DKS Cloud login.",
            IsDirect: false,
            SupportsLiveRelays: false,
            FullImageSync: true,
            IncrementalTransactions: false,
            ServerInitiated: false),
    ];

    /// <summary>
    /// The connection types this server offers: the DKS Cloud types always, <c>network_tcp</c> / <c>rs232</c> only when
    /// <paramref name="transports"/> enables them, <c>local_serial</c> only when it is already the gate's saved type,
    /// plus <paramref name="currentConnType"/> so a gate's saved type stays selectable.
    /// </summary>
    // Returns selectable connection types filtered by server transports and board family.
    public static IReadOnlyList<ConnTypeOption> GetAvailableOptions(
        TransportsInfo? transports,
        string? currentConnType = null,
        string? systemFamily = null)
    {
        var current = string.IsNullOrWhiteSpace(currentConnType) ? null : Normalize(currentConnType);
        var is1812 = SystemFamilies.IsSeries1812(systemFamily);
        var available = new List<ConnTypeOption>(Options.Count);
        foreach (var option in Options)
        {
            var isCurrent = option.Value == current;
            if (is1812 && !isCurrent && !ConnTypes.Series1812Allowed.Contains(option.Value))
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

    public static bool IsDirect(string? connType) => GetOption(connType).IsDirect;

    public static bool IsClient(string? connType) =>
        string.Equals(Normalize(connType), ConnTypes.LocalSerial, StringComparison.Ordinal);

    // Returns the plain-English reason live relay control is unavailable for a connection type, family, or board revision.
    public static string GetLiveRelaysUnavailableNote(
        string? connType,
        string? systemFamily = null,
        string? liveRelaysReason = null)
    {
        if (string.Equals(liveRelaysReason, "boardRevision", StringComparison.Ordinal))
        {
            return BoardRevisionLiveRelaysUnavailableNote;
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

        return LiveRelaysUnavailableNote;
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

    /// <summary>The option for a known type; unknown types fall back to the DKS Cellular defaults.</summary>
    public static ConnTypeOption GetOption(string? connType)
    {
        var value = Normalize(connType);
        foreach (var option in Options)
        {
            if (option.Value == value)
            {
                return option;
            }
        }

        return Options[0];
    }

    /// <summary>Display name; an unknown type shows its raw name.</summary>
    public static string GetLabel(string? connType) =>
        IsKnown(connType) ? GetOption(connType).Label : Normalize(connType);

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

    /// <summary>Auto-formats an 8-character claim code as <c>XXXX-XXXX</c> (letters and digits only, upper case).</summary>
    public static string FormatClaimCode(string? raw)
    {
        var clean = new string((raw ?? string.Empty).Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
        if (clean.Length > 8)
        {
            clean = clean[..8];
        }

        return clean.Length > 4 ? $"{clean[..4]}-{clean[4..]}" : clean;
    }

    /// <summary>True for a full <c>XXXX-XXXX</c> claim code in Crockford Base32 (no I, L, O or U).</summary>
    public static bool IsValidClaimCode(string? code) =>
        code is { Length: 9 }
        && code[4] == '-'
        && code.Where((_, i) => i != 4).All(c => char.IsAsciiDigit(c) || (c is >= 'A' and <= 'Z' && c is not ('I' or 'L' or 'O' or 'U')));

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

    public static string GetDescription(string? connType) => GetOption(connType).Description;

    public static int IndexOf(string? connType) => IndexOf(Options, connType);

    /// <summary>
    /// Capabilities from the server when present, otherwise derived from the connection type
    /// (older servers send neither and get the DKS Cellular defaults).
    /// </summary>
    public static GateCapabilities ResolveCapabilities(string? connType, GateCapabilities? capabilities)
    {
        if (capabilities is not null)
        {
            if (IsClient(connType) && (capabilities.LiveRelays || capabilities.ServerInitiated))
            {
                return capabilities with { LiveRelays = false, ServerInitiated = false };
            }

            return capabilities;
        }

        return GetOption(connType).DefaultCapabilities;
    }

    public static bool SupportsLiveRelays(string? connType, GateCapabilities? capabilities) =>
        ResolveCapabilities(connType, capabilities).LiveRelays;

    public static bool SupportsLiveRelays(GateInfoDto? gate) =>
        gate is null || SupportsLiveRelays(gate.ConnType, gate.Capabilities);

    public static bool SupportsLiveRelays(PortalGateDto? gate) =>
        gate is null || SupportsLiveRelays(gate.ConnType, gate.Capabilities);

    public static bool SupportsServerInitiated(string? connType, GateCapabilities? capabilities = null) =>
        ResolveCapabilities(connType, capabilities).ServerInitiated;

    public static bool SupportsServerInitiated(GateInfoDto? gate) =>
        gate is null || SupportsServerInitiated(gate.ConnType, gate.Capabilities);

    public static bool SupportsServerInitiated(GateLoginDto? login) =>
        login is null || SupportsServerInitiated(login.ConnType, login.Capabilities);

    public static bool UsesFullImageSync(GateInfoDto? gate) =>
        gate is not null && ResolveCapabilities(gate.ConnType, gate.Capabilities).FullImageSync;
}
