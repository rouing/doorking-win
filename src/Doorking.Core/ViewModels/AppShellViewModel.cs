using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Auth;
using Doorking.Core.Domain;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class AppShellViewModel : ObservableObject, IDisposable
{
    private readonly DoorkingApiClient _api;
    private readonly ISessionStore _sessionStore;
    private readonly DoorkingAuthHandler _authHandler;
    private readonly SynchronizationContext? _syncContext;
    private int _navigationVersion;
    private bool _disposed;

    public AppShellViewModel(
        DoorkingApiClient api,
        ISessionStore sessionStore,
        DoorkingAuthHandler authHandler)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _sessionStore = sessionStore ?? throw new ArgumentNullException(nameof(sessionStore));
        _authHandler = authHandler ?? throw new ArgumentNullException(nameof(authHandler));
        _syncContext = SynchronizationContext.Current;

        CurrentScreen = AppScreen.Loading;
        Theme = _sessionStore.Current.Theme;

        _authHandler.SessionExpired += OnSessionExpired;
        _authHandler.MustChangePasswordRequired += OnMustChangePasswordRequired;
        _sessionStore.StateChanged += OnSessionStateChanged;
    }

    [ObservableProperty]
    public partial AppScreen CurrentScreen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSwitchPortalMode))]
    public partial SessionResponse? Session { get; set; }

    [ObservableProperty]
    public partial SessionResponse? ServerProbe { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSwitchPortalMode))]
    public partial GateInfoDto? ActiveGate { get; set; }

    public bool CanSwitchPortalMode =>
        Session?.HasPortalUnit == true
        && Session?.IsResidentOnly != true
        && ActiveGate is not null;

    [ObservableProperty]
    public partial AppThemePreference Theme { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    [ObservableProperty]
    public partial string? PendingInviteServerUrl { get; set; }

    [ObservableProperty]
    public partial string? PendingInviteToken { get; set; }

    public event EventHandler<string>? SsoCallbackReceived;
    public event EventHandler<string>? DeepLinkFailed;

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
        CurrentScreen = AppScreen.Loading;

        try
        {
            var state = await _sessionStore.LoadAsync(ct);
            if (!IsCurrentVersion(version))
            {
                return;
            }

            Theme = state.Theme;

            if (string.IsNullOrWhiteSpace(state.ServerUrl) || !state.HasToken)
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

            var session = await _api.GetSessionAsync(ct);
            if (!IsCurrentVersion(version))
            {
                return;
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
            ActiveGate = null;
            CurrentScreen = AppScreen.SignIn;
            await ClearCachedSummaryAsync(ct);
            return;
        }

        if (session.MustChangePassword)
        {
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
            await OpenGateAsync(autoGate, ct);
            return;
        }

        await ClearCachedGateSummaryAsync(ct);
        ActiveGate = null;
        CurrentScreen = AppScreen.GatePicker;
    }

    [RelayCommand]
    public async Task OpenGateAsync(GateInfoDto? gate, CancellationToken ct = default)
    {
        if (gate is null)
        {
            return;
        }

        var version = Interlocked.Increment(ref _navigationVersion);
        IsBusy = true;
        ErrorMessage = null;

        try
        {
            await _api.OpenGateAsync(gate.PhoneNumber, ct);
            if (!IsCurrentVersion(version))
            {
                return;
            }

            await SaveCachedSummaryIfChangedAsync(Session, gate, ct);

            ActiveGate = gate;
            CurrentScreen = ResolveGateScreen(Session, gate);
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
    public async Task CloseGateAsync(CancellationToken ct = default)
    {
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
    public async Task SignOutAsync(CancellationToken ct = default)
    {
        var version = Interlocked.Increment(ref _navigationVersion);
        IsBusy = true;
        ErrorMessage = null;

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
            await ClearCachedSummaryAsync(ct);
            if (IsCurrentVersion(version))
            {
                Session = null;
                ActiveGate = null;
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

    public async Task<SessionResponse> ProbeServerAsync(string serverUrl, CancellationToken ct = default)
    {
        var normalized = ServerUrlHelper.NormalizeServerUrl(serverUrl);
        if (!ServerUrlHelper.TryParseServerUri(normalized, out _))
        {
            throw new ArgumentException("Enter a valid server URL.", nameof(serverUrl));
        }

        await _sessionStore.SaveAsync(_sessionStore.Current with { ServerUrl = normalized }, ct);
        var probe = await _api.GetSessionAsync(ct);
        ServerProbe = probe;
        return probe;
    }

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

        await _sessionStore.SaveAsync(_sessionStore.Current with { ServerUrl = normalized }, ct);
        var login = await _api.FirstSetupAsync(request, ct);
        if (string.IsNullOrWhiteSpace(login.SessionToken))
        {
            throw new InvalidOperationException("Server did not issue a bearer session token.");
        }

        await _sessionStore.SaveAsync(
            _sessionStore.Current with { ServerUrl = normalized, Token = login.SessionToken },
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

        await _sessionStore.SaveAsync(_sessionStore.Current with { ServerUrl = normalized }, ct);
        return await _api.RequestPasswordResetAsync(identifier.Trim(), ct);
    }

    public async Task<JsonElement> GetPasskeyLoginOptionsAsync(string serverUrl, CancellationToken ct = default)
    {
        var normalized = ServerUrlHelper.NormalizeServerUrl(serverUrl);
        if (!ServerUrlHelper.TryParseServerUri(normalized, out _))
        {
            throw new ArgumentException("Enter a valid server URL.", nameof(serverUrl));
        }

        await _sessionStore.SaveAsync(_sessionStore.Current with { ServerUrl = normalized }, ct);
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

        await _sessionStore.SaveAsync(_sessionStore.Current with { ServerUrl = normalized }, ct);
        var login = await _api.VerifyPasskeyLoginAsync(assertionResponse, ct);
        if (string.IsNullOrWhiteSpace(login.SessionToken))
        {
            throw new InvalidOperationException("Server did not issue a bearer session token.");
        }

        await _sessionStore.SaveAsync(
            _sessionStore.Current with { ServerUrl = normalized, Token = login.SessionToken },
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

    public Uri? GetPrivacyPolicyUri(string? serverUrlOverride = null)
    {
        var raw = string.IsNullOrWhiteSpace(serverUrlOverride)
            ? _sessionStore.Current.ServerUrl
            : serverUrlOverride;
        var normalized = ServerUrlHelper.NormalizeServerUrl(raw);
        if (!ServerUrlHelper.TryParseServerUri(normalized, out var baseUri) || baseUri is null)
        {
            return null;
        }

        return new Uri(new Uri(baseUri.ToString().TrimEnd('/') + "/"), "privacy");
    }

    public Task HandleDeepLinkAsync(Uri? uri, CancellationToken ct = default)
    {
        _ = ct;
        var parsed = DeepLinkParser.Parse(uri);
        switch (parsed)
        {
            case DeepLinkResult.Invite invite:
                Interlocked.Increment(ref _navigationVersion);
                PendingInviteServerUrl = invite.ServerUrl;
                PendingInviteToken = invite.Token;
                ErrorMessage = null;
                CurrentScreen = AppScreen.SignIn;
                break;

            case DeepLinkResult.SsoCallback callback:
                ErrorMessage = null;
                SsoCallbackReceived?.Invoke(this, callback.Code);
                break;

            case DeepLinkResult.Invalid invalid:
                ErrorMessage = invalid.Reason;
                DeepLinkFailed?.Invoke(this, invalid.Reason);
                break;
        }

        return Task.CompletedTask;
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
                Session = null;
                ActiveGate = null;
                CurrentScreen = AppScreen.SignIn;
                await ClearCachedSummarySafeAsync();
                return;
            }

            if (session.MustChangePassword)
            {
                Session = session;
                ActiveGate = null;
                CurrentScreen = AppScreen.ForcedPasswordChange;
                await ClearCachedSummarySafeAsync();
                return;
            }

            if (session.Gate is not null
                && string.Equals(session.Gate.PhoneNumber, cachedGatePhone, StringComparison.Ordinal))
            {
                ApplyValidatedGate(session, session.Gate);
                await SaveCachedSummaryIfChangedAsync(session, session.Gate, CancellationToken.None);
                return;
            }

            var gatesReply = await _api.ListGatesAsync();
            if (!IsCurrentVersion(version) || _disposed)
            {
                return;
            }

            var matchingGate = gatesReply.Gates.FirstOrDefault(
                g => string.Equals(g.PhoneNumber, cachedGatePhone, StringComparison.Ordinal));

            if (matchingGate is not null)
            {
                await _api.OpenGateAsync(matchingGate.PhoneNumber);
                if (!IsCurrentVersion(version) || _disposed)
                {
                    return;
                }

                ApplyValidatedGate(session, matchingGate);
                await SaveCachedSummaryIfChangedAsync(session, matchingGate, CancellationToken.None);
                return;
            }

            if (gatesReply.Gates.Count == 1)
            {
                var remainingGate = gatesReply.Gates[0];
                await _api.OpenGateAsync(remainingGate.PhoneNumber);
                if (!IsCurrentVersion(version) || _disposed)
                {
                    return;
                }

                Session = session;
                ActiveGate = remainingGate;
                CurrentScreen = ResolveGateScreen(session, remainingGate);
                await SaveCachedSummaryIfChangedAsync(session, remainingGate, CancellationToken.None);
                return;
            }

            Session = session;
            ActiveGate = null;
            CurrentScreen = AppScreen.GatePicker;
            await ClearCachedGateSummaryAsync(CancellationToken.None);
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

    private async Task SaveCachedSummaryIfChangedAsync(
        SessionResponse? session,
        GateInfoDto? gate,
        CancellationToken ct)
    {
        var current = _sessionStore.Current;
        var updated = current with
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
        };

        if (updated != current)
        {
            await _sessionStore.SaveAsync(updated, ct);
        }
    }

    private async Task ClearCachedSummaryAsync(CancellationToken ct = default)
    {
        var current = _sessionStore.Current;
        var cleared = current.WithoutCachedSummary();
        if (cleared != current)
        {
            await _sessionStore.SaveAsync(cleared, ct);
        }
    }

    private async Task ClearCachedGateSummaryAsync(CancellationToken ct = default)
    {
        var current = _sessionStore.Current;
        var cleared = current with
        {
            LastGatePhone = null,
            CachedGateName = null,
            CachedGateSiteName = null,
            CachedGateRole = null,
            CachedGatePortalOnly = null,
        };

        if (cleared != current)
        {
            await _sessionStore.SaveAsync(cleared, ct);
        }
    }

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
        Interlocked.Increment(ref _navigationVersion);
        _ = ClearCachedSummarySafeAsync();

        ViewModelSyncHelper.PostToContext(_syncContext, () =>
        {
            Session = null;
            ActiveGate = null;
            ErrorMessage = "Your session expired. Please sign in again.";
            CurrentScreen = AppScreen.SignIn;
        });
    }

    private void OnMustChangePasswordRequired(object? sender, EventArgs e)
    {
        Interlocked.Increment(ref _navigationVersion);
        _ = ClearCachedSummarySafeAsync();

        ViewModelSyncHelper.PostToContext(_syncContext, () =>
        {
            ActiveGate = null;
            CurrentScreen = AppScreen.ForcedPasswordChange;
        });
    }

    private void OnSessionStateChanged(object? sender, SessionState state)
    {
        ViewModelSyncHelper.PostToContext(_syncContext, () =>
        {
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
    }
}
