using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Auth;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class SignInViewModel : ObservableObject
{
    private readonly DoorkingApiClient _api;
    private readonly ISessionStore _sessionStore;
    private readonly AppShellViewModel? _shell;
    private readonly object _syncLock = new();
    private readonly LoadCancellationScope _lookupScope = new();
    private GateBranding? _sessionBranding;
    private IReadOnlyList<SsoProviderInfo> _sessionSsoProviders = [];
    private IReadOnlyList<SsoProviderInfo> _lookupSsoProviders = [];
    private bool _lookupSsoRequired;

    public SignInViewModel(DoorkingApiClient api, ISessionStore sessionStore, AppShellViewModel? shell = null)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _sessionStore = sessionStore ?? throw new ArgumentNullException(nameof(sessionStore));
        _shell = shell;

        ServerUrl = string.IsNullOrWhiteSpace(_sessionStore.Current.ServerUrl)
            ? DoorkingDefaults.DefaultServerUrl
            : _sessionStore.Current.ServerUrl;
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
    public ObservableCollection<SsoProviderInfo> EffectiveSsoProviders { get; } = [];
    public ObservableCollection<PublicSocialProviderInfo> SocialProviders { get; } = [];

    public IReadOnlyList<SsoProviderInfo> SessionSsoProviders => _sessionSsoProviders;
    public IReadOnlyList<SsoProviderInfo> LookupSsoProviders => _lookupSsoProviders;

    public bool HasSocialProviders => SocialProviders.Count > 0;
    public bool ShowSocialInviteSection => IsInviteMode && AllowSocialLogin && HasSocialProviders;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BrandingLogoUri))]
    [NotifyPropertyChangedFor(nameof(BrandingIsBanner))]
    [NotifyPropertyChangedFor(nameof(ShowBrandingLogo))]
    [NotifyPropertyChangedFor(nameof(ShowBrandText))]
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
    [NotifyPropertyChangedFor(nameof(ShowSocialInviteSection))]
    public partial bool IsInviteMode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSocialInviteSection))]
    public partial bool AllowSocialLogin { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPasswordForm))]
    public partial bool PasswordAllowed { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPasswordForm))]
    public partial bool IsSsoRequired { get; set; }

    public bool ShowPasswordForm => PasswordAllowed && !IsSsoRequired;

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    [ObservableProperty]
    public partial string? PendingSsoVerifier { get; set; }

    [ObservableProperty]
    public partial string? PendingSsoUrl { get; set; }

    [ObservableProperty]
    public partial string? PendingSocialVerifier { get; set; }

    [ObservableProperty]
    public partial string? PendingSocialUrl { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BrandingLogoUri))]
    [NotifyPropertyChangedFor(nameof(BrandingIsBanner))]
    [NotifyPropertyChangedFor(nameof(ShowBrandingLogo))]
    [NotifyPropertyChangedFor(nameof(ShowBrandText))]
    [NotifyPropertyChangedFor(nameof(BrandingTitle))]
    public partial GateBranding? ActiveBranding { get; set; }

    [ObservableProperty]
    public partial string? HubOrigin { get; set; }

    [ObservableProperty]
    public partial int? VerifiedGateCount { get; set; }

    public ResolvedBrandUri ResolveBrandingAsset(bool isDark) =>
        BrandHelper.ResolveBrandUri(
            ServerUrl,
            BrandSurface.Hero,
            isDark,
            ActiveBranding?.LogoUrl,
            ActiveBranding?.LogoDarkUrl,
            ActiveBranding?.BannerUrl,
            ActiveBranding?.BannerDarkUrl,
            ActiveBranding?.LogoMode);

    public Uri? BrandingLogoUri => ResolveBrandingAsset(isDark: false).Uri;

    public bool BrandingIsBanner => ResolveBrandingAsset(isDark: false).IsBanner;

    public bool ShowBrandingLogo => BrandingLogoUri is not null;

    public bool ShowBrandText
    {
        get
        {
            var resolved = ResolveBrandingAsset(isDark: false);
            return BrandHelper.ShouldShowGateName(
                resolved.Uri is not null,
                resolved.IsBanner,
                ActiveBranding?.LogoMode);
        }
    }

    public string BrandingTitle =>
        !string.IsNullOrWhiteSpace(ActiveBranding?.SiteName)
            ? ActiveBranding!.SiteName
            : "DoorKing Gate Manager";

    public bool HasSessionBranding => _sessionBranding is not null;

    public event EventHandler<SessionResponse>? SignedIn;
    public event EventHandler<string>? SsoLaunchRequested;
    public event EventHandler<string>? SocialLaunchRequested;

    public void ClearBranding()
    {
        _lookupScope.CancelActive();
        _sessionBranding = null;
        ActiveBranding = null;
        _lookupSsoProviders = [];
        _lookupSsoRequired = false;
        RebuildEffectiveSsoState();
    }

    public void ApplyServerProbe(SessionResponse session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _lookupScope.CancelActive();
        PasswordAllowed = session.PasswordAllowed;
        HubOrigin = session.HubOrigin;
        VerifiedGateCount = session.VerifiedGateCount;
        _sessionSsoProviders = session.Sso ?? [];
        _lookupSsoProviders = [];
        _lookupSsoRequired = false;
        RebuildEffectiveSsoState();
        ReplaceSocialProviders(session.Social);
        _sessionBranding = session.Branding;
        ActiveBranding = session.Branding;
    }

    public void ApplyConfiguredServer(string serverUrl)
    {
        var normalized = ServerUrlHelper.NormalizeServerUrl(serverUrl);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return;
        }

        _sessionSsoProviders = [];
        ReplaceSocialProviders(null);
        ClearBranding();
        IsInviteMode = false;
        AllowSocialLogin = false;
        InviteToken = string.Empty;
        InviteUsername = string.Empty;
        InviteEmail = string.Empty;
        ErrorMessage = null;
        ServerUrl = normalized;
    }

    partial void OnUsernameChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            _lookupScope.CancelActive();
            if (_sessionBranding is null)
            {
                ActiveBranding = null;
            }

            if (_lookupSsoProviders.Count > 0 || _lookupSsoRequired)
            {
                _lookupSsoProviders = [];
                _lookupSsoRequired = false;
                RebuildEffectiveSsoState();
            }
        }
    }

    partial void OnServerUrlChanged(string oldValue, string newValue)
    {
        if (!string.IsNullOrWhiteSpace(oldValue)
            && !ServerUrlHelper.OriginsMatch(oldValue, newValue))
        {
            _lookupScope.CancelActive();
            _sessionSsoProviders = [];
            _lookupSsoProviders = [];
            _lookupSsoRequired = false;
            RebuildEffectiveSsoState();
            ReplaceSocialProviders(null);
        }
    }

    private void ReplaceSocialProviders(IReadOnlyList<PublicSocialProviderInfo>? providers)
    {
        ViewModelSyncHelper.SafeReplace(_syncLock, SocialProviders, providers);
        OnPropertyChanged(nameof(SocialProviders));
        OnPropertyChanged(nameof(HasSocialProviders));
        OnPropertyChanged(nameof(ShowSocialInviteSection));
    }

    [RelayCommand]
    public Task LoadServerInfoAsync(CancellationToken ct = default) =>
        LoadServerInfoAsync(gateSlug: null, ct);

    public async Task LoadServerInfoAsync(string? gateSlug, CancellationToken ct = default)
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

            var session = await _api.GetSessionAsync(gateSlug, ct);
            ApplyServerProbe(session);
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

    public Task LookupBrandingAsync(string identifier, CancellationToken ct = default) =>
        LookupAuthCoreAsync(identifier, skipWhenSessionBranding: true, ct);

    public Task LookupAuthAsync(string identifier, CancellationToken ct = default) =>
        LookupAuthCoreAsync(identifier, skipWhenSessionBranding: false, ct);

    private async Task LookupAuthCoreAsync(
        string identifier,
        bool skipWhenSessionBranding,
        CancellationToken ct)
    {
        if (skipWhenSessionBranding && _sessionBranding is not null)
        {
            return;
        }

        var trimmed = (identifier ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            _lookupScope.CancelActive();
            if (_sessionBranding is null)
            {
                ActiveBranding = null;
            }

            _lookupSsoProviders = [];
            _lookupSsoRequired = false;
            RebuildEffectiveSsoState();
            return;
        }

        var normalized = ServerUrlHelper.NormalizeServerUrl(ServerUrl);
        if (!ServerUrlHelper.TryParseServerUri(normalized, out _))
        {
            return;
        }

        var (lookupCts, version) = _lookupScope.Begin(ct);
        var lookupToken = lookupCts.Token;

        try
        {
            var reply = await _api.LookupAuthAsync(trimmed, lookupToken).ConfigureAwait(false);
            if (lookupToken.IsCancellationRequested
                || !_lookupScope.IsCurrent(version)
                || (skipWhenSessionBranding && _sessionBranding is not null))
            {
                return;
            }

            if (_sessionBranding is null)
            {
                ActiveBranding = reply.Branding;
            }

            _lookupSsoProviders = reply.Providers ?? [];
            _lookupSsoRequired = reply.SsoRequired;
            RebuildEffectiveSsoState();
        }
        catch (OperationCanceledException) when (lookupToken.IsCancellationRequested)
        {
            // Superseded by newer input or cancelled by caller.
        }
        catch
        {
            // Best-effort lookup must never block typing or sign-in; reset stale SSO enforcement on error.
            if (_lookupScope.IsCurrent(version))
            {
                _lookupSsoProviders = [];
                _lookupSsoRequired = false;
                RebuildEffectiveSsoState();
            }
        }
        finally
        {
            _lookupScope.End(lookupCts);
        }
    }

    private void RebuildEffectiveSsoState()
    {
        var merged = new List<SsoProviderInfo>(_sessionSsoProviders.Count + _lookupSsoProviders.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var provider in _sessionSsoProviders)
        {
            if (provider is not null
                && !string.IsNullOrWhiteSpace(provider.Id)
                && seen.Add(provider.Id))
            {
                merged.Add(provider);
            }
        }

        foreach (var provider in _lookupSsoProviders)
        {
            if (provider is not null
                && !string.IsNullOrWhiteSpace(provider.Id)
                && seen.Add(provider.Id))
            {
                merged.Add(provider);
            }
        }

        ViewModelSyncHelper.SafeReplace(_syncLock, EffectiveSsoProviders, merged);
        ViewModelSyncHelper.SafeReplace(_syncLock, SsoProviders, merged);
        IsSsoRequired = _lookupSsoRequired && merged.Count > 0;
        OnPropertyChanged(nameof(EffectiveSsoProviders));
        OnPropertyChanged(nameof(SsoProviders));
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

    [RelayCommand]
    public Task<string?> StartSocialSignInAsync(string? providerId, CancellationToken ct = default) =>
        StartSocialCoreAsync(providerId, inviteToken: null, ct);

    public Task<string?> StartSocialInviteAsync(string? providerId, string? inviteToken = null, CancellationToken ct = default)
    {
        var effectiveToken = string.IsNullOrWhiteSpace(inviteToken) ? InviteToken : inviteToken.Trim();
        if (string.IsNullOrWhiteSpace(effectiveToken))
        {
            ErrorMessage = "Invite token is required.";
            return Task.FromResult<string?>(null);
        }

        return StartSocialCoreAsync(providerId, effectiveToken, ct);
    }

    private async Task<string?> StartSocialCoreAsync(
        string? providerId,
        string? inviteToken,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(providerId))
        {
            return null;
        }

        var normalized = ServerUrlHelper.NormalizeServerUrl(ServerUrl);
        if (!ServerUrlHelper.TryParseServerUri(normalized, out _))
        {
            ErrorMessage = "Enter a valid server URL.";
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;

        try
        {
            ServerUrl = normalized;
            await _sessionStore.SaveAsync(_sessionStore.Current with { ServerUrl = normalized }, ct);

            var start = await _api.StartSocialAsync(
                providerId.Trim(),
                invite: inviteToken,
                native: true,
                gateSlug: _shell?.PendingGateSlug,
                ct: ct);

            PendingSocialVerifier = start.NativeVerifier;
            PendingSocialUrl = start.Url;
            if (_shell is not null)
            {
                _shell.PendingSocialVerifier = start.NativeVerifier;
                _shell.PendingSocialUrl = start.Url;
            }

            SocialLaunchRequested?.Invoke(this, start.Url);
            return start.Url;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task CompleteSocialCallbackAsync(string code, CancellationToken ct = default)
    {
        var verifier = PendingSocialVerifier ?? _shell?.PendingSocialVerifier;
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(verifier))
        {
            ErrorMessage = "No active social sign-in flow to complete.";
            return;
        }

        IsBusy = true;
        ErrorMessage = null;

        try
        {
            var exchange = await _api.ExchangeSocialNativeAsync(code, verifier, ct);
            PendingSocialVerifier = null;
            PendingSocialUrl = null;
            if (_shell is not null)
            {
                _shell.PendingSocialVerifier = null;
                _shell.PendingSocialUrl = null;
            }

            if (!exchange.Ok || string.IsNullOrWhiteSpace(exchange.SessionToken))
            {
                ErrorMessage = string.IsNullOrWhiteSpace(exchange.Error)
                    ? "Social sign-in did not return a session token."
                    : exchange.Error;
                return;
            }

            await _sessionStore.SaveAsync(
                _sessionStore.Current with { Token = exchange.SessionToken },
                ct);

            InviteToken = string.Empty;
            IsInviteMode = false;
            AllowSocialLogin = false;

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
            AllowSocialLogin = info.AllowSocialLogin;
            IsInviteMode = true;

            if (info.AllowSocialLogin && SocialProviders.Count == 0)
            {
                try
                {
                    await _sessionStore.SaveAsync(_sessionStore.Current with { ServerUrl = normalized }, ct);
                    var probe = await _api.GetSessionAsync(_shell?.PendingGateSlug, ct);
                    ReplaceSocialProviders(probe.Social);
                }
                catch
                {
                    // Best-effort social provider discovery for invite screen.
                }
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            IsInviteMode = false;
            AllowSocialLogin = false;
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
