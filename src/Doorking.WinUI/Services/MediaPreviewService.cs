using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.WinUI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Storage.Streams;

namespace Doorking.WinUI.Services;

public sealed class MediaPreviewService
{
    private static readonly string[] PortalFallbackFiles =
    [
        "ch1.mp4",
        "ch1-00.jpg",
        "ch1-05.jpg",
        "ch1.jpg",
        "ch2.mp4",
        "ch2-00.jpg",
    ];

    private readonly DoorkingApiClient _api;
    private readonly DialogService _dialogService;
    private int _isOpening;

    public MediaPreviewService(DoorkingApiClient api, DialogService dialogService)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
    }

    public async Task ShowTransactionMediaAsync(
        XamlRoot? xamlRoot,
        string gatePhone,
        TransactionRowDto row,
        bool isPortal,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (xamlRoot is null)
        {
            return;
        }

        // Prevent repeated clicks while loading/showing from queuing duplicate popups.
        if (Interlocked.CompareExchange(ref _isOpening, 1, 0) != 0)
        {
            return;
        }

        var tempFiles = new List<string>();
        var prefetchedBytes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        MediaPlayerElement? activePlayer = null;
        MediaSource? activeSource = null;
        CancellationTokenSource? dialogCts = null;

        try
        {
            if (string.IsNullOrWhiteSpace(gatePhone) || string.IsNullOrWhiteSpace(row.Minute))
            {
                await ShowErrorDialogAsync(xamlRoot, "Camera Media", "No snapshot minute is available for this event.");
                return;
            }

            dialogCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token = dialogCts.Token;

            var availableWidth = xamlRoot.Size.Width > 0 ? xamlRoot.Size.Width : 1200;
            var availableHeight = xamlRoot.Size.Height > 0 ? xamlRoot.Size.Height : 780;
            var dialogMaxWidth = Math.Clamp(availableWidth - 80, 680, 1080);
            var dialogMaxHeight = Math.Clamp(availableHeight - 80, 520, 860);
            var contentWidth = Math.Clamp(dialogMaxWidth - 56, 600, 960);
            var mediaHeight = Math.Clamp(Math.Min(contentWidth * 9.0 / 16.0, dialogMaxHeight - 210), 340, 560);

            var container = new Grid
            {
                RowSpacing = 12,
                Width = contentWidth,
            };
            container.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            container.RowDefinitions.Add(new RowDefinition { Height = new GridLength(mediaHeight) });

            var headerPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 12,
            };

            var fileSelector = new ComboBox
            {
                Header = "Captured media",
                MinWidth = 240,
                IsEnabled = false,
            };
            AutomationProperties.SetAutomationId(fileSelector, "MediaPreviewFileComboBox");
            headerPanel.Children.Add(fileSelector);

            var statusRing = new ProgressRing
            {
                IsActive = true,
                Width = 24,
                Height = 24,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 4),
            };
            headerPanel.Children.Add(statusRing);

            Grid.SetRow(headerPanel, 0);
            container.Children.Add(headerPanel);

            var overlayCornerRadius = Application.Current.Resources.TryGetValue("OverlayCornerRadius", out var crObj)
                && crObj is CornerRadius cr
                ? cr
                : new CornerRadius(8);

            var mediaHost = new Border
            {
                CornerRadius = overlayCornerRadius,
                Height = mediaHeight,
                Width = contentWidth,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Child = new TextBlock
                {
                    Text = "Loading camera media...",
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            Grid.SetRow(mediaHost, 1);
            container.Children.Add(mediaHost);

            var loadGeneration = 0;

            void ReleaseActivePlayer()
            {
                if (activePlayer is not null)
                {
                    try
                    {
                        activePlayer.MediaPlayer?.Pause();
                        activePlayer.Source = null;
                    }
                    catch
                    {
                        // Ignore cleanup errors during teardown.
                    }

                    activePlayer = null;
                }

                if (activeSource is not null)
                {
                    activeSource.Dispose();
                    activeSource = null;
                }
            }

            async Task LoadSelectedFileAsync(string fileName)
            {
                var generation = Interlocked.Increment(ref loadGeneration);
                ReleaseActivePlayer();
                statusRing.IsActive = true;
                mediaHost.Child = new TextBlock
                {
                    Text = $"Loading {fileName}...",
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };

                try
                {
                    if (!prefetchedBytes.TryGetValue(fileName, out var bytes))
                    {
                        var relativePath = BuildMediaPath(gatePhone, row.Minute, fileName, isPortal);
                        bytes = await _api.DownloadBytesAsync(relativePath, token);
                        prefetchedBytes[fileName] = bytes;
                    }

                    if (generation != loadGeneration || token.IsCancellationRequested)
                    {
                        return;
                    }

                    if (fileName.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                    {
                        var tempPath = Path.Combine(Path.GetTempPath(), $"doorking-clip-{Guid.NewGuid():N}.mp4");
                        await File.WriteAllBytesAsync(tempPath, bytes, token);
                        tempFiles.Add(tempPath);

                        if (generation != loadGeneration || token.IsCancellationRequested)
                        {
                            return;
                        }

                        activeSource = MediaSource.CreateFromUri(new Uri(tempPath));
                        activePlayer = new MediaPlayerElement
                        {
                            AreTransportControlsEnabled = true,
                            AutoPlay = true,
                            Stretch = Stretch.Uniform,
                            Source = activeSource,
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            VerticalAlignment = VerticalAlignment.Stretch,
                            Width = contentWidth,
                            Height = mediaHeight,
                        };
                        AutomationProperties.SetAutomationId(activePlayer, "MediaPreviewVideoPlayer");
                        mediaHost.Child = activePlayer;
                    }
                    else
                    {
                        using var stream = new InMemoryRandomAccessStream();
                        await stream.WriteAsync(bytes.AsBuffer());
                        stream.Seek(0);

                        var bitmap = new BitmapImage();
                        await bitmap.SetSourceAsync(stream);

                        if (generation != loadGeneration || token.IsCancellationRequested)
                        {
                            return;
                        }

                        var image = new Image
                        {
                            Source = bitmap,
                            Stretch = Stretch.Uniform,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            MaxWidth = contentWidth,
                            MaxHeight = mediaHeight,
                        };
                        AutomationProperties.SetAutomationId(image, "MediaPreviewImage");
                        mediaHost.Child = image;
                    }
                }
                catch (OperationCanceledException)
                {
                    // Dialog closed while loading.
                }
                catch (Exception ex)
                {
                    if (generation == loadGeneration && !token.IsCancellationRequested)
                    {
                        mediaHost.Child = new TextBlock
                        {
                            Text = $"Unable to load {fileName}: {ex.Message}",
                            TextWrapping = TextWrapping.Wrap,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                        };
                    }
                }
                finally
                {
                    if (generation == loadGeneration)
                    {
                        statusRing.IsActive = false;
                    }
                }
            }

            var isPopulatingFiles = false;
            fileSelector.SelectionChanged += async (_, _) =>
            {
                if (isPopulatingFiles)
                {
                    return;
                }

                await UiErrorGuard.RunAsync(async () =>
                {
                    if (fileSelector.SelectedItem is string selected && !string.IsNullOrWhiteSpace(selected))
                    {
                        await LoadSelectedFileAsync(selected);
                    }
                }, context: "MediaPreviewService.FileSelectionChanged");
            };

            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                Title = $"Camera Media · {row.Date} {row.Time}".Trim(),
                Content = container,
                CloseButtonText = "Close",
                DefaultButton = ContentDialogButton.Close,
                MaxWidth = dialogMaxWidth,
            };
            dialog.Resources["ContentDialogMaxWidth"] = dialogMaxWidth;
            dialog.Resources["ContentDialogMaxHeight"] = dialogMaxHeight;
            AutomationProperties.SetAutomationId(dialog, "MediaPreviewDialog");

            dialog.Opened += async (_, _) =>
            {
                await UiErrorGuard.RunAsync(async () =>
                {
                    var files = await ResolveMinuteFilesAsync(gatePhone, row, isPortal, prefetchedBytes, token);
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    if (files.Count == 0)
                    {
                        statusRing.IsActive = false;
                        mediaHost.Child = new TextBlock
                        {
                            Text = "No snapshot or video clip was found for this transaction.",
                            TextWrapping = TextWrapping.Wrap,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                        };
                        return;
                    }

                    isPopulatingFiles = true;
                    try
                    {
                        fileSelector.ItemsSource = files;
                        fileSelector.SelectedIndex = 0;
                        fileSelector.IsEnabled = files.Count > 1;
                    }
                    finally
                    {
                        isPopulatingFiles = false;
                    }

                    await LoadSelectedFileAsync(files[0]);
                }, context: "MediaPreviewService.DialogOpened");
            };

            dialog.Closed += (_, _) =>
            {
                try
                {
                    dialogCts.Cancel();
                }
                catch
                {
                    // Ignore cancellation errors during close.
                }

                ReleaseActivePlayer();
            };

            await _dialogService.ShowAsync(xamlRoot, dialog, token);
        }
        finally
        {
            try
            {
                dialogCts?.Cancel();
                dialogCts?.Dispose();
            }
            catch
            {
                // Ignore cleanup errors.
            }

            if (activePlayer is not null)
            {
                try
                {
                    activePlayer.MediaPlayer?.Pause();
                    activePlayer.Source = null;
                }
                catch
                {
                    // Ignore cleanup errors.
                }
            }

            activeSource?.Dispose();

            foreach (var tempPath in tempFiles)
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                    // Best-effort temp file cleanup.
                }
            }

            Interlocked.Exchange(ref _isOpening, 0);
        }
    }

    private async Task<List<string>> ResolveMinuteFilesAsync(
        string gatePhone,
        TransactionRowDto row,
        bool isPortal,
        Dictionary<string, byte[]> prefetchedBytes,
        CancellationToken ct)
    {
        var results = new List<string>();

        // 1. Use server-provided snapshotFiles directly (instant for Resident Portal activity).
        if (row.SnapshotFiles is { Count: > 0 })
        {
            foreach (var f in row.SnapshotFiles)
            {
                if (!string.IsNullOrWhiteSpace(f))
                {
                    results.Add(f);
                }
            }

            if (results.Count > 0)
            {
                SortMediaFiles(results);
                return results;
            }
        }

        // 2. Staff view: fetch snapshot index for this gate.
        var escapedPhone = Uri.EscapeDataString(gatePhone);
        if (!isPortal)
        {
            try
            {
                var logBytes = await _api.DownloadBytesAsync($"api/gates/{escapedPhone}/snapshots", ct);
                using var doc = JsonDocument.Parse(logBytes);
                if (doc.RootElement.TryGetProperty("snapshots", out var snapshotsEl)
                    && snapshotsEl.ValueKind == JsonValueKind.Object
                    && snapshotsEl.TryGetProperty(row.Minute, out var minuteEl)
                    && minuteEl.TryGetProperty("files", out var filesEl)
                    && filesEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var fileItem in filesEl.EnumerateArray())
                    {
                        var fileName = fileItem.GetString();
                        if (!string.IsNullOrWhiteSpace(fileName))
                        {
                            results.Add(fileName);
                        }
                    }
                }
            }
            catch
            {
                // Fall back to probing standard clip/snapshot filenames below.
            }
        }

        if (results.Count > 0)
        {
            SortMediaFiles(results);
            return results;
        }

        // 3. Fallback probe: cache downloaded bytes so we never download the same file twice.
        foreach (var candidate in PortalFallbackFiles)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var path = BuildMediaPath(gatePhone, row.Minute, candidate, isPortal);
                var probe = await _api.DownloadBytesAsync(path, ct);
                if (probe.Length > 0)
                {
                    prefetchedBytes[candidate] = probe;
                    results.Add(candidate);
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Try next candidate filename.
            }
        }

        return results;
    }

    private static void SortMediaFiles(List<string> files)
    {
        files.Sort((a, b) =>
        {
            var aVideo = a.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);
            var bVideo = b.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);
            return aVideo == bVideo
                ? string.Compare(a, b, StringComparison.OrdinalIgnoreCase)
                : aVideo ? -1 : 1;
        });
    }

    private static string BuildMediaPath(string gatePhone, string minute, string fileName, bool isPortal)
    {
        var escapedPhone = Uri.EscapeDataString(gatePhone);
        var escapedMinute = Uri.EscapeDataString(minute);
        var escapedFile = Uri.EscapeDataString(fileName);
        return isPortal
            ? $"api/portal/gates/{escapedPhone}/snapshots/{escapedMinute}/{escapedFile}"
            : $"api/gates/{escapedPhone}/snapshots/{escapedMinute}/{escapedFile}";
    }

    private Task ShowErrorDialogAsync(XamlRoot xamlRoot, string title, string message)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = title,
            Content = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
            },
            CloseButtonText = "OK",
            DefaultButton = ContentDialogButton.Close,
        };
        AutomationProperties.SetAutomationId(dialog, "MediaPreviewErrorDialog");
        return _dialogService.ShowAsync(xamlRoot, dialog);
    }
}
