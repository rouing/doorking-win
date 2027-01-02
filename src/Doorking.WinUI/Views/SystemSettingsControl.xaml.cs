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
        DkCloud = 1 << 21,
        GateConfigCaps = 1 << 22,
        CameraStatus = 1 << 23,
        CameraRelays = 1 << 24,
        PortalSection = PrefsPortal | Reports | Requests,
        GateConfigSection = PrefsGateConfig,
        CamerasSection = Cameras | CameraStatus | CameraRelays | CameraTest,
        IntegrationsSection = ApiKeys | Webhooks,
        All = Status | GateLogin | BoardProfileOptions | PrefsGeneral | PrefsPortal | PrefsGateConfig | Cameras | CameraStatus | CameraRelays | CameraTest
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
    private GateResources? _lastSyncedCameraOwner;
    private CameraSettingsDto? _lastSyncedCameras;
    private bool _lastSyncedHasLoadedCameras;
    private bool _isSyncingForms;
    private bool _isBusy;
    private string _dksLoginDescription = "Configure DoorKing DKS Cloud login credentials.";
    private string _dksPasswordPlaceholder = "Enter new DKS password";
    private string _connTypeHelpText = string.Empty;
    private IReadOnlyList<ConnTypeOption> _gateConnTypeOptions = [];
    private List<string> _gateBoardModelValues = [];
    private List<string> _gateBoardRevisionValues = [];
    private IReadOnlyList<int> _gateSerialBaudOptions = [];
    private List<int?> _gateSerialBaudItemValues = [];
    private readonly List<Button> _relayHoldRemoveButtons = [];
    private bool _isSyncingGateConnType;
    private bool _isSyncingGateProfile;
    private string _netPortHintText = ConnTypeHelper.FormatAllowedPortsHint(null);
    private bool _liveRelaysSupported = true;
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
    private bool _showDormantHubSlugNotice;
    private string _dormantHubSlugNoticeText = string.Empty;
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
    private GateResources? _lastSyncedEmailOwner;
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
    /// <summary>Raised with the gate's phone number after its data was deleted.</summary>
    public event EventHandler<string>? GateDataDeleted;
    public event EventHandler? GateDataRefreshRequested;

    public event EventHandler? CameraDataChanged;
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
    public bool ShowElevatorsHiddenHint => _vm.ShowElevatorsHiddenHint;
    public bool SupportsDirDigits => _vm.SupportsDirDigits;
    public bool SupportsMemPlus => _vm.SupportsMemPlus;

    private bool _isSyncingGateLogin;
    private bool _isSyncingDkCloud;
    private bool _isSyncingGateSerialBaud;
    private readonly List<string> _dkCloudSystemIds = [];

    private bool HasUnsavedDkCloudBindingInputs => _vm.LoginDraft.HasUnsavedBindingInputs;

    public bool CanSaveGateLogin => !IsBusy && _vm.LoginResource.HasBaseline;

    public bool CanSavePrefs => !IsBusy && _vm.HasPrefsBaseline;

    public bool CanSelectDkCloudSystem => !IsBusy && HasDkCloudSystems;

    public bool ShowDkCloudSection =>
        IsGateLoginEditable
        && (_vm.DkCloudEnabled || _vm.CanEnableOrDiscoverSelectedDkCloud);

    public bool CanToggleDkCloud =>
        !IsBusy && (_vm.CanEnableOrDiscoverSelectedDkCloud || _vm.DkCloudEnabled);

    public bool DkCloudDraftEnabled
    {
        get => _vm.LoginDraft.DkCloudEnabled;
        set
        {
            if (_isSyncingDkCloud || _isSyncingGateLogin || _vm.LoginDraft.DkCloudEnabled == value)
            {
                return;
            }

            _vm.LoginDraft.SetDkCloudEnabled(value);
            if (!value)
            {
                _vm.ClearDkCloudDiscovery();
                RebuildDkCloudSystemItems();
            }

            OnPropertyChanged();
            NotifyDkCloudPropertiesChanged();
        }
    }

    public bool ShowDkCloudPicker =>
        ShowDkCloudSection
        && _vm.LoginDraft.DkCloudEnabled
        && _vm.CanEnableOrDiscoverSelectedDkCloud;

    public bool CanFindDkCloudSystems =>
        !IsBusy
        && !_vm.IsDiscoveringDkCloud
        && !_vm.IsCheckingSelectedConnTypeCaps
        && !HasUnsavedDkCloudBindingInputs
        && _vm.CanEnableOrDiscoverSelectedDkCloud;

    public bool HasDkCloudSystems => _dkCloudSystemIds.Count > 0;

    public string DkCloudDiscoverError =>
        !string.IsNullOrWhiteSpace(_vm.SelectedConnTypeCapsError)
            ? _vm.SelectedConnTypeCapsError!
            : (_vm.DkCloudDiscoverError ?? string.Empty);

    public bool HasDkCloudDiscoverError => !string.IsNullOrWhiteSpace(DkCloudDiscoverError);

    public string SelectedConnTypeCapsError => _vm.SelectedConnTypeCapsError ?? string.Empty;

    public bool HasSelectedConnTypeCapsError => !string.IsNullOrWhiteSpace(SelectedConnTypeCapsError);

    public bool HasLoadedOpenableRelays => _vm.HasLoadedOpenableRelays;

    public string LoginBaselineError => _vm.LoginBaselineError ?? string.Empty;

    public bool HasLoginBaselineError => !string.IsNullOrWhiteSpace(LoginBaselineError);

    public string PrefsLoadError => _vm.PrefsLoadError ?? string.Empty;

    public bool HasPrefsLoadError => !string.IsNullOrWhiteSpace(PrefsLoadError);

    public bool ShowLeavingDkCloudWarning =>
        _vm.DkCloudEnabled && _vm.SelectedConnTypeSupportsDkCloud == false;

    public static string LeaveSupportedConnTypeWarning => DkCloudHelper.LeaveSupportedConnTypeWarning;

    public string DkCloudStatusText =>
        HasUnsavedDkCloudBindingInputs
            ? "Save your DKS System Phone or Master Code first before finding systems."
            : _vm.DkCloudEnabled && !string.IsNullOrWhiteSpace(_vm.DkCloudEntrySystemId)
                ? $"Connected to DK Cloud entry system {_vm.DkCloudEntrySystemId}."
                : "Send Series 30 edits through DK Cloud. Pulls and live relays stay on SOAP.";

    private void NotifyDkCloudPropertiesChanged()
    {
        OnPropertyChanged(nameof(ShowDkCloudSection));
        OnPropertyChanged(nameof(CanToggleDkCloud));
        OnPropertyChanged(nameof(ShowDkCloudPicker));
        OnPropertyChanged(nameof(CanFindDkCloudSystems));
        OnPropertyChanged(nameof(HasDkCloudSystems));
        OnPropertyChanged(nameof(DkCloudDiscoverError));
        OnPropertyChanged(nameof(HasDkCloudDiscoverError));
        OnPropertyChanged(nameof(SelectedConnTypeCapsError));
        OnPropertyChanged(nameof(HasSelectedConnTypeCapsError));
        OnPropertyChanged(nameof(LoginBaselineError));
        OnPropertyChanged(nameof(HasLoginBaselineError));
        OnPropertyChanged(nameof(CanSelectDkCloudSystem));
        OnPropertyChanged(nameof(CanSaveGateLogin));
        OnPropertyChanged(nameof(ShowLeavingDkCloudWarning));
        OnPropertyChanged(nameof(DkCloudStatusText));
    }

    private void InvalidateDkCloudDiscovery()
    {
        if (_isSyncingDkCloud || _isSyncingForms || _isSyncingGateLogin || _isSyncingGateConnType)
        {
            return;
        }

        _vm.ClearDkCloudDiscovery();
        RebuildDkCloudSystemItems();
        NotifyDkCloudPropertiesChanged();
    }

    private void RebuildDkCloudSystemItems()
    {
        if (DkCloudSystemComboBox is null)
        {
            return;
        }

        _isSyncingDkCloud = true;
        try
        {
            _dkCloudSystemIds.Clear();
            DkCloudSystemComboBox.Items.Clear();
            foreach (var sys in _vm.DkCloudSystems)
            {
                _dkCloudSystemIds.Add(sys.Id);
                DkCloudSystemComboBox.Items.Add(DkCloudHelper.FormatDiscoverSystemLabel(sys));
            }

            var targetId = _vm.SelectedDkCloudSystemId;
            DkCloudSystemComboBox.SelectedIndex = !string.IsNullOrWhiteSpace(targetId)
                ? _dkCloudSystemIds.IndexOf(targetId)
                : -1;
        }
        finally
        {
            _isSyncingDkCloud = false;
        }

        OnPropertyChanged(nameof(HasDkCloudSystems));
        OnPropertyChanged(nameof(CanSelectDkCloudSystem));
    }
    public bool SupportsApb => _vm.SupportsApb;
    public bool ShowTrackerCard => _vm.SupportsTracker || (_vm.Prefs?.Tracker?.Enabled == true);
    public string TrackerCardDescription => !_vm.SupportsTracker && (_vm.Prefs?.Tracker?.Enabled == true)
        ? "Tracker is not supported by this board profile. Turning it off disables it until the profile supports Tracker."
        : "Enable Additional Relays switches on the Live Relays page (not for 1834).";
    public string ProfileMismatchNotice => _vm.ProfileMismatchNotice ?? string.Empty;
    public bool HasProfileMismatchNotice => !string.IsNullOrWhiteSpace(_vm.ProfileMismatchNotice);
    public bool ShowBoardModelSelector => _gateBoardModelValues.Count > 1;
    public bool ShowBoardRevisionSelector => !string.IsNullOrWhiteSpace(_vm.LoginDraft.BoardModel) && _vm.BoardRevisions.Count > 0;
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

    public bool CanAddDeviceAssociation => !IsBusy && _vm.GetEffectiveDeviceAssociations().Count < SystemSettingsViewModel.MaxDeviceAssociations;
    public bool CanAddCameraChannel => !IsBusy && _cameraChannelDrafts.Count < 8;
    public bool CanTestOrDeleteCameras => !IsBusy && _vm.Cameras is not null;

    public bool CanSaveCameras => !IsBusy && _vm.CanSaveCameras;

    public bool HasCamerasLoadError => _vm.HasCamerasLoadError;

    public string CamerasLoadErrorText => _vm.CamerasLoadError ?? string.Empty;

    private async void OnRetryCamerasLoadClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (await _vm.RefreshCamerasAsync())
            {
                ApplySync(SyncFlags.Status | SyncFlags.Cameras, forceRebuild: true);
            }
        }, msg => ErrorText = msg, "SystemSettingsControl.OnRetryCamerasLoadClick");
    }
    public bool IsRepeatedDeniedRuleEditable => !IsBusy && RepeatedDeniedEnabled;
    public bool CanAddExtraRecipient => !IsBusy && ExtraRecipientItems.Count < SystemSettingsViewModel.MaxExtraAlertRecipients;
    public bool IsGateSerialBaudEnabled => !IsBusy && _gateSerialBaudOptions.Count > 0;

    public bool RepeatedDeniedEnabled
    {
        get => _vm.GetEffectiveAlertRuleEnabled();
        set
        {
            if (_isSyncingForms || _vm.GetEffectiveAlertRuleEnabled() == value)
            {
                return;
            }

            _vm.SetAlertRuleField("repeatedDenied.enabled", value.ToString());
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsRepeatedDeniedRuleEditable));
        }
    }

    public double RepeatedDeniedThreshold
    {
        get => _vm.GetEffectiveAlertRuleThreshold();
        set
        {
            if (_isSyncingForms)
            {
                return;
            }

            var next = double.IsNaN(value) ? 3 : value;
            var clamped = Math.Clamp(
                (int)Math.Round(next),
                SystemSettingsViewModel.MinRepeatedDeniedThreshold,
                SystemSettingsViewModel.MaxRepeatedDeniedThreshold);
            if (_vm.GetEffectiveAlertRuleThreshold() == clamped)
            {
                if (double.IsNaN(value) || value != clamped)
                {
                    OnPropertyChanged();
                }

                return;
            }

            _vm.SetAlertRuleField("repeatedDenied.threshold", clamped.ToString(CultureInfo.InvariantCulture));
            OnPropertyChanged();
        }
    }

    public double RepeatedDeniedWindowMinutes
    {
        get => _vm.GetEffectiveAlertRuleWindowMinutes();
        set
        {
            if (_isSyncingForms)
            {
                return;
            }

            var next = double.IsNaN(value) ? 10 : value;
            var clamped = Math.Clamp(
                (int)Math.Round(next),
                SystemSettingsViewModel.MinRepeatedDeniedWindowMinutes,
                SystemSettingsViewModel.MaxRepeatedDeniedWindowMinutes);
            if (_vm.GetEffectiveAlertRuleWindowMinutes() == clamped)
            {
                if (double.IsNaN(value) || value != clamped)
                {
                    OnPropertyChanged();
                }

                return;
            }

            _vm.SetAlertRuleField("repeatedDenied.windowMinutes", clamped.ToString(CultureInfo.InvariantCulture));
            OnPropertyChanged();
        }
    }

    public string GateConfigSiteName
    {
        get => _vm.GetEffectiveGateConfigField("siteName", string.Empty);
        set
        {
            if (_isSyncingForms)
            {
                return;
            }

            var next = value ?? string.Empty;
            if (string.Equals(_vm.GetEffectiveGateConfigField("siteName", string.Empty), next, StringComparison.Ordinal))
            {
                return;
            }

            _vm.SetGateConfigField("siteName", next);
        }
    }

    public string GateConfigSiteNamePlaceholder =>
        string.IsNullOrWhiteSpace(_shellVm.Session?.Defaults?.SiteName)
            ? "Site display name"
            : _shellVm.Session.Defaults.SiteName;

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
                OnPropertyChanged(nameof(CanSaveCameras));
                OnPropertyChanged(nameof(IsRepeatedDeniedRuleEditable));
                OnPropertyChanged(nameof(CanAddExtraRecipient));
                OnPropertyChanged(nameof(IsGateSerialBaudEnabled));
                OnPropertyChanged(nameof(CanToggleDkCloud));
                OnPropertyChanged(nameof(CanFindDkCloudSystems));
                OnPropertyChanged(nameof(CanSaveGateLogin));
                OnPropertyChanged(nameof(CanEditAutoSendReroll));
                OnPropertyChanged(nameof(CanEditAutoSendVisibility));
            }
        }
    }

    public string DksUser
    {
        get => _vm.LoginDraft.DksUser;
        set
        {
            if (_isSyncingGateLogin)
            {
                return;
            }

            var next = value ?? string.Empty;
            if (string.Equals(_vm.LoginDraft.DksUser, next, StringComparison.Ordinal))
            {
                return;
            }

            _vm.LoginDraft.SetDksUser(next);
            InvalidateDkCloudDiscovery();
        }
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

    public bool CanEditAutoSendReroll => !IsBusy && _vm.CanEditAutoSendReroll;

    public bool CanEditAutoSendVisibility => !IsBusy && _vm.CanEditAutoSendVisibility;

    public bool PortalEnabled
    {
        get => _vm.GetEffectivePortalBool("enabled");
        set
        {
            if (_isSyncingForms || _vm.GetEffectivePortalBool("enabled") == value)
            {
                return;
            }

            _vm.SetPortalField("enabled", value.ToString());
            OnPropertyChanged();
        }
    }

    public string ConnTypeHelpText
    {
        get => _connTypeHelpText;
        private set => SetField(ref _connTypeHelpText, value ?? string.Empty);
    }

    public bool IsSoapLinkSelected =>
        IsGateLoginEditable && !ConnTypeHelper.IsDirect(_vm.LoginDraft.ConnType) && !ConnTypeHelper.IsClient(_vm.LoginDraft.ConnType);

    public bool IsTcpLinkSelected => IsGateLoginEditable && _vm.LoginDraft.ConnType == ConnTypes.NetworkTcp;

    public bool IsSerialLinkSelected => IsGateLoginEditable && _vm.LoginDraft.ConnType == ConnTypes.Rs232;

    public bool IsClientLinkSelected => IsGateLoginEditable && ConnTypeHelper.IsClient(_vm.LoginDraft.ConnType);

    public bool IsBaudRateVisible => IsSerialLinkSelected || IsClientLinkSelected;

    public bool IsMasterCodeEditable => IsGateLoginEditable && !ConnTypeHelper.IsClient(_vm.LoginDraft.ConnType);

    public string LocalSerialMasterCodeNote { get; } = ConnTypeHelper.LocalSerialMasterCodeError;

    public string GateDksPhone
    {
        get => _vm.LoginDraft.DksPhone;
        set
        {
            if (_isSyncingGateLogin)
            {
                return;
            }

            var next = value ?? string.Empty;
            if (string.Equals(_vm.LoginDraft.DksPhone, next, StringComparison.Ordinal))
            {
                return;
            }

            _vm.LoginDraft.SetDksPhone(next);
            InvalidateDkCloudDiscovery();
        }
    }

    public string GateNetHost
    {
        get => _vm.LoginDraft.NetHost;
        set
        {
            if (_isSyncingGateLogin)
            {
                return;
            }

            var next = value ?? string.Empty;
            if (string.Equals(_vm.LoginDraft.NetHost, next, StringComparison.Ordinal))
            {
                return;
            }

            _vm.LoginDraft.SetNetHost(next);
        }
    }

    public double GateNetPort
    {
        get => _vm.LoginDraft.NetPort ?? Series1812Helper.DefaultNetPort(_vm.SystemFamily);
        set
        {
            if (_isSyncingGateLogin)
            {
                return;
            }

            var next = double.IsNaN(value)
                ? Series1812Helper.DefaultNetPort(_vm.SystemFamily)
                : Math.Clamp((int)Math.Round(value), 1, 65535);
            if (_vm.LoginDraft.NetPort == next)
            {
                if (double.IsNaN(value) || value != next)
                {
                    OnPropertyChanged();
                }

                return;
            }

            _vm.LoginDraft.SetNetPort(next);
            OnPropertyChanged();
        }
    }

    public string GateSerialDevice
    {
        get => _vm.LoginDraft.SerialDevice;
        set
        {
            if (_isSyncingGateLogin)
            {
                return;
            }

            var next = value ?? string.Empty;
            if (string.Equals(_vm.LoginDraft.SerialDevice, next, StringComparison.Ordinal))
            {
                return;
            }

            _vm.LoginDraft.SetSerialDevice(next);
        }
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
        get => _vm.GetEffectivePortalBool("buzzEnabled");
        set
        {
            if (_isSyncingForms || _vm.GetEffectivePortalBool("buzzEnabled") == value)
            {
                return;
            }

            _vm.SetPortalField("buzzEnabled", value.ToString());
            OnPropertyChanged();
        }
    }

    public bool PortalRequirePasskeyForBuzz
    {
        get => _vm.GetEffectivePortalBool("requirePasskeyForBuzz");
        set
        {
            if (_isSyncingForms || _vm.GetEffectivePortalBool("requirePasskeyForBuzz") == value)
            {
                return;
            }

            _vm.SetPortalField("requirePasskeyForBuzz", value.ToString());
            OnPropertyChanged();
        }
    }

    public bool PortalShowSnapshots
    {
        get => _vm.GetEffectivePortalBool("showSnapshots");
        set
        {
            if (_isSyncingForms || _vm.GetEffectivePortalBool("showSnapshots") == value)
            {
                return;
            }

            _vm.SetPortalField("showSnapshots", value.ToString());
            OnPropertyChanged();
        }
    }

    public bool PortalAllowRequests
    {
        get => _vm.GetEffectivePortalBool("allowRequests");
        set
        {
            if (_isSyncingForms || _vm.GetEffectivePortalBool("allowRequests") == value)
            {
                return;
            }

            _vm.SetPortalField("allowRequests", value.ToString());
            OnPropertyChanged();
        }
    }

    public bool PortalAllowSocialLogin
    {
        get => _vm.GetEffectivePortalBool("allowSocialLogin");
        set
        {
            if (_isSyncingForms || _vm.GetEffectivePortalBool("allowSocialLogin") == value)
            {
                return;
            }

            _vm.SetPortalField("allowSocialLogin", value.ToString());
            OnPropertyChanged();
        }
    }

    public bool PortalAutoSendReroll
    {
        get => _vm.GetEffectivePortalBool("autoSendReroll");
        set
        {
            if (_isSyncingForms || _vm.GetEffectivePortalBool("autoSendReroll") == value)
            {
                return;
            }

            _vm.SetPortalField("autoSendReroll", value.ToString());
            OnPropertyChanged();
        }
    }

    public bool PortalAutoSendVisibility
    {
        get => _vm.GetEffectivePortalBool("autoSendVisibility");
        set
        {
            if (_isSyncingForms || _vm.GetEffectivePortalBool("autoSendVisibility") == value)
            {
                return;
            }

            _vm.SetPortalField("autoSendVisibility", value.ToString());
            OnPropertyChanged();
        }
    }

    public double PortalMaxRerollsPerDay
    {
        get => _vm.GetEffectivePortalInt("maxRerollsPerDay", 2);
        set
        {
            if (_isSyncingForms)
            {
                return;
            }

            var next = double.IsNaN(value) ? 0 : value;
            var clamped = Math.Clamp((int)Math.Round(next), 0, 10);
            if (_vm.GetEffectivePortalInt("maxRerollsPerDay", 2) == clamped)
            {
                if (double.IsNaN(value) || value != clamped)
                {
                    OnPropertyChanged();
                }

                return;
            }

            _vm.SetPortalField("maxRerollsPerDay", clamped.ToString(CultureInfo.InvariantCulture));
            OnPropertyChanged();
        }
    }

    public string LoginDroppedEditsNotice => _vm.LoginDroppedEditsNotice ?? string.Empty;
    public bool HasLoginDroppedEditsNotice => !string.IsNullOrWhiteSpace(_vm.LoginDroppedEditsNotice);
    public string AlertsDroppedEditsNotice => _vm.AlertsDroppedEditsNotice ?? string.Empty;
    public bool HasAlertsDroppedEditsNotice => !string.IsNullOrWhiteSpace(_vm.AlertsDroppedEditsNotice);
    public string DeviceAssociationDroppedEditsNotice => _vm.DeviceAssociationDroppedEditsNotice ?? string.Empty;
    public bool HasDeviceAssociationDroppedEditsNotice => !string.IsNullOrWhiteSpace(_vm.DeviceAssociationDroppedEditsNotice);
    public string PortalDroppedEditsNotice => _vm.PortalDroppedEditsNotice ?? string.Empty;
    public bool HasPortalDroppedEditsNotice => !string.IsNullOrWhiteSpace(_vm.PortalDroppedEditsNotice);

    private void OnLoginDroppedEditsClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.DismissLoginDroppedEditsNotice();
        OnPropertyChanged(nameof(LoginDroppedEditsNotice));
        OnPropertyChanged(nameof(HasLoginDroppedEditsNotice));
    }

    private void OnAlertsDroppedEditsClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.DismissAlertsDroppedEditsNotice();
        OnPropertyChanged(nameof(AlertsDroppedEditsNotice));
        OnPropertyChanged(nameof(HasAlertsDroppedEditsNotice));
    }

    private void OnDeviceAssociationDroppedEditsClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.DismissDeviceAssociationDroppedEditsNotice();
        OnPropertyChanged(nameof(DeviceAssociationDroppedEditsNotice));
        OnPropertyChanged(nameof(HasDeviceAssociationDroppedEditsNotice));
    }

    private void OnPortalDroppedEditsClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.DismissPortalDroppedEditsNotice();
        OnPropertyChanged(nameof(PortalDroppedEditsNotice));
        OnPropertyChanged(nameof(HasPortalDroppedEditsNotice));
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

        if (string.Equals(_loadedPhone, gatePhone, StringComparison.Ordinal)
            && _vm.IsLoadedForGate(gatePhone))
        {
            return;
        }

        _loadedPhone = gatePhone;
        _vm.ApplySessionContext(_shellVm.Session);
        _vm.ApplyGateBranding(_shellVm.ActiveGate);
        await _vm.LoadAsync(gatePhone);
        ApplySync(SyncFlags.All, forceRebuild: true);
    }

    public async Task ReloadGateLoginBaselineAsync(string gatePhone)
    {
        if (string.IsNullOrWhiteSpace(gatePhone)
            || !string.Equals(_loadedPhone, gatePhone, StringComparison.Ordinal))
        {
            return;
        }

        await Task.WhenAll(_vm.RefreshGateLoginOnlyAsync(), _vm.RefreshPrefsOnlyAsync());
        ApplySync(
            SyncFlags.Status | SyncFlags.GateLogin | SyncFlags.DkCloud | SyncFlags.PrefsGeneral | SyncFlags.ExtraRecipients | SyncFlags.PrefsPortal | SyncFlags.PrefsGateConfig,
            forceRebuild: false);
        NotifyDkCloudPropertiesChanged();
        _vm.SyncTargetCapabilitiesForCurrentTarget();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _vm.AttachResourceEvents();
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.GateDataRefreshRequested += OnVmGateDataRefreshRequested;
        _vm.CameraDataChanged += OnVmCameraDataChanged;
        _vm.BrandingChanged += OnVmBrandingChanged;
        _vm.LoginDraft.SecretsCleared += OnLoginDraftSecretsCleared;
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
        _vm.DetachResourceEvents();
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.GateDataRefreshRequested -= OnVmGateDataRefreshRequested;
        _vm.CameraDataChanged -= OnVmCameraDataChanged;
        _vm.BrandingChanged -= OnVmBrandingChanged;
        _vm.LoginDraft.SecretsCleared -= OnLoginDraftSecretsCleared;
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

    private void OnVmCameraDataChanged(object? sender, EventArgs e) =>
        UiDispatcherHelper.RunOnUi(
            DispatcherQueue,
            () => CameraDataChanged?.Invoke(this, EventArgs.Empty),
            "SystemSettingsControl.CameraDataChanged");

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
            var nextPhone = _shellVm.ActiveGate?.PhoneNumber;
            var gateChanged = !string.IsNullOrWhiteSpace(nextPhone)
                && !string.Equals(_loadedPhone, nextPhone, StringComparison.Ordinal);
            _vm.ApplySessionContext(_shellVm.Session);
            if (gateChanged)
            {
                ScheduleSync(SyncFlags.GateUsers | SyncFlags.PrefsGateConfig | SyncFlags.Branding | SyncFlags.GateSso | SyncFlags.CustomDomain | SyncFlags.GateEmail);
            }
            else
            {
                ScheduleSync(SyncFlags.GateUsers | SyncFlags.GateSso | SyncFlags.CustomDomain | SyncFlags.GateEmail | SyncFlags.DkCloud);
            }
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
                or nameof(SystemSettingsViewModel.GateEmailLoadError)
                or nameof(SystemSettingsViewModel.HasGateEmailLoadError)
                or nameof(SystemSettingsViewModel.HasLoadedGateEmail)
                or nameof(SystemSettingsViewModel.CanTestGateEmail)
                or nameof(SystemSettingsViewModel.CanResetGateEmail) => SyncFlags.GateEmail,
            nameof(SystemSettingsViewModel.CanSaveCameras)
                or nameof(SystemSettingsViewModel.CamerasLoadError)
                or nameof(SystemSettingsViewModel.HasCamerasLoadError) => SyncFlags.CameraStatus,
            nameof(SystemSettingsViewModel.HasLoadedCameras) => SyncFlags.Cameras,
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
                or nameof(SystemSettingsViewModel.HasLoadedCapabilities)
                or nameof(SystemSettingsViewModel.SupportsServerInitiated)
                or nameof(SystemSettingsViewModel.CanEditAutoSendReroll)
                or nameof(SystemSettingsViewModel.CanEditAutoSendVisibility)
                or nameof(SystemSettingsViewModel.SupportsHiddenDirectory) => SyncFlags.GateLogin | SyncFlags.Bridges | SyncFlags.PrefsPortal,
            nameof(SystemSettingsViewModel.LoginDraftVersion) => SyncFlags.GateLogin | SyncFlags.DkCloud,
            nameof(SystemSettingsViewModel.PortalDraftVersion) => SyncFlags.PrefsPortal,
            nameof(SystemSettingsViewModel.OpenableRelays)
                or nameof(SystemSettingsViewModel.HasLoadedOpenableRelays) => SyncFlags.PrefsPortal | SyncFlags.CameraRelays,
            nameof(SystemSettingsViewModel.AlertsDraftVersion) => SyncFlags.PrefsGeneral,
            nameof(SystemSettingsViewModel.GateConfigDraftVersion) => SyncFlags.PrefsGateConfig,
            nameof(SystemSettingsViewModel.IsDiscoveringDkCloud)
                or nameof(SystemSettingsViewModel.IsCheckingSelectedConnTypeCaps)
                or nameof(SystemSettingsViewModel.SelectedConnTypeSupportsDkCloud)
                or nameof(SystemSettingsViewModel.SelectedConnTypeCapsError)
                or nameof(SystemSettingsViewModel.CanEnableOrDiscoverSelectedDkCloud)
                or nameof(SystemSettingsViewModel.DkCloudDiscoverError)
                or nameof(SystemSettingsViewModel.LoginBaselineError) => SyncFlags.DkCloud,
            nameof(SystemSettingsViewModel.Transports)
                or nameof(SystemSettingsViewModel.AvailableSerialBauds)
                or nameof(SystemSettingsViewModel.IsBridgeClaimAssignChecked)
                or nameof(SystemSettingsViewModel.BridgeClaimAssignNotice) => SyncFlags.ConnTypeOptions | SyncFlags.Bridges,
            nameof(SystemSettingsViewModel.SupportsApb)
                or nameof(SystemSettingsViewModel.SupportsElevators)
                or nameof(SystemSettingsViewModel.SupportsDirDigits)
                or nameof(SystemSettingsViewModel.AreaCodeModes) => SyncFlags.GateConfigCaps,
            nameof(SystemSettingsViewModel.Prefs) =>
                SyncFlags.PrefsGeneral | SyncFlags.ExtraRecipients | SyncFlags.PrefsPortal | SyncFlags.PrefsGateConfig | SyncFlags.CameraRelays | SyncFlags.RelayHolds,
            nameof(SystemSettingsViewModel.AlertRecipientRowsVersion) => SyncFlags.ExtraRecipients,
            nameof(SystemSettingsViewModel.DeviceAssociationRowsVersion) => SyncFlags.PrefsGeneral,
            nameof(SystemSettingsViewModel.HasPrefsBaseline)
                or nameof(SystemSettingsViewModel.PrefsLoadError)
                or nameof(SystemSettingsViewModel.HasPrefsLoadError) => SyncFlags.Status,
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

    private void OnLoginDraftSecretsCleared() =>
        DispatcherQueue.TryEnqueue(() =>
        {
            _isSyncingGateLogin = true;
            try
            {
                if (DksPasswordBox is not null && string.IsNullOrEmpty(_vm.LoginDraft.DksPassword))
                {
                    DksPasswordBox.Password = string.Empty;
                }

                if (MasterCodePasswordBox is not null && string.IsNullOrEmpty(_vm.LoginDraft.MasterCode))
                {
                    MasterCodePasswordBox.Password = string.Empty;
                }
            }
            finally
            {
                _isSyncingGateLogin = false;
            }
        });

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.RefreshAsync();
            ApplySync(SyncFlags.All, forceRebuild: true);
            NotifyDkCloudPropertiesChanged();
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
