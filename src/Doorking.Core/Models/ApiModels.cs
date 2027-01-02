using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Doorking.Core.Helpers;

namespace Doorking.Core.Models;

/// <summary>
/// Deserializes JSON strings, numbers, or booleans into a string (or null) without reflection.
/// DoorKing board responses may emit fields such as <c>securityLevel</c>, <c>floor</c>, or
/// <c>elevatorRef</c> as either JSON numbers or strings.
/// </summary>
public sealed class FlexibleStringConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.Null => null,
            JsonTokenType.String => reader.GetString(),
            JsonTokenType.Number => reader.TryGetInt64(out var intVal)
                ? intVal.ToString(CultureInfo.InvariantCulture)
                : reader.GetDouble().ToString(CultureInfo.InvariantCulture),
            JsonTokenType.True => "true",
            JsonTokenType.False => "false",
            _ => throw new JsonException($"Unexpected JSON token {reader.TokenType} for flexible string."),
        };

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            writer.WriteStringValue(value);
        }
    }
}

/// <summary>
/// Serializes <see cref="SetRelayRequest"/> to the DoorKing Fastify wire format:
/// <c>{ "&lt;relay&gt;": true|false, "holdMinutes": ..., "releaseAt": ... }</c>.
/// </summary>
public sealed class SetRelayRequestConverter : JsonConverter<SetRelayRequest>
{
    public override SetRelayRequest Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("Expected object for SetRelayRequest.");
        }

        var relay = 0;
        var active = false;
        int? holdMinutes = null;
        string? releaseAt = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                break;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                throw new JsonException("Expected property name in SetRelayRequest.");
            }

            var propName = reader.GetString() ?? string.Empty;
            reader.Read();

            if (string.Equals(propName, "holdMinutes", StringComparison.OrdinalIgnoreCase))
            {
                holdMinutes = reader.TokenType == JsonTokenType.Null ? null : reader.GetInt32();
            }
            else if (string.Equals(propName, "releaseAt", StringComparison.OrdinalIgnoreCase))
            {
                releaseAt = reader.TokenType == JsonTokenType.Null ? null : reader.GetString();
            }
            else if (int.TryParse(propName, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedRelay)
                && reader.TokenType is JsonTokenType.True or JsonTokenType.False)
            {
                relay = parsedRelay;
                active = reader.GetBoolean();
            }
            else
            {
                reader.Skip();
            }
        }

        return new SetRelayRequest(relay, active, holdMinutes, releaseAt);
    }

    public override void Write(Utf8JsonWriter writer, SetRelayRequest value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteBoolean(value.Relay.ToString(CultureInfo.InvariantCulture), value.Active);

        if (value.HoldMinutes is int holdMinutes)
        {
            writer.WriteNumber("holdMinutes", holdMinutes);
        }

        if (!string.IsNullOrWhiteSpace(value.ReleaseAt))
        {
            writer.WriteString("releaseAt", value.ReleaseAt);
        }

        writer.WriteEndObject();
    }
}

public sealed record ApiErrorResponse
{
    public string Error { get; set; } = "Request failed";

    [JsonPropertyName("code")]
    public string? Code { get; set; }

    public bool StepUp { get; set; }
    public bool HasPasskey { get; set; }
    public bool CanUsePassword { get; set; }

    [JsonPropertyName("reauthProvider")]
    public bool ReauthProvider { get; set; }

    public bool MustChangePassword { get; set; }
    public bool UnknownCredential { get; set; }
}

public sealed record OkResponse
{
    public OkResponse()
    {
    }

    [JsonConstructor]
    public OkResponse(bool ok, string? message = null)
    {
        Ok = ok;
        Message = message;
    }

    public bool Ok { get; set; } = true;
    public string? Message { get; set; }
}

public sealed record FirstSetupRequest
{
    public FirstSetupRequest()
    {
    }

    [JsonConstructor]
    public FirstSetupRequest(string setupCode, string username, string password, string? email = null)
    {
        SetupCode = setupCode;
        Username = username;
        Password = password;
        Email = email;
    }

    public string SetupCode { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string? Email { get; set; }
}

public sealed record PasswordResetRequestBody
{
    public PasswordResetRequestBody()
    {
    }

    [JsonConstructor]
    public PasswordResetRequestBody(string identifier)
    {
        Identifier = identifier;
    }

    public string Identifier { get; set; } = string.Empty;
}

public sealed record LoginRequest
{
    public LoginRequest()
    {
    }

    [JsonConstructor]
    public LoginRequest(string user, string password)
    {
        User = user;
        Password = password;
    }

    public string User { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

public sealed record LoginResponse
{
    public bool Ok { get; set; } = true;
    public string? SessionToken { get; set; }
    public int? Gates { get; set; }
}

public sealed record SsoProviderInfo
{
    public SsoProviderInfo()
    {
    }

    [JsonConstructor]
    public SsoProviderInfo(string id, string name, string? googleClientId = null, string? hostedDomain = null)
    {
        Id = id;
        Name = name;
        GoogleClientId = googleClientId;
        HostedDomain = hostedDomain;
    }

    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? GoogleClientId { get; set; }
    public string? HostedDomain { get; set; }
}

public sealed record GateConfigDto
{
    public string SiteName { get; set; } = string.Empty;
    public string MemorySize { get; set; } = string.Empty;
    public string AreaCodes { get; set; } = string.Empty;
    public string AntiPassBack { get; set; } = "N";
    public string Interface1816 { get; set; } = "N";
}

/// <summary>Partial patch for <c>gateConfig</c>; null properties are omitted from JSON.</summary>
public sealed record GateConfigPatchDto
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SiteName { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MemorySize { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AreaCodes { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AntiPassBack { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Interface1816 { get; set; }
}

public sealed record GateBranding
{
    public GateBranding()
    {
    }

    [JsonConstructor]
    public GateBranding(
        string siteName = "",
        string? logoUrl = null,
        string logoMode = "with_name",
        string? slug = null,
        string? logoDarkUrl = null,
        string? bannerUrl = null,
        string? bannerDarkUrl = null)
    {
        SiteName = siteName ?? string.Empty;
        LogoUrl = string.IsNullOrWhiteSpace(logoUrl) ? null : logoUrl;
        LogoDarkUrl = string.IsNullOrWhiteSpace(logoDarkUrl) ? null : logoDarkUrl;
        BannerUrl = string.IsNullOrWhiteSpace(bannerUrl) ? null : bannerUrl;
        BannerDarkUrl = string.IsNullOrWhiteSpace(bannerDarkUrl) ? null : bannerDarkUrl;
        LogoMode = string.IsNullOrWhiteSpace(logoMode) ? "with_name" : logoMode;
        Slug = slug;
    }

    [JsonPropertyName("siteName")]
    public string SiteName { get; set; } = string.Empty;

    [JsonPropertyName("logoUrl")]
    public string? LogoUrl { get; set; }

    [JsonPropertyName("logoDarkUrl")]
    public string? LogoDarkUrl { get; set; }

    [JsonPropertyName("bannerUrl")]
    public string? BannerUrl { get; set; }

    [JsonPropertyName("bannerDarkUrl")]
    public string? BannerDarkUrl { get; set; }

    [JsonPropertyName("logoMode")]
    public string LogoMode { get; set; } = "with_name";

    [JsonPropertyName("slug")]
    public string? Slug { get; set; }
}

public sealed record AuthLookupRequest
{
    public AuthLookupRequest()
    {
    }

    [JsonConstructor]
    public AuthLookupRequest(string identifier)
    {
        Identifier = identifier ?? string.Empty;
    }

    public string Identifier { get; set; } = string.Empty;
}

public sealed record AuthLookupResponse
{
    public GateBranding? Branding { get; set; }
    public IReadOnlyList<SsoProviderInfo> Providers { get; set; } = [];
    public bool SsoRequired { get; set; }
}

public sealed record SsoDiscoverReply
{
    public IReadOnlyList<SsoProviderInfo> Providers { get; set; } = [];
    public bool SsoRequired { get; set; }
}

public sealed record LogoUploadRequest
{
    public LogoUploadRequest()
    {
    }

    [JsonConstructor]
    public LogoUploadRequest(
        string data,
        string contentType,
        string? logoMode = null,
        string? slug = null,
        string slot = BrandSlots.Icon)
    {
        Data = data ?? string.Empty;
        ContentType = contentType ?? string.Empty;
        Slot = BrandSlots.Normalize(slot);
        LogoMode = logoMode;
        Slug = slug;
    }

    [JsonPropertyName("data")]
    public string Data { get; set; } = string.Empty;

    [JsonPropertyName("contentType")]
    public string ContentType { get; set; } = string.Empty;

    [JsonPropertyName("slot")]
    public string Slot { get; set; } = BrandSlots.Icon;

    [JsonPropertyName("logoMode")]
    public string? LogoMode { get; set; }

    [JsonPropertyName("slug")]
    public string? Slug { get; set; }
}

public sealed record LogoSettingsRequest
{
    public LogoSettingsRequest()
    {
    }

    [JsonConstructor]
    public LogoSettingsRequest(string? logoMode = null, string? slug = null)
    {
        LogoMode = logoMode;
        Slug = slug;
    }

    [JsonPropertyName("logoMode")]
    public string? LogoMode { get; set; }

    [JsonPropertyName("slug")]
    public string? Slug { get; set; }
}

public sealed record LogoActionResponse
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; } = true;

    [JsonPropertyName("logoUrl")]
    public string? LogoUrl { get; set; }

    [JsonPropertyName("logoDarkUrl")]
    public string? LogoDarkUrl { get; set; }

    [JsonPropertyName("bannerUrl")]
    public string? BannerUrl { get; set; }

    [JsonPropertyName("bannerDarkUrl")]
    public string? BannerDarkUrl { get; set; }

    [JsonPropertyName("logoMode")]
    public string LogoMode { get; set; } = "with_name";

    [JsonPropertyName("logoSlug")]
    public string? LogoSlug { get; set; }
}

/// <summary>Wire values for a gate's connection type (<c>ConnType</c> in the OpenAPI spec).</summary>
public static class ConnTypes
{
    public const string DksCellular = "dks_cellular";
    public const string DksDataIp = "dks_data_ip";
    public const string DksVoip = "dks_voip";
    public const string ImServerModem = "im_server_modem";
    public const string NetworkTcp = "network_tcp";
    public const string Rs232 = "rs232";
    public const string LocalSerial = "local_serial";
    public const string SerialBridge = "serial_bridge";

    public static IReadOnlyList<string> All { get; } =
    [
        DksCellular,
        DksDataIp,
        DksVoip,
        ImServerModem,
        NetworkTcp,
        Rs232,
        SerialBridge,
        LocalSerial,
    ];
}

// Wire values for a gate's board family (matches the OpenAPI systemFamily enum).
public static class SystemFamilies
{
    public const string Series30 = "series30";
    public const string Series4e = "series4e";
    public const string Series1812 = "series1812";

    // True when the wire value identifies a DoorKing 1812 board.
    public static bool IsSeries1812(string? systemFamily) =>
        string.Equals(systemFamily?.Trim(), Series1812, StringComparison.OrdinalIgnoreCase);

    // True when the wire value identifies a DoorKing Series 4E board.
    public static bool IsSeries4e(string? systemFamily) =>
        string.Equals(systemFamily?.Trim(), Series4e, StringComparison.OrdinalIgnoreCase);

    public static string FamilyLabel(string? systemFamily) => Normalize(systemFamily) switch
    {
        Series4e => "Series 4E (1803PC/1815/1817/1818)",
        Series1812 => "Series 1812",
        Series30 => "Series 30",
        var other => other,
    };

    public static string FamilyShortLabel(string? systemFamily) => Normalize(systemFamily) switch
    {
        Series4e => "Series 4E",
        Series1812 => "Series 1812",
        Series30 => "Series 30",
        var other => other,
    };

    // Canonicalize known family names without treating a missing or newer family as Series 30.
    public static string Normalize(string? systemFamily)
    {
        var value = systemFamily?.Trim() ?? string.Empty;
        return value.ToLowerInvariant() switch
        {
            Series30 => Series30,
            Series4e => Series4e,
            Series1812 => Series1812,
            _ => value,
        };
    }
}

public static class JobErrorCodes
{
    public const string BoardChangedOutOfBand = "BOARD_CHANGED_OUT_OF_BAND";
    public const string CloudStateConflict = "CLOUD_STATE_CONFLICT";
    public const string CloudPartialApply = "CLOUD_PARTIAL_APPLY";
    public const string CloudTransmitUnknown = "CLOUD_TRANSMIT_UNKNOWN";
    public const string CloudOperationFenced = "CLOUD_OPERATION_FENCED";
}

public static class JobSendResults
{
    public const string Sent = "sent";
    public const string EarlierSendArrived = "earlierSendArrived";
    public const string EarlierSendArrivedChangesLeft = "earlierSendArrivedChangesLeft";
    public const string StoppedBeforeSend = "stoppedBeforeSend";
}

public static class CloudRecoveryActions
{
    public const string Overwrite = "overwrite";
    public const string Retry = "retry";
    public const string RepairInPortal = "repair_in_portal";
    public const string CheckPull = "check_pull";

    public static string? Normalize(string? value) => value switch
    {
        Overwrite => Overwrite,
        Retry => Retry,
        RepairInPortal => RepairInPortal,
        CheckPull => CheckPull,
        _ => null,
    };
}

public static class SendBlockerSources
{
    public const string BoardProfile = "board_profile";
    public const string DkCloud = "dk_cloud";
}

public sealed record CloudConflictItemDto
{
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = string.Empty;

    [JsonPropertyName("directoryCode")]
    public string? DirectoryCode { get; set; }

    [JsonPropertyName("fields")]
    [AllowNull]
    public IReadOnlyList<string> Fields
    {
        get;
        set => field = value ?? [];
    } = [];
}

public sealed record BoardModelInfoDto
{
    public BoardModelInfoDto()
    {
    }

    [JsonConstructor]
    public BoardModelInfoDto(string model, string systemFamily)
    {
        Model = model ?? string.Empty;
        SystemFamily = SystemFamilies.Normalize(systemFamily);
    }

    [JsonPropertyName("model")]
    public string Model { get; set; } = string.Empty;

    [JsonPropertyName("systemFamily")]
    public string SystemFamily { get; set; } = string.Empty;
}

public sealed record ProfileCheckDto
{
    public ProfileCheckDto()
    {
    }

    [JsonConstructor]
    public ProfileCheckDto(string state = "unknown", int? chip = null)
    {
        State = string.IsNullOrWhiteSpace(state) ? "unknown" : state;
        Chip = chip;
    }

    [JsonPropertyName("state")]
    public string State { get; set; } = "unknown";

    [JsonPropertyName("chip")]
    public int? Chip { get; set; }
}

public sealed record RelayHoldDto
{
    [JsonPropertyName("phone")]
    public string Phone { get; set; } = string.Empty;

    [JsonPropertyName("relay")]
    public int Relay { get; set; }

    [JsonPropertyName("releaseAt")]
    public string? ReleaseAt { get; set; }

    [JsonPropertyName("setBy")]
    public string SetBy { get; set; } = string.Empty;

    [JsonPropertyName("createdAt")]
    public string CreatedAt { get; set; } = string.Empty;

    [JsonPropertyName("attempts")]
    public int Attempts { get; set; }

    [JsonPropertyName("lastError")]
    public string? LastError { get; set; }
}

public sealed record RemoveRelayHoldReply
{
    [JsonPropertyName("relayHolds")]
    [AllowNull]
    public IReadOnlyList<RelayHoldDto> RelayHolds
    {
        get;
        set => field = value ?? [];
    } = [];
}

public sealed record GateCapabilitiesReply
{
    [JsonPropertyName("connType")]
    public string? ConnType { get; set; }

    [JsonPropertyName("capabilities")]
    [AllowNull]
    public GateCapabilities Capabilities
    {
        get;
        set => field = value ?? GateCapabilities.EmptyRestricted;
    } = GateCapabilities.EmptyRestricted;
}

public sealed record BoardNoticeDto(string Severity, string Code, string Message);

// Parsed hardware identity from a DoorKing 1812 board handshake.
public sealed record BoardInfoDto
{
    public BoardInfoDto()
    {
    }

    [JsonConstructor]
    public BoardInfoDto(int boardId, int fwRev, string compatSuffix = "")
    {
        BoardId = boardId;
        FwRev = fwRev;
        CompatSuffix = compatSuffix ?? string.Empty;
    }

    [JsonPropertyName("boardId")]
    public int BoardId { get; set; }

    [JsonPropertyName("fwRev")]
    public int FwRev { get; set; }

    [JsonPropertyName("compatSuffix")]
    public string CompatSuffix { get; set; } = string.Empty;

    [AllowNull]
    public IReadOnlyList<BoardNoticeDto> Notices
    {
        get;
        set => field = value ?? [];
    } = [];

    public bool Equals(BoardInfoDto? other) =>
        other is not null
        && BoardId == other.BoardId
        && FwRev == other.FwRev
        && CompatSuffix == other.CompatSuffix
        && Notices.SequenceEqual(other.Notices);

    public override int GetHashCode() => HashCode.Combine(BoardId, FwRev, CompatSuffix, Notices.Count);
}

/// <summary>Direct-link transports this server allows (<c>transports</c> on <c>GET /api/session</c>).</summary>
public sealed record TransportsInfo
{
    public TransportsInfo()
    {
    }

    [JsonConstructor]
    public TransportsInfo(bool networkEnabled = false, IReadOnlyList<int>? allowedPorts = null, bool serialEnabled = false)
    {
        NetworkEnabled = networkEnabled;
        AllowedPorts = allowedPorts ?? [];
        SerialEnabled = serialEnabled;
    }

    [JsonPropertyName("networkEnabled")]
    public bool NetworkEnabled { get; set; }

    [JsonPropertyName("allowedPorts")]
    public IReadOnlyList<int> AllowedPorts { get; set; } = [];

    [JsonPropertyName("serialEnabled")]
    public bool SerialEnabled { get; set; }

    /// <summary>True when this server accepts ESP32-P4 Serial Bridge devices (<c>serial_bridge</c> gates).</summary>
    [JsonPropertyName("bridgeEnabled")]
    public bool BridgeEnabled { get; set; }

    public string? BridgeHost { get; set; }

    [JsonPropertyName("radioUpdateEnabled")]
    public bool RadioUpdateEnabled { get; set; }

    /// <summary>True when the DK Cloud web sidecar transport is configured and enabled on this server.</summary>
    [JsonPropertyName("cloudWebEnabled")]
    public bool CloudWebEnabled { get; set; }

    public bool Equals(TransportsInfo? other) =>
        other is not null
        && NetworkEnabled == other.NetworkEnabled
        && SerialEnabled == other.SerialEnabled
        && BridgeEnabled == other.BridgeEnabled
        && BridgeHost == other.BridgeHost
        && RadioUpdateEnabled == other.RadioUpdateEnabled
        && CloudWebEnabled == other.CloudWebEnabled
        && AllowedPorts.SequenceEqual(other.AllowedPorts);

    public override int GetHashCode() => HashCode.Combine(
        NetworkEnabled,
        SerialEnabled,
        AllowedPorts.Count,
        BridgeEnabled,
        BridgeHost,
        RadioUpdateEnabled,
        CloudWebEnabled);
}

/// <summary>What the gate's connection type allows.</summary>
public sealed record GateCapabilities
{
    public static GateCapabilities EmptyRestricted { get; } = new();

    public GateCapabilities()
    {
    }

    [JsonConstructor]
    public GateCapabilities(
        bool liveRelays = false,
        bool fullImageSync = false,
        bool incrementalTransactions = false,
        bool serverInitiated = false,
        string systemFamily = "",
        int maxRelays = 0,
        int builtInRelays = 0,
        int maxDirectorySlots = 0,
        int imageSizeBytes = 0,
        bool writesEnabled = false,
        bool supportsTracker = false,
        bool supportsElevators = false,
        bool supportsApb = false,
        bool supportsAreaCodes = false,
        bool supportsDirDigits = false,
        bool supportsHiddenDirectory = false,
        bool supportsFlashCodes = false,
        bool supportsCallForward = false,
        bool supportsDnd = false,
        bool supportsBoardEmail = false,
        bool supportsDeviceTypes = false,
        bool supportsResidentTimeZones = false,
        int entryCodeDigits = 0,
        IReadOnlyList<string>? allowedConnTypes = null,
        bool supportsCards = false,
        bool supportsSecurityLevels = false,
        string? liveRelaysReason = null,
        bool manualRelayRefreshOnly = false,
        IReadOnlyList<int>? areaCodeModes = null,
        IReadOnlyList<int>? serialBauds = null,
        bool supportsOutsideLineDigit = false,
        bool supportsDownloadStamps = false,
        bool supportsMemPlus = false,
        bool supportsRelay0 = false,
        bool localRelays = false,
        string? liveRelaysMessage = null,
        bool supportsDkCloud = false,
        bool supportsLocalSerialSend = false)
    {
        LiveRelays = liveRelays;
        FullImageSync = fullImageSync;
        IncrementalTransactions = incrementalTransactions;
        ServerInitiated = serverInitiated;
        SystemFamily = SystemFamilies.Normalize(systemFamily);
        MaxRelays = maxRelays;
        BuiltInRelays = builtInRelays;
        MaxDirectorySlots = maxDirectorySlots;
        ImageSizeBytes = imageSizeBytes;
        WritesEnabled = writesEnabled;
        SupportsTracker = supportsTracker;
        SupportsElevators = supportsElevators;
        SupportsApb = supportsApb;
        SupportsAreaCodes = supportsAreaCodes;
        SupportsDirDigits = supportsDirDigits;
        SupportsHiddenDirectory = supportsHiddenDirectory;
        SupportsFlashCodes = supportsFlashCodes;
        SupportsCallForward = supportsCallForward;
        SupportsDnd = supportsDnd;
        SupportsBoardEmail = supportsBoardEmail;
        SupportsDeviceTypes = supportsDeviceTypes;
        SupportsResidentTimeZones = supportsResidentTimeZones;
        EntryCodeDigits = entryCodeDigits;
        AllowedConnTypes = allowedConnTypes ?? [];
        SupportsCards = supportsCards;
        SupportsSecurityLevels = supportsSecurityLevels;
        LiveRelaysReason = liveRelaysReason;
        ManualRelayRefreshOnly = manualRelayRefreshOnly;
        AreaCodeModes = areaCodeModes ?? [];
        SerialBauds = serialBauds ?? [];
        SupportsOutsideLineDigit = supportsOutsideLineDigit;
        SupportsDownloadStamps = supportsDownloadStamps;
        SupportsMemPlus = supportsMemPlus;
        SupportsRelay0 = supportsRelay0;
        LocalRelays = localRelays;
        LiveRelaysMessage = liveRelaysMessage;
        SupportsDkCloud = supportsDkCloud;
        SupportsLocalSerialSend = supportsLocalSerialSend;
    }

    public bool LiveRelays { get; init; }
    public bool FullImageSync { get; init; }
    public bool IncrementalTransactions { get; init; }
    public bool ServerInitiated { get; init; }

    [JsonPropertyName("systemFamily")]
    public string SystemFamily { get; init; } = string.Empty;

    [JsonPropertyName("maxRelays")]
    public int MaxRelays { get; init; }

    [JsonPropertyName("builtInRelays")]
    public int BuiltInRelays { get; init; }

    [JsonPropertyName("maxDirectorySlots")]
    public int MaxDirectorySlots { get; init; }

    [JsonPropertyName("imageSizeBytes")]
    public int ImageSizeBytes { get; init; }

    [JsonPropertyName("writesEnabled")]
    public bool WritesEnabled { get; init; }

    [JsonPropertyName("supportsTracker")]
    public bool SupportsTracker { get; init; }

    [JsonPropertyName("supportsElevators")]
    public bool SupportsElevators { get; init; }

    [JsonPropertyName("supportsApb")]
    public bool SupportsApb { get; init; }

    [JsonPropertyName("supportsAreaCodes")]
    public bool SupportsAreaCodes { get; init; }

    [JsonPropertyName("supportsDirDigits")]
    public bool SupportsDirDigits { get; init; }

    [JsonPropertyName("supportsHiddenDirectory")]
    public bool SupportsHiddenDirectory { get; init; }

    [JsonPropertyName("supportsFlashCodes")]
    public bool SupportsFlashCodes { get; init; }

    [JsonPropertyName("supportsCallForward")]
    public bool SupportsCallForward { get; init; }

    [JsonPropertyName("supportsDnd")]
    public bool SupportsDnd { get; init; }

    [JsonPropertyName("supportsBoardEmail")]
    public bool SupportsBoardEmail { get; init; }

    [JsonPropertyName("supportsDeviceTypes")]
    public bool SupportsDeviceTypes { get; init; }

    [JsonPropertyName("supportsResidentTimeZones")]
    public bool SupportsResidentTimeZones { get; init; }

    [JsonPropertyName("entryCodeDigits")]
    public int EntryCodeDigits { get; init; }

    [JsonPropertyName("allowedConnTypes")]
    public IReadOnlyList<string> AllowedConnTypes { get; init; } = [];

    [JsonPropertyName("supportsCards")]
    public bool SupportsCards { get; init; }

    [JsonPropertyName("supportsSecurityLevels")]
    public bool SupportsSecurityLevels { get; init; }

    [JsonPropertyName("liveRelaysReason")]
    public string? LiveRelaysReason { get; init; }

    [JsonPropertyName("manualRelayRefreshOnly")]
    public bool ManualRelayRefreshOnly { get; init; }

    [JsonPropertyName("areaCodeModes")]
    public IReadOnlyList<int> AreaCodeModes { get; init; } = [];

    [JsonPropertyName("serialBauds")]
    public IReadOnlyList<int> SerialBauds { get; init; } = [];

    [JsonPropertyName("supportsOutsideLineDigit")]
    public bool SupportsOutsideLineDigit { get; init; }

    [JsonPropertyName("supportsDownloadStamps")]
    public bool SupportsDownloadStamps { get; init; }

    [JsonPropertyName("supportsMemPlus")]
    public bool SupportsMemPlus { get; init; }

    [JsonPropertyName("supportsRelay0")]
    public bool SupportsRelay0 { get; init; }

    [JsonPropertyName("localRelays")]
    public bool LocalRelays { get; init; }

    [JsonPropertyName("liveRelaysMessage")]
    public string? LiveRelaysMessage { get; init; }

    [JsonPropertyName("supportsDkCloud")]
    public bool SupportsDkCloud { get; init; }

    [JsonPropertyName("supportsLocalSerialSend")]
    public bool SupportsLocalSerialSend { get; init; }

    // Unknown or blank capability names stay visible so newer server rows are not hidden.
    public bool SupportsCapability(string? capabilityName) => capabilityName?.Trim() switch
    {
        null or "" => true,
        "supportsOutsideLineDigit" => SupportsOutsideLineDigit,
        "supportsApb" => SupportsApb,
        "supportsTracker" => SupportsTracker,
        "supportsElevators" => SupportsElevators,
        "supportsCards" => SupportsCards,
        "supportsSecurityLevels" => SupportsSecurityLevels,
        "supportsAreaCodes" => SupportsAreaCodes,
        "supportsDirDigits" => SupportsDirDigits,
        "supportsHiddenDirectory" => SupportsHiddenDirectory,
        "supportsFlashCodes" => SupportsFlashCodes,
        "supportsCallForward" => SupportsCallForward,
        "supportsDnd" => SupportsDnd,
        "supportsBoardEmail" => SupportsBoardEmail,
        "supportsDeviceTypes" => SupportsDeviceTypes,
        "supportsResidentTimeZones" => SupportsResidentTimeZones,
        "supportsRelay0" => SupportsRelay0,
        "supportsMemPlus" => SupportsMemPlus,
        "supportsDownloadStamps" => SupportsDownloadStamps,
        "liveRelays" => LiveRelays,
        "localRelays" => LocalRelays,
        "supportsDkCloud" => SupportsDkCloud,
        "supportsLocalSerialSend" => SupportsLocalSerialSend,
        _ => true,
    };

    public bool Equals(GateCapabilities? other) =>
        other is not null
        && LiveRelays == other.LiveRelays
        && FullImageSync == other.FullImageSync
        && IncrementalTransactions == other.IncrementalTransactions
        && ServerInitiated == other.ServerInitiated
        && string.Equals(SystemFamily, other.SystemFamily, StringComparison.Ordinal)
        && MaxRelays == other.MaxRelays
        && BuiltInRelays == other.BuiltInRelays
        && MaxDirectorySlots == other.MaxDirectorySlots
        && ImageSizeBytes == other.ImageSizeBytes
        && WritesEnabled == other.WritesEnabled
        && SupportsTracker == other.SupportsTracker
        && SupportsElevators == other.SupportsElevators
        && SupportsApb == other.SupportsApb
        && SupportsAreaCodes == other.SupportsAreaCodes
        && SupportsDirDigits == other.SupportsDirDigits
        && SupportsHiddenDirectory == other.SupportsHiddenDirectory
        && SupportsFlashCodes == other.SupportsFlashCodes
        && SupportsCallForward == other.SupportsCallForward
        && SupportsDnd == other.SupportsDnd
        && SupportsBoardEmail == other.SupportsBoardEmail
        && SupportsDeviceTypes == other.SupportsDeviceTypes
        && SupportsResidentTimeZones == other.SupportsResidentTimeZones
        && EntryCodeDigits == other.EntryCodeDigits
        && SupportsCards == other.SupportsCards
        && SupportsSecurityLevels == other.SupportsSecurityLevels
        && string.Equals(LiveRelaysReason, other.LiveRelaysReason, StringComparison.Ordinal)
        && ManualRelayRefreshOnly == other.ManualRelayRefreshOnly
        && SupportsOutsideLineDigit == other.SupportsOutsideLineDigit
        && SupportsDownloadStamps == other.SupportsDownloadStamps
        && SupportsMemPlus == other.SupportsMemPlus
        && SupportsRelay0 == other.SupportsRelay0
        && LocalRelays == other.LocalRelays
        && string.Equals(LiveRelaysMessage, other.LiveRelaysMessage, StringComparison.Ordinal)
        && SupportsDkCloud == other.SupportsDkCloud
        && SupportsLocalSerialSend == other.SupportsLocalSerialSend
        && AllowedConnTypes.SequenceEqual(other.AllowedConnTypes, StringComparer.Ordinal)
        && AreaCodeModes.SequenceEqual(other.AreaCodeModes)
        && SerialBauds.SequenceEqual(other.SerialBauds);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(LiveRelays);
        hash.Add(FullImageSync);
        hash.Add(IncrementalTransactions);
        hash.Add(ServerInitiated);
        hash.Add(SystemFamily, StringComparer.Ordinal);
        hash.Add(MaxRelays);
        hash.Add(BuiltInRelays);
        hash.Add(MaxDirectorySlots);
        hash.Add(ImageSizeBytes);
        hash.Add(WritesEnabled);
        hash.Add(SupportsTracker);
        hash.Add(SupportsElevators);
        hash.Add(SupportsApb);
        hash.Add(SupportsAreaCodes);
        hash.Add(SupportsDirDigits);
        hash.Add(SupportsHiddenDirectory);
        hash.Add(SupportsFlashCodes);
        hash.Add(SupportsCallForward);
        hash.Add(SupportsDnd);
        hash.Add(SupportsBoardEmail);
        hash.Add(SupportsDeviceTypes);
        hash.Add(SupportsResidentTimeZones);
        hash.Add(EntryCodeDigits);
        hash.Add(SupportsCards);
        hash.Add(SupportsSecurityLevels);
        hash.Add(LiveRelaysReason, StringComparer.Ordinal);
        hash.Add(ManualRelayRefreshOnly);
        hash.Add(SupportsOutsideLineDigit);
        hash.Add(SupportsDownloadStamps);
        hash.Add(SupportsMemPlus);
        hash.Add(SupportsRelay0);
        hash.Add(LocalRelays);
        hash.Add(LiveRelaysMessage, StringComparer.Ordinal);
        hash.Add(SupportsDkCloud);
        hash.Add(SupportsLocalSerialSend);
        foreach (var connType in AllowedConnTypes)
        {
            hash.Add(connType, StringComparer.Ordinal);
        }

        foreach (var mode in AreaCodeModes)
        {
            hash.Add(mode);
        }

        foreach (var baud in SerialBauds)
        {
            hash.Add(baud);
        }

        return hash.ToHashCode();
    }
}


public sealed record GateInfoDto
{
    public GateInfoDto()
    {
    }

    [JsonConstructor]
    public GateInfoDto(
        string phoneNumber,
        string siteName = "",
        string addedAt = "",
        string role = "readonly",
        string? logoUrl = null,
        string logoMode = "with_name",
        string? logoSlug = null,
        string? logoDarkUrl = null,
        string? bannerUrl = null,
        string? bannerDarkUrl = null,
        string? customDomain = null,
        string connType = ConnTypes.DksCellular,
        GateCapabilities? capabilities = null,
        string systemFamily = "",
        BoardInfoDto? boardInfo = null,
        IReadOnlyList<int>? openableRelays = null,
        string? boardModel = null,
        string? boardRevision = null,
        string? memPlus = null)
    {
        PhoneNumber = phoneNumber;
        SiteName = siteName;
        AddedAt = addedAt;
        Role = role;
        LogoUrl = logoUrl;
        LogoDarkUrl = logoDarkUrl;
        BannerUrl = bannerUrl;
        BannerDarkUrl = bannerDarkUrl;
        LogoMode = string.IsNullOrWhiteSpace(logoMode) ? "with_name" : logoMode;
        LogoSlug = logoSlug;
        CustomDomain = customDomain;
        ConnType = string.IsNullOrWhiteSpace(connType) ? ConnTypes.DksCellular : connType;
        Capabilities = capabilities ?? GateCapabilities.EmptyRestricted;
        SystemFamily = SystemFamilies.Normalize(systemFamily);
        BoardInfo = boardInfo;
        OpenableRelays = openableRelays ?? [];
        BoardModel = boardModel;
        BoardRevision = boardRevision;
        MemPlus = memPlus;
    }

    public string PhoneNumber { get; set; } = string.Empty;
    public string SiteName { get; set; } = string.Empty;
    public string AddedAt { get; set; } = string.Empty;
    public string Role { get; set; } = "readonly";

    [JsonPropertyName("logoUrl")]
    public string? LogoUrl { get; set; }

    [JsonPropertyName("logoDarkUrl")]
    public string? LogoDarkUrl { get; set; }

    [JsonPropertyName("bannerUrl")]
    public string? BannerUrl { get; set; }

    [JsonPropertyName("bannerDarkUrl")]
    public string? BannerDarkUrl { get; set; }

    [JsonPropertyName("logoMode")]
    public string LogoMode { get; set; } = "with_name";

    [JsonPropertyName("logoSlug")]
    public string? LogoSlug { get; set; }

    [JsonPropertyName("customDomain")]
    public string? CustomDomain { get; set; }

    [JsonPropertyName("connType")]
    public string ConnType { get; set; } = ConnTypes.DksCellular;

    [JsonPropertyName("capabilities")]
    [AllowNull]
    public GateCapabilities Capabilities
    {
        get;
        set => field = value ?? GateCapabilities.EmptyRestricted;
    } = GateCapabilities.EmptyRestricted;

    [JsonPropertyName("systemFamily")]
    public string SystemFamily { get; set; } = string.Empty;

    [JsonPropertyName("boardInfo")]
    public BoardInfoDto? BoardInfo { get; set; }

    [JsonPropertyName("openableRelays")]
    [AllowNull]
    public IReadOnlyList<int> OpenableRelays
    {
        get;
        set => field = value ?? [];
    } = [];

    [JsonPropertyName("boardModel")]
    public string? BoardModel { get; set; }

    [JsonPropertyName("boardRevision")]
    public string? BoardRevision { get; set; }

    [JsonPropertyName("memPlus")]
    public string? MemPlus { get; set; }

    [JsonPropertyName("dkCloudEnabled")]
    public bool DkCloudEnabled { get; set; }

    [JsonIgnore]
    public bool CanLeave => !string.Equals(Role, "resident", StringComparison.OrdinalIgnoreCase);
}

public sealed record HolidayItemDto
{
    public string Name { get; set; } = string.Empty;
    public int Month { get; set; }
    public int Day { get; set; }
}

public sealed record SessionResponse
{
    public bool LoggedIn { get; set; }
    public bool Setup { get; set; }
    public string User { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string PendingEmail { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public bool Dark { get; set; }
    public bool NotifyAccess { get; set; } = true;
    public bool NotifyAlerts { get; set; } = true;
    public Dictionary<string, AlertChannelPref>? AlertPrefs { get; set; }
    public bool EmailEnabled { get; set; }
    public bool MustChangePassword { get; set; }
    public IReadOnlyList<SsoProviderInfo> Sso { get; set; } = [];
    public bool HasPassword { get; set; } = true;
    public bool PasswordAllowed { get; set; } = true;
    public bool HasPasskey { get; set; }
    public int StepUpMinutes { get; set; } = 180;
    public string? StrongUntil { get; set; }
    public bool IsResidentOnly { get; set; }
    public bool HasPortalUnit { get; set; }
    public GateInfoDto? Gate { get; set; }
    public GateBranding? Branding { get; set; }
    public GateConfigDto? Defaults { get; set; }
    public IReadOnlyList<HolidayItemDto> HolidayList { get; set; } = [];

    [JsonPropertyName("hubOrigin")]
    public string? HubOrigin { get; set; }

    [JsonPropertyName("verifiedGateCount")]
    public int? VerifiedGateCount { get; set; }

    [JsonPropertyName("social")]
    public IReadOnlyList<PublicSocialProviderInfo> Social { get; set; } = [];

    [JsonPropertyName("authClass")]
    public string AuthClass { get; set; } = "full";

    [JsonPropertyName("accountSecurityLocked")]
    public bool AccountSecurityLocked { get; set; }

    [JsonPropertyName("hasHiddenStaffGates")]
    public bool HasHiddenStaffGates { get; set; }

    [JsonPropertyName("transports")]
    public TransportsInfo? Transports { get; set; }

    [JsonPropertyName("boardModels")]
    [AllowNull]
    public IReadOnlyList<BoardModelInfoDto> BoardModels
    {
        get;
        set => field = value ?? [];
    } = [];

    [JsonPropertyName("boardRevisions")]
    [AllowNull]
    public IReadOnlyList<string> BoardRevisions
    {
        get;
        set => field = value ?? [];
    } = [];

    [JsonPropertyName("isServerAdmin")]
    public bool IsServerAdmin { get; set; }

    [JsonPropertyName("pendingShareInviteCount")]
    public int PendingShareInviteCount { get; set; }
}

public sealed record GatesReply
{
    public IReadOnlyList<GateInfoDto> Gates { get; set; } = [];
}

public sealed record VersionInfoDto
{
    public string Service { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string ApiVersion { get; init; } = string.Empty;
    public int PasswordMinLength { get; init; }
    public int NoteMaxLength { get; init; }
    public int MaxCardsPerEntry { get; init; }
    public IReadOnlyList<string> ApiKeyScopes { get; init; } = [];
}

public sealed record OpenGateRequest
{
    public OpenGateRequest()
    {
    }

    [JsonConstructor]
    public OpenGateRequest(string phoneNumber)
    {
        PhoneNumber = phoneNumber;
    }

    public string PhoneNumber { get; set; } = string.Empty;
}

public sealed record OpenGateReply
{
    public OpenGateReply()
    {
    }

    [JsonConstructor]
    public OpenGateReply(GateInfoDto? gate)
    {
        Gate = gate;
    }

    public GateInfoDto? Gate { get; init; }
}

public sealed record ChangePasswordRequest
{
    public ChangePasswordRequest()
    {
    }

    [JsonConstructor]
    public ChangePasswordRequest(string? currentPassword, string newPassword)
    {
        CurrentPassword = currentPassword;
        NewPassword = newPassword;
    }

    [JsonPropertyName("current")]
    public string? CurrentPassword { get; set; }

    [JsonPropertyName("password")]
    public string NewPassword { get; set; } = string.Empty;
}

public sealed record InviteCheckRequest
{
    public InviteCheckRequest()
    {
    }

    [JsonConstructor]
    public InviteCheckRequest(string token)
    {
        Token = token;
    }

    public string Token { get; set; } = string.Empty;
}

public sealed record InviteCheckResponse
{
    public string Username { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public bool IsResident { get; set; }

    [JsonPropertyName("allowSocialLogin")]
    public bool AllowSocialLogin { get; set; }
}

public sealed record AcceptInviteRequest
{
    public AcceptInviteRequest()
    {
    }

    [JsonConstructor]
    public AcceptInviteRequest(string token, string password)
    {
        Token = token;
        Password = password;
    }

    public string Token { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

public sealed record StepUpPasswordRequest
{
    public StepUpPasswordRequest()
    {
    }

    [JsonConstructor]
    public StepUpPasswordRequest(string password)
    {
        Password = password;
    }

    public string Password { get; set; } = string.Empty;
}

public sealed record StepUpResponse
{
    public string StrongUntil { get; set; } = string.Empty;
}

public sealed record SsoStartRequest
{
    public SsoStartRequest()
    {
    }

    [JsonConstructor]
    public SsoStartRequest(string provider, bool native = true)
    {
        Provider = provider;
        Native = native;
    }

    public string Provider { get; set; } = string.Empty;
    public bool Native { get; set; } = true;
}

public sealed record SsoStartResponse
{
    public string Url { get; set; } = string.Empty;
    public string? NativeVerifier { get; set; }
}

public sealed record NativeSsoExchangeRequest
{
    public NativeSsoExchangeRequest()
    {
    }

    [JsonConstructor]
    public NativeSsoExchangeRequest(string code, string verifier)
    {
        Code = code;
        Verifier = verifier;
    }

    public string Code { get; set; } = string.Empty;
    public string Verifier { get; set; } = string.Empty;
}

public sealed record PublicSocialProviderInfo
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("googleClientId")]
    public string? GoogleClientId { get; set; }
}

public sealed record SocialIdentityInfo
{
    [JsonPropertyName("provider")]
    public string Provider { get; set; } = string.Empty;

    [JsonPropertyName("providerKind")]
    public string? ProviderKind { get; set; }

    [JsonPropertyName("providerName")]
    public string ProviderName { get; set; } = string.Empty;

    [JsonPropertyName("subject")]
    public string Subject { get; set; } = string.Empty;

    [JsonPropertyName("email")]
    public string Email { get; set; } = string.Empty;

    [JsonPropertyName("linkedAt")]
    public string LinkedAt { get; set; } = string.Empty;

    [JsonPropertyName("lastUsedAt")]
    public string? LastUsedAt { get; set; }
}

public sealed record SocialStartRequest
{
    public SocialStartRequest()
    {
    }

    [JsonConstructor]
    public SocialStartRequest(
        string provider,
        string? invite = null,
        bool native = true,
        string? gateSlug = null)
    {
        Provider = provider;
        Invite = invite;
        Native = native;
        GateSlug = gateSlug;
    }

    [JsonPropertyName("provider")]
    public string Provider { get; set; } = string.Empty;

    [JsonPropertyName("invite")]
    public string? Invite { get; set; }

    [JsonPropertyName("native")]
    public bool Native { get; set; } = true;

    [JsonPropertyName("gateSlug")]
    public string? GateSlug { get; set; }
}

public sealed record SocialStartResponse
{
    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    [JsonPropertyName("nativeVerifier")]
    public string? NativeVerifier { get; set; }
}

public sealed record SocialNativeExchangeRequest
{
    public SocialNativeExchangeRequest()
    {
    }

    [JsonConstructor]
    public SocialNativeExchangeRequest(string code, string verifier)
    {
        Code = code;
        Verifier = verifier;
    }

    [JsonPropertyName("code")]
    public string Code { get; set; } = string.Empty;

    [JsonPropertyName("verifier")]
    public string Verifier { get; set; } = string.Empty;
}

public sealed record SocialNativeExchangeResponse
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("sessionToken")]
    public string? SessionToken { get; set; }

    [JsonPropertyName("authClass")]
    public string? AuthClass { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

public sealed record SocialAccountsResponse
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    [JsonPropertyName("providers")]
    public IReadOnlyList<PublicSocialProviderInfo> Providers { get; set; } = [];

    [JsonPropertyName("identities")]
    public IReadOnlyList<SocialIdentityInfo> Identities { get; set; } = [];

    [JsonPropertyName("canLink")]
    public bool CanLink { get; set; }

    [JsonPropertyName("lockReason")]
    public string? LockReason { get; set; }
}

public sealed record SocialLinkStartRequest
{
    public SocialLinkStartRequest()
    {
    }

    [JsonConstructor]
    public SocialLinkStartRequest(string provider, string? password = null, bool native = true)
    {
        Provider = provider;
        Password = password;
        Native = native;
    }

    [JsonPropertyName("provider")]
    public string Provider { get; set; } = string.Empty;

    [JsonPropertyName("password")]
    public string? Password { get; set; }

    [JsonPropertyName("native")]
    public bool Native { get; init; } = true;
}

public sealed record SocialUnlinkResponse
{
    [JsonPropertyName("identities")]
    public IReadOnlyList<SocialIdentityInfo> Identities { get; set; } = [];
}

public sealed record ResidentRowDto
{
    public string DirectoryCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = "Resident";
    public bool Hidden { get; set; }
    public string AreaCode { get; set; } = string.Empty;
    public int? AreaCodeIndex { get; set; }
    public string Phone { get; set; } = string.Empty;
    public string EntryCode { get; set; } = string.Empty;

    [JsonConverter(typeof(FlexibleStringConverter))]
    public string? SecurityLevel { get; set; }

    [JsonConverter(typeof(FlexibleStringConverter))]
    public string? ElevatorRef { get; set; }

    [JsonConverter(typeof(FlexibleStringConverter))]
    public string? Floor { get; set; }

    public IReadOnlyList<string> Cards { get; set; } = [];
    public string? Note { get; set; }
    public string? Email { get; set; }
    public bool? PortalEnabled { get; set; }
    public bool? PortalInvited { get; set; }
    public string? PortalUsername { get; set; }

    [JsonPropertyName("slotIndex")]
    public int? SlotIndex { get; set; }

    [JsonPropertyName("dirCodeByte")]
    public int? DirCodeByte { get; set; }

    [JsonPropertyName("deviceOnly")]
    public bool? DeviceOnly { get; set; }

    [JsonPropertyName("devType")]
    public string? DevType { get; set; }

    [JsonPropertyName("deviceNumber")]
    public string? DeviceNumber { get; set; }

    [JsonPropertyName("timeZones")]
    public IReadOnlyList<int>? TimeZones { get; set; }

    [JsonPropertyName("relayMode")]
    public string? RelayMode { get; set; }

    [JsonIgnore]
    public int? SecurityLevelNumber => TryParseInt(SecurityLevel);

    [JsonIgnore]
    public int? ElevatorRefNumber => TryParseInt(ElevatorRef);

    [JsonIgnore]
    public int? FloorNumber => TryParseInt(Floor);

    private static int? TryParseInt(string? raw) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
}

public sealed record ResidentEditRequest
{
    public string? DirectoryCode { get; set; }
    public string? Name { get; set; }
    public string? Type { get; set; }
    public bool? Vendor { get; set; }
    public bool? Hidden { get; set; }
    public string? AreaCode { get; set; }
    public string? Phone { get; set; }
    public string? EntryCode { get; set; }
    public string? SecurityLevel { get; set; }
    public string? ElevatorRef { get; set; }
    public string? Floor { get; set; }
    public IReadOnlyList<string>? Cards { get; set; }
    public string? Note { get; set; }
    public string? Email { get; set; }
    public bool? PortalEnabled { get; set; }

    [JsonPropertyName("slotIndex")]
    public int? SlotIndex { get; set; }

    [JsonPropertyName("deviceOnly")]
    public bool? DeviceOnly { get; set; }

    [JsonPropertyName("devType")]
    public string? DevType { get; set; }

    [JsonPropertyName("deviceNumber")]
    public string? DeviceNumber { get; set; }

    [JsonPropertyName("timeZones")]
    public IReadOnlyList<int>? TimeZones { get; set; }

    [JsonPropertyName("relayMode")]
    public string? RelayMode { get; set; }
}

public sealed record ResidentNoteRequest
{
    public ResidentNoteRequest()
    {
    }

    [JsonConstructor]
    public ResidentNoteRequest(string note)
    {
        Note = note ?? string.Empty;
    }

    public string Note { get; set; } = string.Empty;
}

public sealed record SuggestCodeReply
{
    [JsonPropertyName("code")]
    public string Code { get; set; } = string.Empty;

    [JsonPropertyName("codes")]
    public IReadOnlyList<string> Codes { get; set; } = [];

    [JsonPropertyName("digits")]
    public int Digits { get; set; } = 4;
}

public sealed record ConflictViewDto
{
    public string Kind { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Gate { get; set; } = string.Empty;
    public string Mine { get; set; } = string.Empty;
}

public sealed record WorkingCopyCacheDto
{
    public bool Exists { get; set; }
    public bool Edited { get; set; }

    [JsonPropertyName("portalReconcilePending")]
    public bool PortalReconcilePending { get; set; }

    [JsonPropertyName("nonBinaryPending")]
    public bool NonBinaryPending { get; set; }

    public IReadOnlyList<ConflictViewDto> Conflicts { get; set; } = [];
}

public sealed record ResidentsReply
{
    public IReadOnlyList<ResidentRowDto> Rows { get; set; } = [];
    public IReadOnlyList<string> UnassignedCards { get; set; } = [];
    public int DirDigits { get; set; } = 3;
    public WorkingCopyCacheDto Cache { get; set; } = new();
    public string Pulled { get; set; } = string.Empty;
    public string Saved { get; set; } = string.Empty;
    public string? GrantAccessDigit { get; set; }

    [JsonPropertyName("systemFamily")]
    public string SystemFamily { get; set; } = SystemFamilies.Series30;

    [JsonPropertyName("boardInfo")]
    public BoardInfoDto? BoardInfo { get; set; }
}

public sealed record TransactionRowDto
{
    public long Ts { get; set; }
    public string Minute { get; set; } = string.Empty;
    public string Date { get; set; } = string.Empty;
    public string Time { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string? Number { get; set; }
    public string? Lookup { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Access { get; set; } = string.Empty;
    public string Relay { get; set; } = string.Empty;
    public string Apb { get; set; } = string.Empty;
    public string DirectoryCode { get; set; } = string.Empty;
    public bool Camera { get; set; }
    public string Raw { get; set; } = string.Empty;
    public string? Source { get; set; }
    public string? TxKey { get; set; }
    public bool? Reported { get; set; }

    [JsonPropertyName("emailSent")]
    public bool? EmailSent { get; set; }

    public IReadOnlyList<string> SnapshotFiles { get; set; } = [];
}

public sealed record TransactionsPageDto
{
    public string Updated { get; set; } = string.Empty;
    public IReadOnlyList<TransactionRowDto> Rows { get; set; } = [];
    public long? Next { get; set; }
}

public sealed record DataReply
{
    public TransactionsPageDto? Transactions { get; set; }
}

public sealed record JobDto
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    public string State { get; set; } = "idle";
    public string? What { get; set; }
    public string? PhoneNumber { get; set; }
    public string? User { get; set; }
    public string? StartedAt { get; set; }
    public string? FinishedAt { get; set; }
    public IReadOnlyList<string> Log { get; set; } = [];
    public string? Error { get; set; }

    [JsonPropertyName("errorCode")]
    public string? ErrorCode { get; set; }

    [JsonPropertyName("recovery")]
    public string? Recovery { get; set; }

    [JsonPropertyName("sendResult")]
    public string? SendResult { get; set; }

    [JsonPropertyName("accountFenceUntil")]
    public string? AccountFenceUntil { get; set; }

    [JsonPropertyName("conflicts")]
    [AllowNull]
    public IReadOnlyList<CloudConflictItemDto> Conflicts
    {
        get;
        set => field = value ?? [];
    } = [];

    public bool Adding { get; set; }
    public bool BusyElsewhere { get; set; }

    /// <summary>True when a Serial Bridge gate's bridge is offline, so the job could not reach the gate.</summary>
    [JsonPropertyName("linkOffline")]
    public bool? LinkOffline { get; set; }
}

public sealed record JobEventPayload
{
    public JobDto? Job { get; set; }
}

public sealed record GateEventPayload
{
    [JsonPropertyName("connType")]
    public string? ConnType { get; set; }

    [JsonPropertyName("dkCloudEnabled")]
    public bool DkCloudEnabled { get; set; }

    [JsonPropertyName("capabilities")]
    public GateCapabilities? Capabilities { get; set; }
}

// Relay status entry; on 1812 boards code "2" (state "Unknown") indicates an expansion relay comm error.
public sealed record RelayDto
{
    public int Relay { get; set; }
    public string Code { get; set; } = "0";
    public string State { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
}

public sealed record RelayTimerDto
{
    public string Phone { get; set; } = string.Empty;
    public int Relay { get; set; }
    public string ReleaseAt { get; set; } = string.Empty;
    public string SetBy { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
}

public sealed record RelaysReply
{
    public string CheckedAt { get; set; } = string.Empty;
    public IReadOnlyList<RelayDto> Relays { get; set; } = [];
    public IReadOnlyList<RelayTimerDto> Timers { get; set; } = [];
}

[JsonConverter(typeof(SetRelayRequestConverter))]
public sealed record SetRelayRequest
{
    public SetRelayRequest()
    {
    }

    public SetRelayRequest(int relay, bool active, int? holdMinutes = null, string? releaseAt = null)
    {
        Relay = relay;
        Active = active;
        HoldMinutes = holdMinutes;
        ReleaseAt = releaseAt;
    }

    public int Relay { get; set; }
    public bool Active { get; set; }
    public int? HoldMinutes { get; set; }
    public string? ReleaseAt { get; set; }
}

public sealed record SendFieldChangeDto
{
    public string Field { get; set; } = string.Empty;
    public string From { get; set; } = string.Empty;
    public string To { get; set; } = string.Empty;
}

public sealed record SendChangeDto
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Change { get; set; } = string.Empty;
    public IReadOnlyList<SendFieldChangeDto> Fields { get; set; } = [];
}

public sealed record SendBlockerDto
{
    [JsonPropertyName("source")]
    public string Source { get; set; } = string.Empty;

    [JsonPropertyName("code")]
    public string Code { get; set; } = string.Empty;

    [JsonPropertyName("change")]
    public SendChangeDto? Change { get; set; }

    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;
}

public sealed record SendPreviewDto
{
    public Dictionary<string, List<int>> ChangedBlocks { get; set; } = [];
    public IReadOnlyList<int> ResidentCounts { get; set; } = [];
    public IReadOnlyList<SendChangeDto> Changes { get; set; } = [];

    /// <summary>Board section a Serial Bridge cannot send safely; the send is blocked when set.</summary>
    [JsonPropertyName("bridgeUnsafeSection")]
    public string? BridgeUnsafeSection { get; set; }

    [JsonPropertyName("sendBlockers")]
    [AllowNull]
    public IReadOnlyList<SendBlockerDto> SendBlockers
    {
        get;
        set => field = value ?? [];
    } = [];

    [JsonPropertyName("portalReconcilePending")]
    public bool PortalReconcilePending { get; set; }

    [JsonPropertyName("nonBinaryPending")]
    public bool NonBinaryPending { get; set; }

    [JsonPropertyName("clockWarning")]
    public bool ClockWarning { get; set; }

    [JsonPropertyName("checkGateFirst")]
    public bool CheckGateFirst { get; set; }

    [JsonPropertyName("accountFenceUntil")]
    public string? AccountFenceUntil { get; set; }

    [JsonPropertyName("diffHash")]
    public string? DiffHash { get; set; }

    [JsonPropertyName("notes")]
    public IReadOnlyList<DormantNoteDto>? Notes { get; set; }
}

public sealed record SendGateRequest
{
    public SendGateRequest()
    {
    }

    [JsonConstructor]
    public SendGateRequest(bool confirm = true, bool? forceOverwrite = null, string? expectedDiffHash = null)
    {
        Confirm = confirm;
        ForceOverwrite = forceOverwrite;
        ExpectedDiffHash = expectedDiffHash;
    }

    [JsonPropertyName("confirm")]
    public bool Confirm { get; set; } = true;

    [JsonPropertyName("forceOverwrite")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ForceOverwrite { get; set; }

    [JsonPropertyName("expectedDiffHash")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExpectedDiffHash { get; set; }
}

public sealed record ConfirmRequest
{
    public ConfirmRequest()
    {
    }

    [JsonConstructor]
    public ConfirmRequest(bool confirm)
    {
        Confirm = confirm;
    }

    public bool Confirm { get; set; } = true;
}

public sealed record PullRequest
{
    public PullRequest()
    {
    }

    [JsonConstructor]
    public PullRequest(string what)
    {
        What = what;
    }

    public string What { get; set; } = string.Empty;
}

public sealed record PulseRelayRequest(int? PulseSeconds);

public sealed record PulseRelayReply(bool Ok, int Relay, int PulseSeconds, bool AlreadyOpen, string? ReleaseAt);

public sealed record PortalGateDto
{
    public string PhoneNumber { get; set; } = string.Empty;
    public string SiteName { get; set; } = string.Empty;
    public string AdminPhone { get; set; } = string.Empty;
    public string GrantAccessDigit { get; set; } = "9";

    [JsonPropertyName("connType")]
    public string ConnType { get; set; } = ConnTypes.DksCellular;

    [JsonPropertyName("capabilities")]
    [AllowNull]
    public GateCapabilities Capabilities
    {
        get;
        set => field = value ?? GateCapabilities.EmptyRestricted;
    } = GateCapabilities.EmptyRestricted;

    [JsonPropertyName("systemFamily")]
    public string SystemFamily { get; set; } = string.Empty;

    [JsonPropertyName("boardInfo")]
    public BoardInfoDto? BoardInfo { get; set; }

    [JsonPropertyName("logoUrl")]
    public string? LogoUrl { get; set; }

    [JsonPropertyName("logoDarkUrl")]
    public string? LogoDarkUrl { get; set; }

    [JsonPropertyName("bannerUrl")]
    public string? BannerUrl { get; set; }

    [JsonPropertyName("bannerDarkUrl")]
    public string? BannerDarkUrl { get; set; }

    [JsonPropertyName("logoMode")]
    public string? LogoMode { get; set; }
}

public sealed record PortalUnitSummaryDto
{
    public string DirectoryCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
}

public sealed record PortalCardDto
{
    public string Number { get; set; } = string.Empty;
    public string Device { get; set; } = "Card";
}

public sealed record PortalUnitDto
{
    public string DirectoryCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string EntryCode { get; set; } = string.Empty;
    public bool Hidden { get; set; }
    public IReadOnlyList<PortalCardDto> Cards { get; set; } = [];
    public string Email { get; set; } = string.Empty;
}

public sealed record BuzzRelayLabelDto
{
    public BuzzRelayLabelDto()
    {
    }

    [JsonConstructor]
    public BuzzRelayLabelDto(int relay, string name)
    {
        Relay = relay;
        Name = name;
    }

    public int Relay { get; set; }
    public string Name { get; set; } = string.Empty;
}

public sealed record PortalCapabilitiesDto
{
    public bool Enabled { get; set; }
    public bool BuzzEnabled { get; set; }
    public IReadOnlyList<int> BuzzRelays { get; set; } = [];
    public int PulseSeconds { get; set; } = 2;
    public int MaxRerollsPerDay { get; set; } = 1;
    public bool AutoSendReroll { get; set; }
    public bool ShowSnapshots { get; set; } = true;
    public bool AllowRequests { get; set; } = true;
    public bool RequirePasskeyForBuzz { get; set; }
    public IReadOnlyList<BuzzRelayLabelDto> BuzzRelayLabels { get; set; } = [];
    public IReadOnlyList<BuzzRelayLabelDto> AllBuzzRelayLabels { get; set; } = [];
    public IReadOnlyList<int> HiddenRelays { get; set; } = [];
}

public sealed record PortalRerollStatusDto
{
    public int UsedToday { get; set; }
    public int MaxPerDay { get; set; } = 1;
    public int RemainingToday { get; set; }
    public bool PendingSend { get; set; }
    public string? NextScheduledSend { get; set; }
}

public sealed record PortalMeReply
{
    public PortalGateDto Gate { get; set; } = new();
    public IReadOnlyList<PortalUnitSummaryDto> Units { get; set; } = [];
    public PortalUnitDto Unit { get; set; } = new();
    public PortalCapabilitiesDto Portal { get; set; } = new();
    public PortalRerollStatusDto Reroll { get; set; } = new();

    [JsonPropertyName("logoUrl")]
    public string? LogoUrl { get; set; }

    [JsonPropertyName("logoDarkUrl")]
    public string? LogoDarkUrl { get; set; }

    [JsonPropertyName("bannerUrl")]
    public string? BannerUrl { get; set; }

    [JsonPropertyName("bannerDarkUrl")]
    public string? BannerDarkUrl { get; set; }

    [JsonPropertyName("logoMode")]
    public string LogoMode { get; set; } = "with_name";
}

public sealed record PortalStatusReply
{
    public bool Available { get; set; } = true;
    public string? BusyReason { get; set; }
    public int? Percent { get; set; }
    public string? Phase { get; set; }
    public int CooldownSeconds { get; set; }
    public bool LiveRelaysSupported { get; set; }
}

public sealed record BuzzRequest
{
    public BuzzRequest()
    {
    }

    [JsonConstructor]
    public BuzzRequest(int relay, string? code = null)
    {
        Relay = relay;
        Code = code;
    }

    public int Relay { get; set; }
    public string? Code { get; set; }
}

public sealed record BuzzResponse
{
    public bool Ok { get; set; } = true;
    public bool AlreadyOpen { get; set; }
    public int? CooldownSeconds { get; set; }
}

public sealed record PortalCodeRequest
{
    public PortalCodeRequest()
    {
    }

    [JsonConstructor]
    public PortalCodeRequest(string? code)
    {
        Code = code;
    }

    public string? Code { get; set; }
}

public sealed record PortalRerollResponse
{
    public string EntryCode { get; set; } = string.Empty;
    public JsonElement? SyncedToGate { get; set; }
    public string? NextScheduledSend { get; set; }
    public int RemainingToday { get; set; }
}

public sealed record PortalVisibilityRequest
{
    public PortalVisibilityRequest()
    {
    }

    [JsonConstructor]
    public PortalVisibilityRequest(bool hidden, string? code = null)
    {
        Hidden = hidden;
        Code = code;
    }

    public bool Hidden { get; set; }
    public string? Code { get; set; }
}

public sealed record PortalVisibilityReply
{
    public bool Hidden { get; set; }
    public JsonElement? SyncedToGate { get; set; }
    public string? NextScheduledSend { get; set; }
}

public sealed record PortalActivityReply
{
    public IReadOnlyList<TransactionRowDto> Rows { get; set; } = [];
    public bool ShowSnapshots { get; set; }
}

public sealed record PortalReportRequest
{
    public PortalReportRequest()
    {
    }

    [JsonConstructor]
    public PortalReportRequest(string txKey, string txSource = "gate", string note = "", string? code = null)
    {
        TxKey = txKey;
        TxSource = txSource;
        Note = note;
        Code = code;
    }

    public string TxSource { get; set; } = "gate";
    public string TxKey { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public string? Code { get; set; }
}

public sealed record ResidentRequestDto
{
    public long Id { get; set; }
    public string Phone { get; set; } = string.Empty;
    public string DirectoryCode { get; set; } = string.Empty;
    public string? ResidentName { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Kind { get; set; } = "other";
    public string Note { get; set; } = string.Empty;
    public string Status { get; set; } = "pending";
    public string CreatedAt { get; set; } = string.Empty;
    public string? ReviewedBy { get; set; }
    public string? ReviewedAt { get; set; }
    public string? ReviewNote { get; set; }

    [JsonIgnore]
    public string KindLabel => Kind switch
    {
        "phone" => "Phone update",
        "hidden" => "Directory listing",
        "cardIssue" => "Lost remote / card",
        "other" => "Other",
        _ => Kind,
    };
}

public sealed record PortalRequestsReply
{
    public IReadOnlyList<ResidentRequestDto> Requests { get; set; } = [];
}

public sealed record CreateResidentRequestBody
{
    public CreateResidentRequestBody()
    {
    }

    [JsonConstructor]
    public CreateResidentRequestBody(
        string kind,
        Dictionary<string, string>? payload = null,
        string note = "",
        string? code = null)
    {
        Kind = kind;
        Payload = payload ?? [];
        Note = note;
        Code = code;
    }

    public string Kind { get; set; } = string.Empty;
    public Dictionary<string, string> Payload { get; set; } = [];
    public string Note { get; set; } = string.Empty;
    public string? Code { get; set; }
}

public sealed record PortalRelayOptionDto
{
    public int Relay { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool Hidden { get; set; }
}

public sealed record PortalGateRelaysDto
{
    public string Phone { get; set; } = string.Empty;
    public string SiteName { get; set; } = string.Empty;

    [JsonPropertyName("systemFamily")]
    public string SystemFamily { get; set; } = SystemFamilies.Series30;

    [JsonPropertyName("connType")]
    public string ConnType { get; set; } = ConnTypes.DksCellular;

    public IReadOnlyList<PortalRelayOptionDto> Relays { get; set; } = [];
}

public sealed record LinkedUnitPhoneDto
{
    public string GatePhone { get; set; } = string.Empty;
    public string DirectoryCode { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
}

public sealed record GatePhoneSyncDto
{
    public IReadOnlyList<string> UpdatedUnits { get; set; } = [];
    public string? NextScheduledSend { get; set; }
}

public sealed record MeProfileDto
{
    public string Username { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string PendingEmail { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public bool Dark { get; set; }
    public bool NotifyAccess { get; set; } = true;
    public bool NotifyAlerts { get; set; } = true;
    public Dictionary<string, AlertChannelPref>? AlertPrefs { get; set; }
    public Dictionary<string, List<int>> HiddenRelays { get; set; } = [];
    public IReadOnlyList<PortalGateRelaysDto> PortalRelays { get; set; } = [];
    public string? Warning { get; set; }
    public IReadOnlyList<LinkedUnitPhoneDto> LinkedUnits { get; set; } = [];
    public GatePhoneSyncDto? GatePhoneSync { get; set; }

    [JsonPropertyName("isServerAdmin")]
    public bool IsServerAdmin { get; set; }

    [JsonPropertyName("pendingShareInviteCount")]
    public int PendingShareInviteCount { get; set; }
}

public sealed record SsoIdentityInfoDto
{
    public string Provider { get; set; } = string.Empty;
    public string ProviderName { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string LinkedAt { get; set; } = string.Empty;
    public string? LastUsedAt { get; set; }
}

public sealed record SsoIdentitiesReply
{
    public IReadOnlyList<SsoIdentityInfoDto> Identities { get; set; } = [];
}

public sealed record PushSubscriptionInfoDto
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string? LastUsedAt { get; set; }
}

public sealed record PushSubscriptionsReply
{
    public string? PublicKey { get; set; }
    public IReadOnlyList<PushSubscriptionInfoDto> Subscriptions { get; set; } = [];
}

public sealed record FcmTokenInfoDto
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string? LastUsedAt { get; set; }
}

public sealed record FcmTokensReply
{
    public bool Enabled { get; set; }
    public IReadOnlyList<FcmTokenInfoDto> Tokens { get; set; } = [];
}

public sealed record PasskeyInfoDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Site { get; set; } = string.Empty;
    public bool Synced { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string? LastUsedAt { get; set; }
}

public sealed record PasskeysReply
{
    public IReadOnlyList<PasskeyInfoDto> Passkeys { get; set; } = [];
}

public sealed record PasskeyApprovalCodeReply
{
    public string Code { get; set; } = string.Empty;
    public int ExpiresIn { get; set; }
    public string? ExpiresAt { get; set; }
}

public sealed record BiometricKeyInfoDto
{
    public string Id { get; set; } = string.Empty;
    public string KeyId { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string? LastUsedAt { get; set; }
}

public sealed record BiometricKeysReply
{
    public IReadOnlyList<BiometricKeyInfoDto> Keys { get; set; } = [];
}

public sealed record AiClientRelayItemDto
{
    public int Relay { get; set; }
    public string Name { get; set; } = string.Empty;
}

public sealed record AiClientGateRelaysDto
{
    public string Phone { get; set; } = string.Empty;
    public string SiteName { get; set; } = string.Empty;
    public IReadOnlyList<AiClientRelayItemDto> Relays { get; set; } = [];
}

public sealed record AiClientSessionDto
{
    public string Id { get; set; } = string.Empty;
    public string ClientName { get; set; } = string.Empty;
    public string ClientType { get; set; } = "mcp";
    public IReadOnlyList<string> Scopes { get; set; } = [];
    public bool AllowActivity { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string LastSeen { get; set; } = string.Empty;
    public IReadOnlyList<AiClientGateRelaysDto> RelaySummary { get; set; } = [];
}

public sealed record AiClientsReply
{
    public IReadOnlyList<AiClientSessionDto> Clients { get; set; } = [];
}

public sealed record InstructionsPdfRequest
{
    public InstructionsPdfRequest()
    {
    }

    [JsonConstructor]
    public InstructionsPdfRequest(string? directoryCode = null, string? adminPhone = null)
    {
        DirectoryCode = directoryCode;
        AdminPhone = adminPhone;
    }

    public string? DirectoryCode { get; set; }
    public string? AdminPhone { get; set; }
}

public sealed record AddGateRequest
{
    public AddGateRequest()
    {
    }

    [JsonConstructor]
    public AddGateRequest(
        string? phoneNumber,
        string masterCode,
        string? dksUser,
        string? dksPassword,
        GateConfigDto? gateConfig = null,
        string? connType = null,
        string? dksPhone = null,
        string? netHost = null,
        int? netPort = null,
        string? serialDevice = null,
        int? serialBaud = null,
        string? bridgeDevice = null,
        string? bridgeClaimCode = null,
        string? bridgeName = null,
        string? systemFamily = null,
        string? boardModel = null,
        string? boardRevision = null,
        string? memPlus = null,
        bool? dkCloudEnabled = null,
        string? dkCloudEntrySystemId = null)
    {
        BridgeDevice = bridgeDevice;
        BridgeClaimCode = bridgeClaimCode;
        BridgeName = bridgeName;
        PhoneNumber = phoneNumber;
        MasterCode = masterCode;
        DksUser = dksUser;
        DksPassword = dksPassword;
        GateConfig = gateConfig ?? new();
        ConnType = connType;
        DksPhone = dksPhone;
        NetHost = netHost;
        NetPort = netPort;
        SerialDevice = serialDevice;
        SerialBaud = serialBaud;
        SystemFamily = systemFamily;
        BoardModel = boardModel;
        BoardRevision = boardRevision;
        MemPlus = memPlus;
        DkCloudEnabled = dkCloudEnabled;
        DkCloudEntrySystemId = dkCloudEntrySystemId;
    }

    /// <summary>Optional for direct links or when <see cref="DksPhone"/> is given (the server then allocates a key).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PhoneNumber { get; set; }

    public string MasterCode { get; set; } = string.Empty;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DksUser { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DksPassword { get; set; }

    public GateConfigDto GateConfig { get; set; } = new();

    [JsonPropertyName("connType")]
    public string? ConnType { get; set; }

    [JsonPropertyName("dksPhone")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DksPhone { get; set; }

    [JsonPropertyName("netHost")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NetHost { get; set; }

    [JsonPropertyName("netPort")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? NetPort { get; set; }

    [JsonPropertyName("serialDevice")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SerialDevice { get; set; }

    [JsonPropertyName("serialBaud")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SerialBaud { get; set; }

    /// <summary>Registered bridge device ID for <c>serial_bridge</c> gates.</summary>
    [JsonPropertyName("bridgeDevice")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BridgeDevice { get; set; }

    /// <summary>One-time <c>XXXX-XXXX</c> claim code that proves physical access to the bridge (<c>serial_bridge</c> only).</summary>
    [JsonPropertyName("bridgeClaimCode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BridgeClaimCode { get; set; }

    /// <summary>Optional display name for the claimed bridge (<c>serial_bridge</c> only).</summary>
    [JsonPropertyName("bridgeName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BridgeName { get; set; }

    [JsonPropertyName("systemFamily")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SystemFamily { get; set; }

    [JsonPropertyName("boardModel")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BoardModel { get; set; }

    [JsonPropertyName("boardRevision")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BoardRevision { get; set; }

    [JsonPropertyName("memPlus")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MemPlus { get; set; }

    [JsonPropertyName("dkCloudEnabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? DkCloudEnabled { get; set; }

    [JsonPropertyName("dkCloudEntrySystemId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DkCloudEntrySystemId { get; set; }
}

public sealed record GateAddStatusReply
{
    public JobDto? Job { get; set; }
}

public sealed record ConflictDecisionRequest
{
    public ConflictDecisionRequest()
    {
    }

    [JsonConstructor]
    public ConflictDecisionRequest(string kind, string key, string choice)
    {
        Kind = kind;
        Key = key;
        Choice = choice;
    }

    public string Kind { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string Choice { get; set; } = string.Empty;
}

public sealed record ResidentImportRequest
{
    public ResidentImportRequest()
    {
    }

    [JsonConstructor]
    public ResidentImportRequest(List<ResidentEditRequest> rows, bool? dryRun = null)
    {
        Rows = rows ?? [];
        DryRun = dryRun;
    }

    public List<ResidentEditRequest> Rows { get; set; } = [];
    public bool? DryRun { get; set; }
}

public sealed record ResidentImportErrorDto
{
    public int Row { get; set; }
    public string DirectoryCode { get; set; } = string.Empty;
    public string Error { get; set; } = string.Empty;
}

public sealed record ResidentImportReply
{
    public int Added { get; set; }
    public int Updated { get; set; }
    public bool DryRun { get; set; }
    public IReadOnlyList<ResidentImportErrorDto> Errors { get; set; } = [];
    public IReadOnlyList<SendChangeDto> Changes { get; set; } = [];
}

public sealed record BulkResidentsRequest
{
    public BulkResidentsRequest()
    {
    }

    [JsonConstructor]
    public BulkResidentsRequest(string action, IReadOnlyList<string> codes, int? securityLevel = null)
    {
        Action = action;
        Codes = codes ?? [];
        SecurityLevel = securityLevel;
    }

    public string Action { get; set; } = string.Empty;
    public IReadOnlyList<string> Codes { get; set; } = [];
    public int? SecurityLevel { get; set; }
}

public sealed record BulkResidentsReply
{
    public string? Action { get; set; }
    public int Count { get; set; }
    public int Updated { get; set; }
    public int Deleted { get; set; }
}

public sealed record ChangeDirDigitsRequest
{
    public ChangeDirDigitsRequest()
    {
    }

    [JsonConstructor]
    public ChangeDirDigitsRequest(int digits, bool confirm = false)
    {
        Digits = digits;
        Confirm = confirm;
    }

    public int Digits { get; set; }
    public bool Confirm { get; set; }
}

public sealed record DeviceRangeDto
{
    public string Name { get; set; } = string.Empty;
    public string From { get; set; } = string.Empty;
    public string To { get; set; } = string.Empty;
}

public sealed record ResidentPortalPrefsDto
{
    public bool Enabled { get; set; }
    public bool BuzzEnabled { get; set; }
    public List<int>? BuzzRelays { get; set; }
    public int PulseSeconds { get; set; } = 4;
    public int MaxRerollsPerDay { get; set; } = 2;
    public bool AutoSendReroll { get; set; }

    [JsonPropertyName("autoSendVisibility")]
    public bool AutoSendVisibility { get; set; }

    public bool ShowSnapshots { get; set; }
    public bool AllowRequests { get; set; } = true;
    public bool RequirePasskeyForBuzz { get; set; }

    [JsonPropertyName("allowSocialLogin")]
    public bool AllowSocialLogin { get; set; } = true;
}

public sealed record GateFeaturesDto
{
    public bool Floors { get; set; } = true;
    public bool Elevators { get; set; } = true;
}

public sealed record GateTrackerDto
{
    public bool Enabled { get; set; }
    public bool Tracker1 { get; set; }
    public bool Tracker2 { get; set; }
}

public sealed record TrackerPrefsUpdate(bool? Enabled = null, bool? Tracker1 = null, bool? Tracker2 = null);

public sealed record FeaturesPrefsUpdate(bool? Floors = null, bool? Elevators = null);

public sealed record GatePrefsDto
{
    [JsonPropertyName("revision")]
    public string? Revision { get; set; }

    public Dictionary<string, string> RelayLabels { get; set; } = [];
    public List<DeviceRangeDto> DeviceAssociation { get; set; } = [];
    public GateConfigDto? GateConfig { get; set; }
    public GateFeaturesDto? Features { get; set; }
    public GateTrackerDto? Tracker { get; set; }
    public string AdminPhone { get; set; } = string.Empty;
    public bool RequireStrongAdmin { get; set; }
    public ResidentPortalPrefsDto? ResidentPortal { get; set; }
    public GateAlertSettings? Alerts { get; set; }

    [JsonPropertyName("notes")]
    public IReadOnlyList<DormantNoteDto>? Notes { get; set; }
}

public sealed record ResidentPortalPrefsUpdate
{
    public bool? Enabled { get; init; }
    public bool? BuzzEnabled { get; init; }
    public List<int>? BuzzRelays { get; init; }
    public int? PulseSeconds { get; init; }
    public int? MaxRerollsPerDay { get; init; }
    public bool? AutoSendReroll { get; init; }

    [JsonPropertyName("autoSendVisibility")]
    public bool? AutoSendVisibility { get; init; }

    public bool? ShowSnapshots { get; init; }
    public bool? AllowRequests { get; init; }
    public bool? RequirePasskeyForBuzz { get; init; }

    [JsonPropertyName("allowSocialLogin")]
    public bool? AllowSocialLogin { get; init; }
}

public sealed record GatePrefsUpdate
{
    [JsonPropertyName("expectedRevision")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExpectedRevision { get; set; }

    public Dictionary<string, string>? RelayLabels { get; set; }
    public List<DeviceRangeDto>? DeviceAssociation { get; set; }
    public GateConfigPatchDto? GateConfig { get; set; }
    public FeaturesPrefsUpdate? Features { get; set; }
    public TrackerPrefsUpdate? Tracker { get; set; }
    public string? AdminPhone { get; set; }
    public bool? RequireStrongAdmin { get; set; }
    public ResidentPortalPrefsUpdate? ResidentPortal { get; set; }
    public GateAlertSettings? Alerts { get; set; }
}

public sealed record CameraChannelDto
{
    public int Channel { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? RtspUrl { get; set; }
    public List<int> Relays { get; set; } = [];
}

public sealed record CameraSettingsDto
{
    public bool Enabled { get; set; } = true;
    public string Serial { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Mode { get; set; } = "snapshots";
    public int ClockOffset { get; set; }
    public int Frames { get; set; } = 3;
    public int FramesAfter { get; set; }
    public int ClipTries { get; set; } = 2;
    public string Events { get; set; } = "access";
    public int BackfillHours { get; set; } = 24;
    public int KeepDays { get; set; }
    public List<CameraChannelDto> Channels { get; set; } = [];
    public string? SavedBy { get; set; }
    public string? SavedAt { get; set; }
}

public sealed record CameraSettingsReply
{
    public CameraSettingsDto? Settings { get; set; }
}

public sealed record SaveCameraSettingsRequest
{
    public bool Enabled { get; set; } = true;
    public string Serial { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string? Password { get; set; }
    public string Mode { get; set; } = "snapshots";
    public int ClockOffset { get; set; }
    public int Frames { get; set; } = 3;
    public int FramesAfter { get; set; }
    public int ClipTries { get; set; } = 2;
    public string Events { get; set; } = "access";
    public int BackfillHours { get; set; } = 24;
    public int KeepDays { get; set; }
    public List<CameraChannelDto> Channels { get; set; } = [];
}

public sealed record CameraTestChannelResultDto
{
    public int Channel { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? File { get; set; }
    public string? Error { get; set; }

    [JsonIgnore]
    public bool Ok => string.IsNullOrWhiteSpace(Error);
}

public sealed record CameraTestReply
{
    public bool Ok { get; set; }
    public IReadOnlyList<CameraTestChannelResultDto>? Results { get; set; }
    public IReadOnlyList<CameraTestChannelResultDto>? Channels { get; set; }
    public string? Error { get; set; }
}

public sealed record SnapshotMinuteDto
{
    public string Status { get; set; } = string.Empty;
    public IReadOnlyList<string> Files { get; set; } = [];
    public string? Error { get; set; }
    public string At { get; set; } = string.Empty;
}

public sealed record SnapshotProgressDto
{
    public int Minutes { get; set; }
    public int MinutesDone { get; set; }
    public int Frames { get; set; }
    public int FramesDone { get; set; }
    public string? Current { get; set; }
}

public sealed record SnapshotRunDto
{
    public string State { get; set; } = "done";
    public string? Minute { get; set; }
    public string? Error { get; set; }
    public bool Stopping { get; set; }
    public SnapshotProgressDto? Progress { get; set; }
}

public sealed record SnapshotsReply
{
    public Dictionary<string, SnapshotMinuteDto> Snapshots { get; set; } = [];
    public SnapshotRunDto? Run { get; set; }
}

public sealed record PullArchiveEntryDto
{
    public long Id { get; set; }
    public string PulledAt { get; set; } = string.Empty;
    public string Actor { get; set; } = string.Empty;
    public int ResidentsCount { get; set; }
    public int CardsCount { get; set; }
}

public sealed record PullArchiveReply
{
    public IReadOnlyList<PullArchiveEntryDto> Pulls { get; set; } = [];
}

public sealed record PullArchiveDiffReply
{
    public PullArchiveEntryDto Pull { get; set; } = new();
    public IReadOnlyList<SendChangeDto> Changes { get; set; } = [];
}

public sealed record HistoryDetailDto
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Change { get; set; } = string.Empty;
    public IReadOnlyList<SendFieldChangeDto> Fields { get; set; } = [];
}

public sealed record HistoryRevertedByDto
{
    public string Id { get; set; } = string.Empty;
    public string User { get; set; } = string.Empty;
    public string Time { get; set; } = string.Empty;
}

public sealed record HistoryEventDto
{
    public string Id { get; set; } = string.Empty;
    public string Time { get; set; } = string.Empty;
    public string User { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string? Result { get; set; }
    public string? Error { get; set; }
    public IReadOnlyList<HistoryDetailDto> Details { get; set; } = [];
    public bool Revertible { get; set; }
    public HistoryRevertedByDto? RevertedBy { get; set; }

    [JsonPropertyName("notes")]
    public IReadOnlyList<DormantNoteDto>? Notes { get; set; }
}

public sealed record GateUserDto
{
    public string Username { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string PendingEmail { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public bool Invited { get; set; }
    public string Role { get; set; } = "readonly";
    public string GrantedBy { get; set; } = string.Empty;
    public string GrantedAt { get; set; } = string.Empty;
    public string? LastSignIn { get; set; }
    public IReadOnlyList<string> SsoProviders { get; set; } = [];

    [JsonPropertyName("ssoProviderId")]
    public string? SsoProviderId { get; set; }

    [JsonPropertyName("ssoMode")]
    public string SsoMode { get; set; } = "off";

    [JsonPropertyName("passkeyCount")]
    public int PasskeyCount { get; set; }

    [JsonPropertyName("biometricKeyCount")]
    public int BiometricKeyCount { get; set; }

    [JsonPropertyName("portalUnits")]
    public List<string> PortalUnits { get; set; } = [];
}

public sealed record CreateGateUserRequest
{
    public CreateGateUserRequest()
    {
    }

    [JsonConstructor]
    public CreateGateUserRequest(string username, string role = "readonly", string? email = null, string? password = null)
    {
        Username = username;
        Role = role;
        Email = email;
        Password = password;
    }

    public string Username { get; set; } = string.Empty;
    public string Role { get; set; } = "readonly";
    public string? Email { get; set; }
    public string? Password { get; set; }
}

public sealed record CreateGateUserReply
{
    public IReadOnlyList<GateUserDto> Users { get; set; } = [];
    public bool Invited { get; set; }
}

public sealed record UpdateGateUserRequest
{
    public UpdateGateUserRequest()
    {
    }

    [JsonConstructor]
    public UpdateGateUserRequest(
        string? role = null,
        string? email = null,
        string? phone = null,
        string? ssoMode = null,
        string? ssoProviderId = null)
    {
        Role = role;
        Email = email;
        Phone = phone;
        SsoMode = ssoMode;
        SsoProviderId = ssoProviderId;
    }

    [JsonPropertyName("role")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Role { get; set; }

    [JsonPropertyName("email")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Email { get; set; }

    [JsonPropertyName("phone")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Phone { get; set; }

    [JsonPropertyName("ssoMode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SsoMode { get; set; }

    [JsonPropertyName("ssoProviderId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SsoProviderId { get; set; }
}

public sealed record UpdateGateUserReply
{
    [JsonPropertyName("users")]
    public IReadOnlyList<GateUserDto> Users { get; set; } = [];

    [JsonPropertyName("warning")]
    public string? Warning { get; set; }

    [JsonPropertyName("invited")]
    public bool Invited { get; set; }

    [JsonPropertyName("shareInvite")]
    public GateShareInvite? ShareInvite { get; set; }
}

public sealed record ForcePasswordResetRequest
{
    public ForcePasswordResetRequest()
    {
    }

    [JsonConstructor]
    public ForcePasswordResetRequest(string? password = null)
    {
        Password = password;
    }

    [JsonPropertyName("password")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Password { get; set; }
}

public sealed record ForcePasswordResetReply
{
    [JsonPropertyName("users")]
    public IReadOnlyList<GateUserDto> Users { get; set; } = [];

    [JsonPropertyName("resetEmailSent")]
    public bool ResetEmailSent { get; set; }

    [JsonPropertyName("sessionsRevoked")]
    public int SessionsRevoked { get; set; }

    [JsonPropertyName("warning")]
    public string? Warning { get; set; }
}

public sealed record ClearUserMfaReply
{
    [JsonPropertyName("users")]
    public IReadOnlyList<GateUserDto> Users { get; set; } = [];

    [JsonPropertyName("passkeysRemoved")]
    public int PasskeysRemoved { get; set; }

    [JsonPropertyName("biometricKeysRemoved")]
    public int BiometricKeysRemoved { get; set; }
}

public sealed record RemoveGateUserReply
{
    [JsonPropertyName("users")]
    public IReadOnlyList<GateUserDto> Users { get; set; } = [];

    [JsonPropertyName("portalDeactivated")]
    public bool PortalDeactivated { get; set; }

    [JsonPropertyName("userDeleted")]
    public bool UserDeleted { get; set; }
}

public sealed record HistoryReply
{
    public IReadOnlyList<HistoryEventDto> Events { get; set; } = [];
    public IReadOnlyList<GateUserDto> Users { get; set; } = [];
}

public sealed record DormantEntryDto
{
    public string DirectoryCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = "Resident";
    public string EntryCode { get; set; } = string.Empty;
    public IReadOnlyList<string> Cards { get; set; } = [];
    public string? LastSeen { get; set; }
    public int TotalEvents { get; set; }
}

public sealed record DormantCardEntryDto
{
    public string CardNumber { get; set; } = string.Empty;
    public string DirectoryCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = "Resident";
    public string? LastSeen { get; set; }
    public int TotalEvents { get; set; }
}

public sealed record DormantCodeEntryDto
{
    public string EntryCode { get; set; } = string.Empty;
    public string DirectoryCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = "Resident";
    public string? LastSeen { get; set; }
    public int TotalEvents { get; set; }
}

public sealed record UnknownCardActivityDto
{
    public string CardNumber { get; set; } = string.Empty;
    public int Uses { get; set; }
    public int Admits { get; set; }
    public int Denies { get; set; }
    public string LastSeen { get; set; } = string.Empty;
}

public sealed record EntryCodeUsageDto
{
    public string EntryCode { get; set; } = string.Empty;
    public string DirectoryCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Uses { get; set; }
    public int DistinctDays { get; set; }
    public int OffHoursUses { get; set; }
    public bool Flagged { get; set; }
}

public sealed record AuditDayBucketDto
{
    public string Date { get; set; } = string.Empty;
    public int Admits { get; set; }
    public int Denies { get; set; }
}

public sealed record AuditTrafficDto
{
    public int TotalEvents { get; set; }
    public int Admits { get; set; }
    public int Denies { get; set; }
    public int Holds { get; set; }
    public int OpenCycles { get; set; }
    public IReadOnlyList<int> ByHour { get; set; } = [];
    public IReadOnlyList<AuditDayBucketDto> ByDay { get; set; } = [];
}

public sealed record AccessAuditReply
{
    public int Days { get; set; } = 90;
    public IReadOnlyList<DormantEntryDto> Dormant { get; set; } = [];
    public IReadOnlyList<DormantCardEntryDto> DormantCards { get; set; } = [];
    public IReadOnlyList<DormantCodeEntryDto> DormantCodes { get; set; } = [];
    public IReadOnlyList<UnknownCardActivityDto> UnknownCards { get; set; } = [];
    public IReadOnlyList<EntryCodeUsageDto> EntryCodes { get; set; } = [];
    public AuditTrafficDto Traffic { get; set; } = new();
}

public sealed record SuspiciousReportDto
{
    public long Id { get; set; }
    public string DirectoryCode { get; set; } = string.Empty;
    public string? ResidentName { get; set; }
    public string Username { get; set; } = string.Empty;
    public string TxSummary { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public string Status { get; set; } = "open";
    public string CreatedAt { get; set; } = string.Empty;
    public string? ReviewNote { get; set; }
}

public sealed record SuspiciousReportsReply
{
    public IReadOnlyList<SuspiciousReportDto> Reports { get; set; } = [];
}

public sealed record ResolveReportRequest
{
    public ResolveReportRequest()
    {
    }

    [JsonConstructor]
    public ResolveReportRequest(string reviewNote = "")
    {
        ReviewNote = reviewNote;
    }

    public string ReviewNote { get; set; } = string.Empty;
}

public sealed record ReviewResidentRequestBody
{
    public ReviewResidentRequestBody()
    {
    }

    [JsonConstructor]
    public ReviewResidentRequestBody(string decision, bool apply = false, string reviewNote = "")
    {
        Decision = decision;
        Apply = apply;
        ReviewNote = reviewNote;
    }

    public string Decision { get; set; } = string.Empty;
    public bool Apply { get; set; }
    public string ReviewNote { get; set; } = string.Empty;
}

public sealed record ScheduleInputDto
{
    public ScheduleInputDto()
    {
    }

    [JsonConstructor]
    public ScheduleInputDto(List<int> days, string time, List<string> actions, bool enabled = true)
    {
        Days = days ?? [];
        Time = time;
        Actions = actions ?? [];
        Enabled = enabled;
    }

    public List<int> Days { get; set; } = [];
    public string Time { get; set; } = string.Empty;
    public List<string> Actions { get; set; } = [];
    public bool Enabled { get; set; } = true;
}

public sealed record ScheduleDto
{
    public string Id { get; set; } = string.Empty;
    public IReadOnlyList<int> Days { get; set; } = [];
    public string Time { get; set; } = string.Empty;
    public IReadOnlyList<string> Actions { get; set; } = [];
    public bool Enabled { get; set; } = true;
    public string User { get; set; } = string.Empty;
    public string? LastRun { get; set; }
    public string? LastResult { get; set; }
    public string? LastError { get; set; }
    public string? NextRun { get; set; }
    public bool Queued { get; set; }
}

public sealed record SchedulesReply
{
    public IReadOnlyList<ScheduleDto> Schedules { get; set; } = [];
}

// One selectable option for an enum-kind board setting.
public sealed record GateSettingOptionDto
{
    public GateSettingOptionDto()
    {
    }

    [JsonConstructor]
    public GateSettingOptionDto(string value, string label)
    {
        Value = value ?? string.Empty;
        Label = label ?? string.Empty;
    }

    [JsonPropertyName("value")]
    public string Value { get; set; } = string.Empty;

    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;
}

public sealed record GateSettingRowDto
{
    public string Key { get; set; } = string.Empty;
    public string Group { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Offset { get; set; }
    public int Size { get; set; }
    public string Value { get; set; } = string.Empty;
    public string Gate { get; set; } = string.Empty;
    public bool Editable { get; set; }
    public bool Secret { get; set; }
    public string? Note { get; set; }
    public int? MaxLength { get; set; }

    [JsonPropertyName("kind")]
    public string? Kind { get; set; }

    [JsonPropertyName("min")]
    public int? Min { get; set; }

    [JsonPropertyName("max")]
    public int? Max { get; set; }

    [JsonPropertyName("options")]
    public IReadOnlyList<GateSettingOptionDto>? Options { get; set; }

    [JsonPropertyName("minFwRev")]
    public int? MinFwRev { get; set; }

    [JsonPropertyName("maxFwRev")]
    public int? MaxFwRev { get; set; }

    [JsonPropertyName("help")]
    public string? Help { get; set; }

    [JsonPropertyName("requires")]
    public string? Requires { get; set; }

    [JsonPropertyName("dormant")]
    public SettingDormancyDto? Dormant { get; set; }
}

/// <summary>Per-field dormancy annotation attached to <see cref="GateSettingRowDto.Dormant"/> when a stored value is inactive.</summary>
public sealed record SettingDormancyDto
{
    [JsonPropertyName("code")]
    public string Code { get; set; } = string.Empty;

    [JsonPropertyName("extent")]
    public string Extent { get; set; } = "whole";

    [JsonPropertyName("controlledBy")]
    public string ControlledBy { get; set; } = string.Empty;

    [JsonPropertyName("reason")]
    public string Reason { get; set; } = string.Empty;

    [JsonPropertyName("storedValue")]
    public string? StoredValue { get; set; }

    [JsonPropertyName("dormantRelays")]
    public IReadOnlyList<int>? DormantRelays { get; set; }
}

/// <summary>Aggregated dormant-value visibility note returned in <c>notes[]</c> across API replies.</summary>
public sealed record DormantNoteDto
{
    [JsonPropertyName("scope")]
    public string Scope { get; set; } = string.Empty;

    [JsonPropertyName("code")]
    public string Code { get; set; } = string.Empty;

    [JsonPropertyName("key")]
    public string Key { get; set; } = string.Empty;

    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;

    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;

    [JsonPropertyName("keys")]
    public IReadOnlyList<string>? Keys { get; set; }
}

public sealed record SettingsReply
{
    [JsonPropertyName("revision")]
    public string? Revision { get; set; }

    /// <summary>
    /// Relays this gate offers to open, read together with <see cref="Revision"/>. Null when the server does not send it.
    /// </summary>
    [JsonPropertyName("openableRelays")]
    public IReadOnlyList<int>? OpenableRelays { get; set; }

    public string Pulled { get; set; } = string.Empty;
    public string Saved { get; set; } = string.Empty;
    public IReadOnlyList<GateSettingRowDto> Fields { get; set; } = [];

    [JsonPropertyName("systemFamily")]
    public string SystemFamily { get; set; } = SystemFamilies.Series30;

    [JsonPropertyName("boardInfo")]
    public BoardInfoDto? BoardInfo { get; set; }

    [JsonPropertyName("notes")]
    public IReadOnlyList<DormantNoteDto>? Notes { get; set; }
}

/// <summary>A setting changed by a save. <see cref="To"/> is masked for secrets.</summary>
public sealed record SavedSettingDto
{
    public string Key { get; set; } = string.Empty;
    public string To { get; set; } = string.Empty;
}

public sealed record SettingsSaveReply
{
    [JsonPropertyName("revision")]
    public string? Revision { get; set; }

    /// <summary>Settings whose stored value changed. A sent value the board already held is not listed.</summary>
    public IReadOnlyList<SavedSettingDto> Changed { get; set; } = [];

    public IReadOnlyList<int> ChangedBlocks { get; set; } = [];
}

public sealed record GateLoginDto
{
    [JsonPropertyName("revision")]
    public string? Revision { get; set; }

    public string DksUser { get; set; } = string.Empty;
    public bool DksPasswordSet { get; set; }

    [JsonPropertyName("connType")]
    public string ConnType { get; set; } = ConnTypes.DksCellular;

    [JsonPropertyName("capabilities")]
    [AllowNull]
    public GateCapabilities Capabilities
    {
        get;
        set => field = value ?? GateCapabilities.EmptyRestricted;
    } = GateCapabilities.EmptyRestricted;

    [JsonPropertyName("systemFamily")]
    public string SystemFamily { get; set; } = string.Empty;

    [JsonPropertyName("boardInfo")]
    public BoardInfoDto? BoardInfo { get; set; }

    [JsonPropertyName("dksPhone")]
    public string? DksPhone { get; set; }

    [JsonPropertyName("netHost")]
    public string? NetHost { get; set; }

    [JsonPropertyName("netPort")]
    public int? NetPort { get; set; }

    [JsonPropertyName("serialDevice")]
    public string? SerialDevice { get; set; }

    [JsonPropertyName("serialBaud")]
    public int? SerialBaud { get; set; }

    /// <summary>The gate's Serial Bridge, when its connection type is <c>serial_bridge</c>.</summary>
    [JsonPropertyName("bridge")]
    public BridgeDeviceInfo? Bridge { get; set; }

    [JsonPropertyName("boardModel")]
    public string? BoardModel { get; set; }

    [JsonPropertyName("boardRevision")]
    public string? BoardRevision { get; set; }

    [JsonPropertyName("memPlus")]
    public string? MemPlus { get; set; }

    [JsonPropertyName("profileCheck")]
    public ProfileCheckDto? ProfileCheck { get; set; }

    [JsonPropertyName("relayHolds")]
    [AllowNull]
    public IReadOnlyList<RelayHoldDto> RelayHolds
    {
        get;
        set => field = value ?? [];
    } = [];

    [JsonPropertyName("dkCloudEnabled")]
    public bool DkCloudEnabled { get; set; }

    [JsonPropertyName("dkCloudEntrySystemId")]
    public string? DkCloudEntrySystemId { get; set; }
}

/// <summary>
/// Reply to <c>PUT /api/gates/:phone/login</c>. <see cref="Checking"/> is true (HTTP 202) when a new master code
/// or connection type is being checked by a residents pull and is only saved once that pull succeeds.
/// </summary>
public sealed record GateLoginUpdateReply
{
    public bool Changed { get; set; }
    public bool Checking { get; set; }

    [JsonPropertyName("jobId")]
    public string? JobId { get; set; }

    [JsonPropertyName("revision")]
    public string? Revision { get; set; }

    /// <summary>Full login snapshot decoded from the HTTP 200 or 202 response body when present.</summary>
    [JsonIgnore]
    public GateLoginDto? Login { get; set; }
}

public sealed record GateLoginUpdateRequest
{
    public GateLoginUpdateRequest()
    {
    }

    [JsonConstructor]
    public GateLoginUpdateRequest(
        string? dksUser,
        string? dksPassword = null,
        string? masterCode = null,
        string? connType = null,
        string? dksPhone = null,
        string? netHost = null,
        int? netPort = null,
        string? serialDevice = null,
        int? serialBaud = null,
        string? bridgeDevice = null,
        string? boardModel = null,
        string? boardRevision = null,
        string? memPlus = null,
        bool? dkCloudEnabled = null,
        string? dkCloudEntrySystemId = null,
        string? expectedRevision = null)
    {
        BridgeDevice = bridgeDevice;
        DksUser = dksUser;
        DksPassword = dksPassword;
        MasterCode = masterCode;
        ConnType = connType;
        DksPhone = dksPhone;
        NetHost = netHost;
        NetPort = netPort;
        SerialDevice = serialDevice;
        SerialBaud = serialBaud;
        BoardModel = boardModel;
        BoardRevision = boardRevision;
        MemPlus = memPlus;
        DkCloudEnabled = dkCloudEnabled;
        DkCloudEntrySystemId = dkCloudEntrySystemId;
        ExpectedRevision = expectedRevision;
    }

    /// <summary>Null keeps the saved DKS user (direct links store none).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DksUser { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DksPassword { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MasterCode { get; set; }

    [JsonPropertyName("connType")]
    public string? ConnType { get; set; }

    /// <summary>Null keeps the saved System Phone; an empty string clears it.</summary>
    [JsonPropertyName("dksPhone")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DksPhone { get; set; }

    [JsonPropertyName("netHost")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NetHost { get; set; }

    [JsonPropertyName("netPort")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? NetPort { get; set; }

    [JsonPropertyName("serialDevice")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SerialDevice { get; set; }

    [JsonPropertyName("serialBaud")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SerialBaud { get; set; }

    /// <summary>Registered bridge device ID for <c>serial_bridge</c> gates.</summary>
    [JsonPropertyName("bridgeDevice")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BridgeDevice { get; set; }

    /// <summary>Null keeps the saved board model; an empty string clears it.</summary>
    [JsonPropertyName("boardModel")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BoardModel { get; set; }

    /// <summary>Null keeps the saved board revision; an empty string clears it.</summary>
    [JsonPropertyName("boardRevision")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BoardRevision { get; set; }

    /// <summary>Null keeps the saved MemPLUS value; an empty string clears it.</summary>
    [JsonPropertyName("memPlus")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MemPlus { get; set; }

    /// <summary>Nullable patch field; omitted from JSON when null.</summary>
    [JsonPropertyName("dkCloudEnabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? DkCloudEnabled { get; set; }

    /// <summary>Nullable patch field; omitted from JSON when null.</summary>
    [JsonPropertyName("dkCloudEntrySystemId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DkCloudEntrySystemId { get; set; }

    /// <summary>Optimistic concurrency revision from the loaded login baseline; omitted when null.</summary>
    [JsonPropertyName("expectedRevision")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExpectedRevision { get; set; }
}

public sealed record GateUsersReply
{
    public IReadOnlyList<GateUserDto> Users { get; set; } = [];
}

public sealed record ShareGateRequest
{
    public ShareGateRequest()
    {
    }

    [JsonConstructor]
    public ShareGateRequest(string username, string role)
    {
        Username = username;
        Role = role;
    }

    public string Username { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
}

public sealed record ApiKeyInfoDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Role { get; set; } = "readonly";
    public IReadOnlyList<string>? Scopes { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string? ExpiresAt { get; set; }
    public string? LastUsedAt { get; set; }
}

public sealed record ApiKeysReply
{
    public IReadOnlyList<ApiKeyInfoDto> ApiKeys { get; set; } = [];
}

public sealed record CreateApiKeyRequest
{
    public CreateApiKeyRequest()
    {
    }

    [JsonConstructor]
    public CreateApiKeyRequest(string name, string role = "readonly", int expiresDays = 0, IReadOnlyList<string>? scopes = null)
    {
        Name = name;
        Role = role;
        ExpiresDays = expiresDays;
        Scopes = scopes;
    }

    public string Name { get; set; } = string.Empty;
    public string Role { get; set; } = "readonly";
    public int ExpiresDays { get; set; }
    public IReadOnlyList<string>? Scopes { get; set; }
}

public sealed record CreateApiKeyResponse
{
    public string Key { get; set; } = string.Empty;
    public ApiKeyInfoDto ApiKey { get; set; } = new();
}

public sealed record WebhookInfoDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public IReadOnlyList<string> Events { get; set; } = [];
    public bool Enabled { get; set; } = true;
    public string CreatedBy { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
}

public sealed record WebhooksReply
{
    public IReadOnlyList<WebhookInfoDto> Webhooks { get; set; } = [];
    public IReadOnlyList<string> AvailableEvents { get; set; } = [];
}

public sealed record CreateWebhookRequest
{
    public CreateWebhookRequest()
    {
    }

    [JsonConstructor]
    public CreateWebhookRequest(string name, string url, List<string> events, bool enabled = true)
    {
        Name = name;
        Url = url;
        Events = events ?? [];
        Enabled = enabled;
    }

    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public List<string> Events { get; set; } = [];
    public bool Enabled { get; set; } = true;
}

public sealed record CreateWebhookResponse
{
    public WebhookInfoDto Webhook { get; set; } = new();
    public string Secret { get; set; } = string.Empty;
}

public sealed record WebhookTestReply
{
    public bool Ok { get; set; }
    public int Status { get; set; }
    public string? Error { get; set; }
}

public sealed record LoginAuditEntryDto
{
    public long Id { get; set; }
    public string? Username { get; set; }
    public string Identifier { get; set; } = string.Empty;
    public string? Role { get; set; }
    public string Method { get; set; } = string.Empty;
    public string Outcome { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public string Ip { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
}

public sealed record LoginAuditReply
{
    public IReadOnlyList<LoginAuditEntryDto> Entries { get; set; } = [];
}

public sealed record UpdateMeRequest
{
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public bool? Dark { get; set; }
    public bool? NotifyAccess { get; set; }
    public bool? NotifyAlerts { get; set; }
    public Dictionary<string, AlertChannelPref>? AlertPrefs { get; set; }
    public Dictionary<string, List<int>>? HiddenRelays { get; set; }
    public string? Password { get; set; }
}

public sealed record PasskeyAssertionRequest
{
    public PasskeyAssertionRequest()
    {
    }

    [JsonConstructor]
    public PasskeyAssertionRequest(JsonElement response)
    {
        Response = response;
    }

    public JsonElement Response { get; set; }
}

public sealed record PasskeyRegisterOptionsRequest
{
    public PasskeyRegisterOptionsRequest()
    {
    }

    [JsonConstructor]
    public PasskeyRegisterOptionsRequest(string? password = null, string? approval = null)
    {
        Password = password;
        Approval = approval;
    }

    public string? Password { get; set; }
    public string? Approval { get; set; }
}

public sealed record PasskeyRegisterRequest
{
    public PasskeyRegisterRequest()
    {
    }

    [JsonConstructor]
    public PasskeyRegisterRequest(string name, JsonElement response)
    {
        Name = name;
        Response = response;
    }

    public string Name { get; set; } = string.Empty;
    public JsonElement Response { get; set; }
}

public sealed record AlertCategoryMeta
{
    public AlertCategoryMeta()
    {
    }

    public AlertCategoryMeta(string key, string label, string description)
    {
        Key = key;
        Label = label;
        Description = description;
    }

    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

public sealed record AlertPrefRow
{
    public AlertPrefRow()
    {
    }

    public AlertPrefRow(string key, string label, string description, bool email, bool push)
    {
        Key = key;
        Label = label;
        Description = description;
        Email = email;
        Push = push;
    }

    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool Email { get; set; }
    public bool Push { get; set; }
}

public sealed record AlertChannelPref
{
    public AlertChannelPref()
    {
    }

    [JsonConstructor]
    public AlertChannelPref(bool email, bool push)
    {
        Email = email;
        Push = push;
    }

    public bool Email { get; set; }
    public bool Push { get; set; }
}

public sealed record AlertExtraRecipient
{
    public string Email { get; set; } = string.Empty;
    public string? Label { get; set; }
    public List<string> Categories { get; set; } = [];
}

public sealed record RepeatedDeniedRule
{
    public bool Enabled { get; set; } = true;
    public int Threshold { get; set; } = 3;
    public int WindowMinutes { get; set; } = 10;
}

public sealed record GateAlertSettings
{
    public List<AlertExtraRecipient> ExtraRecipients { get; set; } = [];
    public RepeatedDeniedRule RepeatedDenied { get; set; } = new();

    public static GateAlertSettings CreateDefault() => new()
    {
        ExtraRecipients = [],
        RepeatedDenied = new RepeatedDeniedRule
        {
            Enabled = true,
            Threshold = 3,
            WindowMinutes = 10,
        },
    };
}

public sealed record OutboxEmailInfo
{
    public long Id { get; set; }
    public string To { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string? Category { get; set; }
    public string Status { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public string? Error { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string? SentAt { get; set; }
}

public sealed record GateEmailsReply
{
    public bool EmailEnabled { get; set; }
    public List<OutboxEmailInfo> Emails { get; set; } = [];
}

public sealed record TestAlertRequest
{
    public TestAlertRequest()
    {
    }

    [JsonConstructor]
    public TestAlertRequest(string category)
    {
        Category = category;
    }

    public string Category { get; set; } = AlertCategories.GateFailures;
}

public sealed record TestAlertReply
{
    public bool Ok { get; set; }
    public int Emailed { get; set; }
    public int Pushed { get; set; }
}

public static class AlertCategories
{
    public const string GateFailures = "gateFailures";
    public const string SuspiciousReports = "suspiciousReports";
    public const string ResidentRequests = "residentRequests";
    public const string ResidentChanges = "residentChanges";
    public const string RepeatedDenied = "repeatedDenied";
    public const string AdminAudit = "adminAudit";

    public static IReadOnlyList<AlertCategoryMeta> All { get; } =
    [
        new(
            GateFailures,
            "Gate & schedule failures",
            "Send failures, failed schedules, and hold auto-release failures"),
        new(
            SuspiciousReports,
            "Suspicious activity reports",
            "When a resident flags an unfamiliar gate event"),
        new(
            ResidentRequests,
            "Resident requests",
            "When a resident submits a change request"),
        new(
            ResidentChanges,
            "Resident self-service changes",
            "Entry code rerolls, call-box phone updates, and directory visibility"),
        new(
            RepeatedDenied,
            "Repeated denied entry codes",
            "Multiple denied keypad codes within a short window"),
        new(
            AdminAudit,
            "Admin audit changes",
            "Changes sent to gate, gate settings saved, or user access updated"),
    ];

    public static IReadOnlyList<string> OperationalKeys { get; } =
    [
        GateFailures,
        SuspiciousReports,
        ResidentRequests,
        ResidentChanges,
        RepeatedDenied,
    ];

    public static string LabelFor(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return string.Empty;
        }

        foreach (var cat in All)
        {
            if (string.Equals(cat.Key, key, StringComparison.Ordinal))
            {
                return cat.Label;
            }
        }

        return key;
    }

    public static Dictionary<string, AlertChannelPref> Resolve(
        IReadOnlyDictionary<string, AlertChannelPref>? alertPrefs,
        bool notifyAlerts = true)
    {
        var resolved = new Dictionary<string, AlertChannelPref>(All.Count, StringComparer.Ordinal);
        foreach (var cat in All)
        {
            var defaultEnabled = !string.Equals(cat.Key, AdminAudit, StringComparison.Ordinal) && notifyAlerts;
            if (alertPrefs is not null
                && alertPrefs.TryGetValue(cat.Key, out var pref)
                && pref is not null)
            {
                resolved[cat.Key] = new AlertChannelPref(pref.Email, pref.Push);
            }
            else
            {
                resolved[cat.Key] = new AlertChannelPref(defaultEnabled, defaultEnabled);
            }
        }

        return resolved;
    }
}

// --- Per-Gate OAuth / OIDC SSO (Staff/Admin Only) ---

public sealed record GateSsoRoleMapDto
{
    public GateSsoRoleMapDto()
    {
    }

    [JsonConstructor]
    public GateSsoRoleMapDto(string? claim = null, Dictionary<string, string>? map = null)
    {
        Claim = claim;
        Map = map ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }

    public string? Claim { get; set; }
    public Dictionary<string, string> Map { get; set; } = new(StringComparer.Ordinal);
}

public sealed record GateSsoProviderDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Issuer { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public bool HasClientSecret { get; set; }
    public string RedirectUri { get; set; } = string.Empty;
    public IReadOnlyList<string> RedirectUris { get; set; } = [];
    public IReadOnlyList<string> AllowedDomains { get; set; } = [];
    public bool AutoCreate { get; set; }
    public GateSsoRoleMapDto? RoleMap { get; set; }
    public IReadOnlyList<string> StrongAcrs { get; set; } = [];
    public int MaxAgeHours { get; set; }
    public bool Passwords { get; set; } = true;
    public bool DefaultForNew { get; set; }
    public bool ShowOnLogin { get; set; }
    public bool NativeGoogle { get; set; }
    public bool Enabled { get; set; } = true;
    public string? TestedAt { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

public sealed record GateSsoListReply
{
    public IReadOnlyList<GateSsoProviderDto> Providers { get; set; } = [];
    public string CallbackBaseUrl { get; set; } = string.Empty;
}

public sealed record GateSsoProviderReply
{
    public GateSsoProviderDto Provider { get; set; } = new();
}

public sealed record GateSsoWriteRequest
{
    public GateSsoWriteRequest()
    {
    }

    [JsonConstructor]
    public GateSsoWriteRequest(
        string name,
        string issuer,
        string clientId,
        string? clientSecret = null,
        List<string>? allowedDomains = null,
        bool autoCreate = false,
        GateSsoRoleMapDto? roleMap = null,
        List<string>? strongAcrs = null,
        int maxAgeHours = 0,
        bool passwords = true,
        bool defaultForNew = false,
        bool showOnLogin = false,
        bool nativeGoogle = false,
        bool enabled = true)
    {
        Name = name ?? string.Empty;
        Issuer = issuer ?? string.Empty;
        ClientId = clientId ?? string.Empty;
        ClientSecret = clientSecret;
        AllowedDomains = allowedDomains ?? [];
        AutoCreate = autoCreate;
        RoleMap = roleMap;
        StrongAcrs = strongAcrs;
        MaxAgeHours = maxAgeHours;
        Passwords = passwords;
        DefaultForNew = defaultForNew;
        ShowOnLogin = showOnLogin;
        NativeGoogle = nativeGoogle;
        Enabled = enabled;
    }

    public string Name { get; set; } = string.Empty;
    public string Issuer { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public string? ClientSecret { get; set; }
    public List<string> AllowedDomains { get; set; } = [];
    public bool AutoCreate { get; set; }
    public GateSsoRoleMapDto? RoleMap { get; set; }
    public List<string>? StrongAcrs { get; set; }
    public int MaxAgeHours { get; set; }
    public bool Passwords { get; set; } = true;
    public bool DefaultForNew { get; set; }
    public bool ShowOnLogin { get; set; }
    public bool NativeGoogle { get; set; }
    public bool Enabled { get; set; } = true;
}

public sealed record GateSsoTestReply
{
    public bool Ok { get; set; }
    public bool IssuerMatch { get; set; }
    public string? Issuer { get; set; }
    public string? AuthorizationEndpoint { get; set; }
    public string? TokenEndpoint { get; set; }
    public int JwksCount { get; set; }
    public string? TestedAt { get; set; }
    public string? Error { get; set; }
}

public sealed record GateSsoApplyAllRequest
{
    public GateSsoApplyAllRequest()
    {
    }

    [JsonConstructor]
    public GateSsoApplyAllRequest(string ssoMode)
    {
        SsoMode = ssoMode ?? "optional";
    }

    public string SsoMode { get; set; } = "optional";
}

public sealed record GateSsoApplyAllReply
{
    public bool Ok { get; set; } = true;
    public int UpdatedCount { get; set; }
    public IReadOnlyList<GateUserDto> Users { get; set; } = [];
}

// --- Per-Gate Custom Domain ---

public sealed record GateDomainRecordDto
{
    public string Domain { get; set; } = string.Empty;
    public string Status { get; set; } = "pending";
    public string? RecordType { get; set; }
    public string? VerifiedAt { get; set; }
    public string? LastCheckedAt { get; set; }
    public string? LastError { get; set; }
}

public sealed record GateDomainExpectedDto
{
    public string CnameTarget { get; set; } = string.Empty;
    public IReadOnlyList<string> ATargets { get; set; } = [];
    public string? TxtName { get; set; }
    public string? TxtValue { get; set; }
    public bool RequireTxt { get; set; } = true;
}

public sealed record GateDomainReply
{
    public bool Enabled { get; set; }
    public GateDomainRecordDto? Domain { get; set; }
    public GateDomainExpectedDto? Expected { get; set; }

    [JsonPropertyName("hubOrigin")]
    public string? HubOrigin { get; set; }

    [JsonPropertyName("verifiedGateCount")]
    public int? VerifiedGateCount { get; set; }
}

public sealed record GateDomainWriteRequest
{
    public GateDomainWriteRequest()
    {
    }

    [JsonConstructor]
    public GateDomainWriteRequest(string domain)
    {
        Domain = domain ?? string.Empty;
    }

    public string Domain { get; set; } = string.Empty;
}

public sealed record GateDomainVerifyReply
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public bool Enabled { get; set; }
    public GateDomainRecordDto? Domain { get; set; }
    public GateDomainExpectedDto? Expected { get; set; }

    [JsonPropertyName("hubOrigin")]
    public string? HubOrigin { get; set; }

    [JsonPropertyName("verifiedGateCount")]
    public int? VerifiedGateCount { get; set; }
}

// --- Per-Gate Outbound Email ---

public sealed record GateSmtpPublicInfo
{
    [JsonPropertyName("host")]
    public string Host { get; set; } = string.Empty;

    [JsonPropertyName("port")]
    public int Port { get; set; } = 587;

    [JsonPropertyName("security")]
    public string Security { get; set; } = "starttls";

    [JsonPropertyName("username")]
    public string Username { get; set; } = string.Empty;

    [JsonPropertyName("hasPassword")]
    public bool HasPassword { get; set; }

    [JsonPropertyName("fromAddress")]
    public string FromAddress { get; set; } = string.Empty;
}

public sealed record GateEmailSettingsReply
{
    [JsonPropertyName("mode")]
    public string Mode { get; set; } = "default";

    [JsonPropertyName("fromName")]
    public string? FromName { get; set; }

    [JsonPropertyName("replyTo")]
    public string? ReplyTo { get; set; }

    [JsonPropertyName("smtp")]
    public GateSmtpPublicInfo? Smtp { get; set; }

    [JsonPropertyName("testedAt")]
    public string? TestedAt { get; set; }

    [JsonPropertyName("updatedBy")]
    public string? UpdatedBy { get; set; }

    [JsonPropertyName("updatedAt")]
    public string? UpdatedAt { get; set; }

    [JsonPropertyName("platformEmailEnabled")]
    public bool PlatformEmailEnabled { get; set; }

    [JsonPropertyName("platformFromAddress")]
    public string? PlatformFromAddress { get; set; }

    [JsonPropertyName("notes")]
    public IReadOnlyList<DormantNoteDto>? Notes { get; set; }
}

public sealed record GateSmtpWriteRequest
{
    public GateSmtpWriteRequest()
    {
    }

    [JsonConstructor]
    public GateSmtpWriteRequest(
        string host,
        int port,
        string security,
        string username,
        string? password,
        string fromAddress)
    {
        Host = host ?? string.Empty;
        Port = port;
        Security = string.IsNullOrWhiteSpace(security) ? "starttls" : security;
        Username = username ?? string.Empty;
        Password = password;
        FromAddress = fromAddress ?? string.Empty;
    }

    [JsonPropertyName("host")]
    public string Host { get; set; } = string.Empty;

    [JsonPropertyName("port")]
    public int Port { get; set; } = 587;

    [JsonPropertyName("security")]
    public string Security { get; set; } = "starttls";

    [JsonPropertyName("username")]
    public string Username { get; set; } = string.Empty;

    [JsonPropertyName("password")]
    public string? Password { get; set; }

    [JsonPropertyName("fromAddress")]
    public string FromAddress { get; set; } = string.Empty;
}

public sealed record UpdateGateEmailRequest
{
    public UpdateGateEmailRequest()
    {
    }

    [JsonConstructor]
    public UpdateGateEmailRequest(
        string mode,
        string? fromName = null,
        string? replyTo = null,
        GateSmtpWriteRequest? smtp = null)
    {
        Mode = string.IsNullOrWhiteSpace(mode) ? "default" : mode;
        FromName = fromName;
        ReplyTo = replyTo;
        Smtp = smtp;
    }

    [JsonPropertyName("mode")]
    public string Mode { get; set; } = "default";

    [JsonPropertyName("fromName")]
    public string? FromName { get; set; }

    [JsonPropertyName("replyTo")]
    public string? ReplyTo { get; set; }

    [JsonPropertyName("smtp")]
    public GateSmtpWriteRequest? Smtp { get; set; }
}

public sealed record DeleteGateEmailReply
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("email")]
    public GateEmailSettingsReply? Email { get; set; }
}

public sealed record GateEmailTestReply
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("mode")]
    public string Mode { get; set; } = "default";

    [JsonPropertyName("sentTo")]
    public string? SentTo { get; set; }

    [JsonPropertyName("testedAt")]
    public string? TestedAt { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

// --- Gate-Owned Serial Bridges (`/api/gates/{phone}/bridges*`; mirrors web-ui `types.ts`) ---

/// <summary>Wire values for bridge board variants, key sources, links, states and radio states.</summary>
public static class BridgeWire
{
    public const string BoardP4Eth = "p4-eth";
    public const string BoardP4Wifi6 = "p4-wifi6";
    public const string BoardP4Nano = "p4-nano";
    public const string KeyEcdsaEfuse = "ecdsa_efuse";
    public const string KeyNvsSw = "nvs_sw";
    public const string StateUnassigned = "unassigned";
    public const string StateAssigned = "assigned";
    public const string StateRevoked = "revoked";
}

public sealed record BridgeCounters
{
    [JsonPropertyName("rxBytes")]
    public long RxBytes { get; set; }

    [JsonPropertyName("txBytes")]
    public long TxBytes { get; set; }

    [JsonPropertyName("dropped")]
    public long Dropped { get; set; }
}

/// <summary>Progress of a bridge-hosted USB LoRa stick firmware update (<c>RF-15</c>).</summary>
public sealed record StickUpdateState
{
    [JsonPropertyName("state")]
    public string State { get; set; } = string.Empty;

    [JsonPropertyName("image")]
    public string? Image { get; set; }

    [JsonPropertyName("stickPresent")]
    public bool StickPresent { get; set; }

    [JsonPropertyName("blocksDone")]
    public int BlocksDone { get; set; }

    [JsonPropertyName("blocks")]
    public int Blocks { get; set; }

    [JsonPropertyName("result")]
    public string? Result { get; set; }

    [JsonPropertyName("block")]
    public int? Block { get; set; }

    [JsonPropertyName("finalLine")]
    public string? FinalLine { get; set; }

    [JsonPropertyName("statusSeen")]
    public IReadOnlyList<int>? StatusSeen { get; set; }

    [JsonPropertyName("inUpdateMode")]
    public bool? InUpdateMode { get; set; }
}

/// <summary>ESP32-P4 Serial Bridge status and hardware identity (<c>AC-16</c>, <c>AC-39</c>, <c>DC-27</c>).</summary>
public sealed record BridgeDeviceInfo
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("displayId")]
    public string DisplayId { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary><c>unassigned</c>, <c>assigned</c> or <c>revoked</c>.</summary>
    [JsonPropertyName("state")]
    public string State { get; set; } = BridgeWire.StateUnassigned;

    [JsonPropertyName("active")]
    public bool? Active { get; set; }

    [JsonPropertyName("gatePhone")]
    public string? GatePhone { get; set; }

    [JsonPropertyName("online")]
    public bool Online { get; set; }

    [JsonPropertyName("serialReady")]
    public bool? SerialReady { get; set; }

    [JsonPropertyName("boardVariant")]
    public string? BoardVariant { get; set; }

    [JsonPropertyName("chipRev")]
    public string? ChipRev { get; set; }

    [JsonPropertyName("keySource")]
    public string? KeySource { get; set; }

    [JsonPropertyName("connectedSince")]
    public string? ConnectedSince { get; set; }

    [JsonPropertyName("lastSeenAt")]
    public string? LastSeenAt { get; set; }

    [JsonPropertyName("firmware")]
    public string? Firmware { get; set; }

    [JsonPropertyName("link")]
    public string? Link { get; set; }

    [JsonPropertyName("wifiRssi")]
    public int? WifiRssi { get; set; }

    [JsonPropertyName("uptimeS")]
    public long? UptimeS { get; set; }

    [JsonPropertyName("serialBaud")]
    public int? SerialBaud { get; set; }

    [JsonPropertyName("counters")]
    public BridgeCounters? Counters { get; set; }

    [JsonPropertyName("registeredBy")]
    public string RegisteredBy { get; set; } = string.Empty;

    [JsonPropertyName("registeredAt")]
    public string RegisteredAt { get; set; } = string.Empty;

    [JsonPropertyName("revokedAt")]
    public string? RevokedAt { get; set; }

    [JsonPropertyName("radio")]
    public string? Radio { get; set; }

    [JsonPropertyName("features")]
    public IReadOnlyList<string>? Features { get; set; }

    [JsonPropertyName("adminInFlight")]
    public string? AdminInFlight { get; set; }

    [JsonPropertyName("stickUpdate")]
    public StickUpdateState? StickUpdate { get; set; }
}

/// <summary>Reply of <c>GET .../bridges</c> and <c>DELETE .../bridges/:id</c>.</summary>
public sealed record BridgeListReply
{
    [JsonPropertyName("bridges")]
    public IReadOnlyList<BridgeDeviceInfo> Bridges { get; set; } = [];
}

/// <summary>Reply of <c>POST .../bridges</c> (claim) and <c>PUT .../bridges/:id</c> (rename).</summary>
public sealed record BridgeReply
{
    [JsonPropertyName("bridge")]
    public BridgeDeviceInfo? Bridge { get; set; }

    [JsonPropertyName("login")]
    public GateLoginDto? Login { get; set; }
}

/// <summary>Body of <c>POST .../bridges</c>: claims a pending bridge for the gate (<c>AC-3</c>).</summary>
public sealed record ClaimBridgeRequest
{
    [JsonPropertyName("deviceId")]
    public string? DeviceId { get; set; }

    [JsonPropertyName("claimCode")]
    public string? ClaimCode { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Also switch the gate's connection to this bridge.</summary>
    [JsonPropertyName("assign")]
    public bool Assign { get; set; }

    /// <summary>Login revision when <see cref="Assign"/> is true; omitted when registering without assignment.</summary>
    [JsonPropertyName("expectedRevision")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExpectedRevision { get; set; }
}

public sealed record RenameBridgeRequest
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;
}

public sealed record IdentifyBridgeRequest
{
    /// <summary>1 to 60 seconds; the server defaults to 10 when omitted.</summary>
    [JsonPropertyName("seconds")]
    public int? Seconds { get; set; }
}

public sealed record IdentifyBridgeReply
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("ledSupported")]
    public bool LedSupported { get; set; }
}

public sealed record RevokeBridgeRequest
{
    [JsonPropertyName("confirm")]
    public bool Confirm { get; set; } = true;
}

// --- Remote Admin ---

public sealed record BridgeCrashInfo
{
    [JsonPropertyName("task")]
    public string Task { get; set; } = string.Empty;

    [JsonPropertyName("pc")]
    public string Pc { get; set; } = string.Empty;
}

public sealed record BridgeHeapInfo
{
    [JsonPropertyName("internalFree")]
    public long InternalFree { get; set; }

    [JsonPropertyName("internalMinFree")]
    public long InternalMinFree { get; set; }

    [JsonPropertyName("psramFree")]
    public long PsramFree { get; set; }
}

public sealed record BridgeNetworkStatus
{
    [JsonPropertyName("link")]
    public string Link { get; set; } = string.Empty;

    [JsonPropertyName("ethLinkUp")]
    public bool EthLinkUp { get; set; }

    [JsonPropertyName("ipv4Mode")]
    public string Ipv4Mode { get; set; } = string.Empty;

    [JsonPropertyName("ipv4")]
    public string Ipv4 { get; set; } = string.Empty;

    [JsonPropertyName("gateway")]
    public string Gateway { get; set; } = string.Empty;

    [JsonPropertyName("dns")]
    public string Dns { get; set; } = string.Empty;

    [JsonPropertyName("wifiSsid")]
    public string? WifiSsid { get; set; }

    [JsonPropertyName("wifiRssi")]
    public int? WifiRssi { get; set; }
}

public sealed record BridgeServerStatus
{
    public string? Host { get; set; }

    [JsonPropertyName("state")]
    public string State { get; set; } = string.Empty;
}

public sealed record BridgeSerialStatus
{
    [JsonPropertyName("ready")]
    public bool Ready { get; set; }

    [JsonPropertyName("baud")]
    public int Baud { get; set; }

    [JsonPropertyName("usbVid")]
    public string? UsbVid { get; set; }

    [JsonPropertyName("usbPid")]
    public string? UsbPid { get; set; }

    [JsonPropertyName("rxBytes")]
    public long RxBytes { get; set; }

    [JsonPropertyName("txBytes")]
    public long TxBytes { get; set; }

    [JsonPropertyName("dropped")]
    public long Dropped { get; set; }
}

public sealed record BridgeRadioStatus
{
    [JsonPropertyName("state")]
    public string State { get; set; } = string.Empty;

    [JsonPropertyName("profileVerified")]
    public bool ProfileVerified { get; set; }

    [JsonPropertyName("lastResult")]
    public string? LastResult { get; set; }
}

public sealed record BridgeConfigStatus
{
    [JsonPropertyName("configured")]
    public bool Configured { get; set; }

    [JsonPropertyName("linked")]
    public bool Linked { get; set; }

    /// <summary><c>none</c>, <c>committed</c> or <c>reverted</c>.</summary>
    [JsonPropertyName("lastChange")]
    public string LastChange { get; set; } = "none";
}

public sealed record BridgeClockStatus
{
    [JsonPropertyName("floorSet")]
    public bool FloorSet { get; set; }

    [JsonPropertyName("lastServerTimeAt")]
    [JsonConverter(typeof(FlexibleStringConverter))]
    public string? LastServerTimeAt { get; set; }
}

/// <summary>Remote administration status of <c>GET .../bridges/:id/status</c> (<c>RC-6</c>, <c>RC-26</c>).</summary>
public sealed record BridgeAdminStatus
{
    [JsonPropertyName("firmware")]
    public string Firmware { get; set; } = string.Empty;

    [JsonPropertyName("idf")]
    public string Idf { get; set; } = string.Empty;

    [JsonPropertyName("boardVariant")]
    public string BoardVariant { get; set; } = string.Empty;

    [JsonPropertyName("chipRev")]
    public string ChipRev { get; set; } = string.Empty;

    [JsonPropertyName("keySource")]
    public string KeySource { get; set; } = string.Empty;

    [JsonPropertyName("features")]
    public IReadOnlyList<string> Features { get; set; } = [];

    [JsonPropertyName("flashEncryptionEnabled")]
    public bool FlashEncryptionEnabled { get; set; }

    [JsonPropertyName("nvsEncrypted")]
    public bool NvsEncrypted { get; set; }

    [JsonPropertyName("uptimeS")]
    public long UptimeS { get; set; }

    [JsonPropertyName("resetReason")]
    public string ResetReason { get; set; } = string.Empty;

    [JsonPropertyName("crash")]
    public BridgeCrashInfo? Crash { get; set; }

    [JsonPropertyName("heap")]
    public BridgeHeapInfo Heap { get; set; } = new();

    [JsonPropertyName("stacks")]
    public Dictionary<string, long> Stacks { get; set; } = [];

    [JsonPropertyName("network")]
    public BridgeNetworkStatus Network { get; set; } = new();

    [JsonPropertyName("server")]
    public BridgeServerStatus Server { get; set; } = new();

    [JsonPropertyName("serial")]
    public BridgeSerialStatus Serial { get; set; } = new();

    [JsonPropertyName("radio")]
    public BridgeRadioStatus Radio { get; set; } = new();

    [JsonPropertyName("config")]
    public BridgeConfigStatus Config { get; set; } = new();

    [JsonPropertyName("clock")]
    public BridgeClockStatus Clock { get; set; } = new();

    [JsonPropertyName("bleActive")]
    public bool? BleActive { get; set; }
}

public sealed record BridgeRestartReply
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("restarting")]
    public bool Restarting { get; set; }
}

public sealed record BridgeAtCommandResult
{
    [JsonPropertyName("command")]
    public string Command { get; set; } = string.Empty;

    [JsonPropertyName("reply")]
    public string Reply { get; set; } = string.Empty;

    [JsonPropertyName("ok")]
    public bool Ok { get; set; }
}

/// <summary>Reply of <c>POST .../radio/recover</c> (also <c>PUT .../radio</c> and <c>POST .../radio/at</c>).</summary>
public sealed record BridgeAtResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("radio")]
    public string? Radio { get; set; }

    [JsonPropertyName("exitConfirmed")]
    public bool ExitConfirmed { get; set; }

    [JsonPropertyName("results")]
    public IReadOnlyList<BridgeAtCommandResult> Results { get; set; } = [];
}

public sealed record BridgeLocalAuthGrantRequest
{
    /// <summary>30 to 600 seconds; the server defaults to 300 when omitted.</summary>
    [JsonPropertyName("ttlS")]
    public int? TtlS { get; set; }
}

/// <summary>One-time Security 2 local sign-in grant (<c>AC-31</c>).</summary>
public sealed record BridgeLocalAuthGrant
{
    [JsonPropertyName("grantId")]
    public string GrantId { get; set; } = string.Empty;

    [JsonPropertyName("username")]
    public string Username { get; set; } = string.Empty;

    [JsonPropertyName("password")]
    public string Password { get; set; } = string.Empty;

    [JsonPropertyName("ttlS")]
    public int TtlS { get; set; }

    [JsonPropertyName("expiresAt")]
    public string ExpiresAt { get; set; } = string.Empty;
}

/// <summary>Offline break-glass credential (<c>AC-32</c>).</summary>
public sealed record BridgeLocalUserReveal
{
    [JsonPropertyName("username")]
    public string Username { get; set; } = string.Empty;

    [JsonPropertyName("password")]
    public string Password { get; set; } = string.Empty;

    [JsonPropertyName("generation")]
    public int Generation { get; set; }

    [JsonPropertyName("revealedAt")]
    public string RevealedAt { get; set; } = string.Empty;
}

// --- OTA ---

public sealed record BridgePqSig
{
    [JsonPropertyName("alg")]
    public string Alg { get; set; } = string.Empty;

    [JsonPropertyName("keyId")]
    public string KeyId { get; set; } = string.Empty;

    [JsonPropertyName("sigB64")]
    public string SigB64 { get; set; } = string.Empty;
}

/// <summary>Firmware OTA release metadata (<c>AC-35</c>).</summary>
public sealed record BridgeOtaRelease
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("boardVariant")]
    public string BoardVariant { get; set; } = string.Empty;

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;

    [JsonPropertyName("sizeBytes")]
    public long SizeBytes { get; set; }

    [JsonPropertyName("notes")]
    public string? Notes { get; set; }

    [JsonPropertyName("pqSig")]
    public BridgePqSig? PqSig { get; set; }

    [JsonPropertyName("uploadedBy")]
    public string? UploadedBy { get; set; }

    [JsonPropertyName("createdAt")]
    public string CreatedAt { get; set; } = string.Empty;

    [JsonPropertyName("gatePhone")]
    public string? GatePhone { get; set; }

    [JsonPropertyName("source")]
    public string Source { get; set; } = "github";
}

public sealed record GithubBridgeOtaVariant
{
    [JsonPropertyName("boardVariant")]
    public string BoardVariant { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("filename")]
    public string Filename { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;

    [JsonPropertyName("alreadyImported")]
    public bool AlreadyImported { get; set; }

    [JsonPropertyName("releaseId")]
    public string? ReleaseId { get; set; }
}

public sealed record GithubBridgeOtaLatest
{
    [JsonPropertyName("repo")]
    public string Repo { get; set; } = string.Empty;

    [JsonPropertyName("tag")]
    public string Tag { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("publishedAt")]
    public string? PublishedAt { get; set; }

    [JsonPropertyName("releaseUrl")]
    public string? ReleaseUrl { get; set; }

    [JsonPropertyName("notes")]
    public string? Notes { get; set; }

    [JsonPropertyName("variants")]
    public IReadOnlyList<GithubBridgeOtaVariant> Variants { get; set; } = [];
}

public sealed record GithubBridgeOtaImportRequest
{
    [JsonPropertyName("tag")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Tag { get; set; }

    [JsonPropertyName("boardVariant")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BoardVariant { get; set; }
}

public sealed record GithubBridgeOtaImportResult
{
    [JsonPropertyName("repo")]
    public string Repo { get; set; } = string.Empty;

    [JsonPropertyName("tag")]
    public string Tag { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("imported")]
    public IReadOnlyList<BridgeOtaRelease> Imported { get; set; } = [];

    [JsonPropertyName("skipped")]
    public IReadOnlyList<BridgeOtaRelease> Skipped { get; set; } = [];
}

public sealed record BridgeOtaStartRequest
{
    [JsonPropertyName("releaseId")]
    public string ReleaseId { get; set; } = string.Empty;
}

public sealed record BridgeOtaStartReply
{
    [JsonPropertyName("releaseId")]
    public string ReleaseId { get; set; } = string.Empty;

    [JsonPropertyName("boardVariant")]
    public string BoardVariant { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;
}

/// <summary>Live OTA status (<c>AC-37</c>): state is idle, starting, downloading, verifying, rebooting, succeeded, failed or aborted.</summary>
public sealed record BridgeOtaStatus
{
    [JsonPropertyName("deviceId")]
    public string DeviceId { get; set; } = string.Empty;

    [JsonPropertyName("state")]
    public string State { get; set; } = "idle";

    [JsonPropertyName("releaseId")]
    public string? ReleaseId { get; set; }

    [JsonPropertyName("version")]
    public string? Version { get; set; }

    [JsonPropertyName("boardVariant")]
    public string? BoardVariant { get; set; }

    [JsonPropertyName("bytes")]
    public long Bytes { get; set; }

    [JsonPropertyName("total")]
    public long Total { get; set; }

    [JsonPropertyName("percent")]
    public double Percent { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("restarting")]
    public bool Restarting { get; set; }

    [JsonPropertyName("updatedAt")]
    public string UpdatedAt { get; set; } = string.Empty;
}

/// <summary>Reply of <c>GET .../ota/status</c>; <c>ota</c> is null when no update has run.</summary>
public sealed record BridgeOtaStatusReply
{
    [JsonPropertyName("ota")]
    public BridgeOtaStatus? Ota { get; set; }
}

public sealed record BridgeOtaAbortReply
{
    [JsonPropertyName("aborted")]
    public bool Aborted { get; set; }
}

// --- Local provisioning over LAN HTTP (`/api/prov/*`, `PC-5..PC-7`, `PC-15`) ---

public sealed record BridgeProvisionNetwork
{
    [JsonPropertyName("link")]
    public string Link { get; set; } = "none";

    [JsonPropertyName("ipv4Mode")]
    public string Ipv4Mode { get; set; } = "dhcp";

    [JsonPropertyName("hostname")]
    public string Hostname { get; set; } = string.Empty;
}

public sealed record BridgeProvisionServer
{
    [JsonPropertyName("host")]
    public string? Host { get; set; }

    [JsonPropertyName("stage")]
    public string Stage { get; set; } = "no_network";

    [JsonPropertyName("state")]
    public string State { get; set; } = "unknown";
}

/// <summary>Reply of the local <c>info</c> op. <see cref="Ok"/> false carries <see cref="Error"/> / <see cref="Field"/>.</summary>
public sealed record BridgeProvisionInfo
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("field")]
    public string? Field { get; set; }

    [JsonPropertyName("deviceId")]
    public string DeviceId { get; set; } = string.Empty;

    [JsonPropertyName("firmware")]
    public string Firmware { get; set; } = string.Empty;

    [JsonPropertyName("boardVariant")]
    public string BoardVariant { get; set; } = string.Empty;

    [JsonPropertyName("chipRev")]
    public string ChipRev { get; set; } = string.Empty;

    [JsonPropertyName("keySource")]
    public string KeySource { get; set; } = string.Empty;

    [JsonPropertyName("features")]
    public IReadOnlyList<string> Features { get; set; } = [];

    [JsonPropertyName("configured")]
    public bool Configured { get; set; }

    [JsonPropertyName("linked")]
    public bool Linked { get; set; }

    /// <summary>Defaults to <see cref="Linked"/> when the bridge omits it.</summary>
    [JsonPropertyName("sec2Required")]
    public bool? Sec2Required { get; set; }

    [JsonPropertyName("identifying")]
    public bool? Identifying { get; set; }

    [JsonPropertyName("bleReason")]
    public string? BleReason { get; set; }

    [JsonPropertyName("claimCode")]
    public string? ClaimCode { get; set; }

    [JsonPropertyName("network")]
    public BridgeProvisionNetwork Network { get; set; } = new();

    [JsonPropertyName("server")]
    public BridgeProvisionServer Server { get; set; } = new();

    [JsonPropertyName("serialReady")]
    public bool SerialReady { get; set; }

    [JsonIgnore]
    public bool IsSec2Required => Sec2Required ?? Linked;
}

/// <summary>Body of the local <c>configure</c> op (<c>PC-7</c>). Wi-Fi fields require the Wi-Fi feature and Security 2.</summary>
public sealed record BridgeConfigureRequest
{
    [JsonPropertyName("op")]
    public string Op { get; set; } = "configure";

    public string? ServerHost { get; set; }

    [JsonPropertyName("wifiSsid")]
    public string? WifiSsid { get; set; }

    [JsonPropertyName("wifiPass")]
    public string? WifiPass { get; set; }

    [JsonPropertyName("wifiClear")]
    public bool? WifiClear { get; set; }

    [JsonPropertyName("ethUseStatic")]
    public bool? EthUseStatic { get; set; }

    [JsonPropertyName("ethIp")]
    public string? EthIp { get; set; }

    [JsonPropertyName("ethNetmask")]
    public string? EthNetmask { get; set; }

    [JsonPropertyName("ethGateway")]
    public string? EthGateway { get; set; }

    [JsonPropertyName("ethDns")]
    public string? EthDns { get; set; }

    [JsonPropertyName("hostname")]
    public string? Hostname { get; set; }

    [JsonIgnore]
    public bool HasWifiFields => WifiSsid is not null || WifiPass is not null || WifiClear is not null;
}

/// <summary>Reply of the local <c>configure</c> / <c>identify</c> ops (or a <c>PC-15</c> error).</summary>
public sealed record BridgeConfigureReply
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("field")]
    public string? Field { get; set; }

    [JsonPropertyName("op")]
    public string? Op { get; set; }

    [JsonPropertyName("configured")]
    public bool Configured { get; set; }

    [JsonPropertyName("restart")]
    public bool Restart { get; set; }
}

// --- Wave 14 Extended Bridge Admin, Radio, OTA & Console Sign-In Approval ---

/// <summary>Pending bridge readiness (<c>GET .../bridges/pending/:id</c>).</summary>
public sealed record PendingBridgeStatus
{
    [JsonPropertyName("deviceId")]
    public string DeviceId { get; set; } = string.Empty;

    [JsonPropertyName("ready")]
    public bool Ready { get; set; }

    [JsonPropertyName("alreadyRegistered")]
    public bool? AlreadyRegistered { get; set; }

    [JsonPropertyName("boardVariant")]
    public string? BoardVariant { get; set; }

    [JsonPropertyName("firmware")]
    public string? Firmware { get; set; }
}

/// <summary>Bridge network, server, mDNS, DNS, PHY, watchdog, NTP and syslog configuration (<c>GET .../config</c>).</summary>
public sealed record BridgeAdminConfig
{
    [JsonPropertyName("hostname")]
    public string Hostname { get; set; } = string.Empty;

    [JsonPropertyName("netMode")]
    public string NetMode { get; set; } = "dhcp";

    [JsonPropertyName("ip")]
    public string Ip { get; set; } = string.Empty;

    [JsonPropertyName("mask")]
    public string Mask { get; set; } = string.Empty;

    [JsonPropertyName("gw")]
    public string Gw { get; set; } = string.Empty;

    [JsonPropertyName("dns")]
    public string Dns { get; set; } = string.Empty;

    public string? ServerHost { get; set; }

    [JsonPropertyName("configured")]
    public bool Configured { get; set; }

    [JsonPropertyName("wifiSsid")]
    public string? WifiSsid { get; set; }

    [JsonPropertyName("wifiPassSet")]
    public bool? WifiPassSet { get; set; }

    [JsonPropertyName("mdnsEnabled")]
    public bool? MdnsEnabled { get; set; }

    [JsonPropertyName("mdnsHostname")]
    public string? MdnsHostname { get; set; }

    [JsonPropertyName("dnsPrimary")]
    public string? DnsPrimary { get; set; }

    [JsonPropertyName("dnsBackup")]
    public string? DnsBackup { get; set; }

    [JsonPropertyName("ethPhyMode")]
    public int? EthPhyMode { get; set; }

    [JsonPropertyName("watchdogEnabled")]
    public bool? WatchdogEnabled { get; set; }

    [JsonPropertyName("watchdogTimeoutS")]
    public int? WatchdogTimeoutS { get; set; }

    [JsonPropertyName("ntpEnabled")]
    public bool? NtpEnabled { get; set; }

    [JsonPropertyName("ntpServer")]
    public string? NtpServer { get; set; }

    [JsonPropertyName("timezone")]
    public string? Timezone { get; set; }

    [JsonPropertyName("syslogEnabled")]
    public bool? SyslogEnabled { get; set; }

    [JsonPropertyName("syslogHost")]
    public string? SyslogHost { get; set; }

    [JsonPropertyName("syslogPort")]
    public int? SyslogPort { get; set; }
}

/// <summary>Changed-only partial config update for <c>PUT .../config</c>. Never includes Wi-Fi or read-only fields.</summary>
public sealed record BridgeAdminConfigUpdate
{
    [JsonPropertyName("hostname")]
    public string? Hostname { get; set; }

    [JsonPropertyName("netMode")]
    public string? NetMode { get; set; }

    [JsonPropertyName("ip")]
    public string? Ip { get; set; }

    [JsonPropertyName("mask")]
    public string? Mask { get; set; }

    [JsonPropertyName("gw")]
    public string? Gw { get; set; }

    [JsonPropertyName("dns")]
    public string? Dns { get; set; }

    public string? ServerHost { get; set; }

    [JsonPropertyName("mdnsEnabled")]
    public bool? MdnsEnabled { get; set; }

    [JsonPropertyName("mdnsHostname")]
    public string? MdnsHostname { get; set; }

    [JsonPropertyName("dnsPrimary")]
    public string? DnsPrimary { get; set; }

    [JsonPropertyName("dnsBackup")]
    public string? DnsBackup { get; set; }

    [JsonPropertyName("ethPhyMode")]
    public int? EthPhyMode { get; set; }

    [JsonPropertyName("watchdogEnabled")]
    public bool? WatchdogEnabled { get; set; }

    [JsonPropertyName("watchdogTimeoutS")]
    public int? WatchdogTimeoutS { get; set; }

    [JsonPropertyName("ntpEnabled")]
    public bool? NtpEnabled { get; set; }

    [JsonPropertyName("ntpServer")]
    public string? NtpServer { get; set; }

    [JsonPropertyName("timezone")]
    public string? Timezone { get; set; }

    [JsonPropertyName("syslogEnabled")]
    public bool? SyslogEnabled { get; set; }

    [JsonPropertyName("syslogHost")]
    public string? SyslogHost { get; set; }

    [JsonPropertyName("syslogPort")]
    public int? SyslogPort { get; set; }
}

public sealed record BridgeConfigSetReply
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; } = true;

    [JsonPropertyName("trialId")]
    public string? TrialId { get; set; }

    [JsonPropertyName("trialSeconds")]
    public int TrialSeconds { get; set; }

    [JsonPropertyName("restarting")]
    public bool Restarting { get; set; }
}

public sealed record BridgeConfigTrialStatus
{
    [JsonPropertyName("status")]
    public string Status { get; set; } = "none";

    [JsonPropertyName("trialId")]
    public string? TrialId { get; set; }

    [JsonPropertyName("trialSeconds")]
    public int? TrialSeconds { get; set; }

    [JsonPropertyName("remainingS")]
    public int? RemainingS { get; set; }

    [JsonPropertyName("startedAt")]
    public string? StartedAt { get; set; }

    [JsonPropertyName("finishedAt")]
    public string? FinishedAt { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

public sealed record BridgeLogsPage
{
    [JsonPropertyName("lines")]
    public IReadOnlyList<string> Lines { get; set; } = [];

    [JsonPropertyName("next")]
    public long Next { get; set; }

    [JsonPropertyName("lost")]
    public bool Lost { get; set; }
}

public sealed record BridgeRadioSettings
{
    [JsonPropertyName("sf")]
    public int? Sf { get; set; }

    [JsonPropertyName("bw")]
    public int? Bw { get; set; }

    [JsonPropertyName("cr")]
    public int? Cr { get; set; }

    [JsonPropertyName("pwr")]
    public int? Pwr { get; set; }

    [JsonPropertyName("netId")]
    public int? NetId { get; set; }

    [JsonPropertyName("txCh")]
    public int? TxCh { get; set; }

    [JsonPropertyName("rxCh")]
    public int? RxCh { get; set; }

    [JsonPropertyName("addr")]
    public int? Addr { get; set; }

    [JsonPropertyName("lbt")]
    public int? Lbt { get; set; }

    [JsonPropertyName("key")]
    public int? Key { get; set; }
}

public sealed record BridgeRadioInfo
{
    [JsonPropertyName("readSupported")]
    public bool ReadSupported { get; set; }

    [JsonPropertyName("radio")]
    public string? Radio { get; set; }

    [JsonPropertyName("cached")]
    public BridgeRadioSettings? Cached { get; set; }

    [JsonPropertyName("cachedAt")]
    public string? CachedAt { get; set; }

    [JsonPropertyName("cachedSource")]
    public string? CachedSource { get; set; }

    [JsonPropertyName("live")]
    public BridgeRadioSettings? Live { get; set; }
}

public sealed record BridgeRadioUpdateRequest
{
    [JsonPropertyName("sf")]
    public int? Sf { get; set; }

    [JsonPropertyName("bw")]
    public int? Bw { get; set; }

    [JsonPropertyName("cr")]
    public int? Cr { get; set; }

    [JsonPropertyName("pwr")]
    public int? Pwr { get; set; }

    [JsonPropertyName("netId")]
    public int? NetId { get; set; }

    [JsonPropertyName("txCh")]
    public int? TxCh { get; set; }

    [JsonPropertyName("rxCh")]
    public int? RxCh { get; set; }

    [JsonPropertyName("addr")]
    public int? Addr { get; set; }

    [JsonPropertyName("lbt")]
    public int? Lbt { get; set; }

    [JsonPropertyName("key")]
    public int? Key { get; set; }

    [JsonPropertyName("farUnitAcknowledged")]
    public bool FarUnitAcknowledged { get; set; }
}

public sealed record BridgeRadioAtRequest
{
    [JsonPropertyName("commands")]
    public IReadOnlyList<string> Commands { get; set; } = [];

    [JsonPropertyName("farUnitAcknowledged")]
    public bool FarUnitAcknowledged { get; set; }
}

public sealed record BridgeE220Config
{
    [JsonPropertyName("address")]
    public int Address { get; set; }

    [JsonPropertyName("baudIdx")]
    public int BaudIdx { get; set; }

    [JsonPropertyName("parityIdx")]
    public int ParityIdx { get; set; }

    [JsonPropertyName("airRateIdx")]
    public int AirRateIdx { get; set; }

    [JsonPropertyName("packetSizeIdx")]
    public int PacketSizeIdx { get; set; }

    [JsonPropertyName("channelRssi")]
    public bool ChannelRssi { get; set; }

    [JsonPropertyName("powerIdx")]
    public int PowerIdx { get; set; }

    [JsonPropertyName("channel")]
    public int Channel { get; set; }

    [JsonPropertyName("rssiByte")]
    public bool RssiByte { get; set; }

    [JsonPropertyName("fixedMode")]
    public bool FixedMode { get; set; }

    [JsonPropertyName("lbt")]
    public bool Lbt { get; set; }

    [JsonPropertyName("worTx")]
    public bool WorTx { get; set; }

    [JsonPropertyName("worCycleIdx")]
    public int WorCycleIdx { get; set; }

    [JsonPropertyName("keySet")]
    public bool KeySet { get; set; }

    [JsonPropertyName("verMajor")]
    public int VerMajor { get; set; }

    [JsonPropertyName("verMinor")]
    public int VerMinor { get; set; }

    [JsonPropertyName("bandCode")]
    public int BandCode { get; set; }

    [JsonPropertyName("capDbm")]
    public int CapDbm { get; set; }

    [JsonPropertyName("fwCode")]
    public string FwCode { get; set; } = string.Empty;

    [JsonPropertyName("devType")]
    public string DevType { get; set; } = string.Empty;

    [JsonPropertyName("freqKhz")]
    public int FreqKhz { get; set; }
}

public sealed record BridgeE220Reply
{
    [JsonPropertyName("e220")]
    public BridgeE220Config E220 { get; set; } = new();
}

public sealed record BridgeE220WriteRequest
{
    [JsonPropertyName("address")]
    public int Address { get; set; }

    [JsonPropertyName("baudIdx")]
    public int BaudIdx { get; set; }

    [JsonPropertyName("parityIdx")]
    public int ParityIdx { get; set; }

    [JsonPropertyName("airRateIdx")]
    public int AirRateIdx { get; set; }

    [JsonPropertyName("packetSizeIdx")]
    public int PacketSizeIdx { get; set; }

    [JsonPropertyName("channelRssi")]
    public bool ChannelRssi { get; set; }

    [JsonPropertyName("powerIdx")]
    public int PowerIdx { get; set; }

    [JsonPropertyName("channel")]
    public int Channel { get; set; }

    [JsonPropertyName("rssiByte")]
    public bool RssiByte { get; set; }

    [JsonPropertyName("fixedMode")]
    public bool FixedMode { get; set; }

    [JsonPropertyName("lbt")]
    public bool Lbt { get; set; }

    [JsonPropertyName("worTx")]
    public bool WorTx { get; set; }

    [JsonPropertyName("worCycleIdx")]
    public int WorCycleIdx { get; set; }

    [JsonPropertyName("key")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Key { get; set; }
}

public sealed record BridgeBleSetRequest
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }
}

public sealed record BridgeBleState
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }
}

public sealed record BridgeBleSetReply
{
    [JsonPropertyName("ble")]
    public BridgeBleState? Ble { get; set; }

    [JsonPropertyName("bleActive")]
    public bool? BleActive { get; set; }
}

public sealed record BridgeRtcInfo
{
    [JsonPropertyName("epoch")]
    public long Epoch { get; set; }

    [JsonPropertyName("iso")]
    public string Iso { get; set; } = string.Empty;

    [JsonPropertyName("sntpSynced")]
    public bool SntpSynced { get; set; }

    [JsonPropertyName("timezone")]
    public string Timezone { get; set; } = string.Empty;
}

public sealed record BridgeRtcReply
{
    [JsonPropertyName("rtc")]
    public BridgeRtcInfo Rtc { get; set; } = new();
}

public sealed record BridgeRtcSetRequest
{
    [JsonPropertyName("epoch")]
    public long Epoch { get; set; }
}

public sealed record BridgeLogLevelRequest
{
    [JsonPropertyName("tag")]
    public string Tag { get; set; } = string.Empty;

    [JsonPropertyName("level")]
    public string Level { get; set; } = "info";
}

public sealed record BridgeLogLevelInfo
{
    [JsonPropertyName("tag")]
    public string Tag { get; set; } = string.Empty;

    [JsonPropertyName("level")]
    public string Level { get; set; } = "info";
}

public sealed record BridgeLogLevelReply
{
    [JsonPropertyName("loglevel")]
    public BridgeLogLevelInfo Loglevel { get; set; } = new();
}

public sealed record BridgeCoredumpSummary
{
    [JsonPropertyName("present")]
    public bool Present { get; set; }

    [JsonPropertyName("totalBytes")]
    public long TotalBytes { get; set; }

    [JsonPropertyName("summary")]
    public BridgeCrashInfo? Summary { get; set; }
}

public sealed record BridgeCoredumpReply
{
    [JsonPropertyName("coredump")]
    public BridgeCoredumpSummary Coredump { get; set; } = new();
}

public sealed record BridgeCoredumpEraseReply
{
    [JsonPropertyName("erased")]
    public bool Erased { get; set; }
}

public sealed record BridgeAuditEvent
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("deviceId")]
    public string DeviceId { get; set; } = string.Empty;

    [JsonPropertyName("gatePhone")]
    public string? GatePhone { get; set; }

    [JsonPropertyName("actor")]
    public string? Actor { get; set; }

    [JsonPropertyName("action")]
    public string Action { get; set; } = string.Empty;

    [JsonPropertyName("detail")]
    public JsonElement? Detail { get; set; }

    [JsonPropertyName("createdAt")]
    public string CreatedAt { get; set; } = string.Empty;
}

public sealed record BridgeAuditPage
{
    [JsonPropertyName("entries")]
    public IReadOnlyList<BridgeAuditEvent> Entries { get; set; } = [];

    [JsonPropertyName("nextBefore")]
    public long? NextBefore { get; set; }
}

public sealed record BridgeOtaListReply
{
    [JsonPropertyName("releases")]
    public IReadOnlyList<BridgeOtaRelease> Releases { get; set; } = [];
}

/// <summary>Downloaded bridge firmware <c>.bin</c> or coredump <c>.elf</c> payload with metadata headers.</summary>
public sealed record BridgeBinaryDownload(byte[] Bytes, string Version, string Variant, string Sha256, string FileName);

public sealed record BridgeConsoleAuthInfo
{
    [JsonPropertyName("code")]
    public string Code { get; set; } = string.Empty;

    [JsonPropertyName("deviceId")]
    public string DeviceId { get; set; } = string.Empty;

    [JsonPropertyName("deviceName")]
    public string? DeviceName { get; set; }

    [JsonPropertyName("boardVariant")]
    public string? BoardVariant { get; set; }

    [JsonPropertyName("linked")]
    public bool Linked { get; set; }

    [JsonPropertyName("gatePhone")]
    public string? GatePhone { get; set; }

    [JsonPropertyName("status")]
    public string Status { get; set; } = "pending";

    [JsonPropertyName("expiresAt")]
    public string ExpiresAt { get; set; } = string.Empty;
}

public sealed record BridgeConsoleAuthApproveRequest
{
    [JsonPropertyName("approve")]
    public bool Approve { get; set; }

    [JsonPropertyName("gatePhone")]
    public string? GatePhone { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }
}

public sealed record BridgeConsoleAuthApproveReply
{
    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("claimed")]
    public bool? Claimed { get; set; }

    [JsonPropertyName("gatesSent")]
    public int GatesSent { get; set; }
}

/// <summary>LAN HTTP <c>ota_begin</c> command payload (<c>/api/prov/cmd</c> or <c>/api/prov/sec2/cmd</c>).</summary>
public sealed record BridgeLanOtaBeginRequest
{
    [JsonPropertyName("op")]
    public string Op { get; set; } = "ota_begin";

    [JsonPropertyName("boardVariant")]
    public string BoardVariant { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;
}

/// <summary>Reply of <c>ota_begin</c> carrying the single-use <c>X-DKS-OTA-Token</c> and optional chunk cap.</summary>
public sealed record BridgeLanOtaBeginReply
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("field")]
    public string? Field { get; set; }

    [JsonPropertyName("uploadToken")]
    public string? UploadToken { get; set; }

    [JsonPropertyName("maxChunk")]
    public int? MaxChunk { get; set; }
}

/// <summary>Reply of <c>POST /api/ota</c>.</summary>
public sealed record BridgeLanOtaFinishReply
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("field")]
    public string? Field { get; set; }

    [JsonPropertyName("restarting")]
    public bool Restarting { get; set; }
}

/// <summary>JSON ACK notification sent by <c>prov_ble.c</c> on <c>d9a40003</c>.</summary>
public sealed record BleOtaAck
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("offset")]
    public long? Offset { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("expectedOffset")]
    public long? ExpectedOffset { get; set; }
}

public sealed record GateShareInvite
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("phone")]
    public string Phone { get; set; } = string.Empty;

    [JsonPropertyName("targetUsername")]
    public string TargetUsername { get; set; } = string.Empty;

    [JsonPropertyName("role")]
    public string Role { get; set; } = string.Empty;

    [JsonPropertyName("portalCode")]
    public string? PortalCode { get; set; }

    [JsonPropertyName("invitedBy")]
    public string InvitedBy { get; set; } = string.Empty;

    [JsonPropertyName("invitedByKind")]
    public string InvitedByKind { get; set; } = "user";

    [JsonPropertyName("status")]
    public string Status { get; set; } = "pending";

    [JsonPropertyName("createdAt")]
    public string CreatedAt { get; set; } = string.Empty;

    [JsonPropertyName("expiresAt")]
    public string ExpiresAt { get; set; } = string.Empty;

    [JsonPropertyName("respondedAt")]
    public string? RespondedAt { get; set; }
}

public sealed record ShareGateResult
{
    [JsonPropertyName("users")]
    public IReadOnlyList<GateUserDto> Users { get; set; } = [];

    [JsonPropertyName("invited")]
    public bool Invited { get; set; }

    [JsonPropertyName("shareInvite")]
    public GateShareInvite? ShareInvite { get; set; }
}

public sealed record ShareInvitesResponse
{
    [JsonPropertyName("invites")]
    public IReadOnlyList<GateShareInvite> Invites { get; set; } = [];
}

public sealed record ShareInviteReply
{
    [JsonPropertyName("shareInvite")]
    public GateShareInvite ShareInvite { get; set; } = new();
}

public sealed record UploadBridgeOtaRequest
{
    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("boardVariant")]
    public string BoardVariant { get; set; } = string.Empty;

    [JsonPropertyName("binaryBase64")]
    public string BinaryBase64 { get; set; } = string.Empty;

    [JsonPropertyName("sha256")]
    public string? Sha256 { get; set; }

    [JsonPropertyName("notes")]
    public string? Notes { get; set; }

    [JsonPropertyName("pqSig")]
    public BridgePqSig? PqSig { get; set; }
}

public sealed record BridgeOtaReleaseReply
{
    [JsonPropertyName("release")]
    public BridgeOtaRelease Release { get; set; } = new();
}

public sealed record DeleteAccountRequest
{
    [JsonPropertyName("confirm")]
    public bool Confirm { get; init; } = true;
}

public sealed record DeleteAccountResponse
{
    [JsonPropertyName("deleted")]
    public bool Deleted { get; set; }
}

public sealed record DkCloudDiscoverSystemDto
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("systemPhone")]
    public string SystemPhone { get; set; } = string.Empty;

    [JsonPropertyName("permission")]
    public string Permission { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("matched")]
    public bool Matched { get; set; }
}

public sealed record DkCloudDiscoverReply
{
    [JsonPropertyName("systems")]
    [AllowNull]
    public IReadOnlyList<DkCloudDiscoverSystemDto> Systems
    {
        get;
        set => field = value ?? [];
    } = [];
}

public sealed record AddGateDkCloudDiscoverRequest
{
    public AddGateDkCloudDiscoverRequest()
    {
    }

    [JsonConstructor]
    public AddGateDkCloudDiscoverRequest(
        string dksUser,
        string dksPassword,
        string? phoneNumber = null,
        string? masterCode = null)
    {
        DksUser = dksUser;
        DksPassword = dksPassword;
        PhoneNumber = phoneNumber;
        MasterCode = masterCode;
    }

    [JsonPropertyName("dksUser")]
    public string DksUser { get; set; } = string.Empty;

    [JsonPropertyName("dksPassword")]
    public string DksPassword { get; set; } = string.Empty;

    [JsonPropertyName("phoneNumber")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PhoneNumber { get; set; }

    [JsonPropertyName("masterCode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MasterCode { get; set; }
}

public sealed record EditGateDkCloudDiscoverRequest
{
    public EditGateDkCloudDiscoverRequest()
    {
    }

    [JsonConstructor]
    public EditGateDkCloudDiscoverRequest(string? dksUser = null, string? dksPassword = null)
    {
        DksUser = dksUser;
        DksPassword = dksPassword;
    }

    [JsonPropertyName("dksUser")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DksUser { get; set; }

    [JsonPropertyName("dksPassword")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DksPassword { get; set; }
}
