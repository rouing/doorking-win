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
    private static readonly string[] DayLabels = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
    private static readonly string[] MonthLabels = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
    private static readonly string[] HoldOpenRowFieldLabels = ["1", "2", "3", "4", "5", "6", "7", "Hol"];
    private static readonly string[] HoldOpenRowDisplayTitles = ["Row #1", "Row #2", "Row #3", "Row #4", "Row #5", "Row #6", "Row #7", "HOL (Holiday)"];
    private static readonly int[] TalkTimePresetValues = [0, 30, 60, 90, 120, 180, 240, 254];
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

    private string _loadedPhone = string.Empty;
    private string _activeSection = "facility";
    private bool _isSelectorBarVisible = true;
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

    private readonly TextBox[] _eightLineTextBoxes = new TextBox[8];
    private readonly TextBlock[] _eightLineCountTexts = new TextBlock[8];
    private readonly Border[] _eightLineModifiedBadges = new Border[8];

    private readonly NumberBox[] _apbResyncSlotBoxes = new NumberBox[BoardFieldCodec.ResyncSlotCount];
    private readonly ToggleButton[] _apbScheduleDayButtons = new ToggleButton[BoardFieldCodec.DayCount];
    private readonly List<(int Relay, CheckBox Box)> _apbRelaysInBoxes = [];
    private readonly List<(int Relay, CheckBox Box)> _apbRelaysOutBoxes = [];
    private readonly Dictionary<int, TextBox> _relayNameBoxes = [];
    private readonly Dictionary<string, ComboBox> _relayToneCombos = new(StringComparer.Ordinal);

    public BoardSettingsControl()
    {
        _vm = App.CurrentApp.Services.GetRequiredService<BoardSettingsViewModel>();
        InitializeComponent();

        BuildStaticControls();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler<GatePrefsDto>? PrefsUpdated;

    public bool IsSelectorBarVisible
    {
        get => _isSelectorBarVisible;
        private set => SetField(ref _isSelectorBarVisible, value);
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
        SyncFromVm(rebuildDynamicSections: true);
    }

    public void SetExternalSection(string sectionTag, bool hideSelectorBar = true, bool disableInnerScroll = false)
    {
        if (string.IsNullOrWhiteSpace(sectionTag))
        {
            return;
        }

        IsSelectorBarVisible = !hideSelectorBar;
        SectionScrollViewer.VerticalScrollBarVisibility = disableInnerScroll
            ? ScrollBarVisibility.Disabled
            : ScrollBarVisibility.Auto;
        SectionScrollViewer.VerticalScrollMode = disableInnerScroll
            ? ScrollMode.Disabled
            : ScrollMode.Enabled;

        ApplyActiveSection(sectionTag);
    }

    public void UpdateExternalPrefs(GatePrefsDto? prefs)
    {
        if (prefs is null)
        {
            return;
        }

        _vm.Prefs = prefs;
        if (IsLoaded && _vm.AllFields.Count > 0)
        {
            SyncAllSectionsFromVm();
        }
    }

    private void ApplyActiveSection(string tag)
    {
        if (string.Equals(_activeSection, tag, StringComparison.Ordinal))
        {
            return;
        }

        _activeSection = tag;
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

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.PrefsUpdated += OnVmPrefsUpdated;
        SyncFromVm(rebuildDynamicSections: true);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.PrefsUpdated -= OnVmPrefsUpdated;
    }

    private void OnVmPrefsUpdated(object? sender, GatePrefsDto prefs) =>
        UiDispatcherHelper.RunOnUi(
            DispatcherQueue,
            () => PrefsUpdated?.Invoke(this, prefs),
            "BoardSettingsControl.OnVmPrefsUpdated");

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var shouldRebuild = e.PropertyName is nameof(BoardSettingsViewModel.IsLoading)
            or nameof(BoardSettingsViewModel.Prefs)
            or nameof(BoardSettingsViewModel.PulledAt)
            or nameof(BoardSettingsViewModel.SavedAt);
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () => SyncFromVm(rebuildDynamicSections: shouldRebuild), "BoardSettingsControl.SyncFromVm");
    }

    private void BuildStaticControls()
    {
        // Facility Codes: 10 NumberBox inputs in 2-column grid (5 rows)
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

        // Holiday Year ComboBox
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

        // 8-Line Display inputs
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

        // APB Re-Sync 5 NumberBox unit slots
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

        // APB Scheduled Re-Sync 7 Day ToggleButtons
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

    private void SyncFromVm(bool rebuildDynamicSections)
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

        if (rebuildDynamicSections && _vm.AllFields.Count > 0)
        {
            SyncAllSectionsFromVm();
        }
    }

    private void SyncAllSectionsFromVm()
    {
        _isSyncingUi = true;
        try
        {
            SyncFacilitySection();
            RebuildHolidaysSection();
            RebuildSecurityLevelCombo();
            RebuildSecurityTzSection();
            RebuildHoldOpenSection();
            SyncDisplaySection();
            SyncApbSection();
            SyncSystemSection();
            RebuildRelaySettingsSection();
            RebuildElevatorReferenceSection();
            RebuildRelayElevatorSection();
        }
        finally
        {
            _isSyncingUi = false;
        }
    }

    // =========================================================================
    // Section 1: Facility Codes
    // =========================================================================

    private void SyncFacilitySection()
    {
        var enabled = IsYes(_vm.GetEffectiveValue("facilityEnabled"));
        FacilityEnabledToggle.IsOn = enabled;
        FacilityEnabledModifiedBadge.Visibility = IsFieldModified("facilityEnabled") ? Visibility.Visible : Visibility.Collapsed;
        FacilityCodesGridBorder.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;

        for (var i = 0; i < 10; i++)
        {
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
        if (_isSyncingUi)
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
        _isSyncingUi = true;
        try
        {
            SyncFacilitySection();
        }
        finally
        {
            _isSyncingUi = false;
        }
    }

    // =========================================================================
    // Section 2: Holidays
    // =========================================================================

    private void RebuildHolidaysSection()
    {
        var holSec = IsYes(_vm.GetEffectiveValue("holidaysForSecurity"));
        HolidaysForSecurityToggle.IsOn = holSec;
        HolidaysForSecurityModifiedBadge.Visibility = IsFieldModified("holidaysForSecurity") ? Visibility.Visible : Visibility.Collapsed;

        HolidaysPanel.Children.Clear();
        var usHolidays = HolidayHelper.GetUsHolidays(_selectedHolidayYear);

        for (var i = 1; i <= 32; i++)
        {
            var slot = i;
            var key = $"holiday{slot}";
            var effective = _vm.GetEffectiveValue(key);
            var parsed = BoardFieldCodec.ParseMonthDay(effective);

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
            };
            AutomationProperties.SetAutomationId(presetCombo, $"BoardHolidayPreset_{slot}");
            presetCombo.Items.Add(new ComboBoxItem { Content = "— None —", Tag = string.Empty });
            foreach (var h in usHolidays)
            {
                presetCombo.Items.Add(new ComboBoxItem { Content = $"{h.Name} ({h.MonthDay})", Tag = h.MonthDay });
            }

            presetCombo.Items.Add(new ComboBoxItem { Content = "Custom date…", Tag = "custom" });

            var monthCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetAutomationId(monthCombo, $"BoardHolidayMonth_{slot}");
            for (var m = 1; m <= 12; m++)
            {
                monthCombo.Items.Add(new ComboBoxItem { Content = MonthLabels[m - 1], Tag = m });
            }

            var dayCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetAutomationId(dayCombo, $"BoardHolidayDay_{slot}");

            var modBadge = CreateModifiedBadge();
            modBadge.VerticalAlignment = VerticalAlignment.Center;
            modBadge.Visibility = IsFieldModified(key) ? Visibility.Visible : Visibility.Collapsed;

            var rowLocalSync = false;

            void PopulateDaysForMonth(int month, int selectedDay)
            {
                var wasLocalSync = rowLocalSync;
                rowLocalSync = true;
                try
                {
                    var maxDays = DateTime.DaysInMonth(2024, Math.Clamp(month, 1, 12));
                    dayCombo.Items.Clear();
                    for (var d = 1; d <= maxDays; d++)
                    {
                        dayCombo.Items.Add(new ComboBoxItem { Content = d.ToString(CultureInfo.InvariantCulture), Tag = d });
                    }

                    dayCombo.SelectedIndex = Math.Clamp(selectedDay, 1, maxDays) - 1;
                }
                catch (Exception ex)
                {
                    UiErrorGuard.Report(ex, "BoardSettingsControl.PopulateDaysForMonth");
                }
                finally
                {
                    rowLocalSync = wasLocalSync;
                }
            }

            // Initialize selection
            rowLocalSync = true;
            try
            {
                if (parsed is { } md)
                {
                    var matchedIndex = -1;
                    var formatted = BoardFieldCodec.FormatMonthDay(md.Month, md.Day);
                    for (var hIdx = 0; hIdx < usHolidays.Count; hIdx++)
                    {
                        if (string.Equals(usHolidays[hIdx].MonthDay, formatted, StringComparison.Ordinal))
                        {
                            matchedIndex = hIdx + 1;
                            break;
                        }
                    }

                    presetCombo.SelectedIndex = matchedIndex >= 0 ? matchedIndex : presetCombo.Items.Count - 1;
                    monthCombo.SelectedIndex = md.Month - 1;
                    PopulateDaysForMonth(md.Month, md.Day);
                    monthCombo.Visibility = Visibility.Visible;
                    dayCombo.Visibility = Visibility.Visible;
                }
                else
                {
                    presetCombo.SelectedIndex = 0;
                    monthCombo.SelectedIndex = 0;
                    PopulateDaysForMonth(1, 1);
                    monthCombo.Visibility = Visibility.Collapsed;
                    dayCombo.Visibility = Visibility.Collapsed;
                }
            }
            finally
            {
                rowLocalSync = false;
            }

            presetCombo.SelectionChanged += (_, _) =>
            {
                if (_isSyncingUi || rowLocalSync)
                {
                    return;
                }

                rowLocalSync = true;
                try
                {
                    var tag = (presetCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
                    if (string.IsNullOrEmpty(tag))
                    {
                        monthCombo.Visibility = Visibility.Collapsed;
                        dayCombo.Visibility = Visibility.Collapsed;
                        UpdateDraft(key, string.Empty);
                    }
                    else if (string.Equals(tag, "custom", StringComparison.Ordinal))
                    {
                        monthCombo.Visibility = Visibility.Visible;
                        dayCombo.Visibility = Visibility.Visible;
                        var m = (monthCombo.SelectedItem as ComboBoxItem)?.Tag is int mv ? mv : 1;
                        var d = (dayCombo.SelectedItem as ComboBoxItem)?.Tag is int dv ? dv : 1;
                        UpdateDraft(key, BoardFieldCodec.FormatMonthDay(m, d));
                    }
                    else if (BoardFieldCodec.ParseMonthDay(tag) is { } presetMd)
                    {
                        monthCombo.Visibility = Visibility.Visible;
                        dayCombo.Visibility = Visibility.Visible;
                        monthCombo.SelectedIndex = presetMd.Month - 1;
                        PopulateDaysForMonth(presetMd.Month, presetMd.Day);
                        UpdateDraft(key, BoardFieldCodec.FormatMonthDay(presetMd.Month, presetMd.Day));
                    }

                    modBadge.Visibility = IsFieldModified(key) ? Visibility.Visible : Visibility.Collapsed;
                }
                catch (Exception ex)
                {
                    UiErrorGuard.Report(ex, "BoardSettingsControl.HolidayPresetChanged");
                }
                finally
                {
                    rowLocalSync = false;
                }
            };

            void OnMonthOrDayChanged(bool repopulateDays)
            {
                if (_isSyncingUi || rowLocalSync)
                {
                    return;
                }

                rowLocalSync = true;
                try
                {
                    var m = (monthCombo.SelectedItem as ComboBoxItem)?.Tag is int mv ? mv : 1;
                    var currentDay = (dayCombo.SelectedItem as ComboBoxItem)?.Tag is int dv ? dv : 1;
                    if (repopulateDays)
                    {
                        PopulateDaysForMonth(m, currentDay);
                        currentDay = (dayCombo.SelectedItem as ComboBoxItem)?.Tag is int clamped ? clamped : 1;
                    }

                    var formatted = BoardFieldCodec.FormatMonthDay(m, currentDay);
                    UpdateDraft(key, formatted);

                    var matchedIndex = -1;
                    for (var hIdx = 0; hIdx < usHolidays.Count; hIdx++)
                    {
                        if (string.Equals(usHolidays[hIdx].MonthDay, formatted, StringComparison.Ordinal))
                        {
                            matchedIndex = hIdx + 1;
                            break;
                        }
                    }

                    presetCombo.SelectedIndex = matchedIndex >= 0 ? matchedIndex : presetCombo.Items.Count - 1;
                    modBadge.Visibility = IsFieldModified(key) ? Visibility.Visible : Visibility.Collapsed;
                }
                catch (Exception ex)
                {
                    UiErrorGuard.Report(ex, "BoardSettingsControl.HolidayDateChanged");
                }
                finally
                {
                    rowLocalSync = false;
                }
            }

            monthCombo.SelectionChanged += (_, _) => OnMonthOrDayChanged(repopulateDays: true);
            dayCombo.SelectionChanged += (_, _) => OnMonthOrDayChanged(repopulateDays: false);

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

    private void OnHolidaysForSecurityToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi)
        {
            return;
        }

        UpdateDraft("holidaysForSecurity", HolidaysForSecurityToggle.IsOn ? "Yes" : "No");
        HolidaysForSecurityModifiedBadge.Visibility = IsFieldModified("holidaysForSecurity") ? Visibility.Visible : Visibility.Collapsed;

        // Immediately update Security TZ4 label to HOL
        _isSyncingUi = true;
        try
        {
            RebuildSecurityTzSection();
        }
        finally
        {
            _isSyncingUi = false;
        }
    }

    private void OnHolidayYearSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi)
        {
            return;
        }

        try
        {
            if ((HolidayYearComboBox.SelectedItem as ComboBoxItem)?.Tag is int year && year != _selectedHolidayYear)
            {
                _selectedHolidayYear = year;
                _isSyncingUi = true;
                try
                {
                    RebuildHolidaysSection();
                }
                finally
                {
                    _isSyncingUi = false;
                }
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
        _isSyncingUi = true;
        try
        {
            RebuildHolidaysSection();
        }
        finally
        {
            _isSyncingUi = false;
        }
    }

    private void OnClearHolidaysClick(object sender, RoutedEventArgs e)
    {
        _vm.ClearHolidays();
        PendingDraftCount = _vm.PendingDraftCount;
        _isSyncingUi = true;
        try
        {
            RebuildHolidaysSection();
        }
        finally
        {
            _isSyncingUi = false;
        }
    }

    // =========================================================================
    // Section 3: Security Levels
    // =========================================================================

    private void RebuildSecurityLevelCombo()
    {
        SecurityLevelComboBox.Items.Clear();
        var selectedIdx = 0;

        for (var level = 2; level <= 30; level++)
        {
            var activeCount = CountActiveTimeZones(level);
            var label = activeCount > 0
                ? string.Create(CultureInfo.CurrentCulture, $"Level {level:D2} · {activeCount} active")
                : string.Create(CultureInfo.CurrentCulture, $"Level {level:D2}");

            SecurityLevelComboBox.Items.Add(new ComboBoxItem
            {
                Content = label,
                Tag = level,
            });

            if (level == _selectedSecurityLevel)
            {
                selectedIdx = level - 2;
            }
        }

        SecurityLevelComboBox.SelectedIndex = selectedIdx;
    }

    private void RefreshSecurityLevelComboLabel(int level)
    {
        var idx = level - 2;
        if (idx < 0 || idx >= SecurityLevelComboBox.Items.Count)
        {
            return;
        }

        if (SecurityLevelComboBox.Items[idx] is ComboBoxItem item)
        {
            var activeCount = CountActiveTimeZones(level);
            item.Content = activeCount > 0
                ? string.Create(CultureInfo.CurrentCulture, $"Level {level:D2} · {activeCount} active")
                : string.Create(CultureInfo.CurrentCulture, $"Level {level:D2}");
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

    private void RebuildSecurityTzSection()
    {
        SecurityTzPanel.Children.Clear();

        var level = _selectedSecurityLevel;
        var holidaysForSecurity = IsYes(_vm.GetEffectiveValue("holidaysForSecurity"));
        var openableRelays = RelayHelper.GetOpenableRelays(_vm.Prefs?.Tracker);
        var relayLabels = _vm.Prefs?.RelayLabels;

        for (var tz = 1; tz <= 4; tz++)
        {
            var tzNum = tz;
            var prefix = $"sec{level}tz{tzNum}";
            var beginKey = $"{prefix}Begin";
            var endKey = $"{prefix}End";
            var daysKey = $"{prefix}Days";
            var relaysKey = $"{prefix}Relays";

            var tzTitle = tzNum == 4 && holidaysForSecurity
                ? "HOL (Holiday Time Zone)"
                : $"Time Zone {tzNum} (TZ{tzNum})";

            var modBadge = CreateModifiedBadge();
            void UpdateTzBadge()
            {
                var modified = IsFieldModified(beginKey)
                    || IsFieldModified(endKey)
                    || IsFieldModified(daysKey)
                    || IsFieldModified(relaysKey);
                modBadge.Visibility = modified ? Visibility.Visible : Visibility.Collapsed;
                RefreshSecurityLevelComboLabel(level);
            }

            var headerGrid = new Grid { ColumnSpacing = 8 };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleText = CreateStyledTextBlock(tzTitle, "BodyStrongTextBlockStyle");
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

            // Start & End TimePickers
            var startPicker = new TimePicker
            {
                Header = "Start Time",
                ClockIdentifier = "12HourClock",
                SelectedTime = BoardFieldCodec.ParseHoldTime(_vm.GetEffectiveValue(beginKey)),
            };
            AutomationProperties.SetAutomationId(startPicker, $"BoardSecTz{tzNum}StartTime");

            var endPicker = new TimePicker
            {
                Header = "End Time",
                ClockIdentifier = "12HourClock",
                SelectedTime = BoardFieldCodec.ParseHoldTime(_vm.GetEffectiveValue(endKey)),
            };
            AutomationProperties.SetAutomationId(endPicker, $"BoardSecTz{tzNum}EndTime");

            var timeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
            timeRow.Children.Add(startPicker);
            timeRow.Children.Add(endPicker);

            // 7 Day ToggleButtons
            var currentDays = BoardFieldCodec.ParseDayMask(_vm.GetEffectiveValue(daysKey));
            var dayButtons = new ToggleButton[BoardFieldCodec.DayCount];
            var daysRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            for (var d = 0; d < BoardFieldCodec.DayCount; d++)
            {
                var dayIdx = d;
                var btn = new ToggleButton
                {
                    Content = DayLabels[dayIdx],
                    IsChecked = currentDays[dayIdx],
                    MinWidth = 52,
                };
                AutomationProperties.SetAutomationId(btn, $"BoardSecTz{tzNum}Day{dayIdx}");
                btn.Click += (_, _) =>
                {
                    if (_isSyncingUi)
                    {
                        return;
                    }

                    var mask = new bool[BoardFieldCodec.DayCount];
                    for (var k = 0; k < BoardFieldCodec.DayCount; k++)
                    {
                        mask[k] = dayButtons[k].IsChecked == true;
                    }

                    UpdateDraft(daysKey, BoardFieldCodec.FormatDayMask(mask));
                    UpdateTzBadge();
                };

                dayButtons[dayIdx] = btn;
                daysRow.Children.Add(btn);
            }

            // Openable Relays CheckBoxes
            var activeRelays = BoardFieldCodec.ParseRelayMask(_vm.GetEffectiveValue(relaysKey));
            var relayBoxes = new List<(int Relay, CheckBox Box)>(openableRelays.Count);
            var relaysGrid = BuildTwoColumnCheckBoxGrid(
                openableRelays,
                relayLabels,
                activeRelays,
                r => $"BoardSecTz{tzNum}Relay{r}",
                (r, isChecked) =>
                {
                    if (_isSyncingUi)
                    {
                        return;
                    }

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
                    UpdateTzBadge();
                },
                relayBoxes);

            startPicker.SelectedTimeChanged += (_, args) =>
            {
                if (_isSyncingUi)
                {
                    return;
                }

                UpdateDraft(beginKey, BoardFieldCodec.FormatHoldTime(args.NewTime));
                UpdateTzBadge();
            };

            endPicker.SelectedTimeChanged += (_, args) =>
            {
                if (_isSyncingUi)
                {
                    return;
                }

                UpdateDraft(endKey, BoardFieldCodec.FormatHoldTime(args.NewTime));
                UpdateTzBadge();
            };

            clearBtn.Click += (_, _) =>
            {
                _isSyncingUi = true;
                try
                {
                    startPicker.SelectedTime = null;
                    endPicker.SelectedTime = null;
                    foreach (var btn in dayButtons)
                    {
                        btn.IsChecked = false;
                    }

                    foreach (var (_, box) in relayBoxes)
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
                UpdateDraft(relaysKey, BoardFieldCodec.FormatRelayMask(null));
                UpdateTzBadge();
            };

            UpdateTzBadge();

            var cardBody = new StackPanel { Spacing = 10 };
            cardBody.Children.Add(headerGrid);
            cardBody.Children.Add(timeRow);
            cardBody.Children.Add(CreateStyledTextBlock("Days of Week", "CaptionTextBlockStyle", subtle: true));
            cardBody.Children.Add(daysRow);
            cardBody.Children.Add(CreateStyledTextBlock("Permitted Relays", "CaptionTextBlockStyle", subtle: true));
            cardBody.Children.Add(relaysGrid);

            SecurityTzPanel.Children.Add(CreateCardBorder(cardBody));
        }
    }

    private void OnSecurityLevelSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi)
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
                    RebuildSecurityTzSection();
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

    private void RebuildHoldOpenSection()
    {
        HoldOpenPanel.Children.Clear();

        var openableRelays = RelayHelper.GetOpenableRelays(_vm.Prefs?.Tracker);
        var relayLabels = _vm.Prefs?.RelayLabels;

        for (var i = 0; i < BoardFieldCodec.HoldOpenRowCount; i++)
        {
            var rowIdx = i;
            var fieldLabel = HoldOpenRowFieldLabels[rowIdx];
            var beginKey = $"holdOpen{fieldLabel}Begin";
            var endKey = $"holdOpen{fieldLabel}End";
            var daysKey = $"holdOpen{fieldLabel}Days";

            var modBadge = CreateModifiedBadge();
            void UpdateRowBadge()
            {
                var modified = IsFieldModified(beginKey)
                    || IsFieldModified(endKey)
                    || IsFieldModified(daysKey);
                if (!modified)
                {
                    foreach (var r in openableRelays)
                    {
                        if (IsFieldModified($"holdOpenRelay{r}"))
                        {
                            modified = true;
                            break;
                        }
                    }
                }

                modBadge.Visibility = modified ? Visibility.Visible : Visibility.Collapsed;
            }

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
                SelectedTime = BoardFieldCodec.ParseHoldTime(_vm.GetEffectiveValue(beginKey)),
            };
            AutomationProperties.SetAutomationId(startPicker, $"BoardHoldOpenRow{rowIdx}StartTime");

            var endPicker = new TimePicker
            {
                Header = "End Time",
                ClockIdentifier = "12HourClock",
                SelectedTime = BoardFieldCodec.ParseHoldTime(_vm.GetEffectiveValue(endKey)),
            };
            AutomationProperties.SetAutomationId(endPicker, $"BoardHoldOpenRow{rowIdx}EndTime");

            var timeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
            timeRow.Children.Add(startPicker);
            timeRow.Children.Add(endPicker);

            // 7 Day ToggleButtons
            var currentDays = BoardFieldCodec.ParseDayMask(_vm.GetEffectiveValue(daysKey));
            var dayButtons = new ToggleButton[BoardFieldCodec.DayCount];
            var daysRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            for (var d = 0; d < BoardFieldCodec.DayCount; d++)
            {
                var dayIdx = d;
                var btn = new ToggleButton
                {
                    Content = DayLabels[dayIdx],
                    IsChecked = currentDays[dayIdx],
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
                        mask[k] = dayButtons[k].IsChecked == true;
                    }

                    UpdateDraft(daysKey, BoardFieldCodec.FormatDayMask(mask));
                    UpdateRowBadge();
                };

                dayButtons[dayIdx] = btn;
                daysRow.Children.Add(btn);
            }

            // Openable Relays CheckBoxes wired to holdOpenRelay{r} bit rowIdx
            var activeRelays = new HashSet<int>();
            foreach (var r in openableRelays)
            {
                var bits = BoardFieldCodec.ParseHoldOpenRelayMask(_vm.GetEffectiveValue($"holdOpenRelay{r}"));
                if (bits[rowIdx])
                {
                    activeRelays.Add(r);
                }
            }

            var relayBoxes = new List<(int Relay, CheckBox Box)>(openableRelays.Count);
            var relaysGrid = BuildTwoColumnCheckBoxGrid(
                openableRelays,
                relayLabels,
                activeRelays,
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
                    UpdateRowBadge();
                },
                relayBoxes);

            startPicker.SelectedTimeChanged += (_, args) =>
            {
                if (_isSyncingUi)
                {
                    return;
                }

                UpdateDraft(beginKey, BoardFieldCodec.FormatHoldTime(args.NewTime));
                UpdateRowBadge();
            };

            endPicker.SelectedTimeChanged += (_, args) =>
            {
                if (_isSyncingUi)
                {
                    return;
                }

                UpdateDraft(endKey, BoardFieldCodec.FormatHoldTime(args.NewTime));
                UpdateRowBadge();
            };

            clearBtn.Click += (_, _) =>
            {
                _isSyncingUi = true;
                try
                {
                    startPicker.SelectedTime = null;
                    endPicker.SelectedTime = null;
                    foreach (var btn in dayButtons)
                    {
                        btn.IsChecked = false;
                    }

                    foreach (var (_, box) in relayBoxes)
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
                foreach (var r in openableRelays)
                {
                    var relayKey = $"holdOpenRelay{r}";
                    var bits = BoardFieldCodec.ParseHoldOpenRelayMask(_vm.GetEffectiveValue(relayKey));
                    if (bits[rowIdx])
                    {
                        bits[rowIdx] = false;
                        UpdateDraft(relayKey, BoardFieldCodec.FormatHoldOpenRelayMask(bits));
                    }
                }

                UpdateRowBadge();
            };

            UpdateRowBadge();

            var cardBody = new StackPanel { Spacing = 10 };
            cardBody.Children.Add(headerGrid);
            cardBody.Children.Add(timeRow);
            cardBody.Children.Add(CreateStyledTextBlock("Days of Week", "CaptionTextBlockStyle", subtle: true));
            cardBody.Children.Add(daysRow);
            cardBody.Children.Add(CreateStyledTextBlock("Relays Held Open", "CaptionTextBlockStyle", subtle: true));
            cardBody.Children.Add(relaysGrid);

            HoldOpenPanel.Children.Add(CreateCardBorder(cardBody));
        }
    }

    private void OnClearAllHoldOpenClick(object sender, RoutedEventArgs e)
    {
        _vm.ClearHoldOpen();
        PendingDraftCount = _vm.PendingDraftCount;
        _isSyncingUi = true;
        try
        {
            RebuildHoldOpenSection();
        }
        finally
        {
            _isSyncingUi = false;
        }
    }

    // =========================================================================
    // Section 5: Display
    // =========================================================================

    private void SyncDisplaySection()
    {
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
            var key = $"displayLine{i + 1}";
            var val = _vm.GetEffectiveValue(key);
            _eightLineTextBoxes[i].Text = val;
            _eightLineCountTexts[i].Text = $"{val.Length} / 20";
            _eightLineModifiedBadges[i].Visibility = IsFieldModified(key) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OnDisplayModeSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_isSyncingUi)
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

        if (ReferenceEquals(sender, SystemMessageTextBox))
        {
            var text = SystemMessageTextBox.Text ?? string.Empty;
            UpdateDraft("systemMessage", text);
            SystemMessageCountText.Text = $"{text.Length} / 27";
            SystemMessageModifiedBadge.Visibility = IsFieldModified("systemMessage") ? Visibility.Visible : Visibility.Collapsed;
        }
        else if (ReferenceEquals(sender, SystemInstructionTextBox))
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

    private void SyncApbSection()
    {
        var mode = _vm.GetEffectiveValue("apbMode");
        if (string.IsNullOrWhiteSpace(mode))
        {
            mode = "Off";
        }

        SelectComboItemByTag(ApbModeComboBox, mode, fallbackIndex: 0);
        ApbModeModifiedBadge.Visibility = IsFieldModified("apbMode") ? Visibility.Visible : Visibility.Collapsed;

        var isApbEnabled = !string.Equals(mode, "Off", StringComparison.OrdinalIgnoreCase);
        ApbDetailsPanel.Visibility = isApbEnabled ? Visibility.Visible : Visibility.Collapsed;

        // Entry & Exit Relays
        RebuildApbRelayCheckBoxes(
            ApbRelaysInPanel,
            _apbRelaysInBoxes,
            "apbRelaysIn",
            "BoardApbRelayIn",
            ApbRelaysInCountText,
            ApbRelaysInModifiedBadge);

        RebuildApbRelayCheckBoxes(
            ApbRelaysOutPanel,
            _apbRelaysOutBoxes,
            "apbRelaysOut",
            "BoardApbRelayOut",
            ApbRelaysOutCountText,
            ApbRelaysOutModifiedBadge);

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
            _apbScheduleDayButtons[d].IsChecked = schedDays[d];
        }

        UpdateApbScheduleBadge();
    }

    private void RebuildApbRelayCheckBoxes(
        StackPanel host,
        List<(int Relay, CheckBox Box)> list,
        string fieldKey,
        string automationPrefix,
        TextBlock countText,
        Border modBadge)
    {
        host.Children.Clear();
        list.Clear();

        var openable = RelayHelper.GetOpenableRelays(_vm.Prefs?.Tracker);
        var labels = _vm.Prefs?.RelayLabels;
        var selected = BoardFieldCodec.ParseRelayList(_vm.GetEffectiveValue(fieldKey));

        void RefreshCapAndSummary()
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

        foreach (var relay in openable)
        {
            var r = relay;
            var box = new CheckBox
            {
                Content = $"{RelayHelper.GetRelayLabel(r, labels)} (Relay {r})",
                IsChecked = selected.Contains(r),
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
                RefreshCapAndSummary();
            }

            box.Checked += (_, _) => OnChanged();
            box.Unchecked += (_, _) => OnChanged();

            list.Add((r, box));
            host.Children.Add(box);
        }

        RefreshCapAndSummary();
    }

    private void OnApbModeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi)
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
        if (_isSyncingUi)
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
        var modified = IsFieldModified("apbCounterEvery") || IsFieldModified("apbCounterReset");
        ApbCounterModifiedBadge.Visibility = modified ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnApbResyncAllToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi)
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
                    box.Value = double.NaN;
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
            var val = _apbResyncSlotBoxes[i].Value;
            slots[i] = double.IsNaN(val)
                ? string.Empty
                : Math.Clamp((int)Math.Round(val), 1, 65535).ToString(CultureInfo.InvariantCulture);
        }

        UpdateDraft("apbResyncList", BoardFieldCodec.FormatResyncSlots(slots));
        UpdateApbResyncBadge();
    }

    private void UpdateApbResyncBadge()
    {
        var modified = IsFieldModified("apbResyncAll") || IsFieldModified("apbResyncList");
        ApbResyncModifiedBadge.Visibility = modified ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnApbScheduleEnabledToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi)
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
            mask[d] = _apbScheduleDayButtons[d].IsChecked == true;
        }

        UpdateDraft("apbScheduleDays", BoardFieldCodec.FormatDayMask(mask));
        UpdateApbScheduleBadge();
    }

    private void UpdateApbScheduleBadge()
    {
        var modified = IsFieldModified("apbScheduleEnabled")
            || IsFieldModified("apbScheduleTime")
            || IsFieldModified("apbScheduleDays");
        ApbScheduleModifiedBadge.Visibility = modified ? Visibility.Visible : Visibility.Collapsed;
    }

    // =========================================================================
    // Section 7: System
    // =========================================================================

    private void SyncSystemSection()
    {
        // Talk Time
        var talkSeconds = ParseTalkTimeSeconds(_vm.GetEffectiveValue("talkTime"));
        TalkTimeSecondsNumberBox.Value = talkSeconds.HasValue ? talkSeconds.Value : double.NaN;
        SyncTalkTimePresetCombo(talkSeconds);
        TalkTimeModifiedBadge.Visibility = IsFieldModified("talkTime") ? Visibility.Visible : Visibility.Collapsed;

        // Outside Line Digit
        var digit = _vm.GetEffectiveValue("outsideLineDigit").Trim();
        SelectComboItemByTag(OutsideLineDigitComboBox, digit, fallbackIndex: 0);
        OutsideLineModifiedBadge.Visibility = IsFieldModified("outsideLineDigit") ? Visibility.Visible : Visibility.Collapsed;

        // Read-only hardware fields
        SystemReadOnlyPanel.Children.Clear();
        foreach (var (key, label, isTimestamp, isSecret) in SystemReadOnlySpecs)
        {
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

            var rowGrid = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 4, 0, 4) };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var keyBlock = CreateStyledTextBlock(label, "BodyStrongTextBlockStyle");
            keyBlock.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(keyBlock, 0);
            rowGrid.Children.Add(keyBlock);

            var valBlock = CreateStyledTextBlock(displayValue, "BodyTextBlockStyle", subtle: displayValue == "—");
            valBlock.IsTextSelectionEnabled = !isSecret;
            valBlock.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(valBlock, 1);
            rowGrid.Children.Add(valBlock);

            SystemReadOnlyPanel.Children.Add(rowGrid);
        }
    }

    private void SyncTalkTimePresetCombo(int? seconds)
    {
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
        if (_isSyncingUi)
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
        if (_isSyncingUi)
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
        if (_isSyncingUi)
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

    private void RebuildRelaySettingsSection()
    {
        RelaySettingsPanel.Children.Clear();
        _relayNameBoxes.Clear();
        _relayToneCombos.Clear();

        var tracker = _vm.Prefs?.Tracker;
        var relayLabels = _vm.Prefs?.RelayLabels;
        var visibleRelays = RelayHelper.GetTrackerRelays(tracker);

        foreach (var relayNum in visibleRelays)
        {
            var r = relayNum;
            var isCommand = RelayHelper.IsTrackerCommandRelay(r, tracker);
            var labelKey = r.ToString(CultureInfo.InvariantCulture);
            var existingName = relayLabels is not null && relayLabels.TryGetValue(labelKey, out var configured)
                ? configured
                : string.Empty;

            var cardBody = new StackPanel { Spacing = 10 };

            // Header row: Relay N + Inline Relay Name box + Modified / Locked badge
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
                Text = existingName,
                MaxLength = 40,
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

            if (r > 2)
            {
                var trackerHint = r <= 10
                    ? "Tracker relay (Tracker 2, commanded by Relay 2): strike times are configured at the hardware."
                    : "Tracker relay (Tracker 1, commanded by Relay 1): strike times are configured at the hardware.";
                var noteBlock = CreateStyledTextBlock(trackerHint, "CaptionTextBlockStyle", subtle: true);
                noteBlock.TextWrapping = TextWrapping.Wrap;
                cardBody.Children.Add(noteBlock);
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
                RelaySettingsPanel.Children.Add(CreateCardBorder(cardBody));
                continue;
            }

            string[] relayFieldSuffixes =
            [
                "Time",
                "ToneMomentary",
                "ToneHold",
                "ToneRelease",
                "ToneHold1Hr",
                "EntryCodeRangeFrom",
                "EntryCodeRangeTo",
            ];

            void UpdateRelayRowBadge()
            {
                var modified = relayFieldSuffixes.Any(s => IsFieldModified($"relay{r}{s}"))
                    || IsFieldModified("relayPostalSwitch")
                    || IsFieldModified("relayRotaryDial9");
                modBadge.Visibility = modified ? Visibility.Visible : Visibility.Collapsed;
                RefreshToneClashBanner();
            }

            // Row 1: Strike time + 4 Tone open fields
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
                Value = int.TryParse(_vm.GetEffectiveValue(timeKey), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedTime)
                    ? parsedTime
                    : double.NaN,
            };
            AutomationProperties.SetAutomationId(timeBox, $"BoardRelay{r}TimeBox");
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
                UpdateRelayRowBadge();
            };
            Grid.SetColumn(timeBox, 0);
            timingGrid.Children.Add(timeBox);

            (string Suffix, string Label)[] toneSpecs =
            [
                ("ToneMomentary", "Tone: Momentary"),
                ("ToneHold", "Tone: Hold"),
                ("ToneRelease", "Tone: Release"),
                ("ToneHold1Hr", "Tone: Hold 1 Hr"),
            ];

            for (var t = 0; t < toneSpecs.Length; t++)
            {
                var (suffix, toneLabel) = toneSpecs[t];
                var toneKey = $"relay{r}{suffix}";
                var currentTone = _vm.GetEffectiveValue(toneKey).Trim();
                var toneCombo = new ComboBox
                {
                    Header = toneLabel,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    IsEnabled = !isCommand && (_vm.GetField(toneKey)?.Editable ?? true),
                };
                toneCombo.Items.Add(new ComboBoxItem { Content = "Off", Tag = string.Empty });
                for (var digit = 1; digit <= 9; digit++)
                {
                    var digitText = digit.ToString(CultureInfo.InvariantCulture);
                    toneCombo.Items.Add(new ComboBoxItem { Content = digitText, Tag = digitText });
                }

                SelectComboItemByTag(toneCombo, currentTone, fallbackIndex: 0);
                AutomationProperties.SetAutomationId(toneCombo, $"BoardRelay{r}{suffix}Combo");
                toneCombo.SelectionChanged += (_, _) =>
                {
                    if (_isSyncingUi)
                    {
                        return;
                    }

                    try
                    {
                        var selectedDigit = (toneCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
                        UpdateDraft(toneKey, selectedDigit);
                        UpdateRelayRowBadge();
                    }
                    catch (Exception ex)
                    {
                        UiErrorGuard.Report(ex, "BoardSettingsControl.RelayToneSelectionChanged");
                    }
                };
                _relayToneCombos[toneKey] = toneCombo;
                Grid.SetColumn(toneCombo, t + 1);
                timingGrid.Children.Add(toneCombo);
            }

            cardBody.Children.Add(timingGrid);

            // Row 2: Entry code range From/To + Postal switch + Rotary dial 9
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
                Text = _vm.GetEffectiveValue(fromKey),
            };
            AutomationProperties.SetAutomationId(fromBox, $"BoardRelay{r}EntryFromBox");
            fromBox.TextChanged += (_, _) =>
            {
                if (_isSyncingUi)
                {
                    return;
                }

                UpdateDraft(fromKey, (fromBox.Text ?? string.Empty).Trim());
                UpdateRelayRowBadge();
            };
            Grid.SetColumn(fromBox, 0);
            bottomGrid.Children.Add(fromBox);

            var toKey = $"relay{r}EntryCodeRangeTo";
            var toBox = new TextBox
            {
                Header = "Entry range to",
                MaxLength = 4,
                PlaceholderText = "9999",
                Text = _vm.GetEffectiveValue(toKey),
            };
            AutomationProperties.SetAutomationId(toBox, $"BoardRelay{r}EntryToBox");
            toBox.TextChanged += (_, _) =>
            {
                if (_isSyncingUi)
                {
                    return;
                }

                UpdateDraft(toKey, (toBox.Text ?? string.Empty).Trim());
                UpdateRelayRowBadge();
            };
            Grid.SetColumn(toBox, 1);
            bottomGrid.Children.Add(toBox);

            if (_vm.HasField("relayPostalSwitch"))
            {
                var postalBox = new CheckBox
                {
                    Content = "Postal switch",
                    VerticalAlignment = VerticalAlignment.Bottom,
                    IsChecked = GetBitAt(_vm.GetEffectiveValue("relayPostalSwitch"), r),
                };
                AutomationProperties.SetAutomationId(postalBox, $"BoardRelay{r}PostalSwitchCheck");
                void OnPostalChanged()
                {
                    if (_isSyncingUi)
                    {
                        return;
                    }

                    UpdateDraft("relayPostalSwitch", SetBitAt(_vm.GetEffectiveValue("relayPostalSwitch"), r, postalBox.IsChecked == true, 3));
                    UpdateRelayRowBadge();
                }

                postalBox.Checked += (_, _) => OnPostalChanged();
                postalBox.Unchecked += (_, _) => OnPostalChanged();
                Grid.SetColumn(postalBox, 2);
                bottomGrid.Children.Add(postalBox);
            }

            if (_vm.HasField("relayRotaryDial9"))
            {
                var rotaryBox = new CheckBox
                {
                    Content = "Rotary dial 9",
                    VerticalAlignment = VerticalAlignment.Bottom,
                    IsChecked = GetBitAt(_vm.GetEffectiveValue("relayRotaryDial9"), r),
                };
                AutomationProperties.SetAutomationId(rotaryBox, $"BoardRelay{r}RotaryDial9Check");
                void OnRotaryChanged()
                {
                    if (_isSyncingUi)
                    {
                        return;
                    }

                    UpdateDraft("relayRotaryDial9", SetBitAt(_vm.GetEffectiveValue("relayRotaryDial9"), r, rotaryBox.IsChecked == true, 3));
                    UpdateRelayRowBadge();
                }

                rotaryBox.Checked += (_, _) => OnRotaryChanged();
                rotaryBox.Unchecked += (_, _) => OnRotaryChanged();
                Grid.SetColumn(rotaryBox, 3);
                bottomGrid.Children.Add(rotaryBox);
            }

            cardBody.Children.Add(bottomGrid);
            UpdateRelayRowBadge();
            RelaySettingsPanel.Children.Add(CreateCardBorder(cardBody));
        }

        RefreshToneClashBanner();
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
            SyncFromVm(rebuildDynamicSections: true);
        }, msg => ErrorText = msg, "BoardSettingsControl.OnSaveRelayNamesClick");
    }

    // =========================================================================
    // Section 9: Elevator Reference (ER1-ER8)
    // =========================================================================

    private void RebuildElevatorReferenceSection()
    {
        ElevatorReferencePanel.Children.Clear();

        // Column header row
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

        for (var reference = 1; reference <= 8; reference++)
        {
            var refNum = reference;
            var elevKey = $"elevator{refNum}Elevators";
            var timeKey = $"elevator{refNum}Time";
            if (!_vm.HasField(elevKey) && !_vm.HasField(timeKey))
            {
                continue;
            }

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

            for (var e = 0; e < 8; e++)
            {
                var elevIdx = e;
                var cb = new CheckBox
                {
                    MinWidth = 0,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsChecked = GetBitAt(_vm.GetEffectiveValue(elevKey), elevIdx),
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
            }

            var timeBox = new NumberBox
            {
                Minimum = 0,
                Maximum = 254,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                PlaceholderText = "0–254",
                Value = int.TryParse(_vm.GetEffectiveValue(timeKey), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : double.NaN,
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
            UpdateErBadge();

            ElevatorReferencePanel.Children.Add(rowGrid);
        }
    }

    private void OnClearElevatorRefClick(object sender, RoutedEventArgs e)
    {
        _vm.ClearElevatorReference();
        PendingDraftCount = _vm.PendingDraftCount;
        _isSyncingUi = true;
        try
        {
            RebuildElevatorReferenceSection();
        }
        finally
        {
            _isSyncingUi = false;
        }
    }

    // =========================================================================
    // Section 10: Relay / Elevator
    // =========================================================================

    private void RebuildRelayElevatorSection()
    {
        RelayElevatorPanel.Children.Clear();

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

        var visibleRelays = RelayHelper.GetTrackerRelays(_vm.Prefs?.Tracker);
        var relayLabels = _vm.Prefs?.RelayLabels;
        foreach (var relayNum in visibleRelays)
        {
            var r = relayNum;
            var key = $"relay{r}Elevators";
            if (!_vm.HasField(key))
            {
                continue;
            }

            var rowGrid = new Grid { ColumnSpacing = 8 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
            for (var e = 0; e < 8; e++)
            {
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            }

            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var friendly = RelayHelper.GetRelayLabel(r, relayLabels);
            var displayLabel = string.Equals(friendly, $"Relay {r}", StringComparison.OrdinalIgnoreCase)
                ? $"Relay {r}"
                : $"Relay {r} ({friendly})";
            var labelBlock = CreateStyledTextBlock(displayLabel, "BodyStrongTextBlockStyle");
            labelBlock.TextTrimming = TextTrimming.CharacterEllipsis;
            labelBlock.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(labelBlock, 0);
            rowGrid.Children.Add(labelBlock);

            var modBadge = CreateModifiedBadge();
            modBadge.VerticalAlignment = VerticalAlignment.Center;
            void UpdateRowBadge() =>
                modBadge.Visibility = IsFieldModified(key) ? Visibility.Visible : Visibility.Collapsed;

            for (var e = 0; e < 8; e++)
            {
                var elevIdx = e;
                var cb = new CheckBox
                {
                    MinWidth = 0,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsChecked = GetBitAt(_vm.GetEffectiveValue(key), elevIdx),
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
            }

            Grid.SetColumn(modBadge, 9);
            rowGrid.Children.Add(modBadge);
            UpdateRowBadge();

            RelayElevatorPanel.Children.Add(rowGrid);
        }
    }

    private void OnClearRelayElevatorClick(object sender, RoutedEventArgs e)
    {
        _vm.ClearRelayElevator();
        PendingDraftCount = _vm.PendingDraftCount;
        _isSyncingUi = true;
        try
        {
            RebuildRelayElevatorSection();
        }
        finally
        {
            _isSyncingUi = false;
        }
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
        if (sender.SelectedItem is SelectorBarItem { Tag: string tag })
        {
            ApplyActiveSection(tag);
        }
    }

    private async void OnSaveDraftsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (IsRelaysSection)
            {
                var (_, clashes) = _vm.GetToneClashes();
                if (clashes.Count > 0)
                {
                    ErrorText = "Resolve duplicate tone-open digits before saving: " + string.Join(" · ", clashes);
                    return;
                }
            }

            await _vm.SaveDraftsAsync();
            SyncFromVm(rebuildDynamicSections: true);
        }, msg => ErrorText = msg, "BoardSettingsControl.OnSaveDraftsClick");
    }

    private void OnDiscardDraftsClick(object sender, RoutedEventArgs e)
    {
        _vm.DiscardDrafts();
        PendingDraftCount = _vm.PendingDraftCount;
        SyncAllSectionsFromVm();
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            _displayModeInitialized = false;
            await _vm.LoadAsync();
            SyncFromVm(rebuildDynamicSections: true);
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
