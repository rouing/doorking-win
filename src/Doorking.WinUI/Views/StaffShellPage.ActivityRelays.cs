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

/// <summary>Live camera dialog, activity feed actions, and live relay controls for StaffShellPage.</summary>
public sealed partial class StaffShellPage
{
    private async void OnLiveCameraClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var channels = _vm.Snapshot(_vm.ConfiguredCameras).ToList();
            if (channels.Count == 0 || string.IsNullOrWhiteSpace(_vm.GatePhone))
            {
                return;
            }

            var channelCombo = new ComboBox
            {
                Header = "Camera Channel",
                MinWidth = 200,
                SelectedIndex = 0,
            };
            foreach (var ch in channels)
            {
                var label = string.IsNullOrWhiteSpace(ch.Name)
                    ? $"Channel {ch.Channel}"
                    : $"Ch {ch.Channel} · {ch.Name}";
                channelCombo.Items.Add(new ComboBoxItem { Content = label, Tag = ch.Channel });
            }

            AutomationProperties.SetAutomationId(channelCombo, "LiveCameraChannelComboBox");

            var qualitySelector = new SelectorBar
            {
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            AutomationProperties.SetAutomationId(qualitySelector, "LiveCameraQualitySelectorBar");

            var sdItem = new SelectorBarItem
            {
                Text = "SD",
                Tag = "sd",
                IsSelected = true,
            };
            AutomationProperties.SetAutomationId(sdItem, "LiveCameraQualitySdItem");

            var hdItem = new SelectorBarItem
            {
                Text = "HD",
                Tag = "hd",
            };
            AutomationProperties.SetAutomationId(hdItem, "LiveCameraQualityHdItem");

            qualitySelector.Items.Add(sdItem);
            qualitySelector.Items.Add(hdItem);

            var statusText = new TextBlock
            {
                Text = "Connecting…",
                VerticalAlignment = VerticalAlignment.Bottom,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 0, 6),
            };
            if (Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var captionStyleObj)
                && captionStyleObj is Style captionStyle)
            {
                statusText.Style = captionStyle;
            }

            var headerRow = new Grid
            {
                ColumnSpacing = 12,
            };
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(channelCombo, 0);
            Grid.SetColumn(qualitySelector, 1);
            Grid.SetColumn(statusText, 2);
            headerRow.Children.Add(channelCombo);
            headerRow.Children.Add(qualitySelector);
            headerRow.Children.Add(statusText);

            var image = new Image
            {
                Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
                MinHeight = 360,
                MaxHeight = 480,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetAutomationId(image, "LiveCameraImage");

            var imageBorder = new Border
            {
                MinWidth = 640,
                MinHeight = 360,
                Child = image,
            };
            if (Application.Current.Resources.TryGetValue("DoorkingCardBorderStyle", out var cardStyleObj)
                && cardStyleObj is Style cardStyle)
            {
                imageBorder.Style = cardStyle;
            }

            var container = new StackPanel { Spacing = 12 };
            container.Children.Add(headerRow);
            container.Children.Add(imageBorder);

            using var dialogCts = new CancellationTokenSource();
            CancellationTokenSource? streamCts = null;
            var streamGeneration = 0;
            var isDialogOpen = false;
            var gatePhone = _vm.GatePhone;

            int GetSelectedChannel() =>
                (channelCombo.SelectedItem as ComboBoxItem)?.Tag is int ch ? ch : channels[0].Channel;

            string GetSelectedQuality() =>
                (qualitySelector.SelectedItem as SelectorBarItem)?.Tag as string ?? "sd";

            void UpdateStatus(string text, int gen)
            {
                UiDispatcherHelper.EnqueueOnUi(DispatcherQueue, () =>
                {
                    if (gen == Volatile.Read(ref streamGeneration))
                    {
                        statusText.Text = text;
                    }
                }, "StaffShellPage.LiveCameraStatus");
            }

            Task<bool> RenderJpegFrameAsync(byte[] jpeg, int gen, CancellationToken ct)
            {
                var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                async Task RenderOnUiAsync()
                {
                    try
                    {
                        if (ct.IsCancellationRequested || gen != Volatile.Read(ref streamGeneration))
                        {
                            tcs.TrySetResult(false);
                            return;
                        }

                        using var memStream = new InMemoryRandomAccessStream();
                        await memStream.WriteAsync(jpeg.AsBuffer());
                        memStream.Seek(0);

                        if (ct.IsCancellationRequested || gen != Volatile.Read(ref streamGeneration))
                        {
                            tcs.TrySetResult(false);
                            return;
                        }

                        var bitmap = new BitmapImage();
                        await bitmap.SetSourceAsync(memStream);

                        if (ct.IsCancellationRequested || gen != Volatile.Read(ref streamGeneration))
                        {
                            tcs.TrySetResult(false);
                            return;
                        }

                        image.Source = bitmap;
                        tcs.TrySetResult(true);
                    }
                    catch (Exception ex)
                    {
                        if (!ct.IsCancellationRequested)
                        {
                            UiErrorGuard.Report(ex, "StaffShellPage.RenderLiveCameraFrame");
                        }

                        tcs.TrySetResult(false);
                    }
                }

                var enqueued = DispatcherQueue.TryEnqueue(() => _ = RenderOnUiAsync());
                if (!enqueued)
                {
                    tcs.TrySetResult(false);
                }

                return tcs.Task;
            }

            async Task RunLiveStreamLoopAsync(int ch, string quality, int gen, CancellationToken ct)
            {
                var qualityLabel = quality.ToUpperInvariant();
                UpdateStatus($"Connecting · Ch {ch} ({qualityLabel})…", gen);

                HttpResponseMessage? response = null;
                try
                {
                    response = await _api.OpenLiveCameraStreamAsync(gatePhone, ch, quality, ct).ConfigureAwait(false);
                    var contentType = response.Content.Headers.ContentType?.ToString();
                    var isMultipart = response.IsSuccessStatusCode
                        && !string.IsNullOrWhiteSpace(contentType)
                        && contentType.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase);

                    if (isMultipart)
                    {
                        await using var netStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                        var frameShown = false;

                        await foreach (var jpeg in MjpegStreamParser.ReadFramesAsync(netStream, contentType, ct).ConfigureAwait(false))
                        {
                            if (ct.IsCancellationRequested || gen != Volatile.Read(ref streamGeneration))
                            {
                                return;
                            }

                            if (jpeg.Length == 0)
                            {
                                continue;
                            }

                            var rendered = await RenderJpegFrameAsync(jpeg, gen, ct).ConfigureAwait(false);
                            if (rendered && !frameShown && !ct.IsCancellationRequested && gen == Volatile.Read(ref streamGeneration))
                            {
                                frameShown = true;
                                UpdateStatus($"Live MJPEG · Ch {ch} · {qualityLabel}", gen);
                            }
                        }

                        if (ct.IsCancellationRequested || gen != Volatile.Read(ref streamGeneration))
                        {
                            return;
                        }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception)
                {
                    if (ct.IsCancellationRequested || gen != Volatile.Read(ref streamGeneration))
                    {
                        return;
                    }
                }
                finally
                {
                    response?.Dispose();
                }

                // Graceful fallback to /snapshot polling if /live failed or returned non-multipart.
                UpdateStatus($"Snapshot fallback · Ch {ch}", gen);
                var snapshotPath = $"api/gates/{Uri.EscapeDataString(gatePhone)}/cameras/{ch}/snapshot";
                while (!ct.IsCancellationRequested && gen == Volatile.Read(ref streamGeneration))
                {
                    try
                    {
                        var bytes = await _api.DownloadBytesAsync(snapshotPath, ct).ConfigureAwait(false);
                        if (ct.IsCancellationRequested || gen != Volatile.Read(ref streamGeneration))
                        {
                            break;
                        }

                        if (bytes.Length > 0 && await RenderJpegFrameAsync(bytes, gen, ct).ConfigureAwait(false))
                        {
                            UpdateStatus($"Snapshot fallback · Ch {ch} · {DateTime.Now.ToString("T", CultureInfo.CurrentCulture)}", gen);
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        if (!ct.IsCancellationRequested && gen == Volatile.Read(ref streamGeneration))
                        {
                            UpdateStatus($"Snapshot fallback · Ch {ch} · {ex.Message}", gen);
                        }
                    }

                    try
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(1500), ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }

            void StopCurrentStream()
            {
                Interlocked.Increment(ref streamGeneration);
                var old = Interlocked.Exchange(ref streamCts, null);
                if (old is not null)
                {
                    try
                    {
                        old.Cancel();
                    }
                    catch
                    {
                        // Ignore cancellation exceptions during switch/close.
                    }
                    finally
                    {
                        old.Dispose();
                    }
                }
            }

            void StartStream()
            {
                if (dialogCts.IsCancellationRequested)
                {
                    return;
                }

                var ch = GetSelectedChannel();
                var quality = GetSelectedQuality();

                var nextCts = CancellationTokenSource.CreateLinkedTokenSource(dialogCts.Token);
                var gen = Interlocked.Increment(ref streamGeneration);
                var old = Interlocked.Exchange(ref streamCts, nextCts);
                if (old is not null)
                {
                    try
                    {
                        old.Cancel();
                    }
                    catch
                    {
                        // Ignore cancellation exceptions on stream switch.
                    }
                    finally
                    {
                        old.Dispose();
                    }
                }

                _ = UiErrorGuard.RunAsync(
                    () => RunLiveStreamLoopAsync(ch, quality, gen, nextCts.Token),
                    context: "StaffShellPage.LiveCameraStream");
            }

            channelCombo.SelectionChanged += (_, _) =>
            {
                if (isDialogOpen)
                {
                    StartStream();
                }
            };
            qualitySelector.SelectionChanged += (_, _) =>
            {
                if (isDialogOpen)
                {
                    StartStream();
                }
            };

            try
            {
                await _dialogService.ShowAsync(
                    () => XamlRoot,
                    root =>
                    {
                        var dialog = new ContentDialog
                        {
                            XamlRoot = root,
                            Title = "Live Camera",
                            Content = container,
                            CloseButtonText = "Close",
                            DefaultButton = ContentDialogButton.Close,
                        };
                        AutomationProperties.SetAutomationId(dialog, "LiveCameraDialog");

                        dialog.Opened += (_, _) =>
                        {
                            isDialogOpen = true;
                            StartStream();
                        };

                        dialog.Closed += (_, _) =>
                        {
                            isDialogOpen = false;
                            StopCurrentStream();
                            try
                            {
                                dialogCts.Cancel();
                            }
                            catch
                            {
                                // Ignore cancellation exceptions on close.
                            }
                        };

                        return dialog;
                    });
            }
            finally
            {
                isDialogOpen = false;
                StopCurrentStream();
                try
                {
                    dialogCts.Cancel();
                }
                catch
                {
                    // Ignore cancellation exceptions during cleanup.
                }
            }
        }, msg => ErrorText = msg, "StaffShellPage.OnLiveCameraClick");
    }

    private void OnActivityRangeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded)
        {
            return;
        }

        if ((ActivityRangeComboBox.SelectedItem as ComboBoxItem)?.Tag is string tag
            && int.TryParse(tag, NumberStyles.None, CultureInfo.InvariantCulture, out var days))
        {
            _activityRangeDays = days;
            SyncFilteredTransactions();
        }
    }

    private async void OnExportActivityCsvClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var csv = _vm.ExportTransactionsCsv(TransactionItems);
            var bytes = Encoding.UTF8.GetBytes(csv);
            await SaveFileBytesAsync(
                $"doorking-activity-{_vm.GatePhone}",
                "CSV File",
                ".csv",
                bytes);
        }, msg => ErrorText = msg, "StaffShellPage.OnExportActivityCsvClick");
    }

    private async void OnLoadOlderTransactionsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var visible = _vm.Snapshot(_vm.VisibleTransactions);
            var pastWindow = false;
            if (_activityRangeDays > 0 && visible.Count > 0)
            {
                var newestTs = visible.Max(static r => r.Ts);
                var oldestTs = visible.Min(static r => r.Ts);
                pastWindow = newestTs > 0 && oldestTs <= newestTs - (_activityRangeDays * 86_400_000L);
            }

            await _vm.LoadOlderTransactionsAsync();
            if (pastWindow)
            {
                _activityRangeDays = 0;
                ActivityRangeComboBox.SelectedIndex = 3;
            }

            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnLoadOlderTransactionsClick");
    }

    private async void OnViewTransactionMediaClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TransactionRowDto row })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                if (XamlRoot is { } root)
                {
                    await _mediaPreview.ShowTransactionMediaAsync(root, _vm.GatePhone, row, isPortal: false);
                }
            }, msg => ErrorText = msg, "StaffShellPage.OnViewTransactionMediaClick");
        }
    }

    private async void OnRefreshRelaysClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.RefreshRelaysAsync();
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnRefreshRelaysClick");
    }

    private async void OnPulseRelayClick(object sender, RoutedEventArgs e)
    {
        if (_vm.IsSeries1812)
        {
            return;
        }

        if (sender is Button { Tag: RelayDisplayItem { CanPulse: true } relay })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                await PulseRelayInternalAsync(relay.Relay);
                SyncFromVm();
            }, msg => ErrorText = msg, "StaffShellPage.OnPulseRelayClick");
        }
    }

    private async Task PulseRelayInternalAsync(int relay)
    {
        if (_vm.IsSeries1812)
        {
            return;
        }

        await _vm.SetRelayAsync(relay, active: true, holdMinutes: null);
        await Task.Delay(TimeSpan.FromSeconds(2));
        await _vm.SetRelayAsync(relay, active: false, holdMinutes: null);
    }

    private int GetSelectedRelayHoldMinutes()
    {
        var tag = (RelayHoldDurationComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
        return int.TryParse(tag, NumberStyles.None, CultureInfo.InvariantCulture, out var mins) ? mins : 30;
    }

    private async void OnHoldOpenRelayClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RelayDisplayItem { CanControl: true } relay })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                var holdMins = GetSelectedRelayHoldMinutes();
                await _vm.SetRelayAsync(relay.Relay, active: true, holdMinutes: holdMins > 0 ? holdMins : null);
                SyncFromVm();
            }, msg => ErrorText = msg, "StaffShellPage.OnHoldOpenRelayClick");
        }
    }

    private async void OnTracker1Toggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingTrackerSwitches)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.ToggleTrackerExpansionAsync(1, Tracker1Switch.IsOn);
            if (LiveRelaysSettingsControl is { } liveRelaysControl)
            {
                await liveRelaysControl.EnsureLoadedAsync(_vm.GatePhone, forceReload: true);
            }

            SyncFromVm(VmDirtyFlags.Status | VmDirtyFlags.PrefsAndMeta | VmDirtyFlags.Relays);
        }, msg => ErrorText = msg, "StaffShellPage.OnTracker1Toggled");
    }

    private async void OnTracker2Toggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingTrackerSwitches)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.ToggleTrackerExpansionAsync(2, Tracker2Switch.IsOn);
            if (LiveRelaysSettingsControl is { } liveRelaysControl)
            {
                await liveRelaysControl.EnsureLoadedAsync(_vm.GatePhone, forceReload: true);
            }

            SyncFromVm(VmDirtyFlags.Status | VmDirtyFlags.PrefsAndMeta | VmDirtyFlags.Relays);
        }, msg => ErrorText = msg, "StaffShellPage.OnTracker2Toggled");
    }

    private async void OnReleaseRelayClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RelayDisplayItem { CanControl: true } relay })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                await _vm.SetRelayAsync(relay.Relay, active: false, holdMinutes: null);
                SyncFromVm();
            }, msg => ErrorText = msg, "StaffShellPage.OnReleaseRelayClick");
        }
    }

    private async void OnCancelRelayTimerClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RelayTimerDto timer })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                await _vm.CancelRelayTimerAsync(timer.Relay);
                SyncFromVm();
            }, msg => ErrorText = msg, "StaffShellPage.OnCancelRelayTimerClick");
        }
    }
}
