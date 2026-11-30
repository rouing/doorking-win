using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class SchedulesViewModel : ObservableObject
{
    private readonly DoorkingApiClient _api;

    public SchedulesViewModel(DoorkingApiClient api)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        GatePhone = string.Empty;
    }

    public ObservableCollection<ScheduleDto> Schedules { get; } = [];

    [ObservableProperty]
    public partial string GatePhone { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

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
            var reply = await _api.GetSchedulesAsync(GatePhone, ct).ConfigureAwait(false);
            ReplaceSchedules(reply.Schedules);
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

    public async Task<ScheduleDto?> CreateScheduleAsync(ScheduleInputDto input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var created = await _api.CreateScheduleAsync(GatePhone, input, ct).ConfigureAwait(false);
            var reply = await _api.GetSchedulesAsync(GatePhone, ct).ConfigureAwait(false);
            ReplaceSchedules(reply.Schedules);
            BannerMessage = "Schedule created.";
            return created;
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

    public async Task<ScheduleDto?> UpdateScheduleAsync(
        string id,
        ScheduleInputDto input,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(input);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var updated = await _api.UpdateScheduleAsync(GatePhone, id, input, ct).ConfigureAwait(false);
            var reply = await _api.GetSchedulesAsync(GatePhone, ct).ConfigureAwait(false);
            ReplaceSchedules(reply.Schedules);
            BannerMessage = "Schedule updated.";
            return updated;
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
    public async Task ToggleEnabledAsync(ScheduleDto? schedule, CancellationToken ct = default)
    {
        if (schedule is null || IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        var input = new ScheduleInputDto(
            days: [.. schedule.Days],
            time: schedule.Time,
            actions: [.. schedule.Actions],
            enabled: !schedule.Enabled);

        await UpdateScheduleAsync(schedule.Id, input, ct).ConfigureAwait(false);
    }

    [RelayCommand]
    public async Task DeleteScheduleAsync(string? id, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.DeleteScheduleAsync(GatePhone, id, ct).ConfigureAwait(false);
            var existing = Schedules.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));
            if (existing is not null)
            {
                Schedules.Remove(existing);
            }

            BannerMessage = "Schedule deleted.";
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
    public async Task RunNowAsync(string? id, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.RunScheduleNowAsync(GatePhone, id, ct).ConfigureAwait(false);
            var reply = await _api.GetSchedulesAsync(GatePhone, ct).ConfigureAwait(false);
            ReplaceSchedules(reply.Schedules);
            BannerMessage = "Schedule queued to run now.";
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

    private void ReplaceSchedules(IReadOnlyList<ScheduleDto> items)
    {
        Schedules.Clear();
        foreach (var item in items)
        {
            Schedules.Add(item);
        }
    }
}
