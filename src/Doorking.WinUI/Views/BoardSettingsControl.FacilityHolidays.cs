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

/// <summary>Facility Codes and Holidays sections of Board Settings.</summary>
public sealed partial class BoardSettingsControl
{
    private static readonly string[] DayChoices29 = CreateDayChoices(29);
    private static readonly string[] DayChoices30 = CreateDayChoices(30);
    private static readonly string[] DayChoices31 = CreateDayChoices(31);
    private sealed record ToneChoiceItem(string Value, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record HolidayPresetChoiceItem(
        string Label,
        string? PresetMonthDay = null,
        string? StoredRawValue = null,
        bool IsNone = false,
        bool IsCustom = false)
    {
        public override string ToString() => Label;
    }

    private static readonly ToneChoiceItem[] ToneDigitChoices =
    [
        new(string.Empty, "Off"),
        new("1", "1"),
        new("2", "2"),
        new("3", "3"),
        new("4", "4"),
        new("5", "5"),
        new("6", "6"),
        new("7", "7"),
        new("8", "8"),
        new("9", "9"),
    ];

    private static readonly string[] HoldOpenRowFieldLabels = ["1", "2", "3", "4", "5", "6", "7", "Hol"];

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
                if (_isSyncingUi || (double.IsNaN(args.NewValue) && double.IsNaN(args.OldValue)))
                {
                    return;
                }

                box.Description = null;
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
        FacilityCodesGridBorder.Visibility = _vm.ShowDependent("facilityEnabled", BoardSettingsViewModel.FacilityCodeDependentKeys) ? Visibility.Visible : Visibility.Collapsed;
        DormantNoteHelper.BindNotes(FacilityDormantInfoBar, _vm.DormantNotesForGroup("facility"));

        for (var i = 0; i < 10; i++)
        {
            if (_facilityCodeBoxes[i] is null || _facilityCodeModifiedBadges[i] is null)
            {
                continue;
            }

            var key = $"facilityCode{i + 1}";
            var raw = _vm.GetEffectiveValue(key);
            SyncNumberBoxWithRawFallback(_facilityCodeBoxes[i], raw, 0, 255);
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
        FacilityCodesGridBorder.Visibility = _vm.ShowDependent("facilityEnabled", BoardSettingsViewModel.FacilityCodeDependentKeys) ? Visibility.Visible : Visibility.Collapsed;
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
        var choices = new HolidayPresetChoiceItem[_holidayPresetHolidays.Count + 2];
        choices[0] = new HolidayPresetChoiceItem("— None —", IsNone: true);
        for (var i = 0; i < _holidayPresetHolidays.Count; i++)
        {
            var h = _holidayPresetHolidays[i];
            choices[i + 1] = new HolidayPresetChoiceItem($"{h.Name} ({h.MonthDay})", PresetMonthDay: h.MonthDay);
        }

        choices[^1] = new HolidayPresetChoiceItem("Custom date…", IsCustom: true);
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

        DormantNoteHelper.BindNotes(HolidaysDormantInfoBar, _vm.DormantNotesForGroup("holidays"));

        var holSecField = _vm.GetField("holidaysForSecurity");
        var showHolSec = holSecField is null
            ? _vm.Capabilities.SupportsSecurityLevels
            : _vm.IsSettingVisible(holSecField);
        if (HolidaysForSecurityRow is not null)
        {
            HolidaysForSecurityRow.Visibility = showHolSec ? Visibility.Visible : Visibility.Collapsed;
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
                var effective = _vm.GetEffectiveValue(row.Key).Trim();
                var parsed = BoardFieldCodec.ParseMonthDay(effective);

                if (parsed is { } md)
                {
                    if (!ReferenceEquals(row.PresetCombo.ItemsSource, presetChoices))
                    {
                        row.PresetCombo.ItemsSource = presetChoices;
                    }

                    var matchedIndex = FindMatchingHolidayPresetIndex(usHolidays, BoardFieldCodec.FormatMonthDay(md.Month, md.Day));
                    row.PresetCombo.SelectedIndex = matchedIndex >= 0 ? matchedIndex : presetChoices.Length - 1;
                    row.MonthCombo.SelectedIndex = Math.Clamp(md.Month, 1, 12) - 1;
                    SetHolidayRowDays(row, md.Month, md.Day);
                    row.MonthCombo.Visibility = Visibility.Visible;
                    row.DayCombo.Visibility = Visibility.Visible;
                }
                else if (string.IsNullOrEmpty(effective))
                {
                    if (!ReferenceEquals(row.PresetCombo.ItemsSource, presetChoices))
                    {
                        row.PresetCombo.ItemsSource = presetChoices;
                    }

                    row.PresetCombo.SelectedIndex = 0;
                    row.MonthCombo.SelectedIndex = 0;
                    SetHolidayRowDays(row, 1, 1);
                    row.MonthCombo.Visibility = Visibility.Collapsed;
                    row.DayCombo.Visibility = Visibility.Collapsed;
                }
                else
                {
                    var withStored = new HolidayPresetChoiceItem[presetChoices.Length + 1];
                    Array.Copy(presetChoices, withStored, presetChoices.Length);
                    withStored[^1] = new HolidayPresetChoiceItem($"{effective} (stored)", StoredRawValue: effective);
                    row.PresetCombo.ItemsSource = withStored;
                    row.PresetCombo.SelectedIndex = withStored.Length - 1;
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
            if (row.PresetCombo.SelectedItem is not HolidayPresetChoiceItem choice)
            {
                return;
            }

            if (choice.StoredRawValue is not null)
            {
                row.MonthCombo.Visibility = Visibility.Collapsed;
                row.DayCombo.Visibility = Visibility.Collapsed;
                UpdateDraft(row.Key, choice.StoredRawValue);
            }
            else if (choice.IsNone)
            {
                row.MonthCombo.Visibility = Visibility.Collapsed;
                row.DayCombo.Visibility = Visibility.Collapsed;
                UpdateDraft(row.Key, string.Empty);
            }
            else if (choice.IsCustom)
            {
                row.MonthCombo.Visibility = Visibility.Visible;
                row.DayCombo.Visibility = Visibility.Visible;
                var m = row.MonthCombo.SelectedIndex >= 0 ? row.MonthCombo.SelectedIndex + 1 : 1;
                var d = row.DayCombo.SelectedIndex >= 0 ? row.DayCombo.SelectedIndex + 1 : 1;
                UpdateDraft(row.Key, BoardFieldCodec.FormatMonthDay(m, d));
            }
            else if (choice.PresetMonthDay is not null
                && BoardFieldCodec.ParseMonthDay(choice.PresetMonthDay) is { } presetMd)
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

            if (!ReferenceEquals(row.PresetCombo.ItemsSource, _holidayPresetChoices))
            {
                row.PresetCombo.ItemsSource = _holidayPresetChoices;
            }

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
}
