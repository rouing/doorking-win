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

/// <summary>Camera channels, snapshots, and device association handlers for System Settings.</summary>
public sealed partial class SystemSettingsControl
{
    private void SyncCameraFormFromVm()
    {
        if (CamSerialBox is null
            || CamUsernameBox is null
            || CamPasswordBox is null
            || CamClockOffsetBox is null
            || CamModeCombo is null
            || CamEventsCombo is null
            || CamFramesCombo is null
            || CamFramesAfterCombo is null
            || CamClipTriesCombo is null
            || CamKeepDaysCombo is null
            || CamBackfillHoursBox is null
            || CamEnabledToggle is null)
        {
            return;
        }

        var cam = _vm.Cameras;
        var owner = _vm.Resources;
        if (!ReferenceEquals(_lastSyncedCameraOwner, owner) || !_vm.HasLoadedCameras)
        {
            CamPasswordBox.Password = string.Empty;
        }

        _lastSyncedCameraOwner = owner;
        _lastSyncedCameras = cam;
        _lastSyncedHasLoadedCameras = _vm.HasLoadedCameras;

        CamSerialBox.Text = cam?.Serial ?? string.Empty;
        CamUsernameBox.Text = cam?.Username ?? string.Empty;
        CamPasswordBox.PlaceholderText = cam is not null ? "Saved (leave blank to keep)" : "Enter recorder password";
        CamClockOffsetBox.Value = cam?.ClockOffset ?? 0;

        var mode = string.IsNullOrWhiteSpace(cam?.Mode) ? "snapshots" : cam!.Mode;
        XamlHelpers.SelectComboByTagOrAdd(CamModeCombo, mode, 0);
        XamlHelpers.SelectComboByTagOrAdd(CamEventsCombo, string.IsNullOrWhiteSpace(cam?.Events) ? "access" : cam!.Events, 0);
        XamlHelpers.SelectComboByTagOrAdd(CamFramesCombo, (cam?.Frames ?? 3).ToString(CultureInfo.InvariantCulture), 2);
        XamlHelpers.SelectComboByTagOrAdd(CamFramesAfterCombo, (cam?.FramesAfter ?? 0).ToString(CultureInfo.InvariantCulture), 0);
        XamlHelpers.SelectComboByTagOrAdd(CamClipTriesCombo, (cam?.ClipTries ?? 2).ToString(CultureInfo.InvariantCulture), 1);
        XamlHelpers.SelectComboByTagOrAdd(CamKeepDaysCombo, (cam?.KeepDays ?? 0).ToString(CultureInfo.InvariantCulture), 4);
        CamBackfillHoursBox.Value = cam?.BackfillHours ?? 24;
        CamEnabledToggle.IsOn = cam?.Enabled ?? true;

        UpdateCameraModeEnabledStates(string.Equals(mode, "video", StringComparison.OrdinalIgnoreCase));

        _cameraChannelDrafts.Clear();
        if (cam?.Channels is { Count: > 0 } channels)
        {
            foreach (var ch in channels.Take(8))
            {
                _cameraChannelDrafts.Add(new CameraChannelDto
                {
                    Channel = ch.Channel,
                    Name = ch.Name ?? string.Empty,
                    Relays = ch.Relays is not null ? [.. ch.Relays] : [],
                });
            }
        }

        RebuildCameraChannelRows();
    }

    private void UpdateCameraModeEnabledStates(bool isVideo)
    {
        if (CamFramesCombo is not null)
        {
            CamFramesCombo.IsEnabled = !isVideo;
        }

        if (CamFramesAfterCombo is not null)
        {
            CamFramesAfterCombo.IsEnabled = !isVideo;
        }

        if (CamClipTriesCombo is not null)
        {
            CamClipTriesCombo.IsEnabled = isVideo;
        }
    }

    private void RebuildCameraChannelRows()
    {
        if (CameraChannelsPanel is null)
        {
            return;
        }

        CameraChannelsPanel.Children.Clear();

        if (_cameraChannelDrafts.Count == 0)
        {
            var emptyText = new TextBlock
            {
                Text = "No camera channels configured. Click \"Add Channel\" to add up to 8 channel rows (channels 1–64).",
                TextWrapping = TextWrapping.Wrap,
            };
            ApplyCaptionSubtleStyle(emptyText);
            CameraChannelsPanel.Children.Add(emptyText);
            OnPropertyChanged(nameof(CanAddCameraChannel));
            return;
        }

        var openableRelays = _vm.OpenableRelays;
        var openableSet = new HashSet<int>(openableRelays);
        var relayLabels = _vm.Prefs?.RelayLabels;

        for (var i = 0; i < _cameraChannelDrafts.Count; i++)
        {
            var idx = i;
            var draft = _cameraChannelDrafts[idx];

            var rowStack = new StackPanel { Spacing = 8 };

            var topGrid = new Grid { ColumnSpacing = 8 };
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(108) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var chBox = new NumberBox
            {
                Header = "Channel #",
                Minimum = 1,
                Maximum = 64,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                Value = Math.Clamp(draft.Channel, 1, 64),
            };
            AutomationProperties.SetAutomationId(chBox, $"SysCamChannelNum_{idx}");
            chBox.ValueChanged += (_, args) =>
            {
                if (!double.IsNaN(args.NewValue))
                {
                    draft.Channel = Math.Clamp((int)Math.Round(args.NewValue), 1, 64);
                }
            };

            var nameBox = new TextBox
            {
                Header = "Channel Name",
                PlaceholderText = $"Channel {draft.Channel}",
                MaxLength = 40,
                Text = draft.Name ?? string.Empty,
            };
            AutomationProperties.SetAutomationId(nameBox, $"SysCamChannelName_{idx}");
            nameBox.TextChanged += (_, _) => draft.Name = nameBox.Text ?? string.Empty;

            var removeBtn = new Button
            {
                Content = "Remove",
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            AutomationProperties.SetAutomationId(removeBtn, $"SysCamChannelRemove_{idx}");
            removeBtn.Click += (_, _) =>
            {
                if (idx >= 0 && idx < _cameraChannelDrafts.Count)
                {
                    _cameraChannelDrafts.RemoveAt(idx);
                    RebuildCameraChannelRows();
                }
            };

            Grid.SetColumn(chBox, 0);
            Grid.SetColumn(nameBox, 1);
            Grid.SetColumn(removeBtn, 2);
            topGrid.Children.Add(chBox);
            topGrid.Children.Add(nameBox);
            topGrid.Children.Add(removeBtn);
            rowStack.Children.Add(topGrid);

            var displayRelays = openableRelays.Union(draft.Relays).OrderBy(static r => r).ToList();
            if (displayRelays.Count > 0)
            {
                var relayHint = new TextBlock
                {
                    Text = "Relay filter (leave all unchecked to capture on all relays):",
                    TextWrapping = TextWrapping.Wrap,
                };
                ApplyCaptionSubtleStyle(relayHint);
                rowStack.Children.Add(relayHint);

                var relayGrid = new Grid { ColumnSpacing = 12, RowSpacing = 4 };
                relayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                relayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                relayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var rowsCount = (displayRelays.Count + 2) / 3;
                for (var r = 0; r < rowsCount; r++)
                {
                    relayGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                }

                for (var rIdx = 0; rIdx < displayRelays.Count; rIdx++)
                {
                    var relayNum = displayRelays[rIdx];
                    var label = RelayHelper.GetRelayLabel(relayNum, relayLabels);
                    var isOpenable = openableSet.Contains(relayNum);
                    var cb = new CheckBox
                    {
                        Content = isOpenable
                            ? $"{label} (R{relayNum})"
                            : $"{label} (stored, not openable)",
                        IsChecked = draft.Relays.Contains(relayNum),
                    };
                    AutomationProperties.SetAutomationId(cb, $"SysCamCh{idx}_Relay{relayNum}");
                    cb.Checked += (_, _) =>
                    {
                        if (!draft.Relays.Contains(relayNum))
                        {
                            draft.Relays.Add(relayNum);
                            draft.Relays.Sort();
                        }
                    };
                    cb.Unchecked += (_, _) => draft.Relays.Remove(relayNum);
                    Grid.SetRow(cb, rIdx / 3);
                    Grid.SetColumn(cb, rIdx % 3);
                    relayGrid.Children.Add(cb);
                }

                rowStack.Children.Add(relayGrid);

                var nonOpenableStored = draft.Relays
                    .Where(r => !openableSet.Contains(r))
                    .OrderBy(static r => r)
                    .ToList();
                if (nonOpenableStored.Count > 0)
                {
                    var relaySummary = nonOpenableStored.Count == 1
                        ? $"Relay {nonOpenableStored[0]} is stored on this camera channel, not currently openable on this gate."
                        : $"Relays {string.Join(", ", nonOpenableStored)} are stored on this camera channel, not currently openable on this gate.";
                    rowStack.Children.Add(DormantNoteHelper.CreateInfoBar(
                        "Stored relay filter not openable",
                        $"{relaySummary} Leave checked to preserve or uncheck to remove.",
                        $"SysCamCh{idx}_DormantRelaysInfoBar"));
                }
            }

            var border = new Border
            {
                Padding = new Thickness(12, 10, 12, 10),
                Child = rowStack,
            };
            if (Application.Current.Resources.TryGetValue("ControlFillColorSecondaryBrush", out var bgObj)
                && bgObj is Microsoft.UI.Xaml.Media.Brush bgBrush)
            {
                border.Background = bgBrush;
            }

            if (Application.Current.Resources.TryGetValue("ControlCornerRadius", out var crObj)
                && crObj is CornerRadius cr)
            {
                border.CornerRadius = cr;
            }

            CameraChannelsPanel.Children.Add(border);
        }

        OnPropertyChanged(nameof(CanAddCameraChannel));
    }

    private static string GetSelectedComboTag(ComboBox combo, string fallback) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? fallback;

    private void RebuildDeviceAssociationRows()
    {
        if (DeviceAssociationRowsPanel is null)
        {
            return;
        }

        DeviceAssociationRowsPanel.Children.Clear();
        var rows = _vm.GetVisibleDeviceAssociationRows();

        if (rows.Count == 0)
        {
            var emptyText = new TextBlock
            {
                Text = "No custom device associations configured. Click \"Add device association\" to define card/remote ranges.",
                TextWrapping = TextWrapping.Wrap,
            };
            if (Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var styleObj) && styleObj is Style style)
            {
                emptyText.Style = style;
            }

            if (Application.Current.Resources.TryGetValue("SubtleTextBrush", out var brushObj) && brushObj is Microsoft.UI.Xaml.Media.Brush brush)
            {
                emptyText.Foreground = brush;
            }

            DeviceAssociationRowsPanel.Children.Add(emptyText);
            OnPropertyChanged(nameof(CanAddDeviceAssociation));
            return;
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var idx = i;
            var row = rows[idx];
            var rowId = row.Id;

            var rowGrid = new Grid { ColumnSpacing = 8 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameBox = new TextBox
            {
                Header = idx == 0 ? "Device Name" : null,
                PlaceholderText = "e.g. Clickers",
                Text = row.Name,
            };
            AutomationProperties.SetAutomationId(nameBox, $"SysDeviceAssocName_{idx}");

            var fromBox = new TextBox
            {
                Header = idx == 0 ? "From" : null,
                PlaceholderText = "00000",
                Text = row.From,
            };
            AutomationProperties.SetAutomationId(fromBox, $"SysDeviceAssocFrom_{idx}");

            var toBox = new TextBox
            {
                Header = idx == 0 ? "To" : null,
                PlaceholderText = "65405",
                Text = row.To,
            };
            AutomationProperties.SetAutomationId(toBox, $"SysDeviceAssocTo_{idx}");

            void CommitRow() =>
                _vm.UpdateDeviceAssociationRow(
                    rowId,
                    nameBox.Text ?? string.Empty,
                    fromBox.Text ?? string.Empty,
                    toBox.Text ?? string.Empty);

            nameBox.TextChanged += (_, _) => CommitRow();
            fromBox.TextChanged += (_, _) => CommitRow();
            toBox.TextChanged += (_, _) => CommitRow();

            var removeBtn = new Button
            {
                Content = "Remove",
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            AutomationProperties.SetAutomationId(removeBtn, $"SysDeviceAssocRemove_{idx}");
            removeBtn.Click += (_, _) =>
            {
                _vm.RemoveDeviceAssociationRow(rowId);
                RebuildDeviceAssociationRows();
            };

            Grid.SetColumn(nameBox, 0);
            Grid.SetColumn(fromBox, 1);
            Grid.SetColumn(toBox, 2);
            Grid.SetColumn(removeBtn, 3);

            rowGrid.Children.Add(nameBox);
            rowGrid.Children.Add(fromBox);
            rowGrid.Children.Add(toBox);
            rowGrid.Children.Add(removeBtn);

            DeviceAssociationRowsPanel.Children.Add(rowGrid);
        }

        OnPropertyChanged(nameof(CanAddDeviceAssociation));
    }

    private async void OnAddDeviceAssociationClick(object sender, RoutedEventArgs e)
    {
        if (_vm.GetEffectiveDeviceAssociations().Count >= SystemSettingsViewModel.MaxDeviceAssociations)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var nameBox = new TextBox { Header = "Device Name", PlaceholderText = "e.g. Clickers" };
            var fromBox = new TextBox { Header = "From", PlaceholderText = "00000" };
            var toBox = new TextBox { Header = "To", PlaceholderText = "65405" };
            var form = new StackPanel { Spacing = 12, MinWidth = 360 };
            form.Children.Add(nameBox);
            form.Children.Add(fromBox);
            form.Children.Add(toBox);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                xamlRoot => new ContentDialog
                {
                    XamlRoot = xamlRoot,
                    Title = "Add device association",
                    Content = form,
                    PrimaryButtonText = "Add",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary,
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            var added = new DeviceRangeDto
            {
                Name = (nameBox.Text ?? string.Empty).Trim(),
                From = (fromBox.Text ?? string.Empty).Trim(),
                To = (toBox.Text ?? string.Empty).Trim(),
            };
            if (string.IsNullOrEmpty(added.Name) && string.IsNullOrEmpty(added.From) && string.IsNullOrEmpty(added.To))
            {
                return;
            }

            _vm.AddDeviceAssociationDraft(added);
            RebuildDeviceAssociationRows();
        }, msg => ErrorText = msg, "SystemSettingsControl.OnAddDeviceAssociationClick");
    }

    private async void OnSaveDeviceAssociationClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.SaveDeviceAssociationEditsAsync();
            ApplySync(
                SyncFlags.Status | SyncFlags.PrefsGeneral,
                forceRebuild: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnSaveDeviceAssociationClick");
    }

    private void OnCameraModeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingForms || CamModeCombo is null)
        {
            return;
        }

        var mode = GetSelectedComboTag(CamModeCombo, "snapshots");
        UpdateCameraModeEnabledStates(string.Equals(mode, "video", StringComparison.OrdinalIgnoreCase));
    }

    private void OnAddCameraChannelClick(object sender, RoutedEventArgs e)
    {
        if (_cameraChannelDrafts.Count >= 8)
        {
            return;
        }

        var used = new HashSet<int>(_cameraChannelDrafts.Select(c => c.Channel));
        var next = 1;
        while (used.Contains(next) && next < 8)
        {
            next++;
        }

        _cameraChannelDrafts.Add(new CameraChannelDto
        {
            Channel = next,
            Name = string.Empty,
            Relays = [],
        });
        RebuildCameraChannelRows();
    }

    private async void OnSaveCamerasClick(object sender, RoutedEventArgs e)
    {
        if (CamSerialBox is null
            || CamUsernameBox is null
            || CamPasswordBox is null
            || CamClockOffsetBox is null
            || CamModeCombo is null
            || CamEventsCombo is null
            || CamFramesCombo is null
            || CamFramesAfterCombo is null
            || CamClipTriesCombo is null
            || CamKeepDaysCombo is null
            || CamBackfillHoursBox is null
            || CamEnabledToggle is null)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var keepDays = int.TryParse(GetSelectedComboTag(CamKeepDaysCombo, "0"), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedKeep)
                ? parsedKeep
                : 0;

            if (keepDays > 0 && keepDays != (_vm.Cameras?.KeepDays ?? 0))
            {
                var ok = await ConfirmActionAsync(
                    $"Keep pictures for {keepDays} days?",
                    $"Pictures and videos older than {keepDays} days will be deleted immediately and each day afterward. This cannot be undone.",
                    "Save");
                if (!ok)
                {
                    return;
                }
            }

            var request = new SaveCameraSettingsRequest
            {
                Enabled = CamEnabledToggle.IsOn,
                Serial = (CamSerialBox.Text ?? string.Empty).Trim(),
                Username = (CamUsernameBox.Text ?? string.Empty).Trim(),
                Password = string.IsNullOrEmpty(CamPasswordBox.Password) ? null : CamPasswordBox.Password,
                Mode = GetSelectedComboTag(CamModeCombo, "snapshots"),
                ClockOffset = double.IsNaN(CamClockOffsetBox.Value) ? 0 : (int)Math.Round(CamClockOffsetBox.Value),
                Frames = int.TryParse(GetSelectedComboTag(CamFramesCombo, "3"), NumberStyles.None, CultureInfo.InvariantCulture, out var f) ? f : 3,
                FramesAfter = int.TryParse(GetSelectedComboTag(CamFramesAfterCombo, "0"), NumberStyles.None, CultureInfo.InvariantCulture, out var fa) ? fa : 0,
                ClipTries = int.TryParse(GetSelectedComboTag(CamClipTriesCombo, "2"), NumberStyles.None, CultureInfo.InvariantCulture, out var ctries) ? ctries : 2,
                Events = GetSelectedComboTag(CamEventsCombo, "access"),
                BackfillHours = double.IsNaN(CamBackfillHoursBox.Value) ? 24 : Math.Clamp((int)Math.Round(CamBackfillHoursBox.Value), 0, 720),
                KeepDays = keepDays,
                Channels = _cameraChannelDrafts
                    .Select(c => new CameraChannelDto
                    {
                        Channel = Math.Clamp(c.Channel, 1, 64),
                        Name = (c.Name ?? string.Empty).Trim(),
                        Relays = [.. c.Relays.Distinct().OrderBy(static r => r)],
                    })
                    .ToList(),
            };

            var saved = await _vm.SaveCamerasAsync(request);
            if (saved is not null && CamPasswordBox is not null)
            {
                CamPasswordBox.Password = string.Empty;
            }

            ApplySync(saved is not null ? SyncFlags.Status | SyncFlags.Cameras : SyncFlags.Status, forceRebuild: saved is not null);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnSaveCamerasClick");
    }

    private async void OnTestCamerasClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.TestCamerasAsync();
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnTestCamerasClick");
    }

    private async void OnDeleteCamerasClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!await ConfirmActionAsync("Remove Camera Settings", "Remove the camera recorder configuration for this gate? Saved snapshots will be kept.", "Remove"))
            {
                return;
            }

            var deleted = await _vm.DeleteCamerasAsync();
            ApplySync(deleted ? SyncFlags.Status | SyncFlags.Cameras | SyncFlags.CameraTest : SyncFlags.Status, forceRebuild: deleted);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnDeleteCamerasClick");
    }

    private async void OnDeleteAllSnapshotsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!await ConfirmActionAsync("Delete All Snapshots", "Permanently delete all saved camera snapshots and video clips for this gate? This cannot be undone.", "Delete All"))
            {
                return;
            }

            await _vm.DeleteAllSnapshotsAsync();
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnDeleteAllSnapshotsClick");
    }
}
