using System.Collections.ObjectModel;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Doorking.WinUI.Views.Bridge;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Doorking.WinUI.Views;

/// <summary>Gate-Owned Bridges section and the unknown-connection-type guard of System Settings.</summary>
public sealed partial class SystemSettingsControl
{
    private string? _bridgesLoadedFor;
    private bool _isFormattingClaimCode;
    private string _bridgeErrorText = string.Empty;
    private string _bridgeStatusText = string.Empty;
    private bool _isBridgeIdle = true;
    private bool _showBridgeSection;
    private bool _isGateLoginEditable = true;
    private string _gateConnTypeReadOnlyLabel = string.Empty;

    public ObservableCollection<BridgeRowItem> BridgeItems { get; } = [];

    public string UnknownConnTypeNote { get; } = SystemSettingsViewModel.UnknownConnTypeNote;

    public bool IsGateLoginEditable
    {
        get => _isGateLoginEditable;
        private set
        {
            if (SetField(ref _isGateLoginEditable, value))
            {
                OnPropertyChanged(nameof(IsGateLoginReadOnly));
                NotifyGateLoginEditabilityChanged();
            }
        }
    }

    public bool IsGateLoginReadOnly => !_isGateLoginEditable;

    public string GateConnTypeReadOnlyLabel
    {
        get => _gateConnTypeReadOnlyLabel;
        private set => SetField(ref _gateConnTypeReadOnlyLabel, value ?? string.Empty);
    }

    public bool ShowBridgeSection
    {
        get => _showBridgeSection;
        private set => SetField(ref _showBridgeSection, value);
    }

    public bool IsBridgeIdle
    {
        get => _isBridgeIdle;
        private set => SetField(ref _isBridgeIdle, value);
    }

    public string BridgeErrorText
    {
        get => _bridgeErrorText;
        private set
        {
            if (SetField(ref _bridgeErrorText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasBridgeError));
            }
        }
    }

    public bool HasBridgeError => _bridgeErrorText.Length > 0;

    public string BridgeStatusText
    {
        get => _bridgeStatusText;
        private set
        {
            if (SetField(ref _bridgeStatusText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasBridgeStatus));
            }
        }
    }

    public bool HasBridgeStatus => _bridgeStatusText.Length > 0;

    private string _bridgeClaimAssignNotice = string.Empty;

    public string BridgeClaimAssignNotice
    {
        get => _bridgeClaimAssignNotice;
        private set
        {
            if (SetField(ref _bridgeClaimAssignNotice, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasBridgeClaimAssignNotice));
            }
        }
    }

    public bool HasBridgeClaimAssignNotice => _bridgeClaimAssignNotice.Length > 0;

    public bool CanAssignClaimedBridge => _vm.LoginResource.HasBaseline;

    private void OnBridgeItemsCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) =>
        ScheduleSync(SyncFlags.Bridges);

    /// <summary>Mirrors the view model's bridge state into bindable properties and loads bridges once per gate.</summary>
    private void ApplyBridgeSync()
    {
        IsGateLoginEditable = _vm.IsConnTypeKnown;
        GateConnTypeReadOnlyLabel = ConnTypeHelper.GetLabel(_vm.GateLogin?.ConnType);
        ShowBridgeSection = _vm.ShowBridgeSection && _vm.IsAdmin;
        IsBridgeIdle = !_vm.BridgeBusy;
        BridgeErrorText = _vm.BridgeErrorMessage ?? string.Empty;
        BridgeStatusText = _vm.BridgeStatusMessage ?? string.Empty;
        BridgeClaimAssignNotice = _vm.BridgeClaimAssignNotice ?? string.Empty;
        OnPropertyChanged(nameof(HasBridgeClaimAssignNotice));
        OnPropertyChanged(nameof(CanAssignClaimedBridge));
        _isSyncingClaimAssign = true;
        try
        {
            BridgeClaimAssignBox.IsChecked = _vm.IsBridgeClaimAssignChecked;
        }
        finally
        {
            _isSyncingClaimAssign = false;
        }

        UiDispatcherHelper.SyncCollection(BridgeItems, _vm.Snapshot(_vm.Bridges));


        if (!ShowBridgeSection)
        {
            _bridgesLoadedFor = null;
        }
        else if (!string.IsNullOrWhiteSpace(_vm.GatePhone) && !_vm.BridgeBusy)
        {
            if (!string.Equals(_bridgesLoadedFor, _vm.GatePhone, StringComparison.Ordinal) && !_vm.HasBridgeLoadError)
            {
                _bridgesLoadedFor = _vm.GatePhone;
                _ = LoadBridgesGuardedAsync();
            }
            else if (_vm.HasBridgeLoadError)
            {
                // Forget the failed load so Refresh (or switching gates) tries again instead of showing a stale empty list.
                _bridgesLoadedFor = null;
            }
        }
    }

    private async Task LoadBridgesGuardedAsync()
    {
        await UiErrorGuard.RunAsync(
            () => _vm.LoadBridgesAsync(),
            msg => BridgeErrorText = msg,
            "SystemSettingsControl.LoadBridges");
    }

    private async void OnBridgeRefreshClick(object sender, RoutedEventArgs e) =>
        await UiErrorGuard.RunAsync(
            () => _vm.LoadBridgesAsync(),
            msg => BridgeErrorText = msg,
            "SystemSettingsControl.OnBridgeRefreshClick");

    private static BridgeDeviceInfo? BridgeFromTag(object sender) =>
        (sender as FrameworkElement)?.Tag as BridgeDeviceInfo;

    /// <summary>Opens the 7-tab Bridge Admin overlay for the row's bridge.</summary>
    private async void OnBridgeManageClick(object sender, RoutedEventArgs e)
    {
        if (BridgeFromTag(sender) is not { } bridge)
        {
            return;
        }

        await UiErrorGuard.RunAsync(
            () => ShowBridgeAdminAsync(bridge, BridgeAdminTab.Status),
            msg => BridgeErrorText = msg,
            "SystemSettingsControl.OnBridgeManageClick");
    }

    /// <summary>Shows Bridge Admin in the window overlay (so step-up and confirmations open above it), then refreshes the list.</summary>
    private async Task ShowBridgeAdminAsync(BridgeDeviceInfo bridge, BridgeAdminTab tab)
    {
        var title = string.IsNullOrWhiteSpace(bridge.Name) ? bridge.DisplayId : bridge.Name;
        var panel = new BridgeAdminDialog(_vm.GatePhone, bridge, _vm, tab);
        await App.CurrentApp.Services.GetRequiredService<OverlayHostService>()
            .ShowAsync($"Bridge admin: {title}", panel, "BridgeAdminOverlay");
        await _vm.LoadBridgesAsync();
    }

    /// <summary>1-click firmware update from the row's update badge; progress shows on Bridge Admin's Firmware OTA tab.</summary>
    private async void OnBridgeOneClickUpdateClick(object sender, RoutedEventArgs e)
    {
        if (BridgeFromTag(sender) is not { } bridge)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            if (!await ConfirmBridgeAsync(
                "Update bridge firmware",
                $"Install {bridge.Name}'s latest firmware release now? The bridge restarts when the update finishes.",
                "Update",
                "OneClickUpdateBridgeConfirmDialog"))
            {
                return;
            }

            if (await _vm.OneClickUpdateBridgeAsync(bridge))
            {
                await ShowBridgeAdminAsync(bridge, BridgeAdminTab.Ota);
            }
        }, msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgeOneClickUpdateClick");
    }

    /// <summary><c>AC-33</c>: approve a USB-C console sign-in code typed by hand (deep links open it from MainWindow).</summary>
    private async void OnBridgeApproveConsoleClick(object sender, RoutedEventArgs e) =>
        await UiErrorGuard.RunAsync(async () =>
        {
            var message = await BridgeConsoleApproveDialog.RunAsync(
                _dialogService,
                App.CurrentApp.Services.GetRequiredService<DoorkingApiClient>(),
                () => XamlRoot,
                initialCode: null,
                defaultGatePhone: _vm.GatePhone);
            if (message is not null)
            {
                await _vm.LoadBridgesAsync();
                _vm.SetBridgeStatusMessage(message);
            }
        }, msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgeApproveConsoleClick");

    private async void OnBridgeIdentifyClick(object sender, RoutedEventArgs e)
    {
        if (BridgeFromTag(sender) is not { } bridge)
        {
            return;
        }

        await UiErrorGuard.RunAsync(() => _vm.IdentifyBridgeAsync(bridge), msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgeIdentifyClick");
    }

    private async void OnBridgeRenameClick(object sender, RoutedEventArgs e)
    {
        if (BridgeFromTag(sender) is not { } bridge)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var box = new TextBox { Header = "Bridge name", Text = bridge.Name, MaxLength = 64 };
            AutomationProperties.SetAutomationId(box, "SysBridgeRenameBox");
            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root => new ContentDialog
                {
                    XamlRoot = root,
                    Title = "Rename bridge",
                    Content = box,
                    PrimaryButtonText = "Rename",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary,
                });
            if (result == ContentDialogResult.Primary)
            {
                await _vm.RenameBridgeAsync(bridge, box.Text);
            }
        }, msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgeRenameClick");
    }

    private async void OnBridgeRevokeClick(object sender, RoutedEventArgs e)
    {
        if (BridgeFromTag(sender) is not { } bridge)
        {
            return;
        }

        // Step-up sign-in is requested by the API client (WinUiStepUpCoordinator) when the server asks for it.
        await UiErrorGuard.RunAsync(async () =>
        {
            if (await ConfirmBridgeAsync(
                "Revoke bridge",
                $"Revoke {bridge.Name}? It will be disconnected and can no longer reach this gate.",
                "Revoke",
                "RevokeBridgeConfirmDialog"))
            {
                await _vm.RevokeBridgeAsync(bridge);
            }
        }, msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgeRevokeClick");
    }

    private async void OnBridgeForgetClick(object sender, RoutedEventArgs e)
    {
        if (BridgeFromTag(sender) is not { } bridge)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            if (await ConfirmBridgeAsync(
                "Forget bridge",
                $"Remove {bridge.Name} from this gate's list? A bridge that is still active must be revoked first.",
                "Forget",
                "ForgetBridgeConfirmDialog"))
            {
                await _vm.ForgetBridgeAsync(bridge);
            }
        }, msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgeForgetClick");
    }

    private Task<bool> ConfirmBridgeAsync(string title, string message, string primary, string automationId) =>
        _dialogService.ShowConfirmAsync(() => XamlRoot, title, message, primary, "Cancel", automationId);

    private void OnBridgeClaimCodeTextChanging(TextBox sender, TextBoxTextChangingEventArgs args)
    {
        if (_isFormattingClaimCode)
        {
            return;
        }

        var formatted = CrockfordCodeHelper.FormatPartial(sender.Text);
        if (string.Equals(formatted, sender.Text, StringComparison.Ordinal))
        {
            return;
        }

        _isFormattingClaimCode = true;
        try
        {
            sender.Text = formatted;
            sender.SelectionStart = formatted.Length;
        }
        finally
        {
            _isFormattingClaimCode = false;
        }
    }

    private bool _isSyncingClaimAssign;

    private void OnBridgeClaimAssignChanged(object sender, RoutedEventArgs e)
    {
        if (_isSyncingClaimAssign)
        {
            return;
        }

        _vm.SetBridgeClaimAssign(BridgeClaimAssignBox.IsChecked == true);
    }

    private void OnBridgeClaimAssignNoticeClosed(InfoBar sender, InfoBarClosedEventArgs args) =>
        _vm.DismissBridgeClaimAssignNotice();

    private async void OnBridgeClaimClick(object sender, RoutedEventArgs e) =>
        await UiErrorGuard.RunAsync(async () =>
        {
            var assign = _vm.IsBridgeClaimAssignChecked;
            var basedOn = assign ? _vm.BridgeClaimAssignBasedOn : null;
            var result = await _vm.ClaimBridgeAsync(BridgeClaimDeviceIdBox.Text, BridgeClaimNameBox.Text, BridgeClaimCodeBox.Text, assign, basedOn);
            if (result == ClaimBridgeResult.Claimed)
            {
                BridgeClaimDeviceIdBox.Text = string.Empty;
                BridgeClaimNameBox.Text = string.Empty;
                BridgeClaimCodeBox.Text = string.Empty;
            }

            ApplyBridgeSync();
        }, msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgeClaimClick");

    /// <summary>Makes the chosen bridge the gate's active connection (<c>serial_bridge</c> Gate Login).</summary>
    private async void OnBridgeActivateClick(object sender, RoutedEventArgs e)
    {
        if (BridgeFromTag(sender) is not { } bridge)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var basedOn = _vm.DisplayedLoginRevision;
            var result = await _vm.ActivateBridgeAsync(bridge.Id, basedOn);
            if (result == SaveGateLoginResult.Committed)
            {
                await _vm.LoadBridgesAsync();
            }

            ApplySync(SyncFlags.Status | SyncFlags.Bridges, forceRebuild: false);
        }, msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgeActivateClick");
    }

    /// <summary>Opens bridge provisioning (LAN DNS-SD / manual address or Bluetooth LE) in the window overlay.</summary>
    private async void OnBridgeProvisionLanClick(object sender, RoutedEventArgs e) =>
        await UiErrorGuard.RunAsync(async () =>
        {
            var bridgeHost = _shellVm.Session?.Transports?.BridgeHost;
            if (string.IsNullOrWhiteSpace(bridgeHost))
            {
                BridgeErrorText = "Bridge server host not configured";
            }

            var panel = new BridgeProvisionDialog(_vm, bridgeHost);
            await App.CurrentApp.Services.GetRequiredService<OverlayHostService>()
                .ShowAsync("Provision bridge", panel, "BridgeProvisionOverlay", panel.ConfirmDismissAsync, panel.TransportsClosed);
            await _vm.LoadBridgesAsync();
        }, msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgeProvisionLanClick");
}
