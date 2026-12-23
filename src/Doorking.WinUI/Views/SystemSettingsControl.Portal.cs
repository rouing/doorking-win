using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Doorking.Core.Domain;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Doorking.WinUI.Views;

/// <summary>Resident portal preferences, alerts, gate configuration, requests, reports, and destructive actions for System Settings.</summary>
public sealed partial class SystemSettingsControl
{
    private void SyncPortalFormFromVm(bool forceRebuild)
    {
        _isSyncingForms = true;
        try
        {
            if (RequireStrongAdminToggle is not null)
            {
                RequireStrongAdminToggle.IsOn = _vm.Prefs?.RequireStrongAdmin == true;
            }

            if (_vm.Prefs?.ResidentPortal is { } portal)
            {
                PortalEnabled = portal.Enabled;
                PortalBuzzEnabled = portal.BuzzEnabled;
                PortalRequirePasskeyForBuzz = portal.RequirePasskeyForBuzz;
                PortalShowSnapshots = portal.ShowSnapshots;
                PortalAllowRequests = portal.AllowRequests;
                PortalAllowSocialLogin = portal.AllowSocialLogin;
                PortalAutoSendReroll = portal.AutoSendReroll;
                PortalAutoSendVisibility = portal.AutoSendVisibility;
                PortalMaxRerollsPerDay = portal.MaxRerollsPerDay;

                _selectedPortalBuzzRelays.Clear();
                if (portal.BuzzRelays is not null)
                {
                    foreach (var relay in portal.BuzzRelays)
                    {
                        _selectedPortalBuzzRelays.Add(relay);
                    }
                }

                _portalBuzzRelaysDirty = false;
            }

            var buzzSig = BuildPortalBuzzRelaysSignature();
            if (forceRebuild || !string.Equals(_lastPortalBuzzRelaysSignature, buzzSig, StringComparison.Ordinal))
            {
                _lastPortalBuzzRelaysSignature = buzzSig;
                RebuildPortalBuzzRelayCheckBoxes();
            }
        }
        finally
        {
            _isSyncingForms = false;
        }
    }

    private void SyncGateConfigFormFromVm()
    {
        if (GateConfigSiteNameBox is null
            || GateConfigMemoryCombo is null
            || GateConfigAreaCodesCombo is null
            || GateConfigApbCombo is null
            || GateConfigInterfaceCombo is null
            || TrackerEnabledToggle is null
            || ShowFloorsToggle is null
            || ShowElevatorsToggle is null
            || DirDigitsComboBox is null)
        {
            return;
        }

        var defaults = _shellVm.Session?.Defaults;
        var cfg = _vm.Prefs?.GateConfig;
        var storedAreaCodes = !string.IsNullOrWhiteSpace(cfg?.AreaCodes)
            ? cfg!.AreaCodes
            : defaults?.AreaCodes ?? "10 Area Codes";

        GateConfigSiteNameBox.Text = !string.IsNullOrWhiteSpace(cfg?.SiteName)
            ? cfg!.SiteName
            : defaults?.SiteName ?? string.Empty;
        XamlHelpers.SelectComboByTag(GateConfigMemoryCombo, !string.IsNullOrWhiteSpace(cfg?.MemorySize) ? cfg!.MemorySize : defaults?.MemorySize ?? "1000", 0);
        RebuildAreaCodeOptions(storedAreaCodes);
        XamlHelpers.SelectComboByTag(GateConfigAreaCodesCombo, storedAreaCodes, 0);
        XamlHelpers.SelectComboByTag(GateConfigApbCombo, !string.IsNullOrWhiteSpace(cfg?.AntiPassBack) ? cfg!.AntiPassBack : defaults?.AntiPassBack ?? "N", 0);
        XamlHelpers.SelectComboByTag(GateConfigInterfaceCombo, !string.IsNullOrWhiteSpace(cfg?.Interface1816) ? cfg!.Interface1816 : defaults?.Interface1816 ?? "N", 0);

        TrackerEnabledToggle.IsOn = _vm.Prefs?.Tracker?.Enabled == true;
        ShowFloorsToggle.IsOn = _vm.Prefs?.Features?.Floors ?? true;
        ShowElevatorsToggle.IsOn = _vm.Prefs?.Features?.Elevators ?? true;
        OnPropertyChanged(nameof(SupportsApb));
        OnPropertyChanged(nameof(SupportsElevators));
        OnPropertyChanged(nameof(ShowTrackerCard));
        OnPropertyChanged(nameof(TrackerCardDescription));

        XamlHelpers.SelectComboByTag(DirDigitsComboBox, _vm.DirDigits.ToString(CultureInfo.InvariantCulture), 2);
    }

    private void RebuildAreaCodeOptions(string storedValue)
    {
        if (GateConfigAreaCodesCombo is null)
        {
            return;
        }

        var modes = _vm.AreaCodeModes;
        var labels = new List<string>();
        if (modes.Count > 0)
        {
            foreach (var mode in modes)
            {
                labels.Add(mode == 255 ? "255 Area Codes" : mode == 10 ? "10 Area Codes" : $"{mode} Area Codes");
            }
        }
        else
        {
            labels.Add("10 Area Codes");
            labels.Add("255 Area Codes");
        }

        if (!string.IsNullOrWhiteSpace(storedValue) && !labels.Contains(storedValue, StringComparer.OrdinalIgnoreCase))
        {
            labels.Add(storedValue);
        }

        GateConfigAreaCodesCombo.Items.Clear();
        foreach (var label in labels)
        {
            GateConfigAreaCodesCombo.Items.Add(new ComboBoxItem { Content = label, Tag = label });
        }
    }

    private async void OnAddExtraRecipientClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await ShowExtraRecipientDialogAsync(existing: null, editIndex: null);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnAddExtraRecipientClick");
    }

    private async void OnEditExtraRecipientClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AlertExtraRecipientDisplayItem item })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            await ShowExtraRecipientDialogAsync(item.Recipient, item.Index);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnEditExtraRecipientClick");
    }

    private async void OnRemoveExtraRecipientClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AlertExtraRecipientDisplayItem item })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            if (!await ConfirmActionAsync(
                "Remove Extra Recipient",
                $"Remove \"{item.DisplayTitle}\" from extra alert email recipients? Click \"Save Alert Settings\" afterward to apply.",
                "Remove"))
            {
                return;
            }

            _vm.RemoveExtraRecipient(item.Index);
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnRemoveExtraRecipientClick");
    }

    private async Task ShowExtraRecipientDialogAsync(AlertExtraRecipient? existing, int? editIndex)
    {
        var emailBox = new TextBox
        {
            Header = "Email Address",
            PlaceholderText = "manager@example.com",
            Text = existing?.Email ?? string.Empty,
        };
        AutomationProperties.SetAutomationId(emailBox, "SysExtraRecipientEmailBox");

        var labelBox = new TextBox
        {
            Header = "Label (optional)",
            PlaceholderText = "e.g. Property Manager",
            MaxLength = 60,
            Text = existing?.Label ?? string.Empty,
        };
        AutomationProperties.SetAutomationId(labelBox, "SysExtraRecipientLabelBox");

        var initialCategories = existing is not null
            ? new HashSet<string>(existing.Categories, StringComparer.Ordinal)
            : new HashSet<string>(AlertCategories.OperationalKeys, StringComparer.Ordinal);

        var categoryBoxes = new List<(string Key, CheckBox Box)>(AlertCategories.All.Count);
        var categoriesPanel = new StackPanel { Spacing = 4 };
        foreach (var cat in AlertCategories.All)
        {
            var cb = new CheckBox
            {
                Content = cat.Label,
                IsChecked = initialCategories.Contains(cat.Key),
            };
            AutomationProperties.SetAutomationId(cb, $"SysExtraRecipientCat_{cat.Key}");
            categoryBoxes.Add((cat.Key, cb));
            categoriesPanel.Children.Add(cb);
        }

        var categoriesHeader = new TextBlock { Text = "Alert Categories" };
        if (Application.Current.Resources.TryGetValue("BodyStrongTextBlockStyle", out var strongObj)
            && strongObj is Style strongStyle)
        {
            categoriesHeader.Style = strongStyle;
        }

        var validationText = CreateValidationTextBlock();
        var currentRecipients = _vm.Snapshot(_vm.ExtraRecipients);

        var form = new StackPanel { Spacing = 12, MinWidth = 420 };
        form.Children.Add(emailBox);
        form.Children.Add(labelBox);
        form.Children.Add(categoriesHeader);
        form.Children.Add(categoriesPanel);
        form.Children.Add(validationText);

        var isEditing = editIndex.HasValue;
        var result = await _dialogService.ShowAsync(
            () => XamlRoot,
            root =>
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = root,
                    Title = isEditing ? "Edit Extra Recipient" : "Add Extra Recipient",
                    Content = new ScrollViewer
                    {
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        MaxHeight = 480,
                        Content = form,
                    },
                    PrimaryButtonText = isEditing ? "Update" : "Add",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary,
                };
                AutomationProperties.SetAutomationId(dialog, "SysExtraRecipientDialog");

                dialog.PrimaryButtonClick += (_, args) =>
                {
                    var email = (emailBox.Text ?? string.Empty).Trim();
                    if (!IsValidEmailAddress(email))
                    {
                        validationText.Text = "Enter a valid email address.";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    var duplicate = false;
                    for (var i = 0; i < currentRecipients.Count; i++)
                    {
                        if (editIndex.HasValue && i == editIndex.Value)
                        {
                            continue;
                        }

                        if (string.Equals(currentRecipients[i].Email, email, StringComparison.OrdinalIgnoreCase))
                        {
                            duplicate = true;
                            break;
                        }
                    }

                    if (duplicate)
                    {
                        validationText.Text = "This email address is already in the extra recipients list.";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    if (!categoryBoxes.Any(static entry => entry.Box.IsChecked == true))
                    {
                        validationText.Text = "Select at least one alert category.";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                    }
                };

                return dialog;
            });

        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        var trimmedLabel = (labelBox.Text ?? string.Empty).Trim();
        var selectedCategories = categoryBoxes
            .Where(static entry => entry.Box.IsChecked == true)
            .Select(static entry => entry.Key)
            .ToList();

        _vm.AddOrUpdateExtraRecipient(
            new AlertExtraRecipient
            {
                Email = (emailBox.Text ?? string.Empty).Trim(),
                Label = trimmedLabel.Length > 0 ? trimmedLabel : null,
                Categories = selectedCategories,
            },
            editIndex);
        SyncFromVm(syncFormFields: false);
    }

    private async void OnSaveAlertSettingsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            _vm.RepeatedDeniedEnabled = RepeatedDeniedEnabled;
            _vm.RepeatedDeniedThreshold = Math.Clamp(
                (int)Math.Round(RepeatedDeniedThreshold),
                SystemSettingsViewModel.MinRepeatedDeniedThreshold,
                SystemSettingsViewModel.MaxRepeatedDeniedThreshold);
            _vm.RepeatedDeniedWindowMinutes = Math.Clamp(
                (int)Math.Round(RepeatedDeniedWindowMinutes),
                SystemSettingsViewModel.MinRepeatedDeniedWindowMinutes,
                SystemSettingsViewModel.MaxRepeatedDeniedWindowMinutes);

            await _vm.SaveAlertSettingsAsync();
            ApplySync(SyncFlags.Status | SyncFlags.PrefsGeneral | SyncFlags.ExtraRecipients, forceRebuild: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnSaveAlertSettingsClick");
    }

    private async void OnSendTestAlertClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var category = GetSelectedComboTag(TestAlertCategoryCombo, AlertCategories.GateFailures);
            await _vm.SendTestAlertAsync(category);
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnSendTestAlertClick");
    }

    private static bool IsValidEmailAddress(string email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Any(char.IsWhiteSpace))
        {
            return false;
        }

        var atIndex = email.IndexOf('@');
        if (atIndex <= 0 || atIndex != email.LastIndexOf('@'))
        {
            return false;
        }

        var dotIndex = email.IndexOf('.', atIndex + 1);
        return dotIndex > atIndex + 1 && dotIndex < email.Length - 1;
    }

    private void RebuildPortalBuzzRelayCheckBoxes()
    {
        if (PortalBuzzRelaysPanel is null)
        {
            return;
        }

        PortalBuzzRelaysPanel.Children.Clear();
        var maxRelays = _vm.MaxRelays;
        var openable = _vm.OpenableRelays
            .Where(r => r < maxRelays)
            .ToList();
        var labels = _vm.Prefs?.RelayLabels;

        if (openable.Count == 0)
        {
            PortalBuzzRelaysPanel.Children.Add(new TextBlock
            {
                Text = "No openable relays available for this gate.",
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        foreach (var relay in openable)
        {
            var relayIndex = relay;
            var label = RelayHelper.GetRelayLabel(relayIndex, labels);
            var box = new CheckBox
            {
                Content = $"{label} (Relay {relayIndex})",
                IsChecked = _selectedPortalBuzzRelays.Contains(relayIndex),
            };
            AutomationProperties.SetAutomationId(box, $"SysPortalBuzzRelay_{relayIndex}");
            box.Checked += (_, _) =>
            {
                _selectedPortalBuzzRelays.Add(relayIndex);
                if (!_isSyncingForms)
                {
                    _portalBuzzRelaysDirty = true;
                }
            };
            box.Unchecked += (_, _) =>
            {
                _selectedPortalBuzzRelays.Remove(relayIndex);
                if (!_isSyncingForms)
                {
                    _portalBuzzRelaysDirty = true;
                }
            };
            PortalBuzzRelaysPanel.Children.Add(box);
        }
    }

    private async void OnRequireStrongAdminToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingForms || RequireStrongAdminToggle is null)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.SaveRequireStrongAdminAsync(RequireStrongAdminToggle.IsOn);
            ApplySync(SyncFlags.Status | SyncFlags.PrefsPortal, forceRebuild: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnRequireStrongAdminToggled");
    }

    private async void OnApproveAndApplyRequestClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ResidentRequestDto req })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.ReviewResidentRequestAsync(req.Id, "approved", apply: true);
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnApproveAndApplyRequestClick");
    }

    private async void OnApproveRequestClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ResidentRequestDto req })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.ReviewResidentRequestAsync(req.Id, "approved", apply: false);
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnApproveRequestClick");
    }

    private async void OnRejectRequestClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ResidentRequestDto req })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            if (!await ConfirmActionAsync("Reject Resident Request", $"Reject this {req.Kind} request from #{req.DirectoryCode}?", "Reject"))
            {
                return;
            }

            await _vm.ReviewResidentRequestAsync(req.Id, "rejected", apply: false);
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnRejectRequestClick");
    }

    private async void OnResolveReportClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: SuspiciousReportDto report })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var noteBox = new TextBox
            {
                Header = "Resolution Note (optional)",
                PlaceholderText = "Add a review note for the audit trail",
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 80,
            };
            AutomationProperties.SetAutomationId(noteBox, "SysResolveReportNoteBox");

            var content = new StackPanel { Spacing = 12, MinWidth = 400 };
            content.Children.Add(new TextBlock
            {
                Text = report.TxSummary ?? string.Empty,
                TextWrapping = TextWrapping.Wrap,
            });
            content.Children.Add(noteBox);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Resolve Suspicious Report",
                        Content = content,
                        PrimaryButtonText = "Resolve",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "SysResolveReportDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            await _vm.ResolveSuspiciousReportAsync(report.Id, noteBox.Text.Trim());
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnResolveReportClick");
    }

    private async void OnSaveGateConfigClick(object sender, RoutedEventArgs e)
    {
        if (GateConfigSiteNameBox is null
            || GateConfigMemoryCombo is null
            || GateConfigAreaCodesCombo is null
            || GateConfigApbCombo is null
            || GateConfigInterfaceCombo is null)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var cfg = new GateConfigDto
            {
                SiteName = (GateConfigSiteNameBox.Text ?? string.Empty).Trim(),
                MemorySize = GetSelectedComboTag(GateConfigMemoryCombo, "1000"),
                AreaCodes = GetSelectedComboTag(GateConfigAreaCodesCombo, "10 Area Codes"),
                AntiPassBack = GetSelectedComboTag(GateConfigApbCombo, "N"),
                Interface1816 = GetSelectedComboTag(GateConfigInterfaceCombo, "N"),
            };

            await _vm.SaveGateConfigAsync(cfg);
            ApplySync(SyncFlags.Status | SyncFlags.PrefsGateConfig, forceRebuild: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnSaveGateConfigClick");
    }

    private async void OnTrackerEnabledToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingForms || TrackerEnabledToggle is null)
        {
            return;
        }

        if (TrackerEnabledToggle.IsOn && !_vm.SupportsTracker)
        {
            _isSyncingForms = true;
            try
            {
                TrackerEnabledToggle.IsOn = false;
            }
            finally
            {
                _isSyncingForms = false;
            }

            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.SaveTrackerEnabledAsync(TrackerEnabledToggle.IsOn);
            ApplySync(SyncFlags.Status | SyncFlags.PrefsGateConfig | SyncFlags.PrefsPortal | SyncFlags.Cameras, forceRebuild: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnTrackerEnabledToggled");
    }

    private async void OnFeaturesToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingForms || ShowFloorsToggle is null || ShowElevatorsToggle is null)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.SaveFeaturesAsync(new GateFeaturesDto
            {
                Floors = ShowFloorsToggle.IsOn,
                Elevators = ShowElevatorsToggle.IsOn,
            });
            ApplySync(SyncFlags.Status | SyncFlags.PrefsGateConfig, forceRebuild: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnFeaturesToggled");
    }

    private async void OnChangeDirDigitsClick(object sender, RoutedEventArgs e)
    {
        if (DirDigitsComboBox is null)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var raw = GetSelectedComboTag(DirDigitsComboBox, "3");
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var targetDigits))
            {
                return;
            }

            var current = _vm.DirDigits;
            if (targetDigits == current)
            {
                BannerText = $"Directory code length is already {targetDigits} digits.";
                return;
            }

            var decreasing = targetDigits < current;
            var title = decreasing
                ? $"Decrease to {targetDigits} digits?"
                : $"Increase to {targetDigits} digits?";
            var message = decreasing
                ? $"Decreasing from {current} to {targetDigits} digits DESTROYS ALL RESIDENT DATA in the working copy (directory, phone numbers, cards, area codes)."
                : $"Increase directory codes from {current} to {targetDigits} digits? Existing codes will get leading zeros. Decreasing later clears all resident data.";
            var actionLabel = decreasing ? "Destroy Resident Data & Change" : "Change Digits";

            if (!await ConfirmActionAsync(title, message, actionLabel))
            {
                _isSyncingForms = true;
                try
                {
                    if (DirDigitsComboBox is not null)
                    {
                        XamlHelpers.SelectComboByTag(DirDigitsComboBox, current.ToString(CultureInfo.InvariantCulture), 2);
                    }
                }
                finally
                {
                    _isSyncingForms = false;
                }

                return;
            }

            await _vm.ChangeDirDigitsAsync(targetDigits, confirm: decreasing);
            ApplySync(SyncFlags.Status | SyncFlags.PrefsGateConfig, forceRebuild: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnChangeDirDigitsClick");
    }

    private async void OnDownloadWorkingCopyFileClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string fileName } || string.IsNullOrWhiteSpace(fileName))
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var bytes = await _vm.DownloadWorkingCopyFileAsync(fileName);
            SyncFromVm(syncFormFields: false);
            if (bytes is null || bytes.Length == 0)
            {
                return;
            }

            var window = App.CurrentApp.MainWindow;
            if (window is null)
            {
                return;
            }

            var ext = Path.GetExtension(fileName);
            if (string.IsNullOrWhiteSpace(ext))
            {
                ext = ".bin";
            }

            var picker = new FileSavePicker(window.AppWindow.Id)
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = Path.GetFileNameWithoutExtension(fileName),
            };
            picker.FileTypeChoices.Add("DoorKing Binary File", (string[])[ext]);

            var file = await picker.PickSaveFileAsync();
            if (file is not null)
            {
                await File.WriteAllBytesAsync(file.Path, bytes);
                BannerText = $"Saved {Path.GetFileName(file.Path)}.";
            }
        }, msg => ErrorText = msg, "SystemSettingsControl.OnDownloadWorkingCopyFileClick");
    }

    private async void OnSavePortalPrefsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var existing = _vm.Prefs?.ResidentPortal;
            var maxRerolls = Math.Clamp((int)Math.Round(PortalMaxRerollsPerDay), 0, 20);
            List<int>? buzzRelays = null;
            if (_portalBuzzRelaysDirty && _vm.HasLoadedOpenableRelays)
            {
                var maxRelays = _vm.MaxRelays;
                var openableSet = new HashSet<int>(_vm.OpenableRelays.Where(r => r < maxRelays));
                buzzRelays = _selectedPortalBuzzRelays
                    .Where(openableSet.Contains)
                    .OrderBy(static r => r)
                    .ToList();
            }

            var updated = new ResidentPortalPrefsUpdate
            {
                Enabled = existing is null || PortalEnabled != existing.Enabled ? PortalEnabled : null,
                BuzzEnabled = existing is null || PortalBuzzEnabled != existing.BuzzEnabled ? PortalBuzzEnabled : null,
                BuzzRelays = buzzRelays,
                RequirePasskeyForBuzz = existing is null || PortalRequirePasskeyForBuzz != existing.RequirePasskeyForBuzz ? PortalRequirePasskeyForBuzz : null,
                ShowSnapshots = existing is null || PortalShowSnapshots != existing.ShowSnapshots ? PortalShowSnapshots : null,
                AllowRequests = existing is null || PortalAllowRequests != existing.AllowRequests ? PortalAllowRequests : null,
                AllowSocialLogin = existing is null || PortalAllowSocialLogin != existing.AllowSocialLogin ? PortalAllowSocialLogin : null,
                AutoSendReroll = existing is null || PortalAutoSendReroll != existing.AutoSendReroll ? PortalAutoSendReroll : null,
                AutoSendVisibility = existing is null || PortalAutoSendVisibility != existing.AutoSendVisibility ? PortalAutoSendVisibility : null,
                MaxRerollsPerDay = existing is null || maxRerolls != existing.MaxRerollsPerDay ? maxRerolls : null,
            };

            await _vm.SavePortalPrefsAsync(updated);
            ApplySync(SyncFlags.Status | SyncFlags.PrefsPortal, forceRebuild: true);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnSavePortalPrefsClick");
    }

    private async void OnDeleteGateDataClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var confirmBox = new TextBox
            {
                Header = "Type DELETE to confirm",
                PlaceholderText = "DELETE",
            };
            AutomationProperties.SetAutomationId(confirmBox, "DeleteGateDataConfirmBox");

            var validationText = CreateValidationTextBlock();

            var content = new StackPanel { Spacing = 12, MinWidth = 420 };
            content.Children.Add(new TextBlock
            {
                Text = "This will permanently delete all local server data for this gate (residents cache, transactions, pull archives, schedules, and history). Your physical DoorKing board is unaffected.",
                TextWrapping = TextWrapping.Wrap,
            });
            content.Children.Add(confirmBox);
            content.Children.Add(validationText);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Delete all gate data",
                        Content = content,
                        PrimaryButtonText = "Delete all gate data",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Close,
                    };
                    AutomationProperties.SetAutomationId(dialog, "DeleteGateDataDialog");

                    dialog.PrimaryButtonClick += (_, args) =>
                    {
                        if (!string.Equals(confirmBox.Text.Trim(), "DELETE", StringComparison.Ordinal))
                        {
                            validationText.Text = "Type DELETE in all caps to confirm.";
                            validationText.Visibility = Visibility.Visible;
                            args.Cancel = true;
                        }
                    };

                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            var deleted = await _vm.DeleteGateDataAsync();
            SyncFromVm(syncFormFields: false);
            if (deleted)
            {
                GateDataDeleted?.Invoke(this, EventArgs.Empty);
            }
        }, msg => ErrorText = msg, "SystemSettingsControl.OnDeleteGateDataClick");
    }
}
