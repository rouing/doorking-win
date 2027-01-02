using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Auth;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Doorking.WinUI.Views;
using Doorking.WinUI.Views.Bridge;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace Doorking.WinUI;

public sealed class TrayQuickBuzzEntry
{
    public TrayQuickBuzzEntry(string label, Func<Task> invokeAsync)
    {
        Label = label ?? string.Empty;
        InvokeAsync = invokeAsync ?? throw new ArgumentNullException(nameof(invokeAsync));
    }

    public string Label { get; }

    public Func<Task> InvokeAsync { get; }
}

public sealed partial class MainWindow : Window, INotifyPropertyChanged
{
    private const int InitialWidthDip = 1200;
    private const int InitialHeightDip = 780;
    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x0010;
    private const uint LrDefaultSize = 0x0040;

    private readonly IServiceProvider _services;
    private readonly AppShellViewModel _shellVm;
    private readonly ISessionStore _sessionStore;
    private readonly DialogService _dialogService;
    private readonly OverlayHostService _overlayHost;
    private readonly List<MenuFlyoutItem> _dynamicTrayItems = [];

    private AppScreen? _renderedScreen;
    private string? _appIconPath;
    private IntPtr _trayIconHandle;
    private double _windowScale = 1.0;
    private bool _trayIconScheduled;
    private bool _isClosed;
    private bool _waitingForOverlayClose;
    private bool _isConsoleApproveOpen;
    private string _activeGateSubtitle = string.Empty;
    private bool _isLoadingScreen = true;
    private bool _isHelloLocked;
    private string _helloErrorMessage = string.Empty;
    private string _shellErrorMessage = string.Empty;
    private bool _hasShellError;
    private string _shellNoticeMessage = string.Empty;
    private bool _hasShellNotice;
    private string _shellFailedChangeMessage = string.Empty;
    private bool _hasShellFailedChange;

    public MainWindow(IServiceProvider services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _shellVm = _services.GetRequiredService<AppShellViewModel>();
        _sessionStore = _services.GetRequiredService<ISessionStore>();
        _dialogService = _services.GetRequiredService<DialogService>();

        ShowWindowCommand = new RelayCommand(BringToFront);

        InitializeComponent();

        ConfigureWindowChromeAndSize();

        var stepUpCoordinator = _services.GetRequiredService<WinUiStepUpCoordinator>();
        stepUpCoordinator.AttachWindow(() => RootGrid.XamlRoot, () => DispatcherQueue);
        _overlayHost = _services.GetRequiredService<OverlayHostService>();
        _overlayHost.Attach(OverlayLayer, RootFrame);

        _shellVm.ConfirmServerSwitchAsync = ConfirmServerSwitchOnUiAsync;
        _shellVm.PropertyChanged += OnShellViewModelPropertyChanged;
        _shellVm.ConsoleApproveRequested += OnConsoleApproveRequested;
        Activated += OnFirstWindowActivated;
        AppWindow.Closing += OnAppWindowClosing;
        Closed += OnWindowClosed;

        ApplyTheme(_shellVm.Theme);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ICommand ShowWindowCommand { get; }

    public string ActiveGateSubtitle
    {
        get => _activeGateSubtitle;
        private set => SetField(ref _activeGateSubtitle, value);
    }

    public bool IsLoadingScreen
    {
        get => _isLoadingScreen;
        private set => SetField(ref _isLoadingScreen, value);
    }

    public bool IsHelloLocked
    {
        get => _isHelloLocked;
        private set => SetField(ref _isHelloLocked, value);
    }

    public string HelloErrorMessage
    {
        get => _helloErrorMessage;
        private set => SetField(ref _helloErrorMessage, value ?? string.Empty);
    }

    public string ShellErrorMessage
    {
        get => _shellErrorMessage;
        private set => SetField(ref _shellErrorMessage, value ?? string.Empty);
    }

    public bool HasShellError
    {
        get => _hasShellError;
        private set => SetField(ref _hasShellError, value);
    }

    public string ShellFailedChangeMessage
    {
        get => _shellFailedChangeMessage;
        private set => SetField(ref _shellFailedChangeMessage, value ?? string.Empty);
    }

    public bool HasShellFailedChange
    {
        get => _hasShellFailedChange;
        private set => SetField(ref _hasShellFailedChange, value);
    }

    public string ShellNoticeMessage
    {
        get => _shellNoticeMessage;
        private set => SetField(ref _shellNoticeMessage, value ?? string.Empty);
    }

    public bool HasShellNotice
    {
        get => _hasShellNotice;
        private set => SetField(ref _hasShellNotice, value);
    }

    public async Task InitializeAsync(Uri? launchUri)
    {
        SessionState state;
        string? loadError = null;
        if (_sessionStore is DpapiSessionStore dpapi)
        {
            var loadResult = await dpapi.TryLoadAsync();
            if (loadResult is SessionLoadResult.Failed err)
            {
                App.WriteCrashLog("MainWindow.InitializeAsync", err.Exception);
                loadError = err.Message;
            }

            state = loadResult is SessionLoadResult.Ok ok ? ok.State : _sessionStore.Current;
        }
        else
        {
            state = await _sessionStore.LoadAsync();
        }

        if (state.HasToken && state.WindowsHelloLockEnabled)
        {
            IsHelloLocked = true;
            var initTask = _shellVm.InitializeAsync();
            await TryUnlockWithWindowsHelloAsync();
            await initTask;

            if (IsHelloLocked && !_sessionStore.Current.HasToken)
            {
                IsHelloLocked = false;
            }
        }
        else
        {
            await _shellVm.InitializeAsync();
        }

        if (launchUri is not null)
        {
            await _shellVm.HandleDeepLinkAsync(launchUri);
        }

        if (loadError is not null && string.IsNullOrWhiteSpace(_shellVm.ErrorMessage))
        {
            _shellVm.ErrorMessage = loadError;
        }

        SyncShellStateOnUi();
        TryShowPendingConsoleApprove();
    }

    public void HandleRedirectedActivation(Uri? uri)
    {
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            _ = UiErrorGuard.RunAsync(async () =>
            {
                BringToFront();
                if (uri is not null)
                {
                    await _shellVm.HandleDeepLinkAsync(uri);
                    SyncShellStateOnUi();
                }
            }, msg =>
            {
                ShellErrorMessage = msg;
                HasShellError = true;
            }, "MainWindow.HandleRedirectedActivation");
        });
    }

    public void UpdateTrayQuickBuzz(IReadOnlyList<TrayQuickBuzzEntry> entries)
    {
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            try
            {
                if (TrayMenuFlyout.IsOpen)
                {
                    return;
                }

                foreach (var existing in _dynamicTrayItems)
                {
                    TrayMenuFlyout.Items.Remove(existing);
                }

                _dynamicTrayItems.Clear();

                if (entries.Count == 0)
                {
                    TrayBuzzSeparator.Visibility = Visibility.Collapsed;
                    return;
                }

                TrayBuzzSeparator.Visibility = Visibility.Visible;
                var insertIndex = TrayMenuFlyout.Items.IndexOf(TrayBuzzSeparator) + 1;

                for (var i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i];
                    var item = new MenuFlyoutItem
                    {
                        Text = $"Quick Buzz · {entry.Label}",
                    };
                    AutomationProperties.SetAutomationId(item, $"TrayQuickBuzzItem_{i}");
                    item.Click += async (_, _) =>
                    {
                        await UiErrorGuard.RunAsync(
                            () => entry.InvokeAsync(),
                            msg =>
                            {
                                ShellErrorMessage = msg;
                                HasShellError = true;
                            },
                            "MainWindow.TrayQuickBuzzClick");
                    };

                    TrayMenuFlyout.Items.Insert(insertIndex + i, item);
                    _dynamicTrayItems.Add(item);
                }
            }
            catch (Exception ex)
            {
                App.WriteCrashLog("MainWindow.UpdateTrayQuickBuzz", ex);
            }
        });
    }

    public void BringToFront()
    {
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            if (AppWindow.Presenter is OverlappedPresenter presenter
                && presenter.State == OverlappedPresenterState.Minimized)
            {
                presenter.Restore();
            }

            Activate();

            var hwnd = Win32Interop.GetWindowFromWindowId(AppWindow.Id);
            if (hwnd != IntPtr.Zero)
            {
                _ = SetForegroundWindow(hwnd);
            }
        });
    }

    private void ConfigureWindowChromeAndSize()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        var hwnd = Win32Interop.GetWindowFromWindowId(AppWindow.Id);
        var dpi = GetDpiForWindow(hwnd);
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;
        _windowScale = scale;

        var widthPx = (int)Math.Round(InitialWidthDip * scale);
        var heightPx = (int)Math.Round(InitialHeightDip * scale);
        AppWindow.Resize(new SizeInt32(widthPx, heightPx));

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        if (File.Exists(iconPath))
        {
            _appIconPath = iconPath;
            AppWindow.SetIcon(iconPath);
        }

        if (XamlHelpers.TryResolveAssetUri("Square44x44Logo.png", ProtocolRegistrationService.IsPackaged()) is { } logoUri)
        {
            TitleBarLogoImage.Source = new BitmapImage(logoUri);
        }
    }

    private void OnFirstWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (_trayIconScheduled)
        {
            return;
        }

        _trayIconScheduled = true;
        Activated -= OnFirstWindowActivated;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, ConfigureTrayIcon);
    }

    private void ConfigureTrayIcon()
    {
        if (_isClosed || string.IsNullOrEmpty(_appIconPath))
        {
            return;
        }

        var iconPx = Math.Max(16, (int)Math.Round(16 * _windowScale));
        var hIcon = LoadImageW(IntPtr.Zero, _appIconPath, ImageIcon, iconPx, iconPx, LrLoadFromFile);
        if (hIcon == IntPtr.Zero)
        {
            hIcon = LoadImageW(IntPtr.Zero, _appIconPath, ImageIcon, 0, 0, LrLoadFromFile | LrDefaultSize);
        }

        if (hIcon == IntPtr.Zero)
        {
            App.WriteCrashLog("ConfigureTrayIcon.LoadImageW", new Win32Exception(Marshal.GetLastWin32Error()));
            return;
        }

        try
        {
            var updated = TrayIcon.TrayIcon.UpdateIcon((nint)hIcon);
            if (updated)
            {
                if (_trayIconHandle != IntPtr.Zero)
                {
                    _ = DestroyIcon(_trayIconHandle);
                }

                _trayIconHandle = hIcon;
            }
            else
            {
                _ = DestroyIcon(hIcon);
            }
        }
        catch (Exception ex)
        {
            _ = DestroyIcon(hIcon);
            App.WriteCrashLog("ConfigureTrayIcon", ex);
        }
    }

    public void ShowFatalStartupError(string message)
    {
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            IsLoadingScreen = false;
            ShellErrorMessage = message ?? "Unexpected startup error.";
            HasShellError = true;
        });
    }

    private void OnShellViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            SyncShellStateOnUi();

            // Cold start: a doorking://approve link that arrived before the staff console was shown.
            TryShowPendingConsoleApprove();
        });
    }

    private void OnConsoleApproveRequested(object? sender, string? code) =>
        UiDispatcherHelper.RunOnUi(DispatcherQueue, TryShowPendingConsoleApprove);

    /// <summary><c>AC-33</c>: shows the console sign-in approval once a signed-in, non-resident staff console is up.</summary>
    private void TryShowPendingConsoleApprove()
    {
        var code = _shellVm.PendingConsoleApproveCode;
        if (_isClosed
            || _isConsoleApproveOpen
            || IsHelloLocked
            || code is null
            || _shellVm.CurrentScreen != AppScreen.StaffConsole
            || _shellVm.Session?.IsResidentOnly == true)
        {
            return;
        }

        _shellVm.ClearPendingConsoleApproveCode();
        _isConsoleApproveOpen = true;
        _ = UiErrorGuard.RunAsync(async () =>
        {
            try
            {
                BringToFront();
                await WaitForXamlRootAsync();
                var message = await BridgeConsoleApproveDialog.RunAsync(
                    _dialogService,
                    _services.GetRequiredService<DoorkingApiClient>(),
                    () => RootGrid.XamlRoot,
                    code,
                    _shellVm.ActiveGate?.PhoneNumber,
                    codeFromLink: !string.IsNullOrWhiteSpace(code));
                if (message is not null)
                {
                    _shellVm.StatusNotice = message;
                }
            }
            finally
            {
                _isConsoleApproveOpen = false;
            }
        }, msg => _shellVm.ErrorMessage = msg, "MainWindow.TryShowPendingConsoleApprove");
    }

    private void SyncShellStateOnUi()
    {
        ApplyTheme(_shellVm.Theme);

        if (IsHelloLocked && !_sessionStore.Current.HasToken)
        {
            IsHelloLocked = false;
        }

        IsLoadingScreen = _shellVm.CurrentScreen == AppScreen.Loading;
        ShellErrorMessage = _shellVm.ErrorMessage ?? string.Empty;
        HasShellError = !string.IsNullOrWhiteSpace(_shellVm.ErrorMessage);
        ShellFailedChangeMessage = _shellVm.FailedChangeNotice ?? string.Empty;
        HasShellFailedChange = !string.IsNullOrWhiteSpace(_shellVm.FailedChangeNotice);
        ShellNoticeMessage = _shellVm.StatusNotice ?? string.Empty;
        HasShellNotice = !string.IsNullOrWhiteSpace(_shellVm.StatusNotice);

        var gate = _shellVm.ActiveGate;
        ActiveGateSubtitle = gate is not null
            ? $"— {XamlHelpers.FormatGateDisplayName(gate.SiteName, gate.PhoneNumber)}"
            : string.Empty;

        if (!_shellVm.ActiveGateSupportsLiveRelays && _dynamicTrayItems.Count > 0)
        {
            UpdateTrayQuickBuzz([]);
        }

        var targetScreen = _shellVm.CurrentScreen;
        if (targetScreen == AppScreen.Loading)
        {
            return;
        }

        if (_renderedScreen != targetScreen)
        {
            _renderedScreen = targetScreen;
            _overlayHost.Close();

            if (targetScreen is AppScreen.SignIn or AppScreen.ForcedPasswordChange or AppScreen.GatePicker)
            {
                UpdateTrayQuickBuzz([]);
            }

            switch (targetScreen)
            {
                case AppScreen.SignIn:
                case AppScreen.ForcedPasswordChange:
                    RootFrame.Navigate(typeof(SignInPage), targetScreen);
                    break;

                case AppScreen.GatePicker:
                    RootFrame.Navigate(typeof(GatePickerPage));
                    break;

                case AppScreen.ResidentPortal:
                    RootFrame.Navigate(typeof(ResidentPortalPage));
                    break;

                case AppScreen.StaffConsole:
                    RootFrame.Navigate(typeof(StaffShellPage));
                    break;
            }
        }
    }

    private void ApplyTheme(AppThemePreference preference)
    {
        RootGrid.RequestedTheme = preference switch
        {
            AppThemePreference.Light => ElementTheme.Light,
            AppThemePreference.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
    }

    private async Task TryUnlockWithWindowsHelloAsync()
    {
        HelloErrorMessage = string.Empty;
        switch (await WindowsHelloService.VerifyUserAsync("Verify your identity to unlock DoorKing Gate Manager."))
        {
            case WindowsHelloResult.Success:
                IsHelloLocked = false;
                TryShowPendingConsoleApprove();
                break;
            case WindowsHelloResult.Cancelled:
                HelloErrorMessage = "Windows Hello verification was cancelled. Try again or sign out.";
                break;
            case WindowsHelloResult.Unavailable:
                HelloErrorMessage = "Windows Hello is unavailable on this device. Sign out or enable Windows Hello in Windows Settings.";
                break;
            case WindowsHelloResult.Failed err:
                HelloErrorMessage = err.Message;
                break;
        }
    }

    private async void OnHelloUnlockClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(
            TryUnlockWithWindowsHelloAsync,
            msg => HelloErrorMessage = msg,
            "MainWindow.OnHelloUnlockClick");
    }

    private async void OnHelloSignOutClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            IsHelloLocked = false;
            HelloErrorMessage = string.Empty;
            await _shellVm.SignOutAsync();
        }, msg =>
        {
            ShellErrorMessage = msg;
            HasShellError = true;
        }, "MainWindow.OnHelloSignOutClick");
    }

    private void OnShellErrorBarClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _shellVm.ErrorMessage = null;
        HasShellError = false;
    }

    private void OnShellFailedChangeBarClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _shellVm.FailedChangeNotice = null;
        HasShellFailedChange = false;
    }

    private void OnShellNoticeBarClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _shellVm.StatusNotice = null;
        HasShellNotice = false;
    }

    private async Task<bool> ConfirmServerSwitchOnUiAsync(string currentHost, string newHost)
    {
        if (_isClosed || DispatcherQueue is null)
        {
            return false;
        }

        try
        {
            return await UiDispatcherHelper.RunOnUiAsync(DispatcherQueue, async () =>
            {
                if (_isClosed)
                {
                    return false;
                }

                BringToFront();
                await WaitForXamlRootAsync();
                if (_isClosed)
                {
                    return false;
                }

                var fromLabel = string.IsNullOrWhiteSpace(currentHost) ? "your current server" : currentHost;
                var toLabel = string.IsNullOrWhiteSpace(newHost) ? "the requested server" : newHost;
                return await _dialogService.ShowConfirmAsync(
                    () => RootGrid.XamlRoot,
                    title: "Switch DoorKing Server?",
                    message: $"You are currently signed in to {fromLabel}. Switching to {toLabel} will sign you out of your current session. Continue?",
                    primaryButtonText: "Switch Server",
                    closeButtonText: "Cancel",
                    automationId: "SwitchServerConfirmDialog");
            });
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("MainWindow.ConfirmServerSwitchOnUiAsync", ex);
            return false;
        }
    }

    private async Task WaitForXamlRootAsync()
    {
        if (RootGrid.XamlRoot is not null || _isClosed)
        {
            return;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnLoaded(object sender, RoutedEventArgs args) => tcs.TrySetResult();
        void OnClosed(object sender, WindowEventArgs args) => tcs.TrySetResult();

        RootGrid.Loaded += OnLoaded;
        Closed += OnClosed;
        try
        {
            if (RootGrid.XamlRoot is not null || _isClosed)
            {
                return;
            }

            await tcs.Task;
        }
        finally
        {
            RootGrid.Loaded -= OnLoaded;
            Closed -= OnClosed;
        }
    }

    private void OnTrayShowWindowClick(object sender, RoutedEventArgs e)
    {
        BringToFront();
    }

    private async void OnTrayExitClick(object sender, RoutedEventArgs e) =>
        await UiErrorGuard.RunAsync(CloseAfterOverlayAsync, context: "MainWindow.OnTrayExitClick");

    private async void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!_overlayHost.HasCloseGuard && !_waitingForOverlayClose)
        {
            return;
        }

        args.Cancel = true;
        await UiErrorGuard.RunAsync(CloseAfterOverlayAsync, context: "MainWindow.OnAppWindowClosing");
    }

    // A confirmed exit waits for provisioning to abort an active update and release its connections.
    private async Task CloseAfterOverlayAsync()
    {
        if (_waitingForOverlayClose)
        {
            return;
        }

        _waitingForOverlayClose = true;
        bool canClose;
        try
        {
            canClose = await _overlayHost.TryCloseAsync();
        }
        finally
        {
            _waitingForOverlayClose = false;
        }

        if (canClose && !_isClosed)
        {
            Close();
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        _shellVm.ConfirmServerSwitchAsync = null;
        _shellVm.PropertyChanged -= OnShellViewModelPropertyChanged;
        _shellVm.ConsoleApproveRequested -= OnConsoleApproveRequested;
        Activated -= OnFirstWindowActivated;
        AppWindow.Closing -= OnAppWindowClosing;
        Closed -= OnWindowClosed;

        try
        {
            TrayIcon.Dispose();
        }
        catch
        {
            // Ignore tray cleanup errors during shutdown.
        }

        if (_trayIconHandle != IntPtr.Zero)
        {
            _ = DestroyIcon(_trayIconHandle);
            _trayIconHandle = IntPtr.Zero;
        }
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
