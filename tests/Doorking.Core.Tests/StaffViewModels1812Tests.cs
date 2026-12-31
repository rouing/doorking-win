using System.Net;
using System.Text.Json;
using Doorking.Core.Auth;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class StaffViewModels1812Tests
{
    private static GateInfoDto Create1812Gate(
        string phone = "5550112",
        string connType = ConnTypes.DksCellular,
        bool writesEnabled = false) =>
        new(
            phoneNumber: phone,
            siteName: "Test 1812 Gate",
            connType: connType,
            systemFamily: SystemFamilies.Series1812,
            boardInfo: new BoardInfoDto(1971, 14, "A"),
            openableRelays: [0, 1, 2, 3, 4, 5, 6, 7],
            capabilities: new GateCapabilities(
                liveRelays: connType is ConnTypes.DksCellular or ConnTypes.NetworkTcp,
                serverInitiated: connType is ConnTypes.DksCellular or ConnTypes.NetworkTcp or ConnTypes.ImServerModem,
                systemFamily: SystemFamilies.Series1812,
                maxRelays: 8,
                builtInRelays: 2,
                maxDirectorySlots: 100,
                imageSizeBytes: 6144,
                writesEnabled: writesEnabled,
                supportsTracker: false,
                supportsElevators: false,
                supportsApb: false,
                supportsAreaCodes: false,
                supportsDirDigits: false,
                supportsHiddenDirectory: false,
                supportsFlashCodes: true,
                supportsCallForward: true,
                supportsDnd: true,
                supportsBoardEmail: true,
                supportsDeviceTypes: true,
                supportsResidentTimeZones: true,
                entryCodeDigits: 5,
                allowedConnTypes: [ConnTypes.DksCellular, ConnTypes.ImServerModem, ConnTypes.NetworkTcp, ConnTypes.Rs232, ConnTypes.LocalSerial],
                supportsCards: false,
                supportsSecurityLevels: false,
                manualRelayRefreshOnly: connType == ConnTypes.NetworkTcp));

    private static (StaffGateViewModel Vm, IDisposable Cleanup) CreateStaffVm(
        Func<HttpRequestMessage, HttpResponseMessage> handler)
    {
        var store = new InMemorySessionStore(new SessionState("https://gate.example.com", "dks_test_token"));
        var stub = new StubHttpMessageHandler(handler);
        var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var sse = new GateSseClient(httpClient, store);
        var vm = new StaffGateViewModel(api, sse);
        return (vm, new CompositeDisposable(vm, httpClient, stub));
    }

    private static (ResidentPortalViewModel Vm, IDisposable Cleanup) CreatePortalVm(
        Func<HttpRequestMessage, HttpResponseMessage> handler)
    {
        var store = new InMemorySessionStore(new SessionState("https://gate.example.com", "dks_test_token"));
        var stub = new StubHttpMessageHandler(handler);
        var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var sse = new GateSseClient(httpClient, store);
        var vm = new ResidentPortalViewModel(api, sse);
        return (vm, new CompositeDisposable(vm, httpClient, stub));
    }

    [Fact]
    public async Task StaffGateViewModel_ToggleTrackerExpansion_NoOpsOn1812()
    {
        var calledPaths = new List<string>();
        var (vm, cleanup) = CreateStaffVm(req =>
        {
            calledPaths.Add($"{req.Method} {req.RequestUri!.AbsolutePath}");
            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });
        using var _ = cleanup;

        vm.GatePhone = "5550112";
        vm.ApplyGateConnection(Create1812Gate());

        await vm.ToggleTrackerExpansionAsync(1, enabled: true);
        await vm.ToggleTrackerExpansionAsync(2, enabled: true);

        Assert.Empty(calledPaths);
        Assert.False(vm.SupportsTracker);
        Assert.False(vm.IsTrackerEnabled);
    }

    [Fact]
    public async Task StaffGateViewModel_ToggleTrackerExpansion_OnlyPatchesTheSelectedSwitchAndRefreshesOpenability()
    {
        var calledPaths = new List<string>();
        string? prefsBody = null;
        var (vm, cleanup) = CreateStaffVm(req =>
        {
            calledPaths.Add($"{req.Method} {req.RequestUri!.AbsolutePath}");
            return req.RequestUri.AbsolutePath switch
            {
                "/api/gates/5550130/prefs" when req.Method == HttpMethod.Put =>
                    SavePrefs(req),
                "/api/gates" => StubHttpMessageHandler.JsonResponse("""{"gates":[{"phoneNumber":"5550130","openableRelays":[0,2,11]}]}"""),
                _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            };
        });
        using var _ = cleanup;

        vm.GatePhone = "5550130";
        vm.Resources.Prefs.AdoptRead(new GatePrefsDto { Revision = "rev-1", Tracker = new GateTrackerDto { Enabled = false, Tracker1 = false, Tracker2 = false } });
        vm.ApplyGateConnection(new GateInfoDto("5550130", "Series 30 Gate", connType: ConnTypes.DksCellular,
            systemFamily: SystemFamilies.Series30, capabilities: new GateCapabilities { SupportsTracker = true },
            openableRelays: [0, 1, 2]));

        await vm.ToggleTrackerExpansionAsync(1, enabled: true);

        Assert.Equal(["PUT /api/gates/5550130/prefs", "GET /api/gates/5550130/residents", "GET /api/gates"], calledPaths);
        Assert.Equal("""{"expectedRevision":"rev-1","tracker":{"tracker1":true}}""", prefsBody);
        Assert.Equal([0, 2, 11], vm.OpenableRelays);

        HttpResponseMessage SavePrefs(HttpRequestMessage request)
        {
            prefsBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return StubHttpMessageHandler.JsonResponse("""{"revision":"rev-2","tracker":{"enabled":true,"tracker1":true}}""");
        }
    }

    [Fact]
    public async Task StaffGateViewModel_ToggleTrackerExpansion_PreservesOpenableRelaysWhenRefreshFails()
    {
        var (vm, cleanup) = CreateStaffVm(req =>
            req.RequestUri!.AbsolutePath switch
            {
                "/api/gates/5550130/prefs" when req.Method == HttpMethod.Put =>
                    StubHttpMessageHandler.JsonResponse("""{"tracker":{"enabled":true,"tracker1":true}}"""),
                "/api/gates" => StubHttpMessageHandler.JsonResponse("""{"error":"transient"}""", HttpStatusCode.InternalServerError),
                _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            });
        using var _ = cleanup;

        vm.GatePhone = "5550130";
        vm.Resources.Prefs.AdoptRead(new GatePrefsDto { Revision = "rev-1" });
        vm.ApplyGateConnection(new GateInfoDto("5550130", "Series 30 Gate", connType: ConnTypes.DksCellular,
            systemFamily: SystemFamilies.Series30, capabilities: new GateCapabilities { SupportsTracker = true },
            openableRelays: [0, 1, 2]));

        await vm.ToggleTrackerExpansionAsync(1, enabled: true);

        Assert.Equal([0, 1, 2], vm.OpenableRelays);
        Assert.True(vm.Prefs?.Tracker?.Enabled);
        Assert.NotNull(vm.ErrorMessage);
    }

    [Fact]
    public async Task StaffGateViewModel_PulseRelay_RequiresServerOpenabilityAndReportsAlreadyOpen()
    {
        var calls = new List<string>();
        var (vm, cleanup) = CreateStaffVm(request =>
        {
            calls.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            return StubHttpMessageHandler.JsonResponse("""{"ok":true,"relay":1,"pulseSeconds":4,"alreadyOpen":true,"releaseAt":null}""");
        });
        using var _ = cleanup;

        vm.GatePhone = "5550112";
        vm.ApplyGateConnection(Create1812Gate() with { OpenableRelays = [1] });

        await vm.PulseRelayAsync(2);
        await vm.PulseRelayAsync(1);

        Assert.Equal("POST /api/gates/5550112/relays/1/pulse", Assert.Single(calls));
        Assert.Contains("already open", vm.BannerMessage);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task StaffGateViewModel_BulkSetSecurityLevel_NoOpsOn1812()
    {
        var bulkCalls = 0;
        var (vm, cleanup) = CreateStaffVm(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/residents/bulk", StringComparison.Ordinal))
            {
                bulkCalls++;
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });
        using var _ = cleanup;

        vm.GatePhone = "5550112";
        vm.ApplyGateConnection(Create1812Gate());

        var reply = await vm.BulkResidentsAsync("setSecurityLevel", ["01"], securityLevel: 2);
        Assert.Null(reply);
        Assert.Equal(0, bulkCalls);
        Assert.Equal("Security levels are not supported on this gate.", vm.ErrorMessage);
    }

    [Fact]
    public async Task StaffGateViewModel_Series1812LiveRelays_PulseAndCanPulse()
    {
        var calls = new List<string>();
        var (vm, cleanup) = CreateStaffVm(req =>
        {
            calls.Add($"{req.Method} {req.RequestUri!.AbsolutePath}");
            if (req.RequestUri.AbsolutePath == "/api/gates/5550112/relays")
            {
                return StubHttpMessageHandler.JsonResponse(
                    """{"relays":[{"relay":0,"name":"Main Gate","state":"OFF","code":"0"}]}""");
            }

            return StubHttpMessageHandler.JsonResponse(
                """{"ok":true,"relay":0,"pulseSeconds":4,"alreadyOpen":false,"releaseAt":null}""");
        });
        using var _ = cleanup;

        vm.GatePhone = "5550112";
        vm.ApplyGateConnection(Create1812Gate() with
        {
            OpenableRelays = [0],
            Capabilities = new GateCapabilities
            {
                SystemFamily = SystemFamilies.Series1812,
                LiveRelays = true,
                MaxRelays = 8,
            },
        });

        await vm.RefreshRelaysAsync();
        var relayItem = Assert.Single(vm.VisibleRelays);
        Assert.True(relayItem.CanPulse);

        await vm.PulseRelayAsync(0);
        Assert.Contains("POST /api/gates/5550112/relays/0/pulse", calls);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task StaffGateViewModel_ApplyGateConnection_ClearsRelayStateOnGateOrFamilyOrConnChange()
    {
        var (vm, cleanup) = CreateStaffVm(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/gates/5550112/relays" => StubHttpMessageHandler.JsonResponse("""
                {
                  "checkedAt": "2026-12-19T12:00:00Z",
                  "relays": [
                    { "relay": 0, "code": "0", "state": "Closed", "name": "Main" }
                  ],
                  "timers": [
                    { "relay": 0, "endsAt": "2026-12-19T12:30:00Z", "minutes": 30 }
                  ]
                }
                """),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });
        using var _ = cleanup;

        vm.GatePhone = "5550112";
        vm.ApplyGateConnection(Create1812Gate(connType: ConnTypes.DksCellular));
        await vm.RefreshRelaysAsync();
        Assert.NotEmpty(vm.VisibleRelays);
        Assert.NotEmpty(vm.RelayTimers);
        Assert.NotEmpty(vm.RelaysCheckedAt);

        // Changing connection type clears stale relay state even when live relays remain supported.
        vm.ApplyGateConnection(Create1812Gate(connType: ConnTypes.NetworkTcp));
        Assert.Empty(vm.Relays);
        Assert.Empty(vm.VisibleRelays);
        Assert.Empty(vm.RelayTimers);
        Assert.Equal(string.Empty, vm.RelaysCheckedAt);

        await vm.RefreshRelaysAsync();
        Assert.NotEmpty(vm.VisibleRelays);

        // Changing gate phone clears stale relay state.
        vm.ApplyGateConnection(Create1812Gate(phone: "5550199", connType: ConnTypes.NetworkTcp));
        Assert.Empty(vm.Relays);
        Assert.Empty(vm.VisibleRelays);
        Assert.Empty(vm.RelayTimers);
        Assert.Equal(string.Empty, vm.RelaysCheckedAt);

        vm.GatePhone = "5550199";
        await vm.RefreshRelaysAsync();
        Assert.Empty(vm.VisibleRelays);

        // Changing system family clears stale relay state.
        vm.GatePhone = "5550112";
        await vm.RefreshRelaysAsync();
        Assert.NotEmpty(vm.VisibleRelays);
        vm.ApplyGateConnection(new GateInfoDto("5550112", "Series 30 Gate", connType: ConnTypes.NetworkTcp));
        Assert.Empty(vm.Relays);
        Assert.Empty(vm.VisibleRelays);
        Assert.Empty(vm.RelayTimers);
        Assert.Equal(string.Empty, vm.RelaysCheckedAt);
    }

    [Fact]
    public void RelayDisplayItem_UnknownToolTip_NullWhenNotUnknown()
    {
        var normal = new RelayDisplayItem(0, "Main", "Closed", "0", false, "", isUnknown: false, unknownDetail: "stale");
        var unknown = new RelayDisplayItem(1, "Exp", Series1812Helper.UnknownRelayCommErrorLabel, "2", false, "", isUnknown: true, unknownDetail: Series1812Helper.UnknownRelayCommErrorDetail);

        Assert.Null(normal.UnknownToolTip);
        Assert.Equal(Series1812Helper.UnknownRelayCommErrorDetail, unknown.UnknownToolTip);
    }

    [Fact]
    public void Series1812ResidentHelper_HasDirCodeAnomaly_MatchesWebUiRule()
    {
        Assert.False(Series1812ResidentHelper.HasDirCodeAnomaly(new ResidentRowDto { SlotIndex = 0, DirCodeByte = 1 }));
        Assert.True(Series1812ResidentHelper.HasDirCodeAnomaly(new ResidentRowDto { SlotIndex = 0, DirCodeByte = 5 }));
        Assert.False(Series1812ResidentHelper.HasDirCodeAnomaly(new ResidentRowDto { SlotIndex = 50, DirCodeByte = 1, DeviceOnly = true }));
        Assert.False(Series1812ResidentHelper.HasDirCodeAnomaly(new ResidentRowDto { SlotIndex = 0 }));
    }

    [Fact]
    public async Task StaffGateViewModel_1812Relays_UseServerOpenabilityAndShowUnknownCommError()
    {
        var (vm, cleanup) = CreateStaffVm(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/gates/5550112/relays" => StubHttpMessageHandler.JsonResponse("""
                {
                  "checkedAt": "2026-12-19T12:00:00Z",
                  "relays": [
                    { "relay": 0, "code": "0", "state": "Closed", "name": "Main" },
                    { "relay": 1, "code": "1", "state": "Open", "name": "Side" },
                    { "relay": 2, "code": "2", "state": "Unknown", "name": "Exp 2" },
                    { "relay": 7, "code": "0", "state": "Closed", "name": "Exp 7" }
                  ],
                  "timers": []
                }
                """),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });
        using var _ = cleanup;

        vm.GatePhone = "5550112";
        vm.Prefs = new GatePrefsDto
        {
            Tracker = new GateTrackerDto { Enabled = true, Tracker1 = true, Tracker2 = true },
        };
        vm.ApplyGateConnection(Create1812Gate(connType: ConnTypes.NetworkTcp));

        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7], vm.GetOpenableRelays());
        Assert.False(vm.SupportsCards);
        Assert.False(vm.SupportsSecurityLevels);
        Assert.True(vm.IsManualRelayRefreshOnly);
        Assert.False(vm.ShouldAutoRefreshRelays);
        Assert.Equal(Series1812Helper.TcpEmailPauseNote, vm.RelayStatusModeNote);
        vm.Capabilities = vm.Capabilities with { ManualRelayRefreshOnly = false };
        Assert.False(vm.IsManualRelayRefreshOnly);
        Assert.True(vm.ShouldAutoRefreshRelays);
        vm.Capabilities = vm.Capabilities with { ManualRelayRefreshOnly = true };

        await vm.RefreshRelaysAsync();
        Assert.Equal(4, vm.VisibleRelays.Count);
        Assert.True(vm.VisibleRelays[0].CanPulse);
        Assert.True(vm.VisibleRelays[0].CanControl);
        Assert.True(vm.VisibleRelays[2].IsUnknown);
        Assert.False(vm.VisibleRelays[2].CanControl);
        Assert.False(vm.VisibleRelays[2].CanPulse);
        Assert.Equal(Series1812Helper.UnknownRelayCommErrorLabel, vm.VisibleRelays[2].State);
    }

    [Fact]
    public async Task StaffGateViewModel_WritesDisabledOn1812_BlocksConfirmSend()
    {
        var sendCalls = 0;
        var (vm, cleanup) = CreateStaffVm(req =>
        {
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/api/gates/5550112/send")
            {
                sendCalls++;
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });
        using var _ = cleanup;

        vm.GatePhone = "5550112";
        vm.ApplyGateConnection(Create1812Gate(writesEnabled: false));
        vm.SendPreview = new SendPreviewDto();

        Assert.False(vm.WritesEnabled);
        Assert.False(vm.CanConfirmSend);
        Assert.NotEmpty(vm.WritesDisabledNote);

        await vm.ConfirmSendAsync();
        Assert.Equal(0, sendCalls);
        Assert.Equal(vm.WritesDisabledNote, vm.ErrorMessage);
    }

    [Fact]
    public void ResidentEditRequest_JsonRoundTrip_Omits1812FieldsForSeries30()
    {
        var series30 = new ResidentEditRequest
        {
            DirectoryCode = "101",
            Name = "Alice",
            Type = "Resident",
            EntryCode = "4829",
        };
        var series30Json = JsonSerializer.Serialize(series30, DoorkingJsonContext.Default.ResidentEditRequest);
        Assert.DoesNotContain("slotIndex", series30Json);
        Assert.DoesNotContain("deviceOnly", series30Json);
        Assert.DoesNotContain("devType", series30Json);
        Assert.DoesNotContain("deviceNumber", series30Json);
        Assert.DoesNotContain("timeZones", series30Json);
        Assert.DoesNotContain("relayMode", series30Json);

        var series1812 = new ResidentEditRequest
        {
            DirectoryCode = "dev-51",
            SlotIndex = 50,
            DeviceOnly = true,
            Name = "Key Fob",
            DevType = "access_code",
            DeviceNumber = "04829",
            TimeZones = [1, 2],
            RelayMode = "hold",
        };
        var json1812 = JsonSerializer.Serialize(series1812, DoorkingJsonContext.Default.ResidentEditRequest);
        var decoded = JsonSerializer.Deserialize(json1812, DoorkingJsonContext.Default.ResidentEditRequest);
        Assert.NotNull(decoded);
        Assert.Equal(50, decoded!.SlotIndex);
        Assert.True(decoded.DeviceOnly);
        Assert.Equal("access_code", decoded.DevType);
        Assert.Equal("04829", decoded.DeviceNumber);
        Assert.Equal([1, 2], decoded.TimeZones);
        Assert.Equal("hold", decoded.RelayMode);
    }

    [Fact]
    public void Series1812ResidentHelper_ValidatesSlotsPhonesTimeZonesAndEntryCodes()
    {
        Assert.Equal("01", Series1812ResidentHelper.FormatSlotKey(0));
        Assert.Equal("50", Series1812ResidentHelper.FormatSlotKey(49));
        Assert.Equal("dev-51", Series1812ResidentHelper.FormatSlotKey(50));
        Assert.Equal("dev-100", Series1812ResidentHelper.FormatSlotKey(99));

        Assert.False(Series1812ResidentHelper.PhoneAllowedForSlot("23"));
        Assert.True(Series1812ResidentHelper.PhoneAllowedForSlot("24"));
        Assert.True(Series1812ResidentHelper.PhoneAllowedForSlot("50"));
        Assert.False(Series1812ResidentHelper.PhoneAllowedForSlot("dev-51"));

        Assert.NotNull(Series1812ResidentHelper.ValidatePhone("5550100", "10"));
        Assert.Null(Series1812ResidentHelper.ValidatePhone("(555)010-1234", "24"));

        Assert.NotNull(Series1812ResidentHelper.ValidateTimeZones([0, 1]));
        Assert.NotNull(Series1812ResidentHelper.ValidateTimeZones([1, 3]));
        Assert.Null(Series1812ResidentHelper.ValidateTimeZones([1, 2]));
        Assert.Equal([0], Series1812ResidentHelper.ToggleTimeZone([1, 2], 0));
        Assert.Equal([3], Series1812ResidentHelper.ToggleTimeZone([1, 2], 3));

    }

    [Fact]
    public async Task StaffGateViewModel_SuggestEntryCodeAsync_CallsServerEndpointAndDeserializesReply()
    {
        var requestedPath = string.Empty;
        var (vm, cleanup) = CreateStaffVm(req =>
        {
            requestedPath = req.RequestUri!.PathAndQuery;
            return StubHttpMessageHandler.JsonResponse("""{"code":"84729","codes":["84729","39104"],"digits":5}""");
        });
        using var _ = cleanup;

        vm.GatePhone = "5550112";
        var code = await vm.SuggestEntryCodeAsync();
        Assert.Equal("/api/gates/5550112/residents/suggest-code", requestedPath);
        Assert.Equal("84729", code);
    }

    [Fact]
    public void GateInfoDto_And_PortalGateRelaysDto_RoundTripNewFieldsThroughJsonContext()
    {
        const string gateJson = """
            {
              "phoneNumber": "5550112",
              "systemFamily": "series1812",
              "openableRelays": [0, 1, 2],
              "capabilities": {
                "systemFamily": "series1812",
                "supportsCards": false,
                "supportsSecurityLevels": false
              }
            }
            """;
        var gate = System.Text.Json.JsonSerializer.Deserialize(gateJson, DoorkingJsonContext.Default.GateInfoDto);
        Assert.NotNull(gate);
        Assert.Equal([0, 1, 2], gate.OpenableRelays);
        Assert.NotNull(gate.Capabilities);
        Assert.False(gate.Capabilities.SupportsCards);
        Assert.False(gate.Capabilities.SupportsSecurityLevels);

        const string portalJson = """
            {
              "phone": "5550112",
              "siteName": "North Gate",
              "systemFamily": "series1812",
              "connType": "network_tcp",
              "relays": []
            }
            """;
        var portal = System.Text.Json.JsonSerializer.Deserialize(portalJson, DoorkingJsonContext.Default.PortalGateRelaysDto);
        Assert.NotNull(portal);
        Assert.Equal("series1812", portal.SystemFamily);
        Assert.Equal("network_tcp", portal.ConnType);

        var suggest = System.Text.Json.JsonSerializer.Deserialize(
            """{"code":"4829","codes":["4829"],"digits":4}""",
            DoorkingJsonContext.Default.SuggestCodeReply);
        Assert.NotNull(suggest);
        Assert.Equal("4829", suggest.Code);
        Assert.Equal(["4829"], suggest.Codes);
        Assert.Equal(4, suggest.Digits);
    }

    [Fact]
    public async Task ResidentPortalViewModel_1812_HidesVisibility_BoundsRelays_Surfaces409()
    {
        var visibilityCalls = 0;
        var (vm, cleanup) = CreatePortalVm(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/visibility", StringComparison.Ordinal))
            {
                visibilityCalls++;
                return StubHttpMessageHandler.JsonResponse("""{"hidden":true}""");
            }

            if (path.EndsWith("/reroll-code", StringComparison.Ordinal))
            {
                return StubHttpMessageHandler.JsonResponse(
                    """{"error":"Cannot re-roll: this slot holds a card, not an access code."}""",
                    HttpStatusCode.Conflict);
            }

            if (path == "/api/portal/gates/5550112/me")
            {
                return StubHttpMessageHandler.JsonResponse("""
                    {
                      "gate": {
                        "phoneNumber": "5550112",
                        "siteName": "Portal 1812",
                        "connType": "dks_cellular",
                        "systemFamily": "series1812",
                        "capabilities": {
                          "liveRelays": true,
                          "maxRelays": 8,
                          "supportsHiddenDirectory": false,
                          "entryCodeDigits": 5
                        }
                      },
                      "unit": { "directoryCode": "24", "name": "Unit 24", "entryCode": "48291" },
                      "portal": {
                        "enabled": true,
                        "buzzEnabled": true,
                        "buzzRelayLabels": [
                          { "relay": 0, "name": "Main" },
                          { "relay": 7, "name": "Back" },
                          { "relay": 8, "name": "OutOfRange" }
                        ]
                      }
                    }
                    """);
            }

            return StubHttpMessageHandler.JsonResponse("""{"available":true,"liveRelaysSupported":true}""");
        });
        using var _ = cleanup;

        await vm.LoadAsync("5550112");
        Assert.False(vm.SupportsHiddenDirectory);
        Assert.Equal(5, vm.EntryCodeDigits);
        Assert.Equal([0, 7], vm.Relays.Select(r => r.Relay).ToArray());

        await vm.SetDirectoryHiddenAsync(true);
        Assert.Equal(0, visibilityCalls);

        await vm.RerollCodeAsync();
        Assert.Contains("access code", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class CompositeDisposable(params IDisposable[] items) : IDisposable
    {
        public void Dispose()
        {
            foreach (var item in items)
            {
                item.Dispose();
            }
        }
    }
}
