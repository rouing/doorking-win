using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Doorking.Core.Domain;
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
    [Flags]
    private enum SyncFlags
    {
        None = 0,
        Status = 1 << 0,
        Schedules = 1 << 1,
        All = Status | Schedules,
    }

    private readonly SchedulesViewModel _vm;
    private readonly DialogService _dialogService;

    private int _syncQueued;
    private int _pendingSyncFlags;

    private string _loadedPhone = string.Empty;
    private bool _isSyncing;
    private bool _isBusy;
    private const string Series1812ScheduleTcpNote =
        "Scheduled pulls on this 1812 Network (TCP) connection open one short connection ending with a disconnect (0x0C), which briefly pauses board transaction emails during the pull.";
    private bool _supportsServerInitiated;
    private string _serverInitiatedUnavailableNote = string.Empty;
    private bool _isSeries1812Tcp;
    private bool _writesEnabled;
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

    public bool SupportsServerInitiated
    {
        get => _supportsServerInitiated;
        private set => SetField(ref _supportsServerInitiated, value);
    }

    public string ServerInitiatedUnavailableNote
    {
        get => _serverInitiatedUnavailableNote;
        private set => SetField(ref _serverInitiatedUnavailableNote, value ?? string.Empty);
    }

    public bool IsSeries1812Tcp
    {
        get => _isSeries1812Tcp;
        private set => SetField(ref _isSeries1812Tcp, value);
    }

    public string Series1812TcpNote { get; } = Series1812ScheduleTcpNote;

    public bool ShowWritesDisabledNote => SupportsServerInitiated && !_writesEnabled;

    public string WritesDisabledNote { get; } = SchedulesViewModel.WritesDisabledSchedulesNote;

    public void ApplyGateConnection(GateInfoDto? gate)
    {
        _vm.ApplyGateConnection(gate);
        SupportsServerInitiated = _vm.SupportsServerInitiated;
        ServerInitiatedUnavailableNote = _vm.ServerInitiatedUnavailableNote;
        var is1812 = SystemFamilies.IsSeries1812(gate?.SystemFamily ?? gate?.Capabilities.SystemFamily);
        var isTcp = string.Equals(ConnTypeHelper.Normalize(gate?.ConnType), ConnTypes.NetworkTcp, StringComparison.Ordinal);
        IsSeries1812Tcp = is1812 && isTcp;
        _writesEnabled = _vm.WritesEnabled;
        OnPropertyChanged(nameof(ShowWritesDisabledNote));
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
        ApplySync(SyncFlags.All);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.Schedules.CollectionChanged += OnSchedulesCollectionChanged;
        ApplySync(SyncFlags.All);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.Schedules.CollectionChanged -= OnSchedulesCollectionChanged;
        Interlocked.Exchange(ref _syncQueued, 0);
        Interlocked.Exchange(ref _pendingSyncFlags, 0);
    }

    private void OnSchedulesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.Schedules);

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var flags = e.PropertyName switch
        {
            nameof(SchedulesViewModel.IsLoading)
                or nameof(SchedulesViewModel.IsBusy)
                or nameof(SchedulesViewModel.SupportsServerInitiated)
                or nameof(SchedulesViewModel.ServerInitiatedUnavailableNote)
                or nameof(SchedulesViewModel.ErrorMessage)
                or nameof(SchedulesViewModel.BannerMessage) => SyncFlags.Status,
            _ => SyncFlags.None,
        };

        ScheduleSync(flags);
    }

    private void ScheduleSync(SyncFlags flags)
    {
        if (flags == SyncFlags.None)
        {
            return;
        }

        Interlocked.Or(ref _pendingSyncFlags, (int)flags);
        if (Interlocked.Exchange(ref _syncQueued, 1) == 0)
        {
            UiDispatcherHelper.EnqueueOnUi(DispatcherQueue, DrainPendingSync, "SchedulesControl.DrainPendingSync");
        }
    }

    private void DrainPendingSync()
    {
        Interlocked.Exchange(ref _syncQueued, 0);
        var raw = Interlocked.Exchange(ref _pendingSyncFlags, 0);
        if (raw == 0)
        {
            return;
        }

        ApplySync((SyncFlags)raw);
    }

    private void ApplySync(SyncFlags flags)
    {
        if (!IsLoaded)
        {
            return;
        }

        _isSyncing = true;
        try
        {
            if ((flags & SyncFlags.Status) != 0)
            {
                IsBusy = _vm.IsLoading || _vm.IsBusy;
                SupportsServerInitiated = _vm.SupportsServerInitiated;
                ServerInitiatedUnavailableNote = _vm.ServerInitiatedUnavailableNote;
                ErrorText = _vm.ErrorMessage ?? string.Empty;
                BannerText = _vm.BannerMessage ?? string.Empty;
            }

            if ((flags & SyncFlags.Schedules) != 0)
            {
                UiDispatcherHelper.SyncCollection(ScheduleItems, _vm.Snapshot(_vm.Schedules));
            }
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
            ApplySync(SyncFlags.All);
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
                ApplySync(SyncFlags.All);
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
                ApplySync(SyncFlags.Status);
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
            ApplySync(SyncFlags.All);
        }, msg => ErrorText = msg, "SchedulesControl.OnDeleteScheduleClick");
    }

    private async Task ShowScheduleEditorDialogAsync(ScheduleDto? existing)
    {
        var isEdit = existing is not null;
        var serverInitiated = _vm.SupportsServerInitiated;
        var selectedDays = new HashSet<int>(existing?.Days ?? (int[])[1, 2, 3, 4, 5]);
        var defaultActions = serverInitiated
            ? (string[])["residents", "transactions"]
            : (string[])["snapshots"];
        static string NormalizeAction(string action) => action switch
        {
            "pull_residents" => "residents",
            "pull_transactions" => "transactions",
            "pull_snapshots" => "snapshots",
            "send_changes" => "send",
            _ => action,
        };

        var storedActionsByCanonical = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in existing?.Actions ?? defaultActions)
        {
            var canonical = NormalizeAction(raw);
            if (!storedActionsByCanonical.TryGetValue(canonical, out var tokens))
            {
                tokens = [];
                storedActionsByCanonical[canonical] = tokens;
            }

            tokens.Add(raw);
        }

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
            ("residents", "Pull Residents", "ScheduleActionPullResidentsCheckBox"),
            ("transactions", "Pull Activity", "ScheduleActionPullTransactionsCheckBox"),
            ("snapshots", "Pull Snapshots", "ScheduleActionPullSnapshotsCheckBox"),
            ("send", "Send Working-Copy Changes", "ScheduleActionSendChangesCheckBox"),
        ];

        var actionsStack = new StackPanel { Spacing = 4 };
        if (!serverInitiated)
        {
            actionsStack.Children.Add(new TextBlock
            {
                Text = ConnTypeHelper.LocalSerialSchedulesNote,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        if (IsSeries1812Tcp)
        {
            actionsStack.Children.Add(new TextBlock
            {
                Text = Series1812ScheduleTcpNote,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        if (serverInitiated && !_writesEnabled)
        {
            actionsStack.Children.Add(new TextBlock
            {
                Text = SchedulesViewModel.WritesDisabledSchedulesNote,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        var actionBoxes = new List<(IReadOnlyList<string> Actions, CheckBox Box)>(4);
        var preservedActions = new List<string>();
        foreach (var (action, label, id) in actionSpecs)
        {
            var isStored = storedActionsByCanonical.TryGetValue(action, out var storedTokens);
            var unavailableOnLocalLink = !serverInitiated && !SchedulesViewModel.IsSnapshotAction(action);
            var unavailableSend = SchedulesViewModel.IsSendAction(action) && !_writesEnabled;
            var isUnavailable = unavailableOnLocalLink || unavailableSend;

            if (unavailableOnLocalLink && !isStored)
            {
                continue;
            }

            var box = new CheckBox
            {
                Content = isUnavailable && isStored ? $"{label} (unavailable now, stored)" : label,
                IsEnabled = isStored || !isUnavailable,
                IsChecked = isStored,
            };
            AutomationProperties.SetAutomationId(box, id);
            actionBoxes.Add((isStored ? storedTokens! : [action], box));
            actionsStack.Children.Add(box);
        }

        foreach (var (canonical, tokens) in storedActionsByCanonical)
        {
            if (!actionSpecs.Any(s => string.Equals(s.Action, canonical, StringComparison.OrdinalIgnoreCase)))
            {
                preservedActions.AddRange(tokens);
            }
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
            var actions = actionBoxes
                .Where(a => a.Box.IsChecked == true)
                .SelectMany(a => a.Actions)
                .Concat(preservedActions)
                .ToList();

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

        ApplySync(SyncFlags.All);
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
