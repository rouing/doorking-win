using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Auth;
using Doorking.Core.Bridge;
using Doorking.Core.Domain;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.Network;
using static Doorking.Core.ViewModels.ViewModelApiHelper;

namespace Doorking.Core.ViewModels;

public sealed class GateBrandingChangedEventArgs : EventArgs
{
    public GateBrandingChangedEventArgs(
        string gatePhone,
        string? logoUrl,
        string logoMode,
        string? logoSlug,
        string? logoDarkUrl = null,
        string? bannerUrl = null,
        string? bannerDarkUrl = null)
    {
        GatePhone = gatePhone ?? string.Empty;
        LogoUrl = logoUrl;
        LogoDarkUrl = logoDarkUrl;
        BannerUrl = bannerUrl;
        BannerDarkUrl = bannerDarkUrl;
        LogoMode = string.IsNullOrWhiteSpace(logoMode) ? "with_name" : logoMode;
        LogoSlug = logoSlug;
    }

    public string GatePhone { get; }
    public string? LogoUrl { get; }
    public string? LogoDarkUrl { get; }
    public string? BannerUrl { get; }
    public string? BannerDarkUrl { get; }
    public string LogoMode { get; }
    public string? LogoSlug { get; }
}

public sealed partial class SystemSettingsViewModel : ObservableObject
{
    public const int MaxDeviceAssociations = 10;
    public const int MaxExtraAlertRecipients = 10;
    public const int MinRepeatedDeniedThreshold = 2;
    public const int MaxRepeatedDeniedThreshold = 20;
    public const int MinRepeatedDeniedWindowMinutes = 1;
    public const int MaxRepeatedDeniedWindowMinutes = 120;
    public const int MaxLogoBytes = BrandSlots.MaxIconBytes;
    public const int MaxBannerBytes = BrandSlots.MaxBannerBytes;

    private static readonly HashSet<string> AllowedLogoContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png",
        "image/jpeg",
        "image/webp",
    };

    private readonly DoorkingApiClient _api;
    private readonly BridgeAdminLockRegistry _bridgeLocks;
    private readonly AppShellViewModel? _shell;
    private readonly SynchronizationContext? _bridgeUiContext = SynchronizationContext.Current;
    private readonly object _syncLock = new();
    private readonly LoadCancellationScope _loadScope = new();
    private string? _loadedGatePhone;
    private (string? ServerUrl, string? Token) _loadedSession;
    private bool _suppressEmailPortAutoAdjust;
    private GateInfoDto? _activeGate;

    public SystemSettingsViewModel(
        DoorkingApiClient api,
        BridgeAdminLockRegistry bridgeLocks,
        AppShellViewModel? shell = null)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _bridgeLocks = bridgeLocks;
        _shell = shell;
        GatePhone = string.Empty;
    }

    public IReadOnlyList<T> Snapshot<T>(ObservableCollection<T> source) =>
        ViewModelSyncHelper.Snapshot(_syncLock, source);

    public event EventHandler? GateDataRefreshRequested;
    public event EventHandler<GateBrandingChangedEventArgs>? BrandingChanged;

    public ObservableCollection<GateUserDto> GateUsers { get; } = [];
    public ObservableCollection<GateShareInvite> PendingShareInvites { get; } = [];
    public ObservableCollection<ApiKeyInfoDto> ApiKeys { get; } = [];
    public ObservableCollection<WebhookInfoDto> Webhooks { get; } = [];
    public ObservableCollection<string> AvailableWebhookEvents { get; } = [];
    public ObservableCollection<SuspiciousReportDto> SuspiciousReports { get; } = [];
    public ObservableCollection<ResidentRequestDto> ResidentRequests { get; } = [];
    public ObservableCollection<AlertExtraRecipient> ExtraRecipients { get; } = [];
    public ObservableCollection<GateSsoProviderDto> GateSsoProviders { get; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<string> ApiKeyScopes { get; private set; } = [];

    [ObservableProperty]
    public partial string? AvailableWebhookEventsError { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveDomain))]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanResetGateEmail))]
    public partial bool IsAdmin { get; set; } = true;

    [ObservableProperty]
    public partial string SsoCallbackBaseUrl { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool SsoBusy { get; set; }

    [ObservableProperty]
    public partial string? SsoStatusMessage { get; set; }

    [ObservableProperty]
    public partial string? SsoErrorMessage { get; set; }

    [ObservableProperty]
    public partial GateSsoTestReply? LastSsoTestResult { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveDomain))]
    [NotifyPropertyChangedFor(nameof(DirectSignIn))]
    public partial GateDomainReply? GateDomain { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveDomain))]
    public partial string DomainInput { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveDomain))]
    public partial bool DomainBusy { get; set; }

    [ObservableProperty]
    public partial string? DomainError { get; set; }

    [ObservableProperty]
    public partial string? DomainStatusMessage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEmailChanges))]
    [NotifyPropertyChangedFor(nameof(HasCustomEmailSettings))]
    [NotifyPropertyChangedFor(nameof(EmailSmtpCredentialsChanged))]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanResetGateEmail))]
    public partial GateEmailSettingsReply? GateEmailSettings { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSmtpEmailMode))]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEmailChanges))]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    public partial string EmailMode { get; set; } = "default";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEmailChanges))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    public partial string EmailFromName { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEmailChanges))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    public partial string EmailReplyTo { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEmailChanges))]
    [NotifyPropertyChangedFor(nameof(EmailSmtpCredentialsChanged))]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    public partial string EmailSmtpHost { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEmailChanges))]
    [NotifyPropertyChangedFor(nameof(EmailSmtpCredentialsChanged))]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    public partial int EmailSmtpPort { get; set; } = 587;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEmailChanges))]
    [NotifyPropertyChangedFor(nameof(EmailSmtpCredentialsChanged))]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    public partial string EmailSmtpSecurity { get; set; } = "starttls";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEmailChanges))]
    [NotifyPropertyChangedFor(nameof(EmailSmtpCredentialsChanged))]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    public partial string EmailSmtpUsername { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEmailChanges))]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    public partial string EmailSmtpPassword { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEmailChanges))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    public partial string EmailFromAddress { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmailSmtpCredentialsChanged))]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    public partial bool EmailHasSavedPassword { get; set; }

    [ObservableProperty]
    public partial string? EmailTestedAt { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    public partial bool EmailPlatformEnabled { get; set; }

    [ObservableProperty]
    public partial string? EmailPlatformFromAddress { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanResetGateEmail))]
    public partial bool EmailBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanResetGateEmail))]
    public partial bool EmailTestBusy { get; set; }

    [ObservableProperty]
    public partial string? EmailStatusMessage { get; set; }

    [ObservableProperty]
    public partial bool EmailStatusIsError { get; set; }

    public bool IsSmtpEmailMode =>
        string.Equals(EmailMode, "smtp", StringComparison.OrdinalIgnoreCase);

    public bool HasCustomEmailSettings =>
        GateEmailSettings is { } saved
        && (string.Equals(saved.Mode, "smtp", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrWhiteSpace(saved.FromName)
            || !string.IsNullOrWhiteSpace(saved.ReplyTo)
            || saved.Smtp is not null);

    public bool EmailSmtpCredentialsChanged
    {
        get
        {
            if (!EmailHasSavedPassword || GateEmailSettings?.Smtp is not { } saved)
            {
                return false;
            }

            return !string.Equals(
                    (EmailSmtpHost ?? string.Empty).Trim(),
                    (saved.Host ?? string.Empty).Trim(),
                    StringComparison.OrdinalIgnoreCase)
                || EmailSmtpPort != saved.Port
                || !string.Equals(
                    NormalizeSmtpSecurity(EmailSmtpSecurity),
                    NormalizeSmtpSecurity(saved.Security),
                    StringComparison.OrdinalIgnoreCase)
                || !string.Equals(
                    (EmailSmtpUsername ?? string.Empty).Trim(),
                    (saved.Username ?? string.Empty).Trim(),
                    StringComparison.Ordinal);
        }
    }

    public bool HasUnsavedEmailChanges
    {
        get
        {
            var saved = GateEmailSettings;
            var savedMode = NormalizeEmailMode(saved?.Mode);
            var currentMode = NormalizeEmailMode(EmailMode);
            if (!string.Equals(currentMode, savedMode, StringComparison.Ordinal))
            {
                return true;
            }

            if (!string.Equals((EmailFromName ?? string.Empty).Trim(), (saved?.FromName ?? string.Empty).Trim(), StringComparison.Ordinal))
            {
                return true;
            }

            if (!string.Equals((EmailReplyTo ?? string.Empty).Trim(), (saved?.ReplyTo ?? string.Empty).Trim(), StringComparison.Ordinal))
            {
                return true;
            }

            if (!string.Equals(currentMode, "smtp", StringComparison.Ordinal))
            {
                return false;
            }

            var savedSmtp = saved?.Smtp;
            var savedPort = savedSmtp is { Port: >= 1 and <= 65535 } ? savedSmtp.Port : 587;
            var savedSecurity = NormalizeSmtpSecurity(savedSmtp?.Security);
            var currentSecurity = NormalizeSmtpSecurity(EmailSmtpSecurity);

            return !string.Equals((EmailSmtpHost ?? string.Empty).Trim(), (savedSmtp?.Host ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)
                || EmailSmtpPort != savedPort
                || !string.Equals(currentSecurity, savedSecurity, StringComparison.Ordinal)
                || !string.Equals((EmailSmtpUsername ?? string.Empty).Trim(), (savedSmtp?.Username ?? string.Empty).Trim(), StringComparison.Ordinal)
                || !string.Equals((EmailFromAddress ?? string.Empty).Trim(), (savedSmtp?.FromAddress ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrEmpty(EmailSmtpPassword);
        }
    }

    public bool CanSaveGateEmail => IsAdmin && !EmailBusy && !EmailTestBusy;

    public bool CanTestGateEmail =>
        IsAdmin
        && !EmailBusy
        && !EmailTestBusy
        && !HasUnsavedEmailChanges
        && (IsSmtpEmailMode || EmailPlatformEnabled);

    public bool CanResetGateEmail =>
        IsAdmin && !EmailBusy && !EmailTestBusy && HasCustomEmailSettings;

    public static string? SuggestSmtpSecurityForPort(int port) => port switch
    {
        465 => "smtps",
        587 or 2525 => "starttls",
        _ => null,
    };

    partial void OnEmailSmtpPortChanged(int value)
    {
        if (_suppressEmailPortAutoAdjust)
        {
            return;
        }

        if (SuggestSmtpSecurityForPort(value) is { } suggested)
        {
            EmailSmtpSecurity = suggested;
        }
    }

    public static string NormalizeDomainInput(string? raw) =>
        (raw ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();

    public bool CanSaveDomain
    {
        get
        {
            if (!IsAdmin || DomainBusy || GateDomain?.Enabled != true)
            {
                return false;
            }

            var normalizedInput = NormalizeDomainInput(DomainInput);
            if (string.IsNullOrWhiteSpace(normalizedInput))
            {
                return false;
            }

            var savedDomain = NormalizeDomainInput(GateDomain.Domain?.Domain);
            return !string.Equals(normalizedInput, savedDomain, StringComparison.OrdinalIgnoreCase);
        }
    }

    public string CurrentServerHost =>
        ServerUrlHelper.GetDisplayHost(_api.CurrentSessionIdentity.ServerUrl);

    public bool IsCurrentServerHost(string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain))
        {
            return false;
        }

        if (!ServerUrlHelper.TryParseServerUri(_api.CurrentSessionIdentity.ServerUrl, out var serverUri)
            || serverUri is null)
        {
            return false;
        }

        var normalizedDomain = domain.Trim().TrimEnd('.');
        var normalizedHost = serverUri.Host.Trim().TrimEnd('.');
        return string.Equals(normalizedHost, normalizedDomain, StringComparison.OrdinalIgnoreCase);
    }

    [ObservableProperty]
    public partial string GatePhone { get; set; }

    [ObservableProperty]
    public partial int DirDigits { get; set; } = 3;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveRelaysSupported))]
    [NotifyPropertyChangedFor(nameof(LiveRelaysUnavailableNote))]
    [NotifyPropertyChangedFor(nameof(SupportsServerInitiated))]
    [NotifyPropertyChangedFor(nameof(GateConnTypeLabel))]
    [NotifyPropertyChangedFor(nameof(ConnTypeOptions))]
    [NotifyPropertyChangedFor(nameof(IsConnTypeKnown))]
    [NotifyPropertyChangedFor(nameof(ShowBridgeSection))]
    [NotifyPropertyChangedFor(nameof(SystemFamily))]
    [NotifyPropertyChangedFor(nameof(IsSeries1812))]
    [NotifyPropertyChangedFor(nameof(BoardInfo))]
    [NotifyPropertyChangedFor(nameof(BoardRevision))]
    [NotifyPropertyChangedFor(nameof(ProfileMismatchNotice))]
    [NotifyPropertyChangedFor(nameof(AvailableSerialBauds))]
    [NotifyPropertyChangedFor(nameof(SupportsMemPlus))]
    [NotifyPropertyChangedFor(nameof(SupportsApb))]
    [NotifyPropertyChangedFor(nameof(AreaCodeModes))]
    [NotifyPropertyChangedFor(nameof(BoardSummaryText))]
    [NotifyPropertyChangedFor(nameof(BoardFirmwareNotices))]
    [NotifyPropertyChangedFor(nameof(BoardFirmwareNoticeText))]
    [NotifyPropertyChangedFor(nameof(SupportsHiddenDirectory))]
    [NotifyPropertyChangedFor(nameof(SupportsTracker))]
    [NotifyPropertyChangedFor(nameof(SupportsElevators))]
    [NotifyPropertyChangedFor(nameof(MaxRelays))]
    [NotifyPropertyChangedFor(nameof(AllowedPortsHint))]
    public partial GateLoginDto? GateLogin { get; set; }

    partial void OnGateLoginChanged(GateLoginDto? value) => RelayHolds = value?.RelayHolds ?? [];

    [ObservableProperty]
    public partial IReadOnlyList<BoardModelInfoDto> BoardModels { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<string> BoardRevisions { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<RelayHoldDto> RelayHolds { get; set; } = [];

    [ObservableProperty]
    public partial GateInfoDto? MatchedGate { get; set; }

    partial void OnMatchedGateChanged(GateInfoDto? value) => NotifyGateCapabilitiesChanged();

    /// <summary>Direct-link transports the server allows; null on older servers (DKS Cloud types only).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnTypeOptions))]
    [NotifyPropertyChangedFor(nameof(AllowedPortsHint))]
    [NotifyPropertyChangedFor(nameof(ShowBridgeSection))]
    public partial TransportsInfo? Transports { get; set; }

    private GateInfoDto? FallbackGate =>
        MatchesCurrentGate(MatchedGate) ? MatchedGate
        : MatchesCurrentGate(_activeGate) ? _activeGate
        : null;

    private bool MatchesCurrentGate(GateInfoDto? gate) =>
        gate is not null
        && (string.IsNullOrWhiteSpace(GatePhone)
            || string.Equals(gate.PhoneNumber, GatePhone, StringComparison.Ordinal));

    private void NotifyGateCapabilitiesChanged()
    {
        OnPropertyChanged(nameof(LiveRelaysSupported));
        OnPropertyChanged(nameof(LiveRelaysUnavailableNote));
        OnPropertyChanged(nameof(SupportsServerInitiated));
        OnPropertyChanged(nameof(ConnTypeOptions));
        OnPropertyChanged(nameof(SystemFamily));
        OnPropertyChanged(nameof(IsSeries1812));
        OnPropertyChanged(nameof(BoardInfo));
        OnPropertyChanged(nameof(BoardRevision));
        OnPropertyChanged(nameof(ProfileMismatchNotice));
        OnPropertyChanged(nameof(AvailableSerialBauds));
        OnPropertyChanged(nameof(SupportsMemPlus));
        OnPropertyChanged(nameof(SupportsApb));
        OnPropertyChanged(nameof(AreaCodeModes));
        OnPropertyChanged(nameof(BoardSummaryText));
        OnPropertyChanged(nameof(BoardFirmwareNotices));
        OnPropertyChanged(nameof(BoardFirmwareNoticeText));
        OnPropertyChanged(nameof(SupportsHiddenDirectory));
        OnPropertyChanged(nameof(SupportsTracker));
        OnPropertyChanged(nameof(SupportsElevators));
        OnPropertyChanged(nameof(MaxRelays));
        OnPropertyChanged(nameof(AllowedPortsHint));
    }

    public string SystemFamily => SystemFamilies.Normalize(
        !string.IsNullOrWhiteSpace(GateLogin?.SystemFamily)
            ? GateLogin.SystemFamily
            : !string.IsNullOrWhiteSpace(FallbackGate?.SystemFamily)
                ? FallbackGate.SystemFamily
                : Capabilities.SystemFamily);

    public bool IsSeries1812 => SystemFamilies.IsSeries1812(SystemFamily);

    public BoardInfoDto? BoardInfo => GateLogin?.BoardInfo ?? FallbackGate?.BoardInfo;

    public string BoardSummaryText => Series1812Helper.FormatBoardSummary(BoardInfo) ?? string.Empty;

    public IReadOnlyList<string> BoardFirmwareNotices => BoardInfo?.Notices.Select(notice => notice.Message).ToArray() ?? [];

    public string BoardFirmwareNoticeText => string.Join(" ", BoardFirmwareNotices);

    private GateCapabilities Capabilities =>
        GateLogin?.Capabilities ?? FallbackGate?.Capabilities ?? GateCapabilities.EmptyRestricted;

    public string? BoardRevision => GateLogin is not null ? GateLogin.BoardRevision : FallbackGate?.BoardRevision;

    public string? ProfileMismatchNotice =>
        ConnTypeHelper.FormatProfileMismatchNotice(SystemFamily, GateLogin?.ProfileCheck);

    public IReadOnlyList<int> AvailableSerialBauds =>
        ConnTypeHelper.NormalizeSerialBauds(Capabilities.SerialBauds);

    public bool SupportsMemPlus => Capabilities.SupportsMemPlus;

    public bool SupportsApb => Capabilities.SupportsApb;

    public IReadOnlyList<int> AreaCodeModes => Capabilities.AreaCodeModes;

    public bool SupportsHiddenDirectory => Capabilities.SupportsHiddenDirectory;

    public bool SupportsTracker => Capabilities.SupportsTracker;

    public bool SupportsElevators => Capabilities.SupportsElevators;

    public int MaxRelays => Capabilities.MaxRelays;

    public bool HasLoadedOpenableRelays { get; private set; }

    public void ApplyOpenableRelays(IReadOnlyList<int>? openableRelays)
    {
        HasLoadedOpenableRelays = openableRelays is not null;
        OpenableRelays = openableRelays ?? [];
    }

    public string AllowedPortsHint => ConnTypeHelper.FormatAllowedPortsHint(Transports, SystemFamily);

    /// <summary>True while a residents pull checks a new master code or connection type (HTTP 202 from the login save).</summary>
    [ObservableProperty]
    public partial bool IsGateLoginChecking { get; set; }

    /// <summary>Delay between gate job polls while a login check runs.</summary>
    public TimeSpan GateLoginCheckPollInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Longest time a login check is polled before the user is told to look at the gate job.</summary>
    public TimeSpan GateLoginCheckTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Connection types the server offers, always including the gate's saved type.</summary>
    public IReadOnlyList<ConnTypeOption> ConnTypeOptions
    {
        get
        {
            var current = GateLogin?.ConnType;
            return ConnTypeHelper.GetAvailableOptions(Transports, current, Capabilities.AllowedConnTypes);
        }
    }

    public string GateConnTypeLabel => ConnTypeHelper.GetLabel(GateLogin?.ConnType);

    /// <summary>False when the gate's connection type has no live relays, so Buzz Me In cannot work.</summary>
    public bool LiveRelaysSupported => Capabilities.LiveRelays;

    public string LiveRelaysUnavailableNote =>
        LiveRelaysSupported
            ? string.Empty
            : ConnTypeHelper.GetLiveRelaysUnavailableNote(
                GateLogin?.ConnType ?? FallbackGate?.ConnType,
                SystemFamily,
                Capabilities.LiveRelaysReason,
                BoardRevision,
                Capabilities.LiveRelaysMessage);

    /// <summary>False when the gate is synced from a desktop browser via Web Serial (Local RS-232).</summary>
    public bool SupportsServerInitiated => Capabilities.ServerInitiated;

    [ObservableProperty]
    public partial IReadOnlyList<int> OpenableRelays { get; set; } = [];

    [ObservableProperty]
    public partial GatePrefsDto? Prefs { get; set; }


    [ObservableProperty]
    public partial bool PortalAllowSocialLogin { get; set; } = true;

    [ObservableProperty]
    public partial bool RepeatedDeniedEnabled { get; set; } = true;

    [ObservableProperty]
    public partial int RepeatedDeniedThreshold { get; set; } = 3;

    [ObservableProperty]
    public partial int RepeatedDeniedWindowMinutes { get; set; } = 10;

    [ObservableProperty]
    public partial TestAlertReply? LastTestAlertResult { get; set; }

    [ObservableProperty]
    public partial CameraSettingsDto? Cameras { get; set; }

    [ObservableProperty]
    public partial CameraTestReply? LastCameraTest { get; set; }

    [ObservableProperty]
    public partial CreateApiKeyResponse? LastCreatedApiKey { get; set; }

    [ObservableProperty]
    public partial CreateWebhookResponse? LastCreatedWebhook { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? BannerMessage { get; set; }

    [ObservableProperty]
    public partial string? WarningMessage { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogoUri))]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    [NotifyPropertyChangedFor(nameof(HasLogo))]
    [NotifyPropertyChangedFor(nameof(HasAnyBrandingAsset))]
    public partial string? LogoUrl { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogoDarkUri))]
    [NotifyPropertyChangedFor(nameof(HasIconDark))]
    [NotifyPropertyChangedFor(nameof(HasLogo))]
    [NotifyPropertyChangedFor(nameof(HasAnyBrandingAsset))]
    public partial string? LogoDarkUrl { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BannerUri))]
    [NotifyPropertyChangedFor(nameof(HasBanner))]
    [NotifyPropertyChangedFor(nameof(HasLogo))]
    [NotifyPropertyChangedFor(nameof(HasAnyBrandingAsset))]
    public partial string? BannerUrl { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BannerDarkUri))]
    [NotifyPropertyChangedFor(nameof(HasBannerDark))]
    [NotifyPropertyChangedFor(nameof(HasLogo))]
    [NotifyPropertyChangedFor(nameof(HasAnyBrandingAsset))]
    public partial string? BannerDarkUrl { get; set; }

    [ObservableProperty]
    public partial bool SeparateIconDarkVariant { get; set; }

    [ObservableProperty]
    public partial bool SeparateBannerDarkVariant { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DirectSignIn))]
    public partial string? GateCustomDomain { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DirectSignIn))]
    public partial string? SessionHubOrigin { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DirectSignIn))]
    public partial int? SessionVerifiedGateCount { get; set; }

    public Uri? LogoUri =>
        ServerUrlHelper.ResolveBrandingImageUri(_api.CurrentSessionIdentity.ServerUrl, LogoUrl);

    public Uri? LogoDarkUri =>
        ServerUrlHelper.ResolveBrandingImageUri(_api.CurrentSessionIdentity.ServerUrl, LogoDarkUrl);

    public Uri? BannerUri =>
        ServerUrlHelper.ResolveBrandingImageUri(_api.CurrentSessionIdentity.ServerUrl, BannerUrl);

    public Uri? BannerDarkUri =>
        ServerUrlHelper.ResolveBrandingImageUri(_api.CurrentSessionIdentity.ServerUrl, BannerDarkUrl);

    public bool HasIcon => LogoUri is not null;

    public bool HasIconDark => LogoDarkUri is not null;

    public bool HasBanner => BannerUri is not null;

    public bool HasBannerDark => BannerDarkUri is not null;

    public bool HasAnyBrandingAsset => HasIcon || HasIconDark || HasBanner || HasBannerDark;

    public bool HasLogo => HasAnyBrandingAsset;

    public string? EffectiveVerifiedCustomDomain
    {
        get
        {
            if (GateDomain is not null)
            {
                return GateDomain.Domain is { } rec
                    && string.Equals(rec.Status, "verified", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(rec.Domain)
                    ? rec.Domain
                    : null;
            }

            return string.IsNullOrWhiteSpace(GateCustomDomain) ? null : GateCustomDomain;
        }
    }

    public string? EffectiveHubOrigin =>
        !string.IsNullOrWhiteSpace(GateDomain?.HubOrigin) ? GateDomain!.HubOrigin : SessionHubOrigin;

    public int? EffectiveVerifiedGateCount =>
        GateDomain?.VerifiedGateCount ?? SessionVerifiedGateCount;

    public DirectSignInContext DirectSignIn => BrandHelper.ResolveDirectSignInContext(
        EffectiveVerifiedCustomDomain,
        EffectiveHubOrigin,
        _api.CurrentSessionIdentity.ServerUrl,
        EffectiveVerifiedGateCount,
        LogoSlug);

    public ResolvedBrandUri ResolvePreviewAsset(BrandSurface surface, bool isDark) =>
        BrandHelper.ResolveBrandUri(
            _api.CurrentSessionIdentity.ServerUrl,
            surface,
            isDark,
            LogoUrl,
            SeparateIconDarkVariant ? LogoDarkUrl : null,
            BannerUrl,
            SeparateBannerDarkVariant ? BannerDarkUrl : null,
            LogoMode);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReplaceGateName))]
    public partial string LogoMode { get; set; } = "with_name";

    public bool ReplaceGateName
    {
        get => string.Equals(LogoMode, "replace_name", StringComparison.OrdinalIgnoreCase);
        set
        {
            var next = value ? "replace_name" : "with_name";
            if (!string.Equals(LogoMode, next, StringComparison.Ordinal))
            {
                LogoMode = next;
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DirectSignIn))]
    public partial string LogoSlug { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool LogoBusy { get; set; }

    [ObservableProperty]
    public partial string? LogoStatusMessage { get; set; }

    [ObservableProperty]
    public partial string? LogoErrorMessage { get; set; }

    public void ApplySessionContext(SessionResponse? session)
    {
        SessionHubOrigin = session?.HubOrigin;
        SessionVerifiedGateCount = session?.VerifiedGateCount;
        Transports = session?.Transports;
        BoardModels = session?.BoardModels ?? [];
        BoardRevisions = session?.BoardRevisions ?? [];
    }

    /// <summary>
    /// Returns a user-facing error when the login change leaves the gate without the link fields its connection type
    /// needs (values not given fall back to the saved ones when the type is unchanged or stays a DKS Cloud type), or null when it can be sent.
    /// </summary>
    public string? GetGateLoginValidationError(GateLoginUpdateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var savedType = ConnTypeHelper.Normalize(GateLogin?.ConnType);
        var targetType = string.IsNullOrWhiteSpace(request.ConnType) ? savedType : ConnTypeHelper.Normalize(request.ConnType);
        if (Capabilities.AllowedConnTypes.Count > 0
            && !string.Equals(targetType, savedType, StringComparison.Ordinal)
            && !Capabilities.AllowedConnTypes.Contains(targetType))
        {
            return $"{ConnTypeHelper.GetLabel(targetType)} is not supported for {SystemFamilies.FamilyShortLabel(SystemFamily)} gates.";
        }

        var saved = targetType == savedType
            || (!ConnTypeHelper.IsDirect(targetType) && !ConnTypeHelper.IsClient(targetType)
                && !ConnTypeHelper.IsDirect(savedType) && !ConnTypeHelper.IsClient(savedType))
            ? GateLogin
            : null;

        static bool Has(string? value) => !string.IsNullOrWhiteSpace(value);

        switch (targetType)
        {
            case ConnTypes.LocalSerial:
                if (Has(request.MasterCode))
                {
                    return ConnTypeHelper.LocalSerialMasterCodeError;
                }

                if (AvailableSerialBauds.Count == 0)
                {
                    return ConnTypeHelper.NoSerialBaudAvailableError;
                }

                return request.SerialBaud is { } localBaud && !AvailableSerialBauds.Contains(localBaud)
                    ? $"Serial baud rate must be {string.Join(" or ", AvailableSerialBauds)}."
                    : null;
            case ConnTypes.NetworkTcp:
                if (!Has(request.NetHost ?? saved?.NetHost))
                {
                    return "Gate host is required for a network link.";
                }

                return request.NetPort is < 1 or > 65535 ? "Gate port must be a whole number from 1 to 65535." : null;
            case ConnTypes.Rs232:
                if (!Has(request.SerialDevice ?? saved?.SerialDevice))
                {
                    return "Serial device is required for an RS-232 link (e.g. COM3 or /dev/ttyUSB0).";
                }

                if (AvailableSerialBauds.Count == 0)
                {
                    return ConnTypeHelper.NoSerialBaudAvailableError;
                }

                return request.SerialBaud is { } baud && !AvailableSerialBauds.Contains(baud)
                    ? $"Serial baud rate must be {string.Join(" or ", AvailableSerialBauds)}."
                    : null;
            case ConnTypes.SerialBridge:
                // A bridge must already be claimed for this gate (Claim bridge below); the choice is sent as bridgeDevice.
                return Has(request.BridgeDevice) || Snapshot(Bridges).Any(b => !b.IsRevoked)
                    ? null
                    : "Claim a bridge first";
            default:
                if (!Has(request.DksUser ?? saved?.DksUser))
                {
                    return "DKS Cloud username is required.";
                }

                return GateLogin is not null && string.IsNullOrEmpty(request.DksPassword) && saved?.DksPasswordSet != true
                    ? "DKS Cloud password is required."
                    : null;
        }
    }

    public void ApplyGateBranding(GateInfoDto? gate)
    {
        _activeGate = gate;
        if (gate is null)
        {
            IsAdmin = true;
            LogoUrl = null;
            LogoDarkUrl = null;
            BannerUrl = null;
            BannerDarkUrl = null;
            SeparateIconDarkVariant = false;
            SeparateBannerDarkVariant = false;
            GateCustomDomain = null;
            LogoMode = "with_name";
            LogoSlug = string.Empty;
            NotifyGateCapabilitiesChanged();
            return;
        }

        IsAdmin = string.Equals(gate.Role, "admin", StringComparison.OrdinalIgnoreCase);
        LogoUrl = gate.LogoUrl;
        LogoDarkUrl = gate.LogoDarkUrl;
        BannerUrl = gate.BannerUrl;
        BannerDarkUrl = gate.BannerDarkUrl;
        SeparateIconDarkVariant = !string.IsNullOrWhiteSpace(gate.LogoDarkUrl);
        SeparateBannerDarkVariant = !string.IsNullOrWhiteSpace(gate.BannerDarkUrl);
        GateCustomDomain = gate.CustomDomain;
        LogoMode = string.IsNullOrWhiteSpace(gate.LogoMode) ? "with_name" : gate.LogoMode;
        LogoSlug = gate.LogoSlug ?? string.Empty;
        NotifyGateCapabilitiesChanged();
    }

    public void InvalidateCache()
    {
        _loadedGatePhone = null;
        _loadedSession = default;
        _loadScope.CancelActive();
    }

    [RelayCommand]
    public Task LoadAsync(string? phone = null, CancellationToken ct = default) =>
        LoadInternalAsync(phone, force: false, ct);

    [RelayCommand]
    public Task RefreshAsync(CancellationToken ct = default) =>
        LoadInternalAsync(GatePhone, force: true, ct);

    private async Task LoadInternalAsync(string? phone, bool force, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(phone))
        {
            GatePhone = phone;
        }

        var targetPhone = GatePhone;
        if (string.IsNullOrWhiteSpace(targetPhone))
        {
            return;
        }

        var session = _api.CurrentSessionIdentity;
        if (!force
            && string.Equals(_loadedGatePhone, targetPhone, StringComparison.Ordinal)
            && _loadedSession == session)
        {
            return;
        }

        if (!string.Equals(_loadedGatePhone, targetPhone, StringComparison.Ordinal) || _loadedSession != session)
        {
            _loadedGatePhone = null;
            LogoStatusMessage = null;
            LogoErrorMessage = null;
            SsoStatusMessage = null;
            SsoErrorMessage = null;
            LastSsoTestResult = null;
            SsoCallbackBaseUrl = string.Empty;
            ViewModelSyncHelper.SafeReplace(_syncLock, GateSsoProviders, null);
            ResetBridgeState();
            GateDomain = null;
            DomainInput = string.Empty;
            DomainError = null;
            DomainStatusMessage = null;
            ResetGateEmailLocalState();
            GateLogin = null;
            if (!string.Equals(MatchedGate?.PhoneNumber, targetPhone, StringComparison.Ordinal))
            {
                MatchedGate = null;
            }

            HasLoadedOpenableRelays = MatchesCurrentGate(_activeGate) && _activeGate?.OpenableRelays is not null;
            OpenableRelays = HasLoadedOpenableRelays ? _activeGate!.OpenableRelays : [];
            ApiKeyScopes = [];
            AvailableWebhookEventsError = null;
            ViewModelSyncHelper.SafeReplace(_syncLock, AvailableWebhookEvents, null);
        }

        var (loadCts, version) = _loadScope.Begin(ct);
        var loadToken = loadCts.Token;

        IsLoading = true;
        ErrorMessage = null;

        try
        {
            var loginTask = TryApiCallAsync(() => _api.GetGateLoginAsync(targetPhone, loadToken), loadToken);
            var usersTask = TryApiCallAsync(() => _api.GetGateUsersAsync(targetPhone, loadToken), loadToken);
            var shareInvitesTask = IsAdmin
                ? TryApiCallAsync(() => _api.ListGateShareInvitesAsync(targetPhone, loadToken), loadToken)
                : Task.FromResult<ShareInvitesResponse?>(null);
            var prefsTask = TryApiCallAsync(() => _api.GetPrefsAsync(targetPhone, loadToken), loadToken);
            var camerasTask = TryApiCallAsync(() => _api.GetCamerasAsync(targetPhone, loadToken), loadToken);
            var apiKeysTask = TryApiCallAsync(() => _api.GetApiKeysAsync(targetPhone, loadToken), loadToken);
            var versionTask = TryApiCallAsync(() => _api.GetVersionAsync(loadToken), loadToken);
            var webhooksTask = TryApiCallAsync(() => _api.GetWebhooksAsync(targetPhone, loadToken), loadToken);
            var reportsTask = TryApiCallAsync(() => _api.GetSuspiciousReportsAsync(targetPhone, loadToken), loadToken);
            var requestsTask = TryApiCallAsync(() => _api.GetAdminResidentRequestsAsync(targetPhone, loadToken), loadToken);
            var residentsTask = TryApiCallAsync(() => _api.GetResidentsAsync(targetPhone, loadToken), loadToken);
            var gatesTask = TryApiCallAsync(() => _api.ListGatesAsync(loadToken), loadToken);
            var ssoTask = IsAdmin
                ? TryApiCallAsync(() => _api.GetGateSsoProvidersAsync(targetPhone, loadToken), loadToken)
                : Task.FromResult<GateSsoListReply?>(null);
            var domainTask = IsAdmin
                ? TryApiCallAsync(() => _api.GetGateDomainAsync(targetPhone, loadToken), loadToken)
                : Task.FromResult<GateDomainReply?>(null);
            var emailTask = IsAdmin
                ? TryApiCallAsync(() => _api.GetGateEmailAsync(targetPhone, loadToken), loadToken)
                : Task.FromResult<GateEmailSettingsReply?>(null);

            await Task.WhenAll(
                loginTask,
                usersTask,
                shareInvitesTask,
                prefsTask,
                camerasTask,
                apiKeysTask,
                versionTask,
                webhooksTask,
                reportsTask,
                requestsTask,
                residentsTask,
                gatesTask,
                ssoTask,
                domainTask,
                emailTask);

            if (loadToken.IsCancellationRequested || !_loadScope.IsCurrent(version))
            {
                return;
            }

            GateLogin = loginTask.Result;
            Prefs = prefsTask.Result;
            Cameras = camerasTask.Result?.Settings;
            if (residentsTask.Result is { DirDigits: > 0 } resReply)
            {
                DirDigits = resReply.DirDigits;
            }

            var matchedGate = gatesTask.Result?.Gates.FirstOrDefault(
                g => string.Equals(g.PhoneNumber, targetPhone, StringComparison.Ordinal));
            if (matchedGate is not null)
            {
                MatchedGate = matchedGate;
                OpenableRelays = matchedGate.OpenableRelays;
                HasLoadedOpenableRelays = true;
                ApplyGateBranding(matchedGate);
            }

            ViewModelSyncHelper.SafeReplace(_syncLock, GateUsers, usersTask.Result?.Users);
            ViewModelSyncHelper.SafeReplace(_syncLock, PendingShareInvites, shareInvitesTask.Result?.Invites);
            ViewModelSyncHelper.SafeReplace(_syncLock, ApiKeys, apiKeysTask.Result?.ApiKeys);
            ApiKeyScopes = versionTask.Result?.ApiKeyScopes ?? [];
            ReplaceWebhooks(webhooksTask.Result);
            ViewModelSyncHelper.SafeReplace(_syncLock, SuspiciousReports, reportsTask.Result?.Reports);
            ViewModelSyncHelper.SafeReplace(_syncLock, ResidentRequests, requestsTask.Result?.Requests);
            if (IsAdmin)
            {
                ApplyGateSsoList(ssoTask.Result);
                GateDomain = domainTask.Result;
                DomainInput = GateDomain?.Domain?.Domain ?? string.Empty;
                ApplyGateEmailSettings(emailTask.Result);
            }
            else
            {
                ApplyGateSsoList(null);
                GateDomain = null;
                DomainInput = string.Empty;
                ApplyGateEmailSettings(null);
            }

            _loadedGatePhone = targetPhone;
            _loadedSession = session;
        }
        catch (OperationCanceledException) when (loadToken.IsCancellationRequested)
        {
            // Superseded by a newer load or cancelled by caller.
        }
        catch (Exception ex)
        {
            if (_loadScope.IsCurrent(version))
            {
                _loadedGatePhone = null;
                ErrorMessage = ex.Message;
            }
        }
        finally
        {
            if (_loadScope.IsCurrent(version))
            {
                IsLoading = false;
            }

            _loadScope.End(loadCts);
        }
    }

    public async Task SaveGateLoginAsync(GateLoginUpdateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        var validationError = GetGateLoginValidationError(request);
        if (validationError is not null)
        {
            BannerMessage = null;
            WarningMessage = null;
            ErrorMessage = validationError;
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        WarningMessage = null;
        BannerMessage = null;

        var phone = GatePhone;
        try
        {
            var reply = await _api.UpdateGateLoginAsync(phone, request, ct);
            if (!reply.Checking)
            {
                var updated = await _api.GetGateLoginAsync(phone, ct);
                if (string.Equals(GatePhone, phone, StringComparison.Ordinal))
                {
                    GateLogin = updated;
                    BannerMessage = "Gate connection updated.";
                }

                await ApplySavedGateConnectionToShellAsync(phone, updated, ct);
                return;
            }

            IsGateLoginChecking = true;
            BannerMessage = "Checking the new master code or connection type with a residents pull. It is saved when the pull succeeds.";
            var job = await WaitForGateJobAsync(phone, ct);
            var refreshed = await _api.GetGateLoginAsync(phone, ct);
            if (string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
                GateLogin = refreshed;

                if (job is null || string.Equals(job.State, "running", StringComparison.OrdinalIgnoreCase))
                {
                    BannerMessage = "The check is still running. See the gate job for progress.";
                }
                else if (string.Equals(job.State, "failed", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(job.State, "error", StringComparison.OrdinalIgnoreCase))
                {
                    BannerMessage = null;
                    ErrorMessage = string.IsNullOrWhiteSpace(job.Error)
                        ? "Not saved: the residents pull failed."
                        : $"Not saved: {job.Error}";
                }
                else
                {
                    BannerMessage = $"Gate login saved. Connection type: {GateConnTypeLabel}.";
                }
            }

            await ApplySavedGateConnectionToShellAsync(phone, refreshed, ct);
        }
        catch (DoorkingApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            if (string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
                ErrorMessage = ex.Message;
            }

            // Refresh only RelayHolds on 409 so unsaved form state and the refusal message remain intact.
            var refreshed = await TryApiCallAsync(() => _api.GetGateLoginAsync(phone, ct), ct);
            if (refreshed is not null && string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
                RelayHolds = refreshed.RelayHolds;
            }
        }
        catch (Exception ex)
        {
            if (string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
                ErrorMessage = ex.Message;
            }
        }
        finally
        {
            IsGateLoginChecking = false;
            IsBusy = false;
        }
    }

    private async Task ApplySavedGateConnectionToShellAsync(string phone, GateLoginDto login, CancellationToken ct)
    {
        if (_shell is null)
        {
            return;
        }

        try
        {
            await _shell.ApplySavedGateConnectionAsync(phone, login, ct);
        }
        catch (Exception ex)
        {
            if (string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
                WarningMessage = $"Saved the gate connection, but could not refresh relays: {ex.Message}";
            }
        }
    }

    public async Task RemoveRelayHoldRecordAsync(int relay, CancellationToken ct = default)
    {
        if (!IsAdmin || IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        var phone = GatePhone;

        try
        {
            var holds = await _api.RemoveRelayHoldRecordAsync(phone, relay, ct);
            if (string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
                RelayHolds = holds;
                BannerMessage = $"Removed hold record for relay {relay}.";
            }
        }
        catch (DoorkingApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            if (string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
                ErrorMessage = ex.Message;
            }

            var refreshed = await TryApiCallAsync(() => _api.GetGateLoginAsync(phone, ct), ct);
            if (refreshed is not null && string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
                RelayHolds = refreshed.RelayHolds;
            }
        }
        catch (Exception ex)
        {
            if (string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
                ErrorMessage = ex.Message;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<JobDto?> WaitForGateJobAsync(string phone, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + GateLoginCheckTimeout;
        JobDto? job = null;
        do
        {
            await Task.Delay(GateLoginCheckPollInterval, ct);
            job = await _api.GetJobAsync(phone, ct);
            if (job is null || !string.Equals(job.State, "running", StringComparison.OrdinalIgnoreCase))
            {
                return job;
            }
        }
        while (DateTimeOffset.UtcNow < deadline);

        return job;
    }

    public async Task<CreateGateUserReply?> CreateGateUserAsync(
        CreateGateUserRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        var trimmedUser = (request.Username ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmedUser))
        {
            ErrorMessage = "Username is required.";
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        WarningMessage = null;

        try
        {
            var reply = await _api.CreateGateUserAsync(
                GatePhone,
                new CreateGateUserRequest(
                    username: trimmedUser,
                    role: string.IsNullOrWhiteSpace(request.Role) ? "readonly" : request.Role.Trim(),
                    email: string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim(),
                    password: string.IsNullOrEmpty(request.Password) ? null : request.Password),
                ct);
            ReplaceUsers(reply.Users);
            BannerMessage = reply.Invited
                ? $"Invitation sent for {trimmedUser}."
                : $"Account {trimmedUser} created.";
            return reply;
        }
        catch (Exception ex)
        {
            ErrorMessage = FormatUserMutationError(ex);
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ShareGateAsync(string username, string role, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(role))
        {
            ErrorMessage = "Username and role are required.";
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.ShareGateAsync(
                GatePhone,
                new ShareGateRequest(username.Trim(), role.Trim()),
                ct);
            ReplaceUsers(reply.Users);
            if (reply.Invited)
            {
                await HandlePendingShareInviteAsync(reply.ShareInvite, ct);
            }
            else
            {
                BannerMessage = $"Updated gate access for {username.Trim()}.";
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = FormatUserMutationError(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task RevokeShareInviteAsync(string inviteId, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(inviteId))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.RevokeGateShareInviteAsync(GatePhone, inviteId.Trim(), ct);
            ReplacePendingShareInvites(reply.Invites);
            BannerMessage = "Share invitation revoked.";
        }
        catch (Exception ex)
        {
            ErrorMessage = FormatUserMutationError(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<UpdateGateUserReply?> UpdateGateUserAsync(
        string username,
        UpdateGateUserRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        var trimmed = username.Trim();
        var existingUser = Snapshot(GateUsers).FirstOrDefault(u =>
            string.Equals(u.Username, trimmed, StringComparison.OrdinalIgnoreCase));
        var effectiveRole = !string.IsNullOrWhiteSpace(request.Role)
            ? request.Role.Trim()
            : existingUser?.Role;
        var isResidentTarget = string.Equals(effectiveRole, "resident", StringComparison.OrdinalIgnoreCase);

        var payload = request;
        if (isResidentTarget)
        {
            var hadNonOffSso = existingUser is not null
                && (!string.Equals(existingUser.SsoMode, "off", StringComparison.OrdinalIgnoreCase)
                    || !string.IsNullOrWhiteSpace(existingUser.SsoProviderId));
            if (payload.SsoMode is not null || payload.SsoProviderId is not null || hadNonOffSso)
            {
                payload = payload with { SsoMode = "off", SsoProviderId = null };
            }
        }
        else if (payload.SsoMode is not null || payload.SsoProviderId is not null)
        {
            var normalizedMode = string.IsNullOrWhiteSpace(payload.SsoMode)
                ? null
                : payload.SsoMode.Trim().ToLowerInvariant();
            var normalizedProviderId = string.Equals(normalizedMode, "off", StringComparison.Ordinal)
                ? null
                : (string.IsNullOrWhiteSpace(payload.SsoProviderId) ? null : payload.SsoProviderId.Trim());
            payload = payload with
            {
                SsoMode = normalizedMode,
                SsoProviderId = normalizedProviderId,
            };
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        WarningMessage = null;

        try
        {
            var reply = await _api.UpdateGateUserAsync(GatePhone, trimmed, payload, ct);
            ReplaceUsers(reply.Users);
            if (reply.Invited)
            {
                await HandlePendingShareInviteAsync(reply.ShareInvite, ct);
            }
            else
            {
                BannerMessage = $"Updated user {trimmed}.";
            }

            if (!string.IsNullOrWhiteSpace(reply.Warning))
            {
                WarningMessage = reply.Warning;
            }

            return reply;
        }
        catch (Exception ex)
        {
            ErrorMessage = FormatUserMutationError(ex);
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<ForcePasswordResetReply?> ForcePasswordResetAsync(
        string username,
        string? temporaryPassword = null,
        CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        var trimmed = username.Trim();
        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        WarningMessage = null;

        try
        {
            var hasTempPassword = !string.IsNullOrEmpty(temporaryPassword);
            var body = hasTempPassword ? new ForcePasswordResetRequest(temporaryPassword) : null;
            var reply = await _api.ForceGateUserPasswordResetAsync(GatePhone, trimmed, body, ct);
            ReplaceUsers(reply.Users);

            var statusParts = new List<string>(2);
            if (hasTempPassword)
            {
                statusParts.Add($"Temporary password set for {trimmed} (password change required on next sign-in)");
            }
            else if (reply.ResetEmailSent)
            {
                statusParts.Add($"Password reset email sent to {trimmed}");
            }
            else
            {
                statusParts.Add($"Password reset triggered for {trimmed}");
            }

            if (reply.SessionsRevoked > 0)
            {
                statusParts.Add($"{reply.SessionsRevoked} active session(s) revoked");
            }

            BannerMessage = string.Join(" · ", statusParts) + ".";
            if (!string.IsNullOrWhiteSpace(reply.Warning))
            {
                WarningMessage = reply.Warning;
            }

            return reply;
        }
        catch (Exception ex)
        {
            ErrorMessage = FormatUserMutationError(ex);
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<ClearUserMfaReply?> ClearUserMfaAsync(
        string username,
        CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        var trimmed = username.Trim();
        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        WarningMessage = null;

        try
        {
            var reply = await _api.ClearGateUserMfaAsync(GatePhone, trimmed, ct);
            ReplaceUsers(reply.Users);

            var total = reply.PasskeysRemoved + reply.BiometricKeysRemoved;
            BannerMessage = total > 0
                ? $"Cleared MFA for {trimmed} ({reply.PasskeysRemoved} passkey(s), {reply.BiometricKeysRemoved} biometric key(s) removed)."
                : $"No MFA credentials were registered for {trimmed}.";
            return reply;
        }
        catch (Exception ex)
        {
            ErrorMessage = FormatUserMutationError(ex);
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> ResendInviteAsync(string username, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(username))
        {
            return false;
        }

        var trimmed = username.Trim();
        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        WarningMessage = null;

        try
        {
            await _api.ResendGateUserInviteAsync(GatePhone, trimmed, ct);
            BannerMessage = $"Invite resent to {trimmed}.";
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = FormatUserMutationError(ex);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task<RemoveGateUserReply?> RemoveGateUserAsync(string? username, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        var trimmed = username.Trim();
        var wasResident = Snapshot(GateUsers).Any(u =>
            string.Equals(u.Username, trimmed, StringComparison.OrdinalIgnoreCase)
            && (string.Equals(u.Role, "resident", StringComparison.OrdinalIgnoreCase) || u.PortalUnits is { Count: > 0 }));

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        WarningMessage = null;

        try
        {
            var reply = await _api.RemoveGateUserAsync(GatePhone, trimmed, ct);
            ReplaceUsers(reply.Users);

            if (reply.PortalDeactivated)
            {
                BannerMessage = reply.UserDeleted
                    ? $"Removed {trimmed}: portal access deactivated and portal account removed."
                    : $"Removed {trimmed}: portal access deactivated for this gate.";
                GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                BannerMessage = reply.UserDeleted
                    ? $"Removed {trimmed} from gate and deleted unused account."
                    : $"Removed {trimmed} from gate.";
                if (wasResident)
                {
                    GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
                }
            }

            return reply;
        }
        catch (Exception ex)
        {
            ErrorMessage = FormatUserMutationError(ex);
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task SaveRequireStrongAdminAsync(bool enabled, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            Prefs = await _api.UpdatePrefsAsync(
                GatePhone,
                new GatePrefsUpdate { RequireStrongAdmin = enabled },
                ct);
            BannerMessage = enabled
                ? "Strong sign-in is now required for admin actions on this gate."
                : "Standard step-up rules restored.";
            GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ResolveSuspiciousReportAsync(
        long reportId,
        string reviewNote = "",
        CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.ResolveSuspiciousReportAsync(GatePhone, reportId, reviewNote, ct);
            var reply = await _api.GetSuspiciousReportsAsync(GatePhone, ct);
            ViewModelSyncHelper.SafeReplace(_syncLock, SuspiciousReports, reply.Reports);
            BannerMessage = "Suspicious report resolved.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ReviewResidentRequestAsync(
        long requestId,
        string decision,
        bool apply = false,
        string reviewNote = "",
        CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.ReviewResidentRequestAsync(
                GatePhone,
                requestId,
                new ReviewResidentRequestBody(decision, apply, reviewNote),
                ct);
            var reply = await _api.GetAdminResidentRequestsAsync(GatePhone, ct);
            ViewModelSyncHelper.SafeReplace(_syncLock, ResidentRequests, reply.Requests);
            BannerMessage = string.Equals(decision, "approved", StringComparison.OrdinalIgnoreCase)
                ? (apply ? "Resident request approved and applied to working copy." : "Resident request approved.")
                : "Resident request rejected.";
            if (apply)
            {
                GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task SaveGateConfigAsync(GateConfigDto gateConfig, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(gateConfig);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || IsSeries1812)
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var effectiveConfig = !Capabilities.SupportsApb
                && !string.Equals(gateConfig.AntiPassBack, "N", StringComparison.OrdinalIgnoreCase)
                ? gateConfig with { AntiPassBack = "N" }
                : gateConfig;
            Prefs = await _api.UpdatePrefsAsync(
                GatePhone,
                new GatePrefsUpdate { GateConfig = effectiveConfig },
                ct);
            BannerMessage = "Gate configuration saved.";
            GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task SaveTrackerEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || (enabled && !Capabilities.SupportsTracker))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var nextTracker = enabled
                ? new TrackerPrefsUpdate(Enabled: true)
                : new TrackerPrefsUpdate(Enabled: false, Tracker1: false, Tracker2: false);
            Prefs = await _api.UpdatePrefsAsync(
                GatePhone,
                new GatePrefsUpdate { Tracker = nextTracker },
                ct);
            BannerMessage = enabled ? "Tracker expansion enabled." : "Tracker expansion disabled.";
            GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task SaveFeaturesAsync(GateFeaturesDto features, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(features);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            Prefs = await _api.UpdatePrefsAsync(
                GatePhone,
                new GatePrefsUpdate { Features = features },
                ct);
            BannerMessage = "Display features updated.";
            GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> ChangeDirDigitsAsync(int digits, bool confirm, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.ChangeDirDigitsAsync(GatePhone, digits, confirm, ct);
            DirDigits = digits;
            BannerMessage = $"Changed directory code digits to {digits}. Send to update the gate.";
            GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<byte[]?> DownloadWorkingCopyFileAsync(string fileName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        ErrorMessage = null;
        try
        {
            return await _api.DownloadWorkingCopyFileAsync(GatePhone, fileName, ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
    }

    public async Task<CameraSettingsDto?> SaveCamerasAsync(
        SaveCameraSettingsRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.SaveCamerasAsync(GatePhone, request, ct);
            Cameras = reply.Settings ?? (await _api.GetCamerasAsync(GatePhone, ct)).Settings;
            BannerMessage = "Camera settings saved. Use Test to verify channels.";
            GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
            return Cameras;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<CameraTestReply?> TestCamerasAsync(CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.TestCamerasAsync(GatePhone, null, ct);
            LastCameraTest = reply;
            var results = reply.Results ?? reply.Channels ?? [];
            var okCount = results.Count(r => r.Ok);
            if (results.Count > 0)
            {
                BannerMessage = $"Camera test completed: {okCount} of {results.Count} channel(s) responded.";
            }
            else if (reply.Ok)
            {
                BannerMessage = "Camera test succeeded.";
            }
            else
            {
                ErrorMessage = string.IsNullOrWhiteSpace(reply.Error) ? "Camera test failed." : reply.Error;
            }

            return reply;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> DeleteCamerasAsync(CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.DeleteCamerasAsync(GatePhone, ct);
            Cameras = null;
            LastCameraTest = null;
            BannerMessage = "Camera settings removed. Saved snapshots were kept.";
            GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> DeleteAllSnapshotsAsync(CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.DeleteAllSnapshotsAsync(GatePhone, ct);
            LastCameraTest = null;
            BannerMessage = "All saved camera snapshots deleted.";
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task SavePortalPrefsAsync(ResidentPortalPrefsUpdate portalPrefs, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(portalPrefs);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            Prefs = await _api.UpdatePrefsAsync(GatePhone, new GatePrefsUpdate { ResidentPortal = portalPrefs }, ct);
            BannerMessage = "Resident portal settings saved.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task SaveDeviceAssociationAsync(IReadOnlyList<DeviceRangeDto> ranges, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ranges);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        if (ranges.Count > MaxDeviceAssociations)
        {
            ErrorMessage = $"At most {MaxDeviceAssociations} device association ranges are allowed.";
            return;
        }

        var cleaned = ranges
            .Select(r => new DeviceRangeDto
            {
                Name = (r.Name ?? string.Empty).Trim(),
                From = (r.From ?? string.Empty).Trim(),
                To = (r.To ?? string.Empty).Trim(),
            })
            .Where(r => !string.IsNullOrEmpty(r.Name) || !string.IsNullOrEmpty(r.From) || !string.IsNullOrEmpty(r.To))
            .Take(MaxDeviceAssociations)
            .ToList();

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            Prefs = await _api.UpdatePrefsAsync(GatePhone, new GatePrefsUpdate { DeviceAssociation = cleaned }, ct);
            BannerMessage = "Device association ranges saved.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnPrefsChanged(GatePrefsDto? value)
    {
        PortalAllowSocialLogin = value?.ResidentPortal?.AllowSocialLogin ?? true;
        ApplyAlertSettingsFromPrefs(value);
    }

    public void AddOrUpdateExtraRecipient(AlertExtraRecipient recipient, int? editIndex = null)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        var normalized = NormalizeExtraRecipient(recipient);

        lock (_syncLock)
        {
            if (editIndex is int idx && idx >= 0 && idx < ExtraRecipients.Count)
            {
                ExtraRecipients[idx] = normalized;
            }
            else if (ExtraRecipients.Count < MaxExtraAlertRecipients)
            {
                ExtraRecipients.Add(normalized);
            }
        }
    }

    public void RemoveExtraRecipient(int index)
    {
        lock (_syncLock)
        {
            if (index >= 0 && index < ExtraRecipients.Count)
            {
                ExtraRecipients.RemoveAt(index);
            }
        }
    }

    public async Task SaveAlertSettingsAsync(
        GateAlertSettings? overrideSettings = null,
        CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        var source = overrideSettings ?? new GateAlertSettings
        {
            RepeatedDenied = new RepeatedDeniedRule
            {
                Enabled = RepeatedDeniedEnabled,
                Threshold = RepeatedDeniedThreshold,
                WindowMinutes = RepeatedDeniedWindowMinutes,
            },
            ExtraRecipients = [.. Snapshot(ExtraRecipients)],
        };

        var sanitized = SanitizeGateAlertSettings(source);
        if (sanitized.ExtraRecipients.Count > MaxExtraAlertRecipients)
        {
            ErrorMessage = $"At most {MaxExtraAlertRecipients} extra email recipients are allowed.";
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            Prefs = await _api.UpdatePrefsAsync(
                GatePhone,
                new GatePrefsUpdate { Alerts = sanitized },
                ct);
            BannerMessage = "Alert settings saved.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<TestAlertReply?> SendTestAlertAsync(
        string category = AlertCategories.GateFailures,
        CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.SendTestGateAlertAsync(GatePhone, category, ct);
            LastTestAlertResult = reply;
            BannerMessage = reply.Emailed > 0 || reply.Pushed > 0
                ? $"Test alert sent (emailed {reply.Emailed}, pushed {reply.Pushed})."
                : "Test alert triggered — no recipients matched this category.";
            return reply;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyAlertSettingsFromPrefs(GatePrefsDto? prefs)
    {
        var alerts = prefs?.Alerts ?? GateAlertSettings.CreateDefault();
        var rule = alerts.RepeatedDenied ?? new RepeatedDeniedRule();

        RepeatedDeniedEnabled = rule.Enabled;
        RepeatedDeniedThreshold = Math.Clamp(rule.Threshold, MinRepeatedDeniedThreshold, MaxRepeatedDeniedThreshold);
        RepeatedDeniedWindowMinutes = Math.Clamp(rule.WindowMinutes, MinRepeatedDeniedWindowMinutes, MaxRepeatedDeniedWindowMinutes);

        var copied = (alerts.ExtraRecipients ?? [])
            .Take(MaxExtraAlertRecipients)
            .Select(NormalizeExtraRecipient)
            .ToList();
        ViewModelSyncHelper.SafeReplace(_syncLock, ExtraRecipients, copied);
    }

    private static GateAlertSettings SanitizeGateAlertSettings(GateAlertSettings settings)
    {
        var rule = settings.RepeatedDenied ?? new RepeatedDeniedRule();
        return new GateAlertSettings
        {
            RepeatedDenied = new RepeatedDeniedRule
            {
                Enabled = rule.Enabled,
                Threshold = Math.Clamp(rule.Threshold, MinRepeatedDeniedThreshold, MaxRepeatedDeniedThreshold),
                WindowMinutes = Math.Clamp(rule.WindowMinutes, MinRepeatedDeniedWindowMinutes, MaxRepeatedDeniedWindowMinutes),
            },
            ExtraRecipients = (settings.ExtraRecipients ?? [])
                .Select(NormalizeExtraRecipient)
                .Where(static r => !string.IsNullOrWhiteSpace(r.Email))
                .ToList(),
        };
    }

    private static AlertExtraRecipient NormalizeExtraRecipient(AlertExtraRecipient recipient)
    {
        var validKeys = new HashSet<string>(AlertCategories.All.Select(static c => c.Key), StringComparer.Ordinal);
        var categories = (recipient.Categories ?? [])
            .Where(c => !string.IsNullOrWhiteSpace(c) && validKeys.Contains(c))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var trimmedLabel = (recipient.Label ?? string.Empty).Trim();
        return new AlertExtraRecipient
        {
            Email = (recipient.Email ?? string.Empty).Trim(),
            Label = trimmedLabel.Length > 0 ? trimmedLabel : null,
            Categories = categories,
        };
    }

    public async Task<CreateApiKeyResponse?> CreateApiKeyAsync(
        CreateApiKeyRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var created = await _api.CreateApiKeyAsync(GatePhone, request, ct);
            LastCreatedApiKey = created;
            var reply = await _api.GetApiKeysAsync(GatePhone, ct);
            ReplaceApiKeys(reply.ApiKeys);
            BannerMessage = $"API key \"{created.ApiKey.Name}\" created.";
            return created;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task RevokeApiKeyAsync(string? id, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.RevokeApiKeyAsync(GatePhone, id, ct);
            ReplaceApiKeys(reply.ApiKeys);
            BannerMessage = "API key revoked.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<CreateWebhookResponse?> CreateWebhookAsync(
        CreateWebhookRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var created = await _api.CreateWebhookAsync(GatePhone, request, ct);
            LastCreatedWebhook = created;
            var reply = await TryApiCallAsync(() => _api.GetWebhooksAsync(GatePhone, ct), ct);
            if (reply is not null)
            {
                ReplaceWebhooks(reply);
            }
            BannerMessage = $"Webhook \"{request.Name}\" added.";
            return created;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task DeleteWebhookAsync(string? id, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.DeleteWebhookAsync(GatePhone, id, ct);
            ViewModelSyncHelper.SafeRemoveFirst(_syncLock, Webhooks, w => string.Equals(w.Id, id, StringComparison.Ordinal));

            BannerMessage = "Webhook deleted.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task<WebhookTestReply?> TestWebhookAsync(string? id, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.TestWebhookAsync(GatePhone, id, ct);
            if (reply.Ok)
            {
                BannerMessage = $"Test webhook delivered (HTTP {reply.Status}).";
            }
            else
            {
                ErrorMessage = string.IsNullOrWhiteSpace(reply.Error)
                    ? $"Test webhook failed (HTTP {reply.Status})."
                    : reply.Error;
            }

            return reply;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public Task<bool> UploadLogoAsync(
        byte[] bytes,
        string contentType,
        CancellationToken ct = default) =>
        UploadLogoAsync(bytes, contentType, BrandSlots.Icon, ct);

    public async Task<bool> UploadLogoAsync(
        byte[] bytes,
        string contentType,
        string slot,
        CancellationToken ct = default)
    {
        if (LogoBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        var normalizedSlot = (slot ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(normalizedSlot))
        {
            normalizedSlot = BrandSlots.Icon;
        }

        if (!BrandSlots.IsValid(normalizedSlot))
        {
            LogoErrorMessage = "Invalid branding slot.";
            LogoStatusMessage = null;
            return false;
        }

        var isBanner = BrandSlots.IsBannerSlot(normalizedSlot);
        var maxBytes = BrandSlots.MaxBytesFor(normalizedSlot);

        if (bytes is null || bytes.Length == 0)
        {
            LogoErrorMessage = isBanner
                ? "Select a banner image file to upload."
                : "Select a logo image file to upload.";
            LogoStatusMessage = null;
            return false;
        }

        if (bytes.Length > maxBytes)
        {
            LogoErrorMessage = isBanner
                ? "Banner image must be 1 MB or smaller."
                : "Logo image must be 512 KB or smaller.";
            LogoStatusMessage = null;
            return false;
        }

        var normalizedType = (contentType ?? string.Empty).Trim().ToLowerInvariant();
        if (!AllowedLogoContentTypes.Contains(normalizedType))
        {
            LogoErrorMessage = "Image must be a PNG, JPEG, or WebP file.";
            LogoStatusMessage = null;
            return false;
        }

        var hideSlug = DirectSignIn.HideHubSlug;
        var normalizedSlug = (LogoSlug ?? string.Empty).Trim().ToLowerInvariant();
        if (!hideSlug && !string.IsNullOrEmpty(normalizedSlug) && !BrandHelper.IsValidSlug(normalizedSlug))
        {
            LogoErrorMessage = "Direct sign-in URL slug must be 1-64 lowercase letters, digits, or hyphens and start with a letter or digit.";
            LogoStatusMessage = null;
            return false;
        }

        LogoBusy = true;
        LogoErrorMessage = null;
        LogoStatusMessage = null;

        try
        {
            var request = new LogoUploadRequest(
                Convert.ToBase64String(bytes),
                normalizedType,
                LogoMode,
                hideSlug || string.IsNullOrEmpty(normalizedSlug) ? null : normalizedSlug,
                normalizedSlot);

            var reply = await _api.UploadGateLogoAsync(GatePhone, request, ct);
            ApplyLogoReply(reply);
            LogoStatusMessage = normalizedSlot switch
            {
                BrandSlots.IconDark => "Dark-mode icon uploaded.",
                BrandSlots.Banner => "Gate banner uploaded.",
                BrandSlots.BannerDark => "Dark-mode banner uploaded.",
                _ => "Gate icon uploaded.",
            };

            RaiseBrandingChanged();
            return true;
        }
        catch (Exception ex)
        {
            LogoErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            LogoBusy = false;
        }
    }

    [RelayCommand]
    public async Task<bool> SaveLogoSettingsAsync(CancellationToken ct = default)
    {
        if (LogoBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        var hideSlug = DirectSignIn.HideHubSlug;
        var normalizedSlug = (LogoSlug ?? string.Empty).Trim().ToLowerInvariant();
        if (!hideSlug && !string.IsNullOrEmpty(normalizedSlug) && !BrandHelper.IsValidSlug(normalizedSlug))
        {
            LogoErrorMessage = "Direct sign-in URL slug must be 1-64 lowercase letters, digits, or hyphens and start with a letter or digit.";
            LogoStatusMessage = null;
            return false;
        }

        LogoBusy = true;
        LogoErrorMessage = null;
        LogoStatusMessage = null;

        try
        {
            var shouldDeleteIconDark = !SeparateIconDarkVariant && !string.IsNullOrWhiteSpace(LogoDarkUrl);
            var shouldDeleteBannerDark = !SeparateBannerDarkVariant && !string.IsNullOrWhiteSpace(BannerDarkUrl);

            var request = new LogoSettingsRequest(
                LogoMode,
                hideSlug ? (string.IsNullOrEmpty(normalizedSlug) ? null : normalizedSlug) : normalizedSlug);
            var reply = await _api.UpdateGateLogoSettingsAsync(GatePhone, request, ct);
            ApplyLogoReply(reply, preserveExistingOnMissing: true);

            if (shouldDeleteIconDark)
            {
                var delReply = await _api.DeleteGateLogoAsync(GatePhone, BrandSlots.IconDark, ct);
                ApplyLogoReply(delReply);
                SeparateIconDarkVariant = false;
            }

            if (shouldDeleteBannerDark)
            {
                var delReply = await _api.DeleteGateLogoAsync(GatePhone, BrandSlots.BannerDark, ct);
                ApplyLogoReply(delReply);
                SeparateBannerDarkVariant = false;
            }

            LogoStatusMessage = "Branding settings saved.";
            RaiseBrandingChanged();
            return true;
        }
        catch (Exception ex)
        {
            LogoErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            LogoBusy = false;
        }
    }

    [RelayCommand]
    public Task<bool> DeleteLogoAsync(CancellationToken ct = default) =>
        DeleteLogoSlotAsync(slot: null, ct);

    public async Task<bool> DeleteLogoSlotAsync(string? slot, CancellationToken ct = default)
    {
        if (LogoBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        var trimmedSlot = string.IsNullOrWhiteSpace(slot) ? null : slot.Trim().ToLowerInvariant();
        if (trimmedSlot is not null && !BrandSlots.IsValid(trimmedSlot))
        {
            LogoErrorMessage = "Invalid branding slot.";
            LogoStatusMessage = null;
            return false;
        }

        LogoBusy = true;
        LogoErrorMessage = null;
        LogoStatusMessage = null;

        try
        {
            var reply = await _api.DeleteGateLogoAsync(GatePhone, trimmedSlot, ct);
            if (trimmedSlot is null)
            {
                LogoUrl = null;
                LogoDarkUrl = null;
                BannerUrl = null;
                BannerDarkUrl = null;
                SeparateIconDarkVariant = false;
                SeparateBannerDarkVariant = false;
                LogoMode = "with_name";
                LogoSlug = string.Empty;
                LogoStatusMessage = "Gate branding removed.";
            }
            else
            {
                ApplyLogoReply(reply);
                if (string.Equals(trimmedSlot, BrandSlots.IconDark, StringComparison.Ordinal))
                {
                    SeparateIconDarkVariant = false;
                }
                else if (string.Equals(trimmedSlot, BrandSlots.BannerDark, StringComparison.Ordinal))
                {
                    SeparateBannerDarkVariant = false;
                }

                LogoStatusMessage = trimmedSlot switch
                {
                    BrandSlots.IconDark => "Dark-mode icon removed.",
                    BrandSlots.Banner => "Gate banner removed.",
                    BrandSlots.BannerDark => "Dark-mode banner removed.",
                    _ => "Gate icon removed.",
                };
            }

            RaiseBrandingChanged();
            return true;
        }
        catch (Exception ex)
        {
            LogoErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            LogoBusy = false;
        }
    }

    private void ApplyLogoReply(
        LogoActionResponse reply,
        bool preserveExistingOnMissing = false)
    {
        LogoUrl = preserveExistingOnMissing ? (reply.LogoUrl ?? LogoUrl) : reply.LogoUrl;
        LogoDarkUrl = preserveExistingOnMissing ? (reply.LogoDarkUrl ?? LogoDarkUrl) : reply.LogoDarkUrl;
        BannerUrl = preserveExistingOnMissing ? (reply.BannerUrl ?? BannerUrl) : reply.BannerUrl;
        BannerDarkUrl = preserveExistingOnMissing ? (reply.BannerDarkUrl ?? BannerDarkUrl) : reply.BannerDarkUrl;
        LogoMode = string.IsNullOrWhiteSpace(reply.LogoMode) ? (preserveExistingOnMissing ? LogoMode : "with_name") : reply.LogoMode;
        LogoSlug = reply.LogoSlug ?? string.Empty;

        if (!string.IsNullOrWhiteSpace(LogoDarkUrl))
        {
            SeparateIconDarkVariant = true;
        }

        if (!string.IsNullOrWhiteSpace(BannerDarkUrl))
        {
            SeparateBannerDarkVariant = true;
        }
    }

    private void RaiseBrandingChanged() =>
        BrandingChanged?.Invoke(
            this,
            new GateBrandingChangedEventArgs(
                GatePhone,
                LogoUrl,
                LogoMode,
                string.IsNullOrWhiteSpace(LogoSlug) ? null : LogoSlug,
                LogoDarkUrl,
                BannerUrl,
                BannerDarkUrl));

    // --- Per-Gate OAuth / OIDC SSO (Staff/Admin Only) ---

    [RelayCommand]
    public async Task LoadGateSsoAsync(CancellationToken ct = default)
    {
        if (!IsAdmin || string.IsNullOrWhiteSpace(GatePhone))
        {
            ApplyGateSsoList(null);
            return;
        }

        SsoBusy = true;
        SsoErrorMessage = null;

        try
        {
            var reply = await _api.GetGateSsoProvidersAsync(GatePhone, ct);
            ApplyGateSsoList(reply);
        }
        catch (Exception ex)
        {
            SsoErrorMessage = ex.Message;
        }
        finally
        {
            SsoBusy = false;
        }
    }

    public async Task<GateSsoProviderDto?> SaveGateSsoProviderAsync(
        string? editId,
        GateSsoWriteRequest req,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (!IsAdmin || SsoBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        var trimmedName = (req.Name ?? string.Empty).Trim();
        var trimmedIssuer = (req.Issuer ?? string.Empty).Trim();
        var trimmedClientId = (req.ClientId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmedName))
        {
            SsoErrorMessage = "Provider name is required.";
            return null;
        }

        if (!IsValidSsoIssuerUri(trimmedIssuer))
        {
            SsoErrorMessage = "Enter a valid https:// OIDC issuer URL.";
            return null;
        }

        if (string.IsNullOrWhiteSpace(trimmedClientId))
        {
            SsoErrorMessage = "Client ID is required.";
            return null;
        }

        var domains = (req.AllowedDomains ?? [])
            .Select(static d => (d ?? string.Empty).Trim().ToLowerInvariant().TrimStart('@'))
            .Where(static d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var strongAcrs = req.StrongAcrs?
            .Select(static a => (a ?? string.Empty).Trim())
            .Where(static a => !string.IsNullOrWhiteSpace(a))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        GateSsoRoleMapDto? normalizedRoleMap = null;
        if (req.RoleMap is not null)
        {
            var cleanMap = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (groupKey, roleValue) in req.RoleMap.Map)
            {
                var k = (groupKey ?? string.Empty).Trim();
                var v = (roleValue ?? string.Empty).Trim().ToLowerInvariant();
                if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
                {
                    cleanMap[k] = v;
                }
            }

            var claim = string.IsNullOrWhiteSpace(req.RoleMap.Claim) ? null : req.RoleMap.Claim.Trim();
            if (claim is not null || cleanMap.Count > 0)
            {
                normalizedRoleMap = new GateSsoRoleMapDto(claim, cleanMap);
            }
        }

        var normalizedReq = new GateSsoWriteRequest(
            name: trimmedName,
            issuer: trimmedIssuer,
            clientId: trimmedClientId,
            clientSecret: string.IsNullOrEmpty(req.ClientSecret) ? null : req.ClientSecret,
            allowedDomains: domains,
            autoCreate: req.AutoCreate,
            roleMap: normalizedRoleMap,
            strongAcrs: strongAcrs is { Count: > 0 } ? strongAcrs : null,
            maxAgeHours: Math.Clamp(req.MaxAgeHours, 0, 720),
            passwords: req.Passwords,
            defaultForNew: req.DefaultForNew,
            showOnLogin: req.ShowOnLogin,
            nativeGoogle: req.NativeGoogle,
            enabled: req.Enabled);

        SsoBusy = true;
        SsoErrorMessage = null;
        SsoStatusMessage = null;

        try
        {
            var isUpdate = !string.IsNullOrWhiteSpace(editId);
            var reply = isUpdate
                ? await _api.UpdateGateSsoProviderAsync(GatePhone, editId!.Trim(), normalizedReq, ct)
                : await _api.CreateGateSsoProviderAsync(GatePhone, normalizedReq, ct);

            var refreshed = await TryApiCallAsync(() => _api.GetGateSsoProvidersAsync(GatePhone, ct), ct);
            if (refreshed is not null)
            {
                ApplyGateSsoList(refreshed);
            }

            SsoStatusMessage = isUpdate
                ? $"SSO provider \"{reply.Provider.Name}\" updated."
                : $"SSO provider \"{reply.Provider.Name}\" created.";
            return reply.Provider;
        }
        catch (Exception ex)
        {
            SsoErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            SsoBusy = false;
        }
    }

    public async Task<bool> DeleteGateSsoProviderAsync(string id, CancellationToken ct = default)
    {
        if (!IsAdmin || SsoBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        var trimmedId = id.Trim();
        SsoBusy = true;
        SsoErrorMessage = null;
        SsoStatusMessage = null;

        try
        {
            await _api.DeleteGateSsoProviderAsync(GatePhone, trimmedId, ct);
            LastSsoTestResult = null;

            var ssoTask = TryApiCallAsync(() => _api.GetGateSsoProvidersAsync(GatePhone, ct), ct);
            var usersTask = TryApiCallAsync(() => _api.GetGateUsersAsync(GatePhone, ct), ct);
            await Task.WhenAll(ssoTask, usersTask);

            if (ssoTask.Result is not null)
            {
                ApplyGateSsoList(ssoTask.Result);
            }

            if (usersTask.Result is not null)
            {
                ReplaceUsers(usersTask.Result.Users);
            }

            SsoStatusMessage = "SSO provider deleted.";
            return true;
        }
        catch (Exception ex)
        {
            SsoErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            SsoBusy = false;
        }
    }

    public async Task<GateSsoTestReply?> TestGateSsoProviderAsync(string id, CancellationToken ct = default)
    {
        if (!IsAdmin || SsoBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var trimmedId = id.Trim();
        SsoBusy = true;
        SsoErrorMessage = null;
        SsoStatusMessage = null;

        try
        {
            var reply = await _api.TestGateSsoProviderAsync(GatePhone, trimmedId, ct);
            LastSsoTestResult = reply;

            var refreshed = await TryApiCallAsync(() => _api.GetGateSsoProvidersAsync(GatePhone, ct), ct);
            if (refreshed is not null)
            {
                ApplyGateSsoList(refreshed);
            }

            if (reply.Ok)
            {
                SsoStatusMessage = reply.IssuerMatch
                    ? $"OIDC discovery passed ({reply.JwksCount} signing key(s))."
                    : $"OIDC discovery reachable ({reply.JwksCount} signing key(s)), but issuer mismatch detected.";
            }
            else
            {
                SsoErrorMessage = string.IsNullOrWhiteSpace(reply.Error)
                    ? "OIDC discovery test failed."
                    : reply.Error;
            }

            return reply;
        }
        catch (Exception ex)
        {
            SsoErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            SsoBusy = false;
        }
    }

    public async Task<GateSsoApplyAllReply?> ApplyAllGateSsoAsync(
        string id,
        string ssoMode,
        CancellationToken ct = default)
    {
        if (!IsAdmin || SsoBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var normalizedMode = (ssoMode ?? string.Empty).Trim().ToLowerInvariant();
        if (!string.Equals(normalizedMode, "optional", StringComparison.Ordinal)
            && !string.Equals(normalizedMode, "required", StringComparison.Ordinal))
        {
            SsoErrorMessage = "SSO mode must be optional or required.";
            return null;
        }

        SsoBusy = true;
        SsoErrorMessage = null;
        SsoStatusMessage = null;

        try
        {
            var reply = await _api.ApplyAllGateSsoAsync(GatePhone, id.Trim(), normalizedMode, ct);
            ReplaceUsers(reply.Users);
            SsoStatusMessage = $"Applied SSO ({normalizedMode}) to {reply.UpdatedCount} staff user(s).";
            return reply;
        }
        catch (Exception ex)
        {
            SsoErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            SsoBusy = false;
        }
    }

    private void ApplyGateSsoList(GateSsoListReply? reply)
    {
        SsoCallbackBaseUrl = reply?.CallbackBaseUrl ?? string.Empty;
        ViewModelSyncHelper.SafeReplace(_syncLock, GateSsoProviders, reply?.Providers);
    }

    // --- Per-Gate Custom Domain ---

    [RelayCommand]
    public async Task LoadGateDomainAsync(CancellationToken ct = default)
    {
        if (!IsAdmin || string.IsNullOrWhiteSpace(GatePhone))
        {
            GateDomain = null;
            DomainInput = string.Empty;
            return;
        }

        DomainBusy = true;
        DomainError = null;

        try
        {
            GateDomain = await _api.GetGateDomainAsync(GatePhone, ct);
            DomainInput = GateDomain?.Domain?.Domain ?? string.Empty;
        }
        catch (Exception ex)
        {
            DomainError = ex.Message;
        }
        finally
        {
            DomainBusy = false;
        }
    }

    public async Task<GateDomainReply?> SaveGateDomainAsync(string domain, CancellationToken ct = default)
    {
        if (!IsAdmin || DomainBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        var normalized = NormalizeDomainInput(domain);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            DomainError = "Enter a custom domain name (e.g. gate.example.com).";
            return null;
        }

        var wasVerified = string.Equals(GateDomain?.Domain?.Status, "verified", StringComparison.OrdinalIgnoreCase);

        DomainBusy = true;
        DomainError = null;
        DomainStatusMessage = null;

        try
        {
            var reply = await _api.SetGateDomainAsync(GatePhone, normalized, ct);
            GateDomain = reply;
            DomainInput = reply.Domain?.Domain ?? normalized;

            if (wasVerified)
            {
                var refreshedSso = await TryApiCallAsync(() => _api.GetGateSsoProvidersAsync(GatePhone, ct), ct);
                if (refreshedSso is not null)
                {
                    ApplyGateSsoList(refreshedSso);
                }
            }

            var savedName = reply.Domain?.Domain ?? normalized;
            DomainStatusMessage = $"Saved {savedName}. Configure the DNS records below, then click Verify DNS.";
            return reply;
        }
        catch (Exception ex)
        {
            DomainError = ex.Message;
            return null;
        }
        finally
        {
            DomainBusy = false;
        }
    }

    public async Task<GateDomainVerifyReply?> VerifyGateDomainAsync(CancellationToken ct = default)
    {
        if (!IsAdmin || DomainBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        DomainBusy = true;
        DomainError = null;
        DomainStatusMessage = null;

        try
        {
            var reply = await _api.VerifyGateDomainAsync(GatePhone, ct);
            GateDomain = new GateDomainReply
            {
                Enabled = reply.Enabled,
                Domain = reply.Domain,
                Expected = reply.Expected ?? GateDomain?.Expected,
                HubOrigin = reply.HubOrigin ?? GateDomain?.HubOrigin,
                VerifiedGateCount = reply.VerifiedGateCount ?? GateDomain?.VerifiedGateCount,
            };

            if (reply.Ok)
            {
                var refreshedSso = await TryApiCallAsync(() => _api.GetGateSsoProvidersAsync(GatePhone, ct), ct);
                if (refreshedSso is not null)
                {
                    ApplyGateSsoList(refreshedSso);
                }

                var verifiedName = reply.Domain?.Domain;
                DomainStatusMessage = string.IsNullOrWhiteSpace(verifiedName)
                    ? "Custom domain verified. HTTPS is now active."
                    : $"{verifiedName} verified. HTTPS is now active.";
            }
            else
            {
                DomainError = !string.IsNullOrWhiteSpace(reply.Error)
                    ? reply.Error
                    : !string.IsNullOrWhiteSpace(reply.Domain?.LastError)
                        ? reply.Domain.LastError
                        : "DNS verification failed. Check your DNS records and try again.";
            }

            return reply;
        }
        catch (Exception ex)
        {
            DomainError = ex.Message;
            return null;
        }
        finally
        {
            DomainBusy = false;
        }
    }

    public async Task<bool> DeleteGateDomainAsync(CancellationToken ct = default)
    {
        if (!IsAdmin || DomainBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        DomainBusy = true;
        DomainError = null;
        DomainStatusMessage = null;

        try
        {
            await _api.DeleteGateDomainAsync(GatePhone, ct);

            var domainTask = TryApiCallAsync(() => _api.GetGateDomainAsync(GatePhone, ct), ct);
            var ssoTask = TryApiCallAsync(() => _api.GetGateSsoProvidersAsync(GatePhone, ct), ct);
            await Task.WhenAll(domainTask, ssoTask);

            if (domainTask.Result is not null)
            {
                GateDomain = domainTask.Result;
            }
            else if (GateDomain is not null)
            {
                GateDomain = GateDomain with
                {
                    Domain = null,
                    Expected = GateDomain.Expected is not null
                        ? GateDomain.Expected with { TxtName = null, TxtValue = null }
                        : null,
                };
            }

            if (ssoTask.Result is not null)
            {
                ApplyGateSsoList(ssoTask.Result);
            }

            DomainInput = GateDomain?.Domain?.Domain ?? string.Empty;
            DomainStatusMessage = "Custom domain removed.";
            return true;
        }
        catch (Exception ex)
        {
            DomainError = ex.Message;
            return false;
        }
        finally
        {
            DomainBusy = false;
        }
    }

    // --- Per-Gate Outbound Email ---

    public static string NormalizeEmailMode(string? raw) =>
        string.Equals(raw?.Trim(), "smtp", StringComparison.OrdinalIgnoreCase)
            ? "smtp"
            : "default";

    public static string NormalizeSmtpSecurity(string? raw) =>
        (raw ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "smtps" => "smtps",
            "auto" => "auto",
            _ => "starttls",
        };

    private static bool IsBasicEmailAddress(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        var atIndex = trimmed.IndexOf('@');
        if (atIndex <= 0 || atIndex != trimmed.LastIndexOf('@') || atIndex >= trimmed.Length - 1)
        {
            return false;
        }

        var domain = trimmed[(atIndex + 1)..];
        var dotIndex = domain.IndexOf('.');
        return dotIndex > 0 && dotIndex < domain.Length - 1 && !trimmed.Any(char.IsWhiteSpace);
    }

    private void ResetGateEmailLocalState()
    {
        EmailStatusMessage = null;
        EmailStatusIsError = false;
        ApplyGateEmailSettings(null);
    }

    private void ApplyGateEmailSettings(GateEmailSettingsReply? reply)
    {
        _suppressEmailPortAutoAdjust = true;
        try
        {
            GateEmailSettings = reply;
            EmailMode = NormalizeEmailMode(reply?.Mode);
            EmailFromName = reply?.FromName ?? string.Empty;
            EmailReplyTo = reply?.ReplyTo ?? string.Empty;
            EmailSmtpHost = reply?.Smtp?.Host ?? string.Empty;
            EmailSmtpPort = reply?.Smtp is { Port: >= 1 and <= 65535 } smtp ? smtp.Port : 587;
            EmailSmtpSecurity = NormalizeSmtpSecurity(reply?.Smtp?.Security);
            EmailSmtpUsername = reply?.Smtp?.Username ?? string.Empty;
            EmailSmtpPassword = string.Empty;
            EmailFromAddress = reply?.Smtp?.FromAddress ?? string.Empty;
            EmailHasSavedPassword = reply?.Smtp?.HasPassword == true;
            EmailTestedAt = reply?.TestedAt;
            EmailPlatformEnabled = reply?.PlatformEmailEnabled == true;
            EmailPlatformFromAddress = reply?.PlatformFromAddress;
        }
        finally
        {
            _suppressEmailPortAutoAdjust = false;
        }
    }

    [RelayCommand]
    public async Task<GateEmailSettingsReply?> SaveGateEmailAsync(CancellationToken ct = default)
    {
        if (!IsAdmin || EmailBusy || EmailTestBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        var mode = NormalizeEmailMode(EmailMode);
        var fromName = (EmailFromName ?? string.Empty).Trim();
        var replyTo = (EmailReplyTo ?? string.Empty).Trim();

        if (!string.IsNullOrEmpty(replyTo) && !IsBasicEmailAddress(replyTo))
        {
            EmailStatusIsError = true;
            EmailStatusMessage = "Reply-To must be a valid email address.";
            return null;
        }

        GateSmtpWriteRequest? smtpRequest = null;
        if (string.Equals(mode, "smtp", StringComparison.Ordinal))
        {
            var host = (EmailSmtpHost ?? string.Empty).Trim();
            var username = (EmailSmtpUsername ?? string.Empty).Trim();
            var fromAddress = (EmailFromAddress ?? string.Empty).Trim();
            var security = NormalizeSmtpSecurity(EmailSmtpSecurity);
            var password = string.IsNullOrEmpty(EmailSmtpPassword) ? null : EmailSmtpPassword;

            if (string.IsNullOrWhiteSpace(host))
            {
                EmailStatusIsError = true;
                EmailStatusMessage = "SMTP host is required.";
                return null;
            }

            if (EmailSmtpPort is < 1 or > 65535)
            {
                EmailStatusIsError = true;
                EmailStatusMessage = "SMTP port must be between 1 and 65535.";
                return null;
            }

            if (!IsBasicEmailAddress(fromAddress))
            {
                EmailStatusIsError = true;
                EmailStatusMessage = "From email address must be a valid email address.";
                return null;
            }

            if (!string.IsNullOrEmpty(username) && password is null)
            {
                if (!EmailHasSavedPassword)
                {
                    EmailStatusIsError = true;
                    EmailStatusMessage = "SMTP password is required.";
                    return null;
                }

                if (EmailSmtpCredentialsChanged)
                {
                    EmailStatusIsError = true;
                    EmailStatusMessage = "Re-enter the SMTP password after changing the SMTP host, port, security mode, or username.";
                    return null;
                }
            }

            smtpRequest = new GateSmtpWriteRequest(
                host,
                EmailSmtpPort,
                security,
                username,
                password,
                fromAddress);
        }

        var request = new UpdateGateEmailRequest(mode, fromName, replyTo, smtpRequest);

        EmailBusy = true;
        EmailStatusMessage = null;
        EmailStatusIsError = false;

        try
        {
            var reply = await _api.UpdateGateEmailAsync(GatePhone, request, ct);
            ApplyGateEmailSettings(reply);
            EmailStatusIsError = false;
            EmailStatusMessage = string.Equals(reply.Mode, "smtp", StringComparison.OrdinalIgnoreCase)
                ? "Custom SMTP settings saved."
                : "Outbound email settings saved.";
            return reply;
        }
        catch (Exception ex)
        {
            EmailStatusIsError = true;
            EmailStatusMessage = ex.Message;
            return null;
        }
        finally
        {
            EmailBusy = false;
        }
    }

    [RelayCommand]
    public async Task<GateEmailTestReply?> TestGateEmailAsync(CancellationToken ct = default)
    {
        if (!IsAdmin || EmailBusy || EmailTestBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        if (HasUnsavedEmailChanges)
        {
            EmailStatusIsError = true;
            EmailStatusMessage = "Save your email settings before sending a test email.";
            return null;
        }

        if (!IsSmtpEmailMode && !EmailPlatformEnabled)
        {
            EmailStatusIsError = true;
            EmailStatusMessage = "Platform email is disabled on this server. Configure custom SMTP to send emails.";
            return null;
        }

        EmailTestBusy = true;
        EmailStatusMessage = null;
        EmailStatusIsError = false;

        try
        {
            var reply = await _api.TestGateEmailAsync(GatePhone, ct);
            if (reply.Ok)
            {
                if (!string.IsNullOrWhiteSpace(reply.TestedAt))
                {
                    EmailTestedAt = reply.TestedAt;
                    if (GateEmailSettings is not null)
                    {
                        GateEmailSettings = GateEmailSettings with { TestedAt = reply.TestedAt };
                    }
                }

                EmailStatusIsError = false;
                EmailStatusMessage = !string.IsNullOrWhiteSpace(reply.SentTo)
                    ? $"Test email sent to {reply.SentTo}."
                    : "Test email sent successfully.";
            }
            else
            {
                EmailStatusIsError = true;
                EmailStatusMessage = !string.IsNullOrWhiteSpace(reply.Error)
                    ? reply.Error
                    : "Failed to send test email.";
            }

            return reply;
        }
        catch (Exception ex)
        {
            EmailStatusIsError = true;
            EmailStatusMessage = ex.Message;
            return null;
        }
        finally
        {
            EmailTestBusy = false;
        }
    }

    [RelayCommand]
    public async Task<bool> ResetGateEmailAsync(CancellationToken ct = default)
    {
        if (!IsAdmin || EmailBusy || EmailTestBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        EmailBusy = true;
        EmailStatusMessage = null;
        EmailStatusIsError = false;

        try
        {
            var reply = await _api.DeleteGateEmailAsync(GatePhone, ct);
            if (reply.Email is not null)
            {
                ApplyGateEmailSettings(reply.Email);
            }
            else
            {
                var refreshed = await TryApiCallAsync(() => _api.GetGateEmailAsync(GatePhone, ct), ct);
                ApplyGateEmailSettings(
                    refreshed ?? new GateEmailSettingsReply
                    {
                        Mode = "default",
                        PlatformEmailEnabled = EmailPlatformEnabled,
                        PlatformFromAddress = EmailPlatformFromAddress,
                    });
            }

            EmailStatusIsError = false;
            EmailStatusMessage = "Outbound email reset to platform default.";
            return reply.Ok;
        }
        catch (Exception ex)
        {
            EmailStatusIsError = true;
            EmailStatusMessage = ex.Message;
            return false;
        }
        finally
        {
            EmailBusy = false;
        }
    }

    private static bool IsValidSsoIssuerUri(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && (uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase));
    }

    [RelayCommand]
    public async Task<bool> DeleteGateDataAsync(CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.DeleteGateDataAsync(GatePhone, ct);
            _loadedGatePhone = null;
            _loadedSession = default;
            BannerMessage = "Local gate data deleted.";
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ReplaceUsers(IReadOnlyList<GateUserDto> users) =>
        ViewModelSyncHelper.SafeReplace(_syncLock, GateUsers, users);

    private async Task HandlePendingShareInviteAsync(GateShareInvite? createdInvite, CancellationToken ct)
    {
        var invitesReply = await TryApiCallAsync(() => _api.ListGateShareInvitesAsync(GatePhone, ct), ct);
        if (invitesReply is not null)
        {
            ReplacePendingShareInvites(invitesReply.Invites);
        }
        else if (createdInvite is not null)
        {
            var updated = Snapshot(PendingShareInvites)
                .Where(i => !string.Equals(i.Id, createdInvite.Id, StringComparison.Ordinal))
                .Prepend(createdInvite)
                .ToList();
            ReplacePendingShareInvites(updated);
        }

        BannerMessage = "Invitation sent — waiting for recipient to accept.";
    }

    private void ReplacePendingShareInvites(IReadOnlyList<GateShareInvite> invites) =>
        ViewModelSyncHelper.SafeReplace(_syncLock, PendingShareInvites, invites);

    private static string FormatUserMutationError(Exception ex) =>
        ex is DoorkingApiException apiEx
            ? apiEx.ErrorResponse?.Code switch
            {
                "USER_SHARED_ACROSS_GATES" => "This user has access to other gates. Only a server administrator can change their account details.",
                "SERVER_ADMIN_REQUIRED" => "Only a server administrator can perform this action.",
                _ => apiEx.Message,
            }
            : ex.Message;

    private void ReplaceApiKeys(IReadOnlyList<ApiKeyInfoDto> keys) =>
        ViewModelSyncHelper.SafeReplace(_syncLock, ApiKeys, keys);

    private void ReplaceWebhooks(WebhooksReply? reply)
    {
        ViewModelSyncHelper.SafeReplace(_syncLock, Webhooks, reply?.Webhooks);
        ViewModelSyncHelper.SafeReplace(_syncLock, AvailableWebhookEvents, reply?.AvailableEvents);
        AvailableWebhookEventsError = reply?.AvailableEvents is { Count: > 0 }
            ? null
            : "Could not load available webhook events. Refresh settings to try again.";
    }
}
