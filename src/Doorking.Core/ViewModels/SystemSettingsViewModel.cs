using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class SystemSettingsViewModel : ObservableObject
{
    private readonly DoorkingApiClient _api;

    public SystemSettingsViewModel(DoorkingApiClient api)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        GatePhone = string.Empty;
    }

    public ObservableCollection<GateUserDto> GateUsers { get; } = [];
    public ObservableCollection<ApiKeyInfoDto> ApiKeys { get; } = [];
    public ObservableCollection<WebhookInfoDto> Webhooks { get; } = [];
    public ObservableCollection<string> AvailableWebhookEvents { get; } = [];
    public ObservableCollection<LoginAuditEntryDto> LoginAudit { get; } = [];

    [ObservableProperty]
    public partial string GatePhone { get; set; }

    [ObservableProperty]
    public partial GateLoginDto? GateLogin { get; set; }

    [ObservableProperty]
    public partial GatePrefsDto? Prefs { get; set; }

    [ObservableProperty]
    public partial CameraSettingsDto? Cameras { get; set; }

    [ObservableProperty]
    public partial CreateApiKeyResponse? LastCreatedApiKey { get; set; }

    [ObservableProperty]
    public partial CreateWebhookResponse? LastCreatedWebhook { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? BannerMessage { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    [RelayCommand]
    public async Task LoadAsync(string? phone = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(phone))
        {
            GatePhone = phone;
        }

        if (string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsLoading = true;
        ErrorMessage = null;

        try
        {
            var loginTask = SafeCallAsync(() => _api.GetGateLoginAsync(GatePhone, ct));
            var usersTask = SafeCallAsync(() => _api.GetGateUsersAsync(GatePhone, ct));
            var prefsTask = SafeCallAsync(() => _api.GetPrefsAsync(GatePhone, ct));
            var camerasTask = SafeCallAsync(() => _api.GetCamerasAsync(GatePhone, ct));
            var apiKeysTask = SafeCallAsync(() => _api.GetApiKeysAsync(GatePhone, ct));
            var webhooksTask = SafeCallAsync(() => _api.GetWebhooksAsync(GatePhone, ct));
            var auditTask = SafeCallAsync(() => _api.GetLoginAuditAsync(GatePhone, ct));

            await Task.WhenAll(
                loginTask,
                usersTask,
                prefsTask,
                camerasTask,
                apiKeysTask,
                webhooksTask,
                auditTask).ConfigureAwait(false);

            GateLogin = loginTask.Result;
            Prefs = prefsTask.Result;
            Cameras = camerasTask.Result?.Settings;

            GateUsers.Clear();
            if (usersTask.Result is not null)
            {
                foreach (var user in usersTask.Result.Users)
                {
                    GateUsers.Add(user);
                }
            }

            ApiKeys.Clear();
            if (apiKeysTask.Result is not null)
            {
                foreach (var key in apiKeysTask.Result.ApiKeys)
                {
                    ApiKeys.Add(key);
                }
            }

            Webhooks.Clear();
            AvailableWebhookEvents.Clear();
            if (webhooksTask.Result is not null)
            {
                foreach (var webhook in webhooksTask.Result.Webhooks)
                {
                    Webhooks.Add(webhook);
                }

                foreach (var ev in webhooksTask.Result.AvailableEvents)
                {
                    AvailableWebhookEvents.Add(ev);
                }
            }

            LoginAudit.Clear();
            if (auditTask.Result is not null)
            {
                foreach (var entry in auditTask.Result.Entries)
                {
                    LoginAudit.Add(entry);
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

    public async Task SaveGateLoginAsync(GateLoginUpdateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.UpdateGateLoginAsync(GatePhone, request, ct).ConfigureAwait(false);
            GateLogin = await _api.GetGateLoginAsync(GatePhone, ct).ConfigureAwait(false);
            BannerMessage = "Gate DKS Cloud credentials updated.";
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

    public async Task ShareGateAsync(string username, string role, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(role))
        {
            ErrorMessage = "Username and role are required.";
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.ShareGateAsync(
                GatePhone,
                new ShareGateRequest(username.Trim(), role.Trim()),
                ct).ConfigureAwait(false);
            ReplaceUsers(reply.Users);
            BannerMessage = $"Updated gate access for {username.Trim()}.";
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
    public async Task RemoveGateUserAsync(string? username, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(username))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.RemoveGateUserAsync(GatePhone, username, ct).ConfigureAwait(false);
            ReplaceUsers(reply.Users);
            BannerMessage = $"Removed {username} from gate.";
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

    public async Task SavePortalPrefsAsync(ResidentPortalPrefsDto portalPrefs, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(portalPrefs);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var nextPrefs = (Prefs ?? new GatePrefsDto()) with { ResidentPortal = portalPrefs };
            Prefs = await _api.UpdatePrefsAsync(GatePhone, nextPrefs, ct).ConfigureAwait(false);
            BannerMessage = "Resident portal settings saved.";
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

    public async Task<CreateApiKeyResponse?> CreateApiKeyAsync(
        CreateApiKeyRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var created = await _api.CreateApiKeyAsync(GatePhone, request, ct).ConfigureAwait(false);
            LastCreatedApiKey = created;
            var reply = await _api.GetApiKeysAsync(GatePhone, ct).ConfigureAwait(false);
            ReplaceApiKeys(reply.ApiKeys);
            BannerMessage = $"API key \"{created.ApiKey.Name}\" created.";
            return created;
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
    public async Task RevokeApiKeyAsync(string? id, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.RevokeApiKeyAsync(GatePhone, id, ct).ConfigureAwait(false);
            ReplaceApiKeys(reply.ApiKeys);
            BannerMessage = "API key revoked.";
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

    public async Task<CreateWebhookResponse?> CreateWebhookAsync(
        CreateWebhookRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var created = await _api.CreateWebhookAsync(GatePhone, request, ct).ConfigureAwait(false);
            LastCreatedWebhook = created;
            var reply = await _api.GetWebhooksAsync(GatePhone, ct).ConfigureAwait(false);
            ReplaceWebhooks(reply);
            BannerMessage = $"Webhook \"{request.Name}\" added.";
            return created;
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
    public async Task DeleteWebhookAsync(string? id, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.DeleteWebhookAsync(GatePhone, id, ct).ConfigureAwait(false);
            var existing = Webhooks.FirstOrDefault(w => string.Equals(w.Id, id, StringComparison.Ordinal));
            if (existing is not null)
            {
                Webhooks.Remove(existing);
            }

            BannerMessage = "Webhook deleted.";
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
    public async Task<WebhookTestReply?> TestWebhookAsync(string? id, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.TestWebhookAsync(GatePhone, id, ct).ConfigureAwait(false);
            if (reply.Ok)
            {
                BannerMessage = $"Test webhook delivered (HTTP {reply.Status}).";
            }
            else
            {
                ErrorMessage = string.IsNullOrWhiteSpace(reply.Error)
                    ? $"Test webhook failed (HTTP {reply.Status})."
                    : reply.Error;
            }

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
    public async Task<bool> DeleteGateDataAsync(CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.DeleteGateDataAsync(GatePhone, ct).ConfigureAwait(false);
            BannerMessage = "Local gate data deleted.";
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

    private void ReplaceUsers(IReadOnlyList<GateUserDto> users)
    {
        GateUsers.Clear();
        foreach (var user in users)
        {
            GateUsers.Add(user);
        }
    }

    private void ReplaceApiKeys(IReadOnlyList<ApiKeyInfoDto> keys)
    {
        ApiKeys.Clear();
        foreach (var key in keys)
        {
            ApiKeys.Add(key);
        }
    }

    private void ReplaceWebhooks(WebhooksReply reply)
    {
        Webhooks.Clear();
        foreach (var webhook in reply.Webhooks)
        {
            Webhooks.Add(webhook);
        }

        if (reply.AvailableEvents.Count > 0)
        {
            AvailableWebhookEvents.Clear();
            foreach (var ev in reply.AvailableEvents)
            {
                AvailableWebhookEvents.Add(ev);
            }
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
