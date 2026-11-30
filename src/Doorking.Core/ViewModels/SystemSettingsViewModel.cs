using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class SystemSettingsViewModel : ObservableObject
{
    public const int MaxDeviceAssociations = 10;

    private readonly DoorkingApiClient _api;
    private readonly object _syncLock = new();

    public SystemSettingsViewModel(DoorkingApiClient api)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        GatePhone = string.Empty;
    }

    public IReadOnlyList<T> Snapshot<T>(ObservableCollection<T> source) =>
        ViewModelSyncHelper.Snapshot(_syncLock, source);

    public ObservableCollection<GateUserDto> GateUsers { get; } = [];
    public ObservableCollection<ApiKeyInfoDto> ApiKeys { get; } = [];
    public ObservableCollection<WebhookInfoDto> Webhooks { get; } = [];
    public ObservableCollection<string> AvailableWebhookEvents { get; } = [];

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

            await Task.WhenAll(
                loginTask,
                usersTask,
                prefsTask,
                camerasTask,
                apiKeysTask,
                webhooksTask);

            GateLogin = loginTask.Result;
            Prefs = prefsTask.Result;
            Cameras = camerasTask.Result?.Settings;

            ViewModelSyncHelper.SafeReplace(_syncLock, GateUsers, usersTask.Result?.Users);
            ViewModelSyncHelper.SafeReplace(_syncLock, ApiKeys, apiKeysTask.Result?.ApiKeys);
            ViewModelSyncHelper.SafeReplace(_syncLock, Webhooks, webhooksTask.Result?.Webhooks);
            ViewModelSyncHelper.SafeReplace(_syncLock, AvailableWebhookEvents, webhooksTask.Result?.AvailableEvents);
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
            await _api.UpdateGateLoginAsync(GatePhone, request, ct);
            GateLogin = await _api.GetGateLoginAsync(GatePhone, ct);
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
                ct);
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
            var reply = await _api.RemoveGateUserAsync(GatePhone, username, ct);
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
            Prefs = await _api.UpdatePrefsAsync(GatePhone, nextPrefs, ct);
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

    public async Task SaveDeviceAssociationAsync(IReadOnlyList<DeviceRangeDto> ranges, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ranges);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        if (ranges.Count > MaxDeviceAssociations)
        {
            ErrorMessage = $"At most {MaxDeviceAssociations} device association ranges are allowed.";
            return;
        }

        var cleaned = ranges
            .Select(r => new DeviceRangeDto
            {
                Name = (r.Name ?? string.Empty).Trim(),
                From = (r.From ?? string.Empty).Trim(),
                To = (r.To ?? string.Empty).Trim(),
            })
            .Where(r => !string.IsNullOrEmpty(r.Name) || !string.IsNullOrEmpty(r.From) || !string.IsNullOrEmpty(r.To))
            .Take(MaxDeviceAssociations)
            .ToList();

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var nextPrefs = (Prefs ?? new GatePrefsDto()) with { DeviceAssociation = cleaned };
            Prefs = await _api.UpdatePrefsAsync(GatePhone, nextPrefs, ct);
            BannerMessage = "Device association ranges saved.";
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
            var created = await _api.CreateApiKeyAsync(GatePhone, request, ct);
            LastCreatedApiKey = created;
            var reply = await _api.GetApiKeysAsync(GatePhone, ct);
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
            var reply = await _api.RevokeApiKeyAsync(GatePhone, id, ct);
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
            var created = await _api.CreateWebhookAsync(GatePhone, request, ct);
            LastCreatedWebhook = created;
            var reply = await _api.GetWebhooksAsync(GatePhone, ct);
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
            await _api.DeleteWebhookAsync(GatePhone, id, ct);
            ViewModelSyncHelper.SafeRemoveFirst(_syncLock, Webhooks, w => string.Equals(w.Id, id, StringComparison.Ordinal));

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
            var reply = await _api.TestWebhookAsync(GatePhone, id, ct);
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
            await _api.DeleteGateDataAsync(GatePhone, ct);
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

    private void ReplaceUsers(IReadOnlyList<GateUserDto> users) =>
        ViewModelSyncHelper.SafeReplace(_syncLock, GateUsers, users);

    private void ReplaceApiKeys(IReadOnlyList<ApiKeyInfoDto> keys) =>
        ViewModelSyncHelper.SafeReplace(_syncLock, ApiKeys, keys);

    private void ReplaceWebhooks(WebhooksReply reply)
    {
        ViewModelSyncHelper.SafeReplace(_syncLock, Webhooks, reply.Webhooks);

        if (reply.AvailableEvents.Count > 0)
        {
            ViewModelSyncHelper.SafeReplace(_syncLock, AvailableWebhookEvents, reply.AvailableEvents);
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
