using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Doorking.WinUI.Views;

/// <summary>System section and shared UI/formatting helpers for Board Settings.</summary>
public sealed partial class BoardSettingsControl
{
    // =========================================================================
    // Section 7: System
    // =========================================================================

    private void BuildSystemReadOnlyControls()
    {
        if (SystemReadOnlyPanel is null || SystemReadOnlyPanel.Children.Count > 0)
        {
            return;
        }

        for (var i = 0; i < SystemReadOnlySpecs.Length; i++)
        {
            var (_, label, _, isSecret) = SystemReadOnlySpecs[i];
            var rowGrid = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 4, 0, 4) };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var keyBlock = CreateStyledTextBlock(label, "BodyStrongTextBlockStyle");
            keyBlock.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(keyBlock, 0);
            rowGrid.Children.Add(keyBlock);

            var valBlock = CreateStyledTextBlock("—", "BodyTextBlockStyle", subtle: true);
            valBlock.IsTextSelectionEnabled = !isSecret;
            valBlock.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(valBlock, 1);
            rowGrid.Children.Add(valBlock);

            _systemReadOnlyValueBlocks[i] = valBlock;
            SystemReadOnlyPanel.Children.Add(rowGrid);
        }
    }

    private void SyncSystemSection()
    {
        if (TalkTimeSecondsNumberBox is null
            || TalkTimePresetComboBox is null
            || TalkTimeModifiedBadge is null
            || OutsideLineDigitComboBox is null
            || OutsideLineModifiedBadge is null)
        {
            return;
        }

        // Talk Time
        var talkSeconds = ParseTalkTimeSeconds(_vm.GetEffectiveValue("talkTime"));
        TalkTimeSecondsNumberBox.Value = talkSeconds.HasValue ? talkSeconds.Value : double.NaN;
        SyncTalkTimePresetCombo(talkSeconds);
        TalkTimeModifiedBadge.Visibility = IsFieldModified("talkTime") ? Visibility.Visible : Visibility.Collapsed;

        // Outside Line Digit
        var digit = _vm.GetEffectiveValue("outsideLineDigit").Trim();
        SelectComboItemByTag(OutsideLineDigitComboBox, digit, fallbackIndex: 0);
        OutsideLineModifiedBadge.Visibility = IsFieldModified("outsideLineDigit") ? Visibility.Visible : Visibility.Collapsed;

        var subtleBrush = Application.Current.Resources.TryGetValue("SubtleTextBrush", out var brushObj)
            && brushObj is Microsoft.UI.Xaml.Media.Brush brush
            ? brush
            : null;

        for (var i = 0; i < SystemReadOnlySpecs.Length; i++)
        {
            var valBlock = _systemReadOnlyValueBlocks[i];
            if (valBlock is null)
            {
                continue;
            }

            var (key, _, isTimestamp, isSecret) = SystemReadOnlySpecs[i];
            var raw = _vm.GetEffectiveValue(key);
            string displayValue;
            if (isSecret)
            {
                displayValue = string.IsNullOrWhiteSpace(raw) ? "—" : "••••";
            }
            else if (isTimestamp)
            {
                displayValue = FormatDownloadStamp(raw);
            }
            else
            {
                displayValue = string.IsNullOrWhiteSpace(raw) ? "—" : raw.Trim();
            }

            valBlock.Text = displayValue;
            if (displayValue == "—" && subtleBrush is not null)
            {
                valBlock.Foreground = subtleBrush;
            }
            else
            {
                valBlock.ClearValue(TextBlock.ForegroundProperty);
            }
        }
    }

    private void SyncTalkTimePresetCombo(int? seconds)
    {
        if (TalkTimePresetComboBox is null)
        {
            return;
        }

        if (!seconds.HasValue)
        {
            SelectComboItemByTag(TalkTimePresetComboBox, "unset", fallbackIndex: TalkTimePresetComboBox.Items.Count - 1);
            return;
        }

        if (Array.IndexOf(TalkTimePresetValues, seconds.Value) >= 0)
        {
            SelectComboItemByTag(TalkTimePresetComboBox, seconds.Value.ToString(CultureInfo.InvariantCulture), fallbackIndex: 0);
        }
        else
        {
            SelectComboItemByTag(TalkTimePresetComboBox, "custom", fallbackIndex: TalkTimePresetComboBox.Items.Count - 2);
        }
    }

    private void OnTalkTimePresetSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi
            || TalkTimePresetComboBox is null
            || TalkTimeSecondsNumberBox is null
            || TalkTimeModifiedBadge is null)
        {
            return;
        }

        var tag = (TalkTimePresetComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
        if (string.Equals(tag, "custom", StringComparison.Ordinal))
        {
            return;
        }

        _isSyncingUi = true;
        try
        {
            if (string.Equals(tag, "unset", StringComparison.Ordinal))
            {
                TalkTimeSecondsNumberBox.Value = double.NaN;
                UpdateDraft("talkTime", string.Empty);
            }
            else if (int.TryParse(tag, NumberStyles.None, CultureInfo.InvariantCulture, out var secs))
            {
                TalkTimeSecondsNumberBox.Value = secs;
                UpdateDraft("talkTime", FormatTalkTimeSeconds(secs));
            }
        }
        catch (Exception ex)
        {
            UiErrorGuard.Report(ex, "BoardSettingsControl.OnTalkTimePresetSelectionChanged");
        }
        finally
        {
            _isSyncingUi = false;
        }

        TalkTimeModifiedBadge.Visibility = IsFieldModified("talkTime") ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnTalkTimeSecondsValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isSyncingUi || TalkTimeModifiedBadge is null)
        {
            return;
        }

        int? secs = double.IsNaN(args.NewValue) ? null : Math.Clamp((int)Math.Round(args.NewValue), 0, 254);
        UpdateDraft("talkTime", FormatTalkTimeSeconds(secs));

        _isSyncingUi = true;
        try
        {
            SyncTalkTimePresetCombo(secs);
        }
        finally
        {
            _isSyncingUi = false;
        }

        TalkTimeModifiedBadge.Visibility = IsFieldModified("talkTime") ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnOutsideLineDigitSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi || OutsideLineDigitComboBox is null || OutsideLineModifiedBadge is null)
        {
            return;
        }

        try
        {
            var tag = (OutsideLineDigitComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
            UpdateDraft("outsideLineDigit", tag);
            OutsideLineModifiedBadge.Visibility = IsFieldModified("outsideLineDigit") ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            UiErrorGuard.Report(ex, "BoardSettingsControl.OnOutsideLineDigitSelectionChanged");
        }
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private static int ParseToneDigitIndex(string? raw)
    {
        var trimmed = raw?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return 0;
        }

        return int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var digit) && digit is >= 1 and <= 9
            ? digit
            : 0;
    }

    private static string BuildRelaySignature(IReadOnlyList<int> relays, IReadOnlyDictionary<string, string>? labels)
    {
        var parts = new string[relays.Count];
        for (var i = 0; i < relays.Count; i++)
        {
            var r = relays[i];
            parts[i] = $"{r}={RelayHelper.GetRelayLabel(r, labels)}";
        }

        return string.Join('|', parts);
    }

    private void UpdateDraft(string key, string value)
    {
        _vm.SetDraftValue(key, value);
        PendingDraftCount = _vm.PendingDraftCount;
    }

    private bool IsFieldModified(string key) => _vm.DraftValues.ContainsKey(key);

    private static bool IsYes(string? value) =>
        string.Equals(value?.Trim(), "Yes", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value?.Trim(), "On", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value?.Trim(), "1", StringComparison.Ordinal)
        || string.Equals(value?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    private static int? ParseTalkTimeSeconds(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        var colon = trimmed.IndexOf(':');
        if (colon >= 0)
        {
            if (int.TryParse(trimmed[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out var mins)
                && int.TryParse(trimmed[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var secs)
                && secs is >= 0 and <= 59)
            {
                var total = (mins * 60) + secs;
                return total is >= 0 and <= 254 ? total : null;
            }

            return null;
        }

        return int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var plainSecs)
            && plainSecs is >= 0 and <= 254
            ? plainSecs
            : null;
    }

    private static string FormatTalkTimeSeconds(int? seconds)
    {
        if (!seconds.HasValue)
        {
            return string.Empty;
        }

        var clamped = Math.Clamp(seconds.Value, 0, 254);
        return string.Create(CultureInfo.InvariantCulture, $"{clamped / 60}:{clamped % 60:D2}");
    }

    private static string FormatDownloadStamp(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "—";
        }

        var trimmed = raw.Trim();
        if (trimmed.EndsWith(" UTC", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4].TrimEnd() + "Z";
        }

        var formatted = TimestampFormatter.FormatLocalDateTime(trimmed);
        return string.IsNullOrWhiteSpace(formatted) ? raw.Trim() : formatted;
    }

    private static void SelectComboItemByTag(ComboBox comboBox, string targetTag, int fallbackIndex)
    {
        for (var i = 0; i < comboBox.Items.Count; i++)
        {
            if (comboBox.Items[i] is ComboBoxItem { Tag: string tag }
                && string.Equals(tag, targetTag, StringComparison.OrdinalIgnoreCase))
            {
                comboBox.SelectedIndex = i;
                return;
            }
        }

        if (fallbackIndex >= 0 && fallbackIndex < comboBox.Items.Count)
        {
            comboBox.SelectedIndex = fallbackIndex;
        }
    }

    private static Grid BuildTwoColumnCheckBoxGrid(
        IReadOnlyList<int> relays,
        IReadOnlyDictionary<string, string>? relayLabels,
        HashSet<int> checkedRelays,
        Func<int, string> automationIdFactory,
        Action<int, bool> onToggle,
        List<(int Relay, CheckBox Box)> outList)
    {
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var rowCount = (relays.Count + 1) / 2;
        for (var r = 0; r < rowCount; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (var i = 0; i < relays.Count; i++)
        {
            var relay = relays[i];
            var box = new CheckBox
            {
                Content = $"{RelayHelper.GetRelayLabel(relay, relayLabels)} (Relay {relay})",
                IsChecked = checkedRelays.Contains(relay),
            };
            AutomationProperties.SetAutomationId(box, automationIdFactory(relay));
            box.Checked += (_, _) => onToggle(relay, true);
            box.Unchecked += (_, _) => onToggle(relay, false);

            Grid.SetRow(box, i / 2);
            Grid.SetColumn(box, i % 2);
            grid.Children.Add(box);
            outList.Add((relay, box));
        }

        return grid;
    }

    private static TextBlock CreateStyledTextBlock(string text, string styleKey, bool subtle = false)
    {
        var tb = new TextBlock { Text = text ?? string.Empty };
        if (Application.Current.Resources.TryGetValue(styleKey, out var styleObj) && styleObj is Style style)
        {
            tb.Style = style;
        }

        if (subtle
            && Application.Current.Resources.TryGetValue("SubtleTextBrush", out var brushObj)
            && brushObj is Microsoft.UI.Xaml.Media.Brush brush)
        {
            tb.Foreground = brush;
        }

        return tb;
    }

    private static Border CreateModifiedBadge()
    {
        var tb = CreateStyledTextBlock("Modified", "CaptionTextBlockStyle");
        if (Application.Current.Resources.TryGetValue("WarningAccentBrush", out var brushObj)
            && brushObj is Microsoft.UI.Xaml.Media.Brush brush)
        {
            tb.Foreground = brush;
        }

        var border = new Border
        {
            Child = tb,
            Visibility = Visibility.Collapsed,
        };
        if (Application.Current.Resources.TryGetValue("StatusBadgeBorderStyle", out var styleObj)
            && styleObj is Style style)
        {
            border.Style = style;
        }

        return border;
    }

    private static Border CreateCardBorder(UIElement child)
    {
        var border = new Border { Child = child };
        if (Application.Current.Resources.TryGetValue("DoorkingCardBorderStyle", out var styleObj)
            && styleObj is Style style)
        {
            border.Style = style;
        }

        return border;
    }
}
