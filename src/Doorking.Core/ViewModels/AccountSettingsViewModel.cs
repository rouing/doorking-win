using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Auth;
using Doorking.Core.Domain;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class AccountSettingsViewModel : ObservableObject
{
    private readonly DoorkingApiClient _api;
    private readonly ISessionStore _sessionStore;
    private readonly object _syncLock = new();

    public AccountSettingsViewModel(DoorkingApiClient api, ISessionStore sessionStore)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _sessionStore = sessionStore ?? throw new ArgumentNullException(nameof(sessionStore));

        SelectedTheme = _sessionStore.Current.Theme;
        WindowsHelloLockEnabled = _sessionStore.Current.WindowsHelloLockEnabled;
        Email = string.Empty;
        PendingEmail = string.Empty;
        Phone = string.Empty;
        NotifyAccess = true;
        NotifyAlerts = true;
        CurrentPassword = string.Empty;
        NewPassword = string.Empty;
        ConfirmNewPassword = string.Empty;
        ReplaceAlertPrefRows(null, NotifyAlerts);
    }

    public IReadOnlyList<T> Snapshot<T>(ObservableCollection<T> source) =>
        ViewModelSyncHelper.Snapshot(_syncLock, source);

    public ObservableCollection<PasskeyInfoDto> Passkeys { get; } = [];
    public ObservableCollection<BiometricKeyInfoDto> BiometricKeys { get; } = [];
    public ObservableCollection<AiClientSessionDto> AiClients { get; } = [];
    public ObservableCollection<PortalGateRelaysDto> PortalRelays { get; } = [];
    public ObservableCollection<SsoIdentityInfoDto> SsoIdentities { get; } = [];
    public ObservableCollection<PushSubscriptionInfoDto> PushSubscriptions { get; } = [];
    public ObservableCollection<FcmTokenInfoDto> FcmTokens { get; } = [];
    public ObservableCollection<AlertPrefRow> AlertPrefRows { get; } = [];

    [ObservableProperty]
    public partial MeProfileDto? Profile { get; set; }

    [ObservableProperty]
    public partial string Email { get; set; }

    [ObservableProperty]
    public partial string PendingEmail { get; set; }

    [ObservableProperty]
    public partial string Phone { get; set; }

    [ObservableProperty]
    public partial bool NotifyAccess { get; set; }

    [ObservableProperty]
    public partial bool NotifyAlerts { get; set; }

    [ObservableProperty]
    public partial bool FcmEnabled { get; set; }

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

    [ObservableProperty]
    public partial string? PasskeyApprovalCode { get; set; }

    [ObservableProperty]
    public partial string? PasskeyApprovalExpiresAt { get; set; }

    [ObservableProperty]
    public partial int PasskeyApprovalExpiresInSeconds { get; set; }

    public Uri? GetPrivacyPolicyUri()
    {
        var normalized = ServerUrlHelper.NormalizeServerUrl(_sessionStore.Current.ServerUrl);
        if (!ServerUrlHelper.TryParseServerUri(normalized, out var baseUri) || baseUri is null)
        {
            return null;
        }

        return new Uri(new Uri(baseUri.ToString().TrimEnd('/') + "/"), "privacy");
    }

    public string? GetWebAuthnOrigin()
    {
        var raw = _sessionStore.Current.ServerUrl;
        return ServerUrlHelper.TryParseServerUri(raw, out _)
            ? WebAuthnPayloadHelper.NormalizeOrigin(raw)
            : null;
    }

    public async Task<bool> RegisterPasskeyFlowAsync(
        string? name,
        string? password,
        string? approvalCode,
        Func<string, JsonElement, CancellationToken, Task<JsonElement>> createCredentialAsync,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(createCredentialAsync);

        if (IsBusy)
        {
            return false;
        }

        var origin = GetWebAuthnOrigin();
        if (string.IsNullOrWhiteSpace(origin))
        {
            ErrorMessage = "Server URL is not configured.";
            return false;
        }

        var displayName = string.IsNullOrWhiteSpace(name) ? "Windows Passkey" : name.Trim();
        if (displayName.Length > 40)
        {
            ErrorMessage = "Passkey name must be at most 40 characters.";
            return false;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var options = await _api.GetPasskeyRegisterOptionsAsync(password, approvalCode, ct);
            var response = await createCredentialAsync(origin, options, ct);
            var reply = await _api.RegisterPasskeyAsync(displayName, response, ct);
            ViewModelSyncHelper.SafeReplace(_syncLock, Passkeys, reply.Passkeys);
            BannerMessage = $"Passkey \"{displayName}\" added.";
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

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
            var ssoTask = SafeCallAsync(() => _api.GetSsoIdentitiesAsync(ct));
            var pushTask = SafeCallAsync(() => _api.GetPushSubscriptionsAsync(ct));
            var fcmTask = SafeCallAsync(() => _api.GetFcmTokensAsync(ct));

            await Task.WhenAll(meTask, passkeysTask, bioTask, aiTask, ssoTask, pushTask, fcmTask);

            ApplyProfile(meTask.Result);

            ViewModelSyncHelper.SafeReplace(_syncLock, Passkeys, passkeysTask.Result?.Passkeys);
            ViewModelSyncHelper.SafeReplace(_syncLock, BiometricKeys, bioTask.Result?.Keys);
            ViewModelSyncHelper.SafeReplace(_syncLock, AiClients, aiTask.Result?.Clients);
            ViewModelSyncHelper.SafeReplace(_syncLock, SsoIdentities, ssoTask.Result?.Identities);
            ViewModelSyncHelper.SafeReplace(_syncLock, PushSubscriptions, pushTask.Result?.Subscriptions);
            FcmEnabled = fcmTask.Result?.Enabled == true;
            ViewModelSyncHelper.SafeReplace(_syncLock, FcmTokens, fcmTask.Result?.Tokens);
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

    public async Task SaveEmailAsync(string email, string? currentPassword = null, CancellationToken ct = default)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var trimmed = (email ?? string.Empty).Trim();
            var request = new UpdateMeRequest
            {
                Email = trimmed,
                Password = string.IsNullOrEmpty(currentPassword) ? null : currentPassword,
            };

            var updated = await _api.UpdateMeAsync(request, ct);
            ApplyProfile(updated, preservePortalRelaysWhenEmpty: true);

            if (!string.IsNullOrWhiteSpace(updated.Warning))
            {
                BannerMessage = updated.Warning;
            }
            else if (string.IsNullOrEmpty(trimmed))
            {
                BannerMessage = "Email removed.";
            }
            else if (!string.IsNullOrWhiteSpace(updated.PendingEmail))
            {
                BannerMessage = $"Saved. Open the confirmation link sent to {updated.PendingEmail} to verify.";
            }
            else
            {
                BannerMessage = "Email updated.";
            }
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
    public async Task ResendEmailVerificationAsync(CancellationToken ct = default)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.ResendEmailVerificationAsync(ct);
            BannerMessage = string.IsNullOrWhiteSpace(PendingEmail)
                ? "Confirmation link sent."
                : $"Confirmation link sent again to {PendingEmail}.";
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

    public async Task SavePhoneAsync(string phone, CancellationToken ct = default)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var updated = await _api.UpdateMeAsync(new UpdateMeRequest { Phone = (phone ?? string.Empty).Trim() }, ct);
            ApplyProfile(updated, preservePortalRelaysWhenEmpty: true);

            if (updated.GatePhoneSync is { UpdatedUnits.Count: > 0 } sync)
            {
                var units = string.Join(", ", sync.UpdatedUnits.Select(u => $"#{u}"));
                var eta = TimestampFormatter.FormatLocalDateTime(sync.NextScheduledSend);
                BannerMessage = !string.IsNullOrWhiteSpace(eta)
                    ? $"Phone saved and updated call-box unit(s) {units}. Next scheduled sync: {eta}."
                    : $"Phone saved and updated call-box unit(s) {units}.";
            }
            else
            {
                BannerMessage = string.IsNullOrWhiteSpace(updated.Phone)
                    ? "Phone number removed."
                    : $"Phone number saved ({updated.Phone}).";
            }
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

    public async Task UpdateNotificationPrefsAsync(bool? notifyAccess, bool? notifyAlerts, CancellationToken ct = default)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var updated = await _api.UpdateMeAsync(
                new UpdateMeRequest
                {
                    NotifyAccess = notifyAccess,
                    NotifyAlerts = notifyAlerts,
                },
                ct);
            ApplyProfile(updated, preservePortalRelaysWhenEmpty: true);
            BannerMessage = "Notification preferences updated.";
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

    public async Task SaveAlertPrefsAsync(
        IReadOnlyDictionary<string, AlertChannelPref> alertPrefs,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(alertPrefs);
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var resolved = AlertCategories.Resolve(alertPrefs, NotifyAlerts);
            var updated = await _api.UpdateMeAsync(
                new UpdateMeRequest { AlertPrefs = resolved },
                ct);
            ApplyProfile(updated, preservePortalRelaysWhenEmpty: true);
            BannerMessage = "Alert preferences updated.";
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

    public Task UpdateAlertCategoryAsync(
        string categoryKey,
        bool? email = null,
        bool? push = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(categoryKey))
        {
            return Task.CompletedTask;
        }

        var currentRows = Snapshot(AlertPrefRows);
        var next = new Dictionary<string, AlertChannelPref>(AlertCategories.All.Count, StringComparer.Ordinal);
        foreach (var row in currentRows)
        {
            var nextEmail = string.Equals(row.Key, categoryKey, StringComparison.Ordinal) && email.HasValue
                ? email.Value
                : row.Email;
            var nextPush = string.Equals(row.Key, categoryKey, StringComparison.Ordinal) && push.HasValue
                ? push.Value
                : row.Push;
            next[row.Key] = new AlertChannelPref(nextEmail, nextPush);
        }

        return SaveAlertPrefsAsync(next, ct);
    }

    public async Task UnlinkSsoIdentityAsync(string provider, string subject, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(subject))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.UnlinkSsoIdentityAsync(provider, subject, ct);
            ViewModelSyncHelper.SafeReplace(_syncLock, SsoIdentities, reply.Identities);
            BannerMessage = "SSO identity unlinked.";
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
    public async Task DeletePushSubscriptionAsync(string? id, CancellationToken ct = default)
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
            var reply = await _api.DeletePushSubscriptionAsync(id, ct);
            ViewModelSyncHelper.SafeReplace(_syncLock, PushSubscriptions, reply.Subscriptions);
            BannerMessage = "Web push device removed.";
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
    public async Task TestPushAsync(CancellationToken ct = default)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.TestPushAsync(ct);
            BannerMessage = "Test web push notification sent.";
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
    public async Task DeleteFcmTokenAsync(string? id, CancellationToken ct = default)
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
            var reply = await _api.DeleteFcmTokenAsync(id, ct);
            FcmEnabled = reply.Enabled;
            ViewModelSyncHelper.SafeReplace(_syncLock, FcmTokens, reply.Tokens);
            BannerMessage = "Mobile push device removed.";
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
    public async Task TestFcmAsync(CancellationToken ct = default)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.TestFcmAsync(ct);
            BannerMessage = "Test mobile push notification sent.";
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
    public async Task<PasskeyApprovalCodeReply?> CreatePasskeyApprovalCodeAsync(CancellationToken ct = default)
    {
        if (IsBusy)
        {
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.CreatePasskeyApprovalCodeAsync(ct);
            PasskeyApprovalCode = reply.Code;
            PasskeyApprovalExpiresAt = reply.ExpiresAt;
            PasskeyApprovalExpiresInSeconds = reply.ExpiresIn;
            BannerMessage = "One-time passkey approval code generated.";
            return reply;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            IsBusy = false;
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
            await _api.ChangePasswordAsync(current, NewPassword, ct);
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
            await _api.DeletePasskeyAsync(id, ct);
            ViewModelSyncHelper.SafeRemoveFirst(_syncLock, Passkeys, p => string.Equals(p.Id, id, StringComparison.Ordinal));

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
            await _api.DeleteBiometricKeyAsync(id, ct);
            ViewModelSyncHelper.SafeRemoveFirst(_syncLock, BiometricKeys, k => string.Equals(k.Id, id, StringComparison.Ordinal));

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
            var reply = await _api.RevokeAiClientAsync(id, ct);
            ViewModelSyncHelper.SafeReplace(_syncLock, AiClients, reply.Clients);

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

            var updated = await _api.UpdateMeHiddenRelaysAsync(nextHidden, ct);
            Profile = updated;
            NotifyAccess = updated.NotifyAccess;
            NotifyAlerts = updated.NotifyAlerts;

            if (updated.PortalRelays.Count > 0)
            {
                ViewModelSyncHelper.SafeReplace(_syncLock, PortalRelays, updated.PortalRelays);
            }
            else
            {
                lock (_syncLock)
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
            await _sessionStore.SaveAsync(updated, ct);
            BannerMessage = "Preferences saved.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    private void ApplyProfile(MeProfileDto profile, bool preservePortalRelaysWhenEmpty = false)
    {
        Profile = profile;
        Email = profile.Email ?? string.Empty;
        PendingEmail = profile.PendingEmail ?? string.Empty;
        Phone = profile.Phone ?? string.Empty;
        NotifyAccess = profile.NotifyAccess;
        NotifyAlerts = profile.NotifyAlerts;
        ReplaceAlertPrefRows(profile.AlertPrefs, profile.NotifyAlerts);

        if (!preservePortalRelaysWhenEmpty || profile.PortalRelays.Count > 0)
        {
            ViewModelSyncHelper.SafeReplace(_syncLock, PortalRelays, profile.PortalRelays);
        }
    }

    private void ReplaceAlertPrefRows(
        IReadOnlyDictionary<string, AlertChannelPref>? alertPrefs,
        bool notifyAlerts)
    {
        var resolved = AlertCategories.Resolve(alertPrefs, notifyAlerts);
        var rows = new List<AlertPrefRow>(AlertCategories.All.Count);
        foreach (var cat in AlertCategories.All)
        {
            var pref = resolved[cat.Key];
            rows.Add(new AlertPrefRow(cat.Key, cat.Label, cat.Description, pref.Email, pref.Push));
        }

        ViewModelSyncHelper.SafeReplace(_syncLock, AlertPrefRows, rows);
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
