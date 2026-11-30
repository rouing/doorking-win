using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Doorking.Core.Models;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;

namespace Doorking.WinUI.Views;

public sealed partial class SignInPage : Page, INotifyPropertyChanged
{
    private readonly AppShellViewModel _shellVm;
    private readonly SignInViewModel _vm;
    private readonly AccountSettingsViewModel _accountVm;

    private string _serverUrl = string.Empty;
    private string _username = string.Empty;
    private bool _passwordAllowed = true;
    private bool _isInviteMode;
    private bool _isForcedPasswordChangeMode;
    private bool _isBusy;
    private string _errorText = string.Empty;
    private string _bannerText = string.Empty;
    private string _inviteSummaryText = string.Empty;

    public SignInPage()
    {
        var services = App.CurrentApp.Services;
        _shellVm = services.GetRequiredService<AppShellViewModel>();
        _vm = services.GetRequiredService<SignInViewModel>();
        _accountVm = services.GetRequiredService<AccountSettingsViewModel>();

        InitializeComponent();
        Loaded += OnPageLoaded;

        var logoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Square150x150Logo.png");
        if (File.Exists(logoPath))
        {
            SignInLogoImage.Source = new BitmapImage(new Uri(logoPath));
        }

        _serverUrl = _vm.ServerUrl;
        _username = _vm.Username;
        _passwordAllowed = _vm.PasswordAllowed;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<SsoProviderInfo> SsoProviderItems { get; } = [];

    public string ServerUrl
    {
        get => _serverUrl;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _serverUrl, safe))
            {
                _vm.ServerUrl = safe;
            }
        }
    }

    public string Username
    {
        get => _username;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _username, safe))
            {
                _vm.Username = safe;
            }
        }
    }

    public bool PasswordAllowed
    {
        get => _passwordAllowed;
        private set => SetField(ref _passwordAllowed, value);
    }

    public bool IsInviteMode
    {
        get => _isInviteMode;
        private set
        {
            if (SetField(ref _isInviteMode, value))
            {
                OnPropertyChanged(nameof(IsStandardSignInMode));
            }
        }
    }

    public bool IsForcedPasswordChangeMode
    {
        get => _isForcedPasswordChangeMode;
        private set
        {
            if (SetField(ref _isForcedPasswordChangeMode, value))
            {
                OnPropertyChanged(nameof(IsStandardSignInMode));
            }
        }
    }

    public bool IsStandardSignInMode => !IsInviteMode && !IsForcedPasswordChangeMode;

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

    public string InviteSummaryText
    {
        get => _inviteSummaryText;
        private set => SetField(ref _inviteSummaryText, value ?? string.Empty);
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        await UiErrorGuard.RunAsync(async () =>
        {
            _vm.PropertyChanged += OnSignInVmPropertyChanged;
            _vm.SsoProviders.CollectionChanged += OnSsoProvidersChanged;
            _vm.SignedIn += OnSignedIn;
            _vm.SsoLaunchRequested += OnSsoLaunchRequested;
            _accountVm.PropertyChanged += OnAccountVmPropertyChanged;
            _accountVm.PasswordChanged += OnForcedPasswordChanged;
            _shellVm.SsoCallbackReceived += OnShellSsoCallbackReceived;
            _shellVm.DeepLinkFailed += OnShellDeepLinkFailed;
            _shellVm.PropertyChanged += OnShellPropertyChanged;

            IsForcedPasswordChangeMode = e.Parameter is AppScreen screen && screen == AppScreen.ForcedPasswordChange;
            SyncFromVm();

            if (!IsForcedPasswordChangeMode)
            {
                await TryLoadPendingInviteAsync();
                if (!IsInviteMode && !string.IsNullOrWhiteSpace(_vm.ServerUrl))
                {
                    await _vm.LoadServerInfoAsync();
                }
            }
        }, msg => ErrorText = msg, "SignInPage.OnNavigatedTo");
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _vm.PropertyChanged -= OnSignInVmPropertyChanged;
        _vm.SsoProviders.CollectionChanged -= OnSsoProvidersChanged;
        _vm.SignedIn -= OnSignedIn;
        _vm.SsoLaunchRequested -= OnSsoLaunchRequested;
        _accountVm.PropertyChanged -= OnAccountVmPropertyChanged;
        _accountVm.PasswordChanged -= OnForcedPasswordChanged;
        _shellVm.SsoCallbackReceived -= OnShellSsoCallbackReceived;
        _shellVm.DeepLinkFailed -= OnShellDeepLinkFailed;
        _shellVm.PropertyChanged -= OnShellPropertyChanged;
        base.OnNavigatedFrom(e);
    }

    private async Task TryLoadPendingInviteAsync()
    {
        var server = _shellVm.PendingInviteServerUrl;
        var token = _shellVm.PendingInviteToken;
        if (string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        _shellVm.PendingInviteServerUrl = null;
        _shellVm.PendingInviteToken = null;
        await _vm.LoadInviteAsync(server, token);
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        SyncFromVm();
    }

    private void OnSignInVmPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        UiDispatcherHelper.RunOnUi(DispatcherQueue, SyncFromVm, "SignInPage.SyncFromVm");

    private void OnSsoProvidersChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            if (!IsLoaded)
            {
                return;
            }

            UiDispatcherHelper.SyncCollection(SsoProviderItems, _vm.Snapshot(_vm.SsoProviders));
        }, "SignInPage.OnSsoProvidersChanged");

    private void OnAccountVmPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            if (!IsLoaded)
            {
                return;
            }

            if (IsForcedPasswordChangeMode)
            {
                IsBusy = _accountVm.IsBusy;
                ErrorText = _accountVm.ErrorMessage ?? string.Empty;
                BannerText = _accountVm.BannerMessage ?? string.Empty;
            }
        }, "SignInPage.OnAccountVmPropertyChanged");

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppShellViewModel.PendingInviteToken))
        {
            UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
            {
                _ = UiErrorGuard.RunAsync(TryLoadPendingInviteAsync, msg => ErrorText = msg, "SignInPage.OnShellPropertyChanged");
            });
        }
        else if (e.PropertyName == nameof(AppShellViewModel.CurrentScreen))
        {
            UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
            {
                IsForcedPasswordChangeMode = _shellVm.CurrentScreen == AppScreen.ForcedPasswordChange;
            });
        }
    }

    private void OnShellSsoCallbackReceived(object? sender, string code)
    {
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            _ = UiErrorGuard.RunAsync(() => _vm.CompleteSsoCallbackAsync(code), msg => ErrorText = msg, "SignInPage.OnShellSsoCallbackReceived");
        });
    }

    private void OnShellDeepLinkFailed(object? sender, string reason)
    {
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            BannerText = string.Empty;
            ErrorText = reason ?? string.Empty;
        });
    }

    private void OnSignedIn(object? sender, SessionResponse session)
    {
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            _ = UiErrorGuard.RunAsync(async () =>
            {
                SignInPasswordBox.Password = string.Empty;
                InvitePasswordBox.Password = string.Empty;
                InviteConfirmPasswordBox.Password = string.Empty;
                await _shellVm.ApplySessionAsync(session);
            }, msg => ErrorText = msg, "SignInPage.OnSignedIn");
        });
    }

    private void OnSsoLaunchRequested(object? sender, string url)
    {
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            _ = UiErrorGuard.RunAsync(async () =>
            {
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                {
                    await Launcher.LaunchUriAsync(uri);
                    BannerText = "Finish signing in in your browser to return to DoorKing Gate Manager.";
                }
            }, msg => ErrorText = msg, "SignInPage.OnSsoLaunchRequested");
        });
    }

    private void OnForcedPasswordChanged(object? sender, EventArgs e)
    {
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            _ = UiErrorGuard.RunAsync(async () =>
            {
                ForcedCurrentPasswordBox.Password = string.Empty;
                ForcedNewPasswordBox.Password = string.Empty;
                ForcedConfirmPasswordBox.Password = string.Empty;
                await _shellVm.InitializeAsync();
            }, msg => ErrorText = msg, "SignInPage.OnForcedPasswordChanged");
        });
    }

    private void SyncFromVm()
    {
        if (!IsLoaded)
        {
            return;
        }

        if (!string.Equals(_serverUrl, _vm.ServerUrl, StringComparison.Ordinal))
        {
            _serverUrl = _vm.ServerUrl;
            OnPropertyChanged(nameof(ServerUrl));
        }

        if (!string.Equals(_username, _vm.Username, StringComparison.Ordinal))
        {
            _username = _vm.Username;
            OnPropertyChanged(nameof(Username));
        }

        PasswordAllowed = _vm.PasswordAllowed;
        IsInviteMode = _vm.IsInviteMode;
        IsBusy = IsForcedPasswordChangeMode ? _accountVm.IsBusy : _vm.IsBusy;
        ErrorText = (IsForcedPasswordChangeMode ? _accountVm.ErrorMessage : _vm.ErrorMessage) ?? string.Empty;

        InviteSummaryText = string.IsNullOrWhiteSpace(_vm.InviteEmail)
            ? $"You have been invited as {_vm.InviteUsername} on {_vm.ServerUrl}."
            : $"You have been invited as {_vm.InviteUsername} ({_vm.InviteEmail}) on {_vm.ServerUrl}.";

        UiDispatcherHelper.SyncCollection(SsoProviderItems, _vm.Snapshot(_vm.SsoProviders));
    }

    private async void OnCheckServerClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            BannerText = string.Empty;
            await _vm.LoadServerInfoAsync();
        }, msg => ErrorText = msg, "SignInPage.OnCheckServerClick");
    }

    private void OnSignInPasswordChanged(object sender, RoutedEventArgs e)
    {
        _vm.Password = SignInPasswordBox.Password;
    }

    private async void OnSignInPasswordKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && !IsBusy)
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                _vm.Password = SignInPasswordBox.Password;
                await _vm.SignInAsync();
            }, msg => ErrorText = msg, "SignInPage.OnSignInPasswordKeyDown");
        }
    }

    private async void OnSignInClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            BannerText = string.Empty;
            _vm.Password = SignInPasswordBox.Password;
            await _vm.SignInAsync();
        }, msg => ErrorText = msg, "SignInPage.OnSignInClick");
    }

    private async void OnSsoProviderClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string providerId })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                BannerText = string.Empty;
                await _vm.StartSsoAsync(providerId);
            }, msg => ErrorText = msg, "SignInPage.OnSsoProviderClick");
        }
    }

    private async void OnAcceptInviteClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            BannerText = string.Empty;
            var password = InvitePasswordBox.Password;
            var confirm = InviteConfirmPasswordBox.Password;

            if (string.IsNullOrWhiteSpace(password) || password.Length < 12)
            {
                ErrorText = "Password must be at least 12 characters.";
                return;
            }

            if (!string.Equals(password, confirm, StringComparison.Ordinal))
            {
                ErrorText = "Passwords do not match.";
                return;
            }

            _vm.Password = password;
            await _vm.AcceptInviteAsync();
        }, msg => ErrorText = msg, "SignInPage.OnAcceptInviteClick");
    }

    private void OnCancelInviteClick(object sender, RoutedEventArgs e)
    {
        _vm.IsInviteMode = false;
        _vm.InviteToken = string.Empty;
        _vm.ErrorMessage = null;
        InvitePasswordBox.Password = string.Empty;
        InviteConfirmPasswordBox.Password = string.Empty;
        SyncFromVm();
    }

    private async void OnForcedUpdatePasswordClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            _accountVm.CurrentPassword = ForcedCurrentPasswordBox.Password;
            _accountVm.NewPassword = ForcedNewPasswordBox.Password;
            _accountVm.ConfirmNewPassword = ForcedConfirmPasswordBox.Password;
            await _accountVm.ChangePasswordAsync();
        }, msg => ErrorText = msg, "SignInPage.OnForcedUpdatePasswordClick");
    }

    private async void OnForcedSignOutClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(() => _shellVm.SignOutAsync(), msg => ErrorText = msg, "SignInPage.OnForcedSignOutClick");
    }

    private void OnErrorInfoBarClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.ErrorMessage = null;
        _accountVm.ErrorMessage = null;
        ErrorText = string.Empty;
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
