using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Auth;
using Doorking.Core.Domain;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class ResidentPortalViewModel : ObservableObject, IDisposable
{
    private readonly DoorkingApiClient _api;
    private readonly GateSseClient _sseClient;
    private readonly AppShellViewModel? _shell;
    private readonly object _syncLock = new();
    private readonly SynchronizationContext? _syncContext;
    private readonly LoadCancellationScope _loadScope = new();
    private CancellationTokenSource? _sseCts;
    private string? _loadedGatePhone;
    private string? _loadedUnitCode;
    private (string? ServerUrl, string? Token) _loadedSession;

    public ResidentPortalViewModel(
        DoorkingApiClient api,
        GateSseClient sseClient,
        AppShellViewModel? shell = null)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _sseClient = sseClient ?? throw new ArgumentNullException(nameof(sseClient));
        _shell = shell;
        _syncContext = SynchronizationContext.Current;

        GatePhone = string.Empty;
        Status = new PortalStatusReply();
        ApplySession(_shell?.Session);
    }

    [ObservableProperty]
    public partial bool HasHiddenStaffGates { get; set; }

    public void ApplySession(SessionResponse? session)
    {
        if (session is null)
        {
            return;
        }

        HasHiddenStaffGates = session.HasHiddenStaffGates;
    }

    public IReadOnlyList<T> Snapshot<T>(ObservableCollection<T> source) =>
        ViewModelSyncHelper.Snapshot(_syncLock, source);

    public ObservableCollection<PortalUnitSummaryDto> Units { get; } = [];
    public ObservableCollection<BuzzRelayLabelDto> Relays { get; } = [];
    public ObservableCollection<PortalCardDto> Cards { get; } = [];
    public ObservableCollection<TransactionRowDto> Activity { get; } = [];
    public ObservableCollection<ResidentRequestDto> Requests { get; } = [];

    [ObservableProperty]
    public partial string GatePhone { get; set; }

    [ObservableProperty]
    public partial string? SelectedUnitCode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogoUri))]
    [NotifyPropertyChangedFor(nameof(LogoDarkUri))]
    [NotifyPropertyChangedFor(nameof(BannerUri))]
    [NotifyPropertyChangedFor(nameof(BannerDarkUri))]
    [NotifyPropertyChangedFor(nameof(LogoMode))]
    [NotifyPropertyChangedFor(nameof(ShowLogo))]
    [NotifyPropertyChangedFor(nameof(ShowSiteName))]
    [NotifyPropertyChangedFor(nameof(SystemFamily))]
    [NotifyPropertyChangedFor(nameof(IsSeries1812))]
    [NotifyPropertyChangedFor(nameof(Capabilities))]
    [NotifyPropertyChangedFor(nameof(SupportsHiddenDirectory))]
    [NotifyPropertyChangedFor(nameof(MaxRelays))]
    [NotifyPropertyChangedFor(nameof(EntryCodeDigits))]
    public partial PortalMeReply? Me { get; set; }

    public string SystemFamily => SystemFamilies.Normalize(Me?.Gate?.SystemFamily);

    public bool IsSeries1812 => SystemFamilies.IsSeries1812(SystemFamily);

    public GateCapabilities Capabilities =>
        Me?.Gate?.Capabilities ?? new GateCapabilities { SystemFamily = SystemFamily };

    public bool SupportsHiddenDirectory => !IsSeries1812 && Capabilities.SupportsHiddenDirectory;

    public int MaxRelays =>
        IsSeries1812
            ? Math.Clamp(Capabilities.MaxRelays, 1, Series1812Helper.Series1812MaxRelays)
            : Math.Max(1, Capabilities.MaxRelays);

    public int EntryCodeDigits =>
        IsSeries1812
            ? (Capabilities.EntryCodeDigits > 0 ? Capabilities.EntryCodeDigits : Series1812Helper.Series1812AccessCodeDigits)
            : (Capabilities.EntryCodeDigits > 0 ? Capabilities.EntryCodeDigits : 4);

    private string? EffectiveLogoUrl =>
        !string.IsNullOrWhiteSpace(Me?.LogoUrl) ? Me!.LogoUrl : Me?.Gate?.LogoUrl;

    private string? EffectiveLogoDarkUrl =>
        !string.IsNullOrWhiteSpace(Me?.LogoDarkUrl) ? Me!.LogoDarkUrl : Me?.Gate?.LogoDarkUrl;

    private string? EffectiveBannerUrl =>
        !string.IsNullOrWhiteSpace(Me?.BannerUrl) ? Me!.BannerUrl : Me?.Gate?.BannerUrl;

    private string? EffectiveBannerDarkUrl =>
        !string.IsNullOrWhiteSpace(Me?.BannerDarkUrl) ? Me!.BannerDarkUrl : Me?.Gate?.BannerDarkUrl;

    public ResolvedBrandUri ResolveBrand(bool isDark) =>
        BrandHelper.ResolveBrandUri(
            _api.CurrentSessionIdentity.ServerUrl,
            BrandSurface.Compact,
            isDark,
            EffectiveLogoUrl,
            EffectiveLogoDarkUrl,
            EffectiveBannerUrl,
            EffectiveBannerDarkUrl,
            LogoMode);

    public Uri? LogoUri => ResolveBrand(isDark: false).Uri;

    public Uri? LogoDarkUri =>
        ServerUrlHelper.ResolveBrandingImageUri(_api.CurrentSessionIdentity.ServerUrl, EffectiveLogoDarkUrl);

    public Uri? BannerUri =>
        ServerUrlHelper.ResolveBrandingImageUri(_api.CurrentSessionIdentity.ServerUrl, EffectiveBannerUrl);

    public Uri? BannerDarkUri =>
        ServerUrlHelper.ResolveBrandingImageUri(_api.CurrentSessionIdentity.ServerUrl, EffectiveBannerDarkUrl);

    public string LogoMode
    {
        get
        {
            var top = Me?.LogoMode;
            var nested = Me?.Gate?.LogoMode;
            if (!string.IsNullOrWhiteSpace(top)
                && !string.Equals(top, "with_name", StringComparison.OrdinalIgnoreCase))
            {
                return top;
            }

            if (!string.IsNullOrWhiteSpace(nested))
            {
                return nested;
            }

            return string.IsNullOrWhiteSpace(top) ? "with_name" : top;
        }
    }

    public bool ShowLogo => LogoUri is not null;

    public bool ShowSiteName
    {
        get
        {
            var resolved = ResolveBrand(isDark: false);
            return BrandHelper.ShouldShowGateName(resolved.Uri is not null, resolved.IsBanner, LogoMode);
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGateOffline))]
    public partial PortalStatusReply Status { get; set; }

    /// <summary>Portal status <c>BusyReason</c> that means a Serial Bridge gate's bridge is offline.</summary>
    public const string OfflineBusyReason = "offline";

    /// <summary>Shown instead of the busy reason when the gate's bridge is offline.</summary>
    public const string GateOfflineText = "Gate offline";

    /// <summary>True when the gate's bridge is offline; Buzz Me In is disabled.</summary>
    public bool IsGateOffline =>
        string.Equals(Status?.BusyReason?.Trim(), OfflineBusyReason, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// False when the gate's connection type has no live relays (IM Server Modem): Buzz Me In is hidden and skipped.
    /// Either the gate capabilities or the portal status can turn it off.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveRelaysUnavailableNote))]
    public partial bool SupportsLiveRelays { get; set; } = true;

    public string LiveRelaysUnavailableNote =>
        SupportsLiveRelays ? string.Empty : "Buzz Me In is not available for this gate's connection type.";

    partial void OnMeChanged(PortalMeReply? value) => UpdateLiveRelaysSupport();

    partial void OnStatusChanged(PortalStatusReply value) => UpdateLiveRelaysSupport();

    private void UpdateLiveRelaysSupport()
    {
        var supported = (Status?.LiveRelaysSupported ?? true) && ConnTypeHelper.SupportsLiveRelays(Me?.Gate);
        if (!supported)
        {
            ViewModelSyncHelper.SafeReplace(_syncLock, Relays, Array.Empty<BuzzRelayLabelDto>());
        }

        SupportsLiveRelays = supported;
    }

    [ObservableProperty]
    public partial bool ShowSnapshots { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsRefreshing { get; set; }

    [ObservableProperty]
    public partial int? BuzzingRelay { get; set; }

    [ObservableProperty]
    public partial bool IsRerollBusy { get; set; }

    [ObservableProperty]
    public partial bool IsVisibilityBusy { get; set; }

    [ObservableProperty]
    public partial string? VisibilityStatusText { get; set; }

    [ObservableProperty]
    public partial bool IsRequestBusy { get; set; }

    [ObservableProperty]
    public partial bool IsPdfBusy { get; set; }

    [ObservableProperty]
    public partial string? BannerMessage { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public void InvalidateCache()
    {
        _loadedGatePhone = null;
        _loadedUnitCode = null;
        _loadedSession = default;
        _loadScope.CancelActive();
    }

    [RelayCommand]
    public Task LoadAsync(string? phone = null, CancellationToken ct = default)
    {
        ApplySession(_shell?.Session);

        if (!string.IsNullOrWhiteSpace(phone))
        {
            if (!string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
                SelectedUnitCode = null;
                _loadedGatePhone = null;
                _loadedUnitCode = null;
            }

            GatePhone = phone;
        }

        return LoadInternalAsync(initial: true, force: false, codeOverride: SelectedUnitCode, ct);
    }

    [RelayCommand]
    public Task RefreshAsync(CancellationToken ct = default) =>
        LoadInternalAsync(initial: false, force: true, codeOverride: SelectedUnitCode, ct);

    [RelayCommand]
    public async Task SelectUnitAsync(string? directoryCode, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(directoryCode)
            || string.Equals(directoryCode, SelectedUnitCode, StringComparison.Ordinal))
        {
            return;
        }

        SelectedUnitCode = directoryCode;
        BannerMessage = null;
        VisibilityStatusText = null;
        await LoadInternalAsync(initial: false, force: true, codeOverride: directoryCode, ct);
    }

    [RelayCommand]
    public async Task BuzzAsync(BuzzRelayLabelDto? relay, CancellationToken ct = default)
    {
        if (relay is null || !SupportsLiveRelays || IsGateOffline || BuzzingRelay is not null || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        BuzzingRelay = relay.Relay;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var response = await _api.PortalBuzzAsync(
                GatePhone,
                new BuzzRequest(relay.Relay, SelectedUnitCode),
                ct);

            var label = string.IsNullOrWhiteSpace(relay.Name) ? $"Relay {relay.Relay}" : relay.Name;
            BannerMessage = response.AlreadyOpen ? $"{label} is already open." : $"{label} opened.";

            if (response.CooldownSeconds is int cooldown)
            {
                Status = Status with { Available = true, CooldownSeconds = Math.Max(0, cooldown) };
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            BuzzingRelay = null;
        }
    }

    [RelayCommand]
    public async Task RerollCodeAsync(CancellationToken ct = default)
    {
        if (IsRerollBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsRerollBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reroll = await _api.PortalRerollCodeAsync(GatePhone, SelectedUnitCode, ct);
            BannerMessage = $"New entry code generated: {reroll.EntryCode}";
            await LoadInternalAsync(initial: false, force: true, codeOverride: SelectedUnitCode, ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsRerollBusy = false;
        }
    }

    public async Task SetDirectoryHiddenAsync(bool hidden, CancellationToken ct = default)
    {
        if (!SupportsHiddenDirectory || IsVisibilityBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsVisibilityBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.SetPortalVisibilityAsync(
                GatePhone,
                new PortalVisibilityRequest(hidden, SelectedUnitCode),
                ct);

            if (Me is not null)
            {
                Me = Me with { Unit = Me.Unit with { Hidden = reply.Hidden } };
            }

            var actionLabel = reply.Hidden ? "Hidden from directory" : "Shown in directory";
            var isSyncing = reply.SyncedToGate is { } synced
                && (synced.ValueKind == JsonValueKind.True
                    || (synced.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(synced.GetString())));

            if (isSyncing)
            {
                VisibilityStatusText = $"{actionLabel} — syncing to gate now.";
                BannerMessage = VisibilityStatusText;
            }
            else if (!string.IsNullOrWhiteSpace(reply.NextScheduledSend))
            {
                var nextLocal = TimestampFormatter.FormatLocalDateTime(reply.NextScheduledSend);
                var eta = string.IsNullOrWhiteSpace(nextLocal) ? reply.NextScheduledSend : nextLocal;
                VisibilityStatusText = $"{actionLabel} — saved (next scheduled sync: {eta}).";
                BannerMessage = VisibilityStatusText;
            }
            else
            {
                VisibilityStatusText = $"{actionLabel} — saved to working copy (pending sync to gate).";
                BannerMessage = VisibilityStatusText;
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsVisibilityBusy = false;
        }
    }

    public async Task ReportSuspiciousActivityAsync(
        TransactionRowDto row,
        string note,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(row.TxKey))
        {
            return;
        }

        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var request = new PortalReportRequest(
                txKey: row.TxKey,
                txSource: string.IsNullOrWhiteSpace(row.Source) ? "gate" : row.Source,
                note: note,
                code: SelectedUnitCode);

            await _api.ReportSuspiciousActivityAsync(GatePhone, request, ct);
            BannerMessage = "Activity reported to management.";
            await LoadInternalAsync(initial: false, force: true, codeOverride: SelectedUnitCode, ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public async Task CreateRequestAsync(
        string kind,
        string note,
        Dictionary<string, string>? payload = null,
        CancellationToken ct = default)
    {
        if (IsRequestBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsRequestBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var body = new CreateResidentRequestBody(kind, payload, note, SelectedUnitCode);
            await _api.CreatePortalRequestAsync(GatePhone, body, ct);
            BannerMessage = "Request submitted.";
            await LoadInternalAsync(initial: false, force: true, codeOverride: SelectedUnitCode, ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsRequestBusy = false;
        }
    }

    public async Task<byte[]?> DownloadInstructionsPdfAsync(CancellationToken ct = default)
    {
        if (IsPdfBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        IsPdfBusy = true;
        ErrorMessage = null;

        try
        {
            return await _api.DownloadPortalInstructionsPdfAsync(GatePhone, SelectedUnitCode, ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            IsPdfBusy = false;
        }
    }

    public void StartLiveUpdates()
    {
        if (string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        StopLiveUpdates();
        _sseCts = new CancellationTokenSource();
        var token = _sseCts.Token;
        var phone = GatePhone;

        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var update in _sseClient.StreamPortalEventsAsync(phone, token).ConfigureAwait(false))
                {
                    var latest = update;
                    ViewModelSyncHelper.PostToContext(_syncContext, () => Status = latest);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Expected on shutdown.
            }
        }, token);
    }

    public void StopLiveUpdates()
    {
        var cts = Interlocked.Exchange(ref _sseCts, null);
        if (cts is not null)
        {
            cts.Cancel();
            cts.Dispose();
        }
    }

    private async Task LoadInternalAsync(bool initial, bool force, string? codeOverride, CancellationToken ct)
    {
        var targetPhone = GatePhone;
        if (string.IsNullOrWhiteSpace(targetPhone))
        {
            return;
        }

        var session = _api.CurrentSessionIdentity;
        if (!force
            && string.Equals(_loadedGatePhone, targetPhone, StringComparison.Ordinal)
            && _loadedSession == session
            && (string.IsNullOrWhiteSpace(codeOverride)
                || string.Equals(_loadedUnitCode, codeOverride, StringComparison.Ordinal)))
        {
            return;
        }

        if (!string.Equals(_loadedGatePhone, targetPhone, StringComparison.Ordinal))
        {
            _loadedGatePhone = null;
            _loadedUnitCode = null;
        }

        var (loadCts, version) = _loadScope.Begin(ct);
        var loadToken = loadCts.Token;

        IsLoading = initial;
        IsRefreshing = !initial;
        ErrorMessage = null;

        try
        {
            var meTask = _api.GetPortalMeAsync(targetPhone, codeOverride, loadToken);
            var statusTask = SafeCallAsync(() => _api.GetPortalStatusAsync(targetPhone, loadToken), new PortalStatusReply(), loadToken);
            var requestsTask = SafeCallAsync<PortalRequestsReply?>(
                async () => await _api.GetPortalRequestsAsync(targetPhone, loadToken).ConfigureAwait(false),
                null,
                loadToken);

            Task<PortalActivityReply?> activityTask;
            PortalMeReply me;

            if (!string.IsNullOrWhiteSpace(codeOverride))
            {
                activityTask = SafeCallAsync<PortalActivityReply?>(
                    async () => await _api.GetPortalActivityAsync(targetPhone, codeOverride, loadToken).ConfigureAwait(false),
                    null,
                    loadToken);

                await Task.WhenAll(meTask, statusTask, requestsTask, activityTask);
                me = meTask.Result;
            }
            else
            {
                me = await meTask;
                var activeCode = me.Unit.DirectoryCode;
                activityTask = SafeCallAsync<PortalActivityReply?>(
                    async () => await _api.GetPortalActivityAsync(targetPhone, activeCode, loadToken).ConfigureAwait(false),
                    null,
                    loadToken);

                await Task.WhenAll(statusTask, requestsTask, activityTask);
            }

            if (loadToken.IsCancellationRequested || !_loadScope.IsCurrent(version))
            {
                return;
            }

            Me = me;
            SelectedUnitCode = me.Unit.DirectoryCode;
            Status = statusTask.Result;

            ViewModelSyncHelper.SafeReplace(_syncLock, Units, me.Units);
            var maxRelays = MaxRelays;
            var boundedRelays = SupportsLiveRelays
                ? me.Portal.BuzzRelayLabels
                    .Where(relay => relay.Relay >= 0 && relay.Relay < maxRelays)
                    .ToList()
                : [];
            ViewModelSyncHelper.SafeReplace(_syncLock, Relays, boundedRelays);
            ViewModelSyncHelper.SafeReplace(_syncLock, Cards, me.Unit.Cards);

            var activityReply = activityTask.Result;
            ShowSnapshots = activityReply?.ShowSnapshots == true;
            ViewModelSyncHelper.SafeReplace(_syncLock, Activity, activityReply?.Rows);

            var requestsReply = requestsTask.Result;
            ViewModelSyncHelper.SafeReplace(_syncLock, Requests, requestsReply?.Requests);

            _loadedGatePhone = targetPhone;
            _loadedUnitCode = me.Unit.DirectoryCode;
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
                _loadedUnitCode = null;
                ErrorMessage = ex.Message;
            }
        }
        finally
        {
            if (_loadScope.IsCurrent(version))
            {
                IsLoading = false;
                IsRefreshing = false;
            }

            _loadScope.End(loadCts);
        }
    }

    private static async Task<T> SafeCallAsync<T>(Func<Task<T>> action, T fallback, CancellationToken ct)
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
            return fallback;
        }
    }

    public void Dispose()
    {
        StopLiveUpdates();
        _loadScope.CancelActive();
    }
}
