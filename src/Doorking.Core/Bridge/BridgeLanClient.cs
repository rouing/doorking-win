using System.Net;
using System.Net.Sockets;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Doorking.Core.Models;

namespace Doorking.Core.Bridge;

/// <summary>A refused or failed local bridge request. <see cref="Code"/> is a <c>PC-15</c> error code or a client-side one.</summary>
public sealed class BridgeLanException(string code, string? field = null, string? message = null)
    : Exception(message ?? BridgeLanClient.FormatErrorText(code, field))
{
    public string Code { get; } = code;

    public string? Field { get; } = field;
}

/// <summary>
/// Local (same-network) provisioning client for an ESP32-P4 Serial Bridge over plain HTTP on port 80:
/// <c>GET /api/prov/info</c>, unlinked <c>POST /api/prov/cmd</c>, and Security 2 <c>/api/prov/sec2/*</c> for linked bridges.
/// Requests carry <c>X-DKS-Bridge: 1</c> and an explicit <c>Host</c>, never an <c>Origin</c>, never follow redirects,
/// and time out after 5 seconds (<c>CP-9</c>). Targets are limited to private-LAN addresses.
/// </summary>
public sealed class BridgeLanClient : IDisposable
{
    public const string BridgeHeader = "X-DKS-Bridge";
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);
    private const int MaxResponseBytes = 64 * 1024;

    private const string InfoPath = "/api/prov/info";
    private const string CmdPath = "/api/prov/cmd";
    private const string Sec2SessionPath = "/api/prov/sec2/session";
    private const string Sec2CmdPath = "/api/prov/sec2/cmd";

    private readonly HttpClient _http;

    /// <param name="handler">Optional message handler for tests; a no-redirect, no-cookie-jar handler is used otherwise.</param>
    public BridgeLanClient(HttpMessageHandler? handler = null)
    {
        _http = new HttpClient(handler ?? CreateHandler(), disposeHandler: true)
        {
            Timeout = RequestTimeout,
            MaxResponseContentBufferSize = MaxResponseBytes,
        };
    }

    /// <summary>
    /// Production handler: no redirects, cookies, or system proxy, and a connect step that re-checks the resolved
    /// address so a <c>.local</c> name cannot lead outside the private LAN (DNS rebinding, cloud metadata).
    /// </summary>
    private static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectCallback = ConnectToPrivateAddressAsync,
    };

    /// <summary>True for a plain IPv4 address in 10/8, 172.16/12, 192.168/16 or 169.254/16, excluding the cloud metadata address.</summary>
    public static bool IsPrivateLanAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var b = address.GetAddressBytes();
        if (b[0] == 169 && b[1] == 254 && b[2] == 169 && b[3] == 254)
        {
            return false;
        }

        return b[0] == 10
            || (b[0] == 172 && b[1] is >= 16 and <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 169 && b[1] == 254);
    }

    private static async ValueTask<Stream> ConnectToPrivateAddressAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct).ConfigureAwait(false);
        var allowed = addresses.Where(IsPrivateLanAddress).ToArray();
        if (allowed.Length == 0)
        {
            throw new HttpRequestException("The bridge address is not on the local network.");
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, ct).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Validates a bridge address: a dotted-quad IPv4 in 10/8, 172.16/12, 192.168/16 or 169.254/16, or a
    /// <c>&lt;name&gt;.local</c> hostname. Returns it lower-cased. Anything else throws <see cref="BridgeLanException"/>.
    /// </summary>
    public static string ValidateLanTarget(string? hostOrIp)
    {
        var host = (hostOrIp ?? string.Empty).Trim().ToLowerInvariant();
        if (host.Length == 0 || host.Length > 253 || host.Any(c => char.IsWhiteSpace(c) || "/:?#@[]\\".Contains(c)))
        {
            throw InvalidTarget();
        }

        if (host.All(c => char.IsAsciiDigit(c) || c == '.'))
        {
            if (!TryParseIpv4(host, out var octets))
            {
                throw new BridgeLanException("invalid_ipv4");
            }

            var isPrivate = octets[0] == 10
                || (octets[0] == 172 && octets[1] is >= 16 and <= 31)
                || (octets[0] == 192 && octets[1] == 168)
                || (octets[0] == 169 && octets[1] == 254);
            return isPrivate
                ? host
                : throw new BridgeLanException(
                    "host_not_allowed",
                    message: "Use the bridge's local address (10.x.x.x, 172.16-31.x.x, 192.168.x.x or 169.254.x.x).");
        }

        var labels = host.Split('.');
        if (labels.Length != 2 || host.Length > 32 || labels[^1] != "local" || labels.Any(l => !IsHostLabel(l)))
        {
            throw InvalidTarget();
        }

        return host;
    }

    /// <summary>
    /// <c>CP-5</c>: refuses <c>baudRate</c>-style unknown writes and Wi-Fi fields on plain LAN HTTP, on <c>p4-eth</c>, or when the
    /// bridge does not advertise <c>wifi</c>. <paramref name="sec2"/> is true for an encrypted Security 2 session.
    /// </summary>
    public static void EnsureConfigureAllowed(BridgeConfigureRequest request, BridgeProvisionInfo info, bool sec2)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(info);
        if (!request.HasWifiFields)
        {
            return;
        }

        var wifiCapable = info.Features.Contains("wifi") && info.BoardVariant != BridgeWire.BoardP4Eth;
        if (sec2 && wifiCapable)
        {
            return;
        }

        var field = request.WifiSsid is not null ? "wifiSsid" : request.WifiPass is not null ? "wifiPass" : "wifiClear";
        throw new BridgeLanException("field_not_allowed", field);
    }

    /// <summary>Human-readable text for a <c>PC-15</c> error code (<c>CP-7</c>).</summary>
    public static string FormatErrorText(string code, string? field = null)
    {
        if (code == "field_not_allowed" && !string.IsNullOrEmpty(field))
        {
            return $"{field} cannot be set this way.";
        }

        return code switch
        {
            "invalid_json" => "The bridge could not read the request.",
            "unknown_op" => "The bridge's firmware does not support this.",
            "field_not_allowed" => "That field cannot be set this way.",
            "invalid_server_url" => "The server address is not valid.",
            "invalid_hostname" => "Use 1 to 32 characters: lowercase letters, digits and hyphens.",
            "invalid_ipv4" => "Enter a valid IPv4 address.",
            "invalid_wifi" => "Check the network name and password (8 to 63 characters, or 64 hex digits).",
            "save_failed" => "The bridge could not save the setting.",
            "request_too_large" => "The request is too large.",
            "internal_error" => "The bridge reported an internal error.",
            "session_open" => "The gate is being read or written through this bridge right now. Try again when that has finished.",
            "busy" => "The bridge is busy with a radio command or is about to restart. Try again in a moment.",
            "auth_required" => "This bridge is linked to a server. Sign in with a one-time grant or the offline local user first.",
            "auth_locked_out" => "Too many failed local sign-in attempts. Wait a minute and try again.",
            "sec2_auth_failed" => "Local sign-in failed. Check that the grant or offline local user is current and try again.",
            "sec2_session_expired" => "The local sign-in session timed out after 5 minutes of inactivity. Start a new session.",
            "sec2_invalid_payload" => "The bridge could not read the encrypted request. Sign in again.",
            "host_not_allowed" or "origin_not_allowed" or "missing_header" or "unsupported_media_type" =>
                $"The bridge refused the request ({code}).",
            _ => $"The bridge reported an error ({code}).",
        };
    }

    /// <summary>Reads the bridge's <c>info</c> (<c>GET /api/prov/info</c>).</summary>
    public async Task<BridgeProvisionInfo> GetInfoAsync(string hostOrIp, CancellationToken ct = default)
    {
        var host = ValidateLanTarget(hostOrIp);
        using var request = NewRequest(HttpMethod.Get, host, InfoPath);
        var (_, bytes) = await SendAsync(request, ct).ConfigureAwait(false);
        var info = Deserialize(bytes, DoorkingJsonContext.Default.BridgeProvisionInfo);
        return info.Ok ? info : throw new BridgeLanException(info.Error ?? "internal_error", info.Field);
    }

    /// <summary>Sends <c>configure</c> to an unlinked bridge (<c>POST /api/prov/cmd</c>, plain JSON).</summary>
    public async Task<BridgeConfigureReply> SendCommandAsync(
        string hostOrIp,
        BridgeConfigureRequest command,
        BridgeProvisionInfo info,
        CancellationToken ct = default)
    {
        var host = ValidateLanTarget(hostOrIp);
        EnsureConfigureAllowed(command, info, sec2: false);
        using var request = NewRequest(HttpMethod.Post, host, CmdPath);
        request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(command, DoorkingJsonContext.Default.BridgeConfigureRequest));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var (_, bytes) = await SendAsync(request, ct).ConfigureAwait(false);
        return ParseConfigureReply(bytes);
    }

    /// <summary>
    /// Sends <c>configure</c> to a linked bridge inside a fresh Security 2 session (handshake, one encrypted
    /// <c>/sec2/cmd</c>, then the session key is dropped). Credentials are a one-time grant or the offline local user.
    /// </summary>
    public async Task<BridgeConfigureReply> SendSec2CommandAsync(
        string hostOrIp,
        string username,
        string password,
        BridgeConfigureRequest command,
        BridgeProvisionInfo info,
        CancellationToken ct = default)
    {
        var host = ValidateLanTarget(hostOrIp);
        EnsureConfigureAllowed(command, info, sec2: true);

        var client = new Sec2Client(username, password);
        string? cookie;
        Sec2Cipher cipher;
        try
        {
            var (cookie0, resp0) = await PostOctetsAsync(host, Sec2SessionPath, client.BuildCmd0(), null, ct).ConfigureAwait(false);
            cookie = cookie0 ?? throw new BridgeLanException("sec2_auth_failed");
            var cmd1 = client.ProcessResp0(resp0);
            var (cookie1, resp1) = await PostOctetsAsync(host, Sec2SessionPath, cmd1, cookie, ct).ConfigureAwait(false);
            cookie = cookie1 ?? cookie;
            cipher = client.ProcessResp1(resp1);
        }
        catch (Sec2Exception ex)
        {
            throw new BridgeLanException(ex.Code);
        }

        // The bridge keeps the session until it restarts or times out, so close it unless the configure restarted it.
        var needsLogout = true;
        try
        {
            var plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(command, DoorkingJsonContext.Default.BridgeConfigureRequest));
            try
            {
                var (_, encryptedReply) = await PostOctetsAsync(host, Sec2CmdPath, cipher.Encrypt(plain), cookie, ct).ConfigureAwait(false);
                var reply = ParseConfigureReply(cipher.Decrypt(encryptedReply));
                needsLogout = !reply.Restart;
                return reply;
            }
            catch (Sec2Exception ex)
            {
                throw new BridgeLanException(ex.Code);
            }
        }
        finally
        {
            if (needsLogout)
            {
                await TrySendLogoutAsync(host, cipher, cookie).ConfigureAwait(false);
            }

            cipher.Dispose();
        }
    }

    /// <summary>Best-effort encrypted <c>{"op":"logout"}</c>; failures are ignored because the session also expires by itself.</summary>
    private async Task TrySendLogoutAsync(string host, Sec2Cipher cipher, string? cookie)
    {
        try
        {
            await PostOctetsAsync(host, Sec2CmdPath, cipher.Encrypt("""{"op":"logout"}"""u8), cookie, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is BridgeLanException or Sec2Exception or ObjectDisposedException)
        {
            // Nothing more to do.
        }
    }

    public void Dispose() => _http.Dispose();

    private static BridgeLanException InvalidTarget() =>
        new("invalid_hostname", message: "Enter a valid bridge IPv4 address or .local hostname.");

    private static bool IsHostLabel(string label) =>
        label.Length is >= 1 and <= 63
        && label[0] != '-'
        && label[^1] != '-'
        && label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    private static bool TryParseIpv4(string text, out int[] octets)
    {
        octets = [];
        var parts = text.Split('.');
        if (parts.Length != 4)
        {
            return false;
        }

        var values = new int[4];
        for (var i = 0; i < 4; i++)
        {
            var part = parts[i];
            if (part.Length is 0 or > 3
                || (part.Length > 1 && part[0] == '0')
                || !int.TryParse(part, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out values[i])
                || values[i] > 255)
            {
                return false;
            }
        }

        octets = values;
        return true;
    }

    private static HttpRequestMessage NewRequest(HttpMethod method, string host, string path)
    {
        var request = new HttpRequestMessage(method, $"http://{host}{path}");
        request.Headers.Host = host;
        request.Headers.TryAddWithoutValidation(BridgeHeader, "1");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private async Task<(string? SessionCookie, byte[] Body)> PostOctetsAsync(
        string host,
        string path,
        byte[] body,
        string? cookie,
        CancellationToken ct)
    {
        using var request = NewRequest(HttpMethod.Post, host, path);
        request.Content = new ByteArrayContent(body);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        if (cookie is not null)
        {
            request.Headers.TryAddWithoutValidation("Cookie", $"session={cookie}");
        }

        return await SendAsync(request, ct).ConfigureAwait(false);
    }

    private async Task<(string? SessionCookie, byte[] Body)> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return ReadResponse(response, body);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new BridgeLanException("timeout", message: "The bridge did not answer within 5 seconds.");
        }
        catch (HttpRequestException ex)
        {
            throw new BridgeLanException("unreachable", message: $"Could not reach the bridge: {ex.Message}");
        }
    }

    private static (string? SessionCookie, byte[] Body) ReadResponse(HttpResponseMessage response, byte[] body)
    {
        if ((int)response.StatusCode is >= 300 and < 400)
        {
            throw new BridgeLanException("redirect_refused", message: "The bridge answered with a redirect, which is not followed.");
        }

        if (!response.IsSuccessStatusCode)
        {
            var status = response.StatusCode;
            BridgeConfigureReply? error = null;
            try
            {
                error = JsonSerializer.Deserialize(body, DoorkingJsonContext.Default.BridgeConfigureReply);
            }
            catch (JsonException)
            {
                // Non-JSON refusal body.
            }

            throw new BridgeLanException(
                error?.Error ?? "internal_error",
                error?.Field,
                error?.Error is null ? $"The bridge refused the request (HTTP {(int)status})." : null);
        }

        return (ReadSessionCookie(response), body);
    }

    /// <summary>The <c>session=&lt;u32&gt;</c> value of <c>Set-Cookie</c>, or null when absent or cleared.</summary>
    private static string? ReadSessionCookie(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var values))
        {
            return null;
        }

        foreach (var value in values)
        {
            if (!value.StartsWith("session=", StringComparison.Ordinal))
            {
                continue;
            }

            var token = value["session=".Length..].Split(';')[0].Trim();
            return uint.TryParse(token, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _)
                ? token
                : null;
        }

        return null;
    }

    private static T Deserialize<T>(byte[] bytes, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
    {
        try
        {
            return JsonSerializer.Deserialize(bytes, typeInfo) ?? throw new BridgeLanException("invalid_json");
        }
        catch (JsonException)
        {
            throw new BridgeLanException("invalid_json");
        }
    }

    private static BridgeConfigureReply ParseConfigureReply(byte[] bytes)
    {
        var reply = Deserialize(bytes, DoorkingJsonContext.Default.BridgeConfigureReply);
        return reply.Ok ? reply : throw new BridgeLanException(reply.Error ?? "internal_error", reply.Field);
    }
}
