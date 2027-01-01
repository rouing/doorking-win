using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Auth;
using Doorking.Core.Domain;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

/// <summary>
/// Presentation row for a gate card in the gate picker (get-only properties for WinUI XAML codegen compatibility).
/// </summary>
public sealed class GatePickerItem : INotifyPropertyChanged, IEquatable<GatePickerItem>
{
    private readonly string? _serverUrl;
    private bool _isDark;
    private bool _logoLoadFailed;

    public GatePickerItem(GateInfoDto gate, string? serverUrl, bool isDark = false)
    {
        Gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _serverUrl = serverUrl;
        _isDark = isDark;
        LogoMode = string.IsNullOrWhiteSpace(gate.LogoMode) ? "with_name" : gate.LogoMode;
        RefreshResolvedBrand(notify: false);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public GateInfoDto Gate { get; }
    public string PhoneNumber => Gate.PhoneNumber;
    public string FormattedPhoneNumber => FormatPhoneNumber(Gate.PhoneNumber);
    public string SiteName => Gate.SiteName;
    public string Role => Gate.Role;
    public bool CanLeave => Gate.CanLeave;
    public string? CustomDomain => Gate.CustomDomain;
    public string ConnTypeLabel => ConnTypeHelper.GetLabel(Gate.ConnType);
    public bool SupportsLiveRelays => Gate.Capabilities.LiveRelays;
    public bool DkCloudEnabled => Gate.DkCloudEnabled;
    public bool IsSeries1812 => SystemFamilies.IsSeries1812(Gate.SystemFamily);
    public bool IsSeries4e => SystemFamilies.IsSeries4e(Gate.SystemFamily);
    public bool ShowFamilyBadge => IsSeries1812 || IsSeries4e;
    public string FamilyBadgeText => ShowFamilyBadge ? SystemFamilies.FamilyShortLabel(Gate.SystemFamily) : string.Empty;
    public string BoardSummaryText => Series1812Helper.FormatBoardSummary(Gate.BoardInfo) ?? string.Empty;
    public Uri? LogoUri { get; private set; }
    public bool IsBanner { get; private set; }
    public double LogoMaxHeight => IsBanner ? 48.0 : 32.0;
    public double LogoMaxWidth => IsBanner ? 300.0 : 120.0;
    public string LogoMode { get; }
    public bool ShowLogo => LogoUri is not null && !_logoLoadFailed;
    public bool ShowSiteName =>
        BrandHelper.ShouldShowGateName(ShowLogo, IsBanner, LogoMode);

    public static string FormatPhoneNumber(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var trimmed = raw.Trim();
        if (trimmed.Any(char.IsLetter))
        {
            return trimmed;
        }

        var digits = new string(trimmed.Where(char.IsDigit).ToArray());
        return digits.Length switch
        {
            10 => $"({digits[..3]}) {digits[3..6]}-{digits[6..]}",
            11 when digits[0] == '1' => $"1 ({digits[1..4]}) {digits[4..7]}-{digits[7..]}",
            7 => $"{digits[..3]}-{digits[3..]}",
            _ => trimmed,
        };
    }

    public void UpdateTheme(bool isDark)
    {
        if (_isDark == isDark)
        {
            return;
        }

        _isDark = isDark;
        RefreshResolvedBrand(notify: true);
    }

    private void RefreshResolvedBrand(bool notify)
    {
        var previousUri = LogoUri;
        var previousIsBanner = IsBanner;
        var resolved = BrandHelper.ResolveBrandUri(
            _serverUrl,
            BrandSurface.Compact,
            _isDark,
            Gate.LogoUrl,
            Gate.LogoDarkUrl,
            Gate.BannerUrl,
            Gate.BannerDarkUrl,
            LogoMode);

        LogoUri = resolved.Uri;
        IsBanner = resolved.IsBanner;

        if (!Equals(previousUri, LogoUri))
        {
            _logoLoadFailed = false;
        }

        if (notify && (!Equals(previousUri, LogoUri) || previousIsBanner != IsBanner))
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LogoUri)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsBanner)));
            if (previousIsBanner != IsBanner)
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LogoMaxHeight)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LogoMaxWidth)));
            }

            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowLogo)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowSiteName)));
        }
    }

    public void MarkLogoLoadFailed()
    {
        if (_logoLoadFailed)
        {
            return;
        }

        _logoLoadFailed = true;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowLogo)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowSiteName)));
    }

    public bool Equals(GatePickerItem? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return _isDark == other._isDark
            && _logoLoadFailed == other._logoLoadFailed
            && IsBanner == other.IsBanner
            && Equals(Gate, other.Gate)
            && Equals(LogoUri, other.LogoUri)
            && string.Equals(LogoMode, other.LogoMode, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => obj is GatePickerItem other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Gate, LogoUri, IsBanner, LogoMode, _isDark, _logoLoadFailed);
}

public sealed partial class GatePickerViewModel : ObservableObject
{
    private readonly DoorkingApiClient _api;
    private readonly ISessionStore _sessionStore;
    private readonly AppShellViewModel? _shell;
    private readonly object _syncLock = new();
    private int _capsRequestVersion;

    public GatePickerViewModel(DoorkingApiClient api, ISessionStore sessionStore, AppShellViewModel? shell = null)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _sessionStore = sessionStore ?? throw new ArgumentNullException(nameof(sessionStore));
        _shell = shell;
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
        Transports = session.Transports;
        BoardModels = session.BoardModels;
        BoardRevisions = session.BoardRevisions;
    }

    /// <summary>Direct-link transports the server allows; null on older servers (DKS Cloud types only).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnTypeOptions))]
    [NotifyPropertyChangedFor(nameof(AllowedPortsHint))]
    [NotifyPropertyChangedFor(nameof(CanUseAddGateDkCloud))]
    public partial TransportsInfo? Transports { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<BoardModelInfoDto> BoardModels { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<string> BoardRevisions { get; set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnTypeOptions))]
    public partial bool HasAddGateCapabilities { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnTypeOptions))]
    [NotifyPropertyChangedFor(nameof(AvailableSerialBauds))]
    [NotifyPropertyChangedFor(nameof(SupportsMemPlus))]
    [NotifyPropertyChangedFor(nameof(CanUseAddGateDkCloud))]
    public partial GateCapabilities AddGateCapabilities { get; set; } = GateCapabilities.EmptyRestricted;

    public IReadOnlyList<int> AvailableSerialBauds =>
        ConnTypeHelper.NormalizeSerialBauds(AddGateCapabilities.SerialBauds);

    public bool SupportsMemPlus => AddGateCapabilities.SupportsMemPlus;

    public bool CanUseAddGateDkCloud => DkCloudHelper.CanEnableOrDiscoverDkCloud(Transports, AddGateCapabilities);

    private int _dkCloudDiscoverVersion;

    [ObservableProperty]
    public partial IReadOnlyList<DkCloudDiscoverSystemDto> AddGateDkCloudSystems { get; set; } = [];

    [ObservableProperty]
    public partial string? SelectedAddGateDkCloudSystemId { get; set; }

    [ObservableProperty]
    public partial bool IsDiscoveringDkCloud { get; set; }

    [ObservableProperty]
    public partial string? DkCloudDiscoverError { get; set; }

    public void ClearAddGateDkCloudDiscovery()
    {
        Interlocked.Increment(ref _dkCloudDiscoverVersion);
        AddGateDkCloudSystems = [];
        SelectedAddGateDkCloudSystemId = null;
        DkCloudDiscoverError = null;
        IsDiscoveringDkCloud = false;
    }

    public async Task<IReadOnlyList<DkCloudDiscoverSystemDto>?> DiscoverAddGateDkCloudAsync(
        string dksUser,
        string dksPassword,
        string? phoneNumber = null,
        string? masterCode = null,
        CancellationToken ct = default)
    {
        if (!CanUseAddGateDkCloud)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(dksUser) || string.IsNullOrEmpty(dksPassword))
        {
            ClearAddGateDkCloudDiscovery();
            DkCloudDiscoverError = "Enter your DKS username and password first.";
            return null;
        }

        var version = Interlocked.Increment(ref _dkCloudDiscoverVersion);
        IsDiscoveringDkCloud = true;
        DkCloudDiscoverError = null;
        AddGateDkCloudSystems = [];
        SelectedAddGateDkCloudSystemId = null;

        try
        {
            var request = new AddGateDkCloudDiscoverRequest(
                dksUser.Trim(),
                dksPassword,
                string.IsNullOrWhiteSpace(phoneNumber) ? null : phoneNumber.Trim(),
                string.IsNullOrWhiteSpace(masterCode) ? null : masterCode.Trim());
            var reply = await _api.DiscoverDkCloudForNewGateAsync(request, ct);
            if (version != Volatile.Read(ref _dkCloudDiscoverVersion))
            {
                return null;
            }

            AddGateDkCloudSystems = reply.Systems;
            SelectedAddGateDkCloudSystemId = DkCloudHelper.GetPreselectedSystemId(reply.Systems);
            return reply.Systems;
        }
        catch (OperationCanceledException)
        {
            if (version == Volatile.Read(ref _dkCloudDiscoverVersion))
            {
                IsDiscoveringDkCloud = false;
            }

            return null;
        }
        catch (Exception ex)
        {
            if (version == Volatile.Read(ref _dkCloudDiscoverVersion))
            {
                DkCloudDiscoverError = ex.Message;
            }

            return null;
        }
        finally
        {
            if (version == Volatile.Read(ref _dkCloudDiscoverVersion))
            {
                IsDiscoveringDkCloud = false;
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnTypeOptions))]
    [NotifyPropertyChangedFor(nameof(AllowedPortsHint))]
    public partial string SelectedSystemFamily { get; set; } = SystemFamilies.Series30;

    public string AllowedPortsHint => ConnTypeHelper.FormatAllowedPortsHint(Transports, SelectedSystemFamily);

    // Fetches server-owned capabilities for Add Gate; drops superseded replies and errors.
    public async Task<GateCapabilitiesReply?> FetchAddGateCapabilitiesAsync(
        string systemFamily,
        string? connType = null,
        string? boardModel = null,
        string? boardRevision = null,
        string? memPlus = null,
        CancellationToken ct = default)
    {
        var version = Interlocked.Increment(ref _capsRequestVersion);
        HasAddGateCapabilities = false;
        AddGateCapabilities = GateCapabilities.EmptyRestricted;
        OnPropertyChanged(nameof(ConnTypeOptions));
        OnPropertyChanged(nameof(AvailableSerialBauds));
        OnPropertyChanged(nameof(SupportsMemPlus));
        OnPropertyChanged(nameof(CanUseAddGateDkCloud));

        GateCapabilitiesReply reply;
        try
        {
            reply = await _api.GetGateCapabilitiesAsync(
                systemFamily,
                connType,
                fallbackConnType: true,
                boardModel,
                boardRevision,
                memPlus,
                ct);
        }
        catch
        {
            if (version != Volatile.Read(ref _capsRequestVersion))
            {
                return null;
            }

            throw;
        }

        if (version != Volatile.Read(ref _capsRequestVersion))
        {
            return null;
        }

        AddGateCapabilities = reply.Capabilities;
        HasAddGateCapabilities = true;
        return reply;
    }

    public IReadOnlyList<T> Snapshot<T>(ObservableCollection<T> source) =>
        ViewModelSyncHelper.Snapshot(_syncLock, source);

    public ObservableCollection<GateInfoDto> Gates { get; } = [];
    public ObservableCollection<GatePickerItem> GateCards { get; } = [];
    public ObservableCollection<string> AddGateLog { get; } = [];

    private bool _isDarkTheme;

    public GatePickerItem CreateGateItem(GateInfoDto gate) =>
        new(gate, _sessionStore.Current.ServerUrl, _isDarkTheme);

    public void SetTheme(bool isDark)
    {
        if (_isDarkTheme == isDark)
        {
            return;
        }

        _isDarkTheme = isDark;
        IReadOnlyList<GatePickerItem> snapshot;
        lock (_syncLock)
        {
            snapshot = GateCards.ToArray();
        }

        foreach (var item in snapshot)
        {
            item.UpdateTheme(isDark);
        }
    }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsRefreshing { get; set; }

    [ObservableProperty]
    public partial bool IsAddingGate { get; set; }

    [ObservableProperty]
    public partial JobDto? AddGateJob { get; set; }

    [ObservableProperty]
    public partial string? OpeningPhone { get; set; }

    [ObservableProperty]
    public partial string? LeavingPhone { get; set; }

    [ObservableProperty]
    public partial string? BannerMessage { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public IReadOnlyList<ConnTypeOption> ConnTypeOptions =>
        ConnTypeHelper.GetAvailableOptions(
            Transports,
            allowedConnTypes: HasAddGateCapabilities ? AddGateCapabilities.AllowedConnTypes : null);

    /// <summary>
    /// Returns the request with the fields that do not apply to its connection type removed and blanks turned
    /// into nulls (a blank phone number lets the server allocate the gate key).
    /// </summary>
    public static AddGateRequest NormalizeAddGateRequest(
        AddGateRequest request,
        bool supportsMemPlus = true,
        bool supportsDkCloud = true)
    {
        ArgumentNullException.ThrowIfNull(request);
        static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        var systemFamily = SystemFamilies.Normalize(request.SystemFamily);
        var connType = ConnTypeHelper.Normalize(request.ConnType);
        var boardModel = Blank(request.BoardModel);
        var dkCloudEnabled = supportsDkCloud && request.DkCloudEnabled == true;
        var normalized = request with
        {
            SystemFamily = systemFamily,
            ConnType = connType,
            PhoneNumber = Blank(request.PhoneNumber),
            MasterCode = request.MasterCode?.Trim() ?? string.Empty,
            BoardModel = boardModel,
            BoardRevision = boardModel is null ? null : Blank(request.BoardRevision),
            MemPlus = supportsMemPlus ? Blank(request.MemPlus) : null,
            DkCloudEnabled = dkCloudEnabled ? true : null,
            DkCloudEntrySystemId = dkCloudEnabled ? Blank(request.DkCloudEntrySystemId) : null,
            BridgeDevice = null,
            BridgeClaimCode = null,
            BridgeName = null,
        };

        return connType switch
        {
            ConnTypes.NetworkTcp => normalized with
            {
                DksUser = null,
                DksPassword = null,
                DksPhone = null,
                NetHost = Blank(request.NetHost),
                NetPort = request.NetPort ?? Series1812Helper.DefaultNetPort(systemFamily),
                SerialDevice = null,
                SerialBaud = null,
            },
            ConnTypes.Rs232 => normalized with
            {
                DksUser = null,
                DksPassword = null,
                DksPhone = null,
                NetHost = null,
                NetPort = null,
                SerialDevice = Blank(request.SerialDevice),
                SerialBaud = request.SerialBaud,
            },
            ConnTypes.SerialBridge => normalized with
            {
                DksUser = null,
                DksPassword = null,
                DksPhone = null,
                NetHost = null,
                NetPort = null,
                SerialDevice = null,
                SerialBaud = null,
                BridgeDevice = Blank(request.BridgeDevice)?.ToLowerInvariant(),
                BridgeClaimCode = CrockfordCodeHelper.FormatPartial(request.BridgeClaimCode) is { Length: > 0 } code ? code : null,
                BridgeName = Blank(request.BridgeName),
            },
            _ => normalized with
            {
                DksUser = Blank(request.DksUser),
                DksPassword = string.IsNullOrEmpty(request.DksPassword) ? null : request.DksPassword,
                DksPhone = Blank(request.DksPhone),
                NetHost = null,
                NetPort = null,
                SerialDevice = null,
                SerialBaud = null,
            },
        };
    }

    /// <summary>Returns a user-facing error for a missing or unavailable field, or null when the request can be sent.</summary>
    public string? GetAddGateValidationError(AddGateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var normalized = NormalizeAddGateRequest(request, SupportsMemPlus, CanUseAddGateDkCloud);
        var connType = normalized.ConnType;
        var allowedConnTypes = HasAddGateCapabilities ? AddGateCapabilities.AllowedConnTypes : null;
        if (allowedConnTypes is not null && !allowedConnTypes.Contains(connType))
        {
            var familyLabel = SystemFamilies.FamilyShortLabel(normalized.SystemFamily);
            return $"{ConnTypeHelper.GetLabel(connType)} is not supported for {familyLabel} gates.";
        }

        var availableOptions = ConnTypeHelper.GetAvailableOptions(
            Transports,
            allowedConnTypes: allowedConnTypes);
        if (!availableOptions.Any(option => option.Value == connType))
        {
            return $"{ConnTypeHelper.GetLabel(connType)} links are not enabled on this server.";
        }

        if (string.IsNullOrWhiteSpace(normalized.MasterCode))
        {
            return "Master code is required.";
        }

        if (normalized.DkCloudEnabled == true)
        {
            if (!CanUseAddGateDkCloud)
            {
                return "DK Cloud is not available for this gate configuration.";
            }

            if (string.IsNullOrWhiteSpace(normalized.DkCloudEntrySystemId))
            {
                return "Select a DK Cloud entry system before adding this gate.";
            }
        }

        switch (connType)
        {
            case ConnTypes.NetworkTcp:
                if (normalized.NetHost is null)
                {
                    return "Gate host is required for a network link.";
                }

                if (normalized.NetPort is < 1 or > 65535)
                {
                    return "Gate port must be a whole number from 1 to 65535.";
                }

                return null;
            case ConnTypes.Rs232:
                if (normalized.SerialDevice is null)
                {
                    return "Serial device is required for an RS-232 link (e.g. COM3 or /dev/ttyUSB0).";
                }

                if (!HasAddGateCapabilities)
                {
                    return "Gate capabilities are still loading.";
                }

                if (AvailableSerialBauds.Count == 0)
                {
                    return ConnTypeHelper.NoSerialBaudAvailableError;
                }

                if (normalized.SerialBaud is not { } baud || !AvailableSerialBauds.Contains(baud))
                {
                    return $"Serial baud rate must be {string.Join(" or ", AvailableSerialBauds)}.";
                }

                return null;
            case ConnTypes.SerialBridge:
                if (!ConnTypeHelper.IsValidBridgeDeviceId(normalized.BridgeDevice))
                {
                    return "Bridge device ID must be 16 hexadecimal characters.";
                }

                return CrockfordCodeHelper.IsCanonical(normalized.BridgeClaimCode)
                    ? null
                    : "Claim code must look like XXXX-XXXX (letters and digits, without I, L, O or U).";
            default:
                if (normalized.PhoneNumber is null && normalized.DksPhone is null)
                {
                    return "Gate phone number or DKS System Phone is required.";
                }

                if (normalized.DksUser is null || normalized.DksPassword is null)
                {
                    return "DKS username and DKS password are required.";
                }

                return null;
        }
    }

    [RelayCommand]
    public Task LoadGatesAsync(CancellationToken ct = default) => LoadInternalAsync(initial: true, ct);

    [RelayCommand]
    public Task RefreshGatesAsync(CancellationToken ct = default) => LoadInternalAsync(initial: false, ct);

    public async Task<bool> AddGateAsync(AddGateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsAddingGate)
        {
            return false;
        }

        var validationError = GetAddGateValidationError(request);
        if (validationError is not null)
        {
            ErrorMessage = validationError;
            return false;
        }

        request = NormalizeAddGateRequest(request, SupportsMemPlus, CanUseAddGateDkCloud);
        IsAddingGate = true;
        ErrorMessage = null;
        BannerMessage = null;
        AddGateJob = null;
        ViewModelSyncHelper.SafeReplace(_syncLock, AddGateLog, Array.Empty<string>());

        try
        {
            await _api.AddGateAsync(request, ct);
            BannerMessage = "Verifying gate credentials and pulling residents...";
            await PollGateAddJobAsync(ct);
            return true;
        }
        catch (Exception ex)
        {
            IsAddingGate = false;
            ErrorMessage = ex.Message;
            return false;
        }
    }

    [RelayCommand]
    public async Task<JobDto?> PollGateAddJobAsync(CancellationToken ct = default)
    {
        try
        {
            var reply = await _api.GetGateAddJobAsync(ct);
            var job = reply.Job;
            AddGateJob = job;

            ViewModelSyncHelper.SafeReplace(_syncLock, AddGateLog, job?.Log);

            if (job is null)
            {
                IsAddingGate = false;
                return null;
            }

            if (string.Equals(job.State, "running", StringComparison.OrdinalIgnoreCase))
            {
                IsAddingGate = true;
            }
            else if (string.Equals(job.State, "done", StringComparison.OrdinalIgnoreCase))
            {
                IsAddingGate = false;
                BannerMessage = "Gate added successfully.";
                await LoadInternalAsync(initial: false, ct);
            }
            else if (string.Equals(job.State, "error", StringComparison.OrdinalIgnoreCase))
            {
                IsAddingGate = false;
                ErrorMessage = string.IsNullOrWhiteSpace(job.Error) ? "Failed to add gate." : job.Error;
            }
            else
            {
                IsAddingGate = false;
            }

            return job;
        }
        catch (Exception ex)
        {
            IsAddingGate = false;
            ErrorMessage = ex.Message;
            return null;
        }
    }

    [RelayCommand]
    public async Task OpenGateAsync(GateInfoDto? gate, CancellationToken ct = default)
    {
        if (gate is null || OpeningPhone is not null)
        {
            return;
        }

        if (_shell is null)
        {
            ErrorMessage = "Unable to open gate because the app shell is unavailable.";
            return;
        }

        OpeningPhone = gate.PhoneNumber;
        ErrorMessage = null;

        try
        {
            var result = await _shell.OpenGateAsync(gate, ct);
            if (result is OpenGateResult.Failed failed)
            {
                ErrorMessage = failed.Message;
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            OpeningPhone = null;
        }
    }

    [RelayCommand]
    public async Task<bool> LeaveGateAsync(GateInfoDto? gate, CancellationToken ct = default)
    {
        if (gate is null || LeavingPhone is not null)
        {
            return false;
        }

        if (!gate.CanLeave)
        {
            ErrorMessage = "Resident portal gates cannot be left from here.";
            return false;
        }

        LeavingPhone = gate.PhoneNumber;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.LeaveGateAsync(gate.PhoneNumber, ct);
            ViewModelSyncHelper.SafeRemoveFirst(
                _syncLock,
                Gates,
                g => string.Equals(g.PhoneNumber, gate.PhoneNumber, StringComparison.Ordinal));
            ViewModelSyncHelper.SafeRemoveFirst(
                _syncLock,
                GateCards,
                g => string.Equals(g.PhoneNumber, gate.PhoneNumber, StringComparison.Ordinal));
            var displayName = string.IsNullOrWhiteSpace(gate.SiteName) ? gate.PhoneNumber : gate.SiteName;
            BannerMessage = $"Left gate {displayName}.";
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            LeavingPhone = null;
        }
    }

    private async Task LoadInternalAsync(bool initial, CancellationToken ct)
    {
        IsLoading = initial;
        IsRefreshing = !initial;
        ErrorMessage = null;
        ApplySession(_shell?.Session);

        try
        {
            var reply = await _api.ListGatesAsync(ct);
            var serverUrl = _sessionStore.Current.ServerUrl;
            ViewModelSyncHelper.SafeReplace(_syncLock, Gates, reply.Gates);
            ViewModelSyncHelper.SafeReplace(
                _syncLock,
                GateCards,
                reply.Gates.Select(g => new GatePickerItem(g, serverUrl, _isDarkTheme)));
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsLoading = false;
            IsRefreshing = false;
        }
    }
}
