using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class SystemSettingsViewModel : ObservableObject
{
    public const int MaxDeviceAssociations = 10;
    public const int MaxExtraAlertRecipients = 10;
    public const int MinRepeatedDeniedThreshold = 2;
    public const int MaxRepeatedDeniedThreshold = 20;
    public const int MinRepeatedDeniedWindowMinutes = 1;
    public const int MaxRepeatedDeniedWindowMinutes = 120;

    private readonly DoorkingApiClient _api;
    private readonly object _syncLock = new();
    private readonly LoadCancellationScope _loadScope = new();
    private string? _loadedGatePhone;
    private (string? ServerUrl, string? Token) _loadedSession;

    public SystemSettingsViewModel(DoorkingApiClient api)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        GatePhone = string.Empty;
    }

    public IReadOnlyList<T> Snapshot<T>(ObservableCollection<T> source) =>
        ViewModelSyncHelper.Snapshot(_syncLock, source);

    public event EventHandler? GateDataRefreshRequested;

    public ObservableCollection<GateUserDto> GateUsers { get; } = [];
    public ObservableCollection<ApiKeyInfoDto> ApiKeys { get; } = [];
    public ObservableCollection<WebhookInfoDto> Webhooks { get; } = [];
    public ObservableCollection<string> AvailableWebhookEvents { get; } = [];
    public ObservableCollection<SuspiciousReportDto> SuspiciousReports { get; } = [];
    public ObservableCollection<ResidentRequestDto> ResidentRequests { get; } = [];
    public ObservableCollection<AlertExtraRecipient> ExtraRecipients { get; } = [];

    [ObservableProperty]
    public partial string GatePhone { get; set; }

    [ObservableProperty]
    public partial int DirDigits { get; set; } = 3;

    [ObservableProperty]
    public partial GateLoginDto? GateLogin { get; set; }

    [ObservableProperty]
    public partial GatePrefsDto? Prefs { get; set; }

    [ObservableProperty]
    public partial bool RepeatedDeniedEnabled { get; set; } = true;

    [ObservableProperty]
    public partial int RepeatedDeniedThreshold { get; set; } = 3;

    [ObservableProperty]
    public partial int RepeatedDeniedWindowMinutes { get; set; } = 10;

    [ObservableProperty]
    public partial TestAlertReply? LastTestAlertResult { get; set; }

    [ObservableProperty]
    public partial CameraSettingsDto? Cameras { get; set; }

    [ObservableProperty]
    public partial CameraTestReply? LastCameraTest { get; set; }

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
    public partial string? WarningMessage { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public void InvalidateCache()
    {
        _loadedGatePhone = null;
        _loadedSession = default;
        _loadScope.CancelActive();
    }

    [RelayCommand]
    public Task LoadAsync(string? phone = null, CancellationToken ct = default) =>
        LoadInternalAsync(phone, force: false, ct);

    [RelayCommand]
    public Task RefreshAsync(CancellationToken ct = default) =>
        LoadInternalAsync(GatePhone, force: true, ct);

    private async Task LoadInternalAsync(string? phone, bool force, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(phone))
        {
            GatePhone = phone;
        }

        var targetPhone = GatePhone;
        if (string.IsNullOrWhiteSpace(targetPhone))
        {
            return;
        }

        var session = _api.CurrentSessionIdentity;
        if (!force
            && string.Equals(_loadedGatePhone, targetPhone, StringComparison.Ordinal)
            && _loadedSession == session)
        {
            return;
        }

        if (!string.Equals(_loadedGatePhone, targetPhone, StringComparison.Ordinal))
        {
            _loadedGatePhone = null;
        }

        var (loadCts, version) = _loadScope.Begin(ct);
        var loadToken = loadCts.Token;

        IsLoading = true;
        ErrorMessage = null;

        try
        {
            var loginTask = SafeCallAsync(() => _api.GetGateLoginAsync(targetPhone, loadToken), loadToken);
            var usersTask = SafeCallAsync(() => _api.GetGateUsersAsync(targetPhone, loadToken), loadToken);
            var prefsTask = SafeCallAsync(() => _api.GetPrefsAsync(targetPhone, loadToken), loadToken);
            var camerasTask = SafeCallAsync(() => _api.GetCamerasAsync(targetPhone, loadToken), loadToken);
            var apiKeysTask = SafeCallAsync(() => _api.GetApiKeysAsync(targetPhone, loadToken), loadToken);
            var webhooksTask = SafeCallAsync(() => _api.GetWebhooksAsync(targetPhone, loadToken), loadToken);
            var reportsTask = SafeCallAsync(() => _api.GetSuspiciousReportsAsync(targetPhone, loadToken), loadToken);
            var requestsTask = SafeCallAsync(() => _api.GetAdminResidentRequestsAsync(targetPhone, loadToken), loadToken);
            var residentsTask = SafeCallAsync(() => _api.GetResidentsAsync(targetPhone, loadToken), loadToken);

            await Task.WhenAll(
                loginTask,
                usersTask,
                prefsTask,
                camerasTask,
                apiKeysTask,
                webhooksTask,
                reportsTask,
                requestsTask,
                residentsTask);

            if (loadToken.IsCancellationRequested || !_loadScope.IsCurrent(version))
            {
                return;
            }

            GateLogin = loginTask.Result;
            Prefs = prefsTask.Result;
            Cameras = camerasTask.Result?.Settings;
            if (residentsTask.Result is { DirDigits: > 0 } resReply)
            {
                DirDigits = resReply.DirDigits;
            }

            ViewModelSyncHelper.SafeReplace(_syncLock, GateUsers, usersTask.Result?.Users);
            ViewModelSyncHelper.SafeReplace(_syncLock, ApiKeys, apiKeysTask.Result?.ApiKeys);
            ViewModelSyncHelper.SafeReplace(_syncLock, Webhooks, webhooksTask.Result?.Webhooks);
            ViewModelSyncHelper.SafeReplace(_syncLock, AvailableWebhookEvents, webhooksTask.Result?.AvailableEvents);
            ViewModelSyncHelper.SafeReplace(_syncLock, SuspiciousReports, reportsTask.Result?.Reports);
            ViewModelSyncHelper.SafeReplace(_syncLock, ResidentRequests, requestsTask.Result?.Requests);

            _loadedGatePhone = targetPhone;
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
                _loadedGatePhone = null;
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

    public async Task<CreateGateUserReply?> CreateGateUserAsync(
        CreateGateUserRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        var trimmedUser = (request.Username ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmedUser))
        {
            ErrorMessage = "Username is required.";
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        WarningMessage = null;

        try
        {
            var reply = await _api.CreateGateUserAsync(
                GatePhone,
                new CreateGateUserRequest(
                    username: trimmedUser,
                    role: string.IsNullOrWhiteSpace(request.Role) ? "readonly" : request.Role.Trim(),
                    email: string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim(),
                    password: string.IsNullOrEmpty(request.Password) ? null : request.Password),
                ct);
            ReplaceUsers(reply.Users);
            BannerMessage = reply.Invited
                ? $"Invitation sent for {trimmedUser}."
                : $"Account {trimmedUser} created.";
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

    public async Task<UpdateGateUserReply?> UpdateGateUserAsync(
        string username,
        UpdateGateUserRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        var trimmed = username.Trim();
        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        WarningMessage = null;

        try
        {
            var reply = await _api.UpdateGateUserAsync(GatePhone, trimmed, request, ct);
            ReplaceUsers(reply.Users);
            BannerMessage = $"Updated user {trimmed}.";
            if (!string.IsNullOrWhiteSpace(reply.Warning))
            {
                WarningMessage = reply.Warning;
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

    public async Task<ForcePasswordResetReply?> ForcePasswordResetAsync(
        string username,
        string? temporaryPassword = null,
        CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        var trimmed = username.Trim();
        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        WarningMessage = null;

        try
        {
            var hasTempPassword = !string.IsNullOrEmpty(temporaryPassword);
            var body = hasTempPassword ? new ForcePasswordResetRequest(temporaryPassword) : null;
            var reply = await _api.ForceGateUserPasswordResetAsync(GatePhone, trimmed, body, ct);
            ReplaceUsers(reply.Users);

            var statusParts = new List<string>(2);
            if (hasTempPassword)
            {
                statusParts.Add($"Temporary password set for {trimmed} (password change required on next sign-in)");
            }
            else if (reply.ResetEmailSent)
            {
                statusParts.Add($"Password reset email sent to {trimmed}");
            }
            else
            {
                statusParts.Add($"Password reset triggered for {trimmed}");
            }

            if (reply.SessionsRevoked > 0)
            {
                statusParts.Add($"{reply.SessionsRevoked} active session(s) revoked");
            }

            BannerMessage = string.Join(" · ", statusParts) + ".";
            if (!string.IsNullOrWhiteSpace(reply.Warning))
            {
                WarningMessage = reply.Warning;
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

    public async Task<ClearUserMfaReply?> ClearUserMfaAsync(
        string username,
        CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        var trimmed = username.Trim();
        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        WarningMessage = null;

        try
        {
            var reply = await _api.ClearGateUserMfaAsync(GatePhone, trimmed, ct);
            ReplaceUsers(reply.Users);

            var total = reply.PasskeysRemoved + reply.BiometricKeysRemoved;
            BannerMessage = total > 0
                ? $"Cleared MFA for {trimmed} ({reply.PasskeysRemoved} passkey(s), {reply.BiometricKeysRemoved} biometric key(s) removed)."
                : $"No MFA credentials were registered for {trimmed}.";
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

    public async Task<bool> ResendInviteAsync(string username, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(username))
        {
            return false;
        }

        var trimmed = username.Trim();
        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        WarningMessage = null;

        try
        {
            await _api.ResendGateUserInviteAsync(GatePhone, trimmed, ct);
            BannerMessage = $"Invite resent to {trimmed}.";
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

    [RelayCommand]
    public async Task<RemoveGateUserReply?> RemoveGateUserAsync(string? username, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        var trimmed = username.Trim();
        var wasResident = Snapshot(GateUsers).Any(u =>
            string.Equals(u.Username, trimmed, StringComparison.OrdinalIgnoreCase)
            && (string.Equals(u.Role, "resident", StringComparison.OrdinalIgnoreCase) || u.PortalUnits is { Count: > 0 }));

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        WarningMessage = null;

        try
        {
            var reply = await _api.RemoveGateUserAsync(GatePhone, trimmed, ct);
            ReplaceUsers(reply.Users);

            if (reply.PortalDeactivated)
            {
                BannerMessage = reply.UserDeleted
                    ? $"Removed {trimmed}: portal access deactivated and portal account removed."
                    : $"Removed {trimmed}: portal access deactivated for this gate.";
                GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                BannerMessage = reply.UserDeleted
                    ? $"Removed {trimmed} from gate and deleted unused account."
                    : $"Removed {trimmed} from gate.";
                if (wasResident)
                {
                    GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
                }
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

    public async Task SaveRequireStrongAdminAsync(bool enabled, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            Prefs = await _api.UpdatePrefsAsync(
                GatePhone,
                new GatePrefsUpdate { RequireStrongAdmin = enabled },
                ct);
            BannerMessage = enabled
                ? "Strong sign-in is now required for admin actions on this gate."
                : "Standard step-up rules restored.";
            GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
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

    public async Task ResolveSuspiciousReportAsync(
        long reportId,
        string reviewNote = "",
        CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.ResolveSuspiciousReportAsync(GatePhone, reportId, reviewNote, ct);
            var reply = await _api.GetSuspiciousReportsAsync(GatePhone, ct);
            ViewModelSyncHelper.SafeReplace(_syncLock, SuspiciousReports, reply.Reports);
            BannerMessage = "Suspicious report resolved.";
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

    public async Task ReviewResidentRequestAsync(
        long requestId,
        string decision,
        bool apply = false,
        string reviewNote = "",
        CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.ReviewResidentRequestAsync(
                GatePhone,
                requestId,
                new ReviewResidentRequestBody(decision, apply, reviewNote),
                ct);
            var reply = await _api.GetAdminResidentRequestsAsync(GatePhone, ct);
            ViewModelSyncHelper.SafeReplace(_syncLock, ResidentRequests, reply.Requests);
            BannerMessage = string.Equals(decision, "approved", StringComparison.OrdinalIgnoreCase)
                ? (apply ? "Resident request approved and applied to working copy." : "Resident request approved.")
                : "Resident request rejected.";
            if (apply)
            {
                GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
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

    public async Task SaveGateConfigAsync(GateConfigDto gateConfig, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(gateConfig);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            Prefs = await _api.UpdatePrefsAsync(
                GatePhone,
                new GatePrefsUpdate { GateConfig = gateConfig },
                ct);
            BannerMessage = "Gate configuration saved.";
            GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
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

    public async Task SaveTrackerEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var nextTracker = enabled
                ? (Prefs?.Tracker ?? new GateTrackerDto()) with { Enabled = true }
                : new GateTrackerDto { Enabled = false, Tracker1 = false, Tracker2 = false, PrevTime1 = null, PrevTime2 = null };
            Prefs = await _api.UpdatePrefsAsync(
                GatePhone,
                new GatePrefsUpdate { Tracker = nextTracker },
                ct);
            BannerMessage = enabled ? "Tracker expansion enabled." : "Tracker expansion disabled.";
            GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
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

    public async Task SaveFeaturesAsync(GateFeaturesDto features, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(features);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            Prefs = await _api.UpdatePrefsAsync(
                GatePhone,
                new GatePrefsUpdate { Features = features },
                ct);
            BannerMessage = "Display features updated.";
            GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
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

    public async Task<bool> ChangeDirDigitsAsync(int digits, bool confirm, CancellationToken ct = default)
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
            await _api.ChangeDirDigitsAsync(GatePhone, digits, confirm, ct);
            DirDigits = digits;
            BannerMessage = $"Changed directory code digits to {digits}. Send to update the gate.";
            GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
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

    public async Task<byte[]?> DownloadWorkingCopyFileAsync(string fileName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        ErrorMessage = null;
        try
        {
            return await _api.DownloadWorkingCopyFileAsync(GatePhone, fileName, ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
    }

    public async Task<CameraSettingsDto?> SaveCamerasAsync(
        SaveCameraSettingsRequest request,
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
            var reply = await _api.SaveCamerasAsync(GatePhone, request, ct);
            Cameras = reply.Settings ?? (await _api.GetCamerasAsync(GatePhone, ct)).Settings;
            BannerMessage = "Camera settings saved. Use Test to verify channels.";
            GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
            return Cameras;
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

    public async Task<CameraTestReply?> TestCamerasAsync(CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.TestCamerasAsync(GatePhone, null, ct);
            LastCameraTest = reply;
            var results = reply.Results ?? reply.Channels ?? [];
            var okCount = results.Count(r => r.Ok);
            if (results.Count > 0)
            {
                BannerMessage = $"Camera test completed: {okCount} of {results.Count} channel(s) responded.";
            }
            else if (reply.Ok)
            {
                BannerMessage = "Camera test succeeded.";
            }
            else
            {
                ErrorMessage = string.IsNullOrWhiteSpace(reply.Error) ? "Camera test failed." : reply.Error;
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

    public async Task<bool> DeleteCamerasAsync(CancellationToken ct = default)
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
            await _api.DeleteCamerasAsync(GatePhone, ct);
            Cameras = null;
            LastCameraTest = null;
            BannerMessage = "Camera settings removed. Saved snapshots were kept.";
            GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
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

    public async Task<bool> DeleteAllSnapshotsAsync(CancellationToken ct = default)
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
            await _api.DeleteAllSnapshotsAsync(GatePhone, ct);
            LastCameraTest = null;
            BannerMessage = "All saved camera snapshots deleted.";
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

    partial void OnPrefsChanged(GatePrefsDto? value) => ApplyAlertSettingsFromPrefs(value);

    public void AddOrUpdateExtraRecipient(AlertExtraRecipient recipient, int? editIndex = null)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        var normalized = NormalizeExtraRecipient(recipient);

        lock (_syncLock)
        {
            if (editIndex is int idx && idx >= 0 && idx < ExtraRecipients.Count)
            {
                ExtraRecipients[idx] = normalized;
            }
            else if (ExtraRecipients.Count < MaxExtraAlertRecipients)
            {
                ExtraRecipients.Add(normalized);
            }
        }
    }

    public void RemoveExtraRecipient(int index)
    {
        lock (_syncLock)
        {
            if (index >= 0 && index < ExtraRecipients.Count)
            {
                ExtraRecipients.RemoveAt(index);
            }
        }
    }

    public async Task SaveAlertSettingsAsync(
        GateAlertSettings? overrideSettings = null,
        CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        var source = overrideSettings ?? new GateAlertSettings
        {
            RepeatedDenied = new RepeatedDeniedRule
            {
                Enabled = RepeatedDeniedEnabled,
                Threshold = RepeatedDeniedThreshold,
                WindowMinutes = RepeatedDeniedWindowMinutes,
            },
            ExtraRecipients = [.. Snapshot(ExtraRecipients)],
        };

        var sanitized = SanitizeGateAlertSettings(source);
        if (sanitized.ExtraRecipients.Count > MaxExtraAlertRecipients)
        {
            ErrorMessage = $"At most {MaxExtraAlertRecipients} extra email recipients are allowed.";
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            Prefs = await _api.UpdatePrefsAsync(
                GatePhone,
                new GatePrefsUpdate { Alerts = sanitized },
                ct);
            BannerMessage = "Alert settings saved.";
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

    public async Task<TestAlertReply?> SendTestAlertAsync(
        string category = AlertCategories.GateFailures,
        CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.SendTestGateAlertAsync(GatePhone, category, ct);
            LastTestAlertResult = reply;
            BannerMessage = reply.Emailed > 0 || reply.Pushed > 0
                ? $"Test alert sent (emailed {reply.Emailed}, pushed {reply.Pushed})."
                : "Test alert triggered — no recipients matched this category.";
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

    private void ApplyAlertSettingsFromPrefs(GatePrefsDto? prefs)
    {
        var alerts = prefs?.Alerts ?? GateAlertSettings.CreateDefault();
        var rule = alerts.RepeatedDenied ?? new RepeatedDeniedRule();

        RepeatedDeniedEnabled = rule.Enabled;
        RepeatedDeniedThreshold = Math.Clamp(rule.Threshold, MinRepeatedDeniedThreshold, MaxRepeatedDeniedThreshold);
        RepeatedDeniedWindowMinutes = Math.Clamp(rule.WindowMinutes, MinRepeatedDeniedWindowMinutes, MaxRepeatedDeniedWindowMinutes);

        var copied = (alerts.ExtraRecipients ?? [])
            .Take(MaxExtraAlertRecipients)
            .Select(NormalizeExtraRecipient)
            .ToList();
        ViewModelSyncHelper.SafeReplace(_syncLock, ExtraRecipients, copied);
    }

    private static GateAlertSettings SanitizeGateAlertSettings(GateAlertSettings settings)
    {
        var rule = settings.RepeatedDenied ?? new RepeatedDeniedRule();
        return new GateAlertSettings
        {
            RepeatedDenied = new RepeatedDeniedRule
            {
                Enabled = rule.Enabled,
                Threshold = Math.Clamp(rule.Threshold, MinRepeatedDeniedThreshold, MaxRepeatedDeniedThreshold),
                WindowMinutes = Math.Clamp(rule.WindowMinutes, MinRepeatedDeniedWindowMinutes, MaxRepeatedDeniedWindowMinutes),
            },
            ExtraRecipients = (settings.ExtraRecipients ?? [])
                .Select(NormalizeExtraRecipient)
                .Where(static r => !string.IsNullOrWhiteSpace(r.Email))
                .ToList(),
        };
    }

    private static AlertExtraRecipient NormalizeExtraRecipient(AlertExtraRecipient recipient)
    {
        var validKeys = new HashSet<string>(AlertCategories.All.Select(static c => c.Key), StringComparer.Ordinal);
        var categories = (recipient.Categories ?? [])
            .Where(c => !string.IsNullOrWhiteSpace(c) && validKeys.Contains(c))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var trimmedLabel = (recipient.Label ?? string.Empty).Trim();
        return new AlertExtraRecipient
        {
            Email = (recipient.Email ?? string.Empty).Trim(),
            Label = trimmedLabel.Length > 0 ? trimmedLabel : null,
            Categories = categories,
        };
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
            _loadedGatePhone = null;
            _loadedSession = default;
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

    private static async Task<T?> SafeCallAsync<T>(Func<Task<T>> action, CancellationToken ct)
        where T : class
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }
}
