using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class BoardSettingsViewModel : ObservableObject
{
    private readonly DoorkingApiClient _api;
    private readonly object _syncLock = new();
    private readonly Dictionary<string, string> _draftValues = new(StringComparer.Ordinal);

    public BoardSettingsViewModel(DoorkingApiClient api)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        GatePhone = string.Empty;
        SelectedGroup = string.Empty;
        PulledAt = string.Empty;
        SavedAt = string.Empty;
    }

    public IReadOnlyList<T> Snapshot<T>(ObservableCollection<T> source) =>
        ViewModelSyncHelper.Snapshot(_syncLock, source);

    public ObservableCollection<string> Groups { get; } = [];
    public ObservableCollection<GateSettingRowDto> AllFields { get; } = [];
    public ObservableCollection<GateSettingRowDto> VisibleFields { get; } = [];

    public IReadOnlyDictionary<string, string> DraftValues => _draftValues;

    public event EventHandler<GatePrefsDto>? PrefsUpdated;

    public bool IsEightLineDisplayPreferred => DisplayModeHelper.PreferEightLineDisplay(Snapshot(AllFields));

    [ObservableProperty]
    public partial GatePrefsDto? Prefs { get; set; }

    [ObservableProperty]
    public partial string GatePhone { get; set; }

    [ObservableProperty]
    public partial string SelectedGroup { get; set; }

    [ObservableProperty]
    public partial string PulledAt { get; set; }

    [ObservableProperty]
    public partial string SavedAt { get; set; }

    [ObservableProperty]
    public partial int PendingDraftCount { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsSaving { get; set; }

    [ObservableProperty]
    public partial string? BannerMessage { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    partial void OnSelectedGroupChanged(string value) => RebuildVisibleFields();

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
            var settingsTask = _api.GetSettingsAsync(GatePhone, ct);
            var prefsTask = SafeCallAsync(() => _api.GetPrefsAsync(GatePhone, ct));
            await Task.WhenAll(settingsTask, prefsTask);

            var reply = settingsTask.Result;
            Prefs = prefsTask.Result;
            PulledAt = reply.Pulled;
            SavedAt = reply.Saved;

            _draftValues.Clear();
            PendingDraftCount = 0;
            OnPropertyChanged(nameof(DraftValues));

            var seenGroups = new HashSet<string>(StringComparer.Ordinal);
            var orderedGroups = new List<string>();
            foreach (var field in reply.Fields)
            {
                if (!string.IsNullOrWhiteSpace(field.Group) && seenGroups.Add(field.Group))
                {
                    orderedGroups.Add(field.Group);
                }
            }

            ViewModelSyncHelper.SafeReplace(_syncLock, AllFields, reply.Fields);
            ViewModelSyncHelper.SafeReplace(_syncLock, Groups, orderedGroups);

            if (string.IsNullOrWhiteSpace(SelectedGroup) || !seenGroups.Contains(SelectedGroup))
            {
                SelectedGroup = orderedGroups.Count > 0 ? orderedGroups[0] : string.Empty;
            }

            RebuildVisibleFields();
            OnPropertyChanged(nameof(IsEightLineDisplayPreferred));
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

    public bool HasField(string key) => GetField(key) is not null;

    public GateSettingRowDto? GetField(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        foreach (var field in Snapshot(AllFields))
        {
            if (string.Equals(field.Key, key, StringComparison.Ordinal))
            {
                return field;
            }
        }

        return null;
    }

    public void ClearFacilityCodes()
    {
        foreach (var field in Snapshot(AllFields))
        {
            if (!field.Editable || !string.Equals(field.Group, "Facility Codes", StringComparison.Ordinal))
            {
                continue;
            }

            var cleared = string.Equals(field.Key, "facilityEnabled", StringComparison.Ordinal)
                ? "No"
                : string.Empty;
            SetDraftValue(field.Key, cleared);
        }
    }

    public void FillUsHolidays(int year)
    {
        var holidays = HolidayHelper.GetUsHolidays(year);
        var slotIndex = 0;
        foreach (var field in Snapshot(AllFields))
        {
            if (!field.Editable
                || !string.Equals(field.Group, "Holidays", StringComparison.Ordinal)
                || string.Equals(field.Key, "holidaysForSecurity", StringComparison.Ordinal))
            {
                continue;
            }

            var value = slotIndex < holidays.Count ? holidays[slotIndex].MonthDay : string.Empty;
            SetDraftValue(field.Key, value);
            slotIndex++;
        }
    }

    public void ClearHolidays()
    {
        foreach (var field in Snapshot(AllFields))
        {
            if (!field.Editable
                || !string.Equals(field.Group, "Holidays", StringComparison.Ordinal)
                || string.Equals(field.Key, "holidaysForSecurity", StringComparison.Ordinal))
            {
                continue;
            }

            SetDraftValue(field.Key, string.Empty);
        }
    }

    public void ClearHoldOpen()
    {
        foreach (var field in Snapshot(AllFields))
        {
            if (!field.Editable || !string.Equals(field.Group, "Hold Open", StringComparison.Ordinal))
            {
                continue;
            }

            if (field.Key.EndsWith("Begin", StringComparison.Ordinal)
                || field.Key.EndsWith("End", StringComparison.Ordinal)
                || field.Key.EndsWith("Days", StringComparison.Ordinal))
            {
                SetDraftValue(field.Key, string.Empty);
            }
            else if (field.Key.StartsWith("holdOpenRelay", StringComparison.Ordinal))
            {
                SetDraftValue(field.Key, "00000000");
            }
        }
    }

    public void ClearElevatorReference()
    {
        for (var i = 1; i <= 8; i++)
        {
            var elevKey = $"elevator{i}Elevators";
            if (GetField(elevKey) is { Editable: true })
            {
                SetDraftValue(elevKey, "00000000");
            }

            var timeKey = $"elevator{i}Time";
            if (GetField(timeKey) is { Editable: true })
            {
                SetDraftValue(timeKey, string.Empty);
            }
        }
    }

    public void ClearRelayElevator()
    {
        var visibleRelays = RelayHelper.GetTrackerRelays(Prefs?.Tracker);
        foreach (var relay in visibleRelays)
        {
            var key = $"relay{relay}Elevators";
            if (GetField(key) is { Editable: true })
            {
                SetDraftValue(key, "00000000");
            }
        }
    }

    public (HashSet<string> ClashKeys, List<string> ClashMessages) GetToneClashes()
    {
        var tracker = Prefs?.Tracker;
        var byDigit = new Dictionary<string, List<GateSettingRowDto>>(StringComparer.Ordinal);
        string[] suffixes = ["ToneMomentary", "ToneHold", "ToneRelease", "ToneHold1Hr"];

        for (var relay = 0; relay <= 2; relay++)
        {
            if (RelayHelper.IsTrackerCommandRelay(relay, tracker))
            {
                continue;
            }

            foreach (var suffix in suffixes)
            {
                var key = $"relay{relay}{suffix}";
                var field = GetField(key);
                if (field is null)
                {
                    continue;
                }

                var val = GetEffectiveValue(key).Trim();
                if (val.Length == 0)
                {
                    continue;
                }

                if (!byDigit.TryGetValue(val, out var list))
                {
                    list = [];
                    byDigit[val] = list;
                }

                list.Add(field);
            }
        }

        var clashKeys = new HashSet<string>(StringComparer.Ordinal);
        var clashMessages = new List<string>();
        foreach (var (digit, list) in byDigit)
        {
            if (list.Count <= 1)
            {
                continue;
            }

            foreach (var f in list)
            {
                clashKeys.Add(f.Key);
            }

            var labels = string.Join(", ", list.Select(f => f.Name.Replace(" tone open: ", " ", StringComparison.Ordinal)));
            clashMessages.Add($"Digit {digit}: {labels}");
        }

        return (clashKeys, clashMessages);
    }

    public async Task SaveRelayLabelsAsync(Dictionary<string, string> relayLabels, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(relayLabels);
        if (IsSaving || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsSaving = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var cleaned = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (k, v) in relayLabels)
            {
                var trimmed = (v ?? string.Empty).Trim();
                if (trimmed.Length > 0)
                {
                    cleaned[k] = trimmed;
                }
            }

            var nextPrefs = (Prefs ?? new GatePrefsDto()) with { RelayLabels = cleaned };
            Prefs = await _api.UpdatePrefsAsync(GatePhone, nextPrefs, ct);
            PrefsUpdated?.Invoke(this, Prefs);
            BannerMessage = "Relay names saved.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsSaving = false;
        }
    }

    public async Task ToggleTrackerExpansionAsync(int trackerIndex, bool enabled, CancellationToken ct = default)
    {
        if (IsSaving || string.IsNullOrWhiteSpace(GatePhone) || trackerIndex is not (1 or 2))
        {
            return;
        }

        IsSaving = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var relayNum = trackerIndex == 1 ? 1 : 2;
            var timeKey = $"relay{relayNum}Time";
            var timeField = GetField(timeKey);
            if (enabled && timeField is not null && !string.Equals(timeField.Value, "0", StringComparison.Ordinal))
            {
                await _api.SaveSettingsAsync(GatePhone, new Dictionary<string, string>(StringComparer.Ordinal) { [timeKey] = "0" }, ct);
                _draftValues.Remove(timeKey);
                PendingDraftCount = _draftValues.Count;
            }

            var currentTracker = Prefs?.Tracker ?? new GateTrackerDto { Enabled = true };
            var nextTracker = trackerIndex == 1
                ? currentTracker with { Tracker1 = enabled }
                : currentTracker with { Tracker2 = enabled };

            var nextPrefs = (Prefs ?? new GatePrefsDto()) with { Tracker = nextTracker };
            Prefs = await _api.UpdatePrefsAsync(GatePhone, nextPrefs, ct);
            PrefsUpdated?.Invoke(this, Prefs);

            if (enabled)
            {
                var reply = await _api.GetSettingsAsync(GatePhone, ct);
                PulledAt = reply.Pulled;
                SavedAt = reply.Saved;
                ViewModelSyncHelper.SafeReplace(_syncLock, AllFields, reply.Fields);
                RebuildVisibleFields();
            }

            BannerMessage = enabled
                ? $"Tracker {trackerIndex} enabled. Relay {relayNum} strike time set to 00 in working copy; Send to update the gate."
                : $"Tracker {trackerIndex} disabled.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsSaving = false;
        }
    }

    public void SetDraftValue(string key, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        value ??= string.Empty;

        var original = GetField(key);
        if (original is not null && string.Equals(original.Value, value, StringComparison.Ordinal))
        {
            _draftValues.Remove(key);
        }
        else
        {
            _draftValues[key] = value;
        }

        PendingDraftCount = _draftValues.Count;
        OnPropertyChanged(nameof(DraftValues));
    }

    public string GetEffectiveValue(string key)
    {
        if (_draftValues.TryGetValue(key, out var draft))
        {
            return draft;
        }

        var field = GetField(key);
        return field?.Value ?? string.Empty;
    }

    [RelayCommand]
    public void DiscardDrafts()
    {
        _draftValues.Clear();
        PendingDraftCount = 0;
        ErrorMessage = null;
        OnPropertyChanged(nameof(DraftValues));
    }

    [RelayCommand]
    public async Task<SettingsSaveReply?> SaveDraftsAsync(CancellationToken ct = default)
    {
        if (IsSaving || string.IsNullOrWhiteSpace(GatePhone) || _draftValues.Count == 0)
        {
            return null;
        }

        IsSaving = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var changes = new Dictionary<string, string>(_draftValues, StringComparer.Ordinal);
            var reply = await _api.SaveSettingsAsync(GatePhone, changes, ct);
            _draftValues.Clear();
            PendingDraftCount = 0;
            OnPropertyChanged(nameof(DraftValues));

            await LoadAsync(GatePhone, ct);
            BannerMessage = $"Saved changes to {reply.ChangedBlocks.Count} block(s) in working copy.";
            return reply;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            IsSaving = false;
        }
    }

    private void RebuildVisibleFields()
    {
        var group = SelectedGroup;
        var filtered = Snapshot(AllFields)
            .Where(field => string.IsNullOrWhiteSpace(group)
                || string.Equals(field.Group, group, StringComparison.Ordinal))
            .ToList();
        ViewModelSyncHelper.SafeReplace(_syncLock, VisibleFields, filtered);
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
