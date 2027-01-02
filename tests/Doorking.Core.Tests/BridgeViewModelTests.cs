using System.Net;
using System.Security.Cryptography;
using Doorking.Core.Auth;
using Doorking.Core.Bridge;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class BridgeViewModelTests
{
    private static (DoorkingApiClient Api, StubHttpMessageHandler Stub) CreateApi(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_valid_token"));
        var stub = new StubHttpMessageHandler(handler);
        var httpClient = new HttpClient(stub);
        return (new DoorkingApiClient(httpClient, store), stub);
    }

    private static (DoorkingApiClient Api, StubHttpMessageHandler Stub) CreateApi(
        Func<HttpRequestMessage, HttpResponseMessage> handler) =>
        CreateApi((req, _) => Task.FromResult(handler(req)));

    private static BridgeDeviceInfo MakeBridge(
        string id = "0123456789abcdef",
        string variant = BridgeWire.BoardP4Eth,
        string firmware = "1.20.0",
        bool online = true) => new()
        {
            Id = id,
            DisplayId = id[..8],
            Name = "Gate Bridge",
            State = BridgeWire.StateAssigned,
            Online = online,
            SerialReady = true,
            BoardVariant = variant,
            KeySource = BridgeWire.KeyEcdsaEfuse,
            Firmware = firmware,
            Features = ["admin", "device_admin", "e220_config", "radio_at", "ota", "local_auth", "console_auth", "identify_led"],
        };

    [Fact]
    public async Task DoorkingApiClient_Wave14RoutesAndBinaryDownloads_RoundTrip()
    {
        var (api, stub) = CreateApi(req =>
        {
            var path = req.RequestUri!.PathAndQuery;
            switch ((req.Method.Method, path))
            {
                case ("GET", "/api/gates/5550100/bridges/pending/0123456789abcdef"):
                    return StubHttpMessageHandler.JsonResponse("""{"deviceId":"0123456789abcdef","ready":true,"boardVariant":"p4-eth","firmware":"1.20.1"}""");
                case ("GET", "/api/gates/5550100/bridges/0123456789abcdef/config"):
                    return StubHttpMessageHandler.JsonResponse("""{"hostname":"bridge-1","netMode":"dhcp","ip":"","mask":"","gw":"","dns":"","serverHost":"gate.example.com","configured":true}""");
                case ("PUT", "/api/gates/5550100/bridges/0123456789abcdef/config"):
                    return StubHttpMessageHandler.JsonResponse("""{"ok":true,"trialId":"tr-1","trialSeconds":300,"restarting":true}""");
                case ("GET", "/api/gates/5550100/bridges/0123456789abcdef/config/trial"):
                    return StubHttpMessageHandler.JsonResponse("""{"status":"committed","trialId":"tr-1"}""");
                case ("GET", "/api/gates/5550100/bridges/0123456789abcdef/logs?since=10&max=50"):
                    return StubHttpMessageHandler.JsonResponse("""{"lines":["boot"],"next":11,"lost":false}""");
                case ("GET", "/api/gates/5550100/bridges/0123456789abcdef/radio"):
                    return StubHttpMessageHandler.JsonResponse("""{"readSupported":false,"radio":"ok"}""");
                case ("PUT", "/api/gates/5550100/bridges/0123456789abcdef/radio"):
                    return StubHttpMessageHandler.JsonResponse("""{"ok":true,"radio":"ok","exitConfirmed":true,"results":[]}""");
                case ("POST", "/api/gates/5550100/bridges/0123456789abcdef/radio/at"):
                    return StubHttpMessageHandler.JsonResponse("""{"ok":true,"radio":"ok","exitConfirmed":true,"results":[{"command":"AT+VER","reply":"1.2","ok":true}]}""");
                case ("GET", "/api/gates/5550100/bridges/0123456789abcdef/admin/e220"):
                    return StubHttpMessageHandler.JsonResponse("""{"e220":{"address":1,"baudIdx":4,"parityIdx":0,"airRateIdx":5,"packetSizeIdx":0,"channelRssi":false,"powerIdx":0,"channel":18,"rssiByte":false,"fixedMode":false,"lbt":false,"worTx":false,"worCycleIdx":0,"keySet":false,"verMajor":1,"verMinor":0,"bandCode":11,"capDbm":30,"fwCode":"E220","devType":"SH-L1A","freqKhz":915000}}""");
                case ("PUT", "/api/gates/5550100/bridges/0123456789abcdef/admin/e220"):
                    return StubHttpMessageHandler.JsonResponse("""{"e220":{"address":2,"baudIdx":4,"parityIdx":0,"airRateIdx":5,"packetSizeIdx":0,"channelRssi":false,"powerIdx":0,"channel":18,"rssiByte":false,"fixedMode":false,"lbt":false,"worTx":false,"worCycleIdx":0,"keySet":false,"verMajor":1,"verMinor":0,"bandCode":11,"capDbm":30,"fwCode":"E220","devType":"SH-L1A","freqKhz":915000}}""");
                case ("POST", "/api/gates/5550100/bridges/0123456789abcdef/admin/ble"):
                    return StubHttpMessageHandler.JsonResponse("""{"ble":{"enabled":true}}""");
                case ("GET", "/api/gates/5550100/bridges/0123456789abcdef/admin/rtc"):
                    return StubHttpMessageHandler.JsonResponse("""{"rtc":{"epoch":3000000000,"iso":"2065-01-24T05:20:00Z","sntpSynced":true,"timezone":"UTC0"}}""");
                case ("PUT", "/api/gates/5550100/bridges/0123456789abcdef/admin/rtc"):
                    return StubHttpMessageHandler.JsonResponse("""{"rtc":{"epoch":1767225600,"iso":"2026-01-01T00:00:00Z","sntpSynced":false,"timezone":"UTC0"}}""");
                case ("POST", "/api/gates/5550100/bridges/0123456789abcdef/admin/loglevel"):
                    return StubHttpMessageHandler.JsonResponse("""{"loglevel":{"tag":"ws_link","level":"debug"}}""");
                case ("GET", "/api/gates/5550100/bridges/0123456789abcdef/admin/coredump?format=json"):
                    return StubHttpMessageHandler.JsonResponse("""{"coredump":{"present":true,"totalBytes":4096,"summary":{"task":"main","pc":"0x400"}}}""");
                case ("GET", "/api/gates/5550100/bridges/0123456789abcdef/admin/coredump"):
                    {
                        var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0x7F, (byte)'E', (byte)'L', (byte)'F']) };
                        resp.Content.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("attachment") { FileName = "coredump-0123456789abcdef.elf" };
                        return resp;
                    }
                case ("DELETE", "/api/gates/5550100/bridges/0123456789abcdef/admin/coredump"):
                    return StubHttpMessageHandler.JsonResponse("""{"erased":true}""");
                case ("GET", "/api/gates/5550100/bridges/0123456789abcdef/audit?limit=20&before=5"):
                    return StubHttpMessageHandler.JsonResponse("""{"entries":[{"id":4,"deviceId":"0123456789abcdef","action":"rtc_set","detail":{"epoch":1767225600},"createdAt":"t"}],"nextBefore":null}""");
                case ("GET", "/api/admin/bridge-ota/releases?boardVariant=p4-eth"):
                    return StubHttpMessageHandler.JsonResponse("""{"releases":[{"id":"r1","version":"1.20.1","boardVariant":"p4-eth","sha256":"abc","sizeBytes":100,"createdAt":"t"}]}""");
                case ("GET", "/api/gates/5550100/bridges/github-ota/app-bin?variant=p4-eth&version=1.20.1"):
                    {
                        var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3, 4]) };
                        resp.Headers.TryAddWithoutValidation("X-Bridge-Version", "1.20.1");
                        resp.Headers.TryAddWithoutValidation("X-Bridge-Variant", "p4-eth");
                        resp.Headers.TryAddWithoutValidation("X-Bridge-Sha256", Convert.ToHexString(SHA256.HashData(new byte[] { 1, 2, 3, 4 })));
                        resp.Content.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("attachment") { FileName = "dks-bridge-p4-eth-v1.20.1.bin" };
                        return resp;
                    }
                case ("GET", "/api/gates/5550100/bridges/ota/releases/r1/bin"):
                    {
                        var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([5, 6, 7]) };
                        resp.Headers.TryAddWithoutValidation("X-Bridge-Version", "1.20.1");
                        resp.Headers.TryAddWithoutValidation("X-Bridge-Variant", "p4-eth");
                        resp.Headers.TryAddWithoutValidation("X-Bridge-Sha256", Convert.ToHexString(SHA256.HashData(new byte[] { 5, 6, 7 })));
                        return resp;
                    }
                case ("GET", "/api/bridge/console-auth/ABCD-EFGH"):
                    return StubHttpMessageHandler.JsonResponse("""{"code":"ABCD-EFGH","deviceId":"0123456789abcdef","linked":false,"status":"pending","expiresAt":"t"}""");
                case ("POST", "/api/bridge/console-auth/ABCD-EFGH/approve"):
                    return StubHttpMessageHandler.JsonResponse("""{"status":"approved","claimed":true,"gatesSent":1}""");
                default:
                    return StubHttpMessageHandler.JsonResponse("""{"error":"not_found"}""", HttpStatusCode.NotFound);
            }
        });

        Assert.True((await api.GetPendingBridgeStatusAsync("5550100", "0123456789abcdef")).Ready);
        Assert.Equal("bridge-1", (await api.GetBridgeConfigAsync("5550100", "0123456789abcdef")).Hostname);
        Assert.Equal("tr-1", (await api.UpdateBridgeConfigAsync("5550100", "0123456789abcdef", new BridgeAdminConfigUpdate { Hostname = "b2" })).TrialId);
        Assert.Equal("committed", (await api.GetBridgeConfigTrialAsync("5550100", "0123456789abcdef")).Status);
        Assert.Equal(11, (await api.GetBridgeLogsAsync("5550100", "0123456789abcdef", since: 10, max: 50)).Next);
        Assert.Equal("ok", (await api.GetBridgeRadioAsync("5550100", "0123456789abcdef")).Radio);
        Assert.True((await api.UpdateBridgeRadioAsync("5550100", "0123456789abcdef", new BridgeRadioUpdateRequest { Sf = 8 })).Ok);
        Assert.Single((await api.RunBridgeRadioAtAsync("5550100", "0123456789abcdef", new BridgeRadioAtRequest { Commands = ["AT+VER"], FarUnitAcknowledged = false })).Results);
        Assert.Equal("SH-L1A", (await api.GetBridgeE220Async("5550100", "0123456789abcdef")).DevType);
        Assert.Equal(2, (await api.UpdateBridgeE220Async("5550100", "0123456789abcdef", new BridgeE220WriteRequest { Address = 2 })).Address);
        Assert.True((await api.SetBridgeBleAsync("5550100", "0123456789abcdef", true)).Ble!.Enabled);
        Assert.Equal(3_000_000_000L, (await api.GetBridgeRtcAsync("5550100", "0123456789abcdef")).Epoch);
        Assert.Equal(1_767_225_600L, (await api.SetBridgeRtcAsync("5550100", "0123456789abcdef", 1_767_225_600L)).Epoch);
        Assert.Equal("debug", (await api.SetBridgeLogLevelAsync("5550100", "0123456789abcdef", "ws_link", "debug")).Level);
        Assert.True((await api.GetBridgeCoredumpSummaryAsync("5550100", "0123456789abcdef")).Present);
        var elf = await api.DownloadBridgeCoredumpAsync("5550100", "0123456789abcdef");
        Assert.Equal("coredump-0123456789abcdef.elf", elf.FileName);
        Assert.Equal(4, elf.Bytes.Length);
        Assert.True((await api.EraseBridgeCoredumpAsync("5550100", "0123456789abcdef")).Erased);
        Assert.Single((await api.GetBridgeAuditAsync("5550100", "0123456789abcdef", limit: 20, before: 5)).Entries);
        Assert.Single(await api.ListBridgeOtaReleasesAsync("p4-eth"));

        var (appBytes, appVer, appVar, appSha, appFile) = await api.DownloadGithubBridgeAppBinaryAsync("5550100", "p4-eth", "1.20.1");
        Assert.Equal([1, 2, 3, 4], appBytes);
        Assert.Equal("1.20.1", appVer);
        Assert.Equal("p4-eth", appVar);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(appBytes)), appSha);
        Assert.Equal("dks-bridge-p4-eth-v1.20.1.bin", appFile);

        var relBin = await api.DownloadBridgeOtaReleaseBinaryAsync("5550100", "r1");
        Assert.Equal([5, 6, 7], relBin.Bytes);

        var authInfo = await api.GetBridgeConsoleAuthAsync("ABCD-EFGH");
        Assert.False(authInfo.Linked);
        var approved = await api.ApproveBridgeConsoleAuthAsync("ABCD-EFGH", new BridgeConsoleAuthApproveRequest { Approve = true, GatePhone = "5550100" });
        Assert.True(approved.Claimed);
        Assert.NotEmpty(stub.Requests);
    }

    [Fact]
    public async Task DownloadBridgeOtaReleaseBinary_RejectsChecksumMismatch()
    {
        var (api, _) = CreateApi(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
            response.Headers.TryAddWithoutValidation("X-Bridge-Sha256", Convert.ToHexString(SHA256.HashData(new byte[] { 1, 2, 4 })));
            return response;
        });

        var ex = await Assert.ThrowsAsync<BridgeLanException>(() =>
            api.DownloadBridgeOtaReleaseBinaryAsync("5550100", "r1"));
        Assert.Equal("sha256_mismatch", ex.Code);
    }

    [Fact]
    public async Task BridgeAdminViewModel_IsDecoupledFromSystemSettingsBusyAndDoesNotStarveServerPolling()
    {
        var timeout = TimeSpan.FromSeconds(10);
        var otaReads = 0;
        var (api, _) = CreateApi(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/gates/5550100/bridges/0123456789abcdef/status" => StubHttpMessageHandler.JsonResponse("""
                {"firmware":"1.20.1","idf":"v6.1.1","boardVariant":"p4-eth","chipRev":"v3.2","keySource":"ecdsa_efuse",
                 "features":["admin","device_admin","e220_config"],"uptimeS":5,"resetReason":"power_on",
                 "heap":{"internalFree":1,"internalMinFree":1,"psramFree":1},
                 "network":{"link":"ethernet","ethLinkUp":true,"ipv4Mode":"dhcp","ipv4":"10.0.0.2","gateway":"10.0.0.1","dns":"1.1.1.1"},
                 "server":{"host":"gate.example.com","state":"connected"},
                 "serial":{"ready":true,"baud":19200,"usbVid":"10c4","usbPid":"ea60","rxBytes":0,"txBytes":0,"dropped":0},
                 "radio":{"state":"ok","profileVerified":true},"config":{"configured":true,"linked":true,"lastChange":"none"},
                 "clock":{"floorSet":true}}
                """),
            "/api/gates/5550100/bridges/0123456789abcdef/ota/status" => StubHttpMessageHandler.JsonResponse(++otaReads == 1
                ? """{"ota":{"state":"downloading","version":"1.20.1"}}"""
                : """{"ota":{"state":"succeeded","version":"1.20.1"}}"""),
            "/api/admin/bridge-ota/releases" => StubHttpMessageHandler.JsonResponse("""{"releases":[]}"""),
            "/api/gates/5550100/bridges/0123456789abcdef/audit" => StubHttpMessageHandler.JsonResponse(
                """{"entries":[{"id":1,"deviceId":"0123456789abcdef","action":"ota_start","createdAt":"t"}],"nextBefore":null}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var lockRegistry = new BridgeAdminLockRegistry();
        var sysVm = new SystemSettingsViewModel(api, lockRegistry) { GatePhone = "5550100", BridgeBusy = true };
        using var adminVm = new BridgeAdminViewModel(api, lockRegistry) { PollDelayAsync = (_, _) => Task.CompletedTask };

        var bridge = MakeBridge(firmware: "1.20.1");
        adminVm.Initialize("5550100", bridge);

        string? syncedId = null;
        bool? syncedSerial = null;
        string? syncedFirmware = null;
        adminVm.StatusSynced = (id, ready, fw) =>
        {
            syncedId = id;
            syncedSerial = ready;
            syncedFirmware = fw;
        };

        // Even while SystemSettingsViewModel.BridgeBusy is true, BridgeAdminViewModel loads independently.
        var status = await adminVm.LoadStatusAsync();
        Assert.NotNull(status);
        Assert.Equal(UsbRadioKind.ShL1a, adminVm.DetectedUsbRadio);
        Assert.Equal("0123456789abcdef", syncedId);
        Assert.True(syncedSerial);
        Assert.Equal("1.20.1", syncedFirmware);

        // Hold WS lock on bridgeId: server-only endpoints (ota/status, audit) must NOT starve!
        var holdGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lockHolder = lockRegistry.WithLockAsync(bridge.Id, async _ =>
        {
            held.TrySetResult();
            await holdGate.Task;
            return true;
        });
        await held.Task.WaitAsync(timeout);

        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sawSuccess = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        adminVm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(adminVm.OtaStatus) && adminVm.OtaStatus?.State == "succeeded")
            {
                sawSuccess.TrySetResult();
            }
            if (args.PropertyName == nameof(adminVm.StatusLoading) && !adminVm.StatusLoading)
            {
                completed.TrySetResult();
            }
        };
        try
        {
            Assert.NotNull(await adminVm.LoadAuditAsync().WaitAsync(timeout));
            Assert.Single(adminVm.AuditEvents);
            await adminVm.LoadOtaTabAsync().WaitAsync(timeout);
            await sawSuccess.Task.WaitAsync(timeout);
            Assert.False(completed.Task.IsCompleted);
        }
        finally
        {
            holdGate.TrySetResult();
        }

        await lockHolder.WaitAsync(timeout);
        await completed.Task.WaitAsync(timeout);
        Assert.True(sysVm.BridgeBusy);
    }

    [Fact]
    public async Task BridgeAdminViewModel_BoundedTrialAndReconnectPolling_AndRadioGating()
    {
        var trialPollCount = 0;
        var reconnectPollCount = 0;
        var requestedPaths = new List<string>();

        var (api, _) = CreateApi(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            requestedPaths.Add(path);
            if (path.EndsWith("/config/trial", StringComparison.Ordinal))
            {
                trialPollCount++;
                return StubHttpMessageHandler.JsonResponse("""{"status":"pending","remainingS":297}""");
            }

            if (req.Method == HttpMethod.Put && path.EndsWith("/config", StringComparison.Ordinal))
            {
                return StubHttpMessageHandler.JsonResponse("""{"ok":true,"trialId":"trial-1","restarting":true}""");
            }

            if (path.EndsWith("/ota/start", StringComparison.Ordinal))
            {
                return StubHttpMessageHandler.JsonResponse("""{"releaseId":"rel-1201","version":"1.20.1","status":"starting"}""");
            }

            if (path.EndsWith("/ota/status", StringComparison.Ordinal))
            {
                return StubHttpMessageHandler.JsonResponse("""{"ota":{"state":"succeeded","version":"1.20.1"}}""");
            }

            if (path == "/api/gates/5550100/bridges")
            {
                reconnectPollCount++;
                var online = reconnectPollCount >= 3;
                var fw = online ? "1.20.1" : "1.20.0";
                return StubHttpMessageHandler.JsonResponse(
                    $$"""{"bridges":[{"id":"0123456789abcdef","displayId":"01234567","name":"B","state":"assigned","online":{{(online ? "true" : "false")}},"boardVariant":"p4-eth","firmware":"{{fw}}","registeredBy":"u","registeredAt":"t"}]}""");
            }

            if (path.EndsWith("/status", StringComparison.Ordinal))
            {
                return StubHttpMessageHandler.JsonResponse("""
                    {"firmware":"1.20.0","idf":"v6.1.1","boardVariant":"p4-eth","chipRev":"v3.2","keySource":"ecdsa_efuse",
                     "features":["admin","e220_config"],"uptimeS":5,"resetReason":"power_on",
                     "heap":{"internalFree":1,"internalMinFree":1,"psramFree":1},
                     "network":{"link":"ethernet","ethLinkUp":true,"ipv4Mode":"dhcp","ipv4":"10.0.0.2","gateway":"10.0.0.1","dns":"1.1.1.1"},
                     "server":{"host":"gate.example.com","state":"connected"},
                     "serial":{"ready":false,"baud":19200,"rxBytes":0,"txBytes":0,"dropped":0},
                     "radio":{"state":"ok","profileVerified":true},"config":{"configured":true,"linked":true,"lastChange":"none"},
                     "clock":{"floorSet":true}}
                    """);
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });

        using var lockRegistry = new BridgeAdminLockRegistry();
        using var vm = new BridgeAdminViewModel(api, lockRegistry)
        {
            PollDelayAsync = (_, _) => Task.CompletedTask,
            MaxTrialPolls = 4,
            MaxReconnectPolls = 5,
        };
        vm.Initialize("5550100", MakeBridge(firmware: "1.20.0"), initialTab: BridgeAdminTab.Radio);

        // When status has serial.ready=false, opening Radio switches back to Status and never calls GET .../radio
        await vm.SelectTabAsync(BridgeAdminTab.Radio);
        Assert.Equal(BridgeAdminTab.Status, vm.SelectedTab);
        Assert.DoesNotContain(requestedPaths, p => p.EndsWith("/radio", StringComparison.Ordinal));

        vm.Config = ValidConfig("old-name");
        Assert.True(await vm.SaveConfigAsync(ValidConfig("new-name")));
        await vm.TrialPollingTask.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("pending", vm.Trial!.Status);
        Assert.Equal(4, trialPollCount);
        Assert.Contains("Timed out", vm.FeedbackMessage);

        Assert.NotNull(await vm.StartOtaAsync("rel-1201"));
        await vm.OtaPollingTask.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(3, reconnectPollCount);
        Assert.False(vm.IsReconnectingAfterOta);
    }

    private static BridgeAdminConfig ValidConfig(string hostname) => new()
    {
        Hostname = hostname,
        ServerHost = "bridge.example.test",
        Timezone = "UTC0",
    };

    [Fact]
    public async Task BridgeConfigSave_RestartWithoutTrialUsesSavedDraftAsBaseline()
    {
        var (api, stub) = CreateApi(_ => StubHttpMessageHandler.JsonResponse("""{"ok":true,"restarting":true}"""));
        using var locks = new BridgeAdminLockRegistry();
        using var vm = new BridgeAdminViewModel(api, locks);
        vm.Initialize("5550100", MakeBridge());
        vm.Config = ValidConfig("old-name");

        Assert.True(await vm.SaveConfigAsync(ValidConfig("new-name")));
        Assert.Equal("new-name", vm.ConfigDraft?.Hostname);
        Assert.False(await vm.SaveConfigAsync(vm.ConfigDraft!));
        Assert.Single(stub.Requests);
    }

    [Theory]
    [InlineData("committed", "confirmed-name", BridgeFeedbackSeverity.Success, "confirmed")]
    [InlineData("reverted", "old-name", BridgeFeedbackSeverity.Warning, "reverted")]
    [InlineData("timed_out", "old-name", BridgeFeedbackSeverity.Warning, "timed out")]
    public async Task BridgeConfigSave_ReloadsActualSettingsAfterTrial(
        string status, string actualHostname, BridgeFeedbackSeverity severity, string feedback)
    {
        var releaseResponse = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (api, stub) = CreateApi(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Put)
            {
                return StubHttpMessageHandler.JsonResponse("""{"ok":true,"trialId":"trial-1","trialSeconds":300,"restarting":true}""");
            }
            if (req.RequestUri!.AbsolutePath.EndsWith("/config/trial", StringComparison.Ordinal))
            {
                await releaseResponse.Task.WaitAsync(ct);
                return StubHttpMessageHandler.JsonResponse($$"""{"status":"{{status}}","trialId":"trial-1"}""");
            }
            return StubHttpMessageHandler.JsonResponse($$"""{"hostname":"{{actualHostname}}","netMode":"dhcp","serverHost":"bridge.example.test","timezone":"UTC0"}""");
        });

        using var locks = new BridgeAdminLockRegistry();
        using var vm = new BridgeAdminViewModel(api, locks);
        vm.Initialize("5550100", MakeBridge());
        vm.Config = ValidConfig("old-name");
        var confirmed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.FeedbackMessage)
                && vm.FeedbackMessage?.Contains(feedback, StringComparison.OrdinalIgnoreCase) == true)
            {
                confirmed.TrySetResult();
            }
        };
        try
        {
            Assert.True(await vm.SaveConfigAsync(ValidConfig("new-name")));
            Assert.Equal("new-name", vm.Config?.Hostname);
        }
        finally
        {
            releaseResponse.TrySetResult();
        }

        await confirmed.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(actualHostname, vm.Config?.Hostname);
        Assert.Equal(actualHostname, vm.ConfigDraft?.Hostname);
        Assert.Equal(severity, vm.FeedbackSeverity);
        Assert.False(await vm.SaveConfigAsync(vm.ConfigDraft!));
        Assert.Single(stub.Requests, r => r.Method == HttpMethod.Put);
    }

    [Fact]
    public async Task BridgePolling_BacksOffOnThrottlingAndResetsAfterSuccess()
    {
        var attempts = 0;
        var (api, _) = CreateApi(req =>
        {
            if (req.Method == HttpMethod.Put)
            {
                return StubHttpMessageHandler.JsonResponse("""{"ok":true,"trialId":"trial-1","restarting":true}""");
            }

            return ++attempts switch
            {
                1 or 2 or 4 => StubHttpMessageHandler.JsonResponse("""{"error":"rate_limited"}""", HttpStatusCode.TooManyRequests),
                3 => StubHttpMessageHandler.JsonResponse("""{"status":"pending"}"""),
                _ => StubHttpMessageHandler.JsonResponse("""{"status":"none"}"""),
            };
        });
        var delays = new List<double>();
        using var locks = new BridgeAdminLockRegistry();
        using var vm = new BridgeAdminViewModel(api, locks)
        {
            PollDelayAsync = (delay, _) =>
            {
                delays.Add(delay.TotalSeconds);
                return Task.CompletedTask;
            },
        };
        vm.Initialize("5550100", MakeBridge());
        vm.Config = ValidConfig("old-name");
        var feedback = new List<string?>();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.FeedbackMessage))
            {
                feedback.Add(vm.FeedbackMessage);
            }
        };

        Assert.True(await vm.SaveConfigAsync(ValidConfig("new-name")));
        await vm.TrialPollingTask.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal([6d, 12d, 3d, 6d], delays);
        Assert.Contains(feedback, text => text?.Contains("too many bridge requests", StringComparison.Ordinal) == true);
        Assert.Equal("none", vm.Trial?.Status);
    }

    [Fact]
    public async Task WaveshareRadioAndAt_DiffAndBatchValidateAndReloadStatus()
    {
        var radioPutBodies = new List<string>();
        var radioGetCount = 0;
        var statusGetCount = 0;
        var (api, _) = CreateApi(async (req, ct) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/radio", StringComparison.Ordinal) && req.Method == HttpMethod.Get)
            {
                radioGetCount++;
                return StubHttpMessageHandler.JsonResponse("""
                    {"readSupported":false,"radio":"waveshare","cached":{"sf":7,"bw":0,"cr":1,"pwr":20}}
                    """);
            }

            if (path.EndsWith("/radio", StringComparison.Ordinal) && req.Method == HttpMethod.Put)
            {
                radioPutBodies.Add(await req.Content!.ReadAsStringAsync(ct));
                return StubHttpMessageHandler.JsonResponse("""{"ok":true,"results":[]}""");
            }

            if (path.EndsWith("/status", StringComparison.Ordinal))
            {
                statusGetCount++;
                return StubHttpMessageHandler.JsonResponse("""
                    {"firmware":"1.20.0","boardVariant":"p4-eth",
                     "serial":{"ready":true,"baud":19200,"usbVid":"1a86","usbPid":"55d3"}}
                    """);
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });

        using var locks = new BridgeAdminLockRegistry();
        using var vm = new BridgeAdminViewModel(api, locks);
        vm.Initialize("5550100", MakeBridge(), initialTab: BridgeAdminTab.Radio);
        await vm.LoadRadioTabAsync();
        var initialStatusGets = statusGetCount;
        var initialRadioGets = radioGetCount;

        // >8 changed fields are rejected client-side without hitting the server.
        var tooManyDraft = new BridgeRadioSettings
        {
            Sf = 9,
            Bw = 1,
            Cr = 2,
            Pwr = 22,
            NetId = 2,
            TxCh = 11,
            RxCh = 11,
            Addr = 2,
            Lbt = 1,
            Key = 1,
        };
        Assert.Null(await vm.UpdateWaveshareRadioAsync(tooManyDraft, farUnitAcknowledged: true));
        Assert.Empty(radioPutBodies);

        // Only changed fields are sent, and RadioInfo + Status reload after success.
        var twoChanged = new BridgeRadioSettings { Sf = 9, Bw = 0, Cr = 1, Pwr = 22 };
        var res = await vm.UpdateWaveshareRadioAsync(twoChanged, farUnitAcknowledged: true);
        Assert.NotNull(res);
        var sentBody = Assert.Single(radioPutBodies);
        Assert.Contains("\"sf\":9", sentBody);
        Assert.Contains("\"pwr\":22", sentBody);
        Assert.DoesNotContain("\"bw\"", sentBody);
        Assert.Equal(initialRadioGets + 1, radioGetCount);
        Assert.Equal(initialStatusGets + 1, statusGetCount);

        // Batch AT rejects >6 slow commands.
        Assert.Null(await vm.RunRadioAtAsync(Enumerable.Repeat("AT+VER", 7).ToArray(), farUnitAcknowledged: false));
    }

    [Fact]
    public async Task LoadOtaTabAsync_SkipsPollingForTerminalOtaState_AndImportUpdatesSelectionOnce()
    {
        var otaStatusCalls = 0;
        var hasImported = false;
        var (api, _) = CreateApi(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/ota/status", StringComparison.Ordinal))
            {
                otaStatusCalls++;
                return StubHttpMessageHandler.JsonResponse("""{"ota":{"state":"succeeded","version":"1.20.1"}}""");
            }

            if (path == "/api/admin/bridge-ota/releases")
            {
                return StubHttpMessageHandler.JsonResponse(hasImported
                    ? """{"releases":[{"id":"rel-new","version":"1.20.1","boardVariant":"p4-eth","sizeBytes":100,"createdAt":"t"}]}"""
                    : """{"releases":[]}""");
            }

            if (path == "/api/bridge/ota-releases/github-latest")
            {
                return StubHttpMessageHandler.JsonResponse("""{"tag":"v1.20.1","publishedAt":"2026-01-01T00:00:00Z","assets":[]}""");
            }

            if (path == "/api/bridge/ota-releases/github-import")
            {
                hasImported = true;
                return StubHttpMessageHandler.JsonResponse("""{"tag":"v1.20.1","imported":[{"id":"rel-new","version":"1.20.1","boardVariant":"p4-eth","sizeBytes":100,"createdAt":"t"}],"skipped":[]}""");
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });

        using var locks = new BridgeAdminLockRegistry();
        using var vm = new BridgeAdminViewModel(api, locks);
        vm.Initialize("5550100", MakeBridge(), initialTab: BridgeAdminTab.Ota);

        await vm.LoadOtaTabAsync();
        await vm.OtaPollingTask.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, otaStatusCalls);
        Assert.Equal("succeeded", vm.OtaStatus?.State);

        var imported = await vm.ImportGithubReleaseAsync();
        Assert.NotNull(imported);
        Assert.Null(vm.SelectedReleaseId);

        await vm.LoadOtaTabAsync(imported.Imported[0].Id);
        Assert.Equal("rel-new", vm.SelectedReleaseId);
        Assert.Equal(2, otaStatusCalls);
    }

    [Fact]
    public async Task DownloadBridgeBinaryAsync_RejectsOversizeContentLengthAndStream()
    {
        var (apiHeader, _) = CreateApi(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([1, 2, 3]),
            };
            resp.Content.Headers.ContentLength = BridgeFirmwareImage.MaxBytes + 1L;
            return resp;
        });

        var headerEx = await Assert.ThrowsAsync<BridgeLanException>(() =>
            apiHeader.DownloadBridgeOtaReleaseBinaryAsync("5550100", "rel-1"));
        Assert.Equal("invalid_size", headerEx.Code);

        var (apiStream, _) = CreateApi(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[BridgeFirmwareImage.MaxBytes + 1]),
        });

        var streamEx = await Assert.ThrowsAsync<BridgeLanException>(() =>
            apiStream.DownloadBridgeOtaReleaseBinaryAsync("5550100", "rel-1"));
        Assert.Equal("invalid_size", streamEx.Code);
    }

    [Fact]
    public async Task BridgeTabLoad_PublishesChangesOnCapturedContextAfterContendedLock()
    {
        var (api, _) = CreateApi(req => req.RequestUri!.AbsolutePath.EndsWith("/config", StringComparison.Ordinal)
            ? StubHttpMessageHandler.JsonResponse("""{"hostname":"bridge-from-wire"}""")
            : StubHttpMessageHandler.JsonResponse("""{"firmware":"1.20.1"}"""));
        using var locks = new BridgeAdminLockRegistry();
        var context = new RecordingContext();
        var bridge = MakeBridge();
        var semaphore = locks.SemaphoreFor(bridge.Id);
        await semaphore.WaitAsync();
        var ready = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        var observed = new Dictionary<string, SynchronizationContext?>();
        BridgeAdminViewModel? vm = null;
        try
        {
            context.Post(_ =>
            {
                vm = new BridgeAdminViewModel(api, locks);
                vm.Initialize("5550100", bridge);
                vm.PropertyChanged += (_, args) => observed[args.PropertyName!] = SynchronizationContext.Current;
                ready.TrySetResult(vm.SelectTabAsync(BridgeAdminTab.Network));
            }, null);
            Assert.False((await ready.Task.WaitAsync(TimeSpan.FromSeconds(2))).IsCompleted);
        }
        finally
        {
            semaphore.Release();
        }

        await (await ready.Task).WaitAsync(TimeSpan.FromSeconds(2));
        using (vm!)
        {
            Assert.Equal("bridge-from-wire", vm!.ConfigDraft?.Hostname);
            Assert.Same(context, observed[nameof(vm.ConfigDraft)]);
            Assert.Same(context, observed[nameof(vm.Status)]);
            Assert.Same(context, observed[nameof(vm.ConfigLoading)]);
        }
    }

    [Fact]
    public async Task BridgeAdminRunOp_DuplicateIsBusyAndApiFailureClearsBusyFlag()
    {
        var requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseResponse = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (api, stub) = CreateApi(async (_, ct) =>
        {
            requestStarted.TrySetResult();
            await releaseResponse.Task.WaitAsync(ct);
            return StubHttpMessageHandler.JsonResponse("""{"error":"BRIDGE_BUSY"}""", HttpStatusCode.ServiceUnavailable);
        });
        using var locks = new BridgeAdminLockRegistry();
        using var vm = new BridgeAdminViewModel(api, locks);
        vm.Initialize("5550100", MakeBridge());
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var first = vm.LoadStatusAsync(ct.Token);
        try
        {
            await requestStarted.Task.WaitAsync(ct.Token);
            Assert.Null(await vm.LoadStatusAsync(ct.Token));
            Assert.True(vm.StatusLoading);
            Assert.Equal(BridgeFeedbackSeverity.Warning, vm.FeedbackSeverity);
            Assert.Contains("already running", vm.FeedbackMessage);
            Assert.Single(stub.Requests);
        }
        finally
        {
            releaseResponse.TrySetResult();
        }

        Assert.Null(await first);
        Assert.False(vm.StatusLoading);
        Assert.Equal(BridgeFeedbackSeverity.Error, vm.FeedbackSeverity);
        Assert.Contains("busy with another operation", vm.FeedbackMessage);
    }

    [Fact]
    public async Task BridgeIdentify_OverlayUsesSharedLockAndReportsRefusal()
    {
        var (api, stub) = CreateApi(_ =>
            StubHttpMessageHandler.JsonResponse("""{"error":"BRIDGE_BUSY"}""", HttpStatusCode.ServiceUnavailable));
        using var locks = new BridgeAdminLockRegistry();
        var bridge = MakeBridge();
        var settings = new SystemSettingsViewModel(api, locks) { GatePhone = "5550100", BridgeBusy = true };
        var listResult = await settings.IdentifyBridgeAsync(bridge);
        Assert.False(listResult.Succeeded);
        Assert.Contains("Another bridge action is running", listResult.Message, StringComparison.OrdinalIgnoreCase);

        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var semaphore = locks.SemaphoreFor(bridge.Id);
        await semaphore.WaitAsync(cancellation.Token);
        Task<BridgeActionOutcome> pending;
        try
        {
            pending = settings.IdentifyBridgeAsync(bridge, showInList: false, ct: cancellation.Token);
            Assert.False(pending.IsCompleted);
            Assert.Empty(stub.Requests);
        }
        finally
        {
            semaphore.Release();
        }

        var overlayResult = await pending;
        Assert.False(overlayResult.Succeeded);
        Assert.Contains("busy", overlayResult.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Single(stub.Requests);
        Assert.True(settings.BridgeBusy);
    }

    private sealed class RecordingContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => ThreadPool.QueueUserWorkItem(_ =>
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                callback(state);
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        });
    }

    [Fact]
    public async Task SystemSettingsViewModel_OneClickUpdate_PollPending_AndPatchBridgeFromStatus()
    {
        var pendingCalls = 0;
        var (api, stub) = CreateApi(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            return (req.Method.Method, path) switch
            {
                ("GET", "/api/gates/5550100/bridges") => StubHttpMessageHandler.JsonResponse("""
                    {"bridges":[{"id":"0123456789abcdef","displayId":"01234567","name":"Main Bridge","state":"assigned","online":true,"serialReady":false,"boardVariant":"p4-eth","keySource":"ecdsa_efuse","firmware":"1.20.0","registeredBy":"u","registeredAt":"t","features":["identify_led"]}]}
                    """),
                ("GET", "/api/bridge/ota-releases/github-latest") => StubHttpMessageHandler.JsonResponse("""
                    {"repo":"r/b","tag":"v1.20.1","version":"1.20.1","variants":[{"boardVariant":"p4-eth","version":"1.20.1","filename":"eth.bin","size":1024,"sha256":"ab","alreadyImported":false,"releaseId":null}]}
                    """),
                ("POST", "/api/bridge/ota-releases/github-import") => StubHttpMessageHandler.JsonResponse("""
                    {"repo":"r/b","tag":"v1.20.1","version":"1.20.1","imported":[{"id":"rel-1201","version":"1.20.1","boardVariant":"p4-eth","sha256":"ab","sizeBytes":1024,"createdAt":"t"}],"skipped":[]}
                    """),
                ("POST", "/api/gates/5550100/bridges/0123456789abcdef/ota/start") => StubHttpMessageHandler.JsonResponse("""
                    {"releaseId":"rel-1201","boardVariant":"p4-eth","version":"1.20.1","status":"starting"}
                    """),
                ("GET", "/api/gates/5550100/bridges/0123456789abcdef/ota/status") => StubHttpMessageHandler.JsonResponse("""
                    {"ota":{"deviceId":"0123456789abcdef","state":"downloading","releaseId":"rel-1201","version":"1.20.1","boardVariant":"p4-eth","bytes":512,"total":1024,"percent":50}}
                    """),
                ("GET", "/api/gates/5550100/bridges/pending/fedcba9876543210") => (++pendingCalls >= 2)
                    ? StubHttpMessageHandler.JsonResponse("""{"deviceId":"fedcba9876543210","ready":true,"boardVariant":"p4-eth","firmware":"1.20.1"}""")
                    : StubHttpMessageHandler.JsonResponse("""{"deviceId":"fedcba9876543210","ready":false}"""),
                _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            };
        });

        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks)
        {
            GatePhone = "5550100",
            Transports = new TransportsInfo { BridgeEnabled = true },
        };
        await vm.LoadBridgesAsync();
        Assert.Single(vm.Bridges);
        Assert.True(vm.Bridges[0].HasUpdate);
        Assert.False(vm.Bridges[0].Bridge.SerialReady);

        // In-place status patch updates the row without issuing a GET .../bridges reload.
        var countBeforePatch = stub.Requests.Count;
        vm.PatchBridgeFromStatus("0123456789abcdef", serialReady: true, firmware: "1.20.1");
        Assert.Equal(countBeforePatch, stub.Requests.Count);
        Assert.True(vm.Bridges[0].Bridge.SerialReady);
        Assert.Equal("1.20.1", vm.Bridges[0].Bridge.Firmware);
        Assert.False(vm.Bridges[0].HasUpdate);

        // Reset firmware back to 1.20.0 so OneClickUpdateBridgeAsync imports + starts OTA
        vm.PatchBridgeFromStatus("0123456789abcdef", serialReady: true, firmware: "1.20.0");
        var started = await vm.OneClickUpdateBridgeAsync(vm.Bridges[0].Bridge);
        Assert.True(started);
        Assert.DoesNotContain(stub.Requests, r => r.RequestUri!.AbsolutePath.EndsWith("/ota/status", StringComparison.Ordinal));
        Assert.Contains(stub.Requests, r => r.RequestUri!.AbsolutePath == "/api/bridge/ota-releases/github-import");
        Assert.Contains(stub.Requests, r => r.RequestUri!.AbsolutePath == "/api/gates/5550100/bridges/0123456789abcdef/ota/start");

        // PollPendingBridgeReadyAsync polls until ready == true
        var elapsedSamples = new List<int>();
        var pending = await vm.PollPendingBridgeReadyAsync(
            "fedcba9876543210",
            TimeSpan.FromSeconds(5),
            s => elapsedSamples.Add(s),
            TimeSpan.FromMilliseconds(1));
        Assert.NotNull(pending);
        Assert.True(pending.Ready);
        Assert.Equal(2, pendingCalls);
        Assert.NotEmpty(elapsedSamples);
    }

    [Fact]
    public async Task DeepLinkParser_AndAppShellViewModel_HandleConsoleApproveWithStaffSessionGuard()
    {
        var qParsed = Assert.IsType<DeepLinkResult.ConsoleApprove>(
            DeepLinkParser.Parse(new Uri("doorking://approve?code=abcd1234")));
        Assert.Equal("ABCD-1234", qParsed.Code);

        var pathParsed = Assert.IsType<DeepLinkResult.ConsoleApprove>(
            DeepLinkParser.Parse(new Uri("doorking://approve/ab12-cd34")));
        Assert.Equal("AB12-CD34", pathParsed.Code);

        var bareParsed = Assert.IsType<DeepLinkResult.ConsoleApprove>(
            DeepLinkParser.Parse(new Uri("doorking://approve")));
        Assert.Null(bareParsed.Code);

        Assert.IsType<DeepLinkResult.Invalid>(
            DeepLinkParser.Parse(new Uri("doorking://approve?code=bad!")));

        // 1. Signed-out session rejects console approve
        var signedOutStore = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: null));
        using var authOut = new DoorkingAuthHandler(signedOutStore, new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse("""{"ok":true}""")));
        using var httpOut = new HttpClient(authOut);
        using var shellOut = new AppShellViewModel(new DoorkingApiClient(httpOut, signedOutStore), signedOutStore, authOut);

        string? failedReason = null;
        shellOut.DeepLinkFailed += (_, reason) => failedReason = reason;
        await shellOut.HandleDeepLinkAsync(new Uri("doorking://approve?code=ABCD-EFGH"));
        Assert.Null(shellOut.PendingConsoleApproveCode);
        Assert.NotNull(failedReason);

        // 2. Resident-only session rejects console approve
        var resStore = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: "tok"));
        using var authRes = new DoorkingAuthHandler(resStore, new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse(
            """{"loggedIn":true,"user":"res","isResidentOnly":true,"gate":{"phoneNumber":"5550100","siteName":"G","role":"resident"}}""")));
        using var httpRes = new HttpClient(authRes);
        using var shellRes = new AppShellViewModel(new DoorkingApiClient(httpRes, resStore), resStore, authRes);
        await shellRes.InitializeAsync();
        await shellRes.HandleDeepLinkAsync(new Uri("doorking://approve?code=ABCD-EFGH"));
        Assert.Null(shellRes.PendingConsoleApproveCode);

        // 3. Staff session accepts console approve and raises ConsoleApproveRequested
        var staffStore = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: "tok"));
        using var authStaff = new DoorkingAuthHandler(staffStore, new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse(
            """{"loggedIn":true,"user":"admin","isResidentOnly":false,"gate":{"phoneNumber":"5550100","siteName":"G","role":"admin"}}""")));
        using var httpStaff = new HttpClient(authStaff);
        using var shellStaff = new AppShellViewModel(new DoorkingApiClient(httpStaff, staffStore), staffStore, authStaff);
        await shellStaff.InitializeAsync();

        string? eventCode = null;
        shellStaff.ConsoleApproveRequested += (_, code) => eventCode = code;
        await shellStaff.HandleDeepLinkAsync(new Uri("doorking://approve?code=wxyz1234"));
        Assert.Equal("WXYZ-1234", shellStaff.PendingConsoleApproveCode);
        Assert.Equal("WXYZ-1234", eventCode);
        shellStaff.ClearPendingConsoleApproveCode();
        eventCode = null;
        await shellStaff.HandleDeepLinkAsync(new Uri("doorking://approve"));
        Assert.Equal(string.Empty, shellStaff.PendingConsoleApproveCode);
        Assert.Equal(string.Empty, eventCode);
    }
}
