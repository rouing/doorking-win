using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Auth;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class AccountSettingsViewModel : ObservableObject
{
    private readonly DoorkingApiClient _api;
    private readonly ISessionStore _sessionStore;

    public AccountSettingsViewModel(DoorkingApiClient api, ISessionStore sessionStore)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _sessionStore = sessionStore ?? throw new ArgumentNullException(nameof(sessionStore));

        SelectedTheme = _sessionStore.Current.Theme;
        WindowsHelloLockEnabled = _sessionStore.Current.WindowsHelloLockEnabled;
        CurrentPassword = string.Empty;
        NewPassword = string.Empty;
        ConfirmNewPassword = string.Empty;
    }

    public ObservableCollection<PasskeyInfoDto> Passkeys { get; } = [];
    public ObservableCollection<BiometricKeyInfoDto> BiometricKeys { get; } = [];
    public ObservableCollection<AiClientSessionDto> AiClients { get; } = [];
    public ObservableCollection<PortalGateRelaysDto> PortalRelays { get; } = [];

    [ObservableProperty]
    public partial MeProfileDto? Profile { get; set; }

    [ObservableProperty]
    public partial AppThemePreference SelectedTheme { get; set; }

    [ObservableProperty]
    public partial bool WindowsHelloLockEnabled { get; set; }

    [ObservableProperty]
    public partial string CurrentPassword { get; set; }

    [ObservableProperty]
    public partial string NewPassword { get; set; }

    [ObservableProperty]
    public partial string ConfirmNewPassword { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? BannerMessage { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public event EventHandler? PasswordChanged;

    [RelayCommand]
    public async Task LoadAsync(CancellationToken ct = default)
    {
        IsLoading = true;
        ErrorMessage = null;

        try
        {
            var state = _sessionStore.Current;
            SelectedTheme = state.Theme;
            WindowsHelloLockEnabled = state.WindowsHelloLockEnabled;

            var meTask = _api.GetMeAsync(ct);
            var passkeysTask = SafeCallAsync(() => _api.ListPasskeysAsync(ct));
            var bioTask = SafeCallAsync(() => _api.ListBiometricKeysAsync(ct));
            var aiTask = SafeCallAsync(() => _api.ListAiClientsAsync(ct));

            await Task.WhenAll(meTask, passkeysTask, bioTask, aiTask).ConfigureAwait(false);

            Profile = meTask.Result;

            PortalRelays.Clear();
            foreach (var gateRelays in Profile.PortalRelays)
            {
                PortalRelays.Add(gateRelays);
            }

            Passkeys.Clear();
            if (passkeysTask.Result is not null)
            {
                foreach (var passkey in passkeysTask.Result.Passkeys)
                {
                    Passkeys.Add(passkey);
                }
            }

            BiometricKeys.Clear();
            if (bioTask.Result is not null)
            {
                foreach (var key in bioTask.Result.Keys)
                {
                    BiometricKeys.Add(key);
                }
            }

            AiClients.Clear();
            if (aiTask.Result is not null)
            {
                foreach (var client in aiTask.Result.Clients)
                {
                    AiClients.Add(client);
                }
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public async Task ChangePasswordAsync(CancellationToken ct = default)
    {
        ErrorMessage = null;
        BannerMessage = null;

        if (string.IsNullOrWhiteSpace(NewPassword) || NewPassword.Length < 12)
        {
            ErrorMessage = "New password must be at least 12 characters.";
            return;
        }

        if (!string.Equals(NewPassword, ConfirmNewPassword, StringComparison.Ordinal))
        {
            ErrorMessage = "New password and confirmation do not match.";
            return;
        }

        IsBusy = true;
        try
        {
            var current = string.IsNullOrEmpty(CurrentPassword) ? null : CurrentPassword;
            await _api.ChangePasswordAsync(current, NewPassword, ct).ConfigureAwait(false);
            CurrentPassword = string.Empty;
            NewPassword = string.Empty;
            ConfirmNewPassword = string.Empty;
            BannerMessage = "Password updated.";
            PasswordChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task DeletePasskeyAsync(string? id, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.DeletePasskeyAsync(id, ct).ConfigureAwait(false);
            var existing = Passkeys.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal));
            if (existing is not null)
            {
                Passkeys.Remove(existing);
            }

            BannerMessage = "Passkey removed.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task DeleteBiometricKeyAsync(string? id, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.DeleteBiometricKeyAsync(id, ct).ConfigureAwait(false);
            var existing = BiometricKeys.FirstOrDefault(k => string.Equals(k.Id, id, StringComparison.Ordinal));
            if (existing is not null)
            {
                BiometricKeys.Remove(existing);
            }

            BannerMessage = "Biometric key removed.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task RevokeAiClientAsync(string? id, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.RevokeAiClientAsync(id, ct).ConfigureAwait(false);
            AiClients.Clear();
            foreach (var client in reply.Clients)
            {
                AiClients.Add(client);
            }

            BannerMessage = "AI client revoked.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task SetRelayHiddenAsync(
        string gatePhone,
        int relay,
        bool hidden,
        CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(gatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var nextHidden = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            if (Profile?.HiddenRelays is { } current)
            {
                foreach (var (phone, list) in current)
                {
                    nextHidden[phone] = [.. list];
                }
            }

            if (!nextHidden.TryGetValue(gatePhone, out var relaysForGate))
            {
                relaysForGate = [];
                nextHidden[gatePhone] = relaysForGate;
            }

            if (hidden)
            {
                if (!relaysForGate.Contains(relay))
                {
                    relaysForGate.Add(relay);
                    relaysForGate.Sort();
                }
            }
            else
            {
                relaysForGate.Remove(relay);
                if (relaysForGate.Count == 0)
                {
                    nextHidden.Remove(gatePhone);
                }
            }

            var updated = await _api.UpdateMeHiddenRelaysAsync(nextHidden, ct).ConfigureAwait(false);
            Profile = updated;

            if (updated.PortalRelays.Count > 0)
            {
                PortalRelays.Clear();
                foreach (var gateRelays in updated.PortalRelays)
                {
                    PortalRelays.Add(gateRelays);
                }
            }
            else
            {
                for (var i = 0; i < PortalRelays.Count; i++)
                {
                    var gateEntry = PortalRelays[i];
                    if (!string.Equals(gateEntry.Phone, gatePhone, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    updated.HiddenRelays.TryGetValue(gatePhone, out var hiddenList);
                    var hiddenSet = hiddenList is not null ? new HashSet<int>(hiddenList) : [];
                    var updatedRelays = gateEntry.Relays
                        .Select(r => r with { Hidden = hiddenSet.Contains(r.Relay) })
                        .ToList();
                    PortalRelays[i] = gateEntry with { Relays = updatedRelays };
                }
            }

            BannerMessage = hidden ? "Relay hidden from portal." : "Relay shown in portal.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task SavePreferencesAsync(CancellationToken ct = default)
    {
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var updated = _sessionStore.Current with
            {
                Theme = SelectedTheme,
                WindowsHelloLockEnabled = WindowsHelloLockEnabled,
            };
            await _sessionStore.SaveAsync(updated, ct).ConfigureAwait(false);
            BannerMessage = "Preferences saved.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    private static async Task<T?> SafeCallAsync<T>(Func<Task<T>> action)
        where T : class
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }
}
