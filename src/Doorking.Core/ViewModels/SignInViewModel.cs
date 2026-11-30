using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Auth;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class SignInViewModel : ObservableObject
{
    private readonly DoorkingApiClient _api;
    private readonly ISessionStore _sessionStore;
    private readonly object _syncLock = new();

    public SignInViewModel(DoorkingApiClient api, ISessionStore sessionStore)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _sessionStore = sessionStore ?? throw new ArgumentNullException(nameof(sessionStore));

        ServerUrl = _sessionStore.Current.ServerUrl;
        Username = string.Empty;
        Password = string.Empty;
        InviteToken = string.Empty;
        InviteUsername = string.Empty;
        InviteEmail = string.Empty;
        PasswordAllowed = true;
    }

    public IReadOnlyList<T> Snapshot<T>(ObservableCollection<T> source) =>
        ViewModelSyncHelper.Snapshot(_syncLock, source);

    public ObservableCollection<SsoProviderInfo> SsoProviders { get; } = [];

    [ObservableProperty]
    public partial string ServerUrl { get; set; }

    [ObservableProperty]
    public partial string Username { get; set; }

    [ObservableProperty]
    public partial string Password { get; set; }

    [ObservableProperty]
    public partial string InviteToken { get; set; }

    [ObservableProperty]
    public partial string InviteUsername { get; set; }

    [ObservableProperty]
    public partial string InviteEmail { get; set; }

    [ObservableProperty]
    public partial bool IsInviteMode { get; set; }

    [ObservableProperty]
    public partial bool PasswordAllowed { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    [ObservableProperty]
    public partial string? PendingSsoVerifier { get; set; }

    [ObservableProperty]
    public partial string? PendingSsoUrl { get; set; }

    public event EventHandler<SessionResponse>? SignedIn;
    public event EventHandler<string>? SsoLaunchRequested;

    [RelayCommand]
    public async Task LoadServerInfoAsync(CancellationToken ct = default)
    {
        var normalized = ServerUrlHelper.NormalizeServerUrl(ServerUrl);
        if (!ServerUrlHelper.TryParseServerUri(normalized, out _))
        {
            ErrorMessage = "Enter a valid server URL.";
            return;
        }

        IsBusy = true;
        ErrorMessage = null;

        try
        {
            ServerUrl = normalized;
            await _sessionStore.SaveAsync(_sessionStore.Current with { ServerUrl = normalized }, ct);

            var session = await _api.GetSessionAsync(ct);
            PasswordAllowed = session.PasswordAllowed;

            ViewModelSyncHelper.SafeReplace(_syncLock, SsoProviders, session.Sso);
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
    public async Task SignInAsync(CancellationToken ct = default)
    {
        var normalized = ServerUrlHelper.NormalizeServerUrl(ServerUrl);
        if (!ServerUrlHelper.TryParseServerUri(normalized, out _))
        {
            ErrorMessage = "Enter a valid server URL.";
            return;
        }

        if (string.IsNullOrWhiteSpace(Username) || string.IsNullOrWhiteSpace(Password))
        {
            ErrorMessage = "Username and password are required.";
            return;
        }

        IsBusy = true;
        ErrorMessage = null;

        try
        {
            ServerUrl = normalized;
            await _sessionStore.SaveAsync(_sessionStore.Current with { ServerUrl = normalized }, ct);

            var login = await _api.SignInAsync(Username.Trim(), Password, ct);
            if (string.IsNullOrWhiteSpace(login.SessionToken))
            {
                ErrorMessage = "Server did not issue a bearer session token.";
                return;
            }

            await _sessionStore.SaveAsync(
                _sessionStore.Current with { ServerUrl = normalized, Token = login.SessionToken },
                ct);

            Password = string.Empty;
            var session = await _api.GetSessionAsync(ct);
            SignedIn?.Invoke(this, session);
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
    public async Task StartSsoAsync(string? providerId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(providerId))
        {
            return;
        }

        var normalized = ServerUrlHelper.NormalizeServerUrl(ServerUrl);
        if (!ServerUrlHelper.TryParseServerUri(normalized, out _))
        {
            ErrorMessage = "Enter a valid server URL.";
            return;
        }

        IsBusy = true;
        ErrorMessage = null;

        try
        {
            ServerUrl = normalized;
            await _sessionStore.SaveAsync(_sessionStore.Current with { ServerUrl = normalized }, ct);

            var start = await _api.StartSsoAsync(providerId, native: true, ct);
            PendingSsoVerifier = start.NativeVerifier;
            PendingSsoUrl = start.Url;
            SsoLaunchRequested?.Invoke(this, start.Url);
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

    public async Task CompleteSsoCallbackAsync(string code, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(PendingSsoVerifier))
        {
            ErrorMessage = "No active SSO sign-in flow to complete.";
            return;
        }

        IsBusy = true;
        ErrorMessage = null;

        try
        {
            var login = await _api.ExchangeNativeSsoAsync(code, PendingSsoVerifier, ct);
            PendingSsoVerifier = null;
            PendingSsoUrl = null;

            if (string.IsNullOrWhiteSpace(login.SessionToken))
            {
                ErrorMessage = "SSO sign-in did not return a session token.";
                return;
            }

            await _sessionStore.SaveAsync(
                _sessionStore.Current with { Token = login.SessionToken },
                ct);

            var session = await _api.GetSessionAsync(ct);
            SignedIn?.Invoke(this, session);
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

    public async Task LoadInviteAsync(string serverUrl, string token, CancellationToken ct = default)
    {
        IsBusy = true;
        ErrorMessage = null;

        try
        {
            var normalized = ServerUrlHelper.NormalizeServerUrl(serverUrl);
            var info = await _api.CheckInviteAsync(normalized, token, ct);
            ServerUrl = normalized;
            InviteToken = token;
            InviteUsername = info.Username;
            InviteEmail = info.Email;
            IsInviteMode = true;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            IsInviteMode = false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task AcceptInviteAsync(CancellationToken ct = default)
    {
        var normalized = ServerUrlHelper.NormalizeServerUrl(ServerUrl);
        if (!ServerUrlHelper.TryParseServerUri(normalized, out _))
        {
            ErrorMessage = "Enter a valid server URL.";
            return;
        }

        if (string.IsNullOrWhiteSpace(InviteToken) || string.IsNullOrWhiteSpace(Password))
        {
            ErrorMessage = "Invite token and new password are required.";
            return;
        }

        IsBusy = true;
        ErrorMessage = null;

        try
        {
            await _sessionStore.SaveAsync(_sessionStore.Current with { ServerUrl = normalized }, ct);

            var login = await _api.AcceptInviteAsync(InviteToken, Password, ct);
            if (string.IsNullOrWhiteSpace(login.SessionToken))
            {
                ErrorMessage = "Invite acceptance did not return a session token.";
                return;
            }

            await _sessionStore.SaveAsync(
                _sessionStore.Current with { ServerUrl = normalized, Token = login.SessionToken },
                ct);

            Password = string.Empty;
            InviteToken = string.Empty;
            IsInviteMode = false;

            var session = await _api.GetSessionAsync(ct);
            SignedIn?.Invoke(this, session);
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
}
