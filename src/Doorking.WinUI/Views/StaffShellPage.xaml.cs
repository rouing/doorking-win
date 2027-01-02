using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Doorking.Core.Domain;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;
using Windows.System;

namespace Doorking.WinUI.Views;

public sealed partial class StaffShellPage : Page, INotifyPropertyChanged
{
    [Flags]
    private enum VmDirtyFlags
    {
        None = 0,
        Status = 1 << 0,
        Residents = 1 << 1,
        Transactions = 1 << 2,
        Relays = 1 << 3,
        SendPreview = 1 << 4,
        Job = 1 << 5,
        PrefsAndMeta = 1 << 6,
        Details = 1 << 7,
        All = Status | Residents | Transactions | Relays | SendPreview | Job | PrefsAndMeta | Details,
    }

    private readonly AppShellViewModel _shellVm;
    private readonly StaffGateViewModel _vm;
    private readonly DoorkingApiClient _api;
    private readonly MediaPreviewService _mediaPreview;
    private readonly DialogService _dialogService;
    private readonly HashSet<string> _selectedDirectoryCodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly UiCoalescer _vmCoalescer = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _directorySearchDebounceTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _transactionSearchDebounceTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _fenceExpiryTimer;

    private int _dirtyVmFlags;
    private string _activePane = "residents";
    private bool _isLiveRelaysSettingsLoaded;
    private bool _isInsightsLoaded;
    private bool _isHistoryLoaded;
    private bool _isSchedulesLoaded;
    private bool _isBoardSettingsLoaded;
    private bool _isSystemSettingsLoaded;
    private bool _isAccountLoaded;
    private string _directoryTypeFilter = "Resident";
    private int _activityRangeDays = 7;
    private string _lastTraySignature = string.Empty;
    private string _directorySearchText = string.Empty;
    private string _transactionSearchText = string.Empty;
    private bool _showEmptySlots;
    private bool _isSyncingTrackerSwitches;
    private bool _isBusy;
    private bool _isLoadingOlderTransactions;
    private bool _isRelaysBusy;
    private bool _isSendPreviewBusy;
    private bool _hasUnsentOrPendingChanges;
    private bool _canOfferSend;
    private bool _canResetWorkingCopy;
    private bool _hasOlderTransactions;
    private bool _canLoadOlderTransactions;
    private bool _hasSendPreview;
    private string _bridgeUnsafeWarning = string.Empty;
    private string _clockWarningNote = string.Empty;
    private string _previewFenceNotice = string.Empty;
    private string _checkGateFirstNotice = string.Empty;
    private bool _canConfirmSend;
    private string _linkOfflineText = string.Empty;
    private bool _supportsServerInitiated;
    private string _serverInitiatedUnavailableNote = string.Empty;
    private bool _supportsLiveRelays;
    private string _liveRelaysUnavailableNote = ConnTypeHelper.LiveRelaysUnavailableNote;
    private string _fullImageSyncNote = string.Empty;
    private bool _hasConfiguredCameras;
    private string _gateDisplayName = "DoorKing Gate Manager";
    private string _gateSubtitle = string.Empty;
    private Uri? _gateLogoUri;
    private ImageSource? _gateLogoSource;
    private bool _gateLogoFailed;
    private bool _gateLogoIsBanner;
    private string _relaysStatusText = "Click Refresh State to view live relay state.";
    private string _sendPreviewSummary = string.Empty;
    private string _jobStateBadge = "idle";
    private string _jobTitle = string.Empty;
    private string _jobErrorText = string.Empty;
    private bool _isOutOfBandConflict;
    private string _outOfBandErrorMessage = string.Empty;
    private bool _hasCloudRecoveryBanner;
    private string _cloudRecoveryBannerTitle = string.Empty;
    private string _cloudRecoveryErrorMessage = string.Empty;
    private string _cloudRecoveryInstruction = string.Empty;
    private bool _canCloudRetry;
    private bool _isCloudRetryDisabled;
    private bool _canCloudRepairInPortal;
    private bool _canCloudCheckPull;
    private bool _isCloudCheckPullDisabled;
    private bool _canCloudOverwrite;
    private string _errorText = string.Empty;
    private string _bannerText = string.Empty;
    private ContentDialog? _activeSendDialog;
    private InfoBar? _activeSendDialogFenceBar;
    private bool _activeSendDialogInvalidated;
    private string? _activeSendDialogJobIdentity;
    private string? _sendDialogNotice;

    private static string JobIdentity(JobDto? job) =>
        job is null
            ? "none"
            : $"{job.Id}|{job.State}|{job.StartedAt}|{job.FinishedAt}|{job.ErrorCode}|{job.Recovery}|{job.SendResult}|{job.AccountFenceUntil}";

    private void InvalidateActiveSendDialog(string notice)
    {
        if (_activeSendDialog is not { } openDialog)
        {
            return;
        }

        _activeSendDialogInvalidated = true;
        _sendDialogNotice = notice;
        openDialog.Hide();
        ErrorText = notice;
    }

    private ResidentRowDto? _selectedResident;
    private string _selectedResidentCode = string.Empty;
    private bool _isSyncingSelection;
    private bool _isDetailCodeRevealed;
    private string _selectedResidentNote = string.Empty;
    private string _lastSavedNote = string.Empty;

    public StaffShellPage()
    {
        var services = App.CurrentApp.Services;
        _shellVm = services.GetRequiredService<AppShellViewModel>();
        _vm = services.GetRequiredService<StaffGateViewModel>();
        _api = services.GetRequiredService<DoorkingApiClient>();
        _mediaPreview = services.GetRequiredService<MediaPreviewService>();
        _dialogService = services.GetRequiredService<DialogService>();

        InitializeComponent();
        PopulateBulkSecurityLevelCombo();

        _directorySearchDebounceTimer = DispatcherQueue.CreateTimer();
        _directorySearchDebounceTimer.Interval = TimeSpan.FromMilliseconds(150);
        _directorySearchDebounceTimer.IsRepeating = false;
        _directorySearchDebounceTimer.Tick += OnDirectorySearchDebounceTick;

        _transactionSearchDebounceTimer = DispatcherQueue.CreateTimer();
        _transactionSearchDebounceTimer.Interval = TimeSpan.FromMilliseconds(150);
        _transactionSearchDebounceTimer.IsRepeating = false;
        _transactionSearchDebounceTimer.Tick += OnTransactionSearchDebounceTick;

        _fenceExpiryTimer = DispatcherQueue.CreateTimer();
        _fenceExpiryTimer.IsRepeating = false;
        _fenceExpiryTimer.Tick += OnFenceExpiryTick;

        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public RangeObservableCollection<DirectoryRowItem> ResidentItems { get; } = [];
    public RangeObservableCollection<ConflictViewDto> ConflictItems { get; } = [];
    public RangeObservableCollection<TransactionRowDto> TransactionItems { get; } = [];
    public RangeObservableCollection<RelayDisplayItem> VisibleRelayItems { get; } = [];
    public RangeObservableCollection<RelayTimerDisplayItem> RelayTimerItems { get; } = [];
    public RangeObservableCollection<SendChangeDto> SendChangeItems { get; } = [];
    public RangeObservableCollection<SendBlockerDto> SendBlockerItems { get; } = [];
    public RangeObservableCollection<CloudConflictItemDto> CloudConflictItems { get; } = [];
    public RangeObservableCollection<string> JobLogLines { get; } = [];
    public RangeObservableCollection<ResidentCardDisplayItem> SelectedResidentCards { get; } = [];
    public RangeObservableCollection<ResidentTransactionDisplayItem> SelectedResidentTransactions { get; } = [];

    public bool IsLiveRelaysSettingsLoaded
    {
        get => _isLiveRelaysSettingsLoaded;
        private set => SetField(ref _isLiveRelaysSettingsLoaded, value);
    }

    public bool IsInsightsLoaded
    {
        get => _isInsightsLoaded;
        private set => SetField(ref _isInsightsLoaded, value);
    }

    public bool IsHistoryLoaded
    {
        get => _isHistoryLoaded;
        private set => SetField(ref _isHistoryLoaded, value);
    }

    public bool IsSchedulesLoaded
    {
        get => _isSchedulesLoaded;
        private set => SetField(ref _isSchedulesLoaded, value);
    }

    public bool IsBoardSettingsLoaded
    {
        get => _isBoardSettingsLoaded;
        private set => SetField(ref _isBoardSettingsLoaded, value);
    }

    public bool IsSystemSettingsLoaded
    {
        get => _isSystemSettingsLoaded;
        private set => SetField(ref _isSystemSettingsLoaded, value);
    }

    public bool IsAccountLoaded
    {
        get => _isAccountLoaded;
        private set => SetField(ref _isAccountLoaded, value);
    }

    public bool IsDirectoryPane =>
        string.Equals(_activePane, "residents", StringComparison.Ordinal)
        || string.Equals(_activePane, "vendors", StringComparison.Ordinal);
    public bool IsTransactionsPane => string.Equals(_activePane, "transactions", StringComparison.Ordinal);
    public bool IsGateControlPane => string.Equals(_activePane, "gatecontrol", StringComparison.Ordinal);
    public bool IsLiveRelaysPane => string.Equals(_activePane, "relays", StringComparison.Ordinal);
    public bool IsInsightsPane => string.Equals(_activePane, "insights", StringComparison.Ordinal);
    public bool IsHistoryPane => string.Equals(_activePane, "history", StringComparison.Ordinal);
    public bool IsSchedulesPane => string.Equals(_activePane, "schedules", StringComparison.Ordinal);
    public bool IsBoardSettingsPane => _activePane.StartsWith("board:", StringComparison.Ordinal)
        || string.Equals(_activePane, "board_system", StringComparison.Ordinal)
        || string.Equals(_activePane, "boardsettings", StringComparison.Ordinal);
    public bool IsSystemSettingsPane => string.Equals(_activePane, "systemsettings", StringComparison.Ordinal);
    public bool IsSettingsPane => string.Equals(_activePane, "settings", StringComparison.Ordinal);

    public bool IsAdmin => string.Equals(_shellVm.ActiveGate?.Role, "admin", StringComparison.OrdinalIgnoreCase);
    public bool CanAdminForceOverwrite => IsAdmin && IsOutOfBandConflict;
    public bool CanRetryCloudSendNow => SupportsServerInitiated && !IsBusy && !IsSendPreviewBusy && !IsCloudRetryDisabled;
    public bool CanCheckPullCloudNow => SupportsServerInitiated && !IsBusy && !IsCloudCheckPullDisabled;
    public bool CanPullResidents => SupportsServerInitiated && !IsCloudCheckPullDisabled;
    public bool HasCloudRecoveryContent =>
        CloudRecoveryInstruction.Length > 0
        || HasCloudConflicts
        || CanCloudRetry
        || CanCloudRepairInPortal
        || CanCloudCheckPull
        || CanCloudOverwrite;
    public bool HasSendBlockers => SendBlockerItems.Count > 0;
    public bool HasCloudConflicts => CloudConflictItems.Count > 0;
    public bool CanSwitchPortalMode => _shellVm.CanSwitchPortalMode;
    public bool ShowElevatorPages => _vm.ShowElevators;
    public bool IsTrackerEnabled => _vm.IsTrackerEnabled;
    public bool SupportsTracker => _vm.SupportsTracker;
    public bool IsSeries1812 => _vm.IsSeries1812;
    public bool IsNotSeries1812 => !_vm.IsSeries1812;
    public bool SupportsSecurityLevels => _vm.SupportsSecurityLevels;
    public bool SupportsApb => _vm.SupportsApb;
    public bool WritesEnabled => _vm.WritesEnabled;
    public string WritesDisabledNote => _vm.WritesDisabledNote;
    public bool IsManualRelayRefreshOnly => _vm.IsManualRelayRefreshOnly;
    public string RelayStatusModeNote => _vm.RelayStatusModeNote;
    public bool HasBulkSelection => _selectedDirectoryCodes.Count > 0;

    public static Visibility EmailSentToVisibility(bool? emailSent) =>
        emailSent == true ? Visibility.Visible : Visibility.Collapsed;

    public static string FormatEmailSentBadge(bool? emailSent) =>
        emailSent == true ? TransactionHelper.EmailSentBadgeText : string.Empty;
    public string BulkSelectionLabel =>
        string.Format(CultureInfo.CurrentCulture, "{0} selected", _selectedDirectoryCodes.Count);

    public string ActiveSectionTitle => _activePane switch
    {
        "residents" => "Residents",
        "vendors" => "Vendors",
        "transactions" => "Activity",
        "gatecontrol" => "Gate Control",
        "relays" => "Live Relays",
        "insights" => "Insights",
        "history" => "History",
        "schedules" => "Schedules",
        "board:display" => "Display",
        "board:holdopen" => "Hold Open",
        "board:holidays" => "Holidays",
        "board:security" => "Security Levels",
        "board:facility" => "Facility Codes",
        "board:elevator" => "Elevator Reference",
        "board:relayelevator" => "Relay / Elevator",
        "board:apb" => "Anti-Pass Back",
        "board_system" or "board:system" => "Gate Settings",
        "boardsettings" => "Board Settings",
        "systemsettings" => "System Settings",
        "settings" => "User Settings",
        _ => "Residents",
    };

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

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        await UiErrorGuard.RunAsync(async () =>
        {
            _vm.AttachResourceEvents();
            _vm.PropertyChanged += OnVmPropertyChanged;
            _vm.GateInfoRefreshRequested += OnGateDataRefreshRequested;
            _vm.GateEventApplied += OnGateEventApplied;
            _shellVm.PropertyChanged += OnShellVmPropertyChanged;
            ActualThemeChanged += OnActualThemeChanged;

            var gate = _shellVm.ActiveGate;
            if (gate is not null)
            {
                _vm.ApplyGateBranding(gate);
                _vm.ApplyGateConnection(gate);
                BoardSettingsPaneControl?.ApplyGateCapabilities(gate.Capabilities, gate.BoardInfo, gate.OpenableRelays, gate.PhoneNumber);
                LiveRelaysSettingsControl?.ApplyGateCapabilities(gate.Capabilities, gate.BoardInfo, gate.OpenableRelays, gate.PhoneNumber);
                SystemSettingsPaneControl?.ApplyGateOpenableRelays(gate.OpenableRelays);
                SchedulesPaneControl?.ApplyGateConnection(gate);
                SyncGateBranding();
                await _vm.LoadAsync(gate.PhoneNumber);
                _vm.StartLiveUpdates();
            }

            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnNavigatedTo");
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _directorySearchDebounceTimer.Stop();
        _transactionSearchDebounceTimer.Stop();
        _fenceExpiryTimer.Stop();
        _fenceExpiryTimer.Tick -= OnFenceExpiryTick;
        Unloaded -= OnPageUnloaded;
        _vm.StopLiveUpdates();
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.GateInfoRefreshRequested -= OnGateDataRefreshRequested;
        _vm.GateEventApplied -= OnGateEventApplied;
        _shellVm.PropertyChanged -= OnShellVmPropertyChanged;
        ActualThemeChanged -= OnActualThemeChanged;
        _vm.Dispose();
        base.OnNavigatedFrom(e);
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        SyncGateBranding();
        SyncFromVm();
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e) =>
        _fenceExpiryTimer.Stop();

    private void ScheduleFenceExpiryTimer()
    {
        var earliest = _vm.ActiveJobFenceUntil;
        if (_vm.ActivePreviewFenceUntil is { } previewFence
            && (earliest is null || previewFence < earliest.Value))
        {
            earliest = previewFence;
        }

        if (earliest is null)
        {
            _fenceExpiryTimer.Stop();
            return;
        }

        var wait = earliest.Value - DateTimeOffset.UtcNow + TimeSpan.FromMilliseconds(50);
        if (wait <= TimeSpan.Zero)
        {
            wait = TimeSpan.FromMilliseconds(50);
        }

        var maxDelay = TimeSpan.FromMilliseconds(int.MaxValue);
        _fenceExpiryTimer.Interval = wait > maxDelay ? maxDelay : wait;
        _fenceExpiryTimer.Start();
    }

    private void OnFenceExpiryTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (!IsLoaded)
        {
            return;
        }

        _vm.RefreshFenceState();
        SyncFromVm(VmDirtyFlags.Job | VmDirtyFlags.SendPreview);
    }

    private void UpdateOpenSendDialogFenceState()
    {
        if (_activeSendDialog is not { } dialog)
        {
            return;
        }

        dialog.IsPrimaryButtonEnabled = _vm.CanConfirmSend;
        if (_activeSendDialogFenceBar is { } fenceBar)
        {
            var notice = _vm.PreviewFenceNotice;
            fenceBar.Message = notice;
            var hasNotice = notice.Length > 0;
            fenceBar.IsOpen = hasNotice;
            fenceBar.Visibility = XamlHelpers.BoolToVisibility(hasNotice);
        }
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args) =>
        SyncGateBranding();

    private async void OnNavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem { Tag: string tag })
        {
            return;
        }

        if (string.Equals(tag, "quickjump", StringComparison.Ordinal))
        {
            return;
        }

        await UiErrorGuard.RunAsync(() => NavigateToTagAsync(tag), msg => ErrorText = msg, "StaffShellPage.OnNavigationSelectionChanged");
    }

    private async Task NavigateToTagAsync(string tag)
    {
        if (string.Equals(tag, "residentportal", StringComparison.Ordinal))
        {
            _shellVm.SwitchToPortalMode();
            return;
        }

        if (string.Equals(tag, "switchgate", StringComparison.Ordinal))
        {
            await _shellVm.CloseGateAsync();
            return;
        }

        if (string.Equals(tag, "signout", StringComparison.Ordinal))
        {
            await _shellVm.SignOutAsync();
            return;
        }

        _activePane = tag;
        OnPropertyChanged(nameof(IsDirectoryPane));
        OnPropertyChanged(nameof(IsTransactionsPane));
        OnPropertyChanged(nameof(IsGateControlPane));
        OnPropertyChanged(nameof(IsLiveRelaysPane));
        OnPropertyChanged(nameof(IsInsightsPane));
        OnPropertyChanged(nameof(IsHistoryPane));
        OnPropertyChanged(nameof(IsSchedulesPane));
        OnPropertyChanged(nameof(IsBoardSettingsPane));
        OnPropertyChanged(nameof(IsSystemSettingsPane));
        OnPropertyChanged(nameof(IsSettingsPane));
        OnPropertyChanged(nameof(ActiveSectionTitle));

        var phone = _vm.GatePhone;
        if (string.IsNullOrWhiteSpace(phone))
        {
            phone = _shellVm.ActiveGate?.PhoneNumber ?? string.Empty;
        }

        if (IsDirectoryPane)
        {
            var nextFilter = string.Equals(tag, "vendors", StringComparison.Ordinal) ? "Vendor" : "Resident";
            if (!string.Equals(_directoryTypeFilter, nextFilter, StringComparison.OrdinalIgnoreCase))
            {
                _directoryTypeFilter = nextFilter;
                _vm.SelectedDirectoryFilter = nextFilter;
                OnPropertyChanged(nameof(AddDirectoryEntryLabel));

                if (_selectedResident is not null)
                {
                    var selectedIsVendor = string.Equals(_selectedResident.Type, "Vendor", StringComparison.OrdinalIgnoreCase);
                    var wantVendor = string.Equals(nextFilter, "Vendor", StringComparison.OrdinalIgnoreCase);
                    if (selectedIsVendor != wantVendor)
                    {
                        SetSelectedResidentCore(null, preserveDraftNote: false);
                    }
                }
            }

            SyncResidentsCollectionPreservingSelection();
        }
        else if (IsLiveRelaysPane)
        {
            if (!IsLiveRelaysSettingsLoaded)
            {
                IsLiveRelaysSettingsLoaded = true;
                Bindings.Update();
            }

            if (LiveRelaysSettingsControl is { } liveRelaysControl)
            {
                var activeGate = _shellVm.ActiveGate;
                liveRelaysControl.ApplyGateCapabilities(activeGate?.Capabilities ?? GateCapabilities.EmptyRestricted, activeGate?.BoardInfo, activeGate?.OpenableRelays, activeGate?.PhoneNumber);
                liveRelaysControl.SetExternalSection("relays", hideSelectorBar: true, disableInnerScroll: true, schemaGroup: "Relays");
                await liveRelaysControl.EnsureLoadedAsync(phone);
            }

            if (_vm.ShouldAutoRefreshRelays && VisibleRelayItems.Count == 0 && !_vm.IsRelaysBusy)
            {
                await _vm.RefreshRelaysAsync();
                SyncFromVm(VmDirtyFlags.Status | VmDirtyFlags.Relays);
            }
        }
        else if (IsInsightsPane)
        {
            if (!IsInsightsLoaded)
            {
                IsInsightsLoaded = true;
                Bindings.Update();
            }

            if (InsightsPaneControl is { } insightsControl)
            {
                await insightsControl.EnsureLoadedAsync(phone);
            }
        }
        else if (IsHistoryPane)
        {
            if (!IsHistoryLoaded)
            {
                IsHistoryLoaded = true;
                Bindings.Update();
            }

            if (HistoryPaneControl is { } historyControl)
            {
                await historyControl.EnsureLoadedAsync(phone);
            }
        }
        else if (IsSchedulesPane)
        {
            if (!IsSchedulesLoaded)
            {
                IsSchedulesLoaded = true;
                Bindings.Update();
            }

            if (SchedulesPaneControl is { } schedulesControl)
            {
                schedulesControl.ApplyGateConnection(_shellVm.ActiveGate);
                await schedulesControl.EnsureLoadedAsync(phone);
            }
        }
        else if (IsBoardSettingsPane)
        {
            if (!IsBoardSettingsLoaded)
            {
                IsBoardSettingsLoaded = true;
                Bindings.Update();
            }

            var section = string.Equals(tag, "board_system", StringComparison.Ordinal)
                ? "system"
                : tag.StartsWith("board:", StringComparison.Ordinal)
                    ? tag["board:".Length..]
                    : "facility";
            if (BoardSettingsPaneControl is { } boardSettingsControl)
            {
                var activeGate = _shellVm.ActiveGate;
                boardSettingsControl.ApplyGateCapabilities(activeGate?.Capabilities ?? GateCapabilities.EmptyRestricted, activeGate?.BoardInfo, activeGate?.OpenableRelays, activeGate?.PhoneNumber);
                var schemaGroup = _vm.IsSeries1812
                    ? section switch
                    {
                        "facility" => "Facility Codes",
                        "holdopen" => "Hold Open",
                        "holidays" => "Holidays",
                        _ => null,
                    }
                    : null;
                boardSettingsControl.SetExternalSection(section, hideSelectorBar: true, schemaGroup: schemaGroup);
                await boardSettingsControl.EnsureLoadedAsync(phone);
            }
        }
        else if (IsSystemSettingsPane)
        {
            if (!IsSystemSettingsLoaded)
            {
                IsSystemSettingsLoaded = true;
                Bindings.Update();
            }

            if (SystemSettingsPaneControl is { } systemSettingsControl)
            {
                systemSettingsControl.ApplyGateOpenableRelays(_shellVm.ActiveGate?.OpenableRelays);
                await systemSettingsControl.EnsureLoadedAsync(phone);
            }
        }
        else if (IsSettingsPane)
        {
            if (!IsAccountLoaded)
            {
                IsAccountLoaded = true;
                Bindings.Update();
            }
        }
    }

    private void SelectSidebarNavItemByTag(string tag)
    {
        foreach (var item in StaffNavView.MenuItems.Concat(StaffNavView.FooterMenuItems))
        {
            if (item is NavigationViewItem { Tag: string itemTag } navItem
                && string.Equals(itemTag, tag, StringComparison.Ordinal))
            {
                StaffNavView.SelectedItem = navItem;
                return;
            }
        }
    }


    private async void OnBoardSettingsWorkingCopyChanged(object? sender, EventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.RefreshWorkingCopyStateAsync();
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnBoardSettingsWorkingCopyChanged");
    }

    private async void OnGateDataDeleted(object? sender, string gatePhone)
    {
        await UiErrorGuard.RunAsync(() => _shellVm.CloseDeletedGateAsync(gatePhone), msg => ErrorText = msg, "StaffShellPage.OnGateDataDeleted");
    }

    private void OnGateBrandingChanged(object? sender, GateBrandingChangedEventArgs e) =>
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            _shellVm.UpdateActiveGateBranding(
                e.LogoUrl,
                e.LogoDarkUrl,
                e.BannerUrl,
                e.BannerDarkUrl,
                e.LogoMode,
                e.LogoSlug);
            _vm.ApplyGateBranding(
                e.LogoUrl,
                e.LogoDarkUrl,
                e.BannerUrl,
                e.BannerDarkUrl,
                e.LogoMode);
            SyncGateBranding();
        }, "StaffShellPage.OnGateBrandingChanged");

    private void OnGateEventApplied(object? sender, GateEventPayload payload) =>
        UiDispatcherHelper.RunOnUi(
            DispatcherQueue,
            () =>
            {
                _shellVm.ApplyGateEvent(_vm.GatePhone, payload);
                InvalidateActiveSendDialog("Gate settings changed. Please review the changes again.");
            },
            "StaffShellPage.OnGateEventApplied");

    private void OnCameraDataChanged(object? sender, EventArgs e) =>
        UiDispatcherHelper.RunOnUi(
            DispatcherQueue,
            () => _ = RefreshCamerasOnlyAsync(),
            "StaffShellPage.OnCameraDataChanged");

    private async Task RefreshCamerasOnlyAsync()
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.RefreshCamerasAsync();
            SyncFromVm(VmDirtyFlags.Details);
        }, msg => ErrorText = msg, "StaffShellPage.RefreshCamerasOnlyAsync");
    }

    private void OnGateDataRefreshRequested(object? sender, EventArgs e) =>
        UiDispatcherHelper.RunOnUi(
            DispatcherQueue,
            () => _ = RefreshAllForGateChangeAsync(),
            "StaffShellPage.OnGateDataRefreshRequested");

    private async Task RefreshAllForGateChangeAsync()
    {
        var phone = _vm.GatePhone;
        string? firstError = null;

        if (!string.IsNullOrWhiteSpace(phone))
        {
            await UiErrorGuard.RunAsync(
                () => _shellVm.RefreshActiveGateFromServerAsync(phone),
                msg => firstError ??= msg,
                "StaffShellPage.RefreshActiveGateFromServerAsync");
        }

        await UiErrorGuard.RunAsync(
            () => _vm.RefreshAsync(),
            msg => firstError ??= msg,
            "StaffShellPage.RefreshWorkingCopy");

        if (!string.IsNullOrWhiteSpace(phone))
        {
            if (BoardSettingsPaneControl is not null)
            {
                await UiErrorGuard.RunAsync(
                    () => BoardSettingsPaneControl.EnsureLoadedAsync(phone, forceReload: true),
                    msg => firstError ??= msg,
                    "StaffShellPage.ReloadBoardSettings");
            }

            if (LiveRelaysSettingsControl is not null)
            {
                await UiErrorGuard.RunAsync(
                    () => LiveRelaysSettingsControl.EnsureLoadedAsync(phone, forceReload: true),
                    msg => firstError ??= msg,
                    "StaffShellPage.ReloadLiveRelays");
            }

            if (SystemSettingsPaneControl is not null)
            {
                await UiErrorGuard.RunAsync(
                    () => SystemSettingsPaneControl.ReloadGateLoginBaselineAsync(phone),
                    msg => firstError ??= msg,
                    "StaffShellPage.ReloadSystemSettingsBaseline");
            }
        }

        // SyncFromVm shows the view model's error, so the refresh error has to live there.
        if (!string.IsNullOrWhiteSpace(firstError) && string.IsNullOrWhiteSpace(_vm.ErrorMessage))
        {
            _vm.ErrorMessage = firstError;
        }

        SyncFromVm();
    }

    private void OnErrorClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.ErrorMessage = null;
        _sendDialogNotice = null;
        ErrorText = string.Empty;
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
