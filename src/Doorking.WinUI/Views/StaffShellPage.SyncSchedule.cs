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

/// <summary>ViewModel sync, branding, transaction filtering, conflict resolution, CSV import, and gate sync actions for StaffShellPage.</summary>
public sealed partial class StaffShellPage
{
    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var flags = MapDirtyFlags(e.PropertyName);
        if (flags == VmDirtyFlags.None)
        {
            return;
        }

        Interlocked.Or(ref _dirtyVmFlags, (int)flags);
        _vmCoalescer.Request(DispatcherQueue, FlushDirtyVmUpdates, "StaffShellPage.FlushDirtyVmUpdates");
    }

    private VmDirtyFlags MapDirtyFlags(string? propertyName)
    {
        if (string.IsNullOrEmpty(propertyName))
        {
            return VmDirtyFlags.All;
        }

        return propertyName switch
        {
            nameof(StaffGateViewModel.IsLoading) or nameof(StaffGateViewModel.IsRefreshing) =>
                (_vm.IsLoading || _vm.IsRefreshing)
                    ? VmDirtyFlags.Status
                    : VmDirtyFlags.Status | VmDirtyFlags.Residents | VmDirtyFlags.Transactions | VmDirtyFlags.PrefsAndMeta | VmDirtyFlags.Details,

            nameof(StaffGateViewModel.IsLoadingOlderTransactions) =>
                _vm.IsLoadingOlderTransactions
                    ? VmDirtyFlags.Status
                    : VmDirtyFlags.Status | VmDirtyFlags.Transactions | VmDirtyFlags.Details,

            nameof(StaffGateViewModel.IsRelaysBusy) =>
                _vm.IsRelaysBusy
                    ? VmDirtyFlags.Status
                    : VmDirtyFlags.Status | VmDirtyFlags.Relays,

            nameof(StaffGateViewModel.IsEditBusy)
            or nameof(StaffGateViewModel.IsSendPreviewBusy)
            or nameof(StaffGateViewModel.ErrorMessage)
            or nameof(StaffGateViewModel.BannerMessage)
            or nameof(StaffGateViewModel.GatePhone)
            or nameof(StaffGateViewModel.DirDigits) =>
                VmDirtyFlags.Status,

            nameof(StaffGateViewModel.HasWorkingCopyEdits)
            or nameof(StaffGateViewModel.PulledAt)
            or nameof(StaffGateViewModel.SavedAt)
            or nameof(StaffGateViewModel.ResidentCount)
            or nameof(StaffGateViewModel.VendorCount)
            or nameof(StaffGateViewModel.ShowEmptySlots)
            or nameof(StaffGateViewModel.SearchQuery)
            or nameof(StaffGateViewModel.SelectedDirectoryFilter) =>
                VmDirtyFlags.Status | VmDirtyFlags.Residents | VmDirtyFlags.Details,

            nameof(StaffGateViewModel.TxNextBefore) =>
                VmDirtyFlags.Status | VmDirtyFlags.Transactions | VmDirtyFlags.Details,

            nameof(StaffGateViewModel.RelaysCheckedAt) =>
                VmDirtyFlags.Relays,

            nameof(StaffGateViewModel.Prefs)
            or nameof(StaffGateViewModel.ShowElevators)
            or nameof(StaffGateViewModel.IsTrackerEnabled)
            or nameof(StaffGateViewModel.IsTracker1Enabled)
            or nameof(StaffGateViewModel.IsTracker2Enabled) =>
                VmDirtyFlags.PrefsAndMeta | VmDirtyFlags.Relays | VmDirtyFlags.Details,

            nameof(StaffGateViewModel.SupportsLiveRelays)
            or nameof(StaffGateViewModel.LiveRelaysUnavailableNote)
            or nameof(StaffGateViewModel.SupportsServerInitiated)
            or nameof(StaffGateViewModel.ServerInitiatedUnavailableNote)
            or nameof(StaffGateViewModel.SystemFamily)
            or nameof(StaffGateViewModel.Capabilities)
            or nameof(StaffGateViewModel.SupportsTracker)
            or nameof(StaffGateViewModel.SupportsSecurityLevels)
            or nameof(StaffGateViewModel.SupportsApb)
            or nameof(StaffGateViewModel.WritesEnabled)
            or nameof(StaffGateViewModel.WritesDisabledNote)
            or nameof(StaffGateViewModel.IsManualRelayRefreshOnly)
            or nameof(StaffGateViewModel.RelayStatusModeNote) =>
                VmDirtyFlags.Status | VmDirtyFlags.Relays | VmDirtyFlags.PrefsAndMeta | VmDirtyFlags.SendPreview,

            nameof(StaffGateViewModel.SendPreview)
            or nameof(StaffGateViewModel.ProfileBlockers)
            or nameof(StaffGateViewModel.HasProfileBlockers)
            or nameof(StaffGateViewModel.BridgeUnsafeWarning)
            or nameof(StaffGateViewModel.CanConfirmSend)
            or nameof(StaffGateViewModel.UsesFullImageSync)
            or nameof(StaffGateViewModel.FullImageSyncNote) =>
                VmDirtyFlags.SendPreview,

            nameof(StaffGateViewModel.CurrentJob)
            or nameof(StaffGateViewModel.IsOutOfBandConflict)
            or nameof(StaffGateViewModel.OutOfBandErrorMessage)
            or nameof(StaffGateViewModel.LinkOfflineNote) =>
                VmDirtyFlags.Job,

            _ => VmDirtyFlags.Status,
        };
    }

    private void FlushDirtyVmUpdates()
    {
        var flags = (VmDirtyFlags)Interlocked.Exchange(ref _dirtyVmFlags, 0);
        if (flags == VmDirtyFlags.None)
        {
            return;
        }

        if (!IsLoaded)
        {
            Interlocked.Or(ref _dirtyVmFlags, (int)flags);
            return;
        }

        SyncFromVm(flags);
    }

    private void OnShellVmPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            if (e.PropertyName is null or nameof(AppShellViewModel.ActiveGate))
            {
                var gate = _shellVm.ActiveGate;
                _vm.ApplyGateConnection(gate);
                BoardSettingsPaneControl?.ApplyGateCapabilities(gate?.Capabilities ?? GateCapabilities.EmptyRestricted, gate?.BoardInfo, gate?.OpenableRelays, gate?.PhoneNumber);
                LiveRelaysSettingsControl?.ApplyGateCapabilities(gate?.Capabilities ?? GateCapabilities.EmptyRestricted, gate?.BoardInfo, gate?.OpenableRelays, gate?.PhoneNumber);
                SystemSettingsPaneControl?.ApplyGateOpenableRelays(gate?.OpenableRelays);
                SchedulesPaneControl?.ApplyGateConnection(gate);
            }

            if (IsLoaded)
            {
                OnPropertyChanged(nameof(IsAdmin));
                OnPropertyChanged(nameof(CanAdminForceOverwrite));
                OnPropertyChanged(nameof(CanSwitchPortalMode));
                SyncGateBranding();
            }
        }, "StaffShellPage.OnShellVmPropertyChanged");

    private void SyncGateBranding()
    {
        var gate = _shellVm.ActiveGate;
        GateDisplayName = gate is not null
            ? XamlHelpers.FormatGateDisplayName(gate.SiteName, gate.PhoneNumber)
            : "DoorKing Gate Manager";

        var isDark = IsDarkTheme;
        var resolved = _shellVm.ResolveActiveGateBrand(BrandSurface.Compact, isDark);
        if (resolved.Uri is null)
        {
            resolved = _vm.ResolveBrand(isDark);
        }

        var nextUri = resolved.Uri;
        var nextIsBanner = resolved.IsBanner;
        if (!Equals(_gateLogoUri, nextUri))
        {
            _gateLogoUri = nextUri;
            _gateLogoFailed = false;
            GateLogoSource = nextUri is null ? null : new BitmapImage(nextUri);
        }

        if (_gateLogoIsBanner != nextIsBanner)
        {
            _gateLogoIsBanner = nextIsBanner;
            OnPropertyChanged(nameof(GateLogoMaxWidth));
        }

        OnPropertyChanged(nameof(ShowGateLogo));
        OnPropertyChanged(nameof(ShowGateSiteName));

        if (gate is not null)
        {
            GateSubtitle = ShowGateSiteName
                ? $"{GateDisplayName} · {gate.PhoneNumber} ({gate.Role})"
                : $"{gate.PhoneNumber} ({gate.Role})";
        }
    }

    private void OnGateLogoImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!_gateLogoFailed)
        {
            _gateLogoFailed = true;
            SyncGateBranding();
        }
    }

    private void SyncFromVm()
    {
        Interlocked.Exchange(ref _dirtyVmFlags, 0);
        SyncFromVm(VmDirtyFlags.All);
    }

    private void SyncFromVm(VmDirtyFlags flags)
    {
        if (!IsLoaded || flags == VmDirtyFlags.None)
        {
            return;
        }

        if ((flags & VmDirtyFlags.Status) != 0)
        {
            IsBusy = _vm.IsLoading || _vm.IsRefreshing || _vm.IsEditBusy;
            IsLoadingOlderTransactions = _vm.IsLoadingOlderTransactions;
            IsRelaysBusy = _vm.IsRelaysBusy;
            SupportsServerInitiated = _vm.SupportsServerInitiated;
            ServerInitiatedUnavailableNote = _vm.ServerInitiatedUnavailableNote;
            LiveRelaysUnavailableNote = string.IsNullOrEmpty(_vm.LiveRelaysUnavailableNote)
                ? ConnTypeHelper.GetLiveRelaysUnavailableNote(
                    _vm.ConnType,
                    _vm.SystemFamily,
                    _vm.Capabilities.LiveRelaysReason,
                    _vm.BoardRevision,
                    _vm.Capabilities.LiveRelaysMessage)
                : _vm.LiveRelaysUnavailableNote;
            if (SupportsLiveRelays != _vm.SupportsLiveRelays)
            {
                SupportsLiveRelays = _vm.SupportsLiveRelays;
                UpdateTrayQuickBuzzItems();
            }

            IsSendPreviewBusy = _vm.IsSendPreviewBusy;
            HasWorkingCopyEdits = _vm.HasWorkingCopyEdits;
            HasOlderTransactions = _vm.TxNextBefore.HasValue;
            ErrorText = _vm.ErrorMessage ?? string.Empty;
            BannerText = _vm.BannerMessage ?? string.Empty;

            if (_showEmptySlots != _vm.ShowEmptySlots)
            {
                _showEmptySlots = _vm.ShowEmptySlots;
                OnPropertyChanged(nameof(ShowEmptySlots));
            }

            OnPropertyChanged(nameof(CanSwitchPortalMode));
        }

        if ((flags & VmDirtyFlags.Residents) != 0)
        {
            SyncResidentsCollectionPreservingSelection();
            UiDispatcherHelper.SyncCollection(ConflictItems, _vm.Snapshot(_vm.Conflicts));
        }

        if ((flags & VmDirtyFlags.Transactions) != 0)
        {
            SyncFilteredTransactions();
        }

        if ((flags & VmDirtyFlags.Relays) != 0)
        {
            UiDispatcherHelper.SyncCollection(VisibleRelayItems, _vm.Snapshot(_vm.VisibleRelays));

            var timerItems = _vm.Snapshot(_vm.RelayTimers)
                .Select(timer => new RelayTimerDisplayItem(
                    timer,
                    _vm.GetRelayDisplayName(timer.Relay),
                    $"Auto-release: {XamlHelpers.FormatLocalDateTimeOrFallback(timer.ReleaseAt, timer.ReleaseAt)}"))
                .ToList();
            UiDispatcherHelper.SyncCollection(RelayTimerItems, timerItems);

            RelaysStatusText = !_vm.SupportsLiveRelays
                ? string.Empty
                : string.IsNullOrWhiteSpace(_vm.RelaysCheckedAt)
                    ? "Click Refresh State to view live relay state."
                    : $"Last checked: {TimestampFormatter.FormatLocalDateTime(_vm.RelaysCheckedAt)}";
        }

        if ((flags & VmDirtyFlags.PrefsAndMeta) != 0)
        {
            HasConfiguredCameras = _vm.Snapshot(_vm.ConfiguredCameras).Count > 0;

            _isSyncingTrackerSwitches = true;
            try
            {
                Tracker1Switch.IsOn = _vm.IsTracker1Enabled;
                Tracker2Switch.IsOn = _vm.IsTracker2Enabled;
            }
            finally
            {
                _isSyncingTrackerSwitches = false;
            }

            OnPropertyChanged(nameof(ShowElevatorPages));
            OnPropertyChanged(nameof(IsTrackerEnabled));
            OnPropertyChanged(nameof(IsSeries1812));
            OnPropertyChanged(nameof(IsNotSeries1812));
            OnPropertyChanged(nameof(SupportsTracker));
            OnPropertyChanged(nameof(SupportsSecurityLevels));
            OnPropertyChanged(nameof(SupportsApb));
            OnPropertyChanged(nameof(WritesEnabled));
            OnPropertyChanged(nameof(WritesDisabledNote));
            OnPropertyChanged(nameof(IsManualRelayRefreshOnly));
            OnPropertyChanged(nameof(RelayStatusModeNote));
            OnPropertyChanged(nameof(CanConfirmSendNow));
            UpdateTrayQuickBuzzItems();
        }

        if ((flags & VmDirtyFlags.SendPreview) != 0)
        {
            var preview = _vm.SendPreview;
            HasSendPreview = preview is not null;
            FullImageSyncNote = _vm.FullImageSyncNote;
            BridgeUnsafeWarning = _vm.BridgeUnsafeWarning;
            UiDispatcherHelper.SyncCollection(ProfileBlockerItems, _vm.ProfileBlockers);
            OnPropertyChanged(nameof(HasProfileBlockers));
            CanConfirmSend = _vm.CanConfirmSend;
            OnPropertyChanged(nameof(CanConfirmSendNow));
            if (preview is not null)
            {
                SendPreviewSummary = string.Format(
                    CultureInfo.CurrentCulture,
                    "{0} pending change(s) ready to send",
                    preview.Changes.Count);
                UiDispatcherHelper.SyncCollection(SendChangeItems, preview.Changes);
            }
            else if (SendChangeItems.Count > 0)
            {
                SendChangeItems.Clear();
            }
        }

        if ((flags & VmDirtyFlags.Job) != 0)
        {
            var job = _vm.CurrentJob;
            JobStateBadge = job is null
                ? "idle"
                : string.IsNullOrWhiteSpace(job.What)
                    ? job.State
                    : $"{job.State} · {job.What}";
            JobErrorText = job?.Error ?? string.Empty;
            IsOutOfBandConflict = _vm.IsOutOfBandConflict;
            OutOfBandErrorMessage = _vm.OutOfBandErrorMessage ?? string.Empty;
            OnPropertyChanged(nameof(CanAdminForceOverwrite));
            LinkOfflineText = _vm.LinkOfflineNote;
            UiDispatcherHelper.SyncCollection(JobLogLines, job?.Log ?? []);
        }

        if ((flags & VmDirtyFlags.Details) != 0)
        {
            RefreshSelectedResidentDetails(preserveDraftNote: true);
        }
    }

    private void SyncFilteredTransactions()
    {
        var query = TransactionSearchText.Trim();
        var visible = _vm.Snapshot(_vm.VisibleTransactions);

        IEnumerable<TransactionRowDto> filtered = visible;
        if (_activityRangeDays > 0 && visible.Count > 0)
        {
            var newestTs = visible.Max(static row => row.Ts);
            if (newestTs > 0)
            {
                var cutoff = newestTs - (_activityRangeDays * 86_400_000L);
                filtered = filtered.Where(row => row.Ts >= cutoff);
            }
        }

        if (query.Length > 0)
        {
            filtered = filtered.Where(row =>
                row.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.EventType.Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.DirectoryCode.Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.Access.Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.Relay.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (row.Number?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                || row.Date.Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.Time.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        UiDispatcherHelper.SyncCollection(TransactionItems, filtered.ToList());
    }

    private void UpdateTrayQuickBuzzItems()
    {
        IReadOnlyList<int> openable = _vm.SupportsLiveRelays
            ? _vm.GetOpenableRelays()
            : [];
        var signature = string.Join("|", openable.Select(r => $"{r}:{_vm.GetRelayDisplayName(r)}"));
        if (string.Equals(signature, _lastTraySignature, StringComparison.Ordinal))
        {
            return;
        }

        _lastTraySignature = signature;
        var entries = openable
            .Select(relay => new TrayQuickBuzzEntry(
                _vm.GetRelayDisplayName(relay),
                async () =>
                {
                    await _vm.PulseRelayAsync(relay);
                    SyncFromVm();
                }))
            .ToList();

        App.CurrentApp.MainWindow?.UpdateTrayQuickBuzz(entries);
    }

    private async void OnConflictKeepGateClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ConflictViewDto conflict })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                await _vm.DecideConflictAsync(conflict, "gate");
                SyncFromVm();
            }, msg => ErrorText = msg, "StaffShellPage.OnConflictKeepGateClick");
        }
    }

    private async void OnConflictKeepMineClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ConflictViewDto conflict })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                await _vm.DecideConflictAsync(conflict, "mine");
                SyncFromVm();
            }, msg => ErrorText = msg, "StaffShellPage.OnConflictKeepMineClick");
        }
    }

    private async void OnImportCsvClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var window = App.CurrentApp.MainWindow;
            if (window is null)
            {
                return;
            }

            var picker = new FileOpenPicker(window.AppWindow.Id)
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                ViewMode = PickerViewMode.List,
            };
            picker.FileTypeFilter.Add(".csv");

            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            string csvText;
            try
            {
                csvText = await File.ReadAllTextAsync(file.Path);
            }
            catch (Exception ex)
            {
                ErrorText = $"Could not read {Path.GetFileName(file.Path)}: {ex.Message}";
                return;
            }

            var modeCombo = new ComboBox
            {
                Header = "Import Mode",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                SelectedIndex = 0,
            };
            modeCombo.Items.Add(new ComboBoxItem { Content = "Merge (add new & update matching directory codes)", Tag = "merge" });
            modeCombo.Items.Add(new ComboBoxItem { Content = "Replace (overwrite working copy with CSV rows)", Tag = "replace" });
            AutomationProperties.SetAutomationId(modeCombo, "ImportCsvModeComboBox");

            var content = new StackPanel { Spacing = 12, MinWidth = 420 };
            content.Children.Add(new TextBlock
            {
                Text = $"Selected file: {Path.GetFileName(file.Path)}",
                TextWrapping = TextWrapping.Wrap,
            });
            content.Children.Add(modeCombo);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Import Residents CSV",
                        Content = content,
                        PrimaryButtonText = "Import",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "ImportCsvModeDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            var mode = (modeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "merge";
            await _vm.ImportResidentsCsvAsync(csvText, mode);
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnImportCsvClick");
    }

    private async void OnPullResidentsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.StartPullAsync("residents");
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnPullResidentsClick");
    }

    private async void OnPullTransactionsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.StartPullAsync("transactions");
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnPullTransactionsClick");
    }

    private async void OnPullSnapshotsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.StartPullAsync("snapshots");
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnPullSnapshotsClick");
    }

    private async void OnPreviewSendClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.LoadSendPreviewAsync();
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnPreviewSendClick");
    }

    private async void OnOutOfBandOverwriteClick(object sender, RoutedEventArgs e)
    {
        var conflict = _vm.OutOfBandConflict;
        if (!CanAdminForceOverwrite || conflict is null)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(new TextBlock { Text = "This system was programmed from another PC since the last pull.", TextWrapping = TextWrapping.Wrap });
            body.Children.Add(new TextBlock { Text = "Overwriting sends this app's copy over what is currently on the board.", TextWrapping = TextWrapping.Wrap });
            body.Children.Add(new TextBlock { Text = "This override is recorded in History.", TextWrapping = TextWrapping.Wrap });
            body.Children.Add(new TextBlock { Text = "Pull is the way to keep those changes from the board.", TextWrapping = TextWrapping.Wrap });

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Overwrite changes on gate?",
                        Content = body,
                        PrimaryButtonText = "Overwrite",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Close,
                    };
                    AutomationProperties.SetAutomationId(dialog, "OutOfBandOverwriteConfirmDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary || !IsAdmin)
            {
                return;
            }

            await _vm.OverwriteOutOfBandAsync(conflict);
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnOutOfBandOverwriteClick");
    }

    private async void OnConfirmSendClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!_vm.CanConfirmSend)
            {
                return;
            }

            var count = _vm.SendPreview?.Changes.Count ?? 0;
            var confirmText = string.Format(
                CultureInfo.CurrentCulture,
                "Write {0} pending change(s) to the DoorKing controller now?",
                count);
            var fullImageSyncNote = _vm.FullImageSyncNote;
            if (!string.IsNullOrEmpty(fullImageSyncNote))
            {
                confirmText += Environment.NewLine + Environment.NewLine + fullImageSyncNote;
            }

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Send Changes to Gate",
                        Content = new TextBlock
                        {
                            Text = confirmText,
                            TextWrapping = TextWrapping.Wrap,
                        },
                        PrimaryButtonText = "Send to Gate",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Close,
                    };
                    AutomationProperties.SetAutomationId(dialog, "ConfirmSendToGateDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            await _vm.ConfirmSendAsync();
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnConfirmSendClick");
    }

    private async void OnResetWorkingCopyClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Reset to Gate",
                        Content = new TextBlock
                        {
                            Text = "Discard all unsent working-copy changes and reset to the last gate pull?",
                            TextWrapping = TextWrapping.Wrap,
                        },
                        PrimaryButtonText = "Reset to Gate",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Close,
                    };
                    AutomationProperties.SetAutomationId(dialog, "ResetWorkingCopyDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            await _vm.ResetWorkingCopyAsync();
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnResetWorkingCopyClick");
    }
}
