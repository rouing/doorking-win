using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Doorking.Core.Auth;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;

namespace Doorking.WinUI.Views;

public sealed partial class SignInPage : Page, INotifyPropertyChanged
{
    private readonly AppShellViewModel _shellVm;
    private readonly SignInViewModel _vm;
    private readonly AccountSettingsViewModel _accountVm;
    private readonly DialogService _dialogService;
    private readonly UiCoalescer _vmCoalescer = new();
    private CancellationTokenSource? _lookupDebounceCts;
    private int _probeVersion;
    private string _lastProbedServerUrl = string.Empty;

    private string _serverUrl = string.Empty;
    private string _username = string.Empty;
    private string _setupCode = string.Empty;
    private string _setupUsername = string.Empty;
    private string _setupEmail = string.Empty;
    private bool _passwordAllowed = true;
    private bool _isSsoRequired;
    private bool _showPasswordForm = true;
    private bool _emailEnabled;
    private bool _serverRequiresSetup;
    private bool _isInviteMode;
    private bool _inviteAllowSocialLogin;
    private bool _isForcedPasswordChangeMode;
    private bool _isLocalBusy;
    private bool _isBusy;
    private string _errorText = string.Empty;
    private string _bannerText = string.Empty;
    private string _inviteSummaryText = string.Empty;
    private Uri? _brandingLogoUri;
    private ImageSource? _brandingLogoSource;
    private bool _brandingLogoFailed;
    private bool _brandingIsBanner;
    private string _brandingTitle = "DoorKing Gate Manager";

    public SignInPage()
    {
        var services = App.CurrentApp.Services;
        _shellVm = services.GetRequiredService<AppShellViewModel>();
        _vm = services.GetRequiredService<SignInViewModel>();
        _accountVm = services.GetRequiredService<AccountSettingsViewModel>();
        _dialogService = services.GetRequiredService<DialogService>();

        InitializeComponent();
        Loaded += OnPageLoaded;

        if (XamlHelpers.TryResolveAssetUri("Square150x150Logo.png", ProtocolRegistrationService.IsPackaged()) is { } logoUri)
        {
            SignInLogoImage.Source = new BitmapImage(logoUri);
        }

        _serverUrl = _vm.ServerUrl;
        _username = _vm.Username;
        _passwordAllowed = _vm.PasswordAllowed;
        _isSsoRequired = _vm.IsSsoRequired;
        _showPasswordForm = _vm.ShowPasswordForm;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public RangeObservableCollection<SsoProviderInfo> EffectiveSsoProviderItems { get; } = [];

    public RangeObservableCollection<PublicSocialProviderInfo> SocialProviderItems { get; } = [];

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
                ScheduleBrandingLookup(safe);
            }
        }
    }

    public ImageSource? BrandingLogoSource
    {
        get => _brandingLogoSource;
        private set => SetField(ref _brandingLogoSource, value);
    }

    public double BrandingLogoMaxWidth => _brandingIsBanner ? 280.0 : 200.0;

    public double BrandingLogoMaxHeight => _brandingIsBanner ? 52.0 : 44.0;

    public bool ShowBrandingLogo => _brandingLogoUri is not null && !_brandingLogoFailed;

    public bool ShowDefaultAppLogo => !ShowBrandingLogo;

    public bool ShowBrandText =>
        BrandHelper.ShouldShowGateName(ShowBrandingLogo, _brandingIsBanner, _vm.ActiveBranding?.LogoMode);

    private bool IsDarkTheme => ActualTheme == ElementTheme.Dark;

    public string BrandingTitle
    {
        get => _brandingTitle;
        private set => SetField(ref _brandingTitle, value ?? "DoorKing Gate Manager");
    }

    public string SetupCode
    {
        get => _setupCode;
        set => SetField(ref _setupCode, value ?? string.Empty);
    }

    public string SetupUsername
    {
        get => _setupUsername;
        set => SetField(ref _setupUsername, value ?? string.Empty);
    }

    public string SetupEmail
    {
        get => _setupEmail;
        set => SetField(ref _setupEmail, value ?? string.Empty);
    }

    public bool PasswordAllowed
    {
        get => _passwordAllowed;
        private set => SetField(ref _passwordAllowed, value);
    }

    public bool IsSsoRequired
    {
        get => _isSsoRequired;
        private set
        {
            if (SetField(ref _isSsoRequired, value))
            {
                OnPropertyChanged(nameof(ShowRequiredSsoButtons));
                OnPropertyChanged(nameof(ShowOptionalSsoButtons));
            }
        }
    }

    public bool ShowPasswordForm
    {
        get => _showPasswordForm;
        private set => SetField(ref _showPasswordForm, value);
    }

    public bool ShowRequiredSsoButtons => IsSsoRequired && EffectiveSsoProviderItems.Count > 0;

    public bool ShowOptionalSsoButtons => !IsSsoRequired && EffectiveSsoProviderItems.Count > 0;

    public bool HasSocialProviders => SocialProviderItems.Count > 0;

    public bool InviteAllowSocialLogin
    {
        get => _inviteAllowSocialLogin;
        private set
        {
            if (SetField(ref _inviteAllowSocialLogin, value))
            {
                OnPropertyChanged(nameof(ShowInviteSocialButtons));
            }
        }
    }

    public bool ShowInviteSocialButtons => InviteAllowSocialLogin && SocialProviderItems.Count > 0;

    public bool EmailEnabled
    {
        get => _emailEnabled;
        private set => SetField(ref _emailEnabled, value);
    }

    public bool ServerRequiresSetup
    {
        get => _serverRequiresSetup;
        private set
        {
            if (SetField(ref _serverRequiresSetup, value))
            {
                OnPropertyChanged(nameof(IsFirstSetupMode));
                OnPropertyChanged(nameof(IsStandardSignInMode));
            }
        }
    }

    public bool IsInviteMode
    {
        get => _isInviteMode;
        private set
        {
            if (SetField(ref _isInviteMode, value))
            {
                OnPropertyChanged(nameof(IsServerUrlVisible));
                OnPropertyChanged(nameof(IsFirstSetupMode));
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
                OnPropertyChanged(nameof(IsServerUrlVisible));
                OnPropertyChanged(nameof(IsFirstSetupMode));
                OnPropertyChanged(nameof(IsStandardSignInMode));
            }
        }
    }

    public bool IsServerUrlVisible => !IsInviteMode && !IsForcedPasswordChangeMode;

    public bool IsFirstSetupMode => ServerRequiresSetup && !IsInviteMode && !IsForcedPasswordChangeMode;

    public bool IsStandardSignInMode => !ServerRequiresSetup && !IsInviteMode && !IsForcedPasswordChangeMode;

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
            _vm.EffectiveSsoProviders.CollectionChanged += OnEffectiveSsoProvidersChanged;
            _vm.SocialProviders.CollectionChanged += OnSocialProvidersChanged;
            _vm.SignedIn += OnSignedIn;
            _vm.SsoLaunchRequested += OnSsoLaunchRequested;
            _vm.SocialLaunchRequested += OnSsoLaunchRequested;
            _accountVm.PropertyChanged += OnAccountVmPropertyChanged;
            _accountVm.PasswordChanged += OnForcedPasswordChanged;
            _shellVm.SsoCallbackReceived += OnShellSsoCallbackReceived;
            _shellVm.DeepLinkFailed += OnShellDeepLinkFailed;
            _shellVm.ServerConfigured += OnShellServerConfigured;
            _shellVm.PropertyChanged += OnShellPropertyChanged;
            ActualThemeChanged += OnActualThemeChanged;

            IsForcedPasswordChangeMode = e.Parameter is AppScreen screen && screen == AppScreen.ForcedPasswordChange;
            SyncFromVm();

            if (!IsForcedPasswordChangeMode)
            {
                var openedInvite = await TryLoadPendingInviteAsync();
                var appliedConfigure = await TryApplyPendingConfiguredServerAsync();
                if (!openedInvite && !appliedConfigure && !string.IsNullOrWhiteSpace(_vm.ServerUrl))
                {
                    await ProbeServerAndSyncAsync();
                }
            }
        }, msg => ErrorText = msg, "SignInPage.OnNavigatedTo");
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        CancelBrandingLookupDebounce();
        _vm.PropertyChanged -= OnSignInVmPropertyChanged;
        _vm.EffectiveSsoProviders.CollectionChanged -= OnEffectiveSsoProvidersChanged;
        _vm.SocialProviders.CollectionChanged -= OnSocialProvidersChanged;
        _vm.SignedIn -= OnSignedIn;
        _vm.SsoLaunchRequested -= OnSsoLaunchRequested;
        _vm.SocialLaunchRequested -= OnSsoLaunchRequested;
        _accountVm.PropertyChanged -= OnAccountVmPropertyChanged;
        _accountVm.PasswordChanged -= OnForcedPasswordChanged;
        _shellVm.SsoCallbackReceived -= OnShellSsoCallbackReceived;
        _shellVm.DeepLinkFailed -= OnShellDeepLinkFailed;
        _shellVm.ServerConfigured -= OnShellServerConfigured;
        _shellVm.PropertyChanged -= OnShellPropertyChanged;
        ActualThemeChanged -= OnActualThemeChanged;
        base.OnNavigatedFrom(e);
    }

    private async Task<bool> TryLoadPendingInviteAsync()
    {
        var server = _shellVm.PendingInviteServerUrl;
        var token = _shellVm.PendingInviteToken;
        if (string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        _shellVm.PendingInviteServerUrl = null;
        _shellVm.PendingInviteToken = null;

        // A lookup or probe for the earlier server must not run for this one.
        CancelBrandingLookupDebounce();
        _probeVersion++;
        ClearSecrets();
        await _vm.LoadInviteAsync(server, token);
        return true;
    }

    private async Task<bool> TryApplyPendingConfiguredServerAsync()
    {
        var configuredServer = _shellVm.PendingServerUrl;
        if (string.IsNullOrWhiteSpace(configuredServer))
        {
            return false;
        }

        _shellVm.PendingServerUrl = null;
        ClearSecrets();
        _vm.ApplyConfiguredServer(configuredServer);
        BannerText = $"Server configured: {ServerUrlHelper.GetDisplayHost(configuredServer)}.";
        SyncFromVm();
        await ProbeServerAndSyncAsync();
        return true;
    }

    private void ClearSecrets()
    {
        SetupCode = string.Empty;
        SignInPasswordBox.Password = string.Empty;
        InvitePasswordBox.Password = string.Empty;
        InviteConfirmPasswordBox.Password = string.Empty;
        SetupPasswordBox.Password = string.Empty;
        SetupConfirmPasswordBox.Password = string.Empty;
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        SyncFromVm();
    }

    private void OnSignInVmPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        _vmCoalescer.Request(DispatcherQueue, SyncFromVm, "SignInPage.SyncFromVm");

    private void OnEffectiveSsoProvidersChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        _vmCoalescer.Request(DispatcherQueue, SyncFromVm, "SignInPage.SyncFromVm");

    private void OnSocialProvidersChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        _vmCoalescer.Request(DispatcherQueue, SyncFromVm, "SignInPage.SyncFromVm");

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
                _ = UiErrorGuard.RunAsync(
                    async () => { _ = await TryLoadPendingInviteAsync(); },
                    msg => ErrorText = msg,
                    "SignInPage.OnShellPropertyChanged");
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

    private void OnShellServerConfigured(object? sender, string serverUrl)
    {
        _ = serverUrl;
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            _ = UiErrorGuard.RunAsync(
                async () => { _ = await TryApplyPendingConfiguredServerAsync(); },
                msg => ErrorText = msg,
                "SignInPage.OnShellServerConfigured");
        });
    }

    private void OnSignedIn(object? sender, SessionResponse session)
    {
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            _ = UiErrorGuard.RunAsync(async () =>
            {
                ClearSecrets();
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
        ServerRequiresSetup = _vm.ServerRequiresSetup;
        EmailEnabled = _vm.EmailEnabled;
        IsSsoRequired = _vm.IsSsoRequired;
        ShowPasswordForm = _vm.ShowPasswordForm;
        IsInviteMode = _vm.IsInviteMode;
        InviteAllowSocialLogin = _vm.AllowSocialLogin;
        IsBusy = _isLocalBusy || (IsForcedPasswordChangeMode ? _accountVm.IsBusy : _vm.IsBusy);
        var vmError = IsForcedPasswordChangeMode ? _accountVm.ErrorMessage : _vm.ErrorMessage;
        if (!string.IsNullOrWhiteSpace(vmError))
        {
            ErrorText = vmError;
        }
        else if (!_isLocalBusy)
        {
            ErrorText = string.Empty;
        }

        InviteSummaryText = string.IsNullOrWhiteSpace(_vm.InviteEmail)
            ? $"You have been invited as {_vm.InviteUsername} on {_vm.ServerUrl}."
            : $"You have been invited as {_vm.InviteUsername} ({_vm.InviteEmail}) on {_vm.ServerUrl}.";

        SyncBrandingFromVm();
        UiDispatcherHelper.SyncCollection(EffectiveSsoProviderItems, _vm.Snapshot(_vm.EffectiveSsoProviders));
        UiDispatcherHelper.SyncCollection(SocialProviderItems, _vm.Snapshot(_vm.SocialProviders));
        OnPropertyChanged(nameof(ShowRequiredSsoButtons));
        OnPropertyChanged(nameof(ShowOptionalSsoButtons));
        OnPropertyChanged(nameof(HasSocialProviders));
        OnPropertyChanged(nameof(ShowInviteSocialButtons));
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args) =>
        SyncBrandingFromVm();

    private void SyncBrandingFromVm()
    {
        BrandingTitle = _vm.BrandingTitle;

        var resolved = _vm.ResolveBrandingAsset(IsDarkTheme);
        var nextUri = resolved.Uri;
        var nextIsBanner = resolved.IsBanner;
        if (!Equals(_brandingLogoUri, nextUri))
        {
            _brandingLogoUri = nextUri;
            _brandingLogoFailed = false;
            BrandingLogoSource = nextUri is null ? null : new BitmapImage(nextUri);
        }

        if (_brandingIsBanner != nextIsBanner)
        {
            _brandingIsBanner = nextIsBanner;
            OnPropertyChanged(nameof(BrandingLogoMaxWidth));
            OnPropertyChanged(nameof(BrandingLogoMaxHeight));
        }

        OnPropertyChanged(nameof(ShowBrandingLogo));
        OnPropertyChanged(nameof(ShowDefaultAppLogo));
        OnPropertyChanged(nameof(ShowBrandText));
    }

    private void OnBrandingLogoImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!_brandingLogoFailed)
        {
            _brandingLogoFailed = true;
            OnPropertyChanged(nameof(ShowBrandingLogo));
            OnPropertyChanged(nameof(ShowDefaultAppLogo));
            OnPropertyChanged(nameof(ShowBrandText));
        }
    }

    private void CancelBrandingLookupDebounce()
    {
        var previous = Interlocked.Exchange(ref _lookupDebounceCts, null);
        if (previous is not null)
        {
            try
            {
                previous.Cancel();
            }
            catch
            {
                // Ignore already-cancelled CTS.
            }

            previous.Dispose();
        }
    }

    private void ScheduleBrandingLookup(string identifier)
    {
        CancelBrandingLookupDebounce();

        if (IsInviteMode || IsForcedPasswordChangeMode || ServerRequiresSetup)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(identifier))
        {
            SyncFromVm();
            return;
        }

        var cts = new CancellationTokenSource();
        _lookupDebounceCts = cts;
        var token = cts.Token;

        _ = UiErrorGuard.RunAsync(async () =>
        {
            try
            {
                await Task.Delay(450, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (token.IsCancellationRequested || !IsLoaded)
            {
                return;
            }

            await _vm.LookupAuthAsync(identifier, token);
        }, context: "SignInPage.ScheduleBrandingLookup");
    }

    private async Task ProbeServerAndSyncAsync()
    {
        CancelBrandingLookupDebounce();
        var probeVersion = ++_probeVersion;
        var gateSlug = _shellVm.PendingGateSlug;
        await _vm.LoadServerInfoAsync(gateSlug);
        if (probeVersion != _probeVersion)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(_vm.ErrorMessage))
        {
            SyncFromVm();
            return;
        }

        var probe = await _shellVm.ProbeServerAsync(_vm.ServerUrl);
        if (probeVersion != _probeVersion)
        {
            return;
        }

        _lastProbedServerUrl = _vm.ServerUrl;
        _vm.ApplyServerProbe(probe);
        SyncFromVm();
    }

    private async void OnCheckServerClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            BannerText = string.Empty;
            ErrorText = string.Empty;

            var normalized = ServerUrlHelper.NormalizeServerUrl(ServerUrl);
            if (!string.IsNullOrWhiteSpace(_lastProbedServerUrl)
                && !ServerUrlHelper.OriginsMatch(_lastProbedServerUrl, normalized))
            {
                _shellVm.ClearPendingGateSlug();
                _vm.ClearBranding();
            }

            await ProbeServerAndSyncAsync();
        }, msg => ErrorText = msg, "SignInPage.OnCheckServerClick");
    }

    private async void OnFirstSetupSubmitClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            BannerText = string.Empty;
            ErrorText = string.Empty;

            var code = SetupCode.Trim();
            var username = SetupUsername.Trim();
            var email = SetupEmail.Trim();
            var password = SetupPasswordBox.Password;
            var confirm = SetupConfirmPasswordBox.Password;

            if (string.IsNullOrWhiteSpace(code))
            {
                ErrorText = "Setup code is required.";
                return;
            }

            if (string.IsNullOrWhiteSpace(username))
            {
                ErrorText = "Admin username is required.";
                return;
            }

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

            _isLocalBusy = true;
            IsBusy = true;
            try
            {
                var request = new FirstSetupRequest(
                    setupCode: code,
                    username: username,
                    password: password,
                    email: string.IsNullOrWhiteSpace(email) ? null : email);
                await _shellVm.CompleteFirstSetupAsync(ServerUrl, request);
                ClearSecrets();
                _vm.ServerRequiresSetup = false;
            }
            finally
            {
                _isLocalBusy = false;
                SyncFromVm();
            }
        }, msg => ErrorText = msg, "SignInPage.OnFirstSetupSubmitClick");
    }

    private async void OnForgotPasswordClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            BannerText = string.Empty;
            ErrorText = string.Empty;

            var serverUrl = ServerUrl;
            var identifierBox = new TextBox
            {
                Header = "Username or confirmed email",
                PlaceholderText = "Enter your username or email address",
                Text = Username.Trim(),
            };
            AutomationProperties.SetAutomationId(identifierBox, "ForgotPasswordIdentifierTextBox");

            var panel = new StackPanel { Spacing = 12, MinWidth = 360 };
            panel.Children.Add(new TextBlock
            {
                Text = "Enter your username or confirmed email address and we will send a password reset link if the account exists.",
                TextWrapping = TextWrapping.Wrap,
            });
            panel.Children.Add(identifierBox);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Reset Password",
                        Content = panel,
                        PrimaryButtonText = "Send Reset Link",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "ForgotPasswordDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            var identifier = identifierBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(identifier))
            {
                ErrorText = "Enter your username or confirmed email address.";
                return;
            }

            _isLocalBusy = true;
            IsBusy = true;
            try
            {
                var reply = await _shellVm.RequestPasswordResetAsync(serverUrl, identifier);
                BannerText = !string.IsNullOrWhiteSpace(reply.Message)
                    ? reply.Message
                    : "If that account exists and has a confirmed email, a reset link is on its way.";
            }
            finally
            {
                _isLocalBusy = false;
                SyncFromVm();
            }
        }, msg => ErrorText = msg, "SignInPage.OnForgotPasswordClick");
    }

    private async void OnSignInWithPasskeyClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            BannerText = string.Empty;
            ErrorText = string.Empty;

            var normalized = ServerUrlHelper.NormalizeServerUrl(ServerUrl);
            if (!ServerUrlHelper.TryParseServerUri(normalized, out _))
            {
                ErrorText = "Enter a valid server URL first.";
                return;
            }

            if (!WebAuthnService.IsAvailable())
            {
                ErrorText = "Windows Hello / Passkeys are not available on this device. Sign in with password or SSO instead.";
                return;
            }

            var origin = WebAuthnPayloadHelper.NormalizeOrigin(normalized);

            _isLocalBusy = true;
            IsBusy = true;
            try
            {
                var options = await _shellVm.GetPasskeyLoginOptionsAsync(normalized);
                var hwnd = WebAuthnService.GetMainWindowHandle();
                var assertion = await WebAuthnService.GetAssertionAsync(hwnd, origin, options);
                await _shellVm.CompletePasskeySignInAsync(normalized, assertion);
            }
            catch (WebAuthnException ex) when (ex.IsCancelled)
            {
                ErrorText = "Passkey sign-in was cancelled.";
            }
            catch (WebAuthnException ex)
            {
                ErrorText = ex.Message;
            }
            finally
            {
                _isLocalBusy = false;
                SyncFromVm();
            }
        }, msg => ErrorText = msg, "SignInPage.OnSignInWithPasskeyClick");
    }

    private async void OnPrivacyPolicyClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            ErrorText = string.Empty;
            var uri = _shellVm.GetPrivacyPolicyUri(ServerUrl);
            await Launcher.LaunchUriAsync(uri);
        }, msg => ErrorText = msg, "SignInPage.OnPrivacyPolicyClick");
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

    private async void OnSocialSignInClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string providerId })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                BannerText = string.Empty;
                _ = await _vm.StartSocialSignInAsync(providerId);
            }, msg => ErrorText = msg, "SignInPage.OnSocialSignInClick");
        }
    }

    private async void OnSocialInviteClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string providerId })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                BannerText = string.Empty;
                _ = await _vm.StartSocialInviteAsync(providerId, _vm.InviteToken);
            }, msg => ErrorText = msg, "SignInPage.OnSocialInviteClick");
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

    private async void OnCancelInviteClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            _vm.IsInviteMode = false;
            _vm.InviteToken = string.Empty;
            _vm.ErrorMessage = null;
            ClearSecrets();
            SyncFromVm();

            // The invite did not ask what else this server supports.
            await ProbeServerAndSyncAsync();
        }, msg => ErrorText = msg, "SignInPage.OnCancelInviteClick");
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
