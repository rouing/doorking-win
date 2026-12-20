using System.Text.RegularExpressions;
using Doorking.Core.Bridge;

namespace Doorking.Core.Domain;

public abstract record DeepLinkResult
{
    public sealed record SsoCallback(string Code) : DeepLinkResult;
    public sealed record SocialCallback(string? Code = null, string? Linked = null, string? Error = null) : DeepLinkResult;
    public sealed record Invite(string ServerUrl, string Token) : DeepLinkResult;
    public sealed record Configure(string ServerUrl, string? GateSlug = null) : DeepLinkResult;
    public sealed record ConsoleApprove(string? Code) : DeepLinkResult;
    public sealed record Invalid(string Reason) : DeepLinkResult;
}

/// <summary>
/// Parses and strictly validates <c>doorking://</c> protocol activation URIs:
/// <list type="bullet">
///   <item><c>doorking://sso/callback?code=...</c></item>
///   <item><c>doorking://social/callback?code=...|linked=...|error=...</c></item>
///   <item><c>doorking://invite?server=https://...&amp;token=...</c></item>
///   <item><c>doorking://configure?server=https://...[&amp;gate=...]</c></item>
/// </list>
/// </summary>
public static partial class DeepLinkParser
{
    public const string SocialGenericError = "Social sign-in could not be completed. Please try again.";

    private static readonly (Regex Pattern, string SafeMessage)[] SocialErrorAllowlist =
    [
        (new Regex(@"already linked to another (?:DoorKing\s+)?(?:user|account)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            "This social account is already linked to another DoorKing user."),
        (new Regex(@"no resident portal account (?:is )?linked", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            "No Resident Portal account is linked to this social login. Accept your community invitation link or sign in with your password and link it in Account Settings."),
        (new Regex(@"already been accepted", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            "This invitation has already been accepted. Please sign in instead."),
        (new Regex(@"different (?:community )?gate", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            "This invitation belongs to a different community gate."),
        (new Regex(@"resident portal invitations", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            "Social sign-in is only available for Resident Portal invitations."),
        (new Regex(@"invitation", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            "This invitation link is invalid, used, or expired. Ask your property manager to send a new one."),
        (new Regex(@"expired|already used", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            "This sign-in link has expired or was already used. Please try signing in again."),
        (new Regex(@"another browser or tab", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            "This sign-in was started in another browser or tab. Please try again in the same window."),
        (new Regex(@"not enabled for this gate", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            "Social sign-in is not enabled for this gate."),
        (new Regex(@"manages gates as staff|belongs to a staff|staff(?:\s*[/&]\s*|\s+or\s+)admin|admin account", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            "This email belongs to an account that manages gates as staff. Sign in with your password, passkey, or staff SSO and link this social login in Account Settings."),
        (new Regex(@"limited to resident portal|only available for resident portal|resident portal only|only be linked to accounts with resident portal", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            "Social sign-in is limited to Resident Portal access. Sign in with your password, passkey, or staff SSO."),
        (new Regex(@"sign in first to link", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            "Sign in first to link a social account in Account Settings."),
        (new Regex(@"provider is not available|not available right now", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            "That social sign-in provider is not available right now."),
        (new Regex(@"didn't sign you in|authorization code|didn't say who you are|could not be verified|could not start|sign-in failed", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            SocialGenericError),
    ];

    private static readonly Dictionary<string, string> SocialProviderLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["google"] = "Google",
        ["microsoft"] = "Microsoft",
        ["apple"] = "Apple",
        ["facebook"] = "Facebook",
        ["linkedin"] = "LinkedIn",
    };

    [GeneratedRegex(@"^[A-Za-z0-9_-]{8,256}$", RegexOptions.CultureInvariant)]
    private static partial Regex SsoCodeRegex();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9_-]{0,31}$", RegexOptions.CultureInvariant)]
    private static partial Regex SocialProviderIdRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{16,128}$", RegexOptions.CultureInvariant)]
    private static partial Regex InviteTokenRegex();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex GateSlugRegex();

    public static string MapSocialError(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return SocialGenericError;
        }

        var trimmed = raw.Trim();
        foreach (var (pattern, safeMessage) in SocialErrorAllowlist)
        {
            if (pattern.IsMatch(trimmed))
            {
                return safeMessage;
            }
        }

        return SocialGenericError;
    }

    public static string FormatSocialLinkedNotice(string? providerId)
    {
        if (string.IsNullOrWhiteSpace(providerId))
        {
            return "Social sign-in was linked to your account.";
        }

        var key = providerId.Trim();
        return SocialProviderLabels.TryGetValue(key, out var label)
            ? $"{label} was linked to your account."
            : "Social sign-in was linked to your account.";
    }

    public static DeepLinkResult Parse(Uri? uri)
    {
        if (uri is null)
        {
            return new DeepLinkResult.Invalid("Deep link URI is missing.");
        }

        if (!string.Equals(uri.Scheme, "doorking", StringComparison.OrdinalIgnoreCase))
        {
            return new DeepLinkResult.Invalid($"Unsupported URI scheme '{uri.Scheme}'.");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return new DeepLinkResult.Invalid("Credentials in deep link URI are not permitted.");
        }

        var host = uri.Host;
        var path = uri.AbsolutePath.TrimEnd('/');
        var query = ParseQueryString(uri.Query);

        if (string.Equals(host, "sso", StringComparison.OrdinalIgnoreCase)
            && string.Equals(path, "/callback", StringComparison.OrdinalIgnoreCase))
        {
            if (query.TryGetValue("error", out var rawError) && !string.IsNullOrWhiteSpace(rawError))
            {
                return new DeepLinkResult.Invalid(rawError.Trim());
            }

            if (!query.TryGetValue("code", out var code) || !SsoCodeRegex().IsMatch(code))
            {
                return new DeepLinkResult.Invalid("Missing or invalid SSO callback code.");
            }

            return new DeepLinkResult.SsoCallback(code);
        }

        if (string.Equals(host, "social", StringComparison.OrdinalIgnoreCase)
            && string.Equals(path, "/callback", StringComparison.OrdinalIgnoreCase))
        {
            if (query.TryGetValue("error", out var rawError) && !string.IsNullOrWhiteSpace(rawError))
            {
                return new DeepLinkResult.SocialCallback(Error: MapSocialError(rawError));
            }

            if (query.TryGetValue("linked", out var rawLinked))
            {
                var providerId = rawLinked.Trim().ToLowerInvariant();
                if (!SocialProviderIdRegex().IsMatch(providerId))
                {
                    return new DeepLinkResult.Invalid("Invalid social provider identifier.");
                }

                return new DeepLinkResult.SocialCallback(Linked: providerId);
            }

            if (!query.TryGetValue("code", out var code) || !SsoCodeRegex().IsMatch(code))
            {
                return new DeepLinkResult.Invalid("Missing or invalid social sign-in callback code.");
            }

            return new DeepLinkResult.SocialCallback(Code: code);
        }

        if (string.Equals(host, "invite", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrEmpty(path))
        {
            if (!query.TryGetValue("server", out var rawServer) || string.IsNullOrWhiteSpace(rawServer))
            {
                return new DeepLinkResult.Invalid("Missing server URL.");
            }

            if (!query.TryGetValue("token", out var token) || !InviteTokenRegex().IsMatch(token))
            {
                return new DeepLinkResult.Invalid("Missing or invalid invite token.");
            }

            if (!TryValidateServerUrl(rawServer, out var normalizedServer, out var reason))
            {
                return new DeepLinkResult.Invalid(reason);
            }

            return new DeepLinkResult.Invite(normalizedServer, token);
        }

        if ((string.Equals(host, "configure", StringComparison.OrdinalIgnoreCase)
                || string.Equals(host, "signin", StringComparison.OrdinalIgnoreCase))
            && string.IsNullOrEmpty(path))
        {
            if (!query.TryGetValue("server", out var rawServer) || string.IsNullOrWhiteSpace(rawServer))
            {
                return new DeepLinkResult.Invalid("Missing server URL.");
            }

            if (!TryValidateServerUrl(rawServer, out var normalizedServer, out var reason))
            {
                return new DeepLinkResult.Invalid(reason);
            }

            string? gateSlug = null;
            if (query.TryGetValue("gate", out var rawGate) && !string.IsNullOrEmpty(rawGate))
            {
                var candidate = rawGate.Trim().ToLowerInvariant();
                if (!GateSlugRegex().IsMatch(candidate))
                {
                    return new DeepLinkResult.Invalid("Invalid gate slug.");
                }

                gateSlug = candidate;
            }

            return new DeepLinkResult.Configure(normalizedServer, gateSlug);
        }

        if (string.Equals(host, "approve", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(path))
            {
                var segment = path.TrimStart('/');
                if (segment.Contains('/', StringComparison.Ordinal))
                {
                    return new DeepLinkResult.Invalid("Unrecognized DoorKing deep link.");
                }

                var normalizedPathCode = BridgeAdminHelpers.NormalizeConsoleAuthCode(Uri.UnescapeDataString(segment));
                return normalizedPathCode is null
                    ? new DeepLinkResult.Invalid("Invalid console sign-in approval code.")
                    : new DeepLinkResult.ConsoleApprove(normalizedPathCode);
            }

            if (query.TryGetValue("code", out var rawConsoleCode) && !string.IsNullOrWhiteSpace(rawConsoleCode))
            {
                var normalizedQueryCode = BridgeAdminHelpers.NormalizeConsoleAuthCode(rawConsoleCode);
                return normalizedQueryCode is null
                    ? new DeepLinkResult.Invalid("Invalid console sign-in approval code.")
                    : new DeepLinkResult.ConsoleApprove(normalizedQueryCode);
            }

            return new DeepLinkResult.ConsoleApprove(null);
        }

        return new DeepLinkResult.Invalid("Unrecognized DoorKing deep link.");
    }

    private static bool TryValidateServerUrl(string rawServer, out string normalizedServer, out string reason)
    {
        normalizedServer = string.Empty;
        reason = string.Empty;

        if (!Uri.TryCreate(rawServer.Trim(), UriKind.Absolute, out var serverUri))
        {
            reason = "Server URL is not a valid absolute URI.";
            return false;
        }

        if (!string.IsNullOrEmpty(serverUri.UserInfo))
        {
            reason = "Server URL must not contain embedded credentials.";
            return false;
        }

        if (!string.IsNullOrEmpty(serverUri.Query) || !string.IsNullOrEmpty(serverUri.Fragment))
        {
            reason = "Server URL must not contain a query string or fragment.";
            return false;
        }

        var isHttps = string.Equals(serverUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        var isHttp = string.Equals(serverUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);

        if (!isHttps && !isHttp)
        {
            reason = "Server URL must use HTTPS.";
            return false;
        }

        if (isHttp && !IsLocalHost(serverUri.Host))
        {
            reason = "Non-HTTPS server URLs are only allowed for localhost or 127.0.0.1.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(serverUri.Host))
        {
            reason = "Server URL is missing a host.";
            return false;
        }

        normalizedServer = serverUri.GetLeftPart(UriPartial.Authority);
        return true;
    }

    private static bool IsLocalHost(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "127.0.0.1", StringComparison.Ordinal);

    private static Dictionary<string, string> ParseQueryString(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(query))
        {
            return result;
        }

        var span = query.AsSpan();
        if (span[0] == '?')
        {
            span = span[1..];
        }

        while (!span.IsEmpty)
        {
            var ampIndex = span.IndexOf('&');
            ReadOnlySpan<char> pair;
            if (ampIndex < 0)
            {
                pair = span;
                span = ReadOnlySpan<char>.Empty;
            }
            else
            {
                pair = span[..ampIndex];
                span = span[(ampIndex + 1)..];
            }

            if (pair.IsEmpty)
            {
                continue;
            }

            var eqIndex = pair.IndexOf('=');
            string key;
            string value;
            if (eqIndex < 0)
            {
                key = UnescapeQueryComponent(pair);
                value = string.Empty;
            }
            else
            {
                key = UnescapeQueryComponent(pair[..eqIndex]);
                value = UnescapeQueryComponent(pair[(eqIndex + 1)..]);
            }

            if (!string.IsNullOrEmpty(key) && !result.ContainsKey(key))
            {
                result[key] = value;
            }
        }

        return result;
    }

    private static string UnescapeQueryComponent(ReadOnlySpan<char> raw)
    {
        var text = raw.ToString().Replace('+', ' ');
        return Uri.UnescapeDataString(text);
    }
}
