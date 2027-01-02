using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Doorking.WinUI.Views;

public sealed partial class BoardSettingsControl : UserControl, INotifyPropertyChanged
{
    private static readonly string[] AllSectionTags =
    [
        "facility",
        "holidays",
        "security",
        "holdopen",
        "display",
        "apb",
        "system",
        "relays",
        "elevator",
        "relayelevator",
    ];

    private static readonly string[] DayLabels = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
    private static readonly string[] MonthLabels = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    private static readonly (string Key, string Label, bool IsTimestamp, bool IsSecret)[] SystemReadOnlySpecs =
    [
        ("dialType", "Dial Type", false, false),
        ("multipleSystems", "Multiple Systems", false, false),
        ("systemMemory", "System Memory", false, false),
        ("memoryChips", "Memory Chips", false, false),
        ("downloadStamp1", "Last Download Stamp 1", true, false),
        ("downloadStamp2", "Last Download Stamp 2", true, false),
        ("masterCode", "Master Code", false, true),
    ];

    private readonly BoardSettingsViewModel _vm;
    private readonly HashSet<string> _builtSections = new(StringComparer.Ordinal);
    private readonly HashSet<string> _dirtySections = new(StringComparer.Ordinal);

    private int _syncQueued;
    private int _pendingDataDirty;

    private string _loadedPhone = string.Empty;
    private string _activeSection = "facility";
    private bool _isSelectorBarVisible = true;
    private bool _isFacilitySectionLoaded;
    private bool _isHolidaysSectionLoaded;
    private bool _isSecuritySectionLoaded;
    private bool _isHoldOpenSectionLoaded;
    private bool _isDisplaySectionLoaded;
    private bool _isApbSectionLoaded;
    private bool _isSystemSectionLoaded;
    private bool _isRelaysSectionLoaded;
    private bool _isElevatorSectionLoaded;
    private bool _isRelayElevatorSectionLoaded;
    private bool _isSyncingUi;
    private bool _displayModeInitialized;
    private bool _isEightLineDisplay;
    private int _selectedHolidayYear = DateTime.Now.Year;
    private int _selectedSecurityLevel = 2;

    private bool _isBusy;
    private int _pendingDraftCount;
    private string _syncTimestampsText = string.Empty;
    private string _errorText = string.Empty;
    private string _bannerText = string.Empty;

    private readonly NumberBox[] _facilityCodeBoxes = new NumberBox[10];
    private readonly Border[] _facilityCodeModifiedBadges = new Border[10];

    private readonly HolidayRowWidgets[] _holidayRows = new HolidayRowWidgets[32];
    private int _holidayPresetYear = -1;
    private IReadOnlyList<UsHolidayOption> _holidayPresetHolidays = [];
    private HolidayPresetChoiceItem[] _holidayPresetChoices = [];

    private readonly List<SecurityTzWidgets> _securityTzWidgets = [];
    private string _securityRelaysSignature = string.Empty;

    private readonly List<HoldOpenRowWidgets> _holdOpenRows = [];
    private string _holdOpenRelaysSignature = string.Empty;

    private readonly TextBox[] _eightLineTextBoxes = new TextBox[8];
    private readonly TextBlock[] _eightLineCountTexts = new TextBlock[8];
    private readonly Border[] _eightLineModifiedBadges = new Border[8];

    private readonly NumberBox[] _apbResyncSlotBoxes = new NumberBox[BoardFieldCodec.ResyncSlotCount];
    private readonly ToggleButton[] _apbScheduleDayButtons = new ToggleButton[BoardFieldCodec.DayCount];
    private readonly List<(int Relay, CheckBox Box)> _apbRelaysInBoxes = [];
    private readonly List<(int Relay, CheckBox Box)> _apbRelaysOutBoxes = [];
    private string _apbRelaysSignature = string.Empty;

    private readonly TextBlock[] _systemReadOnlyValueBlocks = new TextBlock[SystemReadOnlySpecs.Length];

    private readonly List<RelayCardWidgets> _relayCards = [];
    private readonly Dictionary<int, TextBox> _relayNameBoxes = [];
    private readonly Dictionary<string, ComboBox> _relayToneCombos = new(StringComparer.Ordinal);
    private string _relaySettingsSignature = string.Empty;

    private readonly List<ElevatorRefRowWidgets> _elevatorRefRows = [];
    private string _elevatorRefSignature = string.Empty;

    private readonly List<RelayElevatorRowWidgets> _relayElevatorRows = [];
    private string _relayElevatorSignature = string.Empty;

    public BoardSettingsControl()
    {
        _vm = App.CurrentApp.Services.GetRequiredService<BoardSettingsViewModel>();
        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public event PropertyChangedEventHandler? PropertyChanged;


    public event EventHandler? WorkingCopyChanged;

    public bool IsSelectorBarVisible
    {
        get => _isSelectorBarVisible;
        private set
        {
            if (SetField(ref _isSelectorBarVisible, value))
            {
                OnPropertyChanged(nameof(ShowSeries30SelectorBar));
            }
        }
    }

    public bool IsFacilitySection => string.Equals(_activeSection, "facility", StringComparison.Ordinal);
    public bool IsHolidaysSection => string.Equals(_activeSection, "holidays", StringComparison.Ordinal);
    public bool IsSecuritySection => string.Equals(_activeSection, "security", StringComparison.Ordinal);
    public bool IsHoldOpenSection => string.Equals(_activeSection, "holdopen", StringComparison.Ordinal);
    public bool IsDisplaySection => string.Equals(_activeSection, "display", StringComparison.Ordinal);
    public bool IsApbSection => string.Equals(_activeSection, "apb", StringComparison.Ordinal);
    public bool IsSystemSection => string.Equals(_activeSection, "system", StringComparison.Ordinal);
    public bool IsRelaysSection => string.Equals(_activeSection, "relays", StringComparison.Ordinal);
    public bool IsElevatorSection => string.Equals(_activeSection, "elevator", StringComparison.Ordinal);
    public bool IsRelayElevatorSection => string.Equals(_activeSection, "relayelevator", StringComparison.Ordinal);

    public bool IsFacilitySectionLoaded
    {
        get => _isFacilitySectionLoaded;
        private set => SetField(ref _isFacilitySectionLoaded, value);
    }

    public bool IsHolidaysSectionLoaded
    {
        get => _isHolidaysSectionLoaded;
        private set => SetField(ref _isHolidaysSectionLoaded, value);
    }

    public bool IsSecuritySectionLoaded
    {
        get => _isSecuritySectionLoaded;
        private set => SetField(ref _isSecuritySectionLoaded, value);
    }

    public bool IsHoldOpenSectionLoaded
    {
        get => _isHoldOpenSectionLoaded;
        private set => SetField(ref _isHoldOpenSectionLoaded, value);
    }

    public bool IsDisplaySectionLoaded
    {
        get => _isDisplaySectionLoaded;
        private set => SetField(ref _isDisplaySectionLoaded, value);
    }

    public bool IsApbSectionLoaded
    {
        get => _isApbSectionLoaded;
        private set => SetField(ref _isApbSectionLoaded, value);
    }

    public bool IsSystemSectionLoaded
    {
        get => _isSystemSectionLoaded;
        private set => SetField(ref _isSystemSectionLoaded, value);
    }

    public bool IsRelaysSectionLoaded
    {
        get => _isRelaysSectionLoaded;
        private set => SetField(ref _isRelaysSectionLoaded, value);
    }

    public bool IsElevatorSectionLoaded
    {
        get => _isElevatorSectionLoaded;
        private set => SetField(ref _isElevatorSectionLoaded, value);
    }

    public bool IsRelayElevatorSectionLoaded
    {
        get => _isRelayElevatorSectionLoaded;
        private set => SetField(ref _isRelayElevatorSectionLoaded, value);
    }

    public bool HasFields => _vm.AllFields.Count > 0;
    public bool IsEmptyState => !IsBusy && _vm.AllFields.Count == 0;
    public bool ReloadRequired => _vm.ReloadRequired;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanSaveDrafts));
                OnPropertyChanged(nameof(CanDiscardDrafts));
                OnPropertyChanged(nameof(IsEmptyState));
            }
        }
    }

    public int PendingDraftCount
    {
        get => _pendingDraftCount;
        private set
        {
            if (SetField(ref _pendingDraftCount, value))
            {
                OnPropertyChanged(nameof(HasPendingDrafts));
                OnPropertyChanged(nameof(CanSaveDrafts));
                OnPropertyChanged(nameof(CanDiscardDrafts));
                OnPropertyChanged(nameof(PendingDraftsBadgeText));
            }
        }
    }

    public bool IsSeries1812SchemaMode => HasFields && _vm.IsSeries1812 && _vm.HasSchemaFields;
    public bool ShowSeries30Sections => HasFields && !IsSeries1812SchemaMode;
    public bool ShowSeries30SelectorBar => IsSelectorBarVisible && !IsSeries1812SchemaMode;
    public bool HasPendingDrafts => PendingDraftCount > 0;
    public bool CanSaveDrafts => PendingDraftCount > 0 && !IsBusy && !_vm.HasRelayEntryCodeRangeErrors;
    public bool CanDiscardDrafts => PendingDraftCount > 0 && !IsBusy;

    public string PendingDraftsBadgeText =>
        string.Format(CultureInfo.CurrentCulture, "{0} unsaved change(s)", PendingDraftCount);

    public string SyncTimestampsText
    {
        get => _syncTimestampsText;
        private set => SetField(ref _syncTimestampsText, value ?? string.Empty);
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

    public string DroppedEditsNotice => _vm.DroppedEditsNotice ?? string.Empty;

    public bool HasDroppedEditsNotice => !string.IsNullOrWhiteSpace(_vm.DroppedEditsNotice);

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

    public async Task EnsureLoadedAsync(string gatePhone, bool forceReload = false)
    {
        if (string.IsNullOrWhiteSpace(gatePhone))
        {
            return;
        }

        if (!forceReload && string.Equals(_loadedPhone, gatePhone, StringComparison.Ordinal))
        {
            return;
        }

        _loadedPhone = gatePhone;
        _displayModeInitialized = false;
        if (forceReload)
        {
            _vm.GatePhone = gatePhone;
            await _vm.RefreshAsync();
        }
        else
        {
            await _vm.LoadAsync(gatePhone);
        }

        MarkAllSectionsDirty();
        SyncHeaderFromVm();
        NotifyModeChanged();
        SyncCurrentView();
    }

    public void ApplyGateCapabilities(
        GateCapabilities capabilities,
        BoardInfoDto? boardInfo = null,
        IReadOnlyList<int>? openableRelays = null,
        string? gatePhone = null)
    {
        _vm.ApplyGateCapabilities(capabilities, boardInfo, openableRelays, gatePhone);
        NotifyModeChanged();
        if (IsLoaded && _vm.AllFields.Count > 0)
        {
            SyncCurrentView();
        }
    }

    private void NotifyModeChanged()
    {
        OnPropertyChanged(nameof(IsSeries1812SchemaMode));
        OnPropertyChanged(nameof(ShowSeries30Sections));
        OnPropertyChanged(nameof(ShowSeries30SelectorBar));
        OnPropertyChanged(nameof(CanSaveDrafts));
    }

    private void SyncCurrentView()
    {
        if (IsSeries1812SchemaMode)
        {
            SyncSchemaGroups();
            return;
        }

        SyncActiveSection();
    }

    private string _schemaGroupsSignature = string.Empty;
    private bool _isSyncingSchemaGroups;

    // Set only when this control is embedded for one schema group (Live Relays shows "Relays"); null on the main Board Settings pane, which needs the group bar.
    private string? _lockedSchemaGroup;

    private void SyncSchemaGroups()
    {
        if (SchemaGroupSelectorBar is null || SchemaGroupContentPanel is null)
        {
            return;
        }

        if (_lockedSchemaGroup is { } lockedGroup)
        {
            _vm.SelectedGroup = lockedGroup;
        }

        SchemaGroupSelectorBar.Visibility = _lockedSchemaGroup is null ? Visibility.Visible : Visibility.Collapsed;
        var groups = _vm.Snapshot(_vm.Groups);
        var sig = string.Join('\x1f', groups);
        if (!string.Equals(_schemaGroupsSignature, sig, StringComparison.Ordinal))
        {
            _isSyncingSchemaGroups = true;
            try
            {
                SchemaGroupSelectorBar.Items.Clear();
                SelectorBarItem? toSelect = null;
                foreach (var group in groups)
                {
                    var item = new SelectorBarItem { Text = group, Tag = group };
                    SchemaGroupSelectorBar.Items.Add(item);
                    if (string.Equals(group, _vm.SelectedGroup, StringComparison.Ordinal))
                    {
                        toSelect = item;
                    }
                }

                SchemaGroupSelectorBar.SelectedItem = toSelect ?? (SchemaGroupSelectorBar.Items.Count > 0 ? SchemaGroupSelectorBar.Items[0] : null);
                _schemaGroupsSignature = sig;
            }
            finally
            {
                _isSyncingSchemaGroups = false;
            }
        }

        var activeGroup = _lockedSchemaGroup ?? (SchemaGroupSelectorBar.SelectedItem as SelectorBarItem)?.Tag as string ?? _vm.SelectedGroup;
        var rows = _vm.Snapshot(_vm.AllFields)
            .Where(f => (string.IsNullOrWhiteSpace(activeGroup) || string.Equals(f.Group, activeGroup, StringComparison.Ordinal))
                && _vm.IsSettingVisible(f))
            .ToList();

        DormantNoteHelper.BindNotes(SchemaGroupDormantInfoBar, _vm.DormantNotesForGroup(activeGroup));

        SchemaSettingsPanelBuilder.PopulateGroupPanel(
            SchemaGroupContentPanel,
            rows,
            _vm.GetEffectiveValue,
            UpdateDraft,
            _vm.BoardInfo,
            _vm.WritesEnabled,
            _vm.MaxRelays);
    }

    private void OnSchemaGroupSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_isSyncingSchemaGroups)
        {
            return;
        }

        if (sender.SelectedItem is SelectorBarItem { Tag: string group })
        {
            _vm.SelectedGroup = group;
            SyncSchemaGroups();
        }
    }

    // `schemaGroup` pins an embedded 1812 control to one schema group and hides its group bar; leave it null for the full Board Settings pane.
    public void SetExternalSection(string sectionTag, bool hideSelectorBar = true, bool disableInnerScroll = false, string? schemaGroup = null)
    {
        if (string.IsNullOrWhiteSpace(sectionTag))
        {
            return;
        }

        IsSelectorBarVisible = !hideSelectorBar;
        var scrollVisibility = disableInnerScroll
            ? ScrollBarVisibility.Disabled
            : ScrollBarVisibility.Auto;
        var scrollMode = disableInnerScroll
            ? ScrollMode.Disabled
            : ScrollMode.Enabled;
        SectionScrollViewer.VerticalScrollBarVisibility = scrollVisibility;
        SectionScrollViewer.VerticalScrollMode = scrollMode;
        if (SchemaContentScrollViewer is not null)
        {
            SchemaContentScrollViewer.VerticalScrollBarVisibility = scrollVisibility;
            SchemaContentScrollViewer.VerticalScrollMode = scrollMode;
        }

        _lockedSchemaGroup = schemaGroup;
        _schemaGroupsSignature = string.Empty;
        ApplyActiveSection(sectionTag);
        if (IsLoaded && IsSeries1812SchemaMode)
        {
            SyncCurrentView();
        }
    }

    private void ApplyActiveSection(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return;
        }

        var normalized = tag.Trim().ToLowerInvariant();
        if (!string.Equals(_activeSection, normalized, StringComparison.Ordinal))
        {
            _activeSection = normalized;
            OnPropertyChanged(nameof(IsFacilitySection));
            OnPropertyChanged(nameof(IsHolidaysSection));
            OnPropertyChanged(nameof(IsSecuritySection));
            OnPropertyChanged(nameof(IsHoldOpenSection));
            OnPropertyChanged(nameof(IsDisplaySection));
            OnPropertyChanged(nameof(IsApbSection));
            OnPropertyChanged(nameof(IsSystemSection));
            OnPropertyChanged(nameof(IsRelaysSection));
            OnPropertyChanged(nameof(IsElevatorSection));
            OnPropertyChanged(nameof(IsRelayElevatorSection));
        }

        EnsureSectionLoaded(_activeSection);

        if (IsLoaded && _vm.AllFields.Count > 0)
        {
            EnsureAndSyncSection(_activeSection);
        }
    }

    private bool EnsureSectionLoaded(string section)
    {
        if (string.IsNullOrWhiteSpace(section))
        {
            return false;
        }

        var normalized = section.Trim().ToLowerInvariant();
        if (DispatcherQueue is { HasThreadAccess: false } dispatcher)
        {
            UiDispatcherHelper.EnqueueOnUi(dispatcher, () =>
            {
                EnsureSectionLoaded(normalized);
                SyncActiveSection();
            }, "BoardSettingsControl.EnsureSectionLoaded");
            return false;
        }

        var newlyLoaded = false;
        switch (normalized)
        {
            case "facility":
                if (!_isFacilitySectionLoaded)
                {
                    IsFacilitySectionLoaded = true;
                    newlyLoaded = true;
                }

                break;
            case "holidays":
                if (!_isHolidaysSectionLoaded)
                {
                    IsHolidaysSectionLoaded = true;
                    newlyLoaded = true;
                }

                break;
            case "security":
                if (!_isSecuritySectionLoaded)
                {
                    IsSecuritySectionLoaded = true;
                    newlyLoaded = true;
                }

                break;
            case "holdopen":
                if (!_isHoldOpenSectionLoaded)
                {
                    IsHoldOpenSectionLoaded = true;
                    newlyLoaded = true;
                }

                break;
            case "display":
                if (!_isDisplaySectionLoaded)
                {
                    IsDisplaySectionLoaded = true;
                    newlyLoaded = true;
                }

                break;
            case "apb":
                if (!_isApbSectionLoaded)
                {
                    IsApbSectionLoaded = true;
                    newlyLoaded = true;
                }

                break;
            case "system":
                if (!_isSystemSectionLoaded)
                {
                    IsSystemSectionLoaded = true;
                    newlyLoaded = true;
                }

                break;
            case "relays":
                if (!_isRelaysSectionLoaded)
                {
                    IsRelaysSectionLoaded = true;
                    newlyLoaded = true;
                }

                break;
            case "elevator":
                if (!_isElevatorSectionLoaded)
                {
                    IsElevatorSectionLoaded = true;
                    newlyLoaded = true;
                }

                break;
            case "relayelevator":
                if (!_isRelayElevatorSectionLoaded)
                {
                    IsRelayElevatorSectionLoaded = true;
                    newlyLoaded = true;
                }

                break;
            default:
                return false;
        }

        if ((newlyLoaded || !IsSectionRealized(normalized)) && DispatcherQueue is { HasThreadAccess: true })
        {
            Bindings.Update();
        }

        return IsSectionRealized(normalized);
    }

    private bool IsSectionRealized(string section) => section switch
    {
        "facility" => FacilitySectionPanel is not null,
        "holidays" => HolidaysSectionPanel is not null,
        "security" => SecuritySectionPanel is not null,
        "holdopen" => HoldOpenSectionPanel is not null,
        "display" => DisplaySectionPanel is not null,
        "apb" => ApbSectionPanel is not null,
        "system" => SystemSectionPanel is not null,
        "relays" => RelaysSectionPanel is not null,
        "elevator" => ElevatorSectionPanel is not null,
        "relayelevator" => RelayElevatorSectionPanel is not null,
        _ => false,
    };

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _vm.AttachResourceEvents();
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.WorkingCopyChanged += OnVmWorkingCopyChanged;
        EnsureSectionLoaded(_activeSection);
        SyncHeaderFromVm();
        if (_vm.AllFields.Count > 0)
        {
            MarkAllSectionsDirty();
            NotifyModeChanged();
            SyncCurrentView();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _vm.DetachResourceEvents();
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.WorkingCopyChanged -= OnVmWorkingCopyChanged;
        Interlocked.Exchange(ref _syncQueued, 0);
        Interlocked.Exchange(ref _pendingDataDirty, 0);
    }


    private void OnVmWorkingCopyChanged(object? sender, EventArgs e) =>
        UiDispatcherHelper.RunOnUi(
            DispatcherQueue,
            () => WorkingCopyChanged?.Invoke(this, EventArgs.Empty),
            "BoardSettingsControl.OnVmWorkingCopyChanged");

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BoardSettingsViewModel.Prefs)
            or nameof(BoardSettingsViewModel.PulledAt)
            or nameof(BoardSettingsViewModel.SavedAt)
            or nameof(BoardSettingsViewModel.SettingsRevision)
            or nameof(BoardSettingsViewModel.IsEightLineDisplayPreferred)
            or nameof(BoardSettingsViewModel.Capabilities)
            or nameof(BoardSettingsViewModel.OpenableRelays)
            or nameof(BoardSettingsViewModel.DraftProjectionVersion))
        {
            Interlocked.Exchange(ref _pendingDataDirty, 1);
        }

        if (Interlocked.Exchange(ref _syncQueued, 1) == 0)
        {
            UiDispatcherHelper.EnqueueOnUi(DispatcherQueue, DrainVmSync, "BoardSettingsControl.DrainVmSync");
        }
    }

    private void DrainVmSync()
    {
        Interlocked.Exchange(ref _syncQueued, 0);
        var dataChanged = Interlocked.Exchange(ref _pendingDataDirty, 0) != 0;
        if (!IsLoaded)
        {
            if (dataChanged)
            {
                MarkAllSectionsDirty();
            }

            return;
        }

        SyncHeaderFromVm();
        if (dataChanged)
        {
            MarkAllSectionsDirty();
            NotifyModeChanged();
            if (_vm.AllFields.Count > 0)
            {
                SyncCurrentView();
            }
        }
        else if (_vm.AllFields.Count > 0)
        {
            RefreshActiveSectionDormantInfoBar();
        }
    }

    private void RefreshActiveSectionDormantInfoBar()
    {
        if (!IsLoaded)
        {
            return;
        }

        if (IsSeries1812SchemaMode)
        {
            var activeGroup = _lockedSchemaGroup
                ?? (SchemaGroupSelectorBar?.SelectedItem as SelectorBarItem)?.Tag as string
                ?? _vm.SelectedGroup;
            DormantNoteHelper.BindNotes(SchemaGroupDormantInfoBar, _vm.DormantNotesForGroup(activeGroup));
            return;
        }

        switch (_activeSection)
        {
            case "facility":
                DormantNoteHelper.BindNotes(FacilityDormantInfoBar, _vm.DormantNotesForGroup("facility"));
                break;
            case "holidays":
                DormantNoteHelper.BindNotes(HolidaysDormantInfoBar, _vm.DormantNotesForGroup("holidays"));
                break;
            case "security":
                DormantNoteHelper.BindNotes(SecurityDormantInfoBar, _vm.DormantNotesForGroup("security"));
                break;
            case "holdopen":
                DormantNoteHelper.BindNotes(HoldOpenDormantInfoBar, _vm.DormantNotesForGroup("holdopen"));
                break;
            case "display":
                DormantNoteHelper.BindMessage(
                    DisplayDormantInfoBar,
                    "Stored display text on other tab",
                    _vm.GetUnselectedDisplayTabNotice(_isEightLineDisplay));
                break;
            case "apb":
                DormantNoteHelper.BindNotes(ApbDormantInfoBar, _vm.DormantNotesForGroup("apb"));
                break;
            case "relays":
                DormantNoteHelper.BindNotes(RelaysDormantInfoBar, _vm.DormantNotesForGroup("relays"));
                break;
            case "elevator":
                DormantNoteHelper.BindNotes(ElevatorDormantInfoBar, _vm.DormantNotesForGroup("elevator"));
                break;
            case "relayelevator":
                DormantNoteHelper.BindNotes(RelayElevatorDormantInfoBar, _vm.DormantNotesForGroup("relayelevator"));
                break;
            case "system":
                DormantNoteHelper.BindNotes(SystemDormantInfoBar, _vm.DormantNotesForGroup("system"));
                break;
        }
    }

    private void MarkAllSectionsDirty()
    {
        foreach (var tag in AllSectionTags)
        {
            _dirtySections.Add(tag);
        }
    }

    private void SyncHeaderFromVm()
    {
        if (!IsLoaded)
        {
            return;
        }

        IsBusy = _vm.IsLoading || _vm.IsSaving;
        PendingDraftCount = _vm.PendingDraftCount;
        OnPropertyChanged(nameof(ReloadRequired));
        ErrorText = _vm.ErrorMessage ?? string.Empty;
        NotifyDroppedEditsNotice();
        BannerText = _vm.BannerMessage ?? string.Empty;
        DormantNoteHelper.BindNotes(
            HiddenSectionsDormantInfoBar,
            _vm.HiddenSectionDormantNotes,
            "Stored settings in hidden sections");

        OnPropertyChanged(nameof(CanSaveDrafts));
        OnPropertyChanged(nameof(CanDiscardDrafts));
        OnPropertyChanged(nameof(HasFields));
        OnPropertyChanged(nameof(IsEmptyState));
        UpdateRelayEntryRangeErrors();

        var timeParts = new List<string>(2);
        var pulled = TimestampFormatter.FormatLocalDateTime(_vm.PulledAt);
        if (!string.IsNullOrWhiteSpace(pulled))
        {
            timeParts.Add($"Last pulled: {pulled}");
        }

        var saved = TimestampFormatter.FormatLocalDateTime(_vm.SavedAt);
        if (!string.IsNullOrWhiteSpace(saved))
        {
            timeParts.Add($"Working copy saved: {saved}");
        }

        SyncTimestampsText = string.Join(" · ", timeParts);

        if (!_displayModeInitialized && _vm.AllFields.Count > 0)
        {
            _isEightLineDisplay = _vm.IsEightLineDisplayPreferred;
            _displayModeInitialized = true;
        }
    }

    private void SyncActiveSection()
    {
        if (!IsLoaded || _vm.AllFields.Count == 0)
        {
            return;
        }

        EnsureAndSyncSection(_activeSection);
    }

    private void EnsureAndSyncSection(string section)
    {
        if (!IsLoaded || _vm.AllFields.Count == 0)
        {
            return;
        }

        if (!EnsureSectionLoaded(section))
        {
            return;
        }

        var needsBuild = !_builtSections.Contains(section);
        var isDirty = _dirtySections.Contains(section);
        if (!needsBuild && !isDirty)
        {
            RefreshActiveSectionDormantInfoBar();
            return;
        }

        _isSyncingUi = true;
        try
        {
            if (needsBuild)
            {
                BuildSection(section);
                _builtSections.Add(section);
            }

            SyncSection(section);
            _dirtySections.Remove(section);
        }
        finally
        {
            _isSyncingUi = false;
        }
    }

    private void BuildSection(string section)
    {
        switch (section)
        {
            case "facility":
                BuildFacilityControls();
                break;
            case "holidays":
                BuildHolidayControls();
                break;
            case "security":
                BuildSecurityLevelCombo();
                break;
            case "display":
                BuildDisplayControls();
                break;
            case "apb":
                BuildApbStaticControls();
                break;
            case "system":
                BuildSystemReadOnlyControls();
                break;
                // holdopen, relays, elevator, relayelevator build lazily inside their sync methods keyed by relay/field signature
        }
    }

    private void SyncSection(string section)
    {
        switch (section)
        {
            case "facility":
                SyncFacilitySection();
                break;
            case "holidays":
                SyncHolidaysSection();
                break;
            case "security":
                SyncSecuritySection();
                break;
            case "holdopen":
                SyncHoldOpenSection();
                break;
            case "display":
                SyncDisplaySection();
                break;
            case "apb":
                SyncApbSection();
                break;
            case "system":
                SyncSystemSection();
                break;
            case "relays":
                SyncRelaySettingsSection();
                break;
            case "elevator":
                SyncElevatorReferenceSection();
                break;
            case "relayelevator":
                SyncRelayElevatorSection();
                break;
        }
    }

    // =========================================================================
    // Top-Level Navigation & Actions
    // =========================================================================

    private void OnSectionSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (!IsLoaded || !IsSelectorBarVisible)
        {
            return;
        }

        if (sender.SelectedItem is SelectorBarItem { Tag: string tag })
        {
            ApplyActiveSection(tag);
        }
    }

    private async void OnSaveDraftsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!IsSeries1812SchemaMode && IsRelaysSection)
            {
                var (_, clashes) = _vm.GetToneClashes();
                if (clashes.Count > 0)
                {
                    ErrorText = "Resolve duplicate tone-open digits before saving: " + string.Join(" · ", clashes);
                    return;
                }
            }

            await _vm.SaveDraftsAsync();
            MarkAllSectionsDirty();
            SyncHeaderFromVm();
            SyncCurrentView();
        }, msg => ErrorText = msg, "BoardSettingsControl.OnSaveDraftsClick");
    }

    private void OnDiscardDraftsClick(object sender, RoutedEventArgs e)
    {
        _vm.DiscardDrafts();
        PendingDraftCount = _vm.PendingDraftCount;
        MarkAllSectionsDirty();
        SyncCurrentView();
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            _displayModeInitialized = false;
            await _vm.RefreshAsync();
            MarkAllSectionsDirty();
            SyncHeaderFromVm();
            NotifyModeChanged();
            SyncCurrentView();
        }, msg => ErrorText = msg, "BoardSettingsControl.OnRefreshClick");
    }

    private void OnErrorClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.ErrorMessage = null;
        ErrorText = string.Empty;
    }

    private void OnDroppedEditsClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.DroppedEditsNotice = null;
        NotifyDroppedEditsNotice();
    }

    private void NotifyDroppedEditsNotice()
    {
        OnPropertyChanged(nameof(DroppedEditsNotice));
        OnPropertyChanged(nameof(HasDroppedEditsNotice));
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
