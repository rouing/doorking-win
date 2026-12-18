using System.Net;
using System.Text;
using Doorking.Core.Auth;
using Doorking.Core.Bridge;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Microsoft.Extensions.DependencyInjection;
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
    public void AddDoorkingCore_RegistersBridgeAdminLockRegistrySingletonAndBridgeAdminViewModel()
    {
        var services = new ServiceCollection();
        services.AddDoorkingCore();

        using var provider = services.BuildServiceProvider();
        var lock1 = provider.GetRequiredService<BridgeAdminLockRegistry>();
        var lock2 = provider.GetRequiredService<BridgeAdminLockRegistry>();
        Assert.Same(lock1, lock2);

        using var vm1 = provider.GetRequiredService<BridgeAdminViewModel>();
        using var vm2 = provider.GetRequiredService<BridgeAdminViewModel>();
        Assert.NotNull(vm1);
        Assert.NotSame(vm1, vm2);
    }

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
                    return StubHttpMessageHandler.JsonResponse("""{"hostname":"bridge-1","netMode":"dhcp","ip":"","mask":"","gw":"","dns":"","serverUrl":"wss://gate.example.com/api/bridge/v1","configured":true}""");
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
                    resp.Headers.TryAddWithoutValidation("X-Bridge-Sha256", "deadbeef");
                    resp.Content.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("attachment") { FileName = "dks-bridge-p4-eth-v1.20.1.bin" };
                    return resp;
                }
                case ("GET", "/api/gates/5550100/bridges/ota/releases/r1/bin"):
                {
                    var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([5, 6, 7]) };
                    resp.Headers.TryAddWithoutValidation("X-Bridge-Version", "1.20.1");
                    resp.Headers.TryAddWithoutValidation("X-Bridge-Variant", "p4-eth");
                    resp.Headers.TryAddWithoutValidation("X-Bridge-Sha256", "cafebabe");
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
        Assert.Equal("deadbeef", appSha);
        Assert.Equal("dks-bridge-p4-eth-v1.20.1.bin", appFile);

        var relBin = await api.DownloadBridgeOtaReleaseBinaryAsync("5550100", "r1");
        Assert.Equal("cafebabe", relBin.Sha256);

        var authInfo = await api.GetBridgeConsoleAuthAsync("ABCD-EFGH");
        Assert.False(authInfo.Linked);
        var approved = await api.ApproveBridgeConsoleAuthAsync("ABCD-EFGH", new BridgeConsoleAuthApproveRequest { Approve = true, GatePhone = "5550100" });
        Assert.True(approved.Claimed);
        Assert.NotEmpty(stub.Requests);
    }

    [Fact]
    public async Task BridgeAdminViewModel_IsDecoupledFromSystemSettingsBusyAndDoesNotStarveServerPolling()
    {
        var timeout = TimeSpan.FromSeconds(10);
        var (api, _) = CreateApi(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/gates/5550100/bridges/0123456789abcdef/status" => StubHttpMessageHandler.JsonResponse("""
                {"firmware":"1.20.1","idf":"v6.1.1","boardVariant":"p4-eth","chipRev":"v3.2","keySource":"ecdsa_efuse",
                 "features":["admin","device_admin","e220_config"],"uptimeS":5,"resetReason":"power_on",
                 "heap":{"internalFree":1,"internalMinFree":1,"psramFree":1},
                 "network":{"link":"ethernet","ethLinkUp":true,"ipv4Mode":"dhcp","ipv4":"10.0.0.2","gateway":"10.0.0.1","dns":"1.1.1.1"},
                 "server":{"url":"wss://gate.example.com/api/bridge/v1","state":"connected"},
                 "serial":{"ready":true,"baud":19200,"usbVid":"10c4","usbPid":"ea60","rxBytes":0,"txBytes":0,"dropped":0},
                 "radio":{"state":"ok","profileVerified":true},"config":{"configured":true,"linked":true,"lastChange":"none"},
                 "clock":{"floorSet":true}}
                """),
            "/api/gates/5550100/bridges/0123456789abcdef/ota/status" => StubHttpMessageHandler.JsonResponse(
                """{"ota":{"deviceId":"0123456789abcdef","state":"succeeded","version":"1.20.1"}}"""),
            "/api/gates/5550100/bridges/0123456789abcdef/audit" => StubHttpMessageHandler.JsonResponse(
                """{"entries":[{"id":1,"deviceId":"0123456789abcdef","action":"ota_start","createdAt":"t"}],"nextBefore":null}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var lockRegistry = new BridgeAdminLockRegistry();
        var sysVm = new SystemSettingsViewModel(api) { GatePhone = "5550100", BridgeBusy = true };
        using var adminVm = new BridgeAdminViewModel(api, lockRegistry) { OtaPollInterval = TimeSpan.FromMilliseconds(1) };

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
        });
        await held.Task.WaitAsync(timeout);

        var audit = await adminVm.LoadAuditAsync().WaitAsync(timeout);
        Assert.NotNull(audit);
        Assert.Single(adminVm.AuditEvents);

        // ota/status is server-only and is answered while the lock is held. A terminal "succeeded"
        // then refreshes bridge status over the WS, which correctly waits for the lock.
        var pollTask = adminVm.PollOtaStatusAsync();
        Assert.True(SpinWait.SpinUntil(() => adminVm.OtaStatus is not null, timeout));
        Assert.Equal("succeeded", adminVm.OtaStatus!.State);
        Assert.False(pollTask.IsCompleted);

        holdGate.SetResult();
        await lockHolder.WaitAsync(timeout);
        var ota = await pollTask.WaitAsync(timeout);
        Assert.NotNull(ota);
        Assert.Equal("succeeded", ota.State);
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
                    {"firmware":"1.20.1","idf":"v6.1.1","boardVariant":"p4-eth","chipRev":"v3.2","keySource":"ecdsa_efuse",
                     "features":["admin","e220_config"],"uptimeS":5,"resetReason":"power_on",
                     "heap":{"internalFree":1,"internalMinFree":1,"psramFree":1},
                     "network":{"link":"ethernet","ethLinkUp":true,"ipv4Mode":"dhcp","ipv4":"10.0.0.2","gateway":"10.0.0.1","dns":"1.1.1.1"},
                     "server":{"url":"wss://gate.example.com/api/bridge/v1","state":"connected"},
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
            TrialPollInterval = TimeSpan.FromMilliseconds(1),
            MaxTrialPolls = 4,
            OtaPollInterval = TimeSpan.FromMilliseconds(1),
            MaxReconnectPolls = 5,
        };
        vm.Initialize("5550100", MakeBridge(firmware: "1.20.0"), initialTab: BridgeAdminTab.Radio);

        // When status has serial.ready=false, opening Radio switches back to Status and never calls GET .../radio
        await vm.SelectTabAsync(BridgeAdminTab.Radio);
        Assert.Equal(BridgeAdminTab.Status, vm.SelectedTab);
        Assert.DoesNotContain(requestedPaths, p => p.EndsWith("/radio", StringComparison.Ordinal));

        // Bounded trial polling stops at MaxTrialPolls
        var trial = await vm.PollConfigTrialAsync();
        Assert.Equal("pending", trial!.Status);
        Assert.Equal(4, trialPollCount);

        // Bounded reconnect polling succeeds as soon as bridge reports Online && Firmware == 1.20.1
        var reconnected = await vm.PollPostOtaReconnectAsync("v1.20.1");
        Assert.True(reconnected);
        Assert.Equal(3, reconnectPollCount);
        Assert.False(vm.IsReconnectingAfterOta);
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

        var vm = new SystemSettingsViewModel(api)
        {
            GatePhone = "5550100",
            Transports = new TransportsInfo { BridgeEnabled = true },
        };
        await vm.LoadBridgesAsync();
        Assert.Single(vm.Bridges);
        Assert.True(vm.Bridges[0].HasUpdate);
        Assert.False(vm.Bridges[0].Bridge.SerialReady);

        // In-place status patch updates row & SelectedBridge without issuing a GET .../bridges reload
        var countBeforePatch = stub.Requests.Count;
        vm.SelectBridge(vm.Bridges[0].Bridge);
        vm.PatchBridgeFromStatus("0123456789abcdef", serialReady: true, firmware: "1.20.1");
        Assert.Equal(countBeforePatch, stub.Requests.Count);
        Assert.True(vm.Bridges[0].Bridge.SerialReady);
        Assert.Equal("1.20.1", vm.Bridges[0].Bridge.Firmware);
        Assert.False(vm.Bridges[0].HasUpdate);

        // Reset firmware back to 1.20.0 so OneClickUpdateBridgeAsync imports + starts OTA
        vm.PatchBridgeFromStatus("0123456789abcdef", serialReady: true, firmware: "1.20.0");
        var started = await vm.OneClickUpdateBridgeAsync(vm.Bridges[0].Bridge);
        Assert.True(started);
        Assert.Equal("downloading", vm.BridgeOta?.State);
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
    }
}
