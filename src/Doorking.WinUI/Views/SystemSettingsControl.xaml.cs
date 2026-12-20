using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Doorking.Core.Domain;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Doorking.WinUI.Views;

public sealed class GateUserDisplayItem : IEquatable<GateUserDisplayItem>
{
    public GateUserDisplayItem(
        GateUserDto user,
        bool canEdit,
        IReadOnlyDictionary<string, string>? ssoProviderNames = null)
    {
        User = user ?? throw new ArgumentNullException(nameof(user));
        CanEdit = canEdit;
        ContactLine = XamlHelpers.FormatGateUserContact(user.Email, user.PendingEmail, user.Phone);
        SsoBadgeText = XamlHelpers.FormatSsoBadge(user.SsoProviders);
        string? resolvedProviderName = null;
        if (!string.IsNullOrWhiteSpace(user.SsoProviderId))
        {
            resolvedProviderName = ssoProviderNames is not null
                && ssoProviderNames.TryGetValue(user.SsoProviderId, out var name)
                ? name
                : user.SsoProviderId;
        }

        SsoModeBadgeText = XamlHelpers.FormatSsoModeBadge(user.SsoMode, resolvedProviderName);
        MfaBadgeText = XamlHelpers.FormatMfaBadge(user.PasskeyCount, user.BiometricKeyCount);
        PortalUnitsLine = XamlHelpers.FormatPortalUnits(user.PortalUnits);
        LastSignInLine = XamlHelpers.FormatPrefixedLocalDateTime("Last sign-in", user.LastSignIn, "Never");
    }

    public GateUserDto User { get; }

    public bool CanEdit { get; }

    public string Username => User.Username;

    public string Role => User.Role;

    public bool IsInvited => User.Invited;

    public string ContactLine { get; }

    public string SsoBadgeText { get; }

    public string SsoModeBadgeText { get; }

    public string MfaBadgeText { get; }

    public string PortalUnitsLine { get; }

    public string LastSignInLine { get; }

    public bool Equals(GateUserDisplayItem? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return CanEdit == other.CanEdit
            && IsInvited == other.IsInvited
            && User.PasskeyCount == other.User.PasskeyCount
            && User.BiometricKeyCount == other.User.BiometricKeyCount
            && string.Equals(Username, other.Username, StringComparison.Ordinal)
            && string.Equals(Role, other.Role, StringComparison.Ordinal)
            && string.Equals(ContactLine, other.ContactLine, StringComparison.Ordinal)
            && string.Equals(SsoBadgeText, other.SsoBadgeText, StringComparison.Ordinal)
            && string.Equals(SsoModeBadgeText, other.SsoModeBadgeText, StringComparison.Ordinal)
            && string.Equals(User.SsoMode, other.User.SsoMode, StringComparison.Ordinal)
            && string.Equals(User.SsoProviderId, other.User.SsoProviderId, StringComparison.Ordinal)
            && string.Equals(MfaBadgeText, other.MfaBadgeText, StringComparison.Ordinal)
            && string.Equals(PortalUnitsLine, other.PortalUnitsLine, StringComparison.Ordinal)
            && string.Equals(LastSignInLine, other.LastSignInLine, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => Equals(obj as GateUserDisplayItem);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(CanEdit);
        hash.Add(IsInvited);
        hash.Add(User.PasskeyCount);
        hash.Add(User.BiometricKeyCount);
        hash.Add(Username, StringComparer.Ordinal);
        hash.Add(Role, StringComparer.Ordinal);
        hash.Add(ContactLine, StringComparer.Ordinal);
        hash.Add(SsoBadgeText, StringComparer.Ordinal);
        hash.Add(SsoModeBadgeText, StringComparer.Ordinal);
        hash.Add(User.SsoMode, StringComparer.Ordinal);
        hash.Add(User.SsoProviderId, StringComparer.Ordinal);
        hash.Add(MfaBadgeText, StringComparer.Ordinal);
        hash.Add(PortalUnitsLine, StringComparer.Ordinal);
        hash.Add(LastSignInLine, StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}

public sealed class CopyableTextItem : IEquatable<CopyableTextItem>
{
    public CopyableTextItem(string value)
    {
        Value = value ?? string.Empty;
    }

    public string Value { get; }

    public bool Equals(CopyableTextItem? other) =>
        other is not null && string.Equals(Value, other.Value, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as CopyableTextItem);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);
}

public sealed class GateSsoProviderDisplayItem : IEquatable<GateSsoProviderDisplayItem>
{
    public GateSsoProviderDisplayItem(GateSsoProviderDto provider)
    {
        Provider = provider ?? throw new ArgumentNullException(nameof(provider));
        VisibilityPillText = provider.ShowOnLogin ? "Show on login" : "Email-first";

        var metaParts = new List<string>(3)
        {
            XamlHelpers.FormatIssuerHost(provider.Issuer),
            $"Domains: {XamlHelpers.FormatStringList(provider.AllowedDomains, "Any")}",
        };
        if (!string.IsNullOrWhiteSpace(provider.TestedAt))
        {
            metaParts.Add($"Tested: {XamlHelpers.FormatLocalDateTimeOrFallback(provider.TestedAt, "Never")}");
        }

        IssuerHostLine = string.Join(" · ", metaParts);

        var uris = new List<string>();
        if (provider.RedirectUris is { Count: > 0 })
        {
            foreach (var rawUri in provider.RedirectUris)
            {
                var trimmed = (rawUri ?? string.Empty).Trim();
                if (trimmed.Length > 0 && !uris.Any(u => string.Equals(u, trimmed, StringComparison.Ordinal)))
                {
                    uris.Add(trimmed);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(provider.RedirectUri))
        {
            var primary = provider.RedirectUri.Trim();
            if (!uris.Any(u => string.Equals(u, primary, StringComparison.Ordinal)))
            {
                uris.Insert(0, primary);
            }
        }

        RedirectUriItems = uris.Select(static u => new CopyableTextItem(u)).ToList();
        RedirectUrisLabel = RedirectUriItems.Count > 1
            ? "Redirect URIs (register all in your IdP)"
            : "Redirect URI";
    }

    public GateSsoProviderDto Provider { get; }

    public string Id => Provider.Id;

    public string Name => Provider.Name;

    public bool Enabled => Provider.Enabled;

    public bool Disabled => !Provider.Enabled;

    public string VisibilityPillText { get; }

    public bool IsDefaultForNew => Provider.DefaultForNew;

    public string IssuerHostLine { get; }

    public string RedirectUri => Provider.RedirectUri;

    public bool HasRedirectUri => !string.IsNullOrWhiteSpace(Provider.RedirectUri);

    public IReadOnlyList<CopyableTextItem> RedirectUriItems { get; }

    public bool HasRedirectUris => RedirectUriItems.Count > 0;

    public string RedirectUrisLabel { get; }

    public bool Equals(GateSsoProviderDisplayItem? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return Enabled == other.Enabled
            && IsDefaultForNew == other.IsDefaultForNew
            && Provider.ShowOnLogin == other.Provider.ShowOnLogin
            && Provider.Passwords == other.Provider.Passwords
            && Provider.AutoCreate == other.Provider.AutoCreate
            && Provider.NativeGoogle == other.Provider.NativeGoogle
            && Provider.HasClientSecret == other.Provider.HasClientSecret
            && Provider.MaxAgeHours == other.Provider.MaxAgeHours
            && string.Equals(Id, other.Id, StringComparison.Ordinal)
            && string.Equals(Name, other.Name, StringComparison.Ordinal)
            && string.Equals(Provider.Issuer, other.Provider.Issuer, StringComparison.Ordinal)
            && string.Equals(Provider.ClientId, other.Provider.ClientId, StringComparison.Ordinal)
            && string.Equals(RedirectUri, other.RedirectUri, StringComparison.Ordinal)
            && RedirectUriItems.SequenceEqual(other.RedirectUriItems)
            && string.Equals(IssuerHostLine, other.IssuerHostLine, StringComparison.Ordinal)
            && string.Equals(Provider.UpdatedAt, other.Provider.UpdatedAt, StringComparison.Ordinal)
            && string.Equals(Provider.TestedAt, other.Provider.TestedAt, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => Equals(obj as GateSsoProviderDisplayItem);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Enabled);
        hash.Add(IsDefaultForNew);
        hash.Add(Provider.ShowOnLogin);
        hash.Add(Provider.Passwords);
        hash.Add(Provider.AutoCreate);
        hash.Add(Provider.NativeGoogle);
        hash.Add(Provider.HasClientSecret);
        hash.Add(Provider.MaxAgeHours);
        hash.Add(Id, StringComparer.Ordinal);
        hash.Add(Name, StringComparer.Ordinal);
        hash.Add(Provider.Issuer, StringComparer.Ordinal);
        hash.Add(Provider.ClientId, StringComparer.Ordinal);
        hash.Add(RedirectUri, StringComparer.Ordinal);
        foreach (var item in RedirectUriItems)
        {
            hash.Add(item);
        }

        hash.Add(IssuerHostLine, StringComparer.Ordinal);
        hash.Add(Provider.UpdatedAt, StringComparer.Ordinal);
        hash.Add(Provider.TestedAt, StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}

public sealed class AlertExtraRecipientDisplayItem : IEquatable<AlertExtraRecipientDisplayItem>
{
    public AlertExtraRecipientDisplayItem(int index, AlertExtraRecipient recipient)
    {
        Index = index;
        Recipient = recipient ?? throw new ArgumentNullException(nameof(recipient));
        Email = recipient.Email;
        Label = recipient.Label ?? string.Empty;
        DisplayTitle = string.IsNullOrWhiteSpace(recipient.Label)
            ? recipient.Email
            : $"{recipient.Label} ({recipient.Email})";
        CategoriesSummary = XamlHelpers.FormatAlertCategories(recipient.Categories);
    }

    public int Index { get; }
    public AlertExtraRecipient Recipient { get; }
    public string Email { get; }
    public string Label { get; }
    public string DisplayTitle { get; }
    public string CategoriesSummary { get; }

    public bool Equals(AlertExtraRecipientDisplayItem? other) =>
        other is not null
        && Index == other.Index
        && string.Equals(Email, other.Email, StringComparison.Ordinal)
        && string.Equals(Label, other.Label, StringComparison.Ordinal)
        && string.Equals(CategoriesSummary, other.CategoriesSummary, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as AlertExtraRecipientDisplayItem);

    public override int GetHashCode() => HashCode.Combine(Index, Email, Label, CategoriesSummary);
}

public sealed partial class SystemSettingsControl : UserControl, INotifyPropertyChanged
{
    [Flags]
    private enum SyncFlags
    {
        None = 0,
        Status = 1 << 0,
        GateLogin = 1 << 1,
        PrefsGeneral = 1 << 2,
        PrefsPortal = 1 << 3,
        PrefsGateConfig = 1 << 4,
        Cameras = 1 << 5,
        CameraTest = 1 << 6,
        GateUsers = 1 << 7,
        ApiKeys = 1 << 8,
        Webhooks = 1 << 9,
        Reports = 1 << 10,
        Requests = 1 << 11,
        ExtraRecipients = 1 << 12,
        Branding = 1 << 13,
        GateSso = 1 << 14,
        CustomDomain = 1 << 15,
        GateEmail = 1 << 16,
        ConnTypeOptions = 1 << 17,
        Bridges = 1 << 18,
        PortalSection = PrefsPortal | Reports | Requests,
        GateConfigSection = PrefsGateConfig,
        CamerasSection = Cameras | CameraTest,
        IntegrationsSection = ApiKeys | Webhooks,
        All = Status | GateLogin | PrefsGeneral | PrefsPortal | PrefsGateConfig | Cameras | CameraTest
            | GateUsers | ApiKeys | Webhooks | Reports | Requests | ExtraRecipients | Branding | GateSso
            | CustomDomain | GateEmail | ConnTypeOptions | Bridges,
    }

    private enum EditGateUserDialogAction
    {
        None,
        ForcePasswordReset,
        ClearMfa,
        ResendInvite,
        RemoveUser,
    }
    private static readonly string[] DefaultApiKeyScopes =
    [
        "residents:read",
        "residents:write",
        "transactions:read",
        "relays:control",
        "sync:trigger",
        "settings:read",
        "settings:write",
        "audit:read",
    ];

    private static readonly string[] FallbackWebhookEvents =
    [
        "access.admit",
        "access.deny",
        "relay.changed",
        "sync.completed",
        "resident.changed",
        "request.created",
        "report.created",
    ];

    private readonly AppShellViewModel _shellVm;
    private readonly SystemSettingsViewModel _vm;
    private readonly DialogService _dialogService;
    private readonly HashSet<int> _selectedPortalBuzzRelays = [];
    private readonly List<DeviceRangeDto> _deviceAssociationDrafts = [];
    private readonly List<CameraChannelDto> _cameraChannelDrafts = [];

    private int _syncQueued;
    private int _pendingSyncFlags;
    private SyncFlags _deferredSyncFlags = SyncFlags.None;

    private string _loadedPhone = string.Empty;
    private string _activeSection = "general";
    private bool _isPortalSectionLoaded;
    private bool _isGateConfigSectionLoaded;
    private bool _isCamerasSectionLoaded;
    private bool _isIntegrationsSectionLoaded;
    private string _lastDeviceAssociationSignature = string.Empty;
    private string _lastPortalBuzzRelaysSignature = string.Empty;
    private string _lastCameraChannelsSignature = string.Empty;
    private bool _isSyncingForms;
    private bool _isBusy;
    private string _dksUser = string.Empty;
    private string _dksLoginDescription = "Configure DoorKing DKS Cloud login credentials.";
    private string _dksPasswordPlaceholder = "Enter new DKS password";
    private string _connTypeHelpText = string.Empty;
    private string _selectedGateConnType = ConnTypes.DksCellular;
    private IReadOnlyList<ConnTypeOption> _gateConnTypeOptions = [];
    private bool _isSyncingGateConnType;
    private string _gateDksPhone = string.Empty;
    private string _gateNetHost = string.Empty;
    private double _gateNetPort = ConnTypeHelper.DefaultNetPort;
    private string _gateSerialDevice = string.Empty;
    private string _netPortHintText = ConnTypeHelper.FormatAllowedPortsHint(null);
    private bool _liveRelaysSupported = true;
    private bool _portalEnabled;
    private bool _portalBuzzEnabled;
    private bool _portalRequirePasskeyForBuzz;
    private bool _portalShowSnapshots = true;
    private bool _portalAllowRequests = true;
    private bool _portalAllowSocialLogin = true;
    private bool _portalAutoSendReroll;
    private bool _portalAutoSendVisibility;
    private double _portalMaxRerollsPerDay = 1;
    private bool _repeatedDeniedEnabled = true;
    private double _repeatedDeniedThreshold = 3;
    private double _repeatedDeniedWindowMinutes = 10;
    private string _extraRecipientsCountText = "0 / 10";
    private string _pendingReportsCountText = "0";
    private string _pendingRequestsCountText = "0";
    private string _errorText = string.Empty;
    private string _warningText = string.Empty;
    private string _bannerText = string.Empty;
    private Uri? _iconUri;
    private ImageSource? _iconThumbSource;
    private bool _iconThumbFailed;
    private Uri? _iconDarkUri;
    private ImageSource? _iconDarkThumbSource;
    private bool _iconDarkThumbFailed;
    private Uri? _bannerUri;
    private ImageSource? _bannerThumbSource;
    private bool _bannerThumbFailed;
    private Uri? _bannerDarkUri;
    private ImageSource? _bannerDarkThumbSource;
    private bool _bannerDarkThumbFailed;
    private Uri? _previewLightCompactUri;
    private ImageSource? _previewLightCompactSource;
    private bool _previewLightCompactFailed;
    private bool _previewLightCompactIsBanner;
    private Uri? _previewLightHeroUri;
    private ImageSource? _previewLightHeroSource;
    private bool _previewLightHeroFailed;
    private bool _previewLightHeroIsBanner;
    private Uri? _previewDarkCompactUri;
    private ImageSource? _previewDarkCompactSource;
    private bool _previewDarkCompactFailed;
    private bool _previewDarkCompactIsBanner;
    private Uri? _previewDarkHeroUri;
    private ImageSource? _previewDarkHeroSource;
    private bool _previewDarkHeroFailed;
    private bool _previewDarkHeroIsBanner;
    private bool _hasIcon;
    private bool _hasIconDark;
    private bool _hasBanner;
    private bool _hasBannerDark;
    private bool _separateIconDarkVariant;
    private bool _separateBannerDarkVariant;
    private bool _logoBusy;
    private bool _replaceGateName;
    private string _logoSlug = string.Empty;
    private string _logoStatusText = string.Empty;
    private string _logoErrorText = string.Empty;
    private bool _showHubSlugSection = true;
    private string _customDomainWebUrl = string.Empty;
    private string _customDomainOpenAppUrl = string.Empty;
    private string _hubSlugWebUrl = string.Empty;
    private string _hubSlugOpenAppUrl = string.Empty;
    private bool _ssoBusy;
    private string _ssoStatusText = string.Empty;
    private string _ssoErrorText = string.Empty;
    private string _lastSsoTestSummary = string.Empty;
    private bool _domainBusy;
    private string _domainInput = string.Empty;
    private string _lastSyncedDomainName = string.Empty;
    private string _domainStatusText = string.Empty;
    private string _domainErrorText = string.Empty;
    private string _domainLastCheckErrorText = string.Empty;
    private string _domainMetaLine = string.Empty;
    private string _domainCnameTarget = string.Empty;
    private string _domainTxtName = string.Empty;
    private string _domainTxtValue = string.Empty;
    private bool _emailBusy;
    private bool _emailTestBusy;
    private string _emailStatusText = string.Empty;
    private bool _emailStatusIsError;
    private string _emailFromName = string.Empty;
    private string _emailReplyTo = string.Empty;
    private string _emailSmtpHost = string.Empty;
    private string _emailFromAddress = string.Empty;
    private string _emailSmtpUsername = string.Empty;
    private string _emailMetaLine = string.Empty;
    private GateEmailSettingsReply? _lastSyncedGateEmailSettings;

    public SystemSettingsControl()
    {
        var services = App.CurrentApp.Services;
        _shellVm = services.GetRequiredService<AppShellViewModel>();
        _vm = services.GetRequiredService<SystemSettingsViewModel>();
        _dialogService = services.GetRequiredService<DialogService>();
        InitializeComponent();

        foreach (var baud in ConnTypeHelper.SerialBaudRates)
        {
            GateSerialBaudComboBox.Items.Add(baud.ToString(CultureInfo.InvariantCulture));
        }

        SelectGateSerialBaud(ConnTypeHelper.DefaultSerialBaud);
        RebuildGateConnTypeItems(ConnTypes.DksCellular);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? GateDataDeleted;
    public event EventHandler? GateDataRefreshRequested;
    public event EventHandler<GateBrandingChangedEventArgs>? BrandingChanged;

    public ObservableCollection<GateUserDisplayItem> GateUserItems { get; } = [];
    public ObservableCollection<ApiKeyInfoDto> ApiKeyItems { get; } = [];
    public ObservableCollection<WebhookInfoDto> WebhookItems { get; } = [];
    public ObservableCollection<SuspiciousReportDto> PendingReports { get; } = [];
    public ObservableCollection<ResidentRequestDto> PendingRequests { get; } = [];
    public ObservableCollection<CameraTestChannelResultDto> CameraTestResults { get; } = [];
    public ObservableCollection<AlertExtraRecipientDisplayItem> ExtraRecipientItems { get; } = [];
    public ObservableCollection<GateSsoProviderDisplayItem> GateSsoProviderItems { get; } = [];
    public ObservableCollection<CopyableTextItem> DomainATargetItems { get; } = [];

    public bool DomainBusy
    {
        get => _domainBusy;
        private set
        {
            if (SetField(ref _domainBusy, value))
            {
                OnPropertyChanged(nameof(CanEditDomain));
                OnPropertyChanged(nameof(CanSaveDomain));
                OnPropertyChanged(nameof(CanVerifyDomain));
                OnPropertyChanged(nameof(CanRemoveDomain));
            }
        }
    }

    public string DomainInput
    {
        get => _domainInput;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _domainInput, safe))
            {
                if (!_isSyncingForms)
                {
                    _vm.DomainInput = safe;
                }

                OnPropertyChanged(nameof(CanSaveDomain));
            }
        }
    }

    public string DomainStatusText
    {
        get => _domainStatusText;
        private set
        {
            if (SetField(ref _domainStatusText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasDomainStatus));
            }
        }
    }

    public bool HasDomainStatus => !string.IsNullOrWhiteSpace(DomainStatusText);

    public string DomainErrorText
    {
        get => _domainErrorText;
        private set
        {
            if (SetField(ref _domainErrorText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasDomainError));
            }
        }
    }

    public bool HasDomainError => !string.IsNullOrWhiteSpace(DomainErrorText);

    public string DomainLastCheckErrorText
    {
        get => _domainLastCheckErrorText;
        private set
        {
            if (SetField(ref _domainLastCheckErrorText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasDomainLastCheckError));
            }
        }
    }

    public bool HasDomainLastCheckError => !string.IsNullOrWhiteSpace(DomainLastCheckErrorText);

    public string DomainMetaLine
    {
        get => _domainMetaLine;
        private set => SetField(ref _domainMetaLine, value ?? string.Empty);
    }

    public string DomainCnameTarget
    {
        get => _domainCnameTarget;
        private set
        {
            if (SetField(ref _domainCnameTarget, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(ShowDomainDnsSetup));
            }
        }
    }

    public string DomainTxtName
    {
        get => _domainTxtName;
        private set
        {
            if (SetField(ref _domainTxtName, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(ShowDomainTxtRecord));
            }
        }
    }

    public string DomainTxtValue
    {
        get => _domainTxtValue;
        private set
        {
            if (SetField(ref _domainTxtValue, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(ShowDomainTxtRecord));
            }
        }
    }

    public bool IsCustomDomainsEnabled => _vm.GateDomain?.Enabled == true;

    public bool ShowCustomDomainsDisabledNotice => _vm.GateDomain is not null && !_vm.GateDomain.Enabled;

    public bool ShowDomainTxtDisabledWarning => _vm.GateDomain is { Enabled: true, Expected.RequireTxt: false };

    public bool HasConfiguredDomain => !string.IsNullOrWhiteSpace(_vm.GateDomain?.Domain?.Domain);

    public bool IsDomainVerified =>
        HasConfiguredDomain
        && string.Equals(_vm.GateDomain?.Domain?.Status, "verified", StringComparison.OrdinalIgnoreCase);

    public bool IsDomainPending => HasConfiguredDomain && !IsDomainVerified;

    public bool IsDomainNotConfigured => !HasConfiguredDomain;

    public bool ShowDomainTxtRecord =>
        _vm.GateDomain is { Enabled: true, Expected.RequireTxt: true }
        && !string.IsNullOrWhiteSpace(DomainTxtName)
        && !string.IsNullOrWhiteSpace(DomainTxtValue);

    public bool ShowDomainDnsSetup =>
        IsCustomDomainsEnabled
        && (HasConfiguredDomain || !string.IsNullOrWhiteSpace(DomainCnameTarget) || DomainATargetItems.Count > 0);

    public bool CanEditDomain => IsAdmin && !DomainBusy && IsCustomDomainsEnabled;

    public bool CanSaveDomain => CanEditDomain && _vm.CanSaveDomain;

    public bool CanVerifyDomain => CanEditDomain && HasConfiguredDomain;

    public bool CanRemoveDomain => IsAdmin && !DomainBusy && HasConfiguredDomain;

    public bool IsEmailAnyBusy => _emailBusy || _emailTestBusy;

    public bool EmailBusy
    {
        get => _emailBusy;
        private set
        {
            if (SetField(ref _emailBusy, value))
            {
                NotifyGateEmailComputedProperties();
            }
        }
    }

    public bool EmailTestBusy
    {
        get => _emailTestBusy;
        private set
        {
            if (SetField(ref _emailTestBusy, value))
            {
                NotifyGateEmailComputedProperties();
            }
        }
    }

    public string EmailStatusText
    {
        get => _emailStatusText;
        private set
        {
            if (SetField(ref _emailStatusText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasEmailStatus));
            }
        }
    }

    public bool EmailStatusIsError
    {
        get => _emailStatusIsError;
        private set
        {
            if (SetField(ref _emailStatusIsError, value))
            {
                OnPropertyChanged(nameof(EmailStatusSeverity));
            }
        }
    }

    public bool HasEmailStatus => !string.IsNullOrWhiteSpace(EmailStatusText);

    public InfoBarSeverity EmailStatusSeverity =>
        EmailStatusIsError ? InfoBarSeverity.Error : InfoBarSeverity.Success;

    public string EmailFromName
    {
        get => _emailFromName;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _emailFromName, safe) && !_isSyncingForms)
            {
                _vm.EmailFromName = safe;
                NotifyGateEmailComputedProperties();
            }
        }
    }

    public string EmailReplyTo
    {
        get => _emailReplyTo;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _emailReplyTo, safe) && !_isSyncingForms)
            {
                _vm.EmailReplyTo = safe;
                NotifyGateEmailComputedProperties();
            }
        }
    }

    public string EmailSmtpHost
    {
        get => _emailSmtpHost;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _emailSmtpHost, safe) && !_isSyncingForms)
            {
                _vm.EmailSmtpHost = safe;
                NotifyGateEmailComputedProperties();
            }
        }
    }

    public string EmailFromAddress
    {
        get => _emailFromAddress;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _emailFromAddress, safe) && !_isSyncingForms)
            {
                _vm.EmailFromAddress = safe;
                NotifyGateEmailComputedProperties();
            }
        }
    }

    public string EmailSmtpUsername
    {
        get => _emailSmtpUsername;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _emailSmtpUsername, safe) && !_isSyncingForms)
            {
                _vm.EmailSmtpUsername = safe;
                NotifyGateEmailComputedProperties();
            }
        }
    }

    public string EmailMetaLine
    {
        get => _emailMetaLine;
        private set => SetField(ref _emailMetaLine, value ?? string.Empty);
    }

    public bool IsSmtpEmailMode => _vm.IsSmtpEmailMode;

    public bool IsSavedSmtpEmailMode =>
        string.Equals(_vm.GateEmailSettings?.Mode, "smtp", StringComparison.OrdinalIgnoreCase);

    public bool IsSavedDefaultEmailMode => !IsSavedSmtpEmailMode;

    public bool HasEmailTestedAt => !string.IsNullOrWhiteSpace(_vm.EmailTestedAt);

    public bool HasUnsavedEmailChanges => _vm.HasUnsavedEmailChanges;

    public bool HasCustomEmailSettings => _vm.HasCustomEmailSettings;

    public bool ShowPlatformEmailDisabledNotice =>
        _vm.GateEmailSettings is not null && !_vm.EmailPlatformEnabled && !IsSmtpEmailMode;

    public string EmailPlatformSummaryLine =>
        !IsSmtpEmailMode
        && _vm.EmailPlatformEnabled
        && !string.IsNullOrWhiteSpace(_vm.EmailPlatformFromAddress)
            ? $"Sending via platform default address: {_vm.EmailPlatformFromAddress}"
            : string.Empty;

    public bool ShowEmailSmtpPasswordReentryWarning =>
        IsSmtpEmailMode && _vm.EmailSmtpCredentialsChanged && string.IsNullOrEmpty(_vm.EmailSmtpPassword);

    public string EmailSmtpPasswordPlaceholder =>
        _vm.EmailSmtpCredentialsChanged
            ? "Re-enter password (host, port, security mode, or username changed)"
            : _vm.EmailHasSavedPassword
                ? "Saved (leave blank to keep)"
                : "Enter SMTP password";

    public string EmailSmtpPasswordHint =>
        _vm.EmailHasSavedPassword
            ? "A password is saved on the server. Leave blank to keep it unless you change the host, port, security mode, or username."
            : "Leave blank only if your SMTP server does not require authentication.";

    public bool CanEditGateEmail => IsAdmin && !IsEmailAnyBusy;

    public bool CanSaveGateEmail => IsAdmin && _vm.CanSaveGateEmail;

    public bool CanTestGateEmail => IsAdmin && _vm.CanTestGateEmail;

    public bool CanResetGateEmail => IsAdmin && _vm.CanResetGateEmail;

    private void NotifyGateEmailComputedProperties()
    {
        OnPropertyChanged(nameof(IsEmailAnyBusy));
        OnPropertyChanged(nameof(IsSmtpEmailMode));
        OnPropertyChanged(nameof(IsSavedSmtpEmailMode));
        OnPropertyChanged(nameof(IsSavedDefaultEmailMode));
        OnPropertyChanged(nameof(HasEmailTestedAt));
        OnPropertyChanged(nameof(HasUnsavedEmailChanges));
        OnPropertyChanged(nameof(HasCustomEmailSettings));
        OnPropertyChanged(nameof(ShowPlatformEmailDisabledNotice));
        OnPropertyChanged(nameof(EmailPlatformSummaryLine));
        OnPropertyChanged(nameof(ShowEmailSmtpPasswordReentryWarning));
        OnPropertyChanged(nameof(EmailSmtpPasswordPlaceholder));
        OnPropertyChanged(nameof(EmailSmtpPasswordHint));
        OnPropertyChanged(nameof(CanEditGateEmail));
        OnPropertyChanged(nameof(CanSaveGateEmail));
        OnPropertyChanged(nameof(CanTestGateEmail));
        OnPropertyChanged(nameof(CanResetGateEmail));
    }

    public bool SsoBusy
    {
        get => _ssoBusy;
        private set
        {
            if (SetField(ref _ssoBusy, value))
            {
                OnPropertyChanged(nameof(CanEditSso));
            }
        }
    }

    public bool CanEditSso => IsAdmin && !SsoBusy;

    public string SsoStatusText
    {
        get => _ssoStatusText;
        private set
        {
            if (SetField(ref _ssoStatusText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasSsoStatus));
            }
        }
    }

    public bool HasSsoStatus => !string.IsNullOrWhiteSpace(SsoStatusText);

    public string SsoErrorText
    {
        get => _ssoErrorText;
        private set
        {
            if (SetField(ref _ssoErrorText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasSsoError));
            }
        }
    }

    public bool HasSsoError => !string.IsNullOrWhiteSpace(SsoErrorText);

    public string LastSsoTestSummary
    {
        get => _lastSsoTestSummary;
        private set
        {
            if (SetField(ref _lastSsoTestSummary, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasLastSsoTestSummary));
            }
        }
    }

    public bool HasLastSsoTestSummary => !string.IsNullOrWhiteSpace(LastSsoTestSummary);

    public bool IsAdmin =>
        string.Equals(_shellVm.ActiveGate?.Role, "admin", StringComparison.OrdinalIgnoreCase);

    public string GateDisplayName
    {
        get
        {
            var gate = _shellVm.ActiveGate;
            return gate is not null
                ? XamlHelpers.FormatGateDisplayName(gate.SiteName, gate.PhoneNumber)
                : "Gate Logo";
        }
    }

    public ImageSource? IconThumbSource
    {
        get => _iconThumbSource;
        private set => SetField(ref _iconThumbSource, value);
    }

    public ImageSource? IconDarkThumbSource
    {
        get => _iconDarkThumbSource;
        private set => SetField(ref _iconDarkThumbSource, value);
    }

    public ImageSource? BannerThumbSource
    {
        get => _bannerThumbSource;
        private set => SetField(ref _bannerThumbSource, value);
    }

    public ImageSource? BannerDarkThumbSource
    {
        get => _bannerDarkThumbSource;
        private set => SetField(ref _bannerDarkThumbSource, value);
    }

    public ImageSource? PreviewLightCompactSource
    {
        get => _previewLightCompactSource;
        private set => SetField(ref _previewLightCompactSource, value);
    }

    public ImageSource? PreviewLightHeroSource
    {
        get => _previewLightHeroSource;
        private set => SetField(ref _previewLightHeroSource, value);
    }

    public ImageSource? PreviewDarkCompactSource
    {
        get => _previewDarkCompactSource;
        private set => SetField(ref _previewDarkCompactSource, value);
    }

    public ImageSource? PreviewDarkHeroSource
    {
        get => _previewDarkHeroSource;
        private set => SetField(ref _previewDarkHeroSource, value);
    }

    public bool HasIcon
    {
        get => _hasIcon;
        private set
        {
            if (SetField(ref _hasIcon, value))
            {
                OnPropertyChanged(nameof(ShowIconThumb));
                OnPropertyChanged(nameof(IconUploadButtonText));
                OnPropertyChanged(nameof(HasAnyBrandingAsset));
                OnPropertyChanged(nameof(CanRemoveLogo));
            }
        }
    }

    public bool HasIconDark
    {
        get => _hasIconDark;
        private set
        {
            if (SetField(ref _hasIconDark, value))
            {
                OnPropertyChanged(nameof(ShowIconDarkThumb));
                OnPropertyChanged(nameof(IconDarkUploadButtonText));
                OnPropertyChanged(nameof(ShowIconDarkPendingRemovalHint));
                OnPropertyChanged(nameof(HasAnyBrandingAsset));
                OnPropertyChanged(nameof(CanRemoveLogo));
            }
        }
    }

    public bool HasBrandBanner
    {
        get => _hasBanner;
        private set
        {
            if (SetField(ref _hasBanner, value))
            {
                OnPropertyChanged(nameof(ShowBannerThumb));
                OnPropertyChanged(nameof(BannerUploadButtonText));
                OnPropertyChanged(nameof(HasAnyBrandingAsset));
                OnPropertyChanged(nameof(CanRemoveLogo));
            }
        }
    }

    public bool HasBannerDark
    {
        get => _hasBannerDark;
        private set
        {
            if (SetField(ref _hasBannerDark, value))
            {
                OnPropertyChanged(nameof(ShowBannerDarkThumb));
                OnPropertyChanged(nameof(BannerDarkUploadButtonText));
                OnPropertyChanged(nameof(ShowBannerDarkPendingRemovalHint));
                OnPropertyChanged(nameof(HasAnyBrandingAsset));
                OnPropertyChanged(nameof(CanRemoveLogo));
            }
        }
    }

    public bool HasAnyBrandingAsset => HasIcon || HasIconDark || HasBrandBanner || HasBannerDark;

    public bool ShowIconThumb => HasIcon && !_iconThumbFailed;
    public bool ShowIconDarkThumb => HasIconDark && !_iconDarkThumbFailed;
    public bool ShowBannerThumb => HasBrandBanner && !_bannerThumbFailed;
    public bool ShowBannerDarkThumb => HasBannerDark && !_bannerDarkThumbFailed;

    public string IconUploadButtonText => HasIcon ? "Replace Icon" : "Upload Icon";
    public string IconDarkUploadButtonText => HasIconDark ? "Replace Dark Icon" : "Upload Dark Icon";
    public string BannerUploadButtonText => HasBrandBanner ? "Replace Banner" : "Upload Banner";
    public string BannerDarkUploadButtonText => HasBannerDark ? "Replace Dark Banner" : "Upload Dark Banner";

    public bool SeparateIconDarkVariant
    {
        get => _separateIconDarkVariant;
        set
        {
            if (SetField(ref _separateIconDarkVariant, value))
            {
                if (!_isSyncingForms)
                {
                    _vm.SeparateIconDarkVariant = value;
                }

                OnPropertyChanged(nameof(ShowIconDarkPendingRemovalHint));
                RefreshBrandingPreviewImages();
            }
        }
    }

    public bool SeparateBannerDarkVariant
    {
        get => _separateBannerDarkVariant;
        set
        {
            if (SetField(ref _separateBannerDarkVariant, value))
            {
                if (!_isSyncingForms)
                {
                    _vm.SeparateBannerDarkVariant = value;
                }

                OnPropertyChanged(nameof(ShowBannerDarkPendingRemovalHint));
                RefreshBrandingPreviewImages();
            }
        }
    }

    public bool ShowIconDarkPendingRemovalHint => !SeparateIconDarkVariant && HasIconDark;
    public bool ShowBannerDarkPendingRemovalHint => !SeparateBannerDarkVariant && HasBannerDark;

    private string EffectivePreviewLogoMode => ReplaceGateName ? "replace_name" : "with_name";

    public bool ShowPreviewLightCompactImage => _previewLightCompactUri is not null && !_previewLightCompactFailed;
    public bool ShowPreviewLightCompactTitle =>
        BrandHelper.ShouldShowGateName(ShowPreviewLightCompactImage, _previewLightCompactIsBanner, EffectivePreviewLogoMode);
    public double PreviewLightCompactMaxWidth => _previewLightCompactIsBanner ? 160.0 : 110.0;
    public bool ShowPreviewLightHeroImage => _previewLightHeroUri is not null && !_previewLightHeroFailed;
    public bool ShowPreviewLightHeroTitle =>
        BrandHelper.ShouldShowGateName(ShowPreviewLightHeroImage, _previewLightHeroIsBanner, EffectivePreviewLogoMode);
    public double PreviewLightHeroMaxWidth => _previewLightHeroIsBanner ? 240.0 : 140.0;
    public double PreviewLightHeroMaxHeight => _previewLightHeroIsBanner ? 44.0 : 40.0;

    public bool ShowPreviewDarkCompactImage => _previewDarkCompactUri is not null && !_previewDarkCompactFailed;
    public bool ShowPreviewDarkCompactTitle =>
        BrandHelper.ShouldShowGateName(ShowPreviewDarkCompactImage, _previewDarkCompactIsBanner, EffectivePreviewLogoMode);
    public double PreviewDarkCompactMaxWidth => _previewDarkCompactIsBanner ? 160.0 : 110.0;
    public bool ShowPreviewDarkHeroImage => _previewDarkHeroUri is not null && !_previewDarkHeroFailed;
    public bool ShowPreviewDarkHeroTitle =>
        BrandHelper.ShouldShowGateName(ShowPreviewDarkHeroImage, _previewDarkHeroIsBanner, EffectivePreviewLogoMode);
    public double PreviewDarkHeroMaxWidth => _previewDarkHeroIsBanner ? 240.0 : 140.0;
    public double PreviewDarkHeroMaxHeight => _previewDarkHeroIsBanner ? 44.0 : 40.0;

    public bool LogoBusy
    {
        get => _logoBusy;
        private set
        {
            if (SetField(ref _logoBusy, value))
            {
                OnPropertyChanged(nameof(CanEditBranding));
                OnPropertyChanged(nameof(CanRemoveLogo));
            }
        }
    }

    public bool CanEditBranding => IsAdmin && !LogoBusy;

    public bool CanRemoveLogo => CanEditBranding && HasAnyBrandingAsset;

    public bool ReplaceGateName
    {
        get => _replaceGateName;
        set
        {
            if (SetField(ref _replaceGateName, value))
            {
                if (!_isSyncingForms)
                {
                    _vm.ReplaceGateName = value;
                    RefreshBrandingPreviewImages();
                }
                else
                {
                    NotifyPreviewTitleVisibility();
                }
            }
        }
    }

    public string LogoSlug
    {
        get => _logoSlug;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _logoSlug, safe))
            {
                if (!_isSyncingForms)
                {
                    _vm.LogoSlug = safe;
                }

                SyncDirectSignInLinks();
            }
        }
    }

    public bool ShowHubSlugSection
    {
        get => _showHubSlugSection;
        private set => SetField(ref _showHubSlugSection, value);
    }

    public string CustomDomainWebUrl
    {
        get => _customDomainWebUrl;
        private set
        {
            if (SetField(ref _customDomainWebUrl, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasCustomDomainSignInLinks));
            }
        }
    }

    public string CustomDomainOpenAppUrl
    {
        get => _customDomainOpenAppUrl;
        private set => SetField(ref _customDomainOpenAppUrl, value ?? string.Empty);
    }

    public bool HasCustomDomainSignInLinks => !string.IsNullOrWhiteSpace(CustomDomainWebUrl);

    public string HubSlugWebUrl
    {
        get => _hubSlugWebUrl;
        private set
        {
            if (SetField(ref _hubSlugWebUrl, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasHubSlugSignInLinks));
            }
        }
    }

    public string HubSlugOpenAppUrl
    {
        get => _hubSlugOpenAppUrl;
        private set => SetField(ref _hubSlugOpenAppUrl, value ?? string.Empty);
    }

    public bool HasHubSlugSignInLinks => !string.IsNullOrWhiteSpace(HubSlugWebUrl);

    public string LogoStatusText
    {
        get => _logoStatusText;
        private set
        {
            if (SetField(ref _logoStatusText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasLogoStatus));
            }
        }
    }

    public bool HasLogoStatus => !string.IsNullOrWhiteSpace(LogoStatusText);

    public string LogoErrorText
    {
        get => _logoErrorText;
        private set
        {
            if (SetField(ref _logoErrorText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasLogoError));
            }
        }
    }

    public bool HasLogoError => !string.IsNullOrWhiteSpace(LogoErrorText);

    private string CurrentUsername => _shellVm.Session?.User ?? string.Empty;

    public bool IsSeries1812 => _vm.IsSeries1812;
    public bool SupportsHiddenDirectory => _vm.SupportsHiddenDirectory;
    public string SystemFamilyDisplayLabel => _vm.IsSeries1812 ? "DoorKing 1812" : "Series 30";
    public string BoardSummaryText => _vm.BoardSummaryText;
    public string BoardFirmwareNoticeText => _vm.BoardFirmwareNoticeText;
    public bool HasBoardFirmwareNotice => !string.IsNullOrWhiteSpace(_vm.BoardFirmwareNoticeText);
    public bool ShowSystemFamilyCard => _vm.IsSeries1812 || _vm.BoardInfo is not null;

    public bool IsGeneralSection => string.Equals(_activeSection, "general", StringComparison.Ordinal);
    public bool IsPortalSection => string.Equals(_activeSection, "portal", StringComparison.Ordinal);
    public bool IsGateConfigSection => !IsSeries1812 && string.Equals(_activeSection, "gateconfig", StringComparison.Ordinal);
    public bool IsCamerasSection => string.Equals(_activeSection, "cameras", StringComparison.Ordinal);
    public bool IsIntegrationsSection => string.Equals(_activeSection, "integrations", StringComparison.Ordinal);

    public bool IsPortalSectionLoaded
    {
        get => _isPortalSectionLoaded;
        private set => SetField(ref _isPortalSectionLoaded, value);
    }

    public bool IsGateConfigSectionLoaded
    {
        get => _isGateConfigSectionLoaded;
        private set => SetField(ref _isGateConfigSectionLoaded, value);
    }

    public bool IsCamerasSectionLoaded
    {
        get => _isCamerasSectionLoaded;
        private set => SetField(ref _isCamerasSectionLoaded, value);
    }

    public bool IsIntegrationsSectionLoaded
    {
        get => _isIntegrationsSectionLoaded;
        private set => SetField(ref _isIntegrationsSectionLoaded, value);
    }

    public bool CanAddDeviceAssociation => !IsBusy && _deviceAssociationDrafts.Count < SystemSettingsViewModel.MaxDeviceAssociations;
    public bool CanAddCameraChannel => !IsBusy && _cameraChannelDrafts.Count < 8;
    public bool CanTestOrDeleteCameras => !IsBusy && _vm.Cameras is not null;
    public bool IsRepeatedDeniedRuleEditable => !IsBusy && RepeatedDeniedEnabled;
    public bool CanAddExtraRecipient => !IsBusy && ExtraRecipientItems.Count < SystemSettingsViewModel.MaxExtraAlertRecipients;

    public bool RepeatedDeniedEnabled
    {
        get => _repeatedDeniedEnabled;
        set
        {
            if (SetField(ref _repeatedDeniedEnabled, value))
            {
                OnPropertyChanged(nameof(IsRepeatedDeniedRuleEditable));
            }
        }
    }

    public double RepeatedDeniedThreshold
    {
        get => _repeatedDeniedThreshold;
        set => SetField(ref _repeatedDeniedThreshold, double.IsNaN(value) ? 3 : value);
    }

    public double RepeatedDeniedWindowMinutes
    {
        get => _repeatedDeniedWindowMinutes;
        set => SetField(ref _repeatedDeniedWindowMinutes, double.IsNaN(value) ? 10 : value);
    }

    public string ExtraRecipientsCountText
    {
        get => _extraRecipientsCountText;
        private set => SetField(ref _extraRecipientsCountText, value ?? string.Empty);
    }

    public string PendingReportsCountText
    {
        get => _pendingReportsCountText;
        private set => SetField(ref _pendingReportsCountText, value ?? string.Empty);
    }

    public string PendingRequestsCountText
    {
        get => _pendingRequestsCountText;
        private set => SetField(ref _pendingRequestsCountText, value ?? string.Empty);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanAddDeviceAssociation));
                OnPropertyChanged(nameof(CanAddCameraChannel));
                OnPropertyChanged(nameof(CanTestOrDeleteCameras));
                OnPropertyChanged(nameof(IsRepeatedDeniedRuleEditable));
                OnPropertyChanged(nameof(CanAddExtraRecipient));
            }
        }
    }

    public string DksUser
    {
        get => _dksUser;
        set => SetField(ref _dksUser, value ?? string.Empty);
    }

    public string DksLoginDescription
    {
        get => _dksLoginDescription;
        private set => SetField(ref _dksLoginDescription, value ?? string.Empty);
    }

    public string DksPasswordPlaceholder
    {
        get => _dksPasswordPlaceholder;
        private set => SetField(ref _dksPasswordPlaceholder, value ?? string.Empty);
    }

    public bool PortalEnabled
    {
        get => _portalEnabled;
        set => SetField(ref _portalEnabled, value);
    }

    public string ConnTypeHelpText
    {
        get => _connTypeHelpText;
        private set => SetField(ref _connTypeHelpText, value ?? string.Empty);
    }

    public bool IsSoapLinkSelected =>
        IsGateLoginEditable && !ConnTypeHelper.IsDirect(_selectedGateConnType) && !ConnTypeHelper.IsClient(_selectedGateConnType);

    public bool IsTcpLinkSelected => IsGateLoginEditable && _selectedGateConnType == ConnTypes.NetworkTcp;

    public bool IsSerialLinkSelected => IsGateLoginEditable && _selectedGateConnType == ConnTypes.Rs232;

    public bool IsClientLinkSelected => IsGateLoginEditable && ConnTypeHelper.IsClient(_selectedGateConnType);

    public bool IsBaudRateVisible => IsSerialLinkSelected || IsClientLinkSelected;

    public bool IsMasterCodeEditable => IsGateLoginEditable && !ConnTypeHelper.IsClient(_selectedGateConnType);

    public string LocalSerialMasterCodeNote => ConnTypeHelper.LocalSerialMasterCodeError;

    public string GateDksPhone
    {
        get => _gateDksPhone;
        set => SetField(ref _gateDksPhone, value ?? string.Empty);
    }

    public string GateNetHost
    {
        get => _gateNetHost;
        set => SetField(ref _gateNetHost, value ?? string.Empty);
    }

    public double GateNetPort
    {
        get => _gateNetPort;
        set => SetField(ref _gateNetPort, value);
    }

    public string GateSerialDevice
    {
        get => _gateSerialDevice;
        set => SetField(ref _gateSerialDevice, value ?? string.Empty);
    }

    public string NetPortHintText
    {
        get => _netPortHintText;
        private set => SetField(ref _netPortHintText, value ?? string.Empty);
    }

    /// <summary>False when the gate's connection type has no live relays, so portal Buzz Me In is unavailable.</summary>
    public bool LiveRelaysSupported
    {
        get => _liveRelaysSupported;
        private set => SetField(ref _liveRelaysSupported, value);
    }

    public string LiveRelaysUnavailableNote =>
        "Buzz Me In is unavailable: " + ConnTypeHelper.GetLiveRelaysUnavailableNote(
            _vm.GateLogin?.ConnType,
            _vm.SystemFamily,
            _vm.GateLogin?.Capabilities?.LiveRelaysReason);

    public bool PortalBuzzEnabled
    {
        get => _portalBuzzEnabled;
        set => SetField(ref _portalBuzzEnabled, value);
    }

    public bool PortalRequirePasskeyForBuzz
    {
        get => _portalRequirePasskeyForBuzz;
        set => SetField(ref _portalRequirePasskeyForBuzz, value);
    }

    public bool PortalShowSnapshots
    {
        get => _portalShowSnapshots;
        set => SetField(ref _portalShowSnapshots, value);
    }

    public bool PortalAllowRequests
    {
        get => _portalAllowRequests;
        set => SetField(ref _portalAllowRequests, value);
    }

    public bool PortalAllowSocialLogin
    {
        get => _portalAllowSocialLogin;
        set
        {
            if (SetField(ref _portalAllowSocialLogin, value))
            {
                _vm.PortalAllowSocialLogin = value;
            }
        }
    }

    public bool PortalAutoSendReroll
    {
        get => _portalAutoSendReroll;
        set => SetField(ref _portalAutoSendReroll, value);
    }

    public bool PortalAutoSendVisibility
    {
        get => _portalAutoSendVisibility;
        set => SetField(ref _portalAutoSendVisibility, value);
    }

    public double PortalMaxRerollsPerDay
    {
        get => _portalMaxRerollsPerDay;
        set => SetField(ref _portalMaxRerollsPerDay, double.IsNaN(value) ? 0 : value);
    }

    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (SetField(ref _errorText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    public string WarningText
    {
        get => _warningText;
        private set
        {
            if (SetField(ref _warningText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasWarning));
            }
        }
    }

    public bool HasWarning => !string.IsNullOrWhiteSpace(WarningText);

    public string BannerText
    {
        get => _bannerText;
        private set
        {
            if (SetField(ref _bannerText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasBanner));
            }
        }
    }

    public bool HasBanner => !string.IsNullOrWhiteSpace(BannerText);

    public void ApplyGateOpenableRelays(IReadOnlyList<int>? openableRelays) =>
        _vm.OpenableRelays = openableRelays;

    public async Task EnsureLoadedAsync(string gatePhone)
    {
        if (string.IsNullOrWhiteSpace(gatePhone))
        {
            return;
        }

        if (string.Equals(_loadedPhone, gatePhone, StringComparison.Ordinal))
        {
            return;
        }

        _loadedPhone = gatePhone;
        _vm.ApplySessionContext(_shellVm.Session);
        _vm.ApplyGateBranding(_shellVm.ActiveGate);
        await _vm.LoadAsync(gatePhone);
        ApplySync(SyncFlags.All, forceRebuild: true);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.GateDataRefreshRequested += OnVmGateDataRefreshRequested;
        _vm.BrandingChanged += OnVmBrandingChanged;
        _shellVm.PropertyChanged += OnShellVmPropertyChanged;
        _vm.GateUsers.CollectionChanged += OnGateUsersCollectionChanged;
        _vm.ApiKeys.CollectionChanged += OnApiKeysCollectionChanged;
        _vm.Webhooks.CollectionChanged += OnWebhooksCollectionChanged;
        _vm.SuspiciousReports.CollectionChanged += OnReportsCollectionChanged;
        _vm.ResidentRequests.CollectionChanged += OnRequestsCollectionChanged;
        _vm.ExtraRecipients.CollectionChanged += OnExtraRecipientsCollectionChanged;
        _vm.GateSsoProviders.CollectionChanged += OnGateSsoProvidersCollectionChanged;
        _vm.Bridges.CollectionChanged += OnBridgeItemsCollectionChanged;
        _vm.ApplySessionContext(_shellVm.Session);
        ApplySync(SyncFlags.All, forceRebuild: false);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.GateDataRefreshRequested -= OnVmGateDataRefreshRequested;
        _vm.BrandingChanged -= OnVmBrandingChanged;
        _shellVm.PropertyChanged -= OnShellVmPropertyChanged;
        _vm.GateUsers.CollectionChanged -= OnGateUsersCollectionChanged;
        _vm.ApiKeys.CollectionChanged -= OnApiKeysCollectionChanged;
        _vm.Webhooks.CollectionChanged -= OnWebhooksCollectionChanged;
        _vm.SuspiciousReports.CollectionChanged -= OnReportsCollectionChanged;
        _vm.ResidentRequests.CollectionChanged -= OnRequestsCollectionChanged;
        _vm.ExtraRecipients.CollectionChanged -= OnExtraRecipientsCollectionChanged;
        _vm.GateSsoProviders.CollectionChanged -= OnGateSsoProvidersCollectionChanged;
        _vm.Bridges.CollectionChanged -= OnBridgeItemsCollectionChanged;
        Interlocked.Exchange(ref _syncQueued, 0);
        Interlocked.Exchange(ref _pendingSyncFlags, 0);
    }

    private void OnGateUsersCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.GateUsers);

    private void OnApiKeysCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.ApiKeys);

    private void OnWebhooksCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.Webhooks);

    private void OnReportsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.Reports);

    private void OnRequestsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.Requests);

    private void OnExtraRecipientsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.ExtraRecipients);

    private void OnGateSsoProvidersCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.GateSso | SyncFlags.GateUsers);

    private void OnVmGateDataRefreshRequested(object? sender, EventArgs e) =>
        UiDispatcherHelper.RunOnUi(
            DispatcherQueue,
            () => GateDataRefreshRequested?.Invoke(this, EventArgs.Empty),
            "SystemSettingsControl.GateDataRefreshRequested");

    private void OnVmBrandingChanged(object? sender, GateBrandingChangedEventArgs e) =>
        UiDispatcherHelper.RunOnUi(
            DispatcherQueue,
            () =>
            {
                _shellVm.UpdateActiveGateBranding(
                    e.LogoUrl,
                    e.LogoDarkUrl,
                    e.BannerUrl,
                    e.BannerDarkUrl,
                    e.LogoMode,
                    e.LogoSlug);
                BrandingChanged?.Invoke(this, e);
            },
            "SystemSettingsControl.BrandingChanged");

    private void OnShellVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppShellViewModel.ActiveGate) or nameof(AppShellViewModel.Session))
        {
            _vm.ApplySessionContext(_shellVm.Session);
            ScheduleSync(SyncFlags.GateUsers | SyncFlags.PrefsGateConfig | SyncFlags.Branding | SyncFlags.GateSso | SyncFlags.CustomDomain | SyncFlags.GateEmail);
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var flags = e.PropertyName switch
        {
            nameof(SystemSettingsViewModel.IsLoading)
                or nameof(SystemSettingsViewModel.IsBusy)
                or nameof(SystemSettingsViewModel.ErrorMessage)
                or nameof(SystemSettingsViewModel.WarningMessage)
                or nameof(SystemSettingsViewModel.BannerMessage) => SyncFlags.Status,
            nameof(SystemSettingsViewModel.LogoUrl)
                or nameof(SystemSettingsViewModel.LogoUri)
                or nameof(SystemSettingsViewModel.LogoDarkUrl)
                or nameof(SystemSettingsViewModel.LogoDarkUri)
                or nameof(SystemSettingsViewModel.BannerUrl)
                or nameof(SystemSettingsViewModel.BannerUri)
                or nameof(SystemSettingsViewModel.BannerDarkUrl)
                or nameof(SystemSettingsViewModel.BannerDarkUri)
                or nameof(SystemSettingsViewModel.SeparateIconDarkVariant)
                or nameof(SystemSettingsViewModel.SeparateBannerDarkVariant)
                or nameof(SystemSettingsViewModel.HasIcon)
                or nameof(SystemSettingsViewModel.HasIconDark)
                or nameof(SystemSettingsViewModel.HasBanner)
                or nameof(SystemSettingsViewModel.HasBannerDark)
                or nameof(SystemSettingsViewModel.HasAnyBrandingAsset)
                or nameof(SystemSettingsViewModel.HasLogo)
                or nameof(SystemSettingsViewModel.LogoMode)
                or nameof(SystemSettingsViewModel.ReplaceGateName)
                or nameof(SystemSettingsViewModel.LogoSlug)
                or nameof(SystemSettingsViewModel.LogoBusy)
                or nameof(SystemSettingsViewModel.LogoStatusMessage)
                or nameof(SystemSettingsViewModel.LogoErrorMessage)
                or nameof(SystemSettingsViewModel.GateCustomDomain)
                or nameof(SystemSettingsViewModel.SessionHubOrigin)
                or nameof(SystemSettingsViewModel.SessionVerifiedGateCount)
                or nameof(SystemSettingsViewModel.DirectSignIn) => SyncFlags.Branding,
            nameof(SystemSettingsViewModel.IsAdmin) =>
                SyncFlags.GateSso | SyncFlags.Branding | SyncFlags.CustomDomain | SyncFlags.GateEmail | SyncFlags.Bridges,
            nameof(SystemSettingsViewModel.BridgeBusy)
                or nameof(SystemSettingsViewModel.BridgeErrorMessage)
                or nameof(SystemSettingsViewModel.BridgeStatusMessage)
                or nameof(SystemSettingsViewModel.GithubLatest)
                or nameof(SystemSettingsViewModel.IsConnTypeKnown)
                or nameof(SystemSettingsViewModel.ShowBridgeSection) => SyncFlags.Bridges,
            nameof(SystemSettingsViewModel.SsoCallbackBaseUrl)
                or nameof(SystemSettingsViewModel.SsoBusy)
                or nameof(SystemSettingsViewModel.SsoStatusMessage)
                or nameof(SystemSettingsViewModel.SsoErrorMessage)
                or nameof(SystemSettingsViewModel.LastSsoTestResult) => SyncFlags.GateSso,
            nameof(SystemSettingsViewModel.GateDomain) => SyncFlags.CustomDomain | SyncFlags.Branding,
            nameof(SystemSettingsViewModel.DomainInput)
                or nameof(SystemSettingsViewModel.CanSaveDomain)
                or nameof(SystemSettingsViewModel.DomainBusy)
                or nameof(SystemSettingsViewModel.DomainError)
                or nameof(SystemSettingsViewModel.DomainStatusMessage) => SyncFlags.CustomDomain,
            nameof(SystemSettingsViewModel.GateEmailSettings)
                or nameof(SystemSettingsViewModel.EmailMode)
                or nameof(SystemSettingsViewModel.EmailFromName)
                or nameof(SystemSettingsViewModel.EmailReplyTo)
                or nameof(SystemSettingsViewModel.EmailSmtpHost)
                or nameof(SystemSettingsViewModel.EmailSmtpPort)
                or nameof(SystemSettingsViewModel.EmailSmtpSecurity)
                or nameof(SystemSettingsViewModel.EmailSmtpUsername)
                or nameof(SystemSettingsViewModel.EmailSmtpPassword)
                or nameof(SystemSettingsViewModel.EmailFromAddress)
                or nameof(SystemSettingsViewModel.EmailHasSavedPassword)
                or nameof(SystemSettingsViewModel.EmailTestedAt)
                or nameof(SystemSettingsViewModel.EmailPlatformEnabled)
                or nameof(SystemSettingsViewModel.EmailPlatformFromAddress)
                or nameof(SystemSettingsViewModel.EmailBusy)
                or nameof(SystemSettingsViewModel.EmailTestBusy)
                or nameof(SystemSettingsViewModel.EmailStatusMessage)
                or nameof(SystemSettingsViewModel.EmailStatusIsError)
                or nameof(SystemSettingsViewModel.IsSmtpEmailMode)
                or nameof(SystemSettingsViewModel.HasUnsavedEmailChanges)
                or nameof(SystemSettingsViewModel.HasCustomEmailSettings)
                or nameof(SystemSettingsViewModel.EmailSmtpCredentialsChanged)
                or nameof(SystemSettingsViewModel.CanSaveGateEmail)
                or nameof(SystemSettingsViewModel.CanTestGateEmail)
                or nameof(SystemSettingsViewModel.CanResetGateEmail) => SyncFlags.GateEmail,
            nameof(SystemSettingsViewModel.GateLogin) => SyncFlags.GateLogin | SyncFlags.Bridges,
            nameof(SystemSettingsViewModel.Transports) => SyncFlags.ConnTypeOptions | SyncFlags.Bridges,
            nameof(SystemSettingsViewModel.Prefs) =>
                SyncFlags.PrefsGeneral | SyncFlags.PrefsPortal | SyncFlags.PrefsGateConfig | SyncFlags.Cameras,
            nameof(SystemSettingsViewModel.RepeatedDeniedEnabled)
                or nameof(SystemSettingsViewModel.RepeatedDeniedThreshold)
                or nameof(SystemSettingsViewModel.RepeatedDeniedWindowMinutes) => SyncFlags.PrefsGeneral,
            nameof(SystemSettingsViewModel.DirDigits) => SyncFlags.PrefsGateConfig,
            nameof(SystemSettingsViewModel.Cameras) => SyncFlags.Cameras,
            nameof(SystemSettingsViewModel.LastCameraTest) => SyncFlags.CameraTest,
            _ => SyncFlags.Status,
        };

        ScheduleSync(flags);
    }

    private void ScheduleSync(SyncFlags flags)
    {
        if (flags == SyncFlags.None)
        {
            return;
        }

        Interlocked.Or(ref _pendingSyncFlags, (int)flags);
        if (Interlocked.Exchange(ref _syncQueued, 1) == 0)
        {
            UiDispatcherHelper.EnqueueOnUi(DispatcherQueue, DrainPendingSync, "SystemSettingsControl.DrainPendingSync");
        }
    }

    private void DrainPendingSync()
    {
        Interlocked.Exchange(ref _syncQueued, 0);
        var raw = Interlocked.Exchange(ref _pendingSyncFlags, 0);
        if (raw == 0)
        {
            return;
        }

        ApplySync((SyncFlags)raw, forceRebuild: false);
    }

    private void SyncFromVm(bool syncFormFields) =>
        ApplySync(syncFormFields ? SyncFlags.All : SyncFlags.Status, forceRebuild: syncFormFields);

    private void ApplySync(SyncFlags flags, bool forceRebuild)
    {
        if (!IsLoaded)
        {
            _deferredSyncFlags |= flags;
            return;
        }

        if ((flags & SyncFlags.Status) != 0)
        {
            IsBusy = _vm.IsLoading || _vm.IsBusy;
            ErrorText = _vm.ErrorMessage ?? string.Empty;
            WarningText = _vm.WarningMessage ?? string.Empty;
            BannerText = _vm.BannerMessage ?? string.Empty;
        }

        if ((flags & SyncFlags.GateLogin) != 0 && _vm.GateLogin is { } login)
        {
            DksUser = login.DksUser ?? string.Empty;
            DksLoginDescription = !_vm.IsConnTypeKnown
                ? SystemSettingsViewModel.UnknownConnTypeNote
                : ConnTypeHelper.IsClient(login.ConnType)
                ? $"{ConnTypeHelper.GetLabel(login.ConnType)}: synced via desktop browser Web Serial. No DKS Cloud login is stored."
                : ConnTypeHelper.IsDirect(login.ConnType)
                    ? $"{ConnTypeHelper.GetLabel(login.ConnType)}: direct link from the server. No DKS Cloud login is stored."
                    : login.DksPasswordSet
                        ? "DKS Cloud password is stored on the server."
                        : "No DKS Cloud password is currently stored.";
            DksPasswordPlaceholder = login.DksPasswordSet
                ? "Password set (leave blank to keep)"
                : "Enter DKS password";
            GateDksPhone = login.DksPhone ?? string.Empty;
            GateNetHost = login.NetHost ?? string.Empty;
            GateNetPort = login.NetPort ?? Series1812Helper.DefaultNetPort(_vm.SystemFamily);
            GateSerialDevice = login.SerialDevice ?? string.Empty;
            SelectGateSerialBaud(login.SerialBaud ?? ConnTypeHelper.DefaultSerialBaud);
            RebuildGateConnTypeItems(login.ConnType);
            LiveRelaysSupported = _vm.LiveRelaysSupported;
            OnPropertyChanged(nameof(LiveRelaysUnavailableNote));
            OnPropertyChanged(nameof(IsSeries1812));
            OnPropertyChanged(nameof(SupportsHiddenDirectory));
            OnPropertyChanged(nameof(SystemFamilyDisplayLabel));
            OnPropertyChanged(nameof(BoardSummaryText));
            OnPropertyChanged(nameof(BoardFirmwareNoticeText));
            OnPropertyChanged(nameof(HasBoardFirmwareNotice));
            OnPropertyChanged(nameof(ShowSystemFamilyCard));
            OnPropertyChanged(nameof(IsGateConfigSection));
            if (IsSeries1812 && string.Equals(_activeSection, "gateconfig", StringComparison.Ordinal) && SysTabGeneral is not null)
            {
                SystemSettingsSelectorBar.SelectedItem = SysTabGeneral;
            }
        }

        if ((flags & (SyncFlags.GateLogin | SyncFlags.ConnTypeOptions | SyncFlags.Bridges)) != 0)
        {
            ApplyBridgeSync();
        }

        if ((flags & SyncFlags.ConnTypeOptions) != 0)
        {
            RebuildGateConnTypeItems(_selectedGateConnType);
            NetPortHintText = _vm.AllowedPortsHint;
        }

        if ((flags & SyncFlags.Branding) != 0)
        {
            OnPropertyChanged(nameof(IsAdmin));
            OnPropertyChanged(nameof(GateDisplayName));
            OnPropertyChanged(nameof(CanEditBranding));
            OnPropertyChanged(nameof(CanRemoveLogo));

            LogoBusy = _vm.LogoBusy;
            LogoStatusText = _vm.LogoStatusMessage ?? string.Empty;
            LogoErrorText = _vm.LogoErrorMessage ?? string.Empty;

            SyncThumbImage(_vm.LogoUri, ref _iconUri, ref _iconThumbFailed, source => IconThumbSource = source, nameof(ShowIconThumb));
            SyncThumbImage(_vm.LogoDarkUri, ref _iconDarkUri, ref _iconDarkThumbFailed, source => IconDarkThumbSource = source, nameof(ShowIconDarkThumb));
            SyncThumbImage(_vm.BannerUri, ref _bannerUri, ref _bannerThumbFailed, source => BannerThumbSource = source, nameof(ShowBannerThumb));
            SyncThumbImage(_vm.BannerDarkUri, ref _bannerDarkUri, ref _bannerDarkThumbFailed, source => BannerDarkThumbSource = source, nameof(ShowBannerDarkThumb));

            HasIcon = _vm.HasIcon;
            HasIconDark = _vm.HasIconDark;
            HasBrandBanner = _vm.HasBanner;
            HasBannerDark = _vm.HasBannerDark;

            _isSyncingForms = true;
            try
            {
                SeparateIconDarkVariant = _vm.SeparateIconDarkVariant;
                SeparateBannerDarkVariant = _vm.SeparateBannerDarkVariant;
                ReplaceGateName = _vm.ReplaceGateName;
                LogoSlug = _vm.LogoSlug;
            }
            finally
            {
                _isSyncingForms = false;
            }

            RefreshBrandingPreviewImages();
            NotifyPreviewTitleVisibility();
            SyncDirectSignInLinks();
        }

        if ((flags & SyncFlags.PrefsGeneral) != 0)
        {
            _isSyncingForms = true;
            try
            {
                RepeatedDeniedEnabled = _vm.RepeatedDeniedEnabled;
                RepeatedDeniedThreshold = _vm.RepeatedDeniedThreshold;
                RepeatedDeniedWindowMinutes = _vm.RepeatedDeniedWindowMinutes;

                var deviceSig = BuildDeviceAssociationSignature(_vm.Prefs?.DeviceAssociation);
                if (forceRebuild || !string.Equals(_lastDeviceAssociationSignature, deviceSig, StringComparison.Ordinal))
                {
                    _deviceAssociationDrafts.Clear();
                    if (_vm.Prefs?.DeviceAssociation is { Count: > 0 } configuredRanges)
                    {
                        foreach (var range in configuredRanges.Take(SystemSettingsViewModel.MaxDeviceAssociations))
                        {
                            _deviceAssociationDrafts.Add(new DeviceRangeDto
                            {
                                Name = range.Name ?? string.Empty,
                                From = range.From ?? string.Empty,
                                To = range.To ?? string.Empty,
                            });
                        }
                    }

                    _lastDeviceAssociationSignature = deviceSig;
                    RebuildDeviceAssociationRows();
                }
            }
            finally
            {
                _isSyncingForms = false;
            }
        }

        if ((flags & SyncFlags.ExtraRecipients) != 0)
        {
            var extraItems = _vm.Snapshot(_vm.ExtraRecipients)
                .Select((r, idx) => new AlertExtraRecipientDisplayItem(idx, r))
                .ToList();
            UiDispatcherHelper.SyncCollection(ExtraRecipientItems, extraItems);
            ExtraRecipientsCountText = string.Format(
                CultureInfo.CurrentCulture,
                "{0} / {1}",
                extraItems.Count,
                SystemSettingsViewModel.MaxExtraAlertRecipients);
            OnPropertyChanged(nameof(CanAddExtraRecipient));
        }

        if ((flags & SyncFlags.GateUsers) != 0)
        {
            var isAdmin = IsAdmin;
            var currentUser = CurrentUsername;
            var providerNames = BuildSsoProviderNameLookup();
            var userItems = _vm.Snapshot(_vm.GateUsers)
                .Select(u => new GateUserDisplayItem(
                    u,
                    isAdmin && !string.Equals(u.Username, currentUser, StringComparison.OrdinalIgnoreCase),
                    providerNames))
                .ToList();
            UiDispatcherHelper.SyncCollection(GateUserItems, userItems);
        }

        if ((flags & SyncFlags.GateSso) != 0)
        {
            OnPropertyChanged(nameof(IsAdmin));
            OnPropertyChanged(nameof(CanEditSso));
            SsoBusy = _vm.SsoBusy;
            SsoStatusText = _vm.SsoStatusMessage ?? string.Empty;
            SsoErrorText = _vm.SsoErrorMessage ?? string.Empty;
            LastSsoTestSummary = FormatSsoTestSummary(_vm.LastSsoTestResult);

            var gateSsoItems = _vm.Snapshot(_vm.GateSsoProviders)
                .Select(static p => new GateSsoProviderDisplayItem(p))
                .ToList();
            UiDispatcherHelper.SyncCollection(GateSsoProviderItems, gateSsoItems);
        }

        if ((flags & SyncFlags.CustomDomain) != 0)
        {
            DomainBusy = _vm.DomainBusy;
            DomainStatusText = _vm.DomainStatusMessage ?? string.Empty;
            DomainErrorText = _vm.DomainError ?? string.Empty;

            var domainInfo = _vm.GateDomain;
            var record = domainInfo?.Domain;
            var expected = domainInfo?.Expected;

            var serverDomain = record?.Domain ?? string.Empty;
            if (forceRebuild || !string.Equals(_lastSyncedDomainName, serverDomain, StringComparison.Ordinal))
            {
                _isSyncingForms = true;
                try
                {
                    _vm.DomainInput = serverDomain;
                    DomainInput = serverDomain;
                    _lastSyncedDomainName = serverDomain;
                }
                finally
                {
                    _isSyncingForms = false;
                }
            }

            DomainCnameTarget = expected?.CnameTarget ?? string.Empty;
            DomainTxtName = expected?.TxtName ?? string.Empty;
            DomainTxtValue = expected?.TxtValue ?? string.Empty;

            var aTargets = (expected?.ATargets ?? [])
                .Where(static ip => !string.IsNullOrWhiteSpace(ip))
                .Select(static ip => new CopyableTextItem(ip.Trim()))
                .ToList();
            UiDispatcherHelper.SyncCollection(DomainATargetItems, aTargets);

            var recordError = record?.LastError ?? string.Empty;
            DomainLastCheckErrorText = !string.IsNullOrWhiteSpace(recordError)
                && !string.Equals(recordError.Trim(), DomainErrorText.Trim(), StringComparison.OrdinalIgnoreCase)
                ? $"Last DNS check error: {recordError.Trim()}"
                : string.Empty;

            DomainMetaLine = FormatDomainMetaLine(record);
            if (domainInfo is not null)
            {
                _shellVm.UpdateActiveGateCustomDomain(_vm.EffectiveVerifiedCustomDomain);
            }

            SyncDirectSignInLinks();

            OnPropertyChanged(nameof(IsAdmin));
            OnPropertyChanged(nameof(IsCustomDomainsEnabled));
            OnPropertyChanged(nameof(ShowCustomDomainsDisabledNotice));
            OnPropertyChanged(nameof(ShowDomainTxtDisabledWarning));
            OnPropertyChanged(nameof(HasConfiguredDomain));
            OnPropertyChanged(nameof(IsDomainVerified));
            OnPropertyChanged(nameof(IsDomainPending));
            OnPropertyChanged(nameof(IsDomainNotConfigured));
            OnPropertyChanged(nameof(ShowDomainTxtRecord));
            OnPropertyChanged(nameof(ShowDomainDnsSetup));
            OnPropertyChanged(nameof(CanEditDomain));
            OnPropertyChanged(nameof(CanSaveDomain));
            OnPropertyChanged(nameof(CanVerifyDomain));
            OnPropertyChanged(nameof(CanRemoveDomain));
        }

        if ((flags & SyncFlags.GateEmail) != 0)
        {
            EmailBusy = _vm.EmailBusy;
            EmailTestBusy = _vm.EmailTestBusy;
            EmailStatusIsError = _vm.EmailStatusIsError;
            EmailStatusText = _vm.EmailStatusMessage ?? string.Empty;

            var serverSettings = _vm.GateEmailSettings;
            if (forceRebuild || !ReferenceEquals(_lastSyncedGateEmailSettings, serverSettings))
            {
                _isSyncingForms = true;
                try
                {
                    EmailFromName = _vm.EmailFromName;
                    EmailReplyTo = _vm.EmailReplyTo;
                    EmailSmtpHost = _vm.EmailSmtpHost;
                    EmailFromAddress = _vm.EmailFromAddress;
                    EmailSmtpUsername = _vm.EmailSmtpUsername;

                    if (EmailModeComboBox is not null)
                    {
                        SelectComboByTag(EmailModeComboBox, _vm.EmailMode, 0);
                    }

                    if (EmailSmtpPortComboBox is not null)
                    {
                        SelectComboByTag(
                            EmailSmtpPortComboBox,
                            _vm.EmailSmtpPort.ToString(CultureInfo.InvariantCulture),
                            0);
                    }

                    if (EmailSmtpSecurityComboBox is not null)
                    {
                        SelectComboByTag(EmailSmtpSecurityComboBox, _vm.EmailSmtpSecurity, 0);
                    }

                    if (EmailSmtpPasswordBox is not null && string.IsNullOrEmpty(_vm.EmailSmtpPassword))
                    {
                        EmailSmtpPasswordBox.Password = string.Empty;
                    }

                    _lastSyncedGateEmailSettings = serverSettings;
                }
                finally
                {
                    _isSyncingForms = false;
                }
            }

            EmailMetaLine = FormatGateEmailMetaLine(serverSettings, _vm.EmailTestedAt);
            OnPropertyChanged(nameof(IsAdmin));
            NotifyGateEmailComputedProperties();
        }

        // Section 1: Security & Resident Portal (x:Load deferred)
        var portalFlags = flags & SyncFlags.PortalSection;
        if (portalFlags != 0)
        {
            if (!IsPortalSectionLoaded)
            {
                _deferredSyncFlags |= portalFlags;
            }
            else
            {
                if ((portalFlags & SyncFlags.PrefsPortal) != 0)
                {
                    SyncPortalFormFromVm(forceRebuild);
                }

                if ((portalFlags & SyncFlags.Reports) != 0)
                {
                    var openReports = _vm.Snapshot(_vm.SuspiciousReports)
                        .Where(r => XamlHelpers.IsPendingStatus(r.Status))
                        .ToList();
                    UiDispatcherHelper.SyncCollection(PendingReports, openReports);
                    PendingReportsCountText = openReports.Count.ToString(CultureInfo.CurrentCulture);
                }

                if ((portalFlags & SyncFlags.Requests) != 0)
                {
                    var openRequests = _vm.Snapshot(_vm.ResidentRequests)
                        .Where(r => XamlHelpers.IsPendingStatus(r.Status))
                        .ToList();
                    UiDispatcherHelper.SyncCollection(PendingRequests, openRequests);
                    PendingRequestsCountText = openRequests.Count.ToString(CultureInfo.CurrentCulture);
                }
            }
        }

        // Section 2: Gate Configuration (x:Load deferred)
        if ((flags & SyncFlags.PrefsGateConfig) != 0)
        {
            if (!IsGateConfigSectionLoaded)
            {
                _deferredSyncFlags |= SyncFlags.PrefsGateConfig;
            }
            else
            {
                _isSyncingForms = true;
                try
                {
                    SyncGateConfigFormFromVm();
                }
                finally
                {
                    _isSyncingForms = false;
                }
            }
        }

        // Section 3: Cameras (x:Load deferred)
        var cameraFlags = flags & SyncFlags.CamerasSection;
        if (cameraFlags != 0)
        {
            OnPropertyChanged(nameof(CanTestOrDeleteCameras));
            if (!IsCamerasSectionLoaded)
            {
                _deferredSyncFlags |= cameraFlags;
            }
            else
            {
                if ((cameraFlags & SyncFlags.Cameras) != 0)
                {
                    _isSyncingForms = true;
                    try
                    {
                        SyncCameraFormFromVm(forceRebuild);
                    }
                    finally
                    {
                        _isSyncingForms = false;
                    }
                }

                if ((cameraFlags & SyncFlags.CameraTest) != 0)
                {
                    var camResults = _vm.LastCameraTest?.Results ?? _vm.LastCameraTest?.Channels ?? [];
                    UiDispatcherHelper.SyncCollection(CameraTestResults, camResults);
                }

                OnPropertyChanged(nameof(CanAddCameraChannel));
            }
        }

        // Section 4: API Keys & Webhooks (x:Load deferred)
        var integrationsFlags = flags & SyncFlags.IntegrationsSection;
        if (integrationsFlags != 0)
        {
            if (!IsIntegrationsSectionLoaded)
            {
                _deferredSyncFlags |= integrationsFlags;
            }
            else
            {
                if ((integrationsFlags & SyncFlags.ApiKeys) != 0)
                {
                    UiDispatcherHelper.SyncCollection(ApiKeyItems, _vm.Snapshot(_vm.ApiKeys));
                }

                if ((integrationsFlags & SyncFlags.Webhooks) != 0)
                {
                    UiDispatcherHelper.SyncCollection(WebhookItems, _vm.Snapshot(_vm.Webhooks));
                }
            }
        }
    }

    private void SyncPortalFormFromVm(bool forceRebuild)
    {
        _isSyncingForms = true;
        try
        {
            if (RequireStrongAdminToggle is not null)
            {
                RequireStrongAdminToggle.IsOn = _vm.Prefs?.RequireStrongAdmin == true;
            }

            if (_vm.Prefs?.ResidentPortal is { } portal)
            {
                PortalEnabled = portal.Enabled;
                PortalBuzzEnabled = portal.BuzzEnabled;
                PortalRequirePasskeyForBuzz = portal.RequirePasskeyForBuzz;
                PortalShowSnapshots = portal.ShowSnapshots;
                PortalAllowRequests = portal.AllowRequests;
                PortalAllowSocialLogin = portal.AllowSocialLogin;
                PortalAutoSendReroll = portal.AutoSendReroll;
                PortalAutoSendVisibility = portal.AutoSendVisibility;
                PortalMaxRerollsPerDay = portal.MaxRerollsPerDay;

                _selectedPortalBuzzRelays.Clear();
                if (portal.BuzzRelays is not null)
                {
                    foreach (var relay in portal.BuzzRelays)
                    {
                        _selectedPortalBuzzRelays.Add(relay);
                    }
                }
            }

            var buzzSig = BuildPortalBuzzRelaysSignature();
            if (forceRebuild || !string.Equals(_lastPortalBuzzRelaysSignature, buzzSig, StringComparison.Ordinal))
            {
                _lastPortalBuzzRelaysSignature = buzzSig;
                RebuildPortalBuzzRelayCheckBoxes();
            }
        }
        finally
        {
            _isSyncingForms = false;
        }
    }

    private void SyncGateConfigFormFromVm()
    {
        if (GateConfigSiteNameBox is null
            || GateConfigMemoryCombo is null
            || GateConfigAreaCodesCombo is null
            || GateConfigModelCombo is null
            || GateConfigApbCombo is null
            || GateConfigInterfaceCombo is null
            || TrackerEnabledToggle is null
            || ShowFloorsToggle is null
            || ShowElevatorsToggle is null
            || DirDigitsComboBox is null)
        {
            return;
        }

        var defaults = _shellVm.Session?.Defaults;
        var cfg = _vm.Prefs?.GateConfig;

        GateConfigSiteNameBox.Text = !string.IsNullOrWhiteSpace(cfg?.SiteName)
            ? cfg!.SiteName
            : defaults?.SiteName ?? string.Empty;
        SelectComboByTag(GateConfigMemoryCombo, !string.IsNullOrWhiteSpace(cfg?.MemorySize) ? cfg!.MemorySize : defaults?.MemorySize ?? "1000", 0);
        SelectComboByTag(GateConfigAreaCodesCombo, !string.IsNullOrWhiteSpace(cfg?.AreaCodes) ? cfg!.AreaCodes : defaults?.AreaCodes ?? "10 Area Codes", 0);
        SelectComboByTag(GateConfigModelCombo, !string.IsNullOrWhiteSpace(cfg?.ModelNumber) ? cfg!.ModelNumber : defaults?.ModelNumber ?? "1833/1835/1837/1838", 0);
        SelectComboByTag(GateConfigApbCombo, !string.IsNullOrWhiteSpace(cfg?.AntiPassBack) ? cfg!.AntiPassBack : defaults?.AntiPassBack ?? "N", 0);
        SelectComboByTag(GateConfigInterfaceCombo, !string.IsNullOrWhiteSpace(cfg?.Interface1816) ? cfg!.Interface1816 : defaults?.Interface1816 ?? "N", 0);

        TrackerEnabledToggle.IsOn = _vm.Prefs?.Tracker?.Enabled == true;
        ShowFloorsToggle.IsOn = _vm.Prefs?.Features?.Floors ?? true;
        ShowElevatorsToggle.IsOn = _vm.Prefs?.Features?.Elevators ?? true;

        SelectComboByTag(DirDigitsComboBox, _vm.DirDigits.ToString(CultureInfo.InvariantCulture), 2);
    }

    private void SyncCameraFormFromVm(bool forceRebuild)
    {
        if (CamSerialBox is null
            || CamUsernameBox is null
            || CamPasswordBox is null
            || CamClockOffsetBox is null
            || CamModeCombo is null
            || CamEventsCombo is null
            || CamFramesCombo is null
            || CamFramesAfterCombo is null
            || CamClipTriesCombo is null
            || CamKeepDaysCombo is null
            || CamBackfillHoursBox is null
            || CamEnabledToggle is null)
        {
            return;
        }

        var cam = _vm.Cameras;
        CamSerialBox.Text = cam?.Serial ?? string.Empty;
        CamUsernameBox.Text = cam?.Username ?? string.Empty;
        CamPasswordBox.PlaceholderText = cam is not null ? "Saved (leave blank to keep)" : "Enter recorder password";
        CamClockOffsetBox.Value = cam?.ClockOffset ?? 0;

        var mode = string.IsNullOrWhiteSpace(cam?.Mode) ? "snapshots" : cam!.Mode;
        SelectComboByTag(CamModeCombo, mode, 0);
        SelectComboByTag(CamEventsCombo, string.IsNullOrWhiteSpace(cam?.Events) ? "access" : cam!.Events, 0);
        SelectComboByTag(CamFramesCombo, (cam?.Frames ?? 3).ToString(CultureInfo.InvariantCulture), 2);
        SelectComboByTag(CamFramesAfterCombo, (cam?.FramesAfter ?? 0).ToString(CultureInfo.InvariantCulture), 0);
        SelectComboByTag(CamClipTriesCombo, (cam?.ClipTries ?? 2).ToString(CultureInfo.InvariantCulture), 1);
        SelectComboByTag(CamKeepDaysCombo, (cam?.KeepDays ?? 0).ToString(CultureInfo.InvariantCulture), 4);
        CamBackfillHoursBox.Value = cam?.BackfillHours ?? 24;
        CamEnabledToggle.IsOn = cam?.Enabled ?? true;

        UpdateCameraModeEnabledStates(string.Equals(mode, "video", StringComparison.OrdinalIgnoreCase));

        var camChannelsSig = BuildCameraChannelsSignature(cam?.Channels);
        if (forceRebuild || !string.Equals(_lastCameraChannelsSignature, camChannelsSig, StringComparison.Ordinal))
        {
            _cameraChannelDrafts.Clear();
            if (cam?.Channels is { Count: > 0 } channels)
            {
                foreach (var ch in channels.Take(8))
                {
                    _cameraChannelDrafts.Add(new CameraChannelDto
                    {
                        Channel = ch.Channel,
                        Name = ch.Name ?? string.Empty,
                        Relays = ch.Relays is not null ? [.. ch.Relays] : [],
                    });
                }
            }

            _lastCameraChannelsSignature = camChannelsSig;
            RebuildCameraChannelRows();
        }
    }

    private void UpdateCameraModeEnabledStates(bool isVideo)
    {
        if (CamFramesCombo is not null)
        {
            CamFramesCombo.IsEnabled = !isVideo;
        }

        if (CamFramesAfterCombo is not null)
        {
            CamFramesAfterCombo.IsEnabled = !isVideo;
        }

        if (CamClipTriesCombo is not null)
        {
            CamClipTriesCombo.IsEnabled = isVideo;
        }
    }

    private static string BuildDeviceAssociationSignature(IReadOnlyList<DeviceRangeDto>? ranges)
    {
        if (ranges is null || ranges.Count == 0)
        {
            return "empty";
        }

        return string.Join(
            '|',
            ranges.Take(SystemSettingsViewModel.MaxDeviceAssociations)
                .Select(static r => $"{r.Name ?? string.Empty}\x1f{r.From ?? string.Empty}\x1f{r.To ?? string.Empty}"));
    }

    private string BuildPortalBuzzRelaysSignature()
    {
        var maxRelays = _vm.MaxRelays;
        var openable = RelayHelper.GetOpenableRelays(_vm.OpenableRelays, _vm.Prefs?.Tracker, _vm.SystemFamily)
            .Where(r => r < maxRelays)
            .ToList();
        var labels = _vm.Prefs?.RelayLabels;
        var relaysPart = string.Join(
            '|',
            openable.Select(r => $"{r}={RelayHelper.GetRelayLabel(r, labels)}:{(_selectedPortalBuzzRelays.Contains(r) ? 1 : 0)}"));
        return relaysPart;
    }

    private string BuildCameraChannelsSignature(IReadOnlyList<CameraChannelDto>? channels)
    {
        var openable = RelayHelper.GetOpenableRelays(_vm.OpenableRelays, _vm.Prefs?.Tracker, _vm.SystemFamily);
        var labels = _vm.Prefs?.RelayLabels;
        var relayMeta = string.Join(',', openable.Select(r => $"{r}={RelayHelper.GetRelayLabel(r, labels)}"));
        var chPart = channels is null || channels.Count == 0
            ? "empty"
            : string.Join(
                '|',
                channels.Take(8).Select(static c =>
                    $"{c.Channel}\x1f{c.Name ?? string.Empty}\x1f{string.Join(',', c.Relays ?? [])}"));
        return $"{relayMeta}||{chPart}";
    }

    private void RebuildCameraChannelRows()
    {
        if (CameraChannelsPanel is null)
        {
            return;
        }

        CameraChannelsPanel.Children.Clear();

        if (_cameraChannelDrafts.Count == 0)
        {
            var emptyText = new TextBlock
            {
                Text = "No camera channels configured. Click \"Add Channel\" to add channels 1–8.",
                TextWrapping = TextWrapping.Wrap,
            };
            ApplyCaptionSubtleStyle(emptyText);
            CameraChannelsPanel.Children.Add(emptyText);
            OnPropertyChanged(nameof(CanAddCameraChannel));
            return;
        }

        var openableRelays = RelayHelper.GetOpenableRelays(_vm.OpenableRelays, _vm.Prefs?.Tracker, _vm.SystemFamily);
        var relayLabels = _vm.Prefs?.RelayLabels;

        for (var i = 0; i < _cameraChannelDrafts.Count; i++)
        {
            var idx = i;
            var draft = _cameraChannelDrafts[idx];

            var rowStack = new StackPanel { Spacing = 8 };

            var topGrid = new Grid { ColumnSpacing = 8 };
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(108) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var chBox = new NumberBox
            {
                Header = "Channel #",
                Minimum = 1,
                Maximum = 8,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                Value = Math.Clamp(draft.Channel, 1, 8),
            };
            AutomationProperties.SetAutomationId(chBox, $"SysCamChannelNum_{idx}");
            chBox.ValueChanged += (_, args) =>
            {
                if (!double.IsNaN(args.NewValue))
                {
                    draft.Channel = Math.Clamp((int)Math.Round(args.NewValue), 1, 8);
                }
            };

            var nameBox = new TextBox
            {
                Header = "Channel Name",
                PlaceholderText = $"Channel {draft.Channel}",
                MaxLength = 40,
                Text = draft.Name ?? string.Empty,
            };
            AutomationProperties.SetAutomationId(nameBox, $"SysCamChannelName_{idx}");
            nameBox.TextChanged += (_, _) => draft.Name = nameBox.Text ?? string.Empty;

            var removeBtn = new Button
            {
                Content = "Remove",
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            AutomationProperties.SetAutomationId(removeBtn, $"SysCamChannelRemove_{idx}");
            removeBtn.Click += (_, _) =>
            {
                if (idx >= 0 && idx < _cameraChannelDrafts.Count)
                {
                    _cameraChannelDrafts.RemoveAt(idx);
                    RebuildCameraChannelRows();
                }
            };

            Grid.SetColumn(chBox, 0);
            Grid.SetColumn(nameBox, 1);
            Grid.SetColumn(removeBtn, 2);
            topGrid.Children.Add(chBox);
            topGrid.Children.Add(nameBox);
            topGrid.Children.Add(removeBtn);
            rowStack.Children.Add(topGrid);

            if (openableRelays.Count > 0)
            {
                var relayHint = new TextBlock
                {
                    Text = "Relay filter (leave all unchecked to capture on all relays):",
                    TextWrapping = TextWrapping.Wrap,
                };
                ApplyCaptionSubtleStyle(relayHint);
                rowStack.Children.Add(relayHint);

                var relayGrid = new Grid { ColumnSpacing = 12, RowSpacing = 4 };
                relayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                relayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                relayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var rowsCount = (openableRelays.Count + 2) / 3;
                for (var r = 0; r < rowsCount; r++)
                {
                    relayGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                }

                for (var rIdx = 0; rIdx < openableRelays.Count; rIdx++)
                {
                    var relayNum = openableRelays[rIdx];
                    var cb = new CheckBox
                    {
                        Content = $"{RelayHelper.GetRelayLabel(relayNum, relayLabels)} (R{relayNum})",
                        IsChecked = draft.Relays.Contains(relayNum),
                    };
                    AutomationProperties.SetAutomationId(cb, $"SysCamCh{idx}_Relay{relayNum}");
                    cb.Checked += (_, _) =>
                    {
                        if (!draft.Relays.Contains(relayNum))
                        {
                            draft.Relays.Add(relayNum);
                            draft.Relays.Sort();
                        }
                    };
                    cb.Unchecked += (_, _) => draft.Relays.Remove(relayNum);
                    Grid.SetRow(cb, rIdx / 3);
                    Grid.SetColumn(cb, rIdx % 3);
                    relayGrid.Children.Add(cb);
                }

                rowStack.Children.Add(relayGrid);
            }

            var border = new Border
            {
                Padding = new Thickness(12, 10, 12, 10),
                Child = rowStack,
            };
            if (Application.Current.Resources.TryGetValue("ControlFillColorSecondaryBrush", out var bgObj)
                && bgObj is Microsoft.UI.Xaml.Media.Brush bgBrush)
            {
                border.Background = bgBrush;
            }

            if (Application.Current.Resources.TryGetValue("ControlCornerRadius", out var crObj)
                && crObj is CornerRadius cr)
            {
                border.CornerRadius = cr;
            }

            CameraChannelsPanel.Children.Add(border);
        }

        OnPropertyChanged(nameof(CanAddCameraChannel));
    }

    private static void SelectComboByTag(ComboBox combo, string tagValue, int fallbackIndex)
    {
        for (var i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem { Tag: string tag }
                && string.Equals(tag, tagValue, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = i;
                return;
            }
        }

        if (fallbackIndex >= 0 && fallbackIndex < combo.Items.Count)
        {
            combo.SelectedIndex = fallbackIndex;
        }
    }

    private static string GetSelectedComboTag(ComboBox combo, string fallback) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? fallback;

    private void RebuildDeviceAssociationRows()
    {
        if (DeviceAssociationRowsPanel is null)
        {
            return;
        }

        DeviceAssociationRowsPanel.Children.Clear();

        if (_deviceAssociationDrafts.Count == 0)
        {
            var emptyText = new TextBlock
            {
                Text = "No custom device associations configured. Click \"Add device association\" to define card/remote ranges.",
                TextWrapping = TextWrapping.Wrap,
            };
            if (Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var styleObj) && styleObj is Style style)
            {
                emptyText.Style = style;
            }

            if (Application.Current.Resources.TryGetValue("SubtleTextBrush", out var brushObj) && brushObj is Microsoft.UI.Xaml.Media.Brush brush)
            {
                emptyText.Foreground = brush;
            }

            DeviceAssociationRowsPanel.Children.Add(emptyText);
            OnPropertyChanged(nameof(CanAddDeviceAssociation));
            return;
        }

        for (var i = 0; i < _deviceAssociationDrafts.Count; i++)
        {
            var idx = i;
            var draft = _deviceAssociationDrafts[idx];

            var rowGrid = new Grid { ColumnSpacing = 8 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameBox = new TextBox
            {
                Header = idx == 0 ? "Device Name" : null,
                PlaceholderText = "e.g. Clickers",
                Text = draft.Name,
            };
            AutomationProperties.SetAutomationId(nameBox, $"SysDeviceAssocName_{idx}");
            nameBox.TextChanged += (_, _) => draft.Name = nameBox.Text ?? string.Empty;

            var fromBox = new TextBox
            {
                Header = idx == 0 ? "From" : null,
                PlaceholderText = "00000",
                Text = draft.From,
            };
            AutomationProperties.SetAutomationId(fromBox, $"SysDeviceAssocFrom_{idx}");
            fromBox.TextChanged += (_, _) => draft.From = fromBox.Text ?? string.Empty;

            var toBox = new TextBox
            {
                Header = idx == 0 ? "To" : null,
                PlaceholderText = "65535",
                Text = draft.To,
            };
            AutomationProperties.SetAutomationId(toBox, $"SysDeviceAssocTo_{idx}");
            toBox.TextChanged += (_, _) => draft.To = toBox.Text ?? string.Empty;

            var removeBtn = new Button
            {
                Content = "Remove",
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            AutomationProperties.SetAutomationId(removeBtn, $"SysDeviceAssocRemove_{idx}");
            removeBtn.Click += (_, _) =>
            {
                if (idx >= 0 && idx < _deviceAssociationDrafts.Count)
                {
                    _deviceAssociationDrafts.RemoveAt(idx);
                    RebuildDeviceAssociationRows();
                }
            };

            Grid.SetColumn(nameBox, 0);
            Grid.SetColumn(fromBox, 1);
            Grid.SetColumn(toBox, 2);
            Grid.SetColumn(removeBtn, 3);

            rowGrid.Children.Add(nameBox);
            rowGrid.Children.Add(fromBox);
            rowGrid.Children.Add(toBox);
            rowGrid.Children.Add(removeBtn);

            DeviceAssociationRowsPanel.Children.Add(rowGrid);
        }

        OnPropertyChanged(nameof(CanAddDeviceAssociation));
    }

    private void OnAddDeviceAssociationClick(object sender, RoutedEventArgs e)
    {
        if (_deviceAssociationDrafts.Count >= SystemSettingsViewModel.MaxDeviceAssociations)
        {
            return;
        }

        _deviceAssociationDrafts.Add(new DeviceRangeDto());
        RebuildDeviceAssociationRows();
    }

    private async void OnSaveDeviceAssociationClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.SaveDeviceAssociationAsync(_deviceAssociationDrafts);
            ApplySync(SyncFlags.Status | SyncFlags.PrefsGeneral, forceRebuild: true);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnSaveDeviceAssociationClick");
    }

    private async void OnAddExtraRecipientClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await ShowExtraRecipientDialogAsync(existing: null, editIndex: null);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnAddExtraRecipientClick");
    }

    private async void OnEditExtraRecipientClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AlertExtraRecipientDisplayItem item })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            await ShowExtraRecipientDialogAsync(item.Recipient, item.Index);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnEditExtraRecipientClick");
    }

    private async void OnRemoveExtraRecipientClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AlertExtraRecipientDisplayItem item })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            if (!await ConfirmActionAsync(
                "Remove Extra Recipient",
                $"Remove \"{item.DisplayTitle}\" from extra alert email recipients? Click \"Save Alert Settings\" afterward to apply.",
                "Remove"))
            {
                return;
            }

            _vm.RemoveExtraRecipient(item.Index);
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnRemoveExtraRecipientClick");
    }

    private async Task ShowExtraRecipientDialogAsync(AlertExtraRecipient? existing, int? editIndex)
    {
        var emailBox = new TextBox
        {
            Header = "Email Address",
            PlaceholderText = "manager@example.com",
            Text = existing?.Email ?? string.Empty,
        };
        AutomationProperties.SetAutomationId(emailBox, "SysExtraRecipientEmailBox");

        var labelBox = new TextBox
        {
            Header = "Label (optional)",
            PlaceholderText = "e.g. Property Manager",
            MaxLength = 60,
            Text = existing?.Label ?? string.Empty,
        };
        AutomationProperties.SetAutomationId(labelBox, "SysExtraRecipientLabelBox");

        var initialCategories = existing is not null
            ? new HashSet<string>(existing.Categories, StringComparer.Ordinal)
            : new HashSet<string>(AlertCategories.OperationalKeys, StringComparer.Ordinal);

        var categoryBoxes = new List<(string Key, CheckBox Box)>(AlertCategories.All.Count);
        var categoriesPanel = new StackPanel { Spacing = 4 };
        foreach (var cat in AlertCategories.All)
        {
            var cb = new CheckBox
            {
                Content = cat.Label,
                IsChecked = initialCategories.Contains(cat.Key),
            };
            AutomationProperties.SetAutomationId(cb, $"SysExtraRecipientCat_{cat.Key}");
            categoryBoxes.Add((cat.Key, cb));
            categoriesPanel.Children.Add(cb);
        }

        var categoriesHeader = new TextBlock { Text = "Alert Categories" };
        if (Application.Current.Resources.TryGetValue("BodyStrongTextBlockStyle", out var strongObj)
            && strongObj is Style strongStyle)
        {
            categoriesHeader.Style = strongStyle;
        }

        var validationText = CreateValidationTextBlock();
        var currentRecipients = _vm.Snapshot(_vm.ExtraRecipients);

        var form = new StackPanel { Spacing = 12, MinWidth = 420 };
        form.Children.Add(emailBox);
        form.Children.Add(labelBox);
        form.Children.Add(categoriesHeader);
        form.Children.Add(categoriesPanel);
        form.Children.Add(validationText);

        var isEditing = editIndex.HasValue;
        var result = await _dialogService.ShowAsync(
            () => XamlRoot,
            root =>
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = root,
                    Title = isEditing ? "Edit Extra Recipient" : "Add Extra Recipient",
                    Content = new ScrollViewer
                    {
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        MaxHeight = 480,
                        Content = form,
                    },
                    PrimaryButtonText = isEditing ? "Update" : "Add",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary,
                };
                AutomationProperties.SetAutomationId(dialog, "SysExtraRecipientDialog");

                dialog.PrimaryButtonClick += (_, args) =>
                {
                    var email = (emailBox.Text ?? string.Empty).Trim();
                    if (!IsValidEmailAddress(email))
                    {
                        validationText.Text = "Enter a valid email address.";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    var duplicate = false;
                    for (var i = 0; i < currentRecipients.Count; i++)
                    {
                        if (editIndex.HasValue && i == editIndex.Value)
                        {
                            continue;
                        }

                        if (string.Equals(currentRecipients[i].Email, email, StringComparison.OrdinalIgnoreCase))
                        {
                            duplicate = true;
                            break;
                        }
                    }

                    if (duplicate)
                    {
                        validationText.Text = "This email address is already in the extra recipients list.";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    if (!categoryBoxes.Any(static entry => entry.Box.IsChecked == true))
                    {
                        validationText.Text = "Select at least one alert category.";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                    }
                };

                return dialog;
            });

        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        var trimmedLabel = (labelBox.Text ?? string.Empty).Trim();
        var selectedCategories = categoryBoxes
            .Where(static entry => entry.Box.IsChecked == true)
            .Select(static entry => entry.Key)
            .ToList();

        _vm.AddOrUpdateExtraRecipient(
            new AlertExtraRecipient
            {
                Email = (emailBox.Text ?? string.Empty).Trim(),
                Label = trimmedLabel.Length > 0 ? trimmedLabel : null,
                Categories = selectedCategories,
            },
            editIndex);
        SyncFromVm(syncFormFields: false);
    }

    private async void OnSaveAlertSettingsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            _vm.RepeatedDeniedEnabled = RepeatedDeniedEnabled;
            _vm.RepeatedDeniedThreshold = Math.Clamp(
                (int)Math.Round(RepeatedDeniedThreshold),
                SystemSettingsViewModel.MinRepeatedDeniedThreshold,
                SystemSettingsViewModel.MaxRepeatedDeniedThreshold);
            _vm.RepeatedDeniedWindowMinutes = Math.Clamp(
                (int)Math.Round(RepeatedDeniedWindowMinutes),
                SystemSettingsViewModel.MinRepeatedDeniedWindowMinutes,
                SystemSettingsViewModel.MaxRepeatedDeniedWindowMinutes);

            await _vm.SaveAlertSettingsAsync();
            ApplySync(SyncFlags.Status | SyncFlags.PrefsGeneral | SyncFlags.ExtraRecipients, forceRebuild: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnSaveAlertSettingsClick");
    }

    private async void OnSendTestAlertClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var category = GetSelectedComboTag(TestAlertCategoryCombo, AlertCategories.GateFailures);
            await _vm.SendTestAlertAsync(category);
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnSendTestAlertClick");
    }

    private static bool IsValidEmailAddress(string email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Any(char.IsWhiteSpace))
        {
            return false;
        }

        var atIndex = email.IndexOf('@');
        if (atIndex <= 0 || atIndex != email.LastIndexOf('@'))
        {
            return false;
        }

        var dotIndex = email.IndexOf('.', atIndex + 1);
        return dotIndex > atIndex + 1 && dotIndex < email.Length - 1;
    }

    private void RebuildPortalBuzzRelayCheckBoxes()
    {
        if (PortalBuzzRelaysPanel is null)
        {
            return;
        }

        PortalBuzzRelaysPanel.Children.Clear();
        var maxRelays = _vm.MaxRelays;
        var openable = RelayHelper.GetOpenableRelays(_vm.OpenableRelays, _vm.Prefs?.Tracker, _vm.SystemFamily)
            .Where(r => r < maxRelays)
            .ToList();
        var labels = _vm.Prefs?.RelayLabels;

        if (openable.Count == 0)
        {
            PortalBuzzRelaysPanel.Children.Add(new TextBlock
            {
                Text = "No openable relays available for this gate.",
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        foreach (var relay in openable)
        {
            var relayIndex = relay;
            var label = RelayHelper.GetRelayLabel(relayIndex, labels);
            var box = new CheckBox
            {
                Content = $"{label} (Relay {relayIndex})",
                IsChecked = _selectedPortalBuzzRelays.Contains(relayIndex),
            };
            AutomationProperties.SetAutomationId(box, $"SysPortalBuzzRelay_{relayIndex}");
            box.Checked += (_, _) => _selectedPortalBuzzRelays.Add(relayIndex);
            box.Unchecked += (_, _) => _selectedPortalBuzzRelays.Remove(relayIndex);
            PortalBuzzRelaysPanel.Children.Add(box);
        }
    }

    private void OnSectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is not SelectorBarItem { Tag: string tag })
        {
            return;
        }

        var newlyLoaded = false;
        SyncFlags sectionFlags = SyncFlags.None;

        switch (tag)
        {
            case "portal":
                if (!IsPortalSectionLoaded)
                {
                    IsPortalSectionLoaded = true;
                    newlyLoaded = true;
                }

                sectionFlags = SyncFlags.PortalSection;
                break;
            case "gateconfig":
                if (!IsGateConfigSectionLoaded)
                {
                    IsGateConfigSectionLoaded = true;
                    newlyLoaded = true;
                }

                sectionFlags = SyncFlags.GateConfigSection;
                break;
            case "cameras":
                if (!IsCamerasSectionLoaded)
                {
                    IsCamerasSectionLoaded = true;
                    newlyLoaded = true;
                }

                sectionFlags = SyncFlags.CamerasSection;
                break;
            case "integrations":
                if (!IsIntegrationsSectionLoaded)
                {
                    IsIntegrationsSectionLoaded = true;
                    newlyLoaded = true;
                }

                sectionFlags = SyncFlags.IntegrationsSection;
                break;
        }

        _activeSection = tag;
        OnPropertyChanged(nameof(IsGeneralSection));
        OnPropertyChanged(nameof(IsPortalSection));
        OnPropertyChanged(nameof(IsGateConfigSection));
        OnPropertyChanged(nameof(IsCamerasSection));
        OnPropertyChanged(nameof(IsIntegrationsSection));

        if (newlyLoaded)
        {
            // Realize the x:Load="True" section so named children are non-null before syncing
            Bindings.Update();
            _deferredSyncFlags &= ~sectionFlags;
            ApplySync(sectionFlags, forceRebuild: true);
        }
        else if (sectionFlags != SyncFlags.None && (_deferredSyncFlags & sectionFlags) != 0)
        {
            var pending = _deferredSyncFlags & sectionFlags;
            _deferredSyncFlags &= ~pending;
            ApplySync(pending, forceRebuild: false);
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.LoadAsync();
            SyncFromVm(syncFormFields: true);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnRefreshClick");
    }

    private async void OnCreateGateUserClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var usernameBox = new TextBox
            {
                Header = "Username",
                PlaceholderText = "New account username",
            };
            AutomationProperties.SetAutomationId(usernameBox, "CreateGateUserUsernameBox");

            var emailBox = new TextBox
            {
                Header = "Email (optional — sends invite link if no password)",
                PlaceholderText = "name@example.com",
            };
            AutomationProperties.SetAutomationId(emailBox, "CreateGateUserEmailBox");

            var passwordBox = new PasswordBox
            {
                Header = "Temporary Password (optional, 12+ chars)",
                PlaceholderText = "Leave blank to email an invitation link",
            };
            AutomationProperties.SetAutomationId(passwordBox, "CreateGateUserPasswordBox");

            var roleCombo = new ComboBox
            {
                Header = "Role",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                SelectedIndex = 2,
            };
            roleCombo.Items.Add(new ComboBoxItem { Content = "Admin", Tag = "admin" });
            roleCombo.Items.Add(new ComboBoxItem { Content = "Editor", Tag = "editor" });
            roleCombo.Items.Add(new ComboBoxItem { Content = "Read-Only", Tag = "readonly" });
            AutomationProperties.SetAutomationId(roleCombo, "CreateGateUserRoleComboBox");

            var validationText = CreateValidationTextBlock();

            var form = new StackPanel { Spacing = 12, MinWidth = 420 };
            form.Children.Add(usernameBox);
            form.Children.Add(emailBox);
            form.Children.Add(passwordBox);
            form.Children.Add(roleCombo);
            form.Children.Add(validationText);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Create User",
                        Content = form,
                        PrimaryButtonText = "Create",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "CreateGateUserDialog");

                    dialog.PrimaryButtonClick += (_, args) =>
                    {
                        var uname = usernameBox.Text.Trim();
                        var email = emailBox.Text.Trim();
                        var pass = passwordBox.Password;

                        if (string.IsNullOrWhiteSpace(uname))
                        {
                            validationText.Text = "Username is required.";
                            validationText.Visibility = Visibility.Visible;
                            args.Cancel = true;
                            return;
                        }

                        if (string.IsNullOrWhiteSpace(email) && string.IsNullOrEmpty(pass))
                        {
                            validationText.Text = "Enter an email for an invite link or set a temporary password.";
                            validationText.Visibility = Visibility.Visible;
                            args.Cancel = true;
                            return;
                        }

                        if (!string.IsNullOrEmpty(pass) && pass.Length < 12)
                        {
                            validationText.Text = "Temporary password must be at least 12 characters.";
                            validationText.Visibility = Visibility.Visible;
                            args.Cancel = true;
                        }
                    };

                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            var role = (roleCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "readonly";
            await _vm.CreateGateUserAsync(new CreateGateUserRequest(
                username: usernameBox.Text.Trim(),
                role: role,
                email: string.IsNullOrWhiteSpace(emailBox.Text) ? null : emailBox.Text.Trim(),
                password: string.IsNullOrEmpty(passwordBox.Password) ? null : passwordBox.Password));
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnCreateGateUserClick");
    }

    private async void OnRequireStrongAdminToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingForms || RequireStrongAdminToggle is null)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.SaveRequireStrongAdminAsync(RequireStrongAdminToggle.IsOn);
            ApplySync(SyncFlags.Status | SyncFlags.PrefsPortal, forceRebuild: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnRequireStrongAdminToggled");
    }

    private async void OnApproveAndApplyRequestClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ResidentRequestDto req })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.ReviewResidentRequestAsync(req.Id, "approved", apply: true);
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnApproveAndApplyRequestClick");
    }

    private async void OnApproveRequestClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ResidentRequestDto req })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.ReviewResidentRequestAsync(req.Id, "approved", apply: false);
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnApproveRequestClick");
    }

    private async void OnRejectRequestClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ResidentRequestDto req })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            if (!await ConfirmActionAsync("Reject Resident Request", $"Reject this {req.Kind} request from #{req.DirectoryCode}?", "Reject"))
            {
                return;
            }

            await _vm.ReviewResidentRequestAsync(req.Id, "rejected", apply: false);
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnRejectRequestClick");
    }

    private async void OnResolveReportClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: SuspiciousReportDto report })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var noteBox = new TextBox
            {
                Header = "Resolution Note (optional)",
                PlaceholderText = "Add a review note for the audit trail",
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 80,
            };
            AutomationProperties.SetAutomationId(noteBox, "SysResolveReportNoteBox");

            var content = new StackPanel { Spacing = 12, MinWidth = 400 };
            content.Children.Add(new TextBlock
            {
                Text = report.TxSummary ?? string.Empty,
                TextWrapping = TextWrapping.Wrap,
            });
            content.Children.Add(noteBox);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Resolve Suspicious Report",
                        Content = content,
                        PrimaryButtonText = "Resolve",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "SysResolveReportDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            await _vm.ResolveSuspiciousReportAsync(report.Id, noteBox.Text.Trim());
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnResolveReportClick");
    }

    private async void OnSaveGateConfigClick(object sender, RoutedEventArgs e)
    {
        if (GateConfigSiteNameBox is null
            || GateConfigMemoryCombo is null
            || GateConfigAreaCodesCombo is null
            || GateConfigModelCombo is null
            || GateConfigApbCombo is null
            || GateConfigInterfaceCombo is null)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var cfg = new GateConfigDto
            {
                SiteName = (GateConfigSiteNameBox.Text ?? string.Empty).Trim(),
                MemorySize = GetSelectedComboTag(GateConfigMemoryCombo, "1000"),
                AreaCodes = GetSelectedComboTag(GateConfigAreaCodesCombo, "10 Area Codes"),
                ModelNumber = GetSelectedComboTag(GateConfigModelCombo, "1833/1835/1837/1838"),
                AntiPassBack = GetSelectedComboTag(GateConfigApbCombo, "N"),
                Interface1816 = GetSelectedComboTag(GateConfigInterfaceCombo, "N"),
            };

            await _vm.SaveGateConfigAsync(cfg);
            ApplySync(SyncFlags.Status | SyncFlags.PrefsGateConfig, forceRebuild: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnSaveGateConfigClick");
    }

    private async void OnTrackerEnabledToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingForms || TrackerEnabledToggle is null)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.SaveTrackerEnabledAsync(TrackerEnabledToggle.IsOn);
            ApplySync(SyncFlags.Status | SyncFlags.PrefsGateConfig | SyncFlags.PrefsPortal | SyncFlags.Cameras, forceRebuild: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnTrackerEnabledToggled");
    }

    private async void OnFeaturesToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingForms || ShowFloorsToggle is null || ShowElevatorsToggle is null)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.SaveFeaturesAsync(new GateFeaturesDto
            {
                Floors = ShowFloorsToggle.IsOn,
                Elevators = ShowElevatorsToggle.IsOn,
            });
            ApplySync(SyncFlags.Status | SyncFlags.PrefsGateConfig, forceRebuild: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnFeaturesToggled");
    }

    private async void OnChangeDirDigitsClick(object sender, RoutedEventArgs e)
    {
        if (DirDigitsComboBox is null)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var raw = GetSelectedComboTag(DirDigitsComboBox, "3");
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var targetDigits))
            {
                return;
            }

            var current = _vm.DirDigits;
            if (targetDigits == current)
            {
                BannerText = $"Directory code length is already {targetDigits} digits.";
                return;
            }

            var decreasing = targetDigits < current;
            var title = decreasing
                ? $"Decrease to {targetDigits} digits?"
                : $"Increase to {targetDigits} digits?";
            var message = decreasing
                ? $"Decreasing from {current} to {targetDigits} digits DESTROYS ALL RESIDENT DATA in the working copy (directory, phone numbers, cards, area codes)."
                : $"Increase directory codes from {current} to {targetDigits} digits? Existing codes will get leading zeros. Decreasing later clears all resident data.";
            var actionLabel = decreasing ? "Destroy Resident Data & Change" : "Change Digits";

            if (!await ConfirmActionAsync(title, message, actionLabel))
            {
                _isSyncingForms = true;
                try
                {
                    if (DirDigitsComboBox is not null)
                    {
                        SelectComboByTag(DirDigitsComboBox, current.ToString(CultureInfo.InvariantCulture), 2);
                    }
                }
                finally
                {
                    _isSyncingForms = false;
                }

                return;
            }

            await _vm.ChangeDirDigitsAsync(targetDigits, confirm: decreasing);
            ApplySync(SyncFlags.Status | SyncFlags.PrefsGateConfig, forceRebuild: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnChangeDirDigitsClick");
    }

    private async void OnDownloadWorkingCopyFileClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string fileName } || string.IsNullOrWhiteSpace(fileName))
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var bytes = await _vm.DownloadWorkingCopyFileAsync(fileName);
            SyncFromVm(syncFormFields: false);
            if (bytes is null || bytes.Length == 0)
            {
                return;
            }

            var window = App.CurrentApp.MainWindow;
            if (window is null)
            {
                return;
            }

            var ext = Path.GetExtension(fileName);
            if (string.IsNullOrWhiteSpace(ext))
            {
                ext = ".bin";
            }

            var picker = new FileSavePicker(window.AppWindow.Id)
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = Path.GetFileNameWithoutExtension(fileName),
            };
            picker.FileTypeChoices.Add("DoorKing Binary File", (string[])[ext]);

            var file = await picker.PickSaveFileAsync();
            if (file is not null)
            {
                await File.WriteAllBytesAsync(file.Path, bytes);
                BannerText = $"Saved {Path.GetFileName(file.Path)}.";
            }
        }, msg => ErrorText = msg, "SystemSettingsControl.OnDownloadWorkingCopyFileClick");
    }

    private void OnCameraModeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingForms || CamModeCombo is null)
        {
            return;
        }

        var mode = GetSelectedComboTag(CamModeCombo, "snapshots");
        UpdateCameraModeEnabledStates(string.Equals(mode, "video", StringComparison.OrdinalIgnoreCase));
    }

    private void OnAddCameraChannelClick(object sender, RoutedEventArgs e)
    {
        if (_cameraChannelDrafts.Count >= 8)
        {
            return;
        }

        var used = new HashSet<int>(_cameraChannelDrafts.Select(c => c.Channel));
        var next = 1;
        while (used.Contains(next) && next < 8)
        {
            next++;
        }

        _cameraChannelDrafts.Add(new CameraChannelDto
        {
            Channel = next,
            Name = string.Empty,
            Relays = [],
        });
        RebuildCameraChannelRows();
    }

    private async void OnSaveCamerasClick(object sender, RoutedEventArgs e)
    {
        if (CamSerialBox is null
            || CamUsernameBox is null
            || CamPasswordBox is null
            || CamClockOffsetBox is null
            || CamModeCombo is null
            || CamEventsCombo is null
            || CamFramesCombo is null
            || CamFramesAfterCombo is null
            || CamClipTriesCombo is null
            || CamKeepDaysCombo is null
            || CamBackfillHoursBox is null
            || CamEnabledToggle is null)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var keepDays = int.TryParse(GetSelectedComboTag(CamKeepDaysCombo, "0"), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedKeep)
                ? parsedKeep
                : 0;

            if (keepDays > 0 && keepDays != (_vm.Cameras?.KeepDays ?? 0))
            {
                var ok = await ConfirmActionAsync(
                    $"Keep pictures for {keepDays} days?",
                    $"Pictures and videos older than {keepDays} days will be deleted immediately and each day afterward. This cannot be undone.",
                    "Save");
                if (!ok)
                {
                    return;
                }
            }

            var request = new SaveCameraSettingsRequest
            {
                Enabled = CamEnabledToggle.IsOn,
                Serial = (CamSerialBox.Text ?? string.Empty).Trim(),
                Username = (CamUsernameBox.Text ?? string.Empty).Trim(),
                Password = string.IsNullOrEmpty(CamPasswordBox.Password) ? null : CamPasswordBox.Password,
                Mode = GetSelectedComboTag(CamModeCombo, "snapshots"),
                ClockOffset = double.IsNaN(CamClockOffsetBox.Value) ? 0 : (int)Math.Round(CamClockOffsetBox.Value),
                Frames = int.TryParse(GetSelectedComboTag(CamFramesCombo, "3"), NumberStyles.None, CultureInfo.InvariantCulture, out var f) ? f : 3,
                FramesAfter = int.TryParse(GetSelectedComboTag(CamFramesAfterCombo, "0"), NumberStyles.None, CultureInfo.InvariantCulture, out var fa) ? fa : 0,
                ClipTries = int.TryParse(GetSelectedComboTag(CamClipTriesCombo, "2"), NumberStyles.None, CultureInfo.InvariantCulture, out var ctries) ? ctries : 2,
                Events = GetSelectedComboTag(CamEventsCombo, "access"),
                BackfillHours = double.IsNaN(CamBackfillHoursBox.Value) ? 24 : Math.Clamp((int)Math.Round(CamBackfillHoursBox.Value), 0, 720),
                KeepDays = keepDays,
                Channels = _cameraChannelDrafts
                    .Select(c => new CameraChannelDto
                    {
                        Channel = Math.Clamp(c.Channel, 1, 8),
                        Name = (c.Name ?? string.Empty).Trim(),
                        Relays = [.. c.Relays.Distinct().OrderBy(static r => r)],
                    })
                    .ToList(),
            };

            await _vm.SaveCamerasAsync(request);
            if (string.IsNullOrWhiteSpace(_vm.ErrorMessage) && CamPasswordBox is not null)
            {
                CamPasswordBox.Password = string.Empty;
            }

            ApplySync(SyncFlags.Status | SyncFlags.Cameras, forceRebuild: true);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnSaveCamerasClick");
    }

    private async void OnTestCamerasClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.TestCamerasAsync();
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnTestCamerasClick");
    }

    private async void OnDeleteCamerasClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!await ConfirmActionAsync("Remove Camera Settings", "Remove the camera recorder configuration for this gate? Saved snapshots will be kept.", "Remove"))
            {
                return;
            }

            await _vm.DeleteCamerasAsync();
            ApplySync(SyncFlags.Status | SyncFlags.Cameras | SyncFlags.CameraTest, forceRebuild: true);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnDeleteCamerasClick");
    }

    private async void OnDeleteAllSnapshotsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!await ConfirmActionAsync("Delete All Snapshots", "Permanently delete all saved camera snapshots and video clips for this gate? This cannot be undone.", "Delete All"))
            {
                return;
            }

            await _vm.DeleteAllSnapshotsAsync();
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnDeleteAllSnapshotsClick");
    }

    private async void OnSaveGateLoginClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!_vm.IsConnTypeKnown)
            {
                return;
            }

            var selectedConnType = _selectedGateConnType;
            var connTypeChange = !string.Equals(
                selectedConnType,
                ConnTypeHelper.Normalize(_vm.GateLogin?.ConnType),
                StringComparison.Ordinal)
                    ? selectedConnType
                    : null;
            var masterCode = MasterCodePasswordBox.Password.Trim();
            var masterCodeOrNull = string.IsNullOrEmpty(masterCode) ? null : masterCode;
            var request = selectedConnType switch
            {
                ConnTypes.LocalSerial => new GateLoginUpdateRequest(
                    dksUser: null,
                    masterCode: masterCodeOrNull,
                    connType: connTypeChange,
                    serialBaud: SelectedGateSerialBaud()),
                ConnTypes.NetworkTcp => new GateLoginUpdateRequest(
                    dksUser: null,
                    masterCode: masterCodeOrNull,
                    connType: connTypeChange,
                    netHost: GateNetHost.Trim(),
                    netPort: double.IsNaN(GateNetPort) ? Series1812Helper.DefaultNetPort(_vm.SystemFamily) : (int)Math.Round(GateNetPort)),
                ConnTypes.Rs232 => new GateLoginUpdateRequest(
                    dksUser: null,
                    masterCode: masterCodeOrNull,
                    connType: connTypeChange,
                    serialDevice: GateSerialDevice.Trim(),
                    serialBaud: SelectedGateSerialBaud()),
                ConnTypes.SerialBridge => new GateLoginUpdateRequest(
                    dksUser: null,
                    masterCode: masterCodeOrNull,
                    connType: connTypeChange),
                _ => new GateLoginUpdateRequest(
                    dksUser: DksUser.Trim(),
                    dksPassword: string.IsNullOrEmpty(DksPasswordBox.Password) ? null : DksPasswordBox.Password,
                    masterCode: masterCodeOrNull,
                    connType: connTypeChange,
                    dksPhone: GateDksPhone.Trim()),
            };

            await _vm.SaveGateLoginAsync(request);
            if (string.IsNullOrWhiteSpace(_vm.ErrorMessage))
            {
                DksPasswordBox.Password = string.Empty;
                MasterCodePasswordBox.Password = string.Empty;
            }

            if (_vm.GateLogin is { } savedLogin)
            {
                _shellVm.UpdateActiveGateConnection(savedLogin.ConnType, savedLogin.Capabilities);
            }

            ApplySync(
                string.IsNullOrWhiteSpace(_vm.ErrorMessage) ? SyncFlags.Status | SyncFlags.GateLogin : SyncFlags.Status,
                forceRebuild: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnSaveGateLoginClick");
    }

    private void OnGateConnTypeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingGateConnType)
        {
            return;
        }

        var index = GateConnTypeComboBox.SelectedIndex;
        if (index >= 0 && index < _gateConnTypeOptions.Count)
        {
            SetSelectedGateConnType(_gateConnTypeOptions[index].Value);
        }
    }

    private void RebuildGateConnTypeItems(string? selectedConnType)
    {
        var options = _vm.ConnTypeOptions;
        _isSyncingGateConnType = true;
        try
        {
            _gateConnTypeOptions = options;
            GateConnTypeComboBox.Items.Clear();
            foreach (var option in options)
            {
                GateConnTypeComboBox.Items.Add(option.Label);
            }

            GateConnTypeComboBox.SelectedIndex = options.Count > 0 ? ConnTypeHelper.IndexOf(options, selectedConnType) : -1;
        }
        finally
        {
            _isSyncingGateConnType = false;
        }

        var index = GateConnTypeComboBox.SelectedIndex;
        SetSelectedGateConnType(index >= 0 && index < options.Count ? options[index].Value : ConnTypes.DksCellular);
    }

    private void SetSelectedGateConnType(string connType)
    {
        _selectedGateConnType = ConnTypeHelper.Normalize(connType);
        ConnTypeHelpText = ConnTypeHelper.GetDescription(_selectedGateConnType);
        OnPropertyChanged(nameof(IsSoapLinkSelected));
        OnPropertyChanged(nameof(IsTcpLinkSelected));
        OnPropertyChanged(nameof(IsSerialLinkSelected));
        OnPropertyChanged(nameof(IsClientLinkSelected));
        OnPropertyChanged(nameof(IsBaudRateVisible));
        OnPropertyChanged(nameof(IsMasterCodeEditable));
    }

    private void NotifyGateLoginEditabilityChanged()
    {
        OnPropertyChanged(nameof(IsSoapLinkSelected));
        OnPropertyChanged(nameof(IsTcpLinkSelected));
        OnPropertyChanged(nameof(IsSerialLinkSelected));
        OnPropertyChanged(nameof(IsClientLinkSelected));
        OnPropertyChanged(nameof(IsBaudRateVisible));
        OnPropertyChanged(nameof(IsMasterCodeEditable));
    }

    private void SelectGateSerialBaud(int baud)
    {
        var rates = ConnTypeHelper.SerialBaudRates;
        var index = 0;
        for (var i = 0; i < rates.Count; i++)
        {
            if (rates[i] == baud)
            {
                index = i;
                break;
            }
        }

        GateSerialBaudComboBox.SelectedIndex = index;
    }

    private int SelectedGateSerialBaud()
    {
        var index = GateSerialBaudComboBox.SelectedIndex;
        var rates = ConnTypeHelper.SerialBaudRates;
        return index >= 0 && index < rates.Count ? rates[index] : ConnTypeHelper.DefaultSerialBaud;
    }

    private async void OnShareGateClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var usernameBox = new TextBox
            {
                Header = "Username or email",
                PlaceholderText = "Enter existing DoorKing username or email",
            };
            AutomationProperties.SetAutomationId(usernameBox, "ShareGateUsernameBox");

            var roleCombo = new ComboBox
            {
                Header = "Role",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                SelectedIndex = 2,
            };
            roleCombo.Items.Add(new ComboBoxItem { Content = "Admin", Tag = "admin" });
            roleCombo.Items.Add(new ComboBoxItem { Content = "Editor", Tag = "editor" });
            roleCombo.Items.Add(new ComboBoxItem { Content = "Read-Only", Tag = "readonly" });
            AutomationProperties.SetAutomationId(roleCombo, "ShareGateRoleComboBox");

            var validationText = CreateValidationTextBlock();

            var form = new StackPanel { Spacing = 12, MinWidth = 380 };
            form.Children.Add(usernameBox);
            form.Children.Add(roleCombo);
            form.Children.Add(validationText);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Share Gate",
                        Content = form,
                        PrimaryButtonText = "Share",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "ShareGateDialog");

                    dialog.PrimaryButtonClick += (_, args) =>
                    {
                        if (string.IsNullOrWhiteSpace(usernameBox.Text))
                        {
                            validationText.Text = "Username or email is required.";
                            validationText.Visibility = Visibility.Visible;
                            args.Cancel = true;
                        }
                    };

                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            var role = (roleCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "readonly";
            await _vm.ShareGateAsync(usernameBox.Text.Trim(), role);
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnShareGateClick");
    }

    private async void OnEditGateUserClick(object sender, RoutedEventArgs e)
    {
        if (!IsAdmin
            || sender is not Button { Tag: GateUserDto user }
            || string.Equals(user.Username, CurrentUsername, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await UiErrorGuard.RunAsync(
            () => ShowEditGateUserDialogAsync(user),
            msg => ErrorText = msg,
            "SystemSettingsControl.OnEditGateUserClick");
    }

    private async Task ShowEditGateUserDialogAsync(GateUserDto user)
    {
        var isResident = string.Equals(user.Role, "resident", StringComparison.OrdinalIgnoreCase);
        var hasPortalUnits = user.PortalUnits is { Count: > 0 };
        var isSelf = string.Equals(user.Username, CurrentUsername, StringComparison.OrdinalIgnoreCase);
        var totalMfa = user.PasskeyCount + user.BiometricKeyCount;

        var draftRole = string.IsNullOrWhiteSpace(user.Role) ? "readonly" : user.Role;
        var draftEmail = user.Email ?? string.Empty;
        var draftPhone = user.Phone ?? string.Empty;
        var draftTempPassword = string.Empty;
        var initialSsoMode = string.IsNullOrWhiteSpace(user.SsoMode)
            ? "off"
            : user.SsoMode.Trim().ToLowerInvariant();
        var draftSsoMode = isResident ? "off" : initialSsoMode;
        var draftSsoProviderId = isResident ? null : user.SsoProviderId;
        var gateSsoProviders = _vm.Snapshot(_vm.GateSsoProviders);

        while (true)
        {
            var pendingAction = EditGateUserDialogAction.None;
            ContentDialog? activeDialog = null;

            var headerStack = new StackPanel { Spacing = 4 };
            var usernameHeader = new TextBlock
            {
                Text = user.Username,
                TextWrapping = TextWrapping.Wrap,
            };
            if (Application.Current.Resources.TryGetValue("SubtitleTextBlockStyle", out var subtitleObj)
                && subtitleObj is Style subtitleStyle)
            {
                usernameHeader.Style = subtitleStyle;
            }

            headerStack.Children.Add(usernameHeader);

            var lastSignInText = new TextBlock
            {
                Text = XamlHelpers.FormatPrefixedLocalDateTime("Last sign-in", user.LastSignIn, "Never"),
                TextWrapping = TextWrapping.Wrap,
            };
            ApplyCaptionSubtleStyle(lastSignInText);
            headerStack.Children.Add(lastSignInText);

            var badgeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            badgeRow.Children.Add(CreateBadgeBorder(user.Role));
            if (user.Invited)
            {
                badgeRow.Children.Add(CreateBadgeBorder("Invited", isWarning: true));
            }

            var ssoBadge = XamlHelpers.FormatSsoBadge(user.SsoProviders);
            if (!string.IsNullOrEmpty(ssoBadge))
            {
                badgeRow.Children.Add(CreateBadgeBorder(ssoBadge));
            }

            badgeRow.Children.Add(CreateBadgeBorder(XamlHelpers.FormatMfaBadge(user.PasskeyCount, user.BiometricKeyCount)));
            headerStack.Children.Add(badgeRow);

            var portalUnitsText = XamlHelpers.FormatPortalUnits(user.PortalUnits);
            if (!string.IsNullOrEmpty(portalUnitsText))
            {
                var portalBlock = new TextBlock
                {
                    Text = portalUnitsText,
                    TextWrapping = TextWrapping.Wrap,
                };
                ApplyCaptionSubtleStyle(portalBlock);
                headerStack.Children.Add(portalBlock);
            }

            var roleCombo = new ComboBox
            {
                Header = "Role",
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            roleCombo.Items.Add(new ComboBoxItem { Content = "Admin", Tag = "admin" });
            roleCombo.Items.Add(new ComboBoxItem { Content = "Editor", Tag = "editor" });
            roleCombo.Items.Add(new ComboBoxItem { Content = "Read-Only", Tag = "readonly" });
            if (isResident || hasPortalUnits)
            {
                roleCombo.Items.Add(new ComboBoxItem { Content = "Resident", Tag = "resident" });
            }

            var matchedRoleIndex = 2;
            for (var i = 0; i < roleCombo.Items.Count; i++)
            {
                if (roleCombo.Items[i] is ComboBoxItem { Tag: string roleTag }
                    && string.Equals(roleTag, draftRole, StringComparison.OrdinalIgnoreCase))
                {
                    matchedRoleIndex = i;
                    break;
                }
            }

            roleCombo.SelectedIndex = matchedRoleIndex;
            AutomationProperties.SetAutomationId(roleCombo, "EditGateUserRoleComboBox");

            var emailBox = new TextBox
            {
                Header = "Email",
                PlaceholderText = "Optional email address",
                Text = draftEmail,
            };
            AutomationProperties.SetAutomationId(emailBox, "EditGateUserEmailBox");

            var phoneBox = new TextBox
            {
                Header = "Phone",
                PlaceholderText = "Optional phone number",
                Text = draftPhone,
            };
            AutomationProperties.SetAutomationId(phoneBox, "EditGateUserPhoneBox");

            var ssoModeCombo = new ComboBox
            {
                Header = "Single Sign-On",
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            ssoModeCombo.Items.Add(new ComboBoxItem { Content = "Off (password / passkey)", Tag = "off" });
            ssoModeCombo.Items.Add(new ComboBoxItem { Content = "Optional (SSO or password)", Tag = "optional" });
            ssoModeCombo.Items.Add(new ComboBoxItem { Content = "Required (SSO only)", Tag = "required" });
            SelectComboByTag(ssoModeCombo, draftSsoMode, 0);
            AutomationProperties.SetAutomationId(ssoModeCombo, "EditGateUserSsoModeComboBox");

            var ssoProviderCombo = new ComboBox
            {
                Header = "SSO Provider",
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var matchedProviderIndex = -1;
            var firstEnabledIndex = -1;
            for (var i = 0; i < gateSsoProviders.Count; i++)
            {
                var provider = gateSsoProviders[i];
                var label = provider.Enabled ? provider.Name : $"{provider.Name} (Disabled)";
                ssoProviderCombo.Items.Add(new ComboBoxItem { Content = label, Tag = provider.Id });
                if (firstEnabledIndex < 0 && provider.Enabled)
                {
                    firstEnabledIndex = i;
                }

                if (!string.IsNullOrWhiteSpace(draftSsoProviderId)
                    && string.Equals(provider.Id, draftSsoProviderId, StringComparison.OrdinalIgnoreCase))
                {
                    matchedProviderIndex = i;
                }
            }

            if (matchedProviderIndex >= 0)
            {
                ssoProviderCombo.SelectedIndex = matchedProviderIndex;
            }
            else if (!string.Equals(draftSsoMode, "off", StringComparison.OrdinalIgnoreCase) && gateSsoProviders.Count > 0)
            {
                ssoProviderCombo.SelectedIndex = firstEnabledIndex >= 0 ? firstEnabledIndex : 0;
            }

            AutomationProperties.SetAutomationId(ssoProviderCombo, "EditGateUserSsoProviderComboBox");

            var ssoSectionPanel = new StackPanel { Spacing = 8 };
            ssoSectionPanel.Children.Add(ssoModeCombo);
            ssoSectionPanel.Children.Add(ssoProviderCombo);

            var editUserValidationText = CreateValidationTextBlock();

            void UpdateSsoFieldVisibility()
            {
                var currentRoleTag = (roleCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? draftRole;
                var isResidentRole = string.Equals(currentRoleTag, "resident", StringComparison.OrdinalIgnoreCase);
                ssoSectionPanel.Visibility = !isResidentRole && gateSsoProviders.Count > 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;

                var currentModeTag = (ssoModeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "off";
                var ssoActive = !string.Equals(currentModeTag, "off", StringComparison.OrdinalIgnoreCase);
                ssoProviderCombo.IsEnabled = ssoActive;
                ssoProviderCombo.Visibility = ssoActive ? Visibility.Visible : Visibility.Collapsed;
                if (ssoActive && ssoProviderCombo.SelectedIndex < 0 && gateSsoProviders.Count > 0)
                {
                    ssoProviderCombo.SelectedIndex = firstEnabledIndex >= 0 ? firstEnabledIndex : 0;
                }
            }

            roleCombo.SelectionChanged += (_, _) => UpdateSsoFieldVisibility();
            ssoModeCombo.SelectionChanged += (_, _) => UpdateSsoFieldVisibility();
            UpdateSsoFieldVisibility();

            var tempPasswordBox = new PasswordBox
            {
                Header = "Temporary password (optional)",
                PlaceholderText = "Leave blank to send a reset email",
                Password = draftTempPassword,
            };
            AutomationProperties.SetAutomationId(tempPasswordBox, "EditGateUserTempPasswordBox");

            var forceResetButton = new Button
            {
                Content = "Force password reset",
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            AutomationProperties.SetAutomationId(forceResetButton, "EditGateUserForceResetButton");

            var clearMfaButton = new Button
            {
                Content = $"Delete MFA ({XamlHelpers.FormatMfaCounts(user.PasskeyCount, user.BiometricKeyCount)})",
                IsEnabled = totalMfa > 0,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            AutomationProperties.SetAutomationId(clearMfaButton, "EditGateUserClearMfaButton");

            var resendInviteButton = new Button
            {
                Content = "Resend invite",
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            AutomationProperties.SetAutomationId(resendInviteButton, "EditGateUserResendInviteButton");

            var removeUserButton = new Button
            {
                Content = "Remove user",
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            if (Application.Current.Resources.TryGetValue("DangerAccentBrush", out var dangerBrushObj)
                && dangerBrushObj is Microsoft.UI.Xaml.Media.Brush dangerBrush)
            {
                removeUserButton.Foreground = dangerBrush;
            }

            AutomationProperties.SetAutomationId(removeUserButton, "EditGateUserRemoveButton");

            void CaptureDraftInputs()
            {
                draftRole = (roleCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? draftRole;
                draftEmail = emailBox.Text ?? string.Empty;
                draftPhone = phoneBox.Text ?? string.Empty;
                draftTempPassword = tempPasswordBox.Password ?? string.Empty;
                if (string.Equals(draftRole, "resident", StringComparison.OrdinalIgnoreCase))
                {
                    draftSsoMode = "off";
                    draftSsoProviderId = null;
                }
                else
                {
                    draftSsoMode = (ssoModeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "off";
                    draftSsoProviderId = string.Equals(draftSsoMode, "off", StringComparison.OrdinalIgnoreCase)
                        ? null
                        : (ssoProviderCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                }
            }

            forceResetButton.Click += (_, _) =>
            {
                CaptureDraftInputs();
                pendingAction = EditGateUserDialogAction.ForcePasswordReset;
                activeDialog?.Hide();
            };

            clearMfaButton.Click += (_, _) =>
            {
                CaptureDraftInputs();
                pendingAction = EditGateUserDialogAction.ClearMfa;
                activeDialog?.Hide();
            };

            resendInviteButton.Click += (_, _) =>
            {
                CaptureDraftInputs();
                pendingAction = EditGateUserDialogAction.ResendInvite;
                activeDialog?.Hide();
            };

            removeUserButton.Click += (_, _) =>
            {
                CaptureDraftInputs();
                pendingAction = EditGateUserDialogAction.RemoveUser;
                activeDialog?.Hide();
            };

            var actionsHeader = new TextBlock { Text = "Security & Account Actions" };
            if (Application.Current.Resources.TryGetValue("BodyStrongTextBlockStyle", out var strongObj)
                && strongObj is Style strongStyle)
            {
                actionsHeader.Style = strongStyle;
            }

            var actionsStack = new StackPanel { Spacing = 10 };
            actionsStack.Children.Add(actionsHeader);
            actionsStack.Children.Add(tempPasswordBox);
            actionsStack.Children.Add(forceResetButton);
            actionsStack.Children.Add(clearMfaButton);

            if (user.Invited)
            {
                actionsStack.Children.Add(resendInviteButton);
            }

            if (!isSelf)
            {
                actionsStack.Children.Add(removeUserButton);
            }

            var actionsCard = new Border { Child = actionsStack };
            if (Application.Current.Resources.TryGetValue("DoorkingCardBorderStyle", out var cardStyleObj)
                && cardStyleObj is Style cardStyle)
            {
                actionsCard.Style = cardStyle;
            }

            var formStack = new StackPanel { Spacing = 12, MinWidth = 440 };
            formStack.Children.Add(headerStack);
            formStack.Children.Add(roleCombo);
            if (hasPortalUnits)
            {
                var portalRoleCaption = new TextBlock
                {
                    Text = "Changing this user's role preserves their Resident Portal login and unit binding.",
                    TextWrapping = TextWrapping.Wrap,
                };
                ApplyCaptionSubtleStyle(portalRoleCaption);
                formStack.Children.Add(portalRoleCaption);
            }

            formStack.Children.Add(emailBox);

            if (!string.IsNullOrWhiteSpace(user.PendingEmail))
            {
                var pendingEmailBlock = new TextBlock
                {
                    Text = $"Pending verification: {user.PendingEmail}",
                    TextWrapping = TextWrapping.Wrap,
                };
                ApplyCaptionSubtleStyle(pendingEmailBlock);
                formStack.Children.Add(pendingEmailBlock);
            }

            formStack.Children.Add(phoneBox);
            formStack.Children.Add(ssoSectionPanel);
            formStack.Children.Add(editUserValidationText);
            formStack.Children.Add(actionsCard);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Edit User",
                        Content = new ScrollViewer
                        {
                            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                            MaxHeight = 540,
                            Content = formStack,
                        },
                        PrimaryButtonText = "Save changes",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "EditGateUserDialog");
                    dialog.PrimaryButtonClick += (_, args) =>
                    {
                        var selectedRoleTag = (roleCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? user.Role;
                        var isResTarget = string.Equals(selectedRoleTag, "resident", StringComparison.OrdinalIgnoreCase);
                        if (!isResTarget && gateSsoProviders.Count > 0)
                        {
                            var selectedModeTag = (ssoModeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "off";
                            var selectedProviderTag = (ssoProviderCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                            if (!string.Equals(selectedModeTag, "off", StringComparison.OrdinalIgnoreCase)
                                && string.IsNullOrWhiteSpace(selectedProviderTag))
                            {
                                editUserValidationText.Text = "Select an SSO provider when Single Sign-On is enabled.";
                                editUserValidationText.Visibility = Visibility.Visible;
                                args.Cancel = true;
                                return;
                            }
                        }

                        editUserValidationText.Visibility = Visibility.Collapsed;
                    };
                    activeDialog = dialog;
                    return dialog;
                });

            if (result == ContentDialogResult.Primary)
            {
                var selectedRole = (roleCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? user.Role;
                var trimmedEmail = (emailBox.Text ?? string.Empty).Trim();
                var trimmedPhone = (phoneBox.Text ?? string.Empty).Trim();
                var isResidentTarget = string.Equals(selectedRole, "resident", StringComparison.OrdinalIgnoreCase);

                var nextRole = !string.Equals(selectedRole, user.Role, StringComparison.OrdinalIgnoreCase)
                    ? selectedRole
                    : null;
                var nextEmail = !string.Equals(trimmedEmail, user.Email ?? string.Empty, StringComparison.Ordinal)
                    ? trimmedEmail
                    : null;
                var nextPhone = !string.Equals(trimmedPhone, user.Phone ?? string.Empty, StringComparison.Ordinal)
                    ? trimmedPhone
                    : null;

                string? nextSsoMode = null;
                string? nextSsoProviderId = null;
                if (isResidentTarget)
                {
                    if (!string.Equals(initialSsoMode, "off", StringComparison.OrdinalIgnoreCase)
                        || !string.IsNullOrWhiteSpace(user.SsoProviderId))
                    {
                        nextSsoMode = "off";
                        nextSsoProviderId = null;
                    }
                }
                else if (gateSsoProviders.Count > 0)
                {
                    var selectedMode = (ssoModeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "off";
                    var selectedProviderId = string.Equals(selectedMode, "off", StringComparison.OrdinalIgnoreCase)
                        ? null
                        : (ssoProviderCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                    var modeChanged = !string.Equals(selectedMode, initialSsoMode, StringComparison.OrdinalIgnoreCase);
                    var providerChanged = !string.Equals(
                        selectedProviderId ?? string.Empty,
                        user.SsoProviderId ?? string.Empty,
                        StringComparison.OrdinalIgnoreCase);
                    if (modeChanged || providerChanged)
                    {
                        nextSsoMode = selectedMode;
                        nextSsoProviderId = selectedProviderId;
                    }
                }

                if (nextRole is null
                    && nextEmail is null
                    && nextPhone is null
                    && nextSsoMode is null
                    && nextSsoProviderId is null)
                {
                    return;
                }

                await _vm.UpdateGateUserAsync(
                    user.Username,
                    new UpdateGateUserRequest(nextRole, nextEmail, nextPhone, nextSsoMode, nextSsoProviderId));
                SyncFromVm(syncFormFields: false);
                return;
            }

            switch (pendingAction)
            {
                case EditGateUserDialogAction.ForcePasswordReset:
                {
                    var hasTempPassword = !string.IsNullOrEmpty(draftTempPassword);
                    var confirmMsg = hasTempPassword
                        ? $"Set a temporary password for \"{user.Username}\"? Active sessions will be revoked and the user will be required to change their password on next sign-in."
                        : $"Force a password reset for \"{user.Username}\"? Active sessions will be revoked and a reset email will be sent if configured.";

                    if (!await ConfirmActionAsync("Force Password Reset", confirmMsg, "Force Reset"))
                    {
                        continue;
                    }

                    await _vm.ForcePasswordResetAsync(
                        user.Username,
                        hasTempPassword ? draftTempPassword : null);
                    SyncFromVm(syncFormFields: false);
                    return;
                }

                case EditGateUserDialogAction.ClearMfa:
                {
                    var confirmMsg =
                        $"Delete all MFA credentials for \"{user.Username}\" ({XamlHelpers.FormatMfaCounts(user.PasskeyCount, user.BiometricKeyCount)})? The user will need to re-enroll passkeys or biometric keys.";
                    if (!await ConfirmActionAsync("Delete MFA", confirmMsg, "Delete MFA"))
                    {
                        continue;
                    }

                    await _vm.ClearUserMfaAsync(user.Username);
                    SyncFromVm(syncFormFields: false);
                    return;
                }

                case EditGateUserDialogAction.ResendInvite:
                {
                    await _vm.ResendInviteAsync(user.Username);
                    SyncFromVm(syncFormFields: false);
                    return;
                }

                case EditGateUserDialogAction.RemoveUser:
                {
                    var isResidentTarget = isResident || user.PortalUnits is { Count: > 0 };
                    var confirmMsg = isResidentTarget
                        ? $"Remove \"{user.Username}\"? Portal access will be deactivated for their linked unit(s) and the portal user will be removed. The resident directory entry will NOT be deleted."
                        : $"Remove \"{user.Username}\" ({user.Role}) from this gate? They will lose access to this gate immediately.";

                    if (!await ConfirmActionAsync("Remove User", confirmMsg, "Remove User"))
                    {
                        continue;
                    }

                    await _vm.RemoveGateUserAsync(user.Username);
                    SyncFromVm(syncFormFields: false);
                    return;
                }

                default:
                    return;
            }
        }
    }

    private static Border CreateBadgeBorder(string text, bool isWarning = false)
    {
        var label = new TextBlock { Text = text };
        if (Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var captionObj)
            && captionObj is Style captionStyle)
        {
            label.Style = captionStyle;
        }

        var border = new Border { Child = label };
        if (isWarning)
        {
            border.Padding = new Thickness(6, 2, 6, 2);
            if (Application.Current.Resources.TryGetValue("ControlCornerRadius", out var radiusObj)
                && radiusObj is CornerRadius cornerRadius)
            {
                border.CornerRadius = cornerRadius;
            }

            if (Application.Current.Resources.TryGetValue("WarningSurfaceBrush", out var surfaceObj)
                && surfaceObj is Microsoft.UI.Xaml.Media.Brush surfaceBrush)
            {
                border.Background = surfaceBrush;
            }

            if (Application.Current.Resources.TryGetValue("WarningAccentBrush", out var accentObj)
                && accentObj is Microsoft.UI.Xaml.Media.Brush accentBrush)
            {
                label.Foreground = accentBrush;
            }
        }
        else if (Application.Current.Resources.TryGetValue("StatusBadgeBorderStyle", out var badgeStyleObj)
            && badgeStyleObj is Style badgeStyle)
        {
            border.Style = badgeStyle;
        }

        return border;
    }

    private static void ApplyCaptionSubtleStyle(TextBlock block)
    {
        if (Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var captionObj)
            && captionObj is Style captionStyle)
        {
            block.Style = captionStyle;
        }

        if (Application.Current.Resources.TryGetValue("SubtleTextBrush", out var subtleObj)
            && subtleObj is Microsoft.UI.Xaml.Media.Brush subtleBrush)
        {
            block.Foreground = subtleBrush;
        }
    }

    private async void OnSavePortalPrefsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var existing = _vm.Prefs?.ResidentPortal ?? new ResidentPortalPrefsDto();
            var maxRelays = _vm.MaxRelays;
            var openableSet = new HashSet<int>(
                RelayHelper.GetOpenableRelays(_vm.OpenableRelays, _vm.Prefs?.Tracker, _vm.SystemFamily).Where(r => r < maxRelays));

            var buzzRelays = _selectedPortalBuzzRelays
                .Where(openableSet.Contains)
                .OrderBy(static r => r)
                .ToList();

            var updated = existing with
            {
                Enabled = PortalEnabled,
                BuzzEnabled = PortalBuzzEnabled,
                BuzzRelays = buzzRelays,
                RequirePasskeyForBuzz = PortalRequirePasskeyForBuzz,
                ShowSnapshots = PortalShowSnapshots,
                AllowRequests = PortalAllowRequests,
                AllowSocialLogin = PortalAllowSocialLogin,
                AutoSendReroll = PortalAutoSendReroll,
                AutoSendVisibility = PortalAutoSendVisibility,
                MaxRerollsPerDay = Math.Clamp((int)Math.Round(PortalMaxRerollsPerDay), 0, 20),
            };

            await _vm.SavePortalPrefsAsync(updated);
            ApplySync(SyncFlags.Status | SyncFlags.PrefsPortal, forceRebuild: true);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnSavePortalPrefsClick");
    }

    private async void OnCreateApiKeyClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var nameBox = new TextBox
            {
                Header = "Key Name",
                PlaceholderText = "e.g. Nightly Sync Script",
            };
            AutomationProperties.SetAutomationId(nameBox, "CreateApiKeyNameBox");

            var roleCombo = new ComboBox
            {
                Header = "Role",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                SelectedIndex = 0,
            };
            roleCombo.Items.Add(new ComboBoxItem { Content = "Read-Only", Tag = "readonly" });
            roleCombo.Items.Add(new ComboBoxItem { Content = "Editor", Tag = "editor" });
            roleCombo.Items.Add(new ComboBoxItem { Content = "Admin", Tag = "admin" });
            AutomationProperties.SetAutomationId(roleCombo, "CreateApiKeyRoleComboBox");

            var expiryBox = new NumberBox
            {
                Header = "Expires In Days (0 = never)",
                Minimum = 0,
                Maximum = 3650,
                Value = 0,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            };
            AutomationProperties.SetAutomationId(expiryBox, "CreateApiKeyExpiryBox");

            var scopesStack = new StackPanel { Spacing = 4 };
            var scopeCheckBoxes = new List<(string Scope, CheckBox Box)>(DefaultApiKeyScopes.Length);
            foreach (var scope in DefaultApiKeyScopes)
            {
                var box = new CheckBox
                {
                    Content = scope,
                    IsChecked = false,
                };
                var safeId = scope.Replace(":", "_", StringComparison.Ordinal);
                AutomationProperties.SetAutomationId(box, $"CreateApiKeyScope_{safeId}");
                scopeCheckBoxes.Add((scope, box));
                scopesStack.Children.Add(box);
            }

            var validationText = CreateValidationTextBlock();

            var form = new StackPanel { Spacing = 12, MinWidth = 420 };
            form.Children.Add(nameBox);
            form.Children.Add(roleCombo);
            form.Children.Add(expiryBox);
            form.Children.Add(new TextBlock { Text = "Granular Scopes (optional — leave all unchecked for full role access)", TextWrapping = TextWrapping.Wrap });
            form.Children.Add(scopesStack);
            form.Children.Add(validationText);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Create API Key",
                        Content = new ScrollViewer
                        {
                            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                            MaxHeight = 520,
                            Content = form,
                        },
                        PrimaryButtonText = "Create Key",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "CreateApiKeyDialog");

                    dialog.PrimaryButtonClick += (_, args) =>
                    {
                        if (string.IsNullOrWhiteSpace(nameBox.Text))
                        {
                            validationText.Text = "API key name is required.";
                            validationText.Visibility = Visibility.Visible;
                            args.Cancel = true;
                        }
                    };

                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            var role = (roleCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "readonly";
            var expiresDays = double.IsNaN(expiryBox.Value) ? 0 : Math.Max(0, (int)Math.Round(expiryBox.Value));
            var selectedScopes = scopeCheckBoxes
                .Where(s => s.Box.IsChecked == true)
                .Select(s => s.Scope)
                .ToList();

            var request = new CreateApiKeyRequest(
                name: nameBox.Text.Trim(),
                role: role,
                expiresDays: expiresDays,
                scopes: selectedScopes.Count > 0 ? selectedScopes : null);

            var created = await _vm.CreateApiKeyAsync(request);
            SyncFromVm(syncFormFields: false);

            if (created is not null && !string.IsNullOrWhiteSpace(created.Key))
            {
                await ShowOneTimeSecretDialogAsync(
                    title: "API Key Created",
                    warning: "Copy this API key now. For security, it will not be shown again.",
                    label: "API Key",
                    secretValue: created.Key,
                    dialogId: "ApiKeyCreatedDialog");
            }
        }, msg => ErrorText = msg, "SystemSettingsControl.OnCreateApiKeyClick");
    }

    private async void OnRevokeApiKeyClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ApiKeyInfoDto key })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            if (!await ConfirmActionAsync("Revoke API Key", $"Revoke API key \"{key.Name}\"? Any integration using it will immediately stop working.", "Revoke"))
            {
                return;
            }

            await _vm.RevokeApiKeyAsync(key.Id);
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnRevokeApiKeyClick");
    }

    private async void OnCreateWebhookClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var nameBox = new TextBox
            {
                Header = "Webhook Name",
                PlaceholderText = "e.g. Security Alerts",
            };
            AutomationProperties.SetAutomationId(nameBox, "CreateWebhookNameBox");

            var urlBox = new TextBox
            {
                Header = "Endpoint URL",
                PlaceholderText = "https://hooks.example.com/doorking",
            };
            AutomationProperties.SetAutomationId(urlBox, "CreateWebhookUrlBox");

            var availableEvents = _vm.Snapshot(_vm.AvailableWebhookEvents);
            var eventList = availableEvents.Count > 0
                ? availableEvents.ToList()
                : [.. FallbackWebhookEvents];

            var eventsStack = new StackPanel { Spacing = 4 };
            var eventCheckBoxes = new List<(string EventName, CheckBox Box)>(eventList.Count);
            foreach (var ev in eventList)
            {
                var box = new CheckBox
                {
                    Content = ev,
                    IsChecked = false,
                };
                var safeId = new string(ev.Where(char.IsLetterOrDigit).ToArray());
                AutomationProperties.SetAutomationId(box, $"CreateWebhookEvent_{safeId}");
                eventCheckBoxes.Add((ev, box));
                eventsStack.Children.Add(box);
            }

            var validationText = CreateValidationTextBlock();

            var form = new StackPanel { Spacing = 12, MinWidth = 420 };
            form.Children.Add(nameBox);
            form.Children.Add(urlBox);
            form.Children.Add(new TextBlock { Text = "Subscribed Events" });
            form.Children.Add(eventsStack);
            form.Children.Add(validationText);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Create Outbound Webhook",
                        Content = new ScrollViewer
                        {
                            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                            MaxHeight = 520,
                            Content = form,
                        },
                        PrimaryButtonText = "Create Webhook",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "CreateWebhookDialog");

                    dialog.PrimaryButtonClick += (_, args) =>
                    {
                        var name = nameBox.Text.Trim();
                        var url = urlBox.Text.Trim();
                        var anyEvent = eventCheckBoxes.Any(c => c.Box.IsChecked == true);

                        if (string.IsNullOrWhiteSpace(name))
                        {
                            validationText.Text = "Webhook name is required.";
                            validationText.Visibility = Visibility.Visible;
                            args.Cancel = true;
                            return;
                        }

                        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed)
                            || (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp))
                        {
                            validationText.Text = "Enter a valid HTTP or HTTPS webhook URL.";
                            validationText.Visibility = Visibility.Visible;
                            args.Cancel = true;
                            return;
                        }

                        if (!anyEvent)
                        {
                            validationText.Text = "Select at least one event.";
                            validationText.Visibility = Visibility.Visible;
                            args.Cancel = true;
                        }
                    };

                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            var selectedEvents = eventCheckBoxes
                .Where(c => c.Box.IsChecked == true)
                .Select(c => c.EventName)
                .ToList();

            var created = await _vm.CreateWebhookAsync(
                new CreateWebhookRequest(nameBox.Text.Trim(), urlBox.Text.Trim(), selectedEvents, enabled: true));
            SyncFromVm(syncFormFields: false);

            if (created is not null && !string.IsNullOrWhiteSpace(created.Secret))
            {
                await ShowOneTimeSecretDialogAsync(
                    title: "Webhook Created",
                    warning: "Save this HMAC signing secret now to verify incoming webhook payloads. It will not be shown again.",
                    label: "Signing Secret",
                    secretValue: created.Secret,
                    dialogId: "WebhookCreatedDialog");
            }
        }, msg => ErrorText = msg, "SystemSettingsControl.OnCreateWebhookClick");
    }

    private async void OnTestWebhookClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: WebhookInfoDto webhook })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                await _vm.TestWebhookAsync(webhook.Id);
                SyncFromVm(syncFormFields: false);
            }, msg => ErrorText = msg, "SystemSettingsControl.OnTestWebhookClick");
        }
    }

    private async void OnDeleteWebhookClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: WebhookInfoDto webhook })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            if (!await ConfirmActionAsync("Delete Webhook", $"Delete outbound webhook \"{webhook.Name}\"?", "Delete"))
            {
                return;
            }

            await _vm.DeleteWebhookAsync(webhook.Id);
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnDeleteWebhookClick");
    }

    private async void OnDeleteGateDataClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var confirmBox = new TextBox
            {
                Header = "Type DELETE to confirm",
                PlaceholderText = "DELETE",
            };
            AutomationProperties.SetAutomationId(confirmBox, "DeleteGateDataConfirmBox");

            var validationText = CreateValidationTextBlock();

            var content = new StackPanel { Spacing = 12, MinWidth = 420 };
            content.Children.Add(new TextBlock
            {
                Text = "This will permanently delete all local server data for this gate (residents cache, transactions, pull archives, schedules, and history). Your physical DoorKing board is unaffected.",
                TextWrapping = TextWrapping.Wrap,
            });
            content.Children.Add(confirmBox);
            content.Children.Add(validationText);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Delete all gate data",
                        Content = content,
                        PrimaryButtonText = "Delete all gate data",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Close,
                    };
                    AutomationProperties.SetAutomationId(dialog, "DeleteGateDataDialog");

                    dialog.PrimaryButtonClick += (_, args) =>
                    {
                        if (!string.Equals(confirmBox.Text.Trim(), "DELETE", StringComparison.Ordinal))
                        {
                            validationText.Text = "Type DELETE in all caps to confirm.";
                            validationText.Visibility = Visibility.Visible;
                            args.Cancel = true;
                        }
                    };

                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            var deleted = await _vm.DeleteGateDataAsync();
            SyncFromVm(syncFormFields: false);
            if (deleted)
            {
                GateDataDeleted?.Invoke(this, EventArgs.Empty);
            }
        }, msg => ErrorText = msg, "SystemSettingsControl.OnDeleteGateDataClick");
    }

    private async Task ShowOneTimeSecretDialogAsync(
        string title,
        string warning,
        string label,
        string secretValue,
        string dialogId)
    {
        var secretBox = new TextBox
        {
            Header = label,
            Text = secretValue,
            IsReadOnly = true,
        };
        AutomationProperties.SetAutomationId(secretBox, $"{dialogId}_SecretBox");

        var copiedText = new TextBlock
        {
            Text = string.Empty,
            Visibility = Visibility.Collapsed,
        };

        var copyButton = new Button
        {
            Content = "Copy to Clipboard",
        };
        AutomationProperties.SetAutomationId(copyButton, $"{dialogId}_CopyButton");
        copyButton.Click += (_, _) =>
        {
            var package = new DataPackage();
            package.SetText(secretValue);
            Clipboard.SetContent(package);
            copiedText.Text = "Copied to clipboard.";
            copiedText.Visibility = Visibility.Visible;
        };

        var content = new StackPanel { Spacing = 12, MinWidth = 440 };
        content.Children.Add(new TextBlock
        {
            Text = warning,
            TextWrapping = TextWrapping.Wrap,
        });
        content.Children.Add(secretBox);
        content.Children.Add(copyButton);
        content.Children.Add(copiedText);

        await _dialogService.ShowAsync(
            () => XamlRoot,
            root =>
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = root,
                    Title = title,
                    Content = content,
                    CloseButtonText = "Done",
                    DefaultButton = ContentDialogButton.Close,
                };
                AutomationProperties.SetAutomationId(dialog, dialogId);
                return dialog;
            });
    }

    private async Task<bool> ConfirmActionAsync(string title, string message, string primaryButtonText)
    {
        var result = await _dialogService.ShowAsync(
            () => XamlRoot,
            root =>
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = root,
                    Title = title,
                    Content = new TextBlock
                    {
                        Text = message,
                        TextWrapping = TextWrapping.Wrap,
                    },
                    PrimaryButtonText = primaryButtonText,
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                };
                AutomationProperties.SetAutomationId(dialog, "SystemSettingsConfirmDialog");
                return dialog;
            });
        return result == ContentDialogResult.Primary;
    }

    private static TextBlock CreateValidationTextBlock()
    {
        var block = new TextBlock
        {
            Text = string.Empty,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        if (Application.Current.Resources.TryGetValue("DangerAccentBrush", out var brushObj)
            && brushObj is Microsoft.UI.Xaml.Media.Brush dangerBrush)
        {
            block.Foreground = dangerBrush;
        }

        return block;
    }

    private void OnErrorClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.ErrorMessage = null;
        ErrorText = string.Empty;
    }

    private void OnWarningClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.WarningMessage = null;
        WarningText = string.Empty;
    }

    private void OnBannerClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.BannerMessage = null;
        BannerText = string.Empty;
    }

    private void OnLogoErrorClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.LogoErrorMessage = null;
        LogoErrorText = string.Empty;
    }

    private void OnLogoStatusClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.LogoStatusMessage = null;
        LogoStatusText = string.Empty;
    }

    private void SyncThumbImage(
        Uri? nextUri,
        ref Uri? currentUri,
        ref bool failedFlag,
        Action<ImageSource?> setSource,
        string showPropertyName)
    {
        if (!Equals(currentUri, nextUri))
        {
            currentUri = nextUri;
            failedFlag = false;
            setSource(nextUri is null ? null : new BitmapImage(nextUri));
        }

        OnPropertyChanged(showPropertyName);
    }

    private void RefreshBrandingPreviewImages()
    {
        var lightCompact = _vm.ResolvePreviewAsset(BrandSurface.Compact, isDark: false);
        SyncThumbImage(
            lightCompact.Uri,
            ref _previewLightCompactUri,
            ref _previewLightCompactFailed,
            source => PreviewLightCompactSource = source,
            nameof(ShowPreviewLightCompactImage));
        if (_previewLightCompactIsBanner != lightCompact.IsBanner)
        {
            _previewLightCompactIsBanner = lightCompact.IsBanner;
            OnPropertyChanged(nameof(PreviewLightCompactMaxWidth));
        }

        var lightHero = _vm.ResolvePreviewAsset(BrandSurface.Hero, isDark: false);
        SyncThumbImage(
            lightHero.Uri,
            ref _previewLightHeroUri,
            ref _previewLightHeroFailed,
            source => PreviewLightHeroSource = source,
            nameof(ShowPreviewLightHeroImage));
        if (_previewLightHeroIsBanner != lightHero.IsBanner)
        {
            _previewLightHeroIsBanner = lightHero.IsBanner;
            OnPropertyChanged(nameof(PreviewLightHeroMaxWidth));
            OnPropertyChanged(nameof(PreviewLightHeroMaxHeight));
        }

        var darkCompact = _vm.ResolvePreviewAsset(BrandSurface.Compact, isDark: true);
        SyncThumbImage(
            darkCompact.Uri,
            ref _previewDarkCompactUri,
            ref _previewDarkCompactFailed,
            source => PreviewDarkCompactSource = source,
            nameof(ShowPreviewDarkCompactImage));
        if (_previewDarkCompactIsBanner != darkCompact.IsBanner)
        {
            _previewDarkCompactIsBanner = darkCompact.IsBanner;
            OnPropertyChanged(nameof(PreviewDarkCompactMaxWidth));
        }

        var darkHero = _vm.ResolvePreviewAsset(BrandSurface.Hero, isDark: true);
        SyncThumbImage(
            darkHero.Uri,
            ref _previewDarkHeroUri,
            ref _previewDarkHeroFailed,
            source => PreviewDarkHeroSource = source,
            nameof(ShowPreviewDarkHeroImage));
        if (_previewDarkHeroIsBanner != darkHero.IsBanner)
        {
            _previewDarkHeroIsBanner = darkHero.IsBanner;
            OnPropertyChanged(nameof(PreviewDarkHeroMaxWidth));
            OnPropertyChanged(nameof(PreviewDarkHeroMaxHeight));
        }

        NotifyPreviewTitleVisibility();
    }

    private void NotifyPreviewTitleVisibility()
    {
        OnPropertyChanged(nameof(ShowPreviewLightCompactTitle));
        OnPropertyChanged(nameof(ShowPreviewLightHeroTitle));
        OnPropertyChanged(nameof(ShowPreviewDarkCompactTitle));
        OnPropertyChanged(nameof(ShowPreviewDarkHeroTitle));
    }

    private void SyncDirectSignInLinks()
    {
        var context = _vm.DirectSignIn;
        ShowHubSlugSection = !context.HideHubSlug;
        CustomDomainWebUrl = context.CustomDomainWebUrl ?? string.Empty;
        CustomDomainOpenAppUrl = context.CustomDomainOpenAppUrl ?? string.Empty;
        HubSlugWebUrl = context.HubSlugWebUrl ?? string.Empty;
        HubSlugOpenAppUrl = context.HubSlugOpenAppUrl ?? string.Empty;
    }

    private void OnIconThumbFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!_iconThumbFailed)
        {
            _iconThumbFailed = true;
            OnPropertyChanged(nameof(ShowIconThumb));
        }
    }

    private void OnIconDarkThumbFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!_iconDarkThumbFailed)
        {
            _iconDarkThumbFailed = true;
            OnPropertyChanged(nameof(ShowIconDarkThumb));
        }
    }

    private void OnBannerThumbFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!_bannerThumbFailed)
        {
            _bannerThumbFailed = true;
            OnPropertyChanged(nameof(ShowBannerThumb));
        }
    }

    private void OnBannerDarkThumbFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!_bannerDarkThumbFailed)
        {
            _bannerDarkThumbFailed = true;
            OnPropertyChanged(nameof(ShowBannerDarkThumb));
        }
    }

    private void OnPreviewLightCompactFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!_previewLightCompactFailed)
        {
            _previewLightCompactFailed = true;
            OnPropertyChanged(nameof(ShowPreviewLightCompactImage));
            OnPropertyChanged(nameof(ShowPreviewLightCompactTitle));
        }
    }

    private void OnPreviewLightHeroFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!_previewLightHeroFailed)
        {
            _previewLightHeroFailed = true;
            OnPropertyChanged(nameof(ShowPreviewLightHeroImage));
            OnPropertyChanged(nameof(ShowPreviewLightHeroTitle));
        }
    }

    private void OnPreviewDarkCompactFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!_previewDarkCompactFailed)
        {
            _previewDarkCompactFailed = true;
            OnPropertyChanged(nameof(ShowPreviewDarkCompactImage));
            OnPropertyChanged(nameof(ShowPreviewDarkCompactTitle));
        }
    }

    private void OnPreviewDarkHeroFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!_previewDarkHeroFailed)
        {
            _previewDarkHeroFailed = true;
            OnPropertyChanged(nameof(ShowPreviewDarkHeroImage));
            OnPropertyChanged(nameof(ShowPreviewDarkHeroTitle));
        }
    }

    private void OnCopyBrandingLinkClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url } && TryCopyTextToClipboard(url))
        {
            LogoStatusText = "Sign-in link copied to clipboard.";
        }
    }

    private async void OnUploadBrandingSlotClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!IsAdmin || LogoBusy)
            {
                return;
            }

            var slot = sender is FrameworkElement { Tag: string rawSlot } && BrandSlots.IsValid(rawSlot)
                ? rawSlot
                : BrandSlots.Icon;

            var window = App.CurrentApp.MainWindow;
            if (window is null)
            {
                return;
            }

            var picker = new FileOpenPicker(window.AppWindow.Id)
            {
                SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                ViewMode = PickerViewMode.Thumbnail,
            };
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".webp");

            var file = await picker.PickSingleFileAsync();
            if (file is null || string.IsNullOrWhiteSpace(file.Path))
            {
                return;
            }

            var payload = await PrepareLogoPayloadAsync(file.Path, slot);
            if (payload is null)
            {
                _vm.LogoErrorMessage = BrandSlots.IsBannerSlot(slot)
                    ? "Select a valid PNG, JPEG, or WebP banner image (1 MB or smaller)."
                    : "Select a valid PNG, JPEG, or WebP icon image (512 KB or smaller).";
                _vm.LogoStatusMessage = null;
                ApplySync(SyncFlags.Branding, forceRebuild: false);
                return;
            }

            _vm.ReplaceGateName = ReplaceGateName;
            _vm.LogoSlug = LogoSlug;
            await _vm.UploadLogoAsync(payload.Value.Bytes, payload.Value.ContentType, slot);
            ApplySync(SyncFlags.Branding, forceRebuild: false);
        }, msg => LogoErrorText = msg, "SystemSettingsControl.OnUploadBrandingSlotClick");
    }

    private async void OnRemoveBrandingSlotClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!IsAdmin || LogoBusy)
            {
                return;
            }

            if (sender is not FrameworkElement { Tag: string slot } || !BrandSlots.IsValid(slot))
            {
                return;
            }

            var label = slot switch
            {
                BrandSlots.IconDark => "dark-mode icon",
                BrandSlots.Banner => "banner",
                BrandSlots.BannerDark => "dark-mode banner",
                _ => "icon",
            };

            var confirmed = await _dialogService.ShowConfirmAsync(
                () => XamlRoot,
                $"Remove Gate {char.ToUpperInvariant(label[0])}{label[1..]}",
                $"Remove the {label} for this gate?",
                primaryButtonText: "Remove",
                closeButtonText: "Cancel",
                automationId: "RemoveGateBrandingSlotConfirmDialog");

            if (!confirmed)
            {
                return;
            }

            await _vm.DeleteLogoSlotAsync(slot);
            ApplySync(SyncFlags.Branding, forceRebuild: false);
        }, msg => LogoErrorText = msg, "SystemSettingsControl.OnRemoveBrandingSlotClick");
    }

    private async void OnSaveLogoSettingsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!IsAdmin || LogoBusy)
            {
                return;
            }

            _vm.SeparateIconDarkVariant = SeparateIconDarkVariant;
            _vm.SeparateBannerDarkVariant = SeparateBannerDarkVariant;
            _vm.ReplaceGateName = ReplaceGateName;
            _vm.LogoSlug = LogoSlug;
            await _vm.SaveLogoSettingsAsync();
            ApplySync(SyncFlags.Branding, forceRebuild: false);
        }, msg => LogoErrorText = msg, "SystemSettingsControl.OnSaveLogoSettingsClick");
    }

    private async void OnRemoveLogoClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!IsAdmin || LogoBusy || !HasAnyBrandingAsset)
            {
                return;
            }

            var confirmed = await _dialogService.ShowConfirmAsync(
                () => XamlRoot,
                "Remove Gate Branding",
                "Remove all custom icons, banners, and the direct sign-in slug for this gate?",
                primaryButtonText: "Remove All",
                closeButtonText: "Cancel",
                automationId: "RemoveGateLogoConfirmDialog");

            if (!confirmed)
            {
                return;
            }

            await _vm.DeleteLogoAsync();
            ApplySync(SyncFlags.Branding, forceRebuild: false);
        }, msg => LogoErrorText = msg, "SystemSettingsControl.OnRemoveLogoClick");
    }

    private static async Task<(byte[] Bytes, string ContentType)?> PrepareLogoPayloadAsync(
        string filePath,
        string slot)
    {
        var (maxWidth, maxHeight) = BrandSlots.MaxDimensionsFor(slot);
        var maxBytes = BrandSlots.MaxBytesFor(slot);
        var rawBytes = await File.ReadAllBytesAsync(filePath);
        if (rawBytes.Length == 0)
        {
            return null;
        }

        try
        {
            using var inputStream = new InMemoryRandomAccessStream();
            await inputStream.WriteAsync(rawBytes.AsBuffer());
            inputStream.Seek(0);

            var decoder = await BitmapDecoder.CreateAsync(inputStream);
            var pixelWidth = decoder.PixelWidth;
            var pixelHeight = decoder.PixelHeight;
            var orientedWidth = decoder.OrientedPixelWidth;
            var orientedHeight = decoder.OrientedPixelHeight;
            if (pixelWidth == 0 || pixelHeight == 0 || orientedWidth == 0 || orientedHeight == 0)
            {
                return FallbackRawLogo(filePath, rawBytes, maxBytes);
            }

            var swappedAxes = orientedWidth != pixelWidth
                && orientedWidth == pixelHeight
                && orientedHeight == pixelWidth;
            var scale = Math.Min(
                1.0,
                Math.Min((double)maxWidth / orientedWidth, (double)maxHeight / orientedHeight));
            var scaledPixelWidth = Math.Max(1u, (uint)Math.Round(pixelWidth * scale));
            var scaledPixelHeight = Math.Max(1u, (uint)Math.Round(pixelHeight * scale));
            var finalWidth = swappedAxes ? scaledPixelHeight : scaledPixelWidth;
            var finalHeight = swappedAxes ? scaledPixelWidth : scaledPixelHeight;

            var transform = new BitmapTransform
            {
                ScaledWidth = scaledPixelWidth,
                ScaledHeight = scaledPixelHeight,
                InterpolationMode = BitmapInterpolationMode.Fant,
            };

            var pixelData = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Straight,
                transform,
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.ColorManageToSRgb);

            var pixels = pixelData.DetachPixelData();
            if (pixels.Length != finalWidth * finalHeight * 4)
            {
                return FallbackRawLogo(filePath, rawBytes, maxBytes);
            }

            using var outputStream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, outputStream);
            encoder.SetPixelData(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Straight,
                finalWidth,
                finalHeight,
                96,
                96,
                pixels);
            await encoder.FlushAsync();

            var encodedSize = checked((uint)outputStream.Size);
            using var reader = new DataReader(outputStream.GetInputStreamAt(0));
            var loaded = await reader.LoadAsync(encodedSize);
            var pngBytes = new byte[loaded];
            reader.ReadBytes(pngBytes);

            if (pngBytes.Length <= maxBytes)
            {
                return (pngBytes, "image/png");
            }

            return FallbackRawLogo(filePath, rawBytes, maxBytes) ?? (pngBytes, "image/png");
        }
        catch
        {
            return FallbackRawLogo(filePath, rawBytes, maxBytes);
        }
    }

    private static (byte[] Bytes, string ContentType)? FallbackRawLogo(string filePath, byte[] rawBytes, int maxBytes)
    {
        if (rawBytes.Length == 0 || rawBytes.Length > maxBytes)
        {
            return null;
        }

        var ext = Path.GetExtension(filePath);
        string? contentType = ext.ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            _ => null,
        };

        return contentType is null ? null : (rawBytes, contentType);
    }

    // --- Per-Gate Custom Domain Handlers ---

    private static string FormatDomainMetaLine(GateDomainRecordDto? record)
    {
        if (record is null || string.IsNullOrWhiteSpace(record.Domain))
        {
            return string.Empty;
        }

        var parts = new List<string>(3);
        var isVerified = string.Equals(record.Status, "verified", StringComparison.OrdinalIgnoreCase);
        if (isVerified)
        {
            parts.Add($"Active domain: {record.Domain}");
            if (!string.IsNullOrWhiteSpace(record.RecordType))
            {
                var recordLabel = string.Equals(record.RecordType, "cname", StringComparison.OrdinalIgnoreCase)
                    ? "CNAME"
                    : string.Equals(record.RecordType, "a", StringComparison.OrdinalIgnoreCase)
                        ? "A / AAAA"
                        : record.RecordType.ToUpperInvariant();
                parts.Add($"Matched via {recordLabel}");
            }

            if (!string.IsNullOrWhiteSpace(record.VerifiedAt))
            {
                parts.Add($"Verified: {XamlHelpers.FormatLocalDateTimeOrFallback(record.VerifiedAt, "Just now")}");
            }
        }
        else
        {
            parts.Add($"Pending domain: {record.Domain}");
            if (!string.IsNullOrWhiteSpace(record.LastCheckedAt))
            {
                parts.Add($"Last checked: {XamlHelpers.FormatLocalDateTimeOrFallback(record.LastCheckedAt, "Never")}");
            }
        }

        return string.Join(" · ", parts);
    }

    private void OnDomainErrorClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.DomainError = null;
        DomainErrorText = string.Empty;
    }

    private void OnDomainStatusClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.DomainStatusMessage = null;
        DomainStatusText = string.Empty;
    }

    private void OnCopyDomainValueClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string value } && TryCopyTextToClipboard(value))
        {
            DomainStatusText = "Copied to clipboard.";
        }
    }

    private async void OnSaveGateDomainClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!CanSaveDomain)
            {
                return;
            }

            var candidate = SystemSettingsViewModel.NormalizeDomainInput(DomainInput);
            if (string.IsNullOrWhiteSpace(candidate))
            {
                _vm.DomainError = "Enter a custom domain name (e.g. gate.example.com).";
                ApplySync(SyncFlags.CustomDomain, forceRebuild: false);
                return;
            }

            if (_vm.GateDomain?.Domain is { } existing
                && string.Equals(existing.Status, "verified", StringComparison.OrdinalIgnoreCase))
            {
                var hostWarning = _vm.IsCurrentServerHost(existing.Domain)
                    ? "\n\nWarning: This app is currently connected through this domain."
                    : string.Empty;

                var message = $"Replace the verified custom domain \"{existing.Domain}\" with \"{candidate}\"? HTTPS routing on \"{existing.Domain}\" will stop until \"{candidate}\" passes DNS verification.{hostWarning}";

                var confirmed = await ConfirmActionAsync(
                    "Replace Verified Custom Domain",
                    message,
                    "Save Domain");
                if (!confirmed)
                {
                    return;
                }
            }

            await _vm.SaveGateDomainAsync(candidate);
            ApplySync(SyncFlags.CustomDomain | SyncFlags.GateSso, forceRebuild: false);
        }, msg => DomainErrorText = msg, "SystemSettingsControl.OnSaveGateDomainClick");
    }

    private async void OnVerifyGateDomainClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!CanVerifyDomain)
            {
                return;
            }

            await _vm.VerifyGateDomainAsync();
            ApplySync(SyncFlags.CustomDomain | SyncFlags.GateSso, forceRebuild: false);
        }, msg => DomainErrorText = msg, "SystemSettingsControl.OnVerifyGateDomainClick");
    }

    private async void OnRemoveGateDomainClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!CanRemoveDomain || _vm.GateDomain?.Domain is not { } existing || string.IsNullOrWhiteSpace(existing.Domain))
            {
                return;
            }

            var message = _vm.IsCurrentServerHost(existing.Domain)
                ? $"Warning: You are currently connected to this app via \"{existing.Domain}\". Removing it will immediately stop HTTPS and sign-in routing on this hostname, and you will need to reconnect using the server's primary hub URL.\n\nRemove custom domain \"{existing.Domain}\"?"
                : $"Remove custom domain \"{existing.Domain}\" from this gate? HTTPS certificate routing and custom-domain OIDC callbacks for this hostname will stop working.";

            var confirmed = await ConfirmActionAsync(
                "Remove Custom Domain",
                message,
                "Remove Domain");
            if (!confirmed)
            {
                return;
            }

            await _vm.DeleteGateDomainAsync();
            ApplySync(SyncFlags.CustomDomain | SyncFlags.GateSso, forceRebuild: true);
        }, msg => DomainErrorText = msg, "SystemSettingsControl.OnRemoveGateDomainClick");
    }

    // --- Per-Gate Outbound Email Handlers ---

    private static string FormatGateEmailMetaLine(GateEmailSettingsReply? settings, string? testedAt)
    {
        var parts = new List<string>(2);
        var effectiveTestedAt = !string.IsNullOrWhiteSpace(testedAt) ? testedAt : settings?.TestedAt;
        if (!string.IsNullOrWhiteSpace(effectiveTestedAt))
        {
            parts.Add($"Last tested: {XamlHelpers.FormatLocalDateTimeOrFallback(effectiveTestedAt, "Just now")}");
        }

        if (!string.IsNullOrWhiteSpace(settings?.UpdatedAt))
        {
            var updatedAt = XamlHelpers.FormatLocalDateTimeOrFallback(settings.UpdatedAt, "Just now");
            parts.Add(!string.IsNullOrWhiteSpace(settings.UpdatedBy)
                ? $"Updated by {settings.UpdatedBy} · {updatedAt}"
                : $"Updated: {updatedAt}");
        }

        return string.Join("  ·  ", parts);
    }

    private void OnEmailStatusClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.EmailStatusMessage = null;
        _vm.EmailStatusIsError = false;
        EmailStatusIsError = false;
        EmailStatusText = string.Empty;
    }

    private void OnEmailModeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingForms || EmailModeComboBox is null)
        {
            return;
        }

        _vm.EmailMode = GetSelectedComboTag(EmailModeComboBox, "default");
        NotifyGateEmailComputedProperties();
    }

    private void OnEmailSmtpPortSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingForms || EmailSmtpPortComboBox is null)
        {
            return;
        }

        var tag = GetSelectedComboTag(EmailSmtpPortComboBox, "587");
        if (int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
        {
            _vm.EmailSmtpPort = port;
            if (EmailSmtpSecurityComboBox is not null)
            {
                _isSyncingForms = true;
                try
                {
                    SelectComboByTag(EmailSmtpSecurityComboBox, _vm.EmailSmtpSecurity, 0);
                }
                finally
                {
                    _isSyncingForms = false;
                }
            }

            NotifyGateEmailComputedProperties();
        }
    }

    private void OnEmailSmtpSecuritySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingForms || EmailSmtpSecurityComboBox is null)
        {
            return;
        }

        _vm.EmailSmtpSecurity = GetSelectedComboTag(EmailSmtpSecurityComboBox, "starttls");
        NotifyGateEmailComputedProperties();
    }

    private void OnEmailSmtpPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_isSyncingForms || EmailSmtpPasswordBox is null)
        {
            return;
        }

        _vm.EmailSmtpPassword = EmailSmtpPasswordBox.Password ?? string.Empty;
        NotifyGateEmailComputedProperties();
    }

    private async void OnSaveGateEmailClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!CanSaveGateEmail)
            {
                return;
            }

            var saved = await _vm.SaveGateEmailAsync();
            ApplySync(SyncFlags.GateEmail, forceRebuild: saved is not null);
        }, msg =>
        {
            EmailStatusIsError = true;
            EmailStatusText = msg;
        }, "SystemSettingsControl.OnSaveGateEmailClick");
    }

    private async void OnTestGateEmailClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!CanTestGateEmail)
            {
                return;
            }

            await _vm.TestGateEmailAsync();
            ApplySync(SyncFlags.GateEmail, forceRebuild: false);
        }, msg =>
        {
            EmailStatusIsError = true;
            EmailStatusText = msg;
        }, "SystemSettingsControl.OnTestGateEmailClick");
    }

    private async void OnResetGateEmailClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!CanResetGateEmail)
            {
                return;
            }

            var confirmed = await ConfirmActionAsync(
                "Reset Outbound Email",
                "Reset this gate's outbound email settings to the platform default? Any saved custom SMTP host, credentials, From Name, and Reply-To address will be removed.",
                "Reset to Default");
            if (!confirmed)
            {
                return;
            }

            await _vm.ResetGateEmailAsync();
            ApplySync(SyncFlags.GateEmail, forceRebuild: true);
        }, msg =>
        {
            EmailStatusIsError = true;
            EmailStatusText = msg;
        }, "SystemSettingsControl.OnResetGateEmailClick");
    }

    // --- Per-Gate OAuth / OIDC SSO Handlers & Dialogs ---

    private Dictionary<string, string> BuildSsoProviderNameLookup()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in _vm.Snapshot(_vm.GateSsoProviders))
        {
            if (!string.IsNullOrWhiteSpace(provider.Id) && !string.IsNullOrWhiteSpace(provider.Name))
            {
                map[provider.Id] = provider.Name;
            }
        }

        return map;
    }

    private static string FormatSsoTestSummary(GateSsoTestReply? result)
    {
        if (result is null)
        {
            return string.Empty;
        }

        if (!result.Ok)
        {
            return string.IsNullOrWhiteSpace(result.Error)
                ? "Last OIDC discovery test failed."
                : $"Last OIDC discovery test failed: {result.Error}";
        }

        var parts = new List<string>(4);
        if (!string.IsNullOrWhiteSpace(result.Issuer))
        {
            parts.Add($"Issuer: {result.Issuer}");
        }

        parts.Add(result.IssuerMatch ? "Issuer verified" : "Issuer mismatch");
        parts.Add($"JWKS keys: {result.JwksCount}");
        if (!string.IsNullOrWhiteSpace(result.TestedAt))
        {
            parts.Add($"Tested: {XamlHelpers.FormatLocalDateTimeOrFallback(result.TestedAt, "Just now")}");
        }

        return string.Join(" · ", parts);
    }

    private static bool TryCopyTextToClipboard(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        return true;
    }

    private void OnCopySsoRedirectUriClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string uri } && TryCopyTextToClipboard(uri))
        {
            SsoStatusText = "Redirect URI copied to clipboard.";
        }
    }

    private async void OnAddGateSsoProviderClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!IsAdmin)
            {
                return;
            }

            await ShowGateSsoProviderDialogAsync(existing: null);
        }, msg => SsoErrorText = msg, "SystemSettingsControl.OnAddGateSsoProviderClick");
    }

    private async void OnEditGateSsoProviderClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!IsAdmin || sender is not FrameworkElement { Tag: GateSsoProviderDto provider })
            {
                return;
            }

            await ShowGateSsoProviderDialogAsync(provider);
        }, msg => SsoErrorText = msg, "SystemSettingsControl.OnEditGateSsoProviderClick");
    }

    private async void OnTestGateSsoProviderClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!IsAdmin || sender is not FrameworkElement { Tag: GateSsoProviderDto provider })
            {
                return;
            }

            await _vm.TestGateSsoProviderAsync(provider.Id);
            ApplySync(SyncFlags.GateSso, forceRebuild: false);
        }, msg => SsoErrorText = msg, "SystemSettingsControl.OnTestGateSsoProviderClick");
    }

    private async void OnApplyAllGateSsoClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!IsAdmin || sender is not FrameworkElement { Tag: GateSsoProviderDto provider })
            {
                return;
            }

            var modeCombo = new ComboBox
            {
                Header = "SSO policy for all staff accounts on this gate",
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            modeCombo.Items.Add(new ComboBoxItem { Content = "Optional (allow SSO or password)", Tag = "optional" });
            modeCombo.Items.Add(new ComboBoxItem { Content = "Required (SSO only)", Tag = "required" });
            modeCombo.SelectedIndex = 0;
            AutomationProperties.SetAutomationId(modeCombo, "SysApplyAllGateSsoModeCombo");

            var noteBlock = new TextBlock
            {
                Text = $"Assign \"{provider.Name}\" to all staff and admin accounts on this gate. Resident portal accounts are never modified.",
                TextWrapping = TextWrapping.Wrap,
            };
            ApplyCaptionSubtleStyle(noteBlock);

            var content = new StackPanel { Spacing = 12, MinWidth = 400 };
            content.Children.Add(noteBlock);
            content.Children.Add(modeCombo);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = $"Apply \"{provider.Name}\" to Staff",
                        Content = content,
                        PrimaryButtonText = "Apply to Staff",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "SysApplyAllGateSsoDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            var selectedMode = (modeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "optional";
            await _vm.ApplyAllGateSsoAsync(provider.Id, selectedMode);
            ApplySync(SyncFlags.GateSso | SyncFlags.GateUsers, forceRebuild: false);
        }, msg => SsoErrorText = msg, "SystemSettingsControl.OnApplyAllGateSsoClick");
    }

    private async void OnDeleteGateSsoProviderClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!IsAdmin || sender is not FrameworkElement { Tag: GateSsoProviderDto provider })
            {
                return;
            }

            var confirmed = await ConfirmActionAsync(
                "Delete SSO Provider",
                $"Delete \"{provider.Name}\"? Staff accounts assigned to this provider will be reverted to SSO Off.",
                "Delete Provider");
            if (!confirmed)
            {
                return;
            }

            await _vm.DeleteGateSsoProviderAsync(provider.Id);
            ApplySync(SyncFlags.GateSso | SyncFlags.GateUsers, forceRebuild: false);
        }, msg => SsoErrorText = msg, "SystemSettingsControl.OnDeleteGateSsoProviderClick");
    }

    private async Task ShowGateSsoProviderDialogAsync(GateSsoProviderDto? existing)
    {
        var isEditing = existing is not null;

        var presetCombo = new ComboBox
        {
            Header = "Quick Preset",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = "Choose a provider preset (optional)",
        };
        presetCombo.Items.Add(new ComboBoxItem { Content = "Custom OIDC", Tag = "custom" });
        presetCombo.Items.Add(new ComboBoxItem { Content = "Google Workspace", Tag = "google" });
        presetCombo.Items.Add(new ComboBoxItem { Content = "Microsoft Entra ID", Tag = "entra" });
        presetCombo.Items.Add(new ComboBoxItem { Content = "Okta", Tag = "okta" });
        presetCombo.SelectedIndex = 0;
        AutomationProperties.SetAutomationId(presetCombo, "SysGateSsoPresetCombo");

        var nameBox = new TextBox
        {
            Header = "Provider Name",
            PlaceholderText = "e.g. Acme Okta",
            Text = existing?.Name ?? string.Empty,
        };
        AutomationProperties.SetAutomationId(nameBox, "SysGateSsoNameBox");

        var issuerBox = new TextBox
        {
            Header = "OIDC Issuer URL",
            PlaceholderText = "https://accounts.google.com",
            Text = existing?.Issuer ?? string.Empty,
        };
        AutomationProperties.SetAutomationId(issuerBox, "SysGateSsoIssuerBox");

        var clientIdBox = new TextBox
        {
            Header = "Client ID",
            PlaceholderText = "OAuth 2.0 client identifier",
            Text = existing?.ClientId ?? string.Empty,
        };
        AutomationProperties.SetAutomationId(clientIdBox, "SysGateSsoClientIdBox");

        var clientSecretBox = new PasswordBox
        {
            Header = existing?.HasClientSecret == true
                ? "Client Secret (leave blank to keep existing)"
                : "Client Secret",
            PlaceholderText = existing?.HasClientSecret == true
                ? "Stored on server — leave blank to keep"
                : "Enter client secret",
        };
        AutomationProperties.SetAutomationId(clientSecretBox, "SysGateSsoClientSecretBox");

        var domainsBox = new TextBox
        {
            Header = "Allowed Email Domains (comma-separated)",
            PlaceholderText = "example.com, corp.example.com",
            Text = existing?.AllowedDomains is { Count: > 0 }
                ? string.Join(", ", existing.AllowedDomains)
                : string.Empty,
        };
        AutomationProperties.SetAutomationId(domainsBox, "SysGateSsoDomainsBox");

        var groupClaimBox = new TextBox
        {
            Header = "Group / Role Claim (optional)",
            PlaceholderText = "e.g. groups",
            Text = existing?.RoleMap?.Claim ?? string.Empty,
        };
        AutomationProperties.SetAutomationId(groupClaimBox, "SysGateSsoGroupClaimBox");

        var roleMapRows = new List<(TextBox GroupBox, ComboBox RoleCombo, Grid RowContainer)>();
        var roleMapPanel = new StackPanel { Spacing = 8 };

        void AddRoleMapRow(string groupValue, string roleValue)
        {
            var groupInput = new TextBox
            {
                PlaceholderText = "IdP group name or ID",
                Text = groupValue,
            };

            var roleSelect = new ComboBox
            {
                MinWidth = 120,
            };
            roleSelect.Items.Add(new ComboBoxItem { Content = "Admin", Tag = "admin" });
            roleSelect.Items.Add(new ComboBoxItem { Content = "Editor", Tag = "editor" });
            roleSelect.Items.Add(new ComboBoxItem { Content = "Read-Only", Tag = "readonly" });
            SelectComboByTag(roleSelect, roleValue, 2);

            var removeBtn = new Button { Content = "Remove" };
            var rowGrid = new Grid { ColumnSpacing = 8 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(groupInput, 0);
            Grid.SetColumn(roleSelect, 1);
            Grid.SetColumn(removeBtn, 2);
            rowGrid.Children.Add(groupInput);
            rowGrid.Children.Add(roleSelect);
            rowGrid.Children.Add(removeBtn);

            var entry = (groupInput, roleSelect, rowGrid);
            roleMapRows.Add(entry);
            roleMapPanel.Children.Add(rowGrid);

            removeBtn.Click += (_, _) =>
            {
                roleMapRows.Remove(entry);
                roleMapPanel.Children.Remove(rowGrid);
            };
        }

        if (existing?.RoleMap?.Map is { Count: > 0 } existingRoleMap)
        {
            foreach (var (groupKey, roleVal) in existingRoleMap)
            {
                AddRoleMapRow(groupKey, roleVal);
            }
        }

        var addRoleMapButton = new Button
        {
            Content = "Add Role Mapping",
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetAutomationId(addRoleMapButton, "SysGateSsoAddRoleMapButton");
        addRoleMapButton.Click += (_, _) => AddRoleMapRow(string.Empty, "readonly");

        var strongAcrsBox = new TextBox
        {
            Header = "Strong ACR Values (optional, comma-separated)",
            PlaceholderText = "e.g. urn:mace:incommon:iap:silver",
            Text = existing?.StrongAcrs is { Count: > 0 }
                ? string.Join(", ", existing.StrongAcrs)
                : string.Empty,
        };
        AutomationProperties.SetAutomationId(strongAcrsBox, "SysGateSsoStrongAcrsBox");

        var maxAgeBox = new NumberBox
        {
            Header = "Max Session Age in Hours (0 = no limit, max 720)",
            Minimum = 0,
            Maximum = 720,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            Value = existing?.MaxAgeHours ?? 0,
        };
        AutomationProperties.SetAutomationId(maxAgeBox, "SysGateSsoMaxAgeBox");

        var enabledToggle = new ToggleSwitch
        {
            Header = "Enabled",
            OnContent = "Enabled",
            OffContent = "Disabled",
            IsOn = existing?.Enabled ?? true,
        };
        AutomationProperties.SetAutomationId(enabledToggle, "SysGateSsoEnabledToggle");

        var passwordsToggle = new ToggleSwitch
        {
            Header = "Allow Passwords",
            OnContent = "Allowed alongside SSO",
            OffContent = "Disabled for users linked to this provider",
            IsOn = existing?.Passwords ?? true,
        };
        AutomationProperties.SetAutomationId(passwordsToggle, "SysGateSsoPasswordsToggle");

        var autoCreateToggle = new ToggleSwitch
        {
            Header = "Auto-Create Staff Accounts",
            OnContent = "Auto-create matching domain users",
            OffContent = "Pre-provisioned staff only",
            IsOn = existing?.AutoCreate ?? false,
        };
        AutomationProperties.SetAutomationId(autoCreateToggle, "SysGateSsoAutoCreateToggle");

        var defaultForNewToggle = new ToggleSwitch
        {
            Header = "Default for New Staff",
            OnContent = "Assign automatically to new staff accounts",
            OffContent = "Manual assignment",
            IsOn = existing?.DefaultForNew ?? false,
        };
        AutomationProperties.SetAutomationId(defaultForNewToggle, "SysGateSsoDefaultForNewToggle");

        var showOnLoginToggle = new ToggleSwitch
        {
            Header = "Show on Login Screen",
            OnContent = "Shown on this gate's branded ?gate= URL (verified custom domains always show SSO; generic hub always uses email-first)",
            OffContent = "Email-first discovery on branded ?gate= URL & generic hub (verified custom domains always show SSO)",
            IsOn = existing?.ShowOnLogin ?? false,
        };
        AutomationProperties.SetAutomationId(showOnLoginToggle, "SysGateSsoShowOnLoginToggle");

        var nativeGoogleToggle = new ToggleSwitch
        {
            Header = "Native Android Google Sign-In",
            OnContent = "Enabled for Android Credential Manager",
            OffContent = "Browser OIDC flow only",
            IsOn = existing?.NativeGoogle ?? false,
        };
        AutomationProperties.SetAutomationId(nativeGoogleToggle, "SysGateSsoNativeGoogleToggle");

        if (!isEditing)
        {
            presetCombo.SelectionChanged += (_, _) =>
            {
                var presetTag = (presetCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "custom";
                switch (presetTag)
                {
                    case "google":
                        if (string.IsNullOrWhiteSpace(nameBox.Text)
                            || nameBox.Text is "Microsoft Entra ID" or "Okta")
                        {
                            nameBox.Text = "Google Workspace";
                        }

                        issuerBox.Text = "https://accounts.google.com";
                        break;

                    case "entra":
                        if (string.IsNullOrWhiteSpace(nameBox.Text)
                            || nameBox.Text is "Google Workspace" or "Okta")
                        {
                            nameBox.Text = "Microsoft Entra ID";
                        }

                        issuerBox.Text = "https://login.microsoftonline.com/<tenant-id>/v2.0";
                        if (string.IsNullOrWhiteSpace(groupClaimBox.Text))
                        {
                            groupClaimBox.Text = "groups";
                        }

                        break;

                    case "okta":
                        if (string.IsNullOrWhiteSpace(nameBox.Text)
                            || nameBox.Text is "Google Workspace" or "Microsoft Entra ID")
                        {
                            nameBox.Text = "Okta";
                        }

                        issuerBox.Text = "https://<your-domain>.okta.com/oauth2/default";
                        if (string.IsNullOrWhiteSpace(groupClaimBox.Text))
                        {
                            groupClaimBox.Text = "groups";
                        }

                        break;
                }
            };
        }

        var roleMapHeader = new TextBlock { Text = "Group-to-Role Mapping (optional)" };
        if (Application.Current.Resources.TryGetValue("BodyStrongTextBlockStyle", out var strongObj)
            && strongObj is Style strongStyle)
        {
            roleMapHeader.Style = strongStyle;
        }

        var validationText = CreateValidationTextBlock();
        var form = new StackPanel { Spacing = 12, MinWidth = 480 };

        if (!isEditing)
        {
            form.Children.Add(presetCombo);
        }

        if (isEditing)
        {
            var existingUris = new List<string>();
            if (existing!.RedirectUris is { Count: > 0 })
            {
                foreach (var rawUri in existing.RedirectUris)
                {
                    var trimmedUri = (rawUri ?? string.Empty).Trim();
                    if (trimmedUri.Length > 0 && !existingUris.Any(u => string.Equals(u, trimmedUri, StringComparison.Ordinal)))
                    {
                        existingUris.Add(trimmedUri);
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(existing.RedirectUri))
            {
                var primaryUri = existing.RedirectUri.Trim();
                if (!existingUris.Any(u => string.Equals(u, primaryUri, StringComparison.Ordinal)))
                {
                    existingUris.Insert(0, primaryUri);
                }
            }

            if (existingUris.Count > 0)
            {
                var redirectSection = new StackPanel { Spacing = 8 };
                var redirectHeader = new TextBlock
                {
                    Text = existingUris.Count > 1
                        ? "Redirect URIs (register all in your IdP)"
                        : "Redirect URI (register in your IdP)",
                };
                ApplyCaptionSubtleStyle(redirectHeader);
                redirectSection.Children.Add(redirectHeader);

                foreach (var uriValue in existingUris)
                {
                    var capturedUri = uriValue;
                    var redirectBox = new TextBox
                    {
                        Text = capturedUri,
                        IsReadOnly = true,
                    };
                    var copyRedirectBtn = new Button
                    {
                        Content = "Copy",
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    copyRedirectBtn.Click += (_, _) =>
                    {
                        if (TryCopyTextToClipboard(capturedUri))
                        {
                            SsoStatusText = "Redirect URI copied to clipboard.";
                        }
                    };

                    var uriGrid = new Grid { ColumnSpacing = 8 };
                    uriGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    uriGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    Grid.SetColumn(redirectBox, 0);
                    Grid.SetColumn(copyRedirectBtn, 1);
                    uriGrid.Children.Add(redirectBox);
                    uriGrid.Children.Add(copyRedirectBtn);
                    redirectSection.Children.Add(uriGrid);
                }

                form.Children.Add(redirectSection);
            }
        }
        else if (!string.IsNullOrWhiteSpace(_vm.SsoCallbackBaseUrl))
        {
            var callbackHint = new TextBlock
            {
                Text = $"After creating this provider, register its generated Redirect URI ({_vm.SsoCallbackBaseUrl.TrimEnd('/')}/<provider-id>/callback) in your identity provider.",
                TextWrapping = TextWrapping.Wrap,
            };
            ApplyCaptionSubtleStyle(callbackHint);
            form.Children.Add(callbackHint);
        }

        form.Children.Add(nameBox);
        form.Children.Add(issuerBox);
        form.Children.Add(clientIdBox);
        form.Children.Add(clientSecretBox);
        form.Children.Add(domainsBox);
        form.Children.Add(roleMapHeader);
        form.Children.Add(groupClaimBox);
        form.Children.Add(roleMapPanel);
        form.Children.Add(addRoleMapButton);
        form.Children.Add(strongAcrsBox);
        form.Children.Add(maxAgeBox);
        form.Children.Add(enabledToggle);
        form.Children.Add(passwordsToggle);
        form.Children.Add(autoCreateToggle);
        form.Children.Add(defaultForNewToggle);
        form.Children.Add(showOnLoginToggle);
        form.Children.Add(nativeGoogleToggle);
        form.Children.Add(validationText);

        var result = await _dialogService.ShowAsync(
            () => XamlRoot,
            root =>
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = root,
                    Title = isEditing ? $"Edit SSO Provider — {existing!.Name}" : "Add SSO Provider",
                    Content = new ScrollViewer
                    {
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        MaxHeight = 560,
                        Content = form,
                    },
                    PrimaryButtonText = isEditing ? "Save Provider" : "Create Provider",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary,
                };
                AutomationProperties.SetAutomationId(dialog, "SysGateSsoProviderDialog");

                dialog.PrimaryButtonClick += (_, args) =>
                {
                    var name = (nameBox.Text ?? string.Empty).Trim();
                    var issuer = (issuerBox.Text ?? string.Empty).Trim();
                    var clientId = (clientIdBox.Text ?? string.Empty).Trim();

                    if (string.IsNullOrWhiteSpace(name))
                    {
                        validationText.Text = "Provider name is required.";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    if (issuer.Contains('<', StringComparison.Ordinal)
                        || issuer.Contains('>', StringComparison.Ordinal)
                        || !Uri.TryCreate(issuer, UriKind.Absolute, out var parsedIssuer)
                        || (!string.Equals(parsedIssuer.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                            && !(string.Equals(parsedIssuer.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                                && (parsedIssuer.IsLoopback || string.Equals(parsedIssuer.Host, "localhost", StringComparison.OrdinalIgnoreCase)))))
                    {
                        validationText.Text = "Enter a valid https:// OIDC issuer URL (replace any placeholder values).";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    if (string.IsNullOrWhiteSpace(clientId))
                    {
                        validationText.Text = "Client ID is required.";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    var parsedDomains = ParseCommaSeparatedList(domainsBox.Text);
                    if (autoCreateToggle.IsOn && parsedDomains.Count == 0)
                    {
                        validationText.Text = "Auto-create requires at least one allowed email domain.";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    if (!double.IsNaN(maxAgeBox.Value) && (maxAgeBox.Value < 0 || maxAgeBox.Value > 720))
                    {
                        validationText.Text = "Max session age must be between 0 and 720 hours.";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    validationText.Visibility = Visibility.Collapsed;
                };

                return dialog;
            });

        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        var allowedDomains = ParseCommaSeparatedList(domainsBox.Text);
        var strongAcrs = ParseCommaSeparatedList(strongAcrsBox.Text);
        var roleMapDict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (groupInput, roleSelect, _) in roleMapRows)
        {
            var groupKey = (groupInput.Text ?? string.Empty).Trim();
            var roleVal = (roleSelect.SelectedItem as ComboBoxItem)?.Tag as string ?? "readonly";
            if (!string.IsNullOrWhiteSpace(groupKey))
            {
                roleMapDict[groupKey] = roleVal;
            }
        }

        var claimText = (groupClaimBox.Text ?? string.Empty).Trim();
        GateSsoRoleMapDto? roleMap = !string.IsNullOrEmpty(claimText) || roleMapDict.Count > 0
            ? new GateSsoRoleMapDto(string.IsNullOrEmpty(claimText) ? null : claimText, roleMapDict)
            : null;

        var maxAgeHours = double.IsNaN(maxAgeBox.Value)
            ? 0
            : Math.Clamp((int)Math.Round(maxAgeBox.Value), 0, 720);

        var secretInput = clientSecretBox.Password;
        var request = new GateSsoWriteRequest(
            name: (nameBox.Text ?? string.Empty).Trim(),
            issuer: (issuerBox.Text ?? string.Empty).Trim(),
            clientId: (clientIdBox.Text ?? string.Empty).Trim(),
            clientSecret: string.IsNullOrEmpty(secretInput) ? null : secretInput,
            allowedDomains: allowedDomains,
            autoCreate: autoCreateToggle.IsOn,
            roleMap: roleMap,
            strongAcrs: strongAcrs.Count > 0 ? strongAcrs : null,
            maxAgeHours: maxAgeHours,
            passwords: passwordsToggle.IsOn,
            defaultForNew: defaultForNewToggle.IsOn,
            showOnLogin: showOnLoginToggle.IsOn,
            nativeGoogle: nativeGoogleToggle.IsOn,
            enabled: enabledToggle.IsOn);

        await _vm.SaveGateSsoProviderAsync(existing?.Id, request);
        ApplySync(SyncFlags.GateSso | SyncFlags.GateUsers, forceRebuild: false);
    }

    private static List<string> ParseCommaSeparatedList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        return raw
            .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(static s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
