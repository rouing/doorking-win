using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class StaffGateViewModel : ObservableObject, IDisposable
{
    private readonly DoorkingApiClient _api;
    private readonly GateSseClient _sseClient;
    private CancellationTokenSource? _sseCts;

    public StaffGateViewModel(DoorkingApiClient api, GateSseClient sseClient)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _sseClient = sseClient ?? throw new ArgumentNullException(nameof(sseClient));

        GatePhone = string.Empty;
        SearchQuery = string.Empty;
        DirDigits = 3;
        PulledAt = string.Empty;
        SavedAt = string.Empty;
        RelaysCheckedAt = string.Empty;
    }

    public ObservableCollection<ResidentRowDto> Residents { get; } = [];
    public ObservableCollection<ResidentRowDto> FilteredResidents { get; } = [];
    public ObservableCollection<ConflictViewDto> Conflicts { get; } = [];
    public ObservableCollection<CameraChannelDto> ConfiguredCameras { get; } = [];
    public ObservableCollection<TransactionRowDto> Transactions { get; } = [];
    public ObservableCollection<TransactionRowDto> VisibleTransactions { get; } = [];
    public ObservableCollection<RelayDto> Relays { get; } = [];
    public ObservableCollection<RelayTimerDto> RelayTimers { get; } = [];

    [ObservableProperty]
    public partial string GatePhone { get; set; }

    [ObservableProperty]
    public partial string SearchQuery { get; set; }

    [ObservableProperty]
    public partial bool ShowEmptySlots { get; set; }

    [ObservableProperty]
    public partial int DirDigits { get; set; }

    [ObservableProperty]
    public partial bool HasWorkingCopyEdits { get; set; }

    [ObservableProperty]
    public partial string PulledAt { get; set; }

    [ObservableProperty]
    public partial string SavedAt { get; set; }

    [ObservableProperty]
    public partial long? TxNextBefore { get; set; }

    [ObservableProperty]
    public partial JobDto? CurrentJob { get; set; }

    [ObservableProperty]
    public partial SendPreviewDto? SendPreview { get; set; }

    [ObservableProperty]
    public partial string RelaysCheckedAt { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsRefreshing { get; set; }

    [ObservableProperty]
    public partial bool IsLoadingOlderTransactions { get; set; }

    [ObservableProperty]
    public partial bool IsRelaysBusy { get; set; }

    [ObservableProperty]
    public partial bool IsSendPreviewBusy { get; set; }

    [ObservableProperty]
    public partial bool IsEditBusy { get; set; }

    [ObservableProperty]
    public partial string? BannerMessage { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    partial void OnSearchQueryChanged(string value) => ApplyResidentFilter();

    partial void OnShowEmptySlotsChanged(bool value) => ApplyResidentFilter();

    public static bool IsVisibleDirectoryRow(ResidentRowDto row)
    {
        ArgumentNullException.ThrowIfNull(row);

        var code = (row.DirectoryCode ?? string.Empty).Trim();
        if (code.Length > 0 && code.All(static ch => ch == '0'))
        {
            return false;
        }

        var hasAnyContent = !string.IsNullOrWhiteSpace(row.Name)
            || !string.IsNullOrWhiteSpace(row.Phone)
            || !string.IsNullOrWhiteSpace(row.EntryCode)
            || (row.Cards is { Count: > 0 });

        return hasAnyContent;
    }

    [RelayCommand]
    public Task LoadAsync(string? phone = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(phone))
        {
            GatePhone = phone;
        }

        return LoadInternalAsync(initial: true, ct);
    }

    [RelayCommand]
    public Task RefreshAsync(CancellationToken ct = default) => LoadInternalAsync(initial: false, ct);

    [RelayCommand]
    public async Task LoadOlderTransactionsAsync(CancellationToken ct = default)
    {
        if (IsLoadingOlderTransactions || TxNextBefore is null || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsLoadingOlderTransactions = true;
        ErrorMessage = null;

        try
        {
            var page = await _api.GetTransactionsAsync(GatePhone, TxNextBefore, ct).ConfigureAwait(false);
            var txPage = page.Transactions;
            TxNextBefore = txPage?.Next;

            if (txPage is not null)
            {
                foreach (var row in txPage.Rows)
                {
                    Transactions.Add(row);
                }

                RebuildVisibleTransactions();
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsLoadingOlderTransactions = false;
        }
    }

    public async Task AddResidentAsync(ResidentEditRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsEditBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsEditBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.AddResidentAsync(GatePhone, request, ct).ConfigureAwait(false);
            BannerMessage = "Resident added to working copy.";
            await RefreshResidentsAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsEditBusy = false;
        }
    }

    public async Task UpdateResidentAsync(
        string directoryCode,
        ResidentEditRequest request,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryCode);
        ArgumentNullException.ThrowIfNull(request);
        if (IsEditBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsEditBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.UpdateResidentAsync(GatePhone, directoryCode, request, ct).ConfigureAwait(false);
            BannerMessage = $"Updated #{directoryCode} in working copy.";
            await RefreshResidentsAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsEditBusy = false;
        }
    }

    [RelayCommand]
    public async Task DeleteResidentAsync(string? directoryCode, CancellationToken ct = default)
    {
        if (IsEditBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(directoryCode))
        {
            return;
        }

        IsEditBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.DeleteResidentAsync(GatePhone, directoryCode, ct).ConfigureAwait(false);
            BannerMessage = $"Removed #{directoryCode} from working copy.";
            await RefreshResidentsAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsEditBusy = false;
        }
    }

    [RelayCommand]
    public async Task StartPullAsync(string? what, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(what))
        {
            return;
        }

        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.StartPullAsync(GatePhone, what, ct).ConfigureAwait(false);
            BannerMessage = $"Started pulling {what} from gate.";
            CurrentJob = await _api.GetJobAsync(GatePhone, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    public async Task LoadSendPreviewAsync(CancellationToken ct = default)
    {
        if (IsSendPreviewBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsSendPreviewBusy = true;
        ErrorMessage = null;

        try
        {
            SendPreview = await _api.PreviewSendAsync(GatePhone, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsSendPreviewBusy = false;
        }
    }

    [RelayCommand]
    public async Task ConfirmSendAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.StartSendAsync(GatePhone, ct).ConfigureAwait(false);
            SendPreview = null;
            BannerMessage = "Sending changes to gate.";
            CurrentJob = await _api.GetJobAsync(GatePhone, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    public async Task ResetWorkingCopyAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.ResetWorkingCopyAsync(GatePhone, ct).ConfigureAwait(false);
            SendPreview = null;
            BannerMessage = "Working copy reset to last gate pull.";
            await RefreshResidentsAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    public async Task RefreshRelaysAsync(CancellationToken ct = default)
    {
        if (IsRelaysBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsRelaysBusy = true;
        ErrorMessage = null;

        try
        {
            var reply = await _api.GetRelaysAsync(GatePhone, ct).ConfigureAwait(false);
            ApplyRelaysReply(reply);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsRelaysBusy = false;
        }
    }

    public async Task SetRelayAsync(
        int relay,
        bool active,
        int? holdMinutes = null,
        CancellationToken ct = default)
    {
        if (IsRelaysBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsRelaysBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.SetRelayAsync(
                GatePhone,
                new SetRelayRequest(relay, active, holdMinutes),
                ct).ConfigureAwait(false);
            ApplyRelaysReply(reply);
            BannerMessage = active ? $"Relay {relay} held open." : $"Relay {relay} released.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsRelaysBusy = false;
        }
    }

    [RelayCommand]
    public async Task CancelRelayTimerAsync(int relay, CancellationToken ct = default)
    {
        if (IsRelaysBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsRelaysBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.CancelRelayTimerAsync(GatePhone, relay, ct).ConfigureAwait(false);
            RelayTimers.Clear();
            foreach (var timer in reply.Timers)
            {
                RelayTimers.Add(timer);
            }

            BannerMessage = $"Auto-release timer cancelled for relay {relay}.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsRelaysBusy = false;
        }
    }

    public string GenerateSafeEntryCode()
    {
        var used = new List<string>(Residents.Count * 2);
        foreach (var resident in Residents)
        {
            if (!string.IsNullOrWhiteSpace(resident.EntryCode))
            {
                used.Add(resident.EntryCode);
            }

            if (!string.IsNullOrWhiteSpace(resident.DirectoryCode))
            {
                used.Add(resident.DirectoryCode);
            }
        }

        return EntryCodeHelper.GenerateSafeEntryCode(used);
    }

    public async Task DecideConflictAsync(
        ConflictViewDto? conflict,
        string choice,
        CancellationToken ct = default)
    {
        if (IsEditBusy
            || conflict is null
            || string.IsNullOrWhiteSpace(GatePhone)
            || string.IsNullOrWhiteSpace(choice))
        {
            return;
        }

        IsEditBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.DecideConflictAsync(
                GatePhone,
                new ConflictDecisionRequest(conflict.Kind, conflict.Key, choice),
                ct).ConfigureAwait(false);
            BannerMessage = string.Equals(choice, "gate", StringComparison.OrdinalIgnoreCase)
                ? $"Accepted gate value for {conflict.Label}."
                : $"Kept working copy value for {conflict.Label}.";
            await RefreshResidentsAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsEditBusy = false;
        }
    }

    public async Task<ResidentImportReply?> ImportResidentsCsvAsync(
        string csvText,
        string mode = "merge",
        CancellationToken ct = default)
    {
        if (IsEditBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        ErrorMessage = null;
        BannerMessage = null;

        var parsedRows = CsvResidentImporter.Parse(csvText);
        if (parsedRows.Count == 0)
        {
            ErrorMessage = "No valid resident rows found in CSV.";
            return null;
        }

        IsEditBusy = true;
        try
        {
            var reply = await _api.ImportResidentsAsync(
                GatePhone,
                new ResidentImportRequest(parsedRows, mode),
                ct).ConfigureAwait(false);
            BannerMessage = $"Imported {reply.Added} added, {reply.Updated} updated.";
            await RefreshResidentsAsync(ct).ConfigureAwait(false);
            return reply;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            IsEditBusy = false;
        }
    }

    public string ExportResidentsCsv() => CsvResidentExporter.Export(Residents);

    public async Task<byte[]?> DownloadResidentInstructionsPdfAsync(
        InstructionsPdfRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        ErrorMessage = null;
        try
        {
            return await _api.DownloadResidentInstructionsPdfAsync(GatePhone, request, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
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
                await foreach (var ev in _sseClient.StreamGateEventsAsync(phone, token).ConfigureAwait(false))
                {
                    if (ev is GateStreamEvent.JobUpdate jobUpdate)
                    {
                        CurrentJob = jobUpdate.Job;
                    }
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

    private async Task LoadInternalAsync(bool initial, CancellationToken ct)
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
            var residentsTask = SafeCallAsync(() => _api.GetResidentsAsync(GatePhone, ct));
            var txTask = SafeCallAsync(() => _api.GetTransactionsAsync(GatePhone, null, ct));
            var jobTask = SafeCallAsync(() => _api.GetJobAsync(GatePhone, ct));
            var camerasTask = SafeCallAsync(() => _api.GetCamerasAsync(GatePhone, ct));

            await Task.WhenAll(residentsTask, txTask, jobTask, camerasTask).ConfigureAwait(false);

            if (residentsTask.Result is not null)
            {
                ApplyResidentsReply(residentsTask.Result);
            }

            if (txTask.Result?.Transactions is { } txPage)
            {
                TxNextBefore = txPage.Next;
                Transactions.Clear();
                foreach (var row in txPage.Rows)
                {
                    Transactions.Add(row);
                }

                RebuildVisibleTransactions();
            }

            ConfiguredCameras.Clear();
            if (camerasTask.Result?.Settings?.Channels is { } channels)
            {
                foreach (var channel in channels)
                {
                    ConfiguredCameras.Add(channel);
                }
            }

            CurrentJob = jobTask.Result;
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

    private async Task RefreshResidentsAsync(CancellationToken ct)
    {
        var reply = await _api.GetResidentsAsync(GatePhone, ct).ConfigureAwait(false);
        ApplyResidentsReply(reply);
    }

    private void ApplyResidentsReply(ResidentsReply reply)
    {
        DirDigits = reply.DirDigits;
        HasWorkingCopyEdits = reply.Cache.Edited;
        PulledAt = reply.Pulled;
        SavedAt = reply.Saved;

        Residents.Clear();
        foreach (var row in reply.Rows)
        {
            Residents.Add(row);
        }

        Conflicts.Clear();
        foreach (var conflict in reply.Cache.Conflicts)
        {
            Conflicts.Add(conflict);
        }

        ApplyResidentFilter();
    }

    private void ApplyResidentFilter()
    {
        var query = (SearchQuery ?? string.Empty).Trim();
        FilteredResidents.Clear();

        foreach (var row in Residents)
        {
            if (!ShowEmptySlots && !IsVisibleDirectoryRow(row))
            {
                continue;
            }

            if (query.Length == 0
                || (row.Name?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                || (row.DirectoryCode?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                || (row.Phone?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                || (row.EntryCode?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                || (row.Note?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                || (row.Cards?.Any(c => c.Contains(query, StringComparison.OrdinalIgnoreCase)) == true))
            {
                FilteredResidents.Add(row);
            }
        }
    }

    private void RebuildVisibleTransactions()
    {
        var filtered = TransactionHelper.HidePortalHoldNoise(Transactions);
        VisibleTransactions.Clear();
        foreach (var row in filtered)
        {
            VisibleTransactions.Add(row);
        }
    }

    private void ApplyRelaysReply(RelaysReply reply)
    {
        RelaysCheckedAt = reply.CheckedAt;

        Relays.Clear();
        foreach (var relay in reply.Relays)
        {
            Relays.Add(relay);
        }

        RelayTimers.Clear();
        foreach (var timer in reply.Timers)
        {
            RelayTimers.Add(timer);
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

    public void Dispose() => StopLiveUpdates();
}
