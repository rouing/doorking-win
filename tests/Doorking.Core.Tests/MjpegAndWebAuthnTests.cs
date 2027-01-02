using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Doorking.Core.Auth;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class MjpegAndWebAuthnTests
{
    private static byte[] MakeFakeJpeg(params byte[] payload)
    {
        var frame = new byte[payload.Length + 4];
        frame[0] = 0xFF;
        frame[1] = 0xD8;
        Buffer.BlockCopy(payload, 0, frame, 2, payload.Length);
        frame[^2] = 0xFF;
        frame[^1] = 0xD9;
        return frame;
    }

    private static byte[] BuildMultipartStream(string boundary, params byte[][] frames)
    {
        using var ms = new MemoryStream();
        foreach (var frame in frames)
        {
            var header = Encoding.ASCII.GetBytes(
                $"--{boundary}\r\nContent-Type: image/jpeg\r\nContent-Length: {frame.Length}\r\n\r\n");
            ms.Write(header);
            ms.Write(frame);
            ms.Write("\r\n"u8);
        }

        return ms.ToArray();
    }

    [Fact]
    public async Task MjpegStreamParser_ExtractsMultipartFrames()
    {
        var frame1 = MakeFakeJpeg(0x01, 0x02, 0x03, 0xFF, 0x00, 0x04);
        var frame2 = MakeFakeJpeg(0xAA, 0xBB, 0xCC);
        var payload = BuildMultipartStream("frame", frame1, frame2);

        await using var stream = new MemoryStream(payload);
        var extracted = new List<byte[]>();
        await foreach (var frame in MjpegStreamParser.ReadFramesAsync(stream, "multipart/x-mixed-replace; boundary=frame"))
        {
            extracted.Add(frame);
        }

        Assert.Equal(2, extracted.Count);
        Assert.Equal(frame1, extracted[0]);
        Assert.Equal(frame2, extracted[1]);
    }

    [Fact]
    public async Task MjpegStreamParser_HandlesSingleByteChunksAndMarkerSplits()
    {
        var frame1 = MakeFakeJpeg(0x10, 0xFF, 0x11, 0x22);
        var frame2 = MakeFakeJpeg(0x33, 0x44, 0x55, 0x66);

        // Prefix with garbage including stray 0xFF bytes, then split across 1-byte reads.
        using var combined = new MemoryStream();
        combined.Write([0x00, 0x12, 0xFF, 0xFF, 0x01, 0xFF]); // stray FFs, followed by FF D8 of frame1
        combined.Write(frame1);
        combined.Write([0xDE, 0xAD, 0xFF]); // trailing garbage + stray FF before frame2's FF D8
        combined.Write(frame2);

        await using var chunked = new ChunkedReadStream(combined.ToArray(), chunkSize: 1);
        var extracted = new List<byte[]>();
        await foreach (var frame in MjpegStreamParser.ReadFramesAsync(chunked))
        {
            extracted.Add(frame);
        }

        Assert.Equal(2, extracted.Count);
        Assert.Equal(frame1, extracted[0]);
        Assert.Equal(frame2, extracted[1]);
    }

    [Fact]
    public async Task MjpegStreamParser_DropsTruncatedFrameAtMultipartBoundaryAndRecovers()
    {
        var validFrame = MakeFakeJpeg(0x42, 0x43, 0x44);

        using var ms = new MemoryStream();
        ms.Write("--frame\r\nContent-Type: image/jpeg\r\n\r\n"u8);
        // Truncated frame: starts with SOI (FF D8) but has NO EOI (FF D9) before next boundary.
        ms.Write([0xFF, 0xD8, 0x11, 0x22, 0x33]);
        ms.Write("\r\n--frame\r\nContent-Type: image/jpeg\r\n\r\n"u8);
        ms.Write(validFrame);
        ms.Write("\r\n"u8);

        await using var stream = new MemoryStream(ms.ToArray());
        var extracted = new List<byte[]>();
        await foreach (var frame in MjpegStreamParser.ReadFramesAsync(stream, "multipart/x-mixed-replace; boundary=\"frame\""))
        {
            extracted.Add(frame);
        }

        var single = Assert.Single(extracted);
        Assert.Equal(validFrame, single);
    }

    [Fact]
    public async Task MjpegStreamParser_EnforcesDefaultFourMiBMaxFrameCapAndRecovers()
    {
        // Construct a malformed frame larger than 4 MiB without EOI, followed by a valid frame.
        var validFrame = MakeFakeJpeg(0x77, 0x88, 0x99);
        var oversizedBytes = new byte[MjpegStreamParser.DefaultMaxFrameBytes + 1024 + validFrame.Length];
        oversizedBytes[0] = 0xFF;
        oversizedBytes[1] = 0xD8;
        // Fill body with non-marker bytes (0x2A).
        Array.Fill<byte>(oversizedBytes, 0x2A, 2, MjpegStreamParser.DefaultMaxFrameBytes + 1022);
        Buffer.BlockCopy(validFrame, 0, oversizedBytes, MjpegStreamParser.DefaultMaxFrameBytes + 1024, validFrame.Length);

        await using var stream = new MemoryStream(oversizedBytes);
        var extracted = new List<byte[]>();
        await foreach (var frame in MjpegStreamParser.ReadFramesAsync(stream))
        {
            extracted.Add(frame);
        }

        var recovered = Assert.Single(extracted);
        Assert.Equal(validFrame, recovered);
    }

    [Fact]
    public async Task MjpegStreamParser_RespectsCancellationToken()
    {
        var frame1 = MakeFakeJpeg(0x01, 0x02);
        var frame2 = MakeFakeJpeg(0x03, 0x04);
        var payload = BuildMultipartStream("frame", frame1, frame2);

        using var cts = new CancellationTokenSource();
        await using var stream = new MemoryStream(payload);

        var extracted = new List<byte[]>();
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
        {
            await foreach (var frame in MjpegStreamParser.ReadFramesAsync(stream, "multipart/x-mixed-replace; boundary=frame", cts.Token))
            {
                extracted.Add(frame);
                cts.Cancel();
            }
        });

        Assert.Single(extracted);
        Assert.Equal(frame1, extracted[0]);
    }

    [Theory]
    [InlineData(new byte[0], "")]
    [InlineData(new byte[] { 0xFB }, "-w")]
    [InlineData(new byte[] { 0xFF, 0xFE }, "__4")]
    [InlineData(new byte[] { 0xFB, 0xEF, 0xFF, 0x00, 0x01, 0x02 }, "--__AAEC")]
    public void WebAuthnPayloadHelper_Base64UrlRoundTrips(byte[] raw, string expectedEncoded)
    {
        var encoded = WebAuthnPayloadHelper.ToBase64Url(raw);
        Assert.Equal(expectedEncoded, encoded);
        Assert.DoesNotContain('+', encoded);
        Assert.DoesNotContain('/', encoded);
        Assert.DoesNotContain('=', encoded);

        var decoded = WebAuthnPayloadHelper.FromBase64Url(encoded);
        Assert.Equal(raw, decoded);
    }

    [Fact]
    public void WebAuthnPayloadHelper_FromBase64UrlRejectsInvalidLength()
    {
        Assert.Throws<FormatException>(() => WebAuthnPayloadHelper.FromBase64Url("a"));
    }

    [Theory]
    [InlineData("https://gate.example.com/", "https://gate.example.com")]
    [InlineData("https://Gate.Example.com:443/some/path", "https://gate.example.com")]
    [InlineData("http://localhost:8080/api", "http://localhost:8080")]
    [InlineData("gate.example.com", "https://gate.example.com")]
    public void WebAuthnPayloadHelper_NormalizesOriginToExactAuthority(string serverUrl, string expectedOrigin)
    {
        Assert.Equal(expectedOrigin, WebAuthnPayloadHelper.NormalizeOrigin(serverUrl));
    }

    [Fact]
    public void WebAuthnPayloadHelper_BuildsW3cClientDataJson()
    {
        var challenge = WebAuthnPayloadHelper.ToBase64Url("test-challenge-bytes"u8);
        var json = WebAuthnPayloadHelper.BuildClientDataJson(
            WebAuthnPayloadHelper.ClientDataTypeGet,
            challenge,
            "https://gate.example.com");

        using var doc = JsonDocument.Parse(json);
        Assert.Equal("webauthn.get", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal(challenge, doc.RootElement.GetProperty("challenge").GetString());
        Assert.Equal("https://gate.example.com", doc.RootElement.GetProperty("origin").GetString());
        Assert.False(doc.RootElement.GetProperty("crossOrigin").GetBoolean());
    }

    [Fact]
    public void WebAuthnPayloadHelper_ParsesRegistrationAndAssertionOptions()
    {
        var userIdB64 = WebAuthnPayloadHelper.ToBase64Url([1, 2, 3, 4]);
        var exclIdB64 = WebAuthnPayloadHelper.ToBase64Url([9, 8, 7]);
        using var regDoc = JsonDocument.Parse($$"""
            {
              "rp": { "id": "gate.example.com", "name": "DoorKing Gate Manager" },
              "user": { "id": "{{userIdB64}}", "name": "alice", "displayName": "Alice" },
              "challenge": "Y2hhbGxlbmdl",
              "pubKeyCredParams": [
                { "type": "public-key", "alg": -7 },
                { "type": "public-key", "alg": -257 }
              ],
              "timeout": 120000,
              "excludeCredentials": [
                { "id": "{{exclIdB64}}", "type": "public-key", "transports": ["internal", "hybrid"] }
              ],
              "authenticatorSelection": {
                "residentKey": "required",
                "userVerification": "required"
              },
              "attestation": "none"
            }
            """);

        var reg = WebAuthnPayloadHelper.ParseRegistrationOptions(regDoc.RootElement);
        Assert.Equal("gate.example.com", reg.RpId);
        Assert.Equal("DoorKing Gate Manager", reg.RpName);
        Assert.Equal([1, 2, 3, 4], reg.UserId);
        Assert.Equal("alice", reg.UserName);
        Assert.Equal("Alice", reg.UserDisplayName);
        Assert.Equal("Y2hhbGxlbmdl", reg.Challenge);
        Assert.Equal([-7, -257], reg.PubKeyCredParamAlgs);
        Assert.Equal(120_000u, reg.TimeoutMilliseconds);
        Assert.True(reg.RequireResidentKey);
        Assert.Equal("required", reg.UserVerification);
        Assert.Equal("none", reg.Attestation);
        var excl = Assert.Single(reg.ExcludeCredentials);
        Assert.Equal([9, 8, 7], excl.Id);
        Assert.Equal(["internal", "hybrid"], excl.Transports);

        using var authDoc = JsonDocument.Parse($$"""
            {
              "challenge": "YXV0aC1jaGFsbGVuZ2U",
              "rpId": "gate.example.com",
              "timeout": 300000,
              "userVerification": "required",
              "allowCredentials": [
                { "id": "{{exclIdB64}}", "type": "public-key" }
              ]
            }
            """);

        var auth = WebAuthnPayloadHelper.ParseAssertionOptions(authDoc.RootElement);
        Assert.Equal("gate.example.com", auth.RpId);
        Assert.Equal("YXV0aC1jaGFsbGVuZ2U", auth.Challenge);
        Assert.Equal(300_000u, auth.TimeoutMilliseconds);
        Assert.Equal("required", auth.UserVerification);
        var allow = Assert.Single(auth.AllowCredentials);
        Assert.Equal([9, 8, 7], allow.Id);
    }

    [Fact]
    public void WebAuthnPayloadHelper_BuildsSimpleWebAuthnRegistrationAndAssertionJson()
    {
        var credId = new byte[] { 0x10, 0x20, 0x30, 0x40 };
        var clientData = WebAuthnPayloadHelper.BuildClientDataJsonBytes(
            WebAuthnPayloadHelper.ClientDataTypeCreate,
            "Y2hhbGxlbmdl",
            "https://gate.example.com");
        var attestationObj = new byte[] { 0xA3, 0x01, 0x02 };
        var authData = new byte[] { 0xAA, 0xBB, 0xCC };
        var signature = new byte[] { 0x30, 0x45, 0x02, 0x21 };
        var userHandle = new byte[] { 0x05, 0x06, 0x07 };

        var regJson = WebAuthnPayloadHelper.BuildRegistrationResponseJson(
            credId,
            clientData,
            attestationObj,
            authData,
            ["internal", "hybrid"],
            "platform");

        var expectedId = WebAuthnPayloadHelper.ToBase64Url(credId);
        Assert.Equal(expectedId, regJson.GetProperty("id").GetString());
        Assert.Equal(expectedId, regJson.GetProperty("rawId").GetString());
        Assert.Equal("public-key", regJson.GetProperty("type").GetString());
        Assert.Equal("platform", regJson.GetProperty("authenticatorAttachment").GetString());
        Assert.Equal(JsonValueKind.Object, regJson.GetProperty("clientExtensionResults").ValueKind);

        var regResp = regJson.GetProperty("response");
        Assert.Equal(WebAuthnPayloadHelper.ToBase64Url(clientData), regResp.GetProperty("clientDataJSON").GetString());
        Assert.Equal(WebAuthnPayloadHelper.ToBase64Url(attestationObj), regResp.GetProperty("attestationObject").GetString());
        Assert.Equal(WebAuthnPayloadHelper.ToBase64Url(authData), regResp.GetProperty("authenticatorData").GetString());
        Assert.Equal(["internal", "hybrid"], regResp.GetProperty("transports").EnumerateArray().Select(e => e.GetString()!).ToArray());

        var authClientData = WebAuthnPayloadHelper.BuildClientDataJsonBytes(
            WebAuthnPayloadHelper.ClientDataTypeGet,
            "YXV0aC1jaGFsbGVuZ2U",
            "https://gate.example.com");
        var authJson = WebAuthnPayloadHelper.BuildAuthenticationResponseJson(
            credId,
            authClientData,
            authData,
            signature,
            userHandle);

        Assert.Equal(expectedId, authJson.GetProperty("id").GetString());
        Assert.Equal(expectedId, authJson.GetProperty("rawId").GetString());
        Assert.Equal("public-key", authJson.GetProperty("type").GetString());
        Assert.Equal(JsonValueKind.Object, authJson.GetProperty("clientExtensionResults").ValueKind);

        var authResp = authJson.GetProperty("response");
        Assert.Equal(WebAuthnPayloadHelper.ToBase64Url(authClientData), authResp.GetProperty("clientDataJSON").GetString());
        Assert.Equal(WebAuthnPayloadHelper.ToBase64Url(authData), authResp.GetProperty("authenticatorData").GetString());
        Assert.Equal(WebAuthnPayloadHelper.ToBase64Url(signature), authResp.GetProperty("signature").GetString());
        Assert.Equal(WebAuthnPayloadHelper.ToBase64Url(userHandle), authResp.GetProperty("userHandle").GetString());
    }

    [Fact]
    public void WebAuthnPayloadHelper_EncodesAndDecodesTransportMasks()
    {
        var all = new[] { "usb", "nfc", "ble", "internal", "hybrid" };
        var mask = WebAuthnPayloadHelper.EncodeTransportsMask(all);
        var decoded = WebAuthnPayloadHelper.DecodeTransportsMask(mask);
        Assert.Equal(all, decoded);
    }

    [Fact]
    public async Task DoorkingApiClient_LiveCameraAndPasskeyEndpointsUseExpectedRoutesAndHeaders()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_existing_token"));

        var frame = MakeFakeJpeg(0x55, 0x66);
        var mjpegBytes = BuildMultipartStream("frame", frame);

        var stub = new StubHttpMessageHandler(req =>
        {
            var pathAndQuery = req.RequestUri!.PathAndQuery;
            return (req.Method.Method, pathAndQuery) switch
            {
                ("GET", "/api/gates/5550100/cameras/live/2?quality=low") => CreateMjpegResponse(mjpegBytes),
                ("GET", "/api/gates/5550100/cameras/live/2?quality=high") => CreateMjpegResponse(mjpegBytes),
                ("POST", "/api/passkey/options") => StubHttpMessageHandler.JsonResponse("""{"challenge":"c1","rpId":"gate.example.com"}"""),
                ("POST", "/api/passkey/session") => StubHttpMessageHandler.JsonResponse("""{"ok":true,"sessionToken":"dks_passkey_tok"}"""),
                ("POST", "/api/me/passkeys/options") => StubHttpMessageHandler.JsonResponse("""{"challenge":"c2","rp":{"id":"gate.example.com","name":"DoorKing"},"user":{"id":"AQID","name":"alice","displayName":"Alice"}}"""),
                ("POST", "/api/me/passkeys") => StubHttpMessageHandler.JsonResponse("""{"passkeys":[{"id":"cred-1","name":"Work PC","site":"gate.example.com","synced":true,"createdAt":"2026-01-01T00:00:00Z"}]}"""),
                ("POST", "/api/me/step-up/options") => StubHttpMessageHandler.JsonResponse("""{"challenge":"c3","rpId":"gate.example.com","allowCredentials":[{"id":"AQID","type":"public-key"}]}"""),
                ("POST", "/api/me/step-up") => StubHttpMessageHandler.JsonResponse("""{"strongUntil":"2026-01-01T03:00:00Z"}"""),
                _ => StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound),
            };
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);

        // Live camera stream (default sd -> low, hd -> high)
        using (var liveResp = await api.OpenLiveCameraStreamAsync("5550100", 2))
        {
            await using var stream = await liveResp.Content.ReadAsStreamAsync();
            var frames = new List<byte[]>();
            await foreach (var f in MjpegStreamParser.ReadFramesAsync(stream, liveResp.Content.Headers.ContentType?.ToString()))
            {
                frames.Add(f);
            }

            Assert.Single(frames);
            Assert.Equal(frame, frames[0]);
        }

        using (var hdResp = await api.OpenLiveCameraStreamAsync("5550100", 2, quality: "hd"))
        {
            Assert.Equal(HttpStatusCode.OK, hdResp.StatusCode);
        }

        // Passkey login options & verify
        var loginOpts = await api.GetPasskeyLoginOptionsAsync(store.Current.ServerUrl);
        Assert.Equal("c1", loginOpts.GetProperty("challenge").GetString());

        var dummyAssertion = WebAuthnPayloadHelper.BuildAuthenticationResponseJson(
            [1, 2, 3],
            WebAuthnPayloadHelper.BuildClientDataJsonBytes("webauthn.get", "c1", "https://gate.example.com"),
            [4, 5],
            [6, 7]);
        var login = await api.VerifyPasskeyLoginAsync(store.Current.ServerUrl, dummyAssertion);
        Assert.Equal("dks_passkey_tok", login.SessionToken);
        Assert.Equal("bearer", stub.Requests[3].Headers["X-Client-Auth"]);

        // Passkey register options & verify
        var regOpts = await api.GetPasskeyRegisterOptionsAsync(store.Current.ServerUrl, password: null, approval: "1234-5678");
        Assert.Equal("c2", regOpts.GetProperty("challenge").GetString());
        Assert.Contains("\"approval\":\"1234-5678\"", stub.Requests[4].Body);
        Assert.DoesNotContain("\"password\"", stub.Requests[4].Body);

        var dummyAttestation = WebAuthnPayloadHelper.BuildRegistrationResponseJson(
            [1, 2, 3],
            WebAuthnPayloadHelper.BuildClientDataJsonBytes("webauthn.create", "c2", "https://gate.example.com"),
            [8, 9]);
        var registered = await api.RegisterPasskeyAsync(store.Current.ServerUrl, "Work PC", dummyAttestation);
        var savedKey = Assert.Single(registered.Passkeys);
        Assert.Equal("Work PC", savedKey.Name);

        // Step-up passkey options & verify
        var stepUpOpts = await api.GetStepUpPasskeyOptionsAsync(store.Current.ServerUrl);
        Assert.Equal("c3", stepUpOpts.GetProperty("challenge").GetString());
        var stepUpOk = await api.VerifyStepUpPasskeyAsync(store.Current.ServerUrl, dummyAssertion);
        Assert.True(stepUpOk.Ok);
    }

    [Fact]
    public async Task AccountSettingsViewModel_RegisterPasskeyFlowUpdatesPasskeysList()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_existing_token"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("POST", "/api/me/passkeys/options") => StubHttpMessageHandler.JsonResponse("""{"challenge":"reg-ch","rp":{"id":"gate.example.com","name":"DoorKing"},"user":{"id":"AQID","name":"alice","displayName":"Alice"}}"""),
            ("POST", "/api/me/passkeys") => StubHttpMessageHandler.JsonResponse("""{"passkeys":[{"id":"pk-1","name":"Laptop","site":"gate.example.com","synced":false,"createdAt":"2026-01-01T00:00:00Z"}]}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var vm = new AccountSettingsViewModel(api, store);

        string? capturedOrigin = null;
        var ok = await vm.RegisterPasskeyFlowAsync(
            "Laptop",
            password: null,
            approvalCode: null,
            (origin, opts, _) =>
            {
                capturedOrigin = origin;
                var clientData = WebAuthnPayloadHelper.BuildClientDataJsonBytes(
                    WebAuthnPayloadHelper.ClientDataTypeCreate,
                    opts.GetProperty("challenge").GetString()!,
                    origin);
                return Task.FromResult(WebAuthnPayloadHelper.BuildRegistrationResponseJson([1, 2, 3], clientData, [9, 8]));
            });

        Assert.True(ok);
        Assert.Equal("https://gate.example.com", capturedOrigin);
        Assert.Single(vm.Passkeys);
        Assert.Equal("Laptop", vm.Passkeys[0].Name);
        Assert.Contains("Laptop", vm.BannerMessage);
    }

    private static HttpResponseMessage CreateMjpegResponse(byte[] bytes)
    {
        var resp = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes),
        };
        resp.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/x-mixed-replace; boundary=frame");
        return resp;
    }

    private sealed class ChunkedReadStream : Stream
    {
        private readonly byte[] _data;
        private readonly int _chunkSize;
        private int _pos;

        public ChunkedReadStream(byte[] data, int chunkSize)
        {
            _data = data;
            _chunkSize = chunkSize;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _data.Length;
        public override long Position
        {
            get => _pos;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = _data.Length - _pos;
            if (remaining <= 0)
            {
                return 0;
            }

            var toCopy = Math.Min(Math.Min(count, _chunkSize), remaining);
            Buffer.BlockCopy(_data, _pos, buffer, offset, toCopy);
            _pos += toCopy;
            return toCopy;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remaining = _data.Length - _pos;
            if (remaining <= 0)
            {
                return ValueTask.FromResult(0);
            }

            var toCopy = Math.Min(Math.Min(buffer.Length, _chunkSize), remaining);
            _data.AsSpan(_pos, toCopy).CopyTo(buffer.Span);
            _pos += toCopy;
            return ValueTask.FromResult(toCopy);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
