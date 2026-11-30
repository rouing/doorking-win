using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class ResidentPortalViewModel : ObservableObject, IDisposable
{
    private readonly DoorkingApiClient _api;
    private readonly GateSseClient _sseClient;
    private readonly object _syncLock = new();
    private readonly SynchronizationContext? _syncContext;
    private CancellationTokenSource? _sseCts;

    public ResidentPortalViewModel(DoorkingApiClient api, GateSseClient sseClient)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _sseClient = sseClient ?? throw new ArgumentNullException(nameof(sseClient));
        _syncContext = SynchronizationContext.Current;

        GatePhone = string.Empty;
        Status = new PortalStatusReply();
    }

    public IReadOnlyList<T> Snapshot<T>(ObservableCollection<T> source) =>
        ViewModelSyncHelper.Snapshot(_syncLock, source);

    public ObservableCollection<PortalUnitSummaryDto> Units { get; } = [];
    public ObservableCollection<BuzzRelayLabelDto> Relays { get; } = [];
    public ObservableCollection<PortalCardDto> Cards { get; } = [];
    public ObservableCollection<TransactionRowDto> Activity { get; } = [];
    public ObservableCollection<ResidentRequestDto> Requests { get; } = [];

    [ObservableProperty]
    public partial string GatePhone { get; set; }

    [ObservableProperty]
    public partial string? SelectedUnitCode { get; set; }

    [ObservableProperty]
    public partial PortalMeReply? Me { get; set; }

    [ObservableProperty]
    public partial PortalStatusReply Status { get; set; }

    [ObservableProperty]
    public partial bool ShowSnapshots { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsRefreshing { get; set; }

    [ObservableProperty]
    public partial int? BuzzingRelay { get; set; }

    [ObservableProperty]
    public partial bool IsRerollBusy { get; set; }

    [ObservableProperty]
    public partial bool IsVisibilityBusy { get; set; }

    [ObservableProperty]
    public partial string? VisibilityStatusText { get; set; }

    [ObservableProperty]
    public partial bool IsRequestBusy { get; set; }

    [ObservableProperty]
    public partial bool IsPdfBusy { get; set; }

    [ObservableProperty]
    public partial string? BannerMessage { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    [RelayCommand]
    public Task LoadAsync(string? phone = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(phone))
        {
            GatePhone = phone;
        }

        return LoadInternalAsync(initial: true, codeOverride: SelectedUnitCode, ct);
    }

    [RelayCommand]
    public Task RefreshAsync(CancellationToken ct = default) =>
        LoadInternalAsync(initial: false, codeOverride: SelectedUnitCode, ct);

    [RelayCommand]
    public async Task SelectUnitAsync(string? directoryCode, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(directoryCode)
            || string.Equals(directoryCode, SelectedUnitCode, StringComparison.Ordinal))
        {
            return;
        }

        SelectedUnitCode = directoryCode;
        BannerMessage = null;
        VisibilityStatusText = null;
        await LoadInternalAsync(initial: false, codeOverride: directoryCode, ct);
    }

    [RelayCommand]
    public async Task BuzzAsync(BuzzRelayLabelDto? relay, CancellationToken ct = default)
    {
        if (relay is null || BuzzingRelay is not null || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        BuzzingRelay = relay.Relay;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var response = await _api.PortalBuzzAsync(
                GatePhone,
                new BuzzRequest(relay.Relay, SelectedUnitCode),
                ct);

            var label = string.IsNullOrWhiteSpace(relay.Name) ? $"Relay {relay.Relay}" : relay.Name;
            BannerMessage = response.AlreadyOpen ? $"{label} is already open." : $"{label} opened.";

            if (response.CooldownSeconds is int cooldown)
            {
                Status = Status with { Available = true, CooldownSeconds = Math.Max(0, cooldown) };
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            BuzzingRelay = null;
        }
    }

    [RelayCommand]
    public async Task RerollCodeAsync(CancellationToken ct = default)
    {
        if (IsRerollBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsRerollBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reroll = await _api.PortalRerollCodeAsync(GatePhone, SelectedUnitCode, ct);
            BannerMessage = $"New entry code generated: {reroll.EntryCode}";
            await LoadInternalAsync(initial: false, codeOverride: SelectedUnitCode, ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsRerollBusy = false;
        }
    }

    public async Task SetDirectoryHiddenAsync(bool hidden, CancellationToken ct = default)
    {
        if (IsVisibilityBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsVisibilityBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.SetPortalVisibilityAsync(
                GatePhone,
                new PortalVisibilityRequest(hidden, SelectedUnitCode),
                ct);

            if (Me is not null)
            {
                Me = Me with { Unit = Me.Unit with { Hidden = reply.Hidden } };
            }

            var actionLabel = reply.Hidden ? "Hidden from directory" : "Shown in directory";
            var isSyncing = reply.SyncedToGate is { } synced
                && (synced.ValueKind == JsonValueKind.True
                    || (synced.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(synced.GetString())));

            if (isSyncing)
            {
                VisibilityStatusText = $"{actionLabel} — syncing to gate now.";
                BannerMessage = VisibilityStatusText;
            }
            else if (!string.IsNullOrWhiteSpace(reply.NextScheduledSend))
            {
                var nextLocal = TimestampFormatter.FormatLocalDateTime(reply.NextScheduledSend);
                var eta = string.IsNullOrWhiteSpace(nextLocal) ? reply.NextScheduledSend : nextLocal;
                VisibilityStatusText = $"{actionLabel} — saved (next scheduled sync: {eta}).";
                BannerMessage = VisibilityStatusText;
            }
            else
            {
                VisibilityStatusText = $"{actionLabel} — saved to working copy (pending sync to gate).";
                BannerMessage = VisibilityStatusText;
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsVisibilityBusy = false;
        }
    }

    public async Task ReportSuspiciousActivityAsync(
        TransactionRowDto row,
        string note,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(row.TxKey))
        {
            return;
        }

        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var request = new PortalReportRequest(
                txKey: row.TxKey,
                txSource: string.IsNullOrWhiteSpace(row.Source) ? "gate" : row.Source,
                note: note,
                code: SelectedUnitCode);

            await _api.ReportSuspiciousActivityAsync(GatePhone, request, ct);
            BannerMessage = "Activity reported to management.";
            await LoadInternalAsync(initial: false, codeOverride: SelectedUnitCode, ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public async Task CreateRequestAsync(
        string kind,
        string note,
        Dictionary<string, string>? payload = null,
        CancellationToken ct = default)
    {
        if (IsRequestBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsRequestBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var body = new CreateResidentRequestBody(kind, payload, note, SelectedUnitCode);
            await _api.CreatePortalRequestAsync(GatePhone, body, ct);
            BannerMessage = "Request submitted.";
            await LoadInternalAsync(initial: false, codeOverride: SelectedUnitCode, ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsRequestBusy = false;
        }
    }

    public async Task<byte[]?> DownloadInstructionsPdfAsync(CancellationToken ct = default)
    {
        if (IsPdfBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        IsPdfBusy = true;
        ErrorMessage = null;

        try
        {
            return await _api.DownloadPortalInstructionsPdfAsync(GatePhone, SelectedUnitCode, ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            IsPdfBusy = false;
        }
    }

    public void StartLiveUpdates()
    {
        if (string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        StopLiveUpdates();
        _sseCts = new CancellationTokenSource();
        var token = _sseCts.Token;
        var phone = GatePhone;

        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var update in _sseClient.StreamPortalEventsAsync(phone, token).ConfigureAwait(false))
                {
                    var latest = update;
                    ViewModelSyncHelper.PostToContext(_syncContext, () => Status = latest);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Expected on shutdown.
            }
        }, token);
    }

    public void StopLiveUpdates()
    {
        var cts = Interlocked.Exchange(ref _sseCts, null);
        if (cts is not null)
        {
            cts.Cancel();
            cts.Dispose();
        }
    }

    private async Task LoadInternalAsync(bool initial, string? codeOverride, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsLoading = initial;
        IsRefreshing = !initial;
        ErrorMessage = null;

        try
        {
            var me = await _api.GetPortalMeAsync(GatePhone, codeOverride, ct);
            var activeCode = codeOverride ?? me.Unit.DirectoryCode;

            var statusTask = SafeCallAsync(() => _api.GetPortalStatusAsync(GatePhone, ct), new PortalStatusReply());
            var activityTask = SafeCallAsync<PortalActivityReply?>(
                async () => await _api.GetPortalActivityAsync(GatePhone, activeCode, ct).ConfigureAwait(false),
                null);
            var requestsTask = SafeCallAsync<PortalRequestsReply?>(
                async () => await _api.GetPortalRequestsAsync(GatePhone, ct).ConfigureAwait(false),
                null);

            await Task.WhenAll(statusTask, activityTask, requestsTask);

            Me = me;
            SelectedUnitCode = me.Unit.DirectoryCode;
            Status = statusTask.Result;

            ViewModelSyncHelper.SafeReplace(_syncLock, Units, me.Units);
            ViewModelSyncHelper.SafeReplace(_syncLock, Relays, me.Portal.BuzzRelayLabels);
            ViewModelSyncHelper.SafeReplace(_syncLock, Cards, me.Unit.Cards);

            var activityReply = activityTask.Result;
            ShowSnapshots = activityReply?.ShowSnapshots == true;
            ViewModelSyncHelper.SafeReplace(_syncLock, Activity, activityReply?.Rows);

            var requestsReply = requestsTask.Result;
            ViewModelSyncHelper.SafeReplace(_syncLock, Requests, requestsReply?.Requests);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsLoading = false;
            IsRefreshing = false;
        }
    }

    private static async Task<T> SafeCallAsync<T>(Func<Task<T>> action, T fallback)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch
        {
            return fallback;
        }
    }

    public void Dispose() => StopLiveUpdates();
}
