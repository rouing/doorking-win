using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Doorking.Core.Models;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Doorking.WinUI.Views;

public sealed partial class SchedulesControl : UserControl, INotifyPropertyChanged
{
    private readonly SchedulesViewModel _vm;
    private readonly DialogService _dialogService;

    private string _loadedPhone = string.Empty;
    private bool _isSyncing;
    private bool _isBusy;
    private string _errorText = string.Empty;
    private string _bannerText = string.Empty;

    public SchedulesControl()
    {
        var services = App.CurrentApp.Services;
        _vm = services.GetRequiredService<SchedulesViewModel>();
        _dialogService = services.GetRequiredService<DialogService>();
        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<ScheduleDto> ScheduleItems { get; } = [];

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetField(ref _isBusy, value);
    }

    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (SetField(ref _errorText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    public string BannerText
    {
        get => _bannerText;
        private set
        {
            if (SetField(ref _bannerText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasBanner));
            }
        }
    }

    public bool HasBanner => !string.IsNullOrWhiteSpace(BannerText);

    public async Task EnsureLoadedAsync(string gatePhone)
    {
        if (string.IsNullOrWhiteSpace(gatePhone))
        {
            return;
        }

        if (string.Equals(_loadedPhone, gatePhone, StringComparison.Ordinal))
        {
            return;
        }

        _loadedPhone = gatePhone;
        await _vm.LoadAsync(gatePhone);
        SyncFromVm();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged += OnVmPropertyChanged;
        SyncFromVm();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged -= OnVmPropertyChanged;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        UiDispatcherHelper.RunOnUi(DispatcherQueue, SyncFromVm, "SchedulesControl.SyncFromVm");

    private void SyncFromVm()
    {
        if (!IsLoaded)
        {
            return;
        }

        _isSyncing = true;
        try
        {
            IsBusy = _vm.IsLoading || _vm.IsBusy;
            ErrorText = _vm.ErrorMessage ?? string.Empty;
            BannerText = _vm.BannerMessage ?? string.Empty;
            UiDispatcherHelper.SyncCollection(ScheduleItems, _vm.Snapshot(_vm.Schedules));
        }
        finally
        {
            _isSyncing = false;
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.LoadAsync();
            SyncFromVm();
        }, msg => ErrorText = msg, "SchedulesControl.OnRefreshClick");
    }

    private async void OnAddScheduleClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(() => ShowScheduleEditorDialogAsync(existing: null), msg => ErrorText = msg, "SchedulesControl.OnAddScheduleClick");
    }

    private async void OnEditScheduleClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ScheduleDto schedule })
        {
            await UiErrorGuard.RunAsync(() => ShowScheduleEditorDialogAsync(existing: schedule), msg => ErrorText = msg, "SchedulesControl.OnEditScheduleClick");
        }
    }

    private async void OnScheduleToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncing)
        {
            return;
        }

        if (sender is ToggleSwitch { Tag: ScheduleDto schedule } toggle)
        {
            if (toggle.IsOn == schedule.Enabled)
            {
                return;
            }

            await UiErrorGuard.RunAsync(async () =>
            {
                await _vm.ToggleEnabledAsync(schedule);
                SyncFromVm();
            }, msg => ErrorText = msg, "SchedulesControl.OnScheduleToggled");
        }
    }

    private async void OnRunNowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ScheduleDto schedule })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                await _vm.RunNowAsync(schedule.Id);
                SyncFromVm();
            }, msg => ErrorText = msg, "SchedulesControl.OnRunNowClick");
        }
    }

    private async void OnDeleteScheduleClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ScheduleDto schedule })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Delete Schedule",
                        Content = new TextBlock
                        {
                            Text = $"Delete the {XamlHelpers.FormatDays(schedule.Days)} at {schedule.Time} schedule?",
                            TextWrapping = TextWrapping.Wrap,
                        },
                        PrimaryButtonText = "Delete",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Close,
                    };
                    AutomationProperties.SetAutomationId(dialog, "DeleteScheduleConfirmDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            await _vm.DeleteScheduleAsync(schedule.Id);
            SyncFromVm();
        }, msg => ErrorText = msg, "SchedulesControl.OnDeleteScheduleClick");
    }

    private async Task ShowScheduleEditorDialogAsync(ScheduleDto? existing)
    {
        var isEdit = existing is not null;
        var selectedDays = new HashSet<int>(existing?.Days ?? (int[])[1, 2, 3, 4, 5]);
        var selectedActions = new HashSet<string>(existing?.Actions ?? (string[])["pull_residents", "pull_transactions"], StringComparer.Ordinal);

        (int Day, string Label, string Id)[] daySpecs =
        [
            (0, "Sun", "ScheduleDaySunCheckBox"),
            (1, "Mon", "ScheduleDayMonCheckBox"),
            (2, "Tue", "ScheduleDayTueCheckBox"),
            (3, "Wed", "ScheduleDayWedCheckBox"),
            (4, "Thu", "ScheduleDayThuCheckBox"),
            (5, "Fri", "ScheduleDayFriCheckBox"),
            (6, "Sat", "ScheduleDaySatCheckBox"),
        ];

        var daysPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var dayBoxes = new List<(int Day, CheckBox Box)>(7);
        foreach (var (day, label, id) in daySpecs)
        {
            var box = new CheckBox
            {
                Content = label,
                IsChecked = selectedDays.Contains(day),
                MinWidth = 56,
            };
            AutomationProperties.SetAutomationId(box, id);
            dayBoxes.Add((day, box));
            daysPanel.Children.Add(box);
        }

        var initialTime = ParseTimeOrDefault(existing?.Time, new TimeSpan(2, 0, 0));
        var timePicker = new TimePicker
        {
            Header = "Run Time",
            ClockIdentifier = "24HourClock",
            Time = initialTime,
        };
        AutomationProperties.SetAutomationId(timePicker, "ScheduleTimePicker");

        (string Action, string Label, string Id)[] actionSpecs =
        [
            ("pull_residents", "Pull Residents", "ScheduleActionPullResidentsCheckBox"),
            ("pull_transactions", "Pull Transactions", "ScheduleActionPullTransactionsCheckBox"),
            ("pull_snapshots", "Pull Snapshots", "ScheduleActionPullSnapshotsCheckBox"),
            ("send_changes", "Send Working-Copy Changes", "ScheduleActionSendChangesCheckBox"),
        ];

        var actionsStack = new StackPanel { Spacing = 4 };
        var actionBoxes = new List<(string Action, CheckBox Box)>(4);
        foreach (var (action, label, id) in actionSpecs)
        {
            var box = new CheckBox
            {
                Content = label,
                IsChecked = selectedActions.Contains(action),
            };
            AutomationProperties.SetAutomationId(box, id);
            actionBoxes.Add((action, box));
            actionsStack.Children.Add(box);
        }

        var enabledCheckBox = new CheckBox
        {
            Content = "Schedule enabled",
            IsChecked = existing?.Enabled ?? true,
        };
        AutomationProperties.SetAutomationId(enabledCheckBox, "ScheduleEnabledCheckBox");

        var validationText = new TextBlock
        {
            Text = string.Empty,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        if (Application.Current.Resources.TryGetValue("DangerAccentBrush", out var brushObj)
            && brushObj is Microsoft.UI.Xaml.Media.Brush dangerBrush)
        {
            validationText.Foreground = dangerBrush;
        }

        var formStack = new StackPanel { Spacing = 12, MinWidth = 460 };
        formStack.Children.Add(new TextBlock { Text = "Days of Week" });
        formStack.Children.Add(daysPanel);
        formStack.Children.Add(timePicker);
        formStack.Children.Add(new TextBlock { Text = "Actions" });
        formStack.Children.Add(actionsStack);
        formStack.Children.Add(enabledCheckBox);
        formStack.Children.Add(validationText);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = isEdit ? "Edit Schedule" : "Add Schedule",
            Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = 520,
                Content = formStack,
            },
            PrimaryButtonText = isEdit ? "Save" : "Create",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        AutomationProperties.SetAutomationId(dialog, "ScheduleEditorDialog");

        ScheduleInputDto? builtInput = null;
        dialog.PrimaryButtonClick += (_, args) =>
        {
            var days = dayBoxes.Where(d => d.Box.IsChecked == true).Select(d => d.Day).ToList();
            var actions = actionBoxes.Where(a => a.Box.IsChecked == true).Select(a => a.Action).ToList();

            if (days.Count == 0)
            {
                validationText.Text = "Select at least one day of the week.";
                validationText.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }

            if (actions.Count == 0)
            {
                validationText.Text = "Select at least one action to run.";
                validationText.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }

            var timeText = string.Format(
                CultureInfo.InvariantCulture,
                "{0:D2}:{1:D2}",
                timePicker.Time.Hours,
                timePicker.Time.Minutes);

            builtInput = new ScheduleInputDto(
                days: days,
                time: timeText,
                actions: actions,
                enabled: enabledCheckBox.IsChecked == true);
        };

        var result = await _dialogService.ShowAsync(() => XamlRoot, _ => dialog);
        if (result != ContentDialogResult.Primary || builtInput is null)
        {
            return;
        }

        if (isEdit)
        {
            await _vm.UpdateScheduleAsync(existing!.Id, builtInput);
        }
        else
        {
            await _vm.CreateScheduleAsync(builtInput);
        }

        SyncFromVm();
    }

    private static TimeSpan ParseTimeOrDefault(string? raw, TimeSpan fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        var parts = raw.Trim().Split(':');
        if (parts.Length >= 2
            && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hour)
            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var minute)
            && hour is >= 0 and <= 23
            && minute is >= 0 and <= 59)
        {
            return new TimeSpan(hour, minute, 0);
        }

        return fallback;
    }

    private void OnErrorClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.ErrorMessage = null;
        ErrorText = string.Empty;
    }

    private void OnBannerClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.BannerMessage = null;
        BannerText = string.Empty;
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
