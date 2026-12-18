using System.Collections.ObjectModel;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using Doorking.Core.Bridge;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public enum BridgeAdminTab
{
    Status,
    Logs,
    Network,
    Device,
    Radio,
    Ota,
    Audit,
}

public enum BridgeFeedbackSeverity
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>
/// ViewModel for the 7-tab Bridge Admin dialog, decoupled from <see cref="SystemSettingsViewModel.BridgeBusy"/>.
/// Serializes only bridge-WebSocket operations per <c>bridgeId</c> via <see cref="BridgeAdminLockRegistry"/> while
/// allowing server-only reads/polling (<c>ota/status</c>, <c>config/trial</c>, <c>audit</c>, <c>radio</c> GET,
/// releases, GitHub latest/import, and <c>bridges</c> reconnect polls) to proceed without starvation.
/// </summary>
public sealed partial class BridgeAdminViewModel : ObservableObject, IDisposable
{
    private static readonly HashSet<string> TerminalOtaStates = new(StringComparer.OrdinalIgnoreCase)
    {
        "idle", "none", "completed", "succeeded", "failed", "aborted", "cancelled", "error",
    };

    private readonly DoorkingApiClient _api;
    private readonly BridgeAdminLockRegistry _lockRegistry;
    private readonly object _syncLock = new();
    private CancellationTokenSource? _trialCts;
    private CancellationTokenSource? _otaCts;
    private CancellationTokenSource? _reconnectCts;
    private bool _disposed;

    public BridgeAdminViewModel(DoorkingApiClient api, BridgeAdminLockRegistry lockRegistry)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _lockRegistry = lockRegistry ?? throw new ArgumentNullException(nameof(lockRegistry));
    }

    /// <summary>Configurable polling interval for <c>GET .../config/trial</c> (default 3 s).</summary>
    public TimeSpan TrialPollInterval { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>Maximum trial polls before giving up (default 120, i.e. 360 s).</summary>
    public int MaxTrialPolls { get; set; } = 120;

    /// <summary>Configurable polling interval for OTA status and post-OTA reconnect checks (default 2 s).</summary>
    public TimeSpan OtaPollInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Maximum OTA status polls (default 180, i.e. 360 s).</summary>
    public int MaxOtaStatusPolls { get; set; } = 180;

    /// <summary>Maximum post-OTA reconnect polls (default 20, i.e. 40 s).</summary>
    public int MaxReconnectPolls { get; set; } = 20;

    /// <summary>In-place status sync callback <c>(bridgeId, serialReady, firmware)</c>.</summary>
    public Action<string, bool?, string?>? StatusSynced { get; set; }

    /// <summary>Invoked when a state-changing operation (config commit/revert, OTA complete, revoke/forget) finishes.</summary>
    public Action? Changed { get; set; }

    public ObservableCollection<BridgeAuditEvent> AuditEvents { get; } = [];

    public ObservableCollection<BridgeOtaRelease> OtaReleases { get; } = [];

    [ObservableProperty]
    public partial string GatePhone { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveFeatures))]
    [NotifyPropertyChangedFor(nameof(ShowWifi))]
    [NotifyPropertyChangedFor(nameof(ShowBleToggle))]
    [NotifyPropertyChangedFor(nameof(CanIdentify))]
    public partial BridgeDeviceInfo? Bridge { get; set; }

    [ObservableProperty]
    public partial bool JobRunning { get; set; }

    [ObservableProperty]
    public partial BridgeAdminTab SelectedTab { get; set; } = BridgeAdminTab.Status;

    [ObservableProperty]
    public partial string? FeedbackMessage { get; set; }

    [ObservableProperty]
    public partial BridgeFeedbackSeverity FeedbackSeverity { get; set; } = BridgeFeedbackSeverity.Info;

    [ObservableProperty]
    public partial bool OfferStatusRefresh { get; set; }

    // --- Tab 1: Status ---

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveFeatures))]
    [NotifyPropertyChangedFor(nameof(ShowWifi))]
    [NotifyPropertyChangedFor(nameof(ShowBleToggle))]
    [NotifyPropertyChangedFor(nameof(DetectedUsbRadio))]
    [NotifyPropertyChangedFor(nameof(IsShL1aRadio))]
    [NotifyPropertyChangedFor(nameof(IsWaveshareRadio))]
    [NotifyPropertyChangedFor(nameof(IsRadioTabEnabled))]
    public partial BridgeAdminStatus? Status { get; set; }

    [ObservableProperty]
    public partial bool StatusLoading { get; set; }

    public IReadOnlyList<string> EffectiveFeatures =>
        Status?.Features is { Count: > 0 } features
            ? features
            : Bridge?.Features ?? [];

    public bool ShowWifi =>
        EffectiveFeatures.Contains("wifi")
        && !string.Equals(Status?.BoardVariant ?? Bridge?.BoardVariant, BridgeWire.BoardP4Eth, StringComparison.Ordinal);

    public bool ShowBleToggle =>
        EffectiveFeatures.Contains("ble") && EffectiveFeatures.Contains("device_admin");

    public bool CanIdentify =>
        EffectiveFeatures.Contains("identify_led");

    public UsbRadioKind? DetectedUsbRadio =>
        BridgeAdminHelpers.DetectUsbRadioKind(Status?.Serial);

    public bool IsShL1aRadio =>
        DetectedUsbRadio == UsbRadioKind.ShL1a && EffectiveFeatures.Contains("e220_config");

    public bool IsWaveshareRadio =>
        DetectedUsbRadio == UsbRadioKind.Waveshare;

    public bool IsRadioTabEnabled =>
        Status is null || DetectedUsbRadio is not null;

    // --- Tab 2: Logs ---

    [ObservableProperty]
    public partial BridgeLogsPage? Logs { get; set; }

    [ObservableProperty]
    public partial long LogsSince { get; set; }

    [ObservableProperty]
    public partial int LogsMax { get; set; } = 2048;

    [ObservableProperty]
    public partial bool LogsLoading { get; set; }

    // --- Tab 3: Network & Server ---

    [ObservableProperty]
    public partial BridgeAdminConfig? Config { get; set; }

    [ObservableProperty]
    public partial BridgeAdminConfig? ConfigDraft { get; set; }

    [ObservableProperty]
    public partial bool ConfigLoading { get; set; }

    [ObservableProperty]
    public partial bool ConfigSaving { get; set; }

    [ObservableProperty]
    public partial BridgeConfigTrialStatus? Trial { get; set; }

    [ObservableProperty]
    public partial bool BleBusy { get; set; }

    // --- Tab 4: Device Settings ---

    [ObservableProperty]
    public partial BridgeRtcInfo? Rtc { get; set; }

    [ObservableProperty]
    public partial bool RtcLoading { get; set; }

    [ObservableProperty]
    public partial bool RtcBusy { get; set; }

    [ObservableProperty]
    public partial string LogLevelTag { get; set; } = "*";

    [ObservableProperty]
    public partial string LogLevelValue { get; set; } = "info";

    [ObservableProperty]
    public partial bool LogLevelBusy { get; set; }

    [ObservableProperty]
    public partial BridgeCoredumpSummary? Coredump { get; set; }

    [ObservableProperty]
    public partial bool CoredumpLoading { get; set; }

    [ObservableProperty]
    public partial bool CoredumpBusy { get; set; }

    [ObservableProperty]
    public partial bool RestartBusy { get; set; }

    [ObservableProperty]
    public partial BridgeLocalAuthGrant? LocalGrant { get; set; }

    [ObservableProperty]
    public partial BridgeLocalUserReveal? BreakGlassUser { get; set; }

    [ObservableProperty]
    public partial bool LocalAuthBusy { get; set; }

    // --- Tab 5: Radio & AT ---

    [ObservableProperty]
    public partial BridgeE220Config? E220Config { get; set; }

    [ObservableProperty]
    public partial BridgeE220WriteRequest? E220Draft { get; set; }

    [ObservableProperty]
    public partial string E220KeyText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool E220Loading { get; set; }

    [ObservableProperty]
    public partial bool E220Saving { get; set; }

    [ObservableProperty]
    public partial string? E220Error { get; set; }

    [ObservableProperty]
    public partial BridgeRadioInfo? RadioInfo { get; set; }

    [ObservableProperty]
    public partial BridgeRadioSettings RadioDraft { get; set; } = new();

    [ObservableProperty]
    public partial bool RadioLoading { get; set; }

    [ObservableProperty]
    public partial bool RadioBusy { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<BridgeAtCommandResult>? AtResults { get; set; }

    // --- Tab 6: Firmware OTA ---

    [ObservableProperty]
    public partial bool OtaReleasesLoading { get; set; }

    [ObservableProperty]
    public partial string? SelectedReleaseId { get; set; }

    [ObservableProperty]
    public partial GithubBridgeOtaLatest? GithubLatest { get; set; }

    [ObservableProperty]
    public partial bool GithubLoading { get; set; }

    [ObservableProperty]
    public partial bool GithubImporting { get; set; }

    [ObservableProperty]
    public partial BridgeOtaStatus? OtaStatus { get; set; }

    [ObservableProperty]
    public partial bool OtaBusy { get; set; }

    [ObservableProperty]
    public partial string? WaitingForOtaVersion { get; set; }

    [ObservableProperty]
    public partial bool IsReconnectingAfterOta { get; set; }

    // --- Tab 7: Audit ---

    [ObservableProperty]
    public partial long? AuditNextBefore { get; set; }

    [ObservableProperty]
    public partial bool AuditLoading { get; set; }

    /// <summary>Initializes the ViewModel for a specific bridge and cancels any prior polling loops.</summary>
    public void Initialize(
        string gatePhone,
        BridgeDeviceInfo bridge,
        bool jobRunning = false,
        BridgeAdminTab initialTab = BridgeAdminTab.Status)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        CancelPolling();

        GatePhone = gatePhone ?? string.Empty;
        Bridge = bridge;
        JobRunning = jobRunning;
        SelectedTab = initialTab;
        FeedbackMessage = null;
        OfferStatusRefresh = false;

        Status = null;
        Logs = null;
        LogsSince = 0;
        Config = null;
        ConfigDraft = null;
        Trial = null;
        Rtc = null;
        LogLevelTag = "*";
        LogLevelValue = "info";
        Coredump = null;
        LocalGrant = null;
        BreakGlassUser = null;
        E220Config = null;
        E220Draft = null;
        E220KeyText = string.Empty;
        E220Error = null;
        RadioInfo = null;
        RadioDraft = new BridgeRadioSettings();
        AtResults = null;
        SelectedReleaseId = null;
        OtaStatus = null;
        WaitingForOtaVersion = null;
        IsReconnectingAfterOta = false;
        AuditNextBefore = null;
        ViewModelSyncHelper.SafeReplace(_syncLock, OtaReleases, []);
        ViewModelSyncHelper.SafeReplace(_syncLock, AuditEvents, []);
    }

    public void CancelPolling()
    {
        CancelAndDispose(ref _trialCts);
        CancelAndDispose(ref _otaCts);
        CancelAndDispose(ref _reconnectCts);
        IsReconnectingAfterOta = false;
    }

    public Task SelectTabAsync(BridgeAdminTab tab, CancellationToken ct = default)
    {
        if (tab == BridgeAdminTab.Radio && Status is not null && DetectedUsbRadio is null)
        {
            SelectedTab = BridgeAdminTab.Status;
            SetFeedback(BridgeFeedbackSeverity.Warning, "No detected USB DTU Transceiver.");
            return Task.CompletedTask;
        }

        SelectedTab = tab;
        return tab switch
        {
            BridgeAdminTab.Status => LoadStatusAsync(ct),
            BridgeAdminTab.Logs => LoadLogsAsync(null, ct),
            BridgeAdminTab.Network => LoadNetworkTabAsync(ct),
            BridgeAdminTab.Device => LoadDeviceTabAsync(ct),
            BridgeAdminTab.Radio => LoadRadioTabAsync(ct),
            BridgeAdminTab.Ota => LoadOtaTabAsync(ct),
            BridgeAdminTab.Audit => LoadAuditAsync(loadMore: false, ct),
            _ => Task.CompletedTask,
        };
    }

    // --- Tab 1: Status (WS-locked) ---

    public async Task<BridgeAdminStatus?> LoadStatusAsync(CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        StatusLoading = true;
        try
        {
            var status = await _lockRegistry.WithLockAsync(
                bridge.Id,
                token => _api.GetBridgeStatusAsync(GatePhone, bridge.Id, token),
                ct);

            Status = status;
            Bridge = bridge with
            {
                BoardVariant = string.IsNullOrEmpty(status.BoardVariant) ? bridge.BoardVariant : status.BoardVariant,
                ChipRev = string.IsNullOrEmpty(status.ChipRev) ? bridge.ChipRev : status.ChipRev,
                KeySource = string.IsNullOrEmpty(status.KeySource) ? bridge.KeySource : status.KeySource,
                Features = status.Features.Count > 0 ? status.Features : bridge.Features,
                Firmware = string.IsNullOrEmpty(status.Firmware) ? bridge.Firmware : status.Firmware,
                SerialReady = status.Serial.Ready,
                Radio = string.IsNullOrEmpty(status.Radio.State) ? bridge.Radio : status.Radio.State,
            };

            StatusSynced?.Invoke(bridge.Id, status.Serial.Ready, status.Firmware);

            if (SelectedTab == BridgeAdminTab.Radio && DetectedUsbRadio is null)
            {
                SelectedTab = BridgeAdminTab.Status;
                SetFeedback(BridgeFeedbackSeverity.Warning, "No detected USB DTU Transceiver.");
            }

            return status;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"Could not load bridge status: {FormatBridgeError(ex)}");
            return null;
        }
        finally
        {
            StatusLoading = false;
        }
    }

    // --- Tab 2: Logs (WS-locked) ---

    public async Task<BridgeLogsPage?> LoadLogsAsync(long? sinceOverride = null, CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        LogsLoading = true;
        try
        {
            var since = Math.Max(0L, sinceOverride ?? LogsSince);
            var max = Math.Clamp(LogsMax, 1, 2048);
            var page = await _lockRegistry.WithLockAsync(
                bridge.Id,
                token => _api.GetBridgeLogsAsync(GatePhone, bridge.Id, since, max, token),
                ct);

            Logs = page;
            LogsSince = since;
            return page;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"Could not load bridge logs: {FormatBridgeError(ex)}", offerStatusRefresh: true);
            return null;
        }
        finally
        {
            LogsLoading = false;
        }
    }

    // --- Tab 3: Network & Server (WS-locked config -> status sequentially; server-only trial polling) ---

    public async Task LoadNetworkTabAsync(CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        ConfigLoading = true;
        try
        {
            await _lockRegistry.WithLockAsync(bridge.Id, async token =>
            {
                var cfg = await _api.GetBridgeConfigAsync(GatePhone, bridge.Id, token);
                Config = cfg;
                ConfigDraft = cfg with { };

                if (Status is null || ShowBleToggle)
                {
                    var st = await _api.GetBridgeStatusAsync(GatePhone, bridge.Id, token);
                    Status = st;
                    StatusSynced?.Invoke(bridge.Id, st.Serial.Ready, st.Firmware);
                }
            }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"Could not load bridge config: {FormatBridgeError(ex)}", offerStatusRefresh: true);
        }
        finally
        {
            ConfigLoading = false;
        }
    }

    public async Task<bool> SaveConfigAsync(BridgeAdminConfig draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (Bridge is not { } bridge || Config is null || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        var errors = BridgeAdminHelpers.ValidateConfigDraft(draft);
        if (errors.Count > 0)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, errors.Values.First());
            return false;
        }

        var diff = BridgeAdminHelpers.BuildConfigDiff(Config, draft);
        if (BridgeAdminHelpers.IsConfigDiffEmpty(diff))
        {
            SetFeedback(BridgeFeedbackSeverity.Info, "No changes to save.");
            return false;
        }

        ConfigSaving = true;
        try
        {
            var reply = await _lockRegistry.WithLockAsync(
                bridge.Id,
                token => _api.UpdateBridgeConfigAsync(GatePhone, bridge.Id, diff, token),
                ct);

            if (!string.IsNullOrEmpty(reply.TrialId) || (reply.Restarting && reply.TrialSeconds > 0))
            {
                SetFeedback(BridgeFeedbackSeverity.Info, "Settings saved. The bridge is restarting to verify the new settings (up to 5 minutes).");
                StartTrialPolling();
            }
            else if (reply.Restarting)
            {
                SetFeedback(BridgeFeedbackSeverity.Success, "Settings saved. The bridge is restarting.");
                Changed?.Invoke();
            }
            else
            {
                SetFeedback(BridgeFeedbackSeverity.Success, "Settings applied immediately without restarting.");
                Config = draft with { };
                ConfigDraft = draft with { };
                Changed?.Invoke();
            }

            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"Could not save config: {FormatBridgeError(ex)}", offerStatusRefresh: true);
            return false;
        }
        finally
        {
            ConfigSaving = false;
        }
    }

    public Task<BridgeConfigTrialStatus?> PollConfigTrialAsync(CancellationToken ct = default)
    {
        CancelAndDispose(ref _trialCts);
        var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _trialCts = linked;
        return RunTrialPollingLoopAsync(linked.Token);
    }

    private void StartTrialPolling()
    {
        CancelAndDispose(ref _trialCts);
        var cts = new CancellationTokenSource();
        _trialCts = cts;
        _ = RunTrialPollingLoopAsync(cts.Token);
    }

    private async Task<BridgeConfigTrialStatus?> RunTrialPollingLoopAsync(CancellationToken ct)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        BridgeConfigTrialStatus? last = null;
        for (var poll = 0; poll < MaxTrialPolls; poll++)
        {
            if (ct.IsCancellationRequested)
            {
                return last;
            }

            try
            {
                var next = await _api.GetBridgeConfigTrialAsync(GatePhone, bridge.Id, ct);
                last = next;
                Trial = next;
                if (!string.Equals(next.Status, "pending", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.Equals(next.Status, "committed", StringComparison.OrdinalIgnoreCase))
                    {
                        SetFeedback(BridgeFeedbackSeverity.Success, "New network/server settings committed after bridge reconnect.");
                        Changed?.Invoke();
                    }
                    else if (string.Equals(next.Status, "reverted", StringComparison.OrdinalIgnoreCase)
                             || string.Equals(next.Status, "timed_out", StringComparison.OrdinalIgnoreCase))
                    {
                        SetFeedback(BridgeFeedbackSeverity.Warning, "Bridge did not confirm within 5 minutes and reverted to the previous settings.");
                        Changed?.Invoke();
                    }

                    return next;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return last;
            }
            catch
            {
                // Bridge may be restarting; keep polling up to MaxTrialPolls.
            }

            try
            {
                await Task.Delay(TrialPollInterval, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return last;
            }
        }

        SetFeedback(BridgeFeedbackSeverity.Warning, "Timed out waiting for bridge trial confirmation.");
        return last;
    }

    public async Task<bool> SetBleEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        BleBusy = true;
        try
        {
            var reply = await _lockRegistry.WithLockAsync(
                bridge.Id,
                token => _api.SetBridgeBleAsync(GatePhone, bridge.Id, enabled, token),
                ct);

            var active = reply.Ble?.Enabled ?? reply.BleActive ?? enabled;
            if (Status is not null)
            {
                Status = Status with { BleActive = active };
            }

            SetFeedback(BridgeFeedbackSeverity.Success, active ? "Bluetooth enabled on bridge." : "Bluetooth disabled on bridge.");
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"Could not update BLE state: {FormatBridgeError(ex)}", offerStatusRefresh: true);
            return false;
        }
        finally
        {
            BleBusy = false;
        }
    }

    // --- Tab 4: Device Settings (WS-locked config -> rtc -> coredump strictly sequentially) ---

    public async Task LoadDeviceTabAsync(CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        ConfigLoading = true;
        RtcLoading = true;
        CoredumpLoading = true;
        try
        {
            await _lockRegistry.WithLockAsync(bridge.Id, async token =>
            {
                var cfg = await _api.GetBridgeConfigAsync(GatePhone, bridge.Id, token);
                Config = cfg;
                ConfigDraft = cfg with { };

                var rtcInfo = await _api.GetBridgeRtcAsync(GatePhone, bridge.Id, token);
                Rtc = rtcInfo;

                var dumpSummary = await _api.GetBridgeCoredumpSummaryAsync(GatePhone, bridge.Id, token);
                Coredump = dumpSummary;
            }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"Could not load device settings: {FormatBridgeError(ex)}", offerStatusRefresh: true);
        }
        finally
        {
            ConfigLoading = false;
            RtcLoading = false;
            CoredumpLoading = false;
        }
    }

    public Task<bool> SyncRtcFromDeviceClockAsync(CancellationToken ct = default) =>
        SetRtcEpochAsync(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ct);

    public async Task<bool> SetRtcEpochAsync(long epoch, CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        var error = BridgeAdminHelpers.ValidateRtcEpoch(epoch);
        if (error is not null)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, error);
            return false;
        }

        RtcBusy = true;
        try
        {
            Rtc = await _lockRegistry.WithLockAsync(
                bridge.Id,
                token => _api.SetBridgeRtcAsync(GatePhone, bridge.Id, epoch, token),
                ct);
            SetFeedback(BridgeFeedbackSeverity.Success, $"Bridge RTC set to {Rtc.Iso}.");
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"Could not set RTC clock: {FormatBridgeError(ex)}", offerStatusRefresh: true);
            return false;
        }
        finally
        {
            RtcBusy = false;
        }
    }

    public async Task<bool> SetLogLevelAsync(string tag, string level, CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        var tagError = BridgeAdminHelpers.ValidateLogLevelTag(tag);
        if (tagError is not null)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, tagError);
            return false;
        }

        var normalizedTag = tag.Trim();
        if (!BridgeAdminHelpers.BridgeLogLevels.Contains(level))
        {
            SetFeedback(BridgeFeedbackSeverity.Error, "Select a valid log level.");
            return false;
        }

        LogLevelBusy = true;
        try
        {
            var info = await _lockRegistry.WithLockAsync(
                bridge.Id,
                token => _api.SetBridgeLogLevelAsync(GatePhone, bridge.Id, normalizedTag, level, token),
                ct);
            LogLevelTag = info.Tag;
            LogLevelValue = info.Level;
            SetFeedback(BridgeFeedbackSeverity.Success, $"Set log level for \"{info.Tag}\" to {info.Level}.");
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"Could not set log level: {FormatBridgeError(ex)}", offerStatusRefresh: true);
            return false;
        }
        finally
        {
            LogLevelBusy = false;
        }
    }

    public async Task<BridgeBinaryDownload?> DownloadCoredumpAsync(CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        CoredumpBusy = true;
        try
        {
            return await _lockRegistry.WithLockAsync(
                bridge.Id,
                token => _api.DownloadBridgeCoredumpAsync(GatePhone, bridge.Id, token),
                ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"Could not download coredump: {FormatBridgeError(ex)}", offerStatusRefresh: true);
            return null;
        }
        finally
        {
            CoredumpBusy = false;
        }
    }

    public async Task<bool> EraseCoredumpAsync(CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        CoredumpBusy = true;
        try
        {
            var reply = await _lockRegistry.WithLockAsync(
                bridge.Id,
                token => _api.EraseBridgeCoredumpAsync(GatePhone, bridge.Id, token),
                ct);
            if (reply.Erased)
            {
                Coredump = new BridgeCoredumpSummary { Present = false, TotalBytes = 0, Summary = null };
                SetFeedback(BridgeFeedbackSeverity.Success, "Coredump erased.");
            }

            return reply.Erased;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"Could not erase coredump: {FormatBridgeError(ex)}", offerStatusRefresh: true);
            return false;
        }
        finally
        {
            CoredumpBusy = false;
        }
    }

    public async Task<bool> RestartBridgeAsync(CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        RestartBusy = true;
        try
        {
            var reply = await _lockRegistry.WithLockAsync(
                bridge.Id,
                token => _api.RestartBridgeAsync(GatePhone, bridge.Id, token),
                ct);
            SetFeedback(
                reply.Restarting ? BridgeFeedbackSeverity.Success : BridgeFeedbackSeverity.Warning,
                reply.Restarting ? "The bridge is restarting." : "The bridge did not restart.");
            return reply.Restarting;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"Could not restart bridge: {FormatBridgeError(ex)}");
            return false;
        }
        finally
        {
            RestartBusy = false;
        }
    }

    public async Task<BridgeLocalAuthGrant?> IssueLocalAuthGrantAsync(int? ttlS = null, CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        LocalAuthBusy = true;
        try
        {
            var grant = await _lockRegistry.WithLockAsync(
                bridge.Id,
                token => _api.IssueBridgeLocalAuthGrantAsync(GatePhone, bridge.Id, ttlS, token),
                ct);
            LocalGrant = grant;
            return grant;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"Could not create local sign-in grant: {FormatBridgeError(ex)}");
            return null;
        }
        finally
        {
            LocalAuthBusy = false;
        }
    }

    public async Task<BridgeLocalUserReveal?> RevealLocalUserAsync(CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        LocalAuthBusy = true;
        try
        {
            // Server-only when offline: bypasses BridgeAdminLockRegistry.
            var revealed = await _api.RevealBridgeLocalUserAsync(GatePhone, bridge.Id, ct);
            BreakGlassUser = revealed;
            return revealed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"Could not reveal offline local user: {FormatBridgeError(ex)}");
            return null;
        }
        finally
        {
            LocalAuthBusy = false;
        }
    }

    // --- Tab 5: Radio & AT ---

    public async Task LoadRadioTabAsync(CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        if (Status is null)
        {
            await LoadStatusAsync(ct);
        }

        var kind = DetectedUsbRadio;
        if (kind is null)
        {
            SelectedTab = BridgeAdminTab.Status;
            SetFeedback(BridgeFeedbackSeverity.Warning, "No detected USB DTU Transceiver.");
            return;
        }

        if (kind == UsbRadioKind.ShL1a && EffectiveFeatures.Contains("e220_config"))
        {
            E220Loading = true;
            E220Error = null;
            try
            {
                var e220 = await _lockRegistry.WithLockAsync(
                    bridge.Id,
                    token => _api.GetBridgeE220Async(GatePhone, bridge.Id, token),
                    ct);
                E220Config = e220;
                E220Draft = BridgeAdminHelpers.ToWriteRequest(e220);
                E220KeyText = string.Empty;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                E220Error = BridgeAdminHelpers.IsE220NoReply(ex)
                    ? BridgeAdminHelpers.E220NoReplyGuidance
                    : FormatBridgeError(ex);
                SetFeedback(BridgeFeedbackSeverity.Error, E220Error);
            }
            finally
            {
                E220Loading = false;
            }
        }
        else if (kind == UsbRadioKind.Waveshare)
        {
            RadioLoading = true;
            try
            {
                // GET .../radio is server-only; bypasses BridgeAdminLockRegistry.
                var info = await _api.GetBridgeRadioAsync(GatePhone, bridge.Id, ct);
                RadioInfo = info;
                RadioDraft = info.Live ?? info.Cached ?? new BridgeRadioSettings();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                SetFeedback(BridgeFeedbackSeverity.Error, $"Could not load radio settings: {FormatBridgeError(ex)}", offerStatusRefresh: true);
            }
            finally
            {
                RadioLoading = false;
            }
        }
    }

    public void ApplyDoorKingE220Preset()
    {
        if (E220Draft is not null)
        {
            E220Draft = BridgeAdminHelpers.ApplyDoorKingE220Preset(E220Draft);
        }
    }

    public async Task<bool> SaveE220Async(BridgeE220WriteRequest draft, string? keyText, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        var band = E220Config is { } cfg
            ? BridgeAdminHelpers.GetE220BandInfo(cfg.BandCode, cfg.FreqKhz)
            : BridgeAdminHelpers.GetE220BandInfo(0);
        var errors = BridgeAdminHelpers.ValidateE220Draft(draft, band.MaxChannel, keyText);
        if (errors.Count > 0)
        {
            E220Error = errors.Values.First();
            SetFeedback(BridgeFeedbackSeverity.Error, E220Error);
            return false;
        }

        E220Saving = true;
        E220Error = null;
        try
        {
            var payload = BridgeAdminHelpers.BuildE220WriteRequest(draft, keyText);
            var updated = await _lockRegistry.WithLockAsync(
                bridge.Id,
                token => _api.UpdateBridgeE220Async(GatePhone, bridge.Id, payload, token),
                ct);
            E220Config = updated;
            E220Draft = BridgeAdminHelpers.ToWriteRequest(updated);
            E220KeyText = string.Empty;
            SetFeedback(BridgeFeedbackSeverity.Success, "E220 LoRa radio settings saved.");
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            E220Error = BridgeAdminHelpers.IsE220NoReply(ex)
                ? BridgeAdminHelpers.E220NoReplyGuidance
                : FormatBridgeError(ex);
            SetFeedback(BridgeFeedbackSeverity.Error, E220Error);
            return false;
        }
        finally
        {
            E220Saving = false;
        }
    }

    public async Task<BridgeAtResult?> UpdateWaveshareRadioAsync(BridgeRadioUpdateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        RadioBusy = true;
        try
        {
            var result = await _lockRegistry.WithLockAsync(
                bridge.Id,
                token => _api.UpdateBridgeRadioAsync(GatePhone, bridge.Id, request, token),
                ct);
            AtResults = result.Results;
            SetFeedback(
                result.Ok ? BridgeFeedbackSeverity.Success : BridgeFeedbackSeverity.Warning,
                result.Ok ? "Radio settings updated." : "Radio update completed with warnings.");
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"Could not update radio: {FormatBridgeError(ex)}");
            return null;
        }
        finally
        {
            RadioBusy = false;
        }
    }

    public async Task<BridgeAtResult?> RunRadioAtAsync(IReadOnlyList<string> rawCommands, bool farUnitAcknowledged, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rawCommands);
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        var normalized = new List<string>(rawCommands.Count);
        foreach (var raw in rawCommands)
        {
            switch (BridgeAdminHelpers.ValidateRc9AtCommand(raw))
            {
                case Rc9CommandValidation.Valid valid:
                    normalized.Add(valid.Normalized);
                    break;
                case Rc9CommandValidation.Invalid invalid:
                    SetFeedback(BridgeFeedbackSeverity.Error, invalid.Reason);
                    return null;
            }
        }

        if (normalized.Count == 0)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, "Enter at least one AT command.");
            return null;
        }

        if (normalized.Any(c => c.Contains('=', StringComparison.Ordinal)) && !farUnitAcknowledged)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, "Confirm that the radio at the gate will be updated to match.");
            return null;
        }

        RadioBusy = true;
        try
        {
            var result = await _lockRegistry.WithLockAsync(
                bridge.Id,
                token => _api.RunBridgeRadioAtAsync(
                    GatePhone,
                    bridge.Id,
                    new BridgeRadioAtRequest { Commands = normalized, FarUnitAcknowledged = farUnitAcknowledged },
                    token),
                ct);
            AtResults = result.Results;
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"AT command failed: {FormatBridgeError(ex)}");
            return null;
        }
        finally
        {
            RadioBusy = false;
        }
    }

    public async Task<BridgeAtResult?> RecoverRadioAsync(CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        RadioBusy = true;
        try
        {
            var result = await _lockRegistry.WithLockAsync(
                bridge.Id,
                token => _api.RecoverBridgeRadioAsync(GatePhone, bridge.Id, token),
                ct);
            SetFeedback(
                result.Ok ? BridgeFeedbackSeverity.Success : BridgeFeedbackSeverity.Warning,
                result.Ok ? "Radio recovered." : "Radio recovery did not complete.");
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"Could not recover radio: {FormatBridgeError(ex)}");
            return null;
        }
        finally
        {
            RadioBusy = false;
        }
    }

    // --- Tab 6: Firmware OTA (server-only loads & polling; WS-locked start/abort) ---

    public async Task LoadOtaTabAsync(string? preferredReleaseId = null, CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        OtaReleasesLoading = true;
        try
        {
            var variant = Status?.BoardVariant ?? bridge.BoardVariant;
            var releasesTask = _api.ListBridgeOtaReleasesAsync(variant, ct);
            var statusTask = SafeCallNullableAsync(() => _api.GetBridgeOtaStatusAsync(GatePhone, bridge.Id, ct), ct);
            var latestTask = SafeCallAsync(() => _api.GetGithubBridgeOtaLatestAsync(false, ct), ct);

            var releases = await releasesTask;
            OtaStatus = await statusTask;
            GithubLatest = await latestTask ?? GithubLatest;

            ViewModelSyncHelper.SafeReplace(_syncLock, OtaReleases, releases);
            if (releases.Count > 0)
            {
                if (!string.IsNullOrEmpty(preferredReleaseId) && releases.Any(r => r.Id == preferredReleaseId))
                {
                    SelectedReleaseId = preferredReleaseId;
                }
                else if (string.IsNullOrEmpty(SelectedReleaseId) || releases.All(r => r.Id != SelectedReleaseId))
                {
                    SelectedReleaseId = releases[0].Id;
                }
            }

            if (OtaStatus is { } st && !TerminalOtaStates.Contains(st.State))
            {
                StartOtaPolling();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"Could not load OTA releases: {FormatBridgeError(ex)}");
        }
        finally
        {
            OtaReleasesLoading = false;
        }
    }

    public Task LoadOtaTabAsync(CancellationToken ct) => LoadOtaTabAsync(null, ct);

    public async Task<GithubBridgeOtaImportResult?> ImportGithubReleaseAsync(bool refreshLatest = true, CancellationToken ct = default)
    {
        if (Bridge is not { } bridge)
        {
            return null;
        }

        GithubImporting = true;
        try
        {
            if (refreshLatest || GithubLatest is null)
            {
                GithubLatest = await _api.GetGithubBridgeOtaLatestAsync(refreshLatest, ct);
            }

            var variant = Status?.BoardVariant ?? bridge.BoardVariant;
            var result = await _api.ImportGithubBridgeOtaAsync(GithubLatest?.Tag, variant, ct);
            var importedId = result.Imported.FirstOrDefault()?.Id ?? result.Skipped.FirstOrDefault()?.Id;
            await LoadOtaTabAsync(importedId, ct);
            SetFeedback(BridgeFeedbackSeverity.Success, $"Imported {result.Tag} ({result.Imported.Count} new, {result.Skipped.Count} already present).");
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"Could not import GitHub release: {FormatBridgeError(ex)}");
            return null;
        }
        finally
        {
            GithubImporting = false;
        }
    }

    public async Task<BridgeOtaStartReply?> StartOtaAsync(string releaseId, CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(releaseId))
        {
            SetFeedback(BridgeFeedbackSeverity.Error, "Select an OTA release first.");
            return null;
        }

        OtaBusy = true;
        try
        {
            var reply = await _lockRegistry.WithLockAsync(
                bridge.Id,
                token => _api.StartBridgeOtaAsync(GatePhone, bridge.Id, releaseId, token),
                ct);

            SetFeedback(BridgeFeedbackSeverity.Info, $"Update to v{NormalizeVersion(reply.Version)} started.");
            StartOtaPolling();
            return reply;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"Could not start OTA update: {FormatBridgeError(ex)}");
            return null;
        }
        finally
        {
            OtaBusy = false;
        }
    }

    public async Task<BridgeOtaAbortReply?> AbortOtaAsync(CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        OtaBusy = true;
        try
        {
            var reply = await _lockRegistry.WithLockAsync(
                bridge.Id,
                token => _api.AbortBridgeOtaAsync(GatePhone, bridge.Id, token),
                ct);
            CancelAndDispose(ref _otaCts);
            OtaStatus = await SafeCallNullableAsync(() => _api.GetBridgeOtaStatusAsync(GatePhone, bridge.Id, ct), ct);
            SetFeedback(
                reply.Aborted ? BridgeFeedbackSeverity.Warning : BridgeFeedbackSeverity.Info,
                reply.Aborted ? "Bridge firmware update aborted." : "No firmware update was running.");
            return reply;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"Could not abort OTA: {FormatBridgeError(ex)}");
            return null;
        }
        finally
        {
            OtaBusy = false;
        }
    }

    public Task<BridgeOtaStatus?> PollOtaStatusAsync(CancellationToken ct = default)
    {
        CancelAndDispose(ref _otaCts);
        var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _otaCts = linked;
        return RunOtaPollingLoopAsync(linked.Token);
    }

    private void StartOtaPolling()
    {
        CancelAndDispose(ref _otaCts);
        var cts = new CancellationTokenSource();
        _otaCts = cts;
        _ = RunOtaPollingLoopAsync(cts.Token);
    }

    private async Task<BridgeOtaStatus?> RunOtaPollingLoopAsync(CancellationToken ct)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        BridgeOtaStatus? last = null;
        for (var poll = 0; poll < MaxOtaStatusPolls; poll++)
        {
            if (ct.IsCancellationRequested)
            {
                return last;
            }

            try
            {
                // Server-only endpoint: intentionally bypasses BridgeAdminLockRegistry.
                var status = await _api.GetBridgeOtaStatusAsync(GatePhone, bridge.Id, ct);
                last = status;
                OtaStatus = status;

                if (status is not null && TerminalOtaStates.Contains(status.State))
                {
                    if (string.Equals(status.State, "succeeded", StringComparison.OrdinalIgnoreCase))
                    {
                        var targetVer = NormalizeVersion(status.Version);
                        var currentVer = NormalizeVersion(Bridge?.Firmware);
                        Changed?.Invoke();
                        if (!string.IsNullOrEmpty(targetVer) && !string.Equals(targetVer, currentVer, StringComparison.Ordinal))
                        {
                            WaitingForOtaVersion = targetVer;
                            SetFeedback(BridgeFeedbackSeverity.Info, $"Firmware v{targetVer} flashed — waiting for bridge to reboot and reconnect…");
                            await RunPostOtaReconnectPollingAsync(targetVer, ct);
                        }
                        else
                        {
                            SetFeedback(BridgeFeedbackSeverity.Success, $"Firmware {status.Version ?? string.Empty} installed.".Trim());
                            await LoadStatusAsync(ct);
                        }
                    }
                    else if (string.Equals(status.State, "failed", StringComparison.OrdinalIgnoreCase))
                    {
                        SetFeedback(BridgeFeedbackSeverity.Error, $"OTA failed: {status.Error ?? "unknown error"}");
                    }
                    else if (string.Equals(status.State, "aborted", StringComparison.OrdinalIgnoreCase))
                    {
                        SetFeedback(BridgeFeedbackSeverity.Warning, "Bridge firmware update was aborted.");
                    }

                    return status;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return last;
            }
            catch
            {
                // Keep polling while the bridge downloads/reboots.
            }

            try
            {
                await Task.Delay(OtaPollInterval, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return last;
            }
        }

        return last;
    }

    public Task<bool> PollPostOtaReconnectAsync(string targetVersion, CancellationToken ct = default)
    {
        CancelAndDispose(ref _reconnectCts);
        var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _reconnectCts = linked;
        return RunPostOtaReconnectPollingAsync(targetVersion, linked.Token);
    }

    private async Task<bool> RunPostOtaReconnectPollingAsync(string targetVersion, CancellationToken ct)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        var normalizedTarget = NormalizeVersion(targetVersion);
        WaitingForOtaVersion = normalizedTarget;
        IsReconnectingAfterOta = true;
        try
        {
            for (var poll = 0; poll < MaxReconnectPolls; poll++)
            {
                if (ct.IsCancellationRequested)
                {
                    return false;
                }

                try
                {
                    var bridges = await _api.ListBridgesAsync(GatePhone, ct);
                    var match = bridges.FirstOrDefault(b => string.Equals(b.Id, bridge.Id, StringComparison.Ordinal));
                    if (match is not null && match.Online && string.Equals(NormalizeVersion(match.Firmware), normalizedTarget, StringComparison.Ordinal))
                    {
                        Bridge = match;
                        StatusSynced?.Invoke(match.Id, match.SerialReady, match.Firmware);
                        Changed?.Invoke();
                        SetFeedback(BridgeFeedbackSeverity.Success, $"Bridge reconnected on firmware v{normalizedTarget}.");
                        await LoadStatusAsync(ct);
                        return true;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return false;
                }
                catch
                {
                    // Keep polling up to MaxReconnectPolls.
                }

                try
                {
                    await Task.Delay(OtaPollInterval, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return false;
                }
            }

            SetFeedback(BridgeFeedbackSeverity.Warning, "Bridge has not reconnected with the new firmware yet. Refresh status in a moment.");
            return false;
        }
        finally
        {
            IsReconnectingAfterOta = false;
            WaitingForOtaVersion = null;
        }
    }

    // --- Tab 7: Audit (server-only, bypasses lock) ---

    public async Task<BridgeAuditPage?> LoadAuditAsync(bool loadMore = false, CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        var before = loadMore ? AuditNextBefore : null;
        if (loadMore && before is null)
        {
            return null;
        }

        AuditLoading = true;
        try
        {
            var page = await _api.GetBridgeAuditAsync(GatePhone, bridge.Id, 50, before, ct);
            if (loadMore)
            {
                ViewModelSyncHelper.SafeAddRange(_syncLock, AuditEvents, page.Entries);
            }
            else
            {
                ViewModelSyncHelper.SafeReplace(_syncLock, AuditEvents, page.Entries);
            }

            AuditNextBefore = page.NextBefore;
            return page;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, $"Could not load bridge audit log: {FormatBridgeError(ex)}");
            return null;
        }
        finally
        {
            AuditLoading = false;
        }
    }

    public void ClearFeedback()
    {
        FeedbackMessage = null;
        OfferStatusRefresh = false;
    }

    private void SetFeedback(BridgeFeedbackSeverity severity, string message, bool offerStatusRefresh = false)
    {
        FeedbackSeverity = severity;
        FeedbackMessage = message;
        OfferStatusRefresh = offerStatusRefresh;
    }

    private static string NormalizeVersion(string? version) =>
        (version ?? string.Empty).Trim().TrimStart('v', 'V');

    public static string FormatBridgeError(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        if (ex is DoorkingApiException api)
        {
            if (api.StatusCode == HttpStatusCode.ServiceUnavailable
                || string.Equals(api.ErrorResponse?.Error, "BRIDGE_BUSY", StringComparison.OrdinalIgnoreCase)
                || api.Message.Contains("BRIDGE_BUSY", StringComparison.OrdinalIgnoreCase))
            {
                return "The bridge is busy with another operation (BRIDGE_BUSY). Wait a moment and retry.";
            }
        }

        return ex.Message;
    }

    private static async Task<T?> SafeCallAsync<T>(Func<Task<T>> action, CancellationToken ct)
        where T : class
    {
        try
        {
            return await action();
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

    private static async Task<T?> SafeCallNullableAsync<T>(Func<Task<T?>> action, CancellationToken ct)
        where T : class
    {
        try
        {
            return await action();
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

    private static void CancelAndDispose(ref CancellationTokenSource? cts)
    {
        var current = Interlocked.Exchange(ref cts, null);
        if (current is null)
        {
            return;
        }

        try
        {
            current.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        current.Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelPolling();
    }
}
