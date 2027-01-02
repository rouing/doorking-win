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

/// <summary>Security Levels and Hold Open sections of Board Settings.</summary>
public sealed partial class BoardSettingsControl
{
    private static readonly string[] HoldOpenRowDisplayTitles = ["Row #1", "Row #2", "Row #3", "Row #4", "Row #5", "Row #6", "Row #7", "HOL (Holiday)"];
    private static readonly int[] TalkTimePresetValues = [0, 30, 60, 90, 120, 180, 240, 254];

    private sealed class SecurityTzWidgets
    {
        public SecurityTzWidgets(
            int tzNum,
            TextBlock titleText,
            Border modBadge,
            TimePicker startPicker,
            TimePicker endPicker,
            ToggleButton[] dayButtons,
            List<(int Relay, CheckBox Box)> relayBoxes,
            TextBlock rawDaysText,
            TextBlock rawRelaysText)
        {
            TzNum = tzNum;
            TitleText = titleText;
            ModBadge = modBadge;
            StartPicker = startPicker;
            EndPicker = endPicker;
            DayButtons = dayButtons;
            RelayBoxes = relayBoxes;
            RawDaysText = rawDaysText;
            RawRelaysText = rawRelaysText;
        }

        public int TzNum { get; }
        public TextBlock TitleText { get; }
        public Border ModBadge { get; }
        public TimePicker StartPicker { get; }
        public TimePicker EndPicker { get; }
        public ToggleButton[] DayButtons { get; }
        public List<(int Relay, CheckBox Box)> RelayBoxes { get; }
        public TextBlock RawDaysText { get; }
        public TextBlock RawRelaysText { get; }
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
            List<(int Relay, CheckBox Box)> relayBoxes,
            TextBlock rawDaysText)
        {
            RawDaysText = rawDaysText;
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

        public TextBlock RawDaysText { get; }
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
            var activeCount = _vm.CountActiveSecurityTimeZones(level);
            var nextLabel = activeCount > 0
                ? string.Create(CultureInfo.CurrentCulture, $"Level {level:D2} · {activeCount} active")
                : string.Create(CultureInfo.CurrentCulture, $"Level {level:D2}");
            if (!string.Equals(item.Content as string, nextLabel, StringComparison.Ordinal))
            {
                item.Content = nextLabel;
            }
        }
    }

    private void SyncSecurityTzCards()
    {
        if (SecurityTzPanel is null)
        {
            return;
        }

        DormantNoteHelper.BindNotes(SecurityDormantInfoBar, _vm.DormantNotesForGroup("security"));

        var openableRelays = _vm.OpenableRelays;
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
            card.TitleText.Text = card.TzNum == 4 && holidaysForSecurity
                ? "HOL (Holiday Time Zone)"
                : $"Time Zone {card.TzNum} (TZ{card.TzNum})";
            SyncSecurityTzCard(card, level);
        }
    }

    // Callers set _isSyncingUi so these assignments do not write drafts.
    private void SyncSecurityTzCard(SecurityTzWidgets card, int level)
    {
        var prefix = $"sec{level}tz{card.TzNum}";
        card.StartPicker.SelectedTime = BoardFieldCodec.ParseHoldTime(_vm.GetEffectiveValue($"{prefix}Begin"));
        card.EndPicker.SelectedTime = BoardFieldCodec.ParseHoldTime(_vm.GetEffectiveValue($"{prefix}End"));

        var currentDays = BoardFieldCodec.ParseDayMask(_vm.GetEffectiveValue($"{prefix}Days"));
        for (var d = 0; d < BoardFieldCodec.DayCount; d++)
        {
            card.DayButtons[d].IsChecked = currentDays[d];
        }

        var activeRelays = BoardFieldCodec.ParseRelayMask(_vm.GetEffectiveValue($"{prefix}Relays"));
        foreach (var (relay, box) in card.RelayBoxes)
        {
            box.IsChecked = activeRelays.Contains(relay);
        }

        UpdateSecurityRawValueTexts(card, level);
        UpdateSecurityTzBadge(card, level);
    }

    private void UpdateSecurityRawValueTexts(SecurityTzWidgets card, int level)
    {
        var prefix = $"sec{level}tz{card.TzNum}";
        var days = _vm.GetEffectiveValue($"{prefix}Days");
        SetRawValueText(card.RawDaysText, days, BoardFieldCodec.IsUnrecognizedMask(days), "Changing a day replaces it.");
        var relays = _vm.GetEffectiveValue($"{prefix}Relays");
        SetRawValueText(
            card.RawRelaysText,
            relays,
            BoardFieldCodec.IsUnrecognizedMask(relays),
            "Changing a relay replaces it; Clear TZ keeps it.");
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

            var rawDaysText = CreateRawValueText($"BoardSecTz{tzNum}RawDays");
            var rawRelaysText = CreateRawValueText($"BoardSecTz{tzNum}RawRelays");

            var card = new SecurityTzWidgets(
                tzNum, titleText, modBadge, startPicker, endPicker, dayButtons, relayBoxes, rawDaysText, rawRelaysText);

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
                    UpdateSecurityRawValueTexts(card, level);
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
                    UpdateSecurityRawValueTexts(card, level);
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
                _vm.ClearSecurityTimeZone(level, tzNum);
                PendingDraftCount = _vm.PendingDraftCount;
                _isSyncingUi = true;
                try
                {
                    SyncSecurityTzCard(card, level);
                }
                finally
                {
                    _isSyncingUi = false;
                }

                RefreshSecurityLevelComboLabel(level);
            };

            var cardBody = new StackPanel { Spacing = 10 };
            cardBody.Children.Add(headerGrid);
            cardBody.Children.Add(timeRow);
            cardBody.Children.Add(CreateStyledTextBlock("Days of Week", "CaptionTextBlockStyle", subtle: true));
            cardBody.Children.Add(rawDaysText);
            cardBody.Children.Add(daysRow);
            cardBody.Children.Add(CreateStyledTextBlock("Permitted Relays", "CaptionTextBlockStyle", subtle: true));
            cardBody.Children.Add(rawRelaysText);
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

        DormantNoteHelper.BindNotes(HoldOpenDormantInfoBar, _vm.DormantNotesForGroup("holdopen"));

        var openableRelays = _vm.OpenableRelays;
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

            UpdateHoldOpenRawDaysText(row);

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

            var rawDaysText = CreateRawValueText($"BoardHoldOpenRow{rowIdx}RawDays");

            var row = new HoldOpenRowWidgets(
                rowIdx, beginKey, endKey, daysKey, modBadge, startPicker, endPicker, dayButtons, relayBoxes, rawDaysText);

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
                    UpdateHoldOpenRawDaysText(row);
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
                UpdateHoldOpenRawDaysText(row);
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
            cardBody.Children.Add(rawDaysText);
            cardBody.Children.Add(daysRow);
            cardBody.Children.Add(CreateStyledTextBlock("Relays Held Open", "CaptionTextBlockStyle", subtle: true));
            cardBody.Children.Add(relaysGrid);

            _holdOpenRows.Add(row);
            HoldOpenPanel.Children.Add(CreateCardBorder(cardBody));
        }
    }

    private void UpdateHoldOpenRawDaysText(HoldOpenRowWidgets row)
    {
        var days = _vm.GetEffectiveValue(row.DaysKey);
        SetRawValueText(row.RawDaysText, days, BoardFieldCodec.IsUnrecognizedMask(days), "Changing a day replaces it.");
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
}
