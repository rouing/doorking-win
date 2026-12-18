using System.Collections.ObjectModel;
using Doorking.Core.Bridge;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Windows.Devices.Enumeration;

namespace Doorking.WinUI.Views.Bridge;

/// <summary>A bridge found by DNS-SD (<c>_dks-bridge._tcp</c>) on the local network.</summary>
public sealed record LanBridgeCandidate(string Id, string Name, string Address);

/// <summary>A bridge advertising <c>DKS-Bridge-*</c> over Bluetooth LE.</summary>
public sealed record BleBridgeCandidate(ulong Address, string Name, short Rssi)
{
    public string Detail => $"Signal {Rssi} dBm";
}

/// <summary>
/// Bridge provisioning panel (LAN via DNS-SD or manual address, Bluetooth LE): reads bridge info, identifies it, unlocks
/// Security 2 on linked bridges, saves network/server settings, runs Save &amp; Claim, and flashes local OTA.
/// Hosted by <see cref="OverlayHostService"/>.
/// </summary>
public sealed partial class BridgeProvisionDialog : UserControl
{
    // DNS-SD protocol id from "Enumerate devices over a network" (Windows.Devices.Enumeration).
    private const string DnssdAqs =
        "System.Devices.AepService.ProtocolId:=\"{4526e8c1-8aac-4153-9b16-55e86ada0e54}\" AND "
        + "System.Devices.Dnssd.Domain:=\"local\" AND System.Devices.Dnssd.ServiceName:=\"_dks-bridge._tcp\"";

    private static readonly string[] DnssdProperties =
    [
        "System.Devices.Dnssd.HostName",
        "System.Devices.Dnssd.InstanceName",
        "System.Devices.IpAddress",
    ];

    private readonly SystemSettingsViewModel _settings;
    private readonly DoorkingApiClient _api;
    private readonly DialogService _dialogs;
    private readonly WinRtBridgeBleClient _bleClient;
    private readonly BridgeLanClient _lan = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ObservableCollection<LanBridgeCandidate> _lanCandidates = [];
    private readonly ObservableCollection<BleBridgeCandidate> _bleCandidates = [];
    private DeviceWatcher? _lanWatcher;
    private IDisposable? _bleScan;
    private WinRtBridgeBleSession? _bleSession;
    private string? _lanHost;
    private string? _sec2User;
    private string? _sec2Pass;
    private BridgeProvisionInfo? _info;
    private string? _lastSavedPayload;
    private byte[]? _localFirmware;
    private CancellationTokenSource? _otaCts;
    private bool _closed;

    public BridgeProvisionDialog(SystemSettingsViewModel settings, string? defaultServerUrl)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        var services = App.CurrentApp.Services;
        _api = services.GetRequiredService<DoorkingApiClient>();
        _dialogs = services.GetRequiredService<DialogService>();
        _bleClient = services.GetRequiredService<WinRtBridgeBleClient>();
        InitializeComponent();
        LanList.ItemsSource = _lanCandidates;
        BleList.ItemsSource = _bleCandidates;
        ServerUrlBox.Text = defaultServerUrl ?? string.Empty;
        ClaimNameBox.Text = string.IsNullOrWhiteSpace(settings.GatePhone) ? "Main Gate Bridge" : $"Bridge {settings.GatePhone}";
        var hasGate = !string.IsNullOrWhiteSpace(settings.GatePhone);
        OtaGithubRadio.IsEnabled = hasGate;
        OtaServerRadio.IsEnabled = hasGate;
        OtaSourceButtons.SelectedIndex = hasGate ? 0 : 2;
        StartLanDiscovery();
    }

    private bool IsConnected => _info is not null && (_lanHost is not null || _bleSession is { IsClosed: false });

    private bool IsUnlocked => _info is { } info
        && (!info.IsSec2Required || (_bleSession?.IsSec2Authenticated ?? _sec2User is not null));

    // --- Lifecycle ---------------------------------------------------------------------------------------------

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _closed = true;
        _lifetime.Cancel();
        _otaCts?.Cancel();
        StopLanDiscovery();
        StopBleScan();
        _bleSession?.Dispose();
        _bleSession = null;
        _lan.Dispose();
    }

    private void OnTransportChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TransportPivot.SelectedIndex != 1)
        {
            StopBleScan();
        }
    }

    // --- LAN -----------------------------------------------------------------------------------------------------

    private void StartLanDiscovery()
    {
        try
        {
            _lanWatcher = DeviceInformation.CreateWatcher(DnssdAqs, DnssdProperties, DeviceInformationKind.AssociationEndpointService);
            _lanWatcher.Added += (_, device) => OnUi(() => AddLanCandidate(device));
            _lanWatcher.Removed += (_, update) => OnUi(() =>
            {
                if (_lanCandidates.FirstOrDefault(c => c.Id == update.Id) is { } gone)
                {
                    _lanCandidates.Remove(gone);
                }
            });
            _lanWatcher.EnumerationCompleted += (_, _) => OnUi(() => LanScanText.Text = _lanCandidates.Count == 0
                ? "No bridges announced themselves on this network. Enter an address below."
                : "Select a bridge to connect:");
            _lanWatcher.Start();
        }
        catch (Exception ex)
        {
            // Discovery is a convenience; the manual address path still works.
            UiErrorGuard.Report(ex, "BridgeProvisionDialog.StartLanDiscovery");
            LanScanText.Text = "Local network discovery is unavailable. Enter the bridge address below.";
        }
    }

    private void AddLanCandidate(DeviceInformation device)
    {
        var host = device.Properties.TryGetValue("System.Devices.Dnssd.HostName", out var h) ? h as string : null;
        var ip = device.Properties.TryGetValue("System.Devices.IpAddress", out var a) && a is string[] { Length: > 0 } ips
            ? ips.FirstOrDefault(BridgeAdminHelpers.IsValidStrictIpv4)
            : null;
        var address = ip ?? (string.IsNullOrEmpty(host) ? null : host.TrimEnd('.'));
        if (address is null || _lanCandidates.Any(c => c.Id == device.Id))
        {
            return;
        }

        var name = device.Properties.TryGetValue("System.Devices.Dnssd.InstanceName", out var n) && n is string instance && instance.Length > 0
            ? instance
            : device.Name;
        _lanCandidates.Add(new LanBridgeCandidate(device.Id, name, address));
        LanScanText.Text = "Select a bridge to connect:";
    }

    private void StopLanDiscovery()
    {
        if (_lanWatcher is { Status: DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted } watcher)
        {
            watcher.Stop();
        }

        _lanWatcher = null;
    }

    private void OnLanItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LanBridgeCandidate candidate)
        {
            LanAddressBox.Text = candidate.Address;
            OnLanConnectClick(sender, new RoutedEventArgs());
        }
    }

    private void OnLanConnectClick(object sender, RoutedEventArgs e) =>
        Run(async ct =>
        {
            var host = BridgeLanClient.ValidateLanTarget(LanAddressBox.Text);
            Disconnect();
            var info = await _lan.GetInfoAsync(host, ct);
            _lanHost = host;
            ApplyInfo(info, prefill: true);
            ShowFeedback(InfoBarSeverity.Success, $"Connected to {info.DeviceId} over LAN.");
        });

    // --- Bluetooth -----------------------------------------------------------------------------------------------

    private void OnBleScanClick(object sender, RoutedEventArgs e)
    {
        if (_bleScan is not null)
        {
            StopBleScan();
            return;
        }

        _bleCandidates.Clear();
        try
        {
            _bleScan = _bleClient.StartScan(ad => OnUi(() =>
            {
                var existing = _bleCandidates.FirstOrDefault(c => c.Address == ad.Address);
                var next = new BleBridgeCandidate(ad.Address, ad.Name, ad.Rssi);
                if (existing is null)
                {
                    _bleCandidates.Add(next);
                    BleScanText.Text = "Select a bridge to connect:";
                }
                else if (existing != next)
                {
                    _bleCandidates[_bleCandidates.IndexOf(existing)] = next;
                }
            }));
        }
        catch (Exception ex)
        {
            ShowError(ex);
            return;
        }

        BleScanButton.Content = "Stop scan";
        BleScanProgress.IsActive = true;
        BleScanText.Text = "Scanning for DKS-Bridge-* devices…";
    }

    private void StopBleScan()
    {
        _bleScan?.Dispose();
        _bleScan = null;
        if (!_closed)
        {
            BleScanButton.Content = "Scan Bluetooth";
            BleScanProgress.IsActive = false;
        }
    }

    private void OnBleItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not BleBridgeCandidate candidate)
        {
            return;
        }

        StopBleScan();
        Run(async ct =>
        {
            Disconnect();
            var session = await _bleClient.ConnectAsync(candidate.Address, ct);
            if (_closed)
            {
                session.Dispose();
                return;
            }

            _bleSession = session;
            ApplyInfo(session.Info, prefill: true);
            ShowFeedback(InfoBarSeverity.Success, $"Connected to {candidate.Name} over Bluetooth.");
        });
    }

    // --- Connected bridge ----------------------------------------------------------------------------------------

    private void OnRefreshInfoClick(object sender, RoutedEventArgs e) =>
        Run(async ct => ApplyInfo(await ReadInfoAsync(ct), prefill: false));

    private async Task<BridgeProvisionInfo> ReadInfoAsync(CancellationToken ct)
    {
        if (_bleSession is { } session)
        {
            return await session.ReadInfoAsync(ct);
        }

        return await _lan.GetInfoAsync(_lanHost ?? throw new InvalidOperationException("Not connected."), ct);
    }

    private void OnBlinkClick(object sender, RoutedEventArgs e) =>
        Run(async ct =>
        {
            if (_bleSession is { } session)
            {
                await session.IdentifyAsync(ct);
                ShowFeedback(InfoBarSeverity.Success, "Identify LED blink sent over Bluetooth.");
            }
            else if (_lanHost is { } host && _info is { } info)
            {
                await _lan.SendCommandAsync(host, new BridgeConfigureRequest { Op = "identify" }, info, ct);
                ShowFeedback(InfoBarSeverity.Success, "Identify LED blink sent over LAN.");
            }
        });

    private void OnDisconnectClick(object sender, RoutedEventArgs e)
    {
        Disconnect();
        FeedbackBar.IsOpen = false;
    }

    private void Disconnect()
    {
        _otaCts?.Cancel();
        _bleSession?.Dispose();
        _bleSession = null;
        _lanHost = null;
        _sec2User = null;
        _sec2Pass = null;
        _info = null;
        _lastSavedPayload = null;
        ConnectedPanel.Visibility = Visibility.Collapsed;
    }

    private void OnUseForClaimClick(object sender, RoutedEventArgs e)
    {
        if (_info is { } info)
        {
            ClaimCodeBox.Text = ConnTypeHelper.FormatClaimCode(info.ClaimCode);
            ClaimPanel.Visibility = Visibility.Visible;
            ClaimNameBox.Focus(FocusState.Programmatic);
        }
    }

    private void ApplyInfo(BridgeProvisionInfo info, bool prefill)
    {
        _info = info;
        var claim = ConnTypeHelper.FormatClaimCode(info.ClaimCode);
        InfoText.Text = string.Join(
            Environment.NewLine,
            new[]
            {
                $"{info.DeviceId} · {(info.Linked ? "Linked" : "Unlinked")} · Serial {(info.SerialReady ? "ready" : "not ready")}",
                $"Network: {info.Network.Link} ({info.Network.Ipv4Mode}) · {info.Network.Hostname}",
                $"Server: {info.Server.Stage} ({info.Server.State})",
                $"{ConnTypeHelper.FormatBoardVariant(info.BoardVariant)} · firmware {info.Firmware} · chip rev {info.ChipRev}",
                claim.Length > 0 ? $"Claim code: {claim}" : string.Empty,
            }.Where(line => line.Length > 0));

        if (prefill)
        {
            if (!string.IsNullOrEmpty(info.Server.Url))
            {
                ServerUrlBox.Text = info.Server.Url;
            }

            HostnameBox.Text = info.Network.Hostname;
            StaticIpBox.IsChecked = info.Network.Ipv4Mode == "static";
            ClaimCodeBox.Text = claim;
        }

        var unlocked = IsUnlocked;
        var wifiCapable = info.BoardVariant != BridgeWire.BoardP4Eth && info.Features.Contains("wifi");
        // Wi-Fi may travel over the direct BLE link even unlinked; over plain LAN only inside a Security 2 session.
        var wifiAllowed = wifiCapable && (_bleSession is not null || info.IsSec2Required);
        ConnectedPanel.Visibility = Visibility.Visible;
        UseForClaimButton.Visibility = XamlHelpers.BoolToVisibility(!info.Linked && claim.Length > 0);
        Sec2Panel.Visibility = XamlHelpers.BoolToVisibility(info.IsSec2Required && !unlocked);
        SettingsPanel.Visibility = XamlHelpers.BoolToVisibility(unlocked);
        StaticIpPanel.Visibility = XamlHelpers.BoolToVisibility(StaticIpBox.IsChecked == true);
        WifiPanel.Visibility = XamlHelpers.BoolToVisibility(wifiAllowed);
        WifiNoteText.Visibility = XamlHelpers.BoolToVisibility(wifiCapable && !wifiAllowed);
        ClaimPanel.Visibility = XamlHelpers.BoolToVisibility(!info.Linked && !string.IsNullOrWhiteSpace(_settings.GatePhone));
        OtaPanel.Visibility = XamlHelpers.BoolToVisibility(unlocked);
        UpdateOtaSource();
    }

    private void OnSec2UnlockClick(object sender, RoutedEventArgs e) =>
        Run(async ct =>
        {
            var user = Sec2UserBox.Text.Trim();
            var pass = Sec2PassBox.Password;
            if (user.Length == 0 || pass.Length == 0)
            {
                ShowFeedback(InfoBarSeverity.Warning, "Enter the local sign-in username and password.");
                return;
            }

            if (_bleSession is { } session)
            {
                await session.AuthenticateSec2Async(user, pass, ct);
                ApplyInfo(await session.ReadInfoAsync(ct), prefill: false);
                ShowFeedback(InfoBarSeverity.Success, "Security 2 session unlocked over Bluetooth.");
                return;
            }

            // LAN opens a fresh Security 2 session per command and a one-time grant is consumed on its first
            // handshake, so do not spend it on a test read: keep the credentials for the next save or OTA.
            if (_info is { } info)
            {
                _sec2User = user;
                _sec2Pass = pass;
                ApplyInfo(info, prefill: false);
                ShowFeedback(
                    InfoBarSeverity.Informational,
                    "Credentials kept for the next LAN command. A one-time grant covers one save or one OTA; sign in again after it.");
            }
        });

    private void OnStaticIpClick(object sender, RoutedEventArgs e) =>
        StaticIpPanel.Visibility = XamlHelpers.BoolToVisibility(StaticIpBox.IsChecked == true);

    private BridgeConfigureRequest BuildPayload()
    {
        static string? Blank(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        var useStatic = StaticIpBox.IsChecked == true;
        var request = new BridgeConfigureRequest
        {
            ServerUrl = Blank(ServerUrlBox.Text),
            Hostname = Blank(HostnameBox.Text),
            EthUseStatic = useStatic,
            EthIp = useStatic ? Blank(EthIpBox.Text) : null,
            EthNetmask = useStatic ? Blank(EthMaskBox.Text) : null,
            EthGateway = useStatic ? Blank(EthGatewayBox.Text) : null,
            EthDns = useStatic ? Blank(EthDnsBox.Text) : null,
        };
        if (WifiPanel.Visibility == Visibility.Visible)
        {
            if (WifiClearBox.IsChecked == true)
            {
                request.WifiClear = true;
            }
            else if (Blank(WifiSsidBox.Text) is { } ssid)
            {
                request.WifiSsid = ssid;
                request.WifiPass = WifiPassBox.Password;
            }
        }

        return request;
    }

    private string? ValidatePayload(BridgeConfigureRequest request)
    {
        if (request.ServerUrl is { } url && !BridgeAdminHelpers.IsValidBridgeServerUrl(url))
        {
            return "Enter a valid server WebSocket URL (wss://).";
        }

        if (request.EthUseStatic == true)
        {
            foreach (var (value, label) in new[] { (request.EthIp, "static IP"), (request.EthNetmask, "netmask"), (request.EthGateway, "gateway") })
            {
                if (!BridgeAdminHelpers.IsValidStrictIpv4(value))
                {
                    return $"Enter a valid IPv4 {label}.";
                }
            }

            if (request.EthDns is { } dns && !BridgeAdminHelpers.IsValidStrictIpv4(dns))
            {
                return "Enter a valid IPv4 DNS server.";
            }
        }

        return null;
    }

    /// <summary>True when the form differs from both the bridge's reported state and the last payload saved here.</summary>
    private bool NeedsConfigure(BridgeConfigureRequest request, BridgeProvisionInfo info)
    {
        if (System.Text.Json.JsonSerializer.Serialize(request, DoorkingJsonContext.Default.BridgeConfigureRequest) == _lastSavedPayload)
        {
            return false;
        }

        return string.IsNullOrEmpty(info.Server.Url)
            || (request.ServerUrl is { } url && url != info.Server.Url)
            || (request.Hostname is { } host && host != info.Network.Hostname)
            || (request.EthUseStatic == true) != (info.Network.Ipv4Mode == "static")
            || request.EthIp is not null
            || request.HasWifiFields;
    }

    private async Task<BridgeConfigureReply> ConfigureAsync(BridgeConfigureRequest request, CancellationToken ct)
    {
        var info = _info ?? throw new InvalidOperationException("Not connected.");
        BridgeConfigureReply reply;
        if (_bleSession is { } session)
        {
            reply = await session.ConfigureAsync(request, ct);
        }
        else if (info.IsSec2Required)
        {
            reply = await _lan.SendSec2CommandAsync(_lanHost!, _sec2User!, _sec2Pass!, request, info, ct);
        }
        else
        {
            reply = await _lan.SendCommandAsync(_lanHost!, request, info, ct);
        }

        _lastSavedPayload = System.Text.Json.JsonSerializer.Serialize(request, DoorkingJsonContext.Default.BridgeConfigureRequest);
        return reply;
    }

    private void OnSaveSettingsClick(object sender, RoutedEventArgs e) =>
        Run(async ct =>
        {
            var request = BuildPayload();
            if (ValidatePayload(request) is { } error)
            {
                ShowFeedback(InfoBarSeverity.Error, error);
                return;
            }

            var reply = await ConfigureAsync(request, ct);
            ShowFeedback(
                InfoBarSeverity.Success,
                reply.Restart ? "Saved bridge settings. The bridge is restarting to apply changes." : "Saved bridge settings.");
        });

    private void OnClaimClick(object sender, RoutedEventArgs e) =>
        Run(async ct =>
        {
            if (_info is not { } info)
            {
                return;
            }

            var name = ClaimNameBox.Text.Trim();
            var code = ConnTypeHelper.FormatClaimCode(ClaimCodeBox.Text);
            if (name.Length == 0 || code.Length != 9)
            {
                ShowFeedback(InfoBarSeverity.Error, "Enter a bridge name and the 8-character claim code (XXXX-XXXX).");
                return;
            }

            var configuredNow = false;
            if (IsUnlocked)
            {
                var request = BuildPayload();
                if (NeedsConfigure(request, info))
                {
                    if (ValidatePayload(request) is { } error)
                    {
                        ShowFeedback(InfoBarSeverity.Error, error);
                        return;
                    }

                    ClaimProgressText.Text = "Saving bridge settings…";
                    await ConfigureAsync(request, ct);
                    configuredNow = true;
                }
            }

            var timeoutS = configuredNow ? 60 : 30;
            var pending = await _settings.PollPendingBridgeReadyAsync(
                info.DeviceId,
                TimeSpan.FromSeconds(timeoutS),
                elapsed => OnUi(() => ClaimProgressText.Text = $"Waiting for the bridge to connect to the server… {elapsed}s"),
                ct: ct);
            ClaimProgressText.Text = string.Empty;
            if (pending?.AlreadyRegistered == true)
            {
                ShowFeedback(InfoBarSeverity.Warning, "This bridge is already registered to a gate.");
                return;
            }

            if (pending?.Ready != true)
            {
                ShowFeedback(
                    InfoBarSeverity.Warning,
                    $"Bridge did not connect to the server within {timeoutS}s — check Wi-Fi/Ethernet and select Save & Claim again once it's online.");
                return;
            }

            var assign = ClaimAssignToggle.IsOn;
            if (await _settings.ClaimBridgeAsync(info.DeviceId, name, code, assign, ct))
            {
                ShowFeedback(
                    InfoBarSeverity.Success,
                    assign ? $"Registered bridge \"{name}\" and switched gate to Serial Bridge." : $"Registered bridge \"{name}\".");
                ClaimPanel.Visibility = Visibility.Collapsed;
            }
            else
            {
                ShowFeedback(InfoBarSeverity.Error, _settings.BridgeErrorMessage ?? "Could not claim the bridge.");
            }
        });

    // --- Local OTA -----------------------------------------------------------------------------------------------

    private void OnOtaSourceChanged(object sender, SelectionChangedEventArgs e) => UpdateOtaSource();

    private void UpdateOtaSource()
    {
        var variant = _info?.BoardVariant ?? string.Empty;
        var source = OtaSourceButtons.SelectedIndex;
        OtaReleaseCombo.Visibility = XamlHelpers.BoolToVisibility(source == 1);
        OtaFileButton.Visibility = XamlHelpers.BoolToVisibility(source == 2);
        OtaSourceText.Text = source switch
        {
            0 => $"Downloads the latest GitHub firmware for {ConnTypeHelper.FormatBoardVariant(variant)} and flashes it directly to the bridge.",
            2 => _localFirmware is null ? "Choose a firmware .bin built for this board." : $"Selected file: {_localFirmware.Length:N0} bytes.",
            _ => string.Empty,
        };
        if (source == 1 && _info is not null && OtaReleaseCombo.ItemsSource is null)
        {
            Run(async ct =>
            {
                var releases = await _api.ListBridgeOtaReleasesAsync(variant, ct);
                OtaReleaseCombo.ItemsSource = releases;
                OtaReleaseCombo.SelectedIndex = releases.Count > 0 ? 0 : -1;
                OtaSourceText.Text = releases.Count == 0 ? $"No server firmware releases found for {ConnTypeHelper.FormatBoardVariant(variant)}." : string.Empty;
            });
        }
    }

    private void OnOtaFileClick(object sender, RoutedEventArgs e) =>
        Run(async ct =>
        {
            if (App.CurrentApp.MainWindow is not { } window)
            {
                return;
            }

            var picker = new FileOpenPicker(window.AppWindow.Id);
            picker.FileTypeFilter.Add(".bin");
            var file = await picker.PickSingleFileAsync();
            if (file is null || string.IsNullOrEmpty(file.Path))
            {
                return;
            }

            OtaStatusText.Text = "Reading local firmware file…";
            _localFirmware = await File.ReadAllBytesAsync(file.Path, ct);
            OtaStatusText.Text = string.Empty;
            UpdateOtaSource();
        });

    private void OnOtaFlashClick(object sender, RoutedEventArgs e) =>
        Run(async ct =>
        {
            if (_info is not { } info)
            {
                return;
            }

            if (_bleSession is { HasOtaCharacteristic: false })
            {
                ShowFeedback(InfoBarSeverity.Error, "This bridge firmware does not advertise the BLE OTA characteristic (d9a40003).");
                return;
            }

            var source = OtaSourceButtons.SelectedIndex;
            var release = OtaReleaseCombo.SelectedItem as BridgeOtaRelease;
            if ((source == 1 && release is null) || (source == 2 && _localFirmware is null))
            {
                ShowFeedback(InfoBarSeverity.Warning, source == 1 ? "Choose a server release first." : "Choose a .bin file first.");
                return;
            }

            if (!await _dialogs.ShowConfirmAsync(
                () => XamlRoot,
                "Flash firmware",
                $"Flash new firmware to {info.DeviceId}? The bridge restarts when the update finishes.",
                "Flash",
                "Cancel",
                "BridgeProvisionOtaConfirmDialog",
                ct))
            {
                return;
            }

            using var otaCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _otaCts = otaCts;
            OtaAbortButton.IsEnabled = true;
            OtaFlashButton.IsEnabled = false;
            OtaProgressBar.Value = 0;
            try
            {
                byte[] bytes;
                string label;
                switch (source)
                {
                    case 0:
                        OtaStatusText.Text = "Downloading firmware from GitHub…";
                        var github = await _api.DownloadGithubBridgeAppBinaryAsync(_settings.GatePhone, info.BoardVariant, null, otaCts.Token);
                        (bytes, label) = (github.Bytes, $"GitHub {github.Version}");
                        break;
                    case 1:
                        OtaStatusText.Text = "Downloading server firmware…";
                        var server = await _api.DownloadBridgeOtaReleaseBinaryAsync(_settings.GatePhone, release!.Id, otaCts.Token);
                        (bytes, label) = (server.Bytes, $"release {release.Version}");
                        break;
                    default:
                        (bytes, label) = (_localFirmware!, "local file");
                        break;
                }

                OtaStatusText.Text = $"Flashing {label}…";
                var progress = new Progress<BridgeLanOtaProgress>(p => OtaProgressBar.Value = p.Percent);
                if (_bleSession is { } session)
                {
                    await session.FlashOtaAsync(bytes, info.BoardVariant, progress, otaCts.Token);
                }
                else
                {
                    await _lan.FlashLanOtaAsync(_lanHost!, bytes, info.BoardVariant, info, _sec2User, _sec2Pass, progress, otaCts.Token);
                }

                OtaProgressBar.Value = 100;
                OtaStatusText.Text = "Complete — bridge is restarting with new firmware.";
            }
            catch (OperationCanceledException) when (otaCts.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                OtaStatusText.Text = "Aborted.";
            }
            finally
            {
                _otaCts = null;
                if (!_closed)
                {
                    OtaAbortButton.IsEnabled = false;
                    OtaFlashButton.IsEnabled = true;
                }
            }
        });

    private void OnOtaAbortClick(object sender, RoutedEventArgs e) => _otaCts?.Cancel();

    // --- Helpers -------------------------------------------------------------------------------------------------

    private async void Run(Func<CancellationToken, Task> action)
    {
        var ct = _lifetime.Token;
        BusyBar.Visibility = Visibility.Visible;
        try
        {
            await action(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Overlay closed while the operation was running.
        }
        catch (Exception ex)
        {
            if (!_closed)
            {
                ShowError(ex);
            }

            if (ex is not (BridgeLanException or BridgeBleException or HttpRequestException or DoorkingApiException or InvalidOperationException))
            {
                UiErrorGuard.Report(ex, "BridgeProvisionDialog");
            }
        }
        finally
        {
            if (!_closed)
            {
                BusyBar.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void ShowError(Exception ex) => ShowFeedback(InfoBarSeverity.Error, ex switch
    {
        BridgeLanException lan => BridgeLanClient.FormatErrorText(lan.Code, lan.Field),
        BridgeBleException ble => BridgeLanClient.FormatErrorText(ble.Code),
        _ => ex.Message,
    });

    private void ShowFeedback(InfoBarSeverity severity, string message)
    {
        if (_closed)
        {
            return;
        }

        FeedbackBar.Severity = severity;
        FeedbackBar.Message = message;
        FeedbackBar.IsOpen = true;
    }

    private void OnUi(Action action) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_closed)
            {
                action();
            }
        });
}
