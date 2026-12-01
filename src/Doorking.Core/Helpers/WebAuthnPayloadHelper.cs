using System.Buffers;
using System.Text;
using System.Text.Json;
using Doorking.Core.Auth;

namespace Doorking.Core.Helpers;

public sealed record ParsedWebAuthnCredentialDescriptor(
    byte[] Id,
    string Type,
    IReadOnlyList<string> Transports);

public sealed record ParsedWebAuthnRegistrationOptions(
    string RpId,
    string RpName,
    string? RpIcon,
    byte[] UserId,
    string UserName,
    string UserDisplayName,
    string Challenge,
    IReadOnlyList<int> PubKeyCredParamAlgs,
    uint TimeoutMilliseconds,
    IReadOnlyList<ParsedWebAuthnCredentialDescriptor> ExcludeCredentials,
    string? AuthenticatorAttachment,
    string? ResidentKey,
    bool RequireResidentKey,
    string? UserVerification,
    string? Attestation);

public sealed record ParsedWebAuthnAssertionOptions(
    string RpId,
    string Challenge,
    uint TimeoutMilliseconds,
    IReadOnlyList<ParsedWebAuthnCredentialDescriptor> AllowCredentials,
    string? UserVerification,
    string? U2fAppId);

/// <summary>
/// Pure .NET 10, AOT-safe WebAuthn helper for Base64Url encoding/decoding, W3C
/// <c>clientDataJSON</c> construction, server option parsing, and
/// <c>@simplewebauthn/server</c>-compatible registration/assertion JSON payloads.
/// </summary>
public static class WebAuthnPayloadHelper
{
    public const string ClientDataTypeCreate = "webauthn.create";
    public const string ClientDataTypeGet = "webauthn.get";

    // Microsoft webauthn.h WEBAUTHN_CTAP_TRANSPORT_* bitmask values.
    public const uint TransportUsb = 0x00000001;
    public const uint TransportNfc = 0x00000002;
    public const uint TransportBle = 0x00000004;
    public const uint TransportInternal = 0x00000010;
    public const uint TransportHybrid = 0x00000020;

    private static readonly int[] DefaultCoseAlgorithms = [-7, -257]; // ES256, RS256

    public static string ToBase64Url(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return string.Empty;
        }

        var base64 = Convert.ToBase64String(bytes);
        return base64.Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    public static byte[] FromBase64Url(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        var trimmed = value.Trim();
        var paddedLength = trimmed.Length + ((4 - (trimmed.Length % 4)) % 4);
        if (trimmed.Length % 4 == 1)
        {
            throw new FormatException("Invalid Base64Url string length.");
        }

        var chars = new char[paddedLength];
        for (var i = 0; i < trimmed.Length; i++)
        {
            chars[i] = trimmed[i] switch
            {
                '-' => '+',
                '_' => '/',
                _ => trimmed[i],
            };
        }

        for (var i = trimmed.Length; i < paddedLength; i++)
        {
            chars[i] = '=';
        }

        return Convert.FromBase64CharArray(chars, 0, chars.Length);
    }

    /// <summary>
    /// Normalizes a DoorKing server URL to the exact WebAuthn origin string expected by
    /// <c>api/web/auth.ts</c> (<c>https://host</c> or <c>http://localhost:port</c>).
    /// </summary>
    public static string NormalizeOrigin(string serverUrl)
    {
        if (!ServerUrlHelper.TryParseServerUri(serverUrl, out var uri) || uri is null)
        {
            throw new ArgumentException("Enter a valid server URL.", nameof(serverUrl));
        }

        return uri.GetLeftPart(UriPartial.Authority);
    }

    public static byte[] BuildClientDataJsonBytes(
        string type,
        string challengeBase64Url,
        string origin,
        bool crossOrigin = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(challengeBase64Url);
        ArgumentException.ThrowIfNullOrWhiteSpace(origin);

        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type", type);
            writer.WriteString("challenge", challengeBase64Url);
            writer.WriteString("origin", origin);
            writer.WriteBoolean("crossOrigin", crossOrigin);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    public static string BuildClientDataJson(
        string type,
        string challengeBase64Url,
        string origin,
        bool crossOrigin = false) =>
        Encoding.UTF8.GetString(BuildClientDataJsonBytes(type, challengeBase64Url, origin, crossOrigin));

    public static ParsedWebAuthnRegistrationOptions ParseRegistrationOptions(JsonElement options)
    {
        if (options.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("Passkey registration options must be a JSON object.");
        }

        var challenge = GetRequiredString(options, "challenge");

        if (!options.TryGetProperty("rp", out var rpObj) || rpObj.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("Passkey registration options are missing 'rp'.");
        }

        var rpId = GetRequiredString(rpObj, "id");
        var rpName = GetOptionalString(rpObj, "name") ?? rpId;
        var rpIcon = GetOptionalString(rpObj, "icon");

        if (!options.TryGetProperty("user", out var userObj) || userObj.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("Passkey registration options are missing 'user'.");
        }

        var userIdB64 = GetRequiredString(userObj, "id");
        var userIdBytes = FromBase64Url(userIdB64);
        var userName = GetRequiredString(userObj, "name");
        var userDisplayName = GetOptionalString(userObj, "displayName") ?? userName;

        var algs = new List<int>();
        if (options.TryGetProperty("pubKeyCredParams", out var paramsEl) && paramsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in paramsEl.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object
                    && item.TryGetProperty("alg", out var algEl)
                    && algEl.TryGetInt32(out var alg))
                {
                    algs.Add(alg);
                }
            }
        }

        if (algs.Count == 0)
        {
            algs.AddRange(DefaultCoseAlgorithms);
        }

        var timeoutMs = GetOptionalUInt32(options, "timeout", 60_000u);
        var excludeCredentials = ParseCredentialDescriptors(options, "excludeCredentials");

        string? authenticatorAttachment = null;
        string? residentKey = null;
        var requireResidentKey = false;
        string? userVerification = null;

        if (options.TryGetProperty("authenticatorSelection", out var selEl) && selEl.ValueKind == JsonValueKind.Object)
        {
            authenticatorAttachment = GetOptionalString(selEl, "authenticatorAttachment");
            residentKey = GetOptionalString(selEl, "residentKey");
            if (selEl.TryGetProperty("requireResidentKey", out var rrkEl) && rrkEl.ValueKind == JsonValueKind.True)
            {
                requireResidentKey = true;
            }

            if (string.Equals(residentKey, "required", StringComparison.OrdinalIgnoreCase))
            {
                requireResidentKey = true;
            }

            userVerification = GetOptionalString(selEl, "userVerification");
        }

        var attestation = GetOptionalString(options, "attestation");

        return new ParsedWebAuthnRegistrationOptions(
            RpId: rpId,
            RpName: rpName,
            RpIcon: rpIcon,
            UserId: userIdBytes,
            UserName: userName,
            UserDisplayName: userDisplayName,
            Challenge: challenge,
            PubKeyCredParamAlgs: algs,
            TimeoutMilliseconds: timeoutMs,
            ExcludeCredentials: excludeCredentials,
            AuthenticatorAttachment: authenticatorAttachment,
            ResidentKey: residentKey,
            RequireResidentKey: requireResidentKey,
            UserVerification: userVerification,
            Attestation: attestation);
    }

    public static ParsedWebAuthnAssertionOptions ParseAssertionOptions(JsonElement options, string? fallbackRpId = null)
    {
        if (options.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("Passkey assertion options must be a JSON object.");
        }

        var challenge = GetRequiredString(options, "challenge");
        var rpId = GetOptionalString(options, "rpId") ?? fallbackRpId;
        if (string.IsNullOrWhiteSpace(rpId))
        {
            throw new FormatException("Passkey assertion options are missing 'rpId'.");
        }

        var timeoutMs = GetOptionalUInt32(options, "timeout", 60_000u);
        var allowCredentials = ParseCredentialDescriptors(options, "allowCredentials");
        var userVerification = GetOptionalString(options, "userVerification");

        string? u2fAppId = null;
        if (options.TryGetProperty("extensions", out var extEl) && extEl.ValueKind == JsonValueKind.Object)
        {
            u2fAppId = GetOptionalString(extEl, "appid");
        }

        return new ParsedWebAuthnAssertionOptions(
            RpId: rpId,
            Challenge: challenge,
            TimeoutMilliseconds: timeoutMs,
            AllowCredentials: allowCredentials,
            UserVerification: userVerification,
            U2fAppId: u2fAppId);
    }

    public static JsonElement BuildRegistrationResponseJson(
        byte[] credentialId,
        byte[] clientDataJsonBytes,
        byte[] attestationObject,
        byte[]? authenticatorData = null,
        IReadOnlyList<string>? transports = null,
        string? authenticatorAttachment = null)
    {
        ArgumentNullException.ThrowIfNull(credentialId);
        ArgumentNullException.ThrowIfNull(clientDataJsonBytes);
        ArgumentNullException.ThrowIfNull(attestationObject);

        if (credentialId.Length == 0)
        {
            throw new ArgumentException("Credential ID cannot be empty.", nameof(credentialId));
        }

        var id = ToBase64Url(credentialId);
        var buffer = new ArrayBufferWriter<byte>(1024);

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("id", id);
            writer.WriteString("rawId", id);
            writer.WriteString("type", "public-key");

            if (!string.IsNullOrWhiteSpace(authenticatorAttachment))
            {
                writer.WriteString("authenticatorAttachment", authenticatorAttachment);
            }

            writer.WritePropertyName("response");
            writer.WriteStartObject();
            writer.WriteString("clientDataJSON", ToBase64Url(clientDataJsonBytes));
            writer.WriteString("attestationObject", ToBase64Url(attestationObject));

            if (authenticatorData is { Length: > 0 })
            {
                writer.WriteString("authenticatorData", ToBase64Url(authenticatorData));
            }

            if (transports is { Count: > 0 })
            {
                writer.WritePropertyName("transports");
                writer.WriteStartArray();
                foreach (var transport in transports)
                {
                    if (!string.IsNullOrWhiteSpace(transport))
                    {
                        writer.WriteStringValue(transport);
                    }
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();

            writer.WritePropertyName("clientExtensionResults");
            writer.WriteStartObject();
            writer.WriteEndObject();

            writer.WriteEndObject();
        }

        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.Clone();
    }

    public static JsonElement BuildAuthenticationResponseJson(
        byte[] credentialId,
        byte[] clientDataJsonBytes,
        byte[] authenticatorData,
        byte[] signature,
        byte[]? userHandle = null,
        string? authenticatorAttachment = null)
    {
        ArgumentNullException.ThrowIfNull(credentialId);
        ArgumentNullException.ThrowIfNull(clientDataJsonBytes);
        ArgumentNullException.ThrowIfNull(authenticatorData);
        ArgumentNullException.ThrowIfNull(signature);

        if (credentialId.Length == 0)
        {
            throw new ArgumentException("Credential ID cannot be empty.", nameof(credentialId));
        }

        var id = ToBase64Url(credentialId);
        var buffer = new ArrayBufferWriter<byte>(1024);

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("id", id);
            writer.WriteString("rawId", id);
            writer.WriteString("type", "public-key");

            if (!string.IsNullOrWhiteSpace(authenticatorAttachment))
            {
                writer.WriteString("authenticatorAttachment", authenticatorAttachment);
            }

            writer.WritePropertyName("response");
            writer.WriteStartObject();
            writer.WriteString("clientDataJSON", ToBase64Url(clientDataJsonBytes));
            writer.WriteString("authenticatorData", ToBase64Url(authenticatorData));
            writer.WriteString("signature", ToBase64Url(signature));

            if (userHandle is { Length: > 0 })
            {
                writer.WriteString("userHandle", ToBase64Url(userHandle));
            }

            writer.WriteEndObject();

            writer.WritePropertyName("clientExtensionResults");
            writer.WriteStartObject();
            writer.WriteEndObject();

            writer.WriteEndObject();
        }

        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.Clone();
    }

    public static uint EncodeTransportsMask(IEnumerable<string>? transports)
    {
        if (transports is null)
        {
            return 0;
        }

        uint mask = 0;
        foreach (var raw in transports)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            mask |= raw.Trim().ToLowerInvariant() switch
            {
                "usb" => TransportUsb,
                "nfc" => TransportNfc,
                "ble" => TransportBle,
                "internal" => TransportInternal,
                "hybrid" => TransportHybrid,
                _ => 0u,
            };
        }

        return mask;
    }

    public static IReadOnlyList<string> DecodeTransportsMask(uint mask)
    {
        if (mask == 0)
        {
            return [];
        }

        var list = new List<string>(5);
        if ((mask & TransportUsb) != 0) list.Add("usb");
        if ((mask & TransportNfc) != 0) list.Add("nfc");
        if ((mask & TransportBle) != 0) list.Add("ble");
        if ((mask & TransportInternal) != 0) list.Add("internal");
        if ((mask & TransportHybrid) != 0) list.Add("hybrid");
        return list;
    }

    private static IReadOnlyList<ParsedWebAuthnCredentialDescriptor> ParseCredentialDescriptors(
        JsonElement parent,
        string propertyName)
    {
        var list = new List<ParsedWebAuthnCredentialDescriptor>();
        if (!parent.TryGetProperty(propertyName, out var arrayEl) || arrayEl.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var item in arrayEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var idStr = GetOptionalString(item, "id");
            if (string.IsNullOrWhiteSpace(idStr))
            {
                continue;
            }

            var idBytes = FromBase64Url(idStr);
            if (idBytes.Length == 0)
            {
                continue;
            }

            var type = GetOptionalString(item, "type") ?? "public-key";
            var transports = new List<string>();
            if (item.TryGetProperty("transports", out var transportsEl) && transportsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var t in transportsEl.EnumerateArray())
                {
                    if (t.ValueKind == JsonValueKind.String)
                    {
                        var str = t.GetString();
                        if (!string.IsNullOrWhiteSpace(str))
                        {
                            transports.Add(str);
                        }
                    }
                }
            }

            list.Add(new ParsedWebAuthnCredentialDescriptor(idBytes, type, transports));
        }

        return list;
    }

    private static string GetRequiredString(JsonElement obj, string propertyName)
    {
        var value = GetOptionalString(obj, propertyName);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new FormatException($"Passkey options are missing required property '{propertyName}'.");
        }

        return value;
    }

    private static string? GetOptionalString(JsonElement obj, string propertyName)
    {
        if (obj.TryGetProperty(propertyName, out var el) && el.ValueKind == JsonValueKind.String)
        {
            var str = el.GetString();
            return string.IsNullOrWhiteSpace(str) ? null : str;
        }

        return null;
    }

    private static uint GetOptionalUInt32(JsonElement obj, string propertyName, uint defaultValue)
    {
        if (obj.TryGetProperty(propertyName, out var el) && el.TryGetUInt32(out var val) && val > 0)
        {
            return val;
        }

        return defaultValue;
    }
}
