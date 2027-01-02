using System.Text.RegularExpressions;

namespace Doorking.Core.Auth;

public enum AppThemePreference
{
    System,
    Light,
    Dark,
}

/// <summary>A sign-in that continues in the browser. Its result belongs only to the server that started it.</summary>
public sealed record BrowserSignIn(string ServerUrl, string Verifier)
{
    public static BrowserSignIn? Start(string serverUrl, string? verifier) =>
        string.IsNullOrWhiteSpace(verifier) ? null : new BrowserSignIn(serverUrl, verifier);
}

/// <summary>
/// The saved settings and sign-in. A token belongs to the server that issued it, so the two can only be changed
/// through <see cref="WithServer"/>, <see cref="WithSignIn"/> and <see cref="WithoutAuth"/>.
/// </summary>
public sealed record SessionState(
    string ServerUrl = "",
    string? Token = null,
    string? LastGatePhone = null,
    AppThemePreference Theme = AppThemePreference.System,
    bool WindowsHelloLockEnabled = false,
    string? BiometricKeyId = null,
    string? CachedUserEmail = null,
    string? CachedUserName = null,
    bool? CachedUserIsResidentOnly = null,
    bool? CachedUserHasPortalUnit = null,
    string? CachedGateName = null,
    string? CachedGateSiteName = null,
    string? CachedGateRole = null,
    bool? CachedGatePortalOnly = null)
{
    public string ServerUrl { get; private init; } = ServerUrl;

    public string? Token { get; private init; } = Token;

    public bool HasToken => !string.IsNullOrWhiteSpace(Token);

    /// <summary>The same settings on <paramref name="serverUrl"/>. Moving to another server drops the sign-in.</summary>
    public SessionState WithServer(string serverUrl) =>
        (ServerUrlHelper.OriginsMatch(ServerUrl, serverUrl) ? this : WithoutAuth()) with { ServerUrl = serverUrl };

    /// <summary>Signed in with a token from <paramref name="issuer"/>, or unchanged if that is no longer the server.</summary>
    public SessionState WithSignIn(string issuer, string token) =>
        ServerUrlHelper.OriginsMatch(ServerUrl, issuer) ? this with { Token = token } : this;

    /// <summary>True while <paramref name="token"/> from <paramref name="issuer"/> is still the saved sign-in.</summary>
    public bool IsSignIn(string issuer, string token) =>
        Token == token && ServerUrlHelper.OriginsMatch(ServerUrl, issuer);

    /// <summary>The same settings after sign-out.</summary>
    public SessionState WithoutAuth() => WithoutCachedSummary() with
    {
        Token = null,
        LastGatePhone = null,
        BiometricKeyId = null,
    };

    public SessionState WithoutCachedSummary() => this with
    {
        CachedUserEmail = null,
        CachedUserName = null,
        CachedUserIsResidentOnly = null,
        CachedUserHasPortalUnit = null,
        CachedGateName = null,
        CachedGateSiteName = null,
        CachedGateRole = null,
        CachedGatePortalOnly = null,
    };
}

public interface ISessionStore
{
    SessionState Current { get; }
    bool LastLoadFailed => false;
    event EventHandler<SessionState>? StateChanged;
    Task<SessionState> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(SessionState state, CancellationToken ct = default);
    Task<SessionState> UpdateAsync(Func<SessionState, SessionState> updater, CancellationToken ct = default);
    Task ClearAuthAsync(CancellationToken ct = default);
}

/// <summary>A request on <paramref name="ServerUrl"/> needs the user to confirm their identity there.</summary>
public sealed record StepUpChallenge(
    string ServerUrl,
    string Message,
    bool HasPasskey,
    bool CanUsePassword);

public interface IStepUpCoordinator
{
    Task<bool> RequestStepUpAsync(StepUpChallenge challenge, CancellationToken ct = default);
}

/// <summary>
/// Thread-safe in-memory <see cref="ISessionStore"/> for headless usage and tests.
/// Platform heads (such as WinUI) can register a DPAPI / Credential Locker implementation instead.
/// </summary>
public sealed class InMemorySessionStore : ISessionStore
{
    private readonly Lock _gate = new();
    private SessionState _current;

    public InMemorySessionStore(SessionState? initialState = null)
    {
        _current = initialState ?? new SessionState();
    }

    public SessionState Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public event EventHandler<SessionState>? StateChanged;

    public Task<SessionState> LoadAsync(CancellationToken ct = default) => Task.FromResult(Current);

    public Task SaveAsync(SessionState state, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_gate)
        {
            _current = state;
        }

        StateChanged?.Invoke(this, state);
        return Task.CompletedTask;
    }

    public Task<SessionState> UpdateAsync(
        Func<SessionState, SessionState> updater,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(updater);

        SessionState updated;
        lock (_gate)
        {
            updated = updater(_current);
            ArgumentNullException.ThrowIfNull(updated);
            _current = updated;
        }

        StateChanged?.Invoke(this, updated);
        return Task.FromResult(updated);
    }

    public Task ClearAuthAsync(CancellationToken ct = default)
    {
        SessionState updated;
        lock (_gate)
        {
            updated = _current.WithoutAuth();
            _current = updated;
        }

        StateChanged?.Invoke(this, updated);
        return Task.CompletedTask;
    }
}

public static partial class ServerUrlHelper
{
    [GeneratedRegex(@"\A/api/branding/[0-9a-f]{32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex BrandingLogoPathRegex();

    public static string NormalizeServerUrl(string? raw)
    {
        var trimmed = (raw ?? string.Empty).Trim().TrimEnd('/');
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        if (trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        return $"https://{trimmed}";
    }

    public static bool TryParseServerUri(string? raw, out Uri? uri)
    {
        var normalized = NormalizeServerUrl(raw);
        if (normalized.Length == 0
            || !Uri.TryCreate(normalized, UriKind.Absolute, out var parsed)
            || (parsed.Scheme != Uri.UriSchemeHttps
                && (parsed.Scheme != Uri.UriSchemeHttp || !parsed.IsLoopback))
            || string.IsNullOrWhiteSpace(parsed.Host))
        {
            uri = null;
            return false;
        }

        uri = parsed;
        return true;
    }

    public static bool OriginsMatch(Uri? requestUri, string? configuredServerUrl)
    {
        if (requestUri is null || !TryParseServerUri(configuredServerUrl, out var serverUri) || serverUri is null)
        {
            return false;
        }

        return string.Equals(requestUri.Scheme, serverUri.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(requestUri.Host, serverUri.Host, StringComparison.OrdinalIgnoreCase)
            && requestUri.Port == serverUri.Port;
    }

    public static bool OriginsMatch(string? leftServerUrl, string? rightServerUrl) =>
        TryParseServerUri(leftServerUrl, out var leftUri)
        && OriginsMatch(leftUri, rightServerUrl);

    public static string GetDisplayHost(string? serverUrl)
    {
        if (!TryParseServerUri(serverUrl, out var uri) || uri is null)
        {
            return (serverUrl ?? string.Empty).Trim();
        }

        return uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
    }

    public static Uri GetPrivacyPolicyUri(string? serverUrl)
    {
        var normalized = NormalizeServerUrl(serverUrl);
        if (TryParseServerUri(normalized, out var baseUri)
            && baseUri is not null
            && string.Equals(baseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrEmpty(baseUri.UserInfo)
            && string.IsNullOrEmpty(baseUri.Query)
            && string.IsNullOrEmpty(baseUri.Fragment))
        {
            return new Uri(new Uri(baseUri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/"), "privacy");
        }

        return new Uri(DoorkingDefaults.DefaultPrivacyPolicyUrl);
    }

    public static Uri? ResolveBrandingImageUri(string? serverUrl, string? logoUrl)
    {
        if (string.IsNullOrEmpty(logoUrl) || !BrandingLogoPathRegex().IsMatch(logoUrl))
        {
            return null;
        }

        if (!TryParseServerUri(serverUrl, out var baseUri)
            || baseUri is null
            || !string.IsNullOrEmpty(baseUri.UserInfo)
            || !string.IsNullOrEmpty(baseUri.Query)
            || !string.IsNullOrEmpty(baseUri.Fragment))
        {
            return null;
        }

        var baseWithSlash = new Uri(baseUri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/");
        if (!Uri.TryCreate(baseWithSlash, logoUrl.TrimStart('/'), out var resolved)
            || !OriginsMatch(resolved, serverUrl))
        {
            return null;
        }

        return resolved;
    }
}
