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
    public static IReadOnlyList<ConnTypeOption> GetAvailableOptions(TransportsInfo? transports, string? currentConnType = null)
    {
        var current = string.IsNullOrWhiteSpace(currentConnType) ? null : Normalize(currentConnType);
        var available = new List<ConnTypeOption>(Options.Count);
        foreach (var option in Options)
        {
            var allowed = option.Value switch
            {
                ConnTypes.NetworkTcp => transports?.NetworkEnabled == true,
                ConnTypes.Rs232 => transports?.SerialEnabled == true,
                ConnTypes.LocalSerial => false,
                _ => true,
            };
            if (allowed || option.Value == current)
            {
                available.Add(option);
            }
        }

        return available;
    }

    public static bool IsDirect(string? connType) => GetOption(connType).IsDirect;

    public static bool IsClient(string? connType) =>
        string.Equals(Normalize(connType), ConnTypes.LocalSerial, StringComparison.Ordinal);

    public static string GetLiveRelaysUnavailableNote(string? connType) =>
        IsClient(connType) ? LocalSerialLiveRelaysUnavailableNote : LiveRelaysUnavailableNote;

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
    public static string FormatAllowedPortsHint(TransportsInfo? transports) =>
        transports is { AllowedPorts.Count: > 0 }
            ? "Allowed ports: " + string.Join(", ", transports.AllowedPorts)
            : $"Default port: {DefaultNetPort}";

    /// <summary>Returns the known wire value, or <see cref="ConnTypes.DksCellular"/> for blank or unknown input.</summary>
    public static string Normalize(string? connType)
    {
        var value = (connType ?? string.Empty).Trim();
        foreach (var option in Options)
        {
            if (string.Equals(option.Value, value, StringComparison.OrdinalIgnoreCase))
            {
                return option.Value;
            }
        }

        return ConnTypes.DksCellular;
    }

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

    public static string GetLabel(string? connType) => GetOption(connType).Label;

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
