using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CsvHelper;
using Doorking.Core.Auth;
using Doorking.Core.Domain;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

/// <summary>
/// Presentation row for a single visible gate relay (get-only class for WinUI XAML codegen compatibility).
/// </summary>
public sealed class RelayDisplayItem
{
    public RelayDisplayItem(
        int relay,
        string name,
        string state,
        string code,
        bool isTrackerCommandRelay,
        string trackerNote,
        bool isUnknown = false,
        string unknownDetail = "",
        bool canPulse = true)
    {
        Relay = relay;
        Name = name ?? string.Empty;
        State = state ?? string.Empty;
        Code = code ?? string.Empty;
        IsTrackerCommandRelay = isTrackerCommandRelay;
        TrackerNote = trackerNote ?? string.Empty;
        IsUnknown = isUnknown;
        UnknownDetail = unknownDetail ?? string.Empty;
        CanControl = !isTrackerCommandRelay && !isUnknown;
        CanPulse = canPulse && CanControl;
    }

    public int Relay { get; }

    public string Name { get; }

    public string State { get; }

    public string Code { get; }

    public bool IsTrackerCommandRelay { get; }

    public string TrackerNote { get; }

    public bool IsUnknown { get; }

    public string UnknownDetail { get; }

    public string? UnknownToolTip => IsUnknown && !string.IsNullOrWhiteSpace(UnknownDetail) ? UnknownDetail : null;

    public bool CanControl { get; }

    public bool CanPulse { get; }
}

public sealed partial class StaffGateViewModel : ObservableObject, IDisposable
{
    private readonly DoorkingApiClient _api;
    private readonly GateSseClient _sseClient;
    private readonly object _syncLock = new();
    private readonly SynchronizationContext? _syncContext;
    private readonly LoadCancellationScope _loadScope = new();
    private readonly LoadCancellationScope _olderTxScope = new();
    private CancellationTokenSource? _sseCts;
    private string? _loadedGatePhone;
    private (string? ServerUrl, string? Token) _loadedSession;

    public StaffGateViewModel(DoorkingApiClient api, GateSseClient sseClient)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _sseClient = sseClient ?? throw new ArgumentNullException(nameof(sseClient));
        _syncContext = SynchronizationContext.Current;

        GatePhone = string.Empty;
        SearchQuery = string.Empty;
        SelectedDirectoryFilter = "Resident";
        DirDigits = 3;
        PulledAt = string.Empty;
        SavedAt = string.Empty;
        RelaysCheckedAt = string.Empty;
    }

    public IReadOnlyList<T> Snapshot<T>(ObservableCollection<T> source) =>
        ViewModelSyncHelper.Snapshot(_syncLock, source);

    public ObservableCollection<ResidentRowDto> Residents { get; } = [];
    public ObservableCollection<ResidentRowDto> FilteredResidents { get; } = [];
    public ObservableCollection<ConflictViewDto> Conflicts { get; } = [];
    public ObservableCollection<CameraChannelDto> ConfiguredCameras { get; } = [];
    public ObservableCollection<TransactionRowDto> Transactions { get; } = [];
    public ObservableCollection<TransactionRowDto> VisibleTransactions { get; } = [];
    public ObservableCollection<RelayDto> Relays { get; } = [];
    public ObservableCollection<RelayDisplayItem> VisibleRelays { get; } = [];
    public ObservableCollection<RelayTimerDto> RelayTimers { get; } = [];

    [ObservableProperty]
    public partial GatePrefsDto? Prefs { get; set; }

    [ObservableProperty]
    public partial string GatePhone { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogoUri))]
    [NotifyPropertyChangedFor(nameof(ShowLogo))]
    [NotifyPropertyChangedFor(nameof(ShowSiteName))]
    public partial string? LogoUrl { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogoUri))]
    [NotifyPropertyChangedFor(nameof(ShowLogo))]
    [NotifyPropertyChangedFor(nameof(ShowSiteName))]
    public partial string? LogoDarkUrl { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogoUri))]
    [NotifyPropertyChangedFor(nameof(ShowLogo))]
    [NotifyPropertyChangedFor(nameof(ShowSiteName))]
    public partial string? BannerUrl { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogoUri))]
    [NotifyPropertyChangedFor(nameof(ShowLogo))]
    [NotifyPropertyChangedFor(nameof(ShowSiteName))]
    public partial string? BannerDarkUrl { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogoUri))]
    [NotifyPropertyChangedFor(nameof(ShowLogo))]
    [NotifyPropertyChangedFor(nameof(ShowSiteName))]
    public partial string LogoMode { get; set; } = "with_name";

    public ResolvedBrandUri ResolveBrand(bool isDark) =>
        BrandHelper.ResolveBrandUri(
            _api.CurrentSessionIdentity.ServerUrl,
            BrandSurface.Compact,
            isDark,
            LogoUrl,
            LogoDarkUrl,
            BannerUrl,
            BannerDarkUrl,
            LogoMode);

    public Uri? LogoUri => ResolveBrand(isDark: false).Uri;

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
    [NotifyPropertyChangedFor(nameof(IsSeries1812))]
    [NotifyPropertyChangedFor(nameof(IsManualRelayRefreshOnly))]
    [NotifyPropertyChangedFor(nameof(ShouldAutoRefreshRelays))]
    [NotifyPropertyChangedFor(nameof(SupportsTracker))]
    [NotifyPropertyChangedFor(nameof(SupportsElevators))]
    [NotifyPropertyChangedFor(nameof(ShowElevators))]
    [NotifyPropertyChangedFor(nameof(SupportsApb))]
    [NotifyPropertyChangedFor(nameof(SupportsAreaCodes))]
    [NotifyPropertyChangedFor(nameof(SupportsDirDigits))]
    [NotifyPropertyChangedFor(nameof(SupportsHiddenDirectory))]
    [NotifyPropertyChangedFor(nameof(WritesEnabled))]
    [NotifyPropertyChangedFor(nameof(WritesDisabledNote))]
    [NotifyPropertyChangedFor(nameof(CanConfirmSend))]
    [NotifyPropertyChangedFor(nameof(RelayStatusModeNote))]
    [NotifyPropertyChangedFor(nameof(LiveRelaysUnavailableNote))]
    [NotifyPropertyChangedFor(nameof(MaxRelays))]
    [NotifyPropertyChangedFor(nameof(EntryCodeDigits))]
    public partial string SystemFamily { get; set; } = SystemFamilies.Series30;

    [ObservableProperty]
    public partial BoardInfoDto? BoardInfo { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SupportsTracker))]
    [NotifyPropertyChangedFor(nameof(SupportsElevators))]
    [NotifyPropertyChangedFor(nameof(ShowElevators))]
    [NotifyPropertyChangedFor(nameof(SupportsApb))]
    [NotifyPropertyChangedFor(nameof(SupportsAreaCodes))]
    [NotifyPropertyChangedFor(nameof(SupportsDirDigits))]
    [NotifyPropertyChangedFor(nameof(SupportsHiddenDirectory))]
    [NotifyPropertyChangedFor(nameof(SupportsCards))]
    [NotifyPropertyChangedFor(nameof(SupportsSecurityLevels))]
    [NotifyPropertyChangedFor(nameof(WritesEnabled))]
    [NotifyPropertyChangedFor(nameof(WritesDisabledNote))]
    [NotifyPropertyChangedFor(nameof(CanConfirmSend))]
    [NotifyPropertyChangedFor(nameof(LiveRelaysUnavailableNote))]
    [NotifyPropertyChangedFor(nameof(MaxRelays))]
    [NotifyPropertyChangedFor(nameof(EntryCodeDigits))]
    public partial GateCapabilities Capabilities { get; set; } = new();

    [ObservableProperty]
    public partial IReadOnlyList<int>? OpenableRelays { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveRelaysUnavailableNote))]
    [NotifyPropertyChangedFor(nameof(IsManualRelayRefreshOnly))]
    [NotifyPropertyChangedFor(nameof(ShouldAutoRefreshRelays))]
    [NotifyPropertyChangedFor(nameof(RelayStatusModeNote))]
    public partial string ConnType { get; set; } = ConnTypes.DksCellular;

    /// <summary>False for client-initiated connection types (Local RS-232 / Web Serial): server pulls, sends, and live relays are disabled.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ServerInitiatedUnavailableNote))]
    [NotifyPropertyChangedFor(nameof(LiveRelaysUnavailableNote))]
    [NotifyPropertyChangedFor(nameof(ShouldAutoRefreshRelays))]
    public partial bool SupportsServerInitiated { get; set; } = true;

    /// <summary>False for connection types without live relays (IM Server Modem, Local RS-232): relay reads and changes are skipped.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveRelaysUnavailableNote))]
    [NotifyPropertyChangedFor(nameof(ShouldAutoRefreshRelays))]
    public partial bool SupportsLiveRelays { get; set; } = true;

    /// <summary>True when sends move the full board image (DKS Data over IP, DKS VoIP Voice + Data).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullImageSyncNote))]
    public partial bool UsesFullImageSync { get; set; }

    public bool IsSeries1812 => SystemFamilies.IsSeries1812(SystemFamily);

    public bool IsManualRelayRefreshOnly =>
        IsSeries1812 && string.Equals(ConnType, ConnTypes.NetworkTcp, StringComparison.OrdinalIgnoreCase);

    public bool ShouldAutoRefreshRelays => SupportsLiveRelays && !IsManualRelayRefreshOnly;

    public bool SupportsTracker => !IsSeries1812 && Capabilities.SupportsTracker;

    public bool SupportsElevators => !IsSeries1812 && Capabilities.SupportsElevators;

    public bool SupportsApb => !IsSeries1812 && Capabilities.SupportsApb;

    public bool SupportsAreaCodes => !IsSeries1812 && Capabilities.SupportsAreaCodes;

    public bool SupportsDirDigits => !IsSeries1812 && Capabilities.SupportsDirDigits;

    public bool SupportsHiddenDirectory => !IsSeries1812 && Capabilities.SupportsHiddenDirectory;

    public bool SupportsCards => Capabilities.SupportsCards;

    public bool SupportsSecurityLevels => Capabilities.SupportsSecurityLevels;

    public bool WritesEnabled => !IsSeries1812 || Capabilities.WritesEnabled;

    public int MaxRelays =>
        IsSeries1812
            ? Math.Clamp(Capabilities.MaxRelays, 1, Series1812Helper.Series1812MaxRelays)
            : Math.Max(1, Capabilities.MaxRelays);

    public int EntryCodeDigits =>
        IsSeries1812
            ? (Capabilities.EntryCodeDigits > 0 ? Capabilities.EntryCodeDigits : Series1812Helper.Series1812AccessCodeDigits)
            : (Capabilities.EntryCodeDigits > 0 ? Capabilities.EntryCodeDigits : 4);

    public string WritesDisabledNote =>
        WritesEnabled ? string.Empty : "Sending to this 1812 gate is currently disabled.";

    public string RelayStatusModeNote =>
        IsManualRelayRefreshOnly ? Series1812Helper.TcpEmailPauseNote : string.Empty;

    public string ServerInitiatedUnavailableNote =>
        SupportsServerInitiated ? string.Empty : ConnTypeHelper.LocalSerialSyncNote;

    public string LiveRelaysUnavailableNote =>
        SupportsLiveRelays
            ? string.Empty
            : ConnTypeHelper.GetLiveRelaysUnavailableNote(ConnType, SystemFamily, Capabilities.LiveRelaysReason);

    public string FullImageSyncNote => UsesFullImageSync ? ConnTypeHelper.GetFullImageSyncNote(SystemFamily) : string.Empty;

    // Applies the gate's connection type and board-family capabilities, clearing stale relay state on gate, family, or connection change.
    public void ApplyGateConnection(GateInfoDto? gate)
    {
        var previousFamily = SystemFamily;
        var previousConnType = ConnType;
        var nextPhone = gate?.PhoneNumber;
        var nextFamily = SystemFamilies.Normalize(gate?.SystemFamily);
        var nextConnType = ConnTypeHelper.Normalize(gate?.ConnType);
        var gateChanged = (!string.IsNullOrWhiteSpace(nextPhone)
                && !string.Equals(GatePhone, nextPhone, StringComparison.Ordinal))
            || !string.Equals(previousFamily, nextFamily, StringComparison.Ordinal)
            || !string.Equals(previousConnType, nextConnType, StringComparison.Ordinal);

        SystemFamily = nextFamily;
        BoardInfo = gate?.BoardInfo;
        Capabilities = gate?.Capabilities ?? new GateCapabilities { SystemFamily = SystemFamily };
        OpenableRelays = gate?.OpenableRelays;
        ConnType = nextConnType;
        SupportsServerInitiated = ConnTypeHelper.SupportsServerInitiated(gate);
        SupportsLiveRelays = SupportsServerInitiated && ConnTypeHelper.SupportsLiveRelays(gate);
        UsesFullImageSync = ConnTypeHelper.UsesFullImageSync(gate);
        if (!SupportsServerInitiated)
        {
            SendPreview = null;
        }

        if (!SupportsLiveRelays || gateChanged)
        {
            RelaysCheckedAt = string.Empty;
            ViewModelSyncHelper.SafeReplace(_syncLock, Relays, Array.Empty<RelayDto>());
            ViewModelSyncHelper.SafeReplace(_syncLock, VisibleRelays, Array.Empty<RelayDisplayItem>());
            ViewModelSyncHelper.SafeReplace(_syncLock, RelayTimers, Array.Empty<RelayTimerDto>());
        }

        if (!SupportsLiveRelays)
        {
            return;
        }

        RebuildVisibleRelays();
    }

    public void ApplyGateBranding(GateInfoDto? gate) =>
        ApplyGateBranding(
            gate?.LogoUrl,
            gate?.LogoDarkUrl,
            gate?.BannerUrl,
            gate?.BannerDarkUrl,
            gate?.LogoMode);

    public void ApplyGateBranding(string? logoUrl, string? logoMode) =>
        ApplyGateBranding(logoUrl, LogoDarkUrl, BannerUrl, BannerDarkUrl, logoMode);

    public void ApplyGateBranding(
        string? logoUrl,
        string? logoDarkUrl,
        string? bannerUrl,
        string? bannerDarkUrl,
        string? logoMode)
    {
        LogoUrl = logoUrl;
        LogoDarkUrl = logoDarkUrl;
        BannerUrl = bannerUrl;
        BannerDarkUrl = bannerDarkUrl;
        LogoMode = string.IsNullOrWhiteSpace(logoMode) ? "with_name" : logoMode;
    }

    [ObservableProperty]
    public partial string SearchQuery { get; set; }

    [ObservableProperty]
    public partial string SelectedDirectoryFilter { get; set; }

    [ObservableProperty]
    public partial int ResidentCount { get; set; }

    [ObservableProperty]
    public partial int VendorCount { get; set; }

    [ObservableProperty]
    public partial bool ShowEmptySlots { get; set; }

    [ObservableProperty]
    public partial int DirDigits { get; set; }

    [ObservableProperty]
    public partial bool HasWorkingCopyEdits { get; set; }

    [ObservableProperty]
    public partial string PulledAt { get; set; }

    [ObservableProperty]
    public partial string SavedAt { get; set; }

    [ObservableProperty]
    public partial long? TxNextBefore { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLinkOffline))]
    [NotifyPropertyChangedFor(nameof(LinkOfflineNote))]
    public partial JobDto? CurrentJob { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BridgeUnsafeWarning))]
    [NotifyPropertyChangedFor(nameof(CanConfirmSend))]
    public partial SendPreviewDto? SendPreview { get; set; }

    /// <summary>Warning shown in the Send preview when a Serial Bridge cannot send a board section safely; empty otherwise.</summary>
    public string BridgeUnsafeWarning =>
        string.IsNullOrWhiteSpace(SendPreview?.BridgeUnsafeSection)
            ? string.Empty
            : $"The bridge cannot safely send the \"{SendPreview!.BridgeUnsafeSection!.Trim()}\" section of the board image, so this send is blocked.";

    /// <summary>False when the Send preview is blocked by a Serial Bridge unsafe section or disabled 1812 writes.</summary>
    public bool CanConfirmSend =>
        WritesEnabled && SendPreview is not null && string.IsNullOrWhiteSpace(SendPreview.BridgeUnsafeSection);

    /// <summary>True when the current job could not reach the gate because its Serial Bridge is offline.</summary>
    public bool IsLinkOffline => CurrentJob?.LinkOffline == true;

    public string LinkOfflineNote =>
        IsLinkOffline ? "Bridge device is offline. Pulls, sends, and live relays are unavailable until it reconnects." : string.Empty;

    [ObservableProperty]
    public partial string RelaysCheckedAt { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsRefreshing { get; set; }

    [ObservableProperty]
    public partial bool IsLoadingOlderTransactions { get; set; }

    [ObservableProperty]
    public partial bool IsRelaysBusy { get; set; }

    [ObservableProperty]
    public partial bool IsSendPreviewBusy { get; set; }

    [ObservableProperty]
    public partial bool IsEditBusy { get; set; }

    [ObservableProperty]
    public partial string? BannerMessage { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public bool ShowElevators => SupportsElevators && (Prefs?.Features?.Elevators ?? true);

    public bool IsTrackerEnabled => SupportsTracker && Prefs?.Tracker?.Enabled == true;

    public bool IsTracker1Enabled => Prefs?.Tracker is { Enabled: true, Tracker1: true };

    public bool IsTracker2Enabled => Prefs?.Tracker is { Enabled: true, Tracker2: true };

    partial void OnSearchQueryChanged(string value) => ApplyResidentFilter();

    partial void OnSelectedDirectoryFilterChanged(string value) => ApplyResidentFilter();

    partial void OnShowEmptySlotsChanged(bool value) => ApplyResidentFilter();

    partial void OnPrefsChanged(GatePrefsDto? value)
    {
        RebuildVisibleRelays();
        OnPropertyChanged(nameof(ShowElevators));
        OnPropertyChanged(nameof(IsTrackerEnabled));
        OnPropertyChanged(nameof(IsTracker1Enabled));
        OnPropertyChanged(nameof(IsTracker2Enabled));
    }

    public static bool IsVisibleDirectoryRow(ResidentRowDto row)
    {
        ArgumentNullException.ThrowIfNull(row);

        var code = (row.DirectoryCode ?? string.Empty).Trim();
        if (code.Length > 0 && code.All(static ch => ch == '0'))
        {
            return false;
        }

        var hasAnyContent = !string.IsNullOrWhiteSpace(row.Name)
            || !string.IsNullOrWhiteSpace(row.Phone)
            || !string.IsNullOrWhiteSpace(row.EntryCode)
            || !string.IsNullOrWhiteSpace(row.DevType)
            || !string.IsNullOrWhiteSpace(row.DeviceNumber)
            || (row.Cards is { Count: > 0 });

        return hasAnyContent;
    }

    public void InvalidateCache()
    {
        _loadedGatePhone = null;
        _loadedSession = default;
        _loadScope.CancelActive();
        _olderTxScope.CancelActive();
    }

    [RelayCommand]
    public Task LoadAsync(string? phone = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(phone))
        {
            GatePhone = phone;
        }

        return LoadInternalAsync(initial: true, force: false, ct);
    }

    [RelayCommand]
    public Task RefreshAsync(CancellationToken ct = default) => LoadInternalAsync(initial: false, force: true, ct);

    [RelayCommand]
    public async Task LoadOlderTransactionsAsync(CancellationToken ct = default)
    {
        if (IsLoadingOlderTransactions || TxNextBefore is null || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        var targetPhone = GatePhone;
        var nextBefore = TxNextBefore;
        var (loadCts, version) = _olderTxScope.Begin(ct);
        var loadToken = loadCts.Token;

        IsLoadingOlderTransactions = true;
        ErrorMessage = null;

        try
        {
            var page = await _api.GetTransactionsAsync(targetPhone, nextBefore, loadToken);
            if (loadToken.IsCancellationRequested || !_olderTxScope.IsCurrent(version))
            {
                return;
            }

            var txPage = page.Transactions;
            TxNextBefore = txPage?.Next;

            if (txPage is not null)
            {
                var combined = new List<TransactionRowDto>(Transactions.Count + txPage.Rows.Count);
                combined.AddRange(Snapshot(Transactions));
                combined.AddRange(txPage.Rows);

                var visible = combined.Count > 0
                    ? await Task.Run(() => TransactionHelper.HidePortalHoldNoise(combined), loadToken)
                    : [];

                if (loadToken.IsCancellationRequested || !_olderTxScope.IsCurrent(version))
                {
                    return;
                }

                ViewModelSyncHelper.SafeAddRange(_syncLock, Transactions, txPage.Rows);
                ViewModelSyncHelper.SafeReplace(_syncLock, VisibleTransactions, visible);
            }
        }
        catch (OperationCanceledException) when (loadToken.IsCancellationRequested)
        {
            // Superseded by a newer load or cancelled by caller.
        }
        catch (Exception ex)
        {
            if (_olderTxScope.IsCurrent(version))
            {
                ErrorMessage = ex.Message;
            }
        }
        finally
        {
            if (_olderTxScope.IsCurrent(version))
            {
                IsLoadingOlderTransactions = false;
            }

            _olderTxScope.End(loadCts);
        }
    }

    public async Task AddResidentAsync(ResidentEditRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsEditBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsEditBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.AddResidentAsync(GatePhone, request, ct);
            BannerMessage = string.Equals(request.Type, "Vendor", StringComparison.OrdinalIgnoreCase)
                ? "Vendor added to working copy."
                : "Resident added to working copy.";
            await RefreshResidentsAsync(ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsEditBusy = false;
        }
    }

    public async Task UpdateResidentAsync(
        string directoryCode,
        ResidentEditRequest request,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryCode);
        ArgumentNullException.ThrowIfNull(request);
        if (IsEditBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsEditBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.UpdateResidentAsync(GatePhone, directoryCode, request, ct);
            BannerMessage = $"Updated #{directoryCode} in working copy.";
            await RefreshResidentsAsync(ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsEditBusy = false;
        }
    }

    [RelayCommand]
    public async Task DeleteResidentAsync(string? directoryCode, CancellationToken ct = default)
    {
        if (IsEditBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(directoryCode))
        {
            return;
        }

        IsEditBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.DeleteResidentAsync(GatePhone, directoryCode, ct);
            BannerMessage = $"Removed #{directoryCode} from working copy.";
            await RefreshResidentsAsync(ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsEditBusy = false;
        }
    }

    public async Task<BulkResidentsReply?> BulkResidentsAsync(
        string action,
        IReadOnlyList<string> codes,
        int? securityLevel = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentNullException.ThrowIfNull(codes);

        if (IsEditBusy || string.IsNullOrWhiteSpace(GatePhone) || codes.Count == 0)
        {
            return null;
        }

        if (IsSeries1812 && string.Equals(action, "setSecurityLevel", StringComparison.OrdinalIgnoreCase))
        {
            ErrorMessage = "Security levels are not supported on 1812 gates.";
            return null;
        }

        IsEditBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.BulkResidentsAsync(
                GatePhone,
                new BulkResidentsRequest(action, codes, securityLevel),
                ct);
            var affected = reply.Count > 0 ? reply.Count : Math.Max(reply.Updated, reply.Deleted);
            BannerMessage = string.Equals(action, "delete", StringComparison.OrdinalIgnoreCase)
                ? $"Deleted {affected} entry(ies) from working copy."
                : $"Updated {affected} entry(ies) in working copy.";
            await RefreshResidentsAsync(ct);
            return reply;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            IsEditBusy = false;
        }
    }

    // Toggles Series-30 Tracker expansion relay groups; no-ops on 1812 boards.
    public async Task ToggleTrackerExpansionAsync(int trackerIndex, bool enabled, CancellationToken ct = default)
    {
        if (!SupportsTracker || IsSeries1812 || IsRelaysBusy || string.IsNullOrWhiteSpace(GatePhone) || trackerIndex is not (1 or 2))
        {
            return;
        }

        IsRelaysBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var relayNum = trackerIndex == 1 ? 1 : 2;
            var timeKey = $"relay{relayNum}Time";
            var currentTracker = Prefs?.Tracker ?? new GateTrackerDto { Enabled = true };

            var settingsReply = await SafeCallAsync(() => _api.GetSettingsAsync(GatePhone, ct), ct);
            var timeField = settingsReply?.Fields.FirstOrDefault(f => string.Equals(f.Key, timeKey, StringComparison.Ordinal));
            var currentTime = timeField?.Value ?? string.Empty;

            var prevTime = trackerIndex == 1 ? currentTracker.PrevTime1 : currentTracker.PrevTime2;
            var nextPrev = enabled
                ? (!string.IsNullOrWhiteSpace(currentTime) && currentTime != "0" ? currentTime : prevTime)
                : null;
            var desiredTime = enabled ? "0" : prevTime;

            if (timeField is not null && desiredTime is not null && !string.Equals(desiredTime, currentTime, StringComparison.Ordinal))
            {
                await _api.SaveSettingsAsync(
                    GatePhone,
                    new Dictionary<string, string>(StringComparer.Ordinal) { [timeKey] = desiredTime },
                    ct);
            }

            var nextTracker = trackerIndex == 1
                ? currentTracker with { Tracker1 = enabled, PrevTime1 = nextPrev }
                : currentTracker with { Tracker2 = enabled, PrevTime2 = nextPrev };

            Prefs = await _api.UpdatePrefsAsync(
                GatePhone,
                new GatePrefsUpdate { Tracker = nextTracker },
                ct);

            BannerMessage = enabled
                ? $"Tracker {trackerIndex} enabled. Relay {relayNum} strike time set to 00 in working copy; Send to update the gate."
                : desiredTime is not null
                    ? $"Tracker {trackerIndex} disabled. Relay {relayNum} strike time restored to {desiredTime} in working copy."
                    : $"Tracker {trackerIndex} disabled.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsRelaysBusy = false;
        }
    }

    [RelayCommand]
    public async Task StartPullAsync(string? what, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(what))
        {
            return;
        }

        if (!SupportsServerInitiated && !string.Equals(what, "snapshots", StringComparison.OrdinalIgnoreCase))
        {
            BannerMessage = null;
            ErrorMessage = ConnTypeHelper.LocalSerialSyncNote;
            return;
        }

        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.StartPullAsync(GatePhone, what, ct);
            BannerMessage = $"Started pulling {what} from gate.";
            CurrentJob = await _api.GetJobAsync(GatePhone, ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    public async Task LoadSendPreviewAsync(CancellationToken ct = default)
    {
        if (!SupportsServerInitiated || IsSendPreviewBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            if (!SupportsServerInitiated)
            {
                ErrorMessage = ConnTypeHelper.LocalSerialSyncNote;
            }

            return;
        }

        IsSendPreviewBusy = true;
        ErrorMessage = null;

        try
        {
            SendPreview = await _api.PreviewSendAsync(GatePhone, ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsSendPreviewBusy = false;
        }
    }

    [RelayCommand]
    public async Task ConfirmSendAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        if (!SupportsServerInitiated)
        {
            SendPreview = null;
            BannerMessage = null;
            ErrorMessage = ConnTypeHelper.LocalSerialSyncNote;
            return;
        }

        if (!WritesEnabled)
        {
            BannerMessage = null;
            ErrorMessage = WritesDisabledNote;
            return;
        }

        if (!string.IsNullOrWhiteSpace(SendPreview?.BridgeUnsafeSection))
        {
            BannerMessage = null;
            ErrorMessage = BridgeUnsafeWarning;
            return;
        }

        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.StartSendAsync(GatePhone, ct);
            SendPreview = null;
            BannerMessage = "Sending changes to gate.";
            CurrentJob = await _api.GetJobAsync(GatePhone, ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    public async Task ResetWorkingCopyAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.ResetWorkingCopyAsync(GatePhone, ct);
            SendPreview = null;
            BannerMessage = "Working copy reset to last gate pull.";
            await RefreshResidentsAsync(ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    public async Task RefreshRelaysAsync(CancellationToken ct = default)
    {
        if (!SupportsLiveRelays || IsRelaysBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsRelaysBusy = true;
        ErrorMessage = null;

        try
        {
            var reply = await _api.GetRelaysAsync(GatePhone, ct);
            ApplyRelaysReply(reply);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsRelaysBusy = false;
        }
    }

    public async Task SetRelayAsync(
        int relay,
        bool active,
        int? holdMinutes = null,
        CancellationToken ct = default)
    {
        if (!SupportsLiveRelays || IsRelaysBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsRelaysBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.SetRelayAsync(
                GatePhone,
                new SetRelayRequest(relay, active, holdMinutes),
                ct);
            ApplyRelaysReply(reply);
            var label = GetRelayDisplayName(relay);
            BannerMessage = active ? $"{label} held open." : $"{label} released.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsRelaysBusy = false;
        }
    }

    [RelayCommand]
    public async Task CancelRelayTimerAsync(int relay, CancellationToken ct = default)
    {
        if (!SupportsLiveRelays || IsRelaysBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsRelaysBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.CancelRelayTimerAsync(GatePhone, relay, ct);
            ViewModelSyncHelper.SafeReplace(_syncLock, RelayTimers, reply.Timers);

            BannerMessage = $"Auto-release timer cancelled for {GetRelayDisplayName(relay)}.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsRelaysBusy = false;
        }
    }

    public IReadOnlyList<int> GetOpenableRelays() =>
        RelayHelper.GetOpenableRelays(OpenableRelays, Prefs?.Tracker, SystemFamily);

    public string GetRelayDisplayName(int relay)
    {
        string? fallbackName = null;
        var relaysSnapshot = Snapshot(Relays);
        foreach (var item in relaysSnapshot)
        {
            if (item.Relay == relay)
            {
                fallbackName = item.Name;
                break;
            }
        }

        return RelayHelper.GetRelayLabel(relay, Prefs?.RelayLabels, fallbackName);
    }

    public string GetCardDeviceName(string cardNumber) =>
        DeviceAssociationHelper.GetDeviceName(Prefs?.DeviceAssociation, cardNumber);

    public async Task SaveResidentNoteAsync(
        string directoryCode,
        string note,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryCode);
        if (IsEditBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsEditBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.SaveResidentNoteAsync(GatePhone, directoryCode, note ?? string.Empty, ct);
            BannerMessage = string.IsNullOrWhiteSpace(note)
                ? $"Cleared note for #{directoryCode}."
                : $"Saved note for #{directoryCode}.";
            await RefreshResidentsAsync(ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsEditBusy = false;
        }
    }

    public IReadOnlyList<TransactionRowDto> GetRecentTransactionsForResident(
        string directoryCode,
        int maxCount = 25)
    {
        if (string.IsNullOrWhiteSpace(directoryCode) || maxCount <= 0)
        {
            return [];
        }

        var target = directoryCode.Trim();
        var targetNormalized = NormalizeDirectoryCode(target);
        var txSnapshot = Snapshot(VisibleTransactions);
        var result = new List<TransactionRowDto>(Math.Min(maxCount, txSnapshot.Count));

        foreach (var tx in txSnapshot)
        {
            var txCode = (tx.DirectoryCode ?? string.Empty).Trim();
            if (txCode.Length == 0)
            {
                continue;
            }

            if (string.Equals(txCode, target, StringComparison.OrdinalIgnoreCase)
                || string.Equals(NormalizeDirectoryCode(txCode), targetNormalized, StringComparison.OrdinalIgnoreCase))
            {
                result.Add(tx);
                if (result.Count >= maxCount)
                {
                    break;
                }
            }
        }

        return result;
    }

    public async Task<string> SuggestEntryCodeAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(GatePhone))
        {
            throw new InvalidOperationException("No active gate is selected.");
        }

        var reply = await _api.SuggestEntryCodeAsync(GatePhone, ct: ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(reply.Code))
        {
            return reply.Code;
        }

        if (reply.Codes is { Count: > 0 } && !string.IsNullOrWhiteSpace(reply.Codes[0]))
        {
            return reply.Codes[0];
        }

        throw new InvalidOperationException("Server did not return an entry code suggestion.");
    }

    public async Task DecideConflictAsync(
        ConflictViewDto? conflict,
        string choice,
        CancellationToken ct = default)
    {
        if (IsEditBusy
            || conflict is null
            || string.IsNullOrWhiteSpace(GatePhone)
            || string.IsNullOrWhiteSpace(choice))
        {
            return;
        }

        IsEditBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.DecideConflictAsync(
                GatePhone,
                new ConflictDecisionRequest(conflict.Kind, conflict.Key, choice),
                ct);
            BannerMessage = string.Equals(choice, "gate", StringComparison.OrdinalIgnoreCase)
                ? $"Accepted gate value for {conflict.Label}."
                : $"Kept working copy value for {conflict.Label}.";
            await RefreshResidentsAsync(ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsEditBusy = false;
        }
    }

    public async Task<ResidentImportReply?> ImportResidentsCsvAsync(
        string csvText,
        string mode = "merge",
        CancellationToken ct = default)
    {
        if (IsEditBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        ErrorMessage = null;
        BannerMessage = null;

        var parsedRows = CsvResidentImporter.Parse(csvText, IsSeries1812);
        if (parsedRows.Count == 0)
        {
            ErrorMessage = "No valid resident rows found in CSV.";
            return null;
        }

        IsEditBusy = true;
        try
        {
            var reply = await _api.ImportResidentsAsync(
                GatePhone,
                new ResidentImportRequest(parsedRows, mode),
                ct);
            BannerMessage = $"Imported {reply.Added} added, {reply.Updated} updated.";
            await RefreshResidentsAsync(ct);
            return reply;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            IsEditBusy = false;
        }
    }

    public string ExportResidentsCsv() => CsvResidentExporter.Export(Snapshot(Residents), IsSeries1812);

    public string ExportTransactionsCsv(IEnumerable<TransactionRowDto> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var options = new CsvWriterOptions
        {
            FormatProvider = CultureInfo.InvariantCulture,
            NewLine = "\n",
        };
        using var csv = CsvWriter.Create(writer, options);

        csv.WriteHeader(
        [
            "Date",
            "Time",
            "Event Type",
            "Number",
            "Name",
            "Access",
            "Relay",
            "APB",
            "Directory Code",
        ]);

        foreach (var row in rows)
        {
            csv.WriteField(CsvResidentExporter.SanitizeFormulaCell(row.Date));
            csv.WriteField(CsvResidentExporter.SanitizeFormulaCell(row.Time));
            csv.WriteField(CsvResidentExporter.SanitizeFormulaCell(
                string.Equals(row.Source, "portal", StringComparison.OrdinalIgnoreCase)
                    ? "Portal Open"
                    : row.EventType));
            csv.WriteField(CsvResidentExporter.SanitizeFormulaCell(row.Number));
            csv.WriteField(CsvResidentExporter.SanitizeFormulaCell(row.Name));
            csv.WriteField(CsvResidentExporter.SanitizeFormulaCell(row.Access));
            csv.WriteField(CsvResidentExporter.SanitizeFormulaCell(row.Relay));
            csv.WriteField(CsvResidentExporter.SanitizeFormulaCell(row.Apb));
            csv.WriteField(CsvResidentExporter.SanitizeFormulaCell(row.DirectoryCode));
            csv.EndRecord();
        }

        csv.Flush();
        return writer.ToString();
    }

    public async Task<byte[]?> DownloadResidentInstructionsPdfAsync(
        InstructionsPdfRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        ErrorMessage = null;
        try
        {
            return await _api.DownloadResidentInstructionsPdfAsync(GatePhone, request, ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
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
                await foreach (var ev in _sseClient.StreamGateEventsAsync(phone, token).ConfigureAwait(false))
                {
                    if (ev is GateStreamEvent.JobUpdate jobUpdate)
                    {
                        var job = jobUpdate.Job;
                        ViewModelSyncHelper.PostToContext(_syncContext, () => CurrentJob = job);
                    }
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

    private async Task LoadInternalAsync(bool initial, bool force, CancellationToken ct)
    {
        var targetPhone = GatePhone;
        if (string.IsNullOrWhiteSpace(targetPhone))
        {
            return;
        }

        var session = _api.CurrentSessionIdentity;
        if (!force
            && string.Equals(_loadedGatePhone, targetPhone, StringComparison.Ordinal)
            && _loadedSession == session)
        {
            return;
        }

        if (!string.Equals(_loadedGatePhone, targetPhone, StringComparison.Ordinal))
        {
            _loadedGatePhone = null;
        }

        _olderTxScope.CancelActive();
        var (loadCts, version) = _loadScope.Begin(ct);
        var loadToken = loadCts.Token;

        IsLoading = initial;
        IsRefreshing = !initial;
        ErrorMessage = null;

        try
        {
            var residentsTask = SafeCallAsync(() => _api.GetResidentsAsync(targetPhone, loadToken), loadToken);
            var txTask = SafeCallAsync(() => _api.GetTransactionsAsync(targetPhone, null, loadToken), loadToken);
            var jobTask = SafeCallAsync(() => _api.GetJobAsync(targetPhone, loadToken), loadToken);
            var camerasTask = SafeCallAsync(() => _api.GetCamerasAsync(targetPhone, loadToken), loadToken);
            var prefsTask = SafeCallAsync(() => _api.GetPrefsAsync(targetPhone, loadToken), loadToken);

            await Task.WhenAll(residentsTask, txTask, jobTask, camerasTask, prefsTask);

            if (loadToken.IsCancellationRequested || !_loadScope.IsCurrent(version))
            {
                return;
            }

            var residentsReply = residentsTask.Result;
            var txPage = txTask.Result?.Transactions;

            var capturedQuery = (SearchQuery ?? string.Empty).Trim();
            var capturedFilter = (SelectedDirectoryFilter ?? "Resident").Trim();
            var capturedShowEmpty = ShowEmptySlots;

            (int ResidentCount, int VendorCount, List<ResidentRowDto> Matched)? precomputedResidents = null;
            IReadOnlyList<TransactionRowDto>? precomputedVisibleTx = null;

            var hasResidentWork = residentsReply is { Rows.Count: > 0 };
            var hasTxWork = txPage is { Rows.Count: > 0 };
            if (hasResidentWork || hasTxWork)
            {
                await Task.Run(() =>
                {
                    if (hasResidentWork)
                    {
                        precomputedResidents = ComputeResidentFilter(
                            residentsReply!.Rows,
                            capturedQuery,
                            capturedFilter,
                            capturedShowEmpty);
                    }

                    if (hasTxWork)
                    {
                        precomputedVisibleTx = TransactionHelper.HidePortalHoldNoise(txPage!.Rows);
                    }
                }, loadToken);

                if (loadToken.IsCancellationRequested || !_loadScope.IsCurrent(version))
                {
                    return;
                }
            }

            if (prefsTask.Result is not null)
            {
                Prefs = prefsTask.Result;
            }
            else if (initial)
            {
                Prefs = null;
            }

            if (residentsReply is not null)
            {
                var filterUnchanged = string.Equals((SearchQuery ?? string.Empty).Trim(), capturedQuery, StringComparison.Ordinal)
                    && string.Equals((SelectedDirectoryFilter ?? "Resident").Trim(), capturedFilter, StringComparison.Ordinal)
                    && ShowEmptySlots == capturedShowEmpty;
                ApplyResidentsReply(residentsReply, filterUnchanged ? precomputedResidents : null);
            }

            if (txPage is not null)
            {
                TxNextBefore = txPage.Next;
                ViewModelSyncHelper.SafeReplace(_syncLock, Transactions, txPage.Rows);
                ViewModelSyncHelper.SafeReplace(
                    _syncLock,
                    VisibleTransactions,
                    precomputedVisibleTx ?? Array.Empty<TransactionRowDto>());
            }

            ViewModelSyncHelper.SafeReplace(_syncLock, ConfiguredCameras, camerasTask.Result?.Settings?.Channels);

            CurrentJob = jobTask.Result;
            _loadedGatePhone = targetPhone;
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

    private async Task RefreshResidentsAsync(CancellationToken ct)
    {
        var reply = await _api.GetResidentsAsync(GatePhone, ct);
        var capturedQuery = (SearchQuery ?? string.Empty).Trim();
        var capturedFilter = (SelectedDirectoryFilter ?? "Resident").Trim();
        var capturedShowEmpty = ShowEmptySlots;

        (int ResidentCount, int VendorCount, List<ResidentRowDto> Matched)? precomputed = null;
        if (reply.Rows.Count > 0)
        {
            precomputed = await Task.Run(
                () => ComputeResidentFilter(reply.Rows, capturedQuery, capturedFilter, capturedShowEmpty),
                ct);
        }

        var filterUnchanged = string.Equals((SearchQuery ?? string.Empty).Trim(), capturedQuery, StringComparison.Ordinal)
            && string.Equals((SelectedDirectoryFilter ?? "Resident").Trim(), capturedFilter, StringComparison.Ordinal)
            && ShowEmptySlots == capturedShowEmpty;
        ApplyResidentsReply(reply, filterUnchanged ? precomputed : null);
    }

    private void ApplyResidentsReply(
        ResidentsReply reply,
        (int ResidentCount, int VendorCount, List<ResidentRowDto> Matched)? precomputed = null)
    {
        DirDigits = reply.DirDigits;
        HasWorkingCopyEdits = reply.Cache.Edited;
        PulledAt = reply.Pulled;
        SavedAt = reply.Saved;

        ViewModelSyncHelper.SafeReplace(_syncLock, Residents, reply.Rows);
        ViewModelSyncHelper.SafeReplace(_syncLock, Conflicts, reply.Cache.Conflicts);

        if (precomputed is var (residentCount, vendorCount, matched))
        {
            ResidentCount = residentCount;
            VendorCount = vendorCount;
            ViewModelSyncHelper.SafeReplace(_syncLock, FilteredResidents, matched);
        }
        else
        {
            ApplyResidentFilter();
        }
    }

    private void ApplyResidentFilter()
    {
        var query = (SearchQuery ?? string.Empty).Trim();
        var filter = (SelectedDirectoryFilter ?? "Resident").Trim();
        var residentsSnapshot = Snapshot(Residents);
        var (residentCount, vendorCount, matched) = ComputeResidentFilter(
            residentsSnapshot,
            query,
            filter,
            ShowEmptySlots);

        ResidentCount = residentCount;
        VendorCount = vendorCount;
        ViewModelSyncHelper.SafeReplace(_syncLock, FilteredResidents, matched);
    }

    private static (int ResidentCount, int VendorCount, List<ResidentRowDto> Matched) ComputeResidentFilter(
        IReadOnlyList<ResidentRowDto> residents,
        string query,
        string filter,
        bool showEmptySlots)
    {
        var residentCount = 0;
        var vendorCount = 0;
        var matched = new List<ResidentRowDto>(residents.Count);

        var isAll = string.Equals(filter, "All", StringComparison.OrdinalIgnoreCase);
        var isVendorFilter = string.Equals(filter, "Vendor", StringComparison.OrdinalIgnoreCase);

        foreach (var row in residents)
        {
            if (!showEmptySlots && !IsVisibleDirectoryRow(row))
            {
                continue;
            }

            var isVendor = string.Equals(row.Type, "Vendor", StringComparison.OrdinalIgnoreCase);
            if (isVendor)
            {
                vendorCount++;
            }
            else
            {
                residentCount++;
            }

            var matchesType = isAll || (isVendorFilter ? isVendor : !isVendor);
            if (!matchesType)
            {
                continue;
            }

            if (query.Length == 0
                || (row.Name?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                || (row.DirectoryCode?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                || (row.Phone?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                || (row.EntryCode?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                || (row.Note?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                || (row.DevType?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                || (row.DeviceNumber?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                || (row.DeviceOnly == true && "device".Contains(query, StringComparison.OrdinalIgnoreCase))
                || (row.Cards?.Any(c => c.Contains(query, StringComparison.OrdinalIgnoreCase)) == true))
            {
                matched.Add(row);
            }
        }

        return (residentCount, vendorCount, matched);
    }

    private void RebuildVisibleTransactions()
    {
        var filtered = TransactionHelper.HidePortalHoldNoise(Snapshot(Transactions));
        ViewModelSyncHelper.SafeReplace(_syncLock, VisibleTransactions, filtered);
    }

    private void ApplyRelaysReply(RelaysReply reply)
    {
        RelaysCheckedAt = reply.CheckedAt;

        ViewModelSyncHelper.SafeReplace(_syncLock, Relays, reply.Relays);
        RebuildVisibleRelays();
        ViewModelSyncHelper.SafeReplace(_syncLock, RelayTimers, reply.Timers);
    }

    private void RebuildVisibleRelays()
    {
        var relaysSnapshot = Snapshot(Relays);
        if (relaysSnapshot.Count == 0)
        {
            ViewModelSyncHelper.SafeReplace(_syncLock, VisibleRelays, Array.Empty<RelayDisplayItem>());
            return;
        }

        var tracker = Prefs?.Tracker;
        var labels = Prefs?.RelayLabels;
        var is1812 = IsSeries1812;
        var allowedOrder = RelayHelper.GetTrackerRelays(tracker, SystemFamily);
        var byRelay = new Dictionary<int, RelayDto>(relaysSnapshot.Count);
        foreach (var relay in relaysSnapshot)
        {
            byRelay[relay.Relay] = relay;
        }

        var items = new List<RelayDisplayItem>(allowedOrder.Count);
        foreach (var relayIndex in allowedOrder)
        {
            if (!byRelay.TryGetValue(relayIndex, out var dto))
            {
                continue;
            }

            var isCommand = RelayHelper.IsTrackerCommandRelay(relayIndex, tracker, SystemFamily);
            var isUnknown = is1812 && Series1812Helper.IsUnknownRelay(dto.Code);
            var state = isUnknown ? Series1812Helper.UnknownRelayCommErrorLabel : dto.State;
            var unknownDetail = isUnknown ? Series1812Helper.UnknownRelayCommErrorDetail : string.Empty;
            items.Add(new RelayDisplayItem(
                relay: dto.Relay,
                name: RelayHelper.GetRelayLabel(dto.Relay, labels, dto.Name),
                state: state,
                code: dto.Code,
                isTrackerCommandRelay: isCommand,
                trackerNote: RelayHelper.GetTrackerCommandNote(relayIndex, tracker, SystemFamily),
                isUnknown: isUnknown,
                unknownDetail: unknownDetail,
                canPulse: !is1812));
        }

        ViewModelSyncHelper.SafeReplace(_syncLock, VisibleRelays, items);
    }

    private static string NormalizeDirectoryCode(string code)
    {
        var trimmed = code.TrimStart('0');
        return trimmed.Length == 0 ? "0" : trimmed;
    }

    private static async Task<T?> SafeCallAsync<T>(Func<Task<T>> action, CancellationToken ct)
        where T : class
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
            return null;
        }
    }

    public void Dispose()
    {
        StopLiveUpdates();
        _loadScope.CancelActive();
        _olderTxScope.CancelActive();
    }
}
