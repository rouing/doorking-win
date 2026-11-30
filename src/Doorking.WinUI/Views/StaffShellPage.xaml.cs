using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace Doorking.WinUI.Views;

public sealed partial class StaffShellPage : Page, INotifyPropertyChanged
{
    private readonly AppShellViewModel _shellVm;
    private readonly StaffGateViewModel _vm;
    private readonly DoorkingApiClient _api;
    private readonly MediaPreviewService _mediaPreview;

    private string _activePane = "directory";
    private string _directorySearchText = string.Empty;
    private string _transactionSearchText = string.Empty;
    private bool _showEmptySlots;
    private bool _isBusy;
    private bool _isLoadingOlderTransactions;
    private bool _isRelaysBusy;
    private bool _isSendPreviewBusy;
    private bool _hasWorkingCopyEdits;
    private bool _hasOlderTransactions;
    private bool _hasSendPreview;
    private bool _hasConfiguredCameras;
    private string _gateSubtitle = string.Empty;
    private string _relaysStatusText = "Query the controller to view live relay state.";
    private string _sendPreviewSummary = string.Empty;
    private string _jobStateBadge = "idle";
    private string _jobErrorText = string.Empty;
    private string _errorText = string.Empty;
    private string _bannerText = string.Empty;

    public StaffShellPage()
    {
        var services = App.CurrentApp.Services;
        _shellVm = services.GetRequiredService<AppShellViewModel>();
        _vm = services.GetRequiredService<StaffGateViewModel>();
        _api = services.GetRequiredService<DoorkingApiClient>();
        _mediaPreview = services.GetRequiredService<MediaPreviewService>();

        InitializeComponent();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<ResidentRowDto> ResidentItems { get; } = [];
    public ObservableCollection<ConflictViewDto> ConflictItems { get; } = [];
    public ObservableCollection<TransactionRowDto> TransactionItems { get; } = [];
    public ObservableCollection<RelayDto> RelayItems { get; } = [];
    public ObservableCollection<RelayTimerDto> RelayTimerItems { get; } = [];
    public ObservableCollection<SendChangeDto> SendChangeItems { get; } = [];
    public ObservableCollection<string> JobLogLines { get; } = [];

    public bool IsDirectoryPane => string.Equals(_activePane, "directory", StringComparison.Ordinal);
    public bool IsTransactionsPane => string.Equals(_activePane, "transactions", StringComparison.Ordinal);
    public bool IsGateControlPane => string.Equals(_activePane, "gatecontrol", StringComparison.Ordinal);
    public bool IsInsightsPane => string.Equals(_activePane, "insights", StringComparison.Ordinal);
    public bool IsHistoryPane => string.Equals(_activePane, "history", StringComparison.Ordinal);
    public bool IsSchedulesPane => string.Equals(_activePane, "schedules", StringComparison.Ordinal);
    public bool IsBoardSettingsPane => string.Equals(_activePane, "boardsettings", StringComparison.Ordinal);
    public bool IsSystemSettingsPane => string.Equals(_activePane, "systemsettings", StringComparison.Ordinal);
    public bool IsSettingsPane => string.Equals(_activePane, "settings", StringComparison.Ordinal);

    public bool CanSwitchPortalMode => _shellVm.CanSwitchPortalMode;

    public string ActiveSectionTitle => _activePane switch
    {
        "transactions" => "Transactions",
        "gatecontrol" => "Gate Control",
        "insights" => "Insights & Analytics",
        "history" => "History & Archives",
        "schedules" => "Schedules",
        "boardsettings" => "Board Settings",
        "systemsettings" => "System Settings",
        "settings" => "Account & Settings",
        _ => "Resident Directory",
    };

    public string DirectorySearchText
    {
        get => _directorySearchText;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _directorySearchText, safe))
            {
                _vm.SearchQuery = safe;
                UiDispatcherHelper.SyncCollection(ResidentItems, _vm.FilteredResidents);
            }
        }
    }

    public string TransactionSearchText
    {
        get => _transactionSearchText;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _transactionSearchText, safe))
            {
                SyncFilteredTransactions();
            }
        }
    }

    public bool ShowEmptySlots
    {
        get => _showEmptySlots;
        set
        {
            if (SetField(ref _showEmptySlots, value))
            {
                _vm.ShowEmptySlots = value;
                UiDispatcherHelper.SyncCollection(ResidentItems, _vm.FilteredResidents);
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetField(ref _isBusy, value);
    }

    public bool IsLoadingOlderTransactions
    {
        get => _isLoadingOlderTransactions;
        private set => SetField(ref _isLoadingOlderTransactions, value);
    }

    public bool IsRelaysBusy
    {
        get => _isRelaysBusy;
        private set => SetField(ref _isRelaysBusy, value);
    }

    public bool IsSendPreviewBusy
    {
        get => _isSendPreviewBusy;
        private set => SetField(ref _isSendPreviewBusy, value);
    }

    public bool HasWorkingCopyEdits
    {
        get => _hasWorkingCopyEdits;
        private set => SetField(ref _hasWorkingCopyEdits, value);
    }

    public bool HasOlderTransactions
    {
        get => _hasOlderTransactions;
        private set => SetField(ref _hasOlderTransactions, value);
    }

    public bool HasSendPreview
    {
        get => _hasSendPreview;
        private set => SetField(ref _hasSendPreview, value);
    }

    public bool HasConfiguredCameras
    {
        get => _hasConfiguredCameras;
        private set => SetField(ref _hasConfiguredCameras, value);
    }

    public string GateSubtitle
    {
        get => _gateSubtitle;
        private set => SetField(ref _gateSubtitle, value ?? string.Empty);
    }

    public string RelaysStatusText
    {
        get => _relaysStatusText;
        private set => SetField(ref _relaysStatusText, value ?? string.Empty);
    }

    public string SendPreviewSummary
    {
        get => _sendPreviewSummary;
        private set => SetField(ref _sendPreviewSummary, value ?? string.Empty);
    }

    public string JobStateBadge
    {
        get => _jobStateBadge;
        private set => SetField(ref _jobStateBadge, value ?? string.Empty);
    }

    public string JobErrorText
    {
        get => _jobErrorText;
        private set => SetField(ref _jobErrorText, value ?? string.Empty);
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

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        _vm.PropertyChanged += OnVmPropertyChanged;
        _shellVm.PropertyChanged += OnShellVmPropertyChanged;

        var gate = _shellVm.ActiveGate;
        if (gate is not null)
        {
            GateSubtitle = $"{XamlHelpers.FormatGateDisplayName(gate.SiteName, gate.PhoneNumber)} · {gate.PhoneNumber} ({gate.Role})";
            await _vm.LoadAsync(gate.PhoneNumber);
            _vm.StartLiveUpdates();
        }

        SyncFromVm();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _vm.StopLiveUpdates();
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _shellVm.PropertyChanged -= OnShellVmPropertyChanged;
        _vm.Dispose();
        base.OnNavigatedFrom(e);
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        UiDispatcherHelper.RunOnUi(DispatcherQueue, SyncFromVm);

    private void OnShellVmPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () => OnPropertyChanged(nameof(CanSwitchPortalMode)));

    private void SyncFromVm()
    {
        IsBusy = _vm.IsLoading || _vm.IsRefreshing || _vm.IsEditBusy;
        IsLoadingOlderTransactions = _vm.IsLoadingOlderTransactions;
        IsRelaysBusy = _vm.IsRelaysBusy;
        IsSendPreviewBusy = _vm.IsSendPreviewBusy;
        HasWorkingCopyEdits = _vm.HasWorkingCopyEdits;
        HasOlderTransactions = _vm.TxNextBefore.HasValue;
        HasConfiguredCameras = _vm.ConfiguredCameras.Count > 0;
        ErrorText = _vm.ErrorMessage ?? string.Empty;
        BannerText = _vm.BannerMessage ?? string.Empty;

        if (_showEmptySlots != _vm.ShowEmptySlots)
        {
            _showEmptySlots = _vm.ShowEmptySlots;
            OnPropertyChanged(nameof(ShowEmptySlots));
        }

        UiDispatcherHelper.SyncCollection(ResidentItems, _vm.FilteredResidents);
        UiDispatcherHelper.SyncCollection(ConflictItems, _vm.Conflicts);
        SyncFilteredTransactions();
        UiDispatcherHelper.SyncCollection(RelayItems, _vm.Relays);
        UiDispatcherHelper.SyncCollection(RelayTimerItems, _vm.RelayTimers);

        RelaysStatusText = string.IsNullOrWhiteSpace(_vm.RelaysCheckedAt)
            ? "Query the controller to view live relay state."
            : $"Last checked: {TimestampFormatter.FormatLocalDateTime(_vm.RelaysCheckedAt)}";

        var preview = _vm.SendPreview;
        HasSendPreview = preview is not null;
        if (preview is not null)
        {
            SendPreviewSummary = string.Format(
                CultureInfo.CurrentCulture,
                "{0} pending change(s) ready to send",
                preview.Changes.Count);
            UiDispatcherHelper.SyncCollection(SendChangeItems, preview.Changes);
        }
        else
        {
            SendChangeItems.Clear();
        }

        var job = _vm.CurrentJob;
        JobStateBadge = job is null
            ? "idle"
            : string.IsNullOrWhiteSpace(job.What)
                ? job.State
                : $"{job.State} · {job.What}";
        JobErrorText = job?.Error ?? string.Empty;
        UiDispatcherHelper.SyncCollection(JobLogLines, job?.Log ?? []);

        OnPropertyChanged(nameof(CanSwitchPortalMode));
        UpdateTrayQuickBuzzItems();
    }

    private void SyncFilteredTransactions()
    {
        var query = TransactionSearchText.Trim();
        var filtered = query.Length == 0
            ? _vm.VisibleTransactions.ToList()
            : _vm.VisibleTransactions
                .Where(row =>
                    row.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.EventType.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.DirectoryCode.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.Access.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.Relay.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.Date.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.Time.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();

        UiDispatcherHelper.SyncCollection(TransactionItems, filtered);
    }

    private void UpdateTrayQuickBuzzItems()
    {
        var entries = RelayItems
            .Select(relay => new TrayQuickBuzzEntry(
                XamlHelpers.FormatRelayLabel(relay.Relay, relay.Name),
                () => PulseRelayInternalAsync(relay.Relay)))
            .ToList();

        App.CurrentApp.MainWindow?.UpdateTrayQuickBuzz(entries);
    }

    private async void OnNavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem { Tag: string tag })
        {
            return;
        }

        if (string.Equals(tag, "residentportal", StringComparison.Ordinal))
        {
            _shellVm.SwitchToPortalMode();
            return;
        }

        if (string.Equals(tag, "switchgate", StringComparison.Ordinal))
        {
            await _shellVm.CloseGateAsync();
            return;
        }

        if (string.Equals(tag, "signout", StringComparison.Ordinal))
        {
            await _shellVm.SignOutAsync();
            return;
        }

        _activePane = tag;
        OnPropertyChanged(nameof(IsDirectoryPane));
        OnPropertyChanged(nameof(IsTransactionsPane));
        OnPropertyChanged(nameof(IsGateControlPane));
        OnPropertyChanged(nameof(IsInsightsPane));
        OnPropertyChanged(nameof(IsHistoryPane));
        OnPropertyChanged(nameof(IsSchedulesPane));
        OnPropertyChanged(nameof(IsBoardSettingsPane));
        OnPropertyChanged(nameof(IsSystemSettingsPane));
        OnPropertyChanged(nameof(IsSettingsPane));
        OnPropertyChanged(nameof(ActiveSectionTitle));

        var phone = _vm.GatePhone;
        if (string.IsNullOrWhiteSpace(phone))
        {
            phone = _shellVm.ActiveGate?.PhoneNumber ?? string.Empty;
        }

        if (IsGateControlPane && RelayItems.Count == 0 && !_vm.IsRelaysBusy)
        {
            await _vm.RefreshRelaysAsync();
            SyncFromVm();
        }
        else if (IsInsightsPane)
        {
            await InsightsPaneControl.EnsureLoadedAsync(phone);
        }
        else if (IsHistoryPane)
        {
            await HistoryPaneControl.EnsureLoadedAsync(phone);
        }
        else if (IsSchedulesPane)
        {
            await SchedulesPaneControl.EnsureLoadedAsync(phone);
        }
        else if (IsBoardSettingsPane)
        {
            await BoardSettingsPaneControl.EnsureLoadedAsync(phone);
        }
        else if (IsSystemSettingsPane)
        {
            await SystemSettingsPaneControl.EnsureLoadedAsync(phone);
        }
    }

    private async void OnGateDataDeleted(object? sender, EventArgs e)
    {
        await _shellVm.CloseGateAsync();
    }

    private async void OnConflictKeepGateClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ConflictViewDto conflict })
        {
            await _vm.DecideConflictAsync(conflict, "gate");
            SyncFromVm();
        }
    }

    private async void OnConflictKeepMineClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ConflictViewDto conflict })
        {
            await _vm.DecideConflictAsync(conflict, "mine");
            SyncFromVm();
        }
    }

    private async void OnImportCsvClick(object sender, RoutedEventArgs e)
    {
        var window = App.CurrentApp.MainWindow;
        if (window is null)
        {
            return;
        }

        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            ViewMode = PickerViewMode.List,
        };
        picker.FileTypeFilter.Add(".csv");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));

        var file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return;
        }

        string csvText;
        try
        {
            csvText = await FileIO.ReadTextAsync(file);
        }
        catch (Exception ex)
        {
            ErrorText = $"Could not read {file.Name}: {ex.Message}";
            return;
        }

        var modeCombo = new ComboBox
        {
            Header = "Import Mode",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            SelectedIndex = 0,
        };
        modeCombo.Items.Add(new ComboBoxItem { Content = "Merge (add new & update matching directory codes)", Tag = "merge" });
        modeCombo.Items.Add(new ComboBoxItem { Content = "Replace (overwrite working copy with CSV rows)", Tag = "replace" });
        AutomationProperties.SetAutomationId(modeCombo, "ImportCsvModeComboBox");

        var content = new StackPanel { Spacing = 12, MinWidth = 420 };
        content.Children.Add(new TextBlock
        {
            Text = $"Selected file: {file.Name}",
            TextWrapping = TextWrapping.Wrap,
        });
        content.Children.Add(modeCombo);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Import Residents CSV",
            Content = content,
            PrimaryButtonText = "Import",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        AutomationProperties.SetAutomationId(dialog, "ImportCsvModeDialog");

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        var mode = (modeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "merge";
        await _vm.ImportResidentsCsvAsync(csvText, mode);
        SyncFromVm();
    }

    private async void OnLiveCameraClick(object sender, RoutedEventArgs e)
    {
        var channels = _vm.ConfiguredCameras.ToList();
        if (channels.Count == 0 || string.IsNullOrWhiteSpace(_vm.GatePhone))
        {
            return;
        }

        var channelCombo = new ComboBox
        {
            Header = "Camera Channel",
            MinWidth = 240,
            SelectedIndex = 0,
        };
        foreach (var ch in channels)
        {
            var label = string.IsNullOrWhiteSpace(ch.Name)
                ? $"Channel {ch.Channel}"
                : $"Ch {ch.Channel} · {ch.Name}";
            channelCombo.Items.Add(new ComboBoxItem { Content = label, Tag = ch.Channel });
        }

        AutomationProperties.SetAutomationId(channelCombo, "LiveCameraChannelComboBox");

        var statusText = new TextBlock
        {
            Text = "Loading live snapshot...",
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 6),
        };
        if (Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var captionStyleObj)
            && captionStyleObj is Style captionStyle)
        {
            statusText.Style = captionStyle;
        }

        var headerRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
        };
        headerRow.Children.Add(channelCombo);
        headerRow.Children.Add(statusText);

        var image = new Image
        {
            Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
            MinHeight = 360,
            MaxHeight = 480,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(image, "LiveCameraImage");

        var imageBorder = new Border
        {
            MinWidth = 640,
            MinHeight = 360,
            Child = image,
        };
        if (Application.Current.Resources.TryGetValue("DoorkingCardBorderStyle", out var cardStyleObj)
            && cardStyleObj is Style cardStyle)
        {
            imageBorder.Style = cardStyle;
        }

        var container = new StackPanel { Spacing = 12 };
        container.Children.Add(headerRow);
        container.Children.Add(imageBorder);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Live Camera",
            Content = container,
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
        };
        AutomationProperties.SetAutomationId(dialog, "LiveCameraDialog");

        using var cts = new CancellationTokenSource();
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(1500);
        timer.IsRepeating = true;

        var isFetching = false;
        var gatePhone = _vm.GatePhone;

        int GetSelectedChannel() =>
            (channelCombo.SelectedItem as ComboBoxItem)?.Tag is int ch ? ch : channels[0].Channel;

        async Task FetchSnapshotAsync()
        {
            if (isFetching || cts.IsCancellationRequested)
            {
                return;
            }

            isFetching = true;
            try
            {
                var ch = GetSelectedChannel();
                var relativePath = $"api/gates/{Uri.EscapeDataString(gatePhone)}/cameras/{ch}/snapshot";
                var bytes = await _api.DownloadBytesAsync(relativePath, cts.Token);
                if (cts.IsCancellationRequested || bytes.Length == 0)
                {
                    return;
                }

                using var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(bytes.AsBuffer());
                stream.Seek(0);

                var bitmap = new BitmapImage();
                await bitmap.SetSourceAsync(stream);
                image.Source = bitmap;
                statusText.Text = $"Updated {DateTime.Now.ToString("T", CultureInfo.CurrentCulture)}";
            }
            catch (OperationCanceledException)
            {
                // Dialog closing.
            }
            catch (Exception ex)
            {
                if (!cts.IsCancellationRequested)
                {
                    statusText.Text = $"Snapshot error: {ex.Message}";
                }
            }
            finally
            {
                isFetching = false;
            }
        }

        timer.Tick += async (_, _) => await FetchSnapshotAsync();
        channelCombo.SelectionChanged += async (_, _) => await FetchSnapshotAsync();
        dialog.Opened += async (_, _) =>
        {
            await FetchSnapshotAsync();
            if (!cts.IsCancellationRequested)
            {
                timer.Start();
            }
        };
        dialog.Closed += (_, _) =>
        {
            timer.Stop();
            try
            {
                cts.Cancel();
            }
            catch
            {
                // Ignore cancellation exceptions on close.
            }
        };

        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            timer.Stop();
            try
            {
                cts.Cancel();
            }
            catch
            {
                // Ignore cancellation exceptions during cleanup.
            }
        }
    }

    private void OnShowEmptySlotsClick(object sender, RoutedEventArgs e)
    {
        ShowEmptySlots = ShowEmptySlotsCheckBox.IsChecked == true;
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await _vm.RefreshAsync();
        SyncFromVm();
    }

    private async void OnAddResidentClick(object sender, RoutedEventArgs e)
    {
        await ShowResidentEditorDialogAsync(existing: null);
    }

    private async void OnEditResidentClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ResidentRowDto row })
        {
            await ShowResidentEditorDialogAsync(existing: row);
        }
    }

    private async Task ShowResidentEditorDialogAsync(ResidentRowDto? existing)
    {
        var isEdit = existing is not null;

        var dirCodeBox = new TextBox
        {
            Header = "Directory Code",
            Text = existing?.DirectoryCode ?? string.Empty,
            PlaceholderText = $"e.g. {new string('0', Math.Max(1, _vm.DirDigits))}",
            IsReadOnly = isEdit,
        };
        AutomationProperties.SetAutomationId(dirCodeBox, "ResidentDialogDirCodeBox");

        var nameBox = new TextBox
        {
            Header = "Name",
            Text = existing?.Name ?? string.Empty,
            PlaceholderText = "Resident or vendor name",
        };
        AutomationProperties.SetAutomationId(nameBox, "ResidentDialogNameBox");

        var typeCombo = new ComboBox
        {
            Header = "Type",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { "Resident", "Vendor" },
            SelectedIndex = string.Equals(existing?.Type, "Vendor", StringComparison.OrdinalIgnoreCase) ? 1 : 0,
        };
        AutomationProperties.SetAutomationId(typeCombo, "ResidentDialogTypeCombo");

        var areaCodeBox = new TextBox
        {
            Header = "Area Code",
            Text = existing?.AreaCode ?? string.Empty,
            PlaceholderText = "3 digits",
        };
        AutomationProperties.SetAutomationId(areaCodeBox, "ResidentDialogAreaCodeBox");

        var phoneBox = new TextBox
        {
            Header = "Phone",
            Text = existing?.Phone ?? string.Empty,
            PlaceholderText = "7 digits",
        };
        AutomationProperties.SetAutomationId(phoneBox, "ResidentDialogPhoneBox");

        var entryCodeBox = new TextBox
        {
            Header = "Entry Code (4 digits)",
            Text = existing?.EntryCode ?? string.Empty,
            PlaceholderText = "Optional 4-digit code",
        };
        AutomationProperties.SetAutomationId(entryCodeBox, "ResidentDialogEntryCodeBox");

        var generateCodeButton = new Button
        {
            Content = "Generate Safe Code",
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        AutomationProperties.SetAutomationId(generateCodeButton, "ResidentDialogGenerateCodeButton");
        generateCodeButton.Click += (_, _) =>
        {
            entryCodeBox.Text = _vm.GenerateSafeEntryCode();
        };

        var entryRow = new Grid { ColumnSpacing = 8 };
        entryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        entryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(entryCodeBox, 0);
        Grid.SetColumn(generateCodeButton, 1);
        entryRow.Children.Add(entryCodeBox);
        entryRow.Children.Add(generateCodeButton);

        var cardsBox = new TextBox
        {
            Header = "Cards / Remotes (comma-separated)",
            Text = existing is { Cards.Count: > 0 } ? string.Join(", ", existing.Cards) : string.Empty,
            PlaceholderText = "e.g. 12345, 67890",
        };
        AutomationProperties.SetAutomationId(cardsBox, "ResidentDialogCardsBox");

        var emailBox = new TextBox
        {
            Header = "Email",
            Text = existing?.Email ?? string.Empty,
            PlaceholderText = "Optional email",
        };
        AutomationProperties.SetAutomationId(emailBox, "ResidentDialogEmailBox");

        var noteBox = new TextBox
        {
            Header = "Note",
            Text = existing?.Note ?? string.Empty,
            PlaceholderText = "Optional note",
        };
        AutomationProperties.SetAutomationId(noteBox, "ResidentDialogNoteBox");

        var hiddenCheckBox = new CheckBox
        {
            Content = "Hide from directory display",
            IsChecked = existing?.Hidden == true,
        };
        AutomationProperties.SetAutomationId(hiddenCheckBox, "ResidentDialogHiddenCheckBox");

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

        var formStack = new StackPanel { Spacing = 12, MinWidth = 440 };
        formStack.Children.Add(dirCodeBox);
        formStack.Children.Add(nameBox);
        formStack.Children.Add(typeCombo);
        formStack.Children.Add(areaCodeBox);
        formStack.Children.Add(phoneBox);
        formStack.Children.Add(entryRow);
        formStack.Children.Add(cardsBox);
        formStack.Children.Add(emailBox);
        formStack.Children.Add(noteBox);
        formStack.Children.Add(hiddenCheckBox);
        formStack.Children.Add(validationText);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = isEdit ? $"Edit Resident #{existing!.DirectoryCode}" : "Add Resident",
            Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = 520,
                Content = formStack,
            },
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        AutomationProperties.SetAutomationId(dialog, "ResidentEditorDialog");

        ResidentEditRequest? builtRequest = null;

        dialog.PrimaryButtonClick += (_, args) =>
        {
            var dirCode = dirCodeBox.Text.Trim();
            var name = nameBox.Text.Trim();
            var entryCode = entryCodeBox.Text.Trim();

            if (!isEdit && string.IsNullOrWhiteSpace(dirCode))
            {
                validationText.Text = "Directory code is required.";
                validationText.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                validationText.Text = "Name is required.";
                validationText.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }

            if (!string.IsNullOrWhiteSpace(entryCode) && EntryCodeHelper.IsWeakEntryCode(entryCode))
            {
                validationText.Text = "Entry code is too weak or invalid. Enter a 4-digit code or click Generate Safe Code.";
                validationText.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }

            var selectedType = typeCombo.SelectedItem as string ?? "Resident";
            var cards = cardsBox.Text
                .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

            builtRequest = new ResidentEditRequest
            {
                DirectoryCode = dirCode,
                Name = name,
                Type = selectedType,
                Vendor = string.Equals(selectedType, "Vendor", StringComparison.OrdinalIgnoreCase),
                Hidden = hiddenCheckBox.IsChecked == true,
                AreaCode = areaCodeBox.Text.Trim(),
                Phone = phoneBox.Text.Trim(),
                EntryCode = entryCode,
                Cards = cards,
                Email = string.IsNullOrWhiteSpace(emailBox.Text) ? null : emailBox.Text.Trim(),
                Note = string.IsNullOrWhiteSpace(noteBox.Text) ? null : noteBox.Text.Trim(),
            };
        };

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary || builtRequest is null)
        {
            return;
        }

        if (isEdit)
        {
            await _vm.UpdateResidentAsync(existing!.DirectoryCode, builtRequest);
        }
        else
        {
            await _vm.AddResidentAsync(builtRequest);
        }

        SyncFromVm();
    }

    private async void OnDeleteResidentClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ResidentRowDto row })
        {
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Delete Resident",
            Content = new TextBlock
            {
                Text = $"Remove \"{row.Name}\" (#{row.DirectoryCode}) from the working copy?",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        AutomationProperties.SetAutomationId(dialog, "DeleteResidentConfirmDialog");

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        await _vm.DeleteResidentAsync(row.DirectoryCode);
        SyncFromVm();
    }

    private async void OnResidentPdfClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ResidentRowDto row })
        {
            return;
        }

        var bytes = await _vm.DownloadResidentInstructionsPdfAsync(
            new InstructionsPdfRequest(directoryCode: row.DirectoryCode));
        if (bytes is null || bytes.Length == 0)
        {
            SyncFromVm();
            return;
        }

        await SaveFileBytesAsync(
            $"instructions-{row.DirectoryCode}",
            "PDF Document",
            ".pdf",
            bytes);
    }

    private async void OnExportCsvClick(object sender, RoutedEventArgs e)
    {
        var csv = _vm.ExportResidentsCsv();
        var bytes = Encoding.UTF8.GetBytes(csv);
        await SaveFileBytesAsync(
            $"doorking-directory-{_vm.GatePhone}",
            "CSV File",
            ".csv",
            bytes);
    }

    private async Task SaveFileBytesAsync(string suggestedFileName, string typeDescription, string extension, byte[] bytes)
    {
        var window = App.CurrentApp.MainWindow;
        if (window is null)
        {
            return;
        }

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = suggestedFileName,
        };
        picker.FileTypeChoices.Add(typeDescription, [extension]);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));

        var file = await picker.PickSaveFileAsync();
        if (file is not null)
        {
            await FileIO.WriteBytesAsync(file, bytes);
            BannerText = $"Saved {file.Name}.";
        }
    }

    private async void OnLoadOlderTransactionsClick(object sender, RoutedEventArgs e)
    {
        await _vm.LoadOlderTransactionsAsync();
        SyncFromVm();
    }

    private async void OnViewTransactionMediaClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TransactionRowDto row })
        {
            await _mediaPreview.ShowTransactionMediaAsync(XamlRoot, _vm.GatePhone, row, isPortal: false);
        }
    }

    private async void OnRefreshRelaysClick(object sender, RoutedEventArgs e)
    {
        await _vm.RefreshRelaysAsync();
        SyncFromVm();
    }

    private async void OnPulseRelayClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RelayDto relay })
        {
            await PulseRelayInternalAsync(relay.Relay);
            SyncFromVm();
        }
    }

    private async Task PulseRelayInternalAsync(int relay)
    {
        await _vm.SetRelayAsync(relay, active: true, holdMinutes: null);
        await Task.Delay(TimeSpan.FromSeconds(2));
        await _vm.SetRelayAsync(relay, active: false, holdMinutes: null);
    }

    private async void OnHold15RelayClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RelayDto relay })
        {
            await _vm.SetRelayAsync(relay.Relay, active: true, holdMinutes: 15);
            SyncFromVm();
        }
    }

    private async void OnHoldOpenRelayClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RelayDto relay })
        {
            await _vm.SetRelayAsync(relay.Relay, active: true, holdMinutes: null);
            SyncFromVm();
        }
    }

    private async void OnReleaseRelayClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RelayDto relay })
        {
            await _vm.SetRelayAsync(relay.Relay, active: false, holdMinutes: null);
            SyncFromVm();
        }
    }

    private async void OnCancelRelayTimerClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RelayTimerDto timer })
        {
            await _vm.CancelRelayTimerAsync(timer.Relay);
            SyncFromVm();
        }
    }

    private async void OnPullResidentsClick(object sender, RoutedEventArgs e)
    {
        await _vm.StartPullAsync("residents");
        SyncFromVm();
    }

    private async void OnPullTransactionsClick(object sender, RoutedEventArgs e)
    {
        await _vm.StartPullAsync("transactions");
        SyncFromVm();
    }

    private async void OnPullSnapshotsClick(object sender, RoutedEventArgs e)
    {
        await _vm.StartPullAsync("snapshots");
        SyncFromVm();
    }

    private async void OnPreviewSendClick(object sender, RoutedEventArgs e)
    {
        await _vm.LoadSendPreviewAsync();
        SyncFromVm();
    }

    private async void OnConfirmSendClick(object sender, RoutedEventArgs e)
    {
        var count = _vm.SendPreview?.Changes.Count ?? 0;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Send Changes to Gate",
            Content = new TextBlock
            {
                Text = string.Format(
                    CultureInfo.CurrentCulture,
                    "Write {0} pending change(s) to the DoorKing controller now?",
                    count),
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "Send to Gate",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        AutomationProperties.SetAutomationId(dialog, "ConfirmSendToGateDialog");

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        await _vm.ConfirmSendAsync();
        SyncFromVm();
    }

    private async void OnResetWorkingCopyClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Reset Working Copy",
            Content = new TextBlock
            {
                Text = "Discard all unsent working-copy changes and revert to the last gate pull?",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "Discard Changes",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        AutomationProperties.SetAutomationId(dialog, "ResetWorkingCopyDialog");

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        await _vm.ResetWorkingCopyAsync();
        SyncFromVm();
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
