using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed class UnknownCardDisplayItem
{
    public UnknownCardDisplayItem(
        UnknownCardActivityDto card,
        string lastMinute,
        bool hasSnapshot,
        IReadOnlyList<string> snapshotFiles)
    {
        Card = card ?? throw new ArgumentNullException(nameof(card));
        LastMinute = lastMinute ?? string.Empty;
        HasSnapshot = hasSnapshot;
        SnapshotFiles = snapshotFiles ?? [];
    }

    public UnknownCardActivityDto Card { get; }
    public string CardNumber => Card.CardNumber;
    public int Uses => Card.Uses;
    public int Admits => Card.Admits;
    public int Denies => Card.Denies;
    public string LastSeen => Card.LastSeen;
    public string LastMinute { get; }
    public bool HasSnapshot { get; }
    public IReadOnlyList<string> SnapshotFiles { get; }
}

public sealed partial class InsightsViewModel : ObservableObject
{
    private readonly DoorkingApiClient _api;
    private readonly object _syncLock = new();
    private readonly LoadCancellationScope _loadScope = new();
    private string? _loadedGatePhone;
    private int _loadedDays;
    private int _loadedRequestedDays;
    private (string? ServerUrl, string? Token) _loadedSession;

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
    public ObservableCollection<UnknownCardDisplayItem> UnknownCardItems { get; } = [];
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

    public void InvalidateCache()
    {
        _loadedGatePhone = null;
        _loadedDays = 0;
        _loadedRequestedDays = 0;
        _loadedSession = default;
        _loadScope.CancelActive();
    }

    [RelayCommand]
    public Task RefreshAsync(CancellationToken ct = default) => LoadInternalAsync(GatePhone, Days, force: true, ct);

    public Task LoadAsync(string phone, int? days = null, CancellationToken ct = default) =>
        LoadInternalAsync(phone, days, force: false, ct);

    public Task SetDaysAsync(int days, CancellationToken ct = default) =>
        LoadInternalAsync(GatePhone, days, force: false, ct);

    private async Task LoadInternalAsync(string? phone, int? days, bool force, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(phone))
        {
            GatePhone = phone;
        }

        if (days.HasValue && days.Value > 0)
        {
            Days = days.Value;
        }

        var targetPhone = GatePhone;
        var targetDays = Days;
        if (string.IsNullOrWhiteSpace(targetPhone))
        {
            return;
        }

        var session = _api.CurrentSessionIdentity;
        if (!force
            && string.Equals(_loadedGatePhone, targetPhone, StringComparison.Ordinal)
            && (_loadedDays == targetDays || _loadedRequestedDays == targetDays)
            && _loadedSession == session)
        {
            return;
        }

        if (!string.Equals(_loadedGatePhone, targetPhone, StringComparison.Ordinal))
        {
            _loadedGatePhone = null;
            _loadedDays = 0;
            _loadedRequestedDays = 0;
        }

        var (loadCts, version) = _loadScope.Begin(ct);
        var loadToken = loadCts.Token;

        IsLoading = true;
        ErrorMessage = null;

        try
        {
            var auditTask = _api.GetAuditAsync(targetPhone, targetDays, loadToken);
            var reportsTask = SafeCallAsync(() => _api.GetSuspiciousReportsAsync(targetPhone, loadToken), loadToken);
            var requestsTask = SafeCallAsync(() => _api.GetAdminResidentRequestsAsync(targetPhone, loadToken), loadToken);
            var snapshotsTask = SafeCallAsync(() => _api.GetSnapshotsAsync(targetPhone, loadToken), loadToken);
            var txTask = SafeCallAsync(() => _api.GetTransactionsAsync(targetPhone, null, loadToken), loadToken);

            await Task.WhenAll(auditTask, reportsTask, requestsTask, snapshotsTask, txTask);

            if (loadToken.IsCancellationRequested || !_loadScope.IsCurrent(version))
            {
                return;
            }

            var audit = auditTask.Result;
            var snapshots = snapshotsTask.Result?.Snapshots;
            var txRows = txTask.Result?.Transactions?.Rows;

            List<UnknownCardDisplayItem> unknownDisplay = audit.UnknownCards.Count > 0
                ? await Task.Run(() => BuildUnknownCardItems(audit.UnknownCards, snapshots, txRows), loadToken)
                : [];

            if (loadToken.IsCancellationRequested || !_loadScope.IsCurrent(version))
            {
                return;
            }

            Audit = audit;
            Days = audit.Days;

            ViewModelSyncHelper.SafeReplace(_syncLock, Dormant, audit.Dormant);
            ViewModelSyncHelper.SafeReplace(_syncLock, DormantCards, audit.DormantCards);
            ViewModelSyncHelper.SafeReplace(_syncLock, DormantCodes, audit.DormantCodes);
            ViewModelSyncHelper.SafeReplace(_syncLock, UnknownCards, audit.UnknownCards);
            ViewModelSyncHelper.SafeReplace(_syncLock, UnknownCardItems, unknownDisplay);
            ViewModelSyncHelper.SafeReplace(_syncLock, EntryCodes, audit.EntryCodes);
            ViewModelSyncHelper.SafeReplace(_syncLock, SuspiciousReports, reportsTask.Result?.Reports);
            ViewModelSyncHelper.SafeReplace(_syncLock, ResidentRequests, requestsTask.Result?.Requests);

            _loadedGatePhone = targetPhone;
            _loadedDays = audit.Days;
            _loadedRequestedDays = targetDays;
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

    private static List<UnknownCardDisplayItem> BuildUnknownCardItems(
        IReadOnlyList<UnknownCardActivityDto> unknownCards,
        Dictionary<string, SnapshotMinuteDto>? snapshots,
        IReadOnlyList<TransactionRowDto>? txRows)
    {
        Dictionary<string, TransactionRowDto>? txByNumber = null;
        if (txRows is { Count: > 0 })
        {
            txByNumber = new Dictionary<string, TransactionRowDto>(txRows.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var tx in txRows)
            {
                if (string.IsNullOrWhiteSpace(tx.Number) || string.IsNullOrWhiteSpace(tx.Minute))
                {
                    continue;
                }

                var key = tx.Number.Trim();
                if (key.Length > 0)
                {
                    txByNumber.TryAdd(key, tx);
                }
            }
        }

        Dictionary<string, (string LocalMinute, string UtcMinute)?>? parsedTimestamps = null;
        var items = new List<UnknownCardDisplayItem>(unknownCards.Count);
        foreach (var card in unknownCards)
        {
            TransactionRowDto? matchedTx = null;
            if (txByNumber is not null && !string.IsNullOrWhiteSpace(card.CardNumber))
            {
                txByNumber.TryGetValue(card.CardNumber.Trim(), out matchedTx);
            }

            var minute = matchedTx?.Minute ?? string.Empty;
            IReadOnlyList<string> files = matchedTx?.SnapshotFiles ?? [];
            var hasSnapshot = false;

            if (string.IsNullOrWhiteSpace(minute) && !string.IsNullOrWhiteSpace(card.LastSeen))
            {
                parsedTimestamps ??= new Dictionary<string, (string LocalMinute, string UtcMinute)?>(StringComparer.Ordinal);
                if (!parsedTimestamps.TryGetValue(card.LastSeen, out var cachedMinutes))
                {
                    if (DateTimeOffset.TryParse(card.LastSeen, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
                    {
                        cachedMinutes = (
                            dto.ToLocalTime().ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture),
                            dto.UtcDateTime.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture));
                    }

                    parsedTimestamps[card.LastSeen] = cachedMinutes;
                }

                if (cachedMinutes is var (localMinute, utcMinute))
                {
                    if (snapshots is not null && snapshots.TryGetValue(localMinute, out var localSnap) && localSnap.Files.Count > 0)
                    {
                        minute = localMinute;
                        files = localSnap.Files;
                        hasSnapshot = true;
                    }
                    else if (snapshots is not null && snapshots.TryGetValue(utcMinute, out var utcSnap) && utcSnap.Files.Count > 0)
                    {
                        minute = utcMinute;
                        files = utcSnap.Files;
                        hasSnapshot = true;
                    }
                    else
                    {
                        minute = localMinute;
                    }
                }
            }

            if (!hasSnapshot && !string.IsNullOrWhiteSpace(minute) && snapshots is not null
                && snapshots.TryGetValue(minute, out var minuteSnap)
                && minuteSnap.Files.Count > 0)
            {
                files = minuteSnap.Files;
                hasSnapshot = true;
            }
            else if (!hasSnapshot && matchedTx is { Camera: true })
            {
                hasSnapshot = true;
            }

            items.Add(new UnknownCardDisplayItem(card, minute, hasSnapshot, files));
        }

        return items;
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
