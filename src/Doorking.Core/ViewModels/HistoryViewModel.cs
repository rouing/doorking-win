using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class HistoryViewModel : ObservableObject
{
    private readonly DoorkingApiClient _api;
    private readonly object _syncLock = new();

    public HistoryViewModel(DoorkingApiClient api)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        GatePhone = string.Empty;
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

    [RelayCommand]
    public async Task LoadAsync(string? phone = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(phone))
        {
            if (!string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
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

        if (string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsLoading = true;
        ErrorMessage = null;

        try
        {
            var historyTask = _api.GetHistoryAsync(GatePhone, ct);
            var archiveTask = SafeCallAsync(() => _api.GetPullArchiveAsync(GatePhone, ct));

            await Task.WhenAll(historyTask, archiveTask);

            var history = historyTask.Result;
            ViewModelSyncHelper.SafeReplace(_syncLock, Events, history.Events);
            ViewModelSyncHelper.SafeReplace(_syncLock, PastPulls, archiveTask.Result?.Pulls);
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

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.RevertHistoryAsync(GatePhone, eventId, ct);
            BannerMessage = "Change reverted in working copy.";
            await LoadAsync(GatePhone, ct);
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
    public async Task<PullArchiveDiffReply?> DiffPullAsync(long pullId, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;

        try
        {
            var diff = await _api.DiffPullArchiveAsync(GatePhone, pullId, ct);
            SelectedPullDiff = diff;
            return diff;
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
    public async Task RestorePullAsync(long pullId, CancellationToken ct = default)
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
            await _api.RestorePullArchiveAsync(GatePhone, pullId, ct);
            SelectedPullDiff = null;
            BannerMessage = "Pull archive restored to working copy.";
            await LoadAsync(GatePhone, ct);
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
