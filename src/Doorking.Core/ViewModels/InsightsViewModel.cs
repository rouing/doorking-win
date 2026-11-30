using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class InsightsViewModel : ObservableObject
{
    private readonly DoorkingApiClient _api;
    private readonly object _syncLock = new();

    public InsightsViewModel(DoorkingApiClient api)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        GatePhone = string.Empty;
        Days = 90;
    }

    public IReadOnlyList<T> Snapshot<T>(ObservableCollection<T> source) =>
        ViewModelSyncHelper.Snapshot(_syncLock, source);

    public ObservableCollection<DormantEntryDto> Dormant { get; } = [];
    public ObservableCollection<DormantCardEntryDto> DormantCards { get; } = [];
    public ObservableCollection<DormantCodeEntryDto> DormantCodes { get; } = [];
    public ObservableCollection<UnknownCardActivityDto> UnknownCards { get; } = [];
    public ObservableCollection<EntryCodeUsageDto> EntryCodes { get; } = [];
    public ObservableCollection<SuspiciousReportDto> SuspiciousReports { get; } = [];
    public ObservableCollection<ResidentRequestDto> ResidentRequests { get; } = [];

    [ObservableProperty]
    public partial string GatePhone { get; set; }

    [ObservableProperty]
    public partial int Days { get; set; }

    [ObservableProperty]
    public partial AccessAuditReply? Audit { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? BannerMessage { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    [RelayCommand]
    public Task RefreshAsync(CancellationToken ct = default) => LoadAsync(GatePhone, Days, ct);

    public async Task LoadAsync(string phone, int? days = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(phone))
        {
            GatePhone = phone;
        }

        if (days.HasValue && days.Value > 0)
        {
            Days = days.Value;
        }

        if (string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsLoading = true;
        ErrorMessage = null;

        try
        {
            var auditTask = _api.GetAuditAsync(GatePhone, Days, ct);
            var reportsTask = SafeCallAsync(() => _api.GetSuspiciousReportsAsync(GatePhone, ct));
            var requestsTask = SafeCallAsync(() => _api.GetAdminResidentRequestsAsync(GatePhone, ct));

            await Task.WhenAll(auditTask, reportsTask, requestsTask);

            var audit = auditTask.Result;
            Audit = audit;
            Days = audit.Days;

            ViewModelSyncHelper.SafeReplace(_syncLock, Dormant, audit.Dormant);
            ViewModelSyncHelper.SafeReplace(_syncLock, DormantCards, audit.DormantCards);
            ViewModelSyncHelper.SafeReplace(_syncLock, DormantCodes, audit.DormantCodes);
            ViewModelSyncHelper.SafeReplace(_syncLock, UnknownCards, audit.UnknownCards);
            ViewModelSyncHelper.SafeReplace(_syncLock, EntryCodes, audit.EntryCodes);
            ViewModelSyncHelper.SafeReplace(_syncLock, SuspiciousReports, reportsTask.Result?.Reports);
            ViewModelSyncHelper.SafeReplace(_syncLock, ResidentRequests, requestsTask.Result?.Requests);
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

    public async Task ResolveReportAsync(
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

    public async Task ReviewRequestAsync(
        long requestId,
        ReviewResidentRequestBody body,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.ReviewResidentRequestAsync(GatePhone, requestId, body, ct);
            var reply = await _api.GetAdminResidentRequestsAsync(GatePhone, ct);
            ViewModelSyncHelper.SafeReplace(_syncLock, ResidentRequests, reply.Requests);

            BannerMessage = string.Equals(body.Decision, "approved", StringComparison.OrdinalIgnoreCase)
                ? "Resident request approved."
                : "Resident request reviewed.";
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

    public Task ReviewRequestAsync(
        long requestId,
        string decision,
        bool apply = false,
        string reviewNote = "",
        CancellationToken ct = default) =>
        ReviewRequestAsync(requestId, new ReviewResidentRequestBody(decision, apply, reviewNote), ct);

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
