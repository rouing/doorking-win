using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;

namespace Doorking.WinUI.Views;

public sealed partial class ResidentPortalPage : Page, INotifyPropertyChanged
{
    [Flags]
    private enum PortalDirtyFlags
    {
        None = 0,
        Status = 1 << 0,
        UnitAndHeader = 1 << 1,
        EntryCode = 1 << 2,
        GateStatus = 1 << 3,
        Collections = 1 << 4,
        All = Status | UnitAndHeader | EntryCode | GateStatus | Collections,
    }

    private readonly AppShellViewModel _shellVm;
    private readonly ResidentPortalViewModel _vm;
    private readonly MediaPreviewService _mediaPreview;
    private readonly DialogService _dialogService;
    private readonly DispatcherQueueTimer _remaskTimer;
    private readonly DispatcherQueueTimer _cooldownTimer;
    private readonly UiCoalescer _vmCoalescer = new();

    private int _dirtyVmFlags;
    private bool _isSyncingUnitSelection;
    private bool _isSyncingVisibility;
    private string _activeSection = "gate";
    private bool _isAccountLoaded;
    private string _gateTitle = "Resident Portal";
    private string _unitSubtitle = string.Empty;
    private Uri? _gateLogoUri;
    private ImageSource? _gateLogoSource;
    private bool _gateLogoFailed;
    private bool _gateLogoIsBanner;
    private int _selectedUnitIndex = -1;
    private bool _isBusy;
    private bool _isPdfBusy;
    private bool _isRequestBusy;
    private bool _isVisibilityBusy;
    private string _visibilityStatusText = string.Empty;
    private bool _isCodeRevealed;
    private int _cooldownRemaining;
    private string _lastTraySignature = string.Empty;
    private string _selectedRequestKind = "phone";
    private string _newRequestPhone = string.Empty;
    private string _newRequestNote = string.Empty;
    private string _errorText = string.Empty;
    private string _bannerText = string.Empty;

    public ResidentPortalPage()
    {
        var services = App.CurrentApp.Services;
        _shellVm = services.GetRequiredService<AppShellViewModel>();
        _vm = services.GetRequiredService<ResidentPortalViewModel>();
        _mediaPreview = services.GetRequiredService<MediaPreviewService>();
        _dialogService = services.GetRequiredService<DialogService>();

        InitializeComponent();
        Loaded += OnPageLoaded;

        _remaskTimer = DispatcherQueue.CreateTimer();
        _remaskTimer.Interval = TimeSpan.FromSeconds(30);
        _remaskTimer.IsRepeating = false;
        _remaskTimer.Tick += OnRemaskTimerTick;

        _cooldownTimer = DispatcherQueue.CreateTimer();
        _cooldownTimer.Interval = TimeSpan.FromSeconds(1);
        _cooldownTimer.IsRepeating = true;
        _cooldownTimer.Tick += OnCooldownTimerTick;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public RangeObservableCollection<PortalUnitSummaryDto> UnitItems { get; } = [];
    public RangeObservableCollection<BuzzRelayLabelDto> RelayItems { get; } = [];
    public RangeObservableCollection<PortalCardDto> CardItems { get; } = [];
    public RangeObservableCollection<TransactionRowDto> ActivityItems { get; } = [];
    public RangeObservableCollection<ResidentRequestDto> RequestItems { get; } = [];

    public bool IsGateSection => string.Equals(_activeSection, "gate", StringComparison.Ordinal);
    public bool IsActivitySection => string.Equals(_activeSection, "activity", StringComparison.Ordinal);
    public bool IsRequestsSection => string.Equals(_activeSection, "requests", StringComparison.Ordinal);
    public bool IsAccountSection => string.Equals(_activeSection, "account", StringComparison.Ordinal);

    public bool IsAccountLoaded
    {
        get => _isAccountLoaded;
        private set => SetField(ref _isAccountLoaded, value);
    }

    public bool CanSwitchGate => _shellVm.Session?.IsResidentOnly != true;

    public bool CanSwitchPortalMode => _shellVm.CanSwitchPortalMode;

    public bool HasHiddenStaffGates => _vm.HasHiddenStaffGates || _shellVm.Session?.HasHiddenStaffGates == true;

    public string GateTitle
    {
        get => _gateTitle;
        private set => SetField(ref _gateTitle, value ?? string.Empty);
    }

    public ImageSource? GateLogoSource
    {
        get => _gateLogoSource;
        private set => SetField(ref _gateLogoSource, value);
    }

    public double GateLogoMaxWidth => _gateLogoIsBanner ? 160.0 : 120.0;

    public bool ShowGateLogo => _gateLogoUri is not null && !_gateLogoFailed;

    public bool ShowGateTitle
    {
        get
        {
            var mode = _vm.Me is not null ? _vm.LogoMode : _shellVm.ActiveGateLogoMode;
            return BrandHelper.ShouldShowGateName(ShowGateLogo, _gateLogoIsBanner, mode);
        }
    }

    private bool IsDarkTheme => ActualTheme == ElementTheme.Dark;

    public string UnitSubtitle
    {
        get => _unitSubtitle;
        private set => SetField(ref _unitSubtitle, value ?? string.Empty);
    }

    public int SelectedUnitIndex
    {
        get => _selectedUnitIndex;
        set => SetField(ref _selectedUnitIndex, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetField(ref _isBusy, value);
    }

    public bool IsPdfBusy
    {
        get => _isPdfBusy;
        private set => SetField(ref _isPdfBusy, value);
    }

    public bool IsRequestBusy
    {
        get => _isRequestBusy;
        private set => SetField(ref _isRequestBusy, value);
    }

    public bool IsVisibilityBusy
    {
        get => _isVisibilityBusy;
        private set => SetField(ref _isVisibilityBusy, value);
    }

    public string VisibilityStatusText
    {
        get => _visibilityStatusText;
        private set => SetField(ref _visibilityStatusText, value ?? string.Empty);
    }

    public bool IsPhoneUpdateRequest =>
        string.Equals(_selectedRequestKind, "phone", StringComparison.Ordinal);

    public string NewRequestPhone
    {
        get => _newRequestPhone;
        set => SetField(ref _newRequestPhone, value ?? string.Empty);
    }

    public string NewRequestNote
    {
        get => _newRequestNote;
        set => SetField(ref _newRequestNote, value ?? string.Empty);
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

    public bool HasEntryCode => !string.IsNullOrWhiteSpace(_vm.Me?.Unit.EntryCode);

    public string DisplayedEntryCode
    {
        get
        {
            var code = _vm.Me?.Unit.EntryCode;
            if (string.IsNullOrWhiteSpace(code))
            {
                return "None";
            }

            return _isCodeRevealed ? code : "••••";
        }
    }

    public string RevealButtonText => _isCodeRevealed ? "Hide" : "Reveal";

    public bool SupportsHiddenDirectory => _vm.SupportsHiddenDirectory;

    public bool CanRerollCode =>
        !_vm.IsRerollBusy && (_vm.Me?.Reroll.RemainingToday ?? 0) > 0;

    public string EntryCodeCaption
    {
        get
        {
            var reroll = _vm.Me?.Reroll;
            if (reroll is null)
            {
                return "Revealed codes automatically hide after 30 seconds.";
            }

            var remaining = string.Format(
                CultureInfo.CurrentCulture,
                "{0} of {1} rerolls remaining today.",
                reroll.RemainingToday,
                reroll.MaxPerDay);
            return reroll.PendingSend
                ? $"{remaining} Pending sync to gate. Codes re-mask after 30 seconds."
                : $"{remaining} Codes re-mask after 30 seconds.";
        }
    }

    /// <summary>Shown when no Buzz Me In buttons are available.</summary>
    public string BuzzUnavailableText =>
        _vm.SupportsLiveRelays
            ? "Remote gate opening is not enabled for your unit."
            : _vm.LiveRelaysUnavailableNote;

    public bool CanBuzz => !_vm.IsGateOffline;

    public string GateStatusBadge
    {
        get
        {
            if (_vm.BuzzingRelay is not null)
            {
                return "Opening...";
            }

            if (_vm.IsGateOffline)
            {
                return ResidentPortalViewModel.GateOfflineText;
            }

            if (_cooldownRemaining > 0)
            {
                return string.Format(CultureInfo.CurrentCulture, "Wait {0}s", _cooldownRemaining);
            }

            return _vm.Status.Available ? "Ready" : "Busy";
        }
    }

    public string GateStatusMessage
    {
        get
        {
            if (_vm.BuzzingRelay is int relay)
            {
                return string.Format(CultureInfo.CurrentCulture, "Sending open pulse to relay {0}...", relay);
            }

            if (_vm.IsGateOffline)
            {
                return ResidentPortalViewModel.GateOfflineText;
            }

            if (_cooldownRemaining > 0)
            {
                return string.Format(CultureInfo.CurrentCulture, "Gate cooldown active ({0}s remaining).", _cooldownRemaining);
            }

            if (!_vm.Status.Available)
            {
                return string.IsNullOrWhiteSpace(_vm.Status.BusyReason)
                    ? "The gate controller is currently busy."
                    : _vm.Status.BusyReason;
            }

            return "Select an entrance below to buzz the gate open.";
        }
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        await UiErrorGuard.RunAsync(async () =>
        {
            _vm.PropertyChanged += OnVmPropertyChanged;
            _shellVm.PropertyChanged += OnShellVmPropertyChanged;
            ActualThemeChanged += OnActualThemeChanged;

            var phone = _shellVm.ActiveGate?.PhoneNumber ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(phone))
            {
                await _vm.LoadAsync(phone);
                _vm.StartLiveUpdates();
            }

            SyncFromVm();
        }, msg => ErrorText = msg, "ResidentPortalPage.OnNavigatedTo");
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _remaskTimer.Stop();
        _cooldownTimer.Stop();
        _vm.StopLiveUpdates();
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _shellVm.PropertyChanged -= OnShellVmPropertyChanged;
        ActualThemeChanged -= OnActualThemeChanged;
        _vm.Dispose();
        base.OnNavigatedFrom(e);
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        SyncGateBranding();
        SyncFromVm();
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args) =>
        SyncGateBranding();

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var flags = MapDirtyFlags(e.PropertyName);
        if (flags == PortalDirtyFlags.None)
        {
            return;
        }

        Interlocked.Or(ref _dirtyVmFlags, (int)flags);
        _vmCoalescer.Request(DispatcherQueue, FlushDirtyVmUpdates, "ResidentPortalPage.FlushDirtyVmUpdates");
    }

    private PortalDirtyFlags MapDirtyFlags(string? propertyName)
    {
        if (string.IsNullOrEmpty(propertyName))
        {
            return PortalDirtyFlags.All;
        }

        return propertyName switch
        {
            nameof(ResidentPortalViewModel.IsLoading) or nameof(ResidentPortalViewModel.IsRefreshing) =>
                (_vm.IsLoading || _vm.IsRefreshing)
                    ? PortalDirtyFlags.Status
                    : PortalDirtyFlags.All,

            nameof(ResidentPortalViewModel.Me)
            or nameof(ResidentPortalViewModel.SupportsHiddenDirectory) =>
                PortalDirtyFlags.UnitAndHeader | PortalDirtyFlags.EntryCode | PortalDirtyFlags.Collections,

            nameof(ResidentPortalViewModel.SelectedUnitCode) =>
                PortalDirtyFlags.UnitAndHeader,

            nameof(ResidentPortalViewModel.Status) or nameof(ResidentPortalViewModel.BuzzingRelay) =>
                PortalDirtyFlags.GateStatus,

            nameof(ResidentPortalViewModel.SupportsLiveRelays)
            or nameof(ResidentPortalViewModel.LiveRelaysUnavailableNote) =>
                PortalDirtyFlags.GateStatus | PortalDirtyFlags.Collections,

            nameof(ResidentPortalViewModel.IsRerollBusy) =>
                PortalDirtyFlags.EntryCode,

            nameof(ResidentPortalViewModel.IsPdfBusy)
            or nameof(ResidentPortalViewModel.IsRequestBusy)
            or nameof(ResidentPortalViewModel.IsVisibilityBusy)
            or nameof(ResidentPortalViewModel.VisibilityStatusText)
            or nameof(ResidentPortalViewModel.ErrorMessage)
            or nameof(ResidentPortalViewModel.BannerMessage)
            or nameof(ResidentPortalViewModel.ShowSnapshots)
            or nameof(ResidentPortalViewModel.HasHiddenStaffGates)
            or nameof(ResidentPortalViewModel.GatePhone) =>
                PortalDirtyFlags.Status,

            _ => PortalDirtyFlags.Status,
        };
    }

    private void FlushDirtyVmUpdates()
    {
        var flags = (PortalDirtyFlags)Interlocked.Exchange(ref _dirtyVmFlags, 0);
        if (flags == PortalDirtyFlags.None)
        {
            return;
        }

        if (!IsLoaded)
        {
            Interlocked.Or(ref _dirtyVmFlags, (int)flags);
            return;
        }

        SyncFromVm(flags);
    }

    private void OnShellVmPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            if (IsLoaded)
            {
                _vm.ApplySession(_shellVm.Session);
                OnPropertyChanged(nameof(CanSwitchGate));
                OnPropertyChanged(nameof(CanSwitchPortalMode));
                OnPropertyChanged(nameof(HasHiddenStaffGates));
                SyncGateBranding();
            }
        }, "ResidentPortalPage.OnShellVmPropertyChanged");

    private void SyncGateBranding()
    {
        var isDark = IsDarkTheme;
        var resolved = _vm.ResolveBrand(isDark);
        if (resolved.Uri is null)
        {
            resolved = _shellVm.ResolveActiveGateBrand(BrandSurface.Compact, isDark);
        }

        var nextUri = resolved.Uri;
        var nextIsBanner = resolved.IsBanner;
        if (!Equals(_gateLogoUri, nextUri))
        {
            _gateLogoUri = nextUri;
            _gateLogoFailed = false;
            GateLogoSource = nextUri is null ? null : new BitmapImage(nextUri);
        }

        if (_gateLogoIsBanner != nextIsBanner)
        {
            _gateLogoIsBanner = nextIsBanner;
            OnPropertyChanged(nameof(GateLogoMaxWidth));
        }

        OnPropertyChanged(nameof(ShowGateLogo));
        OnPropertyChanged(nameof(ShowGateTitle));
    }

    private void OnGateLogoImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!_gateLogoFailed)
        {
            _gateLogoFailed = true;
            OnPropertyChanged(nameof(ShowGateLogo));
            OnPropertyChanged(nameof(ShowGateTitle));
        }
    }

    private void SyncFromVm()
    {
        Interlocked.Exchange(ref _dirtyVmFlags, 0);
        SyncFromVm(PortalDirtyFlags.All);
    }

    private void SyncFromVm(PortalDirtyFlags flags)
    {
        if (!IsLoaded || flags == PortalDirtyFlags.None)
        {
            return;
        }

        if ((flags & PortalDirtyFlags.Status) != 0)
        {
            IsBusy = _vm.IsLoading || _vm.IsRefreshing;
            IsPdfBusy = _vm.IsPdfBusy;
            IsRequestBusy = _vm.IsRequestBusy;
            IsVisibilityBusy = _vm.IsVisibilityBusy;
            VisibilityStatusText = _vm.VisibilityStatusText ?? string.Empty;
            ErrorText = _vm.ErrorMessage ?? string.Empty;
            BannerText = _vm.BannerMessage ?? string.Empty;
            OnPropertyChanged(nameof(HasHiddenStaffGates));
        }

        if ((flags & PortalDirtyFlags.UnitAndHeader) != 0)
        {
            var gate = _vm.Me?.Gate;
            var activeGate = _shellVm.ActiveGate;
            GateTitle = XamlHelpers.FormatGateDisplayName(
                gate?.SiteName ?? activeGate?.SiteName,
                gate?.PhoneNumber ?? activeGate?.PhoneNumber ?? "Resident Portal");
            SyncGateBranding();

            var unit = _vm.Me?.Unit;
            UnitSubtitle = unit is not null && !string.IsNullOrWhiteSpace(unit.DirectoryCode)
                ? $"Unit #{unit.DirectoryCode} · {unit.Name}".Trim(' ', '·')
                : "Resident Portal";

            _isSyncingUnitSelection = true;
            try
            {
                UiDispatcherHelper.SyncCollection(UnitItems, _vm.Snapshot(_vm.Units));
                var idx = -1;
                for (var i = 0; i < UnitItems.Count; i++)
                {
                    if (string.Equals(UnitItems[i].DirectoryCode, _vm.SelectedUnitCode, StringComparison.Ordinal))
                    {
                        idx = i;
                        break;
                    }
                }

                _selectedUnitIndex = idx;
                if (UnitSelectorComboBox.SelectedIndex != idx)
                {
                    UnitSelectorComboBox.SelectedIndex = idx;
                }
            }
            finally
            {
                _isSyncingUnitSelection = false;
            }

            _isSyncingVisibility = true;
            try
            {
                var isHidden = unit?.Hidden == true;
                if (HideFromDirectoryToggleSwitch.IsOn != isHidden)
                {
                    HideFromDirectoryToggleSwitch.IsOn = isHidden;
                }
            }
            finally
            {
                _isSyncingVisibility = false;
            }
        }

        if ((flags & PortalDirtyFlags.Collections) != 0)
        {
            UiDispatcherHelper.SyncCollection(RelayItems, _vm.Snapshot(_vm.Relays));
            UiDispatcherHelper.SyncCollection(CardItems, _vm.Snapshot(_vm.Cards));
            UiDispatcherHelper.SyncCollection(ActivityItems, _vm.Snapshot(_vm.Activity));
            UiDispatcherHelper.SyncCollection(RequestItems, _vm.Snapshot(_vm.Requests));
            UpdateTrayQuickBuzzItems();
        }

        if ((flags & PortalDirtyFlags.GateStatus) != 0)
        {
            UpdateCooldownFromStatus();
            OnPropertyChanged(nameof(GateStatusBadge));
            OnPropertyChanged(nameof(GateStatusMessage));
            OnPropertyChanged(nameof(BuzzUnavailableText));
            OnPropertyChanged(nameof(CanBuzz));
        }

        if ((flags & PortalDirtyFlags.EntryCode) != 0)
        {
            OnPropertyChanged(nameof(SupportsHiddenDirectory));
            OnPropertyChanged(nameof(HasEntryCode));
            OnPropertyChanged(nameof(DisplayedEntryCode));
            OnPropertyChanged(nameof(RevealButtonText));
            OnPropertyChanged(nameof(CanRerollCode));
            OnPropertyChanged(nameof(EntryCodeCaption));
        }
    }

    private void UpdateCooldownFromStatus()
    {
        var serverCooldown = Math.Max(0, _vm.Status.CooldownSeconds);
        if (serverCooldown > _cooldownRemaining)
        {
            _cooldownRemaining = serverCooldown;
            if (!_cooldownTimer.IsRunning)
            {
                _cooldownTimer.Start();
            }
        }
        else if (serverCooldown == 0 && _cooldownRemaining == 0 && _cooldownTimer.IsRunning)
        {
            _cooldownTimer.Stop();
        }
    }

    private void UpdateTrayQuickBuzzItems()
    {
        var signature = string.Join("|", RelayItems.Select(r => $"{r.Relay}:{r.Name}"));
        if (string.Equals(signature, _lastTraySignature, StringComparison.Ordinal))
        {
            return;
        }

        _lastTraySignature = signature;
        var entries = RelayItems
            .Select(relay => new TrayQuickBuzzEntry(
                XamlHelpers.FormatRelayLabel(relay.Relay, relay.Name),
                () => _vm.BuzzAsync(relay)))
            .ToList();

        App.CurrentApp.MainWindow?.UpdateTrayQuickBuzz(entries);
    }

    private void OnRemaskTimerTick(DispatcherQueueTimer sender, object args)
    {
        _isCodeRevealed = false;
        OnPropertyChanged(nameof(DisplayedEntryCode));
        OnPropertyChanged(nameof(RevealButtonText));
    }

    private void OnCooldownTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (_cooldownRemaining > 0)
        {
            _cooldownRemaining--;
        }

        if (_cooldownRemaining <= 0)
        {
            _cooldownRemaining = 0;
            _cooldownTimer.Stop();
        }

        OnPropertyChanged(nameof(GateStatusBadge));
        OnPropertyChanged(nameof(GateStatusMessage));
    }

    private void OnSectionSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is SelectorBarItem { Tag: string tag })
        {
            _activeSection = tag;
            if (IsAccountSection && !IsAccountLoaded)
            {
                IsAccountLoaded = true;
            }

            OnPropertyChanged(nameof(IsGateSection));
            OnPropertyChanged(nameof(IsActivitySection));
            OnPropertyChanged(nameof(IsRequestsSection));
            OnPropertyChanged(nameof(IsAccountSection));
        }
    }

    private async void OnUnitSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUnitSelection || UnitSelectorComboBox.SelectedIndex == SelectedUnitIndex)
        {
            return;
        }

        if (UnitSelectorComboBox.SelectedItem is PortalUnitSummaryDto selected)
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                SelectedUnitIndex = UnitSelectorComboBox.SelectedIndex;
                _isCodeRevealed = false;
                _remaskTimer.Stop();
                await _vm.SelectUnitAsync(selected.DirectoryCode);
                SyncFromVm();
            }, msg => ErrorText = msg, "ResidentPortalPage.OnUnitSelectionChanged");
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.RefreshAsync();
            SyncFromVm();
        }, msg => ErrorText = msg, "ResidentPortalPage.OnRefreshClick");
    }

    private async void OnSwitchGateClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(() => _shellVm.CloseGateAsync(), msg => ErrorText = msg, "ResidentPortalPage.OnSwitchGateClick");
    }

    private void OnSwitchToStaffClick(object sender, RoutedEventArgs e)
    {
        _shellVm.SwitchToStaffMode();
    }

    private async void OnSignOutClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(() => _shellVm.SignOutAsync(), msg => ErrorText = msg, "ResidentPortalPage.OnSignOutClick");
    }

    private async void OnBuzzRelayClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: BuzzRelayLabelDto relay })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            if (!_vm.SupportsLiveRelays)
            {
                ErrorText = BuzzUnavailableText;
                return;
            }

            if (_vm.IsGateOffline)
            {
                ErrorText = ResidentPortalViewModel.GateOfflineText;
                return;
            }

            if (!_vm.Status.Available || _cooldownRemaining > 0)
            {
                ErrorText = GateStatusMessage;
                return;
            }

            await _vm.BuzzAsync(relay);
            SyncFromVm();
        }, msg => ErrorText = msg, "ResidentPortalPage.OnBuzzRelayClick");
    }

    private void OnToggleRevealCodeClick(object sender, RoutedEventArgs e)
    {
        if (!HasEntryCode)
        {
            return;
        }

        _isCodeRevealed = !_isCodeRevealed;
        if (_isCodeRevealed)
        {
            _remaskTimer.Stop();
            _remaskTimer.Start();
        }
        else
        {
            _remaskTimer.Stop();
        }

        OnPropertyChanged(nameof(DisplayedEntryCode));
        OnPropertyChanged(nameof(RevealButtonText));
    }

    private void OnCopyCodeClick(object sender, RoutedEventArgs e)
    {
        var code = _vm.Me?.Unit.EntryCode;
        if (string.IsNullOrWhiteSpace(code))
        {
            return;
        }

        var package = new DataPackage();
        package.SetText(code);
        Clipboard.SetContent(package);
        BannerText = "Entry code copied to clipboard.";
    }

    private async void OnHideFromDirectoryToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingVisibility || !IsLoaded || _vm.Me is null)
        {
            return;
        }

        var desired = HideFromDirectoryToggleSwitch.IsOn;
        if (desired == _vm.Me.Unit.Hidden)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.SetDirectoryHiddenAsync(desired);
            SyncFromVm();
        }, msg => ErrorText = msg, "ResidentPortalPage.OnHideFromDirectoryToggled");
    }

    private async void OnRerollCodeClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Get a New Gate Code",
                        Content = new TextBlock
                        {
                            Text = $"Generate a new random {_vm.EntryCodeDigits}-digit keypad entry code for your unit? Your previous code will stop working once synced to the gate.",
                            TextWrapping = TextWrapping.Wrap,
                        },
                        PrimaryButtonText = "Get a new gate code",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Close,
                    };
                    AutomationProperties.SetAutomationId(dialog, "PortalRerollConfirmDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            await _vm.RerollCodeAsync();
            SyncFromVm();
        }, msg => ErrorText = msg, "ResidentPortalPage.OnRerollCodeClick");
    }

    private async void OnSaveInstructionsPdfClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var bytes = await _vm.DownloadInstructionsPdfAsync();
            if (bytes is null || bytes.Length == 0)
            {
                SyncFromVm();
                return;
            }

            var window = App.CurrentApp.MainWindow;
            if (window is null)
            {
                return;
            }

            var picker = new FileSavePicker(window.AppWindow.Id)
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = $"gate-instructions-{_vm.SelectedUnitCode ?? "unit"}",
            };
            picker.FileTypeChoices.Add("PDF Document", (string[])[".pdf"]);

            var file = await picker.PickSaveFileAsync();
            if (file is not null)
            {
                await File.WriteAllBytesAsync(file.Path, bytes);
                BannerText = $"Saved instructions to {Path.GetFileName(file.Path)}.";
            }
        }, msg => ErrorText = msg, "ResidentPortalPage.OnSaveInstructionsPdfClick");
    }

    private async void OnViewActivityMediaClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TransactionRowDto row })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            if (!_vm.ShowSnapshots)
            {
                ErrorText = "Camera snapshots are disabled for this portal.";
                return;
            }

            if (XamlRoot is { } root)
            {
                await _mediaPreview.ShowTransactionMediaAsync(root, _vm.GatePhone, row, isPortal: true);
            }
        }, msg => ErrorText = msg, "ResidentPortalPage.OnViewActivityMediaClick");
    }

    private async void OnReportActivityClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TransactionRowDto row })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var noteBox = new TextBox
            {
                Header = "Why is this event unexpected?",
                PlaceholderText = "Optional note for property management",
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 80,
            };
            AutomationProperties.SetAutomationId(noteBox, "ReportActivityNoteTextBox");

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Report Suspicious Activity",
                        Content = noteBox,
                        PrimaryButtonText = "Submit Report",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "ReportActivityDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            await _vm.ReportSuspiciousActivityAsync(row, noteBox.Text.Trim());
            SyncFromVm();
        }, msg => ErrorText = msg, "ResidentPortalPage.OnReportActivityClick");
    }

    private void OnRequestKindSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var kind = (RequestKindComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "phone";
        if (!string.Equals(_selectedRequestKind, kind, StringComparison.Ordinal))
        {
            _selectedRequestKind = kind;
            OnPropertyChanged(nameof(IsPhoneUpdateRequest));
        }
    }

    private async void OnSubmitRequestClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var kind = (RequestKindComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "other";
            var note = NewRequestNote.Trim();
            Dictionary<string, string>? payload = null;

            if (string.Equals(kind, "phone", StringComparison.Ordinal))
            {
                var phone = NewRequestPhone.Trim();
                if (string.IsNullOrWhiteSpace(phone))
                {
                    ErrorText = "Please enter the new phone number.";
                    return;
                }

                payload = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["phone"] = phone,
                };
            }
            else if (string.IsNullOrWhiteSpace(note))
            {
                ErrorText = "Please enter details for your request.";
                return;
            }

            await _vm.CreateRequestAsync(kind, note, payload);
            if (string.IsNullOrWhiteSpace(_vm.ErrorMessage))
            {
                NewRequestPhone = string.Empty;
                NewRequestNote = string.Empty;
            }

            SyncFromVm();
        }, msg => ErrorText = msg, "ResidentPortalPage.OnSubmitRequestClick");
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
