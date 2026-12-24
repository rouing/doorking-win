using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Doorking.Core.Bridge;

/// <summary>A Protocomm Security 2 failure. <see cref="Code"/> is a stable <c>sec2_*</c> identifier.</summary>
public sealed class Sec2Exception(string code, string? message = null) : Exception(message ?? code)
{
    public string Code { get; } = code;
}

/// <summary>
/// AES-256-GCM session cipher with the ESP-IDF <c>protocomm_security2</c> <c>patch_ver = 1</c> nonce: a 12-byte IV whose
/// last four bytes are a big-endian counter, advanced by one for every message in either direction.
/// Mirrors <c>Sec2Cipher</c> in <c>web-ui/src/bridge/sec2.ts</c>.
/// </summary>
public sealed class Sec2Cipher : IDisposable
{
    private readonly byte[] _iv;
    private readonly AesGcm _aes;
    private bool _closed;

    public Sec2Cipher(ReadOnlySpan<byte> sessionKey, ReadOnlySpan<byte> initialNonce)
    {
        if (sessionKey.Length != Sec2Client.KeyBytes)
        {
            throw new ArgumentException($"Sec2 session key must be {Sec2Client.KeyBytes} bytes.", nameof(sessionKey));
        }

        if (initialNonce.Length != Sec2Client.NonceBytes)
        {
            throw new ArgumentException($"Sec2 initial nonce must be {Sec2Client.NonceBytes} bytes.", nameof(initialNonce));
        }

        if (BinaryPrimitives.ReadUInt32BigEndian(initialNonce[8..]) == 0)
        {
            throw new ArgumentException("Sec2 initial nonce counter must not be 0.", nameof(initialNonce));
        }

        _iv = initialNonce.ToArray();
        _aes = new AesGcm(sessionKey, Sec2Client.TagBytes);
    }

    /// <summary>Returns the current IV and advances the big-endian counter in bytes 8..11 by one.</summary>
    public static byte[] TakeAndIncrementNonce(byte[] iv)
    {
        ArgumentNullException.ThrowIfNull(iv);
        if (iv.Length != Sec2Client.NonceBytes)
        {
            throw new ArgumentException($"Sec2 nonce must be {Sec2Client.NonceBytes} bytes.", nameof(iv));
        }

        var counter = BinaryPrimitives.ReadUInt32BigEndian(iv.AsSpan(8));
        if (counter == 0)
        {
            throw new Sec2Exception("sec2_nonce_exhausted", "Sec2 nonce counter must not be 0.");
        }

        var current = (byte[])iv.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(iv.AsSpan(8), unchecked(counter + 1));
        return current;
    }

    /// <summary>Encrypts <paramref name="plaintext"/>; the result is ciphertext followed by the 16-byte tag.</summary>
    public byte[] Encrypt(ReadOnlySpan<byte> plaintext)
    {
        ThrowIfClosed();
        var nonce = TakeAndIncrementNonce(_iv);
        var output = new byte[plaintext.Length + Sec2Client.TagBytes];
        _aes.Encrypt(nonce, plaintext, output.AsSpan(0, plaintext.Length), output.AsSpan(plaintext.Length));
        return output;
    }

    /// <summary>Decrypts ciphertext followed by the 16-byte tag. Throws <see cref="Sec2Exception"/> on short input or a bad tag.</summary>
    public byte[] Decrypt(ReadOnlySpan<byte> ciphertextWithTag)
    {
        ThrowIfClosed();
        if (ciphertextWithTag.Length < Sec2Client.TagBytes + 1)
        {
            throw new Sec2Exception("sec2_invalid_payload");
        }

        var nonce = TakeAndIncrementNonce(_iv);
        var textLength = ciphertextWithTag.Length - Sec2Client.TagBytes;
        var plaintext = new byte[textLength];
        try
        {
            _aes.Decrypt(nonce, ciphertextWithTag[..textLength], ciphertextWithTag[textLength..], plaintext);
        }
        catch (CryptographicException)
        {
            throw new Sec2Exception("sec2_invalid_payload");
        }

        return plaintext;
    }

    public void Dispose()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        Array.Clear(_iv);
        _aes.Dispose();
    }

    private void ThrowIfClosed()
    {
        if (_closed)
        {
            throw new Sec2Exception("sec2_session_closed", "Security 2 session is closed.");
        }
    }
}

/// <summary>
/// Pure C# Protocomm Security 2 client: SRP6a (<c>ESP_NG_3072</c>, <c>g = 5</c>, SHA-512) with the minimal protobuf
/// <c>SessionData</c> / <c>Sec2Payload</c> framing. Mirrors <c>createSec2ClientHandshake</c> in
/// <c>web-ui/src/bridge/sec2.ts</c> and ESP-IDF <c>security2.c</c> byte for byte. Use
/// <see cref="BuildCmd0"/> -> <see cref="ProcessResp0"/> -> <see cref="ProcessResp1"/>.
/// </summary>
public sealed class Sec2Client
{
    public const int SrpByteLength = 384;
    public const int NonceBytes = 12;
    public const int KeyBytes = 32;
    public const int TagBytes = 16;

    private const string SrpNHex =
        "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74" +
        "020BBEA63B139B22514A08798E3404DDEF9519B3CD3A431B302B0A6DF25F1437" +
        "4FE1356D6D51C245E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7ED" +
        "EE386BFB5A899FA5AE9F24117C4B1FE649286651ECE45B3DC2007CB8A163BF05" +
        "98DA48361C55D39A69163FA8FD24CF5F83655D23DCA3AD961C62F356208552BB" +
        "9ED529077096966D670C354E4ABC9804F1746C08CA18217C32905E462E36CE3B" +
        "E39E772C180E86039B2783A2EC07A28FB5C55DF06F4C52C9DE2BCBF695581718" +
        "3995497CEA956AE515D2261898FA051015728E5A8AAAC42DAD33170D04507A33" +
        "A85521ABDF1CBA64ECFB850458DBEF0A8AEA71575D060C7DB3970F85A6E1E4C7" +
        "ABF5AE8CDB0933D71E8C94E04A25619DCEE3D2261AD2EE6BF12FFA06D98A0864" +
        "D87602733EC86A64521F2B18177B200CBBE117577A615D6C770988C0BAD946E2" +
        "08E24FA074E5AB3143DB5BFCE0FD108E4B82D120A93AD2CAFFFFFFFFFFFFFFFF";

    public static readonly BigInteger SrpN = BigInteger.Parse("0" + SrpNHex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
    public static readonly BigInteger SrpG = new(5);

    private static readonly byte[] NBytes = ToBytes(SrpN, SrpByteLength);
    private static readonly byte[] GBytes = ToBytes(SrpG, SrpByteLength);

    private readonly string _username;
    private readonly string _password;
    private readonly byte[] _userBytes;
    private readonly BigInteger _a;
    private readonly byte[] _aPub;
    private byte[]? _sessionKey;
    private byte[]? _expectedM2;

    /// <param name="username">SRP username sent in <c>SessionCmd0</c>.</param>
    /// <param name="password">SRP password used to derive the session verifier.</param>
    /// <param name="clientPrivateA">Fixed private value for test vectors; random when omitted.</param>
    public Sec2Client(string username, string password, BigInteger? clientPrivateA = null)
    {
        ArgumentNullException.ThrowIfNull(username);
        ArgumentNullException.ThrowIfNull(password);
        _username = username;
        _password = password;
        _userBytes = Encoding.UTF8.GetBytes(username);

        BigInteger a;
        if (clientPrivateA is { } fixedA)
        {
            a = fixedA % SrpN;
        }
        else
        {
            a = new BigInteger(RandomNumberGenerator.GetBytes(32), isUnsigned: true, isBigEndian: true) % SrpN;
        }

        _a = a.IsZero ? BigInteger.One : a;
        _aPub = ToBytes(BigInteger.ModPow(SrpG, _a, SrpN), SrpByteLength);
    }

    /// <summary>The client public value <c>A</c>, padded to 384 bytes.</summary>
    public byte[] ClientPublicKey => (byte[])_aPub.Clone();

    /// <summary>Builds the first handshake message (<c>SessionCmd0</c>: username and <c>A</c>).</summary>
    public byte[] BuildCmd0() => Sec2Proto.EncodeCmd0(_userBytes, _aPub);

    /// <summary>Consumes <c>SessionResp0</c> (<c>B</c> and salt) and returns <c>SessionCmd1</c> carrying the client proof <c>M1</c>.</summary>
    public byte[] ProcessResp0(ReadOnlySpan<byte> resp0)
    {
        var msg = Sec2Proto.DecodeSessionMessage(resp0);
        if (msg.Kind != Sec2MessageKind.Resp0 || msg.Status != 0 || msg.DevicePubkey.Length == 0)
        {
            throw new Sec2Exception("sec2_resp0_failed");
        }

        var b = FromBytes(msg.DevicePubkey);
        if ((b % SrpN).IsZero)
        {
            throw new Sec2Exception("sec2_invalid_B");
        }

        var bPad = ToBytes(b, SrpByteLength);
        var u = FromBytes(SHA512.HashData([.. _aPub, .. bPad]));
        if (u.IsZero)
        {
            throw new Sec2Exception("sec2_invalid_u");
        }

        var k = FromBytes(SHA512.HashData([.. NBytes, .. GBytes]));
        var inner = SHA512.HashData(Encoding.UTF8.GetBytes($"{_username}:{_password}"));
        var x = FromBytes(SHA512.HashData([.. msg.DeviceSalt, .. inner]));
        var gx = BigInteger.ModPow(SrpG, x, SrpN);
        var baseValue = (((b - (k * gx % SrpN)) % SrpN) + SrpN) % SrpN;
        var s = BigInteger.ModPow(baseValue, _a + (u * x), SrpN);
        var sessionHash = SHA512.HashData(ToBytes(s, 0));

        var hn = SHA512.HashData(NBytes);
        var hg = SHA512.HashData(GBytes);
        var hng = new byte[64];
        for (var i = 0; i < hng.Length; i++)
        {
            hng[i] = (byte)(hn[i] ^ hg[i]);
        }

        var m1 = SHA512.HashData([
            .. hng,
            .. SHA512.HashData(_userBytes),
            .. msg.DeviceSalt,
            .. _aPub,
            .. msg.DevicePubkey,
            .. sessionHash,
        ]);
        _expectedM2 = SHA512.HashData([.. _aPub, .. m1, .. sessionHash]);
        _sessionKey = sessionHash[..KeyBytes];
        return Sec2Proto.EncodeCmd1(m1);
    }

    /// <summary>Verifies the device proof <c>M2</c> in <c>SessionResp1</c> and returns the session cipher seeded with the device nonce.</summary>
    public Sec2Cipher ProcessResp1(ReadOnlySpan<byte> resp1)
    {
        if (_sessionKey is null || _expectedM2 is null)
        {
            throw new Sec2Exception("sec2_handshake_out_of_order");
        }

        // Single use: take the secrets out of the instance so a repeat call is rejected and nothing lingers.
        var sessionKey = _sessionKey;
        var expectedM2 = _expectedM2;
        _sessionKey = null;
        _expectedM2 = null;
        try
        {
            var msg = Sec2Proto.DecodeSessionMessage(resp1);
            if (msg.Kind != Sec2MessageKind.Resp1
                || msg.Status != 0
                || !CryptographicOperations.FixedTimeEquals(msg.DeviceProof, expectedM2)
                || msg.DeviceNonce.Length != NonceBytes)
            {
                throw new Sec2Exception("sec2_auth_failed");
            }

            return new Sec2Cipher(sessionKey, msg.DeviceNonce);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sessionKey);
            CryptographicOperations.ZeroMemory(expectedM2);
        }
    }

    /// <summary>Big-endian unsigned bytes left-padded to <paramref name="length"/> (minimal length when 0; the low bytes when longer).</summary>
    internal static byte[] ToBytes(BigInteger value, int length)
    {
        if (value.Sign < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(value), "Value must be non-negative.");
        }

        var raw = value.ToByteArray(isUnsigned: true, isBigEndian: true);
        if (length == 0 || raw.Length == length)
        {
            return raw;
        }

        if (raw.Length > length)
        {
            return raw[^length..];
        }

        var padded = new byte[length];
        raw.CopyTo(padded, length - raw.Length);
        return padded;
    }

    internal static BigInteger FromBytes(ReadOnlySpan<byte> bytes) =>
        bytes.IsEmpty ? BigInteger.Zero : new BigInteger(bytes, isUnsigned: true, isBigEndian: true);
}

internal enum Sec2MessageKind
{
    Cmd0,
    Resp0,
    Cmd1,
    Resp1,
}

internal sealed record Sec2Message(
    Sec2MessageKind Kind,
    long Status,
    byte[] Username,
    byte[] ClientPubkey,
    byte[] DevicePubkey,
    byte[] DeviceSalt,
    byte[] ClientProof,
    byte[] DeviceProof,
    byte[] DeviceNonce);

/// <summary>Minimal protobuf for <c>SessionData</c> (sec_ver = 2, field 12 = <c>Sec2Payload</c>).</summary>
internal static class Sec2Proto
{
    private static readonly byte[] Empty = [];

    public static byte[] EncodeCmd0(byte[] username, byte[] clientPubkey)
    {
        var sc0 = Concat(BytesField(1, username), BytesField(2, clientPubkey));
        var sec2 = BytesField(20, sc0);
        return Concat(EnumField(2, 2), BytesField(12, sec2));
    }

    public static byte[] EncodeCmd1(byte[] clientProof)
    {
        var sc1 = BytesField(1, clientProof);
        var sec2 = Concat(EnumField(1, 2), BytesField(22, sc1));
        return Concat(EnumField(2, 2), BytesField(12, sec2));
    }

    public static Sec2Message DecodeSessionMessage(ReadOnlySpan<byte> buffer)
    {
        var session = DecodeFields(buffer);
        if (GetInt(session, 2) != 2)
        {
            throw new Sec2Exception("sec2_bad_message", $"Unexpected SessionData sec_ver: {GetInt(session, 2)}");
        }

        if (!session.TryGetValue(12, out var sec2Raw) || sec2Raw is not byte[] sec2Bytes)
        {
            throw new Sec2Exception("sec2_bad_message", "Missing Sec2Payload in SessionData");
        }

        var sec2 = DecodeFields(sec2Bytes);
        var msgType = GetInt(sec2, 1);
        if (msgType == 0 && sec2.TryGetValue(20, out var c0) && c0 is byte[] c0Bytes)
        {
            var f = DecodeFields(c0Bytes);
            return new Sec2Message(Sec2MessageKind.Cmd0, 0, GetBytes(f, 1), GetBytes(f, 2), Empty, Empty, Empty, Empty, Empty);
        }

        if (msgType == 1 && sec2.TryGetValue(21, out var r0) && r0 is byte[] r0Bytes)
        {
            var f = DecodeFields(r0Bytes);
            return new Sec2Message(Sec2MessageKind.Resp0, GetInt(f, 1), Empty, Empty, GetBytes(f, 2), GetBytes(f, 3), Empty, Empty, Empty);
        }

        if (msgType == 2 && sec2.TryGetValue(22, out var c1) && c1 is byte[] c1Bytes)
        {
            var f = DecodeFields(c1Bytes);
            return new Sec2Message(Sec2MessageKind.Cmd1, 0, Empty, Empty, Empty, Empty, GetBytes(f, 1), Empty, Empty);
        }

        if (msgType == 3 && sec2.TryGetValue(23, out var r1) && r1 is byte[] r1Bytes)
        {
            var f = DecodeFields(r1Bytes);
            return new Sec2Message(Sec2MessageKind.Resp1, GetInt(f, 1), Empty, Empty, Empty, Empty, Empty, GetBytes(f, 2), GetBytes(f, 3));
        }

        throw new Sec2Exception("sec2_bad_message", $"Unsupported or malformed Sec2Payload msg={msgType}");
    }

    private static byte[] Varint(long value)
    {
        var v = (uint)value;
        var output = new List<byte>(5);
        while (v >= 0x80)
        {
            output.Add((byte)((v & 0x7f) | 0x80));
            v >>= 7;
        }

        output.Add((byte)(v & 0x7f));
        return [.. output];
    }

    private static byte[] BytesField(int field, byte[] data) =>
        Concat(Varint((field << 3) | 2), Varint(data.Length), data);

    private static byte[] EnumField(int field, int value) =>
        value == 0 ? [] : Concat(Varint(field << 3), Varint(value));

    private static byte[] Concat(params byte[][] parts)
    {
        var output = new byte[parts.Sum(p => p.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(output, offset);
            offset += part.Length;
        }

        return output;
    }

    private static long GetInt(Dictionary<int, object> fields, int key) =>
        fields.TryGetValue(key, out var v) && v is long n ? n : 0;

    private static byte[] GetBytes(Dictionary<int, object> fields, int key) =>
        fields.TryGetValue(key, out var v) && v is byte[] b ? b : Empty;

    private static Dictionary<int, object> DecodeFields(ReadOnlySpan<byte> buffer)
    {
        var fields = new Dictionary<int, object>();
        var pos = 0;

        long ReadVarint(ReadOnlySpan<byte> buf, ref int p)
        {
            long value = 0;
            var shift = 0;
            while (p < buf.Length)
            {
                var b = buf[p++];
                value += (long)(b & 0x7f) << shift;
                if ((b & 0x80) == 0)
                {
                    return value;
                }

                shift += 7;
                if (shift > 49)
                {
                    throw new Sec2Exception("sec2_bad_message", "Protobuf varint overflow");
                }
            }

            throw new Sec2Exception("sec2_bad_message", "Truncated protobuf varint");
        }

        while (pos < buffer.Length)
        {
            var tag = ReadVarint(buffer, ref pos);
            var field = (int)(tag >> 3);
            var wire = (int)(tag & 7);
            if (field == 0)
            {
                throw new Sec2Exception("sec2_bad_message", "Invalid protobuf field 0");
            }

            switch (wire)
            {
                case 0:
                    fields[field] = ReadVarint(buffer, ref pos);
                    break;
                case 1:
                    if (pos + 8 > buffer.Length)
                    {
                        throw new Sec2Exception("sec2_bad_message", "Truncated fixed64 field");
                    }

                    pos += 8;
                    break;
                case 2:
                    var length = ReadVarint(buffer, ref pos);
                    if (length > buffer.Length - pos)
                    {
                        throw new Sec2Exception("sec2_bad_message", "Truncated length-delimited field");
                    }

                    fields[field] = buffer.Slice(pos, (int)length).ToArray();
                    pos += (int)length;
                    break;
                case 5:
                    if (pos + 4 > buffer.Length)
                    {
                        throw new Sec2Exception("sec2_bad_message", "Truncated fixed32 field");
                    }

                    pos += 4;
                    break;
                default:
                    throw new Sec2Exception("sec2_bad_message", $"Unsupported protobuf wire type {wire}");
            }
        }

        return fields;
    }
}
