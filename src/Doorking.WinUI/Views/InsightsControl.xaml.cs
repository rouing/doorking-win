using System.Collections.ObjectModel;
using System.Collections.Specialized;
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
    [Flags]
    private enum SyncFlags
    {
        None = 0,
        Status = 1 << 0,
        Days = 1 << 1,
        AuditSummary = 1 << 2,
        Dormant = 1 << 3,
        DormantCards = 1 << 4,
        DormantCodes = 1 << 5,
        UnknownCards = 1 << 6,
        EntryCodes = 1 << 7,
        DailyVolume = 1 << 8,
        AllAuditData = AuditSummary | Dormant | DormantCards | DormantCodes | UnknownCards | EntryCodes | DailyVolume,
        All = Status | Days | AllAuditData,
    }

    private readonly InsightsViewModel _vm;
    private readonly MediaPreviewService _mediaPreview;
    private readonly Border[] _hourlyBars = new Border[24];

    private int _syncQueued;
    private int _pendingSyncFlags;
    private SyncFlags _deferredSyncFlags = SyncFlags.None;

    private string _loadedPhone = string.Empty;
    private bool _isSyncingPeriod;
    private bool _hourlyChartBuilt;
    private int _selectedPeriodIndex = 1;
    private string _activeAuditTab = "dormant";
    private bool _isDormantCardsTabLoaded;
    private bool _isDormantCodesTabLoaded;
    private bool _isUnknownCardsTabLoaded;
    private bool _isEntryCodesTabLoaded;
    private bool _isDailyVolumeTabLoaded;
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

    public bool IsDormantCardsTabLoaded
    {
        get => _isDormantCardsTabLoaded;
        private set => SetField(ref _isDormantCardsTabLoaded, value);
    }

    public bool IsDormantCodesTabLoaded
    {
        get => _isDormantCodesTabLoaded;
        private set => SetField(ref _isDormantCodesTabLoaded, value);
    }

    public bool IsUnknownCardsTabLoaded
    {
        get => _isUnknownCardsTabLoaded;
        private set => SetField(ref _isUnknownCardsTabLoaded, value);
    }

    public bool IsEntryCodesTabLoaded
    {
        get => _isEntryCodesTabLoaded;
        private set => SetField(ref _isEntryCodesTabLoaded, value);
    }

    public bool IsDailyVolumeTabLoaded
    {
        get => _isDailyVolumeTabLoaded;
        private set => SetField(ref _isDailyVolumeTabLoaded, value);
    }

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
        ApplySync(SyncFlags.All);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.Dormant.CollectionChanged += OnDormantCollectionChanged;
        _vm.DormantCards.CollectionChanged += OnDormantCardsCollectionChanged;
        _vm.DormantCodes.CollectionChanged += OnDormantCodesCollectionChanged;
        _vm.UnknownCardItems.CollectionChanged += OnUnknownCardsCollectionChanged;
        _vm.EntryCodes.CollectionChanged += OnEntryCodesCollectionChanged;
        ApplySync(SyncFlags.All);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.Dormant.CollectionChanged -= OnDormantCollectionChanged;
        _vm.DormantCards.CollectionChanged -= OnDormantCardsCollectionChanged;
        _vm.DormantCodes.CollectionChanged -= OnDormantCodesCollectionChanged;
        _vm.UnknownCardItems.CollectionChanged -= OnUnknownCardsCollectionChanged;
        _vm.EntryCodes.CollectionChanged -= OnEntryCodesCollectionChanged;
        Interlocked.Exchange(ref _syncQueued, 0);
        Interlocked.Exchange(ref _pendingSyncFlags, 0);
    }

    private void OnDormantCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.Dormant);

    private void OnDormantCardsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.DormantCards);

    private void OnDormantCodesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.DormantCodes);

    private void OnUnknownCardsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.UnknownCards);

    private void OnEntryCodesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.EntryCodes);

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var flags = e.PropertyName switch
        {
            nameof(InsightsViewModel.IsLoading)
                or nameof(InsightsViewModel.IsBusy)
                or nameof(InsightsViewModel.ErrorMessage)
                or nameof(InsightsViewModel.BannerMessage) => SyncFlags.Status,
            nameof(InsightsViewModel.Days) => SyncFlags.Days,
            nameof(InsightsViewModel.Audit) => SyncFlags.AuditSummary | SyncFlags.DailyVolume,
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
            UiDispatcherHelper.EnqueueOnUi(DispatcherQueue, DrainPendingSync, "InsightsControl.DrainPendingSync");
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
            _deferredSyncFlags |= flags;
            return;
        }

        if ((flags & SyncFlags.Status) != 0)
        {
            IsBusy = _vm.IsLoading || _vm.IsBusy;
            ErrorText = _vm.ErrorMessage ?? string.Empty;
            BannerText = _vm.BannerMessage ?? string.Empty;
        }

        if ((flags & SyncFlags.Days) != 0)
        {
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
        }

        if ((flags & SyncFlags.AuditSummary) != 0)
        {
            var traffic = _vm.Audit?.Traffic;
            TotalEventsText = (traffic?.TotalEvents ?? 0).ToString("N0", CultureInfo.CurrentCulture);
            AdmitsText = (traffic?.Admits ?? 0).ToString("N0", CultureInfo.CurrentCulture);
            DeniesText = (traffic?.Denies ?? 0).ToString("N0", CultureInfo.CurrentCulture);
            OpenCyclesText = (traffic?.OpenCycles ?? 0).ToString("N0", CultureInfo.CurrentCulture);
            UpdateHourlyChart(traffic?.ByHour);
        }

        if ((flags & SyncFlags.Dormant) != 0)
        {
            UiDispatcherHelper.SyncCollection(DormantItems, _vm.Snapshot(_vm.Dormant));
        }

        if ((flags & SyncFlags.DormantCards) != 0)
        {
            if (IsDormantCardsTabLoaded)
            {
                UiDispatcherHelper.SyncCollection(DormantCardItems, _vm.Snapshot(_vm.DormantCards));
            }
            else
            {
                _deferredSyncFlags |= SyncFlags.DormantCards;
            }
        }

        if ((flags & SyncFlags.DormantCodes) != 0)
        {
            if (IsDormantCodesTabLoaded)
            {
                UiDispatcherHelper.SyncCollection(DormantCodeItems, _vm.Snapshot(_vm.DormantCodes));
            }
            else
            {
                _deferredSyncFlags |= SyncFlags.DormantCodes;
            }
        }

        if ((flags & SyncFlags.UnknownCards) != 0)
        {
            if (IsUnknownCardsTabLoaded)
            {
                UiDispatcherHelper.SyncCollection(UnknownCardItems, _vm.Snapshot(_vm.UnknownCardItems));
            }
            else
            {
                _deferredSyncFlags |= SyncFlags.UnknownCards;
            }
        }

        if ((flags & SyncFlags.EntryCodes) != 0)
        {
            if (IsEntryCodesTabLoaded)
            {
                UiDispatcherHelper.SyncCollection(EntryCodeItems, _vm.Snapshot(_vm.EntryCodes));
            }
            else
            {
                _deferredSyncFlags |= SyncFlags.EntryCodes;
            }
        }

        if ((flags & SyncFlags.DailyVolume) != 0)
        {
            if (IsDailyVolumeTabLoaded)
            {
                UiDispatcherHelper.SyncCollection(DailyVolumeItems, _vm.Audit?.Traffic?.ByDay ?? []);
            }
            else
            {
                _deferredSyncFlags |= SyncFlags.DailyVolume;
            }
        }
    }

    private void EnsureHourlyChartBuilt()
    {
        if (_hourlyChartBuilt)
        {
            return;
        }

        _hourlyChartBuilt = true;
        HourlyChartGrid.Children.Clear();
        HourlyChartGrid.ColumnDefinitions.Clear();
        HourlyAxisGrid.Children.Clear();
        HourlyAxisGrid.ColumnDefinitions.Clear();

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

            var bar = new Border
            {
                Height = 3.0,
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(3, 3, 0, 0),
            };
            Grid.SetColumn(bar, h);
            HourlyChartGrid.Children.Add(bar);
            _hourlyBars[h] = bar;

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

    private void UpdateHourlyChart(IReadOnlyList<int>? byHour)
    {
        EnsureHourlyChartBuilt();

        var counts = new int[24];
        var max = 1;
        if (byHour is not null)
        {
            var len = Math.Min(24, byHour.Count);
            for (var h = 0; h < len; h++)
            {
                var v = Math.Max(0, byHour[h]);
                counts[h] = v;
                if (v > max)
                {
                    max = v;
                }
            }
        }

        var activeBrush = Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var accentObj)
            && accentObj is Brush accent
            ? accent
            : null;
        var emptyBrush = Application.Current.Resources.TryGetValue("ControlFillColorSecondaryBrush", out var emptyObj)
            && emptyObj is Brush empty
            ? empty
            : null;

        for (var h = 0; h < 24; h++)
        {
            var count = counts[h];
            var bar = _hourlyBars[h];
            bar.Height = count > 0 ? Math.Max(6.0, Math.Round((double)count / max * 92.0)) : 3.0;
            bar.Background = count > 0 ? activeBrush : emptyBrush;
            var hourLabel = FormatHourFull(h);
            var tip = count == 1 ? $"{hourLabel} — 1 event" : $"{hourLabel} — {count:N0} events";
            ToolTipService.SetToolTip(bar, tip);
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
            ApplySync(SyncFlags.All);
        }, msg => ErrorText = msg, "InsightsControl.OnPeriodSelectionChanged");
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.RefreshAsync();
            ApplySync(SyncFlags.All);
        }, msg => ErrorText = msg, "InsightsControl.OnRefreshClick");
    }

    private void OnAuditTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is not SelectorBarItem { Tag: string tag })
        {
            return;
        }

        var newlyLoaded = false;
        var tabFlag = SyncFlags.None;

        switch (tag)
        {
            case "dormantCards":
                if (!IsDormantCardsTabLoaded)
                {
                    IsDormantCardsTabLoaded = true;
                    newlyLoaded = true;
                }

                tabFlag = SyncFlags.DormantCards;
                break;
            case "dormantCodes":
                if (!IsDormantCodesTabLoaded)
                {
                    IsDormantCodesTabLoaded = true;
                    newlyLoaded = true;
                }

                tabFlag = SyncFlags.DormantCodes;
                break;
            case "unknown":
                if (!IsUnknownCardsTabLoaded)
                {
                    IsUnknownCardsTabLoaded = true;
                    newlyLoaded = true;
                }

                tabFlag = SyncFlags.UnknownCards;
                break;
            case "codes":
                if (!IsEntryCodesTabLoaded)
                {
                    IsEntryCodesTabLoaded = true;
                    newlyLoaded = true;
                }

                tabFlag = SyncFlags.EntryCodes;
                break;
            case "daily":
                if (!IsDailyVolumeTabLoaded)
                {
                    IsDailyVolumeTabLoaded = true;
                    newlyLoaded = true;
                }

                tabFlag = SyncFlags.DailyVolume;
                break;
        }

        _activeAuditTab = tag;
        OnPropertyChanged(nameof(IsDormantTab));
        OnPropertyChanged(nameof(IsDormantCardsTab));
        OnPropertyChanged(nameof(IsDormantCodesTab));
        OnPropertyChanged(nameof(IsUnknownCardsTab));
        OnPropertyChanged(nameof(IsEntryCodesTab));
        OnPropertyChanged(nameof(IsDailyVolumeTab));

        if (newlyLoaded)
        {
            Bindings.Update();
            _deferredSyncFlags &= ~tabFlag;
            ApplySync(tabFlag);
        }
        else if (tabFlag != SyncFlags.None && (_deferredSyncFlags & tabFlag) != 0)
        {
            _deferredSyncFlags &= ~tabFlag;
            ApplySync(tabFlag);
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
