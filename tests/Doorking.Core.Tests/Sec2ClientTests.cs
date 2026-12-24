using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Doorking.Core.Bridge;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class Sec2ClientTests
{
    // Vector produced by web-ui/src/bridge/sec2.ts (createSec2ClientHandshake with a fixed private value) against a
    // fixed SRP server (salt 01..10, private b). The C# client must match it byte for byte.
    private const string User = "dks-local";
    private const string Password = "correct horse";
    private const string A = "1234567890abcdef1234567890abcdef1234567890abcdef1234567890abcdef";
    private const string Cmd0 = "1002629203a2018e030a09646b732d6c6f63616c128003826b7d5ce7021b301110874aaa9a941d44521dc1ee945e5e6c41769ea195cbfa9f7b9549dd00238ae36500391f763b4988022e015485168a2224d26630220a255d9c57494a478f828005293a18dd6ad3adc2f975b93c9081298700fe3d79cd16d9bbd75f472788650882e0ff6f655f7931965368c08729b84500a4e1e01298658bfb8d384873b4d20765b5d5152b42d85f595cc5c8ab37d0d740e91ce77ab2b10991e0a78daa31b7919f1a3c7c2c0a382e1e07abca006e68f7486dfa04d07ba804564f57773596db8d00889c9c286cb1105b8551be8b3b2d62c7b44f8b0d58572ffbcc0e9988ef611fbb4dabb15837f71384f093aece4250e974749e912b13ec6b506e8feaa00c434009dd2a05fd9d0c1e4eae0f5655df44c9bbd82391b7309db85a95ea454ad32ab2e019093ab5f0ad34b59679a2b9b4a3a113388b6699ec326d508b9edd950f3a9476c4de43106b4138824944f815aae1a358db2c6f51080aa5b9ef17f9c544a2ee2002625af6e02eed456151b40a6309f3da8c3bee03d7fa";
    private const string Resp0 = "1002629b030801aa019503128003937610a987cb385e380df0021eb1144958b8de937a073dfa1ac3ec9a33738f22356681b144a8314cf0f92aef719824ef0b5bb51965e8da020b16bfa3e09dbaab256fd2d43f4e0632deda7ec2ac3fc8c54aa9bea980bdcf43614d3f73d7a728b0c7447813f7f36269b1374643f84c43bf86f509642ddfa418fb236d616f99f5132ac8306c6c53dfdfb92ef97a09e7a490a290979b19b7990c3933c072c0fd1f680de7a4e2edf43f6184a8a5b28a409e1c1fb7e249ac517f4ae0a3a30af403e6a289879c7802e37b20033cd856463418071bc6bd2af160060c5fb5b6c3f89ad285b1ff397d4ba98284273712e5913181e3c98ee2a6cdf833e4445a59870b36df6a3ad46c1ba8c401532347198589d9f22588ed10821c5ce4d0c74874a30d1a96d811618414ab451594c6ac430e047421f69af5225b8ead8a3c171b6b4587ea907ef349751e500d378f89e15af0617c0553d72baaaf8a02f483a3ad75c73257f4c544b977ec5b6a7ea8f9ab4eb0346e80cdc05f7ecfe7c53e7b54819aa805fe21851a100102030405060708090a0b0c0d0e0f10";
    private const string Cmd1 = "100262470802b201420a4023668cd3b0e85f457e0cec77f988dc33cc35c7b2fb0ecc5dde4aa2674794771118eb900d7e735ad7488c0105d2c90b5bc654183acc1a16fc30b765c757da7eea";
    private const string Resp1 = "100262550803ba01501240db841d3750aea9fde764e6dc2256bb29c37ed9be1a7de445fcf287f65dd75179c281182b1e60aff436bd3b346b8919124d5d62398bd3c85311f891f6a3265d9c1a0c090807060504030200000001";
    private const string CiphertextOfInfo = "f877a44cd03c5e78232318eed20a28b80ef521e2ddfc2366ede7d0b121";

    private static byte[] Bytes(string hex) => Convert.FromHexString(hex);

    private static Sec2Client NewClient() =>
        new(User, Password, BigInteger.Parse("0" + A, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void Handshake_MatchesTypeScriptClientByteForByte()
    {
        var client = NewClient();
        Assert.Equal(Cmd0, Convert.ToHexStringLower(client.BuildCmd0()));
        Assert.Equal(Cmd1, Convert.ToHexStringLower(client.ProcessResp0(Bytes(Resp0))));

        using var cipher = client.ProcessResp1(Bytes(Resp1));
        var encrypted = cipher.Encrypt(Encoding.UTF8.GetBytes("{\"op\":\"info\"}"));
        Assert.Equal(CiphertextOfInfo, Convert.ToHexStringLower(encrypted));
    }

    [Fact]
    public void ProcessResp1_RejectsWrongDeviceProof()
    {
        var client = NewClient();
        client.ProcessResp0(Bytes(Resp0));
        var tampered = Bytes(Resp1);
        // The device proof is the first 64-byte field; flip a byte inside it.
        tampered[Array.IndexOf(tampered, (byte)0x12) + 3] ^= 0x01;
        var ex = Assert.Throws<Sec2Exception>(() => client.ProcessResp1(tampered));
        Assert.Equal("sec2_auth_failed", ex.Code);
    }

    [Fact]
    public void ProcessResp1_SecondCall_IsRejected()
    {
        var client = NewClient();
        client.ProcessResp0(Bytes(Resp0));
        client.ProcessResp1(Bytes(Resp1)).Dispose();
        var ex = Assert.Throws<Sec2Exception>(() => client.ProcessResp1(Bytes(Resp1)));
        Assert.Equal("sec2_handshake_out_of_order", ex.Code);
    }

    [Fact]
    public void ProcessResp1_BeforeResp0_IsOutOfOrder()
    {
        var ex = Assert.Throws<Sec2Exception>(() => NewClient().ProcessResp1(Bytes(Resp1)));
        Assert.Equal("sec2_handshake_out_of_order", ex.Code);
    }

    [Fact]
    public void ProcessResp0_RejectsMalformedMessages()
    {
        Assert.Throws<Sec2Exception>(() => NewClient().ProcessResp0([0x10, 0x01]));
        Assert.Throws<Sec2Exception>(() => NewClient().ProcessResp0([0x10, 0x02]));
        // A Cmd1 message where Resp0 is expected.
        Assert.Throws<Sec2Exception>(() => NewClient().ProcessResp0(Bytes(Cmd1)));
    }

    [Fact]
    public void Nonce_IncrementsBigEndianCounterAndRefusesZero()
    {
        var iv = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 0, 0, 0xFF, 0xFF };
        var first = Sec2Cipher.TakeAndIncrementNonce(iv);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 0, 0, 0xFF, 0xFF }, first);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 0, 1, 0, 0 }, iv);

        var wrapped = new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF };
        Sec2Cipher.TakeAndIncrementNonce(wrapped);
        Assert.Throws<Sec2Exception>(() => Sec2Cipher.TakeAndIncrementNonce(wrapped));
        Assert.Throws<ArgumentException>(() => new Sec2Cipher(new byte[32], new byte[12]));
        Assert.Throws<ArgumentException>(() => new Sec2Cipher(new byte[31], [.. new byte[11], 1]));
    }

    [Fact]
    public void Cipher_RoundTripsInLockstepAndRejectsTampering()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var nonce = new byte[12];
        nonce[11] = 1;
        using var sender = new Sec2Cipher(key, nonce);
        using var receiver = new Sec2Cipher(key, nonce);

        var message = Encoding.UTF8.GetBytes("{\"op\":\"identify\"}");
        Assert.Equal(message, receiver.Decrypt(sender.Encrypt(message)));
        Assert.Equal(message, receiver.Decrypt(sender.Encrypt(message)));

        var bad = sender.Encrypt(message);
        bad[0] ^= 1;
        Assert.Equal("sec2_invalid_payload", Assert.Throws<Sec2Exception>(() => receiver.Decrypt(bad)).Code);
        Assert.Equal("sec2_invalid_payload", Assert.Throws<Sec2Exception>(() => receiver.Decrypt(new byte[16])).Code);
    }

    [Fact]
    public void ClosedCipher_Refuses()
    {
        var nonce = new byte[12];
        nonce[11] = 1;
        var cipher = new Sec2Cipher(new byte[32], nonce);
        cipher.Dispose();
        Assert.Equal("sec2_session_closed", Assert.Throws<Sec2Exception>(() => cipher.Encrypt([1])).Code);
    }
}
