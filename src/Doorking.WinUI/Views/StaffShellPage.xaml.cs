using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;

namespace Doorking.WinUI.Views;

public sealed class ResidentCardDisplayItem
{
    public ResidentCardDisplayItem(string cardNumber, string deviceName)
    {
        CardNumber = cardNumber ?? string.Empty;
        DeviceName = deviceName ?? string.Empty;
    }

    public string CardNumber { get; }

    public string DeviceName { get; }
}

public sealed class ResidentTransactionDisplayItem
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
}

public sealed class RelayTimerDisplayItem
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
}

public sealed partial class StaffShellPage : Page, INotifyPropertyChanged
{
    private readonly AppShellViewModel _shellVm;
    private readonly StaffGateViewModel _vm;
    private readonly DoorkingApiClient _api;
    private readonly MediaPreviewService _mediaPreview;
    private readonly DialogService _dialogService;

    private string _activePane = "directory";
    private string _directoryTypeFilter = "Resident";
    private int _residentCount;
    private int _vendorCount;
    private string _lastTraySignature = string.Empty;
    private string _directorySearchText = string.Empty;
    private string _transactionSearchText = string.Empty;
    private bool _showEmptySlots;
    private bool _isBusy;
    private bool _isLoadingOlderTransactions;
    private bool _isRelaysBusy;
    private bool _isSendPreviewBusy;
    private bool _hasWorkingCopyEdits;
    private bool _hasOlderTransactions;
    private bool _hasSendPreview;
    private bool _hasConfiguredCameras;
    private string _gateSubtitle = string.Empty;
    private string _relaysStatusText = "Query the controller to view live relay state.";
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
        Loaded += OnPageLoaded;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<ResidentRowDto> ResidentItems { get; } = [];
    public ObservableCollection<ConflictViewDto> ConflictItems { get; } = [];
    public ObservableCollection<TransactionRowDto> TransactionItems { get; } = [];
    public ObservableCollection<RelayDisplayItem> VisibleRelayItems { get; } = [];
    public ObservableCollection<RelayTimerDisplayItem> RelayTimerItems { get; } = [];
    public ObservableCollection<SendChangeDto> SendChangeItems { get; } = [];
    public ObservableCollection<string> JobLogLines { get; } = [];
    public ObservableCollection<ResidentCardDisplayItem> SelectedResidentCards { get; } = [];
    public ObservableCollection<ResidentTransactionDisplayItem> SelectedResidentTransactions { get; } = [];

    public bool IsDirectoryPane => string.Equals(_activePane, "directory", StringComparison.Ordinal);
    public bool IsTransactionsPane => string.Equals(_activePane, "transactions", StringComparison.Ordinal);
    public bool IsGateControlPane => string.Equals(_activePane, "gatecontrol", StringComparison.Ordinal);
    public bool IsInsightsPane => string.Equals(_activePane, "insights", StringComparison.Ordinal);
    public bool IsHistoryPane => string.Equals(_activePane, "history", StringComparison.Ordinal);
    public bool IsSchedulesPane => string.Equals(_activePane, "schedules", StringComparison.Ordinal);
    public bool IsBoardSettingsPane => string.Equals(_activePane, "boardsettings", StringComparison.Ordinal);
    public bool IsSystemSettingsPane => string.Equals(_activePane, "systemsettings", StringComparison.Ordinal);
    public bool IsSettingsPane => string.Equals(_activePane, "settings", StringComparison.Ordinal);

    public bool CanSwitchPortalMode => _shellVm.CanSwitchPortalMode;

    public string ActiveSectionTitle => _activePane switch
    {
        "transactions" => "Transactions",
        "gatecontrol" => "Gate Control",
        "insights" => "Insights & Analytics",
        "history" => "History & Archives",
        "schedules" => "Schedules",
        "boardsettings" => "Board Settings",
        "systemsettings" => "System Settings",
        "settings" => "Account & Settings",
        _ => "Directory",
    };

    public string ResidentsTabText =>
        string.Format(CultureInfo.CurrentCulture, "Residents ({0})", _residentCount);

    public string VendorsTabText =>
        string.Format(CultureInfo.CurrentCulture, "Vendors ({0})", _vendorCount);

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
                _vm.SearchQuery = safe;
                SyncResidentsCollectionPreservingSelection();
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
                SyncFilteredTransactions();
            }
        }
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
        private set => SetField(ref _isSendPreviewBusy, value);
    }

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

    public bool HasSendPreview
    {
        get => _hasSendPreview;
        private set => SetField(ref _hasSendPreview, value);
    }

    public bool HasConfiguredCameras
    {
        get => _hasConfiguredCameras;
        private set => SetField(ref _hasConfiguredCameras, value);
    }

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

            var gate = _shellVm.ActiveGate;
            if (gate is not null)
            {
                GateSubtitle = $"{XamlHelpers.FormatGateDisplayName(gate.SiteName, gate.PhoneNumber)} · {gate.PhoneNumber} ({gate.Role})";
                await _vm.LoadAsync(gate.PhoneNumber);
                _vm.StartLiveUpdates();
            }

            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnNavigatedTo");
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _vm.StopLiveUpdates();
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _shellVm.PropertyChanged -= OnShellVmPropertyChanged;
        _vm.Dispose();
        base.OnNavigatedFrom(e);
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        SyncFromVm();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        UiDispatcherHelper.EnqueueOnUi(DispatcherQueue, SyncFromVm, "StaffShellPage.SyncFromVm");

    private void OnShellVmPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            if (IsLoaded)
            {
                OnPropertyChanged(nameof(CanSwitchPortalMode));
            }
        }, "StaffShellPage.OnShellVmPropertyChanged");

    private void SyncFromVm()
    {
        if (!IsLoaded)
        {
            return;
        }

        IsBusy = _vm.IsLoading || _vm.IsRefreshing || _vm.IsEditBusy;
        IsLoadingOlderTransactions = _vm.IsLoadingOlderTransactions;
        IsRelaysBusy = _vm.IsRelaysBusy;
        IsSendPreviewBusy = _vm.IsSendPreviewBusy;
        HasWorkingCopyEdits = _vm.HasWorkingCopyEdits;
        HasOlderTransactions = _vm.TxNextBefore.HasValue;
        HasConfiguredCameras = _vm.Snapshot(_vm.ConfiguredCameras).Count > 0;
        ErrorText = _vm.ErrorMessage ?? string.Empty;
        BannerText = _vm.BannerMessage ?? string.Empty;

        if (_residentCount != _vm.ResidentCount)
        {
            _residentCount = _vm.ResidentCount;
            OnPropertyChanged(nameof(ResidentsTabText));
        }

        if (_vendorCount != _vm.VendorCount)
        {
            _vendorCount = _vm.VendorCount;
            OnPropertyChanged(nameof(VendorsTabText));
        }

        if (_showEmptySlots != _vm.ShowEmptySlots)
        {
            _showEmptySlots = _vm.ShowEmptySlots;
            OnPropertyChanged(nameof(ShowEmptySlots));
        }

        SyncResidentsCollectionPreservingSelection();
        UiDispatcherHelper.SyncCollection(ConflictItems, _vm.Snapshot(_vm.Conflicts));
        SyncFilteredTransactions();
        UiDispatcherHelper.SyncCollection(VisibleRelayItems, _vm.Snapshot(_vm.VisibleRelays));

        var timerItems = _vm.Snapshot(_vm.RelayTimers)
            .Select(timer => new RelayTimerDisplayItem(
                timer,
                _vm.GetRelayDisplayName(timer.Relay),
                $"Auto-release: {XamlHelpers.FormatLocalDateTimeOrFallback(timer.ReleaseAt, timer.ReleaseAt)}"))
            .ToList();
        UiDispatcherHelper.SyncCollection(RelayTimerItems, timerItems);

        RelaysStatusText = string.IsNullOrWhiteSpace(_vm.RelaysCheckedAt)
            ? "Query the controller to view live relay state."
            : $"Last checked: {TimestampFormatter.FormatLocalDateTime(_vm.RelaysCheckedAt)}";

        var preview = _vm.SendPreview;
        HasSendPreview = preview is not null;
        if (preview is not null)
        {
            SendPreviewSummary = string.Format(
                CultureInfo.CurrentCulture,
                "{0} pending change(s) ready to send",
                preview.Changes.Count);
            UiDispatcherHelper.SyncCollection(SendChangeItems, preview.Changes);
        }
        else
        {
            SendChangeItems.Clear();
        }

        var job = _vm.CurrentJob;
        JobStateBadge = job is null
            ? "idle"
            : string.IsNullOrWhiteSpace(job.What)
                ? job.State
                : $"{job.State} · {job.What}";
        JobErrorText = job?.Error ?? string.Empty;
        UiDispatcherHelper.SyncCollection(JobLogLines, job?.Log ?? []);

        RefreshSelectedResidentDetails(preserveDraftNote: true);

        OnPropertyChanged(nameof(CanSwitchPortalMode));
        UpdateTrayQuickBuzzItems();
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
            UiDispatcherHelper.SyncCollection(ResidentItems, _vm.Snapshot(_vm.FilteredResidents));
            if (!string.IsNullOrWhiteSpace(_selectedResidentCode))
            {
                var matching = ResidentItems.FirstOrDefault(r =>
                    string.Equals(r.DirectoryCode, _selectedResidentCode, StringComparison.OrdinalIgnoreCase));
                DirectoryListView.SelectedItem = matching;
            }
        }
        finally
        {
            _isSyncingSelection = false;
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
        var filtered = query.Length == 0
            ? visible.ToList()
            : visible
                .Where(row =>
                    row.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.EventType.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.DirectoryCode.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.Access.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.Relay.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.Date.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.Time.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();

        UiDispatcherHelper.SyncCollection(TransactionItems, filtered);
    }

    private void UpdateTrayQuickBuzzItems()
    {
        var openable = _vm.GetOpenableRelays();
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

    private void OnDirectoryTypeSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is SelectorBarItem { Tag: string tag }
            && !string.Equals(_directoryTypeFilter, tag, StringComparison.OrdinalIgnoreCase))
        {
            _directoryTypeFilter = tag;
            _vm.SelectedDirectoryFilter = tag;
            OnPropertyChanged(nameof(AddDirectoryEntryLabel));
            SyncResidentsCollectionPreservingSelection();
        }
    }

    private void OnResidentSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingSelection)
        {
            return;
        }

        var selected = DirectoryListView.SelectedItem as ResidentRowDto;
        SetSelectedResidentCore(selected, preserveDraftNote: false);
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

        await UiErrorGuard.RunAsync(async () =>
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

            if (IsGateControlPane && VisibleRelayItems.Count == 0 && !_vm.IsRelaysBusy)
            {
                await _vm.RefreshRelaysAsync();
                SyncFromVm();
            }
            else if (IsInsightsPane)
            {
                await InsightsPaneControl.EnsureLoadedAsync(phone);
            }
            else if (IsHistoryPane)
            {
                await HistoryPaneControl.EnsureLoadedAsync(phone);
            }
            else if (IsSchedulesPane)
            {
                await SchedulesPaneControl.EnsureLoadedAsync(phone);
            }
            else if (IsBoardSettingsPane)
            {
                await BoardSettingsPaneControl.EnsureLoadedAsync(phone);
            }
            else if (IsSystemSettingsPane)
            {
                await SystemSettingsPaneControl.EnsureLoadedAsync(phone);
            }
        }, msg => ErrorText = msg, "StaffShellPage.OnNavigationSelectionChanged");
    }

    private async void OnGateDataDeleted(object? sender, EventArgs e)
    {
        await UiErrorGuard.RunAsync(() => _shellVm.CloseGateAsync(), msg => ErrorText = msg, "StaffShellPage.OnGateDataDeleted");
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
                MinWidth = 240,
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

            var statusText = new TextBlock
            {
                Text = "Loading live snapshot...",
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 6),
            };
            if (Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var captionStyleObj)
                && captionStyleObj is Style captionStyle)
            {
                statusText.Style = captionStyle;
            }

            var headerRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 12,
            };
            headerRow.Children.Add(channelCombo);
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

            using var cts = new CancellationTokenSource();
            var timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(1500);
            timer.IsRepeating = true;

            var isFetching = false;
            var gatePhone = _vm.GatePhone;

            int GetSelectedChannel() =>
                (channelCombo.SelectedItem as ComboBoxItem)?.Tag is int ch ? ch : channels[0].Channel;

            async Task FetchSnapshotAsync()
            {
                if (isFetching || cts.IsCancellationRequested)
                {
                    return;
                }

                isFetching = true;
                try
                {
                    var ch = GetSelectedChannel();
                    var relativePath = $"api/gates/{Uri.EscapeDataString(gatePhone)}/cameras/{ch}/snapshot";
                    var bytes = await _api.DownloadBytesAsync(relativePath, cts.Token);
                    if (cts.IsCancellationRequested || bytes.Length == 0)
                    {
                        return;
                    }

                    using var stream = new InMemoryRandomAccessStream();
                    await stream.WriteAsync(bytes.AsBuffer());
                    stream.Seek(0);

                    var bitmap = new BitmapImage();
                    await bitmap.SetSourceAsync(stream);
                    image.Source = bitmap;
                    statusText.Text = $"Updated {DateTime.Now.ToString("T", CultureInfo.CurrentCulture)}";
                }
                catch (OperationCanceledException)
                {
                    // Dialog closing.
                }
                catch (Exception ex)
                {
                    if (!cts.IsCancellationRequested)
                    {
                        statusText.Text = $"Snapshot error: {ex.Message}";
                    }
                }
                finally
                {
                    isFetching = false;
                }
            }

            timer.Tick += async (_, _) =>
            {
                await UiErrorGuard.RunAsync(FetchSnapshotAsync, context: "StaffShellPage.LiveCameraTick");
            };
            channelCombo.SelectionChanged += async (_, _) =>
            {
                await UiErrorGuard.RunAsync(FetchSnapshotAsync, context: "StaffShellPage.LiveCameraChannelChanged");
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

                        dialog.Opened += async (_, _) =>
                        {
                            await UiErrorGuard.RunAsync(async () =>
                            {
                                await FetchSnapshotAsync();
                                if (!cts.IsCancellationRequested)
                                {
                                    timer.Start();
                                }
                            }, context: "StaffShellPage.LiveCameraOpened");
                        };

                        dialog.Closed += (_, _) =>
                        {
                            timer.Stop();
                            try
                            {
                                cts.Cancel();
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
                timer.Stop();
                try
                {
                    cts.Cancel();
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

        var entryCodeBox = new TextBox
        {
            Header = "Entry Code (4 digits)",
            Text = existing?.EntryCode ?? string.Empty,
            PlaceholderText = "Optional 4-digit code",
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
        generateCodeButton.Click += (_, _) =>
        {
            try
            {
                entryCodeBox.Text = _vm.GenerateSafeEntryCode();
                validationText.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                UiErrorGuard.Report(ex, "StaffShellPage.GenerateSafeEntryCode");
                validationText.Text = ex.Message;
                validationText.Visibility = Visibility.Visible;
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

                    if (!string.IsNullOrWhiteSpace(entryCode) && EntryCodeHelper.IsWeakEntryCode(entryCode))
                    {
                        validationText.Text = "Entry code is too weak or invalid. Enter a 4-digit code or click Generate Safe Code.";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    var selectedType = typeCombo.SelectedItem as string ?? "Resident";
                    var cards = cardsBox.Text
                        .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .ToList();

                    builtRequest = new ResidentEditRequest
                    {
                        DirectoryCode = dirCode,
                        Name = name,
                        Type = selectedType,
                        Vendor = string.Equals(selectedType, "Vendor", StringComparison.OrdinalIgnoreCase),
                        Hidden = hiddenCheckBox.IsChecked == true,
                        AreaCode = areaCodeBox.Text.Trim(),
                        Phone = phoneBox.Text.Trim(),
                        EntryCode = entryCode,
                        Cards = cards,
                        Email = string.IsNullOrWhiteSpace(emailBox.Text) ? null : emailBox.Text.Trim(),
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
                    Title = "Delete Resident",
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

    private async void OnLoadOlderTransactionsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.LoadOlderTransactionsAsync();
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
        if (sender is Button { Tag: RelayDisplayItem { CanControl: true } relay })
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
        await _vm.SetRelayAsync(relay, active: true, holdMinutes: null);
        await Task.Delay(TimeSpan.FromSeconds(2));
        await _vm.SetRelayAsync(relay, active: false, holdMinutes: null);
    }

    private async void OnHold15RelayClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RelayDisplayItem { CanControl: true } relay })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                await _vm.SetRelayAsync(relay.Relay, active: true, holdMinutes: 15);
                SyncFromVm();
            }, msg => ErrorText = msg, "StaffShellPage.OnHold15RelayClick");
        }
    }

    private async void OnHoldOpenRelayClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RelayDisplayItem { CanControl: true } relay })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                await _vm.SetRelayAsync(relay.Relay, active: true, holdMinutes: null);
                SyncFromVm();
            }, msg => ErrorText = msg, "StaffShellPage.OnHoldOpenRelayClick");
        }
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
            var count = _vm.SendPreview?.Changes.Count ?? 0;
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
                            Text = string.Format(
                                CultureInfo.CurrentCulture,
                                "Write {0} pending change(s) to the DoorKing controller now?",
                                count),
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
                        Title = "Reset Working Copy",
                        Content = new TextBlock
                        {
                            Text = "Discard all unsent working-copy changes and revert to the last gate pull?",
                            TextWrapping = TextWrapping.Wrap,
                        },
                        PrimaryButtonText = "Discard Changes",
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
