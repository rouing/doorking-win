using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;

namespace Doorking.WinUI.Views;

public sealed class GateUserDisplayItem : IEquatable<GateUserDisplayItem>
{
    public GateUserDisplayItem(GateUserDto user, bool canEdit)
    {
        User = user ?? throw new ArgumentNullException(nameof(user));
        CanEdit = canEdit;
        ContactLine = XamlHelpers.FormatGateUserContact(user.Email, user.PendingEmail, user.Phone);
        SsoBadgeText = XamlHelpers.FormatSsoBadge(user.SsoProviders);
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
        hash.Add(MfaBadgeText, StringComparer.Ordinal);
        hash.Add(PortalUnitsLine, StringComparer.Ordinal);
        hash.Add(LastSignInLine, StringComparer.Ordinal);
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
        PortalSection = PrefsPortal | Reports | Requests,
        GateConfigSection = PrefsGateConfig,
        CamerasSection = Cameras | CameraTest,
        IntegrationsSection = ApiKeys | Webhooks,
        All = Status | GateLogin | PrefsGeneral | PrefsPortal | PrefsGateConfig | Cameras | CameraTest
            | GateUsers | ApiKeys | Webhooks | Reports | Requests | ExtraRecipients,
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
    private bool _portalEnabled;
    private bool _portalBuzzEnabled;
    private bool _portalRequirePasskeyForBuzz;
    private bool _portalShowSnapshots = true;
    private bool _portalAllowRequests = true;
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

    public SystemSettingsControl()
    {
        var services = App.CurrentApp.Services;
        _shellVm = services.GetRequiredService<AppShellViewModel>();
        _vm = services.GetRequiredService<SystemSettingsViewModel>();
        _dialogService = services.GetRequiredService<DialogService>();
        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? GateDataDeleted;
    public event EventHandler? GateDataRefreshRequested;

    public ObservableCollection<GateUserDisplayItem> GateUserItems { get; } = [];
    public ObservableCollection<ApiKeyInfoDto> ApiKeyItems { get; } = [];
    public ObservableCollection<WebhookInfoDto> WebhookItems { get; } = [];
    public ObservableCollection<SuspiciousReportDto> PendingReports { get; } = [];
    public ObservableCollection<ResidentRequestDto> PendingRequests { get; } = [];
    public ObservableCollection<CameraTestChannelResultDto> CameraTestResults { get; } = [];
    public ObservableCollection<AlertExtraRecipientDisplayItem> ExtraRecipientItems { get; } = [];

    private bool IsAdmin =>
        string.Equals(_shellVm.ActiveGate?.Role, "admin", StringComparison.OrdinalIgnoreCase);

    private string CurrentUsername => _shellVm.Session?.User ?? string.Empty;

    public bool IsGeneralSection => string.Equals(_activeSection, "general", StringComparison.Ordinal);
    public bool IsPortalSection => string.Equals(_activeSection, "portal", StringComparison.Ordinal);
    public bool IsGateConfigSection => string.Equals(_activeSection, "gateconfig", StringComparison.Ordinal);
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
        await _vm.LoadAsync(gatePhone);
        ApplySync(SyncFlags.All, forceRebuild: true);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.GateDataRefreshRequested += OnVmGateDataRefreshRequested;
        _shellVm.PropertyChanged += OnShellVmPropertyChanged;
        _vm.GateUsers.CollectionChanged += OnGateUsersCollectionChanged;
        _vm.ApiKeys.CollectionChanged += OnApiKeysCollectionChanged;
        _vm.Webhooks.CollectionChanged += OnWebhooksCollectionChanged;
        _vm.SuspiciousReports.CollectionChanged += OnReportsCollectionChanged;
        _vm.ResidentRequests.CollectionChanged += OnRequestsCollectionChanged;
        _vm.ExtraRecipients.CollectionChanged += OnExtraRecipientsCollectionChanged;
        ApplySync(SyncFlags.All, forceRebuild: false);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.GateDataRefreshRequested -= OnVmGateDataRefreshRequested;
        _shellVm.PropertyChanged -= OnShellVmPropertyChanged;
        _vm.GateUsers.CollectionChanged -= OnGateUsersCollectionChanged;
        _vm.ApiKeys.CollectionChanged -= OnApiKeysCollectionChanged;
        _vm.Webhooks.CollectionChanged -= OnWebhooksCollectionChanged;
        _vm.SuspiciousReports.CollectionChanged -= OnReportsCollectionChanged;
        _vm.ResidentRequests.CollectionChanged -= OnRequestsCollectionChanged;
        _vm.ExtraRecipients.CollectionChanged -= OnExtraRecipientsCollectionChanged;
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

    private void OnVmGateDataRefreshRequested(object? sender, EventArgs e) =>
        UiDispatcherHelper.RunOnUi(
            DispatcherQueue,
            () => GateDataRefreshRequested?.Invoke(this, EventArgs.Empty),
            "SystemSettingsControl.GateDataRefreshRequested");

    private void OnShellVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppShellViewModel.ActiveGate) or nameof(AppShellViewModel.Session))
        {
            ScheduleSync(SyncFlags.GateUsers | SyncFlags.PrefsGateConfig);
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
            nameof(SystemSettingsViewModel.GateLogin) => SyncFlags.GateLogin,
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
            DksLoginDescription = login.DksPasswordSet
                ? "DKS Cloud password is stored on the server."
                : "No DKS Cloud password is currently stored.";
            DksPasswordPlaceholder = login.DksPasswordSet
                ? "Password set (leave blank to keep)"
                : "Enter DKS password";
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
            var userItems = _vm.Snapshot(_vm.GateUsers)
                .Select(u => new GateUserDisplayItem(
                    u,
                    isAdmin && !string.Equals(u.Username, currentUser, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            UiDispatcherHelper.SyncCollection(GateUserItems, userItems);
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
        var openable = RelayHelper.GetOpenableRelays(_vm.Prefs?.Tracker);
        var labels = _vm.Prefs?.RelayLabels;
        var relaysPart = string.Join(
            '|',
            openable.Select(r => $"{r}={RelayHelper.GetRelayLabel(r, labels)}:{(_selectedPortalBuzzRelays.Contains(r) ? 1 : 0)}"));
        return relaysPart;
    }

    private string BuildCameraChannelsSignature(IReadOnlyList<CameraChannelDto>? channels)
    {
        var openable = RelayHelper.GetOpenableRelays(_vm.Prefs?.Tracker);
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

        var openableRelays = RelayHelper.GetOpenableRelays(_vm.Prefs?.Tracker);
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
        var openable = RelayHelper.GetOpenableRelays(_vm.Prefs?.Tracker);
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
            var user = DksUser.Trim();
            if (string.IsNullOrWhiteSpace(user))
            {
                ErrorText = "DKS Cloud username is required.";
                return;
            }

            var request = new GateLoginUpdateRequest(
                dksUser: user,
                dksPassword: DksPasswordBox.Password,
                masterCode: MasterCodePasswordBox.Password.Trim());

            await _vm.SaveGateLoginAsync(request);
            if (string.IsNullOrWhiteSpace(_vm.ErrorMessage))
            {
                DksPasswordBox.Password = string.Empty;
                MasterCodePasswordBox.Password = string.Empty;
            }

            ApplySync(SyncFlags.Status | SyncFlags.GateLogin, forceRebuild: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnSaveGateLoginClick");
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
                    activeDialog = dialog;
                    return dialog;
                });

            if (result == ContentDialogResult.Primary)
            {
                var selectedRole = (roleCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? user.Role;
                var trimmedEmail = (emailBox.Text ?? string.Empty).Trim();
                var trimmedPhone = (phoneBox.Text ?? string.Empty).Trim();

                var nextRole = !string.Equals(selectedRole, user.Role, StringComparison.OrdinalIgnoreCase)
                    ? selectedRole
                    : null;
                var nextEmail = !string.Equals(trimmedEmail, user.Email ?? string.Empty, StringComparison.Ordinal)
                    ? trimmedEmail
                    : null;
                var nextPhone = !string.Equals(trimmedPhone, user.Phone ?? string.Empty, StringComparison.Ordinal)
                    ? trimmedPhone
                    : null;

                if (nextRole is null && nextEmail is null && nextPhone is null)
                {
                    return;
                }

                await _vm.UpdateGateUserAsync(
                    user.Username,
                    new UpdateGateUserRequest(nextRole, nextEmail, nextPhone));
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
            var openableSet = new HashSet<int>(RelayHelper.GetOpenableRelays(_vm.Prefs?.Tracker));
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
