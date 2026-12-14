using System.Collections.ObjectModel;
using Doorking.Core.Bridge;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Doorking.WinUI.Views;

/// <summary>Gate-Owned Bridges section and the unknown-connection-type guard of System Settings.</summary>
public sealed partial class SystemSettingsControl
{
    private string? _bridgesLoadedFor;
    private CancellationTokenSource? _otaPollCts;
    private bool _isFormattingClaimCode;
    private string _bridgeErrorText = string.Empty;
    private string _bridgeStatusText = string.Empty;
    private string _bridgeAdminSummary = string.Empty;
    private string _bridgeWifiText = string.Empty;
    private string _bridgeOtaText = string.Empty;
    private string _githubLatestText = string.Empty;
    private string _bridgeCredentialText = string.Empty;
    private string _selectedBridgeTitle = string.Empty;
    private double _bridgeOtaPercent;
    private bool _isBridgeOtaVisible;
    private bool _isBridgeIdle = true;
    private bool _showBridgeSection;
    private bool _hasSelectedBridge;
    private bool _showBridgeWifi;
    private bool _isGateLoginEditable = true;
    private string _gateConnTypeReadOnlyLabel = string.Empty;

    public ObservableCollection<BridgeRowItem> BridgeItems { get; } = [];

    public string UnknownConnTypeNote => SystemSettingsViewModel.UnknownConnTypeNote;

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

    public bool HasSelectedBridge
    {
        get => _hasSelectedBridge;
        private set => SetField(ref _hasSelectedBridge, value);
    }

    public string SelectedBridgeTitle
    {
        get => _selectedBridgeTitle;
        private set => SetField(ref _selectedBridgeTitle, value ?? string.Empty);
    }

    public string BridgeAdminSummary
    {
        get => _bridgeAdminSummary;
        private set => SetField(ref _bridgeAdminSummary, value ?? string.Empty);
    }

    public bool ShowBridgeWifi
    {
        get => _showBridgeWifi;
        private set => SetField(ref _showBridgeWifi, value);
    }

    public string BridgeWifiText
    {
        get => _bridgeWifiText;
        private set => SetField(ref _bridgeWifiText, value ?? string.Empty);
    }

    public string BridgeCredentialText
    {
        get => _bridgeCredentialText;
        private set
        {
            if (SetField(ref _bridgeCredentialText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasBridgeCredential));
            }
        }
    }

    public bool HasBridgeCredential => _bridgeCredentialText.Length > 0;

    public string GithubLatestText
    {
        get => _githubLatestText;
        private set => SetField(ref _githubLatestText, value ?? string.Empty);
    }

    public string BridgeOtaText
    {
        get => _bridgeOtaText;
        private set => SetField(ref _bridgeOtaText, value ?? string.Empty);
    }

    public double BridgeOtaPercent
    {
        get => _bridgeOtaPercent;
        private set => SetField(ref _bridgeOtaPercent, value);
    }

    public bool IsBridgeOtaVisible
    {
        get => _isBridgeOtaVisible;
        private set => SetField(ref _isBridgeOtaVisible, value);
    }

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
        BridgeCredentialText = _vm.BridgeCredentialText ?? string.Empty;
        UiDispatcherHelper.SyncCollection(BridgeItems, _vm.Snapshot(_vm.Bridges));

        var latest = _vm.GithubLatest;
        GithubLatestText = latest is null
            ? "Latest GitHub release is unavailable."
            : $"Latest GitHub release: {latest.Tag}";

        var selected = _vm.SelectedBridge;
        HasSelectedBridge = selected is not null;
        SelectedBridgeTitle = selected is null
            ? string.Empty
            : string.IsNullOrWhiteSpace(selected.Name) ? selected.DisplayId : selected.Name;
        ShowBridgeWifi = _vm.ShowBridgeWifi;
        BridgeAdminSummary = FormatBridgeAdminSummary(_vm.BridgeAdmin);
        BridgeWifiText = FormatBridgeWifi(_vm.BridgeAdmin);

        var ota = _vm.BridgeOta;
        BridgeOtaText = SystemSettingsViewModel.FormatBridgeOtaStatus(ota);
        BridgeOtaPercent = ota?.Percent ?? 0;
        IsBridgeOtaVisible = _vm.IsBridgeOtaActive;

        if (!ShowBridgeSection)
        {
            _bridgesLoadedFor = null;
            StopBridgeOtaPoll();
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

    private static string FormatBridgeAdminSummary(BridgeAdminStatus? admin) =>
        admin is null
            ? "Status not loaded. Choose Load status."
            : string.Join(
                Environment.NewLine,
                $"Firmware {admin.Firmware} (ESP-IDF {admin.Idf}) · {ConnTypeHelper.FormatBoardVariant(admin.BoardVariant)} · {ConnTypeHelper.FormatKeySource(admin.KeySource)}",
                $"Uptime {TimeSpan.FromSeconds(admin.UptimeS):d\\.hh\\:mm\\:ss} · last reset: {admin.ResetReason}",
                $"Network: {admin.Network.Link}, {admin.Network.Ipv4} · server {admin.Server.State}",
                $"Serial: {(admin.Serial.Ready ? "ready" : "not ready")} at {admin.Serial.Baud} baud · radio {admin.Radio.State}");

    /// <summary><c>RC-26</c>: Wi-Fi details only exist on boards that have Wi-Fi.</summary>
    private static string FormatBridgeWifi(BridgeAdminStatus? admin) =>
        admin is null || admin.BoardVariant == BridgeWire.BoardP4Eth
            ? string.Empty
            : string.IsNullOrWhiteSpace(admin.Network.WifiSsid)
                ? "Wi-Fi: not connected"
                : $"Wi-Fi: {admin.Network.WifiSsid} ({admin.Network.WifiRssi?.ToString() ?? "?"} dBm)";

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

    private async void OnBridgeManageClick(object sender, RoutedEventArgs e)
    {
        if (BridgeFromTag(sender) is not { } bridge)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            StopBridgeOtaPoll();
            _vm.SelectBridge(bridge);
            await _vm.LoadBridgeAdminStatusAsync();
            await _vm.RefreshBridgeOtaStatusAsync();
            StartBridgeOtaPoll(bridge.Id);
        }, msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgeManageClick");
    }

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

        var formatted = ConnTypeHelper.FormatClaimCode(sender.Text);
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

    private async void OnBridgeClaimClick(object sender, RoutedEventArgs e) =>
        await UiErrorGuard.RunAsync(async () =>
        {
            if (await _vm.ClaimBridgeAsync(BridgeClaimDeviceIdBox.Text, BridgeClaimNameBox.Text, BridgeClaimCodeBox.Text, BridgeClaimAssignBox.IsChecked == true))
            {
                BridgeClaimDeviceIdBox.Text = string.Empty;
                BridgeClaimNameBox.Text = string.Empty;
                BridgeClaimCodeBox.Text = string.Empty;
                BridgeClaimAssignBox.IsChecked = false;
                if (_vm.GateLogin is { } login)
                {
                    _shellVm.UpdateActiveGateConnection(login.ConnType, login.Capabilities);
                }
            }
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
            await _vm.SaveGateLoginAsync(new GateLoginUpdateRequest(
                dksUser: null,
                connType: ConnTypes.SerialBridge,
                bridgeDevice: bridge.Id));
            if (_vm.GateLogin is { } login)
            {
                _shellVm.UpdateActiveGateConnection(login.ConnType, login.Capabilities);
            }

            ApplySync(SyncFlags.Status | SyncFlags.GateLogin | SyncFlags.Bridges, forceRebuild: false);
        }, msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgeActivateClick");
    }

    private async void OnBridgeLoadStatusClick(object sender, RoutedEventArgs e) =>
        await UiErrorGuard.RunAsync(() => _vm.LoadBridgeAdminStatusAsync(), msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgeLoadStatusClick");

    private async void OnBridgeRecoverRadioClick(object sender, RoutedEventArgs e) =>
        await UiErrorGuard.RunAsync(async () =>
        {
            if (await ConfirmBridgeAsync(
                "Recover radio",
                "Reset the bridge's radio module and re-apply its profile? Live relays pause briefly.",
                "Recover",
                "RecoverBridgeRadioConfirmDialog"))
            {
                await _vm.RecoverBridgeRadioAsync();
            }
        }, msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgeRecoverRadioClick");

    private async void OnBridgeRestartClick(object sender, RoutedEventArgs e) =>
        await UiErrorGuard.RunAsync(async () =>
        {
            // Step-up sign-in is requested by the API client (WinUiStepUpCoordinator) when the server asks for it.
            if (await ConfirmBridgeAsync(
                "Restart bridge",
                "Restart the bridge now? It will be offline for about a minute.",
                "Restart",
                "RestartBridgeConfirmDialog"))
            {
                await _vm.RestartBridgeAsync();
            }
        }, msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgeRestartClick");

    private async void OnBridgeLocalGrantClick(object sender, RoutedEventArgs e) =>
        await UiErrorGuard.RunAsync(() => _vm.IssueBridgeLocalGrantAsync(), msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgeLocalGrantClick");

    private async void OnBridgeRevealLocalUserClick(object sender, RoutedEventArgs e) =>
        await UiErrorGuard.RunAsync(() => _vm.RevealBridgeLocalUserAsync(), msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgeRevealLocalUserClick");

    private void OnBridgeCredentialDismissClick(object sender, RoutedEventArgs e) => _vm.ClearBridgeCredential();

    private async void OnBridgePullGithubClick(object sender, RoutedEventArgs e) =>
        await UiErrorGuard.RunAsync(() => _vm.PullBridgeFirmwareFromGithubAsync(), msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgePullGithubClick");

    private async void OnBridgeStartOtaClick(object sender, RoutedEventArgs e) =>
        await UiErrorGuard.RunAsync(async () =>
        {
            if (_vm.SelectedBridge is not { } bridge)
            {
                return;
            }

            if (!await ConfirmBridgeAsync(
                "Start firmware update",
                "Update this bridge's firmware now? It restarts when the update finishes.",
                "Start update",
                "StartBridgeOtaConfirmDialog"))
            {
                return;
            }

            await _vm.StartBridgeOtaAsync();
            StartBridgeOtaPoll(bridge.Id);
        }, msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgeStartOtaClick");

    private async void OnBridgeAbortOtaClick(object sender, RoutedEventArgs e) =>
        await UiErrorGuard.RunAsync(async () =>
        {
            if (await ConfirmBridgeAsync(
                "Abort firmware update",
                "Stop the running firmware update? The bridge keeps its current firmware.",
                "Abort update",
                "AbortBridgeOtaConfirmDialog"))
            {
                await _vm.AbortBridgeOtaAsync();
            }
        }, msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgeAbortOtaClick");

    private async void OnBridgeOtaStatusClick(object sender, RoutedEventArgs e) =>
        await UiErrorGuard.RunAsync(() => _vm.RefreshBridgeOtaStatusAsync(), msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgeOtaStatusClick");

    /// <summary>Starts the single OTA poller for a bridge (replacing any running one) when its update is active.</summary>
    private void StartBridgeOtaPoll(string bridgeId)
    {
        StopBridgeOtaPoll();
        if (!_vm.IsBridgeOtaActive)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _otaPollCts = cts;
        _ = PollBridgeOtaAsync(bridgeId, cts);
    }

    private void StopBridgeOtaPoll()
    {
        var cts = Interlocked.Exchange(ref _otaPollCts, null);
        cts?.Cancel();
    }

    /// <summary>Polls the live OTA status every 2 seconds until it finishes, another bridge is chosen, or the poller is cancelled.</summary>
    private async Task PollBridgeOtaAsync(string bridgeId, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        try
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                try
                {
                    while (IsLoaded && _vm.SelectedBridge?.Id == bridgeId && _vm.IsBridgeOtaActive)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(2), ct);
                        await _vm.RefreshBridgeOtaStatusAsync(ct);
                    }

                    ct.ThrowIfCancellationRequested();
                    await _vm.LoadBridgesAsync(ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // Replaced, stopped or the section was hidden.
                }
            }, msg => BridgeErrorText = msg, "SystemSettingsControl.PollBridgeOta");
        }
        finally
        {
            Interlocked.CompareExchange(ref _otaPollCts, null, cts);
            cts.Dispose();
        }
    }

    /// <summary>
    /// Provision on LAN: reads a bridge's info from its local address, prefills the claim form with its device ID and
    /// claim code, and sends an unlinked (plain) or linked (Security 2) <c>configure</c> command.
    /// </summary>
    private async void OnBridgeProvisionLanClick(object sender, RoutedEventArgs e) =>
        await UiErrorGuard.RunAsync(ShowProvisionLanDialogAsync, msg => BridgeErrorText = msg, "SystemSettingsControl.OnBridgeProvisionLanClick");

    private async Task ShowProvisionLanDialogAsync()
    {
        using var lan = new BridgeLanClient();
        using var cts = new CancellationTokenSource();
        var ct = cts.Token;
        BridgeProvisionInfo? info = null;

        var addressBox = new TextBox { Header = "Bridge address", PlaceholderText = "192.168.1.50 or doorking-bridge.local" };
        AutomationProperties.SetAutomationId(addressBox, "SysBridgeLanAddressBox");
        var connectButton = new Button { Content = "Connect" };
        AutomationProperties.SetAutomationId(connectButton, "SysBridgeLanConnectButton");
        var infoText = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Visibility = Visibility.Collapsed };
        var errorText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        if (Application.Current.Resources.TryGetValue("DangerAccentBrush", out var dangerBrush)
            && dangerBrush is Microsoft.UI.Xaml.Media.Brush danger)
        {
            errorText.Foreground = danger;
        }

        AutomationProperties.SetAutomationId(errorText, "SysBridgeLanErrorText");
        var serverBox = new TextBox
        {
            Header = "Server address the bridge connects to",
            Text = _shellVm.Session?.Transports?.BridgeUrl ?? string.Empty,
            PlaceholderText = "wss://",
        };
        var hostnameBox = new TextBox { Header = "Hostname (optional)", PlaceholderText = "lowercase letters, digits, hyphens", MaxLength = 32 };
        var ssidBox = new TextBox { Header = "Wi-Fi name (optional)" };
        var wifiPassBox = new PasswordBox { Header = "Wi-Fi password" };
        var userBox = new TextBox { Header = "Local sign-in user" };
        var passBox = new PasswordBox { Header = "Local sign-in password" };
        var wifiPanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        wifiPanel.Children.Add(ssidBox);
        wifiPanel.Children.Add(wifiPassBox);
        var authPanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        authPanel.Children.Add(new TextBlock
        {
            Text = "This bridge is linked to a server. Use a one-time grant or the offline break-glass user from Bridge admin.",
            TextWrapping = TextWrapping.Wrap,
        });
        authPanel.Children.Add(userBox);
        authPanel.Children.Add(passBox);
        var configPanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        configPanel.Children.Add(serverBox);
        configPanel.Children.Add(hostnameBox);
        configPanel.Children.Add(wifiPanel);
        configPanel.Children.Add(authPanel);

        var content = new StackPanel { Spacing = 10, MinWidth = 380 };
        content.Children.Add(addressBox);
        content.Children.Add(connectButton);
        content.Children.Add(infoText);
        content.Children.Add(configPanel);
        content.Children.Add(errorText);

        var dialog = new ContentDialog
        {
            Title = "Provision bridge on LAN",
            Content = new ScrollViewer { Content = content, MaxHeight = 520 },
            PrimaryButtonText = "Send configuration",
            SecondaryButtonText = "Use for claim",
            CloseButtonText = "Close",
            IsPrimaryButtonEnabled = false,
            IsSecondaryButtonEnabled = false,
        };
        AutomationProperties.SetAutomationId(dialog, "SysBridgeProvisionLanDialog");

        // Closing the dialog disposes `lan` and abandons any in-flight request; the handlers below must not touch UI afterwards.
        dialog.Closed += (_, _) => cts.Cancel();

        void ShowError(string text)
        {
            errorText.Text = text;
            errorText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        static string Describe(Exception ex) =>
            ex is BridgeLanException lan ? BridgeLanClient.FormatErrorText(lan.Code, lan.Field) : ex.Message;

        connectButton.Click += async (_, _) =>
        {
            ShowError(string.Empty);
            connectButton.IsEnabled = false;
            try
            {
                info = await lan.GetInfoAsync(addressBox.Text, ct);
                var claim = ConnTypeHelper.FormatClaimCode(info.ClaimCode);
                infoText.Text = string.Join(
                    Environment.NewLine,
                    $"Device ID: {info.DeviceId}",
                    $"{ConnTypeHelper.FormatBoardVariant(info.BoardVariant)} · {ConnTypeHelper.FormatKeySource(info.KeySource)} · firmware {info.Firmware}",
                    info.Linked ? "Linked to a server" : "Not linked yet",
                    claim.Length > 0 ? $"Claim code: {claim}" : "No claim code shown");
                infoText.Visibility = Visibility.Visible;
                configPanel.Visibility = Visibility.Visible;
                authPanel.Visibility = info.IsSec2Required ? Visibility.Visible : Visibility.Collapsed;
                var wifiCapable = info.IsSec2Required
                    && info.Features.Contains("wifi")
                    && info.BoardVariant != BridgeWire.BoardP4Eth;
                wifiPanel.Visibility = wifiCapable ? Visibility.Visible : Visibility.Collapsed;
                dialog.IsPrimaryButtonEnabled = true;
                dialog.IsSecondaryButtonEnabled = true;
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                // The dialog was closed while the request was running.
                return;
            }
            catch (Exception ex) when (ex is BridgeLanException or HttpRequestException)
            {
                info = null;
                ShowError(Describe(ex));
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    connectButton.IsEnabled = true;
                }
            }
        };

        dialog.SecondaryButtonClick += (_, _) =>
        {
            if (info is null)
            {
                return;
            }

            BridgeClaimDeviceIdBox.Text = info.DeviceId;
            BridgeClaimCodeBox.Text = ConnTypeHelper.FormatClaimCode(info.ClaimCode);
        };

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if (info is null)
            {
                args.Cancel = true;
                return;
            }

            var deferral = args.GetDeferral();
            try
            {
                ShowError(string.Empty);
                static string? Blank(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
                var command = new BridgeConfigureRequest
                {
                    ServerUrl = Blank(serverBox.Text),
                    Hostname = Blank(hostnameBox.Text),
                    WifiSsid = wifiPanel.Visibility == Visibility.Visible ? Blank(ssidBox.Text) : null,
                    WifiPass = wifiPanel.Visibility == Visibility.Visible && Blank(ssidBox.Text) is not null
                        ? wifiPassBox.Password
                        : null,
                };
                if (command.ServerUrl is null && command.Hostname is null && command.WifiSsid is null)
                {
                    ShowError("Enter at least one setting to send.");
                    args.Cancel = true;
                    return;
                }

                var reply = info.IsSec2Required
                    ? await lan.SendSec2CommandAsync(addressBox.Text, userBox.Text.Trim(), passBox.Password, command, info, ct)
                    : await lan.SendCommandAsync(addressBox.Text, command, info, ct);
                _vm.SetBridgeStatusMessage(reply.Restart
                    ? "Configuration sent. The bridge is restarting."
                    : "Configuration sent to the bridge.");
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                // The dialog was closed while the request was running.
            }
            catch (Exception ex) when (ex is BridgeLanException or HttpRequestException)
            {
                ShowError(Describe(ex));
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };

        await _dialogService.ShowAsync(() => XamlRoot, _ => dialog);
    }
}
