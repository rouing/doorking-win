using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Doorking.WinUI.Services;

/// <summary>
/// Hosts one full-window modal panel (Bridge Admin, Bridge Provisioning) above the page content but below the
/// <see cref="ContentDialog"/> popup layer, so step-up, confirmation and picker dialogs can still open on top of it.
/// </summary>
public sealed class OverlayHostService
{
    private Panel? _layer;
    private Control? _underlay;
    private OpenOverlay? _current;

    public bool IsOpen => _current is not null;

    /// <summary>Called once by <c>MainWindow</c>: <paramref name="layer"/> receives overlays, <paramref name="underlay"/> is disabled while one is open.</summary>
    public void Attach(Panel layer, Control underlay)
    {
        _layer = layer ?? throw new ArgumentNullException(nameof(layer));
        _underlay = underlay ?? throw new ArgumentNullException(nameof(underlay));
    }

    /// <summary>
    /// Shows <paramref name="content"/> in the overlay (closing any open one first) and completes when it is closed by
    /// the close button, Esc / Back, <see cref="Close"/> or a sign-out. The content's <c>Unloaded</c> event fires on close.
    /// </summary>
    public Task ShowAsync(string title, FrameworkElement content, string automationId)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (_layer is null || _underlay is null)
        {
            return Task.CompletedTask;
        }

        Close();
        var returnFocus = _layer.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as Control : null;

        var closeButton = new Button
        {
            Content = new FontIcon { Glyph = "", FontSize = 14 },
            Padding = new Thickness(10, 6, 10, 6),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(closeButton, $"{automationId}CloseButton");
        AutomationProperties.SetName(closeButton, "Close");
        ToolTipService.SetToolTip(closeButton, "Close (Esc)");

        var titleText = new TextBlock
        {
            Text = title,
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        AutomationProperties.SetHeadingLevel(titleText, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);

        var header = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 0, 0, 12) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(closeButton, 1);
        header.Children.Add(titleText);
        header.Children.Add(closeButton);

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(content, 1);
        body.Children.Add(header);
        body.Children.Add(content);

        var card = new Border
        {
            Style = (Style)Application.Current.Resources["DoorkingCardBorderStyle"],
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SolidBackgroundFillColorBaseBrush"],
            MaxWidth = 1040,
            Margin = new Thickness(24),
            Padding = new Thickness(20),
            Child = body,
        };

        var scrim = new Grid
        {
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SmokeFillColorDefaultBrush"],
            TabFocusNavigation = KeyboardNavigationMode.Cycle,
        };
        AutomationProperties.SetAutomationId(scrim, automationId);
        AutomationProperties.SetName(scrim, title);
        scrim.Children.Add(card);

        var overlay = new OpenOverlay(scrim, returnFocus);
        foreach (var key in new[] { VirtualKey.Escape, VirtualKey.GoBack })
        {
            var accelerator = new KeyboardAccelerator { Key = key };
            accelerator.Invoked += (_, args) =>
            {
                args.Handled = true;
                Close(overlay);
            };
            scrim.KeyboardAccelerators.Add(accelerator);
        }

        closeButton.Click += (_, _) => Close(overlay);
        scrim.Loaded += (_, _) => closeButton.Focus(FocusState.Programmatic);

        _current = overlay;
        _underlay.IsEnabled = false;
        _layer.Children.Add(scrim);
        _layer.Visibility = Visibility.Visible;
        return overlay.Closed.Task;
    }

    /// <summary>Closes the open overlay, if any (also used on sign-out / screen changes).</summary>
    public void Close() => Close(_current);

    private void Close(OpenOverlay? overlay)
    {
        if (overlay is null || !ReferenceEquals(overlay, _current) || _layer is null || _underlay is null)
        {
            return;
        }

        _current = null;
        _layer.Children.Remove(overlay.Root);
        _layer.Visibility = Visibility.Collapsed;
        _underlay.IsEnabled = true;
        overlay.ReturnFocus?.Focus(FocusState.Programmatic);
        overlay.Closed.TrySetResult();
    }

    private sealed record OpenOverlay(Grid Root, Control? ReturnFocus)
    {
        public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
