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

/// <summary>Quick Jump palette dialog and keyboard accelerator for StaffShellPage.</summary>
public sealed partial class StaffShellPage
{
    private async void OnQuickJumpAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await UiErrorGuard.RunAsync(ShowQuickJumpDialogAsync, msg => ErrorText = msg, "StaffShellPage.OnQuickJumpAcceleratorInvoked");
    }

    private async void OnQuickJumpNavTapped(object sender, TappedRoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(ShowQuickJumpDialogAsync, msg => ErrorText = msg, "StaffShellPage.OnQuickJumpNavTapped");
    }

    private async Task ShowQuickJumpDialogAsync()
    {
        var searchBox = new TextBox
        {
            PlaceholderText = "Search residents, vendors, cards, codes, or pages…",
        };
        AutomationProperties.SetAutomationId(searchBox, "QuickJumpSearchBox");

        var resultsPanel = new StackPanel { Spacing = 4 };
        var resultsScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 360,
            Content = resultsPanel,
        };
        AutomationProperties.SetAutomationId(resultsScroll, "QuickJumpResultsList");

        var emptyText = new TextBlock
        {
            Text = "No matches.",
            Visibility = Visibility.Collapsed,
        };
        if (Application.Current.Resources.TryGetValue("SubtleTextBrush", out var subtleObj)
            && subtleObj is Microsoft.UI.Xaml.Media.Brush subtleBrush)
        {
            emptyText.Foreground = subtleBrush;
        }

        List<QuickJumpHitItem> BuildHits(string query)
        {
            var trimmed = (query ?? string.Empty).Trim().ToLowerInvariant();
            var digits = new string(trimmed.Where(char.IsDigit).ToArray());
            var hits = new List<QuickJumpHitItem>();

            var pages = new List<(string Tag, string Label)>
            {
                ("residents", "Residents"),
            };
            if (!IsSeries1812)
            {
                pages.Add(("vendors", "Vendors"));
            }

            pages.Add(("transactions", "Activity"));
            pages.Add(("insights", "Insights"));
            pages.Add(("gatecontrol", "Gate Control"));
            if (!IsSeries1812)
            {
                pages.Add(("board:display", "Display"));
            }

            pages.Add(("relays", "Live Relays"));
            pages.Add(("board:holdopen", "Hold Open"));
            pages.Add(("board:holidays", "Holidays"));
            if (SupportsSecurityLevels)
            {
                pages.Add(("board:security", "Security Levels"));
            }

            pages.Add(("board:facility", "Facility Codes"));
            if (ShowElevatorPages)
            {
                pages.Add(("board:elevator", "Elevator Reference"));
                pages.Add(("board:relayelevator", "Relay / Elevator"));
            }

            if (SupportsApb)
            {
                pages.Add(("board:apb", "Anti-Pass Back"));
            }
            pages.Add(("board_system", "Gate Settings"));
            pages.Add(("history", "History"));
            pages.Add(("schedules", "Schedules"));
            pages.Add(("systemsettings", "System Settings"));
            pages.Add(("settings", "User Settings"));

            if (trimmed.Length == 0)
            {
                return pages.Take(10)
                    .Select(p => new QuickJumpHitItem("page", p.Label, "Page", "Page", 10, pageTag: p.Tag))
                    .ToList();
            }

            foreach (var (pTag, pLabel) in pages)
            {
                var lower = pLabel.ToLowerInvariant();
                if (lower.Contains(trimmed, StringComparison.Ordinal))
                {
                    var score = lower == trimmed ? 85 : lower.StartsWith(trimmed, StringComparison.Ordinal) ? 65 : 40;
                    hits.Add(new QuickJumpHitItem("page", pLabel, "Navigation page", "Page", score, pageTag: pTag));
                }
            }

            foreach (var resident in _vm.Snapshot(_vm.Residents))
            {
                if (!StaffGateViewModel.IsVisibleDirectoryRow(resident))
                {
                    continue;
                }

                var code = (resident.DirectoryCode ?? string.Empty).Trim();
                var codeNoZero = code.TrimStart('0');
                if (codeNoZero.Length == 0)
                {
                    codeNoZero = "0";
                }

                var name = (resident.Name ?? string.Empty).Trim();
                var entry = (resident.EntryCode ?? string.Empty).Trim();
                var cards = resident.Cards ?? [];
                var phoneDigits = new string($"{resident.AreaCode}{resident.Phone}".Where(char.IsDigit).ToArray());
                var note = resident.Note ?? string.Empty;

                var score = 0;
                if (digits.Length > 0 && (cards.Any(c => string.Equals(c, digits, StringComparison.OrdinalIgnoreCase) || string.Equals(c.TrimStart('0'), digits, StringComparison.OrdinalIgnoreCase))
                    || string.Equals(entry, digits, StringComparison.OrdinalIgnoreCase)))
                {
                    score = 100;
                }
                else if (digits.Length > 0 && (string.Equals(code, digits, StringComparison.OrdinalIgnoreCase) || string.Equals(codeNoZero, digits, StringComparison.OrdinalIgnoreCase)))
                {
                    score = 95;
                }
                else if (name.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    score = 80;
                }
                else if (name.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    score = 70;
                }
                else if (digits.Length >= 3 && (phoneDigits.Contains(digits, StringComparison.Ordinal)
                    || cards.Any(c => c.Contains(digits, StringComparison.OrdinalIgnoreCase))
                    || entry.Contains(digits, StringComparison.OrdinalIgnoreCase)))
                {
                    score = 60;
                }
                else if (note.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    score = 50;
                }

                if (score == 0)
                {
                    continue;
                }

                var parts = new List<string>(4) { resident.Type, $"#{code}" };
                if (!string.IsNullOrWhiteSpace(entry))
                {
                    parts.Add($"Entry {entry}");
                }

                if (cards.Count > 0)
                {
                    parts.Add($"Cards {string.Join(", ", cards.Take(3))}");
                }

                hits.Add(new QuickJumpHitItem(
                    "resident",
                    string.IsNullOrWhiteSpace(name) ? $"Unit #{code}" : name,
                    string.Join(" · ", parts),
                    resident.Type,
                    score,
                    resident: resident));
            }

            return hits
                .OrderByDescending(h => h.Score)
                .ThenBy(h => h.Title, StringComparer.OrdinalIgnoreCase)
                .Take(20)
                .ToList();
        }

        var currentHits = new List<QuickJumpHitItem>();
        var currentButtons = new List<Button>();
        var selectedIdx = 0;
        QuickJumpHitItem? chosenHit = null;
        ContentDialog? activeDialog = null;

        var strongStyle = Application.Current.Resources.TryGetValue("BodyStrongTextBlockStyle", out var strongObj) && strongObj is Style s1 ? s1 : null;
        var captionStyle = Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var capObj) && capObj is Style s2 ? s2 : null;
        var badgeStyle = Application.Current.Resources.TryGetValue("StatusBadgeBorderStyle", out var badgeObj) && badgeObj is Style s3 ? s3 : null;
        var accentButtonStyle = Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentObj) && accentObj is Style s4 ? s4 : null;

        void HighlightSelection()
        {
            for (var i = 0; i < currentButtons.Count; i++)
            {
                currentButtons[i].Style = i == selectedIdx ? accentButtonStyle : null;
            }
        }

        void RefreshHits()
        {
            currentHits = BuildHits(searchBox.Text);
            resultsPanel.Children.Clear();
            currentButtons.Clear();
            selectedIdx = 0;

            emptyText.Visibility = currentHits.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            for (var i = 0; i < currentHits.Count; i++)
            {
                var hit = currentHits[i];
                var rowGrid = new Grid { ColumnSpacing = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var textStack = new StackPanel { Spacing = 2 };
                var titleBlock = new TextBlock { Text = hit.Title, TextTrimming = TextTrimming.CharacterEllipsis };
                if (strongStyle is not null)
                {
                    titleBlock.Style = strongStyle;
                }

                var subBlock = new TextBlock { Text = hit.Subtitle, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = 0.8 };
                if (captionStyle is not null)
                {
                    subBlock.Style = captionStyle;
                }

                textStack.Children.Add(titleBlock);
                textStack.Children.Add(subBlock);
                Grid.SetColumn(textStack, 0);
                rowGrid.Children.Add(textStack);

                var badgeText = new TextBlock { Text = hit.Badge };
                if (captionStyle is not null)
                {
                    badgeText.Style = captionStyle;
                }

                var badgeBorder = new Border { VerticalAlignment = VerticalAlignment.Center, Child = badgeText };
                if (badgeStyle is not null)
                {
                    badgeBorder.Style = badgeStyle;
                }

                Grid.SetColumn(badgeBorder, 1);
                rowGrid.Children.Add(badgeBorder);

                var btn = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(12, 8, 12, 8),
                    Content = rowGrid,
                };
                btn.Click += (_, _) =>
                {
                    chosenHit = hit;
                    activeDialog?.Hide();
                };

                currentButtons.Add(btn);
                resultsPanel.Children.Add(btn);
            }

            HighlightSelection();
        }

        var quickJumpDebounceTimer = DispatcherQueue.CreateTimer();
        quickJumpDebounceTimer.Interval = TimeSpan.FromMilliseconds(150);
        quickJumpDebounceTimer.IsRepeating = false;
        quickJumpDebounceTimer.Tick += (_, _) => RefreshHits();

        searchBox.TextChanged += (_, _) =>
        {
            quickJumpDebounceTimer.Stop();
            if (string.IsNullOrEmpty(searchBox.Text))
            {
                RefreshHits();
            }
            else
            {
                quickJumpDebounceTimer.Start();
            }
        };
        searchBox.KeyDown += (_, keyArgs) =>
        {
            if (keyArgs.Key == VirtualKey.Enter)
            {
                if (quickJumpDebounceTimer.IsRunning)
                {
                    quickJumpDebounceTimer.Stop();
                    RefreshHits();
                }

                if (currentHits.Count > 0)
                {
                    chosenHit = currentHits[Math.Clamp(selectedIdx, 0, currentHits.Count - 1)];
                    keyArgs.Handled = true;
                    activeDialog?.Hide();
                }
            }
            else if (keyArgs.Key == VirtualKey.Down && currentHits.Count > 0)
            {
                selectedIdx = (selectedIdx + 1) % currentHits.Count;
                HighlightSelection();
                keyArgs.Handled = true;
            }
            else if (keyArgs.Key == VirtualKey.Up && currentHits.Count > 0)
            {
                selectedIdx = (selectedIdx - 1 + currentHits.Count) % currentHits.Count;
                HighlightSelection();
                keyArgs.Handled = true;
            }
        };

        RefreshHits();

        var container = new StackPanel { Spacing = 12, MinWidth = 480 };
        container.Children.Add(searchBox);
        container.Children.Add(emptyText);
        container.Children.Add(resultsScroll);

        try
        {
            await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Quick Jump",
                        Content = container,
                        CloseButtonText = "Close",
                        DefaultButton = ContentDialogButton.Close,
                    };
                    AutomationProperties.SetAutomationId(dialog, "QuickJumpDialog");
                    activeDialog = dialog;
                    dialog.Opened += (_, _) => searchBox.Focus(FocusState.Programmatic);
                    dialog.Closed += (_, _) => quickJumpDebounceTimer.Stop();
                    return dialog;
                });
        }
        finally
        {
            quickJumpDebounceTimer.Stop();
        }

        if (chosenHit is null)
        {
            return;
        }

        if (chosenHit.Kind == "page" && !string.IsNullOrWhiteSpace(chosenHit.PageTag))
        {
            SelectSidebarNavItemByTag(chosenHit.PageTag);
            await NavigateToTagAsync(chosenHit.PageTag);
        }
        else if (chosenHit.Kind == "resident" && chosenHit.Resident is { } resident)
        {
            var isVendor = string.Equals(resident.Type, "Vendor", StringComparison.OrdinalIgnoreCase);
            var targetTag = isVendor ? "vendors" : "residents";
            SelectSidebarNavItemByTag(targetTag);
            await NavigateToTagAsync(targetTag);

            DirectorySearchText = string.Empty;

            _selectedResidentCode = resident.DirectoryCode;
            SyncResidentsCollectionPreservingSelection();
            SetSelectedResidentCore(resident, preserveDraftNote: false);
        }
    }
}
