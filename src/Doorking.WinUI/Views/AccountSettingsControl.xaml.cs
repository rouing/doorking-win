using System.Collections.ObjectModel;
using System.ComponentModel;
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
    private readonly AccountSettingsViewModel _vm;
    private readonly WindowsHelloService _helloService;
    private readonly DialogService _dialogService;

    private bool _isInitializing;
    private bool _isBusy;
    private string _profileUsername = "Account";
    private string _profileSubtitle = "Loading profile...";
    private int _selectedThemeIndex;
    private bool _windowsHelloLockEnabled;
    private bool _isWindowsHelloAvailable;
    private string _windowsHelloDescription = "Require Windows Hello verification when launching DoorKing Gate Manager.";
    private string _errorText = string.Empty;
    private string _bannerText = string.Empty;

    public AccountSettingsControl()
    {
        var services = App.CurrentApp.Services;
        _vm = services.GetRequiredService<AccountSettingsViewModel>();
        _helloService = services.GetRequiredService<WindowsHelloService>();
        _dialogService = services.GetRequiredService<DialogService>();

        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<PasskeyInfoDto> PasskeyItems { get; } = [];
    public ObservableCollection<BiometricKeyInfoDto> BiometricKeyItems { get; } = [];
    public ObservableCollection<AiClientSessionDto> AiClientItems { get; } = [];
    public ObservableCollection<PortalGateRelaysGroupItem> PortalRelayGroups { get; } = [];

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetField(ref _isBusy, value);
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

            await CheckWindowsHelloCapabilitiesAsync();
            await _vm.LoadAsync();
            SyncFromVm();
        }, msg => ErrorText = msg, "AccountSettingsControl.OnLoaded");
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.PasswordChanged -= OnPasswordChanged;
    }

    private async Task CheckWindowsHelloCapabilitiesAsync()
    {
        var available = await _helloService.IsAvailableAsync();
        var keySupported = await _helloService.IsKeyCredentialSupportedAsync();

        IsWindowsHelloAvailable = available;
        WindowsHelloDescription = available
            ? keySupported
                ? "Require Windows Hello verification when launching DoorKing Gate Manager (hardware key credentials supported)."
                : "Require Windows Hello verification when launching DoorKing Gate Manager."
            : "Windows Hello is not configured on this device. Set up a PIN or biometrics in Windows Settings.";
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        UiDispatcherHelper.EnqueueOnUi(DispatcherQueue, SyncFromVm);

    private void OnPasswordChanged(object? sender, EventArgs e)
    {
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            CurrentPasswordBox.Password = string.Empty;
            NewPasswordBox.Password = string.Empty;
            ConfirmPasswordBox.Password = string.Empty;
        });
    }

    private void SyncFromVm()
    {
        _isInitializing = true;
        try
        {
            IsBusy = _vm.IsLoading || _vm.IsBusy;
            ErrorText = _vm.ErrorMessage ?? string.Empty;
            BannerText = _vm.BannerMessage ?? string.Empty;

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
            }

            SelectedThemeIndex = _vm.SelectedTheme switch
            {
                AppThemePreference.Light => 1,
                AppThemePreference.Dark => 2,
                _ => 0,
            };
            WindowsHelloLockEnabled = _vm.WindowsHelloLockEnabled;

            UiDispatcherHelper.SyncCollection(PasskeyItems, _vm.Passkeys);
            UiDispatcherHelper.SyncCollection(BiometricKeyItems, _vm.BiometricKeys);
            UiDispatcherHelper.SyncCollection(AiClientItems, _vm.AiClients);

            var relayGroups = _vm.PortalRelays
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
        finally
        {
            _isInitializing = false;
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.LoadAsync();
            SyncFromVm();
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
                var verified = await _helloService.VerifyUserAsync("Confirm Windows Hello to enable app lock.");
                if (!verified)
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

                    ErrorText = "Windows Hello verification was cancelled.";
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
                SyncFromVm();
            }, msg => ErrorText = msg, "AccountSettingsControl.OnPortalRelayToggled");
        }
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
            SyncFromVm();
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
            SyncFromVm();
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
            if (!await ConfirmActionAsync("Revoke AI Client", $"Revoke access for \"{label}\"?", "Revoke"))
            {
                return;
            }

            await _vm.RevokeAiClientAsync(client.Id);
            SyncFromVm();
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
            SyncFromVm();
        }, msg => ErrorText = msg, "AccountSettingsControl.OnChangePasswordClick");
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
