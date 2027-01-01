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

/// <summary>Resident add/edit dialogs (Series 30 and 1812), delete, PDF, and CSV export handlers for StaffShellPage.</summary>
public sealed partial class StaffShellPage
{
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

        var supportsCards = _vm.SupportsCards;
        var hasExistingCards = existing is { Cards.Count: > 0 };
        var showCardsInput = supportsCards || hasExistingCards;
        var cardsBox = new TextBox
        {
            Header = "Cards / Remotes (comma-separated)",
            Text = hasExistingCards ? string.Join(", ", existing!.Cards) : string.Empty,
            PlaceholderText = "e.g. 12345, 67890",
            Visibility = showCardsInput ? Visibility.Visible : Visibility.Collapsed,
        };
        AutomationProperties.SetAutomationId(cardsBox, "ResidentDialogCardsBox");

        var cardsUnsupportedNote = new TextBlock
        {
            Text = "This board profile does not support adding cards. You can clear existing cards, but new cards cannot be added.",
            TextWrapping = TextWrapping.Wrap,
            Visibility = !supportsCards && hasExistingCards ? Visibility.Visible : Visibility.Collapsed,
        };
        if (Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var cardsNoteStyleObj)
            && cardsNoteStyleObj is Style cardsNoteStyle)
        {
            cardsUnsupportedNote.Style = cardsNoteStyle;
        }

        if (Application.Current.Resources.TryGetValue("SubtleTextBrush", out var cardsNoteBrushObj)
            && cardsNoteBrushObj is Brush cardsNoteBrush)
        {
            cardsUnsupportedNote.Foreground = cardsNoteBrush;
        }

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
        formStack.Children.Add(cardsUnsupportedNote);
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

                    if (ResidentEditDiffBuilder.ShouldValidateEntryCode(existing, entryCode)
                        && !string.IsNullOrWhiteSpace(entryCode)
                        && (entryCode.Length != entryCodeDigits || !entryCode.All(char.IsAsciiDigit)))
                    {
                        validationText.Text = $"Entry code must be exactly {entryCodeDigits} digits, or click Generate Safe Code.";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    var selectedType = typeCombo.SelectedItem as string ?? "Resident";
                    var isVendor = string.Equals(selectedType, "Vendor", StringComparison.OrdinalIgnoreCase);
                    List<string>? cards = showCardsInput
                        ? cardsBox.Text
                            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                            .ToList()
                        : null;

                    if (!supportsCards && hasExistingCards && cards is { Count: > 0 })
                    {
                        var allowedExisting = new HashSet<string>(existing!.Cards, StringComparer.OrdinalIgnoreCase);
                        if (cards.Any(c => !allowedExisting.Contains(c)))
                        {
                            validationText.Text = "This board profile does not support adding cards. You can clear existing cards, but new cards cannot be added.";
                            validationText.Visibility = Visibility.Visible;
                            args.Cancel = true;
                            return;
                        }
                    }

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
            var patch = ResidentEditDiffBuilder.BuildSeries30Update(existing!, builtRequest);
            if (patch is not null)
            {
                await _vm.UpdateResidentAsync(existing!.DirectoryCode, patch);
            }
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
        var initialSlot = existing?.DirectoryCode ?? (emptyCodes.Count > 0 ? emptyCodes[0] : null) ?? string.Empty;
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
            ItemsSource = (string[])["None", "Card", "Transmitter", "Access code", "Other"],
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

        var dormantPhoneNote = new TextBlock
        {
            Text = "Stored on the gate, not in use",
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        if (Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var dormantStyleObj)
            && dormantStyleObj is Style dormantStyle)
        {
            dormantPhoneNote.Style = dormantStyle;
        }

        if (Application.Current.Resources.TryGetValue("SubtleTextBrush", out var dormantBrushObj)
            && dormantBrushObj is Brush dormantBrush)
        {
            dormantPhoneNote.Foreground = dormantBrush;
        }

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
            var hasDormantPhone = !phoneAllowed && isEdit && !string.IsNullOrWhiteSpace(existing?.Phone);
            nameBox.Header = deviceOnly ? "Name (optional)" : "Name";
            if (!phoneAllowed)
            {
                if (hasDormantPhone)
                {
                    phoneBox.Text = existing!.Phone;
                    phoneBox.IsEnabled = true;
                    phoneBox.IsReadOnly = true;
                    dormantPhoneNote.Visibility = Visibility.Visible;
                }
                else
                {
                    phoneBox.Text = string.Empty;
                    phoneBox.IsReadOnly = false;
                    phoneBox.IsEnabled = false;
                    phoneBox.PlaceholderText = "Unavailable on this slot (DirCode 24..50 only)";
                    dormantPhoneNote.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                phoneBox.IsReadOnly = false;
                phoneBox.IsEnabled = true;
                phoneBox.PlaceholderText = "Up to 20 chars: digits and * # , - ( )";
                dormantPhoneNote.Visibility = Visibility.Collapsed;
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
        formStack.Children.Add(dormantPhoneNote);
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

                    var phoneAllowed = Series1812ResidentHelper.PhoneAllowedForSlot(slotKey);
                    var phone = phoneAllowed ? phoneBox.Text.Trim() : string.Empty;
                    if (phoneAllowed)
                    {
                        var phoneErr = Series1812ResidentHelper.ValidatePhone(phone, slotKey);
                        if (phoneErr is not null)
                        {
                            validationText.Text = phoneErr;
                            validationText.Visibility = Visibility.Visible;
                            args.Cancel = true;
                            return;
                        }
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
                        DevType = formattedDevice.Length > 0 || string.Equals(devType, existing?.DevType, StringComparison.OrdinalIgnoreCase)
                            ? devType
                            : string.Empty,
                        DeviceNumber = formattedDevice,
                        TimeZones = (int[])[.. selectedZones],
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
            var patch = ResidentEditDiffBuilder.BuildSeries1812Update(
                existing!,
                builtRequest,
                Series1812ResidentHelper.PhoneAllowedForSlot(existing!.DirectoryCode));
            if (patch is not null)
            {
                await _vm.UpdateResidentAsync(existing!.DirectoryCode, patch);
            }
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
}
