using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.WinUI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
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

    public MediaPreviewService(DoorkingApiClient api, DialogService dialogService)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
    }

    public async Task ShowTransactionMediaAsync(
        XamlRoot xamlRoot,
        string gatePhone,
        TransactionRowDto row,
        bool isPortal,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        ArgumentNullException.ThrowIfNull(row);

        if (string.IsNullOrWhiteSpace(gatePhone) || string.IsNullOrWhiteSpace(row.Minute))
        {
            await ShowErrorDialogAsync(xamlRoot, "Camera Media", "No snapshot minute is available for this event.");
            return;
        }

        var files = await ResolveMinuteFilesAsync(gatePhone, row.Minute, isPortal, ct);
        if (files.Count == 0)
        {
            await ShowErrorDialogAsync(xamlRoot, "Camera Media", "No snapshot or video clip was found for this transaction.");
            return;
        }

        var tempFiles = new List<string>();
        MediaPlayerElement? activePlayer = null;
        MediaSource? activeSource = null;

        try
        {
            var container = new Grid
            {
                RowSpacing = 12,
                MinWidth = 640,
                MinHeight = 420,
            };
            container.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            container.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var headerPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 12,
            };

            var fileSelector = new ComboBox
            {
                Header = "Captured media",
                ItemsSource = files,
                SelectedIndex = 0,
                MinWidth = 220,
            };
            AutomationProperties.SetAutomationId(fileSelector, "MediaPreviewFileComboBox");
            headerPanel.Children.Add(fileSelector);

            var statusRing = new ProgressRing
            {
                IsActive = false,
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
                MinHeight = 360,
                MaxHeight = 520,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            Grid.SetRow(mediaHost, 1);
            container.Children.Add(mediaHost);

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
                    var relativePath = BuildMediaPath(gatePhone, row.Minute, fileName, isPortal);
                    var bytes = await _api.DownloadBytesAsync(relativePath, ct);

                    if (fileName.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                    {
                        var tempPath = Path.Combine(Path.GetTempPath(), $"doorking-clip-{Guid.NewGuid():N}.mp4");
                        await File.WriteAllBytesAsync(tempPath, bytes, ct);
                        tempFiles.Add(tempPath);

                        activeSource = MediaSource.CreateFromUri(new Uri(tempPath));
                        activePlayer = new MediaPlayerElement
                        {
                            AreTransportControlsEnabled = true,
                            AutoPlay = true,
                            Source = activeSource,
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            VerticalAlignment = VerticalAlignment.Stretch,
                            MinHeight = 360,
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

                        var image = new Image
                        {
                            Source = bitmap,
                            Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
                            MaxHeight = 500,
                        };
                        AutomationProperties.SetAutomationId(image, "MediaPreviewImage");
                        mediaHost.Child = image;
                    }
                }
                catch (Exception ex)
                {
                    mediaHost.Child = new TextBlock
                    {
                        Text = $"Unable to load {fileName}: {ex.Message}",
                        TextWrapping = TextWrapping.Wrap,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                }
                finally
                {
                    statusRing.IsActive = false;
                }
            }

            fileSelector.SelectionChanged += async (_, _) =>
            {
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
            };
            AutomationProperties.SetAutomationId(dialog, "MediaPreviewDialog");

            dialog.Opened += async (_, _) =>
            {
                await UiErrorGuard.RunAsync(async () =>
                {
                    if (files.Count > 0)
                    {
                        await LoadSelectedFileAsync(files[0]);
                    }
                }, context: "MediaPreviewService.DialogOpened");
            };

            await _dialogService.ShowAsync(xamlRoot, dialog, ct);
        }
        finally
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
        }
    }

    private async Task<List<string>> ResolveMinuteFilesAsync(
        string gatePhone,
        string minute,
        bool isPortal,
        CancellationToken ct)
    {
        var results = new List<string>();
        var escapedPhone = Uri.EscapeDataString(gatePhone);

        if (!isPortal)
        {
            try
            {
                var logBytes = await _api.DownloadBytesAsync($"api/gates/{escapedPhone}/snapshots", ct);
                using var doc = JsonDocument.Parse(logBytes);
                if (doc.RootElement.TryGetProperty("snapshots", out var snapshotsEl)
                    && snapshotsEl.ValueKind == JsonValueKind.Object
                    && snapshotsEl.TryGetProperty(minute, out var minuteEl)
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
            // Prefer MP4 clips first, then JPEG snapshots.
            results.Sort((a, b) =>
            {
                var aVideo = a.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);
                var bVideo = b.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);
                return aVideo == bVideo
                    ? string.Compare(a, b, StringComparison.OrdinalIgnoreCase)
                    : aVideo ? -1 : 1;
            });
            return results;
        }

        foreach (var candidate in PortalFallbackFiles)
        {
            try
            {
                var path = BuildMediaPath(gatePhone, minute, candidate, isPortal);
                var probe = await _api.DownloadBytesAsync(path, ct);
                if (probe.Length > 0)
                {
                    results.Add(candidate);
                    break;
                }
            }
            catch
            {
                // Try next candidate filename.
            }
        }

        return results;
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
