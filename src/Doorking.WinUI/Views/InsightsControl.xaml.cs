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

public sealed partial class InsightsControl : UserControl, INotifyPropertyChanged
{
    private readonly InsightsViewModel _vm;
    private readonly DialogService _dialogService;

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
    private string _holdsText = "0";
    private string _pendingReportsCountText = "0";
    private string _pendingRequestsCountText = "0";

    public InsightsControl()
    {
        var services = App.CurrentApp.Services;
        _vm = services.GetRequiredService<InsightsViewModel>();
        _dialogService = services.GetRequiredService<DialogService>();
        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<SuspiciousReportDto> PendingReports { get; } = [];
    public ObservableCollection<ResidentRequestDto> PendingRequests { get; } = [];
    public ObservableCollection<DormantEntryDto> DormantItems { get; } = [];
    public ObservableCollection<DormantCardEntryDto> DormantCardItems { get; } = [];
    public ObservableCollection<DormantCodeEntryDto> DormantCodeItems { get; } = [];
    public ObservableCollection<UnknownCardActivityDto> UnknownCardItems { get; } = [];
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

    public string HoldsText
    {
        get => _holdsText;
        private set => SetField(ref _holdsText, value ?? string.Empty);
    }

    public string PendingReportsCountText
    {
        get => _pendingReportsCountText;
        private set => SetField(ref _pendingReportsCountText, value ?? string.Empty);
    }

    public string PendingRequestsCountText
    {
        get => _pendingRequestsCountText;
        private set => SetField(ref _pendingRequestsCountText, value ?? string.Empty);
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
                365 => 2,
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
        HoldsText = (traffic?.Holds ?? 0).ToString("N0", CultureInfo.CurrentCulture);

        var openReports = _vm.Snapshot(_vm.SuspiciousReports)
            .Where(r => XamlHelpers.IsPendingStatus(r.Status))
            .ToList();
        UiDispatcherHelper.SyncCollection(PendingReports, openReports);
        PendingReportsCountText = openReports.Count.ToString(CultureInfo.CurrentCulture);

        var openRequests = _vm.Snapshot(_vm.ResidentRequests)
            .Where(r => XamlHelpers.IsPendingStatus(r.Status))
            .ToList();
        UiDispatcherHelper.SyncCollection(PendingRequests, openRequests);
        PendingRequestsCountText = openRequests.Count.ToString(CultureInfo.CurrentCulture);

        UiDispatcherHelper.SyncCollection(DormantItems, _vm.Snapshot(_vm.Dormant));
        UiDispatcherHelper.SyncCollection(DormantCardItems, _vm.Snapshot(_vm.DormantCards));
        UiDispatcherHelper.SyncCollection(DormantCodeItems, _vm.Snapshot(_vm.DormantCodes));
        UiDispatcherHelper.SyncCollection(UnknownCardItems, _vm.Snapshot(_vm.UnknownCards));
        UiDispatcherHelper.SyncCollection(EntryCodeItems, _vm.Snapshot(_vm.EntryCodes));
        UiDispatcherHelper.SyncCollection(DailyVolumeItems, traffic?.ByDay ?? []);
    }

    private int GetSelectedDays() => SelectedPeriodIndex switch
    {
        0 => 30,
        2 => 365,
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

    private async void OnResolveReportClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: SuspiciousReportDto report })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var noteBox = new TextBox
            {
                Header = "Resolution Note (optional)",
                PlaceholderText = "Add a review note for the audit trail",
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 80,
            };
            AutomationProperties.SetAutomationId(noteBox, "ResolveReportNoteBox");

            var content = new StackPanel { Spacing = 12, MinWidth = 400 };
            content.Children.Add(new TextBlock
            {
                Text = report.TxSummary ?? string.Empty,
                TextWrapping = TextWrapping.Wrap,
            });
            content.Children.Add(noteBox);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Resolve Suspicious Report",
                        Content = content,
                        PrimaryButtonText = "Resolve",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "ResolveReportDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            await _vm.ResolveReportAsync(report.Id, noteBox.Text.Trim());
            SyncFromVm();
        }, msg => ErrorText = msg, "InsightsControl.OnResolveReportClick");
    }

    private async void OnReviewRequestClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ResidentRequestDto request })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var decisionCombo = new ComboBox
            {
                Header = "Decision",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                SelectedIndex = 0,
            };
            decisionCombo.Items.Add(new ComboBoxItem { Content = "Approve & Apply to Working Copy", Tag = "approve_apply" });
            decisionCombo.Items.Add(new ComboBoxItem { Content = "Approve (without auto-apply)", Tag = "approve" });
            decisionCombo.Items.Add(new ComboBoxItem { Content = "Deny Request", Tag = "deny" });
            AutomationProperties.SetAutomationId(decisionCombo, "ReviewRequestDecisionComboBox");

            var noteBox = new TextBox
            {
                Header = "Review Note (optional)",
                PlaceholderText = "Message or internal note for this decision",
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 80,
            };
            AutomationProperties.SetAutomationId(noteBox, "ReviewRequestNoteBox");

            var content = new StackPanel { Spacing = 12, MinWidth = 420 };
            content.Children.Add(new TextBlock
            {
                Text = $"{XamlHelpers.FormatResidentDisplay(request.ResidentName, request.DirectoryCode, request.Username)} · {request.Kind}",
                TextWrapping = TextWrapping.Wrap,
            });
            if (!string.IsNullOrWhiteSpace(request.Note))
            {
                content.Children.Add(new TextBlock
                {
                    Text = request.Note,
                    TextWrapping = TextWrapping.Wrap,
                });
            }

            content.Children.Add(decisionCombo);
            content.Children.Add(noteBox);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Review Resident Request",
                        Content = content,
                        PrimaryButtonText = "Submit Decision",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "ReviewRequestDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            var tag = (decisionCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "approve_apply";
            var decision = tag == "deny" ? "denied" : "approved";
            var apply = tag == "approve_apply";

            await _vm.ReviewRequestAsync(request.Id, decision, apply, noteBox.Text.Trim());
            SyncFromVm();
        }, msg => ErrorText = msg, "InsightsControl.OnReviewRequestClick");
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
