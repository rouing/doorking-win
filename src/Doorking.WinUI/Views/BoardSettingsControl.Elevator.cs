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

/// <summary>Elevator Reference and Relay / Elevator sections of Board Settings.</summary>
public sealed partial class BoardSettingsControl
{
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
        public RelayElevatorRowWidgets(int relay, string key, TextBlock labelBlock, TextBlock lockNote, CheckBox[] elevBoxes, Border modBadge)
        {
            Relay = relay;
            Key = key;
            LabelBlock = labelBlock;
            LockNote = lockNote;
            ElevBoxes = elevBoxes;
            ModBadge = modBadge;
        }

        public int Relay { get; }
        public string Key { get; }
        public TextBlock LabelBlock { get; }
        public TextBlock LockNote { get; }
        public CheckBox[] ElevBoxes { get; }
        public Border ModBadge { get; }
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

        DormantNoteHelper.BindNotes(ElevatorDormantInfoBar, _vm.DormantNotesForGroup("elevator"));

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

            SyncNumberBoxWithRawFallback(row.TimeBox, _vm.GetEffectiveValue(row.TimeKey), 0, 254);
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
                if (_isSyncingUi || (double.IsNaN(args.NewValue) && double.IsNaN(args.OldValue)))
                {
                    return;
                }

                timeBox.Description = null;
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

        DormantNoteHelper.BindNotes(RelayElevatorDormantInfoBar, _vm.DormantNotesForGroup("relayelevator"));

        var visibleRelays = _vm.VisibleRelayIndices;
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

            var field = _vm.GetField(row.Key);
            var isEditable = field is null || _vm.IsSettingEditable(field);
            var isCommand = _vm.LockedRelays.Contains(row.Relay);
            row.LockNote.Visibility = !isEditable && isCommand ? Visibility.Visible : Visibility.Collapsed;

            var mask = _vm.GetEffectiveValue(row.Key);
            for (var e = 0; e < 8; e++)
            {
                row.ElevBoxes[e].IsEnabled = isEditable;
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

            var labelStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var labelBlock = CreateStyledTextBlock($"Relay {r}", "BodyStrongTextBlockStyle");
            labelBlock.TextTrimming = TextTrimming.CharacterEllipsis;
            labelStack.Children.Add(labelBlock);
            var lockNote = CreateStyledTextBlock("Tracker command relay (locked)", "CaptionTextBlockStyle", subtle: true);
            lockNote.Visibility = Visibility.Collapsed;
            labelStack.Children.Add(lockNote);
            Grid.SetColumn(labelStack, 0);
            rowGrid.Children.Add(labelStack);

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

            _relayElevatorRows.Add(new RelayElevatorRowWidgets(r, key, labelBlock, lockNote, elevBoxes, modBadge));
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
}
