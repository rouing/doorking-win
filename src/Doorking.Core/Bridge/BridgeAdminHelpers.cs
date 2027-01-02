using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.Bridge;

/// <summary>Detected USB LoRa DTU transceiver attached to the Serial Bridge's USB-A port.</summary>
public enum UsbRadioKind
{
    /// <summary>Silicon Labs CP210x (<c>10c4:ea60</c>) — DSD TECH SH-L1A E220 USB.</summary>
    ShL1a,

    /// <summary>WCH CH343 (<c>1a86:55d3</c>) — Waveshare USB-TO-LoRa-LF / HF.</summary>
    Waveshare,
}

public sealed record E220Preset(
    int BaudIdx = 4,
    int ParityIdx = 0,
    int AirRateIdx = 5,
    int PacketSizeIdx = 0,
    int PowerIdx = 0,
    bool RssiByte = false,
    bool FixedMode = false,
    bool ChannelRssi = false);

public sealed record E220BandInfo(string Label, int MaxChannel, int StepKhz);

public sealed record RadioFieldSpec(string Key, string AtName, string Label, int Min, int Max);

public abstract record Rc9CommandValidation(string Normalized)
{
    public sealed record Valid(string Normalized) : Rc9CommandValidation(Normalized);
    public sealed record Invalid(string Normalized, string Reason) : Rc9CommandValidation(Normalized);
}

public sealed record BridgeRadioSettingsDiff(BridgeRadioUpdateRequest Diff, int Count)
{
    public bool TooMany => Count > BridgeAdminHelpers.MaxRadioCommands;
}

public sealed record Rc9BatchValidation(
    IReadOnlyList<string> Commands,
    IReadOnlyDictionary<int, string> Errors,
    string? ListError)
{
    public bool Valid => ListError is null && Errors.Count == 0;
}

/// <summary>
/// Pure helper functions, validation rules, E220 lookup tables, and per-bridge WebSocket lock registry
/// matching <c>api/src/bridge-admin.ts</c>, <c>DKS-RS232-USB-BRIDGE/main/dks_admin_req.h</c>, and <c>admin_req.c</c>.
/// </summary>
public static partial class BridgeAdminHelpers
{
    public const long RtcEpochMin = 1_700_000_000L;
    public const long RtcEpochMax = 4_102_444_800L;
    public const int LogTagMaxLength = 31;
    public const int MaxRadioCommands = 8;
    public const int Rc9BudgetBaseMs = 9100; // 7300 ms base + 1800 ms echo confirm
    public const int Rc9BudgetLongMs = 2000; // AT+VER, AT+HELP
    public const int Rc9BudgetStdMs = 1000;
    public const int Rc9BudgetMaxMs = 20000;

    public const string E220NoReplyGuidance =
        "The SH-L1A radio module did not reply. Flip the hardware M0=1 / M1=1 slide switch into Config mode, confirm USB/UART seating, and try again.";

    public const string E220KeyHelperCopy = "Leave blank to keep existing key, or enter 0 to clear";

    public static IReadOnlyList<string> BridgeLogLevels { get; } =
        ["none", "error", "warn", "info", "debug", "verbose"];

    public static IReadOnlyList<string> BridgeLogTagPresets { get; } =
        ["*", "ws_link", "ota_mgr", "wifi_mgr", "eh_host_feat_rpc"];

    public static IReadOnlyList<int> E220BaudOptions { get; } =
        [1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200];

    public static IReadOnlyList<string> E220ParityOptions { get; } =
        ["8N1", "8O1", "8E1", "8N1 (alt)"];

    public static IReadOnlyList<string> E220AirRateOptions { get; } =
    [
        "2.4 Kbps (0)",
        "2.4 Kbps (1)",
        "2.4 Kbps",
        "4.8 Kbps",
        "9.6 Kbps",
        "19.2 Kbps",
        "38.4 Kbps",
        "62.5 Kbps",
    ];

    public static IReadOnlyList<int> E220PacketSizeOptions { get; } = [200, 128, 64, 32];

    public static IReadOnlyList<int> E220WorCycleOptions { get; } =
        [500, 1000, 1500, 2000, 2500, 3000, 3500, 4000];

    public static E220Preset E220DoorKingPreset { get; } = new();

    public static IReadOnlyList<RadioFieldSpec> RadioFieldSpecs { get; } =
    [
        new("sf", "SF", "Spreading factor (SF)", 7, 12),
        new("bw", "BW", "Bandwidth (BW)", 0, 2),
        new("cr", "CR", "Coding rate (CR)", 1, 4),
        new("pwr", "PWR", "Power (PWR)", 10, 22),
        new("netId", "NETID", "Network ID (NETID)", 0, 255),
        new("txCh", "TXCH", "TX channel (TXCH)", 0, 81),
        new("rxCh", "RXCH", "RX channel (RXCH)", 0, 81),
        new("addr", "ADDR", "Address (ADDR)", 0, 65535),
        new("lbt", "LBT", "Listen before talk (LBT)", 0, 1),
        new("key", "KEY", "Key (KEY)", 0, 0),
    ];

    private static readonly Dictionary<string, (int Min, int Max)> Rc9SetRanges = new(StringComparer.Ordinal)
    {
        ["SF"] = (7, 12),
        ["BW"] = (0, 2),
        ["CR"] = (1, 4),
        ["PWR"] = (10, 22),
        ["NETID"] = (0, 255),
        ["LBT"] = (0, 1),
        ["MODE"] = (1, 1),
        ["TXCH"] = (0, 81),
        ["RXCH"] = (0, 81),
        ["RSSI"] = (0, 0),
        ["ADDR"] = (0, 65535),
        ["KEY"] = (0, 0),
    };

    private static readonly HashSet<string> Rc9QueryNames = new(StringComparer.Ordinal)
    {
        "SF", "BW", "CR", "PWR", "NETID", "LBT", "MODE", "TXCH", "RXCH", "RSSI", "ADDR", "KEY", "COMM", "BAUD",
    };

    private static readonly HashSet<string> Rc9BareNames = new(StringComparer.Ordinal) { "VER", "HELP" };

    [GeneratedRegex(@"^\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex PlainDecRegex();

    [GeneratedRegex(@"^(0|[1-9]\d*)$", RegexOptions.CultureInvariant)]
    private static partial Regex StrictDecRegex();

    [GeneratedRegex(@"^[a-z0-9-]{1,32}$", RegexOptions.CultureInvariant)]
    private static partial Regex BridgeHostnameRegex();

    [GeneratedRegex(@"^[a-zA-Z0-9.-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex HostOrIpStringRegex();

    [GeneratedRegex(@"^[A-Z0-9+=?"",]+$", RegexOptions.CultureInvariant)]
    private static partial Regex Rc9AllowedCharsRegex();

    [GeneratedRegex(@"^ATE[01]?$", RegexOptions.CultureInvariant)]
    private static partial Regex AteRegex();

    // --- USB Radio Detection ---

    /// <summary>
    /// Identifies the connected USB DTU transceiver from <see cref="BridgeSerialStatus"/>.
    /// Returns <see langword="null"/> when <c>!serial.Ready</c> or VID:PID is unknown.
    /// </summary>
    public static UsbRadioKind? DetectUsbRadioKind(BridgeSerialStatus? serial) => serial switch
    {
        { Ready: true, UsbVid: "10c4", UsbPid: "ea60" } => UsbRadioKind.ShL1a,
        { Ready: true, UsbVid: "1a86", UsbPid: "55d3" } => UsbRadioKind.Waveshare,
        _ => null,
    };

    // --- Network & Server Config Validation & Diff ---

    // Static provisioning requires an IP and mask; the gateway and DNS are optional.
    public static string? ValidateProvisioningConfig(BridgeConfigureRequest request)
    {
        if (request.ServerHost is { } host && !IsValidBridgeServerHost(host))
        {
            return "Enter a valid server hostname (optional :443 only).";
        }

        if (request.EthUseStatic != true)
        {
            return null;
        }

        if (!IsValidStrictIpv4(request.EthIp)) return "Enter a valid IPv4 static IP.";
        if (!IsValidStrictIpv4(request.EthNetmask)) return "Enter a valid IPv4 netmask.";
        if (!string.IsNullOrEmpty(request.EthGateway) && !IsValidStrictIpv4(request.EthGateway))
            return "Enter a valid IPv4 gateway.";
        if (!string.IsNullOrEmpty(request.EthDns) && !IsValidStrictIpv4(request.EthDns))
            return "Enter a valid IPv4 DNS server.";
        return null;
    }

    /// <summary>Strict dotted-quad IPv4 check rejecting leading zeros such as <c>"01"</c>.</summary>
    public static bool IsValidStrictIpv4(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        var parts = trimmed.Split('.');
        if (parts.Length != 4)
        {
            return false;
        }

        foreach (var part in parts)
        {
            if (part.Length is 0 or > 3 || !part.All(char.IsAsciiDigit))
            {
                return false;
            }

            if (part.Length > 1 && part[0] == '0')
            {
                return false;
            }

            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var octet) || octet is < 0 or > 255)
            {
                return false;
            }
        }

        return true;
    }

    // DC-1 counts the host before stripping a trailing dot and only permits explicit port 443.
    public static bool IsValidBridgeServerHost(string? value) => TryGetBridgeHostname(value.AsSpan().Trim(), out _);

    public static string? NormalizeBridgeHost(string? raw) =>
        TryGetBridgeHostname(raw.AsSpan().Trim(), out var hostname)
            ? hostname.ToString().ToLowerInvariant()
            : null;

    private static bool TryGetBridgeHostname(ReadOnlySpan<char> authority, out ReadOnlySpan<char> hostname)
    {
        hostname = default;
        if (authority.Length is 0 or > 131)
        {
            return false;
        }

        var colon = authority.IndexOf(':');
        if (colon >= 0 && !authority[(colon + 1)..].SequenceEqual("443"))
        {
            return false;
        }

        var host = colon < 0 ? authority : authority[..colon];
        if (host.Length is 0 or > 127)
        {
            return false;
        }

        if (host.Length > 1 && host[^1] == '.')
        {
            host = host[..^1];
        }

        if (host[0] is '.' or '-' || host[^1] is '.' or '-' || host.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var character in host)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-'))
            {
                return false;
            }
        }

        hostname = host;
        return true;
    }

    public static BridgeConfigureRequest ForDirectProvisioning(BridgeConfigureRequest request)
    {
        if (request.ServerHost is not { } host)
        {
            return request;
        }

        if (NormalizeBridgeHost(host) is not { } normalized)
        {
            throw new BridgeLanException("invalid_server_host", "serverHost");
        }

        return request with { ServerHost = normalized };
    }

    private static bool IsValidBridgeLabel(string value) =>
        BridgeHostnameRegex().IsMatch(value) && value[0] != '-' && value[^1] != '-';

    private static bool IsValidHostString(string value) =>
        HostOrIpStringRegex().IsMatch(value)
        && value[0] != '.'
        && value[^1] != '.'
        && value[0] != '-'
        && value[^1] != '-';

    /// <summary>
    /// Validates Network &amp; Server configuration draft fields against firmware <c>dks_admin_req.h</c> / <c>admin_req.c</c> bounds.
    /// </summary>
    public static Dictionary<string, string> ValidateConfigDraft(BridgeAdminConfig draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);

        var hostname = (draft.Hostname ?? string.Empty).Trim();
        if (!IsValidBridgeLabel(hostname))
        {
            errors["hostname"] = "Use 1 to 32 lowercase letters, digits, or hyphens (no leading/trailing hyphen).";
        }

        if (!IsValidBridgeServerHost(draft.ServerHost))
        {
            errors["serverHost"] = "Enter a valid server hostname (optional :443 only).";
        }

        if (draft.NetMode is not ("dhcp" or "static"))
        {
            errors["netMode"] = "Network mode must be dhcp or static.";
        }

        if (draft.NetMode == "static")
        {
            var ip = (draft.Ip ?? string.Empty).Trim();
            var mask = (draft.Mask ?? string.Empty).Trim();
            var gw = (draft.Gw ?? string.Empty).Trim();
            var dns = (draft.Dns ?? string.Empty).Trim();

            if (ip.Length == 0)
            {
                errors["ip"] = "A static address needs an IP address.";
            }
            else if (!IsValidStrictIpv4(ip))
            {
                errors["ip"] = "Enter an IPv4 address such as 192.0.2.10.";
            }

            if (mask.Length == 0)
            {
                errors["mask"] = "A static address needs a netmask.";
            }
            else if (!IsValidStrictIpv4(mask))
            {
                errors["mask"] = "Enter a netmask such as 255.255.255.0.";
            }

            if (gw.Length > 0 && !IsValidStrictIpv4(gw))
            {
                errors["gw"] = "Enter a valid IPv4 gateway address.";
            }

            if (dns.Length > 0 && !IsValidStrictIpv4(dns))
            {
                errors["dns"] = "Enter a valid IPv4 DNS address.";
            }
        }

        var mdnsHostname = draft.MdnsHostname?.Trim();
        if (!string.IsNullOrEmpty(mdnsHostname) && !IsValidBridgeLabel(mdnsHostname))
        {
            errors["mdnsHostname"] = "Use 1 to 32 lowercase letters, digits, or hyphens (no leading/trailing hyphen).";
        }

        var dnsPrimary = (draft.DnsPrimary ?? string.Empty).Trim();
        var dnsBackup = (draft.DnsBackup ?? string.Empty).Trim();
        if (dnsPrimary.Length > 0 && !IsValidStrictIpv4(dnsPrimary))
        {
            errors["dnsPrimary"] = "Enter an IPv4 address such as 1.1.1.1.";
        }

        if (dnsBackup.Length > 0)
        {
            if (!IsValidStrictIpv4(dnsBackup))
            {
                errors["dnsBackup"] = "Enter an IPv4 address such as 8.8.8.8.";
            }
            else if (dnsPrimary.Length == 0)
            {
                errors["dnsBackup"] = "Backup DNS requires a primary DNS address.";
            }
        }

        if (draft.EthPhyMode is int phyMode && phyMode is < 0 or > 4)
        {
            errors["ethPhyMode"] = "Select a valid Ethernet PHY mode.";
        }

        if (draft.WatchdogTimeoutS is int wdt && wdt is < 120 or > 3600)
        {
            errors["watchdogTimeoutS"] = "Watchdog timeout must be from 120 to 3600 seconds.";
        }

        var ntpServer = draft.NtpServer?.Trim();
        if (!string.IsNullOrEmpty(ntpServer) && !IsValidHostString(ntpServer))
        {
            errors["ntpServer"] = "Enter a valid NTP server hostname or IP (1 to 64 characters).";
        }

        if (draft.Timezone is { } rawTz)
        {
            var tz = rawTz.Trim();
            if (tz.Length is 0 or > 63 || tz.Any(c => c <= 0x20 || c >= 0x7F))
            {
                errors["timezone"] = "Timezone must be 1 to 63 non-whitespace printable ASCII characters.";
            }
        }

        var syslogHost = (draft.SyslogHost ?? string.Empty).Trim();
        if (draft.SyslogEnabled == true && syslogHost.Length == 0)
        {
            errors["syslogHost"] = "Syslog host is required when Syslog is enabled.";
        }
        else if (syslogHost.Length > 0 && !IsValidHostString(syslogHost))
        {
            errors["syslogHost"] = "Enter a valid Syslog host or IP (1 to 64 characters).";
        }

        if (draft.SyslogPort is int port && port is < 1 or > 65535)
        {
            errors["syslogPort"] = "Syslog port must be from 1 to 65535.";
        }

        return errors;
    }

    /// <summary>
    /// Computes changed-only fields for <c>PUT /api/gates/:phone/bridges/:id/config</c>.
    /// Canonicalizes on <c>netMode</c>/<c>ip</c>/<c>mask</c>/<c>gw</c>/<c>dns</c>, never emits <c>wifi*</c> or
    /// <c>ipv4Mode</c>, and always includes <c>ip</c> and <c>mask</c> when switching <c>netMode</c> to <c>"static"</c>.
    /// </summary>
    public static BridgeAdminConfigUpdate BuildConfigDiff(BridgeAdminConfig current, BridgeAdminConfig draft)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(draft);

        var nextHost = (draft.Hostname ?? string.Empty).Trim();
        var hostname = nextHost != current.Hostname ? nextHost : null;
        var netMode = draft.NetMode != current.NetMode ? draft.NetMode : null;

        string? ip = null;
        string? mask = null;
        string? gw = null;
        string? dns = null;
        if (draft.NetMode == "static")
        {
            var switchingToStatic = netMode == "static";
            var nextIp = (draft.Ip ?? string.Empty).Trim();
            var nextMask = (draft.Mask ?? string.Empty).Trim();
            var nextGw = (draft.Gw ?? string.Empty).Trim();
            var nextDns = (draft.Dns ?? string.Empty).Trim();

            if (switchingToStatic || nextIp != current.Ip)
            {
                ip = nextIp;
            }

            if (switchingToStatic || nextMask != current.Mask)
            {
                mask = nextMask;
            }

            if (nextGw != (current.Gw ?? string.Empty).Trim() || (switchingToStatic && nextGw.Length > 0))
            {
                gw = nextGw;
            }

            if (nextDns != (current.Dns ?? string.Empty).Trim() || (switchingToStatic && nextDns.Length > 0))
            {
                dns = nextDns;
            }
        }

        var nextServerHost = NormalizeBridgeHost(draft.ServerHost);
        var currentServerHost = NormalizeBridgeHost(current.ServerHost);
        var serverHost = nextServerHost is not null && nextServerHost != currentServerHost
            ? nextServerHost
            : null;

        var mdnsEnabled = draft.MdnsEnabled is { } me && me != current.MdnsEnabled ? me : (bool?)null;
        var nextMdnsHost = draft.MdnsHostname?.Trim();
        var mdnsHostname = nextMdnsHost is not null && nextMdnsHost != (current.MdnsHostname ?? string.Empty).Trim()
            ? nextMdnsHost
            : null;
        var nextDnsPrimary = draft.DnsPrimary?.Trim();
        var dnsPrimary = nextDnsPrimary is not null && nextDnsPrimary != (current.DnsPrimary ?? string.Empty).Trim()
            ? nextDnsPrimary
            : null;
        var nextDnsBackup = draft.DnsBackup?.Trim();
        var dnsBackup = nextDnsBackup is not null && nextDnsBackup != (current.DnsBackup ?? string.Empty).Trim()
            ? nextDnsBackup
            : null;
        var ethPhyMode = draft.EthPhyMode is { } epm && epm != current.EthPhyMode ? epm : (int?)null;
        var watchdogEnabled = draft.WatchdogEnabled is { } we && we != current.WatchdogEnabled ? we : (bool?)null;
        var watchdogTimeoutS = draft.WatchdogTimeoutS is { } wt && wt != current.WatchdogTimeoutS ? wt : (int?)null;
        var ntpEnabled = draft.NtpEnabled is { } ne && ne != current.NtpEnabled ? ne : (bool?)null;
        var nextNtpServer = draft.NtpServer?.Trim();
        var ntpServer = nextNtpServer is not null && nextNtpServer != (current.NtpServer ?? string.Empty).Trim()
            ? nextNtpServer
            : null;
        var nextTimezone = draft.Timezone?.Trim();
        var timezone = nextTimezone is not null && nextTimezone != (current.Timezone ?? string.Empty).Trim()
            ? nextTimezone
            : null;
        var syslogEnabled = draft.SyslogEnabled is { } se && se != current.SyslogEnabled ? se : (bool?)null;
        var nextSyslogHost = draft.SyslogHost?.Trim();
        var syslogHost = nextSyslogHost is not null && nextSyslogHost != (current.SyslogHost ?? string.Empty).Trim()
            ? nextSyslogHost
            : null;
        var syslogPort = draft.SyslogPort is { } sp && sp != current.SyslogPort ? sp : (int?)null;

        return new BridgeAdminConfigUpdate
        {
            Hostname = hostname,
            NetMode = netMode,
            Ip = ip,
            Mask = mask,
            Gw = gw,
            Dns = dns,
            ServerHost = serverHost,
            MdnsEnabled = mdnsEnabled,
            MdnsHostname = mdnsHostname,
            DnsPrimary = dnsPrimary,
            DnsBackup = dnsBackup,
            EthPhyMode = ethPhyMode,
            WatchdogEnabled = watchdogEnabled,
            WatchdogTimeoutS = watchdogTimeoutS,
            NtpEnabled = ntpEnabled,
            NtpServer = ntpServer,
            Timezone = timezone,
            SyslogEnabled = syslogEnabled,
            SyslogHost = syslogHost,
            SyslogPort = syslogPort,
        };
    }

    /// <summary>True when <paramref name="diff"/> has no changed fields.</summary>
    public static bool IsConfigDiffEmpty(BridgeAdminConfigUpdate diff)
    {
        ArgumentNullException.ThrowIfNull(diff);
        return diff.Hostname is null
            && diff.NetMode is null
            && diff.Ip is null
            && diff.Mask is null
            && diff.Gw is null
            && diff.Dns is null
            && diff.ServerHost is null
            && diff.MdnsEnabled is null
            && diff.MdnsHostname is null
            && diff.DnsPrimary is null
            && diff.DnsBackup is null
            && diff.EthPhyMode is null
            && diff.WatchdogEnabled is null
            && diff.WatchdogTimeoutS is null
            && diff.NtpEnabled is null
            && diff.NtpServer is null
            && diff.Timezone is null
            && diff.SyslogEnabled is null
            && diff.SyslogHost is null
            && diff.SyslogPort is null;
    }

    /// <summary>True when <paramref name="diff"/> includes any field that triggers a bridge restart + 300 s auto-revert trial.</summary>
    public static bool ConfigDiffNeedsRestart(BridgeAdminConfigUpdate diff)
    {
        ArgumentNullException.ThrowIfNull(diff);
        return diff.Hostname is not null
            || diff.MdnsEnabled is not null
            || diff.MdnsHostname is not null
            || diff.NetMode is not null
            || diff.Ip is not null
            || diff.Mask is not null
            || diff.Gw is not null
            || diff.ServerHost is not null;
    }

    // --- Standalone Device Admin Validators ---

    /// <summary>Validates an RTC epoch in seconds against firmware bounds (<c>1700000000L..4102444800L</c>). Returns null if valid.</summary>
    public static string? ValidateRtcEpoch(long epoch) =>
        epoch is >= RtcEpochMin and <= RtcEpochMax
            ? null
            : $"RTC epoch must be between {RtcEpochMin} and {RtcEpochMax}.";

    /// <summary>Validates an ESP-IDF runtime log level tag (<c>1..31</c> printable ASCII chars). Returns null if valid.</summary>
    public static string? ValidateLogLevelTag(string? tag)
    {
        var trimmed = (tag ?? string.Empty).Trim();
        if (trimmed.Length is 0 or > LogTagMaxLength)
        {
            return $"Log tag must be 1 to {LogTagMaxLength} characters.";
        }

        if (trimmed.Any(c => c < 0x20 || c > 0x7E))
        {
            return "Log tag must contain printable ASCII characters only.";
        }

        return null;
    }

    // --- E220 LoRa Radio Helpers (DSD TECH SH-L1A) ---

    public static IReadOnlyList<int> GetE220PowerOptions(int capDbm) =>
        capDbm >= 30 ? [30, 27, 24, 21] : [22, 17, 13, 10];

    public static E220BandInfo GetE220BandInfo(int bandCode, int? freqKhz = null)
    {
        if ((freqKhz is >= 800_000) || bandCode is 11 or 915 or 868 or 900 or 3)
        {
            return new E220BandInfo("915 MHz", MaxChannel: 81, StepKhz: 1000);
        }

        if ((freqKhz is >= 200_000 and < 350_000) || bandCode is 230 or 2)
        {
            return new E220BandInfo("230 MHz", MaxChannel: 64, StepKhz: 250);
        }

        return new E220BandInfo("433/470 MHz", MaxChannel: 83, StepKhz: 1000);
    }

    public static int ComputeE220FreqKhz(BridgeE220Config config, int channel)
    {
        ArgumentNullException.ThrowIfNull(config);
        var stepKhz = GetE220BandInfo(config.BandCode, config.FreqKhz).StepKhz;
        var baseKhz = config.FreqKhz - config.Channel * stepKhz;
        return baseKhz + channel * stepKhz;
    }

    public static BridgeE220WriteRequest ToWriteRequest(BridgeE220Config config, int? key = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new BridgeE220WriteRequest
        {
            Address = config.Address,
            BaudIdx = config.BaudIdx,
            ParityIdx = config.ParityIdx,
            AirRateIdx = config.AirRateIdx,
            PacketSizeIdx = config.PacketSizeIdx,
            ChannelRssi = config.ChannelRssi,
            PowerIdx = config.PowerIdx,
            Channel = config.Channel,
            RssiByte = config.RssiByte,
            FixedMode = config.FixedMode,
            Lbt = config.Lbt,
            WorTx = config.WorTx,
            WorCycleIdx = config.WorCycleIdx,
            Key = key,
        };
    }

    /// <summary>Applies the DoorKing 19200 preset while preserving <c>Address</c>, <c>Channel</c>, <c>Lbt</c>, <c>WorTx</c>, <c>WorCycleIdx</c>, and <c>Key</c>.</summary>
    public static BridgeE220WriteRequest ApplyDoorKingE220Preset(BridgeE220WriteRequest draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft with
        {
            BaudIdx = E220DoorKingPreset.BaudIdx,
            ParityIdx = E220DoorKingPreset.ParityIdx,
            AirRateIdx = E220DoorKingPreset.AirRateIdx,
            PacketSizeIdx = E220DoorKingPreset.PacketSizeIdx,
            PowerIdx = E220DoorKingPreset.PowerIdx,
            RssiByte = E220DoorKingPreset.RssiByte,
            FixedMode = E220DoorKingPreset.FixedMode,
            ChannelRssi = E220DoorKingPreset.ChannelRssi,
        };
    }

    public static bool MatchesDoorKingE220Preset(BridgeE220WriteRequest draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.BaudIdx == E220DoorKingPreset.BaudIdx
            && draft.ParityIdx == E220DoorKingPreset.ParityIdx
            && draft.AirRateIdx == E220DoorKingPreset.AirRateIdx
            && draft.PacketSizeIdx == E220DoorKingPreset.PacketSizeIdx
            && draft.PowerIdx == E220DoorKingPreset.PowerIdx
            && draft.RssiByte == E220DoorKingPreset.RssiByte
            && draft.FixedMode == E220DoorKingPreset.FixedMode
            && draft.ChannelRssi == E220DoorKingPreset.ChannelRssi;
    }

    public static Dictionary<string, string> ValidateE220Draft(
        BridgeE220WriteRequest draft,
        int maxChannel,
        string? keyText)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);

        if (draft.Address is < 0 or > 65535)
        {
            errors["address"] = "Address must be from 0 to 65535.";
        }

        if (draft.Channel < 0 || draft.Channel > maxChannel)
        {
            errors["channel"] = $"Channel must be from 0 to {maxChannel}.";
        }

        if (draft.BaudIdx is < 0 or > 7)
        {
            errors["baudIdx"] = "Select a valid UART baud rate.";
        }

        if (draft.ParityIdx is < 0 or > 3)
        {
            errors["parityIdx"] = "Select a valid UART parity.";
        }

        if (draft.AirRateIdx is < 0 or > 7)
        {
            errors["airRateIdx"] = "Select a valid air data rate.";
        }

        if (draft.PacketSizeIdx is < 0 or > 3)
        {
            errors["packetSizeIdx"] = "Select a valid packet size.";
        }

        if (draft.PowerIdx is < 0 or > 3)
        {
            errors["powerIdx"] = "Select a valid transmit power.";
        }

        if (draft.WorCycleIdx is < 0 or > 7)
        {
            errors["worCycleIdx"] = "Select a valid WOR cycle.";
        }

        var trimmedKey = (keyText ?? string.Empty).Trim();
        if (trimmedKey.Length > 0)
        {
            if (!PlainDecRegex().IsMatch(trimmedKey)
                || !int.TryParse(trimmedKey, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                || parsed is < 0 or > 65535)
            {
                errors["key"] = "Key must be from 0 to 65535.";
            }
        }

        return errors;
    }

    /// <summary>Builds a <see cref="BridgeE220WriteRequest"/> omitting <c>Key</c> when <paramref name="keyText"/> is blank.</summary>
    public static BridgeE220WriteRequest BuildE220WriteRequest(BridgeE220WriteRequest draft, string? keyText)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var trimmedKey = (keyText ?? string.Empty).Trim();
        int? key = trimmedKey.Length == 0
            ? null
            : int.TryParse(trimmedKey, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : null;
        return draft with { Key = key };
    }

    /// <summary>True when <paramref name="ex"/> represents the firmware's <c>e220_no_reply</c> error.</summary>
    public static bool IsE220NoReply(Exception? ex)
    {
        if (ex is null)
        {
            return false;
        }

        if (ex is BridgeLanException lan && string.Equals(lan.Code, "e220_no_reply", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (ex is DoorkingApiException api && IsE220NoReply(api.ErrorResponse?.Error))
        {
            return true;
        }

        return IsE220NoReply(ex.Message);
    }

    public static bool IsE220NoReply(string? codeOrMessage) =>
        !string.IsNullOrEmpty(codeOrMessage)
        && codeOrMessage.Contains("e220_no_reply", StringComparison.OrdinalIgnoreCase);

    // --- Waveshare RC-9 AT Command Validation ---

    public static Rc9CommandValidation ValidateRc9AtCommand(string? raw)
    {
        var trimmed = (raw ?? string.Empty).Trim();
        var normalized = trimmed.ToUpperInvariant();
        if (normalized.Length == 0)
        {
            return new Rc9CommandValidation.Invalid(normalized, "Command cannot be empty.");
        }

        if (trimmed.Contains('\r') || trimmed.Contains('\n'))
        {
            return new Rc9CommandValidation.Invalid(normalized, "Commands must not contain CR or LF.");
        }

        if (normalized.Length > 48)
        {
            return new Rc9CommandValidation.Invalid(normalized, "Command must be at most 48 characters.");
        }

        if (!Rc9AllowedCharsRegex().IsMatch(normalized))
        {
            return new Rc9CommandValidation.Invalid(normalized, "Only A-Z, 0-9, +, =, ?, \", and , are allowed.");
        }

        if (normalized.Contains("+++", StringComparison.Ordinal))
        {
            return new Rc9CommandValidation.Invalid(normalized, "+++ is reserved for firmware-managed AT entry.");
        }

        if (normalized is "EXIT" or "AT+EXIT")
        {
            return new Rc9CommandValidation.Invalid(normalized, "AT+EXIT is managed automatically by the bridge.");
        }

        if (normalized is "ATE" or "AT+ATE" || AteRegex().IsMatch(normalized))
        {
            return new Rc9CommandValidation.Invalid(normalized, "ATE toggles echo and is managed by the bridge profile.");
        }

        if (normalized is "ALLP" or "AT+ALLP" || normalized.StartsWith("AT+ALLP=", StringComparison.Ordinal))
        {
            return new Rc9CommandValidation.Invalid(normalized, "AT+ALLP changes baud rate and mode at once, which can lose the stick.");
        }

        if (normalized is "RESTORE" or "AT+RESTORE")
        {
            return new Rc9CommandValidation.Invalid(normalized, "AT+RESTORE resets the stick to 115200 baud, which loses the bridge link.");
        }

        if (normalized == "AT+BAUD" || normalized.StartsWith("AT+BAUD=", StringComparison.Ordinal))
        {
            return new Rc9CommandValidation.Invalid(normalized, "AT+BAUD cannot be changed; the bridge requires 19200 baud.");
        }

        if (normalized == "REBOOT" || normalized.StartsWith("AT+REBOOT", StringComparison.Ordinal))
        {
            return new Rc9CommandValidation.Invalid(normalized, "AT+REBOOT resets the stick and is not allowed.");
        }

        if (normalized == "PORT" || normalized.StartsWith("AT+PORT", StringComparison.Ordinal))
        {
            return new Rc9CommandValidation.Invalid(normalized, "AT+PORT switches the stick interface and is not allowed.");
        }

        if (!normalized.StartsWith("AT+", StringComparison.Ordinal))
        {
            return new Rc9CommandValidation.Invalid(normalized, "Command must use the AT+<NAME> form.");
        }

        var rest = normalized[3..];
        if (rest.EndsWith('?'))
        {
            var queryName = rest[..^1];
            return Rc9QueryNames.Contains(queryName)
                ? new Rc9CommandValidation.Valid(normalized)
                : new Rc9CommandValidation.Invalid(normalized, $"AT+{queryName}? is not an allowed query command.");
        }

        var eqIdx = rest.IndexOf('=');
        if (eqIdx < 0)
        {
            return Rc9BareNames.Contains(rest)
                ? new Rc9CommandValidation.Valid(normalized)
                : new Rc9CommandValidation.Invalid(normalized, $"AT+{rest} is not an allowed bare command.");
        }

        var name = rest[..eqIdx];
        var value = rest[(eqIdx + 1)..];
        if (name == "COMM")
        {
            return value == "\"8N1\""
                ? new Rc9CommandValidation.Valid(normalized)
                : new Rc9CommandValidation.Invalid(normalized, "AT+COMM only allows \"8N1\".");
        }

        if (!Rc9SetRanges.TryGetValue(name, out var range))
        {
            return new Rc9CommandValidation.Invalid(normalized, $"AT+{name}= is not in the RC-9 allow-list.");
        }

        if (!StrictDecRegex().IsMatch(value)
            || !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var num)
            || num < range.Min
            || num > range.Max)
        {
            var reason = range.Min == range.Max
                ? $"{name} must be {range.Min}."
                : $"{name} must be from {range.Min} to {range.Max}.";
            return new Rc9CommandValidation.Invalid(normalized, reason);
        }

        return new Rc9CommandValidation.Valid(normalized);
    }

    // Omits unset and unchanged fields; each remaining field consumes one AT command.
    public static BridgeRadioSettingsDiff BuildRadioSettingsDiff(BridgeRadioSettings? current, BridgeRadioSettings draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var count = 0;
        int? Changed(int? previous, int? next)
        {
            if (next is null || next == previous)
            {
                return null;
            }

            count++;
            return next;
        }

        var diff = new BridgeRadioUpdateRequest
        {
            Sf = Changed(current?.Sf, draft.Sf),
            Bw = Changed(current?.Bw, draft.Bw),
            Cr = Changed(current?.Cr, draft.Cr),
            Pwr = Changed(current?.Pwr, draft.Pwr),
            NetId = Changed(current?.NetId, draft.NetId),
            TxCh = Changed(current?.TxCh, draft.TxCh),
            RxCh = Changed(current?.RxCh, draft.RxCh),
            Addr = Changed(current?.Addr, draft.Addr),
            Lbt = Changed(current?.Lbt, draft.Lbt),
            Key = Changed(current?.Key, draft.Key),
        };
        return new BridgeRadioSettingsDiff(diff, count);
    }

    // Checks the command limit and marks invalid commands by index among nonblank lines.
    public static Rc9BatchValidation ValidateRc9AtCommands(IReadOnlyList<string> rawLines)
    {
        ArgumentNullException.ThrowIfNull(rawLines);
        var commands = new List<string>(rawLines.Count);
        var errors = new Dictionary<int, string>();
        var totalMs = Rc9BudgetBaseMs;
        foreach (var line in rawLines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var index = commands.Count;
            var result = ValidateRc9AtCommand(line);
            commands.Add(result.Normalized);
            switch (result)
            {
                case Rc9CommandValidation.Invalid invalid:
                    errors[index] = invalid.Reason;
                    break;
                case Rc9CommandValidation.Valid valid:
                    totalMs += valid.Normalized is "AT+VER" or "AT+HELP"
                        ? Rc9BudgetLongMs
                        : Rc9BudgetStdMs;
                    if (totalMs > Rc9BudgetMaxMs)
                    {
                        errors[index] = $"Batch exceeds the {Rc9BudgetMaxMs} ms bridge timeout budget ({totalMs} ms).";
                    }
                    break;
            }
        }

        var listError = commands.Count is >= 1 and <= MaxRadioCommands
            ? null
            : $"Send 1 to {MaxRadioCommands} commands of at most 48 characters each.";
        return new Rc9BatchValidation(commands, errors, listError);
    }
}

/// <summary>
/// Application-scoped per-bridge <see cref="SemaphoreSlim"/> serializer for operations that invoke the bridge
/// over its single-slot WebSocket admin channel. Server-only endpoints bypass this lock so polling never starves.
/// </summary>
public sealed class BridgeAdminLockRegistry : IDisposable
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    public SemaphoreSlim SemaphoreFor(string bridgeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bridgeId);
        return _locks.GetOrAdd(bridgeId, static _ => new SemaphoreSlim(1, 1));
    }

    public async Task<T> WithLockAsync<T>(string bridgeId, Func<CancellationToken, Task<T>> action, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        var sem = SemaphoreFor(bridgeId);
        await sem.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await action(ct).ConfigureAwait(false);
        }
        finally
        {
            sem.Release();
        }
    }

    /// <summary>
    /// Sends one request of <paramref name="action"/> while holding the lock. The wait can outlast the sign-in, so that is
    /// checked once the lock is held.
    /// </summary>
    public Task<T> WithLockAsync<T>(GateAction action, string bridgeId, Func<CancellationToken, Task<T>> request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(request);
        return WithLockAsync(
            bridgeId,
            token =>
            {
                action.ThrowIfSignedOut();
                return request(token);
            },
            ct);
    }

    public void Dispose()
    {
        foreach (var entry in _locks.Values)
        {
            entry.Dispose();
        }

        _locks.Clear();
    }
}
