using System.Text.RegularExpressions;

namespace Doorking.Core.Domain;

public abstract record DeepLinkResult
{
    public sealed record SsoCallback(string Code) : DeepLinkResult;
    public sealed record Invite(string ServerUrl, string Token) : DeepLinkResult;
    public sealed record Configure(string ServerUrl, string? GateSlug = null) : DeepLinkResult;
    public sealed record Invalid(string Reason) : DeepLinkResult;
}

/// <summary>
/// Parses and strictly validates <c>doorking://</c> protocol activation URIs:
/// <list type="bullet">
///   <item><c>doorking://sso/callback?code=...</c></item>
///   <item><c>doorking://invite?server=https://...&amp;token=...</c></item>
///   <item><c>doorking://configure?server=https://...[&amp;gate=...]</c></item>
/// </list>
/// </summary>
public static partial class DeepLinkParser
{
    [GeneratedRegex(@"^[A-Za-z0-9_-]{8,256}$", RegexOptions.CultureInvariant)]
    private static partial Regex SsoCodeRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{16,128}$", RegexOptions.CultureInvariant)]
    private static partial Regex InviteTokenRegex();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex GateSlugRegex();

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

        if (string.Equals(host, "configure", StringComparison.OrdinalIgnoreCase)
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
