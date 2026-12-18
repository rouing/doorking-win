using System.Buffers.Binary;
using System.Text;
using Doorking.Core.Bridge;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class BridgeBleProtocolTests
{
    [Fact]
    public void Uuids_MatchFirmwareSpecification()
    {
        Assert.Equal(new Guid("d9a40000-7b3c-4f2e-9a1d-6c8e5f102b00"), BridgeBleProtocol.ServiceUuid);
        Assert.Equal(new Guid("d9a40001-7b3c-4f2e-9a1d-6c8e5f102b00"), BridgeBleProtocol.InfoCharacteristicUuid);
        Assert.Equal(new Guid("d9a40002-7b3c-4f2e-9a1d-6c8e5f102b00"), BridgeBleProtocol.ControlCharacteristicUuid);
        Assert.Equal(new Guid("d9a40003-7b3c-4f2e-9a1d-6c8e5f102b00"), BridgeBleProtocol.OtaCharacteristicUuid);
        Assert.Equal(new Guid("00002902-0000-1000-8000-00805f9b34fb"), BridgeBleProtocol.CccdUuid);
    }

    [Fact]
    public void AttPayloadAndOtaChunkClamping_EnforceMtuGuards()
    {
        Assert.Equal(20, BridgeBleProtocol.GetAttPayloadSize(23));
        Assert.Equal(244, BridgeBleProtocol.GetAttPayloadSize(247));
        Assert.Equal(512, BridgeBleProtocol.GetAttPayloadSize(600));

        var ex = Assert.Throws<BridgeBleException>(() => BridgeBleProtocol.RequireOtaMtu(39));
        Assert.Equal("mtu_too_small", ex.Code);
        Assert.Throws<BridgeBleException>(() => BridgeBleProtocol.GetOtaChunkSize(23));

        Assert.Equal(33, BridgeBleProtocol.GetOtaChunkSize(40));
        Assert.Equal(240, BridgeBleProtocol.GetOtaChunkSize(247));
        Assert.Equal(496, BridgeBleProtocol.GetOtaChunkSize(517));
        Assert.Equal(256, BridgeBleProtocol.GetOtaChunkSize(517, maxChunk: 256));
    }

    [Fact]
    public void NdjsonChunkingAndReassembly_HandlesSplitsCrlfAndMaxBytes()
    {
        var chunks = BridgeBleProtocol.ChunkPlainWrite("{\"op\":\"info\",\"hello\":\"world\"}", maxChunkBytes: 12);
        Assert.True(chunks.Count >= 3);
        Assert.All(chunks, c => Assert.InRange(c.Length, 1, 12));
        Assert.Equal((byte)'\n', chunks[^1][^1]);

        var reassembler = new BleNdjsonReassembler(maxBytes: 64);
        var lines = new List<string>();
        foreach (var chunk in chunks)
        {
            lines.AddRange(reassembler.Push(chunk));
        }

        Assert.Equal(["{\"op\":\"info\",\"hello\":\"world\"}"], lines);
        Assert.True(reassembler.IsEmpty);

        // Handles CRLF and multiple lines in one chunk
        var multi = reassembler.Push("{\"a\":1}\r\n{\"b\":2}\n"u8);
        Assert.Equal(["{\"a\":1}", "{\"b\":2}"], multi);

        // Enforces line limit
        var tooLong = Encoding.ASCII.GetBytes(new string('x', 65));
        var err = Assert.Throws<BridgeBleException>(() => reassembler.Push(tooLong));
        Assert.Equal("request_too_large", err.Code);
    }

    [Fact]
    public void Sec2FrameEncodeDecodeAndReassembly_HandlesChunkedFrames()
    {
        var payload = Enumerable.Range(0, 120).Select(i => (byte)i).ToArray();
        var frame = BridgeBleProtocol.EncodeSec2Frame(BridgeBleProtocol.ChanSec2Cmd, payload);
        Assert.Equal(123, frame.Length);
        Assert.Equal(BridgeBleProtocol.ChanSec2Cmd, frame[0]);
        Assert.Equal((ushort)120, BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(1, 2)));

        var reassembler = new BleSec2FrameReassembler();
        var outFrames = new List<BleSec2Frame>();
        foreach (var slice in BridgeBleProtocol.ChunkBytes(frame, maxChunkBytes: 20))
        {
            outFrames.AddRange(reassembler.Push(slice));
        }

        var single = Assert.Single(outFrames);
        Assert.Equal(BridgeBleProtocol.ChanSec2Cmd, single.Channel);
        Assert.Equal(payload, single.Payload);
        Assert.True(reassembler.IsEmpty);

        Assert.Throws<BridgeBleException>(() => reassembler.Push([0x99, 0x00, 0x01, 0xAA]));
    }

    [Fact]
    public async Task EncryptedBleExchange_CancellationAfterSendRequiresAnotherSignIn()
    {
        using var channel = new BridgeBleSec2Channel();
        using var cancellation = new CancellationTokenSource();
        channel.SetCipher(new Sec2Cipher(new byte[32], [.. new byte[11], 1]));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => channel.ExchangeAsync([1], (_, ct) =>
        {
            cancellation.Cancel();
            return Task.FromCanceled<byte[]>(ct);
        }, cancellation.Token));
        var error = await Assert.ThrowsAsync<BridgeBleException>(() =>
            channel.ExchangeAsync([2], (_, _) => throw new InvalidOperationException("Must not send with a stale cipher."), default));
        Assert.Equal("auth_required", error.Code);
    }

    [Fact]
    public void EncodeBleOtaPacketAndWindowTracker_Match16KiBProtocol()
    {
        byte[] chunk = [0xAA, 0xBB, 0xCC, 0xDD];
        var packet = BridgeBleProtocol.EncodeBleOtaPacket(0x12345678u, chunk);
        Assert.Equal([0x78, 0x56, 0x34, 0x12, 0xAA, 0xBB, 0xCC, 0xDD], packet);

        var ack = BridgeBleProtocol.ParseBleOtaAck("""{"ok":true,"offset":16384}""");
        Assert.True(ack.Ok);
        Assert.Equal(16384L, ack.Offset);

        var tracker = new BleOtaWindowTracker(totalBytes: 35_000);
        Assert.False(tracker.ShouldAwaitAck(496));
        Assert.False(tracker.ShouldAwaitAck(16_383));
        Assert.True(tracker.ShouldAwaitAck(16_384));
        tracker.OnAckReceived(16_384);
        Assert.False(tracker.ShouldAwaitAck(16_880));
        Assert.True(tracker.ShouldAwaitAck(32_768));
        tracker.OnAckReceived(32_768);
        Assert.False(tracker.ShouldAwaitAck(34_999));
        Assert.True(tracker.ShouldAwaitAck(35_000));
    }
}
