using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Doorking.Core.Bridge;
using Doorking.Core.Models;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace Doorking.WinUI.Views.Bridge;

/// <summary>
/// 7-tab Bridge Admin panel (Status, Logs, Network &amp; Server, Device Settings, Radio &amp; AT, Firmware OTA, Audit),
/// hosted by <see cref="OverlayHostService"/> so step-up and confirmation dialogs can open above it.
/// </summary>
public sealed partial class BridgeAdminDialog : UserControl
{
    private readonly SystemSettingsViewModel _settings;
    private readonly DialogService _dialogs;
    private readonly OverlayHostService _overlay;
    private readonly BridgeAdminTab _initialTab;
    private readonly Dictionary<string, NumberBox> _radioBoxes = new(StringComparer.Ordinal);
    private bool _syncing;
    private bool _registrationRunning;

    public BridgeAdminDialog(
        string gatePhone,
        BridgeDeviceInfo bridge,
        SystemSettingsViewModel settings,
        BridgeAdminTab initialTab = BridgeAdminTab.Status)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        var services = App.CurrentApp.Services;
        _dialogs = services.GetRequiredService<DialogService>();
        _overlay = services.GetRequiredService<OverlayHostService>();
        Vm = ActivatorUtilities.CreateInstance<BridgeAdminViewModel>(services);
        Vm.Initialize(gatePhone, bridge, initialTab: initialTab);
        Vm.StatusSynced = (id, serialReady, firmware) => _settings.PatchBridgeFromStatus(id, serialReady, firmware);
        _initialTab = initialTab;
        InitializeComponent();
        BuildRadioFields();
    }

    public BridgeAdminViewModel Vm { get; }

    // --- Lifecycle ---------------------------------------------------------------------------------------------

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Vm.PropertyChanged += OnVmPropertyChanged;
        LogTagCombo.Text = Vm.LogLevelTag;
        LogLevelCombo.SelectedItem = Vm.LogLevelValue;
        SetPivotIndex(_initialTab);
        RunGuarded(() => Vm.SelectTabAsync(_initialTab), "BridgeAdminDialog.OnLoaded");
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // Overlay closed: stop config/trial, ota/status and post-OTA reconnect polling.
        Vm.PropertyChanged -= OnVmPropertyChanged;
        Vm.StatusSynced = null;
        Vm.Dispose();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(BridgeAdminViewModel.SelectedTab):
                SetPivotIndex(Vm.SelectedTab);
                break;
            case nameof(BridgeAdminViewModel.ConfigDraft):
                LoadConfigForm(Vm.ConfigDraft);
                break;
            case nameof(BridgeAdminViewModel.Status):
                _syncing = true;
                BleToggle.IsOn = Vm.Status?.BleActive == true;
                _syncing = false;
                break;
            case nameof(BridgeAdminViewModel.E220Draft):
            case nameof(BridgeAdminViewModel.E220Config):
                LoadE220Form();
                break;
            case nameof(BridgeAdminViewModel.RadioDraft):
                LoadRadioFields(Vm.RadioDraft);
                break;
            case nameof(BridgeAdminViewModel.SelectedReleaseId):
                _syncing = true;
                OtaReleaseCombo.SelectedItem = Vm.OtaReleases.FirstOrDefault(r => r.Id == Vm.SelectedReleaseId);
                _syncing = false;
                break;
        }
    }

    private void SetPivotIndex(BridgeAdminTab tab)
    {
        _syncing = true;
        TabsPivot.SelectedIndex = (int)tab;
        _syncing = false;
    }

    private void OnTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var index = TabsPivot.SelectedIndex;
        // Ignore the Pivot's own initial selection before Loaded; OnLoaded opens the requested tab.
        if (_syncing || !IsLoaded || index < 0 || index == (int)Vm.SelectedTab)
        {
            return;
        }

        RunGuarded(() => Vm.SelectTabAsync((BridgeAdminTab)index), "BridgeAdminDialog.OnTabSelectionChanged");
    }

    private void OnFeedbackClosed(InfoBar sender, InfoBarClosedEventArgs args) => Vm.ClearFeedback();

    // --- Status --------------------------------------------------------------------------------------------------

    private void OnRefreshStatusClick(object sender, RoutedEventArgs e) =>
        RunGuarded(() => Vm.LoadStatusAsync(), "BridgeAdminDialog.OnRefreshStatusClick");

    private void OnIdentifyClick(object sender, RoutedEventArgs e) =>
        RunGuarded(async () =>
        {
            if (Vm.Bridge is not { } bridge)
            {
                return;
            }

            await RunRegistrationAsync(() => _settings.IdentifyBridgeAsync(bridge, showInList: false), closeOnSuccess: false);
        }, "BridgeAdminDialog.OnIdentifyClick");

    private void OnRevokeClick(object sender, RoutedEventArgs e) =>
        RunGuarded(async () =>
        {
            if (Vm.Bridge is not { } bridge
                || !await ConfirmAsync(
                    "Revoke bridge",
                    $"Revoke {bridge.Name}? It will be disconnected and can no longer reach this gate.",
                    "Revoke",
                    "BridgeAdminRevokeConfirmDialog"))
            {
                return;
            }

            await RunRegistrationAsync(() => _settings.RevokeBridgeAsync(bridge, showInList: false), closeOnSuccess: true);
        }, "BridgeAdminDialog.OnRevokeClick");

    private void OnForgetClick(object sender, RoutedEventArgs e) =>
        RunGuarded(async () =>
        {
            if (Vm.Bridge is not { } bridge
                || !await ConfirmAsync(
                    "Forget bridge",
                    $"Remove {bridge.Name} from this gate's bridge list? A forgotten bridge must be claimed again before it can be used.",
                    "Forget",
                    "BridgeAdminForgetConfirmDialog"))
            {
                return;
            }

            await RunRegistrationAsync(() => _settings.ForgetBridgeAsync(bridge, showInList: false), closeOnSuccess: true);
        }, "BridgeAdminDialog.OnForgetClick");

    // --- Logs ----------------------------------------------------------------------------------------------------

    private void OnLogsNewerClick(object sender, RoutedEventArgs e) =>
        RunGuarded(() => Vm.LoadLogsAsync(Vm.Logs?.Next), "BridgeAdminDialog.OnLogsNewerClick");

    private void OnLogsReloadClick(object sender, RoutedEventArgs e) =>
        RunGuarded(() => Vm.LoadLogsAsync(0), "BridgeAdminDialog.OnLogsReloadClick");

    // --- Network & Server ----------------------------------------------------------------------------------------

    private void LoadConfigForm(BridgeAdminConfig? config)
    {
        if (config is null)
        {
            return;
        }

        HostnameBox.Text = config.Hostname;
        NetModeCombo.SelectedIndex = config.NetMode == "static" ? 1 : 0;
        IpBox.Text = config.Ip;
        MaskBox.Text = config.Mask;
        GwBox.Text = config.Gw;
        DnsBox.Text = config.Dns;
        EthPhyCombo.SelectedIndex = Math.Clamp(config.EthPhyMode ?? 0, 0, 4);
        DnsPrimaryBox.Text = config.DnsPrimary ?? string.Empty;
        DnsBackupBox.Text = config.DnsBackup ?? string.Empty;
        ServerHostBox.Text = config.ServerHost ?? string.Empty;
        MdnsToggle.IsOn = config.MdnsEnabled ?? true;
        MdnsHostnameBox.Text = config.MdnsHostname ?? string.Empty;
        NtpToggle.IsOn = config.NtpEnabled ?? true;
        NtpServerBox.Text = config.NtpServer ?? string.Empty;
        TimezoneBox.Text = config.Timezone ?? string.Empty;
        WatchdogToggle.IsOn = config.WatchdogEnabled ?? false;
        WatchdogTimeoutBox.Value = config.WatchdogTimeoutS ?? double.NaN;
        SyslogToggle.IsOn = config.SyslogEnabled ?? false;
        SyslogHostBox.Text = config.SyslogHost ?? string.Empty;
        SyslogPortBox.Value = config.SyslogPort ?? double.NaN;
        StaticIpPanel.Visibility = XamlHelpers.BoolToVisibility(config.NetMode == "static");
    }

    private void OnNetModeChanged(object sender, SelectionChangedEventArgs e) =>
        StaticIpPanel.Visibility = XamlHelpers.BoolToVisibility(NetModeCombo.SelectedIndex == 1);

    private void OnRevertConfigClick(object sender, RoutedEventArgs e) => LoadConfigForm(Vm.Config);

    private void OnSaveConfigClick(object sender, RoutedEventArgs e) =>
        RunGuarded(async () =>
        {
            if (Vm.Config is not { } current)
            {
                return;
            }

            // Optional fields the firmware did not report stay null so the diff never sends them.
            var draft = current with
            {
                Hostname = HostnameBox.Text,
                NetMode = NetModeCombo.SelectedIndex == 1 ? "static" : "dhcp",
                Ip = IpBox.Text,
                Mask = MaskBox.Text,
                Gw = GwBox.Text,
                Dns = DnsBox.Text,
                ServerHost = ServerHostBox.Text,
                EthPhyMode = current.EthPhyMode is null ? null : EthPhyCombo.SelectedIndex,
                DnsPrimary = current.DnsPrimary is null && DnsPrimaryBox.Text.Length == 0 ? null : DnsPrimaryBox.Text,
                DnsBackup = current.DnsBackup is null && DnsBackupBox.Text.Length == 0 ? null : DnsBackupBox.Text,
                MdnsEnabled = current.MdnsEnabled is null ? null : MdnsToggle.IsOn,
                MdnsHostname = current.MdnsHostname is null && MdnsHostnameBox.Text.Length == 0 ? null : MdnsHostnameBox.Text,
                NtpEnabled = current.NtpEnabled is null ? null : NtpToggle.IsOn,
                NtpServer = current.NtpServer is null && NtpServerBox.Text.Length == 0 ? null : NtpServerBox.Text,
                Timezone = current.Timezone is null && TimezoneBox.Text.Length == 0 ? null : TimezoneBox.Text,
                WatchdogEnabled = current.WatchdogEnabled is null ? null : WatchdogToggle.IsOn,
                WatchdogTimeoutS = ToInt(WatchdogTimeoutBox.Value) ?? current.WatchdogTimeoutS,
                SyslogEnabled = current.SyslogEnabled is null ? null : SyslogToggle.IsOn,
                SyslogHost = current.SyslogHost is null && SyslogHostBox.Text.Length == 0 ? null : SyslogHostBox.Text,
                SyslogPort = ToInt(SyslogPortBox.Value) ?? current.SyslogPort,
            };
            await Vm.SaveConfigAsync(draft);
        }, "BridgeAdminDialog.OnSaveConfigClick");

    private void OnBleToggled(object sender, RoutedEventArgs e)
    {
        if (_syncing || Vm.Status is null || BleToggle.IsOn == (Vm.Status.BleActive == true))
        {
            return;
        }

        RunGuarded(() => Vm.SetBleEnabledAsync(BleToggle.IsOn), "BridgeAdminDialog.OnBleToggled");
    }

    // --- Device Settings -----------------------------------------------------------------------------------------

    private void OnRtcSyncClick(object sender, RoutedEventArgs e) =>
        RunGuarded(() => Vm.SyncRtcFromDeviceClockAsync(), "BridgeAdminDialog.OnRtcSyncClick");

    private void OnRtcSetClick(object sender, RoutedEventArgs e) =>
        RunGuarded(async () =>
        {
            if (!long.TryParse(RtcEpochBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var epoch))
            {
                SetFeedback(BridgeFeedbackSeverity.Error, "Enter the time as whole Unix seconds.");
                return;
            }

            await Vm.SetRtcEpochAsync(epoch);
        }, "BridgeAdminDialog.OnRtcSetClick");

    private void OnLogLevelApplyClick(object sender, RoutedEventArgs e) =>
        RunGuarded(
            () => Vm.SetLogLevelAsync((LogTagCombo.Text ?? string.Empty).Trim(), LogLevelCombo.SelectedItem as string ?? "info"),
            "BridgeAdminDialog.OnLogLevelApplyClick");

    private void OnCoredumpDownloadClick(object sender, RoutedEventArgs e) =>
        RunGuarded(async () =>
        {
            if (App.CurrentApp.MainWindow is not { } window || await Vm.DownloadCoredumpAsync() is not { } dump || !IsLoaded)
            {
                return;
            }

            var picker = new FileSavePicker(window.AppWindow.Id)
            {
                SuggestedFileName = Path.GetFileNameWithoutExtension(dump.FileName),
                DefaultFileExtension = ".elf",
            };
            picker.FileTypeChoices.Add("ESP-IDF core dump", [".elf"]);
            var target = await picker.PickSaveFileAsync();
            if (target is null || string.IsNullOrEmpty(target.Path))
            {
                return;
            }

            await File.WriteAllBytesAsync(target.Path, dump.Bytes);
            SetFeedback(BridgeFeedbackSeverity.Success, $"Saved core dump to {target.Path}.");
        }, "BridgeAdminDialog.OnCoredumpDownloadClick");

    private void OnCoredumpEraseClick(object sender, RoutedEventArgs e) =>
        RunGuarded(async () =>
        {
            if (await ConfirmAsync(
                "Erase core dump",
                "Erase the stored crash dump from the bridge? Download it first if you need it for diagnosis.",
                "Erase",
                "BridgeAdminCoredumpEraseConfirmDialog"))
            {
                await Vm.EraseCoredumpAsync();
            }
        }, "BridgeAdminDialog.OnCoredumpEraseClick");

    private void OnRestartClick(object sender, RoutedEventArgs e) =>
        RunGuarded(async () =>
        {
            if (await ConfirmAsync(
                "Restart bridge",
                "Restart the bridge now? The gate is unreachable until it reconnects.",
                "Restart",
                "BridgeAdminRestartConfirmDialog"))
            {
                await Vm.RestartBridgeAsync();
            }
        }, "BridgeAdminDialog.OnRestartClick");

    private void OnLocalGrantClick(object sender, RoutedEventArgs e) =>
        RunGuarded(() => Vm.IssueLocalAuthGrantAsync(), "BridgeAdminDialog.OnLocalGrantClick");

    private void OnHideCredentialsClick(object sender, RoutedEventArgs e) => Vm.HideCredentials();

    private void OnRevealUserClick(object sender, RoutedEventArgs e) =>
        RunGuarded(async () =>
        {
            if (await ConfirmAsync(
                "Reveal break-glass user",
                "Show the bridge's offline break-glass sign-in? The reveal is recorded in the bridge audit log.",
                "Reveal",
                "BridgeAdminRevealConfirmDialog"))
            {
                await Vm.RevealLocalUserAsync();
            }
        }, "BridgeAdminDialog.OnRevealUserClick");

    // --- Radio & AT ----------------------------------------------------------------------------------------------

    private void LoadE220Form()
    {
        var config = Vm.E220Config;
        var power = BridgeAdminHelpers.GetE220PowerOptions(config?.CapDbm ?? 22);
        E220PowerCombo.ItemsSource = power;
        E220ChannelBox.Maximum = BridgeAdminHelpers.GetE220BandInfo(config?.BandCode ?? 0, config?.FreqKhz).MaxChannel;
        if (Vm.E220Draft is not { } draft)
        {
            return;
        }

        E220AddressBox.Value = draft.Address;
        E220ChannelBox.Value = draft.Channel;
        E220BaudCombo.SelectedIndex = draft.BaudIdx;
        E220ParityCombo.SelectedIndex = draft.ParityIdx;
        E220AirRateCombo.SelectedIndex = draft.AirRateIdx;
        E220PacketSizeCombo.SelectedIndex = draft.PacketSizeIdx;
        E220PowerCombo.SelectedIndex = draft.PowerIdx < power.Count ? draft.PowerIdx : -1;
        E220WorCycleCombo.SelectedIndex = draft.WorCycleIdx;
        E220ChannelRssiBox.IsChecked = draft.ChannelRssi;
        E220RssiByteBox.IsChecked = draft.RssiByte;
        E220FixedModeBox.IsChecked = draft.FixedMode;
        E220LbtBox.IsChecked = draft.Lbt;
        E220WorTxBox.IsChecked = draft.WorTx;
        E220KeyBox.Text = Vm.E220KeyText;
    }

    private BridgeE220WriteRequest? ReadE220Form() =>
        Vm.E220Draft is not { } draft
            ? null
            : draft with
            {
                Address = ToInt(E220AddressBox.Value) ?? draft.Address,
                Channel = ToInt(E220ChannelBox.Value) ?? draft.Channel,
                BaudIdx = E220BaudCombo.SelectedIndex,
                ParityIdx = E220ParityCombo.SelectedIndex,
                AirRateIdx = E220AirRateCombo.SelectedIndex,
                PacketSizeIdx = E220PacketSizeCombo.SelectedIndex,
                PowerIdx = E220PowerCombo.SelectedIndex,
                WorCycleIdx = E220WorCycleCombo.SelectedIndex,
                ChannelRssi = E220ChannelRssiBox.IsChecked == true,
                RssiByte = E220RssiByteBox.IsChecked == true,
                FixedMode = E220FixedModeBox.IsChecked == true,
                Lbt = E220LbtBox.IsChecked == true,
                WorTx = E220WorTxBox.IsChecked == true,
            };

    private void OnE220PresetClick(object sender, RoutedEventArgs e)
    {
        if (ReadE220Form() is { } edited)
        {
            Vm.E220Draft = BridgeAdminHelpers.ApplyDoorKingE220Preset(edited);
        }
    }

    private void OnE220SaveClick(object sender, RoutedEventArgs e) =>
        RunGuarded(async () =>
        {
            if (ReadE220Form() is not { } draft
                || !await ConfirmAsync(
                    "Write radio settings",
                    "Write these settings to the SH-L1A radio? Mismatched settings stop it talking to the far-end radio.",
                    "Write",
                    "BridgeAdminE220ConfirmDialog"))
            {
                return;
            }

            await Vm.SaveE220Async(draft, E220KeyBox.Text);
        }, "BridgeAdminDialog.OnE220SaveClick");

    private void BuildRadioFields()
    {
        foreach (var spec in BridgeAdminHelpers.RadioFieldSpecs)
        {
            var isFixed = spec.Min == spec.Max;
            var box = new NumberBox
            {
                Header = isFixed ? $"{spec.Label} ({spec.Min})" : $"{spec.Label} ({spec.Min}-{spec.Max})",
                Minimum = spec.Min,
                Maximum = spec.Max,
                SpinButtonPlacementMode = isFixed
                    ? NumberBoxSpinButtonPlacementMode.Hidden
                    : NumberBoxSpinButtonPlacementMode.Compact,
            };
            box.Description = DefaultRadioDescription(spec.Key);
            AutomationProperties.SetAutomationId(box, $"BridgeAdminRadio{spec.AtName}Box");
            _radioBoxes[spec.Key] = box;
            RadioFieldsPanel.Children.Add(box);
        }
    }

    private static string? DefaultRadioDescription(string key) =>
        string.Equals(key, "key", StringComparison.Ordinal)
            ? "Keep 0 — non-zero enables AES-128-CBC padding"
            : null;

    private void LoadRadioFields(BridgeRadioSettings? s)
    {
        foreach (var (key, box) in _radioBoxes)
        {
            // NumberBox clamps out-of-range values, which would turn a stale setting into an unintended write.
            box.Description = DefaultRadioDescription(key);
            if (GetRadioValue(s, key) is { } value)
            {
                if (value >= box.Minimum && value <= box.Maximum)
                {
                    box.Value = value;
                }
                else
                {
                    box.Value = double.NaN;
                    box.Description = $"Stored on bridge: {value} (outside {box.Minimum}–{box.Maximum}; untouched unless edited)";
                }
            }
            else
            {
                box.Value = double.NaN;
            }
        }
    }

    internal static int? GetRadioValue(BridgeRadioSettings? s, string key) => key switch
    {
        "sf" => s?.Sf,
        "bw" => s?.Bw,
        "cr" => s?.Cr,
        "pwr" => s?.Pwr,
        "netId" => s?.NetId,
        "txCh" => s?.TxCh,
        "rxCh" => s?.RxCh,
        "addr" => s?.Addr,
        "lbt" => s?.Lbt,
        "key" => s?.Key,
        _ => null,
    };

    private void OnRadioSaveClick(object sender, RoutedEventArgs e) =>
        RunGuarded(async () =>
        {
            int? Read(string key) => ToInt(_radioBoxes[key].Value);
            var draft = new BridgeRadioSettings
            {
                Sf = Read("sf"),
                Bw = Read("bw"),
                Cr = Read("cr"),
                Pwr = Read("pwr"),
                NetId = Read("netId"),
                TxCh = Read("txCh"),
                RxCh = Read("rxCh"),
                Addr = Read("addr"),
                Lbt = Read("lbt"),
                Key = Read("key"),
            };
            var farUnitAcknowledged = RadioFarUnitBox.IsChecked == true;
            if (!farUnitAcknowledged)
            {
                SetFeedback(BridgeFeedbackSeverity.Warning, "Confirm the far-end radio has the same change before writing.");
                return;
            }

            if (await ConfirmAsync(
                "Write radio settings",
                "Write these settings to the Waveshare radio now?",
                "Write",
                "BridgeAdminRadioConfirmDialog"))
            {
                await Vm.UpdateWaveshareRadioAsync(draft, farUnitAcknowledged);
            }
        }, "BridgeAdminDialog.OnRadioSaveClick");

    private void OnAtRunClick(object sender, RoutedEventArgs e) =>
        RunGuarded(async () =>
        {
            var commands = (AtCommandsBox.Text ?? string.Empty)
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (commands.Length == 0)
            {
                return;
            }

            await Vm.RunRadioAtAsync(commands, AtFarUnitBox.IsChecked == true);
        }, "BridgeAdminDialog.OnAtRunClick");

    private void OnRadioRecoverClick(object sender, RoutedEventArgs e) =>
        RunGuarded(async () =>
        {
            if (await ConfirmAsync(
                "Recover radio",
                "Reset the USB radio to its stored DoorKing profile? Use this when it stopped answering.",
                "Recover",
                "BridgeAdminRadioRecoverConfirmDialog"))
            {
                await Vm.RecoverRadioAsync();
            }
        }, "BridgeAdminDialog.OnRadioRecoverClick");

    // --- Firmware OTA --------------------------------------------------------------------------------------------

    private void OnOtaReleaseChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing && OtaReleaseCombo.SelectedItem is BridgeOtaRelease release)
        {
            Vm.SelectedReleaseId = release.Id;
        }
    }

    private void OnOtaImportClick(object sender, RoutedEventArgs e) =>
        RunGuarded(async () =>
        {
            if (await Vm.ImportGithubReleaseAsync() is { } result)
            {
                var importedId = (result.Imported.Count > 0 ? result.Imported[0].Id : null)
                    ?? (result.Skipped.Count > 0 ? result.Skipped[0].Id : null);
                await Vm.LoadOtaTabAsync(importedId);
            }
        }, "BridgeAdminDialog.OnOtaImportClick");

    private void OnOtaStartClick(object sender, RoutedEventArgs e) =>
        RunGuarded(async () =>
        {
            var release = Vm.OtaReleases.FirstOrDefault(r => r.Id == Vm.SelectedReleaseId);
            if (release is null)
            {
                SetFeedback(BridgeFeedbackSeverity.Warning, "Choose a firmware release first.");
                return;
            }

            if (await ConfirmAsync(
                "Start firmware update",
                $"Install firmware {release.Version} on {Vm.Bridge?.Name}? The bridge restarts when the update finishes.",
                "Update",
                "BridgeAdminOtaStartConfirmDialog"))
            {
                await Vm.StartOtaAsync(release.Id);
            }
        }, "BridgeAdminDialog.OnOtaStartClick");

    private void OnOtaAbortClick(object sender, RoutedEventArgs e) =>
        RunGuarded(async () =>
        {
            if (await ConfirmAsync(
                "Abort firmware update",
                "Abort the running firmware update? The bridge keeps its current firmware.",
                "Abort update",
                "BridgeAdminOtaAbortConfirmDialog"))
            {
                await Vm.AbortOtaAsync();
            }
        }, "BridgeAdminDialog.OnOtaAbortClick");

    private void OnOtaUploadCustomClick(object sender, RoutedEventArgs e) =>
        RunGuarded(async () =>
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

            var bytes = await BridgeFirmwareImage.ReadFileAsync(file.Path);

            var versionBox = new TextBox
            {
                Header = "Firmware version",
                PlaceholderText = "e.g. 1.20.2-custom",
                MaxLength = 32,
            };
            AutomationProperties.SetAutomationId(versionBox, "BridgeAdminCustomOtaVersionBox");
            AutomationProperties.SetName(versionBox, "Firmware version");

            var defaultVariant = Vm.Status?.BoardVariant ?? Vm.Bridge?.BoardVariant ?? "p4-eth";
            var variantCombo = new ComboBox
            {
                Header = "Board variant",
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            variantCombo.Items.Add("p4-eth");
            variantCombo.Items.Add("p4-wifi6");
            variantCombo.Items.Add("p4-nano");
            variantCombo.SelectedItem = defaultVariant is "p4-eth" or "p4-wifi6" or "p4-nano" ? defaultVariant : "p4-eth";
            AutomationProperties.SetAutomationId(variantCombo, "BridgeAdminCustomOtaVariantCombo");
            AutomationProperties.SetName(variantCombo, "Board variant");

            var notesBox = new TextBox
            {
                Header = "Notes (optional)",
                PlaceholderText = "Describe this gate-scoped build",
                MaxLength = 2000,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
            };
            AutomationProperties.SetAutomationId(notesBox, "BridgeAdminCustomOtaNotesBox");
            AutomationProperties.SetName(notesBox, "Firmware notes");

            var fileInfo = new TextBlock
            {
                Text = $"File: {Path.GetFileName(file.Path)} ({bytes.Length / 1024.0:N0} KB)",
                TextWrapping = TextWrapping.Wrap,
            };
            var validationText = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed,
            };
            if (Application.Current.Resources.TryGetValue("DangerAccentBrush", out var dangerObj)
                && dangerObj is Microsoft.UI.Xaml.Media.Brush dangerBrush)
            {
                validationText.Foreground = dangerBrush;
            }

            var form = new StackPanel { Spacing = 10, MinWidth = 380 };
            form.Children.Add(fileInfo);
            form.Children.Add(versionBox);
            form.Children.Add(variantCombo);
            form.Children.Add(notesBox);
            form.Children.Add(validationText);

            var result = await _dialogs.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Upload custom gate firmware",
                        Content = form,
                        PrimaryButtonText = "Upload",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "BridgeAdminCustomOtaDialog");
                    dialog.PrimaryButtonClick += (_, args) =>
                    {
                        if (string.IsNullOrWhiteSpace(versionBox.Text))
                        {
                            validationText.Text = "Firmware version is required.";
                            validationText.Visibility = Visibility.Visible;
                            args.Cancel = true;
                        }
                    };
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            var selectedVariant = variantCombo.SelectedItem as string ?? "p4-eth";
            var uploaded = await Vm.UploadCustomOtaReleaseAsync(versionBox.Text.Trim(), selectedVariant, bytes, notesBox.Text);
            if (uploaded is not null)
            {
                await Vm.LoadOtaTabAsync(uploaded.Id);
            }
        }, "BridgeAdminDialog.OnOtaUploadCustomClick");

    // --- Audit ---------------------------------------------------------------------------------------------------

    private void OnAuditRefreshClick(object sender, RoutedEventArgs e) =>
        RunGuarded(() => Vm.LoadAuditAsync(loadMore: false), "BridgeAdminDialog.OnAuditRefreshClick");

    private void OnAuditMoreClick(object sender, RoutedEventArgs e) =>
        RunGuarded(() => Vm.LoadAuditAsync(loadMore: true), "BridgeAdminDialog.OnAuditMoreClick");

    // --- Helpers -------------------------------------------------------------------------------------------------

    private async void RunGuarded(Func<Task> action, string context) =>
        await UiErrorGuard.RunAsync(action, message => SetFeedback(BridgeFeedbackSeverity.Error, message), context);

    private void SetFeedback(BridgeFeedbackSeverity severity, string message)
    {
        Vm.OfferStatusRefresh = false;
        Vm.FeedbackSeverity = severity;
        Vm.FeedbackMessage = message;
    }

    // Overlay actions report their own result and never close this panel on a skipped or failed request.
    private async Task RunRegistrationAsync(Func<Task<BridgeActionOutcome>> operation, bool closeOnSuccess)
    {
        if (_registrationRunning)
        {
            SetFeedback(BridgeFeedbackSeverity.Warning, "Wait for the current bridge action to finish.");
            return;
        }

        _registrationRunning = true;
        try
        {
            var result = await operation();
            if (!IsLoaded)
            {
                return;
            }

            if (result.Succeeded && closeOnSuccess)
            {
                _overlay.Close();
                return;
            }

            SetFeedback(result.Succeeded ? BridgeFeedbackSeverity.Success : BridgeFeedbackSeverity.Error, result.Message);
        }
        finally
        {
            _registrationRunning = false;
        }
    }

    private Task<bool> ConfirmAsync(string title, string message, string primary, string automationId) =>
        _dialogs.ShowConfirmAsync(() => XamlRoot, title, message, primary, "Cancel", automationId);

    private static int? ToInt(double value) => double.IsNaN(value) ? null : (int)Math.Round(value);

    // --- x:Bind formatters ---------------------------------------------------------------------------------------

    public static bool HasText(string? value) => !string.IsNullOrEmpty(value);

    public static InfoBarSeverity ToSeverity(BridgeFeedbackSeverity severity) => severity switch
    {
        BridgeFeedbackSeverity.Success => InfoBarSeverity.Success,
        BridgeFeedbackSeverity.Warning => InfoBarSeverity.Warning,
        BridgeFeedbackSeverity.Error => InfoBarSeverity.Error,
        _ => InfoBarSeverity.Informational,
    };

    public static Visibility CanRevokeVisibility(BridgeDeviceInfo? bridge) =>
        XamlHelpers.BoolToVisibility(bridge is not null && string.IsNullOrEmpty(bridge.RevokedAt));

    public static Visibility HasValueVisibility(long? value) => XamlHelpers.BoolToVisibility(value is not null);

    public static string FormatSubtitle(BridgeDeviceInfo? bridge, BridgeAdminStatus? status)
    {
        if (bridge is null)
        {
            return string.Empty;
        }

        var parts = new List<string> { bridge.Name, bridge.DisplayId, bridge.Online ? "Online" : "Offline" };
        var firmware = status?.Firmware ?? bridge.Firmware;
        if (!string.IsNullOrEmpty(firmware))
        {
            parts.Add($"Firmware {firmware}");
        }

        return string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));
    }

    public static string FormatStatus(BridgeAdminStatus? s)
    {
        if (s is null)
        {
            return "Status not loaded yet.";
        }

        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Firmware:      {s.Firmware} (ESP-IDF {s.Idf})");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Board:         {s.BoardVariant}, chip rev {s.ChipRev}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Key source:    {s.KeySource}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Security:      flash encryption {OnOff(s.FlashEncryptionEnabled)}, NVS encryption {OnOff(s.NvsEncrypted)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Features:      {(s.Features.Count == 0 ? "none" : string.Join(", ", s.Features))}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Uptime:        {TimeSpan.FromSeconds(s.UptimeS):d\\.hh\\:mm\\:ss}, last reset: {s.ResetReason}");
        if (s.Crash is { } crash)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Last crash:    task {crash.Task} at {crash.Pc}");
        }

        sb.AppendLine(CultureInfo.InvariantCulture, $"Heap:          {s.Heap.InternalFree:N0} B free (min {s.Heap.InternalMinFree:N0} B), PSRAM {s.Heap.PsramFree:N0} B");
        var n = s.Network;
        sb.AppendLine(CultureInfo.InvariantCulture, $"Network:       {n.Link}, Ethernet link {(n.EthLinkUp ? "up" : "down")}, {n.Ipv4Mode} {n.Ipv4}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"               gateway {n.Gateway}, DNS {n.Dns}");
        if (!string.IsNullOrEmpty(n.WifiSsid))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Wi-Fi:         {n.WifiSsid}{(n.WifiRssi is { } rssi ? $" ({rssi} dBm)" : string.Empty)}");
        }

        sb.AppendLine(CultureInfo.InvariantCulture, $"Server:        {s.Server.State} — {s.Server.Host}");
        var serial = s.Serial;
        var usb = serial is { UsbVid: { } vid, UsbPid: { } pid } ? $"USB {vid}:{pid}" : "no USB radio";
        sb.AppendLine(CultureInfo.InvariantCulture, $"Serial:        {(serial.Ready ? "ready" : "not ready")} at {serial.Baud} baud, {usb}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"               rx {serial.RxBytes:N0} B, tx {serial.TxBytes:N0} B, dropped {serial.Dropped:N0}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Radio:         {s.Radio.State}, profile {(s.Radio.ProfileVerified ? "verified" : "not verified")}{(s.Radio.LastResult is { } r ? $", last: {r}" : string.Empty)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Config:        {(s.Config.Configured ? "configured" : "not configured")}, {(s.Config.Linked ? "linked" : "unlinked")}, last change {XamlHelpers.FormatLocalDateTime(s.Config.LastChange)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Clock:         {(s.Clock.FloorSet ? "set" : "not set")}{(s.Clock.LastServerTimeAt is { } t ? $", last server time {XamlHelpers.FormatLocalDateTime(t)}" : string.Empty)}");
        if (s.BleActive is { } ble)
        {
            sb.Append(CultureInfo.InvariantCulture, $"Bluetooth:     {(ble ? "advertising" : "off")}");
        }

        return sb.ToString().TrimEnd();
    }

    public static bool LogsLost(BridgeLogsPage? logs) => logs?.Lost == true;

    public static string FormatLogs(BridgeLogsPage? logs) =>
        logs is null || logs.Lines.Count == 0 ? string.Empty : string.Join(Environment.NewLine, logs.Lines);

    public static bool HasTrial(BridgeConfigTrialStatus? trial) => FormatTrial(trial).Length > 0;

    public static string FormatTrial(BridgeConfigTrialStatus? trial) => trial?.Status switch
    {
        null or "" or "idle" or "none" => string.Empty,
        "pending" or "running" => trial.RemainingS is { } left
            ? $"Testing new network settings: the bridge reverts automatically in {left} s unless it reconnects."
            : "Testing new network settings…",
        "committed" or "succeeded" => "New network settings confirmed.",
        "reverted" or "failed" => $"The bridge reverted to its previous settings{(string.IsNullOrEmpty(trial.Error) ? "." : $": {trial.Error}")}",
        "timed_out" => "The bridge did not confirm its new settings before the trial timed out.",
        var other => $"Settings trial: {other}{(string.IsNullOrEmpty(trial.Error) ? string.Empty : $" ({trial.Error})")}",
    };

    public static string FormatWifi(BridgeAdminConfig? config) =>
        config is null
            ? string.Empty
            : string.IsNullOrEmpty(config.WifiSsid)
                ? "Wi-Fi: not configured. Use Bluetooth provisioning to set Wi-Fi credentials."
                : $"Wi-Fi: {config.WifiSsid}{(config.WifiPassSet == true ? " (password saved)" : string.Empty)}. Change it with Bluetooth provisioning.";

    public static string FormatRtc(BridgeRtcInfo? rtc) =>
        rtc is null
            ? "Clock not loaded yet."
            : $"{XamlHelpers.FormatLocalDateTime(rtc.Iso)} (Unix {rtc.Epoch}), {(rtc.SntpSynced ? "SNTP synced" : "not SNTP synced")}, TZ {rtc.Timezone}";

    public static string FormatCoredump(BridgeCoredumpSummary? dump) =>
        dump is null
            ? "Not loaded yet."
            : !dump.Present
                ? "No crash dump stored."
                : $"Crash dump stored ({dump.TotalBytes:N0} bytes){(dump.Summary is { } c ? $": task {c.Task} at {c.Pc}" : string.Empty)}.";

    public static bool CoredumpPresent(BridgeCoredumpSummary? dump, bool busy) => dump?.Present == true && !busy;

    public static string FormatCredentials(BridgeLocalAuthGrant? grant, BridgeLocalUserReveal? user)
    {
        var lines = new List<string>();
        if (grant is not null)
        {
            lines.Add($"One-time grant (expires {XamlHelpers.FormatLocalDateTime(grant.ExpiresAt)}):");
            lines.Add($"  user {grant.Username}  password {grant.Password}");
        }

        if (user is not null)
        {
            lines.Add($"Break-glass user (generation {user.Generation}):");
            lines.Add($"  user {user.Username}  password {user.Password}");
        }

        return string.Join(Environment.NewLine, lines);
    }

    public static Visibility CredentialsVisibility(BridgeLocalAuthGrant? grant, BridgeLocalUserReveal? user) =>
        XamlHelpers.BoolToVisibility(grant is not null || user is not null);

    public static string FormatE220Info(BridgeE220Config? c) =>
        c is null
            ? "Radio settings not loaded yet."
            : $"{c.DevType} firmware {c.FwCode} v{c.VerMajor}.{c.VerMinor}, band {BridgeAdminHelpers.GetE220BandInfo(c.BandCode, c.FreqKhz).Label}, "
              + $"{c.FreqKhz / 1000.0:0.###} MHz, max {c.CapDbm} dBm, key {(c.KeySet ? "set" : "not set")}";

    public static string FormatRadioInfo(BridgeRadioInfo? info)
    {
        if (info is null)
        {
            return "Radio settings not loaded yet.";
        }

        if (info.Live is not null)
        {
            return $"Live values read from the {info.Radio ?? "radio"}.";
        }

        return info.Cached is not null
            ? $"Showing values cached {XamlHelpers.FormatLocalDateTime(info.CachedAt)} ({info.CachedSource}); this radio cannot be read back."
            : "This radio cannot be read back; fill in every value you want to write.";
    }

    public static string FormatAtResults(IReadOnlyList<BridgeAtCommandResult>? results) =>
        results is null || results.Count == 0
            ? string.Empty
            : string.Join(Environment.NewLine, results.Select(r => $"{(r.Ok ? "OK " : "ERR")} {r.Command} -> {r.Reply}"));

    public static string FormatGithub(GithubBridgeOtaLatest? latest, BridgeDeviceInfo? bridge, BridgeAdminStatus? status)
    {
        if (latest is null)
        {
            return "Latest GitHub release not loaded yet.";
        }

        var variant = status?.BoardVariant ?? bridge?.BoardVariant;
        var match = latest.Variants.FirstOrDefault(v => v.BoardVariant == variant);
        if (match is null)
        {
            return $"GitHub {latest.Tag} has no build for {variant ?? "this board"}.";
        }

        var running = status?.Firmware ?? bridge?.Firmware;
        var state = match.AlreadyImported ? "already imported" : "not imported yet";
        var current = running == match.Version ? " This bridge already runs it." : string.Empty;
        return $"GitHub latest for {variant}: {match.Version} ({state}).{current}";
    }

    public static string FormatRelease(string version, string createdAt, long sizeBytes) =>
        $"{version} · {XamlHelpers.FormatLocalDateTime(createdAt)} · {sizeBytes / 1024.0:N0} KB";

    public static string FormatReleaseScope(string? gatePhone) =>
        string.IsNullOrEmpty(gatePhone) ? "Global" : "This gate";

    public static double OtaPercent(BridgeOtaStatus? status) => status?.Percent ?? 0;

    public static string FormatOta(BridgeOtaStatus? status, string? waitingForVersion, bool reconnecting)
    {
        if (reconnecting)
        {
            return $"Update finished. Waiting for the bridge to reconnect{(waitingForVersion is null ? string.Empty : $" on {waitingForVersion}")}…";
        }

        if (status is null || status.State == "idle")
        {
            return "No firmware update running.";
        }

        var text = $"Update {status.State}{(status.Version is null ? string.Empty : $" to {status.Version}")}: {status.Percent:0}% ({status.Bytes:N0} of {status.Total:N0} bytes)";
        if (!string.IsNullOrEmpty(status.Error))
        {
            text += $". Error: {status.Error}";
        }

        return status.Restarting ? text + ". Restarting…" : text;
    }

    public static string FormatAuditHeadline(string action, string? actor, string createdAt) =>
        $"{action} · {actor ?? "system"} · {XamlHelpers.FormatLocalDateTime(createdAt)}";

    public static string FormatAuditDetail(JsonElement? detail) =>
        detail is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null } d ? d.GetRawText() : string.Empty;

    private static string OnOff(bool value) => value ? "on" : "off";
}
