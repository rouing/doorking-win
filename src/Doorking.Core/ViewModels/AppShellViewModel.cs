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
        IsBusy = true;
        ErrorMessage = null;
        CurrentScreen = AppScreen.Loading;

        try
        {
            var state = await _sessionStore.LoadAsync(ct);
            Theme = state.Theme;

            if (string.IsNullOrWhiteSpace(state.ServerUrl) || !state.HasToken)
            {
                Session = null;
                ActiveGate = null;
                CurrentScreen = AppScreen.SignIn;
                return;
            }

            var session = await _api.GetSessionAsync(ct);
            await ApplySessionAsync(session, ct);
        }
        catch (DoorkingApiException ex) when (ex.IsUnauthorized)
        {
            Session = null;
            ActiveGate = null;
            CurrentScreen = AppScreen.SignIn;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            CurrentScreen = AppScreen.SignIn;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ApplySessionAsync(SessionResponse session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        Session = session;
        ErrorMessage = null;

        if (!session.LoggedIn)
        {
            ActiveGate = null;
            CurrentScreen = AppScreen.SignIn;
            return;
        }

        if (session.MustChangePassword)
        {
            ActiveGate = null;
            CurrentScreen = AppScreen.ForcedPasswordChange;
            return;
        }

        if (session.Gate is not null)
        {
            ActiveGate = session.Gate;
            CurrentScreen = ResolveGateScreen(session, session.Gate);
            return;
        }

        var gatesReply = await _api.ListGatesAsync(ct);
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

        IsBusy = true;
        ErrorMessage = null;

        try
        {
            await _api.OpenGateAsync(gate.PhoneNumber, ct);
            var updatedState = _sessionStore.Current with { LastGatePhone = gate.PhoneNumber };
            await _sessionStore.SaveAsync(updatedState, ct);

            ActiveGate = gate;
            CurrentScreen = ResolveGateScreen(Session, gate);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task CloseGateAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        ErrorMessage = null;

        try
        {
            await _api.CloseGateAsync(ct);
            ActiveGate = null;
            CurrentScreen = AppScreen.GatePicker;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task SignOutAsync(CancellationToken ct = default)
    {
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
            Session = null;
            ActiveGate = null;
            CurrentScreen = AppScreen.SignIn;
        }
        finally
        {
            IsBusy = false;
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
        ViewModelSyncHelper.PostToContext(_syncContext, () =>
        {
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
