using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class BoardSettingsViewModel : ObservableObject
{
    private readonly DoorkingApiClient _api;
    private readonly Dictionary<string, string> _draftValues = new(StringComparer.Ordinal);

    public BoardSettingsViewModel(DoorkingApiClient api)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        GatePhone = string.Empty;
        SelectedGroup = string.Empty;
        PulledAt = string.Empty;
        SavedAt = string.Empty;
    }

    public ObservableCollection<string> Groups { get; } = [];
    public ObservableCollection<GateSettingRowDto> AllFields { get; } = [];
    public ObservableCollection<GateSettingRowDto> VisibleFields { get; } = [];

    public IReadOnlyDictionary<string, string> DraftValues => _draftValues;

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
            var reply = await _api.GetSettingsAsync(GatePhone, ct).ConfigureAwait(false);
            PulledAt = reply.Pulled;
            SavedAt = reply.Saved;

            _draftValues.Clear();
            PendingDraftCount = 0;
            OnPropertyChanged(nameof(DraftValues));

            AllFields.Clear();
            var seenGroups = new HashSet<string>(StringComparer.Ordinal);
            var orderedGroups = new List<string>();
            foreach (var field in reply.Fields)
            {
                AllFields.Add(field);
                if (!string.IsNullOrWhiteSpace(field.Group) && seenGroups.Add(field.Group))
                {
                    orderedGroups.Add(field.Group);
                }
            }

            Groups.Clear();
            foreach (var group in orderedGroups)
            {
                Groups.Add(group);
            }

            if (string.IsNullOrWhiteSpace(SelectedGroup) || !seenGroups.Contains(SelectedGroup))
            {
                SelectedGroup = orderedGroups.Count > 0 ? orderedGroups[0] : string.Empty;
            }

            RebuildVisibleFields();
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

    public void SetDraftValue(string key, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        value ??= string.Empty;

        var original = AllFields.FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.Ordinal));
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

        var field = AllFields.FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.Ordinal));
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
            var reply = await _api.SaveSettingsAsync(GatePhone, changes, ct).ConfigureAwait(false);
            _draftValues.Clear();
            PendingDraftCount = 0;
            OnPropertyChanged(nameof(DraftValues));

            await LoadAsync(GatePhone, ct).ConfigureAwait(false);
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
        VisibleFields.Clear();
        var group = SelectedGroup;
        foreach (var field in AllFields)
        {
            if (string.IsNullOrWhiteSpace(group)
                || string.Equals(field.Group, group, StringComparison.Ordinal))
            {
                VisibleFields.Add(field);
            }
        }
    }
}
