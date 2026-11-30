using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class InsightsViewModel : ObservableObject
{
    private readonly DoorkingApiClient _api;

    public InsightsViewModel(DoorkingApiClient api)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        GatePhone = string.Empty;
        Days = 90;
    }

    public ObservableCollection<DormantEntryDto> Dormant { get; } = [];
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

            await Task.WhenAll(auditTask, reportsTask, requestsTask).ConfigureAwait(false);

            var audit = auditTask.Result;
            Audit = audit;
            Days = audit.Days;

            Dormant.Clear();
            foreach (var item in audit.Dormant)
            {
                Dormant.Add(item);
            }

            UnknownCards.Clear();
            foreach (var item in audit.UnknownCards)
            {
                UnknownCards.Add(item);
            }

            EntryCodes.Clear();
            foreach (var item in audit.EntryCodes)
            {
                EntryCodes.Add(item);
            }

            SuspiciousReports.Clear();
            if (reportsTask.Result is not null)
            {
                foreach (var report in reportsTask.Result.Reports)
                {
                    SuspiciousReports.Add(report);
                }
            }

            ResidentRequests.Clear();
            if (requestsTask.Result is not null)
            {
                foreach (var request in requestsTask.Result.Requests)
                {
                    ResidentRequests.Add(request);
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
            await _api.ResolveSuspiciousReportAsync(GatePhone, reportId, reviewNote, ct).ConfigureAwait(false);
            var reply = await _api.GetSuspiciousReportsAsync(GatePhone, ct).ConfigureAwait(false);
            SuspiciousReports.Clear();
            foreach (var report in reply.Reports)
            {
                SuspiciousReports.Add(report);
            }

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
            await _api.ReviewResidentRequestAsync(GatePhone, requestId, body, ct).ConfigureAwait(false);
            var reply = await _api.GetAdminResidentRequestsAsync(GatePhone, ct).ConfigureAwait(false);
            ResidentRequests.Clear();
            foreach (var request in reply.Requests)
            {
                ResidentRequests.Add(request);
            }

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
