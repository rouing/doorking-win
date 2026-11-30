using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Doorking.WinUI.Views;

public sealed class BoardSettingRowItem : INotifyPropertyChanged
{
    private readonly Action<string, string> _onValueChanged;
    private string _currentValue;

    public BoardSettingRowItem(
        GateSettingRowDto dto,
        string effectiveValue,
        Action<string, string> onValueChanged)
    {
        Key = dto.Key ?? string.Empty;
        Name = string.IsNullOrWhiteSpace(dto.Name) ? Key : dto.Name;
        Note = dto.Note ?? string.Empty;
        GateValue = dto.Gate ?? string.Empty;
        OriginalValue = dto.Value ?? string.Empty;
        Editable = dto.Editable;
        MaxLength = dto.MaxLength is > 0 ? dto.MaxLength.Value : 0;
        _currentValue = effectiveValue ?? string.Empty;
        _onValueChanged = onValueChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Key { get; }
    public string Name { get; }
    public string Note { get; }
    public string GateValue { get; }
    public string OriginalValue { get; }
    public bool Editable { get; }
    public bool IsReadOnly => !Editable;
    public int MaxLength { get; }

    public string GateValueCaption =>
        string.IsNullOrWhiteSpace(GateValue)
            ? "Last pulled gate value: (empty)"
            : $"Last pulled gate value: {GateValue}";

    public bool IsModified => !string.Equals(_currentValue, OriginalValue, StringComparison.Ordinal);

    public string CurrentValue
    {
        get => _currentValue;
        set
        {
            var safe = value ?? string.Empty;
            if (string.Equals(_currentValue, safe, StringComparison.Ordinal))
            {
                return;
            }

            _currentValue = safe;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentValue)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsModified)));
            _onValueChanged(Key, safe);
        }
    }

    public void ResetToOriginal()
    {
        if (string.Equals(_currentValue, OriginalValue, StringComparison.Ordinal))
        {
            return;
        }

        _currentValue = OriginalValue;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentValue)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsModified)));
    }
}

public sealed partial class BoardSettingsControl : UserControl, INotifyPropertyChanged
{
    private readonly BoardSettingsViewModel _vm;

    private string _loadedPhone = string.Empty;
    private bool _isSyncingGroups;
    private List<string> _renderedGroups = [];
    private bool _isBusy;
    private int _pendingDraftCount;
    private string _syncTimestampsText = string.Empty;
    private string _errorText = string.Empty;
    private string _bannerText = string.Empty;

    public BoardSettingsControl()
    {
        _vm = App.CurrentApp.Services.GetRequiredService<BoardSettingsViewModel>();
        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<BoardSettingRowItem> FieldItems { get; } = [];

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanSaveDrafts));
            }
        }
    }

    public int PendingDraftCount
    {
        get => _pendingDraftCount;
        private set
        {
            if (SetField(ref _pendingDraftCount, value))
            {
                OnPropertyChanged(nameof(HasPendingDrafts));
                OnPropertyChanged(nameof(CanSaveDrafts));
                OnPropertyChanged(nameof(PendingDraftsBadgeText));
            }
        }
    }

    public bool HasPendingDrafts => PendingDraftCount > 0;

    public bool CanSaveDrafts => PendingDraftCount > 0 && !IsBusy;

    public string PendingDraftsBadgeText =>
        string.Format(CultureInfo.CurrentCulture, "{0} unsaved change(s)", PendingDraftCount);

    public string SyncTimestampsText
    {
        get => _syncTimestampsText;
        private set => SetField(ref _syncTimestampsText, value ?? string.Empty);
    }

    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (SetField(ref _errorText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    public string BannerText
    {
        get => _bannerText;
        private set
        {
            if (SetField(ref _bannerText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasBanner));
            }
        }
    }

    public bool HasBanner => !string.IsNullOrWhiteSpace(BannerText);

    public async Task EnsureLoadedAsync(string gatePhone)
    {
        if (string.IsNullOrWhiteSpace(gatePhone))
        {
            return;
        }

        if (string.Equals(_loadedPhone, gatePhone, StringComparison.Ordinal))
        {
            return;
        }

        _loadedPhone = gatePhone;
        await _vm.LoadAsync(gatePhone);
        SyncFromVm(rebuildFields: true);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged += OnVmPropertyChanged;
        SyncFromVm(rebuildFields: true);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged -= OnVmPropertyChanged;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var shouldRebuild = e.PropertyName is nameof(BoardSettingsViewModel.SelectedGroup)
            or nameof(BoardSettingsViewModel.IsLoading)
            or nameof(BoardSettingsViewModel.PulledAt)
            or nameof(BoardSettingsViewModel.SavedAt);
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () => SyncFromVm(rebuildFields: shouldRebuild));
    }

    private void SyncFromVm(bool rebuildFields)
    {
        IsBusy = _vm.IsLoading || _vm.IsSaving;
        PendingDraftCount = _vm.PendingDraftCount;
        ErrorText = _vm.ErrorMessage ?? string.Empty;
        BannerText = _vm.BannerMessage ?? string.Empty;

        var timeParts = new List<string>(2);
        var pulled = TimestampFormatter.FormatLocalDateTime(_vm.PulledAt);
        if (!string.IsNullOrWhiteSpace(pulled))
        {
            timeParts.Add($"Last pulled: {pulled}");
        }

        var saved = TimestampFormatter.FormatLocalDateTime(_vm.SavedAt);
        if (!string.IsNullOrWhiteSpace(saved))
        {
            timeParts.Add($"Working copy saved: {saved}");
        }

        SyncTimestampsText = string.Join(" · ", timeParts);

        SyncGroupSelectorBar();

        if (rebuildFields)
        {
            RebuildFieldItems();
        }
    }

    private void SyncGroupSelectorBar()
    {
        var groups = _vm.Groups.ToList();
        if (groups.SequenceEqual(_renderedGroups, StringComparer.Ordinal))
        {
            return;
        }

        _isSyncingGroups = true;
        try
        {
            _renderedGroups = groups;
            GroupSelectorBar.Items.Clear();

            SelectorBarItem? selectedItem = null;
            foreach (var group in groups)
            {
                var item = new SelectorBarItem
                {
                    Text = group,
                    Tag = group,
                };
                var safeId = new string(group.Where(char.IsLetterOrDigit).ToArray());
                AutomationProperties.SetAutomationId(item, $"BoardSettingsGroup_{safeId}");
                GroupSelectorBar.Items.Add(item);

                if (string.Equals(group, _vm.SelectedGroup, StringComparison.Ordinal))
                {
                    selectedItem = item;
                }
            }

            if (selectedItem is not null)
            {
                GroupSelectorBar.SelectedItem = selectedItem;
            }
            else if (GroupSelectorBar.Items.Count > 0)
            {
                GroupSelectorBar.SelectedItem = GroupSelectorBar.Items[0];
            }
        }
        finally
        {
            _isSyncingGroups = false;
        }
    }

    private void RebuildFieldItems()
    {
        var rows = _vm.VisibleFields
            .Select(field => new BoardSettingRowItem(
                field,
                _vm.GetEffectiveValue(field.Key),
                OnFieldDraftChanged))
            .ToList();
        UiDispatcherHelper.SyncCollection(FieldItems, rows);
    }

    private void OnFieldDraftChanged(string key, string value)
    {
        _vm.SetDraftValue(key, value);
        PendingDraftCount = _vm.PendingDraftCount;
    }

    private void OnGroupSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_isSyncingGroups)
        {
            return;
        }

        if (sender.SelectedItem is SelectorBarItem { Tag: string group })
        {
            _vm.SelectedGroup = group;
            RebuildFieldItems();
        }
    }

    private async void OnSaveDraftsClick(object sender, RoutedEventArgs e)
    {
        await _vm.SaveDraftsAsync();
        SyncFromVm(rebuildFields: true);
    }

    private void OnDiscardDraftsClick(object sender, RoutedEventArgs e)
    {
        _vm.DiscardDrafts();
        foreach (var item in FieldItems)
        {
            item.ResetToOriginal();
        }

        PendingDraftCount = _vm.PendingDraftCount;
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await _vm.LoadAsync();
        SyncFromVm(rebuildFields: true);
    }

    private void OnErrorClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.ErrorMessage = null;
        ErrorText = string.Empty;
    }

    private void OnBannerClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.BannerMessage = null;
        BannerText = string.Empty;
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
