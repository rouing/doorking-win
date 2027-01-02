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

/// <summary>Relay Settings section (timing, tones, entry range, flags, names) of Board Settings.</summary>
public sealed partial class BoardSettingsControl
{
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
            CheckBox? rotaryBox,
            TextBlock? entryRangeErrorText = null)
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
            EntryRangeErrorText = entryRangeErrorText;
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
        public TextBlock? EntryRangeErrorText { get; }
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
        var visibleRelays = _vm.VisibleRelayIndices;
        var hasPostal = _vm.HasField("relayPostalSwitch");
        var hasRotary = _vm.HasField("relayRotaryDial9");

        var sigParts = new List<string>(visibleRelays.Count + 3)
        {
            hasPostal ? "P1" : "P0",
            hasRotary ? "R1" : "R0",
            _vm.Capabilities.SupportsRelay0 ? "Z1" : "Z0",
        };
        DormantNoteHelper.BindNotes(RelaysDormantInfoBar, _vm.DormantNotesForGroup("relays"));

        foreach (var relayNum in visibleRelays)
        {
            var storedStrike = _vm.GetField($"relay{relayNum}Time")?.Dormant?.StoredValue ?? string.Empty;
            sigParts.Add($"{relayNum}:{(RelayHelper.IsTrackerCommandRelay(relayNum, tracker, _vm.SupportsTracker) ? 1 : 0)}:{storedStrike}");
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
            card.NameBox.Text = _vm.GetEffectiveRelayLabel(r);

            if (!card.IsEditableRelay)
            {
                continue;
            }

            if (card.TimeBox is not null)
            {
                var timeKey = $"relay{r}Time";
                SyncNumberBoxWithRawFallback(card.TimeBox, _vm.GetEffectiveValue(timeKey), 0, 99);
            }

            if (card.ToneCombos is not null)
            {
                for (var t = 0; t < RelayToneSpecs.Length; t++)
                {
                    var toneKey = $"relay{r}{RelayToneSpecs[t].Suffix}";
                    var toneCombo = card.ToneCombos[t];
                    toneCombo.IsEnabled = _vm.GetField(toneKey)?.Editable ?? true;
                    SyncToneComboWithRawFallback(toneCombo, _vm.GetEffectiveValue(toneKey));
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
        UpdateRelayEntryRangeErrors();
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
            if (relayNum == 0 && !_vm.Capabilities.SupportsRelay0)
            {
                continue;
            }

            var r = relayNum;
            var isCommand = RelayHelper.IsTrackerCommandRelay(r, tracker, _vm.SupportsTracker);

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
            var capturedRelayForName = r;
            nameBox.TextChanged += (_, _) =>
            {
                if (_isSyncingUi)
                {
                    return;
                }

                _vm.SetRelayNameDraft(capturedRelayForName, nameBox.Text);
            };
            Grid.SetColumn(nameBox, 1);
            headerGrid.Children.Add(nameBox);
            _relayNameBoxes[r] = nameBox;

            var modBadge = CreateModifiedBadge();
            modBadge.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(modBadge, 2);
            headerGrid.Children.Add(modBadge);

            cardBody.Children.Add(headerGrid);

            if (r > 2 && _vm.SupportsTracker)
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
                var storedStrike = _vm.GetField($"relay{r}Time")?.Dormant?.StoredValue;
                var strikeSummary = !string.IsNullOrWhiteSpace(storedStrike)
                    ? $"strike time is fixed at 00 (stored value: {storedStrike}s, restored when Tracker is turned off)"
                    : "strike time is fixed at 00";
                var relay0Guidance = _vm.Capabilities.SupportsRelay0
                    ? "; tone open digits, entry code range, postal switch, and rotary dial 9 belong on Relay 0."
                    : ".";
                var lockNote = CreateStyledTextBlock(
                    $"Locked (Tracker command relay for Relays {range}): {strikeSummary}{relay0Guidance}",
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

            var entryRangeErrorText = CreateStyledTextBlock(string.Empty, "CaptionTextBlockStyle");
            entryRangeErrorText.TextWrapping = TextWrapping.Wrap;
            entryRangeErrorText.Visibility = Visibility.Collapsed;
            if (Application.Current.Resources.TryGetValue("SystemFillColorCriticalBrush", out var critObj)
                && critObj is Microsoft.UI.Xaml.Media.Brush critBrush)
            {
                entryRangeErrorText.Foreground = critBrush;
            }
            else if (Application.Current.Resources.TryGetValue("DangerAccentBrush", out var fallbackObj)
                && fallbackObj is Microsoft.UI.Xaml.Media.Brush fallbackBrush)
            {
                entryRangeErrorText.Foreground = fallbackBrush;
            }

            AutomationProperties.SetAutomationId(entryRangeErrorText, $"BoardRelay{r}EntryRangeErrorText");

            var card = new RelayCardWidgets(r, true, nameBox, modBadge, timeBox, toneCombos, fromBox, toBox, postalBox, rotaryBox, entryRangeErrorText);

            timeBox.ValueChanged += (_, args) =>
            {
                if (_isSyncingUi || (double.IsNaN(args.NewValue) && double.IsNaN(args.OldValue)))
                {
                    return;
                }

                timeBox.Description = null;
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
                        var selectedDigit = capturedCombo.SelectedItem is ToneChoiceItem choice
                            ? choice.Value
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
                UpdateRelayEntryRangeErrors();
            };

            toBox.TextChanged += (_, _) =>
            {
                if (_isSyncingUi)
                {
                    return;
                }

                UpdateDraft(toKey, (toBox.Text ?? string.Empty).Trim());
                UpdateRelayCardBadge(card);
                UpdateRelayEntryRangeErrors();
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

                    UpdateDraft("relayPostalSwitch", SetBitAt(_vm.GetEffectiveValue("relayPostalSwitch"), r, capturedPostal.IsChecked == true, 8));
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

                    UpdateDraft("relayRotaryDial9", SetBitAt(_vm.GetEffectiveValue("relayRotaryDial9"), r, capturedRotary.IsChecked == true, 8));
                    UpdateRelayCardBadge(card);
                }

                capturedRotary.Checked += (_, _) => OnRotaryChanged();
                capturedRotary.Unchecked += (_, _) => OnRotaryChanged();
            }

            cardBody.Children.Add(bottomGrid);
            cardBody.Children.Add(entryRangeErrorText);
            _relayCards.Add(card);
            RelaySettingsPanel.Children.Add(CreateCardBorder(cardBody));
        }
    }

    private void UpdateRelayEntryRangeErrors()
    {
        var errors = _vm.RelayEntryCodeRangeErrors;
        foreach (var card in _relayCards)
        {
            if (card.EntryRangeErrorText is null)
            {
                continue;
            }

            if (errors.TryGetValue(card.Relay, out var err) && !string.IsNullOrWhiteSpace(err))
            {
                card.EntryRangeErrorText.Text = err;
                card.EntryRangeErrorText.Visibility = Visibility.Visible;
            }
            else
            {
                card.EntryRangeErrorText.Text = string.Empty;
                card.EntryRangeErrorText.Visibility = Visibility.Collapsed;
            }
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
            var labels = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!_vm.IsSeries1812 && _vm.Prefs?.RelayLabels is { } savedLabels)
            {
                foreach (var (k, v) in savedLabels)
                {
                    labels[k] = v;
                }
            }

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
}
