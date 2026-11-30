using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class ResidentPortalViewModel : ObservableObject, IDisposable
{
    private readonly DoorkingApiClient _api;
    private readonly GateSseClient _sseClient;
    private CancellationTokenSource? _sseCts;

    public ResidentPortalViewModel(DoorkingApiClient api, GateSseClient sseClient)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _sseClient = sseClient ?? throw new ArgumentNullException(nameof(sseClient));

        GatePhone = string.Empty;
        Status = new PortalStatusReply();
    }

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
        await LoadInternalAsync(initial: false, codeOverride: directoryCode, ct).ConfigureAwait(false);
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
                ct).ConfigureAwait(false);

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
            var reroll = await _api.PortalRerollCodeAsync(GatePhone, SelectedUnitCode, ct).ConfigureAwait(false);
            BannerMessage = $"New entry code generated: {reroll.EntryCode}";
            await LoadInternalAsync(initial: false, codeOverride: SelectedUnitCode, ct).ConfigureAwait(false);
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

            await _api.ReportSuspiciousActivityAsync(GatePhone, request, ct).ConfigureAwait(false);
            BannerMessage = "Activity reported to management.";
            await LoadInternalAsync(initial: false, codeOverride: SelectedUnitCode, ct).ConfigureAwait(false);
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
            await _api.CreatePortalRequestAsync(GatePhone, body, ct).ConfigureAwait(false);
            BannerMessage = "Request submitted.";
            await LoadInternalAsync(initial: false, codeOverride: SelectedUnitCode, ct).ConfigureAwait(false);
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
            return await _api.DownloadPortalInstructionsPdfAsync(GatePhone, SelectedUnitCode, ct)
                .ConfigureAwait(false);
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
                    Status = update;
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
            var me = await _api.GetPortalMeAsync(GatePhone, codeOverride, ct).ConfigureAwait(false);
            var activeCode = codeOverride ?? me.Unit.DirectoryCode;

            var statusTask = SafeCallAsync(() => _api.GetPortalStatusAsync(GatePhone, ct), new PortalStatusReply());
            var activityTask = SafeCallAsync<PortalActivityReply?>(
                async () => await _api.GetPortalActivityAsync(GatePhone, activeCode, ct).ConfigureAwait(false),
                null);
            var requestsTask = SafeCallAsync<PortalRequestsReply?>(
                async () => await _api.GetPortalRequestsAsync(GatePhone, ct).ConfigureAwait(false),
                null);

            await Task.WhenAll(statusTask, activityTask, requestsTask).ConfigureAwait(false);

            Me = me;
            SelectedUnitCode = me.Unit.DirectoryCode;
            Status = statusTask.Result;

            Units.Clear();
            foreach (var unit in me.Units)
            {
                Units.Add(unit);
            }

            Relays.Clear();
            foreach (var relay in me.Portal.BuzzRelayLabels)
            {
                Relays.Add(relay);
            }

            Cards.Clear();
            foreach (var card in me.Unit.Cards)
            {
                Cards.Add(card);
            }

            var activityReply = activityTask.Result;
            ShowSnapshots = activityReply?.ShowSnapshots == true;
            Activity.Clear();
            if (activityReply is not null)
            {
                foreach (var row in activityReply.Rows)
                {
                    Activity.Add(row);
                }
            }

            var requestsReply = requestsTask.Result;
            Requests.Clear();
            if (requestsReply is not null)
            {
                foreach (var req in requestsReply.Requests)
                {
                    Requests.Add(req);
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
