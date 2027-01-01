using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class SchedulesViewModel : ObservableObject
{
    private readonly DoorkingApiClient _api;
    private readonly object _syncLock = new();

    public SchedulesViewModel(DoorkingApiClient api)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        GatePhone = string.Empty;
    }

    public IReadOnlyList<T> Snapshot<T>(ObservableCollection<T> source) =>
        ViewModelSyncHelper.Snapshot(_syncLock, source);

    public ObservableCollection<ScheduleDto> Schedules { get; } = [];

    [ObservableProperty]
    public partial string GatePhone { get; set; }

    public const string WritesDisabledSchedulesNote =
        "Sending to this gate is currently disabled, so scheduled \"Send to gate\" actions are unavailable.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ServerInitiatedUnavailableNote))]
    public partial bool SupportsServerInitiated { get; set; }

    [ObservableProperty]
    public partial bool WritesEnabled { get; set; }

    public string ServerInitiatedUnavailableNote =>
        SupportsServerInitiated ? string.Empty : ConnTypeHelper.LocalSerialSchedulesNote;

    public void ApplyGateConnection(GateInfoDto? gate)
    {
        SupportsServerInitiated = gate?.Capabilities.ServerInitiated == true;
        WritesEnabled = gate?.Capabilities.WritesEnabled == true;
    }

    public static bool IsSnapshotAction(string? action) =>
        string.Equals(action, "snapshots", StringComparison.OrdinalIgnoreCase)
        || string.Equals(action, "pull_snapshots", StringComparison.OrdinalIgnoreCase);

    public static bool IsSendAction(string? action) =>
        string.Equals(action, "send", StringComparison.OrdinalIgnoreCase)
        || string.Equals(action, "send_changes", StringComparison.OrdinalIgnoreCase);

    private static bool IsStoredAction(IReadOnlyList<string>? storedActions, string action) =>
        storedActions is not null && storedActions.Contains(action, StringComparer.OrdinalIgnoreCase);

    public string? GetScheduleValidationError(ScheduleInputDto input, IReadOnlyList<string>? storedActions = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!SupportsServerInitiated && input.Actions.Any(a => !IsSnapshotAction(a) && !IsStoredAction(storedActions, a)))
        {
            return ConnTypeHelper.LocalSerialSchedulesNote;
        }

        if (!WritesEnabled && input.Actions.Any(a => IsSendAction(a) && !IsStoredAction(storedActions, a)))
        {
            return WritesDisabledSchedulesNote;
        }

        return null;
    }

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
            var reply = await _api.GetSchedulesAsync(GatePhone, ct);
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

        var validationError = GetScheduleValidationError(input);
        if (validationError is not null)
        {
            BannerMessage = null;
            ErrorMessage = validationError;
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var created = await _api.CreateScheduleAsync(GatePhone, input, ct);
            var reply = await _api.GetSchedulesAsync(GatePhone, ct);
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

        var storedActions = Snapshot(Schedules)
            .FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal))
            ?.Actions;
        var validationError = GetScheduleValidationError(input, storedActions);
        if (validationError is not null)
        {
            BannerMessage = null;
            ErrorMessage = validationError;
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var updated = await _api.UpdateScheduleAsync(GatePhone, id, input, ct);
            var reply = await _api.GetSchedulesAsync(GatePhone, ct);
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

        await UpdateScheduleAsync(schedule.Id, input, ct);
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
            await _api.DeleteScheduleAsync(GatePhone, id, ct);
            ViewModelSyncHelper.SafeRemoveFirst(_syncLock, Schedules, s => string.Equals(s.Id, id, StringComparison.Ordinal));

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

        if (!SupportsServerInitiated)
        {
            var match = Snapshot(Schedules).FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));
            if (match is not null && match.Actions.Any(static a => !IsSnapshotAction(a)))
            {
                BannerMessage = null;
                ErrorMessage = ConnTypeHelper.LocalSerialSchedulesNote;
                return;
            }
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.RunScheduleNowAsync(GatePhone, id, ct);
            var reply = await _api.GetSchedulesAsync(GatePhone, ct);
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

    private void ReplaceSchedules(IReadOnlyList<ScheduleDto> items) =>
        ViewModelSyncHelper.SafeReplace(_syncLock, Schedules, items);
}
