using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Doorking.Core.Models;

namespace Doorking.Core.Bridge;

/// <summary>Typed BLE provisioning / OTA protocol error.</summary>
public sealed class BridgeBleException(string code, string? message = null)
    : Exception(message ?? $"Bluetooth bridge error ({code})")
{
    public string Code { get; } = code;
}

/// <summary>Decoded 3-byte BLE Security 2 frame (<c>[channel: u8, len_be: u16, payload...]</c>).</summary>
public sealed record BleSec2Frame(byte Channel, byte[] Payload)
{
    public bool Equals(BleSec2Frame? other) =>
        other is not null && Channel == other.Channel && Payload.AsSpan().SequenceEqual(other.Payload);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Channel);
        hash.Add(Payload.Length);
        if (Payload.Length > 0)
        {
            hash.Add(Payload[0]);
            hash.Add(Payload[^1]);
        }

        return hash.ToHashCode();
    }
}

/// <summary>
/// Pure-C# BLE GATT protocol constants, NDJSON &amp; Security 2 frame chunking/reassembly,
/// MTU clamping, OTA packet encoding, and 16 KiB window ACK state machine matching
/// <c>DKS-RS232-USB-BRIDGE/main/prov_ble.c</c> and <c>web-ui/src/bridge/web-bluetooth.ts</c>.
/// </summary>
public static class BridgeBleProtocol
{
    public const string BridgeBleNamePrefix = "DKS-Bridge-";

    public static readonly Guid ServiceUuid = new("d9a40000-7b3c-4f2e-9a1d-6c8e5f102b00");
    public static readonly Guid InfoCharacteristicUuid = new("d9a40001-7b3c-4f2e-9a1d-6c8e5f102b00");
    public static readonly Guid ControlCharacteristicUuid = new("d9a40002-7b3c-4f2e-9a1d-6c8e5f102b00");
    public static readonly Guid OtaCharacteristicUuid = new("d9a40003-7b3c-4f2e-9a1d-6c8e5f102b00");
    public static readonly Guid CccdUuid = new("00002902-0000-1000-8000-00805f9b34fb");

    public const int DefaultMtu = 23;
    public const int MinOtaMtu = 40;
    public const int MinAttPayload = 20;
    public const int MaxAttPayload = 512;

    public const byte ChanSec2Session = 0x01;
    public const byte ChanSec2Cmd = 0x02;
    public const int Sec2MaxFrameBytes = 2048;
    public const int MaxNdjsonLineBytes = 2048;

    public const int OtaWindowBytes = 16_384;
    public const int OtaMinChunkBytes = 16;
    public const int OtaMaxChunkBytes = 496;

    public static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(8);
    public static readonly TimeSpan SrpTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan OtaBeginTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan OtaAckTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Computes ATT write payload size: <c>max(20, min(mtu - 3, 512))</c>.</summary>
    public static int GetAttPayloadSize(int mtu) =>
        Math.Max(MinAttPayload, Math.Min(mtu - 3, MaxAttPayload));

    /// <summary>True when <paramref name="mtu"/> meets the minimum 40-byte requirement for BLE OTA ACK notifications.</summary>
    public static bool IsOtaMtuSupported(int mtu) => mtu >= MinOtaMtu;

    /// <summary>Throws <see cref="BridgeBleException"/> (<c>mtu_too_small</c>) when negotiated <paramref name="mtu"/> is below 40.</summary>
    public static void RequireOtaMtu(int mtu)
    {
        if (mtu < MinOtaMtu)
        {
            throw new BridgeBleException(
                "mtu_too_small",
                $"Bluetooth MTU ({mtu}) is too small for OTA (minimum {MinOtaMtu}).");
        }
    }

    /// <summary>
    /// Computes the BLE OTA chunk payload size <c>clamp(mtu - 7, 16, min(maxChunk, 496))</c>,
    /// throwing <see cref="BridgeBleException"/> (<c>mtu_too_small</c>) if <paramref name="mtu"/> is below 40.
    /// </summary>
    public static int GetOtaChunkSize(int mtu, int maxChunk = OtaMaxChunkBytes)
    {
        RequireOtaMtu(mtu);
        var effectiveMax = maxChunk <= 0 ? OtaMaxChunkBytes : maxChunk;
        var upper = Math.Max(OtaMinChunkBytes, Math.Min(effectiveMax, OtaMaxChunkBytes));
        return Math.Clamp(mtu - 7, OtaMinChunkBytes, upper);
    }

    /// <summary>Splits <paramref name="bytes"/> into slices of at most <paramref name="maxChunkBytes"/>.</summary>
    public static IReadOnlyList<byte[]> ChunkBytes(ReadOnlySpan<byte> bytes, int maxChunkBytes = MinAttPayload)
    {
        if (maxChunkBytes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxChunkBytes), "maxChunkBytes must be at least 1.");
        }

        if (bytes.IsEmpty)
        {
            return [];
        }

        var count = (bytes.Length + maxChunkBytes - 1) / maxChunkBytes;
        var chunks = new List<byte[]>(count);
        var offset = 0;
        while (offset < bytes.Length)
        {
            var len = Math.Min(maxChunkBytes, bytes.Length - offset);
            chunks.Add(bytes.Slice(offset, len).ToArray());
            offset += len;
        }

        return chunks;
    }

    /// <summary>Encodes a UTF-8 NDJSON payload (appending <c>\n</c> if missing) and chunks it into <c>&lt;= maxChunkBytes</c> pieces.</summary>
    public static IReadOnlyList<byte[]> ChunkPlainWrite(string payload, int maxChunkBytes = MinAttPayload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return ChunkPlainWrite(Encoding.UTF8.GetBytes(payload), maxChunkBytes);
    }

    /// <summary>Ensures <paramref name="payload"/> ends with <c>\n</c> (<c>0x0A</c>) and chunks it into <c>&lt;= maxChunkBytes</c> pieces.</summary>
    public static IReadOnlyList<byte[]> ChunkPlainWrite(ReadOnlySpan<byte> payload, int maxChunkBytes = MinAttPayload)
    {
        if (maxChunkBytes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxChunkBytes), "maxChunkBytes must be at least 1.");
        }

        if (!payload.IsEmpty && payload[^1] == (byte)'\n')
        {
            return ChunkBytes(payload, maxChunkBytes);
        }

        var terminated = new byte[payload.Length + 1];
        payload.CopyTo(terminated);
        terminated[^1] = (byte)'\n';
        return ChunkBytes(terminated, maxChunkBytes);
    }

    /// <summary>Encodes a BLE Security 2 frame: <c>[channel: u8 (0x01/0x02), len_be: u16, payload...]</c>.</summary>
    public static byte[] EncodeSec2Frame(byte channel, ReadOnlySpan<byte> payload)
    {
        if (channel is not (ChanSec2Session or ChanSec2Cmd))
        {
            throw new ArgumentOutOfRangeException(nameof(channel), $"Invalid BLE Sec2 channel: {channel}.");
        }

        if (payload.IsEmpty)
        {
            throw new ArgumentException("BLE Sec2 frame payload must not be empty.", nameof(payload));
        }

        if (3 + payload.Length > Sec2MaxFrameBytes)
        {
            throw new ArgumentException($"BLE Sec2 frame ({3 + payload.Length} B) exceeds {Sec2MaxFrameBytes} B.", nameof(payload));
        }

        var frame = new byte[3 + payload.Length];
        frame[0] = channel;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(1, 2), (ushort)payload.Length);
        payload.CopyTo(frame.AsSpan(3));
        return frame;
    }

    /// <summary>Decodes a single complete 3-byte BLE Security 2 frame.</summary>
    public static BleSec2Frame DecodeSec2Frame(ReadOnlySpan<byte> frameBytes)
    {
        if (frameBytes.Length < 4 || frameBytes.Length > Sec2MaxFrameBytes)
        {
            throw new BridgeBleException("sec2_invalid_payload");
        }

        var channel = frameBytes[0];
        if (channel is not (ChanSec2Session or ChanSec2Cmd))
        {
            throw new BridgeBleException("sec2_invalid_payload");
        }

        var len = BinaryPrimitives.ReadUInt16BigEndian(frameBytes.Slice(1, 2));
        if (len == 0 || 3 + len != frameBytes.Length)
        {
            throw new BridgeBleException("sec2_invalid_payload");
        }

        return new BleSec2Frame(channel, frameBytes[3..].ToArray());
    }

    /// <summary>Encodes a BLE GATT OTA packet: <c>[offset_le32, payload...]</c>.</summary>
    public static byte[] EncodeBleOtaPacket(uint offset, ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty)
        {
            throw new ArgumentException("OTA packet payload must not be empty.", nameof(payload));
        }

        var packet = new byte[4 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0, 4), offset);
        payload.CopyTo(packet.AsSpan(4));
        return packet;
    }

    /// <summary>Parses a JSON ACK notification sent by <c>prov_ble.c</c> on <c>d9a40003</c>.</summary>
    public static BleOtaAck ParseBleOtaAck(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new BridgeBleException("invalid_json");
        }

        try
        {
            var trimmed = json.Trim();
            using var doc = JsonDocument.Parse(trimmed);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("ok", out var okProp)
                || okProp.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw new BridgeBleException("invalid_json");
            }

            return JsonSerializer.Deserialize(trimmed, DoorkingJsonContext.Default.BleOtaAck)
                ?? throw new BridgeBleException("invalid_json");
        }
        catch (JsonException)
        {
            throw new BridgeBleException("invalid_json");
        }
    }
}

/// <summary>Incrementally reassembles <c>\n</c>-delimited NDJSON lines from BLE Control notifications.</summary>
public sealed class BleNdjsonReassembler(int maxBytes = BridgeBleProtocol.MaxNdjsonLineBytes)
{
    private readonly MemoryStream _buffer = new();

    public bool IsEmpty => _buffer.Length == 0;

    public void Reset() => _buffer.SetLength(0);

    public IReadOnlyList<string> Push(ReadOnlySpan<byte> chunk)
    {
        if (chunk.IsEmpty)
        {
            return [];
        }

        var lines = new List<string>();
        foreach (var b in chunk)
        {
            if (b == (byte)'\n')
            {
                var raw = _buffer.GetBuffer();
                var len = (int)_buffer.Length;
                if (len > 0 && raw[len - 1] == (byte)'\r')
                {
                    len--;
                }

                lines.Add(Encoding.UTF8.GetString(raw, 0, len));
                _buffer.SetLength(0);
            }
            else
            {
                if (_buffer.Length + 1 > maxBytes)
                {
                    _buffer.SetLength(0);
                    throw new BridgeBleException("request_too_large");
                }

                _buffer.WriteByte(b);
            }
        }

        return lines;
    }
}

/// <summary>Incrementally reassembles 3-byte BLE Security 2 frames across GATT notifications.</summary>
public sealed class BleSec2FrameReassembler
{
    private readonly List<byte> _buf = [];

    public bool IsEmpty => _buf.Count == 0;

    public void Reset() => _buf.Clear();

    public IReadOnlyList<BleSec2Frame> Push(ReadOnlySpan<byte> chunk)
    {
        if (chunk.IsEmpty)
        {
            return [];
        }

        foreach (var b in chunk)
        {
            _buf.Add(b);
        }

        var frames = new List<BleSec2Frame>();
        var pos = 0;
        while (_buf.Count - pos >= 3)
        {
            var channel = _buf[pos];
            if (channel is not (BridgeBleProtocol.ChanSec2Session or BridgeBleProtocol.ChanSec2Cmd))
            {
                Reset();
                throw new BridgeBleException("sec2_invalid_payload");
            }

            var len = (_buf[pos + 1] << 8) | _buf[pos + 2];
            if (len <= 0 || 3 + len > BridgeBleProtocol.Sec2MaxFrameBytes)
            {
                Reset();
                throw new BridgeBleException("sec2_invalid_payload");
            }

            if (_buf.Count - pos < 3 + len)
            {
                break;
            }

            var payload = new byte[len];
            _buf.CopyTo(pos + 3, payload, 0, len);
            frames.Add(new BleSec2Frame(channel, payload));
            pos += 3 + len;
        }

        if (pos > 0)
        {
            _buf.RemoveRange(0, pos);
        }

        return frames;
    }
}

/// <summary>
/// Tracks 16 KiB BLE OTA ACK windows matching <c>prov_ble.c</c> (<c>BLE_OTA_NOTIFY_STEP = 16384</c>)
/// and <c>web-bluetooth.ts</c> (<c>BLE_OTA_WINDOW_BYTES = 16384</c>).
/// </summary>
public sealed class BleOtaWindowTracker
{
    public BleOtaWindowTracker(long totalBytes, int windowBytes = BridgeBleProtocol.OtaWindowBytes)
    {
        if (totalBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalBytes), "totalBytes must be positive.");
        }

        if (windowBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(windowBytes), "windowBytes must be positive.");
        }

        TotalBytes = totalBytes;
        WindowBytes = windowBytes;
    }

    public long TotalBytes { get; }

    public int WindowBytes { get; }

    public long LastAckedWindow { get; private set; }

    /// <summary>True when writing up to <paramref name="newOffset"/> crosses a 16 KiB boundary or reaches EOF.</summary>
    public bool ShouldAwaitAck(long newOffset)
    {
        var nextWindow = newOffset / WindowBytes;
        return nextWindow != LastAckedWindow || newOffset >= TotalBytes;
    }

    /// <summary>Records an ACK up to <paramref name="ackedOffset"/>.</summary>
    public void OnAckReceived(long ackedOffset) =>
        LastAckedWindow = ackedOffset / WindowBytes;
}
