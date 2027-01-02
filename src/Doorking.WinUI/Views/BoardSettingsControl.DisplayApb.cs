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

/// <summary>Display and Anti-Pass Back sections of Board Settings.</summary>
public sealed partial class BoardSettingsControl
{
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
                if (_isSyncingUi || _vm.GetField(key) is { Editable: false })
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
        DormantNoteHelper.BindMessage(
            DisplayDormantInfoBar,
            "Stored display text on other tab",
            _vm.GetUnselectedDisplayTabNotice(_isEightLineDisplay));

        var sysMsgField = _vm.GetField("systemMessage");
        var sysMsgEditable = sysMsgField?.Editable ?? true;
        var sysMsg = _vm.GetEffectiveValue("systemMessage");
        SystemMessageTextBox.Text = sysMsg;
        SystemMessageTextBox.IsEnabled = sysMsgEditable;
        ToolTipService.SetToolTip(
            SystemMessageTextBox,
            sysMsgEditable ? null : string.IsNullOrWhiteSpace(sysMsgField?.Note) ? DkCloudHelper.LockedDisplayLineFallbackTooltip : sysMsgField.Note);
        SystemMessageCountText.Text = $"{sysMsg.Length} / 27";
        SystemMessageModifiedBadge.Visibility = IsFieldModified("systemMessage") ? Visibility.Visible : Visibility.Collapsed;

        var sysInstField = _vm.GetField("systemInstruction");
        var sysInstEditable = sysInstField?.Editable ?? true;
        var sysInst = _vm.GetEffectiveValue("systemInstruction");
        SystemInstructionTextBox.Text = sysInst;
        SystemInstructionTextBox.IsEnabled = sysInstEditable;
        ToolTipService.SetToolTip(
            SystemInstructionTextBox,
            sysInstEditable ? null : string.IsNullOrWhiteSpace(sysInstField?.Note) ? DkCloudHelper.LockedDisplayLineFallbackTooltip : sysInstField.Note);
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
            var field = _vm.GetField(key);
            var editable = field?.Editable ?? true;
            var val = _vm.GetEffectiveValue(key);
            _eightLineTextBoxes[i].Text = val;
            _eightLineTextBoxes[i].IsEnabled = editable;
            ToolTipService.SetToolTip(
                _eightLineTextBoxes[i],
                editable ? null : string.IsNullOrWhiteSpace(field?.Note) ? DkCloudHelper.LockedDisplayLineFallbackTooltip : field.Note);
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
            DormantNoteHelper.BindMessage(
                DisplayDormantInfoBar,
                "Stored display text on other tab",
                _vm.GetUnselectedDisplayTabNotice(_isEightLineDisplay));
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
            if (_vm.GetField("systemMessage") is { Editable: false })
            {
                return;
            }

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
            if (_vm.GetField("systemInstruction") is { Editable: false })
            {
                return;
            }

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
                box.ValueChanged += (_, args) =>
                {
                    if (_isSyncingUi || (double.IsNaN(args.NewValue) && double.IsNaN(args.OldValue)))
                    {
                        return;
                    }

                    box.Description = null;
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
            || ApbResyncModifiedBadge is null
            || ApbScheduleEnabledToggle is null
            || ApbScheduleDetailsPanel is null
            || ApbScheduleTimePicker is null
            || ApbScheduleModifiedBadge is null)
        {
            return;
        }

        DormantNoteHelper.BindNotes(ApbDormantInfoBar, _vm.DormantNotesForGroup("apb"));

        var mode = _vm.GetEffectiveValue("apbMode");
        if (string.IsNullOrWhiteSpace(mode))
        {
            mode = "Off";
        }

        XamlHelpers.SelectComboByTagOrAdd(ApbModeComboBox, mode, fallbackIndex: 0);
        ApbModeModifiedBadge.Visibility = IsFieldModified("apbMode") ? Visibility.Visible : Visibility.Collapsed;

        ApbDetailsPanel.Visibility = _vm.ShowDependent("apbMode", BoardSettingsViewModel.ApbDependentKeys) ? Visibility.Visible : Visibility.Collapsed;

        var openable = _vm.OpenableRelays;
        var openableSet = new HashSet<int>(openable);
        var storedIn = BoardFieldCodec.ParseRelayList(_vm.GetEffectiveValue("apbRelaysIn"));
        var storedOut = BoardFieldCodec.ParseRelayList(_vm.GetEffectiveValue("apbRelaysOut"));
        List<int> displayIn = [.. openable.Concat(storedIn.Order()).Distinct()];
        List<int> displayOut = [.. openable.Concat(storedOut.Order()).Distinct()];
        var labels = _vm.Prefs?.RelayLabels;
        var sig = $"{BuildRelaySignature(openable, labels)}|{BuildRelaySignature(displayIn, labels)}|{BuildRelaySignature(displayOut, labels)}";
        if (!string.Equals(_apbRelaysSignature, sig, StringComparison.Ordinal))
        {
            BuildApbRelayCheckBoxes(
                ApbRelaysInPanel,
                _apbRelaysInBoxes,
                displayIn,
                openableSet,
                labels,
                "apbRelaysIn",
                "BoardApbRelayIn",
                ApbRelaysInCountText,
                ApbRelaysInModifiedBadge);

            BuildApbRelayCheckBoxes(
                ApbRelaysOutPanel,
                _apbRelaysOutBoxes,
                displayOut,
                openableSet,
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
        XamlHelpers.SelectComboByTagOrAdd(ApbCounterEveryComboBox, string.IsNullOrWhiteSpace(counterEvery) ? "Off" : counterEvery, fallbackIndex: 0);

        var counterResetRaw = _vm.GetEffectiveValue("apbCounterReset");
        SyncNumberBoxWithRawFallback(ApbCounterResetNumberBox, counterResetRaw, 0, 65535);
        UpdateApbCounterBadge();

        // Re-Sync (apbResyncList is independent of apbResyncAll; always shown when APB details are visible)
        var resyncAll = IsYes(_vm.GetEffectiveValue("apbResyncAll"));
        ApbResyncAllToggle.IsOn = resyncAll;

        var slots = BoardFieldCodec.ParseResyncSlots(_vm.GetEffectiveValue("apbResyncList"));
        for (var i = 0; i < BoardFieldCodec.ResyncSlotCount; i++)
        {
            if (_apbResyncSlotBoxes[i] is null)
            {
                continue;
            }

            SyncNumberBoxWithRawFallback(_apbResyncSlotBoxes[i], slots[i], 1, 65535);
        }

        UpdateApbResyncBadge();

        // Scheduled Re-Sync
        var schedEnabled = IsYes(_vm.GetEffectiveValue("apbScheduleEnabled"));
        ApbScheduleEnabledToggle.IsOn = schedEnabled;
        ApbScheduleDetailsPanel.Visibility = _vm.ShowDependent("apbScheduleEnabled", BoardSettingsViewModel.ApbScheduleDependentKeys) ? Visibility.Visible : Visibility.Collapsed;

        ApbScheduleTimePicker.SelectedTime = BoardFieldCodec.ParseHoldTime(_vm.GetEffectiveValue("apbScheduleTime"));

        var schedDays = BoardFieldCodec.ParseDayMask(_vm.GetEffectiveValue("apbScheduleDays"));
        for (var d = 0; d < BoardFieldCodec.DayCount; d++)
        {
            if (_apbScheduleDayButtons[d] is not null)
            {
                _apbScheduleDayButtons[d].IsChecked = schedDays[d];
            }
        }

        UpdateApbScheduleRawDaysText();

        UpdateApbScheduleBadge();
    }

    private void BuildApbRelayCheckBoxes(
        StackPanel host,
        List<(int Relay, CheckBox Box)> list,
        IReadOnlyList<int> displayRelays,
        HashSet<int> openableSet,
        IReadOnlyDictionary<string, string>? labels,
        string fieldKey,
        string automationPrefix,
        TextBlock countText,
        Border modBadge)
    {
        host.Children.Clear();
        list.Clear();

        foreach (var relay in displayRelays)
        {
            var r = relay;
            var isOpenable = openableSet.Contains(r);
            var label = RelayHelper.GetRelayLabel(r, labels);
            var box = new CheckBox
            {
                Content = isOpenable
                    ? $"{label} (Relay {r})"
                    : $"{label} (stored, not openable)",
            };
            AutomationProperties.SetAutomationId(box, $"{automationPrefix}_{r}");

            void OnChanged()
            {
                if (_isSyncingUi)
                {
                    return;
                }

                var current = BoardFieldCodec.ParseRelayList(_vm.GetEffectiveValue(fieldKey));
                if (box.IsChecked == true)
                {
                    if (!isOpenable || (current.Count >= BoardFieldCodec.MaxApbRelays && !current.Contains(r)))
                    {
                        _isSyncingUi = true;
                        try
                        {
                            box.IsChecked = false;
                        }
                        finally
                        {
                            _isSyncingUi = false;
                        }

                        return;
                    }

                    current.Add(r);
                }
                else
                {
                    current.Remove(r);
                }

                UpdateDraft(fieldKey, BoardFieldCodec.FormatRelayList(current));
                if (box.IsChecked != true && !isOpenable)
                {
                    list.RemoveAll(item => item.Relay == r);
                    host.Children.Remove(box);
                    _apbRelaysSignature = string.Empty;
                }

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
        var stored = _vm.GetEffectiveValue(fieldKey);
        SetRawValueText(
            string.Equals(fieldKey, "apbRelaysIn", StringComparison.Ordinal) ? ApbRelaysInRawText : ApbRelaysOutRawText,
            stored,
            BoardFieldCodec.IsRawValue(stored),
            "Changing a relay replaces it.");

        var selectedCount = BoardFieldCodec.ParseRelayList(stored).Count;
        countText.Text = $"{selectedCount} / {BoardFieldCodec.MaxApbRelays}";
        modBadge.Visibility = IsFieldModified(fieldKey) ? Visibility.Visible : Visibility.Collapsed;

        var atCap = selectedCount >= BoardFieldCodec.MaxApbRelays;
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
            ApbDetailsPanel.Visibility = _vm.ShowDependent("apbMode", BoardSettingsViewModel.ApbDependentKeys)
                ? Visibility.Visible
                : Visibility.Collapsed;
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
        if (_isSyncingUi || (double.IsNaN(args.NewValue) && double.IsNaN(args.OldValue)))
        {
            return;
        }

        sender.Description = null;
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
        if (_isSyncingUi || ApbResyncAllToggle is null)
        {
            return;
        }

        var isOn = ApbResyncAllToggle.IsOn;
        UpdateDraft("apbResyncAll", isOn ? "Yes" : "No");
        UpdateApbResyncBadge();
    }

    private void CommitApbResyncSlots()
    {
        var existingSlots = BoardFieldCodec.ParseResyncSlots(_vm.GetEffectiveValue("apbResyncList"));
        var slots = new string[BoardFieldCodec.ResyncSlotCount];
        for (var i = 0; i < BoardFieldCodec.ResyncSlotCount; i++)
        {
            var box = _apbResyncSlotBoxes[i];
            var val = box?.Value ?? double.NaN;
            if (double.IsNaN(val))
            {
                // Keep untouched out-of-range/raw slot values intact when another slot is edited.
                slots[i] = box?.Description is not null && i < existingSlots.Length
                    ? existingSlots[i]
                    : string.Empty;
            }
            else
            {
                slots[i] = Math.Clamp((int)Math.Round(val), 1, 65535).ToString(CultureInfo.InvariantCulture);
            }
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
        ApbScheduleDetailsPanel.Visibility = _vm.ShowDependent("apbScheduleEnabled", BoardSettingsViewModel.ApbScheduleDependentKeys) ? Visibility.Visible : Visibility.Collapsed;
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
        UpdateApbScheduleRawDaysText();
        UpdateApbScheduleBadge();
    }

    private void UpdateApbScheduleRawDaysText()
    {
        var days = _vm.GetEffectiveValue("apbScheduleDays");
        SetRawValueText(ApbScheduleRawDaysText, days, BoardFieldCodec.IsUnrecognizedMask(days), "Changing a day replaces it.");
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
}
