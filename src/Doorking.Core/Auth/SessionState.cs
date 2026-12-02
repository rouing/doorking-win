namespace Doorking.Core.Auth;

public enum AppThemePreference
{
    System,
    Light,
    Dark,
}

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
    public bool HasToken => !string.IsNullOrWhiteSpace(Token);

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
    event EventHandler<SessionState>? StateChanged;
    Task<SessionState> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(SessionState state, CancellationToken ct = default);
    Task ClearAuthAsync(CancellationToken ct = default);
}

public sealed record StepUpChallenge(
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

    public Task ClearAuthAsync(CancellationToken ct = default)
    {
        SessionState updated;
        lock (_gate)
        {
            updated = _current.WithoutCachedSummary() with
            {
                Token = null,
                LastGatePhone = null,
                BiometricKeyId = null,
            };
            _current = updated;
        }

        StateChanged?.Invoke(this, updated);
        return Task.CompletedTask;
    }
}

public static class ServerUrlHelper
{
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
            || (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp)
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
}
