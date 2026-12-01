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
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Doorking.WinUI.Views;

public sealed partial class InsightsControl : UserControl, INotifyPropertyChanged
{
    private readonly InsightsViewModel _vm;
    private readonly MediaPreviewService _mediaPreview;

    private string _loadedPhone = string.Empty;
    private bool _isSyncingPeriod;
    private int _selectedPeriodIndex = 1;
    private string _activeAuditTab = "dormant";
    private bool _isBusy;
    private string _errorText = string.Empty;
    private string _bannerText = string.Empty;
    private string _totalEventsText = "0";
    private string _admitsText = "0";
    private string _deniesText = "0";
    private string _openCyclesText = "0";

    public InsightsControl()
    {
        var services = App.CurrentApp.Services;
        _vm = services.GetRequiredService<InsightsViewModel>();
        _mediaPreview = services.GetRequiredService<MediaPreviewService>();
        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<DormantEntryDto> DormantItems { get; } = [];
    public ObservableCollection<DormantCardEntryDto> DormantCardItems { get; } = [];
    public ObservableCollection<DormantCodeEntryDto> DormantCodeItems { get; } = [];
    public ObservableCollection<UnknownCardDisplayItem> UnknownCardItems { get; } = [];
    public ObservableCollection<EntryCodeUsageDto> EntryCodeItems { get; } = [];
    public ObservableCollection<AuditDayBucketDto> DailyVolumeItems { get; } = [];

    public bool IsDormantTab => string.Equals(_activeAuditTab, "dormant", StringComparison.Ordinal);
    public bool IsDormantCardsTab => string.Equals(_activeAuditTab, "dormantCards", StringComparison.Ordinal);
    public bool IsDormantCodesTab => string.Equals(_activeAuditTab, "dormantCodes", StringComparison.Ordinal);
    public bool IsUnknownCardsTab => string.Equals(_activeAuditTab, "unknown", StringComparison.Ordinal);
    public bool IsEntryCodesTab => string.Equals(_activeAuditTab, "codes", StringComparison.Ordinal);
    public bool IsDailyVolumeTab => string.Equals(_activeAuditTab, "daily", StringComparison.Ordinal);

    public int SelectedPeriodIndex
    {
        get => _selectedPeriodIndex;
        set => SetField(ref _selectedPeriodIndex, value);
    }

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

    public string TotalEventsText
    {
        get => _totalEventsText;
        private set => SetField(ref _totalEventsText, value ?? string.Empty);
    }

    public string AdmitsText
    {
        get => _admitsText;
        private set => SetField(ref _admitsText, value ?? string.Empty);
    }

    public string DeniesText
    {
        get => _deniesText;
        private set => SetField(ref _deniesText, value ?? string.Empty);
    }

    public string OpenCyclesText
    {
        get => _openCyclesText;
        private set => SetField(ref _openCyclesText, value ?? string.Empty);
    }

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
        await _vm.LoadAsync(gatePhone, GetSelectedDays());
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
        UiDispatcherHelper.RunOnUi(DispatcherQueue, SyncFromVm, "InsightsControl.SyncFromVm");

    private void SyncFromVm()
    {
        if (!IsLoaded)
        {
            return;
        }

        IsBusy = _vm.IsLoading || _vm.IsBusy;
        ErrorText = _vm.ErrorMessage ?? string.Empty;
        BannerText = _vm.BannerMessage ?? string.Empty;

        _isSyncingPeriod = true;
        try
        {
            var nextIndex = _vm.Days switch
            {
                30 => 0,
                180 => 2,
                365 => 3,
                _ => 1,
            };
            _selectedPeriodIndex = nextIndex;
            if (PeriodComboBox.SelectedIndex != nextIndex)
            {
                PeriodComboBox.SelectedIndex = nextIndex;
            }
        }
        finally
        {
            _isSyncingPeriod = false;
        }

        var traffic = _vm.Audit?.Traffic;
        TotalEventsText = (traffic?.TotalEvents ?? 0).ToString("N0", CultureInfo.CurrentCulture);
        AdmitsText = (traffic?.Admits ?? 0).ToString("N0", CultureInfo.CurrentCulture);
        DeniesText = (traffic?.Denies ?? 0).ToString("N0", CultureInfo.CurrentCulture);
        OpenCyclesText = (traffic?.OpenCycles ?? 0).ToString("N0", CultureInfo.CurrentCulture);

        RebuildHourlyChart(traffic?.ByHour);

        UiDispatcherHelper.SyncCollection(DormantItems, _vm.Snapshot(_vm.Dormant));
        UiDispatcherHelper.SyncCollection(DormantCardItems, _vm.Snapshot(_vm.DormantCards));
        UiDispatcherHelper.SyncCollection(DormantCodeItems, _vm.Snapshot(_vm.DormantCodes));
        UiDispatcherHelper.SyncCollection(UnknownCardItems, _vm.Snapshot(_vm.UnknownCardItems));
        UiDispatcherHelper.SyncCollection(EntryCodeItems, _vm.Snapshot(_vm.EntryCodes));
        UiDispatcherHelper.SyncCollection(DailyVolumeItems, traffic?.ByDay ?? []);
    }

    private void RebuildHourlyChart(IReadOnlyList<int>? byHour)
    {
        HourlyChartGrid.Children.Clear();
        HourlyChartGrid.ColumnDefinitions.Clear();
        HourlyAxisGrid.Children.Clear();
        HourlyAxisGrid.ColumnDefinitions.Clear();

        var counts = new int[24];
        if (byHour is not null)
        {
            for (var h = 0; h < Math.Min(24, byHour.Count); h++)
            {
                counts[h] = Math.Max(0, byHour[h]);
            }
        }

        var max = Math.Max(1, counts.Max());
        var activeBrush = Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var accentObj)
            && accentObj is Brush accent
            ? accent
            : null;
        var emptyBrush = Application.Current.Resources.TryGetValue("ControlFillColorSecondaryBrush", out var emptyObj)
            && emptyObj is Brush empty
            ? empty
            : null;
        var subtleBrush = Application.Current.Resources.TryGetValue("SubtleTextBrush", out var subtleObj)
            && subtleObj is Brush subtle
            ? subtle
            : null;
        var captionStyle = Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var styleObj)
            && styleObj is Style style
            ? style
            : null;

        for (var h = 0; h < 24; h++)
        {
            HourlyChartGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            HourlyAxisGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var count = counts[h];
            var barHeight = count > 0 ? Math.Max(6.0, Math.Round((double)count / max * 104.0)) : 3.0;
            var bar = new Border
            {
                Height = barHeight,
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(3, 3, 0, 0),
                Background = count > 0 ? activeBrush : emptyBrush,
            };
            var hourLabel = FormatHourFull(h);
            var tip = count == 1 ? $"{hourLabel} — 1 event" : $"{hourLabel} — {count:N0} events";
            ToolTipService.SetToolTip(bar, tip);
            Grid.SetColumn(bar, h);
            HourlyChartGrid.Children.Add(bar);

            if (h % 3 == 0)
            {
                var axisLabel = new TextBlock
                {
                    Text = FormatHourShort(h),
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                if (captionStyle is not null)
                {
                    axisLabel.Style = captionStyle;
                }

                if (subtleBrush is not null)
                {
                    axisLabel.Foreground = subtleBrush;
                }

                Grid.SetColumn(axisLabel, h);
                HourlyAxisGrid.Children.Add(axisLabel);
            }
        }
    }

    private static string FormatHourShort(int hour)
    {
        var h12 = hour % 12 == 0 ? 12 : hour % 12;
        return $"{h12}{(hour < 12 ? "a" : "p")}";
    }

    private static string FormatHourFull(int hour)
    {
        var h12 = hour % 12 == 0 ? 12 : hour % 12;
        return $"{h12}:00 {(hour < 12 ? "AM" : "PM")}";
    }

    private int GetSelectedDays() => SelectedPeriodIndex switch
    {
        0 => 30,
        2 => 180,
        3 => 365,
        _ => 90,
    };

    private async void OnPeriodSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingPeriod
            || PeriodComboBox.SelectedIndex < 0
            || PeriodComboBox.SelectedIndex == SelectedPeriodIndex
            || string.IsNullOrWhiteSpace(_vm.GatePhone))
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            SelectedPeriodIndex = PeriodComboBox.SelectedIndex;
            await _vm.LoadAsync(_vm.GatePhone, GetSelectedDays());
            SyncFromVm();
        }, msg => ErrorText = msg, "InsightsControl.OnPeriodSelectionChanged");
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.RefreshAsync();
            SyncFromVm();
        }, msg => ErrorText = msg, "InsightsControl.OnRefreshClick");
    }

    private void OnAuditTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is SelectorBarItem { Tag: string tag })
        {
            _activeAuditTab = tag;
            OnPropertyChanged(nameof(IsDormantTab));
            OnPropertyChanged(nameof(IsDormantCardsTab));
            OnPropertyChanged(nameof(IsDormantCodesTab));
            OnPropertyChanged(nameof(IsUnknownCardsTab));
            OnPropertyChanged(nameof(IsEntryCodesTab));
            OnPropertyChanged(nameof(IsDailyVolumeTab));
        }
    }

    private async void OnViewUnknownCardSnapshotClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: UnknownCardDisplayItem item } || !item.HasSnapshot)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            if (XamlRoot is not { } root)
            {
                return;
            }

            var row = new TransactionRowDto
            {
                Minute = item.LastMinute,
                Date = XamlHelpers.FormatLocalDate(item.LastSeen),
                Time = string.Empty,
                EventType = $"Card #{item.CardNumber}",
                Number = item.CardNumber,
                Lookup = "card",
                Camera = true,
                SnapshotFiles = item.SnapshotFiles,
            };

            await _mediaPreview.ShowTransactionMediaAsync(root, _vm.GatePhone, row, isPortal: false);
        }, msg => ErrorText = msg, "InsightsControl.OnViewUnknownCardSnapshotClick");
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
