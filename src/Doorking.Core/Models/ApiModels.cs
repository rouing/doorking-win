using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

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
    public bool StepUp { get; set; }
    public bool HasPasskey { get; set; }
    public bool CanUsePassword { get; set; }
    public bool MustChangePassword { get; set; }
    public bool UnknownCredential { get; set; }
}

public sealed record OkResponse
{
    public OkResponse()
    {
    }

    [JsonConstructor]
    public OkResponse(bool ok)
    {
        Ok = ok;
    }

    public bool Ok { get; set; } = true;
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
    public string ModelNumber { get; set; } = string.Empty;
    public string AntiPassBack { get; set; } = "N";
    public string Interface1816 { get; set; } = "N";
}

public sealed record GateInfoDto
{
    public GateInfoDto()
    {
    }

    [JsonConstructor]
    public GateInfoDto(string phoneNumber, string siteName = "", string addedAt = "", string role = "readonly")
    {
        PhoneNumber = phoneNumber;
        SiteName = siteName;
        AddedAt = addedAt;
        Role = role;
    }

    public string PhoneNumber { get; set; } = string.Empty;
    public string SiteName { get; set; } = string.Empty;
    public string AddedAt { get; set; } = string.Empty;
    public string Role { get; set; } = "readonly";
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
    public GateConfigDto? Defaults { get; set; }
    public IReadOnlyList<HolidayItemDto> HolidayList { get; set; } = [];
}

public sealed record GatesReply
{
    public IReadOnlyList<GateInfoDto> Gates { get; set; } = [];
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
    public string State { get; set; } = "idle";
    public string? What { get; set; }
    public string? PhoneNumber { get; set; }
    public string? User { get; set; }
    public string? StartedAt { get; set; }
    public string? FinishedAt { get; set; }
    public IReadOnlyList<string> Log { get; set; } = [];
    public string? Error { get; set; }
    public bool Adding { get; set; }
    public bool BusyElsewhere { get; set; }
}

public sealed record JobEventPayload
{
    public JobDto? Job { get; set; }
}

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

public sealed record SendPreviewDto
{
    public Dictionary<string, List<int>> ChangedBlocks { get; set; } = [];
    public IReadOnlyList<int> ResidentCounts { get; set; } = [];
    public IReadOnlyList<SendChangeDto> Changes { get; set; } = [];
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

public sealed record PortalGateDto
{
    public string PhoneNumber { get; set; } = string.Empty;
    public string SiteName { get; set; } = string.Empty;
    public string AdminPhone { get; set; } = string.Empty;
    public string GrantAccessDigit { get; set; } = "9";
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
}

public sealed record PortalStatusReply
{
    public bool Available { get; set; } = true;
    public string? BusyReason { get; set; }
    public int? Percent { get; set; }
    public string? Phase { get; set; }
    public int CooldownSeconds { get; set; }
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
    public Dictionary<string, List<int>> HiddenRelays { get; set; } = [];
    public IReadOnlyList<PortalGateRelaysDto> PortalRelays { get; set; } = [];
    public string? Warning { get; set; }
    public IReadOnlyList<LinkedUnitPhoneDto> LinkedUnits { get; set; } = [];
    public GatePhoneSyncDto? GatePhoneSync { get; set; }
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
    public InstructionsPdfRequest(string? directoryCode = null, string? code = null, string? adminPhone = null)
    {
        DirectoryCode = directoryCode;
        Code = code;
        AdminPhone = adminPhone;
    }

    public string? DirectoryCode { get; set; }
    public string? Code { get; set; }
    public string? AdminPhone { get; set; }
}
