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
    private readonly LoadCancellationScope _loadScope = new();
    private string? _loadedGatePhone;
    private (string? ServerUrl, string? Token) _loadedSession;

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

    public bool IsSeries1812 => SystemFamilies.IsSeries1812(SystemFamily);
    public int MaxRelays => IsSeries1812 ? Series1812Helper.Series1812MaxRelays : 19;
    public int RelayNameMaxLength => Series1812Helper.RelayNameMaxLength(SystemFamily);
    public IReadOnlyList<string> BoardFirmwareNotices => Series1812Helper.BoardFirmwareNotices(BoardInfo);
    public bool HasSchemaFields => Snapshot(AllFields).Any(static f => !string.IsNullOrWhiteSpace(f.Kind));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSeries1812))]
    [NotifyPropertyChangedFor(nameof(MaxRelays))]
    [NotifyPropertyChangedFor(nameof(RelayNameMaxLength))]
    public partial string SystemFamily { get; set; } = SystemFamilies.Series30;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BoardFirmwareNotices))]
    public partial BoardInfoDto? BoardInfo { get; set; }

    [ObservableProperty]
    public partial bool WritesEnabled { get; set; } = true;

    [ObservableProperty]
    public partial IReadOnlyList<int>? OpenableRelays { get; set; }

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

    public void InvalidateCache()
    {
        _loadedGatePhone = null;
        _loadedSession = default;
        _loadScope.CancelActive();
    }

    [RelayCommand]
    public Task LoadAsync(string? phone = null, CancellationToken ct = default) =>
        LoadInternalAsync(phone, force: false, ct);

    [RelayCommand]
    public Task RefreshAsync(CancellationToken ct = default) =>
        LoadInternalAsync(GatePhone, force: true, ct);

    private async Task LoadInternalAsync(string? phone, bool force, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(phone))
        {
            GatePhone = phone;
        }

        var targetPhone = GatePhone;
        if (string.IsNullOrWhiteSpace(targetPhone))
        {
            return;
        }

        var session = _api.CurrentSessionIdentity;
        if (!force
            && string.Equals(_loadedGatePhone, targetPhone, StringComparison.Ordinal)
            && _loadedSession == session)
        {
            return;
        }

        if (!string.Equals(_loadedGatePhone, targetPhone, StringComparison.Ordinal))
        {
            _loadedGatePhone = null;
        }

        var (loadCts, version) = _loadScope.Begin(ct);
        var loadToken = loadCts.Token;

        IsLoading = true;
        ErrorMessage = null;

        try
        {
            var settingsTask = _api.GetSettingsAsync(targetPhone, loadToken);
            var prefsTask = SafeCallAsync(() => _api.GetPrefsAsync(targetPhone, loadToken), loadToken);
            await Task.WhenAll(settingsTask, prefsTask);

            if (loadToken.IsCancellationRequested || !_loadScope.IsCurrent(version))
            {
                return;
            }

            var reply = settingsTask.Result;
            Prefs = prefsTask.Result;
            SystemFamily = SystemFamilies.Normalize(reply.SystemFamily);
            BoardInfo = reply.BoardInfo;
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
            OnPropertyChanged(nameof(HasSchemaFields));
            OnPropertyChanged(nameof(BoardFirmwareNotices));

            _loadedGatePhone = targetPhone;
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
        var visibleRelays = RelayHelper.GetTrackerRelays(Prefs?.Tracker, SystemFamily);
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
            if (RelayHelper.IsTrackerCommandRelay(relay, tracker, SystemFamily))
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

    // Applies gate capabilities and board info (such as WritesEnabled on 1812); null resets to Series-30 defaults.
    // Preserves BoardInfo loaded from SettingsReply when called with boardInfo: null for the same gate.
    public void ApplyGateCapabilities(
        GateCapabilities? capabilities,
        BoardInfoDto? boardInfo = null,
        IReadOnlyList<int>? openableRelays = null,
        string? gatePhone = null)
    {
        if (capabilities is null)
        {
            SystemFamily = SystemFamilies.Series30;
            WritesEnabled = true;
            BoardInfo = null;
            OpenableRelays = null;
            return;
        }

        var nextFamily = !string.IsNullOrWhiteSpace(capabilities.SystemFamily)
            ? SystemFamilies.Normalize(capabilities.SystemFamily)
            : SystemFamily;
        var isGateSwitch = (gatePhone is not null
            && !string.Equals(gatePhone, GatePhone, StringComparison.Ordinal)
            && !string.Equals(gatePhone, _loadedGatePhone, StringComparison.Ordinal))
            || !string.Equals(nextFamily, SystemFamily, StringComparison.Ordinal);

        SystemFamily = nextFamily;
        WritesEnabled = capabilities.WritesEnabled;
        if (boardInfo is not null)
        {
            BoardInfo = boardInfo;
        }
        else if (isGateSwitch)
        {
            BoardInfo = null;
        }

        OpenableRelays = openableRelays;
    }


    public async Task SaveRelayLabelsAsync(Dictionary<string, string> relayLabels, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(relayLabels);
        if (IsSaving || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        if (IsSeries1812)
        {
            var patch = Series1812Helper.ChangedRelayNameSettings(Prefs?.RelayLabels, relayLabels);
            if (patch.Count == 0)
            {
                return;
            }

            IsSaving = true;
            ErrorMessage = null;
            BannerMessage = null;

            try
            {
                await _api.SaveSettingsAsync(GatePhone, new Dictionary<string, string>(patch), ct);
                var refreshed = await SafeCallAsync(() => _api.GetPrefsAsync(GatePhone, ct), ct);
                if (refreshed is not null)
                {
                    Prefs = refreshed;
                    PrefsUpdated?.Invoke(this, refreshed);
                }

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
        if (IsSeries1812 || IsSaving || string.IsNullOrWhiteSpace(GatePhone) || trackerIndex is not (1 or 2))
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
        if (original is { Secret: true }
            && (SettingValue1812.IsMaskedSecret(value) || string.IsNullOrWhiteSpace(value)))
        {
            _draftValues.Remove(key);
            PendingDraftCount = _draftValues.Count;
            OnPropertyChanged(nameof(DraftValues));
            return;
        }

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

    // Returns the first schema validation error across pending drafts, or null when valid.
    public string? GetFirstDraftValidationError()
    {
        var fields = Snapshot(AllFields);
        var maxRelays = MaxRelays;
        var filtered = SettingValue1812.StripMaskedSecretEdits(fields, _draftValues);
        foreach (var (key, value) in filtered)
        {
            var field = fields.FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.Ordinal));
            var error = SettingValue1812.ValidateSettingValue(field, value, maxRelays);
            if (error is not null)
            {
                var label = string.IsNullOrWhiteSpace(field?.Name) ? key : field.Name;
                return $"{label}: {error}";
            }
        }

        return null;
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

        var changes = SettingValue1812.StripMaskedSecretEdits(Snapshot(AllFields), _draftValues);
        if (changes.Count == 0)
        {
            _draftValues.Clear();
            PendingDraftCount = 0;
            OnPropertyChanged(nameof(DraftValues));
            return null;
        }

        var validationError = GetFirstDraftValidationError();
        if (validationError is not null)
        {
            ErrorMessage = validationError;
            BannerMessage = null;
            return null;
        }

        IsSaving = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.SaveSettingsAsync(GatePhone, changes, ct);
            _draftValues.Clear();
            PendingDraftCount = 0;
            OnPropertyChanged(nameof(DraftValues));

            await LoadInternalAsync(GatePhone, force: true, ct);
            if (IsSeries1812 && Prefs is not null)
            {
                PrefsUpdated?.Invoke(this, Prefs);
            }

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
