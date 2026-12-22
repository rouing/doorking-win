using System.Globalization;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Doorking.WinUI.Views;

// Builds schema-driven WinUI controls for DoorKing 1812 GateSettingRowDto entries keyed on Kind.
internal static class SchemaSettingsPanelBuilder
{
    private const string WritesDisabledNote =
        "Sending changes to this 1812 board is currently disabled on the server. You can still edit and save the working copy.";

    private static readonly (string Value, string Label)[] DeviceTypes =
    [
        ("", "None"),
        ("card", "Card"),
        ("transmitter", "Transmitter"),
        ("access_code", "Access Code"),
        ("other", "Other"),
    ];

    // Builds the full panel for a single setting group with board-level firmware InfoBars.
    internal static void PopulateGroupPanel(
        StackPanel host,
        IReadOnlyList<GateSettingRowDto> rows,
        Func<string, string> getEffectiveValue,
        Action<string, string> onValueChanged,
        BoardInfoDto? boardInfo,
        bool writesEnabled,
        int maxRelays)
    {
        host.Children.Clear();

        if (!writesEnabled)
        {
            host.Children.Add(new InfoBar
            {
                Severity = InfoBarSeverity.Informational,
                IsClosable = false,
                IsOpen = true,
                Message = WritesDisabledNote,
            });
        }

        if (boardInfo is not null)
        {
            foreach (var notice in boardInfo.Notices)
            {
                var severity = notice.Severity switch
                {
                    "error" => InfoBarSeverity.Error,
                    "info" => InfoBarSeverity.Informational,
                    _ => InfoBarSeverity.Warning,
                };
                host.Children.Add(new InfoBar
                {
                    Severity = severity,
                    IsClosable = false,
                    IsOpen = true,
                    Message = notice.Message,
                });
            }
        }

        foreach (var row in rows)
        {
            host.Children.Add(BuildRowCard(row, getEffectiveValue(row.Key), onValueChanged, boardInfo, maxRelays));
        }
    }

    private static FrameworkElement BuildRowCard(
        GateSettingRowDto row,
        string value,
        Action<string, string> onValueChanged,
        BoardInfoDto? boardInfo,
        int maxRelays)
    {
        var body = new StackPanel { Spacing = 6 };

        var header = new StackPanel { Spacing = 2 };
        var title = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(row.Name) ? row.Key : row.Name,
            TextWrapping = TextWrapping.Wrap,
        };
        ApplyStyle(title, "BodyStrongTextBlockStyle");
        header.Children.Add(title);

        if (!string.IsNullOrWhiteSpace(row.Help))
        {
            var help = new TextBlock
            {
                Text = row.Help,
                TextWrapping = TextWrapping.Wrap,
            };
            ApplyStyle(help, "CaptionTextBlockStyle", subtle: true);
            header.Children.Add(help);
        }

        body.Children.Add(header);

        var fwNotice = Series1812Helper.SettingFirmwareNotice(row, boardInfo);
        if (fwNotice is not null)
        {
            body.Children.Add(new InfoBar
            {
                Severity = InfoBarSeverity.Warning,
                IsClosable = false,
                IsOpen = true,
                Message = fwNotice,
            });
        }

        var errorText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        ApplyStyle(errorText, "CaptionTextBlockStyle");
        if (Application.Current.Resources.TryGetValue("DangerAccentBrush", out var dangerObj)
            && dangerObj is Brush dangerBrush)
        {
            errorText.Foreground = dangerBrush;
        }

        void UpdateValidation(string candidate)
        {
            var err = SettingValue1812.ValidateSettingValue(row, candidate, maxRelays);
            errorText.Text = err ?? string.Empty;
            errorText.Visibility = err is null ? Visibility.Collapsed : Visibility.Visible;
        }

        void Emit(string candidate)
        {
            UpdateValidation(candidate);
            onValueChanged(row.Key, candidate);
        }

        body.Children.Add(BuildEditor(row, value, row.Editable, Emit, maxRelays));
        body.Children.Add(errorText);
        if (row.Editable)
        {
            UpdateValidation(value);
        }

        var border = new Border { Child = body };
        if (Application.Current.Resources.TryGetValue("DoorkingCardBorderStyle", out var styleObj) && styleObj is Style cardStyle)
        {
            border.Style = cardStyle;
        }

        return border;
    }

    private static FrameworkElement BuildEditor(
        GateSettingRowDto row,
        string value,
        bool editable,
        Action<string> onValueChanged,
        int maxRelays)
    {
        if (!editable)
        {
            var readOnlyText = new TextBlock
            {
                Text = string.IsNullOrEmpty(value) ? "—" : value,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            };
            ApplyStyle(readOnlyText, "BodyTextBlockStyle", subtle: true);
            return readOnlyText;
        }

        if (row.Secret)
        {
            var initiallyMasked = SettingValue1812.IsMaskedSecret(value);
            var passwordBox = new PasswordBox
            {
                PlaceholderText = initiallyMasked ? "Unchanged (hidden)" : string.Empty,
                Password = initiallyMasked ? string.Empty : value,
                MaxWidth = 360,
                HorizontalAlignment = HorizontalAlignment.Left,
                MinWidth = 240,
            };
            if (row.MaxLength is int maxLen && maxLen > 0)
            {
                passwordBox.MaxLength = maxLen;
            }

            AutomationProperties.SetAutomationId(passwordBox, $"SchemaSecret_{row.Key}");
            passwordBox.PasswordChanged += (_, _) =>
            {
                var next = passwordBox.Password;
                if (SettingValue1812.IsMaskedSecret(next) || string.IsNullOrWhiteSpace(next))
                {
                    onValueChanged(row.Value);
                    return;
                }

                onValueChanged(next);
            };
            return passwordBox;
        }

        var kind = (row.Kind ?? "text").Trim().ToLowerInvariant();
        return kind switch
        {
            "bool" => BuildBoolEditor(row, value, onValueChanged),
            "enum" => BuildEnumEditor(row, value, onValueChanged),
            "number" => BuildNumberEditor(row, value, onValueChanged),
            "timerange" => BuildTimeRangeEditor(row, value, onValueChanged),
            "time" => BuildTextEditor(row, value, onValueChanged, "HH:MM"),
            "daymask" => BuildDayMaskEditor(row, value, onValueChanged),
            "relaymask" => BuildRelayMaskEditor(row, value, onValueChanged, maxRelays),
            "date" => BuildDateEditor(row, value, onValueChanged),
            "monthday" => BuildTextEditor(row, value, onValueChanged, "M/D"),
            "bitmask" => BuildTextEditor(row, value, onValueChanged, "0101010"),
            "floormask" => BuildTextEditor(row, value, onValueChanged, "1,2,3"),
            "device" => BuildDeviceEditor(row, value, onValueChanged),
            _ => BuildTextEditor(row, value, onValueChanged),
        };
    }

    private static FrameworkElement BuildBoolEditor(
        GateSettingRowDto row,
        string value,
        Action<string> onValueChanged)
    {
        var toggle = new ToggleSwitch
        {
            OnContent = "Yes",
            OffContent = "No",
            IsOn = SettingValue1812.ParseBool(value),
        };
        AutomationProperties.SetAutomationId(toggle, $"SchemaBool_{row.Key}");
        toggle.Toggled += (_, _) => onValueChanged(SettingValue1812.FormatBool(toggle.IsOn));
        return toggle;
    }

    private static FrameworkElement BuildEnumEditor(
        GateSettingRowDto row,
        string value,
        Action<string> onValueChanged)
    {
        var options = new List<GateSettingOptionDto>(row.Options ?? []);
        if (value.Length > 0 && options.All(o => !string.Equals(o.Value, value, StringComparison.Ordinal)))
        {
            options.Add(new GateSettingOptionDto(value, value));
        }

        var combo = new ComboBox
        {
            MinWidth = 200,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        var selectedIndex = -1;
        for (var i = 0; i < options.Count; i++)
        {
            combo.Items.Add(options[i].Label);
            if (string.Equals(options[i].Value, value, StringComparison.Ordinal))
            {
                selectedIndex = i;
            }
        }

        combo.SelectedIndex = selectedIndex;
        AutomationProperties.SetAutomationId(combo, $"SchemaEnum_{row.Key}");
        combo.SelectionChanged += (_, _) =>
        {
            var idx = combo.SelectedIndex;
            if (idx >= 0 && idx < options.Count)
            {
                onValueChanged(options[idx].Value);
            }
        };
        return combo;
    }

    private static FrameworkElement BuildNumberEditor(
        GateSettingRowDto row,
        string value,
        Action<string> onValueChanged)
    {
        var box = new TextBox
        {
            Text = value,
            MinWidth = 140,
            MaxWidth = 200,
            HorizontalAlignment = HorizontalAlignment.Left,
            PlaceholderText = row.Min is int min && row.Max is int max ? $"{min}–{max}" : string.Empty,
        };
        AutomationProperties.SetAutomationId(box, $"SchemaNumber_{row.Key}");
        box.TextChanged += (_, _) => onValueChanged(box.Text);
        return box;
    }

    private static FrameworkElement BuildTimeRangeEditor(
        GateSettingRowDto row,
        string value,
        Action<string> onValueChanged)
    {
        var (initialStart, initialEnd) = SettingValue1812.ParseTimeRange(value);
        var startBox = new TextBox
        {
            Header = "Start (HH:MM)",
            PlaceholderText = "00:00",
            Text = initialStart,
            MaxLength = 5,
            Width = 120,
        };
        var endBox = new TextBox
        {
            Header = "End (HH:MM)",
            PlaceholderText = "23:59",
            Text = initialEnd,
            MaxLength = 5,
            Width = 120,
        };
        var clearBtn = new Button
        {
            Content = "Clear",
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        void Emit() => onValueChanged(SettingValue1812.FormatTimeRange(startBox.Text, endBox.Text));

        startBox.TextChanged += (_, _) => Emit();
        endBox.TextChanged += (_, _) => Emit();
        clearBtn.Click += (_, _) =>
        {
            startBox.Text = string.Empty;
            endBox.Text = string.Empty;
            onValueChanged(string.Empty);
        };

        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.Add(startBox);
        panel.Children.Add(new TextBlock { Text = "to", VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 6) });
        panel.Children.Add(endBox);
        panel.Children.Add(clearBtn);
        return panel;
    }

    private static FrameworkElement BuildDayMaskEditor(
        GateSettingRowDto row,
        string value,
        Action<string> onValueChanged)
    {
        var state = SettingValue1812.ParseDayMask(value);
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        for (var i = 0; i < 7; i++)
        {
            var idx = i;
            var btn = new ToggleButton
            {
                Content = SettingValue1812.DayMaskLetters[i].ToString(),
                IsChecked = state[i],
                MinWidth = 36,
            };
            AutomationProperties.SetName(btn, $"{row.Name} {SettingValue1812.DayMaskNames[i]}");
            btn.Click += (_, _) =>
            {
                state[idx] = btn.IsChecked == true;
                onValueChanged(SettingValue1812.FormatDayMask(state));
            };
            panel.Children.Add(btn);
        }

        return panel;
    }

    private static FrameworkElement BuildRelayMaskEditor(
        GateSettingRowDto row,
        string value,
        Action<string> onValueChanged,
        int maxRelays)
    {
        var count = Math.Max(1, maxRelays);
        var selected = new HashSet<int>(SettingValue1812.ParseRelayMask(value, count));
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        for (var r = 0; r < count; r++)
        {
            var relayIndex = r;
            var btn = new ToggleButton
            {
                Content = $"R{r}",
                IsChecked = selected.Contains(r),
                MinWidth = 44,
            };
            AutomationProperties.SetName(btn, $"{row.Name} Relay {r}");
            btn.Click += (_, _) =>
            {
                if (btn.IsChecked == true)
                {
                    selected.Add(relayIndex);
                }
                else
                {
                    selected.Remove(relayIndex);
                }

                onValueChanged(SettingValue1812.FormatRelayMask(selected, count));
            };
            panel.Children.Add(btn);
        }

        return panel;
    }

    private static FrameworkElement BuildDateEditor(
        GateSettingRowDto row,
        string value,
        Action<string> onValueChanged)
    {
        var box = new TextBox
        {
            Text = value,
            PlaceholderText = "MM-DD",
            MaxLength = 5,
            Width = 120,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetAutomationId(box, $"SchemaDate_{row.Key}");
        box.TextChanged += (_, _) => onValueChanged(box.Text);
        return box;
    }

    private static FrameworkElement BuildDeviceEditor(
        GateSettingRowDto row,
        string value,
        Action<string> onValueChanged)
    {
        var (initialType, initialNumber) = SettingValue1812.ParseDevice(value);

        var typeCombo = new ComboBox
        {
            Header = "Type",
            MinWidth = 140,
        };
        var selectedIdx = 0;
        for (var i = 0; i < DeviceTypes.Length; i++)
        {
            typeCombo.Items.Add(DeviceTypes[i].Label);
            if (string.Equals(DeviceTypes[i].Value, initialType, StringComparison.Ordinal))
            {
                selectedIdx = i;
            }
        }

        typeCombo.SelectedIndex = selectedIdx;
        var numBox = new TextBox
        {
            Header = "Number",
            Text = initialNumber,
            Width = 140,
            IsEnabled = selectedIdx > 0,
        };

        void Emit()
        {
            var idx = typeCombo.SelectedIndex;
            var devType = idx >= 0 && idx < DeviceTypes.Length ? DeviceTypes[idx].Value : string.Empty;
            numBox.IsEnabled = devType.Length > 0;
            if (devType.Length == 0)
            {
                onValueChanged(string.Empty);
                return;
            }

            onValueChanged(SettingValue1812.FormatDevice(devType, numBox.Text));
        }

        typeCombo.SelectionChanged += (_, _) => Emit();
        numBox.TextChanged += (_, _) => Emit();

        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.Add(typeCombo);
        panel.Children.Add(numBox);
        return panel;
    }

    private static FrameworkElement BuildTextEditor(
        GateSettingRowDto row,
        string value,
        Action<string> onValueChanged,
        string? placeholder = null)
    {
        var box = new TextBox
        {
            Text = value,
            MinWidth = 220,
            MaxWidth = 380,
            HorizontalAlignment = HorizontalAlignment.Left,
            PlaceholderText = placeholder ?? string.Empty,
        };
        if (row.MaxLength is int maxLen && maxLen > 0)
        {
            box.MaxLength = maxLen;
        }

        AutomationProperties.SetAutomationId(box, $"SchemaText_{row.Key}");
        box.TextChanged += (_, _) => onValueChanged(box.Text);
        return box;
    }

    private static void ApplyStyle(TextBlock block, string resourceKey, bool subtle = false)
    {
        if (Application.Current.Resources.TryGetValue(resourceKey, out var styleObj) && styleObj is Style style)
        {
            block.Style = style;
        }

        if (subtle
            && Application.Current.Resources.TryGetValue("SubtleTextBrush", out var brushObj)
            && brushObj is Brush brush)
        {
            block.Foreground = brush;
        }
    }
}
