using System.Net;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Doorking.Core.Bridge;
using Doorking.Core.Models;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class BridgeLanClientTests
{
    private const string InfoJson = """
        {"ok":true,"deviceId":"A1B2C3D4E5F6","firmware":"1.2.0","boardVariant":"p4-eth","chipRev":"v1.0",
         "keySource":"ecdsa_efuse","features":["identify_led"],"configured":false,"linked":false,
         "claimCode":"ABCD-EFGH","network":{"link":"ethernet","ipv4Mode":"dhcp","hostname":"dks-bridge"},
         "server":{"url":"","stage":"no_network","state":"pending"},"serialReady":true}
        """;

    [Theory]
    [InlineData("192.168.1.20", "192.168.1.20")]
    [InlineData("10.0.0.5", "10.0.0.5")]
    [InlineData("172.16.0.1", "172.16.0.1")]
    [InlineData("172.31.255.254", "172.31.255.254")]
    [InlineData("169.254.10.2", "169.254.10.2")]
    [InlineData(" DKS-Bridge.LOCAL ", "dks-bridge.local")]
    public void ValidateLanTarget_AcceptsPrivateTargets(string input, string expected) =>
        Assert.Equal(expected, BridgeLanClient.ValidateLanTarget(input));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("172.15.0.1")]
    [InlineData("127.0.0.1")]
    [InlineData("192.169.1.1")]
    [InlineData("192.168.1")]
    [InlineData("192.168.01.1")]
    [InlineData("192.168.1.256")]
    [InlineData("example.com")]
    [InlineData("bridge")]
    [InlineData("bridge.local.evil.com")]
    [InlineData("evil.com.local:80")]
    [InlineData("192.168.1.2/path")]
    [InlineData("user@192.168.1.2")]
    [InlineData("[::1]")]
    [InlineData("-bad.local")]
    [InlineData("")]
    [InlineData(null)]
    public void ValidateLanTarget_RejectsEverythingElse(string? input) =>
        Assert.Throws<BridgeLanException>(() => BridgeLanClient.ValidateLanTarget(input));

    [Fact]
    public async Task GetInfoAsync_SendsHardenedRequestAndParsesReply()
    {
        HttpRequestMessage? seen = null;
        var stub = new StubHttpMessageHandler(req =>
        {
            seen = req;
            return StubHttpMessageHandler.JsonResponse(InfoJson);
        });
        using var client = new BridgeLanClient(stub);

        var info = await client.GetInfoAsync("192.168.1.20");

        Assert.Equal("A1B2C3D4E5F6", info.DeviceId);
        Assert.Equal("p4-eth", info.BoardVariant);
        Assert.False(info.IsSec2Required);
        Assert.Equal("ABCD-EFGH", info.ClaimCode);
        Assert.Equal(HttpMethod.Get, seen!.Method);
        Assert.Equal("http://192.168.1.20/api/prov/info", seen.RequestUri!.ToString());
        Assert.Equal("1", Assert.Single(seen.Headers.GetValues("X-DKS-Bridge")));
        Assert.Equal("192.168.1.20", seen.Headers.Host);
        Assert.False(seen.Headers.Contains("Origin"));
        Assert.Equal(TimeSpan.FromSeconds(5), BridgeLanClient.RequestTimeout);
    }

    [Fact]
    public async Task GetInfoAsync_DoesNotContactPublicHosts()
    {
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse(InfoJson));
        using var client = new BridgeLanClient(stub);
        await Assert.ThrowsAsync<BridgeLanException>(() => client.GetInfoAsync("8.8.8.8"));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task Redirects_AreRefused()
    {
        var stub = new StubHttpMessageHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("http://evil.example/");
            return response;
        });
        using var client = new BridgeLanClient(stub);
        var ex = await Assert.ThrowsAsync<BridgeLanException>(() => client.GetInfoAsync("192.168.1.20"));
        Assert.Equal("redirect_refused", ex.Code);
    }

    [Fact]
    public async Task ErrorBody_BecomesBridgeLanException()
    {
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse(
            """{"ok":false,"error":"auth_required"}""", HttpStatusCode.Unauthorized));
        using var client = new BridgeLanClient(stub);
        var info = new BridgeProvisionInfo { BoardVariant = "p4-eth" };
        var ex = await Assert.ThrowsAsync<BridgeLanException>(() =>
            client.SendCommandAsync("192.168.1.20", new BridgeConfigureRequest { ServerUrl = "wss://bridge.example.test/api/bridge/v1" }, info));
        Assert.Equal("auth_required", ex.Code);
        Assert.Contains("linked to a server", ex.Message);
    }

    [Fact]
    public async Task SendCommandAsync_PostsJsonWithoutNulls()
    {
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse(
            """{"ok":true,"op":"configure","configured":true,"restart":true}"""));
        using var client = new BridgeLanClient(stub);
        var info = new BridgeProvisionInfo { BoardVariant = "p4-eth" };

        var reply = await client.SendCommandAsync(
            "dks-bridge.local",
            new BridgeConfigureRequest { ServerUrl = "wss://bridge.example.test/api/bridge/v1", EthUseStatic = false },
            info);

        Assert.True(reply.Restart);
        var sent = Assert.Single(stub.Requests);
        Assert.Equal("/api/prov/cmd", sent.RequestUri!.AbsolutePath);
        Assert.Equal("""{"op":"configure","serverUrl":"wss://bridge.example.test/api/bridge/v1","ethUseStatic":false}""", sent.Body);
        Assert.Equal("1", sent.Headers["X-DKS-Bridge"]);
    }

    [Theory]
    [InlineData("p4-wifi6", true, false)]
    [InlineData("p4-nano", true, false)]
    [InlineData("p4-eth", true, true)]
    [InlineData("p4-wifi6", false, true)]
    [InlineData("p4-nano", false, true)]
    [InlineData("p4-eth", false, true)]
    public void EnsureConfigureAllowed_GuardsWifiFields(string board, bool sec2, bool refused)
    {
        var info = new BridgeProvisionInfo { BoardVariant = board, Features = board != "p4-eth" ? ["wifi"] : [] };
        var request = new BridgeConfigureRequest { WifiSsid = "Office", WifiPass = "password123" };

        if (refused)
        {
            var ex = Assert.Throws<BridgeLanException>(() => BridgeLanClient.EnsureConfigureAllowed(request, info, sec2));
            Assert.Equal("field_not_allowed", ex.Code);
            Assert.Equal("wifiSsid", ex.Field);
        }
        else
        {
            BridgeLanClient.EnsureConfigureAllowed(request, info, sec2);
        }

        BridgeLanClient.EnsureConfigureAllowed(new BridgeConfigureRequest { Hostname = "gate-1" }, info, sec2);
    }

    [Fact]
    public async Task SendCommandAsync_RefusesWifiOnPlainLanWithoutSending()
    {
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""));
        using var client = new BridgeLanClient(stub);
        var info = new BridgeProvisionInfo { BoardVariant = "p4-wifi6", Features = ["wifi"] };
        await Assert.ThrowsAsync<BridgeLanException>(() =>
            client.SendCommandAsync("192.168.1.20", new BridgeConfigureRequest { WifiClear = true }, info));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task SendSec2CommandAsync_RunsHandshakeThenEncryptedCommandWithSessionCookie()
    {
        var device = new FakeSec2Device("dks-local", "grant-pass");
        var stub = new StubHttpMessageHandler(device.Handle);
        using var client = new BridgeLanClient(stub);
        var info = new BridgeProvisionInfo { BoardVariant = "p4-wifi6", Features = ["wifi"], Linked = true };

        var reply = await client.SendSec2CommandAsync(
            "192.168.1.20",
            "dks-local",
            "grant-pass",
            new BridgeConfigureRequest { WifiSsid = "Office", WifiPass = "password123" },
            info);

        Assert.True(reply.Ok);
        Assert.True(reply.Restart);
        Assert.Contains("\"wifiSsid\":\"Office\"", device.LastCommandJson);
        Assert.Equal(
            ["/api/prov/sec2/session", "/api/prov/sec2/session", "/api/prov/sec2/cmd"],
            stub.Requests.Select(r => r.RequestUri!.AbsolutePath));
        Assert.False(stub.Requests[0].Headers.ContainsKey("Cookie"));
        Assert.Equal("session=424242", stub.Requests[1].Headers["Cookie"]);
        Assert.Equal("session=424242", stub.Requests[2].Headers["Cookie"]);
        Assert.All(stub.Requests, r =>
        {
            Assert.Equal("1", r.Headers["X-DKS-Bridge"]);
            Assert.False(r.Headers.ContainsKey("Origin"));
        });
    }

    [Fact]
    public async Task SendSec2CommandAsync_RestartReply_DoesNotSendLogout()
    {
        var device = new FakeSec2Device("dks-local", "grant-pass");
        using var client = new BridgeLanClient(new StubHttpMessageHandler(device.Handle));
        var info = new BridgeProvisionInfo { BoardVariant = "p4-eth", Linked = true };

        await client.SendSec2CommandAsync("192.168.1.20", "dks-local", "grant-pass", new BridgeConfigureRequest { Hostname = "gate-1" }, info);

        Assert.Single(device.Commands);
    }

    [Fact]
    public async Task SendSec2CommandAsync_NonRestartReply_SendsEncryptedLogoutWithSessionCookie()
    {
        var device = new FakeSec2Device("dks-local", "grant-pass")
        {
            ConfigureReplyJson = """{"ok":true,"op":"configure","configured":true,"restart":false}""",
        };
        var stub = new StubHttpMessageHandler(device.Handle);
        using var client = new BridgeLanClient(stub);
        var info = new BridgeProvisionInfo { BoardVariant = "p4-eth", Linked = true };

        var reply = await client.SendSec2CommandAsync("192.168.1.20", "dks-local", "grant-pass", new BridgeConfigureRequest { Hostname = "gate-1" }, info);

        Assert.False(reply.Restart);
        Assert.Equal(2, device.Commands.Count);
        Assert.Equal("""{"op":"logout"}""", device.Commands[1]);
        Assert.Equal("/api/prov/sec2/cmd", stub.Requests[^1].RequestUri!.AbsolutePath);
        Assert.Equal("session=424242", stub.Requests[^1].Headers["Cookie"]);
    }

    [Fact]
    public async Task SendSec2CommandAsync_ConfigureRefused_StillSendsLogoutAndThrows()
    {
        var device = new FakeSec2Device("dks-local", "grant-pass")
        {
            ConfigureReplyJson = """{"ok":false,"error":"save_failed"}""",
        };
        using var client = new BridgeLanClient(new StubHttpMessageHandler(device.Handle));
        var info = new BridgeProvisionInfo { BoardVariant = "p4-eth", Linked = true };

        var ex = await Assert.ThrowsAsync<BridgeLanException>(() => client.SendSec2CommandAsync(
            "192.168.1.20", "dks-local", "grant-pass", new BridgeConfigureRequest { Hostname = "gate-1" }, info));

        Assert.Equal("save_failed", ex.Code);
        Assert.Equal("""{"op":"logout"}""", device.Commands[^1]);
    }

    [Theory]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("192.168.0.9", true)]
    [InlineData("169.254.10.2", true)]
    [InlineData("169.254.169.254", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("::1", false)]
    [InlineData("::ffff:192.168.1.1", false)]
    [InlineData("fe80::1", false)]
    public void IsPrivateLanAddress_AllowsOnlyPlainPrivateIpv4(string address, bool expected) =>
        Assert.Equal(expected, BridgeLanClient.IsPrivateLanAddress(IPAddress.Parse(address)));

    [Theory]
    [InlineData("a.b.local")]
    [InlineData("this-name-is-far-too-long-for-a-bridge.local")]
    public void ValidateLanTarget_RejectsMultiLabelAndLongLocalNames(string host) =>
        Assert.Throws<BridgeLanException>(() => BridgeLanClient.ValidateLanTarget(host));

    [Fact]
    public async Task SendSec2CommandAsync_WrongPassword_FailsAuthentication()
    {
        var device = new FakeSec2Device("dks-local", "grant-pass");
        using var client = new BridgeLanClient(new StubHttpMessageHandler(device.Handle));
        var info = new BridgeProvisionInfo { BoardVariant = "p4-eth", Linked = true };

        var ex = await Assert.ThrowsAsync<BridgeLanException>(() => client.SendSec2CommandAsync(
            "192.168.1.20", "dks-local", "wrong", new BridgeConfigureRequest { Hostname = "gate-1" }, info));
        Assert.Equal("sec2_auth_failed", ex.Code);
        Assert.Null(device.LastCommandJson);
    }

    /// <summary>A minimal in-process bridge: independent SRP6a server side, protobuf framing and AES-GCM session.</summary>
    private sealed class FakeSec2Device
    {
        private static readonly BigInteger N = Sec2Client.SrpN;
        private static readonly BigInteger G = Sec2Client.SrpG;
        private readonly string _user;
        private readonly string _password;
        private readonly byte[] _salt = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        private readonly BigInteger _b = BigInteger.Parse("0fedcba0987654321fedcba0987654321", System.Globalization.NumberStyles.HexNumber);
        private byte[]? _a;
        private byte[]? _bPub;
        private byte[]? _k;
        private Sec2Cipher? _cipher;

        public FakeSec2Device(string user, string password)
        {
            _user = user;
            _password = password;
        }

        public string? LastCommandJson { get; private set; }

        /// <summary>Every decrypted command the device received, in order.</summary>
        public List<string> Commands { get; } = [];

        /// <summary>Plain JSON the device answers a <c>configure</c> with.</summary>
        public string ConfigureReplyJson { get; init; } = """{"ok":true,"op":"configure","configured":true,"restart":true}""";

        public HttpResponseMessage Handle(HttpRequestMessage request)
        {
            var body = request.Content!.ReadAsByteArrayAsync().Result;
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/session", StringComparison.Ordinal))
            {
                return body.Length > 200 ? Cmd0(body) : Cmd1(body);
            }

            var plain = _cipher!.Decrypt(body);
            var json = Encoding.UTF8.GetString(plain);
            Commands.Add(json);
            if (json.Contains("\"op\":\"logout\"", StringComparison.Ordinal))
            {
                return Octets(_cipher.Encrypt("""{"ok":true,"op":"logout"}"""u8));
            }

            LastCommandJson = json;
            return Octets(_cipher.Encrypt(Encoding.UTF8.GetBytes(ConfigureReplyJson)));
        }

        private HttpResponseMessage Cmd0(byte[] body)
        {
            _a = body[^Sec2Client.SrpByteLength..];
            var x = Big(SHA512.HashData([.. _salt, .. SHA512.HashData(Encoding.UTF8.GetBytes($"{_user}:{_password}"))]));
            var v = BigInteger.ModPow(G, x, N);
            var k = Big(SHA512.HashData([.. Pad(N), .. Pad(G)]));
            _bPub = Pad((k * v + BigInteger.ModPow(G, _b, N)) % N);
            var u = Big(SHA512.HashData([.. _a, .. _bPub]));
            var s = BigInteger.ModPow(Big(_a) * BigInteger.ModPow(v, u, N) % N, _b, N);
            _k = SHA512.HashData(s.ToByteArray(isUnsigned: true, isBigEndian: true));

            var resp0 = Session(1, 21, [.. Field(2, 0, _bPub), .. Field(3, 0, _salt)]);
            var response = Octets(resp0);
            response.Headers.TryAddWithoutValidation("Set-Cookie", "session=424242; Path=/api/prov/sec2; HttpOnly; SameSite=Strict");
            return response;
        }

        private HttpResponseMessage Cmd1(byte[] body)
        {
            var m1 = body[^64..];
            var hn = SHA512.HashData(Pad(N));
            var hg = SHA512.HashData(Pad(G));
            var hng = hn.Zip(hg, (l, r) => (byte)(l ^ r)).ToArray();
            var expectedM1 = SHA512.HashData([.. hng, .. SHA512.HashData(Encoding.UTF8.GetBytes(_user)), .. _salt, .. _a!, .. _bPub!, .. _k!]);
            if (!CryptographicOperations.FixedTimeEquals(m1, expectedM1))
            {
                return StubHttpMessageHandler.JsonResponse("""{"ok":false,"error":"sec2_auth_failed"}""", HttpStatusCode.Unauthorized);
            }

            var m2 = SHA512.HashData([.. _a!, .. m1, .. _k!]);
            byte[] nonce = [9, 8, 7, 6, 5, 4, 3, 2, 0, 0, 0, 1];
            _cipher = new Sec2Cipher(_k![..32], nonce);
            return Octets(Session(3, 23, [.. Field(2, 0, m2), .. Field(3, 0, nonce)]));
        }

        private static HttpResponseMessage Octets(byte[] bytes)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            response.Content.Headers.ContentType = new("application/octet-stream");
            return response;
        }

        private static BigInteger Big(byte[] bytes) => new(bytes, isUnsigned: true, isBigEndian: true);

        private static byte[] Pad(BigInteger value)
        {
            var raw = value.ToByteArray(isUnsigned: true, isBigEndian: true);
            return [.. new byte[Sec2Client.SrpByteLength - raw.Length], .. raw];
        }

        private static byte[] Varint(int value)
        {
            var bytes = new List<byte>();
            while (value >= 0x80)
            {
                bytes.Add((byte)((value & 0x7f) | 0x80));
                value >>= 7;
            }

            bytes.Add((byte)value);
            return [.. bytes];
        }

        private static byte[] Field(int number, int unused, byte[] data) =>
            [.. Varint((number << 3) | 2), .. Varint(data.Length), .. data];

        // SessionData{ sec_ver = 2, sec2 = Sec2Payload{ msg = msgType, <respField> = inner } }.
        private static byte[] Session(int msgType, int respField, byte[] inner)
        {
            var sec2 = new List<byte>();
            if (msgType != 0)
            {
                sec2.AddRange([0x08, (byte)msgType]);
            }

            sec2.AddRange(Field(respField, 0, inner));
            return [0x10, 0x02, .. Field(12, 0, [.. sec2])];
        }
    }
}
