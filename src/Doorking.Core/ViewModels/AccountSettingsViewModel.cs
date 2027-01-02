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
    private readonly AppShellViewModel? _shell;
    private readonly object _syncLock = new();
    private readonly LoadCancellationScope _loadScope = new();
    private bool _loaded;
    private (string? ServerUrl, string? Token) _loadedSession;

    public AccountSettingsViewModel(DoorkingApiClient api, ISessionStore sessionStore, AppShellViewModel? shell = null)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _sessionStore = sessionStore ?? throw new ArgumentNullException(nameof(sessionStore));
        _shell = shell;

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
        ApplySession(_shell?.Session);
    }

    public IReadOnlyList<T> Snapshot<T>(ObservableCollection<T> source) =>
        ViewModelSyncHelper.Snapshot(_syncLock, source);

    public ObservableCollection<PasskeyInfoDto> Passkeys { get; } = [];
    public ObservableCollection<BiometricKeyInfoDto> BiometricKeys { get; } = [];
    public ObservableCollection<AiClientSessionDto> AiClients { get; } = [];
    public ObservableCollection<PortalGateRelaysDto> PortalRelays { get; } = [];
    public ObservableCollection<SsoIdentityInfoDto> SsoIdentities { get; } = [];
    public ObservableCollection<PublicSocialProviderInfo> SocialProviders { get; } = [];
    public ObservableCollection<SocialIdentityInfo> SocialIdentities { get; } = [];
    public ObservableCollection<PushSubscriptionInfoDto> PushSubscriptions { get; } = [];
    public ObservableCollection<FcmTokenInfoDto> FcmTokens { get; } = [];
    public ObservableCollection<AlertPrefRow> AlertPrefRows { get; } = [];
    public ObservableCollection<GateShareInvite> MyShareInvites { get; } = [];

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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditAccountSecurity))]
    public partial bool AccountSecurityLocked { get; set; }

    public bool CanEditAccountSecurity => !AccountSecurityLocked;

    [ObservableProperty]
    public partial bool HasHiddenStaffGates { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSocialCard))]
    public partial bool SocialEnabled { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvailableSocialProvidersToLink))]
    public partial bool CanLinkSocial { get; set; }

    [ObservableProperty]
    public partial string? SocialLockReason { get; set; }

    [ObservableProperty]
    public partial bool SocialBusy { get; set; }

    public bool ShowSocialCard => SocialEnabled || SocialIdentities.Count > 0;

    public bool HasSocialIdentities => SocialIdentities.Count > 0;

    public bool HasAvailableSocialProvidersToLink => CanLinkSocial && SocialProviders.Count > 0;

    public event EventHandler<string>? SocialLinkLaunchRequested;

    public void ApplySession(SessionResponse? session)
    {
        if (session is null)
        {
            return;
        }

        AccountSecurityLocked = session.AccountSecurityLocked;
        HasHiddenStaffGates = session.HasHiddenStaffGates;
    }

    public Uri GetPrivacyPolicyUri() =>
        ServerUrlHelper.GetPrivacyPolicyUri(_sessionStore.Current.ServerUrl);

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

        var serverUrl = _sessionStore.Current.ServerUrl;
        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var options = await _api.GetPasskeyRegisterOptionsAsync(serverUrl, password, approvalCode, ct);
            var response = await createCredentialAsync(origin, options, ct);
            var reply = await _api.RegisterPasskeyAsync(serverUrl, displayName, response, ct);
            ViewModelSyncHelper.SafeReplace(_syncLock, Passkeys, reply.Passkeys);
            _loaded = false;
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

    public void InvalidateCache()
    {
        _loaded = false;
        _loadedSession = default;
        _loadScope.CancelActive();
    }

    [RelayCommand]
    public Task LoadAsync(CancellationToken ct = default) =>
        LoadInternalAsync(force: false, ct);

    [RelayCommand]
    public Task RefreshAsync(CancellationToken ct = default) =>
        LoadInternalAsync(force: true, ct);

    private async Task LoadInternalAsync(bool force, CancellationToken ct)
    {
        var state = _sessionStore.Current;
        var session = (state.ServerUrl, state.Token);
        if (!force && _loaded && _loadedSession == session)
        {
            return;
        }

        var (loadCts, version) = _loadScope.Begin(ct);
        var loadToken = loadCts.Token;

        IsLoading = true;
        ErrorMessage = null;

        try
        {
            SelectedTheme = state.Theme;
            WindowsHelloLockEnabled = state.WindowsHelloLockEnabled;
            ApplySession(_shell?.Session);

            var meTask = _api.GetMeAsync(loadToken);
            var passkeysTask = ViewModelApiHelper.TryApiCallAsync(() => _api.ListPasskeysAsync(loadToken), loadToken);
            var bioTask = ViewModelApiHelper.TryApiCallAsync(() => _api.ListBiometricKeysAsync(loadToken), loadToken);
            var aiTask = ViewModelApiHelper.TryApiCallAsync(() => _api.ListAiClientsAsync(loadToken), loadToken);
            var ssoTask = ViewModelApiHelper.TryApiCallAsync(() => _api.GetSsoIdentitiesAsync(loadToken), loadToken);
            var socialTask = ViewModelApiHelper.TryApiCallAsync(() => _api.GetSocialAccountsAsync(loadToken), loadToken);
            var pushTask = ViewModelApiHelper.TryApiCallAsync(() => _api.GetPushSubscriptionsAsync(loadToken), loadToken);
            var fcmTask = ViewModelApiHelper.TryApiCallAsync(() => _api.GetFcmTokensAsync(loadToken), loadToken);
            var shareInvitesTask = ViewModelApiHelper.TryApiCallAsync(() => _api.ListMyShareInvitesAsync(loadToken), loadToken);

            await Task.WhenAll(meTask, passkeysTask, bioTask, aiTask, ssoTask, socialTask, pushTask, fcmTask, shareInvitesTask);

            if (loadToken.IsCancellationRequested || !_loadScope.IsCurrent(version))
            {
                return;
            }

            ApplyProfile(meTask.Result);

            ViewModelSyncHelper.SafeReplace(_syncLock, Passkeys, passkeysTask.Result?.Passkeys);
            ViewModelSyncHelper.SafeReplace(_syncLock, BiometricKeys, bioTask.Result?.Keys);
            ViewModelSyncHelper.SafeReplace(_syncLock, AiClients, aiTask.Result?.Clients);
            ViewModelSyncHelper.SafeReplace(_syncLock, SsoIdentities, ssoTask.Result?.Identities);
            ApplySocialAccounts(socialTask.Result);
            ViewModelSyncHelper.SafeReplace(_syncLock, PushSubscriptions, pushTask.Result?.Subscriptions);
            FcmEnabled = fcmTask.Result?.Enabled == true;
            ViewModelSyncHelper.SafeReplace(_syncLock, FcmTokens, fcmTask.Result?.Tokens);
            ViewModelSyncHelper.SafeReplace(_syncLock, MyShareInvites, shareInvitesTask.Result?.Invites);

            _loaded = true;
            _loadedSession = session;
        }
        catch (OperationCanceledException) when (loadToken.IsCancellationRequested)
        {
            // Superseded by a newer load or cancelled by caller.
        }
        catch (Exception ex)
        {
            if (_loadScope.IsCurrent(version))
            {
                _loaded = false;
                ErrorMessage = ex.Message;
            }
        }
        finally
        {
            if (_loadScope.IsCurrent(version))
            {
                IsLoading = false;
            }

            _loadScope.End(loadCts);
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
            _loaded = false;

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
            _loaded = false;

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
            _loaded = false;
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
            _loaded = false;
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
            _loaded = false;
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
            _loaded = false;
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
            _loaded = false;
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
            _loaded = false;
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
            _loaded = false;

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
            _loaded = false;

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
            _loaded = false;

            BannerMessage = "Connected client revoked.";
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

            _loaded = false;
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
            await _sessionStore.UpdateAsync(
                current => current with
                {
                    Theme = SelectedTheme,
                    WindowsHelloLockEnabled = WindowsHelloLockEnabled,
                },
                ct);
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

    [RelayCommand]
    public async Task LoadSocialAccountsAsync(CancellationToken ct = default)
    {
        if (SocialBusy)
        {
            return;
        }

        SocialBusy = true;
        ErrorMessage = null;

        try
        {
            var reply = await _api.GetSocialAccountsAsync(ct);
            ApplySocialAccounts(reply);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            SocialBusy = false;
        }
    }

    public async Task<string?> StartLinkSocialAsync(
        string? providerId,
        string? password = null,
        CancellationToken ct = default)
    {
        if (SocialBusy || IsBusy || string.IsNullOrWhiteSpace(providerId))
        {
            return null;
        }

        SocialBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.StartSocialLinkAsync(providerId.Trim(), password, native: true, ct: ct);
            if (!string.IsNullOrWhiteSpace(reply.Url))
            {
                SocialLinkLaunchRequested?.Invoke(this, reply.Url);
                BannerMessage = "Complete social account linking in your browser to return to DoorKing.";
                return reply.Url;
            }

            return null;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            SocialBusy = false;
        }
    }

    public async Task HandleSocialLinkCompletedAsync(
        string? linkedProvider,
        string? error,
        CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(error))
        {
            BannerMessage = null;
            ErrorMessage = DeepLinkParser.MapSocialError(error);
            return;
        }

        if (!string.IsNullOrWhiteSpace(linkedProvider))
        {
            ErrorMessage = null;
            _loaded = false;
            await LoadSocialAccountsAsync(ct);
            if (string.IsNullOrWhiteSpace(ErrorMessage))
            {
                BannerMessage = DeepLinkParser.FormatSocialLinkedNotice(linkedProvider);
            }
        }
    }

    public async Task UnlinkSocialAsync(string provider, string subject, CancellationToken ct = default)
    {
        if (SocialBusy || IsBusy || string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(subject))
        {
            return;
        }

        SocialBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.UnlinkSocialIdentityAsync(provider, subject, ct);
            ViewModelSyncHelper.SafeReplace(_syncLock, SocialIdentities, reply.Identities);
            NotifySocialCollectionState();
            _loaded = false;
            BannerMessage = "Social login unlinked.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            SocialBusy = false;
        }
    }

    private void ApplySocialAccounts(SocialAccountsResponse? response)
    {
        if (response is null)
        {
            SocialEnabled = false;
            CanLinkSocial = false;
            SocialLockReason = null;
            ViewModelSyncHelper.SafeReplace(_syncLock, SocialProviders, null);
            ViewModelSyncHelper.SafeReplace(_syncLock, SocialIdentities, null);
            NotifySocialCollectionState();
            return;
        }

        SocialEnabled = response.Enabled;
        CanLinkSocial = response.CanLink;
        SocialLockReason = response.LockReason;
        ViewModelSyncHelper.SafeReplace(_syncLock, SocialProviders, response.Providers);
        ViewModelSyncHelper.SafeReplace(_syncLock, SocialIdentities, response.Identities);
        NotifySocialCollectionState();
    }

    public async Task<bool> AcceptShareInviteAsync(string inviteId, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(inviteId))
        {
            return false;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var trimmedId = inviteId.Trim();
            var reply = await _api.AcceptShareInviteAsync(trimmedId, ct);
            ViewModelSyncHelper.SafeRemoveFirst(_syncLock, MyShareInvites, i => string.Equals(i.Id, trimmedId, StringComparison.Ordinal));
            _loaded = false;
            BannerMessage = $"Invitation accepted for gate {reply.ShareInvite.Phone}.";
            if (_shell is not null)
            {
                try
                {
                    await _shell.RefreshSessionAsync(ct);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"AccountSettingsViewModel.AcceptShareInviteAsync refresh failed: {ex.Message}");
                }
            }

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

    public async Task<bool> DeclineShareInviteAsync(string inviteId, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(inviteId))
        {
            return false;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var trimmedId = inviteId.Trim();
            await _api.DeclineShareInviteAsync(trimmedId, ct);
            ViewModelSyncHelper.SafeRemoveFirst(_syncLock, MyShareInvites, i => string.Equals(i.Id, trimmedId, StringComparison.Ordinal));
            _loaded = false;
            BannerMessage = "Invitation declined.";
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

    public async Task<bool> DeleteAccountAsync(CancellationToken ct = default)
    {
        if (IsBusy)
        {
            return false;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.DeleteMeAsync(ct);
            if (!reply.Deleted)
            {
                ErrorMessage = "Account deletion did not complete. Please try again.";
                return false;
            }

            _loaded = false;
            if (_shell is not null)
            {
                await _shell.SignOutAsync(ct);
            }
            else
            {
                await _sessionStore.ClearAuthAsync(ct);
            }

            return true;
        }
        catch (DoorkingApiException ex)
        {
            ErrorMessage = FormatDeleteAccountError(ex);
            return false;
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

    private static string FormatDeleteAccountError(DoorkingApiException ex)
    {
        if (string.Equals(ex.ErrorResponse?.Code, "REAUTH_REQUIRED", StringComparison.Ordinal)
            || ex.ErrorResponse?.ReauthProvider == true)
        {
            return "For your security, sign out and sign back in fresh with your SSO or social provider before deleting your account.";
        }

        return ex.ErrorResponse?.Code switch
        {
            "LAST_GATE_ADMIN" => "You are the last administrator on one or more gates. Assign another administrator or remove those gates before deleting your account.",
            "LAST_SERVER_ADMIN" => "You are the last server administrator. Promote another server administrator before deleting your account.",
            "ACCOUNT_ACCESS_CHANGED" => "Your gate access changed while deleting your account. Review your updated gate access and try again.",
            _ => ex.Message,
        };
    }

    private void NotifySocialCollectionState()
    {
        OnPropertyChanged(nameof(SocialProviders));
        OnPropertyChanged(nameof(SocialIdentities));
        OnPropertyChanged(nameof(ShowSocialCard));
        OnPropertyChanged(nameof(HasSocialIdentities));
        OnPropertyChanged(nameof(HasAvailableSocialProvidersToLink));
    }

}
