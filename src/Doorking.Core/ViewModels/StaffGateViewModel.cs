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

public sealed record OutOfBandConflictKey(string GatePhone, string? StartedAt, string? FinishedAt);

public sealed partial class StaffGateViewModel : ObservableObject, IDisposable
{
    private readonly DoorkingApiClient _api;
    private readonly GateSseClient _sseClient;
    private readonly GateResourceRegistry _resources;
    private readonly object _syncLock = new();
    private readonly SynchronizationContext? _syncContext;
    private readonly LoadCancellationScope _loadScope = new();
    private readonly LoadCancellationScope _olderTxScope = new();
    private CancellationTokenSource? _sseCts;
    private string? _loadedGatePhone;
    private (string? ServerUrl, string? Token) _loadedSession;

    public StaffGateViewModel(DoorkingApiClient api, GateSseClient sseClient, GateResourceRegistry? resources = null)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _sseClient = sseClient ?? throw new ArgumentNullException(nameof(sseClient));
        _resources = resources ?? new GateResourceRegistry(api);
        _activeResources = _resources.ForGate(string.Empty);
        _syncContext = SynchronizationContext.Current;
        AttachResourceEvents();

        GatePhone = string.Empty;
        SearchQuery = string.Empty;
        SelectedDirectoryFilter = "Resident";
        DirDigits = 3;
        PulledAt = string.Empty;
        SavedAt = string.Empty;
        RelaysCheckedAt = string.Empty;
    }

    private GateResources _activeResources;
    private bool _resourcesAttached;
    private string? _displayedPrefsRevision;

    public GateResources Resources => _activeResources;

    /// <summary>Subscribes to the shared gate resource registry and active gate preferences snapshots.</summary>
    public void AttachResourceEvents()
    {
        _resources.Cleared -= OnResourcesCleared;
        _resources.Cleared += OnResourcesCleared;
        _resourcesAttached = true;
        AttachResources(_resources.ForGate(GatePhone));

        if (_activeResources.Prefs.Snapshot is { } currentPrefs)
        {
            ApplyPrefsSnapshot(currentPrefs);
        }
    }

    /// <summary>Unsubscribes from the shared gate resource registry and active gate preferences.</summary>
    public void DetachResourceEvents()
    {
        _resourcesAttached = false;
        _resources.Cleared -= OnResourcesCleared;
        _activeResources.Prefs.BaselineChanged -= OnPrefsBaselineChanged;
    }

    private void OnResourcesCleared(object? sender, EventArgs e) =>
        ViewModelSyncHelper.PostToContext(_syncContext, () =>
        {
            _displayedPrefsRevision = null;
            AttachResources(_resources.ForGate(GatePhone));
            Prefs = null;
        });

    private void AttachResources(GateResources next)
    {
        _activeResources.Prefs.BaselineChanged -= OnPrefsBaselineChanged;
        _activeResources = next;
        if (_resourcesAttached)
        {
            _activeResources.Prefs.BaselineChanged += OnPrefsBaselineChanged;
        }
    }

    private void OnPrefsBaselineChanged(ResourceSnapshot<GatePrefsDto> snapshot) =>
        ViewModelSyncHelper.PostToContext(_syncContext, () => ApplyPrefsSnapshot(snapshot));

    private void ApplyPrefsSnapshot(ResourceSnapshot<GatePrefsDto> snapshot)
    {
        _displayedPrefsRevision = snapshot.Revision;
        Prefs = snapshot.Data;
    }

    partial void OnGatePhoneChanged(string value)
    {
        _displayedPrefsRevision = null;
        AttachResources(_resources.ForGate(value));
        if (_activeResources.Prefs.Snapshot is { } currentPrefs)
        {
            ApplyPrefsSnapshot(currentPrefs);
        }
        else
        {
            Prefs = null;
        }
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
    [NotifyPropertyChangedFor(nameof(OutOfBandConflict))]
    [NotifyPropertyChangedFor(nameof(CanLoadOlderTransactions))]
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
    public partial string SystemFamily { get; set; } = string.Empty;

    [ObservableProperty]
    public partial BoardInfoDto? BoardInfo { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveRelaysUnavailableNote))]
    public partial string? BoardRevision { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsManualRelayRefreshOnly))]
    [NotifyPropertyChangedFor(nameof(ShouldAutoRefreshRelays))]
    [NotifyPropertyChangedFor(nameof(RelayStatusModeNote))]
    [NotifyPropertyChangedFor(nameof(SupportsTracker))]
    [NotifyPropertyChangedFor(nameof(SupportsElevators))]
    [NotifyPropertyChangedFor(nameof(ShowElevators))]
    [NotifyPropertyChangedFor(nameof(SupportsApb))]
    [NotifyPropertyChangedFor(nameof(SupportsAreaCodes))]
    [NotifyPropertyChangedFor(nameof(SupportsDirDigits))]
    [NotifyPropertyChangedFor(nameof(SupportsHiddenDirectory))]
    [NotifyPropertyChangedFor(nameof(SupportsCards))]
    [NotifyPropertyChangedFor(nameof(SupportsSecurityLevels))]
    [NotifyPropertyChangedFor(nameof(SupportsDeviceTypes))]
    [NotifyPropertyChangedFor(nameof(SupportsResidentTimeZones))]
    [NotifyPropertyChangedFor(nameof(WritesEnabled))]
    [NotifyPropertyChangedFor(nameof(WritesDisabledNote))]
    [NotifyPropertyChangedFor(nameof(CanConfirmSend))]
    [NotifyPropertyChangedFor(nameof(LiveRelaysUnavailableNote))]
    [NotifyPropertyChangedFor(nameof(MaxRelays))]
    [NotifyPropertyChangedFor(nameof(EntryCodeDigits))]
    public partial GateCapabilities Capabilities { get; set; } = GateCapabilities.EmptyRestricted;

    [ObservableProperty]
    public partial IReadOnlyList<int> OpenableRelays { get; set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveRelaysUnavailableNote))]
    [NotifyPropertyChangedFor(nameof(ShouldAutoRefreshRelays))]
    public partial string ConnType { get; set; } = ConnTypes.DksCellular;

    /// <summary>False for client-initiated connection types (Local RS-232 / Web Serial): server pulls, sends, and live relays are disabled.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ServerInitiatedUnavailableNote))]
    [NotifyPropertyChangedFor(nameof(LiveRelaysUnavailableNote))]
    [NotifyPropertyChangedFor(nameof(ShouldAutoRefreshRelays))]
    public partial bool SupportsServerInitiated { get; set; }

    /// <summary>False for connection types without live relays (IM Server Modem, Local RS-232): relay reads and changes are skipped.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveRelaysUnavailableNote))]
    [NotifyPropertyChangedFor(nameof(ShouldAutoRefreshRelays))]
    public partial bool SupportsLiveRelays { get; set; }

    /// <summary>True when sends move the full board image (DKS Data over IP, DKS VoIP Voice + Data).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullImageSyncNote))]
    public partial bool UsesFullImageSync { get; set; }

    public bool IsSeries1812 => SystemFamilies.IsSeries1812(SystemFamily);

    public bool IsManualRelayRefreshOnly => Capabilities.ManualRelayRefreshOnly;

    public bool ShouldAutoRefreshRelays => SupportsLiveRelays && !IsManualRelayRefreshOnly;

    public bool SupportsTracker => Capabilities.SupportsTracker;

    public bool SupportsElevators => Capabilities.SupportsElevators;

    public bool SupportsApb => Capabilities.SupportsApb;

    public bool SupportsAreaCodes => Capabilities.SupportsAreaCodes;

    public bool SupportsDirDigits => Capabilities.SupportsDirDigits;

    public bool SupportsHiddenDirectory => Capabilities.SupportsHiddenDirectory;

    public bool SupportsCards => Capabilities.SupportsCards;

    public bool SupportsSecurityLevels => Capabilities.SupportsSecurityLevels;

    public bool SupportsDeviceTypes => Capabilities.SupportsDeviceTypes;

    public bool SupportsResidentTimeZones => Capabilities.SupportsResidentTimeZones;

    public bool WritesEnabled => Capabilities.WritesEnabled;

    public int MaxRelays => Capabilities.MaxRelays;

    public int EntryCodeDigits =>
        IsSeries1812
            ? (Capabilities.EntryCodeDigits > 0 ? Capabilities.EntryCodeDigits : Series1812Helper.Series1812AccessCodeDigits)
            : (Capabilities.EntryCodeDigits > 0 ? Capabilities.EntryCodeDigits : 4);

    public string WritesDisabledNote =>
        WritesEnabled ? string.Empty : "Sending to this gate is currently disabled.";

    public string RelayStatusModeNote =>
        IsManualRelayRefreshOnly ? Series1812Helper.TcpEmailPauseNote : string.Empty;

    public string ServerInitiatedUnavailableNote =>
        SupportsServerInitiated ? string.Empty : ConnTypeHelper.LocalSerialSyncNote;

    public string LiveRelaysUnavailableNote =>
        SupportsLiveRelays
            ? string.Empty
            : ConnTypeHelper.GetLiveRelaysUnavailableNote(
                ConnType,
                SystemFamily,
                Capabilities.LiveRelaysReason,
                BoardRevision,
                Capabilities.LiveRelaysMessage);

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

        IsAdmin = string.Equals(gate?.Role, "admin", StringComparison.OrdinalIgnoreCase);
        DkCloudEnabled = gate?.DkCloudEnabled == true;
        SystemFamily = nextFamily;
        BoardInfo = gate?.BoardInfo;
        BoardRevision = gate?.BoardRevision;
        Capabilities = gate?.Capabilities ?? GateCapabilities.EmptyRestricted;
        OpenableRelays = gate?.OpenableRelays ?? [];
        ConnType = nextConnType;
        SupportsServerInitiated = Capabilities.ServerInitiated;
        SupportsLiveRelays = Capabilities.LiveRelays;
        UsesFullImageSync = Capabilities.FullImageSync;
        if (!SupportsServerInitiated || gateChanged)
        {
            InvalidateSendPreview();
        }

        if (gateChanged)
        {
            Interlocked.Increment(ref _workingCopyPublishVersion);
            Interlocked.Increment(ref _jobPublishVersion);
            _lastTerminalJobKey = null;
            CurrentJob = null;
            HasWorkingCopy = false;
            HasWorkingCopyEdits = false;
            PortalReconcilePending = false;
            NonBinaryPending = false;
            ViewModelSyncHelper.SafeReplace(_syncLock, Conflicts, Array.Empty<ConflictViewDto>());
            OnPropertyChanged(nameof(CanOfferSend));
            OnPropertyChanged(nameof(CanResetWorkingCopy));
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
    [NotifyPropertyChangedFor(nameof(CanResetWorkingCopy))]
    public partial bool HasWorkingCopy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsentOrPendingChanges))]
    [NotifyPropertyChangedFor(nameof(CanOfferSend))]
    [NotifyPropertyChangedFor(nameof(CanResetWorkingCopy))]
    public partial bool HasWorkingCopyEdits { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsentOrPendingChanges))]
    [NotifyPropertyChangedFor(nameof(CanOfferSend))]
    public partial bool PortalReconcilePending { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsentOrPendingChanges))]
    [NotifyPropertyChangedFor(nameof(CanOfferSend))]
    public partial bool NonBinaryPending { get; set; }

    public bool HasUnsentOrPendingChanges =>
        HasWorkingCopyEdits || PortalReconcilePending || NonBinaryPending;

    public bool CanOfferSend =>
        DkCloudHelper.CanOfferSend(
            HasWorkingCopyEdits,
            PortalReconcilePending,
            NonBinaryPending,
            Conflicts.Count);

    public bool CanResetWorkingCopy =>
        DkCloudHelper.CanOfferReset(HasWorkingCopy, HasWorkingCopyEdits, Conflicts.Count);

    [ObservableProperty]
    public partial string PulledAt { get; set; }

    [ObservableProperty]
    public partial string SavedAt { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadOlderTransactions))]
    public partial long? TxNextBefore { get; set; }

    public bool CanLoadOlderTransactions =>
        !IsLoading
        && !IsRefreshing
        && !IsLoadingOlderTransactions
        && TxNextBefore is not null
        && !string.IsNullOrWhiteSpace(GatePhone);

    private int _sendPreviewRequestVersion;
    private int _workingCopyPublishVersion;
    private int _jobPublishVersion;
    private int _txListGeneration;
    private long _gateEventVersion;
    private long _sendPreviewGateEventVersion;
    private string? _lastTerminalJobKey;
    private bool _suppressTerminalJobRefresh;

    public event EventHandler? GateInfoRefreshRequested;

    public event EventHandler<GateEventPayload>? GateEventApplied;

    public bool DkCloudEnabled { get; private set; }

    public long GateEventVersion => Volatile.Read(ref _gateEventVersion);

    public long SendPreviewGateEventVersion => _sendPreviewGateEventVersion;

    public void HandleGateEvent(GateEventPayload payload, bool isInitialOnConnect)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var nextConnType = ConnTypeHelper.Normalize(payload.ConnType);
        var nextCaps = payload.Capabilities ?? GateCapabilities.EmptyRestricted;
        var differs = !string.Equals(ConnType, nextConnType, StringComparison.Ordinal)
            || DkCloudEnabled != payload.DkCloudEnabled
            || !Equals(Capabilities, nextCaps);

        if (isInitialOnConnect && !differs)
        {
            return;
        }

        Interlocked.Increment(ref _gateEventVersion);
        InvalidateSendPreview();

        if (differs)
        {
            ConnType = nextConnType;
            DkCloudEnabled = payload.DkCloudEnabled;
            Capabilities = nextCaps;
            SupportsServerInitiated = nextCaps.ServerInitiated;
            SupportsLiveRelays = nextCaps.LiveRelays;
            UsesFullImageSync = nextCaps.FullImageSync;
            if (SupportsLiveRelays)
            {
                RebuildVisibleRelays();
            }
        }

        GateEventApplied?.Invoke(this, payload);
        GateInfoRefreshRequested?.Invoke(this, EventArgs.Empty);
    }

    private JobRecoveryView? _jobRecoveryView;
    private SendDialogFenceState? _sendFenceState;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CloudRecoveryBannerTitle))]
    [NotifyPropertyChangedFor(nameof(CloudRecoveryInstruction))]
    [NotifyPropertyChangedFor(nameof(CanCloudRetry))]
    [NotifyPropertyChangedFor(nameof(IsCloudRetryDisabled))]
    [NotifyPropertyChangedFor(nameof(CanCloudCheckPull))]
    [NotifyPropertyChangedFor(nameof(IsCloudCheckPullDisabled))]
    [NotifyPropertyChangedFor(nameof(CanCloudOverwrite))]
    [NotifyPropertyChangedFor(nameof(CloudOverwriteConflict))]
    [NotifyPropertyChangedFor(nameof(HasCloudRecoveryBanner))]
    [NotifyPropertyChangedFor(nameof(ActiveJobFenceUntil))]
    public partial bool IsAdmin { get; set; }

    partial void OnIsAdminChanged(bool value) =>
        _jobRecoveryView = DkCloudHelper.ResolveJobRecovery(CurrentJob, value);

    private void InvalidateSendPreview()
    {
        Interlocked.Increment(ref _sendPreviewRequestVersion);
        SendPreview = null;
        IsSendPreviewBusy = false;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLinkOffline))]
    [NotifyPropertyChangedFor(nameof(LinkOfflineNote))]
    [NotifyPropertyChangedFor(nameof(JobTitle))]
    [NotifyPropertyChangedFor(nameof(CloudRecoveryBannerTitle))]
    [NotifyPropertyChangedFor(nameof(IsStoppedBeforeSend))]
    [NotifyPropertyChangedFor(nameof(IsOutOfBandConflict))]
    [NotifyPropertyChangedFor(nameof(OutOfBandConflict))]
    [NotifyPropertyChangedFor(nameof(OutOfBandErrorMessage))]
    [NotifyPropertyChangedFor(nameof(CloudConflicts))]
    [NotifyPropertyChangedFor(nameof(HasCloudConflicts))]
    [NotifyPropertyChangedFor(nameof(HasCloudRecoveryBanner))]
    [NotifyPropertyChangedFor(nameof(CanCloudRetry))]
    [NotifyPropertyChangedFor(nameof(IsCloudRetryDisabled))]
    [NotifyPropertyChangedFor(nameof(CanCloudRepairInPortal))]
    [NotifyPropertyChangedFor(nameof(CanCloudCheckPull))]
    [NotifyPropertyChangedFor(nameof(IsCloudCheckPullDisabled))]
    [NotifyPropertyChangedFor(nameof(CanCloudOverwrite))]
    [NotifyPropertyChangedFor(nameof(CloudOverwriteConflict))]
    [NotifyPropertyChangedFor(nameof(CloudRecoveryErrorMessage))]
    [NotifyPropertyChangedFor(nameof(CloudRecoveryInstruction))]
    [NotifyPropertyChangedFor(nameof(ActiveJobFenceUntil))]
    public partial JobDto? CurrentJob { get; set; }

    private static bool IsValidDiffHash(string? value)
    {
        if (value is null || value.Length != 64)
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (!Uri.IsHexDigit(ch))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsTerminalJob(JobDto? job) =>
        job is not null
        && !string.Equals(job.State, "running", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(job.State, "idle", StringComparison.OrdinalIgnoreCase);

    private static string TerminalJobKey(string phone, JobDto job) =>
        $"{phone}|{job.State}|{job.StartedAt}|{job.FinishedAt}|{job.ErrorCode}|{job.SendResult}|{job.AccountFenceUntil}";

    public void ApplyJobEvent(JobDto job)
    {
        Interlocked.Increment(ref _jobPublishVersion);
        CurrentJob = job;
    }

    /// <summary>Re-evaluates job and send-preview account fences against <paramref name="now"/> without re-fetching.</summary>
    public void RefreshFenceState(DateTimeOffset? now = null)
    {
        var effectiveNow = now ?? DateTimeOffset.UtcNow;
        _jobRecoveryView = DkCloudHelper.ResolveJobRecovery(CurrentJob, IsAdmin, effectiveNow);
        _sendFenceState = SendPreview is null ? null : DkCloudHelper.ResolveSendDialogFence(SendPreview, effectiveNow);

        OnPropertyChanged(nameof(JobTitle));
        OnPropertyChanged(nameof(CloudRecoveryBannerTitle));
        OnPropertyChanged(nameof(IsStoppedBeforeSend));
        OnPropertyChanged(nameof(CloudConflicts));
        OnPropertyChanged(nameof(HasCloudConflicts));
        OnPropertyChanged(nameof(HasCloudRecoveryBanner));
        OnPropertyChanged(nameof(CloudRecoveryErrorMessage));
        OnPropertyChanged(nameof(CloudRecoveryInstruction));
        OnPropertyChanged(nameof(CanCloudRetry));
        OnPropertyChanged(nameof(IsCloudRetryDisabled));
        OnPropertyChanged(nameof(CanCloudRepairInPortal));
        OnPropertyChanged(nameof(CanCloudCheckPull));
        OnPropertyChanged(nameof(IsCloudCheckPullDisabled));
        OnPropertyChanged(nameof(CanCloudOverwrite));
        OnPropertyChanged(nameof(CloudOverwriteConflict));
        OnPropertyChanged(nameof(ActiveJobFenceUntil));
        OnPropertyChanged(nameof(ActivePreviewFenceUntil));
        OnPropertyChanged(nameof(PreviewFenceNotice));
        OnPropertyChanged(nameof(CheckGateFirstNotice));
        OnPropertyChanged(nameof(SendBlockers));
        OnPropertyChanged(nameof(HasSendBlockers));
        OnPropertyChanged(nameof(CanConfirmSend));
    }

    partial void OnCurrentJobChanged(JobDto? oldValue, JobDto? newValue)
    {
        _jobRecoveryView = DkCloudHelper.ResolveJobRecovery(newValue, IsAdmin);

        if (!IsTerminalJob(newValue) || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        if (_suppressTerminalJobRefresh)
        {
            return;
        }

        var key = TerminalJobKey(GatePhone, newValue!);
        if (string.Equals(_lastTerminalJobKey, key, StringComparison.Ordinal))
        {
            return;
        }

        _lastTerminalJobKey = key;
        // Gate-info refresh is driven by the SSE `gate` event; finished jobs refresh working-copy state.
        _ = RefreshWorkingCopyStateAsync();
    }

    public bool IsOutOfBandConflict =>
        string.Equals(CurrentJob?.State, "failed", StringComparison.OrdinalIgnoreCase)
        && string.Equals(CurrentJob?.ErrorCode, JobErrorCodes.BoardChangedOutOfBand, StringComparison.Ordinal);

    public OutOfBandConflictKey? OutOfBandConflict =>
        IsOutOfBandConflict && !string.IsNullOrWhiteSpace(GatePhone)
            ? new OutOfBandConflictKey(GatePhone, CurrentJob?.StartedAt, CurrentJob?.FinishedAt)
            : null;

    public string? OutOfBandErrorMessage =>
        IsOutOfBandConflict
            ? (string.IsNullOrWhiteSpace(CurrentJob?.Error)
                ? "The gate was changed outside this app. Pull fresh data before sending."
                : CurrentJob!.Error)
            : null;

    public string JobTitle =>
        CurrentJob is null
            ? string.Empty
            : DkCloudHelper.FormatJobTitle(CurrentJob.What, CurrentJob.State, CurrentJob.SendResult);

    public string CloudRecoveryBannerTitle =>
        CurrentJob?.SendResult is JobSendResults.EarlierSendArrivedChangesLeft or JobSendResults.StoppedBeforeSend
            ? JobTitle
            : "DK Cloud send needs attention";

    public bool IsStoppedBeforeSend =>
        CurrentJob is not null
        && string.Equals(CurrentJob.State, "failed", StringComparison.OrdinalIgnoreCase)
        && !IsOutOfBandConflict
        && _jobRecoveryView is null
        && CurrentJob.SendResult == JobSendResults.StoppedBeforeSend;

    public IReadOnlyList<CloudConflictItemDto> CloudConflicts =>
        _jobRecoveryView?.Conflicts ?? [];

    public bool HasCloudConflicts => CloudConflicts.Count > 0;

    public bool HasCloudRecoveryBanner => _jobRecoveryView is not null || IsStoppedBeforeSend;

    public string CloudRecoveryInstruction => _jobRecoveryView?.Instruction ?? string.Empty;

    public bool CanCloudRetry => _jobRecoveryView?.ShowRetry == true;

    public bool IsCloudRetryDisabled => _jobRecoveryView?.RetryDisabled == true;

    public bool CanCloudRepairInPortal => _jobRecoveryView?.ShowPortalLink == true;

    public bool CanCloudCheckPull => _jobRecoveryView?.ShowPull == true;

    public bool IsCloudCheckPullDisabled => _jobRecoveryView?.PullDisabled == true;

    public bool CanCloudOverwrite => _jobRecoveryView?.ShowOverwrite == true;

    public DateTimeOffset? ActiveJobFenceUntil => _jobRecoveryView?.ActiveFenceUntil;

    public OutOfBandConflictKey? CloudOverwriteConflict =>
        CanCloudOverwrite && !string.IsNullOrWhiteSpace(GatePhone)
            ? new OutOfBandConflictKey(GatePhone, CurrentJob?.StartedAt, CurrentJob?.FinishedAt)
            : null;

    public string CloudRecoveryErrorMessage =>
        _jobRecoveryView is not null || IsStoppedBeforeSend
            ? (CurrentJob?.Error ?? string.Empty)
            : string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BridgeUnsafeWarning))]
    [NotifyPropertyChangedFor(nameof(SendBlockers))]
    [NotifyPropertyChangedFor(nameof(HasSendBlockers))]
    [NotifyPropertyChangedFor(nameof(HasClockWarning))]
    [NotifyPropertyChangedFor(nameof(ClockWarningNote))]
    [NotifyPropertyChangedFor(nameof(CheckGateFirstNotice))]
    [NotifyPropertyChangedFor(nameof(ActivePreviewFenceUntil))]
    [NotifyPropertyChangedFor(nameof(PreviewFenceNotice))]
    [NotifyPropertyChangedFor(nameof(CanConfirmSend))]
    public partial SendPreviewDto? SendPreview { get; set; }

    partial void OnSendPreviewChanged(SendPreviewDto? value) =>
        _sendFenceState = value is null ? null : DkCloudHelper.ResolveSendDialogFence(value);

    public DateTimeOffset? ActivePreviewFenceUntil => _sendFenceState?.ActiveFenceUntil;

    public string PreviewFenceNotice =>
        _sendFenceState?.FenceLabel is { } label
            ? DkCloudHelper.AccountFenceMessage(label)
            : string.Empty;

    public string CheckGateFirstNotice =>
        SendPreview?.CheckGateFirst == true ? DkCloudHelper.CheckGateFirstBannerText : string.Empty;

    public IReadOnlyList<SendBlockerDto> SendBlockers => _sendFenceState?.SendBlockers ?? [];

    public bool HasSendBlockers => SendBlockers.Count > 0;

    public bool HasClockWarning => SendPreview?.ClockWarning == true;

    public string ClockWarningNote =>
        HasClockWarning ? DkCloudHelper.SendSummaryCopy(SendPreview?.CheckGateFirst == true).ClockWarning : string.Empty;

    /// <summary>Warning shown in the Send preview when a Serial Bridge cannot send a board section safely; empty otherwise.</summary>
    public string BridgeUnsafeWarning =>
        string.IsNullOrWhiteSpace(SendPreview?.BridgeUnsafeSection)
            ? string.Empty
            : $"The bridge cannot safely send the \"{SendPreview!.BridgeUnsafeSection!.Trim()}\" section of the board image, so this send is blocked.";

    /// <summary>False when the Send preview is blocked by a Serial Bridge unsafe section, send blockers, an active account fence, or disabled writes.</summary>
    public bool CanConfirmSend =>
        WritesEnabled
        && SendPreview is not null
        && _sendFenceState is { ActionDisabled: false };

    /// <summary>True when the current job could not reach the gate because its Serial Bridge is offline.</summary>
    public bool IsLinkOffline => CurrentJob?.LinkOffline == true;

    public string LinkOfflineNote =>
        IsLinkOffline ? "Bridge device is offline. Pulls, sends, and live relays are unavailable until it reconnects." : string.Empty;

    [ObservableProperty]
    public partial string RelaysCheckedAt { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadOlderTransactions))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadOlderTransactions))]
    public partial bool IsRefreshing { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadOlderTransactions))]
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

    partial void OnOpenableRelaysChanged(IReadOnlyList<int> value) => RebuildVisibleRelays();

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
        IsLoading = false;
        IsRefreshing = false;
        IsLoadingOlderTransactions = false;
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
        if (!CanLoadOlderTransactions)
        {
            return;
        }

        var targetPhone = GatePhone;
        var nextBefore = TxNextBefore;
        var txListGeneration = Volatile.Read(ref _txListGeneration);
        var (loadCts, version) = _olderTxScope.Begin(ct);
        var loadToken = loadCts.Token;

        IsLoadingOlderTransactions = true;
        ErrorMessage = null;

        try
        {
            var page = await _api.GetTransactionsAsync(targetPhone, nextBefore, loadToken);
            if (loadToken.IsCancellationRequested
                || !_olderTxScope.IsCurrent(version)
                || txListGeneration != Volatile.Read(ref _txListGeneration)
                || IsLoading
                || IsRefreshing)
            {
                return;
            }

            var txPage = page.Transactions;
            if (txPage is not null)
            {
                var combined = new List<TransactionRowDto>(Transactions.Count + txPage.Rows.Count);
                combined.AddRange(Snapshot(Transactions));
                combined.AddRange(txPage.Rows);

                var visible = combined.Count > 0
                    ? await Task.Run(() => TransactionHelper.HidePortalHoldNoise(combined), loadToken)
                    : [];

                if (loadToken.IsCancellationRequested
                    || !_olderTxScope.IsCurrent(version)
                    || txListGeneration != Volatile.Read(ref _txListGeneration)
                    || IsLoading
                    || IsRefreshing)
                {
                    return;
                }

                ViewModelSyncHelper.SafeAddRange(_syncLock, Transactions, txPage.Rows);
                ViewModelSyncHelper.SafeReplace(_syncLock, VisibleTransactions, visible);
                TxNextBefore = txPage.Next;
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
            var payload = SanitizeResidentEditForCapabilities(request, existing: null);
            await _api.AddResidentAsync(GatePhone, payload, ct);
            BannerMessage = string.Equals(payload.Type, "Vendor", StringComparison.OrdinalIgnoreCase)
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
            var existing = Snapshot(Residents).FirstOrDefault(r =>
                string.Equals(r.DirectoryCode, directoryCode, StringComparison.OrdinalIgnoreCase));
            var payload = SanitizeResidentEditForCapabilities(request, existing);
            await _api.UpdateResidentAsync(GatePhone, directoryCode, payload, ct);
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

        if (!SupportsSecurityLevels && string.Equals(action, "setSecurityLevel", StringComparison.OrdinalIgnoreCase))
        {
            ErrorMessage = "Security levels are not supported on this gate.";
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

    // The server owns Tracker strike-time changes and their history.
    public async Task ToggleTrackerExpansionAsync(int trackerIndex, bool enabled, CancellationToken ct = default)
    {
        var phone = GatePhone;
        if (!SupportsTracker || IsRelaysBusy || string.IsNullOrWhiteSpace(phone) || trackerIndex is not (1 or 2))
        {
            return;
        }

        IsRelaysBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var gateRes = _resources.ForGate(phone);
            AttachResources(gateRes);
            if (!gateRes.Prefs.HasBaseline)
            {
                await gateRes.Prefs.LoadAsync(ct);
                if (GatePhone != phone)
                {
                    return;
                }

                if (!_resourcesAttached && gateRes.Prefs.Snapshot is { } loadedSnap)
                {
                    ApplyPrefsSnapshot(loadedSnap);
                }
            }

            var nextTracker = trackerIndex == 1
                ? new TrackerPrefsUpdate(Tracker1: enabled)
                : new TrackerPrefsUpdate(Tracker2: enabled);

            var save = await gateRes.SavePrefsAsync(new GatePrefsUpdate { Tracker = nextTracker }, _displayedPrefsRevision, ct: ct);
            if (GatePhone != phone)
            {
                return;
            }

            if (!_resourcesAttached && gateRes.Prefs.Snapshot is { } latestSnap)
            {
                ApplyPrefsSnapshot(latestSnap);
            }

            if (!save.Succeeded)
            {
                ErrorMessage = save.ErrorMessage;
                return;
            }
            BannerMessage = enabled
                ? $"Tracker {trackerIndex} enabled. Review Send Preview for any relay time changes before sending."
                : $"Tracker {trackerIndex} disabled. Review Send Preview for any relay time changes before sending.";
            await RefreshWorkingCopyStateAsync(ct);

            try
            {
                var gates = await _api.ListGatesAsync(ct);
                if (GatePhone == phone && gates.Gates.FirstOrDefault(gate => gate.PhoneNumber == phone)?.OpenableRelays is { } refreshedRelays)
                {
                    OpenableRelays = refreshedRelays;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (GatePhone == phone)
                {
                    ErrorMessage = $"Saved Tracker setting, but could not refresh relays: {ex.Message}";
                }
            }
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

        if (string.Equals(what, "residents", StringComparison.OrdinalIgnoreCase)
            && ActiveJobFenceUntil is { } activeFence
            && activeFence > DateTimeOffset.UtcNow)
        {
            BannerMessage = null;
            ErrorMessage = _jobRecoveryView!.Instruction;
            return;
        }

        ErrorMessage = null;
        BannerMessage = null;

        var targetPhone = GatePhone;
        var jobVersion = Interlocked.Increment(ref _jobPublishVersion);
        try
        {
            await _api.StartPullAsync(targetPhone, what, ct);
            if (!string.Equals(GatePhone, targetPhone, StringComparison.Ordinal))
            {
                return;
            }

            BannerMessage = $"Started pulling {what} from gate.";
            var fetchedJob = await _api.GetJobAsync(targetPhone, ct);
            if (jobVersion == Volatile.Read(ref _jobPublishVersion)
                && string.Equals(GatePhone, targetPhone, StringComparison.Ordinal))
            {
                CurrentJob = fetchedJob;
            }
        }
        catch (Exception ex)
        {
            if (string.Equals(GatePhone, targetPhone, StringComparison.Ordinal))
            {
                ErrorMessage = ex.Message;
            }
        }
    }

    [RelayCommand]
    public async Task LoadSendPreviewAsync(CancellationToken ct = default) =>
        _ = await FetchSendPreviewAsync(ct);

    public async Task<SendPreviewDto?> FetchSendPreviewAsync(CancellationToken ct = default)
    {
        if (!SupportsServerInitiated || IsSendPreviewBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            if (!SupportsServerInitiated)
            {
                ErrorMessage = ConnTypeHelper.LocalSerialSyncNote;
            }

            return null;
        }

        var targetPhone = GatePhone;
        var version = Interlocked.Increment(ref _sendPreviewRequestVersion);
        var capturedGateVersion = Volatile.Read(ref _gateEventVersion);
        IsSendPreviewBusy = true;
        ErrorMessage = null;

        try
        {
            var preview = await _api.PreviewSendAsync(targetPhone, ct);
            if (version != Volatile.Read(ref _sendPreviewRequestVersion)
                || capturedGateVersion != Volatile.Read(ref _gateEventVersion)
                || !string.Equals(GatePhone, targetPhone, StringComparison.Ordinal))
            {
                return null;
            }

            _sendPreviewGateEventVersion = capturedGateVersion;
            SendPreview = preview;
            return preview;
        }
        catch (Exception ex)
        {
            if (version == Volatile.Read(ref _sendPreviewRequestVersion)
                && string.Equals(GatePhone, targetPhone, StringComparison.Ordinal))
            {
                ErrorMessage = ex.Message;
            }

            return null;
        }
        finally
        {
            if (version == Volatile.Read(ref _sendPreviewRequestVersion))
            {
                IsSendPreviewBusy = false;
            }
        }
    }

    [RelayCommand]
    public Task ConfirmSendAsync(CancellationToken ct = default) =>
        SendCoreAsync(forceOverwrite: false, expectedDiffHash: SendPreview?.DiffHash, expectedGatePhone: GatePhone, expectedGateEventVersion: _sendPreviewGateEventVersion, ct);

    public Task ConfirmSendAsync(
        string? expectedDiffHash,
        string? expectedGatePhone = null,
        long? expectedGateEventVersion = null,
        CancellationToken ct = default) =>
        SendCoreAsync(forceOverwrite: false, expectedDiffHash, expectedGatePhone, expectedGateEventVersion, ct);

    public Task OverwriteOutOfBandAsync(
        OutOfBandConflictKey acknowledged,
        string? expectedDiffHash,
        long? expectedGateEventVersion = null,
        CancellationToken ct = default)
    {
        if (acknowledged is null || OutOfBandConflict != acknowledged)
        {
            BannerMessage = null;
            ErrorMessage = "The gate's status changed. Review it before overwriting.";
            return Task.CompletedTask;
        }

        return SendCoreAsync(forceOverwrite: true, expectedDiffHash, acknowledged.GatePhone, expectedGateEventVersion, ct);
    }

    public Task OverwriteCloudConflictAsync(
        OutOfBandConflictKey acknowledged,
        string? expectedDiffHash,
        long? expectedGateEventVersion = null,
        CancellationToken ct = default)
    {
        if (!IsAdmin
            || acknowledged is null
            || !CanCloudOverwrite
            || CloudOverwriteConflict != acknowledged)
        {
            BannerMessage = null;
            ErrorMessage = "The gate's status changed. Review it before overwriting.";
            return Task.CompletedTask;
        }

        return SendCoreAsync(forceOverwrite: true, expectedDiffHash, acknowledged.GatePhone, expectedGateEventVersion, ct);
    }

    private async Task SendCoreAsync(
        bool forceOverwrite,
        string? expectedDiffHash,
        string? expectedGatePhone,
        long? expectedGateEventVersion,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(expectedGatePhone)
            && !string.Equals(GatePhone, expectedGatePhone, StringComparison.Ordinal))
        {
            BannerMessage = null;
            ErrorMessage = "The selected gate changed. Review it before sending.";
            return;
        }

        if (expectedGateEventVersion is long expectedVersion
            && expectedVersion != Volatile.Read(ref _gateEventVersion))
        {
            BannerMessage = null;
            ErrorMessage = "Gate settings changed. Preview again before sending.";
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

        if (SendPreview is null)
        {
            BannerMessage = null;
            ErrorMessage = "Preview the changes before sending.";
            return;
        }

        if (!string.IsNullOrWhiteSpace(SendPreview.BridgeUnsafeSection))
        {
            BannerMessage = null;
            ErrorMessage = BridgeUnsafeWarning;
            return;
        }

        if (HasSendBlockers)
        {
            BannerMessage = null;
            ErrorMessage = $"Send blocked: {SendBlockers.Count} issue(s) must be resolved before sending.";
            return;
        }

        var activeFenceLabel = DkCloudHelper.ActiveAccountFenceLabel(SendPreview.AccountFenceUntil);
        if (activeFenceLabel is not null)
        {
            BannerMessage = null;
            ErrorMessage = DkCloudHelper.AccountFenceMessage(activeFenceLabel);
            return;
        }

        if (!IsValidDiffHash(expectedDiffHash))
        {
            BannerMessage = null;
            ErrorMessage = "Preview the changes before sending.";
            return;
        }

        if (expectedGateEventVersion is null)
        {
            BannerMessage = null;
            ErrorMessage = "Preview the changes before sending.";
            return;
        }

        ErrorMessage = null;
        BannerMessage = null;

        var targetPhone = GatePhone;
        try
        {
            var jobVersion = Interlocked.Increment(ref _jobPublishVersion);
            await _api.StartSendAsync(targetPhone, forceOverwrite, expectedDiffHash, ct);
            if (!string.Equals(GatePhone, targetPhone, StringComparison.Ordinal))
            {
                return;
            }

            SendPreview = null;
            BannerMessage = "Sending changes to gate.";
            var fetchedJob = await _api.GetJobAsync(targetPhone, ct);
            if (jobVersion == Volatile.Read(ref _jobPublishVersion)
                && string.Equals(GatePhone, targetPhone, StringComparison.Ordinal))
            {
                CurrentJob = fetchedJob;
            }
        }
        catch (DoorkingApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            if (!string.Equals(GatePhone, targetPhone, StringComparison.Ordinal))
            {
                return;
            }

            var conflictMessage = ex.Message;
            await FetchSendPreviewAsync(ct);
            ErrorMessage = conflictMessage;
        }
        catch (Exception ex)
        {
            if (string.Equals(GatePhone, targetPhone, StringComparison.Ordinal))
            {
                ErrorMessage = ex.Message;
            }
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
        if (!SupportsLiveRelays || IsRelaysBusy || string.IsNullOrWhiteSpace(GatePhone)
            || (active && !OpenableRelays.Contains(relay)))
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

    public async Task PulseRelayAsync(int relay, int? pulseSeconds = null, CancellationToken ct = default)
    {
        var phone = GatePhone;
        if (!SupportsLiveRelays || IsRelaysBusy || string.IsNullOrWhiteSpace(phone) || !OpenableRelays.Contains(relay))
        {
            return;
        }

        IsRelaysBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.PulseRelayAsync(phone, relay, pulseSeconds, ct);
            if (GatePhone == phone)
            {
                var label = GetRelayDisplayName(relay);
                BannerMessage = reply.AlreadyOpen ? $"{label} is already open." : $"{label} pulsed.";
            }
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

    public IReadOnlyList<int> GetOpenableRelays() => OpenableRelays;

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
        bool dryRun = false,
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
                new ResidentImportRequest(parsedRows, dryRun ? true : null),
                ct);
            if (!dryRun)
            {
                BannerMessage = $"Imported {reply.Added} added, {reply.Updated} updated.";
                await RefreshResidentsAsync(ct);
            }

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

    public static string ExportTransactionsCsv(IEnumerable<TransactionRowDto> rows)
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
            var portalLabel = TransactionHelper.GetPortalEventLabel(row.Source, row.EventType);
            csv.WriteField(CsvResidentExporter.SanitizeFormulaCell(
                portalLabel.Length > 0 ? portalLabel : row.EventType));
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
                        ViewModelSyncHelper.PostToContext(_syncContext, () =>
                        {
                            if (token.IsCancellationRequested || !string.Equals(GatePhone, phone, StringComparison.Ordinal))
                            {
                                return;
                            }

                            ApplyJobEvent(job);
                        });
                    }
                    else if (ev is GateStreamEvent.GateUpdate gateUpdate)
                    {
                        var payload = gateUpdate.Gate;
                        var isInitial = gateUpdate.IsInitialOnConnect;
                        ViewModelSyncHelper.PostToContext(_syncContext, () =>
                        {
                            if (token.IsCancellationRequested || !string.Equals(GatePhone, phone, StringComparison.Ordinal))
                            {
                                return;
                            }

                            HandleGateEvent(payload, isInitial);
                        });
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
            InvalidateSendPreview();
            Interlocked.Increment(ref _workingCopyPublishVersion);
            _lastTerminalJobKey = null;
            CurrentJob = null;
            HasWorkingCopy = false;
            HasWorkingCopyEdits = false;
            PortalReconcilePending = false;
            NonBinaryPending = false;
            ViewModelSyncHelper.SafeReplace(_syncLock, Conflicts, Array.Empty<ConflictViewDto>());
            OnPropertyChanged(nameof(CanOfferSend));
            OnPropertyChanged(nameof(CanResetWorkingCopy));
        }

        _olderTxScope.CancelActive();
        IsLoadingOlderTransactions = false;
        var (loadCts, version) = _loadScope.Begin(ct);
        var loadToken = loadCts.Token;
        var publishVersion = Interlocked.Increment(ref _workingCopyPublishVersion);
        var jobVersion = Interlocked.Increment(ref _jobPublishVersion);

        IsLoading = initial;
        IsRefreshing = !initial;
        ErrorMessage = null;

        try
        {
            var residentsTask = ViewModelApiHelper.TryApiCallAsync(() => _api.GetResidentsAsync(targetPhone, loadToken), loadToken);
            var txTask = ViewModelApiHelper.TryApiCallAsync(() => _api.GetTransactionsAsync(targetPhone, null, loadToken), loadToken);
            var jobTask = ViewModelApiHelper.TryApiCallAsync(() => _api.GetJobAsync(targetPhone, loadToken), loadToken);
            var camerasTask = ViewModelApiHelper.TryApiCallAsync(() => _api.GetCamerasAsync(targetPhone, loadToken), loadToken);
            var targetResources = _resources.ForGate(targetPhone);
            AttachResources(targetResources);
            var prefsTask = targetResources.Prefs.LoadWithStatusAsync(loadToken);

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

            if (prefsTask.Result == ResourceLoadStatus.Loaded)
            {
                if (!_resourcesAttached && targetResources.Prefs.Snapshot is { } ps)
                {
                    ApplyPrefsSnapshot(ps);
                }
            }
            else if (initial
                && prefsTask.Result == ResourceLoadStatus.Failed
                && targetResources.Prefs.Data is null)
            {
                _displayedPrefsRevision = null;
                Prefs = null;
            }

            if (residentsReply is not null && publishVersion == Volatile.Read(ref _workingCopyPublishVersion))
            {
                var filterUnchanged = string.Equals((SearchQuery ?? string.Empty).Trim(), capturedQuery, StringComparison.Ordinal)
                    && string.Equals((SelectedDirectoryFilter ?? "Resident").Trim(), capturedFilter, StringComparison.Ordinal)
                    && ShowEmptySlots == capturedShowEmpty;
                ApplyResidentsReply(residentsReply, filterUnchanged ? precomputedResidents : null);
            }

            if (txPage is not null)
            {
                Interlocked.Increment(ref _txListGeneration);
                ViewModelSyncHelper.SafeReplace(_syncLock, Transactions, txPage.Rows);
                ViewModelSyncHelper.SafeReplace(
                    _syncLock,
                    VisibleTransactions,
                    precomputedVisibleTx ?? Array.Empty<TransactionRowDto>());
                TxNextBefore = txPage.Next;
            }

            ViewModelSyncHelper.SafeReplace(_syncLock, ConfiguredCameras, camerasTask.Result?.Settings?.Channels);

            if (jobVersion == Volatile.Read(ref _jobPublishVersion))
            {
                _suppressTerminalJobRefresh = true;
                try
                {
                    CurrentJob = jobTask.Result;
                }
                finally
                {
                    _suppressTerminalJobRefresh = false;
                }
            }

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

    public async Task RefreshCamerasAsync(CancellationToken ct = default)
    {
        var targetPhone = GatePhone;
        if (string.IsNullOrWhiteSpace(targetPhone))
        {
            return;
        }

        var reply = await ViewModelApiHelper.TryApiCallAsync(() => _api.GetCamerasAsync(targetPhone, ct), ct);
        if (reply is null || !string.Equals(GatePhone, targetPhone, StringComparison.Ordinal))
        {
            return;
        }

        ViewModelSyncHelper.SafeReplace(_syncLock, ConfiguredCameras, reply.Settings?.Channels);
    }

    public async Task RefreshWorkingCopyStateAsync(CancellationToken ct = default)
    {
        var targetPhone = GatePhone;
        if (string.IsNullOrWhiteSpace(targetPhone))
        {
            return;
        }

        var version = Interlocked.Increment(ref _workingCopyPublishVersion);
        var reply = await ViewModelApiHelper.TryApiCallAsync(() => _api.GetResidentsAsync(targetPhone, ct), ct);
        if (reply is null
            || version != Volatile.Read(ref _workingCopyPublishVersion)
            || !string.Equals(GatePhone, targetPhone, StringComparison.Ordinal))
        {
            return;
        }

        ApplyResidentsReply(reply);
    }

    private async Task RefreshResidentsAsync(CancellationToken ct)
    {
        var targetPhone = GatePhone;
        if (string.IsNullOrWhiteSpace(targetPhone))
        {
            return;
        }

        var version = Interlocked.Increment(ref _workingCopyPublishVersion);
        var reply = await _api.GetResidentsAsync(targetPhone, ct);
        if (version != Volatile.Read(ref _workingCopyPublishVersion)
            || !string.Equals(GatePhone, targetPhone, StringComparison.Ordinal))
        {
            return;
        }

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

        if (version != Volatile.Read(ref _workingCopyPublishVersion)
            || !string.Equals(GatePhone, targetPhone, StringComparison.Ordinal))
        {
            return;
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
        HasWorkingCopy = reply.Cache.Exists;
        HasWorkingCopyEdits = reply.Cache.Edited;
        PortalReconcilePending = reply.Cache.PortalReconcilePending;
        NonBinaryPending = reply.Cache.NonBinaryPending;
        PulledAt = reply.Pulled;
        SavedAt = reply.Saved;

        ViewModelSyncHelper.SafeReplace(_syncLock, Residents, reply.Rows);
        ViewModelSyncHelper.SafeReplace(_syncLock, Conflicts, reply.Cache.Conflicts);
        OnPropertyChanged(nameof(CanOfferSend));
        OnPropertyChanged(nameof(CanResetWorkingCopy));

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

    // Drops hidden capability fields from resident writes while keeping card/field clears (CS-20 GAP-7).
    private ResidentEditRequest SanitizeResidentEditForCapabilities(ResidentEditRequest request, ResidentRowDto? existing)
    {
        var cards = request.Cards;
        if (!SupportsCards && cards is not null)
        {
            if (existing is null)
            {
                cards = null;
            }
            else if (cards.Count > 0)
            {
                var existingSet = new HashSet<string>(existing.Cards, StringComparer.OrdinalIgnoreCase);
                cards = cards.Where(existingSet.Contains).ToArray();
            }
        }

        var securityLevel = request.SecurityLevel;
        if (!SupportsSecurityLevels && !string.IsNullOrWhiteSpace(securityLevel) && securityLevel.Trim() != "0")
        {
            securityLevel = null;
        }

        var elevatorRef = request.ElevatorRef;
        var floor = request.Floor;
        if (!SupportsElevators)
        {
            if (!string.IsNullOrWhiteSpace(elevatorRef) && elevatorRef.Trim() != "0")
            {
                elevatorRef = null;
            }

            if (!string.IsNullOrWhiteSpace(floor) && floor.Trim() != "0")
            {
                floor = null;
            }
        }

        var areaCode = request.AreaCode;
        if (!SupportsAreaCodes && !string.IsNullOrWhiteSpace(areaCode))
        {
            areaCode = null;
        }

        var hidden = request.Hidden;
        if (!SupportsHiddenDirectory && hidden == true)
        {
            hidden = null;
        }

        var devType = SupportsDeviceTypes ? request.DevType : null;
        var deviceNumber = SupportsDeviceTypes ? request.DeviceNumber : null;
        var deviceOnly = SupportsDeviceTypes ? request.DeviceOnly : null;
        var timeZones = SupportsResidentTimeZones ? request.TimeZones : null;

        return request with
        {
            Cards = cards,
            SecurityLevel = securityLevel,
            ElevatorRef = elevatorRef,
            Floor = floor,
            AreaCode = areaCode,
            Hidden = hidden,
            DevType = devType,
            DeviceNumber = deviceNumber,
            DeviceOnly = deviceOnly,
            TimeZones = timeZones,
        };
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
        var items = new List<RelayDisplayItem>(relaysSnapshot.Count);
        foreach (var dto in relaysSnapshot)
        {
            var isOpenable = OpenableRelays.Contains(dto.Relay);
            var isCommand = !isOpenable && dto.Relay < MaxRelays
                && RelayHelper.IsTrackerCommandRelay(dto.Relay, tracker, SupportsTracker);
            if (!isOpenable && !isCommand)
            {
                continue;
            }

            var isUnknown = is1812 && Series1812Helper.IsUnknownRelay(dto.Code);
            var state = isUnknown ? Series1812Helper.UnknownRelayCommErrorLabel : dto.State;
            var unknownDetail = isUnknown ? Series1812Helper.UnknownRelayCommErrorDetail : string.Empty;
            items.Add(new RelayDisplayItem(
                relay: dto.Relay,
                name: RelayHelper.GetRelayLabel(dto.Relay, labels, dto.Name),
                state: state,
                code: dto.Code,
                isTrackerCommandRelay: isCommand,
                trackerNote: isCommand ? RelayHelper.GetTrackerCommandNote(dto.Relay) : string.Empty,
                isUnknown: isUnknown,
                unknownDetail: unknownDetail));
        }

        items.Sort(static (left, right) => left.Relay.CompareTo(right.Relay));
        ViewModelSyncHelper.SafeReplace(_syncLock, VisibleRelays, items);
    }

    private static string NormalizeDirectoryCode(string code)
    {
        var trimmed = code.TrimStart('0');
        return trimmed.Length == 0 ? "0" : trimmed;
    }


    public void Dispose()
    {
        DetachResourceEvents();
        StopLiveUpdates();
        _loadScope.CancelActive();
        _olderTxScope.CancelActive();
    }
}
