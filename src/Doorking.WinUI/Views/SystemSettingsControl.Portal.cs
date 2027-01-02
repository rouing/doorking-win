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

            OnPropertyChanged(nameof(HasLoadedOpenableRelays));
            OnPropertyChanged(nameof(PortalEnabled));
            OnPropertyChanged(nameof(PortalBuzzEnabled));
            OnPropertyChanged(nameof(PortalRequirePasskeyForBuzz));
            OnPropertyChanged(nameof(PortalShowSnapshots));
            OnPropertyChanged(nameof(PortalAllowRequests));
            OnPropertyChanged(nameof(PortalAllowSocialLogin));
            OnPropertyChanged(nameof(PortalAutoSendReroll));
            OnPropertyChanged(nameof(PortalAutoSendVisibility));
            OnPropertyChanged(nameof(PortalMaxRerollsPerDay));
            OnPropertyChanged(nameof(CanEditAutoSendReroll));
            OnPropertyChanged(nameof(CanEditAutoSendVisibility));

            RebuildPortalBuzzRelayCheckBoxes();
            DormantNoteHelper.BindNotes(PortalDormantInfoBar, _vm.PortalDormantNotes, "Stored portal settings");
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
        var storedAreaCodes = _vm.GetEffectiveGateConfigField("areaCodes", defaults?.AreaCodes ?? "10 Area Codes");

        OnPropertyChanged(nameof(GateConfigSiteName));
        OnPropertyChanged(nameof(GateConfigSiteNamePlaceholder));
        XamlHelpers.SelectComboByTag(GateConfigMemoryCombo, _vm.GetEffectiveGateConfigField("memorySize", defaults?.MemorySize ?? "1000"), 0);
        RebuildAreaCodeOptions(storedAreaCodes);
        XamlHelpers.SelectComboByTag(GateConfigAreaCodesCombo, storedAreaCodes, 0);
        XamlHelpers.SelectComboByTag(GateConfigApbCombo, _vm.GetEffectiveGateConfigField("antiPassBack", defaults?.AntiPassBack ?? "N"), 0);
        XamlHelpers.SelectComboByTag(GateConfigInterfaceCombo, _vm.GetEffectiveGateConfigField("interface1816", defaults?.Interface1816 ?? "N"), 0);

        TrackerEnabledToggle.IsOn = _vm.Prefs?.Tracker?.Enabled == true;
        ShowFloorsToggle.IsOn = _vm.Prefs?.Features?.Floors ?? true;
        ShowElevatorsToggle.IsOn = _vm.Prefs?.Features?.Elevators ?? true;
        DormantNoteHelper.BindNotes(TrackerDormantInfoBar, _vm.TrackerDormantNotes, "Stored Tracker settings");
        DormantNoteHelper.BindNotes(GateConfigDormantInfoBar, _vm.GateConfigDormantNotes, "Stored gate settings not in use");
        OnPropertyChanged(nameof(SupportsApb));
        OnPropertyChanged(nameof(SupportsElevators));
        OnPropertyChanged(nameof(ShowElevatorsHiddenHint));
        OnPropertyChanged(nameof(SupportsDirDigits));
        OnPropertyChanged(nameof(ShowTrackerCard));
        OnPropertyChanged(nameof(TrackerCardDescription));

        if (_lastSyncedDirDigits != _vm.DirDigits
            || !string.Equals(_lastSyncedDirDigitsGatePhone, _vm.GatePhone, StringComparison.Ordinal))
        {
            _lastSyncedDirDigits = _vm.DirDigits;
            _lastSyncedDirDigitsGatePhone = _vm.GatePhone;
            XamlHelpers.SelectComboByTag(DirDigitsComboBox, _vm.DirDigits.ToString(CultureInfo.InvariantCulture), 2);
        }
    }

    private int? _lastSyncedDirDigits;
    private string? _lastSyncedDirDigitsGatePhone;
    private string? _portalBuzzRelaysSignature;
    private readonly Dictionary<int, CheckBox> _portalBuzzRelayBoxes = [];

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
            await ShowExtraRecipientDialogAsync(existing: null, editRowId: null);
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
            await ShowExtraRecipientDialogAsync(item.Recipient, item.RowId);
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
            var openedPrefsRevision = _vm.DisplayedPrefsRevision;
            if (!await ConfirmActionAsync(
                "Remove Extra Recipient",
                $"Remove \"{item.DisplayTitle}\" from extra alert email recipients? Click \"Save Alert Settings\" afterward to apply.",
                "Remove"))
            {
                return;
            }

            var removeError = _vm.RemoveAlertRecipientRow(item.RowId, openedPrefsRevision, item.Recipient);
            ApplySync(SyncFlags.Status | SyncFlags.ExtraRecipients, forceRebuild: false);
            if (removeError is not null)
            {
                ErrorText = removeError;
            }
        }, msg => ErrorText = msg, "SystemSettingsControl.OnRemoveExtraRecipientClick");
    }

    private async Task ShowExtraRecipientDialogAsync(AlertExtraRecipient? existing, Guid? editRowId)
    {
        var expectedPrefsRevision = _vm.DisplayedPrefsRevision;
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

        var form = new StackPanel { Spacing = 12, MinWidth = 420 };
        form.Children.Add(emailBox);
        form.Children.Add(labelBox);
        form.Children.Add(categoriesHeader);
        form.Children.Add(categoriesPanel);
        form.Children.Add(validationText);

        var isEditing = editRowId.HasValue;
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

                    var currentRows = _vm.GetVisibleAlertRecipientRows();
                    var duplicate = currentRows.Any(r =>
                        (!editRowId.HasValue || r.Id != editRowId.Value)
                        && string.Equals(r.Email.Trim(), email, StringComparison.OrdinalIgnoreCase));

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

        var newEmail = (emailBox.Text ?? string.Empty).Trim();
        var error = _vm.SetAlertRecipientRow(
            editRowId,
            new AlertExtraRecipient
            {
                Email = newEmail,
                Label = trimmedLabel.Length > 0 ? trimmedLabel : null,
                Categories = selectedCategories,
            },
            expectedPrefsRevision,
            existing);
        ApplySync(SyncFlags.Status | SyncFlags.ExtraRecipients, forceRebuild: false);
        if (error is not null)
        {
            ErrorText = error;
        }
    }

    private async void OnSaveAlertSettingsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.SaveAlertEditsAsync();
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

        var maxRelays = _vm.MaxRelays;
        var openable = _vm.OpenableRelays
            .Where(r => r < maxRelays)
            .ToList();
        var labels = _vm.Prefs?.RelayLabels;
        var selectedRelays = _vm.GetEffectivePortalBuzzRelays();
        var sig = string.Join('|', openable.Select(r => $"{r}:{RelayHelper.GetRelayLabel(r, labels)}"));

        if (string.Equals(_portalBuzzRelaysSignature, sig, StringComparison.Ordinal) && _portalBuzzRelayBoxes.Count == openable.Count)
        {
            foreach (var relay in openable)
            {
                if (_portalBuzzRelayBoxes.TryGetValue(relay, out var existing))
                {
                    existing.IsChecked = selectedRelays.Contains(relay);
                }
            }

            return;
        }

        _portalBuzzRelaysSignature = sig;
        _portalBuzzRelayBoxes.Clear();
        PortalBuzzRelaysPanel.Children.Clear();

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
                IsChecked = selectedRelays.Contains(relayIndex),
            };
            AutomationProperties.SetAutomationId(box, $"SysPortalBuzzRelay_{relayIndex}");
            box.Checked += (_, _) =>
            {
                if (_isSyncingForms)
                {
                    return;
                }

                var next = _vm.GetEffectivePortalBuzzRelays();
                next.Add(relayIndex);
                _vm.SetPortalField("buzzRelays", string.Join(',', next.Order()));
            };
            box.Unchecked += (_, _) =>
            {
                if (_isSyncingForms)
                {
                    return;
                }

                var next = _vm.GetEffectivePortalBuzzRelays();
                next.Remove(relayIndex);
                _vm.SetPortalField("buzzRelays", string.Join(',', next.Order()));
            };
            _portalBuzzRelayBoxes[relayIndex] = box;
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

    private void OnGateConfigComboChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingForms || sender is not ComboBox combo)
        {
            return;
        }

        if (ReferenceEquals(combo, GateConfigMemoryCombo))
        {
            _vm.SetGateConfigField("memorySize", GetSelectedComboTag(combo, "1000"));
        }
        else if (ReferenceEquals(combo, GateConfigAreaCodesCombo))
        {
            _vm.SetGateConfigField("areaCodes", GetSelectedComboTag(combo, "10 Area Codes"));
        }
        else if (ReferenceEquals(combo, GateConfigApbCombo))
        {
            _vm.SetGateConfigField("antiPassBack", GetSelectedComboTag(combo, "N"));
        }
        else if (ReferenceEquals(combo, GateConfigInterfaceCombo))
        {
            _vm.SetGateConfigField("interface1816", GetSelectedComboTag(combo, "N"));
        }
    }

    private async void OnSaveGateConfigClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.SaveGateConfigEditsAsync();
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
            ApplySync(SyncFlags.Status | SyncFlags.PrefsGateConfig | SyncFlags.PrefsPortal | SyncFlags.CameraRelays, forceRebuild: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnTrackerEnabledToggled");
    }

    private async void OnFeaturesToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingForms || ShowFloorsToggle is null || ShowElevatorsToggle is null)
        {
            return;
        }

        var update = ReferenceEquals(sender, ShowFloorsToggle)
            ? new FeaturesPrefsUpdate(Floors: ShowFloorsToggle.IsOn)
            : ReferenceEquals(sender, ShowElevatorsToggle)
                ? new FeaturesPrefsUpdate(Elevators: ShowElevatorsToggle.IsOn)
                : null;
        if (update is null)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.SaveFeaturesAsync(update);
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
            await _vm.SavePortalEditsAsync();
            ApplySync(
                SyncFlags.Status | SyncFlags.PrefsPortal,
                forceRebuild: string.IsNullOrWhiteSpace(_vm.ErrorMessage));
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

            var gatePhone = _vm.GatePhone;
            var deleted = await _vm.DeleteGateDataAsync();
            SyncFromVm(syncFormFields: false);
            if (deleted)
            {
                GateDataDeleted?.Invoke(this, gatePhone);
            }
        }, msg => ErrorText = msg, "SystemSettingsControl.OnDeleteGateDataClick");
    }
}
