using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class HistoryViewModel : ObservableObject
{
    private readonly DoorkingApiClient _api;
    private readonly object _syncLock = new();
    private readonly LoadCancellationScope _loadScope = new();
    private string? _loadedGatePhone;
    private (string? ServerUrl, string? Token) _loadedSession;

    private readonly GateResourceRegistry _resources;
    private readonly GatePageSession _page;

    public HistoryViewModel(DoorkingApiClient api, GateResourceRegistry? resources = null)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _resources = resources ?? new GateResourceRegistry(api);
        _page = new GatePageSession(_resources);
        GatePhone = string.Empty;
    }

    partial void OnGatePhoneChanged(string value)
    {
        _page.Restart();
        IsBusy = false;
        ErrorMessage = null;
        BannerMessage = null;
    }

    private Task<T> RunActionAsync<T>(T whenStopped, Func<GateAction, Task<T>> body)
    {
        ErrorMessage = null;
        BannerMessage = null;
        return _page.RunAsync(
            _resources.ForGate(GatePhone), busy => IsBusy = busy, error => ErrorMessage = error, whenStopped, body);
    }

    /// <summary>History event action label: <c>bridge</c> is shown as "Bridge device"; other actions are shown as sent.</summary>
    public static string FormatEventAction(string? action)
    {
        var value = (action ?? string.Empty).Trim();
        return string.Equals(value, "bridge", StringComparison.OrdinalIgnoreCase) ? "Bridge device" : value;
    }

    public IReadOnlyList<T> Snapshot<T>(ObservableCollection<T> source) =>
        ViewModelSyncHelper.Snapshot(_syncLock, source);

    public ObservableCollection<PullArchiveEntryDto> PastPulls { get; } = [];
    public ObservableCollection<HistoryEventDto> Events { get; } = [];
    public ObservableCollection<LoginAuditEntryDto> LoginAudit { get; } = [];
    public ObservableCollection<OutboxEmailInfo> Emails { get; } = [];

    [ObservableProperty]
    public partial string GatePhone { get; set; }

    [ObservableProperty]
    public partial PullArchiveDiffReply? SelectedPullDiff { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsLoadingLoginAudit { get; set; }

    [ObservableProperty]
    public partial bool LoginAuditLoaded { get; set; }

    [ObservableProperty]
    public partial string? LoginAuditError { get; set; }

    [ObservableProperty]
    public partial bool EmailEnabled { get; set; }

    [ObservableProperty]
    public partial bool EmailsLoading { get; set; }

    [ObservableProperty]
    public partial bool EmailsLoaded { get; set; }

    [ObservableProperty]
    public partial string? EmailsError { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? BannerMessage { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public void InvalidateCache()
    {
        _loadedGatePhone = null;
        _loadedSession = default;
        LoginAuditLoaded = false;
        EmailsLoaded = false;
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
            if (!string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
                _loadedGatePhone = null;
                SelectedPullDiff = null;
                LoginAuditLoaded = false;
                LoginAuditError = null;
                ViewModelSyncHelper.SafeReplace(_syncLock, LoginAudit, Array.Empty<LoginAuditEntryDto>());

                EmailsLoaded = false;
                EmailsError = null;
                EmailEnabled = false;
                ViewModelSyncHelper.SafeReplace(_syncLock, Emails, Array.Empty<OutboxEmailInfo>());
            }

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
            var historyTask = _api.GetHistoryAsync(targetPhone, loadToken);
            var archiveTask = ViewModelApiHelper.TryApiCallAsync(() => _api.GetPullArchiveAsync(targetPhone, loadToken), loadToken);

            await Task.WhenAll(historyTask, archiveTask);

            if (loadToken.IsCancellationRequested || !_loadScope.IsCurrent(version))
            {
                return;
            }

            var history = historyTask.Result;
            ViewModelSyncHelper.SafeReplace(_syncLock, Events, history.Events);
            ViewModelSyncHelper.SafeReplace(_syncLock, PastPulls, archiveTask.Result?.Pulls);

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

    public async Task LoadLoginAuditAsync(bool force = false, CancellationToken ct = default)
    {
        if (IsLoadingLoginAudit || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        if (LoginAuditLoaded && !force)
        {
            return;
        }

        IsLoadingLoginAudit = true;
        LoginAuditError = null;

        try
        {
            var reply = await _api.GetLoginAuditAsync(GatePhone, ct);
            ViewModelSyncHelper.SafeReplace(_syncLock, LoginAudit, reply.Entries);
            LoginAuditLoaded = true;
        }
        catch (Exception ex)
        {
            LoginAuditError = ex.Message;
        }
        finally
        {
            IsLoadingLoginAudit = false;
        }
    }

    public async Task LoadEmailsAsync(bool force = false, int limit = 50, CancellationToken ct = default)
    {
        if (EmailsLoading || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        if (EmailsLoaded && !force)
        {
            return;
        }

        EmailsLoading = true;
        EmailsError = null;

        try
        {
            var reply = await _api.GetGateEmailsAsync(GatePhone, limit, ct);
            EmailEnabled = reply.EmailEnabled;
            ViewModelSyncHelper.SafeReplace(_syncLock, Emails, reply.Emails);
            EmailsLoaded = true;
        }
        catch (Exception ex)
        {
            EmailsError = ex.Message;
        }
        finally
        {
            EmailsLoading = false;
        }
    }

    [RelayCommand]
    public async Task RevertEventAsync(string? eventId, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(eventId))
        {
            return;
        }

        await RunActionAsync(false, async action =>
        {
            await action.SaveAsync(_api.RevertHistoryAsync(action.Phone, eventId, ct));
            BannerMessage = "Change reverted in working copy.";
            await action.ReadAsync(LoadInternalAsync(action.Phone, force: true, ct));
            return true;
        });
    }

    [RelayCommand]
    public async Task<PullArchiveDiffReply?> DiffPullAsync(long pullId, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        return await RunActionAsync<PullArchiveDiffReply?>(null, async action =>
        {
            var diff = await action.ReadAsync(_api.DiffPullArchiveAsync(action.Phone, pullId, ct));
            SelectedPullDiff = diff;
            return diff;
        });
    }

    [RelayCommand]
    public async Task RestorePullAsync(long pullId, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        await RunActionAsync(false, async action =>
        {
            await action.SaveAsync(_api.RestorePullArchiveAsync(action.Phone, pullId, ct));
            SelectedPullDiff = null;
            BannerMessage = "Pull archive restored to working copy.";
            await action.ReadAsync(LoadInternalAsync(action.Phone, force: true, ct));
            return true;
        });
    }

}
