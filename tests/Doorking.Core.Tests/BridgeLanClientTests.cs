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
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.local", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.local")]
    public void ValidateLanTarget_AcceptsPrivateTargets(string input, string expected) =>
        Assert.Equal(expected, BridgeLanClient.ValidateLanTarget(input));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("169.254.169.254")]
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
            client.SendCommandAsync("192.168.1.20", new BridgeConfigureRequest { ServerHost = "bridge.example.test" }, info));
        Assert.Equal("auth_required", ex.Code);
        Assert.Contains("linked to a server", ex.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SendCommandAsync_PostsOnlyTheHostFieldAdvertisedByFirmware(bool hasServerHost)
    {
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse(
            """{"ok":true,"op":"configure","configured":true,"restart":true}"""));
        using var client = new BridgeLanClient(stub);
        var info = new BridgeProvisionInfo { BoardVariant = "p4-eth", Features = hasServerHost ? ["serverHost"] : [] };

        var reply = await client.SendCommandAsync(
            "dks-bridge.local",
            new BridgeConfigureRequest { ServerHost = "bridge.example.test", EthUseStatic = false },
            info);

        Assert.True(reply.Restart);
        var sent = Assert.Single(stub.Requests);
        Assert.Equal("/api/prov/cmd", sent.RequestUri!.AbsolutePath);
        using var body = System.Text.Json.JsonDocument.Parse(sent.Body!);
        var payload = body.RootElement;
        Assert.False(payload.GetProperty("ethUseStatic").GetBoolean());
        Assert.False(payload.TryGetProperty(hasServerHost ? "serverUrl" : "serverHost", out _));
        Assert.Equal(hasServerHost ? "bridge.example.test" : "wss://bridge.example.test/api/bridge/v1",
            payload.GetProperty(hasServerHost ? "serverHost" : "serverUrl").GetString());
        Assert.Equal("1", sent.Headers["X-DKS-Bridge"]);
    }

    [Theory]
    [InlineData("p4-eth", true, true, false)]
    [InlineData("p4-wifi6", false, true, true)]
    [InlineData("p4-wifi6", true, false, true)]
    public void EnsureConfigureAllowed_GuardsWifiByFeatureAndSecurity(string board, bool hasWifi, bool sec2, bool refused)
    {
        var info = new BridgeProvisionInfo { BoardVariant = board, Features = hasWifi ? ["wifi"] : [] };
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
    public async Task Sec2Session_RunsHandshakeThenEncryptedCommandWithSessionCookie()
    {
        var device = new FakeSec2Device("dks-local", "grant-pass");
        var stub = new StubHttpMessageHandler(device.Handle);
        using var client = new BridgeLanClient(stub);
        var info = new BridgeProvisionInfo { BoardVariant = "p4-wifi6", Features = ["wifi"], Linked = true };

        using var session = await client.OpenSec2SessionAsync("192.168.1.20", "dks-local", "grant-pass");
        var reply = await session.ConfigureAsync(
            new BridgeConfigureRequest { WifiSsid = "Office", WifiPass = "password123" },
            info);
        await session.LogoutAsync();

        Assert.True(reply.Ok);
        Assert.True(reply.Restart);
        Assert.False(session.IsOpen);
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
    public async Task Sec2Session_RestartReply_ClosesSessionAndSkipsLogout()
    {
        var device = new FakeSec2Device("dks-local", "grant-pass");
        using var client = new BridgeLanClient(new StubHttpMessageHandler(device.Handle));
        var info = new BridgeProvisionInfo { BoardVariant = "p4-eth", Linked = true };

        using var session = await client.OpenSec2SessionAsync("192.168.1.20", "dks-local", "grant-pass");
        await session.ConfigureAsync(new BridgeConfigureRequest { Hostname = "gate-1" }, info);
        await session.LogoutAsync();

        Assert.False(session.IsOpen);
        Assert.Single(device.Commands);
    }

    [Fact]
    public async Task Sec2Session_NonRestartReply_SendsEncryptedLogoutWithSessionCookie()
    {
        var device = new FakeSec2Device("dks-local", "grant-pass")
        {
            ConfigureReplyJson = """{"ok":true,"op":"configure","configured":true,"restart":false}""",
        };
        var stub = new StubHttpMessageHandler(device.Handle);
        using var client = new BridgeLanClient(stub);
        var info = new BridgeProvisionInfo { BoardVariant = "p4-eth", Linked = true };

        using var session = await client.OpenSec2SessionAsync("192.168.1.20", "dks-local", "grant-pass");
        var reply = await session.ConfigureAsync(new BridgeConfigureRequest { Hostname = "gate-1" }, info);
        await session.LogoutAsync();

        Assert.False(reply.Restart);
        Assert.Equal(2, device.Commands.Count);
        Assert.Equal("""{"op":"logout"}""", device.Commands[1]);
        Assert.Equal("/api/prov/sec2/cmd", stub.Requests[^1].RequestUri!.AbsolutePath);
        Assert.Equal("session=424242", stub.Requests[^1].Headers["Cookie"]);
    }

    [Fact]
    public async Task Sec2Session_ConfigureRefused_StillSendsLogoutAndThrows()
    {
        var device = new FakeSec2Device("dks-local", "grant-pass")
        {
            ConfigureReplyJson = """{"ok":false,"error":"save_failed"}""",
        };
        using var client = new BridgeLanClient(new StubHttpMessageHandler(device.Handle));
        var info = new BridgeProvisionInfo { BoardVariant = "p4-eth", Linked = true };

        using var session = await client.OpenSec2SessionAsync("192.168.1.20", "dks-local", "grant-pass");
        var ex = await Assert.ThrowsAsync<BridgeLanException>(() =>
            session.ConfigureAsync(new BridgeConfigureRequest { Hostname = "gate-1" }, info));
        await session.LogoutAsync();

        Assert.Equal("save_failed", ex.Code);
        Assert.Equal("""{"op":"logout"}""", device.Commands[^1]);
    }

    [Fact]
    public async Task OpenSec2SessionAsync_CancelledDuringCmd1_LogsOutAndFreesSlot()
    {
        var device = new FakeSec2Device("dks-local", "grant-pass");
        var sessionCalls = 0;
        using var cts = new CancellationTokenSource();
        using var client = new BridgeLanClient(new StubHttpMessageHandler((req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/prov/sec2/session" && ++sessionCalls == 2)
            {
                cts.Cancel();
            }

            return device.Handle(req, ct);
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.OpenSec2SessionAsync("192.168.1.20", "dks-local", "grant-pass", cts.Token));
        Assert.Equal(["""{"op":"logout"}"""], device.Commands);

        using var next = await client.OpenSec2SessionAsync("192.168.1.20", "dks-local", "grant-pass");
        Assert.True(next.IsOpen);
    }

    [Fact]
    public async Task Sec2Session_SerializesExchangeWithLogout()
    {
        var device = new FakeSec2Device("dks-local", "grant-pass");
        var cmdEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCmd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCmd = true;
        using var client = new BridgeLanClient(new StubHttpMessageHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/prov/sec2/cmd" && firstCmd)
            {
                firstCmd = false;
                cmdEntered.TrySetResult();
                await releaseCmd.Task.WaitAsync(ct);
            }

            return await device.Handle(req, ct);
        }));

        using var session = await client.OpenSec2SessionAsync("192.168.1.20", "dks-local", "grant-pass");
        var cmdTask = session.CommandAsync("""{"op":"identify"}"""u8.ToArray());
        await cmdEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var logoutTask = session.LogoutAsync();
        await Task.Yield();
        Assert.False(logoutTask.IsCompleted);

        releaseCmd.TrySetResult();
        await cmdTask;
        await logoutTask;
        Assert.Equal(["""{"op":"identify"}""", """{"op":"logout"}"""], device.Commands);
    }

    [Fact]
    public async Task OpenSec2SessionAsync_ReusesGrantAndRefusesSecondHandshakeWhileBusy()
    {
        var device = new FakeSec2Device("dks-local", "grant-pass")
        {
            ConfigureReplyJson = """{"ok":true,"restart":false}""",
        };
        using var client = new BridgeLanClient(new StubHttpMessageHandler(device.Handle));
        using var session = await client.OpenSec2SessionAsync("bridge.local", "dks-local", "grant-pass");
        var busy = await Assert.ThrowsAsync<BridgeLanException>(() =>
            client.OpenSec2SessionAsync("bridge.local", "dks-local", "grant-pass"));
        Assert.Equal("busy", busy.Code);

        await session.CommandAsync("""{"op":"info"}"""u8.ToArray());
        await session.CommandAsync("""{"op":"identify"}"""u8.ToArray());
        await session.ConfigureAsync(new BridgeConfigureRequest { Hostname = "bridge-2" }, new BridgeProvisionInfo { Linked = true });
        Assert.True(session.IsOpen);
        await session.LogoutAsync();
        await session.LogoutAsync();
        Assert.False(session.IsOpen);
        Assert.Equal(1, device.HandshakeCount);
        Assert.Equal(
            ["""{"op":"info"}""", """{"op":"identify"}""", """{"op":"configure","hostname":"bridge-2"}""", """{"op":"logout"}"""],
            device.Commands);
    }

    [Fact]
    public async Task FirmwarePicker_RejectsOversizeFileAndAcceptsExactPartitionSize()
    {
        var path = Path.GetTempFileName();
        try
        {
            using (var stream = File.OpenWrite(path))
            {
                stream.SetLength(0x400001);
            }

            var error = await Assert.ThrowsAsync<BridgeLanException>(() => BridgeFirmwareImage.ReadFileAsync(path));
            Assert.Equal("invalid_size", error.Code);
            using (var stream = File.OpenWrite(path))
            {
                stream.SetLength(0x400000);
                stream.Position = stream.Length - 1;
                stream.WriteByte(0xA5);
            }

            Assert.Equal(0xA5, (await BridgeFirmwareImage.ReadFileAsync(path))[^1]);
        }
        finally
        {
            File.Delete(path);
        }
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
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.local")]
    [InlineData("this-name-is-far-too-long-for-a-bridge.local")]
    public void ValidateLanTarget_RejectsMultiLabelAndLongLocalNames(string host) =>
        Assert.Throws<BridgeLanException>(() => BridgeLanClient.ValidateLanTarget(host));

    [Fact]
    public async Task OpenSec2SessionAsync_WrongPassword_FailsAuthentication()
    {
        var device = new FakeSec2Device("dks-local", "grant-pass");
        using var client = new BridgeLanClient(new StubHttpMessageHandler(device.Handle));

        var ex = await Assert.ThrowsAsync<BridgeLanException>(() => client.OpenSec2SessionAsync(
            "192.168.1.20", "dks-local", "wrong"));
        Assert.Equal("sec2_auth_failed", ex.Code);
        Assert.Null(device.LastCommandJson);
    }

    [Fact]
    public async Task FlashLanOtaAsync_UnlinkedAndLinkedSingleSessionSuccessAndAbortOnFailure()
    {
        Assert.True(BridgeLanClient.OtaBeginTimeout >= TimeSpan.FromSeconds(20));
        Assert.Equal(TimeSpan.FromSeconds(120), BridgeLanClient.OtaTransferTimeout);

        var fwBytes = Enumerable.Range(0, 12_000).Select(i => (byte)(i & 0xFF)).ToArray();
        var expectedSha = Convert.ToHexString(SHA256.HashData(fwBytes)).ToLowerInvariant();

        // 1. Linked Sec2 OTA success: single handshake, ota_begin -> POST /api/ota (X-DKS-OTA-Token, no Origin, no Cookie), no logout after restart.
        var device = new FakeSec2Device("dks-local", "grant-pass")
        {
            OtaBeginReplyJson = """{"ok":true,"uploadToken":"tok-abc-123","maxChunk":4096}""",
            OtaPostReplyJson = """{"ok":true,"restarting":true}""",
        };
        var stub = new StubHttpMessageHandler(device.Handle);
        using var client = new BridgeLanClient(stub);
        var linkedInfo = new BridgeProvisionInfo { BoardVariant = "p4-eth", Linked = true };
        var progressUpdates = new List<BridgeLanOtaProgress>();
        var progress = new SyncProgress<BridgeLanOtaProgress>(p => progressUpdates.Add(p));

        await client.FlashLanOtaAsync("192.168.1.20", fwBytes, "p4-eth", linkedInfo, "dks-local", "grant-pass", progress);

        Assert.Equal(
            ["/api/prov/sec2/session", "/api/prov/sec2/session", "/api/prov/sec2/cmd", "/api/ota"],
            stub.Requests.Select(r => r.RequestUri!.AbsolutePath));
        Assert.Single(device.Commands);
        Assert.Contains("\"op\":\"ota_begin\"", device.Commands[0]);
        Assert.Contains($"\"sha256\":\"{expectedSha}\"", device.Commands[0]);

        var otaReq = stub.Requests[^1];
        var tokenHeader = Assert.Single(otaReq.Headers, h => h.Key.Equals("X-DKS-OTA-Token", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("tok-abc-123", tokenHeader.Value);
        Assert.False(otaReq.Headers.ContainsKey("Origin"));
        Assert.False(otaReq.Headers.ContainsKey("Cookie"));
        Assert.NotEmpty(progressUpdates);
        Assert.Equal(100.0, progressUpdates[^1].Percent, precision: 2);

        // 2. Linked Sec2 OTA failure AFTER ota_begin: sends ota_abort on SAME session (no intermediate logout, no 2nd handshake), then logout in finally.
        var failDevice = new FakeSec2Device("dks-local", "grant-pass")
        {
            OtaBeginReplyJson = """{"ok":true,"uploadToken":"tok-fail","maxChunk":4096}""",
            FailOtaUpload = true,
        };
        var failStub = new StubHttpMessageHandler(failDevice.Handle);
        using var failClient = new BridgeLanClient(failStub);

        var ex = await Assert.ThrowsAsync<BridgeLanException>(() =>
            failClient.FlashLanOtaAsync("192.168.1.20", fwBytes, "p4-eth", linkedInfo, "dks-local", "grant-pass"));
        Assert.Equal("ota_hash_mismatch", ex.Code);
        Assert.Equal(1, failDevice.HandshakeCount);
        Assert.Equal(3, failDevice.Commands.Count);
        Assert.Contains("\"op\":\"ota_begin\"", failDevice.Commands[0]);
        Assert.Contains("\"op\":\"ota_abort\"", failDevice.Commands[1]);
        Assert.Contains("\"op\":\"logout\"", failDevice.Commands[2]);

        // 3. Cancellation after ota_begin still sends ota_abort + logout on same session.
        using var cts = new CancellationTokenSource();
        var cancelDevice = new FakeSec2Device("dks-local", "grant-pass")
        {
            OtaBeginReplyJson = """{"ok":true,"uploadToken":"tok-cancel","maxChunk":4096}""",
            OnOtaPost = () => cts.Cancel(),
        };
        using var cancelClient = new BridgeLanClient(new StubHttpMessageHandler(cancelDevice.Handle));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cancelClient.FlashLanOtaAsync("192.168.1.20", fwBytes, "p4-eth", linkedInfo, "dks-local", "grant-pass", ct: cts.Token));
        Assert.Equal(1, cancelDevice.HandshakeCount);
        Assert.Equal(3, cancelDevice.Commands.Count);
        Assert.Contains("\"op\":\"ota_abort\"", cancelDevice.Commands[1]);
        Assert.Contains("\"op\":\"logout\"", cancelDevice.Commands[2]);

        // 4. Failure BEFORE ota_begin succeeds does NOT send ota_abort, only logout.
        var preFailDevice = new FakeSec2Device("dks-local", "grant-pass")
        {
            OtaBeginReplyJson = """{"ok":false,"error":"ota_in_progress"}""",
        };
        using var preFailClient = new BridgeLanClient(new StubHttpMessageHandler(preFailDevice.Handle));
        var preEx = await Assert.ThrowsAsync<BridgeLanException>(() =>
            preFailClient.FlashLanOtaAsync("192.168.1.20", fwBytes, "p4-eth", linkedInfo, "dks-local", "grant-pass"));
        Assert.Equal("ota_in_progress", preEx.Code);
        Assert.Equal(2, preFailDevice.Commands.Count);
        Assert.Contains("\"op\":\"ota_begin\"", preFailDevice.Commands[0]);
        Assert.Contains("\"op\":\"logout\"", preFailDevice.Commands[1]);
    }

    [Fact]
    public async Task FlashLanOtaAsync_UnlinkedAndValidationGuards()
    {
        var fwBytes = new byte[128];
        var unlinkedInfo = new BridgeProvisionInfo { BoardVariant = "p4-eth", Linked = false };

        var stub = new StubHttpMessageHandler(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/prov/cmd" => StubHttpMessageHandler.JsonResponse("""{"ok":true,"uploadToken":"unlinked-tok"}"""),
            "/api/ota" => StubHttpMessageHandler.JsonResponse("""{"ok":true,"restarting":true}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":false}""", HttpStatusCode.NotFound),
        });
        using var client = new BridgeLanClient(stub);

        await client.FlashLanOtaAsync("192.168.1.20", fwBytes, "p4-eth", unlinkedInfo);
        Assert.Equal(["/api/prov/cmd", "/api/ota"], stub.Requests.Select(r => r.RequestUri!.AbsolutePath));

        var emptyEx = await Assert.ThrowsAsync<BridgeLanException>(() =>
            client.FlashLanOtaAsync("192.168.1.20", [], "p4-eth", unlinkedInfo));
        Assert.Equal("invalid_size", emptyEx.Code);

        var authEx = await Assert.ThrowsAsync<BridgeLanException>(() =>
            client.FlashLanOtaAsync("192.168.1.20", fwBytes, "p4-eth", new BridgeProvisionInfo { BoardVariant = "p4-eth", Linked = true }));
        Assert.Equal("auth_required", authEx.Code);
    }

    [Fact]
    public async Task BridgeLanSec2Session_DisposeDuringInFlightCommand_ReturnsImmediatelyInvalidatesOnCompletionAndRejectsQueuedExchange()
    {
        var device = new FakeSec2Device("dks-local", "grant-pass");
        var cmdStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowCmdFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new BridgeLanClient(new StubHttpMessageHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/prov/sec2/cmd")
            {
                cmdStarted.TrySetResult();
                await allowCmdFinish.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            return await device.Handle(req, ct).ConfigureAwait(false);
        }));

        var session = await client.OpenSec2SessionAsync("192.168.1.20", "dks-local", "grant-pass");
        try
        {
            var inFlight = session.CommandAsync("""{"op":"identify"}"""u8.ToArray());
            await cmdStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Queue a second exchange on _gate while the first is in flight.
            var queued = session.CommandAsync("""{"op":"info"}"""u8.ToArray());

            session.Dispose();
            Assert.False(session.IsOpen);
            Assert.False(inFlight.IsCompleted);

            allowCmdFinish.TrySetResult();
            await inFlight.WaitAsync(TimeSpan.FromSeconds(5));

            var queuedEx = await Assert.ThrowsAsync<BridgeLanException>(() => queued.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal("sec2_session_expired", queuedEx.Code);

            var postEx = await Assert.ThrowsAsync<BridgeLanException>(() =>
                session.CommandAsync("""{"op":"info"}"""u8.ToArray()).WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal("sec2_session_expired", postEx.Code);

            Assert.Single(device.Commands);
            Assert.Equal("""{"op":"identify"}""", device.Commands[0]);
        }
        finally
        {
            allowCmdFinish.TrySetResult();
            session.Dispose();
        }
    }

    [Fact]
    public async Task BridgeLanSec2Session_DisposeAsync_AwaitsInFlightCommandEvenAfterDisposeAndInvalidates()
    {
        var device = new FakeSec2Device("dks-local", "grant-pass");
        var cmdStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowCmdFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new BridgeLanClient(new StubHttpMessageHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/prov/sec2/cmd")
            {
                cmdStarted.TrySetResult();
                await allowCmdFinish.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            return await device.Handle(req, ct).ConfigureAwait(false);
        }));

        var session = await client.OpenSec2SessionAsync("192.168.1.20", "dks-local", "grant-pass");
        try
        {
            var inFlight = session.CommandAsync("""{"op":"identify"}"""u8.ToArray());
            await cmdStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            session.Dispose();
            var disposeAsyncTask = session.DisposeAsync().AsTask();
            Assert.False(disposeAsyncTask.IsCompleted);

            allowCmdFinish.TrySetResult();
            await inFlight.WaitAsync(TimeSpan.FromSeconds(5));
            await disposeAsyncTask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.False(session.IsOpen);
            var postEx = await Assert.ThrowsAsync<BridgeLanException>(() =>
                session.CommandAsync("""{"op":"info"}"""u8.ToArray()).WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal("sec2_session_expired", postEx.Code);
        }
        finally
        {
            allowCmdFinish.TrySetResult();
            await session.DisposeAsync();
        }

        // Idle DisposeAsync also closes the session.
        var idleDevice = new FakeSec2Device("dks-local", "grant-pass");
        using var idleClient = new BridgeLanClient(new StubHttpMessageHandler(idleDevice.Handle));
        var idleSession = await idleClient.OpenSec2SessionAsync("192.168.1.20", "dks-local", "grant-pass");
        Assert.True(idleSession.IsOpen);
        await idleSession.DisposeAsync();
        Assert.False(idleSession.IsOpen);
        var idleEx = await Assert.ThrowsAsync<BridgeLanException>(() =>
            idleSession.CommandAsync("""{"op":"info"}"""u8.ToArray()).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("sec2_session_expired", idleEx.Code);
    }

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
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

        public int HandshakeCount { get; private set; }

        /// <summary>Every decrypted command the device received, in order.</summary>
        public List<string> Commands { get; } = [];

        /// <summary>Plain JSON the device answers a <c>configure</c> with.</summary>
        public string ConfigureReplyJson { get; init; } = """{"ok":true,"op":"configure","configured":true,"restart":true}""";

        public string OtaBeginReplyJson { get; init; } = """{"ok":true,"uploadToken":"tok"}""";

        public string OtaPostReplyJson { get; init; } = """{"ok":true,"restarting":true}""";

        public bool FailOtaUpload { get; init; }

        public Action? OnOtaPost { get; init; }

        public async Task<HttpResponseMessage> Handle(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/session", StringComparison.Ordinal))
            {
                if (_cipher is not null && !request.Headers.Contains("Cookie"))
                {
                    return new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new StringContent("busy") };
                }

                return body.Length > 200 ? Cmd0(body) : Cmd1(body);
            }

            if (path == "/api/ota")
            {
                OnOtaPost?.Invoke();
                // Like a real transport: a cancel during the in-flight upload aborts the request.
                ct.ThrowIfCancellationRequested();
                if (FailOtaUpload)
                {
                    return StubHttpMessageHandler.JsonResponse("""{"ok":false,"error":"ota_hash_mismatch"}""", HttpStatusCode.BadRequest);
                }

                return StubHttpMessageHandler.JsonResponse(OtaPostReplyJson);
            }

            var plain = _cipher!.Decrypt(body);
            var json = Encoding.UTF8.GetString(plain);
            Commands.Add(json);
            if (json.Contains("\"op\":\"logout\"", StringComparison.Ordinal))
            {
                using var cipher = _cipher;
                _cipher = null;
                return Octets(cipher.Encrypt("""{"ok":true,"op":"logout"}"""u8));
            }

            if (json is """{"op":"info"}""" or """{"op":"identify"}""")
            {
                return Octets(_cipher.Encrypt("""{"ok":true}"""u8));
            }

            if (json.Contains("\"op\":\"ota_begin\"", StringComparison.Ordinal))
            {
                return Octets(_cipher.Encrypt(Encoding.UTF8.GetBytes(OtaBeginReplyJson)));
            }

            if (json.Contains("\"op\":\"ota_abort\"", StringComparison.Ordinal))
            {
                return Octets(_cipher.Encrypt("""{"ok":true,"op":"ota_abort"}"""u8));
            }

            LastCommandJson = json;
            return Octets(_cipher.Encrypt(Encoding.UTF8.GetBytes(ConfigureReplyJson)));
        }

        private HttpResponseMessage Cmd0(byte[] body)
        {
            HandshakeCount++;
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
