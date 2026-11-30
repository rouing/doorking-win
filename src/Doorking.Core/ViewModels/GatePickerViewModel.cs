using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Auth;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class GatePickerViewModel : ObservableObject
{
    private readonly DoorkingApiClient _api;
    private readonly ISessionStore _sessionStore;

    public GatePickerViewModel(DoorkingApiClient api, ISessionStore sessionStore)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _sessionStore = sessionStore ?? throw new ArgumentNullException(nameof(sessionStore));
    }

    public ObservableCollection<GateInfoDto> Gates { get; } = [];
    public ObservableCollection<string> AddGateLog { get; } = [];

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsRefreshing { get; set; }

    [ObservableProperty]
    public partial bool IsAddingGate { get; set; }

    [ObservableProperty]
    public partial JobDto? AddGateJob { get; set; }

    [ObservableProperty]
    public partial string? OpeningPhone { get; set; }

    [ObservableProperty]
    public partial string? BannerMessage { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public event EventHandler<GateInfoDto>? GateOpened;

    [RelayCommand]
    public Task LoadGatesAsync(CancellationToken ct = default) => LoadInternalAsync(initial: true, ct);

    [RelayCommand]
    public Task RefreshGatesAsync(CancellationToken ct = default) => LoadInternalAsync(initial: false, ct);

    public async Task<bool> AddGateAsync(AddGateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsAddingGate)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(request.PhoneNumber)
            || string.IsNullOrWhiteSpace(request.MasterCode)
            || string.IsNullOrWhiteSpace(request.DksUser)
            || string.IsNullOrWhiteSpace(request.DksPassword))
        {
            ErrorMessage = "Gate phone number, master code, DKS username, and DKS password are required.";
            return false;
        }

        IsAddingGate = true;
        ErrorMessage = null;
        BannerMessage = null;
        AddGateJob = null;
        AddGateLog.Clear();

        try
        {
            await _api.AddGateAsync(request, ct).ConfigureAwait(false);
            BannerMessage = "Verifying gate credentials and pulling residents...";
            await PollGateAddJobAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            IsAddingGate = false;
            ErrorMessage = ex.Message;
            return false;
        }
    }

    [RelayCommand]
    public async Task<JobDto?> PollGateAddJobAsync(CancellationToken ct = default)
    {
        try
        {
            var reply = await _api.GetGateAddJobAsync(ct).ConfigureAwait(false);
            var job = reply.Job;
            AddGateJob = job;

            AddGateLog.Clear();
            if (job is not null)
            {
                foreach (var line in job.Log)
                {
                    AddGateLog.Add(line);
                }
            }

            if (job is null)
            {
                IsAddingGate = false;
                return null;
            }

            if (string.Equals(job.State, "running", StringComparison.OrdinalIgnoreCase))
            {
                IsAddingGate = true;
            }
            else if (string.Equals(job.State, "done", StringComparison.OrdinalIgnoreCase))
            {
                IsAddingGate = false;
                BannerMessage = "Gate added successfully.";
                await LoadInternalAsync(initial: false, ct).ConfigureAwait(false);
            }
            else if (string.Equals(job.State, "error", StringComparison.OrdinalIgnoreCase))
            {
                IsAddingGate = false;
                ErrorMessage = string.IsNullOrWhiteSpace(job.Error) ? "Failed to add gate." : job.Error;
            }
            else
            {
                IsAddingGate = false;
            }

            return job;
        }
        catch (Exception ex)
        {
            IsAddingGate = false;
            ErrorMessage = ex.Message;
            return null;
        }
    }

    [RelayCommand]
    public async Task OpenGateAsync(GateInfoDto? gate, CancellationToken ct = default)
    {
        if (gate is null || OpeningPhone is not null)
        {
            return;
        }

        OpeningPhone = gate.PhoneNumber;
        ErrorMessage = null;

        try
        {
            await _api.OpenGateAsync(gate.PhoneNumber, ct).ConfigureAwait(false);
            await _sessionStore.SaveAsync(
                _sessionStore.Current with { LastGatePhone = gate.PhoneNumber },
                ct).ConfigureAwait(false);

            GateOpened?.Invoke(this, gate);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            OpeningPhone = null;
        }
    }

    private async Task LoadInternalAsync(bool initial, CancellationToken ct)
    {
        IsLoading = initial;
        IsRefreshing = !initial;
        ErrorMessage = null;

        try
        {
            var reply = await _api.ListGatesAsync(ct).ConfigureAwait(false);
            Gates.Clear();
            foreach (var gate in reply.Gates)
            {
                Gates.Add(gate);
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
}
