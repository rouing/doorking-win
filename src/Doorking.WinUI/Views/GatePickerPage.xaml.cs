using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Doorking.Core.Models;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Doorking.WinUI.Views;

public sealed partial class GatePickerPage : Page, INotifyPropertyChanged
{
    private readonly AppShellViewModel _shellVm;
    private readonly GatePickerViewModel _vm;

    private bool _isLoading;
    private bool _isBusy;
    private string _errorText = string.Empty;

    public GatePickerPage()
    {
        var services = App.CurrentApp.Services;
        _shellVm = services.GetRequiredService<AppShellViewModel>();
        _vm = services.GetRequiredService<GatePickerViewModel>();

        InitializeComponent();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<GateInfoDto> GateItems { get; } = [];

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetField(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(IsEmptyState));
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetField(ref _isBusy, value);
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

    public bool IsEmptyState => !IsLoading && GateItems.Count == 0;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.Gates.CollectionChanged += OnGatesCollectionChanged;
        _vm.GateOpened += OnGateOpened;

        await _vm.LoadGatesAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.Gates.CollectionChanged -= OnGatesCollectionChanged;
        _vm.GateOpened -= OnGateOpened;
        base.OnNavigatedFrom(e);
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        UiDispatcherHelper.RunOnUi(DispatcherQueue, SyncFromVm);

    private void OnGatesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () =>
        {
            UiDispatcherHelper.SyncCollection(GateItems, _vm.Gates);
            OnPropertyChanged(nameof(IsEmptyState));
        });

    private void OnGateOpened(object? sender, GateInfoDto gate)
    {
        UiDispatcherHelper.RunOnUi(DispatcherQueue, async () =>
        {
            await _shellVm.OpenGateAsync(gate);
        });
    }

    private void SyncFromVm()
    {
        IsLoading = _vm.IsLoading;
        IsBusy = _vm.IsLoading || _vm.IsRefreshing || !string.IsNullOrWhiteSpace(_vm.OpeningPhone);
        ErrorText = _vm.ErrorMessage ?? string.Empty;
        UiDispatcherHelper.SyncCollection(GateItems, _vm.Gates);
        OnPropertyChanged(nameof(IsEmptyState));
    }

    private async void OnOpenGateClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: GateInfoDto gate })
        {
            await _vm.OpenGateAsync(gate);
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await _vm.RefreshGatesAsync();
    }

    private async void OnSignOutClick(object sender, RoutedEventArgs e)
    {
        await _shellVm.SignOutAsync();
    }

    private void OnErrorClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.ErrorMessage = null;
        ErrorText = string.Empty;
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
