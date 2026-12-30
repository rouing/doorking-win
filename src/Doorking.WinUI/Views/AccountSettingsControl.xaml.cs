using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Doorking.Core.Auth;
using Doorking.Core.Models;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Doorking.WinUI.Views;

public sealed class PortalRelayToggleItem : IEquatable<PortalRelayToggleItem>
{
    public PortalRelayToggleItem(string gatePhone, int relay, string label, bool isShown)
    {
        GatePhone = gatePhone;
        Relay = relay;
        Label = label;
        IsShown = isShown;
    }

    public string GatePhone { get; }
    public int Relay { get; }
    public string Label { get; }
    public bool IsShown { get; }

    public bool Equals(PortalRelayToggleItem? other) =>
        other is not null
        && string.Equals(GatePhone, other.GatePhone, StringComparison.Ordinal)
        && Relay == other.Relay
        && string.Equals(Label, other.Label, StringComparison.Ordinal)
        && IsShown == other.IsShown;

    public override bool Equals(object? obj) => Equals(obj as PortalRelayToggleItem);

    public override int GetHashCode() => HashCode.Combine(GatePhone, Relay, Label, IsShown);
}

public sealed class PortalGateRelaysGroupItem : IEquatable<PortalGateRelaysGroupItem>
{
    public PortalGateRelaysGroupItem(string gatePhone, string gateTitle, IReadOnlyList<PortalRelayToggleItem> relays)
    {
        GatePhone = gatePhone;
        GateTitle = gateTitle;
        Relays = relays;
    }

    public string GatePhone { get; }
    public string GateTitle { get; }
    public IReadOnlyList<PortalRelayToggleItem> Relays { get; }

    public bool Equals(PortalGateRelaysGroupItem? other) =>
        other is not null
        && string.Equals(GatePhone, other.GatePhone, StringComparison.Ordinal)
        && string.Equals(GateTitle, other.GateTitle, StringComparison.Ordinal)
        && Relays.SequenceEqual(other.Relays);

    public override bool Equals(object? obj) => Equals(obj as PortalGateRelaysGroupItem);

    public override int GetHashCode() => HashCode.Combine(GatePhone, GateTitle, Relays.Count);
}

public sealed partial class AccountSettingsControl : UserControl, INotifyPropertyChanged
{
    [Flags]
    private enum SyncFlags
    {
        None = 0,
        Status = 1 << 0,
        Profile = 1 << 1,
        NotifyAccess = 1 << 2,
        Preferences = 1 << 3,
        PasskeyApproval = 1 << 4,
        AlertPrefs = 1 << 5,
        PortalRelays = 1 << 6,
        PushSubscriptions = 1 << 7,
        FcmTokens = 1 << 8,
        SsoIdentities = 1 << 9,
        Passkeys = 1 << 10,
        BiometricKeys = 1 << 11,
        AiClients = 1 << 12,
        SocialAccounts = 1 << 13,
        ShareInvites = 1 << 14,
        All = Status | Profile | NotifyAccess | Preferences | PasskeyApproval
            | AlertPrefs | PortalRelays | PushSubscriptions | FcmTokens
            | SsoIdentities | Passkeys | BiometricKeys | AiClients | SocialAccounts
            | ShareInvites,
    }

    public static readonly DependencyProperty IsResidentModeProperty = DependencyProperty.Register(
        nameof(IsResidentMode),
        typeof(bool),
        typeof(AccountSettingsControl),
        new PropertyMetadata(false, OnIsResidentModeChanged));

    private readonly AppShellViewModel _shellVm;
    private readonly AccountSettingsViewModel _vm;
    private readonly DialogService _dialogService;

    private int _syncQueued;
    private int _pendingSyncFlags;

    private bool _isInitializing;
    private bool _isBusy;
    private string _profileUsername = "Account";
    private string _profileSubtitle = "Loading profile...";
    private string _emailInput = string.Empty;
    private string _lastSyncedEmail = string.Empty;
    private string _pendingEmail = string.Empty;
    private string _phoneInput = string.Empty;
    private string _lastSyncedPhone = string.Empty;
    private bool _notifyAccess = true;
    private int _selectedThemeIndex;
    private bool _windowsHelloLockEnabled;
    private bool _isWindowsHelloAvailable;
    private string _windowsHelloDescription = "Require Windows Hello verification when launching DoorKing Gate Manager.";
    private string _passkeyApprovalCodeText = string.Empty;
    private string _passkeyApprovalExpiryText = string.Empty;
    private string _errorText = string.Empty;
    private string _bannerText = string.Empty;

    public AccountSettingsControl()
    {
        var services = App.CurrentApp.Services;
        _shellVm = services.GetRequiredService<AppShellViewModel>();
        _vm = services.GetRequiredService<AccountSettingsViewModel>();
        _dialogService = services.GetRequiredService<DialogService>();

        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public bool IsResidentMode
    {
        get => (bool)GetValue(IsResidentModeProperty);
        set => SetValue(IsResidentModeProperty, value);
    }

    public bool ShowStaffOnlySections =>
        !IsResidentMode && !AccountSecurityLocked && _shellVm.Session?.IsResidentOnly != true;

    public bool HasHiddenStaffGates =>
        _vm.HasHiddenStaffGates || _shellVm.Session?.HasHiddenStaffGates == true;

    public bool AccountSecurityLocked =>
        _vm.AccountSecurityLocked || _shellVm.Session?.AccountSecurityLocked == true;

    public bool CanEditAccountSecurity => !AccountSecurityLocked;

    public bool CanEditEmail => !IsBusy && !AccountSecurityLocked;

    public bool ShowSocialSection =>
        _vm.SocialEnabled
        || SocialIdentityItems.Count > 0
        || !string.IsNullOrWhiteSpace(_vm.SocialLockReason);

    public bool ShowLinkSocialProviders =>
        _vm.CanLinkSocial && SocialProviderItems.Count > 0;

    public string SocialLockReasonText => _vm.SocialLockReason ?? string.Empty;

    public bool HasSocialLockReason => !string.IsNullOrWhiteSpace(_vm.SocialLockReason);

    public string PasskeyApprovalCodeText
    {
        get => _passkeyApprovalCodeText;
        private set
        {
            if (SetField(ref _passkeyApprovalCodeText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasPasskeyApprovalCode));
            }
        }
    }

    public bool HasPasskeyApprovalCode => !string.IsNullOrWhiteSpace(PasskeyApprovalCodeText);

    public string PasskeyApprovalExpiryText
    {
        get => _passkeyApprovalExpiryText;
        private set => SetField(ref _passkeyApprovalExpiryText, value ?? string.Empty);
    }

    private static void OnIsResidentModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AccountSettingsControl control)
        {
            control.OnPropertyChanged(nameof(ShowStaffOnlySections));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<PasskeyInfoDto> PasskeyItems { get; } = [];
    public ObservableCollection<BiometricKeyInfoDto> BiometricKeyItems { get; } = [];
    public ObservableCollection<AiClientSessionDto> AiClientItems { get; } = [];
    public ObservableCollection<PortalGateRelaysGroupItem> PortalRelayGroups { get; } = [];
    public ObservableCollection<SsoIdentityInfoDto> SsoIdentityItems { get; } = [];
    public ObservableCollection<SocialIdentityInfo> SocialIdentityItems { get; } = [];
    public ObservableCollection<PublicSocialProviderInfo> SocialProviderItems { get; } = [];
    public ObservableCollection<PushSubscriptionInfoDto> PushSubscriptionItems { get; } = [];
    public ObservableCollection<FcmTokenInfoDto> FcmTokenItems { get; } = [];
    public ObservableCollection<AlertPrefRow> AlertPrefItems { get; } = [];
    public ObservableCollection<GateShareInvite> MyShareInviteItems { get; } = [];

    public string EmailInput
    {
        get => _emailInput;
        set => SetField(ref _emailInput, value ?? string.Empty);
    }

    public bool HasPendingEmail => !string.IsNullOrWhiteSpace(_pendingEmail);

    public string PendingEmailBadgeText =>
        string.IsNullOrWhiteSpace(_pendingEmail) ? string.Empty : $"Pending verification: {_pendingEmail}";

    public string PhoneInput
    {
        get => _phoneInput;
        set => SetField(ref _phoneInput, value ?? string.Empty);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanEditEmail));
            }
        }
    }

    public string ProfileUsername
    {
        get => _profileUsername;
        private set => SetField(ref _profileUsername, value ?? string.Empty);
    }

    public string ProfileSubtitle
    {
        get => _profileSubtitle;
        private set => SetField(ref _profileSubtitle, value ?? string.Empty);
    }

    public int SelectedThemeIndex
    {
        get => _selectedThemeIndex;
        set => SetField(ref _selectedThemeIndex, value);
    }

    public bool WindowsHelloLockEnabled
    {
        get => _windowsHelloLockEnabled;
        set => SetField(ref _windowsHelloLockEnabled, value);
    }

    public bool IsWindowsHelloAvailable
    {
        get => _isWindowsHelloAvailable;
        private set => SetField(ref _isWindowsHelloAvailable, value);
    }

    public string WindowsHelloDescription
    {
        get => _windowsHelloDescription;
        private set => SetField(ref _windowsHelloDescription, value ?? string.Empty);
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

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            _vm.PropertyChanged += OnVmPropertyChanged;
            _vm.PasswordChanged += OnPasswordChanged;
            _shellVm.PropertyChanged += OnShellVmPropertyChanged;
            _shellVm.SocialLinkCompleted += OnShellSocialLinkCompleted;
            _vm.AlertPrefRows.CollectionChanged += OnAlertPrefRowsCollectionChanged;
            _vm.PortalRelays.CollectionChanged += OnPortalRelaysCollectionChanged;
            _vm.PushSubscriptions.CollectionChanged += OnPushSubscriptionsCollectionChanged;
            _vm.FcmTokens.CollectionChanged += OnFcmTokensCollectionChanged;
            _vm.SsoIdentities.CollectionChanged += OnSsoIdentitiesCollectionChanged;
            _vm.SocialIdentities.CollectionChanged += OnSocialIdentitiesCollectionChanged;
            _vm.SocialProviders.CollectionChanged += OnSocialProvidersCollectionChanged;
            _vm.Passkeys.CollectionChanged += OnPasskeysCollectionChanged;
            _vm.BiometricKeys.CollectionChanged += OnBiometricKeysCollectionChanged;
            _vm.AiClients.CollectionChanged += OnAiClientsCollectionChanged;
            _vm.MyShareInvites.CollectionChanged += OnMyShareInvitesCollectionChanged;

            await CheckWindowsHelloCapabilitiesAsync();
            await _vm.LoadAsync();
            ApplySync(SyncFlags.All);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnLoaded");
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.PasswordChanged -= OnPasswordChanged;
        _shellVm.PropertyChanged -= OnShellVmPropertyChanged;
        _shellVm.SocialLinkCompleted -= OnShellSocialLinkCompleted;
        _vm.AlertPrefRows.CollectionChanged -= OnAlertPrefRowsCollectionChanged;
        _vm.PortalRelays.CollectionChanged -= OnPortalRelaysCollectionChanged;
        _vm.PushSubscriptions.CollectionChanged -= OnPushSubscriptionsCollectionChanged;
        _vm.FcmTokens.CollectionChanged -= OnFcmTokensCollectionChanged;
        _vm.SsoIdentities.CollectionChanged -= OnSsoIdentitiesCollectionChanged;
        _vm.SocialIdentities.CollectionChanged -= OnSocialIdentitiesCollectionChanged;
        _vm.SocialProviders.CollectionChanged -= OnSocialProvidersCollectionChanged;
        _vm.Passkeys.CollectionChanged -= OnPasskeysCollectionChanged;
        _vm.BiometricKeys.CollectionChanged -= OnBiometricKeysCollectionChanged;
        _vm.AiClients.CollectionChanged -= OnAiClientsCollectionChanged;
        _vm.MyShareInvites.CollectionChanged -= OnMyShareInvitesCollectionChanged;
        Interlocked.Exchange(ref _syncQueued, 0);
        Interlocked.Exchange(ref _pendingSyncFlags, 0);
    }

    private void OnAlertPrefRowsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.AlertPrefs);

    private void OnPortalRelaysCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.PortalRelays);

    private void OnPushSubscriptionsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.PushSubscriptions);

    private void OnFcmTokensCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.FcmTokens);

    private void OnSsoIdentitiesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.SsoIdentities);

    private void OnSocialIdentitiesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.SocialAccounts);

    private void OnSocialProvidersCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.SocialAccounts);

    private void OnPasskeysCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.Passkeys);

    private void OnBiometricKeysCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.BiometricKeys);

    private void OnAiClientsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.AiClients);

    private void OnMyShareInvitesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.ShareInvites);

    private void OnShellVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppShellViewModel.Session))
        {
            UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
            {
                if (IsLoaded)
                {
                    _vm.ApplySession(_shellVm.Session);
                    NotifySocialAndSecurityProperties();
                }
            }, "AccountSettingsControl.OnShellVmPropertyChanged");
        }
    }

    private void OnShellSocialLinkCompleted(string? linkedProvider, string? errorMessage)
    {
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            if (!IsLoaded)
            {
                return;
            }

            _ = UiErrorGuard.RunAsync(async () =>
            {
                await _vm.HandleSocialLinkCompletedAsync(linkedProvider, errorMessage);
                ApplySync(SyncFlags.Status | SyncFlags.SocialAccounts);
            }, msg => ErrorText = msg, "AccountSettingsControl.OnShellSocialLinkCompleted");
        }, "AccountSettingsControl.OnShellSocialLinkCompleted");
    }

    private async Task CheckWindowsHelloCapabilitiesAsync()
    {
        var available = await WindowsHelloService.IsAvailableAsync();
        var keySupported = await WindowsHelloService.IsKeyCredentialSupportedAsync();

        IsWindowsHelloAvailable = available;
        WindowsHelloDescription = available
            ? keySupported
                ? "Require Windows Hello verification when launching DoorKing Gate Manager (hardware key credentials supported)."
                : "Require Windows Hello verification when launching DoorKing Gate Manager."
            : "Windows Hello is not configured on this device. Set up a PIN or biometrics in Windows Settings.";
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var flags = e.PropertyName switch
        {
            nameof(AccountSettingsViewModel.IsLoading)
                or nameof(AccountSettingsViewModel.IsBusy)
                or nameof(AccountSettingsViewModel.ErrorMessage)
                or nameof(AccountSettingsViewModel.BannerMessage) => SyncFlags.Status,
            nameof(AccountSettingsViewModel.Profile)
                or nameof(AccountSettingsViewModel.Email)
                or nameof(AccountSettingsViewModel.PendingEmail)
                or nameof(AccountSettingsViewModel.Phone) => SyncFlags.Profile,
            nameof(AccountSettingsViewModel.NotifyAccess) => SyncFlags.NotifyAccess,
            nameof(AccountSettingsViewModel.SelectedTheme)
                or nameof(AccountSettingsViewModel.WindowsHelloLockEnabled) => SyncFlags.Preferences,
            nameof(AccountSettingsViewModel.PasskeyApprovalCode)
                or nameof(AccountSettingsViewModel.PasskeyApprovalExpiresAt)
                or nameof(AccountSettingsViewModel.PasskeyApprovalExpiresInSeconds) => SyncFlags.PasskeyApproval,
            nameof(AccountSettingsViewModel.AccountSecurityLocked)
                or nameof(AccountSettingsViewModel.HasHiddenStaffGates)
                or nameof(AccountSettingsViewModel.SocialEnabled)
                or nameof(AccountSettingsViewModel.CanLinkSocial)
                or nameof(AccountSettingsViewModel.SocialLockReason) => SyncFlags.SocialAccounts,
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
            UiDispatcherHelper.EnqueueOnUi(DispatcherQueue, DrainPendingSync, "AccountSettingsControl.DrainPendingSync");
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

    private void OnPasswordChanged(object? sender, EventArgs e)
    {
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            if (!IsLoaded)
            {
                return;
            }

            CurrentPasswordBox.Password = string.Empty;
            NewPasswordBox.Password = string.Empty;
            ConfirmPasswordBox.Password = string.Empty;
        }, "AccountSettingsControl.OnPasswordChanged");
    }

    private void ApplySync(SyncFlags flags)
    {
        if (!IsLoaded)
        {
            return;
        }

        _isInitializing = true;
        try
        {
            if ((flags & SyncFlags.Status) != 0)
            {
                IsBusy = _vm.IsLoading || _vm.IsBusy;
                ErrorText = _vm.ErrorMessage ?? string.Empty;
                BannerText = _vm.BannerMessage ?? string.Empty;
            }

            if ((flags & SyncFlags.Profile) != 0)
            {
                if (_vm.Profile is { } profile)
                {
                    ProfileUsername = string.IsNullOrWhiteSpace(profile.Username) ? "Account" : profile.Username;
                    var parts = new List<string>();
                    if (!string.IsNullOrWhiteSpace(profile.Email))
                    {
                        parts.Add(profile.Email);
                    }

                    if (!string.IsNullOrWhiteSpace(profile.Phone))
                    {
                        parts.Add(profile.Phone);
                    }

                    ProfileSubtitle = parts.Count > 0 ? string.Join(" · ", parts) : "Signed in";

                    var serverEmail = !string.IsNullOrWhiteSpace(profile.PendingEmail) ? profile.PendingEmail : profile.Email ?? string.Empty;
                    if (string.Equals(_emailInput, _lastSyncedEmail, StringComparison.Ordinal))
                    {
                        EmailInput = serverEmail;
                    }

                    _lastSyncedEmail = serverEmail;

                    var pending = profile.PendingEmail ?? string.Empty;
                    if (!string.Equals(_pendingEmail, pending, StringComparison.Ordinal))
                    {
                        _pendingEmail = pending;
                        OnPropertyChanged(nameof(HasPendingEmail));
                        OnPropertyChanged(nameof(PendingEmailBadgeText));
                    }

                    var serverPhone = profile.Phone ?? string.Empty;
                    if (string.Equals(_phoneInput, _lastSyncedPhone, StringComparison.Ordinal))
                    {
                        PhoneInput = serverPhone;
                    }

                    _lastSyncedPhone = serverPhone;
                }

                OnPropertyChanged(nameof(ShowStaffOnlySections));
            }

            if ((flags & SyncFlags.NotifyAccess) != 0)
            {
                _notifyAccess = _vm.NotifyAccess;
                if (NotifyAccessToggleSwitch.IsOn != _notifyAccess)
                {
                    NotifyAccessToggleSwitch.IsOn = _notifyAccess;
                }
            }

            if ((flags & SyncFlags.AlertPrefs) != 0)
            {
                UiDispatcherHelper.SyncCollection(AlertPrefItems, _vm.Snapshot(_vm.AlertPrefRows));
            }

            if ((flags & SyncFlags.Preferences) != 0)
            {
                var themeIdx = _vm.SelectedTheme switch
                {
                    AppThemePreference.Light => 1,
                    AppThemePreference.Dark => 2,
                    _ => 0,
                };
                _selectedThemeIndex = themeIdx;
                if (ThemeComboBox.SelectedIndex != themeIdx)
                {
                    ThemeComboBox.SelectedIndex = themeIdx;
                }

                _windowsHelloLockEnabled = _vm.WindowsHelloLockEnabled;
                if (WindowsHelloToggleSwitch.IsOn != _windowsHelloLockEnabled)
                {
                    WindowsHelloToggleSwitch.IsOn = _windowsHelloLockEnabled;
                }
            }

            if ((flags & SyncFlags.Passkeys) != 0)
            {
                UiDispatcherHelper.SyncCollection(PasskeyItems, _vm.Snapshot(_vm.Passkeys));
            }

            if ((flags & SyncFlags.BiometricKeys) != 0)
            {
                UiDispatcherHelper.SyncCollection(BiometricKeyItems, _vm.Snapshot(_vm.BiometricKeys));
            }

            if ((flags & SyncFlags.AiClients) != 0)
            {
                UiDispatcherHelper.SyncCollection(AiClientItems, _vm.Snapshot(_vm.AiClients));
            }

            if ((flags & SyncFlags.SsoIdentities) != 0)
            {
                UiDispatcherHelper.SyncCollection(SsoIdentityItems, _vm.Snapshot(_vm.SsoIdentities));
            }

            if ((flags & SyncFlags.SocialAccounts) != 0)
            {
                UiDispatcherHelper.SyncCollection(SocialIdentityItems, _vm.Snapshot(_vm.SocialIdentities));
                UiDispatcherHelper.SyncCollection(SocialProviderItems, _vm.Snapshot(_vm.SocialProviders));
                NotifySocialAndSecurityProperties();
            }

            if ((flags & SyncFlags.PushSubscriptions) != 0)
            {
                UiDispatcherHelper.SyncCollection(PushSubscriptionItems, _vm.Snapshot(_vm.PushSubscriptions));
            }

            if ((flags & SyncFlags.FcmTokens) != 0)
            {
                UiDispatcherHelper.SyncCollection(FcmTokenItems, _vm.Snapshot(_vm.FcmTokens));
            }

            if ((flags & SyncFlags.ShareInvites) != 0)
            {
                UiDispatcherHelper.SyncCollection(MyShareInviteItems, _vm.Snapshot(_vm.MyShareInvites));
            }

            if ((flags & SyncFlags.PasskeyApproval) != 0)
            {
                PasskeyApprovalCodeText = _vm.PasskeyApprovalCode ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(_vm.PasskeyApprovalCode))
                {
                    var expiresLocal = XamlHelpers.FormatLocalDateTime(_vm.PasskeyApprovalExpiresAt);
                    if (!string.IsNullOrWhiteSpace(expiresLocal))
                    {
                        PasskeyApprovalExpiryText = $"Enter this code on your other device when adding a passkey. Expires at {expiresLocal}.";
                    }
                    else if (_vm.PasskeyApprovalExpiresInSeconds > 0)
                    {
                        var mins = Math.Max(1, (int)Math.Ceiling(_vm.PasskeyApprovalExpiresInSeconds / 60.0));
                        PasskeyApprovalExpiryText = string.Format(
                            CultureInfo.CurrentCulture,
                            "Enter this code on your other device when adding a passkey. Valid for {0} minute(s).",
                            mins);
                    }
                    else
                    {
                        PasskeyApprovalExpiryText = "Enter this code on your other device when adding a passkey.";
                    }
                }
                else
                {
                    PasskeyApprovalExpiryText = string.Empty;
                }
            }

            if ((flags & SyncFlags.PortalRelays) != 0)
            {
                var relayGroups = _vm.Snapshot(_vm.PortalRelays)
                    .Select(gate => new PortalGateRelaysGroupItem(
                        gate.Phone,
                        XamlHelpers.FormatGateDisplayName(gate.SiteName, gate.Phone),
                        gate.Relays
                            .Select(r => new PortalRelayToggleItem(
                                gate.Phone,
                                r.Relay,
                                XamlHelpers.FormatRelayLabel(r.Relay, r.Name),
                                !r.Hidden))
                            .ToList()))
                    .ToList();
                UiDispatcherHelper.SyncCollection(PortalRelayGroups, relayGroups);
            }
        }
        finally
        {
            _isInitializing = false;
        }
    }

    private async void OnSaveEmailClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var password = EmailChangePasswordBox.Password;
            await _vm.SaveEmailAsync(EmailInput, password);
            if (string.IsNullOrWhiteSpace(_vm.ErrorMessage))
            {
                EmailChangePasswordBox.Password = string.Empty;
                _lastSyncedEmail = EmailInput;
            }

            ApplySync(SyncFlags.Status | SyncFlags.Profile);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnSaveEmailClick");
    }

    private async void OnResendEmailVerificationClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.ResendEmailVerificationAsync();
            ApplySync(SyncFlags.Status);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnResendEmailVerificationClick");
    }

    private async void OnSavePhoneClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.SavePhoneAsync(PhoneInput);
            if (string.IsNullOrWhiteSpace(_vm.ErrorMessage))
            {
                _lastSyncedPhone = _vm.Phone;
                PhoneInput = _vm.Phone;
            }

            ApplySync(SyncFlags.Status | SyncFlags.Profile);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnSavePhoneClick");
    }

    private async void OnNotifyAccessToggled(object sender, RoutedEventArgs e)
    {
        if (_isInitializing || !IsLoaded || NotifyAccessToggleSwitch.IsOn == _notifyAccess)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var desired = NotifyAccessToggleSwitch.IsOn;
            await _vm.UpdateNotificationPrefsAsync(notifyAccess: desired, notifyAlerts: null);
            ApplySync(SyncFlags.Status | SyncFlags.NotifyAccess);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnNotifyAccessToggled");
    }

    private async void OnAlertEmailToggled(object sender, RoutedEventArgs e)
    {
        if (_isInitializing || !IsLoaded)
        {
            return;
        }

        if (sender is ToggleSwitch { Tag: AlertPrefRow item } toggle && toggle.IsOn != item.Email)
        {
            var desired = toggle.IsOn;
            await UiErrorGuard.RunAsync(async () =>
            {
                await _vm.UpdateAlertCategoryAsync(item.Key, email: desired);
                if (!string.IsNullOrWhiteSpace(_vm.ErrorMessage))
                {
                    _isInitializing = true;
                    try
                    {
                        toggle.IsOn = item.Email;
                    }
                    finally
                    {
                        _isInitializing = false;
                    }
                }

                ApplySync(SyncFlags.Status | SyncFlags.AlertPrefs);
            }, msg =>
            {
                _isInitializing = true;
                try
                {
                    toggle.IsOn = item.Email;
                }
                finally
                {
                    _isInitializing = false;
                }

                ErrorText = msg;
            }, "AccountSettingsControl.OnAlertEmailToggled");
        }
    }

    private async void OnAlertPushToggled(object sender, RoutedEventArgs e)
    {
        if (_isInitializing || !IsLoaded)
        {
            return;
        }

        if (sender is ToggleSwitch { Tag: AlertPrefRow item } toggle && toggle.IsOn != item.Push)
        {
            var desired = toggle.IsOn;
            await UiErrorGuard.RunAsync(async () =>
            {
                await _vm.UpdateAlertCategoryAsync(item.Key, push: desired);
                if (!string.IsNullOrWhiteSpace(_vm.ErrorMessage))
                {
                    _isInitializing = true;
                    try
                    {
                        toggle.IsOn = item.Push;
                    }
                    finally
                    {
                        _isInitializing = false;
                    }
                }

                ApplySync(SyncFlags.Status | SyncFlags.AlertPrefs);
            }, msg =>
            {
                _isInitializing = true;
                try
                {
                    toggle.IsOn = item.Push;
                }
                finally
                {
                    _isInitializing = false;
                }

                ErrorText = msg;
            }, "AccountSettingsControl.OnAlertPushToggled");
        }
    }

    private async void OnDeletePushSubscriptionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PushSubscriptionInfoDto sub })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var label = XamlHelpers.FormatFallback(sub.Label, sub.Id);
            if (!await ConfirmActionAsync("Remove Web Push Device", $"Remove web push subscription \"{label}\"?", "Remove"))
            {
                return;
            }

            await _vm.DeletePushSubscriptionAsync(sub.Id);
            ApplySync(SyncFlags.Status | SyncFlags.PushSubscriptions);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnDeletePushSubscriptionClick");
    }

    private async void OnDeleteFcmTokenClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: FcmTokenInfoDto token })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var label = XamlHelpers.FormatFallback(token.Label, token.Id);
            if (!await ConfirmActionAsync("Remove Mobile Device", $"Remove Android push device \"{label}\"?", "Remove"))
            {
                return;
            }

            await _vm.DeleteFcmTokenAsync(token.Id);
            ApplySync(SyncFlags.Status | SyncFlags.FcmTokens);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnDeleteFcmTokenClick");
    }

    private void NotifySocialAndSecurityProperties()
    {
        OnPropertyChanged(nameof(ShowStaffOnlySections));
        OnPropertyChanged(nameof(HasHiddenStaffGates));
        OnPropertyChanged(nameof(AccountSecurityLocked));
        OnPropertyChanged(nameof(CanEditAccountSecurity));
        OnPropertyChanged(nameof(CanEditEmail));
        OnPropertyChanged(nameof(ShowSocialSection));
        OnPropertyChanged(nameof(ShowLinkSocialProviders));
        OnPropertyChanged(nameof(SocialLockReasonText));
        OnPropertyChanged(nameof(HasSocialLockReason));
    }

    private async void OnSignOutClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(
            () => _shellVm.SignOutAsync(),
            msg => ErrorText = msg,
            "AccountSettingsControl.OnSignOutClick");
    }

    private async void OnRefreshSocialAccountsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.LoadSocialAccountsAsync();
            ApplySync(SyncFlags.Status | SyncFlags.SocialAccounts);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnRefreshSocialAccountsClick");
    }

    private async void OnLinkSocialProviderClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PublicSocialProviderInfo provider })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var url = await _vm.StartLinkSocialAsync(provider.Id);
            if (string.IsNullOrWhiteSpace(url)
                && !string.IsNullOrWhiteSpace(_vm.ErrorMessage)
                && _vm.ErrorMessage.Contains("password", StringComparison.OrdinalIgnoreCase))
            {
                var password = await PromptSocialLinkPasswordAsync(provider.Name);
                if (!string.IsNullOrWhiteSpace(password))
                {
                    url = await _vm.StartLinkSocialAsync(provider.Id, password);
                }
            }

            if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                await Launcher.LaunchUriAsync(uri);
                _vm.BannerMessage = $"Finish linking {XamlHelpers.FormatFallback(provider.Name, provider.Id)} in your browser to return to DoorKing.";
            }

            ApplySync(SyncFlags.Status | SyncFlags.SocialAccounts);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnLinkSocialProviderClick");
    }

    private async Task<string?> PromptSocialLinkPasswordAsync(string? providerName)
    {
        var passwordBox = new PasswordBox
        {
            Header = "Current Password",
            PlaceholderText = "Enter your current password to confirm",
        };
        AutomationProperties.SetAutomationId(passwordBox, "LinkSocialPasswordBox");

        var panel = new StackPanel { Spacing = 12, MinWidth = 340 };
        panel.Children.Add(new TextBlock
        {
            Text = $"Confirm your password to link {XamlHelpers.FormatFallback(providerName, "this social account")}.",
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(passwordBox);

        var result = await _dialogService.ShowAsync(
            () => XamlRoot,
            root =>
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = root,
                    Title = "Confirm Password",
                    Content = panel,
                    PrimaryButtonText = "Continue",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary,
                };
                AutomationProperties.SetAutomationId(dialog, "LinkSocialPasswordDialog");
                return dialog;
            });

        return result == ContentDialogResult.Primary ? passwordBox.Password : null;
    }

    private async void OnUnlinkSocialIdentityClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: SocialIdentityInfo identity })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var label = XamlHelpers.FormatFallback(identity.ProviderName, identity.Provider);
            if (!await ConfirmActionAsync("Unlink Social Account", $"Unlink \"{label}\" ({identity.Email}) from your account?", "Unlink"))
            {
                return;
            }

            await _vm.UnlinkSocialAsync(identity.Provider, identity.Subject);
            ApplySync(SyncFlags.Status | SyncFlags.SocialAccounts);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnUnlinkSocialIdentityClick");
    }

    private async void OnUnlinkSsoIdentityClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: SsoIdentityInfoDto identity })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var label = XamlHelpers.FormatFallback(identity.ProviderName, identity.Provider);
            if (!await ConfirmActionAsync("Unlink SSO Provider", $"Unlink \"{label}\" ({identity.Email}) from your account?", "Unlink"))
            {
                return;
            }

            await _vm.UnlinkSsoIdentityAsync(identity.Provider, identity.Subject);
            ApplySync(SyncFlags.Status | SyncFlags.SsoIdentities);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnUnlinkSsoIdentityClick");
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.LoadAsync();
            ApplySync(SyncFlags.All);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnRefreshClick");
    }

    private async void OnThemeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || ThemeComboBox.SelectedIndex < 0 || ThemeComboBox.SelectedIndex == SelectedThemeIndex)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            SelectedThemeIndex = ThemeComboBox.SelectedIndex;
            _vm.SelectedTheme = SelectedThemeIndex switch
            {
                1 => AppThemePreference.Light,
                2 => AppThemePreference.Dark,
                _ => AppThemePreference.System,
            };
            await _vm.SavePreferencesAsync();
        }, msg => ErrorText = msg, "AccountSettingsControl.OnThemeSelectionChanged");
    }

    private async void OnWindowsHelloToggled(object sender, RoutedEventArgs e)
    {
        if (_isInitializing || WindowsHelloToggleSwitch.IsOn == WindowsHelloLockEnabled)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var desired = WindowsHelloToggleSwitch.IsOn;
            if (desired)
            {
                var helloResult = await WindowsHelloService.VerifyUserAsync("Confirm Windows Hello to enable app lock.");
                var failureMessage = helloResult switch
                {
                    WindowsHelloResult.Success => null,
                    WindowsHelloResult.Cancelled => "Windows Hello verification was cancelled.",
                    WindowsHelloResult.Unavailable => "Windows Hello is unavailable on this device. Set it up in Windows Settings first.",
                    WindowsHelloResult.Failed err => err.Message,
                    _ => "Windows Hello verification failed.",
                };
                if (failureMessage is not null)
                {
                    _isInitializing = true;
                    try
                    {
                        WindowsHelloToggleSwitch.IsOn = false;
                        WindowsHelloLockEnabled = false;
                    }
                    finally
                    {
                        _isInitializing = false;
                    }

                    ErrorText = failureMessage;
                    return;
                }
            }

            WindowsHelloLockEnabled = desired;
            _vm.WindowsHelloLockEnabled = desired;
            await _vm.SavePreferencesAsync();
        }, msg => ErrorText = msg, "AccountSettingsControl.OnWindowsHelloToggled");
    }

    private async void OnPortalRelayToggled(object sender, RoutedEventArgs e)
    {
        if (_isInitializing)
        {
            return;
        }

        if (sender is ToggleSwitch { Tag: PortalRelayToggleItem item } toggle)
        {
            if (toggle.IsOn == item.IsShown)
            {
                return;
            }

            await UiErrorGuard.RunAsync(async () =>
            {
                var hidden = !toggle.IsOn;
                await _vm.SetRelayHiddenAsync(item.GatePhone, item.Relay, hidden);
                ApplySync(SyncFlags.Status | SyncFlags.PortalRelays);
            }, msg => ErrorText = msg, "AccountSettingsControl.OnPortalRelayToggled");
        }
    }

    private async void OnTestPushClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.TestPushAsync();
            ApplySync(SyncFlags.Status);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnTestPushClick");
    }

    private async void OnTestFcmClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.TestFcmAsync();
            ApplySync(SyncFlags.Status);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnTestFcmClick");
    }

    private async void OnAddPasskeyClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            ErrorText = string.Empty;
            BannerText = string.Empty;

            if (!WebAuthnService.IsAvailable())
            {
                ErrorText = "Windows Hello / Passkeys are not available on this device.";
                return;
            }

            var defaultName = string.IsNullOrWhiteSpace(Environment.MachineName)
                ? "Windows Passkey"
                : Environment.MachineName.Trim();
            if (defaultName.Length > 40)
            {
                defaultName = defaultName[..40];
            }

            var nameBox = new TextBox
            {
                Header = "Passkey Name",
                PlaceholderText = "e.g. Work Laptop",
                MaxLength = 40,
                Text = defaultName,
            };
            AutomationProperties.SetAutomationId(nameBox, "AddPasskeyNameTextBox");

            var passwordBox = new PasswordBox
            {
                Header = "Current Password (if required)",
                PlaceholderText = "Leave blank if using SSO or an approval code",
            };
            AutomationProperties.SetAutomationId(passwordBox, "AddPasskeyPasswordBox");

            var approvalBox = new TextBox
            {
                Header = "Approval Code (optional)",
                PlaceholderText = "One-time code from another signed-in device",
            };
            AutomationProperties.SetAutomationId(approvalBox, "AddPasskeyApprovalCodeTextBox");

            var panel = new StackPanel { Spacing = 12, MinWidth = 360 };
            panel.Children.Add(new TextBlock
            {
                Text = "Windows Hello will prompt you to create a passkey for this DoorKing server.",
                TextWrapping = TextWrapping.Wrap,
            });
            panel.Children.Add(nameBox);
            panel.Children.Add(passwordBox);
            panel.Children.Add(approvalBox);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Add Passkey",
                        Content = panel,
                        PrimaryButtonText = "Continue",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "AddPasskeyDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            var name = nameBox.Text.Trim();
            var password = string.IsNullOrEmpty(passwordBox.Password) ? null : passwordBox.Password;
            var approval = string.IsNullOrWhiteSpace(approvalBox.Text) ? null : approvalBox.Text.Trim();

            var hwnd = WebAuthnService.GetMainWindowHandle();
            await _vm.RegisterPasskeyFlowAsync(
                name,
                password,
                approval,
                (origin, options, ct) => WebAuthnService.MakeCredentialAsync(hwnd, origin, options, ct));

            ApplySync(SyncFlags.Status | SyncFlags.Passkeys);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnAddPasskeyClick");
    }

    private async void OnApproveAnotherDeviceClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.CreatePasskeyApprovalCodeAsync();
            ApplySync(SyncFlags.Status | SyncFlags.PasskeyApproval);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnApproveAnotherDeviceClick");
    }

    private void OnCopyPasskeyApprovalCodeClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(PasskeyApprovalCodeText))
        {
            return;
        }

        var package = new DataPackage();
        package.SetText(PasskeyApprovalCodeText);
        Clipboard.SetContent(package);
        BannerText = "Approval code copied to clipboard.";
    }

    private async void OnPrivacyPolicyClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var uri = _vm.GetPrivacyPolicyUri();
            await Launcher.LaunchUriAsync(uri);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnPrivacyPolicyClick");
    }

    private async void OnDeletePasskeyClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PasskeyInfoDto passkey })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var label = XamlHelpers.FormatFallback(passkey.Name, passkey.Id);
            if (!await ConfirmActionAsync("Remove Passkey", $"Remove passkey \"{label}\" from your account?", "Remove"))
            {
                return;
            }

            await _vm.DeletePasskeyAsync(passkey.Id);
            ApplySync(SyncFlags.Status | SyncFlags.Passkeys);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnDeletePasskeyClick");
    }

    private async void OnDeleteBiometricKeyClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: BiometricKeyInfoDto key })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var label = XamlHelpers.FormatFallback(key.Label, key.KeyId);
            if (!await ConfirmActionAsync("Remove Biometric Key", $"Remove biometric device key \"{label}\"?", "Remove"))
            {
                return;
            }

            await _vm.DeleteBiometricKeyAsync(key.Id);
            ApplySync(SyncFlags.Status | SyncFlags.BiometricKeys);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnDeleteBiometricKeyClick");
    }

    private async void OnRevokeAiClientClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AiClientSessionDto client })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var label = XamlHelpers.FormatFallback(client.ClientName, client.Id);
            if (!await ConfirmActionAsync("Revoke Connected Client", $"Revoke access for \"{label}\"?", "Revoke"))
            {
                return;
            }

            await _vm.RevokeAiClientAsync(client.Id);
            ApplySync(SyncFlags.Status | SyncFlags.AiClients);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnRevokeAiClientClick");
    }

    private async void OnChangePasswordClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            _vm.CurrentPassword = CurrentPasswordBox.Password;
            _vm.NewPassword = NewPasswordBox.Password;
            _vm.ConfirmNewPassword = ConfirmPasswordBox.Password;
            await _vm.ChangePasswordAsync();
            ApplySync(SyncFlags.Status);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnChangePasswordClick");
    }

    private async void OnAcceptShareInviteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: GateShareInvite invite })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            if (string.Equals(invite.Role, "admin", StringComparison.OrdinalIgnoreCase)
                && !await ConfirmActionAsync(
                    "Accept administrator invitation",
                    $"{XamlHelpers.FormatShareInviteActionName("Accept administrator access for gate", invite.Phone, invite.PortalCode)}? You may be asked to verify your identity.",
                    "Accept"))
            {
                return;
            }

            await _vm.AcceptShareInviteAsync(invite.Id);
            ApplySync(SyncFlags.Status | SyncFlags.ShareInvites);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnAcceptShareInviteClick");
    }

    private async void OnDeclineShareInviteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: GateShareInvite invite })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            if (!await ConfirmActionAsync(
                "Decline gate invitation",
                $"{XamlHelpers.FormatShareInviteActionName("Decline the invitation for gate", invite.Phone, invite.PortalCode)}?",
                "Decline"))
            {
                return;
            }

            await _vm.DeclineShareInviteAsync(invite.Id);
            ApplySync(SyncFlags.Status | SyncFlags.ShareInvites);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnDeclineShareInviteClick");
    }

    private async void OnDeleteAccountClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var confirmed = await ConfirmActionAsync(
                "Delete account permanently",
                "Are you sure you want to permanently delete your DoorKing account? You will be signed out on all devices and linked resident portal access will be disabled. This cannot be undone.",
                "Delete Account");
            if (!confirmed)
            {
                return;
            }

            await _vm.DeleteAccountAsync();
            ApplySync(SyncFlags.Status);
        }, msg => ErrorText = msg, "AccountSettingsControl.OnDeleteAccountClick");
    }

    private async Task<bool> ConfirmActionAsync(string title, string message, string primaryButtonText)
    {
        var result = await _dialogService.ShowAsync(
            () => XamlRoot,
            root =>
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = root,
                    Title = title,
                    Content = new TextBlock
                    {
                        Text = message,
                        TextWrapping = TextWrapping.Wrap,
                    },
                    PrimaryButtonText = primaryButtonText,
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                };
                AutomationProperties.SetAutomationId(dialog, "AccountConfirmActionDialog");
                return dialog;
            });
        return result == ContentDialogResult.Primary;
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
