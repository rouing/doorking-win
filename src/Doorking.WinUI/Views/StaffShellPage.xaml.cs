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

public sealed class DirectoryRowItem : INotifyPropertyChanged, IEquatable<DirectoryRowItem>
{
    private bool _isSelected;

    public DirectoryRowItem(ResidentRowDto row, bool isSelected)
    {
        Row = row ?? throw new ArgumentNullException(nameof(row));
        _isSelected = isSelected;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ResidentRowDto Row { get; }
    public string DirectoryCode => Row.DirectoryCode;
    public string Name => Row.Name;
    public string Type => Row.Type;
    public string Phone => Row.Phone;
    public string EntryCode => Row.EntryCode;
    public IReadOnlyList<string> Cards => Row.Cards;
    public bool IsVendor => string.Equals(Row.Type, "Vendor", StringComparison.OrdinalIgnoreCase);
    public bool HasDirCodeAnomaly => Series1812ResidentHelper.HasDirCodeAnomaly(Row);
    public string? DirCodeAnomalyToolTip =>
        HasDirCodeAnomaly
            ? $"Raw DirCode byte {Row.DirCodeByte} does not match expected {(Row.SlotIndex ?? 0) + 1}"
            : null;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }
    }

    public bool Equals(DirectoryRowItem? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (_isSelected != other._isSelected)
        {
            return false;
        }

        if (ReferenceEquals(Row, other.Row))
        {
            return true;
        }

        return string.Equals(Row.DirectoryCode, other.Row.DirectoryCode, StringComparison.Ordinal)
            && string.Equals(Row.Name, other.Row.Name, StringComparison.Ordinal)
            && string.Equals(Row.Type, other.Row.Type, StringComparison.Ordinal)
            && Row.Hidden == other.Row.Hidden
            && string.Equals(Row.AreaCode, other.Row.AreaCode, StringComparison.Ordinal)
            && string.Equals(Row.Phone, other.Row.Phone, StringComparison.Ordinal)
            && string.Equals(Row.EntryCode, other.Row.EntryCode, StringComparison.Ordinal)
            && string.Equals(Row.SecurityLevel, other.Row.SecurityLevel, StringComparison.Ordinal)
            && string.Equals(Row.ElevatorRef, other.Row.ElevatorRef, StringComparison.Ordinal)
            && string.Equals(Row.Floor, other.Row.Floor, StringComparison.Ordinal)
            && string.Equals(Row.Note, other.Row.Note, StringComparison.Ordinal)
            && string.Equals(Row.Email, other.Row.Email, StringComparison.Ordinal)
            && Row.PortalEnabled == other.Row.PortalEnabled
            && Row.PortalInvited == other.Row.PortalInvited
            && string.Equals(Row.PortalUsername, other.Row.PortalUsername, StringComparison.Ordinal)
            && Row.SlotIndex == other.Row.SlotIndex
            && Row.DeviceOnly == other.Row.DeviceOnly
            && string.Equals(Row.DevType, other.Row.DevType, StringComparison.Ordinal)
            && string.Equals(Row.DeviceNumber, other.Row.DeviceNumber, StringComparison.Ordinal)
            && IntListsEqual(Row.TimeZones, other.Row.TimeZones)
            && string.Equals(Row.RelayMode, other.Row.RelayMode, StringComparison.Ordinal)
            && Row.DirCodeByte == other.Row.DirCodeByte
            && CardsEqual(Row.Cards, other.Row.Cards);
    }

    public override bool Equals(object? obj) => obj is DirectoryRowItem other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Row.DirectoryCode, StringComparer.Ordinal);
        hash.Add(Row.Name, StringComparer.Ordinal);
        hash.Add(Row.Type, StringComparer.Ordinal);
        hash.Add(Row.Phone, StringComparer.Ordinal);
        hash.Add(Row.EntryCode, StringComparer.Ordinal);
        hash.Add(_isSelected);
        hash.Add(Row.Cards?.Count ?? 0);
        hash.Add(Row.SlotIndex);
        hash.Add(Row.DeviceOnly);
        hash.Add(Row.DevType, StringComparer.Ordinal);
        hash.Add(Row.DeviceNumber, StringComparer.Ordinal);
        hash.Add(Row.RelayMode, StringComparer.Ordinal);
        hash.Add(Row.DirCodeByte);
        if (Row.TimeZones is { Count: > 0 } zones)
        {
            for (var i = 0; i < zones.Count; i++)
            {
                hash.Add(zones[i]);
            }
        }

        return hash.ToHashCode();
    }

    private static bool IntListsEqual(IReadOnlyList<int>? left, IReadOnlyList<int>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        var leftCount = left?.Count ?? 0;
        var rightCount = right?.Count ?? 0;
        if (leftCount != rightCount)
        {
            return false;
        }

        for (var i = 0; i < leftCount; i++)
        {
            if (left![i] != right![i])
            {
                return false;
            }
        }

        return true;
    }

    private static bool CardsEqual(IReadOnlyList<string>? left, IReadOnlyList<string>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        var leftCount = left?.Count ?? 0;
        var rightCount = right?.Count ?? 0;
        if (leftCount != rightCount)
        {
            return false;
        }

        for (var i = 0; i < leftCount; i++)
        {
            if (!string.Equals(left![i], right![i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}

public sealed class QuickJumpHitItem
{
    public QuickJumpHitItem(
        string kind,
        string title,
        string subtitle,
        string badge,
        int score,
        string? pageTag = null,
        ResidentRowDto? resident = null)
    {
        Kind = kind;
        Title = title;
        Subtitle = subtitle;
        Badge = badge;
        Score = score;
        PageTag = pageTag;
        Resident = resident;
    }

    public string Kind { get; }
    public string Title { get; }
    public string Subtitle { get; }
    public string Badge { get; }
    public int Score { get; }
    public string? PageTag { get; }
    public ResidentRowDto? Resident { get; }
}

public sealed class ResidentCardDisplayItem : IEquatable<ResidentCardDisplayItem>
{
    public ResidentCardDisplayItem(string cardNumber, string deviceName)
    {
        CardNumber = cardNumber ?? string.Empty;
        DeviceName = deviceName ?? string.Empty;
    }

    public string CardNumber { get; }

    public string DeviceName { get; }

    public bool Equals(ResidentCardDisplayItem? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return string.Equals(CardNumber, other.CardNumber, StringComparison.Ordinal)
            && string.Equals(DeviceName, other.DeviceName, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => obj is ResidentCardDisplayItem other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(CardNumber, DeviceName);
}

public sealed class ResidentTransactionDisplayItem : IEquatable<ResidentTransactionDisplayItem>
{
    public ResidentTransactionDisplayItem(
        TransactionRowDto row,
        string dateTimeText,
        string headline,
        string access,
        string relayDisplay,
        bool hasCamera)
    {
        Row = row ?? throw new ArgumentNullException(nameof(row));
        DateTimeText = dateTimeText ?? string.Empty;
        Headline = headline ?? string.Empty;
        Access = access ?? string.Empty;
        RelayDisplay = relayDisplay ?? string.Empty;
        HasCamera = hasCamera;
    }

    public TransactionRowDto Row { get; }

    public string DateTimeText { get; }

    public string Headline { get; }

    public string Access { get; }

    public string RelayDisplay { get; }

    public bool HasCamera { get; }

    public bool Equals(ResidentTransactionDisplayItem? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return Row.Ts == other.Row.Ts
            && string.Equals(Row.TxKey, other.Row.TxKey, StringComparison.Ordinal)
            && string.Equals(Row.Minute, other.Row.Minute, StringComparison.Ordinal)
            && string.Equals(DateTimeText, other.DateTimeText, StringComparison.Ordinal)
            && string.Equals(Headline, other.Headline, StringComparison.Ordinal)
            && string.Equals(Access, other.Access, StringComparison.Ordinal)
            && string.Equals(RelayDisplay, other.RelayDisplay, StringComparison.Ordinal)
            && HasCamera == other.HasCamera;
    }

    public override bool Equals(object? obj) => obj is ResidentTransactionDisplayItem other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(Row.Ts, Row.TxKey, DateTimeText, Headline, Access, RelayDisplay, HasCamera);
}

public sealed class RelayTimerDisplayItem : IEquatable<RelayTimerDisplayItem>
{
    public RelayTimerDisplayItem(RelayTimerDto timer, string relayName, string releaseAtText)
    {
        Timer = timer ?? throw new ArgumentNullException(nameof(timer));
        RelayName = relayName ?? string.Empty;
        ReleaseAtText = releaseAtText ?? string.Empty;
    }

    public RelayTimerDto Timer { get; }

    public string RelayName { get; }

    public string ReleaseAtText { get; }

    public bool Equals(RelayTimerDisplayItem? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return Equals(Timer, other.Timer)
            && string.Equals(RelayName, other.RelayName, StringComparison.Ordinal)
            && string.Equals(ReleaseAtText, other.ReleaseAtText, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => obj is RelayTimerDisplayItem other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Timer, RelayName, ReleaseAtText);
}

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
    private bool _hasWorkingCopyEdits;
    private bool _hasOlderTransactions;
    private bool _hasSendPreview;
    private string _bridgeUnsafeWarning = string.Empty;
    private bool _canConfirmSend;
    private string _linkOfflineText = string.Empty;
    private bool _supportsServerInitiated = true;
    private string _serverInitiatedUnavailableNote = string.Empty;
    private bool _supportsLiveRelays = true;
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
    private string _jobErrorText = string.Empty;
    private string _errorText = string.Empty;
    private string _bannerText = string.Empty;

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

        Loaded += OnPageLoaded;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public RangeObservableCollection<DirectoryRowItem> ResidentItems { get; } = [];
    public RangeObservableCollection<ConflictViewDto> ConflictItems { get; } = [];
    public RangeObservableCollection<TransactionRowDto> TransactionItems { get; } = [];
    public RangeObservableCollection<RelayDisplayItem> VisibleRelayItems { get; } = [];
    public RangeObservableCollection<RelayTimerDisplayItem> RelayTimerItems { get; } = [];
    public RangeObservableCollection<SendChangeDto> SendChangeItems { get; } = [];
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

    private void PopulateBulkSecurityLevelCombo()
    {
        BulkSecurityLevelComboBox.Items.Clear();
        for (var level = 0; level <= 30; level++)
        {
            BulkSecurityLevelComboBox.Items.Add(new ComboBoxItem
            {
                Content = string.Create(CultureInfo.CurrentCulture, $"Level {level:D2}"),
                Tag = level,
            });
        }

        BulkSecurityLevelComboBox.SelectedIndex = 0;
    }

    public string AddDirectoryEntryLabel =>
        string.Equals(_directoryTypeFilter, "Vendor", StringComparison.OrdinalIgnoreCase)
            ? "Add Vendor"
            : "Add Resident";

    public string DirectorySearchText
    {
        get => _directorySearchText;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _directorySearchText, safe))
            {
                _directorySearchDebounceTimer.Stop();
                if (safe.Length == 0)
                {
                    ApplyDirectorySearchFilter();
                }
                else
                {
                    _directorySearchDebounceTimer.Start();
                }
            }
        }
    }

    public string TransactionSearchText
    {
        get => _transactionSearchText;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _transactionSearchText, safe))
            {
                _transactionSearchDebounceTimer.Stop();
                if (safe.Length == 0)
                {
                    SyncFilteredTransactions();
                }
                else
                {
                    _transactionSearchDebounceTimer.Start();
                }
            }
        }
    }

    private void OnDirectorySearchDebounceTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args) =>
        ApplyDirectorySearchFilter();

    private void OnTransactionSearchDebounceTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args) =>
        SyncFilteredTransactions();

    private void ApplyDirectorySearchFilter()
    {
        _vm.SearchQuery = _directorySearchText;
        SyncResidentsCollectionPreservingSelection();
    }

    public bool ShowEmptySlots
    {
        get => _showEmptySlots;
        set
        {
            if (SetField(ref _showEmptySlots, value))
            {
                _vm.ShowEmptySlots = value;
                SyncResidentsCollectionPreservingSelection();
            }
        }
    }

    public bool HasSelectedResident => _selectedResident is not null;

    public string SelectedResidentName =>
        string.IsNullOrWhiteSpace(_selectedResident?.Name) ? "(Unnamed)" : _selectedResident!.Name;

    public string SelectedResidentCodeLabel =>
        _selectedResident is null ? string.Empty : $"#{_selectedResident.DirectoryCode}";

    public string SelectedResidentType =>
        string.IsNullOrWhiteSpace(_selectedResident?.Type) ? "Resident" : _selectedResident!.Type;

    public bool SelectedResidentIsVendor =>
        string.Equals(_selectedResident?.Type, "Vendor", StringComparison.OrdinalIgnoreCase);

    public bool SelectedResidentHidden => _selectedResident?.Hidden == true;

    public string SelectedResidentPhone
    {
        get
        {
            if (_selectedResident is null)
            {
                return "—";
            }

            var area = (_selectedResident.AreaCode ?? string.Empty).Trim();
            var phone = (_selectedResident.Phone ?? string.Empty).Trim();
            if (area.Length == 0 && phone.Length == 0)
            {
                return "—";
            }

            return area.Length > 0 && phone.Length > 0 ? $"({area}) {phone}" : area.Length > 0 ? area : phone;
        }
    }

    public string SelectedResidentEmail =>
        string.IsNullOrWhiteSpace(_selectedResident?.Email) ? "—" : _selectedResident!.Email!;

    public string SelectedResidentPortalStatus
    {
        get
        {
            if (_selectedResident is null)
            {
                return "Not linked";
            }

            if (_selectedResident.PortalEnabled == true)
            {
                return "Portal Enabled";
            }

            if (_selectedResident.PortalInvited == true)
            {
                return "Invited";
            }

            return "Not linked";
        }
    }

    public bool SelectedResidentHasEntryCode => !string.IsNullOrWhiteSpace(_selectedResident?.EntryCode);

    public string SelectedResidentEntryCodeDisplay
    {
        get
        {
            var code = _selectedResident?.EntryCode;
            if (string.IsNullOrWhiteSpace(code))
            {
                return "None";
            }

            return _isDetailCodeRevealed ? code : "••••";
        }
    }

    public string DetailRevealCodeButtonText => _isDetailCodeRevealed ? "Hide" : "Reveal";

    public string SelectedResidentNote
    {
        get => _selectedResidentNote;
        set => SetField(ref _selectedResidentNote, value ?? string.Empty);
    }

    public string SelectedResidentTxCountText =>
        SelectedResidentTransactions.Count.ToString(CultureInfo.CurrentCulture);

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetField(ref _isBusy, value);
    }

    public bool IsLoadingOlderTransactions
    {
        get => _isLoadingOlderTransactions;
        private set => SetField(ref _isLoadingOlderTransactions, value);
    }

    public bool IsRelaysBusy
    {
        get => _isRelaysBusy;
        private set => SetField(ref _isRelaysBusy, value);
    }

    public bool IsSendPreviewBusy
    {
        get => _isSendPreviewBusy;
        private set
        {
            if (SetField(ref _isSendPreviewBusy, value))
            {
                OnPropertyChanged(nameof(CanPreviewSend));
            }
        }
    }

    public bool CanPreviewSend => SupportsServerInitiated && !IsSendPreviewBusy;

    public bool HasWorkingCopyEdits
    {
        get => _hasWorkingCopyEdits;
        private set => SetField(ref _hasWorkingCopyEdits, value);
    }

    public bool HasOlderTransactions
    {
        get => _hasOlderTransactions;
        private set => SetField(ref _hasOlderTransactions, value);
    }

    public string BridgeUnsafeWarning
    {
        get => _bridgeUnsafeWarning;
        private set
        {
            if (SetField(ref _bridgeUnsafeWarning, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasBridgeUnsafeWarning));
            }
        }
    }

    public bool HasBridgeUnsafeWarning => _bridgeUnsafeWarning.Length > 0;

    public bool CanConfirmSend
    {
        get => _canConfirmSend;
        private set
        {
            if (SetField(ref _canConfirmSend, value))
            {
                OnPropertyChanged(nameof(CanConfirmSendNow));
            }
        }
    }

    public bool CanConfirmSendNow => SupportsServerInitiated && WritesEnabled && _canConfirmSend;

    public string LinkOfflineText
    {
        get => _linkOfflineText;
        private set
        {
            if (SetField(ref _linkOfflineText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasLinkOffline));
            }
        }
    }

    public bool HasLinkOffline => _linkOfflineText.Length > 0;

    public bool HasSendPreview
    {
        get => _hasSendPreview;
        private set => SetField(ref _hasSendPreview, value);
    }

    /// <summary>False for client-initiated connection types (Local RS-232 / Web Serial).</summary>
    public bool SupportsServerInitiated
    {
        get => _supportsServerInitiated;
        private set
        {
            if (SetField(ref _supportsServerInitiated, value))
            {
                OnPropertyChanged(nameof(CanPreviewSend));
                OnPropertyChanged(nameof(CanConfirmSendNow));
            }
        }
    }

    public string ServerInitiatedUnavailableNote
    {
        get => _serverInitiatedUnavailableNote;
        private set => SetField(ref _serverInitiatedUnavailableNote, value ?? string.Empty);
    }

    /// <summary>False for connection types without live relays (IM Server Modem, Local RS-232).</summary>
    public bool SupportsLiveRelays
    {
        get => _supportsLiveRelays;
        private set => SetField(ref _supportsLiveRelays, value);
    }

    public string LiveRelaysUnavailableNote
    {
        get => _liveRelaysUnavailableNote;
        private set => SetField(ref _liveRelaysUnavailableNote, value ?? string.Empty);
    }

    /// <summary>Send preview note for connection types that sync the full board image; empty otherwise.</summary>
    public string FullImageSyncNote
    {
        get => _fullImageSyncNote;
        private set => SetField(ref _fullImageSyncNote, value ?? string.Empty);
    }

    public bool HasConfiguredCameras
    {
        get => _hasConfiguredCameras;
        private set => SetField(ref _hasConfiguredCameras, value);
    }

    public string GateDisplayName
    {
        get => _gateDisplayName;
        private set => SetField(ref _gateDisplayName, value ?? string.Empty);
    }

    public ImageSource? GateLogoSource
    {
        get => _gateLogoSource;
        private set => SetField(ref _gateLogoSource, value);
    }

    public double GateLogoMaxWidth => _gateLogoIsBanner ? 160.0 : 120.0;

    public bool ShowGateLogo => _gateLogoUri is not null && !_gateLogoFailed;

    public bool ShowGateSiteName
    {
        get
        {
            var mode = _shellVm.ActiveGate is not null ? _shellVm.ActiveGateLogoMode : _vm.LogoMode;
            return BrandHelper.ShouldShowGateName(ShowGateLogo, _gateLogoIsBanner, mode);
        }
    }

    private bool IsDarkTheme => ActualTheme == ElementTheme.Dark;

    public string GateSubtitle
    {
        get => _gateSubtitle;
        private set => SetField(ref _gateSubtitle, value ?? string.Empty);
    }

    public string RelaysStatusText
    {
        get => _relaysStatusText;
        private set => SetField(ref _relaysStatusText, value ?? string.Empty);
    }

    public string SendPreviewSummary
    {
        get => _sendPreviewSummary;
        private set => SetField(ref _sendPreviewSummary, value ?? string.Empty);
    }

    public string JobStateBadge
    {
        get => _jobStateBadge;
        private set => SetField(ref _jobStateBadge, value ?? string.Empty);
    }

    public string JobErrorText
    {
        get => _jobErrorText;
        private set => SetField(ref _jobErrorText, value ?? string.Empty);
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
            _vm.PropertyChanged += OnVmPropertyChanged;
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
        _vm.StopLiveUpdates();
        _vm.PropertyChanged -= OnVmPropertyChanged;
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

    private void OnActualThemeChanged(FrameworkElement sender, object args) =>
        SyncGateBranding();

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var flags = MapDirtyFlags(e.PropertyName);
        if (flags == VmDirtyFlags.None)
        {
            return;
        }

        Interlocked.Or(ref _dirtyVmFlags, (int)flags);
        _vmCoalescer.Request(DispatcherQueue, FlushDirtyVmUpdates, "StaffShellPage.FlushDirtyVmUpdates");
    }

    private VmDirtyFlags MapDirtyFlags(string? propertyName)
    {
        if (string.IsNullOrEmpty(propertyName))
        {
            return VmDirtyFlags.All;
        }

        return propertyName switch
        {
            nameof(StaffGateViewModel.IsLoading) or nameof(StaffGateViewModel.IsRefreshing) =>
                (_vm.IsLoading || _vm.IsRefreshing)
                    ? VmDirtyFlags.Status
                    : VmDirtyFlags.Status | VmDirtyFlags.Residents | VmDirtyFlags.Transactions | VmDirtyFlags.PrefsAndMeta | VmDirtyFlags.Details,

            nameof(StaffGateViewModel.IsLoadingOlderTransactions) =>
                _vm.IsLoadingOlderTransactions
                    ? VmDirtyFlags.Status
                    : VmDirtyFlags.Status | VmDirtyFlags.Transactions | VmDirtyFlags.Details,

            nameof(StaffGateViewModel.IsRelaysBusy) =>
                _vm.IsRelaysBusy
                    ? VmDirtyFlags.Status
                    : VmDirtyFlags.Status | VmDirtyFlags.Relays,

            nameof(StaffGateViewModel.IsEditBusy)
            or nameof(StaffGateViewModel.IsSendPreviewBusy)
            or nameof(StaffGateViewModel.ErrorMessage)
            or nameof(StaffGateViewModel.BannerMessage)
            or nameof(StaffGateViewModel.GatePhone)
            or nameof(StaffGateViewModel.DirDigits) =>
                VmDirtyFlags.Status,

            nameof(StaffGateViewModel.HasWorkingCopyEdits)
            or nameof(StaffGateViewModel.PulledAt)
            or nameof(StaffGateViewModel.SavedAt)
            or nameof(StaffGateViewModel.ResidentCount)
            or nameof(StaffGateViewModel.VendorCount)
            or nameof(StaffGateViewModel.ShowEmptySlots)
            or nameof(StaffGateViewModel.SearchQuery)
            or nameof(StaffGateViewModel.SelectedDirectoryFilter) =>
                VmDirtyFlags.Status | VmDirtyFlags.Residents | VmDirtyFlags.Details,

            nameof(StaffGateViewModel.TxNextBefore) =>
                VmDirtyFlags.Status | VmDirtyFlags.Transactions | VmDirtyFlags.Details,

            nameof(StaffGateViewModel.RelaysCheckedAt) =>
                VmDirtyFlags.Relays,

            nameof(StaffGateViewModel.Prefs)
            or nameof(StaffGateViewModel.ShowElevators)
            or nameof(StaffGateViewModel.IsTrackerEnabled)
            or nameof(StaffGateViewModel.IsTracker1Enabled)
            or nameof(StaffGateViewModel.IsTracker2Enabled) =>
                VmDirtyFlags.PrefsAndMeta | VmDirtyFlags.Relays | VmDirtyFlags.Details,

            nameof(StaffGateViewModel.SupportsLiveRelays)
            or nameof(StaffGateViewModel.LiveRelaysUnavailableNote)
            or nameof(StaffGateViewModel.SupportsServerInitiated)
            or nameof(StaffGateViewModel.ServerInitiatedUnavailableNote)
            or nameof(StaffGateViewModel.SystemFamily)
            or nameof(StaffGateViewModel.Capabilities)
            or nameof(StaffGateViewModel.SupportsTracker)
            or nameof(StaffGateViewModel.SupportsSecurityLevels)
            or nameof(StaffGateViewModel.SupportsApb)
            or nameof(StaffGateViewModel.WritesEnabled)
            or nameof(StaffGateViewModel.WritesDisabledNote)
            or nameof(StaffGateViewModel.IsManualRelayRefreshOnly)
            or nameof(StaffGateViewModel.RelayStatusModeNote) =>
                VmDirtyFlags.Status | VmDirtyFlags.Relays | VmDirtyFlags.PrefsAndMeta | VmDirtyFlags.SendPreview,

            nameof(StaffGateViewModel.SendPreview)
            or nameof(StaffGateViewModel.BridgeUnsafeWarning)
            or nameof(StaffGateViewModel.CanConfirmSend)
            or nameof(StaffGateViewModel.UsesFullImageSync)
            or nameof(StaffGateViewModel.FullImageSyncNote) =>
                VmDirtyFlags.SendPreview,

            nameof(StaffGateViewModel.CurrentJob)
            or nameof(StaffGateViewModel.LinkOfflineNote) =>
                VmDirtyFlags.Job,

            _ => VmDirtyFlags.Status,
        };
    }

    private void FlushDirtyVmUpdates()
    {
        var flags = (VmDirtyFlags)Interlocked.Exchange(ref _dirtyVmFlags, 0);
        if (flags == VmDirtyFlags.None)
        {
            return;
        }

        if (!IsLoaded)
        {
            Interlocked.Or(ref _dirtyVmFlags, (int)flags);
            return;
        }

        SyncFromVm(flags);
    }

    private void OnShellVmPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            if (e.PropertyName is null or nameof(AppShellViewModel.ActiveGate))
            {
                var gate = _shellVm.ActiveGate;
                _vm.ApplyGateConnection(gate);
                BoardSettingsPaneControl?.ApplyGateCapabilities(gate?.Capabilities, gate?.BoardInfo, gate?.OpenableRelays, gate?.PhoneNumber);
                LiveRelaysSettingsControl?.ApplyGateCapabilities(gate?.Capabilities, gate?.BoardInfo, gate?.OpenableRelays, gate?.PhoneNumber);
                SystemSettingsPaneControl?.ApplyGateOpenableRelays(gate?.OpenableRelays);
                SchedulesPaneControl?.ApplyGateConnection(gate);
            }

            if (IsLoaded)
            {
                OnPropertyChanged(nameof(CanSwitchPortalMode));
                SyncGateBranding();
            }
        }, "StaffShellPage.OnShellVmPropertyChanged");

    private void SyncGateBranding()
    {
        var gate = _shellVm.ActiveGate;
        GateDisplayName = gate is not null
            ? XamlHelpers.FormatGateDisplayName(gate.SiteName, gate.PhoneNumber)
            : "DoorKing Gate Manager";

        var isDark = IsDarkTheme;
        var resolved = _shellVm.ResolveActiveGateBrand(BrandSurface.Compact, isDark);
        if (resolved.Uri is null)
        {
            resolved = _vm.ResolveBrand(isDark);
        }

        var nextUri = resolved.Uri;
        var nextIsBanner = resolved.IsBanner;
        if (!Equals(_gateLogoUri, nextUri))
        {
            _gateLogoUri = nextUri;
            _gateLogoFailed = false;
            GateLogoSource = nextUri is null ? null : new BitmapImage(nextUri);
        }

        if (_gateLogoIsBanner != nextIsBanner)
        {
            _gateLogoIsBanner = nextIsBanner;
            OnPropertyChanged(nameof(GateLogoMaxWidth));
        }

        OnPropertyChanged(nameof(ShowGateLogo));
        OnPropertyChanged(nameof(ShowGateSiteName));

        if (gate is not null)
        {
            GateSubtitle = ShowGateSiteName
                ? $"{GateDisplayName} · {gate.PhoneNumber} ({gate.Role})"
                : $"{gate.PhoneNumber} ({gate.Role})";
        }
    }

    private void OnGateLogoImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!_gateLogoFailed)
        {
            _gateLogoFailed = true;
            SyncGateBranding();
        }
    }

    private void SyncFromVm()
    {
        Interlocked.Exchange(ref _dirtyVmFlags, 0);
        SyncFromVm(VmDirtyFlags.All);
    }

    private void SyncFromVm(VmDirtyFlags flags)
    {
        if (!IsLoaded || flags == VmDirtyFlags.None)
        {
            return;
        }

        if ((flags & VmDirtyFlags.Status) != 0)
        {
            IsBusy = _vm.IsLoading || _vm.IsRefreshing || _vm.IsEditBusy;
            IsLoadingOlderTransactions = _vm.IsLoadingOlderTransactions;
            IsRelaysBusy = _vm.IsRelaysBusy;
            SupportsServerInitiated = _vm.SupportsServerInitiated;
            ServerInitiatedUnavailableNote = _vm.ServerInitiatedUnavailableNote;
            LiveRelaysUnavailableNote = string.IsNullOrEmpty(_vm.LiveRelaysUnavailableNote)
                ? ConnTypeHelper.GetLiveRelaysUnavailableNote(_vm.ConnType, _vm.SystemFamily, _vm.Capabilities.LiveRelaysReason)
                : _vm.LiveRelaysUnavailableNote;
            if (SupportsLiveRelays != _vm.SupportsLiveRelays)
            {
                SupportsLiveRelays = _vm.SupportsLiveRelays;
                UpdateTrayQuickBuzzItems();
            }

            IsSendPreviewBusy = _vm.IsSendPreviewBusy;
            HasWorkingCopyEdits = _vm.HasWorkingCopyEdits;
            HasOlderTransactions = _vm.TxNextBefore.HasValue;
            ErrorText = _vm.ErrorMessage ?? string.Empty;
            BannerText = _vm.BannerMessage ?? string.Empty;

            if (_showEmptySlots != _vm.ShowEmptySlots)
            {
                _showEmptySlots = _vm.ShowEmptySlots;
                OnPropertyChanged(nameof(ShowEmptySlots));
            }

            OnPropertyChanged(nameof(CanSwitchPortalMode));
        }

        if ((flags & VmDirtyFlags.Residents) != 0)
        {
            SyncResidentsCollectionPreservingSelection();
            UiDispatcherHelper.SyncCollection(ConflictItems, _vm.Snapshot(_vm.Conflicts));
        }

        if ((flags & VmDirtyFlags.Transactions) != 0)
        {
            SyncFilteredTransactions();
        }

        if ((flags & VmDirtyFlags.Relays) != 0)
        {
            UiDispatcherHelper.SyncCollection(VisibleRelayItems, _vm.Snapshot(_vm.VisibleRelays));

            var timerItems = _vm.Snapshot(_vm.RelayTimers)
                .Select(timer => new RelayTimerDisplayItem(
                    timer,
                    _vm.GetRelayDisplayName(timer.Relay),
                    $"Auto-release: {XamlHelpers.FormatLocalDateTimeOrFallback(timer.ReleaseAt, timer.ReleaseAt)}"))
                .ToList();
            UiDispatcherHelper.SyncCollection(RelayTimerItems, timerItems);

            RelaysStatusText = !_vm.SupportsLiveRelays
                ? string.Empty
                : string.IsNullOrWhiteSpace(_vm.RelaysCheckedAt)
                    ? "Click Refresh State to view live relay state."
                    : $"Last checked: {TimestampFormatter.FormatLocalDateTime(_vm.RelaysCheckedAt)}";
        }

        if ((flags & VmDirtyFlags.PrefsAndMeta) != 0)
        {
            HasConfiguredCameras = _vm.Snapshot(_vm.ConfiguredCameras).Count > 0;

            _isSyncingTrackerSwitches = true;
            try
            {
                Tracker1Switch.IsOn = _vm.IsTracker1Enabled;
                Tracker2Switch.IsOn = _vm.IsTracker2Enabled;
            }
            finally
            {
                _isSyncingTrackerSwitches = false;
            }

            OnPropertyChanged(nameof(ShowElevatorPages));
            OnPropertyChanged(nameof(IsTrackerEnabled));
            OnPropertyChanged(nameof(IsSeries1812));
            OnPropertyChanged(nameof(IsNotSeries1812));
            OnPropertyChanged(nameof(SupportsTracker));
            OnPropertyChanged(nameof(SupportsSecurityLevels));
            OnPropertyChanged(nameof(SupportsApb));
            OnPropertyChanged(nameof(WritesEnabled));
            OnPropertyChanged(nameof(WritesDisabledNote));
            OnPropertyChanged(nameof(IsManualRelayRefreshOnly));
            OnPropertyChanged(nameof(RelayStatusModeNote));
            OnPropertyChanged(nameof(CanConfirmSendNow));
            UpdateTrayQuickBuzzItems();
        }

        if ((flags & VmDirtyFlags.SendPreview) != 0)
        {
            var preview = _vm.SendPreview;
            HasSendPreview = preview is not null;
            FullImageSyncNote = _vm.FullImageSyncNote;
            BridgeUnsafeWarning = _vm.BridgeUnsafeWarning;
            CanConfirmSend = _vm.CanConfirmSend;
            if (preview is not null)
            {
                SendPreviewSummary = string.Format(
                    CultureInfo.CurrentCulture,
                    "{0} pending change(s) ready to send",
                    preview.Changes.Count);
                UiDispatcherHelper.SyncCollection(SendChangeItems, preview.Changes);
            }
            else if (SendChangeItems.Count > 0)
            {
                SendChangeItems.Clear();
            }
        }

        if ((flags & VmDirtyFlags.Job) != 0)
        {
            var job = _vm.CurrentJob;
            JobStateBadge = job is null
                ? "idle"
                : string.IsNullOrWhiteSpace(job.What)
                    ? job.State
                    : $"{job.State} · {job.What}";
            JobErrorText = job?.Error ?? string.Empty;
            LinkOfflineText = _vm.LinkOfflineNote;
            UiDispatcherHelper.SyncCollection(JobLogLines, job?.Log ?? []);
        }

        if ((flags & VmDirtyFlags.Details) != 0)
        {
            RefreshSelectedResidentDetails(preserveDraftNote: true);
        }
    }

    private void SyncResidentsCollectionPreservingSelection()
    {
        if (!IsLoaded)
        {
            return;
        }

        _isSyncingSelection = true;
        try
        {
            var filtered = _vm.Snapshot(_vm.FilteredResidents);
            var validCodes = new HashSet<string>(
                _vm.Snapshot(_vm.Residents).Select(r => r.DirectoryCode),
                StringComparer.OrdinalIgnoreCase);
            _selectedDirectoryCodes.RemoveWhere(code => !validCodes.Contains(code));

            var wrapped = filtered
                .Select(r => new DirectoryRowItem(r, _selectedDirectoryCodes.Contains(r.DirectoryCode)))
                .ToList();
            UiDispatcherHelper.SyncCollection(ResidentItems, wrapped);

            if (!string.IsNullOrWhiteSpace(_selectedResidentCode))
            {
                var matching = ResidentItems.FirstOrDefault(r =>
                    string.Equals(r.DirectoryCode, _selectedResidentCode, StringComparison.OrdinalIgnoreCase));
                DirectoryListView.SelectedItem = matching;
            }

            UpdateSelectAllCheckBoxState();
            OnPropertyChanged(nameof(HasBulkSelection));
            OnPropertyChanged(nameof(BulkSelectionLabel));
        }
        finally
        {
            _isSyncingSelection = false;
        }
    }

    private void UpdateSelectAllCheckBoxState()
    {
        if (ResidentItems.Count == 0)
        {
            DirectorySelectAllCheckBox.IsChecked = false;
            return;
        }

        var checkedVisible = ResidentItems.Count(item => _selectedDirectoryCodes.Contains(item.DirectoryCode));
        if (checkedVisible == 0)
        {
            DirectorySelectAllCheckBox.IsChecked = false;
        }
        else if (checkedVisible == ResidentItems.Count)
        {
            DirectorySelectAllCheckBox.IsChecked = true;
        }
        else
        {
            DirectorySelectAllCheckBox.IsChecked = null;
        }
    }

    private void RefreshSelectedResidentDetails(bool preserveDraftNote)
    {
        if (string.IsNullOrWhiteSpace(_selectedResidentCode))
        {
            SetSelectedResidentCore(null, preserveDraftNote: false);
            return;
        }

        var refreshed = _vm.Snapshot(_vm.Residents).FirstOrDefault(r =>
            string.Equals(r.DirectoryCode, _selectedResidentCode, StringComparison.OrdinalIgnoreCase));
        SetSelectedResidentCore(refreshed, preserveDraftNote);
    }

    private void SetSelectedResidentCore(ResidentRowDto? resident, bool preserveDraftNote)
    {
        var previousCode = _selectedResident?.DirectoryCode ?? string.Empty;
        var nextCode = resident?.DirectoryCode ?? string.Empty;
        var isSameResident = string.Equals(previousCode, nextCode, StringComparison.OrdinalIgnoreCase) && resident is not null;

        _selectedResident = resident;
        _selectedResidentCode = nextCode;

        if (!isSameResident)
        {
            _isDetailCodeRevealed = false;
        }

        var serverNote = resident?.Note ?? string.Empty;
        if (!preserveDraftNote || !isSameResident || string.Equals(SelectedResidentNote, _lastSavedNote, StringComparison.Ordinal))
        {
            SelectedResidentNote = serverNote;
        }

        _lastSavedNote = serverNote;

        if (resident is null)
        {
            SelectedResidentCards.Clear();
            SelectedResidentTransactions.Clear();
        }
        else
        {
            var cards = (resident.Cards ?? [])
                .Select(card => new ResidentCardDisplayItem(card, _vm.GetCardDeviceName(card)))
                .ToList();
            UiDispatcherHelper.SyncCollection(SelectedResidentCards, cards);

            var recentTx = _vm.GetRecentTransactionsForResident(resident.DirectoryCode, 20)
                .Select(tx => new ResidentTransactionDisplayItem(
                    tx,
                    XamlHelpers.FormatTransactionTimestamp(tx.Date, tx.Time),
                    TransactionHelper.FormatHeadline(tx),
                    tx.Access ?? string.Empty,
                    FormatTransactionRelayDisplay(tx.Relay),
                    tx.Camera))
                .ToList();
            UiDispatcherHelper.SyncCollection(SelectedResidentTransactions, recentTx);
        }

        OnPropertyChanged(nameof(HasSelectedResident));
        OnPropertyChanged(nameof(SelectedResidentName));
        OnPropertyChanged(nameof(SelectedResidentCodeLabel));
        OnPropertyChanged(nameof(SelectedResidentType));
        OnPropertyChanged(nameof(SelectedResidentIsVendor));
        OnPropertyChanged(nameof(SelectedResidentHidden));
        OnPropertyChanged(nameof(SelectedResidentPhone));
        OnPropertyChanged(nameof(SelectedResidentEmail));
        OnPropertyChanged(nameof(SelectedResidentPortalStatus));
        OnPropertyChanged(nameof(SelectedResidentHasEntryCode));
        OnPropertyChanged(nameof(SelectedResidentEntryCodeDisplay));
        OnPropertyChanged(nameof(DetailRevealCodeButtonText));
        OnPropertyChanged(nameof(SelectedResidentTxCountText));
    }

    private string FormatTransactionRelayDisplay(string? rawRelay)
    {
        if (string.IsNullOrWhiteSpace(rawRelay))
        {
            return string.Empty;
        }

        var trimmed = rawRelay.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var relayIndex))
        {
            return _vm.GetRelayDisplayName(relayIndex);
        }

        return trimmed;
    }

    private void SyncFilteredTransactions()
    {
        var query = TransactionSearchText.Trim();
        var visible = _vm.Snapshot(_vm.VisibleTransactions);

        IEnumerable<TransactionRowDto> filtered = visible;
        if (_activityRangeDays > 0 && visible.Count > 0)
        {
            var newestTs = visible.Max(static row => row.Ts);
            if (newestTs > 0)
            {
                var cutoff = newestTs - (_activityRangeDays * 86_400_000L);
                filtered = filtered.Where(row => row.Ts >= cutoff);
            }
        }

        if (query.Length > 0)
        {
            filtered = filtered.Where(row =>
                row.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.EventType.Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.DirectoryCode.Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.Access.Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.Relay.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (row.Number?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                || row.Date.Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.Time.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        UiDispatcherHelper.SyncCollection(TransactionItems, filtered.ToList());
    }

    private void UpdateTrayQuickBuzzItems()
    {
        IReadOnlyList<int> openable = _vm.SupportsLiveRelays && !_vm.IsSeries1812
            ? _vm.GetOpenableRelays()
            : [];
        var signature = string.Join("|", openable.Select(r => $"{r}:{_vm.GetRelayDisplayName(r)}"));
        if (string.Equals(signature, _lastTraySignature, StringComparison.Ordinal))
        {
            return;
        }

        _lastTraySignature = signature;
        var entries = openable
            .Select(relay => new TrayQuickBuzzEntry(
                _vm.GetRelayDisplayName(relay),
                () => PulseRelayInternalAsync(relay)))
            .ToList();

        App.CurrentApp.MainWindow?.UpdateTrayQuickBuzz(entries);
    }

    private void OnResidentSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingSelection)
        {
            return;
        }

        var selected = (DirectoryListView.SelectedItem as DirectoryRowItem)?.Row;
        SetSelectedResidentCore(selected, preserveDraftNote: false);
    }

    private void OnDirectoryRowSelectClick(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: DirectoryRowItem item } cb)
        {
            return;
        }

        var isChecked = cb.IsChecked == true;
        item.IsSelected = isChecked;
        if (isChecked)
        {
            _selectedDirectoryCodes.Add(item.DirectoryCode);
        }
        else
        {
            _selectedDirectoryCodes.Remove(item.DirectoryCode);
        }

        UpdateSelectAllCheckBoxState();
        OnPropertyChanged(nameof(HasBulkSelection));
        OnPropertyChanged(nameof(BulkSelectionLabel));
    }

    private void OnDirectorySelectAllClick(object sender, RoutedEventArgs e)
    {
        var selectAll = DirectorySelectAllCheckBox.IsChecked == true;
        foreach (var item in ResidentItems)
        {
            item.IsSelected = selectAll;
            if (selectAll)
            {
                _selectedDirectoryCodes.Add(item.DirectoryCode);
            }
            else
            {
                _selectedDirectoryCodes.Remove(item.DirectoryCode);
            }
        }

        UpdateSelectAllCheckBoxState();
        OnPropertyChanged(nameof(HasBulkSelection));
        OnPropertyChanged(nameof(BulkSelectionLabel));
    }

    private void OnBulkClearSelectionClick(object sender, RoutedEventArgs e)
    {
        _selectedDirectoryCodes.Clear();
        foreach (var item in ResidentItems)
        {
            item.IsSelected = false;
        }

        UpdateSelectAllCheckBoxState();
        OnPropertyChanged(nameof(HasBulkSelection));
        OnPropertyChanged(nameof(BulkSelectionLabel));
    }

    private async void OnBulkSetSecurityLevelClick(object sender, RoutedEventArgs e)
    {
        if (_vm.IsSeries1812 || _selectedDirectoryCodes.Count == 0)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var level = (BulkSecurityLevelComboBox.SelectedItem as ComboBoxItem)?.Tag is int lvl ? lvl : 0;
            var codes = _selectedDirectoryCodes.ToList();
            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = $"Set Security Level {level:D2}",
                        Content = new TextBlock
                        {
                            Text = $"Set security level to {level:D2} on {codes.Count} selected entry(ies) in the working copy?",
                            TextWrapping = TextWrapping.Wrap,
                        },
                        PrimaryButtonText = "Apply",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "BulkSetSecurityLevelDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            await _vm.BulkResidentsAsync("setSecurityLevel", codes, level);
            _selectedDirectoryCodes.Clear();
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnBulkSetSecurityLevelClick");
    }

    private async void OnBulkDeleteSelectedClick(object sender, RoutedEventArgs e)
    {
        if (_selectedDirectoryCodes.Count == 0)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var codes = _selectedDirectoryCodes.ToList();
            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Delete Selected Entries",
                        Content = new TextBlock
                        {
                            Text = $"Delete {codes.Count} selected entry(ies) from the working copy? The physical gate will not change until you Send to Gate.",
                            TextWrapping = TextWrapping.Wrap,
                        },
                        PrimaryButtonText = "Delete selected",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Close,
                    };
                    AutomationProperties.SetAutomationId(dialog, "BulkDeleteSelectedDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            await _vm.BulkResidentsAsync("delete", codes);
            if (_selectedDirectoryCodes.Contains(_selectedResidentCode))
            {
                SetSelectedResidentCore(null, preserveDraftNote: false);
            }

            _selectedDirectoryCodes.Clear();
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnBulkDeleteSelectedClick");
    }

    private void OnCloseResidentDetailClick(object sender, RoutedEventArgs e)
    {
        _isSyncingSelection = true;
        try
        {
            DirectoryListView.SelectedItem = null;
        }
        finally
        {
            _isSyncingSelection = false;
        }

        SetSelectedResidentCore(null, preserveDraftNote: false);
    }

    private void OnDetailToggleRevealCodeClick(object sender, RoutedEventArgs e)
    {
        if (!SelectedResidentHasEntryCode)
        {
            return;
        }

        _isDetailCodeRevealed = !_isDetailCodeRevealed;
        OnPropertyChanged(nameof(SelectedResidentEntryCodeDisplay));
        OnPropertyChanged(nameof(DetailRevealCodeButtonText));
    }

    private void OnDetailCopyCodeClick(object sender, RoutedEventArgs e)
    {
        var code = _selectedResident?.EntryCode;
        if (string.IsNullOrWhiteSpace(code))
        {
            return;
        }

        var package = new DataPackage();
        package.SetText(code);
        Clipboard.SetContent(package);
        BannerText = "Entry code copied to clipboard.";
    }

    private async void OnDetailSaveNoteClick(object sender, RoutedEventArgs e)
    {
        if (_selectedResident is not { } resident)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var noteToSave = SelectedResidentNote;
            await _vm.SaveResidentNoteAsync(resident.DirectoryCode, noteToSave);
            _lastSavedNote = noteToSave;
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnDetailSaveNoteClick");
    }

    private async void OnDetailEditResidentClick(object sender, RoutedEventArgs e)
    {
        if (_selectedResident is not { } resident)
        {
            return;
        }

        await UiErrorGuard.RunAsync(() => ShowResidentEditorDialogAsync(resident), msg => ErrorText = msg, "StaffShellPage.OnDetailEditResidentClick");
    }

    private async void OnDetailPdfResidentClick(object sender, RoutedEventArgs e)
    {
        if (_selectedResident is not { } resident)
        {
            return;
        }

        await UiErrorGuard.RunAsync(() => DownloadAndSaveResidentPdfAsync(resident), msg => ErrorText = msg, "StaffShellPage.OnDetailPdfResidentClick");
    }

    private async void OnDetailDeleteResidentClick(object sender, RoutedEventArgs e)
    {
        if (_selectedResident is not { } resident)
        {
            return;
        }

        await UiErrorGuard.RunAsync(() => ConfirmAndDeleteResidentAsync(resident), msg => ErrorText = msg, "StaffShellPage.OnDetailDeleteResidentClick");
    }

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
                liveRelaysControl.ApplyGateCapabilities(activeGate?.Capabilities, activeGate?.BoardInfo, activeGate?.OpenableRelays, activeGate?.PhoneNumber);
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
                boardSettingsControl.ApplyGateCapabilities(activeGate?.Capabilities, activeGate?.BoardInfo, activeGate?.OpenableRelays, activeGate?.PhoneNumber);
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

    private async void OnQuickJumpAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await UiErrorGuard.RunAsync(ShowQuickJumpDialogAsync, msg => ErrorText = msg, "StaffShellPage.OnQuickJumpAcceleratorInvoked");
    }

    private async void OnQuickJumpNavTapped(object sender, TappedRoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(ShowQuickJumpDialogAsync, msg => ErrorText = msg, "StaffShellPage.OnQuickJumpNavTapped");
    }

    private async Task ShowQuickJumpDialogAsync()
    {
        var searchBox = new TextBox
        {
            PlaceholderText = "Search residents, vendors, cards, codes, or pages…",
        };
        AutomationProperties.SetAutomationId(searchBox, "QuickJumpSearchBox");

        var resultsPanel = new StackPanel { Spacing = 4 };
        var resultsScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 360,
            Content = resultsPanel,
        };
        AutomationProperties.SetAutomationId(resultsScroll, "QuickJumpResultsList");

        var emptyText = new TextBlock
        {
            Text = "No matches.",
            Visibility = Visibility.Collapsed,
        };
        if (Application.Current.Resources.TryGetValue("SubtleTextBrush", out var subtleObj)
            && subtleObj is Microsoft.UI.Xaml.Media.Brush subtleBrush)
        {
            emptyText.Foreground = subtleBrush;
        }

        List<QuickJumpHitItem> BuildHits(string query)
        {
            var trimmed = (query ?? string.Empty).Trim().ToLowerInvariant();
            var digits = new string(trimmed.Where(char.IsDigit).ToArray());
            var hits = new List<QuickJumpHitItem>();

            var pages = new List<(string Tag, string Label)>
            {
                ("residents", "Residents"),
            };
            if (!IsSeries1812)
            {
                pages.Add(("vendors", "Vendors"));
            }

            pages.Add(("transactions", "Activity"));
            pages.Add(("insights", "Insights"));
            pages.Add(("gatecontrol", "Gate Control"));
            if (!IsSeries1812)
            {
                pages.Add(("board:display", "Display"));
            }

            pages.Add(("relays", "Live Relays"));
            pages.Add(("board:holdopen", "Hold Open"));
            pages.Add(("board:holidays", "Holidays"));
            if (SupportsSecurityLevels)
            {
                pages.Add(("board:security", "Security Levels"));
            }

            pages.Add(("board:facility", "Facility Codes"));
            if (ShowElevatorPages)
            {
                pages.Add(("board:elevator", "Elevator Reference"));
                pages.Add(("board:relayelevator", "Relay / Elevator"));
            }

            if (SupportsApb)
            {
                pages.Add(("board:apb", "Anti-Pass Back"));
            }
            pages.Add(("board_system", "Gate Settings"));
            pages.Add(("history", "History"));
            pages.Add(("schedules", "Schedules"));
            pages.Add(("systemsettings", "System Settings"));
            pages.Add(("settings", "User Settings"));

            if (trimmed.Length == 0)
            {
                return pages.Take(10)
                    .Select(p => new QuickJumpHitItem("page", p.Label, "Page", "Page", 10, pageTag: p.Tag))
                    .ToList();
            }

            foreach (var (pTag, pLabel) in pages)
            {
                var lower = pLabel.ToLowerInvariant();
                if (lower.Contains(trimmed, StringComparison.Ordinal))
                {
                    var score = lower == trimmed ? 85 : lower.StartsWith(trimmed, StringComparison.Ordinal) ? 65 : 40;
                    hits.Add(new QuickJumpHitItem("page", pLabel, "Navigation page", "Page", score, pageTag: pTag));
                }
            }

            foreach (var resident in _vm.Snapshot(_vm.Residents))
            {
                if (!StaffGateViewModel.IsVisibleDirectoryRow(resident))
                {
                    continue;
                }

                var code = (resident.DirectoryCode ?? string.Empty).Trim();
                var codeNoZero = code.TrimStart('0');
                if (codeNoZero.Length == 0)
                {
                    codeNoZero = "0";
                }

                var name = (resident.Name ?? string.Empty).Trim();
                var entry = (resident.EntryCode ?? string.Empty).Trim();
                var cards = resident.Cards ?? [];
                var phoneDigits = new string($"{resident.AreaCode}{resident.Phone}".Where(char.IsDigit).ToArray());
                var note = resident.Note ?? string.Empty;

                var score = 0;
                if (digits.Length > 0 && (cards.Any(c => string.Equals(c, digits, StringComparison.OrdinalIgnoreCase) || string.Equals(c.TrimStart('0'), digits, StringComparison.OrdinalIgnoreCase))
                    || string.Equals(entry, digits, StringComparison.OrdinalIgnoreCase)))
                {
                    score = 100;
                }
                else if (digits.Length > 0 && (string.Equals(code, digits, StringComparison.OrdinalIgnoreCase) || string.Equals(codeNoZero, digits, StringComparison.OrdinalIgnoreCase)))
                {
                    score = 95;
                }
                else if (name.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    score = 80;
                }
                else if (name.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    score = 70;
                }
                else if (digits.Length >= 3 && (phoneDigits.Contains(digits, StringComparison.Ordinal)
                    || cards.Any(c => c.Contains(digits, StringComparison.OrdinalIgnoreCase))
                    || entry.Contains(digits, StringComparison.OrdinalIgnoreCase)))
                {
                    score = 60;
                }
                else if (note.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    score = 50;
                }

                if (score == 0)
                {
                    continue;
                }

                var parts = new List<string>(4) { resident.Type, $"#{code}" };
                if (!string.IsNullOrWhiteSpace(entry))
                {
                    parts.Add($"Entry {entry}");
                }

                if (cards.Count > 0)
                {
                    parts.Add($"Cards {string.Join(", ", cards.Take(3))}");
                }

                hits.Add(new QuickJumpHitItem(
                    "resident",
                    string.IsNullOrWhiteSpace(name) ? $"Unit #{code}" : name,
                    string.Join(" · ", parts),
                    resident.Type,
                    score,
                    resident: resident));
            }

            return hits
                .OrderByDescending(h => h.Score)
                .ThenBy(h => h.Title, StringComparer.OrdinalIgnoreCase)
                .Take(20)
                .ToList();
        }

        var currentHits = new List<QuickJumpHitItem>();
        var currentButtons = new List<Button>();
        var selectedIdx = 0;
        QuickJumpHitItem? chosenHit = null;
        ContentDialog? activeDialog = null;

        var strongStyle = Application.Current.Resources.TryGetValue("BodyStrongTextBlockStyle", out var strongObj) && strongObj is Style s1 ? s1 : null;
        var captionStyle = Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var capObj) && capObj is Style s2 ? s2 : null;
        var badgeStyle = Application.Current.Resources.TryGetValue("StatusBadgeBorderStyle", out var badgeObj) && badgeObj is Style s3 ? s3 : null;
        var accentButtonStyle = Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentObj) && accentObj is Style s4 ? s4 : null;

        void HighlightSelection()
        {
            for (var i = 0; i < currentButtons.Count; i++)
            {
                currentButtons[i].Style = i == selectedIdx ? accentButtonStyle : null;
            }
        }

        void RefreshHits()
        {
            currentHits = BuildHits(searchBox.Text);
            resultsPanel.Children.Clear();
            currentButtons.Clear();
            selectedIdx = 0;

            emptyText.Visibility = currentHits.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            for (var i = 0; i < currentHits.Count; i++)
            {
                var hit = currentHits[i];
                var rowGrid = new Grid { ColumnSpacing = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var textStack = new StackPanel { Spacing = 2 };
                var titleBlock = new TextBlock { Text = hit.Title, TextTrimming = TextTrimming.CharacterEllipsis };
                if (strongStyle is not null)
                {
                    titleBlock.Style = strongStyle;
                }

                var subBlock = new TextBlock { Text = hit.Subtitle, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = 0.8 };
                if (captionStyle is not null)
                {
                    subBlock.Style = captionStyle;
                }

                textStack.Children.Add(titleBlock);
                textStack.Children.Add(subBlock);
                Grid.SetColumn(textStack, 0);
                rowGrid.Children.Add(textStack);

                var badgeText = new TextBlock { Text = hit.Badge };
                if (captionStyle is not null)
                {
                    badgeText.Style = captionStyle;
                }

                var badgeBorder = new Border { VerticalAlignment = VerticalAlignment.Center, Child = badgeText };
                if (badgeStyle is not null)
                {
                    badgeBorder.Style = badgeStyle;
                }

                Grid.SetColumn(badgeBorder, 1);
                rowGrid.Children.Add(badgeBorder);

                var btn = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(12, 8, 12, 8),
                    Content = rowGrid,
                };
                btn.Click += (_, _) =>
                {
                    chosenHit = hit;
                    activeDialog?.Hide();
                };

                currentButtons.Add(btn);
                resultsPanel.Children.Add(btn);
            }

            HighlightSelection();
        }

        var quickJumpDebounceTimer = DispatcherQueue.CreateTimer();
        quickJumpDebounceTimer.Interval = TimeSpan.FromMilliseconds(150);
        quickJumpDebounceTimer.IsRepeating = false;
        quickJumpDebounceTimer.Tick += (_, _) => RefreshHits();

        searchBox.TextChanged += (_, _) =>
        {
            quickJumpDebounceTimer.Stop();
            if (string.IsNullOrEmpty(searchBox.Text))
            {
                RefreshHits();
            }
            else
            {
                quickJumpDebounceTimer.Start();
            }
        };
        searchBox.KeyDown += (_, keyArgs) =>
        {
            if (keyArgs.Key == VirtualKey.Enter)
            {
                if (quickJumpDebounceTimer.IsRunning)
                {
                    quickJumpDebounceTimer.Stop();
                    RefreshHits();
                }

                if (currentHits.Count > 0)
                {
                    chosenHit = currentHits[Math.Clamp(selectedIdx, 0, currentHits.Count - 1)];
                    keyArgs.Handled = true;
                    activeDialog?.Hide();
                }
            }
            else if (keyArgs.Key == VirtualKey.Down && currentHits.Count > 0)
            {
                selectedIdx = (selectedIdx + 1) % currentHits.Count;
                HighlightSelection();
                keyArgs.Handled = true;
            }
            else if (keyArgs.Key == VirtualKey.Up && currentHits.Count > 0)
            {
                selectedIdx = (selectedIdx - 1 + currentHits.Count) % currentHits.Count;
                HighlightSelection();
                keyArgs.Handled = true;
            }
        };

        RefreshHits();

        var container = new StackPanel { Spacing = 12, MinWidth = 480 };
        container.Children.Add(searchBox);
        container.Children.Add(emptyText);
        container.Children.Add(resultsScroll);

        try
        {
            await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Quick Jump",
                        Content = container,
                        CloseButtonText = "Close",
                        DefaultButton = ContentDialogButton.Close,
                    };
                    AutomationProperties.SetAutomationId(dialog, "QuickJumpDialog");
                    activeDialog = dialog;
                    dialog.Opened += (_, _) => searchBox.Focus(FocusState.Programmatic);
                    dialog.Closed += (_, _) => quickJumpDebounceTimer.Stop();
                    return dialog;
                });
        }
        finally
        {
            quickJumpDebounceTimer.Stop();
        }

        if (chosenHit is null)
        {
            return;
        }

        if (chosenHit.Kind == "page" && !string.IsNullOrWhiteSpace(chosenHit.PageTag))
        {
            SelectSidebarNavItemByTag(chosenHit.PageTag);
            await NavigateToTagAsync(chosenHit.PageTag);
        }
        else if (chosenHit.Kind == "resident" && chosenHit.Resident is { } resident)
        {
            var isVendor = string.Equals(resident.Type, "Vendor", StringComparison.OrdinalIgnoreCase);
            var targetTag = isVendor ? "vendors" : "residents";
            SelectSidebarNavItemByTag(targetTag);
            await NavigateToTagAsync(targetTag);

            DirectorySearchText = string.Empty;

            _selectedResidentCode = resident.DirectoryCode;
            SyncResidentsCollectionPreservingSelection();
            SetSelectedResidentCore(resident, preserveDraftNote: false);
        }
    }

    private void OnBoardSettingsPrefsUpdated(object? sender, GatePrefsDto prefs)
    {
        _vm.Prefs = prefs;
        BoardSettingsPaneControl?.UpdateExternalPrefs(prefs);
        LiveRelaysSettingsControl?.UpdateExternalPrefs(prefs);
        SyncFromVm(VmDirtyFlags.PrefsAndMeta | VmDirtyFlags.Relays | VmDirtyFlags.Details);
    }

    private async void OnGateDataDeleted(object? sender, EventArgs e)
    {
        await UiErrorGuard.RunAsync(() => _shellVm.CloseGateAsync(), msg => ErrorText = msg, "StaffShellPage.OnGateDataDeleted");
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

    private async void OnGateDataRefreshRequested(object? sender, EventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.RefreshAsync();
            if (_vm.Prefs is { } updatedPrefs)
            {
                BoardSettingsPaneControl?.UpdateExternalPrefs(updatedPrefs);
                LiveRelaysSettingsControl?.UpdateExternalPrefs(updatedPrefs);
            }

            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnGateDataRefreshRequested");
    }

    private async void OnConflictKeepGateClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ConflictViewDto conflict })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                await _vm.DecideConflictAsync(conflict, "gate");
                SyncFromVm();
            }, msg => ErrorText = msg, "StaffShellPage.OnConflictKeepGateClick");
        }
    }

    private async void OnConflictKeepMineClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ConflictViewDto conflict })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                await _vm.DecideConflictAsync(conflict, "mine");
                SyncFromVm();
            }, msg => ErrorText = msg, "StaffShellPage.OnConflictKeepMineClick");
        }
    }

    private async void OnImportCsvClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var window = App.CurrentApp.MainWindow;
            if (window is null)
            {
                return;
            }

            var picker = new FileOpenPicker(window.AppWindow.Id)
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                ViewMode = PickerViewMode.List,
            };
            picker.FileTypeFilter.Add(".csv");

            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            string csvText;
            try
            {
                csvText = await File.ReadAllTextAsync(file.Path);
            }
            catch (Exception ex)
            {
                ErrorText = $"Could not read {Path.GetFileName(file.Path)}: {ex.Message}";
                return;
            }

            var modeCombo = new ComboBox
            {
                Header = "Import Mode",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                SelectedIndex = 0,
            };
            modeCombo.Items.Add(new ComboBoxItem { Content = "Merge (add new & update matching directory codes)", Tag = "merge" });
            modeCombo.Items.Add(new ComboBoxItem { Content = "Replace (overwrite working copy with CSV rows)", Tag = "replace" });
            AutomationProperties.SetAutomationId(modeCombo, "ImportCsvModeComboBox");

            var content = new StackPanel { Spacing = 12, MinWidth = 420 };
            content.Children.Add(new TextBlock
            {
                Text = $"Selected file: {Path.GetFileName(file.Path)}",
                TextWrapping = TextWrapping.Wrap,
            });
            content.Children.Add(modeCombo);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Import Residents CSV",
                        Content = content,
                        PrimaryButtonText = "Import",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "ImportCsvModeDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            var mode = (modeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "merge";
            await _vm.ImportResidentsCsvAsync(csvText, mode);
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnImportCsvClick");
    }

    private async void OnLiveCameraClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var channels = _vm.Snapshot(_vm.ConfiguredCameras).ToList();
            if (channels.Count == 0 || string.IsNullOrWhiteSpace(_vm.GatePhone))
            {
                return;
            }

            var channelCombo = new ComboBox
            {
                Header = "Camera Channel",
                MinWidth = 200,
                SelectedIndex = 0,
            };
            foreach (var ch in channels)
            {
                var label = string.IsNullOrWhiteSpace(ch.Name)
                    ? $"Channel {ch.Channel}"
                    : $"Ch {ch.Channel} · {ch.Name}";
                channelCombo.Items.Add(new ComboBoxItem { Content = label, Tag = ch.Channel });
            }

            AutomationProperties.SetAutomationId(channelCombo, "LiveCameraChannelComboBox");

            var qualitySelector = new SelectorBar
            {
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            AutomationProperties.SetAutomationId(qualitySelector, "LiveCameraQualitySelectorBar");

            var sdItem = new SelectorBarItem
            {
                Text = "SD",
                Tag = "sd",
                IsSelected = true,
            };
            AutomationProperties.SetAutomationId(sdItem, "LiveCameraQualitySdItem");

            var hdItem = new SelectorBarItem
            {
                Text = "HD",
                Tag = "hd",
            };
            AutomationProperties.SetAutomationId(hdItem, "LiveCameraQualityHdItem");

            qualitySelector.Items.Add(sdItem);
            qualitySelector.Items.Add(hdItem);

            var statusText = new TextBlock
            {
                Text = "Connecting…",
                VerticalAlignment = VerticalAlignment.Bottom,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 0, 6),
            };
            if (Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var captionStyleObj)
                && captionStyleObj is Style captionStyle)
            {
                statusText.Style = captionStyle;
            }

            var headerRow = new Grid
            {
                ColumnSpacing = 12,
            };
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(channelCombo, 0);
            Grid.SetColumn(qualitySelector, 1);
            Grid.SetColumn(statusText, 2);
            headerRow.Children.Add(channelCombo);
            headerRow.Children.Add(qualitySelector);
            headerRow.Children.Add(statusText);

            var image = new Image
            {
                Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
                MinHeight = 360,
                MaxHeight = 480,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetAutomationId(image, "LiveCameraImage");

            var imageBorder = new Border
            {
                MinWidth = 640,
                MinHeight = 360,
                Child = image,
            };
            if (Application.Current.Resources.TryGetValue("DoorkingCardBorderStyle", out var cardStyleObj)
                && cardStyleObj is Style cardStyle)
            {
                imageBorder.Style = cardStyle;
            }

            var container = new StackPanel { Spacing = 12 };
            container.Children.Add(headerRow);
            container.Children.Add(imageBorder);

            using var dialogCts = new CancellationTokenSource();
            CancellationTokenSource? streamCts = null;
            var streamGeneration = 0;
            var isDialogOpen = false;
            var gatePhone = _vm.GatePhone;

            int GetSelectedChannel() =>
                (channelCombo.SelectedItem as ComboBoxItem)?.Tag is int ch ? ch : channels[0].Channel;

            string GetSelectedQuality() =>
                (qualitySelector.SelectedItem as SelectorBarItem)?.Tag as string ?? "sd";

            void UpdateStatus(string text, int gen)
            {
                UiDispatcherHelper.EnqueueOnUi(DispatcherQueue, () =>
                {
                    if (gen == Volatile.Read(ref streamGeneration))
                    {
                        statusText.Text = text;
                    }
                }, "StaffShellPage.LiveCameraStatus");
            }

            Task<bool> RenderJpegFrameAsync(byte[] jpeg, int gen, CancellationToken ct)
            {
                var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                async Task RenderOnUiAsync()
                {
                    try
                    {
                        if (ct.IsCancellationRequested || gen != Volatile.Read(ref streamGeneration))
                        {
                            tcs.TrySetResult(false);
                            return;
                        }

                        using var memStream = new InMemoryRandomAccessStream();
                        await memStream.WriteAsync(jpeg.AsBuffer());
                        memStream.Seek(0);

                        if (ct.IsCancellationRequested || gen != Volatile.Read(ref streamGeneration))
                        {
                            tcs.TrySetResult(false);
                            return;
                        }

                        var bitmap = new BitmapImage();
                        await bitmap.SetSourceAsync(memStream);

                        if (ct.IsCancellationRequested || gen != Volatile.Read(ref streamGeneration))
                        {
                            tcs.TrySetResult(false);
                            return;
                        }

                        image.Source = bitmap;
                        tcs.TrySetResult(true);
                    }
                    catch (Exception ex)
                    {
                        if (!ct.IsCancellationRequested)
                        {
                            UiErrorGuard.Report(ex, "StaffShellPage.RenderLiveCameraFrame");
                        }

                        tcs.TrySetResult(false);
                    }
                }

                var enqueued = DispatcherQueue.TryEnqueue(() => _ = RenderOnUiAsync());
                if (!enqueued)
                {
                    tcs.TrySetResult(false);
                }

                return tcs.Task;
            }

            async Task RunLiveStreamLoopAsync(int ch, string quality, int gen, CancellationToken ct)
            {
                var qualityLabel = quality.ToUpperInvariant();
                UpdateStatus($"Connecting · Ch {ch} ({qualityLabel})…", gen);

                HttpResponseMessage? response = null;
                try
                {
                    response = await _api.OpenLiveCameraStreamAsync(gatePhone, ch, quality, ct).ConfigureAwait(false);
                    var contentType = response.Content.Headers.ContentType?.ToString();
                    var isMultipart = response.IsSuccessStatusCode
                        && !string.IsNullOrWhiteSpace(contentType)
                        && contentType.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase);

                    if (isMultipart)
                    {
                        await using var netStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                        var frameShown = false;

                        await foreach (var jpeg in MjpegStreamParser.ReadFramesAsync(netStream, contentType, ct).ConfigureAwait(false))
                        {
                            if (ct.IsCancellationRequested || gen != Volatile.Read(ref streamGeneration))
                            {
                                return;
                            }

                            if (jpeg.Length == 0)
                            {
                                continue;
                            }

                            var rendered = await RenderJpegFrameAsync(jpeg, gen, ct).ConfigureAwait(false);
                            if (rendered && !frameShown && !ct.IsCancellationRequested && gen == Volatile.Read(ref streamGeneration))
                            {
                                frameShown = true;
                                UpdateStatus($"Live MJPEG · Ch {ch} · {qualityLabel}", gen);
                            }
                        }

                        if (ct.IsCancellationRequested || gen != Volatile.Read(ref streamGeneration))
                        {
                            return;
                        }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception)
                {
                    if (ct.IsCancellationRequested || gen != Volatile.Read(ref streamGeneration))
                    {
                        return;
                    }
                }
                finally
                {
                    response?.Dispose();
                }

                // Graceful fallback to /snapshot polling if /live failed or returned non-multipart.
                UpdateStatus($"Snapshot fallback · Ch {ch}", gen);
                var snapshotPath = $"api/gates/{Uri.EscapeDataString(gatePhone)}/cameras/{ch}/snapshot";
                while (!ct.IsCancellationRequested && gen == Volatile.Read(ref streamGeneration))
                {
                    try
                    {
                        var bytes = await _api.DownloadBytesAsync(snapshotPath, ct).ConfigureAwait(false);
                        if (ct.IsCancellationRequested || gen != Volatile.Read(ref streamGeneration))
                        {
                            break;
                        }

                        if (bytes.Length > 0 && await RenderJpegFrameAsync(bytes, gen, ct).ConfigureAwait(false))
                        {
                            UpdateStatus($"Snapshot fallback · Ch {ch} · {DateTime.Now.ToString("T", CultureInfo.CurrentCulture)}", gen);
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        if (!ct.IsCancellationRequested && gen == Volatile.Read(ref streamGeneration))
                        {
                            UpdateStatus($"Snapshot fallback · Ch {ch} · {ex.Message}", gen);
                        }
                    }

                    try
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(1500), ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }

            void StopCurrentStream()
            {
                Interlocked.Increment(ref streamGeneration);
                var old = Interlocked.Exchange(ref streamCts, null);
                if (old is not null)
                {
                    try
                    {
                        old.Cancel();
                    }
                    catch
                    {
                        // Ignore cancellation exceptions during switch/close.
                    }
                    finally
                    {
                        old.Dispose();
                    }
                }
            }

            void StartStream()
            {
                if (dialogCts.IsCancellationRequested)
                {
                    return;
                }

                var ch = GetSelectedChannel();
                var quality = GetSelectedQuality();

                var nextCts = CancellationTokenSource.CreateLinkedTokenSource(dialogCts.Token);
                var gen = Interlocked.Increment(ref streamGeneration);
                var old = Interlocked.Exchange(ref streamCts, nextCts);
                if (old is not null)
                {
                    try
                    {
                        old.Cancel();
                    }
                    catch
                    {
                        // Ignore cancellation exceptions on stream switch.
                    }
                    finally
                    {
                        old.Dispose();
                    }
                }

                _ = UiErrorGuard.RunAsync(
                    () => RunLiveStreamLoopAsync(ch, quality, gen, nextCts.Token),
                    context: "StaffShellPage.LiveCameraStream");
            }

            channelCombo.SelectionChanged += (_, _) =>
            {
                if (isDialogOpen)
                {
                    StartStream();
                }
            };
            qualitySelector.SelectionChanged += (_, _) =>
            {
                if (isDialogOpen)
                {
                    StartStream();
                }
            };

            try
            {
                await _dialogService.ShowAsync(
                    () => XamlRoot,
                    root =>
                    {
                        var dialog = new ContentDialog
                        {
                            XamlRoot = root,
                            Title = "Live Camera",
                            Content = container,
                            CloseButtonText = "Close",
                            DefaultButton = ContentDialogButton.Close,
                        };
                        AutomationProperties.SetAutomationId(dialog, "LiveCameraDialog");

                        dialog.Opened += (_, _) =>
                        {
                            isDialogOpen = true;
                            StartStream();
                        };

                        dialog.Closed += (_, _) =>
                        {
                            isDialogOpen = false;
                            StopCurrentStream();
                            try
                            {
                                dialogCts.Cancel();
                            }
                            catch
                            {
                                // Ignore cancellation exceptions on close.
                            }
                        };

                        return dialog;
                    });
            }
            finally
            {
                isDialogOpen = false;
                StopCurrentStream();
                try
                {
                    dialogCts.Cancel();
                }
                catch
                {
                    // Ignore cancellation exceptions during cleanup.
                }
            }
        }, msg => ErrorText = msg, "StaffShellPage.OnLiveCameraClick");
    }

    private void OnShowEmptySlotsClick(object sender, RoutedEventArgs e)
    {
        ShowEmptySlots = ShowEmptySlotsCheckBox.IsChecked == true;
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.RefreshAsync();
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnRefreshClick");
    }

    private async void OnAddResidentClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(() => ShowResidentEditorDialogAsync(existing: null), msg => ErrorText = msg, "StaffShellPage.OnAddResidentClick");
    }

    private async void OnEditResidentClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ResidentRowDto row })
        {
            await UiErrorGuard.RunAsync(() => ShowResidentEditorDialogAsync(existing: row), msg => ErrorText = msg, "StaffShellPage.OnEditResidentClick");
        }
    }

    private async Task ShowResidentEditorDialogAsync(ResidentRowDto? existing)
    {
        if (_vm.IsSeries1812)
        {
            await ShowResidentEditor1812DialogAsync(existing);
            return;
        }

        var isEdit = existing is not null;

        var dirCodeBox = new TextBox
        {
            Header = "Directory Code",
            Text = existing?.DirectoryCode ?? string.Empty,
            PlaceholderText = $"e.g. {new string('0', Math.Max(1, _vm.DirDigits))}",
            IsReadOnly = isEdit,
        };
        AutomationProperties.SetAutomationId(dirCodeBox, "ResidentDialogDirCodeBox");

        var nameBox = new TextBox
        {
            Header = "Name",
            Text = existing?.Name ?? string.Empty,
            PlaceholderText = "Resident or vendor name",
        };
        AutomationProperties.SetAutomationId(nameBox, "ResidentDialogNameBox");

        var defaultIsVendor = existing is not null
            ? string.Equals(existing.Type, "Vendor", StringComparison.OrdinalIgnoreCase)
            : string.Equals(_directoryTypeFilter, "Vendor", StringComparison.OrdinalIgnoreCase);

        var typeCombo = new ComboBox
        {
            Header = "Type",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { "Resident", "Vendor" },
            SelectedIndex = defaultIsVendor ? 1 : 0,
        };
        AutomationProperties.SetAutomationId(typeCombo, "ResidentDialogTypeCombo");

        var areaCodeBox = new TextBox
        {
            Header = "Area Code",
            Text = existing?.AreaCode ?? string.Empty,
            PlaceholderText = "3 digits",
        };
        AutomationProperties.SetAutomationId(areaCodeBox, "ResidentDialogAreaCodeBox");

        var phoneBox = new TextBox
        {
            Header = "Phone",
            Text = existing?.Phone ?? string.Empty,
            PlaceholderText = "7 digits",
        };
        AutomationProperties.SetAutomationId(phoneBox, "ResidentDialogPhoneBox");

        var entryCodeDigits = _vm.EntryCodeDigits;
        var entryCodeBox = new TextBox
        {
            Header = $"Entry Code ({entryCodeDigits} digits)",
            Text = existing?.EntryCode ?? string.Empty,
            PlaceholderText = $"Optional {entryCodeDigits}-digit code",
        };
        AutomationProperties.SetAutomationId(entryCodeBox, "ResidentDialogEntryCodeBox");

        var validationText = new TextBlock
        {
            Text = string.Empty,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        if (Application.Current.Resources.TryGetValue("DangerAccentBrush", out var brushObj)
            && brushObj is Microsoft.UI.Xaml.Media.Brush dangerBrush)
        {
            validationText.Foreground = dangerBrush;
        }

        var generateCodeButton = new Button
        {
            Content = "Generate Safe Code",
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        AutomationProperties.SetAutomationId(generateCodeButton, "ResidentDialogGenerateCodeButton");
        generateCodeButton.Click += async (_, _) =>
        {
            generateCodeButton.IsEnabled = false;
            try
            {
                entryCodeBox.Text = await _vm.SuggestEntryCodeAsync();
                validationText.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                UiErrorGuard.Report(ex, "StaffShellPage.SuggestEntryCodeAsync");
                validationText.Text = ex.Message;
                validationText.Visibility = Visibility.Visible;
            }
            finally
            {
                generateCodeButton.IsEnabled = true;
            }
        };

        var entryRow = new Grid { ColumnSpacing = 8 };
        entryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        entryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(entryCodeBox, 0);
        Grid.SetColumn(generateCodeButton, 1);
        entryRow.Children.Add(entryCodeBox);
        entryRow.Children.Add(generateCodeButton);

        var cardsBox = new TextBox
        {
            Header = "Cards / Remotes (comma-separated)",
            Text = existing is { Cards.Count: > 0 } ? string.Join(", ", existing.Cards) : string.Empty,
            PlaceholderText = "e.g. 12345, 67890",
        };
        AutomationProperties.SetAutomationId(cardsBox, "ResidentDialogCardsBox");

        var emailBox = new TextBox
        {
            Header = "Email",
            Text = existing?.Email ?? string.Empty,
            PlaceholderText = "Optional email",
        };
        AutomationProperties.SetAutomationId(emailBox, "ResidentDialogEmailBox");

        var portalToggle = new ToggleSwitch
        {
            Header = "Enable Resident Portal",
            IsOn = existing?.PortalEnabled == true,
            IsEnabled = !string.IsNullOrWhiteSpace(emailBox.Text),
            Visibility = defaultIsVendor ? Visibility.Collapsed : Visibility.Visible,
        };
        AutomationProperties.SetAutomationId(portalToggle, "ResidentDialogPortalToggle");

        emailBox.TextChanged += (_, _) =>
        {
            var hasEmail = !string.IsNullOrWhiteSpace(emailBox.Text);
            portalToggle.IsEnabled = hasEmail;
            if (!hasEmail)
            {
                portalToggle.IsOn = false;
            }
        };

        typeCombo.SelectionChanged += (_, _) =>
        {
            var vendorSelected = string.Equals(typeCombo.SelectedItem as string, "Vendor", StringComparison.OrdinalIgnoreCase);
            portalToggle.Visibility = vendorSelected ? Visibility.Collapsed : Visibility.Visible;
        };

        var noteBox = new TextBox
        {
            Header = "Note",
            Text = existing?.Note ?? string.Empty,
            PlaceholderText = "Optional note",
        };
        AutomationProperties.SetAutomationId(noteBox, "ResidentDialogNoteBox");

        var hiddenCheckBox = new CheckBox
        {
            Content = "Hide from directory display",
            IsChecked = existing?.Hidden == true,
        };
        AutomationProperties.SetAutomationId(hiddenCheckBox, "ResidentDialogHiddenCheckBox");

        var formStack = new StackPanel { Spacing = 12, MinWidth = 440 };
        formStack.Children.Add(dirCodeBox);
        formStack.Children.Add(nameBox);
        formStack.Children.Add(typeCombo);
        formStack.Children.Add(areaCodeBox);
        formStack.Children.Add(phoneBox);
        formStack.Children.Add(entryRow);
        formStack.Children.Add(cardsBox);
        formStack.Children.Add(emailBox);
        formStack.Children.Add(portalToggle);
        formStack.Children.Add(noteBox);
        formStack.Children.Add(hiddenCheckBox);
        formStack.Children.Add(validationText);

        ResidentEditRequest? builtRequest = null;

        var result = await _dialogService.ShowAsync(
            () => XamlRoot,
            root =>
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = root,
                    Title = isEdit
                        ? $"Edit {existing!.Type} #{existing.DirectoryCode}"
                        : defaultIsVendor ? "Add Vendor" : "Add Resident",
                    Content = new ScrollViewer
                    {
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        MaxHeight = 520,
                        Content = formStack,
                    },
                    PrimaryButtonText = "Save",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary,
                };
                AutomationProperties.SetAutomationId(dialog, "ResidentEditorDialog");

                dialog.PrimaryButtonClick += (_, args) =>
                {
                    var dirCode = dirCodeBox.Text.Trim();
                    var name = nameBox.Text.Trim();
                    var entryCode = entryCodeBox.Text.Trim();

                    if (!isEdit && string.IsNullOrWhiteSpace(dirCode))
                    {
                        validationText.Text = "Directory code is required.";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    if (string.IsNullOrWhiteSpace(name))
                    {
                        validationText.Text = "Name is required.";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    if (!string.IsNullOrWhiteSpace(entryCode) && (entryCode.Length != entryCodeDigits || !entryCode.All(char.IsAsciiDigit)))
                    {
                        validationText.Text = $"Entry code must be exactly {entryCodeDigits} digits, or click Generate Safe Code.";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    var selectedType = typeCombo.SelectedItem as string ?? "Resident";
                    var isVendor = string.Equals(selectedType, "Vendor", StringComparison.OrdinalIgnoreCase);
                    var cards = cardsBox.Text
                        .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .ToList();

                    builtRequest = new ResidentEditRequest
                    {
                        DirectoryCode = dirCode,
                        Name = name,
                        Type = selectedType,
                        Vendor = isVendor,
                        Hidden = hiddenCheckBox.IsChecked == true,
                        AreaCode = areaCodeBox.Text.Trim(),
                        Phone = phoneBox.Text.Trim(),
                        EntryCode = entryCode,
                        Cards = cards,
                        Email = string.IsNullOrWhiteSpace(emailBox.Text) ? null : emailBox.Text.Trim(),
                        PortalEnabled = !isVendor ? (portalToggle.IsOn && !string.IsNullOrWhiteSpace(emailBox.Text)) : null,
                        Note = string.IsNullOrWhiteSpace(noteBox.Text) ? null : noteBox.Text.Trim(),
                    };
                };

                return dialog;
            });

        if (result != ContentDialogResult.Primary || builtRequest is null)
        {
            return;
        }

        if (isEdit)
        {
            await _vm.UpdateResidentAsync(existing!.DirectoryCode, builtRequest);
        }
        else
        {
            await _vm.AddResidentAsync(builtRequest);
        }

        SyncFromVm();
    }

    private async Task ShowResidentEditor1812DialogAsync(ResidentRowDto? existing)
    {
        var isEdit = existing is not null;
        var emptyCodes = isEdit
            ? Array.Empty<string>()
            : Series1812ResidentHelper.ComputeEmptySlotKeys(_vm.Snapshot(_vm.Residents));
        var initialSlot = existing?.DirectoryCode ?? emptyCodes.FirstOrDefault() ?? string.Empty;
        var entryCodeDigits = _vm.EntryCodeDigits;

        var slotCombo = new ComboBox
        {
            Header = "Slot (01..50 directory, dev-51..dev-100 device-only)",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = emptyCodes,
            SelectedItem = string.IsNullOrEmpty(initialSlot) ? null : initialSlot,
            Visibility = isEdit ? Visibility.Collapsed : Visibility.Visible,
        };
        AutomationProperties.SetAutomationId(slotCombo, "Resident1812SlotCombo");

        var slotReadOnly = new TextBox
        {
            Header = "Slot",
            Text = existing?.DirectoryCode ?? string.Empty,
            IsReadOnly = true,
            Visibility = isEdit ? Visibility.Visible : Visibility.Collapsed,
        };

        var nameBox = new TextBox
        {
            Header = "Name",
            Text = existing?.Name ?? string.Empty,
            MaxLength = Series1812ResidentHelper.NameMaxLength,
            PlaceholderText = "Up to 15 characters",
        };
        AutomationProperties.SetAutomationId(nameBox, "Resident1812NameBox");

        var phoneBox = new TextBox
        {
            Header = "Phone (DirCode 24..50 only)",
            Text = existing?.Phone ?? string.Empty,
            MaxLength = Series1812ResidentHelper.PhoneMaxLength,
            PlaceholderText = "Up to 20 chars: digits and * # , - ( )",
        };
        AutomationProperties.SetAutomationId(phoneBox, "Resident1812PhoneBox");

        var devTypeCombo = new ComboBox
        {
            Header = "Device type",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { "None", "Card", "Transmitter", "Access code", "Other" },
            SelectedIndex = (existing?.DevType?.ToLowerInvariant()) switch
            {
                "card" => 1,
                "transmitter" => 2,
                "access_code" => 3,
                "other" => 4,
                _ => 0,
            },
        };
        AutomationProperties.SetAutomationId(devTypeCombo, "Resident1812DevTypeCombo");

        string SelectedDevType() => devTypeCombo.SelectedIndex switch
        {
            1 => "card",
            2 => "transmitter",
            3 => "access_code",
            4 => "other",
            _ => string.Empty,
        };

        var devNumberBox = new TextBox
        {
            Header = "Device number",
            Text = existing?.DeviceNumber ?? string.Empty,
            PlaceholderText = "Select a device type first",
            IsEnabled = devTypeCombo.SelectedIndex > 0,
        };
        AutomationProperties.SetAutomationId(devNumberBox, "Resident1812DevNumberBox");

        var validationText = new TextBlock
        {
            Text = string.Empty,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        if (Application.Current.Resources.TryGetValue("DangerAccentBrush", out var brushObj)
            && brushObj is Microsoft.UI.Xaml.Media.Brush dangerBrush)
        {
            validationText.Foreground = dangerBrush;
        }

        var generateCodeButton = new Button
        {
            Content = $"Generate ({entryCodeDigits}-digit)",
            VerticalAlignment = VerticalAlignment.Bottom,
            Visibility = string.Equals(SelectedDevType(), "access_code", StringComparison.Ordinal)
                ? Visibility.Visible
                : Visibility.Collapsed,
        };
        generateCodeButton.Click += async (_, _) =>
        {
            generateCodeButton.IsEnabled = false;
            try
            {
                devTypeCombo.SelectedIndex = 3;
                devNumberBox.Text = await _vm.SuggestEntryCodeAsync();
                validationText.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                UiErrorGuard.Report(ex, "StaffShellPage.Suggest1812EntryCode");
                validationText.Text = ex.Message;
                validationText.Visibility = Visibility.Visible;
            }
            finally
            {
                generateCodeButton.IsEnabled = true;
            }
        };

        var devRow = new Grid { ColumnSpacing = 8 };
        devRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        devRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(devNumberBox, 0);
        Grid.SetColumn(generateCodeButton, 1);
        devRow.Children.Add(devNumberBox);
        devRow.Children.Add(generateCodeButton);

        var relayModeCombo = new ComboBox
        {
            Header = "Relay mode",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { "Momentary", "Hold" },
            SelectedIndex = string.Equals(existing?.RelayMode, "hold", StringComparison.OrdinalIgnoreCase) ? 1 : 0,
        };
        AutomationProperties.SetAutomationId(relayModeCombo, "Resident1812RelayModeCombo");

        var selectedZones = new List<int>(existing?.TimeZones ?? []);
        var tzBoxes = new CheckBox[7];
        var isSyncingTz = false;
        var tzPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        for (var i = 0; i < 7; i++)
        {
            var tz = i;
            var box = new CheckBox
            {
                Content = $"T{tz}",
                IsChecked = selectedZones.Contains(tz),
                MinWidth = 0,
            };
            box.Checked += (_, _) =>
            {
                if (isSyncingTz)
                {
                    return;
                }

                var updated = Series1812ResidentHelper.ToggleTimeZone(selectedZones, tz);
                selectedZones.Clear();
                selectedZones.AddRange(updated);
                isSyncingTz = true;
                try
                {
                    for (var k = 0; k < 7; k++)
                    {
                        tzBoxes[k].IsChecked = selectedZones.Contains(k);
                    }
                }
                finally
                {
                    isSyncingTz = false;
                }
            };
            box.Unchecked += (_, _) =>
            {
                if (isSyncingTz)
                {
                    return;
                }

                selectedZones.Remove(tz);
            };
            tzBoxes[i] = box;
            tzPanel.Children.Add(box);
        }

        var emailBox = new TextBox
        {
            Header = "Email",
            Text = existing?.Email ?? string.Empty,
            PlaceholderText = "Optional email",
        };
        var portalToggle = new ToggleSwitch
        {
            Header = "Enable Resident Portal",
            IsOn = existing?.PortalEnabled == true,
            IsEnabled = !string.IsNullOrWhiteSpace(emailBox.Text),
        };
        emailBox.TextChanged += (_, _) =>
        {
            var hasEmail = !string.IsNullOrWhiteSpace(emailBox.Text);
            portalToggle.IsEnabled = hasEmail;
            if (!hasEmail)
            {
                portalToggle.IsOn = false;
            }
        };

        var noteBox = new TextBox
        {
            Header = "Note",
            Text = existing?.Note ?? string.Empty,
            PlaceholderText = "Optional note",
        };

        string CurrentSlotKey() => isEdit ? existing!.DirectoryCode : (slotCombo.SelectedItem as string ?? string.Empty);

        void SyncSlotDependentFields()
        {
            var slotKey = CurrentSlotKey();
            var deviceOnly = existing?.DeviceOnly == true || Series1812ResidentHelper.IsDeviceOnlySlot(slotKey);
            var phoneAllowed = Series1812ResidentHelper.PhoneAllowedForSlot(slotKey);
            nameBox.Header = deviceOnly ? "Name (optional)" : "Name";
            phoneBox.IsEnabled = phoneAllowed;
            if (!phoneAllowed)
            {
                phoneBox.Text = string.Empty;
                phoneBox.PlaceholderText = "Unavailable on this slot (DirCode 24..50 only)";
            }
            else
            {
                phoneBox.PlaceholderText = "Up to 20 chars: digits and * # , - ( )";
            }

            emailBox.Visibility = deviceOnly ? Visibility.Collapsed : Visibility.Visible;
            portalToggle.Visibility = deviceOnly ? Visibility.Collapsed : Visibility.Visible;
        }

        slotCombo.SelectionChanged += (_, _) => SyncSlotDependentFields();
        devTypeCombo.SelectionChanged += (_, _) =>
        {
            var devType = SelectedDevType();
            devNumberBox.IsEnabled = devType.Length > 0;
            generateCodeButton.Visibility = string.Equals(devType, "access_code", StringComparison.Ordinal)
                ? Visibility.Visible
                : Visibility.Collapsed;
            if (devType.Length == 0)
            {
                devNumberBox.Text = string.Empty;
                devNumberBox.PlaceholderText = "Select a device type first";
            }
            else
            {
                devNumberBox.PlaceholderText = $"0..{Series1812ResidentHelper.DeviceNumberMax(devType)}";
            }
        };
        SyncSlotDependentFields();

        var formStack = new StackPanel { Spacing = 12, MinWidth = 440 };
        formStack.Children.Add(isEdit ? slotReadOnly : slotCombo);
        formStack.Children.Add(nameBox);
        formStack.Children.Add(phoneBox);
        formStack.Children.Add(devTypeCombo);
        formStack.Children.Add(devRow);
        formStack.Children.Add(relayModeCombo);
        var timeZonesHelp = new TextBlock { Text = "Time zones (T0 excludes T1..T6; T1/T2 excludes T3..T6)" };
        if (Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var tzCaptionStyleObj)
            && tzCaptionStyleObj is Style tzCaptionStyle)
        {
            timeZonesHelp.Style = tzCaptionStyle;
        }

        formStack.Children.Add(timeZonesHelp);
        formStack.Children.Add(tzPanel);
        formStack.Children.Add(emailBox);
        formStack.Children.Add(portalToggle);
        formStack.Children.Add(noteBox);
        formStack.Children.Add(validationText);

        ResidentEditRequest? builtRequest = null;

        var result = await _dialogService.ShowAsync(
            () => XamlRoot,
            root =>
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = root,
                    Title = isEdit ? $"Edit Slot {existing!.DirectoryCode}" : "Add 1812 Resident / Device",
                    Content = new ScrollViewer
                    {
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        MaxHeight = 520,
                        Content = formStack,
                    },
                    PrimaryButtonText = "Save",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary,
                };

                dialog.PrimaryButtonClick += (_, args) =>
                {
                    var slotKey = CurrentSlotKey();
                    var slotIndex = Series1812ResidentHelper.ParseSlotKey(slotKey);
                    if (slotIndex is null)
                    {
                        validationText.Text = "Select a vacant slot (01..50 or dev-51..dev-100).";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    var deviceOnly = existing?.DeviceOnly == true || Series1812ResidentHelper.IsDeviceOnlySlot(slotKey);
                    var name = nameBox.Text;
                    var nameErr = Series1812ResidentHelper.ValidateName(name, deviceOnly);
                    if (nameErr is not null)
                    {
                        validationText.Text = nameErr;
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    var phone = Series1812ResidentHelper.PhoneAllowedForSlot(slotKey) ? phoneBox.Text.Trim() : string.Empty;
                    var phoneErr = Series1812ResidentHelper.ValidatePhone(phone, slotKey);
                    if (phoneErr is not null)
                    {
                        validationText.Text = phoneErr;
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    var devType = SelectedDevType();
                    var devErr = Series1812ResidentHelper.ValidateDeviceNumber(devType, devNumberBox.Text);
                    if (devErr is not null)
                    {
                        validationText.Text = devErr;
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    if (deviceOnly && string.IsNullOrWhiteSpace(name) && (devType.Length == 0 || string.IsNullOrWhiteSpace(devNumberBox.Text)))
                    {
                        validationText.Text = "A device-only slot requires a device number or name.";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    var tzErr = Series1812ResidentHelper.ValidateTimeZones(selectedZones);
                    if (tzErr is not null)
                    {
                        validationText.Text = tzErr;
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    var formattedDevice = devType.Length > 0 && !string.IsNullOrWhiteSpace(devNumberBox.Text)
                        ? Series1812ResidentHelper.FormatDeviceNumber(devType, devNumberBox.Text, entryCodeDigits)
                        : string.Empty;
                    var nextEmail = string.IsNullOrWhiteSpace(emailBox.Text) ? null : emailBox.Text.Trim();
                    builtRequest = new ResidentEditRequest
                    {
                        DirectoryCode = slotKey,
                        SlotIndex = slotIndex,
                        DeviceOnly = deviceOnly,
                        Name = name.Trim(),
                        Phone = phone,
                        DevType = formattedDevice.Length > 0 ? devType : string.Empty,
                        DeviceNumber = formattedDevice,
                        TimeZones = [.. selectedZones],
                        RelayMode = relayModeCombo.SelectedIndex == 1 ? "hold" : "momentary",
                        Email = deviceOnly ? null : nextEmail,
                        PortalEnabled = deviceOnly ? null : (nextEmail is not null && portalToggle.IsOn),
                        Note = string.IsNullOrWhiteSpace(noteBox.Text) ? null : noteBox.Text.Trim(),
                    };
                };

                return dialog;
            });

        if (result != ContentDialogResult.Primary || builtRequest is null)
        {
            return;
        }

        if (isEdit)
        {
            await _vm.UpdateResidentAsync(existing!.DirectoryCode, builtRequest);
        }
        else
        {
            await _vm.AddResidentAsync(builtRequest);
        }

        SyncFromVm();
    }

    private async void OnDeleteResidentClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ResidentRowDto row })
        {
            await UiErrorGuard.RunAsync(() => ConfirmAndDeleteResidentAsync(row), msg => ErrorText = msg, "StaffShellPage.OnDeleteResidentClick");
        }
    }

    private async Task ConfirmAndDeleteResidentAsync(ResidentRowDto row)
    {
        var result = await _dialogService.ShowAsync(
            () => XamlRoot,
            root =>
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = root,
                    Title = string.Equals(row.Type, "Vendor", StringComparison.OrdinalIgnoreCase)
                        ? "Delete Vendor"
                        : "Delete Resident",
                    Content = new TextBlock
                    {
                        Text = $"Remove \"{row.Name}\" (#{row.DirectoryCode}) from the working copy?",
                        TextWrapping = TextWrapping.Wrap,
                    },
                    PrimaryButtonText = "Delete",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                };
                AutomationProperties.SetAutomationId(dialog, "DeleteResidentConfirmDialog");
                return dialog;
            });

        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        await _vm.DeleteResidentAsync(row.DirectoryCode);
        if (string.Equals(_selectedResidentCode, row.DirectoryCode, StringComparison.OrdinalIgnoreCase))
        {
            SetSelectedResidentCore(null, preserveDraftNote: false);
        }

        SyncFromVm();
    }

    private async void OnResidentPdfClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ResidentRowDto row })
        {
            await UiErrorGuard.RunAsync(() => DownloadAndSaveResidentPdfAsync(row), msg => ErrorText = msg, "StaffShellPage.OnResidentPdfClick");
        }
    }

    private async Task DownloadAndSaveResidentPdfAsync(ResidentRowDto row)
    {
        var bytes = await _vm.DownloadResidentInstructionsPdfAsync(
            new InstructionsPdfRequest(directoryCode: row.DirectoryCode));
        if (bytes is null || bytes.Length == 0)
        {
            SyncFromVm();
            return;
        }

        await SaveFileBytesAsync(
            $"instructions-{row.DirectoryCode}",
            "PDF Document",
            ".pdf",
            bytes);
    }

    private async void OnExportCsvClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var csv = _vm.ExportResidentsCsv();
            var bytes = Encoding.UTF8.GetBytes(csv);
            await SaveFileBytesAsync(
                $"doorking-directory-{_vm.GatePhone}",
                "CSV File",
                ".csv",
                bytes);
        }, msg => ErrorText = msg, "StaffShellPage.OnExportCsvClick");
    }

    private async Task SaveFileBytesAsync(string suggestedFileName, string typeDescription, string extension, byte[] bytes)
    {
        var window = App.CurrentApp.MainWindow;
        if (window is null)
        {
            return;
        }

        var picker = new FileSavePicker(window.AppWindow.Id)
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = suggestedFileName,
        };
        picker.FileTypeChoices.Add(typeDescription, (string[])[extension]);

        var file = await picker.PickSaveFileAsync();
        if (file is not null)
        {
            await File.WriteAllBytesAsync(file.Path, bytes);
            BannerText = $"Saved {Path.GetFileName(file.Path)}.";
        }
    }

    private void OnActivityRangeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded)
        {
            return;
        }

        if ((ActivityRangeComboBox.SelectedItem as ComboBoxItem)?.Tag is string tag
            && int.TryParse(tag, NumberStyles.None, CultureInfo.InvariantCulture, out var days))
        {
            _activityRangeDays = days;
            SyncFilteredTransactions();
        }
    }

    private async void OnExportActivityCsvClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var csv = _vm.ExportTransactionsCsv(TransactionItems);
            var bytes = Encoding.UTF8.GetBytes(csv);
            await SaveFileBytesAsync(
                $"doorking-activity-{_vm.GatePhone}",
                "CSV File",
                ".csv",
                bytes);
        }, msg => ErrorText = msg, "StaffShellPage.OnExportActivityCsvClick");
    }

    private async void OnLoadOlderTransactionsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var visible = _vm.Snapshot(_vm.VisibleTransactions);
            var pastWindow = false;
            if (_activityRangeDays > 0 && visible.Count > 0)
            {
                var newestTs = visible.Max(static r => r.Ts);
                var oldestTs = visible.Min(static r => r.Ts);
                pastWindow = newestTs > 0 && oldestTs <= newestTs - (_activityRangeDays * 86_400_000L);
            }

            await _vm.LoadOlderTransactionsAsync();
            if (pastWindow)
            {
                _activityRangeDays = 0;
                ActivityRangeComboBox.SelectedIndex = 3;
            }

            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnLoadOlderTransactionsClick");
    }

    private async void OnViewTransactionMediaClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TransactionRowDto row })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                if (XamlRoot is { } root)
                {
                    await _mediaPreview.ShowTransactionMediaAsync(root, _vm.GatePhone, row, isPortal: false);
                }
            }, msg => ErrorText = msg, "StaffShellPage.OnViewTransactionMediaClick");
        }
    }

    private async void OnRefreshRelaysClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.RefreshRelaysAsync();
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnRefreshRelaysClick");
    }

    private async void OnPulseRelayClick(object sender, RoutedEventArgs e)
    {
        if (_vm.IsSeries1812)
        {
            return;
        }

        if (sender is Button { Tag: RelayDisplayItem { CanPulse: true } relay })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                await PulseRelayInternalAsync(relay.Relay);
                SyncFromVm();
            }, msg => ErrorText = msg, "StaffShellPage.OnPulseRelayClick");
        }
    }

    private async Task PulseRelayInternalAsync(int relay)
    {
        if (_vm.IsSeries1812)
        {
            return;
        }

        await _vm.SetRelayAsync(relay, active: true, holdMinutes: null);
        await Task.Delay(TimeSpan.FromSeconds(2));
        await _vm.SetRelayAsync(relay, active: false, holdMinutes: null);
    }

    private int GetSelectedRelayHoldMinutes()
    {
        var tag = (RelayHoldDurationComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
        return int.TryParse(tag, NumberStyles.None, CultureInfo.InvariantCulture, out var mins) ? mins : 30;
    }

    private async void OnHoldOpenRelayClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RelayDisplayItem { CanControl: true } relay })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                var holdMins = GetSelectedRelayHoldMinutes();
                await _vm.SetRelayAsync(relay.Relay, active: true, holdMinutes: holdMins > 0 ? holdMins : null);
                SyncFromVm();
            }, msg => ErrorText = msg, "StaffShellPage.OnHoldOpenRelayClick");
        }
    }

    private async void OnTracker1Toggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingTrackerSwitches)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.ToggleTrackerExpansionAsync(1, Tracker1Switch.IsOn);
            if (LiveRelaysSettingsControl is { } liveRelaysControl)
            {
                await liveRelaysControl.EnsureLoadedAsync(_vm.GatePhone, forceReload: true);
            }

            SyncFromVm(VmDirtyFlags.Status | VmDirtyFlags.PrefsAndMeta | VmDirtyFlags.Relays);
        }, msg => ErrorText = msg, "StaffShellPage.OnTracker1Toggled");
    }

    private async void OnTracker2Toggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingTrackerSwitches)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.ToggleTrackerExpansionAsync(2, Tracker2Switch.IsOn);
            if (LiveRelaysSettingsControl is { } liveRelaysControl)
            {
                await liveRelaysControl.EnsureLoadedAsync(_vm.GatePhone, forceReload: true);
            }

            SyncFromVm(VmDirtyFlags.Status | VmDirtyFlags.PrefsAndMeta | VmDirtyFlags.Relays);
        }, msg => ErrorText = msg, "StaffShellPage.OnTracker2Toggled");
    }

    private async void OnReleaseRelayClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RelayDisplayItem { CanControl: true } relay })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                await _vm.SetRelayAsync(relay.Relay, active: false, holdMinutes: null);
                SyncFromVm();
            }, msg => ErrorText = msg, "StaffShellPage.OnReleaseRelayClick");
        }
    }

    private async void OnCancelRelayTimerClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RelayTimerDto timer })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                await _vm.CancelRelayTimerAsync(timer.Relay);
                SyncFromVm();
            }, msg => ErrorText = msg, "StaffShellPage.OnCancelRelayTimerClick");
        }
    }

    private async void OnPullResidentsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.StartPullAsync("residents");
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnPullResidentsClick");
    }

    private async void OnPullTransactionsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.StartPullAsync("transactions");
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnPullTransactionsClick");
    }

    private async void OnPullSnapshotsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.StartPullAsync("snapshots");
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnPullSnapshotsClick");
    }

    private async void OnPreviewSendClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.LoadSendPreviewAsync();
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnPreviewSendClick");
    }

    private async void OnConfirmSendClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!_vm.CanConfirmSend)
            {
                return;
            }

            var count = _vm.SendPreview?.Changes.Count ?? 0;
            var confirmText = string.Format(
                CultureInfo.CurrentCulture,
                "Write {0} pending change(s) to the DoorKing controller now?",
                count);
            var fullImageSyncNote = _vm.FullImageSyncNote;
            if (!string.IsNullOrEmpty(fullImageSyncNote))
            {
                confirmText += Environment.NewLine + Environment.NewLine + fullImageSyncNote;
            }

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Send Changes to Gate",
                        Content = new TextBlock
                        {
                            Text = confirmText,
                            TextWrapping = TextWrapping.Wrap,
                        },
                        PrimaryButtonText = "Send to Gate",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Close,
                    };
                    AutomationProperties.SetAutomationId(dialog, "ConfirmSendToGateDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            await _vm.ConfirmSendAsync();
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnConfirmSendClick");
    }

    private async void OnResetWorkingCopyClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Reset to Gate",
                        Content = new TextBlock
                        {
                            Text = "Discard all unsent working-copy changes and reset to the last gate pull?",
                            TextWrapping = TextWrapping.Wrap,
                        },
                        PrimaryButtonText = "Reset to Gate",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Close,
                    };
                    AutomationProperties.SetAutomationId(dialog, "ResetWorkingCopyDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            await _vm.ResetWorkingCopyAsync();
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnResetWorkingCopyClick");
    }

    private void OnErrorClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.ErrorMessage = null;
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
