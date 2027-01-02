using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Auth;
using Doorking.Core.Domain;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

/// <summary>Outcome of a shell-owned gate selection (<see cref="AppShellViewModel.OpenGateAsync"/>).</summary>
public abstract record OpenGateResult
{
    private OpenGateResult()
    {
    }

    public sealed record Opened : OpenGateResult;

    public sealed record Superseded : OpenGateResult;

    public sealed record Failed(string Message) : OpenGateResult;
}

public sealed partial class AppShellViewModel : ObservableObject, IDisposable
{
    private readonly DoorkingApiClient _api;
    private readonly ISessionStore _sessionStore;
    private readonly DoorkingAuthHandler _authHandler;
    private TaskCompletionSource<Func<Task>?>? _signOut;
    private Func<Task>? _signOutDestination;
    private readonly GateResourceRegistry? _resources;
    private readonly SynchronizationContext? _syncContext;
    private string? _lastResourceServerUrl;
    private string? _lastResourceToken;
    private string? _lastResourceUser;
    private int _navigationVersion;
    private long _gateRefreshSequence;
    private bool _disposed;

    public AppShellViewModel(
        DoorkingApiClient api,
        ISessionStore sessionStore,
        DoorkingAuthHandler authHandler,
        GateResourceRegistry? resources = null)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _sessionStore = sessionStore ?? throw new ArgumentNullException(nameof(sessionStore));
        _authHandler = authHandler ?? throw new ArgumentNullException(nameof(authHandler));
        _resources = resources;
        _syncContext = SynchronizationContext.Current;
        if (_resources is not null)
        {
            _resources.ChangeFailedUnseen += OnGateChangeFailedUnseen;
            _resources.Cleared += OnGateResourcesCleared;
        }
        _lastResourceServerUrl = NormalizeServerKey(_sessionStore.Current.ServerUrl);
        _lastResourceToken = _sessionStore.Current.Token;

        CurrentScreen = AppScreen.Loading;
        Theme = _sessionStore.Current.Theme;

        _authHandler.SessionExpired += OnSessionExpired;
        _authHandler.MustChangePasswordRequired += OnMustChangePasswordRequired;
        _sessionStore.StateChanged += OnSessionStateChanged;
    }

    private static string? NormalizeServerKey(string? serverUrl) =>
        string.IsNullOrWhiteSpace(serverUrl)
            ? null
            : ServerUrlHelper.NormalizeServerUrl(serverUrl);

    private void OnGateChangeFailedUnseen(object? sender, UnseenGateFailure failure) =>
        ViewModelSyncHelper.PostToContext(_syncContext, () =>
        {
            // Checked here, not when the save failed: sign-out may have run since, and the next user must not see this gate.
            if (_resources?.IsRegistered(failure.Gate) != true)
            {
                return;
            }

            var phone = GatePickerItem.FormatPhoneNumber(failure.Gate.GatePhone);
            var siteName = failure.Gate.Prefs.Data?.GateConfig?.SiteName;
            var gate = string.IsNullOrWhiteSpace(siteName) ? phone : $"{siteName.Trim()} ({phone})";
            var notice = $"Your change to {gate} may not have been saved. {failure.Error}";
            FailedChangeNotice = string.IsNullOrEmpty(FailedChangeNotice) ? notice : $"{FailedChangeNotice}\n{notice}";
        });

    private void OnGateResourcesCleared(object? sender, EventArgs e) =>
        ViewModelSyncHelper.PostToContext(_syncContext, () => FailedChangeNotice = null);

    partial void OnActiveGateChanged(GateInfoDto? oldValue, GateInfoDto? newValue)
    {
        if (!string.Equals(oldValue?.PhoneNumber, newValue?.PhoneNumber, StringComparison.Ordinal))
        {
            _resources?.BeginGateView();
        }
    }

    // The resident portal replaces the gate's page while the gate stays active.
    partial void OnCurrentScreenChanged(AppScreen oldValue, AppScreen newValue)
    {
        if (oldValue == AppScreen.StaffConsole)
        {
            _resources?.BeginGateView();
        }
    }

    private void ClearGateResources()
    {
        _lastResourceUser = null;
        _resources?.Clear();
    }

    partial void OnSessionChanged(SessionResponse? value)
    {
        var server = NormalizeServerKey(_sessionStore.Current.ServerUrl);
        var user = value?.User;
        if (value is null)
        {
            if (_lastResourceUser is not null)
            {
                ClearGateResources();
            }

            return;
        }

        if ((_lastResourceUser is not null && !string.Equals(_lastResourceUser, user, StringComparison.Ordinal))
            || (_lastResourceServerUrl is not null && !string.Equals(_lastResourceServerUrl, server, StringComparison.OrdinalIgnoreCase)))
        {
            _resources?.Clear();
        }

        _lastResourceServerUrl = server;
        _lastResourceToken = _sessionStore.Current.Token;
        _lastResourceUser = user;
    }

    [ObservableProperty]
    public partial AppScreen CurrentScreen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSwitchPortalMode))]
    [NotifyPropertyChangedFor(nameof(HubOrigin))]
    [NotifyPropertyChangedFor(nameof(VerifiedGateCount))]
    [NotifyPropertyChangedFor(nameof(HasHiddenStaffGates))]
    [NotifyPropertyChangedFor(nameof(AccountSecurityLocked))]
    public partial SessionResponse? Session { get; set; }

    [ObservableProperty]
    public partial SessionResponse? ServerProbe { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSwitchPortalMode))]
    [NotifyPropertyChangedFor(nameof(ActiveGateLogoUri))]
    [NotifyPropertyChangedFor(nameof(ActiveGateLogoDarkUri))]
    [NotifyPropertyChangedFor(nameof(ActiveGateBannerUri))]
    [NotifyPropertyChangedFor(nameof(ActiveGateBannerDarkUri))]
    [NotifyPropertyChangedFor(nameof(ActiveGateLogoMode))]
    [NotifyPropertyChangedFor(nameof(ActiveGateCustomDomain))]
    [NotifyPropertyChangedFor(nameof(ShowActiveGateLogo))]
    [NotifyPropertyChangedFor(nameof(ShowActiveGateSiteName))]
    [NotifyPropertyChangedFor(nameof(ActiveGateSupportsLiveRelays))]
    [NotifyPropertyChangedFor(nameof(ActiveGateSupportsServerInitiated))]
    [NotifyPropertyChangedFor(nameof(ActiveGateUsesFullImageSync))]
    public partial GateInfoDto? ActiveGate { get; set; }

    /// <summary>False when the active gate's connection type has no live relays (IM Server Modem, Local RS-232).</summary>
    public bool ActiveGateSupportsLiveRelays => ActiveGate?.Capabilities.LiveRelays == true;

    /// <summary>False when the active gate is synced from a desktop browser via Web Serial (Local RS-232).</summary>
    public bool ActiveGateSupportsServerInitiated => ActiveGate?.Capabilities.ServerInitiated == true;

    public bool ActiveGateUsesFullImageSync => ActiveGate?.Capabilities.FullImageSync == true;

    public bool CanSwitchPortalMode =>
        Session?.HasPortalUnit == true
        && Session?.IsResidentOnly != true
        && ActiveGate is not null;

    public string? HubOrigin => Session?.HubOrigin;

    public int? VerifiedGateCount => Session?.VerifiedGateCount;

    public bool HasHiddenStaffGates => Session?.HasHiddenStaffGates == true;

    public bool AccountSecurityLocked => Session?.AccountSecurityLocked == true;

    public string? ActiveGateCustomDomain => ActiveGate?.CustomDomain;

    public Uri? ActiveGateLogoUri =>
        ResolveActiveGateBrand(BrandSurface.Compact, isDark: false).Uri;

    public Uri? ActiveGateLogoDarkUri =>
        ServerUrlHelper.ResolveBrandingImageUri(_sessionStore.Current.ServerUrl, ActiveGate?.LogoDarkUrl);

    public Uri? ActiveGateBannerUri =>
        ServerUrlHelper.ResolveBrandingImageUri(_sessionStore.Current.ServerUrl, ActiveGate?.BannerUrl);

    public Uri? ActiveGateBannerDarkUri =>
        ServerUrlHelper.ResolveBrandingImageUri(_sessionStore.Current.ServerUrl, ActiveGate?.BannerDarkUrl);

    public ResolvedBrandUri ResolveActiveGateBrand(BrandSurface surface, bool isDark) =>
        BrandHelper.ResolveBrandUri(
            _sessionStore.Current.ServerUrl,
            surface,
            isDark,
            ActiveGate?.LogoUrl,
            ActiveGate?.LogoDarkUrl,
            ActiveGate?.BannerUrl,
            ActiveGate?.BannerDarkUrl,
            ActiveGateLogoMode);

    public string ActiveGateLogoMode =>
        !string.IsNullOrWhiteSpace(ActiveGate?.LogoMode) ? ActiveGate!.LogoMode : "with_name";

    public bool ShowActiveGateLogo => ActiveGateLogoUri is not null;

    public bool ShowActiveGateSiteName
    {
        get
        {
            var resolved = ResolveActiveGateBrand(BrandSurface.Compact, isDark: false);
            return BrandHelper.ShouldShowGateName(resolved.Uri is not null, resolved.IsBanner, ActiveGateLogoMode);
        }
    }

    public void UpdateActiveGateBranding(string? logoUrl, string? logoMode, string? logoSlug) =>
        UpdateActiveGateBranding(
            logoUrl,
            ActiveGate?.LogoDarkUrl,
            ActiveGate?.BannerUrl,
            ActiveGate?.BannerDarkUrl,
            logoMode,
            logoSlug);

    public void UpdateActiveGateBranding(
        string? logoUrl,
        string? logoDarkUrl,
        string? bannerUrl,
        string? bannerDarkUrl,
        string? logoMode,
        string? logoSlug)
    {
        if (ActiveGate is null)
        {
            return;
        }

        var normalizedMode = string.IsNullOrWhiteSpace(logoMode) ? "with_name" : logoMode;
        var updatedGate = ActiveGate with
        {
            LogoUrl = logoUrl,
            LogoDarkUrl = logoDarkUrl,
            BannerUrl = bannerUrl,
            BannerDarkUrl = bannerDarkUrl,
            LogoMode = normalizedMode,
            LogoSlug = logoSlug,
        };
        ActiveGate = updatedGate;

        if (Session?.Gate is not null
            && string.Equals(Session.Gate.PhoneNumber, updatedGate.PhoneNumber, StringComparison.Ordinal))
        {
            Session = Session with { Gate = updatedGate };
        }
    }

    // Applies a saved connection profile to the active gate (and matching Session.Gate), then refreshes relays from session.
    public async Task ApplySavedGateConnectionAsync(string gatePhone, GateLoginDto login, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(login);
        if (ActiveGate is null || !string.Equals(ActiveGate.PhoneNumber, gatePhone, StringComparison.Ordinal))
        {
            return;
        }

        var normalized = ConnTypeHelper.Normalize(login.ConnType);
        var nextCapabilities = login.Capabilities ?? GateCapabilities.EmptyRestricted;
        var nextModel = string.IsNullOrWhiteSpace(login.BoardModel) ? null : login.BoardModel.Trim();
        var nextRevision = string.IsNullOrWhiteSpace(login.BoardRevision) ? null : login.BoardRevision.Trim();
        var nextMemPlus = string.IsNullOrWhiteSpace(login.MemPlus) ? null : login.MemPlus.Trim();

        var updatedGate = ActiveGate with
        {
            ConnType = normalized,
            Capabilities = nextCapabilities,
            BoardModel = nextModel,
            BoardRevision = nextRevision,
            MemPlus = nextMemPlus,
            DkCloudEnabled = login.DkCloudEnabled,
        };
        ActiveGate = updatedGate;

        if (Session?.Gate is not null
            && string.Equals(Session.Gate.PhoneNumber, gatePhone, StringComparison.Ordinal))
        {
            Session = Session with { Gate = updatedGate };
        }

        await RefreshActiveGateFromServerAsync(gatePhone, ct);
    }

    /// <summary>Authoritative ordered session/gate reload shared by own saves and SSE <c>gate</c> events.</summary>
    public async Task RefreshActiveGateFromServerAsync(string gatePhone, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(gatePhone)
            || ActiveGate is null
            || !string.Equals(ActiveGate.PhoneNumber, gatePhone, StringComparison.Ordinal))
        {
            return;
        }

        var seq = Interlocked.Increment(ref _gateRefreshSequence);
        var navVersion = Volatile.Read(ref _navigationVersion);
        var refreshedSession = await _api.GetSessionAsync(ct);

        if (seq != Volatile.Read(ref _gateRefreshSequence)
            || navVersion != Volatile.Read(ref _navigationVersion)
            || !refreshedSession.LoggedIn
            || refreshedSession.Gate is null
            || !string.Equals(refreshedSession.Gate.PhoneNumber, gatePhone, StringComparison.Ordinal)
            || ActiveGate is null
            || !string.Equals(ActiveGate.PhoneNumber, gatePhone, StringComparison.Ordinal))
        {
            return;
        }

        var refreshed = refreshedSession.Gate;
        var mergedGate = ActiveGate with
        {
            ConnType = refreshed.ConnType,
            Capabilities = refreshed.Capabilities,
            OpenableRelays = refreshed.OpenableRelays,
            BoardModel = refreshed.BoardModel,
            BoardRevision = refreshed.BoardRevision,
            MemPlus = refreshed.MemPlus,
            BoardInfo = refreshed.BoardInfo,
            DkCloudEnabled = refreshed.DkCloudEnabled,
        };
        ActiveGate = mergedGate;

        if (Session?.Gate is not null
            && string.Equals(Session.Gate.PhoneNumber, gatePhone, StringComparison.Ordinal))
        {
            Session = Session with { Gate = mergedGate };
        }
    }

    public void ApplyGateEvent(string phone, GateEventPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (ActiveGate is null
            || string.IsNullOrWhiteSpace(phone)
            || !string.Equals(ActiveGate.PhoneNumber, phone, StringComparison.Ordinal))
        {
            return;
        }

        Interlocked.Increment(ref _gateRefreshSequence);
        var nextConnType = ConnTypeHelper.Normalize(payload.ConnType);
        var nextCaps = payload.Capabilities ?? GateCapabilities.EmptyRestricted;
        if (string.Equals(ActiveGate.ConnType, nextConnType, StringComparison.Ordinal)
            && ActiveGate.DkCloudEnabled == payload.DkCloudEnabled
            && Equals(ActiveGate.Capabilities, nextCaps))
        {
            return;
        }

        var updatedGate = ActiveGate with
        {
            ConnType = nextConnType,
            DkCloudEnabled = payload.DkCloudEnabled,
            Capabilities = nextCaps,
        };
        ActiveGate = updatedGate;

        if (Session?.Gate is not null
            && string.Equals(Session.Gate.PhoneNumber, phone, StringComparison.Ordinal))
        {
            Session = Session with { Gate = updatedGate };
        }
    }

    public void UpdateActiveGateCustomDomain(string? customDomain)
    {
        if (ActiveGate is null)
        {
            return;
        }

        var normalized = string.IsNullOrWhiteSpace(customDomain) ? null : customDomain.Trim().ToLowerInvariant();
        if (string.Equals(ActiveGate.CustomDomain, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var updatedGate = ActiveGate with { CustomDomain = normalized };
        ActiveGate = updatedGate;

        if (Session?.Gate is not null
            && string.Equals(Session.Gate.PhoneNumber, updatedGate.PhoneNumber, StringComparison.Ordinal))
        {
            Session = Session with { Gate = updatedGate };
        }
    }

    [ObservableProperty]
    public partial AppThemePreference Theme { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    [ObservableProperty]
    public partial string? StatusNotice { get; set; }

    /// <summary>
    /// Changes that failed after the user left their gate, one per line. Stays until dismissed or sign-out, so opening
    /// another gate does not erase it.
    /// </summary>
    [ObservableProperty]
    public partial string? FailedChangeNotice { get; set; }

    [ObservableProperty]
    public partial string? PendingServerUrl { get; set; }

    [ObservableProperty]
    public partial string? PendingGateSlug { get; set; }

    [ObservableProperty]
    public partial string? PendingInviteServerUrl { get; set; }

    [ObservableProperty]
    public partial string? PendingInviteToken { get; set; }

    [ObservableProperty]
    public partial string? PendingSocialVerifier { get; set; }

    [ObservableProperty]
    public partial string? PendingSocialUrl { get; set; }

    [ObservableProperty]
    public partial string? PendingConsoleApproveCode { get; set; }

    /// <summary>
    /// Confirmation callback invoked when a deep link targets a different server origin while signed in.
    /// Arguments are <c>(currentHost, newHost)</c>. Returning <c>true</c> signs out and switches servers;
    /// returning <c>false</c> (or leaving this unassigned) keeps the current session untouched.
    /// </summary>
    public Func<string, string, Task<bool>>? ConfirmServerSwitchAsync { get; set; }

    public event EventHandler<string>? SsoCallbackReceived;
    public event EventHandler<string>? SocialCallbackReceived;
    public event Action<string?, string?>? SocialLinkCompleted;
    public event EventHandler<string>? DeepLinkFailed;
    public event EventHandler<string>? ServerConfigured;
    public event EventHandler<string>? StatusNoticeReceived;
    public event EventHandler<string?>? ConsoleApproveRequested;

    /// <summary>
    /// Tracks the background session validation launched when <see cref="InitializeAsync"/>
    /// renders optimistically from cached last-gate metadata.
    /// </summary>
    public Task? BackgroundValidationTask { get; private set; }

    [RelayCommand]
    public void SwitchToPortalMode()
    {
        if (!CanSwitchPortalMode)
        {
            return;
        }

        ErrorMessage = null;
        CurrentScreen = AppScreen.ResidentPortal;
    }

    [RelayCommand]
    public void SwitchToStaffMode()
    {
        if (Session?.IsResidentOnly == true || ActiveGate is null)
        {
            return;
        }

        ErrorMessage = null;
        CurrentScreen = AppScreen.StaffConsole;
    }

    [RelayCommand]
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        var version = Interlocked.Increment(ref _navigationVersion);
        BackgroundValidationTask = null;
        IsBusy = true;
        ErrorMessage = null;
        StatusNotice = null;
        PendingConsoleApproveCode = null;
        CurrentScreen = AppScreen.Loading;

        try
        {
            var state = await _sessionStore.LoadAsync(ct);
            if (!IsCurrentVersion(version))
            {
                return;
            }

            Theme = state.Theme;

            var hadSavedServerUrl = !string.IsNullOrWhiteSpace(state.ServerUrl);
            if (!hadSavedServerUrl && !_sessionStore.LastLoadFailed)
            {
                state = await _sessionStore.UpdateAsync(
                    static current => current.WithoutCachedSummary() with
                    {
                        ServerUrl = DoorkingDefaults.DefaultServerUrl,
                        Token = null,
                        LastGatePhone = null,
                        BiometricKeyId = null,
                    },
                    ct);
                if (!IsCurrentVersion(version))
                {
                    return;
                }
            }

            if (!hadSavedServerUrl || !state.HasToken)
            {
                Session = null;
                ActiveGate = null;
                CurrentScreen = AppScreen.SignIn;
                return;
            }

            if (!state.WindowsHelloLockEnabled
                && !string.IsNullOrWhiteSpace(state.LastGatePhone)
                && !string.IsNullOrWhiteSpace(state.CachedGateRole))
            {
                var cachedSiteName = !string.IsNullOrWhiteSpace(state.CachedGateSiteName)
                    ? state.CachedGateSiteName
                    : state.CachedGateName ?? string.Empty;
                var cachedGate = new GateInfoDto(
                    state.LastGatePhone,
                    cachedSiteName,
                    string.Empty,
                    state.CachedGateRole);
                var cachedIsResidentOnly = state.CachedUserIsResidentOnly
                    ?? (state.CachedGatePortalOnly == true
                        || string.Equals(state.CachedGateRole, "resident", StringComparison.OrdinalIgnoreCase));
                var cachedSession = new SessionResponse
                {
                    LoggedIn = true,
                    User = state.CachedUserName ?? string.Empty,
                    Email = state.CachedUserEmail ?? string.Empty,
                    IsResidentOnly = cachedIsResidentOnly,
                    HasPortalUnit = state.CachedUserHasPortalUnit ?? cachedIsResidentOnly,
                    Gate = cachedGate,
                };

                Session = cachedSession;
                ActiveGate = cachedGate;
                CurrentScreen = ResolveGateScreen(cachedSession, cachedGate);
                IsBusy = false;

                BackgroundValidationTask = ValidateCachedSessionAsync(version, state.LastGatePhone);
                return;
            }

            var session = await _api.GetSessionAsync(PendingGateSlug, ct);
            if (!IsCurrentVersion(version))
            {
                return;
            }

            if (!session.LoggedIn)
            {
                ServerProbe = session;
            }

            await ApplySessionInternalAsync(session, version, ct);
        }
        catch (DoorkingApiException ex) when (ex.IsUnauthorized)
        {
            if (IsCurrentVersion(version))
            {
                Session = null;
                ActiveGate = null;
                CurrentScreen = AppScreen.SignIn;
                await ClearCachedSummarySafeAsync();
            }
        }
        catch (Exception ex)
        {
            if (IsCurrentVersion(version))
            {
                ErrorMessage = ex.Message;
                CurrentScreen = AppScreen.SignIn;
            }
        }
        finally
        {
            if (IsCurrentVersion(version))
            {
                IsBusy = false;
            }
        }
    }

    /// <summary>
    /// Refreshes <see cref="Session"/> (and <see cref="ActiveGate"/> when its phone matches) from
    /// <c>/api/session</c> without navigating away.
    /// </summary>
    public async Task RefreshSessionAsync(CancellationToken ct = default)
    {
        var version = Volatile.Read(ref _navigationVersion);
        var refreshed = await _api.GetSessionAsync(ct);
        if (!IsCurrentVersion(version) || _disposed || !refreshed.LoggedIn)
        {
            return;
        }

        Session = refreshed;
        if (refreshed.Gate is not null
            && ActiveGate is not null
            && string.Equals(ActiveGate.PhoneNumber, refreshed.Gate.PhoneNumber, StringComparison.Ordinal))
        {
            ActiveGate = refreshed.Gate;
            await SaveCachedSummaryIfChangedAsync(refreshed, refreshed.Gate, ct);
            return;
        }

        await SaveCachedSummaryIfChangedAsync(refreshed, null, ct);
    }

    public Task ApplySessionAsync(SessionResponse session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var version = Interlocked.Increment(ref _navigationVersion);
        return ApplySessionInternalAsync(session, version, ct);
    }

    private async Task ApplySessionInternalAsync(SessionResponse session, int version, CancellationToken ct)
    {
        if (!IsCurrentVersion(version))
        {
            return;
        }

        Session = session;
        ErrorMessage = null;

        if (!session.LoggedIn)
        {
            PendingConsoleApproveCode = null;
            ActiveGate = null;
            CurrentScreen = AppScreen.SignIn;
            await ClearCachedSummaryAsync(ct);
            return;
        }

        if (session.IsResidentOnly)
        {
            PendingConsoleApproveCode = null;
        }

        PendingGateSlug = null;
        PendingServerUrl = null;

        if (session.MustChangePassword)
        {
            PendingConsoleApproveCode = null;
            ActiveGate = null;
            CurrentScreen = AppScreen.ForcedPasswordChange;
            await ClearCachedSummaryAsync(ct);
            return;
        }

        if (session.Gate is not null)
        {
            ActiveGate = session.Gate;
            CurrentScreen = ResolveGateScreen(session, session.Gate);
            await SaveCachedSummaryIfChangedAsync(session, session.Gate, ct);
            return;
        }

        await SaveCachedSummaryIfChangedAsync(session, null, ct);

        var gatesReply = await _api.ListGatesAsync(ct);
        if (!IsCurrentVersion(version))
        {
            return;
        }

        var lastPhone = _sessionStore.Current.LastGatePhone;

        GateInfoDto? autoGate = null;
        if (gatesReply.Gates.Count == 1)
        {
            autoGate = gatesReply.Gates[0];
        }
        else if (!string.IsNullOrWhiteSpace(lastPhone))
        {
            autoGate = gatesReply.Gates.FirstOrDefault(
                g => string.Equals(g.PhoneNumber, lastPhone, StringComparison.Ordinal));
        }

        if (autoGate is not null)
        {
            if (await OpenGateAsync(autoGate, ct) is OpenGateResult.Failed failed)
            {
                ActiveGate = null;
                CurrentScreen = AppScreen.GatePicker;
                ErrorMessage = failed.Message;
            }

            return;
        }

        await ClearCachedGateSummaryAsync(ct);
        ActiveGate = null;
        CurrentScreen = AppScreen.GatePicker;
    }

    private const string InvalidOpenGateReplyMessage = "The server returned an invalid gate selection response.";

    private static GateInfoDto? ValidatedReplyGate(OpenGateReply? reply, string expectedPhone)
    {
        var returned = reply?.Gate;
        if (returned is null
            || string.IsNullOrWhiteSpace(returned.PhoneNumber)
            || !string.Equals(returned.PhoneNumber.Trim(), expectedPhone.Trim(), StringComparison.Ordinal))
        {
            return null;
        }

        return returned;
    }

    public async Task<OpenGateResult> OpenGateAsync(GateInfoDto? gate, CancellationToken ct = default)
    {
        if (gate is null)
        {
            return new OpenGateResult.Failed("No gate was selected.");
        }

        if (IsSigningOut)
        {
            return new OpenGateResult.Superseded();
        }

        var version = Interlocked.Increment(ref _navigationVersion);
        IsBusy = true;
        ErrorMessage = null;

        try
        {
            var reply = await _api.OpenGateAsync(gate.PhoneNumber, ct);
            if (!IsCurrentVersion(version) || _disposed)
            {
                return new OpenGateResult.Superseded();
            }

            var openedGate = ValidatedReplyGate(reply, gate.PhoneNumber);
            if (openedGate is null)
            {
                return new OpenGateResult.Failed(InvalidOpenGateReplyMessage);
            }

            await SaveCachedSummaryIfChangedAsync(Session, openedGate, ct);
            if (!IsCurrentVersion(version) || _disposed)
            {
                return new OpenGateResult.Superseded();
            }

            ActiveGate = openedGate;
            CurrentScreen = ResolveGateScreen(Session, openedGate);
            return new OpenGateResult.Opened();
        }
        catch (Exception ex)
        {
            if (IsCurrentVersion(version) && !_disposed)
            {
                return new OpenGateResult.Failed(ex.Message);
            }

            return new OpenGateResult.Superseded();
        }
        finally
        {
            if (IsCurrentVersion(version) && !_disposed)
            {
                IsBusy = false;
            }
        }
    }

    /// <summary>
    /// Closes <paramref name="gatePhone"/> after its data was deleted. Does nothing if the user has opened another gate, or
    /// is already leaving this one: closing it then would stop a sign-out halfway.
    /// </summary>
    public Task CloseDeletedGateAsync(string gatePhone, CancellationToken ct = default) =>
        !IsBusy && string.Equals(ActiveGate?.PhoneNumber, gatePhone, StringComparison.Ordinal)
            ? CloseGateAsync(ct)
            : Task.CompletedTask;

    [RelayCommand]
    public async Task CloseGateAsync(CancellationToken ct = default)
    {
        if (IsSigningOut)
        {
            return;
        }

        var version = Interlocked.Increment(ref _navigationVersion);
        IsBusy = true;
        ErrorMessage = null;

        try
        {
            await _api.CloseGateAsync(ct);
            if (!IsCurrentVersion(version))
            {
                return;
            }

            ActiveGate = null;
            CurrentScreen = AppScreen.GatePicker;
        }
        catch (Exception ex)
        {
            if (IsCurrentVersion(version))
            {
                ErrorMessage = ex.Message;
            }
        }
        finally
        {
            if (IsCurrentVersion(version))
            {
                IsBusy = false;
            }
        }
    }

    [RelayCommand]
    public async Task SignOutAsync(CancellationToken ct = default) =>
        await SignOutCoreAsync(destination: null, ct);

    // A running sign-out always ends on the sign-in page. Opening or closing a gate cannot replace it, and the server
    // ending the session during it is expected.
    private bool IsSigningOut => Volatile.Read(ref _signOut) is not null;

    /// <summary>
    /// Signs out, lets <paramref name="destination"/> prepare the sign-in page, and opens it. Only one sign-out runs at a
    /// time: a second call joins it, and the newest destination replaces an older one. Returns true if the sign-in page
    /// opened for this <paramref name="destination"/>.
    /// </summary>
    private async Task<bool> SignOutCoreAsync(Func<Task>? destination, CancellationToken ct)
    {
        if (destination is not null)
        {
            _signOutDestination = destination;
        }

        if (_signOut is { } running)
        {
            var opened = await running.Task;
            return destination is not null && ReferenceEquals(opened, destination);
        }

        var signOut = new TaskCompletionSource<Func<Task>?>();
        Func<Task>? openedFor = null;
        Volatile.Write(ref _signOut, signOut);
        Interlocked.Increment(ref _navigationVersion);
        IsBusy = true;
        ErrorMessage = null;
        StatusNotice = null;
        PendingConsoleApproveCode = null;

        try
        {
            if (_sessionStore.Current.HasToken)
            {
                try
                {
                    await _api.SignOutAsync(ct);
                }
                catch
                {
                    // Always clear local auth even if server sign-out fails.
                }
            }

            await _sessionStore.ClearAuthAsync(ct);
            ClearGateResources();
            await ClearCachedSummaryAsync(ct);
            PendingServerUrl = null;
            PendingGateSlug = null;
            PendingSocialVerifier = null;
            PendingSocialUrl = null;

            Func<Task>? prepared = null;
            while (_signOutDestination is { } next)
            {
                _signOutDestination = null;
                await next();
                prepared = next;
            }

            Session = null;
            ActiveGate = null;
            CurrentScreen = AppScreen.SignIn;
            openedFor = prepared;
            return destination is not null && ReferenceEquals(openedFor, destination);
        }
        finally
        {
            _signOutDestination = null;
            Volatile.Write(ref _signOut, null);
            IsBusy = false;
            signOut.SetResult(openedFor);
        }
    }

    public async Task<SessionResponse> ProbeServerAsync(string serverUrl, CancellationToken ct = default)
    {
        var normalized = ServerUrlHelper.NormalizeServerUrl(serverUrl);
        if (!ServerUrlHelper.TryParseServerUri(normalized, out _))
        {
            throw new ArgumentException("Enter a valid server URL.", nameof(serverUrl));
        }

        var pendingTarget = !string.IsNullOrWhiteSpace(PendingServerUrl)
            ? PendingServerUrl
            : _sessionStore.Current.ServerUrl;
        if (!string.IsNullOrWhiteSpace(PendingGateSlug)
            && !string.IsNullOrWhiteSpace(pendingTarget)
            && !ServerUrlHelper.OriginsMatch(pendingTarget, normalized))
        {
            PendingGateSlug = null;
            PendingServerUrl = null;
        }

        await _sessionStore.UpdateAsync(current => current with { ServerUrl = normalized }, ct);
        var probe = await _api.GetSessionAsync(PendingGateSlug, ct);
        ServerProbe = probe;
        return probe;
    }

    public void ClearPendingGateSlug()
    {
        PendingGateSlug = null;
        PendingServerUrl = null;
    }

    public void ClearPendingConsoleApproveCode() => PendingConsoleApproveCode = null;

    public async Task<SessionResponse> CompleteFirstSetupAsync(
        string serverUrl,
        FirstSetupRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var normalized = ServerUrlHelper.NormalizeServerUrl(serverUrl);
        if (!ServerUrlHelper.TryParseServerUri(normalized, out _))
        {
            throw new ArgumentException("Enter a valid server URL.", nameof(serverUrl));
        }

        await _sessionStore.UpdateAsync(current => current with { ServerUrl = normalized }, ct);
        var login = await _api.FirstSetupAsync(request, ct);
        if (string.IsNullOrWhiteSpace(login.SessionToken))
        {
            throw new InvalidOperationException("Server did not issue a bearer session token.");
        }

        await _sessionStore.UpdateAsync(
            current => current with { ServerUrl = normalized, Token = login.SessionToken },
            ct);

        ServerProbe = null;
        var session = await _api.GetSessionAsync(ct);
        await ApplySessionAsync(session, ct);
        return session;
    }

    public async Task<OkResponse> RequestPasswordResetAsync(
        string serverUrl,
        string identifier,
        CancellationToken ct = default)
    {
        var normalized = ServerUrlHelper.NormalizeServerUrl(serverUrl);
        if (!ServerUrlHelper.TryParseServerUri(normalized, out _))
        {
            throw new ArgumentException("Enter a valid server URL.", nameof(serverUrl));
        }

        await _sessionStore.UpdateAsync(current => current with { ServerUrl = normalized }, ct);
        return await _api.RequestPasswordResetAsync(identifier.Trim(), ct);
    }

    public async Task<JsonElement> GetPasskeyLoginOptionsAsync(string serverUrl, CancellationToken ct = default)
    {
        var normalized = ServerUrlHelper.NormalizeServerUrl(serverUrl);
        if (!ServerUrlHelper.TryParseServerUri(normalized, out _))
        {
            throw new ArgumentException("Enter a valid server URL.", nameof(serverUrl));
        }

        await _sessionStore.UpdateAsync(current => current with { ServerUrl = normalized }, ct);
        return await _api.GetPasskeyLoginOptionsAsync(ct);
    }

    public async Task<SessionResponse> CompletePasskeySignInAsync(
        string serverUrl,
        JsonElement assertionResponse,
        CancellationToken ct = default)
    {
        var normalized = ServerUrlHelper.NormalizeServerUrl(serverUrl);
        if (!ServerUrlHelper.TryParseServerUri(normalized, out _))
        {
            throw new ArgumentException("Enter a valid server URL.", nameof(serverUrl));
        }

        await _sessionStore.UpdateAsync(current => current with { ServerUrl = normalized }, ct);
        var login = await _api.VerifyPasskeyLoginAsync(assertionResponse, ct);
        if (string.IsNullOrWhiteSpace(login.SessionToken))
        {
            throw new InvalidOperationException("Server did not issue a bearer session token.");
        }

        await _sessionStore.UpdateAsync(
            current => current with { ServerUrl = normalized, Token = login.SessionToken },
            ct);

        ServerProbe = null;
        var session = await _api.GetSessionAsync(ct);
        await ApplySessionAsync(session, ct);
        return session;
    }

    public string? GetWebAuthnOrigin(string? serverUrlOverride = null)
    {
        var raw = string.IsNullOrWhiteSpace(serverUrlOverride)
            ? _sessionStore.Current.ServerUrl
            : serverUrlOverride;
        return ServerUrlHelper.TryParseServerUri(raw, out _)
            ? WebAuthnPayloadHelper.NormalizeOrigin(raw)
            : null;
    }

    public Uri GetPrivacyPolicyUri(string? serverUrlOverride = null)
    {
        var raw = serverUrlOverride ?? _sessionStore.Current.ServerUrl;
        return ServerUrlHelper.GetPrivacyPolicyUri(raw);
    }

    private bool IsSignedIn => Session?.LoggedIn == true || _sessionStore.Current.HasToken;

    private bool SwitchesServer(string serverUrl) =>
        IsSignedIn && !ServerUrlHelper.OriginsMatch(_sessionStore.Current.ServerUrl, serverUrl);

    private async Task<bool> ConfirmSwitchToAsync(string serverUrl) =>
        ConfirmServerSwitchAsync is not null
        && await ConfirmServerSwitchAsync(
            ServerUrlHelper.GetDisplayHost(_sessionStore.Current.ServerUrl),
            ServerUrlHelper.GetDisplayHost(serverUrl));

    public async Task HandleDeepLinkAsync(Uri? uri, CancellationToken ct = default)
    {
        var parsed = DeepLinkParser.Parse(uri);
        switch (parsed)
        {
            case DeepLinkResult.Configure configure:
                if (IsSignedIn && !IsSigningOut && ServerUrlHelper.OriginsMatch(_sessionStore.Current.ServerUrl, configure.ServerUrl))
                {
                    ErrorMessage = null;
                    var host = ServerUrlHelper.GetDisplayHost(configure.ServerUrl);
                    var notice = $"Already connected to {host}.";
                    StatusNotice = notice;
                    StatusNoticeReceived?.Invoke(this, notice);
                    return;
                }

                var leavesServer = SwitchesServer(configure.ServerUrl);
                if (leavesServer && !await ConfirmSwitchToAsync(configure.ServerUrl))
                {
                    return;
                }

                if (leavesServer || IsSigningOut)
                {
                    var switched = await SignOutCoreAsync(
                        async () =>
                        {
                            await _sessionStore.UpdateAsync(current => current with { ServerUrl = configure.ServerUrl }, ct);
                            PendingInviteServerUrl = null;
                            PendingInviteToken = null;
                            PendingServerUrl = configure.ServerUrl;
                            PendingGateSlug = configure.GateSlug;
                        },
                        ct);
                    if (switched)
                    {
                        ServerConfigured?.Invoke(this, configure.ServerUrl);
                    }
                    return;
                }

                StopRunningNavigation();
                ErrorMessage = null;
                StatusNotice = null;
                PendingInviteServerUrl = null;
                PendingInviteToken = null;
                await _sessionStore.UpdateAsync(current => current with { ServerUrl = configure.ServerUrl }, ct);
                PendingServerUrl = configure.ServerUrl;
                PendingGateSlug = configure.GateSlug;
                CurrentScreen = AppScreen.SignIn;
                ServerConfigured?.Invoke(this, configure.ServerUrl);
                break;

            case DeepLinkResult.Invite invite:
                var switchesServer = SwitchesServer(invite.ServerUrl);
                if (switchesServer && !await ConfirmSwitchToAsync(invite.ServerUrl))
                {
                    return;
                }

                if (switchesServer || IsSigningOut)
                {
                    await SignOutCoreAsync(
                        async () =>
                        {
                            await _sessionStore.UpdateAsync(current => current with { ServerUrl = invite.ServerUrl }, ct);
                            PendingServerUrl = null;
                            PendingGateSlug = null;
                            PendingInviteServerUrl = invite.ServerUrl;
                            PendingInviteToken = invite.Token;
                        },
                        ct);
                    return;
                }

                StopRunningNavigation();
                PendingServerUrl = null;
                PendingGateSlug = null;
                PendingInviteServerUrl = invite.ServerUrl;
                PendingInviteToken = invite.Token;
                ErrorMessage = null;
                StatusNotice = null;
                CurrentScreen = AppScreen.SignIn;
                break;

            case DeepLinkResult.SsoCallback callback:
                ErrorMessage = null;
                SsoCallbackReceived?.Invoke(this, callback.Code);
                break;

            case DeepLinkResult.SocialCallback callback:
                if (!string.IsNullOrWhiteSpace(callback.Linked))
                {
                    ErrorMessage = null;
                    if (SocialLinkCompleted is not null)
                    {
                        SocialLinkCompleted.Invoke(callback.Linked, null);
                    }
                    else
                    {
                        var notice = DeepLinkParser.FormatSocialLinkedNotice(callback.Linked);
                        StatusNotice = notice;
                        StatusNoticeReceived?.Invoke(this, notice);
                    }
                    break;
                }

                if (!string.IsNullOrWhiteSpace(callback.Error))
                {
                    var mappedError = DeepLinkParser.MapSocialError(callback.Error);
                    if (IsSignedIn && string.IsNullOrWhiteSpace(PendingSocialVerifier))
                    {
                        StatusNotice = null;
                        if (SocialLinkCompleted is not null)
                        {
                            SocialLinkCompleted.Invoke(null, mappedError);
                        }
                        else
                        {
                            ErrorMessage = mappedError;
                            DeepLinkFailed?.Invoke(this, mappedError);
                        }
                    }
                    else
                    {
                        PendingSocialVerifier = null;
                        PendingSocialUrl = null;
                        StatusNotice = null;
                        ErrorMessage = mappedError;
                        DeepLinkFailed?.Invoke(this, mappedError);
                    }
                    break;
                }

                ErrorMessage = null;
                if (!string.IsNullOrWhiteSpace(callback.Code))
                {
                    if (!string.IsNullOrWhiteSpace(PendingSocialVerifier))
                    {
                        await CompleteSocialCallbackAsync(callback.Code, ct);
                    }
                    else
                    {
                        SocialCallbackReceived?.Invoke(this, callback.Code);
                    }
                }
                break;

            case DeepLinkResult.ConsoleApprove approve:
                {
                    var isStaffSession = (Session?.LoggedIn == true || (Session is null && _sessionStore.Current.HasToken))
                        && Session?.IsResidentOnly != true
                        && _sessionStore.Current.CachedUserIsResidentOnly != true;
                    if (!isStaffSession)
                    {
                        const string msg = "Sign in with a staff account to approve a bridge console sign-in.";
                        StatusNotice = null;
                        ErrorMessage = msg;
                        DeepLinkFailed?.Invoke(this, msg);
                        break;
                    }

                    await ViewModelSyncHelper.InvokeOnContextAsync(_syncContext, () =>
                    {
                        ErrorMessage = null;
                        PendingConsoleApproveCode = approve.Code ?? string.Empty;
                        ConsoleApproveRequested?.Invoke(this, PendingConsoleApproveCode);
                    });
                    break;
                }

            case DeepLinkResult.Invalid invalid:
                StatusNotice = null;
                ErrorMessage = invalid.Reason;
                DeepLinkFailed?.Invoke(this, invalid.Reason);
                break;
        }
    }

    public async Task<bool> CompleteSocialCallbackAsync(string code, CancellationToken ct = default)
    {
        var verifier = PendingSocialVerifier;
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(verifier))
        {
            ErrorMessage = "No active social sign-in flow to complete.";
            return false;
        }

        PendingSocialVerifier = null;
        PendingSocialUrl = null;
        IsBusy = true;
        ErrorMessage = null;
        StatusNotice = null;
        PendingConsoleApproveCode = null;

        try
        {
            var exchange = await _api.ExchangeSocialNativeAsync(code, verifier, ct);
            if (!exchange.Ok || string.IsNullOrWhiteSpace(exchange.SessionToken))
            {
                ErrorMessage = string.IsNullOrWhiteSpace(exchange.Error)
                    ? "Social sign-in did not return a session token."
                    : exchange.Error;
                return false;
            }

            await _sessionStore.UpdateAsync(
                current => current with { Token = exchange.SessionToken },
                ct);

            PendingInviteToken = null;
            PendingInviteServerUrl = null;
            ServerProbe = null;

            var session = await _api.GetSessionAsync(ct);
            await ApplySessionAsync(session, ct);
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    // A replaced navigation no longer clears the busy flag itself.
    private void StopRunningNavigation()
    {
        Interlocked.Increment(ref _navigationVersion);
        IsBusy = false;
    }

    private bool IsCurrentVersion(int version) =>
        Volatile.Read(ref _navigationVersion) == version;

    private async Task ValidateCachedSessionAsync(int version, string cachedGatePhone)
    {
        try
        {
            var session = await _api.GetSessionAsync();
            if (!IsCurrentVersion(version) || _disposed)
            {
                return;
            }

            if (!session.LoggedIn)
            {
                PendingConsoleApproveCode = null;
                Session = null;
                ActiveGate = null;
                CurrentScreen = AppScreen.SignIn;
                await ClearCachedSummarySafeAsync();
                return;
            }

            if (session.MustChangePassword)
            {
                PendingConsoleApproveCode = null;
                Session = session;
                ActiveGate = null;
                CurrentScreen = AppScreen.ForcedPasswordChange;
                await ClearCachedSummarySafeAsync();
                return;
            }

            if (session.IsResidentOnly)
            {
                PendingConsoleApproveCode = null;
            }

            if (session.Gate is not null
                && string.Equals(session.Gate.PhoneNumber, cachedGatePhone, StringComparison.Ordinal))
            {
                await SaveCachedSummaryIfChangedAsync(session, session.Gate, CancellationToken.None);
                if (!IsCurrentVersion(version) || _disposed)
                {
                    return;
                }

                ApplyValidatedGate(session, session.Gate);
                return;
            }

            var gatesReply = await _api.ListGatesAsync();
            if (!IsCurrentVersion(version) || _disposed)
            {
                return;
            }

            var matchingGate = gatesReply.Gates.FirstOrDefault(
                g => string.Equals(g.PhoneNumber, cachedGatePhone, StringComparison.Ordinal));

            var candidate = matchingGate ?? (gatesReply.Gates.Count == 1 ? gatesReply.Gates[0] : null);
            if (candidate is not null)
            {
                OpenGateReply? reply;
                try
                {
                    reply = await _api.OpenGateAsync(candidate.PhoneNumber);
                }
                catch (JsonException)
                {
                    reply = null;
                }

                if (!IsCurrentVersion(version) || _disposed)
                {
                    return;
                }

                var openedGate = reply is not null ? ValidatedReplyGate(reply, candidate.PhoneNumber) : null;
                if (openedGate is not null)
                {
                    await SaveCachedSummaryIfChangedAsync(session, openedGate, CancellationToken.None);
                    if (!IsCurrentVersion(version) || _disposed)
                    {
                        return;
                    }

                    if (matchingGate is not null)
                    {
                        ApplyValidatedGate(session, openedGate);
                    }
                    else
                    {
                        Session = session;
                        ActiveGate = openedGate;
                        CurrentScreen = ResolveGateScreen(session, openedGate);
                    }

                    return;
                }

                ErrorMessage = InvalidOpenGateReplyMessage;
                if (matchingGate is not null)
                {
                    return;
                }
            }

            await ClearCachedGateSummaryAsync(CancellationToken.None);
            if (!IsCurrentVersion(version) || _disposed)
            {
                return;
            }

            Session = session;
            ActiveGate = null;
            CurrentScreen = AppScreen.GatePicker;
        }
        catch (DoorkingApiException ex) when (ex.IsUnauthorized)
        {
            if (!IsCurrentVersion(version) || _disposed)
            {
                return;
            }

            Session = null;
            ActiveGate = null;
            CurrentScreen = AppScreen.SignIn;
            await ClearCachedSummarySafeAsync();
        }
        catch (OperationCanceledException)
        {
            // Ignore cancellation during background validation.
        }
        catch (Exception ex)
        {
            if (IsCurrentVersion(version) && !_disposed)
            {
                ErrorMessage = ex.Message;
            }
        }
    }

    private void ApplyValidatedGate(SessionResponse session, GateInfoDto gate)
    {
        Session = session;
        ActiveGate = gate;

        var resolvedScreen = ResolveGateScreen(session, gate);
        if (resolvedScreen == AppScreen.ResidentPortal)
        {
            CurrentScreen = AppScreen.ResidentPortal;
        }
        else if (CurrentScreen == AppScreen.ResidentPortal && CanSwitchPortalMode)
        {
            // Preserve user's explicit portal mode switch made before validation finished.
        }
        else
        {
            CurrentScreen = resolvedScreen;
        }
    }

    private Task<SessionState> SaveCachedSummaryIfChangedAsync(
        SessionResponse? session,
        GateInfoDto? gate,
        CancellationToken ct) =>
        _sessionStore.UpdateAsync(
            current => current with
            {
                LastGatePhone = gate is not null ? gate.PhoneNumber : current.LastGatePhone,
                CachedUserEmail = session is not null ? session.Email : current.CachedUserEmail,
                CachedUserName = session is not null ? session.User : current.CachedUserName,
                CachedUserIsResidentOnly = session is not null ? session.IsResidentOnly : current.CachedUserIsResidentOnly,
                CachedUserHasPortalUnit = session is not null ? session.HasPortalUnit : current.CachedUserHasPortalUnit,
                CachedGateName = gate is not null ? gate.SiteName : current.CachedGateName,
                CachedGateSiteName = gate is not null ? gate.SiteName : current.CachedGateSiteName,
                CachedGateRole = gate is not null ? gate.Role : current.CachedGateRole,
                CachedGatePortalOnly = gate is not null
                    ? string.Equals(gate.Role, "resident", StringComparison.OrdinalIgnoreCase)
                    : current.CachedGatePortalOnly,
            },
            ct);

    private Task<SessionState> ClearCachedSummaryAsync(CancellationToken ct = default) =>
        _sessionStore.UpdateAsync(static current => current.WithoutCachedSummary(), ct);

    private Task<SessionState> ClearCachedGateSummaryAsync(CancellationToken ct = default) =>
        _sessionStore.UpdateAsync(
            static current => current with
            {
                LastGatePhone = null,
                CachedGateName = null,
                CachedGateSiteName = null,
                CachedGateRole = null,
                CachedGatePortalOnly = null,
            },
            ct);

    private async Task ClearCachedSummarySafeAsync()
    {
        try
        {
            await ClearCachedSummaryAsync(CancellationToken.None);
        }
        catch
        {
            // Never throw from background cache cleanup.
        }
    }

    private static AppScreen ResolveGateScreen(SessionResponse? session, GateInfoDto gate)
    {
        if (session?.IsResidentOnly == true
            || string.Equals(gate.Role, "resident", StringComparison.OrdinalIgnoreCase))
        {
            return AppScreen.ResidentPortal;
        }

        return AppScreen.StaffConsole;
    }

    private void OnSessionExpired(object? sender, EventArgs e)
    {
        if (IsSigningOut)
        {
            return;
        }

        Interlocked.Increment(ref _navigationVersion);
        _ = ClearCachedSummarySafeAsync();

        ViewModelSyncHelper.PostToContext(_syncContext, () =>
        {
            ClearGateResources();
            PendingConsoleApproveCode = null;
            Session = null;
            ActiveGate = null;
            ErrorMessage = "Your session expired. Please sign in again.";
            CurrentScreen = AppScreen.SignIn;
            IsBusy = false; // The navigation this one replaced no longer does.
        });
    }

    private void OnMustChangePasswordRequired(object? sender, EventArgs e)
    {
        if (IsSigningOut)
        {
            return;
        }

        Interlocked.Increment(ref _navigationVersion);
        _ = ClearCachedSummarySafeAsync();

        ViewModelSyncHelper.PostToContext(_syncContext, () =>
        {
            ClearGateResources();
            ActiveGate = null;
            CurrentScreen = AppScreen.ForcedPasswordChange;
            IsBusy = false; // The navigation this one replaced no longer does.
        });
    }

    private void OnSessionStateChanged(object? sender, SessionState state)
    {
        var server = NormalizeServerKey(state.ServerUrl);
        var token = state.Token;
        var sessionChanged = !string.Equals(_lastResourceServerUrl, server, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(_lastResourceToken, token, StringComparison.Ordinal);
        if (sessionChanged)
        {
            _lastResourceServerUrl = server;
            _lastResourceToken = token;
        }

        ViewModelSyncHelper.PostToContext(_syncContext, () =>
        {
            if (sessionChanged)
            {
                ClearGateResources();
            }

            Theme = state.Theme;
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _authHandler.SessionExpired -= OnSessionExpired;
        _authHandler.MustChangePasswordRequired -= OnMustChangePasswordRequired;
        _sessionStore.StateChanged -= OnSessionStateChanged;
        if (_resources is not null)
        {
            _resources.ChangeFailedUnseen -= OnGateChangeFailedUnseen;
            _resources.Cleared -= OnGateResourcesCleared;
        }
    }
}
