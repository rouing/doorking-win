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
    private static readonly string[] DayChoices29 = CreateDayChoices(29);
    private static readonly string[] DayChoices30 = CreateDayChoices(30);
    private static readonly string[] DayChoices31 = CreateDayChoices(31);
    private static readonly string[] ToneDigitChoices = ["Off", "1", "2", "3", "4", "5", "6", "7", "8", "9"];
    private static readonly string[] HoldOpenRowFieldLabels = ["1", "2", "3", "4", "5", "6", "7", "Hol"];
    private static readonly string[] HoldOpenRowDisplayTitles = ["Row #1", "Row #2", "Row #3", "Row #4", "Row #5", "Row #6", "Row #7", "HOL (Holiday)"];
    private static readonly int[] TalkTimePresetValues = [0, 30, 60, 90, 120, 180, 240, 254];
    private static readonly (string Suffix, string Label)[] RelayToneSpecs =
    [
        ("ToneMomentary", "Tone: Momentary"),
        ("ToneHold", "Tone: Hold"),
        ("ToneRelease", "Tone: Release"),
        ("ToneHold1Hr", "Tone: Hold 1 Hr"),
    ];

    private static readonly string[] RelayFieldSuffixes =
    [
        "Time",
        "ToneMomentary",
        "ToneHold",
        "ToneRelease",
        "ToneHold1Hr",
        "EntryCodeRangeFrom",
        "EntryCodeRangeTo",
    ];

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

    private sealed class HolidayRowWidgets
    {
        public HolidayRowWidgets(int slot, string key, ComboBox presetCombo, ComboBox monthCombo, ComboBox dayCombo, Border modBadge)
        {
            Slot = slot;
            Key = key;
            PresetCombo = presetCombo;
            MonthCombo = monthCombo;
            DayCombo = dayCombo;
            ModBadge = modBadge;
        }

        public int Slot { get; }
        public string Key { get; }
        public ComboBox PresetCombo { get; }
        public ComboBox MonthCombo { get; }
        public ComboBox DayCombo { get; }
        public Border ModBadge { get; }
        public bool LocalSync { get; set; }
    }

    private sealed class SecurityTzWidgets
    {
        public SecurityTzWidgets(
            int tzNum,
            TextBlock titleText,
            Border modBadge,
            TimePicker startPicker,
            TimePicker endPicker,
            ToggleButton[] dayButtons,
            List<(int Relay, CheckBox Box)> relayBoxes)
        {
            TzNum = tzNum;
            TitleText = titleText;
            ModBadge = modBadge;
            StartPicker = startPicker;
            EndPicker = endPicker;
            DayButtons = dayButtons;
            RelayBoxes = relayBoxes;
        }

        public int TzNum { get; }
        public TextBlock TitleText { get; }
        public Border ModBadge { get; }
        public TimePicker StartPicker { get; }
        public TimePicker EndPicker { get; }
        public ToggleButton[] DayButtons { get; }
        public List<(int Relay, CheckBox Box)> RelayBoxes { get; }
    }

    private sealed class HoldOpenRowWidgets
    {
        public HoldOpenRowWidgets(
            int rowIdx,
            string beginKey,
            string endKey,
            string daysKey,
            Border modBadge,
            TimePicker startPicker,
            TimePicker endPicker,
            ToggleButton[] dayButtons,
            List<(int Relay, CheckBox Box)> relayBoxes)
        {
            RowIdx = rowIdx;
            BeginKey = beginKey;
            EndKey = endKey;
            DaysKey = daysKey;
            ModBadge = modBadge;
            StartPicker = startPicker;
            EndPicker = endPicker;
            DayButtons = dayButtons;
            RelayBoxes = relayBoxes;
        }

        public int RowIdx { get; }
        public string BeginKey { get; }
        public string EndKey { get; }
        public string DaysKey { get; }
        public Border ModBadge { get; }
        public TimePicker StartPicker { get; }
        public TimePicker EndPicker { get; }
        public ToggleButton[] DayButtons { get; }
        public List<(int Relay, CheckBox Box)> RelayBoxes { get; }
    }

    private sealed class RelayCardWidgets
    {
        public RelayCardWidgets(
            int relay,
            bool isEditableRelay,
            TextBox nameBox,
            Border modBadge,
            NumberBox? timeBox,
            ComboBox[]? toneCombos,
            TextBox? fromBox,
            TextBox? toBox,
            CheckBox? postalBox,
            CheckBox? rotaryBox)
        {
            Relay = relay;
            IsEditableRelay = isEditableRelay;
            NameBox = nameBox;
            ModBadge = modBadge;
            TimeBox = timeBox;
            ToneCombos = toneCombos;
            FromBox = fromBox;
            ToBox = toBox;
            PostalBox = postalBox;
            RotaryBox = rotaryBox;
        }

        public int Relay { get; }
        public bool IsEditableRelay { get; }
        public TextBox NameBox { get; }
        public Border ModBadge { get; }
        public NumberBox? TimeBox { get; }
        public ComboBox[]? ToneCombos { get; }
        public TextBox? FromBox { get; }
        public TextBox? ToBox { get; }
        public CheckBox? PostalBox { get; }
        public CheckBox? RotaryBox { get; }
    }

    private sealed class ElevatorRefRowWidgets
    {
        public ElevatorRefRowWidgets(int refNum, string elevKey, string timeKey, CheckBox[] elevBoxes, NumberBox timeBox, Border modBadge)
        {
            RefNum = refNum;
            ElevKey = elevKey;
            TimeKey = timeKey;
            ElevBoxes = elevBoxes;
            TimeBox = timeBox;
            ModBadge = modBadge;
        }

        public int RefNum { get; }
        public string ElevKey { get; }
        public string TimeKey { get; }
        public CheckBox[] ElevBoxes { get; }
        public NumberBox TimeBox { get; }
        public Border ModBadge { get; }
    }

    private sealed class RelayElevatorRowWidgets
    {
        public RelayElevatorRowWidgets(int relay, string key, TextBlock labelBlock, CheckBox[] elevBoxes, Border modBadge)
        {
            Relay = relay;
            Key = key;
            LabelBlock = labelBlock;
            ElevBoxes = elevBoxes;
            ModBadge = modBadge;
        }

        public int Relay { get; }
        public string Key { get; }
        public TextBlock LabelBlock { get; }
        public CheckBox[] ElevBoxes { get; }
        public Border ModBadge { get; }
    }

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
    private string[] _holidayPresetChoices = [];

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

    public event EventHandler<GatePrefsDto>? PrefsUpdated;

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

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanSaveDrafts));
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
                OnPropertyChanged(nameof(PendingDraftsBadgeText));
            }
        }
    }

    public bool IsSeries1812SchemaMode => HasFields && _vm.IsSeries1812 && _vm.HasSchemaFields;
    public bool ShowSeries30Sections => HasFields && !IsSeries1812SchemaMode;
    public bool ShowSeries30SelectorBar => IsSelectorBarVisible && !IsSeries1812SchemaMode;
    public bool HasPendingDrafts => PendingDraftCount > 0;
    public bool CanSaveDrafts => PendingDraftCount > 0 && !IsBusy;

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
        await _vm.LoadAsync(gatePhone);
        MarkAllSectionsDirty();
        SyncHeaderFromVm();
        NotifyModeChanged();
        SyncCurrentView();
    }

    public void ApplyGateCapabilities(
        GateCapabilities? capabilities,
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
            .Where(f => string.IsNullOrWhiteSpace(activeGroup) || string.Equals(f.Group, activeGroup, StringComparison.Ordinal))
            .ToList();

        SchemaSettingsPanelBuilder.PopulateGroupPanel(
            SchemaGroupContentPanel,
            rows,
            _vm.GetEffectiveValue,
            (key, value) =>
            {
                _vm.SetDraftValue(key, value);
                SyncHeaderFromVm();
            },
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

    public void UpdateExternalPrefs(GatePrefsDto? prefs)
    {
        if (prefs is null)
        {
            return;
        }

        _vm.Prefs = prefs;
        MarkAllSectionsDirty();
        if (IsLoaded && _vm.AllFields.Count > 0)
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
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.PrefsUpdated += OnVmPrefsUpdated;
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
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.PrefsUpdated -= OnVmPrefsUpdated;
        Interlocked.Exchange(ref _syncQueued, 0);
        Interlocked.Exchange(ref _pendingDataDirty, 0);
    }

    private void OnVmPrefsUpdated(object? sender, GatePrefsDto prefs) =>
        UiDispatcherHelper.RunOnUi(
            DispatcherQueue,
            () => PrefsUpdated?.Invoke(this, prefs),
            "BoardSettingsControl.OnVmPrefsUpdated");

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BoardSettingsViewModel.Prefs)
            or nameof(BoardSettingsViewModel.PulledAt)
            or nameof(BoardSettingsViewModel.SavedAt)
            or nameof(BoardSettingsViewModel.IsEightLineDisplayPreferred))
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
        ErrorText = _vm.ErrorMessage ?? string.Empty;
        BannerText = _vm.BannerMessage ?? string.Empty;

        OnPropertyChanged(nameof(HasFields));
        OnPropertyChanged(nameof(IsEmptyState));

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
    // Section 1: Facility Codes
    // =========================================================================

    private void BuildFacilityControls()
    {
        if (FacilityCodesGrid is null || FacilityCodesGrid.Children.Count > 0)
        {
            return;
        }

        for (var r = 0; r < 5; r++)
        {
            FacilityCodesGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (var i = 0; i < 10; i++)
        {
            var slot = i + 1;
            var key = $"facilityCode{slot}";

            var headerGrid = new Grid { ColumnSpacing = 8 };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = CreateStyledTextBlock($"Facility Code #{slot}", "BodyStrongTextBlockStyle");
            label.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(label, 0);
            headerGrid.Children.Add(label);

            var modBadge = CreateModifiedBadge();
            Grid.SetColumn(modBadge, 1);
            headerGrid.Children.Add(modBadge);

            var box = new NumberBox
            {
                Minimum = 0,
                Maximum = 255,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
                PlaceholderText = "Blank = unset",
                Value = double.NaN,
            };
            AutomationProperties.SetAutomationId(box, $"BoardFacilityCodeBox_{slot}");
            box.ValueChanged += (_, args) =>
            {
                if (_isSyncingUi)
                {
                    return;
                }

                var formatted = double.IsNaN(args.NewValue)
                    ? string.Empty
                    : Math.Clamp((int)Math.Round(args.NewValue), 0, 255).ToString(CultureInfo.InvariantCulture);
                UpdateDraft(key, formatted);
                modBadge.Visibility = IsFieldModified(key) ? Visibility.Visible : Visibility.Collapsed;
            };

            var cell = new StackPanel { Spacing = 4 };
            cell.Children.Add(headerGrid);
            cell.Children.Add(box);

            Grid.SetRow(cell, i / 2);
            Grid.SetColumn(cell, i % 2);
            FacilityCodesGrid.Children.Add(cell);

            _facilityCodeBoxes[i] = box;
            _facilityCodeModifiedBadges[i] = modBadge;
        }
    }

    private void SyncFacilitySection()
    {
        if (FacilityEnabledToggle is null
            || FacilityEnabledModifiedBadge is null
            || FacilityCodesGridBorder is null)
        {
            return;
        }

        var enabled = IsYes(_vm.GetEffectiveValue("facilityEnabled"));
        FacilityEnabledToggle.IsOn = enabled;
        FacilityEnabledModifiedBadge.Visibility = IsFieldModified("facilityEnabled") ? Visibility.Visible : Visibility.Collapsed;
        FacilityCodesGridBorder.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;

        for (var i = 0; i < 10; i++)
        {
            if (_facilityCodeBoxes[i] is null || _facilityCodeModifiedBadges[i] is null)
            {
                continue;
            }

            var key = $"facilityCode{i + 1}";
            var raw = _vm.GetEffectiveValue(key);
            _facilityCodeBoxes[i].Value = int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : double.NaN;
            _facilityCodeModifiedBadges[i].Visibility = IsFieldModified(key) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OnFacilityEnabledToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi
            || FacilityEnabledToggle is null
            || FacilityEnabledModifiedBadge is null
            || FacilityCodesGridBorder is null)
        {
            return;
        }

        var isOn = FacilityEnabledToggle.IsOn;
        UpdateDraft("facilityEnabled", isOn ? "Yes" : "No");
        FacilityEnabledModifiedBadge.Visibility = IsFieldModified("facilityEnabled") ? Visibility.Visible : Visibility.Collapsed;
        FacilityCodesGridBorder.Visibility = isOn ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnClearFacilityCodesClick(object sender, RoutedEventArgs e)
    {
        _vm.ClearFacilityCodes();
        PendingDraftCount = _vm.PendingDraftCount;
        _dirtySections.Add("facility");
        EnsureAndSyncSection("facility");
    }

    // =========================================================================
    // Section 2: Holidays
    // =========================================================================

    private void EnsureHolidayYearPresets(int year)
    {
        if (_holidayPresetYear == year && _holidayPresetChoices.Length > 0)
        {
            return;
        }

        _holidayPresetYear = year;
        _holidayPresetHolidays = HolidayHelper.GetUsHolidays(year);
        var choices = new string[_holidayPresetHolidays.Count + 2];
        choices[0] = "— None —";
        for (var i = 0; i < _holidayPresetHolidays.Count; i++)
        {
            var h = _holidayPresetHolidays[i];
            choices[i + 1] = $"{h.Name} ({h.MonthDay})";
        }

        choices[^1] = "Custom date…";
        _holidayPresetChoices = choices;
    }

    private void BuildHolidayControls()
    {
        if (HolidayYearComboBox is null || HolidaysPanel is null)
        {
            return;
        }

        if (HolidayYearComboBox.Items.Count == 0)
        {
            var currentYear = DateTime.Now.Year;
            _selectedHolidayYear = currentYear;
            for (var offset = 0; offset < 3; offset++)
            {
                var yr = currentYear + offset;
                HolidayYearComboBox.Items.Add(new ComboBoxItem
                {
                    Content = yr.ToString(CultureInfo.InvariantCulture),
                    Tag = yr,
                });
            }

            HolidayYearComboBox.SelectedIndex = 0;
        }

        EnsureHolidayYearPresets(_selectedHolidayYear);
        if (HolidaysPanel.Children.Count > 0)
        {
            return;
        }

        for (var i = 0; i < 32; i++)
        {
            var slot = i + 1;
            var key = $"holiday{slot}";

            var rowGrid = new Grid { ColumnSpacing = 8 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var slotLabel = CreateStyledTextBlock($"Holiday #{slot}", "BodyStrongTextBlockStyle");
            slotLabel.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(slotLabel, 0);
            rowGrid.Children.Add(slotLabel);

            var presetCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ItemsSource = _holidayPresetChoices,
            };
            AutomationProperties.SetAutomationId(presetCombo, $"BoardHolidayPreset_{slot}");

            var monthCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ItemsSource = MonthLabels,
            };
            AutomationProperties.SetAutomationId(monthCombo, $"BoardHolidayMonth_{slot}");

            var dayCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ItemsSource = DayChoices31,
            };
            AutomationProperties.SetAutomationId(dayCombo, $"BoardHolidayDay_{slot}");

            var modBadge = CreateModifiedBadge();
            modBadge.VerticalAlignment = VerticalAlignment.Center;

            var row = new HolidayRowWidgets(slot, key, presetCombo, monthCombo, dayCombo, modBadge);
            _holidayRows[i] = row;

            presetCombo.SelectionChanged += (_, _) => OnHolidayRowPresetChanged(row);
            monthCombo.SelectionChanged += (_, _) => OnHolidayRowDateChanged(row, repopulateDays: true);
            dayCombo.SelectionChanged += (_, _) => OnHolidayRowDateChanged(row, repopulateDays: false);

            Grid.SetColumn(presetCombo, 1);
            Grid.SetColumn(monthCombo, 2);
            Grid.SetColumn(dayCombo, 3);
            Grid.SetColumn(modBadge, 4);

            rowGrid.Children.Add(presetCombo);
            rowGrid.Children.Add(monthCombo);
            rowGrid.Children.Add(dayCombo);
            rowGrid.Children.Add(modBadge);

            HolidaysPanel.Children.Add(rowGrid);
        }
    }

    private void SyncHolidaysSection()
    {
        if (HolidaysForSecurityToggle is null || HolidaysForSecurityModifiedBadge is null)
        {
            return;
        }

        var holSec = IsYes(_vm.GetEffectiveValue("holidaysForSecurity"));
        HolidaysForSecurityToggle.IsOn = holSec;
        HolidaysForSecurityModifiedBadge.Visibility = IsFieldModified("holidaysForSecurity") ? Visibility.Visible : Visibility.Collapsed;

        EnsureHolidayYearPresets(_selectedHolidayYear);
        var presetChoices = _holidayPresetChoices;
        var usHolidays = _holidayPresetHolidays;

        for (var i = 0; i < _holidayRows.Length; i++)
        {
            var row = _holidayRows[i];
            if (row is null)
            {
                continue;
            }

            row.LocalSync = true;
            try
            {
                if (!ReferenceEquals(row.PresetCombo.ItemsSource, presetChoices))
                {
                    row.PresetCombo.ItemsSource = presetChoices;
                }

                var effective = _vm.GetEffectiveValue(row.Key);
                var parsed = BoardFieldCodec.ParseMonthDay(effective);

                if (parsed is { } md)
                {
                    var matchedIndex = FindMatchingHolidayPresetIndex(usHolidays, BoardFieldCodec.FormatMonthDay(md.Month, md.Day));
                    row.PresetCombo.SelectedIndex = matchedIndex >= 0 ? matchedIndex : presetChoices.Length - 1;
                    row.MonthCombo.SelectedIndex = Math.Clamp(md.Month, 1, 12) - 1;
                    SetHolidayRowDays(row, md.Month, md.Day);
                    row.MonthCombo.Visibility = Visibility.Visible;
                    row.DayCombo.Visibility = Visibility.Visible;
                }
                else
                {
                    row.PresetCombo.SelectedIndex = 0;
                    row.MonthCombo.SelectedIndex = 0;
                    SetHolidayRowDays(row, 1, 1);
                    row.MonthCombo.Visibility = Visibility.Collapsed;
                    row.DayCombo.Visibility = Visibility.Collapsed;
                }

                row.ModBadge.Visibility = IsFieldModified(row.Key) ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                UiErrorGuard.Report(ex, "BoardSettingsControl.SyncHolidaysSection");
            }
            finally
            {
                row.LocalSync = false;
            }
        }
    }

    private static void SetHolidayRowDays(HolidayRowWidgets row, int month, int selectedDay)
    {
        var choices = GetDayChoicesForMonth(month);
        if (!ReferenceEquals(row.DayCombo.ItemsSource, choices))
        {
            row.DayCombo.ItemsSource = choices;
        }

        row.DayCombo.SelectedIndex = Math.Clamp(selectedDay, 1, choices.Length) - 1;
    }

    private static int FindMatchingHolidayPresetIndex(IReadOnlyList<UsHolidayOption> usHolidays, string formattedMonthDay)
    {
        for (var hIdx = 0; hIdx < usHolidays.Count; hIdx++)
        {
            if (string.Equals(usHolidays[hIdx].MonthDay, formattedMonthDay, StringComparison.Ordinal))
            {
                return hIdx + 1;
            }
        }

        return -1;
    }

    private void OnHolidayRowPresetChanged(HolidayRowWidgets row)
    {
        if (_isSyncingUi || row.LocalSync)
        {
            return;
        }

        row.LocalSync = true;
        try
        {
            var idx = row.PresetCombo.SelectedIndex;
            if (idx <= 0)
            {
                row.MonthCombo.Visibility = Visibility.Collapsed;
                row.DayCombo.Visibility = Visibility.Collapsed;
                UpdateDraft(row.Key, string.Empty);
            }
            else if (idx == _holidayPresetChoices.Length - 1)
            {
                row.MonthCombo.Visibility = Visibility.Visible;
                row.DayCombo.Visibility = Visibility.Visible;
                var m = row.MonthCombo.SelectedIndex >= 0 ? row.MonthCombo.SelectedIndex + 1 : 1;
                var d = row.DayCombo.SelectedIndex >= 0 ? row.DayCombo.SelectedIndex + 1 : 1;
                UpdateDraft(row.Key, BoardFieldCodec.FormatMonthDay(m, d));
            }
            else if (idx - 1 < _holidayPresetHolidays.Count
                && BoardFieldCodec.ParseMonthDay(_holidayPresetHolidays[idx - 1].MonthDay) is { } presetMd)
            {
                row.MonthCombo.Visibility = Visibility.Visible;
                row.DayCombo.Visibility = Visibility.Visible;
                row.MonthCombo.SelectedIndex = Math.Clamp(presetMd.Month, 1, 12) - 1;
                SetHolidayRowDays(row, presetMd.Month, presetMd.Day);
                UpdateDraft(row.Key, BoardFieldCodec.FormatMonthDay(presetMd.Month, presetMd.Day));
            }

            row.ModBadge.Visibility = IsFieldModified(row.Key) ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            UiErrorGuard.Report(ex, "BoardSettingsControl.HolidayPresetChanged");
        }
        finally
        {
            row.LocalSync = false;
        }
    }

    private void OnHolidayRowDateChanged(HolidayRowWidgets row, bool repopulateDays)
    {
        if (_isSyncingUi || row.LocalSync)
        {
            return;
        }

        row.LocalSync = true;
        try
        {
            var m = row.MonthCombo.SelectedIndex >= 0 ? row.MonthCombo.SelectedIndex + 1 : 1;
            var currentDay = row.DayCombo.SelectedIndex >= 0 ? row.DayCombo.SelectedIndex + 1 : 1;
            if (repopulateDays)
            {
                SetHolidayRowDays(row, m, currentDay);
                currentDay = row.DayCombo.SelectedIndex >= 0 ? row.DayCombo.SelectedIndex + 1 : 1;
            }

            var formatted = BoardFieldCodec.FormatMonthDay(m, currentDay);
            UpdateDraft(row.Key, formatted);

            var matchedIndex = FindMatchingHolidayPresetIndex(_holidayPresetHolidays, formatted);
            row.PresetCombo.SelectedIndex = matchedIndex >= 0 ? matchedIndex : _holidayPresetChoices.Length - 1;
            row.ModBadge.Visibility = IsFieldModified(row.Key) ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            UiErrorGuard.Report(ex, "BoardSettingsControl.HolidayDateChanged");
        }
        finally
        {
            row.LocalSync = false;
        }
    }

    private void OnHolidaysForSecurityToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi || HolidaysForSecurityToggle is null || HolidaysForSecurityModifiedBadge is null)
        {
            return;
        }

        UpdateDraft("holidaysForSecurity", HolidaysForSecurityToggle.IsOn ? "Yes" : "No");
        HolidaysForSecurityModifiedBadge.Visibility = IsFieldModified("holidaysForSecurity") ? Visibility.Visible : Visibility.Collapsed;

        // Mark Security Levels dirty so TZ4 title updates to HOL when visited
        _dirtySections.Add("security");
    }

    private void OnHolidayYearSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi || HolidayYearComboBox is null)
        {
            return;
        }

        try
        {
            if ((HolidayYearComboBox.SelectedItem as ComboBoxItem)?.Tag is int year && year != _selectedHolidayYear)
            {
                _selectedHolidayYear = year;
                _dirtySections.Add("holidays");
                EnsureAndSyncSection("holidays");
            }
        }
        catch (Exception ex)
        {
            UiErrorGuard.Report(ex, "BoardSettingsControl.OnHolidayYearSelectionChanged");
        }
    }

    private void OnFillUsHolidaysClick(object sender, RoutedEventArgs e)
    {
        _vm.FillUsHolidays(_selectedHolidayYear);
        PendingDraftCount = _vm.PendingDraftCount;
        _dirtySections.Add("holidays");
        EnsureAndSyncSection("holidays");
    }

    private void OnClearHolidaysClick(object sender, RoutedEventArgs e)
    {
        _vm.ClearHolidays();
        PendingDraftCount = _vm.PendingDraftCount;
        _dirtySections.Add("holidays");
        EnsureAndSyncSection("holidays");
    }

    // =========================================================================
    // Section 3: Security Levels
    // =========================================================================

    private void BuildSecurityLevelCombo()
    {
        if (SecurityLevelComboBox is null || SecurityLevelComboBox.Items.Count > 0)
        {
            return;
        }

        for (var level = 2; level <= 30; level++)
        {
            SecurityLevelComboBox.Items.Add(new ComboBoxItem
            {
                Content = string.Create(CultureInfo.CurrentCulture, $"Level {level:D2}"),
                Tag = level,
            });
        }
    }

    private void SyncSecuritySection()
    {
        if (SecurityLevelComboBox is null || SecurityTzPanel is null)
        {
            return;
        }

        for (var level = 2; level <= 30; level++)
        {
            RefreshSecurityLevelComboLabel(level);
        }

        var selectedIdx = Math.Clamp(_selectedSecurityLevel - 2, 0, Math.Max(0, SecurityLevelComboBox.Items.Count - 1));
        if (SecurityLevelComboBox.Items.Count > 0)
        {
            SecurityLevelComboBox.SelectedIndex = selectedIdx;
        }

        SyncSecurityTzCards();
    }

    private void RefreshSecurityLevelComboLabel(int level)
    {
        if (SecurityLevelComboBox is null)
        {
            return;
        }

        var idx = level - 2;
        if (idx < 0 || idx >= SecurityLevelComboBox.Items.Count)
        {
            return;
        }

        if (SecurityLevelComboBox.Items[idx] is ComboBoxItem item)
        {
            var activeCount = CountActiveTimeZones(level);
            var nextLabel = activeCount > 0
                ? string.Create(CultureInfo.CurrentCulture, $"Level {level:D2} · {activeCount} active")
                : string.Create(CultureInfo.CurrentCulture, $"Level {level:D2}");
            if (!string.Equals(item.Content as string, nextLabel, StringComparison.Ordinal))
            {
                item.Content = nextLabel;
            }
        }
    }

    private int CountActiveTimeZones(int level)
    {
        var count = 0;
        for (var tz = 1; tz <= 4; tz++)
        {
            var prefix = $"sec{level}tz{tz}";
            var begin = _vm.GetEffectiveValue($"{prefix}Begin");
            var end = _vm.GetEffectiveValue($"{prefix}End");
            var days = _vm.GetEffectiveValue($"{prefix}Days");
            var relays = BoardFieldCodec.ParseRelayMask(_vm.GetEffectiveValue($"{prefix}Relays"));
            if (!string.IsNullOrWhiteSpace(begin)
                || !string.IsNullOrWhiteSpace(end)
                || days.Contains('1', StringComparison.Ordinal)
                || relays.Count > 0)
            {
                count++;
            }
        }

        return count;
    }

    private void SyncSecurityTzCards()
    {
        if (SecurityTzPanel is null)
        {
            return;
        }

        var openableRelays = RelayHelper.GetOpenableRelays(_vm.OpenableRelays, _vm.Prefs?.Tracker, _vm.SystemFamily);
        var relayLabels = _vm.Prefs?.RelayLabels;
        var sig = BuildRelaySignature(openableRelays, relayLabels);

        if (_securityTzWidgets.Count == 0 || !string.Equals(_securityRelaysSignature, sig, StringComparison.Ordinal))
        {
            BuildSecurityTzCards(openableRelays, relayLabels);
            _securityRelaysSignature = sig;
        }

        var level = _selectedSecurityLevel;
        var holidaysForSecurity = IsYes(_vm.GetEffectiveValue("holidaysForSecurity"));

        foreach (var card in _securityTzWidgets)
        {
            var prefix = $"sec{level}tz{card.TzNum}";
            var beginKey = $"{prefix}Begin";
            var endKey = $"{prefix}End";
            var daysKey = $"{prefix}Days";
            var relaysKey = $"{prefix}Relays";

            card.TitleText.Text = card.TzNum == 4 && holidaysForSecurity
                ? "HOL (Holiday Time Zone)"
                : $"Time Zone {card.TzNum} (TZ{card.TzNum})";

            card.StartPicker.SelectedTime = BoardFieldCodec.ParseHoldTime(_vm.GetEffectiveValue(beginKey));
            card.EndPicker.SelectedTime = BoardFieldCodec.ParseHoldTime(_vm.GetEffectiveValue(endKey));

            var currentDays = BoardFieldCodec.ParseDayMask(_vm.GetEffectiveValue(daysKey));
            for (var d = 0; d < BoardFieldCodec.DayCount; d++)
            {
                card.DayButtons[d].IsChecked = currentDays[d];
            }

            var activeRelays = BoardFieldCodec.ParseRelayMask(_vm.GetEffectiveValue(relaysKey));
            foreach (var (relay, box) in card.RelayBoxes)
            {
                box.IsChecked = activeRelays.Contains(relay);
            }

            UpdateSecurityTzBadge(card, level);
        }
    }

    private void BuildSecurityTzCards(IReadOnlyList<int> openableRelays, IReadOnlyDictionary<string, string>? relayLabels)
    {
        if (SecurityTzPanel is null)
        {
            return;
        }

        SecurityTzPanel.Children.Clear();
        _securityTzWidgets.Clear();

        for (var tz = 1; tz <= 4; tz++)
        {
            var tzNum = tz;

            var modBadge = CreateModifiedBadge();
            var headerGrid = new Grid { ColumnSpacing = 8 };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleText = CreateStyledTextBlock($"Time Zone {tzNum} (TZ{tzNum})", "BodyStrongTextBlockStyle");
            titleText.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(titleText, 0);
            headerGrid.Children.Add(titleText);

            modBadge.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(modBadge, 1);
            headerGrid.Children.Add(modBadge);

            var clearBtn = new Button
            {
                Content = "Clear TZ",
            };
            AutomationProperties.SetAutomationId(clearBtn, $"BoardSecClearTz{tzNum}Button");
            Grid.SetColumn(clearBtn, 2);
            headerGrid.Children.Add(clearBtn);

            var startPicker = new TimePicker
            {
                Header = "Start Time",
                ClockIdentifier = "12HourClock",
            };
            AutomationProperties.SetAutomationId(startPicker, $"BoardSecTz{tzNum}StartTime");

            var endPicker = new TimePicker
            {
                Header = "End Time",
                ClockIdentifier = "12HourClock",
            };
            AutomationProperties.SetAutomationId(endPicker, $"BoardSecTz{tzNum}EndTime");

            var timeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
            timeRow.Children.Add(startPicker);
            timeRow.Children.Add(endPicker);

            var dayButtons = new ToggleButton[BoardFieldCodec.DayCount];
            var daysRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var relayBoxes = new List<(int Relay, CheckBox Box)>(openableRelays.Count);

            var card = new SecurityTzWidgets(tzNum, titleText, modBadge, startPicker, endPicker, dayButtons, relayBoxes);

            for (var d = 0; d < BoardFieldCodec.DayCount; d++)
            {
                var dayIdx = d;
                var btn = new ToggleButton
                {
                    Content = DayLabels[dayIdx],
                    MinWidth = 52,
                };
                AutomationProperties.SetAutomationId(btn, $"BoardSecTz{tzNum}Day{dayIdx}");
                btn.Click += (_, _) =>
                {
                    if (_isSyncingUi)
                    {
                        return;
                    }

                    var level = _selectedSecurityLevel;
                    var mask = new bool[BoardFieldCodec.DayCount];
                    for (var k = 0; k < BoardFieldCodec.DayCount; k++)
                    {
                        mask[k] = card.DayButtons[k].IsChecked == true;
                    }

                    UpdateDraft($"sec{level}tz{tzNum}Days", BoardFieldCodec.FormatDayMask(mask));
                    UpdateSecurityTzBadge(card, level);
                    RefreshSecurityLevelComboLabel(level);
                };

                dayButtons[dayIdx] = btn;
                daysRow.Children.Add(btn);
            }

            var relaysGrid = BuildTwoColumnCheckBoxGrid(
                openableRelays,
                relayLabels,
                [],
                r => $"BoardSecTz{tzNum}Relay{r}",
                (r, isChecked) =>
                {
                    if (_isSyncingUi)
                    {
                        return;
                    }

                    var level = _selectedSecurityLevel;
                    var relaysKey = $"sec{level}tz{tzNum}Relays";
                    var mask = BoardFieldCodec.ParseRelayMask(_vm.GetEffectiveValue(relaysKey));
                    if (isChecked)
                    {
                        mask.Add(r);
                    }
                    else
                    {
                        mask.Remove(r);
                    }

                    UpdateDraft(relaysKey, BoardFieldCodec.FormatRelayMask(mask));
                    UpdateSecurityTzBadge(card, level);
                    RefreshSecurityLevelComboLabel(level);
                },
                relayBoxes);

            startPicker.SelectedTimeChanged += (_, args) =>
            {
                if (_isSyncingUi)
                {
                    return;
                }

                var level = _selectedSecurityLevel;
                UpdateDraft($"sec{level}tz{tzNum}Begin", BoardFieldCodec.FormatHoldTime(args.NewTime));
                UpdateSecurityTzBadge(card, level);
                RefreshSecurityLevelComboLabel(level);
            };

            endPicker.SelectedTimeChanged += (_, args) =>
            {
                if (_isSyncingUi)
                {
                    return;
                }

                var level = _selectedSecurityLevel;
                UpdateDraft($"sec{level}tz{tzNum}End", BoardFieldCodec.FormatHoldTime(args.NewTime));
                UpdateSecurityTzBadge(card, level);
                RefreshSecurityLevelComboLabel(level);
            };

            clearBtn.Click += (_, _) =>
            {
                var level = _selectedSecurityLevel;
                var prefix = $"sec{level}tz{tzNum}";
                _isSyncingUi = true;
                try
                {
                    card.StartPicker.SelectedTime = null;
                    card.EndPicker.SelectedTime = null;
                    foreach (var btn in card.DayButtons)
                    {
                        btn.IsChecked = false;
                    }

                    foreach (var (_, box) in card.RelayBoxes)
                    {
                        box.IsChecked = false;
                    }
                }
                finally
                {
                    _isSyncingUi = false;
                }

                UpdateDraft($"{prefix}Begin", string.Empty);
                UpdateDraft($"{prefix}End", string.Empty);
                UpdateDraft($"{prefix}Days", string.Empty);
                UpdateDraft($"{prefix}Relays", BoardFieldCodec.FormatRelayMask(null));
                UpdateSecurityTzBadge(card, level);
                RefreshSecurityLevelComboLabel(level);
            };

            var cardBody = new StackPanel { Spacing = 10 };
            cardBody.Children.Add(headerGrid);
            cardBody.Children.Add(timeRow);
            cardBody.Children.Add(CreateStyledTextBlock("Days of Week", "CaptionTextBlockStyle", subtle: true));
            cardBody.Children.Add(daysRow);
            cardBody.Children.Add(CreateStyledTextBlock("Permitted Relays", "CaptionTextBlockStyle", subtle: true));
            cardBody.Children.Add(relaysGrid);

            _securityTzWidgets.Add(card);
            SecurityTzPanel.Children.Add(CreateCardBorder(cardBody));
        }
    }

    private void UpdateSecurityTzBadge(SecurityTzWidgets card, int level)
    {
        var prefix = $"sec{level}tz{card.TzNum}";
        var modified = IsFieldModified($"{prefix}Begin")
            || IsFieldModified($"{prefix}End")
            || IsFieldModified($"{prefix}Days")
            || IsFieldModified($"{prefix}Relays");
        card.ModBadge.Visibility = modified ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSecurityLevelSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi || SecurityLevelComboBox is null)
        {
            return;
        }

        try
        {
            if ((SecurityLevelComboBox.SelectedItem as ComboBoxItem)?.Tag is int level && level != _selectedSecurityLevel)
            {
                _selectedSecurityLevel = level;
                _isSyncingUi = true;
                try
                {
                    SyncSecurityTzCards();
                }
                finally
                {
                    _isSyncingUi = false;
                }
            }
        }
        catch (Exception ex)
        {
            UiErrorGuard.Report(ex, "BoardSettingsControl.OnSecurityLevelSelectionChanged");
        }
    }

    // =========================================================================
    // Section 4: Hold Open
    // =========================================================================

    private void SyncHoldOpenSection()
    {
        if (HoldOpenPanel is null)
        {
            return;
        }

        var openableRelays = RelayHelper.GetOpenableRelays(_vm.OpenableRelays, _vm.Prefs?.Tracker, _vm.SystemFamily);
        var relayLabels = _vm.Prefs?.RelayLabels;
        var sig = BuildRelaySignature(openableRelays, relayLabels);

        if (_holdOpenRows.Count == 0 || !string.Equals(_holdOpenRelaysSignature, sig, StringComparison.Ordinal))
        {
            BuildHoldOpenCards(openableRelays, relayLabels);
            _holdOpenRelaysSignature = sig;
        }

        foreach (var row in _holdOpenRows)
        {
            row.StartPicker.SelectedTime = BoardFieldCodec.ParseHoldTime(_vm.GetEffectiveValue(row.BeginKey));
            row.EndPicker.SelectedTime = BoardFieldCodec.ParseHoldTime(_vm.GetEffectiveValue(row.EndKey));

            var currentDays = BoardFieldCodec.ParseDayMask(_vm.GetEffectiveValue(row.DaysKey));
            for (var d = 0; d < BoardFieldCodec.DayCount; d++)
            {
                row.DayButtons[d].IsChecked = currentDays[d];
            }

            foreach (var (relay, box) in row.RelayBoxes)
            {
                var bits = BoardFieldCodec.ParseHoldOpenRelayMask(_vm.GetEffectiveValue($"holdOpenRelay{relay}"));
                box.IsChecked = bits[row.RowIdx];
            }

            UpdateHoldOpenRowBadge(row);
        }
    }

    private void BuildHoldOpenCards(IReadOnlyList<int> openableRelays, IReadOnlyDictionary<string, string>? relayLabels)
    {
        if (HoldOpenPanel is null)
        {
            return;
        }

        HoldOpenPanel.Children.Clear();
        _holdOpenRows.Clear();

        for (var i = 0; i < BoardFieldCodec.HoldOpenRowCount; i++)
        {
            var rowIdx = i;
            var fieldLabel = HoldOpenRowFieldLabels[rowIdx];
            var beginKey = $"holdOpen{fieldLabel}Begin";
            var endKey = $"holdOpen{fieldLabel}End";
            var daysKey = $"holdOpen{fieldLabel}Days";

            var modBadge = CreateModifiedBadge();
            var headerGrid = new Grid { ColumnSpacing = 8 };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleText = CreateStyledTextBlock(HoldOpenRowDisplayTitles[rowIdx], "BodyStrongTextBlockStyle");
            titleText.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(titleText, 0);
            headerGrid.Children.Add(titleText);

            modBadge.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(modBadge, 1);
            headerGrid.Children.Add(modBadge);

            var clearBtn = new Button
            {
                Content = "Clear Row",
            };
            AutomationProperties.SetAutomationId(clearBtn, $"BoardHoldOpenClearRow{rowIdx}Button");
            Grid.SetColumn(clearBtn, 2);
            headerGrid.Children.Add(clearBtn);

            var startPicker = new TimePicker
            {
                Header = "Start Time",
                ClockIdentifier = "12HourClock",
            };
            AutomationProperties.SetAutomationId(startPicker, $"BoardHoldOpenRow{rowIdx}StartTime");

            var endPicker = new TimePicker
            {
                Header = "End Time",
                ClockIdentifier = "12HourClock",
            };
            AutomationProperties.SetAutomationId(endPicker, $"BoardHoldOpenRow{rowIdx}EndTime");

            var timeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
            timeRow.Children.Add(startPicker);
            timeRow.Children.Add(endPicker);

            var dayButtons = new ToggleButton[BoardFieldCodec.DayCount];
            var daysRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var relayBoxes = new List<(int Relay, CheckBox Box)>(openableRelays.Count);

            var row = new HoldOpenRowWidgets(rowIdx, beginKey, endKey, daysKey, modBadge, startPicker, endPicker, dayButtons, relayBoxes);

            for (var d = 0; d < BoardFieldCodec.DayCount; d++)
            {
                var dayIdx = d;
                var btn = new ToggleButton
                {
                    Content = DayLabels[dayIdx],
                    MinWidth = 52,
                };
                AutomationProperties.SetAutomationId(btn, $"BoardHoldOpenRow{rowIdx}Day{dayIdx}");
                btn.Click += (_, _) =>
                {
                    if (_isSyncingUi)
                    {
                        return;
                    }

                    var mask = new bool[BoardFieldCodec.DayCount];
                    for (var k = 0; k < BoardFieldCodec.DayCount; k++)
                    {
                        mask[k] = row.DayButtons[k].IsChecked == true;
                    }

                    UpdateDraft(daysKey, BoardFieldCodec.FormatDayMask(mask));
                    UpdateHoldOpenRowBadge(row);
                };

                dayButtons[dayIdx] = btn;
                daysRow.Children.Add(btn);
            }

            var relaysGrid = BuildTwoColumnCheckBoxGrid(
                openableRelays,
                relayLabels,
                [],
                r => $"BoardHoldOpenRow{rowIdx}Relay{r}",
                (r, isChecked) =>
                {
                    if (_isSyncingUi)
                    {
                        return;
                    }

                    var relayKey = $"holdOpenRelay{r}";
                    var bits = BoardFieldCodec.ParseHoldOpenRelayMask(_vm.GetEffectiveValue(relayKey));
                    bits[rowIdx] = isChecked;
                    UpdateDraft(relayKey, BoardFieldCodec.FormatHoldOpenRelayMask(bits));
                    UpdateHoldOpenRowBadge(row);
                },
                relayBoxes);

            startPicker.SelectedTimeChanged += (_, args) =>
            {
                if (_isSyncingUi)
                {
                    return;
                }

                UpdateDraft(beginKey, BoardFieldCodec.FormatHoldTime(args.NewTime));
                UpdateHoldOpenRowBadge(row);
            };

            endPicker.SelectedTimeChanged += (_, args) =>
            {
                if (_isSyncingUi)
                {
                    return;
                }

                UpdateDraft(endKey, BoardFieldCodec.FormatHoldTime(args.NewTime));
                UpdateHoldOpenRowBadge(row);
            };

            clearBtn.Click += (_, _) =>
            {
                _isSyncingUi = true;
                try
                {
                    row.StartPicker.SelectedTime = null;
                    row.EndPicker.SelectedTime = null;
                    foreach (var btn in row.DayButtons)
                    {
                        btn.IsChecked = false;
                    }

                    foreach (var (_, box) in row.RelayBoxes)
                    {
                        box.IsChecked = false;
                    }
                }
                finally
                {
                    _isSyncingUi = false;
                }

                UpdateDraft(beginKey, string.Empty);
                UpdateDraft(endKey, string.Empty);
                UpdateDraft(daysKey, string.Empty);
                foreach (var (r, _) in row.RelayBoxes)
                {
                    var relayKey = $"holdOpenRelay{r}";
                    var bits = BoardFieldCodec.ParseHoldOpenRelayMask(_vm.GetEffectiveValue(relayKey));
                    if (bits[rowIdx])
                    {
                        bits[rowIdx] = false;
                        UpdateDraft(relayKey, BoardFieldCodec.FormatHoldOpenRelayMask(bits));
                    }
                }

                UpdateHoldOpenRowBadge(row);
            };

            var cardBody = new StackPanel { Spacing = 10 };
            cardBody.Children.Add(headerGrid);
            cardBody.Children.Add(timeRow);
            cardBody.Children.Add(CreateStyledTextBlock("Days of Week", "CaptionTextBlockStyle", subtle: true));
            cardBody.Children.Add(daysRow);
            cardBody.Children.Add(CreateStyledTextBlock("Relays Held Open", "CaptionTextBlockStyle", subtle: true));
            cardBody.Children.Add(relaysGrid);

            _holdOpenRows.Add(row);
            HoldOpenPanel.Children.Add(CreateCardBorder(cardBody));
        }
    }

    private void UpdateHoldOpenRowBadge(HoldOpenRowWidgets row)
    {
        var modified = IsFieldModified(row.BeginKey)
            || IsFieldModified(row.EndKey)
            || IsFieldModified(row.DaysKey);
        if (!modified)
        {
            foreach (var (r, _) in row.RelayBoxes)
            {
                if (IsFieldModified($"holdOpenRelay{r}"))
                {
                    modified = true;
                    break;
                }
            }
        }

        row.ModBadge.Visibility = modified ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnClearAllHoldOpenClick(object sender, RoutedEventArgs e)
    {
        _vm.ClearHoldOpen();
        PendingDraftCount = _vm.PendingDraftCount;
        _dirtySections.Add("holdopen");
        EnsureAndSyncSection("holdopen");
    }

    // =========================================================================
    // Section 5: Display
    // =========================================================================

    private void BuildDisplayControls()
    {
        if (DisplayUserLinesPanel is null
            || DisplayInstructionLinesPanel is null
            || DisplayUserLinesPanel.Children.Count > 0)
        {
            return;
        }

        for (var i = 0; i < 8; i++)
        {
            var lineNum = i + 1;
            var key = $"displayLine{lineNum}";
            var title = i < 4
                ? $"User Message Line {lineNum}"
                : $"Instructions Line {lineNum - 4}";

            var headerGrid = new Grid { ColumnSpacing = 8 };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = CreateStyledTextBlock(title, "BodyStrongTextBlockStyle");
            label.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(label, 0);
            headerGrid.Children.Add(label);

            var modBadge = CreateModifiedBadge();
            Grid.SetColumn(modBadge, 1);
            headerGrid.Children.Add(modBadge);

            var countText = CreateStyledTextBlock("0 / 20", "CaptionTextBlockStyle", subtle: true);
            countText.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(countText, 2);
            headerGrid.Children.Add(countText);

            var textBox = new TextBox
            {
                MaxLength = 20,
                PlaceholderText = "Up to 20 characters",
            };
            AutomationProperties.SetAutomationId(textBox, $"BoardDisplayLineBox_{lineNum}");
            var capturedIdx = i;
            textBox.TextChanged += (_, _) =>
            {
                if (_isSyncingUi)
                {
                    return;
                }

                var text = textBox.Text ?? string.Empty;
                UpdateDraft(key, text);
                _eightLineCountTexts[capturedIdx].Text = $"{text.Length} / 20";
                _eightLineModifiedBadges[capturedIdx].Visibility = IsFieldModified(key) ? Visibility.Visible : Visibility.Collapsed;
            };

            var row = new StackPanel { Spacing = 4 };
            row.Children.Add(headerGrid);
            row.Children.Add(textBox);

            if (i < 4)
            {
                DisplayUserLinesPanel.Children.Add(row);
            }
            else
            {
                DisplayInstructionLinesPanel.Children.Add(row);
            }

            _eightLineTextBoxes[i] = textBox;
            _eightLineCountTexts[i] = countText;
            _eightLineModifiedBadges[i] = modBadge;
        }
    }

    private void SyncDisplaySection()
    {
        if (DisplayModeSelectorBar is null
            || DisplayMode2LineItem is null
            || DisplayMode8LineItem is null
            || DisplayTwoLinePanel is null
            || DisplayEightLinePanel is null
            || SystemMessageTextBox is null
            || SystemMessageCountText is null
            || SystemMessageModifiedBadge is null
            || SystemInstructionTextBox is null
            || SystemInstructionCountText is null
            || SystemInstructionModifiedBadge is null)
        {
            return;
        }

        DisplayModeSelectorBar.SelectedItem = _isEightLineDisplay
            ? DisplayMode8LineItem
            : DisplayMode2LineItem;

        DisplayTwoLinePanel.Visibility = _isEightLineDisplay ? Visibility.Collapsed : Visibility.Visible;
        DisplayEightLinePanel.Visibility = _isEightLineDisplay ? Visibility.Visible : Visibility.Collapsed;

        var sysMsg = _vm.GetEffectiveValue("systemMessage");
        SystemMessageTextBox.Text = sysMsg;
        SystemMessageCountText.Text = $"{sysMsg.Length} / 27";
        SystemMessageModifiedBadge.Visibility = IsFieldModified("systemMessage") ? Visibility.Visible : Visibility.Collapsed;

        var sysInst = _vm.GetEffectiveValue("systemInstruction");
        SystemInstructionTextBox.Text = sysInst;
        SystemInstructionCountText.Text = $"{sysInst.Length} / 52";
        SystemInstructionModifiedBadge.Visibility = IsFieldModified("systemInstruction") ? Visibility.Visible : Visibility.Collapsed;

        for (var i = 0; i < 8; i++)
        {
            if (_eightLineTextBoxes[i] is null
                || _eightLineCountTexts[i] is null
                || _eightLineModifiedBadges[i] is null)
            {
                continue;
            }

            var key = $"displayLine{i + 1}";
            var val = _vm.GetEffectiveValue(key);
            _eightLineTextBoxes[i].Text = val;
            _eightLineCountTexts[i].Text = $"{val.Length} / 20";
            _eightLineModifiedBadges[i].Visibility = IsFieldModified(key) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OnDisplayModeSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_isSyncingUi || DisplayTwoLinePanel is null || DisplayEightLinePanel is null)
        {
            return;
        }

        if (sender.SelectedItem is SelectorBarItem { Tag: string tag })
        {
            _isEightLineDisplay = string.Equals(tag, "8line", StringComparison.Ordinal);
            DisplayTwoLinePanel.Visibility = _isEightLineDisplay ? Visibility.Collapsed : Visibility.Visible;
            DisplayEightLinePanel.Visibility = _isEightLineDisplay ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OnTwoLineDisplayTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isSyncingUi)
        {
            return;
        }

        if (SystemMessageTextBox is not null
            && ReferenceEquals(sender, SystemMessageTextBox)
            && SystemMessageCountText is not null
            && SystemMessageModifiedBadge is not null)
        {
            var text = SystemMessageTextBox.Text ?? string.Empty;
            UpdateDraft("systemMessage", text);
            SystemMessageCountText.Text = $"{text.Length} / 27";
            SystemMessageModifiedBadge.Visibility = IsFieldModified("systemMessage") ? Visibility.Visible : Visibility.Collapsed;
        }
        else if (SystemInstructionTextBox is not null
            && ReferenceEquals(sender, SystemInstructionTextBox)
            && SystemInstructionCountText is not null
            && SystemInstructionModifiedBadge is not null)
        {
            var text = SystemInstructionTextBox.Text ?? string.Empty;
            UpdateDraft("systemInstruction", text);
            SystemInstructionCountText.Text = $"{text.Length} / 52";
            SystemInstructionModifiedBadge.Visibility = IsFieldModified("systemInstruction") ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // =========================================================================
    // Section 6: Anti-Pass Back
    // =========================================================================

    private void BuildApbStaticControls()
    {
        if (ApbResyncSlotsGrid is null || ApbScheduleDaysPanel is null)
        {
            return;
        }

        if (ApbResyncSlotsGrid.Children.Count == 0)
        {
            for (var i = 0; i < BoardFieldCodec.ResyncSlotCount; i++)
            {
                var slotNum = i + 1;
                var box = new NumberBox
                {
                    Header = $"Slot {slotNum}",
                    PlaceholderText = "Blank",
                    Minimum = 1,
                    Maximum = 65535,
                    SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                    Value = double.NaN,
                };
                AutomationProperties.SetAutomationId(box, $"BoardApbResyncSlot_{slotNum}");
                box.ValueChanged += (_, _) =>
                {
                    if (_isSyncingUi)
                    {
                        return;
                    }

                    CommitApbResyncSlots();
                };

                Grid.SetColumn(box, i);
                ApbResyncSlotsGrid.Children.Add(box);
                _apbResyncSlotBoxes[i] = box;
            }
        }

        if (ApbScheduleDaysPanel.Children.Count == 0)
        {
            for (var d = 0; d < BoardFieldCodec.DayCount; d++)
            {
                var btn = new ToggleButton
                {
                    Content = DayLabels[d],
                    MinWidth = 52,
                };
                AutomationProperties.SetAutomationId(btn, $"BoardApbScheduleDay_{d}");
                btn.Click += (_, _) =>
                {
                    if (_isSyncingUi)
                    {
                        return;
                    }

                    CommitApbScheduleDays();
                };

                ApbScheduleDaysPanel.Children.Add(btn);
                _apbScheduleDayButtons[d] = btn;
            }
        }
    }

    private void SyncApbSection()
    {
        if (ApbModeComboBox is null
            || ApbModeModifiedBadge is null
            || ApbDetailsPanel is null
            || ApbRelaysInPanel is null
            || ApbRelaysInCountText is null
            || ApbRelaysInModifiedBadge is null
            || ApbRelaysOutPanel is null
            || ApbRelaysOutCountText is null
            || ApbRelaysOutModifiedBadge is null
            || ApbCounterEveryComboBox is null
            || ApbCounterResetNumberBox is null
            || ApbCounterModifiedBadge is null
            || ApbResyncAllToggle is null
            || ApbResyncSlotsContainer is null
            || ApbResyncModifiedBadge is null
            || ApbScheduleEnabledToggle is null
            || ApbScheduleDetailsPanel is null
            || ApbScheduleTimePicker is null
            || ApbScheduleModifiedBadge is null)
        {
            return;
        }

        var mode = _vm.GetEffectiveValue("apbMode");
        if (string.IsNullOrWhiteSpace(mode))
        {
            mode = "Off";
        }

        SelectComboItemByTag(ApbModeComboBox, mode, fallbackIndex: 0);
        ApbModeModifiedBadge.Visibility = IsFieldModified("apbMode") ? Visibility.Visible : Visibility.Collapsed;

        var isApbEnabled = !string.Equals(mode, "Off", StringComparison.OrdinalIgnoreCase);
        ApbDetailsPanel.Visibility = isApbEnabled ? Visibility.Visible : Visibility.Collapsed;

        var openable = RelayHelper.GetOpenableRelays(_vm.OpenableRelays, _vm.Prefs?.Tracker, _vm.SystemFamily);
        var labels = _vm.Prefs?.RelayLabels;
        var sig = BuildRelaySignature(openable, labels);
        if (!string.Equals(_apbRelaysSignature, sig, StringComparison.Ordinal))

        {
            BuildApbRelayCheckBoxes(
                ApbRelaysInPanel,
                _apbRelaysInBoxes,
                openable,
                labels,
                "apbRelaysIn",
                "BoardApbRelayIn",
                ApbRelaysInCountText,
                ApbRelaysInModifiedBadge);

            BuildApbRelayCheckBoxes(
                ApbRelaysOutPanel,
                _apbRelaysOutBoxes,
                openable,
                labels,
                "apbRelaysOut",
                "BoardApbRelayOut",
                ApbRelaysOutCountText,
                ApbRelaysOutModifiedBadge);

            _apbRelaysSignature = sig;
        }

        SyncApbRelayCheckBoxes(_apbRelaysInBoxes, "apbRelaysIn", ApbRelaysInCountText, ApbRelaysInModifiedBadge);
        SyncApbRelayCheckBoxes(_apbRelaysOutBoxes, "apbRelaysOut", ApbRelaysOutCountText, ApbRelaysOutModifiedBadge);

        // Counter Reset
        var counterEvery = _vm.GetEffectiveValue("apbCounterEvery");
        SelectComboItemByTag(ApbCounterEveryComboBox, string.IsNullOrWhiteSpace(counterEvery) ? "Off" : counterEvery, fallbackIndex: 0);

        var counterResetRaw = _vm.GetEffectiveValue("apbCounterReset");
        ApbCounterResetNumberBox.Value = int.TryParse(counterResetRaw, NumberStyles.None, CultureInfo.InvariantCulture, out var resetVal)
            ? resetVal
            : double.NaN;
        UpdateApbCounterBadge();

        // Re-Sync
        var resyncAll = IsYes(_vm.GetEffectiveValue("apbResyncAll"));
        ApbResyncAllToggle.IsOn = resyncAll;
        ApbResyncSlotsContainer.Visibility = resyncAll ? Visibility.Visible : Visibility.Collapsed;

        var slots = BoardFieldCodec.ParseResyncSlots(_vm.GetEffectiveValue("apbResyncList"));
        for (var i = 0; i < BoardFieldCodec.ResyncSlotCount; i++)
        {
            if (_apbResyncSlotBoxes[i] is null)
            {
                continue;
            }

            _apbResyncSlotBoxes[i].Value = int.TryParse(slots[i], NumberStyles.None, CultureInfo.InvariantCulture, out var slotVal)
                ? slotVal
                : double.NaN;
        }

        UpdateApbResyncBadge();

        // Scheduled Re-Sync
        var schedEnabled = IsYes(_vm.GetEffectiveValue("apbScheduleEnabled"));
        ApbScheduleEnabledToggle.IsOn = schedEnabled;
        ApbScheduleDetailsPanel.Visibility = schedEnabled ? Visibility.Visible : Visibility.Collapsed;

        ApbScheduleTimePicker.SelectedTime = BoardFieldCodec.ParseHoldTime(_vm.GetEffectiveValue("apbScheduleTime"));

        var schedDays = BoardFieldCodec.ParseDayMask(_vm.GetEffectiveValue("apbScheduleDays"));
        for (var d = 0; d < BoardFieldCodec.DayCount; d++)
        {
            if (_apbScheduleDayButtons[d] is not null)
            {
                _apbScheduleDayButtons[d].IsChecked = schedDays[d];
            }
        }

        UpdateApbScheduleBadge();
    }

    private void BuildApbRelayCheckBoxes(
        StackPanel host,
        List<(int Relay, CheckBox Box)> list,
        IReadOnlyList<int> openable,
        IReadOnlyDictionary<string, string>? labels,
        string fieldKey,
        string automationPrefix,
        TextBlock countText,
        Border modBadge)
    {
        host.Children.Clear();
        list.Clear();

        foreach (var relay in openable)
        {
            var r = relay;
            var box = new CheckBox
            {
                Content = $"{RelayHelper.GetRelayLabel(r, labels)} (Relay {r})",
            };
            AutomationProperties.SetAutomationId(box, $"{automationPrefix}_{r}");

            void OnChanged()
            {
                if (_isSyncingUi)
                {
                    return;
                }

                var current = list
                    .Where(x => x.Box.IsChecked == true)
                    .Select(x => x.Relay)
                    .Take(BoardFieldCodec.MaxApbRelays)
                    .ToList();
                UpdateDraft(fieldKey, BoardFieldCodec.FormatRelayList(current));
                RefreshApbCapAndSummary(list, fieldKey, countText, modBadge);
            }

            box.Checked += (_, _) => OnChanged();
            box.Unchecked += (_, _) => OnChanged();

            list.Add((r, box));
            host.Children.Add(box);
        }
    }

    private void SyncApbRelayCheckBoxes(
        List<(int Relay, CheckBox Box)> list,
        string fieldKey,
        TextBlock countText,
        Border modBadge)
    {
        var selected = BoardFieldCodec.ParseRelayList(_vm.GetEffectiveValue(fieldKey));
        foreach (var (relay, box) in list)
        {
            box.IsChecked = selected.Contains(relay);
        }

        RefreshApbCapAndSummary(list, fieldKey, countText, modBadge);
    }

    private void RefreshApbCapAndSummary(
        List<(int Relay, CheckBox Box)> list,
        string fieldKey,
        TextBlock countText,
        Border modBadge)
    {
        var checkedCount = list.Count(x => x.Box.IsChecked == true);
        countText.Text = $"{checkedCount} / {BoardFieldCodec.MaxApbRelays}";
        modBadge.Visibility = IsFieldModified(fieldKey) ? Visibility.Visible : Visibility.Collapsed;

        var atCap = checkedCount >= BoardFieldCodec.MaxApbRelays;
        foreach (var (_, cb) in list)
        {
            cb.IsEnabled = cb.IsChecked == true || !atCap;
        }
    }

    private void OnApbModeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi
            || ApbModeComboBox is null
            || ApbModeModifiedBadge is null
            || ApbDetailsPanel is null)
        {
            return;
        }

        try
        {
            var mode = (ApbModeComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "Off";
            UpdateDraft("apbMode", mode);
            ApbModeModifiedBadge.Visibility = IsFieldModified("apbMode") ? Visibility.Visible : Visibility.Collapsed;
            ApbDetailsPanel.Visibility = string.Equals(mode, "Off", StringComparison.OrdinalIgnoreCase)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
        catch (Exception ex)
        {
            UiErrorGuard.Report(ex, "BoardSettingsControl.OnApbModeSelectionChanged");
        }
    }

    private void OnApbCounterEverySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi || ApbCounterEveryComboBox is null)
        {
            return;
        }

        try
        {
            var value = (ApbCounterEveryComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "Off";
            UpdateDraft("apbCounterEvery", value);
            UpdateApbCounterBadge();
        }
        catch (Exception ex)
        {
            UiErrorGuard.Report(ex, "BoardSettingsControl.OnApbCounterEverySelectionChanged");
        }
    }

    private void OnApbCounterResetValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isSyncingUi)
        {
            return;
        }

        var formatted = double.IsNaN(args.NewValue)
            ? string.Empty
            : Math.Clamp((int)Math.Round(args.NewValue), 0, 65535).ToString(CultureInfo.InvariantCulture);
        UpdateDraft("apbCounterReset", formatted);
        UpdateApbCounterBadge();
    }

    private void UpdateApbCounterBadge()
    {
        if (ApbCounterModifiedBadge is null)
        {
            return;
        }

        var modified = IsFieldModified("apbCounterEvery") || IsFieldModified("apbCounterReset");
        ApbCounterModifiedBadge.Visibility = modified ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnApbResyncAllToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi || ApbResyncAllToggle is null || ApbResyncSlotsContainer is null)
        {
            return;
        }

        var isOn = ApbResyncAllToggle.IsOn;
        UpdateDraft("apbResyncAll", isOn ? "Yes" : "No");
        ApbResyncSlotsContainer.Visibility = isOn ? Visibility.Visible : Visibility.Collapsed;

        if (!isOn)
        {
            _isSyncingUi = true;
            try
            {
                foreach (var box in _apbResyncSlotBoxes)
                {
                    if (box is not null)
                    {
                        box.Value = double.NaN;
                    }
                }
            }
            finally
            {
                _isSyncingUi = false;
            }

            UpdateDraft("apbResyncList", string.Empty);
        }

        UpdateApbResyncBadge();
    }

    private void CommitApbResyncSlots()
    {
        var slots = new string[BoardFieldCodec.ResyncSlotCount];
        for (var i = 0; i < BoardFieldCodec.ResyncSlotCount; i++)
        {
            var val = _apbResyncSlotBoxes[i]?.Value ?? double.NaN;
            slots[i] = double.IsNaN(val)
                ? string.Empty
                : Math.Clamp((int)Math.Round(val), 1, 65535).ToString(CultureInfo.InvariantCulture);
        }

        UpdateDraft("apbResyncList", BoardFieldCodec.FormatResyncSlots(slots));
        UpdateApbResyncBadge();
    }

    private void UpdateApbResyncBadge()
    {
        if (ApbResyncModifiedBadge is null)
        {
            return;
        }

        var modified = IsFieldModified("apbResyncAll") || IsFieldModified("apbResyncList");
        ApbResyncModifiedBadge.Visibility = modified ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnApbScheduleEnabledToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi || ApbScheduleEnabledToggle is null || ApbScheduleDetailsPanel is null)
        {
            return;
        }

        var isOn = ApbScheduleEnabledToggle.IsOn;
        UpdateDraft("apbScheduleEnabled", isOn ? "Yes" : "No");
        ApbScheduleDetailsPanel.Visibility = isOn ? Visibility.Visible : Visibility.Collapsed;
        UpdateApbScheduleBadge();
    }

    private void OnApbScheduleTimeChanged(TimePicker sender, TimePickerSelectedValueChangedEventArgs args)
    {
        if (_isSyncingUi)
        {
            return;
        }

        UpdateDraft("apbScheduleTime", BoardFieldCodec.FormatHoldTime(args.NewTime));
        UpdateApbScheduleBadge();
    }

    private void CommitApbScheduleDays()
    {
        var mask = new bool[BoardFieldCodec.DayCount];
        for (var d = 0; d < BoardFieldCodec.DayCount; d++)
        {
            mask[d] = _apbScheduleDayButtons[d]?.IsChecked == true;
        }

        UpdateDraft("apbScheduleDays", BoardFieldCodec.FormatDayMask(mask));
        UpdateApbScheduleBadge();
    }

    private void UpdateApbScheduleBadge()
    {
        if (ApbScheduleModifiedBadge is null)
        {
            return;
        }

        var modified = IsFieldModified("apbScheduleEnabled")
            || IsFieldModified("apbScheduleTime")
            || IsFieldModified("apbScheduleDays");
        ApbScheduleModifiedBadge.Visibility = modified ? Visibility.Visible : Visibility.Collapsed;
    }

    // =========================================================================
    // Section 7: System
    // =========================================================================

    private void BuildSystemReadOnlyControls()
    {
        if (SystemReadOnlyPanel is null || SystemReadOnlyPanel.Children.Count > 0)
        {
            return;
        }

        for (var i = 0; i < SystemReadOnlySpecs.Length; i++)
        {
            var (_, label, _, isSecret) = SystemReadOnlySpecs[i];
            var rowGrid = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 4, 0, 4) };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var keyBlock = CreateStyledTextBlock(label, "BodyStrongTextBlockStyle");
            keyBlock.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(keyBlock, 0);
            rowGrid.Children.Add(keyBlock);

            var valBlock = CreateStyledTextBlock("—", "BodyTextBlockStyle", subtle: true);
            valBlock.IsTextSelectionEnabled = !isSecret;
            valBlock.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(valBlock, 1);
            rowGrid.Children.Add(valBlock);

            _systemReadOnlyValueBlocks[i] = valBlock;
            SystemReadOnlyPanel.Children.Add(rowGrid);
        }
    }

    private void SyncSystemSection()
    {
        if (TalkTimeSecondsNumberBox is null
            || TalkTimePresetComboBox is null
            || TalkTimeModifiedBadge is null
            || OutsideLineDigitComboBox is null
            || OutsideLineModifiedBadge is null)
        {
            return;
        }

        // Talk Time
        var talkSeconds = ParseTalkTimeSeconds(_vm.GetEffectiveValue("talkTime"));
        TalkTimeSecondsNumberBox.Value = talkSeconds.HasValue ? talkSeconds.Value : double.NaN;
        SyncTalkTimePresetCombo(talkSeconds);
        TalkTimeModifiedBadge.Visibility = IsFieldModified("talkTime") ? Visibility.Visible : Visibility.Collapsed;

        // Outside Line Digit
        var digit = _vm.GetEffectiveValue("outsideLineDigit").Trim();
        SelectComboItemByTag(OutsideLineDigitComboBox, digit, fallbackIndex: 0);
        OutsideLineModifiedBadge.Visibility = IsFieldModified("outsideLineDigit") ? Visibility.Visible : Visibility.Collapsed;

        var subtleBrush = Application.Current.Resources.TryGetValue("SubtleTextBrush", out var brushObj)
            && brushObj is Microsoft.UI.Xaml.Media.Brush brush
            ? brush
            : null;

        for (var i = 0; i < SystemReadOnlySpecs.Length; i++)
        {
            var valBlock = _systemReadOnlyValueBlocks[i];
            if (valBlock is null)
            {
                continue;
            }

            var (key, _, isTimestamp, isSecret) = SystemReadOnlySpecs[i];
            var raw = _vm.GetEffectiveValue(key);
            string displayValue;
            if (isSecret)
            {
                displayValue = string.IsNullOrWhiteSpace(raw) ? "—" : "••••";
            }
            else if (isTimestamp)
            {
                displayValue = FormatDownloadStamp(raw);
            }
            else
            {
                displayValue = string.IsNullOrWhiteSpace(raw) ? "—" : raw.Trim();
            }

            valBlock.Text = displayValue;
            if (displayValue == "—" && subtleBrush is not null)
            {
                valBlock.Foreground = subtleBrush;
            }
            else
            {
                valBlock.ClearValue(TextBlock.ForegroundProperty);
            }
        }
    }

    private void SyncTalkTimePresetCombo(int? seconds)
    {
        if (TalkTimePresetComboBox is null)
        {
            return;
        }

        if (!seconds.HasValue)
        {
            SelectComboItemByTag(TalkTimePresetComboBox, "unset", fallbackIndex: TalkTimePresetComboBox.Items.Count - 1);
            return;
        }

        if (Array.IndexOf(TalkTimePresetValues, seconds.Value) >= 0)
        {
            SelectComboItemByTag(TalkTimePresetComboBox, seconds.Value.ToString(CultureInfo.InvariantCulture), fallbackIndex: 0);
        }
        else
        {
            SelectComboItemByTag(TalkTimePresetComboBox, "custom", fallbackIndex: TalkTimePresetComboBox.Items.Count - 2);
        }
    }

    private void OnTalkTimePresetSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi
            || TalkTimePresetComboBox is null
            || TalkTimeSecondsNumberBox is null
            || TalkTimeModifiedBadge is null)
        {
            return;
        }

        var tag = (TalkTimePresetComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
        if (string.Equals(tag, "custom", StringComparison.Ordinal))
        {
            return;
        }

        _isSyncingUi = true;
        try
        {
            if (string.Equals(tag, "unset", StringComparison.Ordinal))
            {
                TalkTimeSecondsNumberBox.Value = double.NaN;
                UpdateDraft("talkTime", string.Empty);
            }
            else if (int.TryParse(tag, NumberStyles.None, CultureInfo.InvariantCulture, out var secs))
            {
                TalkTimeSecondsNumberBox.Value = secs;
                UpdateDraft("talkTime", FormatTalkTimeSeconds(secs));
            }
        }
        catch (Exception ex)
        {
            UiErrorGuard.Report(ex, "BoardSettingsControl.OnTalkTimePresetSelectionChanged");
        }
        finally
        {
            _isSyncingUi = false;
        }

        TalkTimeModifiedBadge.Visibility = IsFieldModified("talkTime") ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnTalkTimeSecondsValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isSyncingUi || TalkTimeModifiedBadge is null)
        {
            return;
        }

        int? secs = double.IsNaN(args.NewValue) ? null : Math.Clamp((int)Math.Round(args.NewValue), 0, 254);
        UpdateDraft("talkTime", FormatTalkTimeSeconds(secs));

        _isSyncingUi = true;
        try
        {
            SyncTalkTimePresetCombo(secs);
        }
        finally
        {
            _isSyncingUi = false;
        }

        TalkTimeModifiedBadge.Visibility = IsFieldModified("talkTime") ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnOutsideLineDigitSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi || OutsideLineDigitComboBox is null || OutsideLineModifiedBadge is null)
        {
            return;
        }

        try
        {
            var tag = (OutsideLineDigitComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
            UpdateDraft("outsideLineDigit", tag);
            OutsideLineModifiedBadge.Visibility = IsFieldModified("outsideLineDigit") ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            UiErrorGuard.Report(ex, "BoardSettingsControl.OnOutsideLineDigitSelectionChanged");
        }
    }

    // =========================================================================
    // Section 8: Relay Settings (Timing, Tones, Entry Range, Flags, Relay Names)
    // =========================================================================

    private void SyncRelaySettingsSection()
    {
        if (RelaySettingsPanel is null)
        {
            return;
        }

        var tracker = _vm.Prefs?.Tracker;
        var relayLabels = _vm.Prefs?.RelayLabels;
        var visibleRelays = RelayHelper.GetTrackerRelays(tracker, _vm.SystemFamily);
        var hasPostal = _vm.HasField("relayPostalSwitch");
        var hasRotary = _vm.HasField("relayRotaryDial9");

        var sigParts = new List<string>(visibleRelays.Count + 2)
        {
            hasPostal ? "P1" : "P0",
            hasRotary ? "R1" : "R0",
        };
        foreach (var relayNum in visibleRelays)
        {
            sigParts.Add($"{relayNum}:{(RelayHelper.IsTrackerCommandRelay(relayNum, tracker, _vm.SystemFamily) ? 1 : 0)}");
        }

        var sig = string.Join('|', sigParts);
        if (_relayCards.Count == 0 || !string.Equals(_relaySettingsSignature, sig, StringComparison.Ordinal))
        {
            BuildRelaySettingsCards(visibleRelays, tracker, hasPostal, hasRotary);
            _relaySettingsSignature = sig;
        }

        foreach (var card in _relayCards)
        {
            var r = card.Relay;
            var labelKey = r.ToString(CultureInfo.InvariantCulture);
            var existingName = relayLabels is not null && relayLabels.TryGetValue(labelKey, out var configured)
                ? configured
                : string.Empty;
            card.NameBox.Text = existingName;

            if (!card.IsEditableRelay)
            {
                continue;
            }

            if (card.TimeBox is not null)
            {
                var timeKey = $"relay{r}Time";
                card.TimeBox.Value = int.TryParse(_vm.GetEffectiveValue(timeKey), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedTime)
                    ? parsedTime
                    : double.NaN;
            }

            if (card.ToneCombos is not null)
            {
                for (var t = 0; t < RelayToneSpecs.Length; t++)
                {
                    var toneKey = $"relay{r}{RelayToneSpecs[t].Suffix}";
                    var toneCombo = card.ToneCombos[t];
                    toneCombo.IsEnabled = _vm.GetField(toneKey)?.Editable ?? true;
                    toneCombo.SelectedIndex = ParseToneDigitIndex(_vm.GetEffectiveValue(toneKey));
                }
            }

            if (card.FromBox is not null)
            {
                card.FromBox.Text = _vm.GetEffectiveValue($"relay{r}EntryCodeRangeFrom");
            }

            if (card.ToBox is not null)
            {
                card.ToBox.Text = _vm.GetEffectiveValue($"relay{r}EntryCodeRangeTo");
            }

            if (card.PostalBox is not null)
            {
                card.PostalBox.IsChecked = GetBitAt(_vm.GetEffectiveValue("relayPostalSwitch"), r);
            }

            if (card.RotaryBox is not null)
            {
                card.RotaryBox.IsChecked = GetBitAt(_vm.GetEffectiveValue("relayRotaryDial9"), r);
            }

            UpdateRelayCardBadge(card);
        }

        RefreshToneClashBanner();
    }

    private void BuildRelaySettingsCards(
        IReadOnlyList<int> visibleRelays,
        GateTrackerDto? tracker,
        bool hasPostal,
        bool hasRotary)
    {
        if (RelaySettingsPanel is null)
        {
            return;
        }

        RelaySettingsPanel.Children.Clear();
        _relayCards.Clear();
        _relayNameBoxes.Clear();
        _relayToneCombos.Clear();

        foreach (var relayNum in visibleRelays)
        {
            var r = relayNum;
            var isCommand = RelayHelper.IsTrackerCommandRelay(r, tracker, _vm.SystemFamily);

            var cardBody = new StackPanel { Spacing = 10 };

            var headerGrid = new Grid { ColumnSpacing = 12 };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var relayTitle = CreateStyledTextBlock($"Relay {r}", "BodyStrongTextBlockStyle");
            relayTitle.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(relayTitle, 0);
            headerGrid.Children.Add(relayTitle);

            var nameBox = new TextBox
            {
                PlaceholderText = $"Custom name for Relay {r} (e.g. Main Gate)",
                MaxLength = _vm.RelayNameMaxLength,
            };
            AutomationProperties.SetAutomationId(nameBox, $"BoardRelayNameBox_{r}");
            Grid.SetColumn(nameBox, 1);
            headerGrid.Children.Add(nameBox);
            _relayNameBoxes[r] = nameBox;

            var modBadge = CreateModifiedBadge();
            modBadge.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(modBadge, 2);
            headerGrid.Children.Add(modBadge);

            cardBody.Children.Add(headerGrid);

            if (r > 2 && !_vm.IsSeries1812)
            {
                var trackerHint = r <= 10
                    ? "Tracker relay (Tracker 2, commanded by Relay 2): strike times are configured at the hardware."
                    : "Tracker relay (Tracker 1, commanded by Relay 1): strike times are configured at the hardware.";
                var noteBlock = CreateStyledTextBlock(trackerHint, "CaptionTextBlockStyle", subtle: true);
                noteBlock.TextWrapping = TextWrapping.Wrap;
                cardBody.Children.Add(noteBlock);
                _relayCards.Add(new RelayCardWidgets(r, false, nameBox, modBadge, null, null, null, null, null, null));
                RelaySettingsPanel.Children.Add(CreateCardBorder(cardBody));
                continue;
            }

            if (isCommand)
            {
                var range = r == 1 ? "11–18" : "3–10";
                var lockNote = CreateStyledTextBlock(
                    $"Locked (Tracker command relay for Relays {range}): strike time is fixed at 00; tone open digits, entry code range, postal switch, and rotary dial 9 belong on Relay 0.",
                    "CaptionTextBlockStyle",
                    subtle: true);
                lockNote.TextWrapping = TextWrapping.Wrap;
                cardBody.Children.Add(lockNote);
                _relayCards.Add(new RelayCardWidgets(r, false, nameBox, modBadge, null, null, null, null, null, null));
                RelaySettingsPanel.Children.Add(CreateCardBorder(cardBody));
                continue;
            }

            var timingGrid = new Grid { ColumnSpacing = 10 };
            for (var c = 0; c < 5; c++)
            {
                timingGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }

            var timeKey = $"relay{r}Time";
            var timeBox = new NumberBox
            {
                Header = "Strike time (s)",
                Minimum = 0,
                Maximum = 99,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                PlaceholderText = "00",
                Value = double.NaN,
            };
            AutomationProperties.SetAutomationId(timeBox, $"BoardRelay{r}TimeBox");
            Grid.SetColumn(timeBox, 0);
            timingGrid.Children.Add(timeBox);

            var toneCombos = new ComboBox[RelayToneSpecs.Length];
            for (var t = 0; t < RelayToneSpecs.Length; t++)
            {
                var (suffix, toneLabel) = RelayToneSpecs[t];
                var toneKey = $"relay{r}{suffix}";
                var toneCombo = new ComboBox
                {
                    Header = toneLabel,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    ItemsSource = ToneDigitChoices,
                };
                AutomationProperties.SetAutomationId(toneCombo, $"BoardRelay{r}{suffix}Combo");
                _relayToneCombos[toneKey] = toneCombo;
                toneCombos[t] = toneCombo;
                Grid.SetColumn(toneCombo, t + 1);
                timingGrid.Children.Add(toneCombo);
            }

            cardBody.Children.Add(timingGrid);

            var bottomGrid = new Grid { ColumnSpacing = 12 };
            bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var fromKey = $"relay{r}EntryCodeRangeFrom";
            var fromBox = new TextBox
            {
                Header = "Entry range from",
                MaxLength = 4,
                PlaceholderText = "0000",
            };
            AutomationProperties.SetAutomationId(fromBox, $"BoardRelay{r}EntryFromBox");
            Grid.SetColumn(fromBox, 0);
            bottomGrid.Children.Add(fromBox);

            var toKey = $"relay{r}EntryCodeRangeTo";
            var toBox = new TextBox
            {
                Header = "Entry range to",
                MaxLength = 4,
                PlaceholderText = "9999",
            };
            AutomationProperties.SetAutomationId(toBox, $"BoardRelay{r}EntryToBox");
            Grid.SetColumn(toBox, 1);
            bottomGrid.Children.Add(toBox);

            CheckBox? postalBox = null;
            if (hasPostal)
            {
                postalBox = new CheckBox
                {
                    Content = "Postal switch",
                    VerticalAlignment = VerticalAlignment.Bottom,
                };
                AutomationProperties.SetAutomationId(postalBox, $"BoardRelay{r}PostalSwitchCheck");
                Grid.SetColumn(postalBox, 2);
                bottomGrid.Children.Add(postalBox);
            }

            CheckBox? rotaryBox = null;
            if (hasRotary)
            {
                rotaryBox = new CheckBox
                {
                    Content = "Rotary dial 9",
                    VerticalAlignment = VerticalAlignment.Bottom,
                };
                AutomationProperties.SetAutomationId(rotaryBox, $"BoardRelay{r}RotaryDial9Check");
                Grid.SetColumn(rotaryBox, 3);
                bottomGrid.Children.Add(rotaryBox);
            }

            var card = new RelayCardWidgets(r, true, nameBox, modBadge, timeBox, toneCombos, fromBox, toBox, postalBox, rotaryBox);

            timeBox.ValueChanged += (_, args) =>
            {
                if (_isSyncingUi)
                {
                    return;
                }

                var formatted = double.IsNaN(args.NewValue)
                    ? string.Empty
                    : Math.Clamp((int)Math.Round(args.NewValue), 0, 99).ToString(CultureInfo.InvariantCulture);
                UpdateDraft(timeKey, formatted);
                UpdateRelayCardBadge(card);
                RefreshToneClashBanner();
            };

            for (var t = 0; t < RelayToneSpecs.Length; t++)
            {
                var toneKey = $"relay{r}{RelayToneSpecs[t].Suffix}";
                var capturedCombo = toneCombos[t];
                capturedCombo.SelectionChanged += (_, _) =>
                {
                    if (_isSyncingUi)
                    {
                        return;
                    }

                    try
                    {
                        var selectedDigit = capturedCombo.SelectedIndex is >= 1 and <= 9
                            ? capturedCombo.SelectedIndex.ToString(CultureInfo.InvariantCulture)
                            : string.Empty;
                        UpdateDraft(toneKey, selectedDigit);
                        UpdateRelayCardBadge(card);
                        RefreshToneClashBanner();
                    }
                    catch (Exception ex)
                    {
                        UiErrorGuard.Report(ex, "BoardSettingsControl.RelayToneSelectionChanged");
                    }
                };
            }

            fromBox.TextChanged += (_, _) =>
            {
                if (_isSyncingUi)
                {
                    return;
                }

                UpdateDraft(fromKey, (fromBox.Text ?? string.Empty).Trim());
                UpdateRelayCardBadge(card);
            };

            toBox.TextChanged += (_, _) =>
            {
                if (_isSyncingUi)
                {
                    return;
                }

                UpdateDraft(toKey, (toBox.Text ?? string.Empty).Trim());
                UpdateRelayCardBadge(card);
            };

            if (postalBox is not null)
            {
                var capturedPostal = postalBox;
                void OnPostalChanged()
                {
                    if (_isSyncingUi)
                    {
                        return;
                    }

                    UpdateDraft("relayPostalSwitch", SetBitAt(_vm.GetEffectiveValue("relayPostalSwitch"), r, capturedPostal.IsChecked == true, 3));
                    UpdateRelayCardBadge(card);
                }

                capturedPostal.Checked += (_, _) => OnPostalChanged();
                capturedPostal.Unchecked += (_, _) => OnPostalChanged();
            }

            if (rotaryBox is not null)
            {
                var capturedRotary = rotaryBox;
                void OnRotaryChanged()
                {
                    if (_isSyncingUi)
                    {
                        return;
                    }

                    UpdateDraft("relayRotaryDial9", SetBitAt(_vm.GetEffectiveValue("relayRotaryDial9"), r, capturedRotary.IsChecked == true, 3));
                    UpdateRelayCardBadge(card);
                }

                capturedRotary.Checked += (_, _) => OnRotaryChanged();
                capturedRotary.Unchecked += (_, _) => OnRotaryChanged();
            }

            cardBody.Children.Add(bottomGrid);
            _relayCards.Add(card);
            RelaySettingsPanel.Children.Add(CreateCardBorder(cardBody));
        }
    }

    private void UpdateRelayCardBadge(RelayCardWidgets card)
    {
        var r = card.Relay;
        var modified = RelayFieldSuffixes.Any(s => IsFieldModified($"relay{r}{s}"))
            || IsFieldModified("relayPostalSwitch")
            || IsFieldModified("relayRotaryDial9");
        card.ModBadge.Visibility = modified ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshToneClashBanner()
    {
        var (clashKeys, clashMessages) = _vm.GetToneClashes();
        var dangerBrush = Application.Current.Resources.TryGetValue("DangerAccentBrush", out var brushObj)
            && brushObj is Microsoft.UI.Xaml.Media.Brush brush
            ? brush
            : null;

        foreach (var (toneKey, combo) in _relayToneCombos)
        {
            if (clashKeys.Contains(toneKey) && dangerBrush is not null)
            {
                combo.BorderBrush = dangerBrush;
            }
            else
            {
                combo.ClearValue(Control.BorderBrushProperty);
            }
        }

        if (ToneClashInfoBar is null)
        {
            return;
        }

        if (clashMessages.Count > 0)
        {
            ToneClashInfoBar.Message = "Each tone-open digit can be used only once: " + string.Join(" · ", clashMessages);
            ToneClashInfoBar.IsOpen = true;
        }
        else
        {
            ToneClashInfoBar.IsOpen = false;
            ToneClashInfoBar.Message = string.Empty;
        }
    }

    private async void OnSaveRelayNamesClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var labels = new Dictionary<string, string>(_vm.Prefs?.RelayLabels ?? new Dictionary<string, string>(), StringComparer.Ordinal);
            foreach (var (relay, box) in _relayNameBoxes)
            {
                var key = relay.ToString(CultureInfo.InvariantCulture);
                var trimmed = (box.Text ?? string.Empty).Trim();
                if (trimmed.Length == 0)
                {
                    labels.Remove(key);
                }
                else
                {
                    labels[key] = trimmed;
                }
            }

            await _vm.SaveRelayLabelsAsync(labels);
            MarkAllSectionsDirty();
            SyncHeaderFromVm();
            SyncCurrentView();
        }, msg => ErrorText = msg, "BoardSettingsControl.OnSaveRelayNamesClick");
    }

    // =========================================================================
    // Section 9: Elevator Reference (ER1-ER8)
    // =========================================================================

    private void SyncElevatorReferenceSection()
    {
        if (ElevatorReferencePanel is null)
        {
            return;
        }

        var availableRefs = new List<int>(8);
        for (var reference = 1; reference <= 8; reference++)
        {
            if (_vm.HasField($"elevator{reference}Elevators") || _vm.HasField($"elevator{reference}Time"))
            {
                availableRefs.Add(reference);
            }
        }

        var sig = string.Join(',', availableRefs);
        if (ElevatorReferencePanel.Children.Count == 0 || !string.Equals(_elevatorRefSignature, sig, StringComparison.Ordinal))
        {
            BuildElevatorReferenceRows(availableRefs);
            _elevatorRefSignature = sig;
        }

        foreach (var row in _elevatorRefRows)
        {
            var elevMask = _vm.GetEffectiveValue(row.ElevKey);
            for (var e = 0; e < 8; e++)
            {
                row.ElevBoxes[e].IsChecked = GetBitAt(elevMask, e);
            }

            row.TimeBox.Value = int.TryParse(_vm.GetEffectiveValue(row.TimeKey), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : double.NaN;
            row.ModBadge.Visibility = (IsFieldModified(row.ElevKey) || IsFieldModified(row.TimeKey))
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private void BuildElevatorReferenceRows(IReadOnlyList<int> availableRefs)
    {
        if (ElevatorReferencePanel is null)
        {
            return;
        }

        ElevatorReferencePanel.Children.Clear();
        _elevatorRefRows.Clear();

        var headerGrid = new Grid { ColumnSpacing = 8 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        for (var e = 0; e < 8; e++)
        {
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        }

        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(132) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var refHdr = CreateStyledTextBlock("Ref", "BodyStrongTextBlockStyle");
        Grid.SetColumn(refHdr, 0);
        headerGrid.Children.Add(refHdr);

        for (var e = 0; e < 8; e++)
        {
            var elevHdr = CreateStyledTextBlock($"E{e + 1}", "BodyStrongTextBlockStyle");
            elevHdr.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(elevHdr, e + 1);
            headerGrid.Children.Add(elevHdr);
        }

        var timeHdr = CreateStyledTextBlock("Floor button (s)", "BodyStrongTextBlockStyle");
        Grid.SetColumn(timeHdr, 9);
        headerGrid.Children.Add(timeHdr);
        ElevatorReferencePanel.Children.Add(headerGrid);

        foreach (var reference in availableRefs)
        {
            var refNum = reference;
            var elevKey = $"elevator{refNum}Elevators";
            var timeKey = $"elevator{refNum}Time";

            var rowGrid = new Grid { ColumnSpacing = 8 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            for (var e = 0; e < 8; e++)
            {
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            }

            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(132) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = CreateStyledTextBlock($"ER{refNum}", "BodyStrongTextBlockStyle");
            label.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(label, 0);
            rowGrid.Children.Add(label);

            var modBadge = CreateModifiedBadge();
            modBadge.VerticalAlignment = VerticalAlignment.Center;
            void UpdateErBadge() =>
                modBadge.Visibility = (IsFieldModified(elevKey) || IsFieldModified(timeKey))
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            var elevBoxes = new CheckBox[8];
            for (var e = 0; e < 8; e++)
            {
                var elevIdx = e;
                var cb = new CheckBox
                {
                    MinWidth = 0,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                AutomationProperties.SetAutomationId(cb, $"BoardER{refNum}Elev{elevIdx + 1}");
                void OnCheckChanged()
                {
                    if (_isSyncingUi)
                    {
                        return;
                    }

                    UpdateDraft(elevKey, SetBitAt(_vm.GetEffectiveValue(elevKey), elevIdx, cb.IsChecked == true, 8));
                    UpdateErBadge();
                }

                cb.Checked += (_, _) => OnCheckChanged();
                cb.Unchecked += (_, _) => OnCheckChanged();
                Grid.SetColumn(cb, elevIdx + 1);
                rowGrid.Children.Add(cb);
                elevBoxes[elevIdx] = cb;
            }

            var timeBox = new NumberBox
            {
                Minimum = 0,
                Maximum = 254,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                PlaceholderText = "0–254",
                Value = double.NaN,
            };
            AutomationProperties.SetAutomationId(timeBox, $"BoardER{refNum}TimeBox");
            timeBox.ValueChanged += (_, args) =>
            {
                if (_isSyncingUi)
                {
                    return;
                }

                var formatted = double.IsNaN(args.NewValue)
                    ? string.Empty
                    : Math.Clamp((int)Math.Round(args.NewValue), 0, 254).ToString(CultureInfo.InvariantCulture);
                UpdateDraft(timeKey, formatted);
                UpdateErBadge();
            };
            Grid.SetColumn(timeBox, 9);
            rowGrid.Children.Add(timeBox);

            Grid.SetColumn(modBadge, 10);
            rowGrid.Children.Add(modBadge);

            _elevatorRefRows.Add(new ElevatorRefRowWidgets(refNum, elevKey, timeKey, elevBoxes, timeBox, modBadge));
            ElevatorReferencePanel.Children.Add(rowGrid);
        }
    }

    private void OnClearElevatorRefClick(object sender, RoutedEventArgs e)
    {
        _vm.ClearElevatorReference();
        PendingDraftCount = _vm.PendingDraftCount;
        _dirtySections.Add("elevator");
        EnsureAndSyncSection("elevator");
    }

    // =========================================================================
    // Section 10: Relay / Elevator
    // =========================================================================

    private void SyncRelayElevatorSection()
    {
        if (RelayElevatorPanel is null)
        {
            return;
        }

        var visibleRelays = RelayHelper.GetTrackerRelays(_vm.Prefs?.Tracker, _vm.SystemFamily);
        var activeRelays = new List<int>(visibleRelays.Count);
        foreach (var relayNum in visibleRelays)
        {
            if (_vm.HasField($"relay{relayNum}Elevators"))
            {
                activeRelays.Add(relayNum);
            }
        }

        var sig = string.Join(',', activeRelays);
        if (RelayElevatorPanel.Children.Count == 0 || !string.Equals(_relayElevatorSignature, sig, StringComparison.Ordinal))
        {
            BuildRelayElevatorRows(activeRelays);
            _relayElevatorSignature = sig;
        }

        var relayLabels = _vm.Prefs?.RelayLabels;
        foreach (var row in _relayElevatorRows)
        {
            var friendly = RelayHelper.GetRelayLabel(row.Relay, relayLabels);
            var displayLabel = string.Equals(friendly, $"Relay {row.Relay}", StringComparison.OrdinalIgnoreCase)
                ? $"Relay {row.Relay}"
                : $"Relay {row.Relay} ({friendly})";
            if (!string.Equals(row.LabelBlock.Text, displayLabel, StringComparison.Ordinal))
            {
                row.LabelBlock.Text = displayLabel;
            }

            var mask = _vm.GetEffectiveValue(row.Key);
            for (var e = 0; e < 8; e++)
            {
                row.ElevBoxes[e].IsChecked = GetBitAt(mask, e);
            }

            row.ModBadge.Visibility = IsFieldModified(row.Key) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void BuildRelayElevatorRows(IReadOnlyList<int> activeRelays)
    {
        if (RelayElevatorPanel is null)
        {
            return;
        }

        RelayElevatorPanel.Children.Clear();
        _relayElevatorRows.Clear();

        var headerGrid = new Grid { ColumnSpacing = 8 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
        for (var e = 0; e < 8; e++)
        {
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        }

        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var relayHdr = CreateStyledTextBlock("Relay", "BodyStrongTextBlockStyle");
        Grid.SetColumn(relayHdr, 0);
        headerGrid.Children.Add(relayHdr);

        for (var e = 0; e < 8; e++)
        {
            var elevHdr = CreateStyledTextBlock($"E{e + 1}", "BodyStrongTextBlockStyle");
            elevHdr.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(elevHdr, e + 1);
            headerGrid.Children.Add(elevHdr);
        }

        RelayElevatorPanel.Children.Add(headerGrid);

        foreach (var relayNum in activeRelays)
        {
            var r = relayNum;
            var key = $"relay{r}Elevators";

            var rowGrid = new Grid { ColumnSpacing = 8 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
            for (var e = 0; e < 8; e++)
            {
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            }

            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var labelBlock = CreateStyledTextBlock($"Relay {r}", "BodyStrongTextBlockStyle");
            labelBlock.TextTrimming = TextTrimming.CharacterEllipsis;
            labelBlock.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(labelBlock, 0);
            rowGrid.Children.Add(labelBlock);

            var modBadge = CreateModifiedBadge();
            modBadge.VerticalAlignment = VerticalAlignment.Center;
            void UpdateRowBadge() =>
                modBadge.Visibility = IsFieldModified(key) ? Visibility.Visible : Visibility.Collapsed;

            var elevBoxes = new CheckBox[8];
            for (var e = 0; e < 8; e++)
            {
                var elevIdx = e;
                var cb = new CheckBox
                {
                    MinWidth = 0,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                AutomationProperties.SetAutomationId(cb, $"BoardRelay{r}Elev{elevIdx + 1}");
                void OnCheckChanged()
                {
                    if (_isSyncingUi)
                    {
                        return;
                    }

                    UpdateDraft(key, SetBitAt(_vm.GetEffectiveValue(key), elevIdx, cb.IsChecked == true, 8));
                    UpdateRowBadge();
                }

                cb.Checked += (_, _) => OnCheckChanged();
                cb.Unchecked += (_, _) => OnCheckChanged();
                Grid.SetColumn(cb, elevIdx + 1);
                rowGrid.Children.Add(cb);
                elevBoxes[elevIdx] = cb;
            }

            Grid.SetColumn(modBadge, 9);
            rowGrid.Children.Add(modBadge);

            _relayElevatorRows.Add(new RelayElevatorRowWidgets(r, key, labelBlock, elevBoxes, modBadge));
            RelayElevatorPanel.Children.Add(rowGrid);
        }
    }

    private void OnClearRelayElevatorClick(object sender, RoutedEventArgs e)
    {
        _vm.ClearRelayElevator();
        PendingDraftCount = _vm.PendingDraftCount;
        _dirtySections.Add("relayelevator");
        EnsureAndSyncSection("relayelevator");
    }

    private static bool GetBitAt(string? mask, int index) =>
        !string.IsNullOrEmpty(mask) && index >= 0 && index < mask.Length && mask[index] == '1';

    private static string SetBitAt(string? current, int index, bool isSet, int length)
    {
        var chars = new char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = GetBitAt(current, i) ? '1' : '0';
        }

        if (index >= 0 && index < length)
        {
            chars[index] = isSet ? '1' : '0';
        }

        return new string(chars);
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
            await _vm.LoadAsync();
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

    private void OnBannerClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.BannerMessage = null;
        BannerText = string.Empty;
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private static string[] CreateDayChoices(int count)
    {
        var days = new string[count];
        for (var i = 0; i < count; i++)
        {
            days[i] = (i + 1).ToString(CultureInfo.InvariantCulture);
        }

        return days;
    }

    private static string[] GetDayChoicesForMonth(int month) =>
        DateTime.DaysInMonth(2024, Math.Clamp(month, 1, 12)) switch
        {
            29 => DayChoices29,
            30 => DayChoices30,
            _ => DayChoices31,
        };

    private static int ParseToneDigitIndex(string? raw)
    {
        var trimmed = raw?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return 0;
        }

        return int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var digit) && digit is >= 1 and <= 9
            ? digit
            : 0;
    }

    private static string BuildRelaySignature(IReadOnlyList<int> relays, IReadOnlyDictionary<string, string>? labels)
    {
        var parts = new string[relays.Count];
        for (var i = 0; i < relays.Count; i++)
        {
            var r = relays[i];
            parts[i] = $"{r}={RelayHelper.GetRelayLabel(r, labels)}";
        }

        return string.Join('|', parts);
    }

    private void UpdateDraft(string key, string value)
    {
        _vm.SetDraftValue(key, value);
        PendingDraftCount = _vm.PendingDraftCount;
    }

    private bool IsFieldModified(string key) => _vm.DraftValues.ContainsKey(key);

    private static bool IsYes(string? value) =>
        string.Equals(value?.Trim(), "Yes", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value?.Trim(), "On", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value?.Trim(), "1", StringComparison.Ordinal)
        || string.Equals(value?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    private static int? ParseTalkTimeSeconds(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        var colon = trimmed.IndexOf(':');
        if (colon >= 0)
        {
            if (int.TryParse(trimmed[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out var mins)
                && int.TryParse(trimmed[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var secs)
                && secs is >= 0 and <= 59)
            {
                var total = (mins * 60) + secs;
                return total is >= 0 and <= 254 ? total : null;
            }

            return null;
        }

        return int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var plainSecs)
            && plainSecs is >= 0 and <= 254
            ? plainSecs
            : null;
    }

    private static string FormatTalkTimeSeconds(int? seconds)
    {
        if (!seconds.HasValue)
        {
            return string.Empty;
        }

        var clamped = Math.Clamp(seconds.Value, 0, 254);
        return string.Create(CultureInfo.InvariantCulture, $"{clamped / 60}:{clamped % 60:D2}");
    }

    private static string FormatDownloadStamp(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "—";
        }

        var trimmed = raw.Trim();
        if (trimmed.EndsWith(" UTC", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4].TrimEnd() + "Z";
        }

        var formatted = TimestampFormatter.FormatLocalDateTime(trimmed);
        return string.IsNullOrWhiteSpace(formatted) ? raw.Trim() : formatted;
    }

    private static void SelectComboItemByTag(ComboBox comboBox, string targetTag, int fallbackIndex)
    {
        for (var i = 0; i < comboBox.Items.Count; i++)
        {
            if (comboBox.Items[i] is ComboBoxItem { Tag: string tag }
                && string.Equals(tag, targetTag, StringComparison.OrdinalIgnoreCase))
            {
                comboBox.SelectedIndex = i;
                return;
            }
        }

        if (fallbackIndex >= 0 && fallbackIndex < comboBox.Items.Count)
        {
            comboBox.SelectedIndex = fallbackIndex;
        }
    }

    private static Grid BuildTwoColumnCheckBoxGrid(
        IReadOnlyList<int> relays,
        IReadOnlyDictionary<string, string>? relayLabels,
        HashSet<int> checkedRelays,
        Func<int, string> automationIdFactory,
        Action<int, bool> onToggle,
        List<(int Relay, CheckBox Box)> outList)
    {
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var rowCount = (relays.Count + 1) / 2;
        for (var r = 0; r < rowCount; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (var i = 0; i < relays.Count; i++)
        {
            var relay = relays[i];
            var box = new CheckBox
            {
                Content = $"{RelayHelper.GetRelayLabel(relay, relayLabels)} (Relay {relay})",
                IsChecked = checkedRelays.Contains(relay),
            };
            AutomationProperties.SetAutomationId(box, automationIdFactory(relay));
            box.Checked += (_, _) => onToggle(relay, true);
            box.Unchecked += (_, _) => onToggle(relay, false);

            Grid.SetRow(box, i / 2);
            Grid.SetColumn(box, i % 2);
            grid.Children.Add(box);
            outList.Add((relay, box));
        }

        return grid;
    }

    private static TextBlock CreateStyledTextBlock(string text, string styleKey, bool subtle = false)
    {
        var tb = new TextBlock { Text = text ?? string.Empty };
        if (Application.Current.Resources.TryGetValue(styleKey, out var styleObj) && styleObj is Style style)
        {
            tb.Style = style;
        }

        if (subtle
            && Application.Current.Resources.TryGetValue("SubtleTextBrush", out var brushObj)
            && brushObj is Microsoft.UI.Xaml.Media.Brush brush)
        {
            tb.Foreground = brush;
        }

        return tb;
    }

    private static Border CreateModifiedBadge()
    {
        var tb = CreateStyledTextBlock("Modified", "CaptionTextBlockStyle");
        if (Application.Current.Resources.TryGetValue("WarningAccentBrush", out var brushObj)
            && brushObj is Microsoft.UI.Xaml.Media.Brush brush)
        {
            tb.Foreground = brush;
        }

        var border = new Border
        {
            Child = tb,
            Visibility = Visibility.Collapsed,
        };
        if (Application.Current.Resources.TryGetValue("StatusBadgeBorderStyle", out var styleObj)
            && styleObj is Style style)
        {
            border.Style = style;
        }

        return border;
    }

    private static Border CreateCardBorder(UIElement child)
    {
        var border = new Border { Child = child };
        if (Application.Current.Resources.TryGetValue("DoorkingCardBorderStyle", out var styleObj)
            && styleObj is Style style)
        {
            border.Style = style;
        }

        return border;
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
