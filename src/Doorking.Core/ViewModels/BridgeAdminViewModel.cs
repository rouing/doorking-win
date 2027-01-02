using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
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
    private readonly GateResourceRegistry _resources;
    private readonly GatePageSession _page;
    private readonly SynchronizationContext? _uiContext = SynchronizationContext.Current;
    private readonly object _syncLock = new();
    private static readonly TimeSpan AdminPollInterval = TimeSpan.FromSeconds(3);
    private CancellationTokenSource? _trialCts;
    private Task? _trialPollTask;
    private CancellationTokenSource? _otaCts;
    private Task? _otaPollTask;
    private CancellationTokenSource? _credentialCts;
    private int _credentialGeneration;
    private int _otaReleasesRevision;
    private string? _preferredOtaReleaseId;
    private bool _registrationBusy;
    private bool _disposed;

    internal Task TrialPollingTask => _trialPollTask ?? Task.CompletedTask;
    internal Task OtaPollingTask => _otaPollTask ?? Task.CompletedTask;

    public BridgeAdminViewModel(DoorkingApiClient api, BridgeAdminLockRegistry lockRegistry, GateResourceRegistry? resources = null)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _lockRegistry = lockRegistry ?? throw new ArgumentNullException(nameof(lockRegistry));
        _resources = resources ?? new GateResourceRegistry(api);
        _page = new GatePageSession(_resources);
    }

    // Tests can advance the polling loop without waiting in real time.
    internal Func<TimeSpan, CancellationToken, Task> PollDelayAsync { get; set; } = Task.Delay;

    /// <summary>Maximum trial polls before giving up (default 120, i.e. 360 s).</summary>
    internal int MaxTrialPolls { get; set; } = 120;

    private static readonly TimeSpan ReconnectPollInterval = TimeSpan.FromSeconds(2);

    /// <summary>Maximum OTA status polls at the normal cadence (i.e. 360 s).</summary>
    internal int MaxOtaStatusPolls { get; set; } = 120;

    /// <summary>Maximum post-OTA reconnect polls (default 20, i.e. 40 s).</summary>
    internal int MaxReconnectPolls { get; set; } = 20;

    /// <summary>In-place status sync callback <c>(bridgeId, serialReady, firmware)</c>.</summary>
    public Action<string, bool?, string?>? StatusSynced { get; set; }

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
        Status?.Features ?? Bridge?.Features ?? [];

    public bool ShowWifi => EffectiveFeatures.Contains("wifi");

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
        HideCredentials();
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

    private void CancelPolling()
    {
        CancelAndDispose(ref _trialCts);
        CancelAndDispose(ref _otaCts);
        IsReconnectingAfterOta = false;
        WaitingForOtaVersion = null;
    }

    partial void OnSelectedTabChanged(BridgeAdminTab value) => HideCredentials();

    public void HideCredentials()
    {
        _credentialGeneration++;
        CancelAndDispose(ref _credentialCts);
        LocalGrant = null;
        BreakGlassUser = null;
    }

    private async Task HideCredentialsAfterAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            if (!ct.IsCancellationRequested)
            {
                HideCredentials();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private void ShowCredential(int generation, BridgeLocalAuthGrant? grant, BridgeLocalUserReveal? user)
    {
        if (_disposed || SelectedTab != BridgeAdminTab.Device || generation != _credentialGeneration)
        {
            return;
        }

        HideCredentials();
        LocalGrant = grant;
        BreakGlassUser = user;
        _credentialCts = new CancellationTokenSource();
        _ = HideCredentialsAfterAsync(_credentialCts.Token);
    }

    // Runs one action per busy group; completion, bound state and feedback stay on the UI context.
    // A failed change is reported by the app once the panel is closed.
    private Task<T> RunOpAsync<T>(
        Func<bool> isBusy, Action<bool> setBusy, string errorPrefix, Func<GateAction, Task<T>> operation, CancellationToken ct,
        bool offerStatusRefresh = false, Func<Exception, string>? formatError = null)
    {
        return ViewModelSyncHelper.InvokeOnContextAsync<T>(_uiContext, async () =>
        {
            if (_disposed)
            {
                return default!;
            }

            if (isBusy())
            {
                SetFeedback(BridgeFeedbackSeverity.Warning, "This bridge action is already running.");
                return default!;
            }

            return await _page.RunAsync(
                _resources.ForGate(GatePhone),
                setBusy,
                error => SetFeedback(BridgeFeedbackSeverity.Error, error ?? string.Empty, offerStatusRefresh),
                default!,
                operation,
                ex => errorPrefix + (formatError ?? FormatBridgeError)(ex),
                ct);
        });
    }

    private Task<bool> RunOpAsync(
        Func<bool> isBusy, Action<bool> setBusy, string errorPrefix, Func<GateAction, Task> operation, CancellationToken ct,
        bool offerStatusRefresh = false, Func<Exception, string>? formatError = null) =>
        RunOpAsync(isBusy, setBusy, errorPrefix, async action =>
        {
            await operation(action);
            return true;
        }, ct, offerStatusRefresh, formatError);

    /// <summary>
    /// Runs an identify, revoke or forget from the gate's bridge list and shows its outcome here. Returns null if the panel
    /// was closed first.
    /// </summary>
    public Task<BridgeActionOutcome?> RunRegistrationAsync(
        Func<Task<BridgeActionOutcome>> operation, bool isChange, CancellationToken ct = default) =>
        RunOpAsync<BridgeActionOutcome?>(() => _registrationBusy, busy => _registrationBusy = busy, string.Empty, async action =>
        {
            var outcome = isChange
                ? await action.SaveAsync(operation(), result => result.Succeeded ? null : result.Message)
                : await action.ReadAsync(operation());
            SetFeedback(outcome.Succeeded ? BridgeFeedbackSeverity.Success : BridgeFeedbackSeverity.Error, outcome.Message);
            return outcome;
        }, ct);

    public Task SelectTabAsync(BridgeAdminTab tab, CancellationToken ct = default)
        => ViewModelSyncHelper.InvokeOnContextAsync(_uiContext, () => SelectTabOnUiAsync(tab, ct));

    private Task SelectTabOnUiAsync(BridgeAdminTab tab, CancellationToken ct)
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

        return await RunOpAsync<BridgeAdminStatus?>(() => StatusLoading, busy => StatusLoading = busy, "Could not load bridge status: ", async action =>
        {
            var status = await action.ReadAsync(_lockRegistry.WithLockAsync(
                action, bridge.Id, token => _api.GetBridgeStatusAsync(action.Phone, bridge.Id, token), ct));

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
        }, ct);
    }

    // --- Tab 2: Logs (WS-locked) ---

    public async Task<BridgeLogsPage?> LoadLogsAsync(long? sinceOverride = null, CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        return await RunOpAsync<BridgeLogsPage?>(() => LogsLoading, busy => LogsLoading = busy, "Could not load bridge logs: ", async action =>
        {
            var since = Math.Max(0L, sinceOverride ?? LogsSince);
            var max = Math.Clamp(LogsMax, 1, 2048);
            var page = await action.ReadAsync(_lockRegistry.WithLockAsync(
                action, bridge.Id, token => _api.GetBridgeLogsAsync(action.Phone, bridge.Id, since, max, token), ct));

            Logs = page;
            LogsSince = since;
            return page;
        }, ct, offerStatusRefresh: true);
    }

    // --- Tab 3: Network & Server (WS-locked config -> status sequentially; server-only trial polling) ---

    public async Task LoadNetworkTabAsync(CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        await RunOpAsync(() => ConfigLoading, busy => ConfigLoading = busy, "Could not load bridge config: ", async action =>
        {
            var loadStatus = Status is null || ShowBleToggle;
            await _lockRegistry.WithLockAsync(action, bridge.Id, async token =>
            {
                var cfg = await action.ReadAsync(_api.GetBridgeConfigAsync(action.Phone, bridge.Id, token));
                await ViewModelSyncHelper.InvokeOnContextAsync(_uiContext, () => ApplyConfig(cfg));

                if (loadStatus)
                {
                    var st = await action.ReadAsync(_api.GetBridgeStatusAsync(action.Phone, bridge.Id, token));
                    await ViewModelSyncHelper.InvokeOnContextAsync(_uiContext, () =>
                    {
                        Status = st;
                        StatusSynced?.Invoke(bridge.Id, st.Serial.Ready, st.Firmware);
                    });
                }

                return true;
            }, ct);
        }, ct, offerStatusRefresh: true);
    }

    private void ApplyConfig(BridgeAdminConfig config)
    {
        Config = config;
        ConfigDraft = config;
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

        return await RunOpAsync(() => ConfigSaving, busy => ConfigSaving = busy, "Could not save config: ", async action =>
        {
            await action.SaveAsync(SaveAndStartTrialAsync());
            return true;

            async Task SaveAndStartTrialAsync()
            {
                var reply = await _lockRegistry.WithLockAsync(
                    action, bridge.Id, token => _api.UpdateBridgeConfigAsync(action.Phone, bridge.Id, diff, token), ct);

                ApplyConfig(draft);
                if (!string.IsNullOrEmpty(reply.TrialId) || (reply.Restarting && reply.TrialSeconds > 0))
                {
                    SetFeedback(BridgeFeedbackSeverity.Info, "Settings saved. The bridge is restarting to verify the new settings (up to 5 minutes).");
                    StartTrialPolling(action, bridge.Id, reply.TrialId);
                    return;
                }

                SetFeedback(BridgeFeedbackSeverity.Success, reply.Restarting
                    ? "Settings saved. The bridge is restarting."
                    : "Settings applied immediately without restarting.");
            }
        }, ct, offerStatusRefresh: true);
    }

    private void StartTrialPolling(GateAction action, string bridgeId, string? trialId)
    {
        CancelAndDispose(ref _trialCts);
        var cts = new CancellationTokenSource();
        _trialCts = cts;
        _trialPollTask = RunTrialPollingLoopAsync(action, bridgeId, trialId, cts.Token);
    }

    // The bridge can still undo the save, so this goes on after the panel is closed and stops at sign-out.
    private async Task RunTrialPollingLoopAsync(GateAction action, string bridgeId, string? trialId, CancellationToken ct)
    {
        const string timeoutMessage = "Timed out waiting for bridge trial confirmation.";
        var finished = await PollAsync(MaxTrialPolls, AdminPollInterval, "Could not check settings trial", timeoutMessage, async () =>
        {
            // A required password change keeps the sign-in but removes its gates.
            if (!action.IsSignedIn || !_resources.IsRegistered(action.Gate))
            {
                return true;
            }

            BridgeConfigTrialStatus next;
            try
            {
                next = await _api.GetBridgeConfigTrialAsync(action.Phone, bridgeId, ct);
            }
            catch (DoorkingApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound || ex.ErrorResponse?.Code == "BRIDGE_REVOKED")
            {
                // The bridge was revoked or forgotten, so its settings no longer matter.
                Trial = null;
                SetFeedback(BridgeFeedbackSeverity.Warning, FormatBridgeError(ex));
                return true;
            }

            ct.ThrowIfCancellationRequested();
            if (trialId is not null && next.TrialId is not null && next.TrialId != trialId)
            {
                // The server keeps one trial per bridge. Whoever saved last follows the new one.
                Trial = null;
                SetFeedback(BridgeFeedbackSeverity.Warning, "The bridge settings were changed again. Refresh the bridge settings.");
                return true;
            }

            Trial = next;
            var status = next.Status?.ToLowerInvariant();
            if (status == "pending")
            {
                return false;
            }

            if (status is "committed" or "reverted" or "timed_out")
            {
                var (severity, message) = status switch
                {
                    "committed" => (BridgeFeedbackSeverity.Success, "New network/server settings confirmed."),
                    "reverted" => (BridgeFeedbackSeverity.Warning, "The bridge reverted to its previous settings."),
                    _ => (BridgeFeedbackSeverity.Warning, "The bridge settings trial timed out. Check which settings are active."),
                };
                try
                {
                    if (action.IsCurrent)
                    {
                        var config = await action.ReadAsync(_lockRegistry.WithLockAsync(
                            action, bridgeId, token => _api.GetBridgeConfigAsync(action.Phone, bridgeId, token), ct));
                        ct.ThrowIfCancellationRequested();
                        ApplyConfig(config);
                        SetFeedback(severity, message);
                    }
                }
                catch (GateActionLeftException)
                {
                    // The panel was closed during the reload, so only the report below is left to do.
                }
                catch (Exception ex) when (ex is DoorkingApiException or HttpRequestException or System.Text.Json.JsonException)
                {
                    Config = null;
                    ConfigDraft = null;
                    SetFeedback(BridgeFeedbackSeverity.Warning, $"{message} Could not reload settings: {FormatBridgeError(ex)}", offerStatusRefresh: true);
                }

                action.ReportIfUnseen(status == "committed" ? null : message);
                return true;
            }

            const string notFound = "No confirmed settings trial was found. Refresh the bridge settings.";
            SetFeedback(BridgeFeedbackSeverity.Warning, notFound);
            action.ReportIfUnseen(notFound);
            return true;
        }, ct);
        if (!finished)
        {
            action.ReportIfUnseen(timeoutMessage);
        }
    }

    public async Task<bool> SetBleEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        return await RunOpAsync(() => BleBusy, busy => BleBusy = busy, "Could not update BLE state: ", async action =>
        {
            var reply = await action.SaveAsync(_lockRegistry.WithLockAsync(
                action, bridge.Id, token => _api.SetBridgeBleAsync(action.Phone, bridge.Id, enabled, token), ct));

            var active = reply.Ble?.Enabled ?? reply.BleActive ?? enabled;
            if (Status is not null)
            {
                Status = Status with { BleActive = active };
            }

            SetFeedback(BridgeFeedbackSeverity.Success, active ? "Bluetooth enabled on bridge." : "Bluetooth disabled on bridge.");
            return true;
        }, ct, offerStatusRefresh: true);
    }

    // --- Tab 4: Device Settings (WS-locked config -> rtc -> coredump strictly sequentially) ---

    public async Task LoadDeviceTabAsync(CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        await RunOpAsync(() => RtcLoading, busy =>
        {
            RtcLoading = CoredumpLoading = busy;
        }, "Could not load device settings: ", async action =>
        {
            await _lockRegistry.WithLockAsync(action, bridge.Id, async token =>
            {
                var cfg = await action.ReadAsync(_api.GetBridgeConfigAsync(action.Phone, bridge.Id, token));
                await ViewModelSyncHelper.InvokeOnContextAsync(_uiContext, () => ApplyConfig(cfg));

                var rtcInfo = await action.ReadAsync(_api.GetBridgeRtcAsync(action.Phone, bridge.Id, token));
                await ViewModelSyncHelper.InvokeOnContextAsync(_uiContext, () => Rtc = rtcInfo);

                var dumpSummary = await action.ReadAsync(_api.GetBridgeCoredumpSummaryAsync(action.Phone, bridge.Id, token));
                await ViewModelSyncHelper.InvokeOnContextAsync(_uiContext, () => Coredump = dumpSummary);
                return true;
            }, ct);
        }, ct, offerStatusRefresh: true);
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

        return await RunOpAsync(() => RtcBusy, busy => RtcBusy = busy, "Could not set RTC clock: ", async action =>
        {
            Rtc = await action.SaveAsync(_lockRegistry.WithLockAsync(
                action, bridge.Id, token => _api.SetBridgeRtcAsync(action.Phone, bridge.Id, epoch, token), ct));
            SetFeedback(BridgeFeedbackSeverity.Success, $"Bridge RTC set to {Rtc.Iso}.");
            return true;
        }, ct, offerStatusRefresh: true);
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

        return await RunOpAsync(() => LogLevelBusy, busy => LogLevelBusy = busy, "Could not set log level: ", async action =>
        {
            var info = await action.SaveAsync(_lockRegistry.WithLockAsync(
                action, bridge.Id, token => _api.SetBridgeLogLevelAsync(action.Phone, bridge.Id, normalizedTag, level, token), ct));
            LogLevelTag = info.Tag;
            LogLevelValue = info.Level;
            SetFeedback(BridgeFeedbackSeverity.Success, $"Set log level for \"{info.Tag}\" to {info.Level}.");
            return true;
        }, ct, offerStatusRefresh: true);
    }

    public async Task<BridgeBinaryDownload?> DownloadCoredumpAsync(CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        return await RunOpAsync<BridgeBinaryDownload?>(() => CoredumpBusy, busy => CoredumpBusy = busy, "Could not download coredump: ",
            async action => await action.ReadAsync(_lockRegistry.WithLockAsync(
                action, bridge.Id, token => _api.DownloadBridgeCoredumpAsync(action.Phone, bridge.Id, token), ct)),
            ct, offerStatusRefresh: true);
    }

    public async Task<bool> EraseCoredumpAsync(CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        return await RunOpAsync(() => CoredumpBusy, busy => CoredumpBusy = busy, "Could not erase coredump: ", async action =>
        {
            var reply = await action.SaveAsync(_lockRegistry.WithLockAsync(
                action, bridge.Id, token => _api.EraseBridgeCoredumpAsync(action.Phone, bridge.Id, token), ct));
            if (reply.Erased)
            {
                Coredump = new BridgeCoredumpSummary { Present = false, TotalBytes = 0, Summary = null };
                SetFeedback(BridgeFeedbackSeverity.Success, "Coredump erased.");
            }

            return reply.Erased;
        }, ct, offerStatusRefresh: true);
    }

    public async Task<bool> RestartBridgeAsync(CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        return await RunOpAsync(() => RestartBusy, busy => RestartBusy = busy, "Could not restart bridge: ", async action =>
        {
            var reply = await action.SaveAsync(
                _lockRegistry.WithLockAsync(action, bridge.Id, token => _api.RestartBridgeAsync(action.Phone, bridge.Id, token), ct),
                result => result.Restarting ? null : "The bridge did not restart.");
            if (reply.Restarting)
            {
                SetFeedback(BridgeFeedbackSeverity.Success, "The bridge is restarting.");
            }

            return reply.Restarting;
        }, ct);
    }

    public async Task<BridgeLocalAuthGrant?> IssueLocalAuthGrantAsync(int? ttlS = null, CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        return await RunOpAsync<BridgeLocalAuthGrant?>(() => LocalAuthBusy, busy => LocalAuthBusy = busy, "Could not create local sign-in grant: ", async action =>
        {
            HideCredentials();
            var generation = _credentialGeneration;
            var grant = await _lockRegistry.WithLockAsync(
                action, bridge.Id, token => _api.IssueBridgeLocalAuthGrantAsync(action.Phone, bridge.Id, ttlS, token), ct);
            ShowCredential(generation, grant, null);
            return grant;
        }, ct);
    }

    public async Task<BridgeLocalUserReveal?> RevealLocalUserAsync(CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        return await RunOpAsync<BridgeLocalUserReveal?>(() => LocalAuthBusy, busy => LocalAuthBusy = busy, "Could not reveal offline local user: ", async _ =>
        {
            HideCredentials();
            var generation = _credentialGeneration;
            // Server-only when offline: bypasses BridgeAdminLockRegistry.
            var revealed = await _api.RevealBridgeLocalUserAsync(GatePhone, bridge.Id, ct);
            ShowCredential(generation, null, revealed);
            return revealed;
        }, ct);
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
            await RunOpAsync(() => E220Loading, busy => E220Loading = busy, string.Empty, async action =>
            {
                E220Error = null;
                var e220 = await action.ReadAsync(_lockRegistry.WithLockAsync(
                    action, bridge.Id, token => _api.GetBridgeE220Async(action.Phone, bridge.Id, token), ct));
                E220Config = e220;
                E220Draft = BridgeAdminHelpers.ToWriteRequest(e220);
                E220KeyText = string.Empty;
            }, ct, formatError: SetE220Error);
            return;
        }

        if (kind == UsbRadioKind.Waveshare)
        {
            await RunOpAsync(() => RadioLoading, busy => RadioLoading = busy, "Could not load radio settings: ", async _ =>
            {
                // GET .../radio is server-only; bypasses BridgeAdminLockRegistry.
                var info = await _api.GetBridgeRadioAsync(GatePhone, bridge.Id, ct);
                RadioInfo = info;
                RadioDraft = info.Live ?? info.Cached ?? new BridgeRadioSettings();
            }, ct, offerStatusRefresh: true);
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

        return await RunOpAsync(() => E220Saving, busy => E220Saving = busy, string.Empty, async action =>
        {
            E220Error = null;
            var payload = BridgeAdminHelpers.BuildE220WriteRequest(draft, keyText);
            var updated = await action.SaveAsync(_lockRegistry.WithLockAsync(
                action, bridge.Id, token => _api.UpdateBridgeE220Async(action.Phone, bridge.Id, payload, token), ct));
            E220Config = updated;
            E220Draft = BridgeAdminHelpers.ToWriteRequest(updated);
            E220KeyText = string.Empty;
            SetFeedback(BridgeFeedbackSeverity.Success, "E220 LoRa radio settings saved.");
            return true;
        }, ct, formatError: SetE220Error);
    }

    private string SetE220Error(Exception ex) =>
        E220Error = BridgeAdminHelpers.IsE220NoReply(ex) ? BridgeAdminHelpers.E220NoReplyGuidance : FormatBridgeError(ex);

    public async Task<BridgeAtResult?> UpdateWaveshareRadioAsync(
        BridgeRadioSettings draft,
        bool farUnitAcknowledged,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        if (!farUnitAcknowledged)
        {
            SetFeedback(BridgeFeedbackSeverity.Warning, "Confirm the far-end radio has the same change before writing.");
            return null;
        }

        var change = BridgeAdminHelpers.BuildRadioSettingsDiff(RadioInfo?.Live ?? RadioInfo?.Cached, draft);
        if (change.Count == 0)
        {
            SetFeedback(BridgeFeedbackSeverity.Info, "No radio changes to save.");
            return null;
        }

        if (change.TooMany)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, "Change at most 8 radio settings at a time, then save again.");
            return null;
        }

        var request = change.Diff with { FarUnitAcknowledged = true };
        var result = await RunOpAsync<BridgeAtResult?>(() => RadioBusy, busy => RadioBusy = busy, "Could not update radio: ", async action =>
        {
            var res = await action.SaveAsync(
                _lockRegistry.WithLockAsync(action, bridge.Id, token => _api.UpdateBridgeRadioAsync(action.Phone, bridge.Id, request, token), ct),
                GetRadioRefusal);
            AtResults = res.Results;
            if (GetRadioRefusal(res) is null)
            {
                SetFeedback(BridgeFeedbackSeverity.Success, "Radio settings updated.");
            }

            return res;
        }, ct, offerStatusRefresh: true);

        if (result is not null)
        {
            await LoadRadioTabAsync(ct);
            await LoadStatusAsync(ct);
        }

        return result;
    }

    // The reply itself is always ok. Each command says whether the radio accepted it.
    private static string? GetRadioRefusal(BridgeAtResult reply)
    {
        var refused = reply.Results.Where(result => !result.Ok).Select(result => result.Command).ToList();
        return refused.Count == 0 ? null : $"The radio did not accept: {string.Join(", ", refused)}.";
    }

    public async Task<BridgeAtResult?> RunRadioAtAsync(IReadOnlyList<string> rawCommands, bool farUnitAcknowledged, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rawCommands);
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        var batch = BridgeAdminHelpers.ValidateRc9AtCommands(rawCommands);
        if (!batch.Valid)
        {
            var message = batch.ListError
                ?? batch.Errors.OrderBy(e => e.Key).Select(e => $"{batch.Commands[e.Key]}: {e.Value}").First();
            SetFeedback(BridgeFeedbackSeverity.Error, message);
            return null;
        }

        var normalized = batch.Commands;
        var isChange = normalized.Any(c => c.Contains('=', StringComparison.Ordinal));
        if (isChange && !farUnitAcknowledged)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, "Confirm that the radio at the gate will be updated to match.");
            return null;
        }

        return await RunOpAsync<BridgeAtResult?>(() => RadioBusy, busy => RadioBusy = busy, "AT command failed: ", async action =>
        {
            var run = _lockRegistry.WithLockAsync(
                action,
                bridge.Id,
                token => _api.RunBridgeRadioAtAsync(
                    action.Phone,
                    bridge.Id,
                    new BridgeRadioAtRequest { Commands = normalized, FarUnitAcknowledged = farUnitAcknowledged },
                    token),
                ct);
            var result = isChange
                ? await action.SaveAsync(run, GetRadioRefusal)
                : await action.ReadAsync(run);
            AtResults = result.Results;
            return result;
        }, ct);
    }

    public async Task<BridgeAtResult?> RecoverRadioAsync(CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        return await RunOpAsync<BridgeAtResult?>(() => RadioBusy, busy => RadioBusy = busy, "Could not recover radio: ", async action =>
        {
            var result = await action.SaveAsync(
                _lockRegistry.WithLockAsync(action, bridge.Id, token => _api.RecoverBridgeRadioAsync(action.Phone, bridge.Id, token), ct),
                reply => reply.Ok ? null : "Radio recovery did not complete.");
            if (result.Ok)
            {
                SetFeedback(BridgeFeedbackSeverity.Success, "Radio recovered.");
            }

            return result;
        }, ct);
    }

    // --- Tab 6: Firmware OTA (server-only loads & polling; WS-locked start/abort) ---

    public Task LoadOtaTabAsync(string? preferredReleaseId = null, CancellationToken ct = default) =>
        ViewModelSyncHelper.InvokeOnContextAsync(_uiContext, async () =>
        {
            if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
            {
                return;
            }

            if (preferredReleaseId is not null)
            {
                _preferredOtaReleaseId = preferredReleaseId;
            }

            if (OtaReleasesLoading)
            {
                _otaReleasesRevision++;
                return;
            }

            await RunOpAsync(() => OtaReleasesLoading, busy => OtaReleasesLoading = busy, "Could not load OTA releases: ", async _ =>
            {
                try
                {
                    var revision = _otaReleasesRevision;
                    var variant = Status?.BoardVariant ?? bridge.BoardVariant;
                    var releasesTask = _api.ListBridgeOtaReleasesAsync(variant, GatePhone, ct);
                    var latestTask = ViewModelApiHelper.TryApiCallAsync(() => _api.GetGithubBridgeOtaLatestAsync(false, ct), ct);
                    var otaStatusTask = ViewModelApiHelper.TryApiCallAsync(() => _api.GetBridgeOtaStatusAsync(GatePhone, bridge.Id, ct), ct);

                    var releases = await releasesTask;
                    GithubLatest = await latestTask ?? GithubLatest;
                    var otaStatus = await otaStatusTask;
                    if (otaStatus is not null)
                    {
                        OtaStatus = otaStatus;
                    }

                    while (revision != _otaReleasesRevision)
                    {
                        revision = _otaReleasesRevision;
                        releases = await _api.ListBridgeOtaReleasesAsync(variant, GatePhone, ct);
                    }

                    ReplaceOtaReleasesAndSelect(releases, _preferredOtaReleaseId);

                    if (otaStatus is not null && !TerminalOtaStates.Contains(otaStatus.State))
                    {
                        StartOtaPolling();
                    }
                }
                finally
                {
                    _preferredOtaReleaseId = null;
                }
            }, ct);
        });

    public Task LoadOtaTabAsync(CancellationToken ct) => LoadOtaTabAsync(null, ct);

    public async Task<GithubBridgeOtaImportResult?> ImportGithubReleaseAsync(bool refreshLatest = true, CancellationToken ct = default)
    {
        if (Bridge is not { } bridge)
        {
            return null;
        }

        return await RunOpAsync<GithubBridgeOtaImportResult?>(() => GithubImporting, busy => GithubImporting = busy, "Could not import GitHub release: ", async action =>
        {
            var result = await action.SaveAsync(ImportAsync());
            SetFeedback(BridgeFeedbackSeverity.Success, $"Imported {result.Tag} ({result.Imported.Count} new, {result.Skipped.Count} already present).");
            return result;

            async Task<GithubBridgeOtaImportResult> ImportAsync()
            {
                if (refreshLatest || GithubLatest is null)
                {
                    GithubLatest = await _api.GetGithubBridgeOtaLatestAsync(refreshLatest, ct);
                    action.ThrowIfSignedOut();
                }

                return await _api.ImportGithubBridgeOtaAsync(GithubLatest?.Tag, Status?.BoardVariant ?? bridge.BoardVariant, ct);
            }
        }, ct);
    }

    public async Task<BridgeOtaRelease?> UploadCustomOtaReleaseAsync(
        string version,
        string boardVariant,
        byte[] firmwareBytes,
        string? notes = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        var trimmedVersion = (version ?? string.Empty).Trim();
        if (trimmedVersion.Length is 0 or > 32)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, "Firmware version must be between 1 and 32 characters.");
            return null;
        }

        var trimmedVariant = (boardVariant ?? string.Empty).Trim();
        if (trimmedVariant is not ("p4-eth" or "p4-wifi6" or "p4-nano"))
        {
            SetFeedback(BridgeFeedbackSeverity.Error, "Choose a supported board variant (p4-eth, p4-wifi6, or p4-nano).");
            return null;
        }

        if (firmwareBytes is null || firmwareBytes.Length == 0)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, "Choose a firmware .bin file first.");
            return null;
        }

        try
        {
            BridgeFirmwareImage.ValidateSize(firmwareBytes.Length);
        }
        catch (BridgeLanException ex)
        {
            SetFeedback(BridgeFeedbackSeverity.Error, ex.Message);
            return null;
        }

        return await RunOpAsync<BridgeOtaRelease?>(() => OtaBusy, busy => OtaBusy = busy, "Could not upload custom firmware: ", async action =>
        {
            var sha256 = Convert.ToHexString(SHA256.HashData(firmwareBytes)).ToLowerInvariant();
            var request = new UploadBridgeOtaRequest
            {
                Version = trimmedVersion,
                BoardVariant = trimmedVariant,
                BinaryBase64 = Convert.ToBase64String(firmwareBytes),
                Sha256 = sha256,
                Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
            };

            var reply = await action.SaveAsync(_api.UploadGateBridgeOtaReleaseAsync(action.Phone, request, ct));
            _otaReleasesRevision++;
            var release = reply.Release;
            var updated = ViewModelSyncHelper.Snapshot(_syncLock, OtaReleases)
                .Where(r => !string.Equals(r.Id, release.Id, StringComparison.Ordinal))
                .Prepend(release)
                .ToList();
            ReplaceOtaReleasesAndSelect(updated, release.Id);

            SetFeedback(BridgeFeedbackSeverity.Success, $"Uploaded custom firmware {release.Version} for this gate.");
            return release;
        }, ct);
    }

    private void ReplaceOtaReleasesAndSelect(
        IReadOnlyList<BridgeOtaRelease> releases,
        string? preferredReleaseId = null)
    {
        ViewModelSyncHelper.SafeReplace(_syncLock, OtaReleases, releases);
        if (releases.Count == 0)
        {
            SelectedReleaseId = null;
        }
        else if (!string.IsNullOrEmpty(preferredReleaseId) && releases.Any(r => r.Id == preferredReleaseId))
        {
            SelectedReleaseId = preferredReleaseId;
        }
        else if (string.IsNullOrEmpty(SelectedReleaseId) || releases.All(r => r.Id != SelectedReleaseId))
        {
            SelectedReleaseId = releases[0].Id;
        }

        // Always re-notify after SafeReplace so ComboBox.SelectedItem re-syncs even when SelectedReleaseId is unchanged.
        OnPropertyChanged(nameof(SelectedReleaseId));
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

        return await RunOpAsync<BridgeOtaStartReply?>(() => OtaBusy, busy => OtaBusy = busy, "Could not start OTA update: ", async action =>
        {
            var reply = await action.SaveAsync(_lockRegistry.WithLockAsync(
                action, bridge.Id, token => _api.StartBridgeOtaAsync(action.Phone, bridge.Id, releaseId, token), ct));

            SetFeedback(BridgeFeedbackSeverity.Info, $"Update to v{NormalizeVersion(reply.Version)} started.");
            StartOtaPolling(restart: true);
            return reply;
        }, ct);
    }

    public async Task<BridgeOtaAbortReply?> AbortOtaAsync(CancellationToken ct = default)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        return await RunOpAsync<BridgeOtaAbortReply?>(() => OtaBusy, busy => OtaBusy = busy, "Could not abort OTA: ", async action =>
        {
            var reply = await action.SaveAsync(_lockRegistry.WithLockAsync(
                action, bridge.Id, token => _api.AbortBridgeOtaAsync(action.Phone, bridge.Id, token), ct));
            CancelAndDispose(ref _otaCts);
            var status = OtaStatus;
            OtaStatus = reply.Aborted && status is not null ? status with { State = "aborted" } : null;
            SetFeedback(
                reply.Aborted ? BridgeFeedbackSeverity.Warning : BridgeFeedbackSeverity.Info,
                reply.Aborted ? "Bridge firmware update aborted." : "No firmware update was running.");
            return reply;
        }, ct);
    }

    private void StartOtaPolling(bool restart = false)
    {
        if (_disposed || (!restart && _otaPollTask is { IsCompleted: false }))
        {
            return;
        }

        CancelAndDispose(ref _otaCts);
        var cts = new CancellationTokenSource();
        _otaCts = cts;
        _otaPollTask = RunOtaPollingLoopAsync(restart, cts.Token);
    }

    private Task RunOtaPollingLoopAsync(bool startedHere, CancellationToken ct)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return Task.CompletedTask;
        }

        return PollAsync(MaxOtaStatusPolls, AdminPollInterval, "Could not check firmware update", "Stopped waiting for a firmware update result. Refresh OTA status.", async () =>
        {
            var status = await _api.GetBridgeOtaStatusAsync(GatePhone, bridge.Id, ct);
            ct.ThrowIfCancellationRequested();
            OtaStatus = status;
            if (status is null || !TerminalOtaStates.Contains(status.State))
            {
                return status is null && !startedHere;
            }

            switch (status.State.ToLowerInvariant())
            {
                case "succeeded":
                    var target = NormalizeVersion(status.Version);
                    if (target.Length > 0 && target != NormalizeVersion(Bridge?.Firmware))
                    {
                        SetFeedback(BridgeFeedbackSeverity.Info, $"Firmware v{target} flashed — waiting for bridge to reboot and reconnect…");
                        await RunPostOtaReconnectPollingAsync(target, ct);
                        break;
                    }

                    SetFeedback(BridgeFeedbackSeverity.Success, $"Firmware {status.Version ?? string.Empty} installed.".Trim());
                    await LoadStatusAsync(ct);
                    break;
                case "failed" or "error":
                    SetFeedback(BridgeFeedbackSeverity.Error, $"OTA failed: {status.Error ?? "unknown error"}");
                    break;
                case "aborted" or "cancelled":
                    SetFeedback(BridgeFeedbackSeverity.Warning, "Bridge firmware update was cancelled.");
                    break;
            }

            return true;
        }, ct);
    }

    private async Task RunPostOtaReconnectPollingAsync(string targetVersion, CancellationToken ct)
    {
        if (Bridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        var normalizedTarget = NormalizeVersion(targetVersion);
        WaitingForOtaVersion = normalizedTarget;
        IsReconnectingAfterOta = true;
        try
        {
            await PollAsync(MaxReconnectPolls, ReconnectPollInterval, "Could not check whether the bridge reconnected",
                "Bridge has not reconnected with the new firmware yet. Refresh status in a moment.", async () =>
            {
                var bridges = await _api.ListBridgesAsync(GatePhone, ct);
                ct.ThrowIfCancellationRequested();
                var match = bridges.FirstOrDefault(b => b.Id == bridge.Id && b.Online && NormalizeVersion(b.Firmware) == normalizedTarget);
                if (match is null)
                {
                    return false;
                }

                Bridge = match with { Features = match.Features is { Count: > 0 } ? match.Features : bridge.Features };
                StatusSynced?.Invoke(match.Id, match.SerialReady, match.Firmware);
                SetFeedback(BridgeFeedbackSeverity.Success, $"Bridge reconnected on firmware v{normalizedTarget}.");
                await LoadStatusAsync(ct);
                return true;
            }, ct);
        }
        finally
        {
            IsReconnectingAfterOta = false;
            WaitingForOtaVersion = null;
        }
    }

    // Polls independently of the WS lock, with a bounded 3–6–12 second backoff on server throttling.
    // Returns false only if the time ran out without a result.
    private async Task<bool> PollAsync(int maxPolls, TimeSpan interval, string errorPrefix, string timeoutMessage,
        Func<Task<bool>> check, CancellationToken ct)
    {
        var delay = interval;
        var started = Stopwatch.GetTimestamp();
        var duration = interval * maxPolls;
        string? lastError = null;
        try
        {
            for (var poll = 0; poll < maxPolls && (poll == 0 || Stopwatch.GetElapsedTime(started) < duration); poll++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (await check())
                    {
                        return true;
                    }

                    delay = interval;
                    lastError = null;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    if (IsRateLimited(ex))
                    {
                        delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, interval.Ticks * 4));
                    }

                    lastError = $"{errorPrefix}: {FormatBridgeError(ex)}";
                    SetFeedback(BridgeFeedbackSeverity.Warning, $"{lastError} Retrying…");
                }

                if (poll + 1 < maxPolls)
                {
                    var remaining = duration - Stopwatch.GetElapsedTime(started);
                    if (remaining < delay)
                    {
                        break;
                    }

                    await PollDelayAsync(delay, ct);
                }
            }

            SetFeedback(BridgeFeedbackSeverity.Warning, lastError is null ? timeoutMessage : $"{timeoutMessage} {lastError}");
            return false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return true;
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

        return await RunOpAsync<BridgeAuditPage?>(() => AuditLoading, busy => AuditLoading = busy, "Could not load bridge audit log: ", async _ =>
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
        }, ct);
    }

    public void ClearFeedback()
    {
        FeedbackMessage = null;
        OfferStatusRefresh = false;
    }

    private void SetFeedback(BridgeFeedbackSeverity severity, string message, bool offerStatusRefresh = false)
        => ViewModelSyncHelper.PostToContext(_uiContext, () =>
        {
            FeedbackSeverity = severity;
            FeedbackMessage = message;
            OfferStatusRefresh = offerStatusRefresh;
        });

    private static string NormalizeVersion(string? version) =>
        (version ?? string.Empty).Trim().TrimStart('v', 'V');

    public static string FormatBridgeError(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        if (IsRateLimited(ex))
        {
            return "The server is receiving too many bridge requests.";
        }

        if (ex is DoorkingApiException api)
        {
            if (api.StatusCode == HttpStatusCode.ServiceUnavailable
                || string.Equals(api.ErrorResponse?.Error, "BRIDGE_BUSY", StringComparison.OrdinalIgnoreCase)
                || api.Message.Contains("BRIDGE_BUSY", StringComparison.OrdinalIgnoreCase))
            {
                return "The bridge is busy with another operation. Wait a moment and retry.";
            }
        }

        return ex.Message;
    }

    private static bool IsRateLimited(Exception ex) => ex is DoorkingApiException api
        && (api.StatusCode == HttpStatusCode.TooManyRequests
            || string.Equals(api.ErrorResponse?.Error, "rate_limited", StringComparison.OrdinalIgnoreCase));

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
        _page.Restart();
        CancelAndDispose(ref _otaCts); // A settings trial is followed to its end.
        HideCredentials();
    }
}
