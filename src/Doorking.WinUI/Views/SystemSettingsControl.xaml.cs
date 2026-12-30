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
        RelayHolds = 1 << 19,
        BoardProfileOptions = 1 << 20,
        PortalSection = PrefsPortal | Reports | Requests,
        GateConfigSection = PrefsGateConfig,
        CamerasSection = Cameras | CameraTest,
        IntegrationsSection = ApiKeys | Webhooks,
        All = Status | GateLogin | BoardProfileOptions | PrefsGeneral | PrefsPortal | PrefsGateConfig | Cameras | CameraTest
            | GateUsers | ApiKeys | Webhooks | Reports | Requests | ExtraRecipients | Branding | GateSso
            | CustomDomain | GateEmail | ConnTypeOptions | Bridges | RelayHolds,
    }

    private enum EditGateUserDialogAction
    {
        None,
        ForcePasswordReset,
        ClearMfa,
        ResendInvite,
        RemoveUser,
    }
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
    private bool _portalBuzzRelaysDirty;
    private string _lastCameraChannelsSignature = string.Empty;
    private bool _isSyncingForms;
    private bool _isBusy;
    private string _dksUser = string.Empty;
    private string _dksLoginDescription = "Configure DoorKing DKS Cloud login credentials.";
    private string _dksPasswordPlaceholder = "Enter new DKS password";
    private string _connTypeHelpText = string.Empty;
    private string _selectedGateConnType = ConnTypes.DksCellular;
    private IReadOnlyList<ConnTypeOption> _gateConnTypeOptions = [];
    private List<string> _gateBoardModelValues = [];
    private List<string> _gateBoardRevisionValues = [];
    private IReadOnlyList<int> _gateSerialBaudOptions = [];
    private readonly List<Button> _relayHoldRemoveButtons = [];
    private string? _selectedGateBoardModel;
    private string? _selectedGateBoardRevision;
    private string? _selectedGateMemPlus;
    private bool _isSyncingGateConnType;
    private bool _isSyncingGateProfile;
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

        RebuildGateSerialBaudItems(_vm.AvailableSerialBauds, null);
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

    public bool IsAdmin =>
        string.Equals(_shellVm.ActiveGate?.Role, "admin", StringComparison.OrdinalIgnoreCase);

    private string CurrentUsername => _shellVm.Session?.User ?? string.Empty;

    public bool IsSeries1812 => _vm.IsSeries1812;
    public bool SupportsHiddenDirectory => _vm.SupportsHiddenDirectory;
    public bool SupportsTracker => _vm.SupportsTracker;
    public bool SupportsElevators => _vm.SupportsElevators;
    public bool SupportsMemPlus => _vm.SupportsMemPlus;
    public bool SupportsApb => _vm.SupportsApb;
    public bool ShowTrackerCard => _vm.SupportsTracker || (_vm.Prefs?.Tracker?.Enabled == true);
    public string TrackerCardDescription => !_vm.SupportsTracker && (_vm.Prefs?.Tracker?.Enabled == true)
        ? "Tracker is not supported by this board profile. Turning it off disables it until the profile supports Tracker."
        : "Enable Additional Relays switches on the Live Relays page (not for 1834).";
    public string ProfileMismatchNotice => _vm.ProfileMismatchNotice ?? string.Empty;
    public bool HasProfileMismatchNotice => !string.IsNullOrWhiteSpace(_vm.ProfileMismatchNotice);
    public bool ShowBoardModelSelector => _gateBoardModelValues.Count > 1;
    public bool ShowBoardRevisionSelector => !string.IsNullOrWhiteSpace(_selectedGateBoardModel) && _vm.BoardRevisions.Count > 0;
    public string SystemFamilyDisplayLabel => _vm.SystemFamily switch
    {
        SystemFamilies.Series1812 => "DoorKing 1812",
        SystemFamilies.Series4e => "Series 4E",
        SystemFamilies.Series30 => "Series 30",
        var other => other,
    };
    public string BoardSummaryText => _vm.BoardSummaryText;
    public string BoardFirmwareNoticeText => _vm.BoardFirmwareNoticeText;
    public bool HasBoardFirmwareNotice => !string.IsNullOrWhiteSpace(_vm.BoardFirmwareNoticeText);
    public bool ShowSystemFamilyCard => _vm.IsSeries1812 || SystemFamilies.IsSeries4e(_vm.SystemFamily) || _vm.BoardInfo is not null;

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
    public bool IsGateSerialBaudEnabled => !IsBusy && _gateSerialBaudOptions.Count > 0;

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
                OnPropertyChanged(nameof(IsGateSerialBaudEnabled));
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

    public string LocalSerialMasterCodeNote { get; } = ConnTypeHelper.LocalSerialMasterCodeError;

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
        string.IsNullOrWhiteSpace(_vm.LiveRelaysUnavailableNote)
            ? string.Empty
            : "Buzz Me In is unavailable: " + _vm.LiveRelaysUnavailableNote;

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
        _vm.ApplyOpenableRelays(openableRelays);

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
        _vm.PendingShareInvites.CollectionChanged += OnGateUsersCollectionChanged;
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
        _vm.PendingShareInvites.CollectionChanged -= OnGateUsersCollectionChanged;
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
            nameof(SystemSettingsViewModel.RelayHolds) => SyncFlags.RelayHolds,
            nameof(SystemSettingsViewModel.BoardModels)
                or nameof(SystemSettingsViewModel.BoardRevisions) => SyncFlags.BoardProfileOptions,
            nameof(SystemSettingsViewModel.GateLogin)
                or nameof(SystemSettingsViewModel.MatchedGate)
                or nameof(SystemSettingsViewModel.ProfileMismatchNotice)
                or nameof(SystemSettingsViewModel.SupportsMemPlus)
                or nameof(SystemSettingsViewModel.SystemFamily)
                or nameof(SystemSettingsViewModel.IsSeries1812)
                or nameof(SystemSettingsViewModel.SupportsTracker)
                or nameof(SystemSettingsViewModel.SupportsHiddenDirectory) => SyncFlags.GateLogin | SyncFlags.Bridges,
            nameof(SystemSettingsViewModel.Transports)
                or nameof(SystemSettingsViewModel.AvailableSerialBauds) => SyncFlags.ConnTypeOptions | SyncFlags.Bridges,
            nameof(SystemSettingsViewModel.SupportsApb)
                or nameof(SystemSettingsViewModel.SupportsElevators)
                or nameof(SystemSettingsViewModel.AreaCodeModes) => SyncFlags.PrefsGateConfig,
            nameof(SystemSettingsViewModel.Prefs) =>
                SyncFlags.PrefsGeneral | SyncFlags.PrefsPortal | SyncFlags.PrefsGateConfig | SyncFlags.Cameras | SyncFlags.RelayHolds,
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

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
