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
using Microsoft.UI.Xaml.Navigation;

namespace Doorking.WinUI.Views;

public sealed partial class GatePickerPage : Page, INotifyPropertyChanged
{
    private readonly AppShellViewModel _shellVm;
    private readonly GatePickerViewModel _vm;
    private readonly DialogService _dialogService;
    private readonly UiCoalescer _vmCoalescer = new();

    private bool _isLoading;
    private bool _isBusy;
    private bool _isShowingUserSettings;
    private string _errorText = string.Empty;
    private string _bannerText = string.Empty;

    public GatePickerPage()
    {
        var services = App.CurrentApp.Services;
        _shellVm = services.GetRequiredService<AppShellViewModel>();
        _vm = services.GetRequiredService<GatePickerViewModel>();
        _dialogService = services.GetRequiredService<DialogService>();

        InitializeComponent();
        Loaded += OnPageLoaded;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public RangeObservableCollection<GatePickerItem> GateItems { get; } = [];

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetField(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(IsEmptyState));
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetField(ref _isBusy, value);
    }

    public bool IsShowingUserSettings
    {
        get => _isShowingUserSettings;
        private set
        {
            if (SetField(ref _isShowingUserSettings, value))
            {
                OnPropertyChanged(nameof(HeaderTitle));
                OnPropertyChanged(nameof(HeaderSubtitle));
            }
        }
    }

    public bool IsResidentOnlyUser => _shellVm.Session?.IsResidentOnly == true;

    public bool HasHiddenStaffGates => _vm.HasHiddenStaffGates || _shellVm.Session?.HasHiddenStaffGates == true;

    public string HeaderTitle => IsShowingUserSettings ? "User Settings" : "Your Gates";

    public string HeaderSubtitle => IsShowingUserSettings
        ? "Manage your profile, notifications, passkeys, and preferences."
        : "Choose a DoorKing controller to open.";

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

    public bool IsEmptyState => !IsLoading && GateItems.Count == 0;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        await UiErrorGuard.RunAsync(async () =>
        {
            _vm.PropertyChanged += OnVmPropertyChanged;
            _shellVm.PropertyChanged += OnShellVmPropertyChanged;
            ActualThemeChanged += OnActualThemeChanged;
            _vm.SetTheme(ActualTheme == ElementTheme.Dark);

            await _vm.LoadGatesAsync();
            SyncFromVm();
        }, msg => ErrorText = msg, "GatePickerPage.OnNavigatedTo");
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _shellVm.PropertyChanged -= OnShellVmPropertyChanged;
        ActualThemeChanged -= OnActualThemeChanged;
        base.OnNavigatedFrom(e);
    }

    private void OnShellVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppShellViewModel.Session))
        {
            UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
            {
                if (IsLoaded)
                {
                    _vm.ApplySession(_shellVm.Session);
                    OnPropertyChanged(nameof(IsResidentOnlyUser));
                    OnPropertyChanged(nameof(HasHiddenStaffGates));
                }
            }, "GatePickerPage.OnShellVmPropertyChanged");
        }
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        ApplyCurrentThemeToCards();
        SyncFromVm();
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args) =>
        ApplyCurrentThemeToCards();

    private void ApplyCurrentThemeToCards()
    {
        var isDark = ActualTheme == ElementTheme.Dark;
        _vm.SetTheme(isDark);
        foreach (var item in GateItems)
        {
            item.UpdateTheme(isDark);
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        _vmCoalescer.Request(DispatcherQueue, SyncFromVm, "GatePickerPage.SyncFromVm");

    private void SyncFromVm()
    {
        if (!IsLoaded)
        {
            return;
        }

        IsLoading = _vm.IsLoading;
        IsBusy = _vm.IsLoading
            || _vm.IsRefreshing
            || _vm.IsAddingGate
            || !string.IsNullOrWhiteSpace(_vm.OpeningPhone)
            || !string.IsNullOrWhiteSpace(_vm.LeavingPhone);
        ErrorText = _vm.ErrorMessage ?? string.Empty;
        BannerText = _vm.BannerMessage ?? string.Empty;
        UiDispatcherHelper.SyncCollection(GateItems, _vm.Snapshot(_vm.GateCards));
        OnPropertyChanged(nameof(IsEmptyState));
        OnPropertyChanged(nameof(IsResidentOnlyUser));
        OnPropertyChanged(nameof(HasHiddenStaffGates));
    }

    private void OnGateCardLogoFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: GatePickerItem item })
        {
            item.MarkLogoLoadFailed();
        }
    }

    private async void OnAddGateClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(ShowAddGateDialogAsync, msg => ErrorText = msg, "GatePickerPage.OnAddGateClick");
    }

    private async Task ShowAddGateDialogAsync()
    {
        var phoneBox = new TextBox
        {
            Header = "Gate Phone Number",
            PlaceholderText = "e.g. 5551234567",
        };
        AutomationProperties.SetAutomationId(phoneBox, "AddGatePhoneBox");

        var masterCodeBox = new PasswordBox
        {
            Header = "Master Code",
            PlaceholderText = "4-digit DoorKing master code",
        };
        AutomationProperties.SetAutomationId(masterCodeBox, "AddGateMasterCodeBox");

        var dksUserBox = new TextBox
        {
            Header = "DKS Cloud Username",
            PlaceholderText = "Enter DKS Cloud username",
        };
        AutomationProperties.SetAutomationId(dksUserBox, "AddGateDksUserBox");

        var dksPasswordBox = new PasswordBox
        {
            Header = "DKS Cloud Password",
            PlaceholderText = "Enter DKS Cloud password",
        };
        AutomationProperties.SetAutomationId(dksPasswordBox, "AddGateDksPasswordBox");

        var siteNameBox = new TextBox
        {
            Header = "Site Name (optional)",
            PlaceholderText = "e.g. Main Entrance",
        };
        AutomationProperties.SetAutomationId(siteNameBox, "AddGateSiteNameBox");

        _vm.ApplySession(_shellVm.Session);
        string[] familyValues = [SystemFamilies.Series30, SystemFamilies.Series4e, SystemFamilies.Series1812];
        var systemFamilyBox = new ComboBox
        {
            Header = "Board family",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        foreach (var fam in familyValues)
        {
            systemFamilyBox.Items.Add(SystemFamilies.FamilyLabel(fam));
        }

        systemFamilyBox.SelectedIndex = 0;
        AutomationProperties.SetAutomationId(systemFamilyBox, "AddGateSystemFamilyBox");

        var boardModelBox = new ComboBox
        {
            Header = "Board model (optional)",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetAutomationId(boardModelBox, "AddGateBoardModelBox");

        var boardRevisionBox = new ComboBox
        {
            Header = "Board revision (optional)",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetAutomationId(boardRevisionBox, "AddGateBoardRevisionBox");

        var memPlusBox = new ComboBox
        {
            Header = "MemPLUS (optional)",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Visibility = Visibility.Collapsed,
        };
        memPlusBox.Items.Add(new ComboBoxItem { Content = "Not set", Tag = string.Empty });
        memPlusBox.Items.Add(new ComboBoxItem { Content = "On", Tag = "Y" });
        memPlusBox.Items.Add(new ComboBoxItem { Content = "Off", Tag = "N" });
        memPlusBox.SelectedIndex = 0;
        AutomationProperties.SetAutomationId(memPlusBox, "AddGateMemPlusBox");

        List<string> boardModelValues = [];
        List<string> boardRevisionValues = [];
        IReadOnlyList<int> serialBaudOptions = [];
        var currentSupportsMemPlus = false;
        int? desiredSerialBaud = null;
        var desiredBoardRevision = string.Empty;
        var isSyncingAddGate = false;

        var connTypeOptions = ConnTypeHelper.GetAvailableOptions(_vm.Transports);
        var connTypeBox = new ComboBox
        {
            Header = "Connection type",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        foreach (var option in connTypeOptions)
        {
            connTypeBox.Items.Add(option.Label);
        }

        AutomationProperties.SetAutomationId(connTypeBox, "AddGateConnTypeBox");

        var connTypeHelpText = new TextBlock
        {
            Text = string.Empty,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        Style? captionTextStyle = null;
        if (Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var connTypeHelpStyleObj)
            && connTypeHelpStyleObj is Style connTypeHelpStyle)
        {
            captionTextStyle = connTypeHelpStyle;
            connTypeHelpText.Style = connTypeHelpStyle;
        }

        var dksPhoneBox = new TextBox
        {
            Header = "DKS System Phone (optional)",
            PlaceholderText = "Phone number in DKS Cloud, if different",
        };
        AutomationProperties.SetAutomationId(dksPhoneBox, "AddGateDksPhoneBox");

        var dkCloudToggle = new ToggleSwitch
        {
            Header = "DK Cloud",
            OnContent = "Enabled",
            OffContent = "Off",
            IsOn = false,
        };
        AutomationProperties.SetAutomationId(dkCloudToggle, "AddGateDkCloudToggle");

        var dkCloudFindButton = new Button
        {
            Content = "Find Systems",
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetAutomationId(dkCloudFindButton, "AddGateDkCloudFindButton");

        var dkCloudSystemCombo = new ComboBox
        {
            Header = "DK Cloud Entry System",
            PlaceholderText = "Select an entry system",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetAutomationId(dkCloudSystemCombo, "AddGateDkCloudSystemCombo");

        var dkCloudErrorText = new TextBlock
        {
            Text = string.Empty,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetAutomationId(dkCloudErrorText, "AddGateDkCloudErrorText");
        if (Resources.TryGetValue("DangerAccentBrush", out var dkDangerBrushObj)
            && dkDangerBrushObj is Microsoft.UI.Xaml.Media.Brush dkDangerBrush)
        {
            dkCloudErrorText.Foreground = dkDangerBrush;
        }
        else if (Application.Current.Resources.ThemeDictionaries.TryGetValue(
            ActualTheme == ElementTheme.Dark ? "Dark" : "Light", out var themeDictObj)
            && themeDictObj is ResourceDictionary themeDict
            && themeDict.TryGetValue("DangerAccentBrush", out var themedBrushObj)
            && themedBrushObj is Microsoft.UI.Xaml.Media.Brush themedBrush)
        {
            dkCloudErrorText.Foreground = themedBrush;
        }

        var dkCloudPanel = new StackPanel
        {
            Spacing = 8,
            Visibility = Visibility.Collapsed,
        };
        dkCloudPanel.Children.Add(dkCloudToggle);
        dkCloudPanel.Children.Add(dkCloudFindButton);
        dkCloudPanel.Children.Add(dkCloudSystemCombo);
        dkCloudPanel.Children.Add(dkCloudErrorText);

        using var pollCts = new CancellationTokenSource();
        var dialogClosed = false;
        var dkCloudSystemIds = new List<string>();
        var isSyncingDkCloud = false;

        void SyncDkCloudUi()
        {
            if (dialogClosed)
            {
                return;
            }

            var option = ConnTypeHelper.GetOption(SelectedConnType());
            var available = _vm.CanUseAddGateDkCloud && option is not null;

            dkCloudPanel.Visibility = available ? Visibility.Visible : Visibility.Collapsed;

            var showPicker = available && dkCloudToggle.IsOn;
            dkCloudFindButton.Visibility = showPicker ? Visibility.Visible : Visibility.Collapsed;
            dkCloudSystemCombo.Visibility = showPicker ? Visibility.Visible : Visibility.Collapsed;

            isSyncingDkCloud = true;
            try
            {
                dkCloudSystemIds.Clear();
                dkCloudSystemCombo.Items.Clear();
                foreach (var sys in _vm.AddGateDkCloudSystems)
                {
                    dkCloudSystemIds.Add(sys.Id);
                    dkCloudSystemCombo.Items.Add(DkCloudHelper.FormatDiscoverSystemLabel(sys));
                }

                var selectedIdx = !string.IsNullOrWhiteSpace(_vm.SelectedAddGateDkCloudSystemId)
                    ? dkCloudSystemIds.IndexOf(_vm.SelectedAddGateDkCloudSystemId)
                    : -1;
                dkCloudSystemCombo.SelectedIndex = selectedIdx;
            }
            finally
            {
                isSyncingDkCloud = false;
            }

            dkCloudErrorText.Text = _vm.DkCloudDiscoverError ?? string.Empty;
            dkCloudErrorText.Visibility = showPicker && !string.IsNullOrWhiteSpace(dkCloudErrorText.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
            dkCloudFindButton.IsEnabled = phoneBox.IsEnabled && showPicker && !_vm.IsDiscoveringDkCloud;
            dkCloudSystemCombo.IsEnabled = phoneBox.IsEnabled && showPicker && dkCloudSystemIds.Count > 0;
        }

        void InvalidateDkCloudDiscovery()
        {
            if (isSyncingDkCloud)
            {
                return;
            }

            _vm.ClearAddGateDkCloudDiscovery();
            SyncDkCloudUi();
        }

        dkCloudToggle.Toggled += (_, _) =>
        {
            if (isSyncingDkCloud)
            {
                return;
            }

            SyncDkCloudUi();
        };

        dkCloudSystemCombo.SelectionChanged += (_, _) =>
        {
            if (isSyncingDkCloud)
            {
                return;
            }

            var idx = dkCloudSystemCombo.SelectedIndex;
            _vm.SelectedAddGateDkCloudSystemId = idx >= 0 && idx < dkCloudSystemIds.Count
                ? dkCloudSystemIds[idx]
                : null;
        };

        dkCloudFindButton.Click += async (_, _) =>
        {
            if (dialogClosed)
            {
                return;
            }

            dkCloudFindButton.IsEnabled = false;
            dkCloudErrorText.Visibility = Visibility.Collapsed;
            var effectivePhone = !string.IsNullOrWhiteSpace(dksPhoneBox.Text)
                ? dksPhoneBox.Text
                : phoneBox.Text;
            try
            {
                await _vm.DiscoverAddGateDkCloudAsync(
                    dksUserBox.Text,
                    dksPasswordBox.Password,
                    effectivePhone,
                    masterCodeBox.Password,
                    pollCts.Token);
            }
            catch (Exception ex)
            {
                UiErrorGuard.Report(ex, "GatePickerPage.AddGateDkCloudFind");
            }
            finally
            {
                if (!dialogClosed)
                {
                    SyncDkCloudUi();
                }
            }
        };

        dksUserBox.TextChanged += (_, _) => InvalidateDkCloudDiscovery();
        dksPasswordBox.PasswordChanged += (_, _) => InvalidateDkCloudDiscovery();
        phoneBox.TextChanged += (_, _) => InvalidateDkCloudDiscovery();
        dksPhoneBox.TextChanged += (_, _) => InvalidateDkCloudDiscovery();
        masterCodeBox.PasswordChanged += (_, _) => InvalidateDkCloudDiscovery();

        var soapPanel = new StackPanel { Spacing = 12 };
        soapPanel.Children.Add(dksUserBox);
        soapPanel.Children.Add(dksPasswordBox);
        soapPanel.Children.Add(dksPhoneBox);
        soapPanel.Children.Add(dkCloudPanel);

        var netHostBox = new TextBox
        {
            Header = "Gate Host",
            PlaceholderText = "IP address or host name",
        };
        AutomationProperties.SetAutomationId(netHostBox, "AddGateNetHostBox");

        var netPortBox = new NumberBox
        {
            Header = "Gate Port",
            Value = ConnTypeHelper.DefaultNetPort,
            Minimum = 1,
            Maximum = 65535,
            SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(netPortBox, "AddGateNetPortBox");

        var netPortHintText = new TextBlock
        {
            Text = _vm.AllowedPortsHint,
            TextWrapping = TextWrapping.Wrap,
        };
        if (captionTextStyle is not null)
        {
            netPortHintText.Style = captionTextStyle;
        }

        var tcpPanel = new StackPanel { Spacing = 12, Visibility = Visibility.Collapsed };
        tcpPanel.Children.Add(netHostBox);
        tcpPanel.Children.Add(netPortBox);
        tcpPanel.Children.Add(netPortHintText);

        var serialDeviceBox = new TextBox
        {
            Header = "Serial Device",
            PlaceholderText = "e.g. COM3 or /dev/ttyUSB0",
        };
        AutomationProperties.SetAutomationId(serialDeviceBox, "AddGateSerialDeviceBox");

        var serialBaudBox = new ComboBox
        {
            Header = "Baud Rate",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        serialBaudBox.IsEnabled = false;
        AutomationProperties.SetAutomationId(serialBaudBox, "AddGateSerialBaudBox");

        var serialPanel = new StackPanel { Spacing = 12, Visibility = Visibility.Collapsed };
        serialPanel.Children.Add(serialDeviceBox);
        serialPanel.Children.Add(serialBaudBox);

        var bridgeDeviceBox = new TextBox
        {
            Header = "Bridge device ID",
            PlaceholderText = "16 hex characters from the bridge label",
            MaxLength = 16,
        };
        AutomationProperties.SetAutomationId(bridgeDeviceBox, "AddGateBridgeDeviceBox");

        var isFormattingBridgeClaim = false;
        var bridgeClaimBox = new TextBox
        {
            Header = "Claim code",
            PlaceholderText = "XXXX-XXXX",
            MaxLength = 9,
        };
        AutomationProperties.SetAutomationId(bridgeClaimBox, "AddGateBridgeClaimCodeBox");
        bridgeClaimBox.TextChanging += (box, _) =>
        {
            if (isFormattingBridgeClaim)
            {
                return;
            }

            var formatted = CrockfordCodeHelper.FormatPartial(box.Text);
            if (string.Equals(formatted, box.Text, StringComparison.Ordinal))
            {
                return;
            }

            isFormattingBridgeClaim = true;
            try
            {
                box.Text = formatted;
                box.SelectionStart = formatted.Length;
            }
            finally
            {
                isFormattingBridgeClaim = false;
            }
        };

        var bridgeNameBox = new TextBox
        {
            Header = "Bridge name (optional)",
            PlaceholderText = "e.g. Main gate bridge",
            MaxLength = 64,
        };
        AutomationProperties.SetAutomationId(bridgeNameBox, "AddGateBridgeNameBox");

        var bridgePanel = new StackPanel { Spacing = 12, Visibility = Visibility.Collapsed };
        bridgePanel.Children.Add(bridgeDeviceBox);
        bridgePanel.Children.Add(bridgeClaimBox);
        bridgePanel.Children.Add(bridgeNameBox);

        string SelectedFamily()
        {
            var index = systemFamilyBox.SelectedIndex;
            return index >= 0 && index < familyValues.Length ? familyValues[index] : SystemFamilies.Series30;
        }

        string SelectedConnType()
        {
            var index = connTypeBox.SelectedIndex;
            return index >= 0 && index < connTypeOptions.Count ? connTypeOptions[index].Value : ConnTypes.DksCellular;
        }

        string? SelectedBoardModel()
        {
            var index = boardModelBox.SelectedIndex;
            return index >= 0 && index < boardModelValues.Count && !string.IsNullOrEmpty(boardModelValues[index])
                ? boardModelValues[index]
                : null;
        }

        string? SelectedBoardRevision()
        {
            if (SelectedBoardModel() is null)
            {
                return null;
            }

            var index = boardRevisionBox.SelectedIndex;
            return index >= 0 && index < boardRevisionValues.Count && !string.IsNullOrEmpty(boardRevisionValues[index])
                ? boardRevisionValues[index]
                : null;
        }

        string? SelectedMemPlus()
        {
            if (!currentSupportsMemPlus)
            {
                return null;
            }

            var tag = (memPlusBox.SelectedItem as ComboBoxItem)?.Tag as string;
            return string.IsNullOrEmpty(tag) ? null : tag;
        }

        void RebuildBoardModels(string family)
        {
            var models = _vm.BoardModels
                .Where(m => string.Equals(m.SystemFamily, family, StringComparison.OrdinalIgnoreCase))
                .Select(m => m.Model)
                .Where(m => !string.IsNullOrWhiteSpace(m))
                .ToList();
            var values = new List<string>(models.Count + 1) { string.Empty };
            values.AddRange(models);
            boardModelValues = values;

            boardModelBox.Items.Clear();
            boardModelBox.Items.Add("Not set");
            foreach (var model in models)
            {
                boardModelBox.Items.Add(model);
            }

            boardModelBox.SelectedIndex = 0;
            boardModelBox.Visibility = models.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void RebuildBoardRevisions()
        {
            var hasModel = SelectedBoardModel() is not null;
            var revs = _vm.BoardRevisions;
            var values = new List<string>(revs.Count + 1) { string.Empty };
            values.AddRange(revs);
            boardRevisionValues = values;

            boardRevisionBox.Items.Clear();
            boardRevisionBox.Items.Add("Unknown");
            foreach (var rev in revs)
            {
                boardRevisionBox.Items.Add(string.Equals(rev, "Z", StringComparison.OrdinalIgnoreCase) ? "Z or higher" : rev);
            }

            var nextIdx = hasModel ? Math.Max(0, values.IndexOf(desiredBoardRevision)) : 0;
            boardRevisionBox.SelectedIndex = nextIdx;
            boardRevisionBox.Visibility = hasModel && revs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void RebuildSerialBauds(IReadOnlyList<int> nextRates)
        {
            serialBaudOptions = ConnTypeHelper.NormalizeSerialBauds(nextRates);
            var targetBaud = ConnTypeHelper.ResolveSerialBaud(serialBaudOptions, desiredSerialBaud);
            serialBaudBox.Items.Clear();
            var targetIdx = -1;
            for (var i = 0; i < serialBaudOptions.Count; i++)
            {
                var baud = serialBaudOptions[i];
                serialBaudBox.Items.Add(baud.ToString(CultureInfo.InvariantCulture));
                if (targetBaud is int target && baud == target)
                {
                    targetIdx = i;
                }
            }

            serialBaudBox.SelectedIndex = targetIdx;
            serialBaudBox.IsEnabled = serialBaudOptions.Count > 0;
        }

        void ApplyConnTypeSelection()
        {
            var family = SelectedFamily();
            var option = ConnTypeHelper.GetOption(SelectedConnType());
            if (option is null)
            {
                connTypeHelpText.Text = "Select a supported connection type.";
                connTypeHelpText.Visibility = Visibility.Visible;
                soapPanel.Visibility = Visibility.Collapsed;
                tcpPanel.Visibility = Visibility.Collapsed;
                serialPanel.Visibility = Visibility.Collapsed;
                bridgePanel.Visibility = Visibility.Collapsed;
                return;
            }

            var description = option.Value == ConnTypes.NetworkTcp && SystemFamilies.IsSeries1812(family)
                ? $"Direct link from the server to the gate's network port. No DKS Cloud login. {ConnTypeHelper.GetFullImageSyncNote(family)}"
                : option.Description;
            if (option.Value == ConnTypes.Rs232 && _vm.HasAddGateCapabilities && serialBaudOptions.Count == 0)
            {
                description = string.IsNullOrEmpty(description)
                    ? ConnTypeHelper.NoSerialBaudAvailableError
                    : $"{description} {ConnTypeHelper.NoSerialBaudAvailableError}";
            }

            connTypeHelpText.Text = description;
            connTypeHelpText.Visibility = string.IsNullOrEmpty(description) ? Visibility.Collapsed : Visibility.Visible;
            soapPanel.Visibility = option.IsDirect ? Visibility.Collapsed : Visibility.Visible;
            tcpPanel.Visibility = option.Value == ConnTypes.NetworkTcp ? Visibility.Visible : Visibility.Collapsed;
            serialPanel.Visibility = option.Value == ConnTypes.Rs232 ? Visibility.Visible : Visibility.Collapsed;
            bridgePanel.Visibility = option.Value == ConnTypes.SerialBridge ? Visibility.Visible : Visibility.Collapsed;
            phoneBox.Header = option.IsDirect ? "Gate Phone Number (optional)" : "Gate Phone Number";
            phoneBox.PlaceholderText = option.IsDirect
                ? "Leave blank to let the server assign a gate key"
                : "e.g. 5551234567 (optional when DKS System Phone is set)";
            SyncDkCloudUi();
        }

        void RebuildConnTypeOptions(string? preferredConnType, IReadOnlyList<string>? allowedConnTypes)
        {
            connTypeOptions = ConnTypeHelper.GetAvailableOptions(_vm.Transports, allowedConnTypes: allowedConnTypes);
            connTypeBox.Items.Clear();
            foreach (var option in connTypeOptions)
            {
                connTypeBox.Items.Add(option.Label);
            }

            connTypeBox.SelectedIndex = connTypeOptions.Count > 0
                ? ConnTypeHelper.IndexOf(connTypeOptions, preferredConnType)
                : -1;
        }

        var validationText = new TextBlock
        {
            Text = string.Empty,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        if (Application.Current.Resources.TryGetValue("DangerAccentBrush", out var dangerBrushObj)
            && dangerBrushObj is Microsoft.UI.Xaml.Media.Brush dangerBrush)
        {
            validationText.Foreground = dangerBrush;
        }

        var retryCapsButton = new Button
        {
            Content = "Retry",
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetAutomationId(retryCapsButton, "AddGateRetryCapsButton");

        var progressRing = new ProgressRing
        {
            IsActive = false,
            Width = 20,
            Height = 20,
            Visibility = Visibility.Collapsed,
        };

        var statusLabel = new TextBlock
        {
            Text = string.Empty,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };

        var progressRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Visibility = Visibility.Collapsed,
        };
        progressRow.Children.Add(progressRing);
        progressRow.Children.Add(statusLabel);

        var logTextBlock = new TextBlock
        {
            Text = string.Empty,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        };
        if (Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var captionStyleObj)
            && captionStyleObj is Style captionStyle)
        {
            logTextBlock.Style = captionStyle;
        }

        var logBorder = new Border
        {
            Padding = new Thickness(12),
            MaxHeight = 160,
            Visibility = Visibility.Collapsed,
            Child = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = logTextBlock,
            },
        };
        if (Application.Current.Resources.TryGetValue("DoorkingCardBorderStyle", out var cardStyleObj)
            && cardStyleObj is Style cardStyle)
        {
            logBorder.Style = cardStyle;
        }

        var formStack = new StackPanel { Spacing = 12, MinWidth = 420 };
        formStack.Children.Add(systemFamilyBox);
        formStack.Children.Add(boardModelBox);
        formStack.Children.Add(boardRevisionBox);
        formStack.Children.Add(memPlusBox);
        formStack.Children.Add(connTypeBox);
        formStack.Children.Add(connTypeHelpText);
        formStack.Children.Add(phoneBox);
        formStack.Children.Add(masterCodeBox);
        formStack.Children.Add(soapPanel);
        formStack.Children.Add(tcpPanel);
        formStack.Children.Add(serialPanel);
        formStack.Children.Add(bridgePanel);
        formStack.Children.Add(siteNameBox);
        formStack.Children.Add(validationText);
        formStack.Children.Add(retryCapsButton);
        formStack.Children.Add(progressRow);
        formStack.Children.Add(logBorder);

        var dialog = new ContentDialog
        {
            Title = "Add Gate",
            Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = 560,
                Content = formStack,
            },
            PrimaryButtonText = "Add Gate",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        AutomationProperties.SetAutomationId(dialog, "AddGateDialog");

        dialog.Closed += (_, _) =>
        {
            dialogClosed = true;
            _vm.ClearAddGateDkCloudDiscovery();
            try
            {
                pollCts.Cancel();
            }
            catch
            {
                // Ignore cancellation exceptions when dialog closes.
            }
        };

        async Task RefreshAddGateCapabilitiesAsync()
        {
            var family = SelectedFamily();
            var requestedConnType = SelectedConnType();
            var requestedModel = SelectedBoardModel();
            var requestedRevision = SelectedBoardRevision();
            var requestedMemPlus = SelectedMemPlus();

            dialog.IsPrimaryButtonEnabled = false;
            validationText.Text = string.Empty;
            validationText.Visibility = Visibility.Collapsed;
            retryCapsButton.Visibility = Visibility.Collapsed;

            try
            {
                var reply = await _vm.FetchAddGateCapabilitiesAsync(
                    family,
                    connType: requestedConnType,
                    boardModel: requestedModel,
                    boardRevision: requestedRevision,
                    memPlus: requestedMemPlus,
                    ct: pollCts.Token);
                if (reply is null || pollCts.IsCancellationRequested)
                {
                    return;
                }

                isSyncingAddGate = true;
                try
                {
                    var caps = reply.Capabilities;
                    currentSupportsMemPlus = caps.SupportsMemPlus;
                    memPlusBox.Visibility = currentSupportsMemPlus ? Visibility.Visible : Visibility.Collapsed;

                    RebuildConnTypeOptions(reply.ConnType, caps.AllowedConnTypes);
                    RebuildSerialBauds(caps.SerialBauds);
                    ApplyConnTypeSelection();
                }
                finally
                {
                    isSyncingAddGate = false;
                }

                dialog.IsPrimaryButtonEnabled = phoneBox.IsEnabled
                    && _vm.HasAddGateCapabilities
                    && (SelectedConnType() != ConnTypes.Rs232 || serialBaudOptions.Count > 0);
            }
            catch (OperationCanceledException) when (pollCts.IsCancellationRequested)
            {
                // Dialog closed or superseded.
            }
            catch (Exception ex)
            {
                UiErrorGuard.Report(ex, "GatePickerPage.RefreshAddGateCapabilitiesAsync");
                if (!pollCts.IsCancellationRequested)
                {
                    dialog.IsPrimaryButtonEnabled = false;
                    validationText.Text = ex.Message;
                    validationText.Visibility = Visibility.Visible;
                    retryCapsButton.Visibility = Visibility.Visible;
                }
            }
        }

        retryCapsButton.Click += (_, _) => _ = RefreshAddGateCapabilitiesAsync();

        var lastFamily = SelectedFamily();
        var familyDrafts = new Dictionary<string, (string? BoardModel, string? BoardRevision, int MemPlusIndex, string ConnType, int? SerialBaud, bool DkCloudEnabled, bool SupportsMemPlus)>(StringComparer.Ordinal);

        void SaveFamilyDraft(string familyKey) =>
            familyDrafts[familyKey] = (
                SelectedBoardModel(),
                desiredBoardRevision,
                memPlusBox.SelectedIndex,
                SelectedConnType(),
                desiredSerialBaud,
                dkCloudToggle.IsOn,
                currentSupportsMemPlus);

        void ApplyFamilySelection()
        {
            var family = SelectedFamily();
            if (!string.Equals(family, lastFamily, StringComparison.Ordinal))
            {
                SaveFamilyDraft(lastFamily);
                lastFamily = family;
            }

            familyDrafts.TryGetValue(family, out var restored);
            _vm.SelectedSystemFamily = family;
            isSyncingAddGate = true;
            try
            {
                var prevConn = string.IsNullOrEmpty(restored.ConnType) ? SelectedConnType() : restored.ConnType;
                currentSupportsMemPlus = restored.SupportsMemPlus;
                desiredBoardRevision = restored.BoardRevision ?? string.Empty;
                desiredSerialBaud = restored.SerialBaud;
                memPlusBox.SelectedIndex = restored.MemPlusIndex >= 0 && restored.MemPlusIndex < memPlusBox.Items.Count
                    ? restored.MemPlusIndex
                    : 0;
                memPlusBox.Visibility = currentSupportsMemPlus ? Visibility.Visible : Visibility.Collapsed;
                RebuildBoardModels(family);
                if (!string.IsNullOrEmpty(restored.BoardModel))
                {
                    var modelIdx = boardModelValues.IndexOf(restored.BoardModel);
                    if (modelIdx >= 0)
                    {
                        boardModelBox.SelectedIndex = modelIdx;
                    }
                }

                RebuildBoardRevisions();
                RebuildConnTypeOptions(prevConn, allowedConnTypes: null);
                dkCloudToggle.IsOn = restored.DkCloudEnabled;

                netPortHintText.Text = ConnTypeHelper.FormatAllowedPortsHint(_vm.Transports, family);
                var currentPort = double.IsNaN(netPortBox.Value) ? -1 : (int)Math.Round(netPortBox.Value);
                if (currentPort is -1 or ConnTypeHelper.DefaultNetPort or Series1812Helper.Series1812DefaultNetPort)
                {
                    netPortBox.Value = Series1812Helper.DefaultNetPort(family);
                }

                ApplyConnTypeSelection();
            }
            finally
            {
                isSyncingAddGate = false;
            }

            _ = RefreshAddGateCapabilitiesAsync();
        }

        systemFamilyBox.SelectionChanged += (_, _) =>
        {
            if (!isSyncingAddGate)
            {
                ApplyFamilySelection();
            }
        };
        boardModelBox.SelectionChanged += (_, _) =>
        {
            if (isSyncingAddGate)
            {
                return;
            }

            isSyncingAddGate = true;
            try
            {
                RebuildBoardRevisions();
            }
            finally
            {
                isSyncingAddGate = false;
            }

            _ = RefreshAddGateCapabilitiesAsync();
        };
        boardRevisionBox.SelectionChanged += (_, _) =>
        {
            if (isSyncingAddGate)
            {
                return;
            }

            desiredBoardRevision = SelectedBoardRevision() ?? string.Empty;
            _ = RefreshAddGateCapabilitiesAsync();
        };
        memPlusBox.SelectionChanged += (_, _) =>
        {
            if (isSyncingAddGate)
            {
                return;
            }

            _ = RefreshAddGateCapabilitiesAsync();
        };
        serialBaudBox.SelectionChanged += (_, _) =>
        {
            if (isSyncingAddGate)
            {
                return;
            }

            var baudIdx = serialBaudBox.SelectedIndex;
            desiredSerialBaud = baudIdx >= 0 && baudIdx < serialBaudOptions.Count
                ? serialBaudOptions[baudIdx]
                : null;
        };
        connTypeBox.SelectionChanged += (_, _) =>
        {
            if (isSyncingAddGate)
            {
                return;
            }

            ApplyConnTypeSelection();
            _ = RefreshAddGateCapabilitiesAsync();
        };
        ApplyFamilySelection();

        void SetInputsEnabled(bool enabled)
        {
            phoneBox.IsEnabled = enabled;
            masterCodeBox.IsEnabled = enabled;
            dksUserBox.IsEnabled = enabled;
            dksPasswordBox.IsEnabled = enabled;
            dksPhoneBox.IsEnabled = enabled;
            netHostBox.IsEnabled = enabled;
            netPortBox.IsEnabled = enabled;
            serialDeviceBox.IsEnabled = enabled;
            serialBaudBox.IsEnabled = enabled && serialBaudOptions.Count > 0;
            bridgeDeviceBox.IsEnabled = enabled;
            bridgeClaimBox.IsEnabled = enabled;
            bridgeNameBox.IsEnabled = enabled;
            siteNameBox.IsEnabled = enabled;
            systemFamilyBox.IsEnabled = enabled;
            boardModelBox.IsEnabled = enabled;
            boardRevisionBox.IsEnabled = enabled;
            memPlusBox.IsEnabled = enabled;
            connTypeBox.IsEnabled = enabled;
            dkCloudToggle.IsEnabled = enabled;
            dkCloudFindButton.IsEnabled = enabled && dkCloudToggle.IsOn && !_vm.IsDiscoveringDkCloud;
            dkCloudSystemCombo.IsEnabled = enabled && dkCloudToggle.IsOn && dkCloudSystemIds.Count > 0;
            dialog.IsPrimaryButtonEnabled = enabled
                && _vm.HasAddGateCapabilities
                && (SelectedConnType() != ConnTypes.Rs232 || serialBaudOptions.Count > 0);
        }

        void RefreshLogOnUi()
        {
            var lines = _vm.Snapshot(_vm.AddGateLog);
            if (lines.Count > 0)
            {
                logTextBlock.Text = string.Join(Environment.NewLine, lines);
                logBorder.Visibility = Visibility.Visible;
            }
        }

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var baudIndex = serialBaudBox.SelectedIndex;
                var request = GatePickerViewModel.NormalizeAddGateRequest(new AddGateRequest(
                    phoneNumber: phoneBox.Text,
                    masterCode: masterCodeBox.Password,
                    dksUser: dksUserBox.Text,
                    dksPassword: dksPasswordBox.Password,
                    gateConfig: new GateConfigDto { SiteName = siteNameBox.Text.Trim() },
                    connType: SelectedConnType(),
                    dksPhone: dksPhoneBox.Text,
                    netHost: netHostBox.Text,
                    netPort: double.IsNaN(netPortBox.Value) ? null : (int)Math.Round(netPortBox.Value),
                    serialDevice: serialDeviceBox.Text,
                    serialBaud: baudIndex >= 0 && baudIndex < serialBaudOptions.Count
                        ? serialBaudOptions[baudIndex]
                        : null,
                    bridgeDevice: bridgeDeviceBox.Text,
                    bridgeClaimCode: bridgeClaimBox.Text,
                    bridgeName: bridgeNameBox.Text,
                    systemFamily: SelectedFamily(),
                    boardModel: SelectedBoardModel(),
                    boardRevision: SelectedBoardRevision(),
                    memPlus: SelectedMemPlus(),
                    dkCloudEnabled: dkCloudToggle.IsOn ? true : null,
                    dkCloudEntrySystemId: dkCloudToggle.IsOn
                        && dkCloudSystemCombo.SelectedIndex >= 0
                        && dkCloudSystemCombo.SelectedIndex < dkCloudSystemIds.Count
                        ? dkCloudSystemIds[dkCloudSystemCombo.SelectedIndex]
                        : null),
                    currentSupportsMemPlus,
                    _vm.CanUseAddGateDkCloud);

                var validationError = _vm.GetAddGateValidationError(request);
                if (validationError is not null)
                {
                    validationText.Text = validationError;
                    validationText.Visibility = Visibility.Visible;
                    args.Cancel = true;
                    return;
                }

                validationText.Visibility = Visibility.Collapsed;
                SetInputsEnabled(false);
                progressRow.Visibility = Visibility.Visible;
                progressRing.IsActive = true;
                progressRing.Visibility = Visibility.Visible;
                statusLabel.Text = ConnTypeHelper.IsDirect(request.ConnType)
                    ? "Connecting to the gate and pulling gate data..."
                    : "Verifying credentials and pulling gate data...";
                statusLabel.Visibility = Visibility.Visible;

                var started = await _vm.AddGateAsync(request, pollCts.Token);
                RefreshLogOnUi();

                if (!started)
                {
                    validationText.Text = _vm.ErrorMessage ?? "Failed to start adding gate.";
                    validationText.Visibility = Visibility.Visible;
                    SetInputsEnabled(true);
                    args.Cancel = true;
                    return;
                }

                while (_vm.IsAddingGate && !pollCts.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1.5), pollCts.Token);
                    await _vm.PollGateAddJobAsync(pollCts.Token);
                    RefreshLogOnUi();
                }

                if (!string.IsNullOrWhiteSpace(_vm.ErrorMessage))
                {
                    validationText.Text = _vm.ErrorMessage;
                    validationText.Visibility = Visibility.Visible;
                    SetInputsEnabled(true);
                    args.Cancel = true;
                }
            }
            catch (OperationCanceledException)
            {
                args.Cancel = true;
            }
            catch (Exception ex)
            {
                App.WriteCrashLog("GatePickerPage.AddGatePrimaryButtonClick", ex);
                validationText.Text = ex.Message;
                validationText.Visibility = Visibility.Visible;
                SetInputsEnabled(true);
                args.Cancel = true;
            }
            finally
            {
                progressRing.IsActive = false;
                progressRing.Visibility = Visibility.Collapsed;
                deferral.Complete();
            }
        };

        _vm.ClearAddGateDkCloudDiscovery();
        await _dialogService.ShowAsync(() => XamlRoot, _ => dialog);
        _vm.ClearAddGateDkCloudDiscovery();
        SyncFromVm();
    }

    private void OnOpenUserSettingsClick(object sender, RoutedEventArgs e)
    {
        IsShowingUserSettings = true;
    }

    private async void OnBackToGatesClick(object sender, RoutedEventArgs e)
    {
        IsShowingUserSettings = false;
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.LoadGatesAsync();
            SyncFromVm();
        }, msg => ErrorText = msg, "GatePickerPage.OnBackToGatesClick");
    }

    private async void OnLeaveGateClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: GateInfoDto gate })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var gateName = XamlHelpers.FormatGateDisplayName(gate.SiteName, gate.PhoneNumber);
            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Leave Gate",
                        Content = new TextBlock
                        {
                            Text = $"Remove your access to \"{gateName}\"? You will need a gate admin to share it with you again to regain access.",
                            TextWrapping = TextWrapping.Wrap,
                        },
                        PrimaryButtonText = "Leave",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Close,
                    };
                    AutomationProperties.SetAutomationId(dialog, "LeaveGateConfirmDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            await _vm.LeaveGateAsync(gate);
            SyncFromVm();
        }, msg => ErrorText = msg, "GatePickerPage.OnLeaveGateClick");
    }

    private async void OnOpenGateClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: GateInfoDto gate })
        {
            await UiErrorGuard.RunAsync(() => _vm.OpenGateAsync(gate), msg => ErrorText = msg, "GatePickerPage.OnOpenGateClick");
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(() => _vm.RefreshGatesAsync(), msg => ErrorText = msg, "GatePickerPage.OnRefreshClick");
    }

    private async void OnSignOutClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(() => _shellVm.SignOutAsync(), msg => ErrorText = msg, "GatePickerPage.OnSignOutClick");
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
