using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class HistoryViewModel : ObservableObject
{
    private readonly DoorkingApiClient _api;

    public HistoryViewModel(DoorkingApiClient api)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        GatePhone = string.Empty;
    }

    public ObservableCollection<GateUserDto> GateUsers { get; } = [];
    public ObservableCollection<PullArchiveEntryDto> PastPulls { get; } = [];
    public ObservableCollection<HistoryEventDto> Events { get; } = [];

    [ObservableProperty]
    public partial string GatePhone { get; set; }

    [ObservableProperty]
    public partial PullArchiveDiffReply? SelectedPullDiff { get; set; }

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
            var historyTask = _api.GetHistoryAsync(GatePhone, ct);
            var archiveTask = SafeCallAsync(() => _api.GetPullArchiveAsync(GatePhone, ct));

            await Task.WhenAll(historyTask, archiveTask).ConfigureAwait(false);

            var history = historyTask.Result;
            Events.Clear();
            foreach (var ev in history.Events)
            {
                Events.Add(ev);
            }

            GateUsers.Clear();
            foreach (var user in history.Users)
            {
                GateUsers.Add(user);
            }

            PastPulls.Clear();
            if (archiveTask.Result is not null)
            {
                foreach (var pull in archiveTask.Result.Pulls)
                {
                    PastPulls.Add(pull);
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

    [RelayCommand]
    public async Task RevertEventAsync(string? eventId, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(eventId))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.RevertHistoryAsync(GatePhone, eventId, ct).ConfigureAwait(false);
            BannerMessage = "Change reverted in working copy.";
            await LoadAsync(GatePhone, ct).ConfigureAwait(false);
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
    public async Task<PullArchiveDiffReply?> DiffPullAsync(long pullId, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;

        try
        {
            var diff = await _api.DiffPullArchiveAsync(GatePhone, pullId, ct).ConfigureAwait(false);
            SelectedPullDiff = diff;
            return diff;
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
    public async Task RestorePullAsync(long pullId, CancellationToken ct = default)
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
            await _api.RestorePullArchiveAsync(GatePhone, pullId, ct).ConfigureAwait(false);
            SelectedPullDiff = null;
            BannerMessage = "Pull archive restored to working copy.";
            await LoadAsync(GatePhone, ct).ConfigureAwait(false);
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
