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

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsRefreshing { get; set; }

    [ObservableProperty]
    public partial string? OpeningPhone { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public event EventHandler<GateInfoDto>? GateOpened;

    [RelayCommand]
    public Task LoadGatesAsync(CancellationToken ct = default) => LoadInternalAsync(initial: true, ct);

    [RelayCommand]
    public Task RefreshGatesAsync(CancellationToken ct = default) => LoadInternalAsync(initial: false, ct);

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
