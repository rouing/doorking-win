using System.Net;
using System.Text.Json;
using Doorking.Core.Auth;
using Doorking.Core.Bridge;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class SettingsViewModels1812Tests
{
    private static DoorkingApiClient CreateApi(Func<HttpRequestMessage, HttpResponseMessage> handler)
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_test_token"));
        var stub = new StubHttpMessageHandler(handler);
        var httpClient = new HttpClient(stub);
        return new DoorkingApiClient(httpClient, store);
    }

    [Fact]
    public void GatePickerViewModel_NormalizeAddGateRequest_SetsFamilyAndDefaultNetPort()
    {
        var series1812 = GatePickerViewModel.NormalizeAddGateRequest(new AddGateRequest(
            phoneNumber: "5550100",
            masterCode: "1234",
            dksUser: null,
            dksPassword: null,
            connType: ConnTypes.NetworkTcp,
            netHost: "192.0.2.10",
            netPort: null,
            systemFamily: SystemFamilies.Series1812));

        Assert.Equal(SystemFamilies.Series1812, series1812.SystemFamily);
        Assert.Equal(Series1812Helper.Series1812DefaultNetPort, series1812.NetPort);

        var series30 = GatePickerViewModel.NormalizeAddGateRequest(new AddGateRequest(
            phoneNumber: "5550101",
            masterCode: "1234",
            dksUser: null,
            dksPassword: null,
            connType: ConnTypes.NetworkTcp,
            netHost: "192.0.2.11",
            netPort: null,
            systemFamily: SystemFamilies.Series30));

        Assert.Equal(SystemFamilies.Series30, series30.SystemFamily);
        Assert.Equal(ConnTypeHelper.DefaultNetPort, series30.NetPort);
    }

    [Fact]
    public async Task GatePickerViewModel_GetAddGateValidationError_RejectsDisallowedConnTypesFor1812()
    {
        var api = CreateApi(req => req.RequestUri!.Query.Contains("series1812", StringComparison.Ordinal)
            ? StubHttpMessageHandler.JsonResponse("""{"connType":"dks_cellular","capabilities":{"systemFamily":"series1812","allowedConnTypes":["dks_cellular","im_server_modem","network_tcp","rs232","local_serial"]}}""")
            : StubHttpMessageHandler.JsonResponse("""{"connType":"dks_cellular","capabilities":{"systemFamily":"series30","allowedConnTypes":["dks_cellular","dks_data_ip","network_tcp"]}}"""));
        var store = new InMemorySessionStore(new SessionState("https://gate.example.com", "dks_test_token"));
        var vm = new GatePickerViewModel(api, store)
        {
            Transports = new TransportsInfo { NetworkEnabled = true, SerialEnabled = true, BridgeEnabled = true },
        };

        await vm.FetchAddGateCapabilitiesAsync(SystemFamilies.Series1812);
        var disallowed = new AddGateRequest(
            phoneNumber: "5550100",
            masterCode: "1234",
            dksUser: "user",
            dksPassword: "secret",
            connType: ConnTypes.DksDataIp,
            systemFamily: SystemFamilies.Series1812);

        var error = vm.GetAddGateValidationError(disallowed);
        Assert.NotNull(error);
        Assert.Contains("1812", error, StringComparison.OrdinalIgnoreCase);

        var allowed = new AddGateRequest(
            phoneNumber: "5550100",
            masterCode: "1234",
            dksUser: null,
            dksPassword: null,
            connType: ConnTypes.NetworkTcp,
            netHost: "192.0.2.10",
            netPort: 1500,
            systemFamily: SystemFamilies.Series1812);

        Assert.Null(vm.GetAddGateValidationError(allowed));

        // Series-30 DKS Data over IP remains allowed when server capabilities include it.
        await vm.FetchAddGateCapabilitiesAsync(SystemFamilies.Series30);
        var series30DataIp = disallowed with { SystemFamily = SystemFamilies.Series30 };
        Assert.Null(vm.GetAddGateValidationError(series30DataIp));
    }

    [Fact]
    public void GatePickerItem_ExposesFamilyBadgeAndBoardSummary()
    {
        var gate1812 = new GateInfoDto
        {
            PhoneNumber = "5550100",
            SiteName = "North Gate",
            Role = "admin",
            SystemFamily = SystemFamilies.Series1812,
            BoardInfo = new BoardInfoDto(boardId: 1812, fwRev: 12, compatSuffix: "P"),
        };
        var item1812 = new GatePickerItem(gate1812, "https://gate.example.com");
        Assert.True(item1812.IsSeries1812);
        Assert.Equal("Series 1812", item1812.FamilyBadgeText);
        Assert.Equal(Series1812Helper.FormatBoardSummary(gate1812.BoardInfo), item1812.BoardSummaryText);

        var gate30 = new GateInfoDto
        {
            PhoneNumber = "5550101",
            SiteName = "Main Gate",
            Role = "admin",
            SystemFamily = SystemFamilies.Series30,
        };
        var item30 = new GatePickerItem(gate30, "https://gate.example.com");
        Assert.False(item30.IsSeries1812);
        Assert.Equal(string.Empty, item30.FamilyBadgeText);
        Assert.Equal(string.Empty, item30.BoardSummaryText);
    }

    [Fact]
    public async Task BoardSettingsViewModel_SaveRelayLabelsAsync_On1812_SendsOnlyChangedKeysToSaveSettingsAndReloadsPrefs()
    {
        var calls = new List<(HttpMethod Method, string Path, string Body)>();
        var api = CreateApi(req =>
        {
            var body = req.Content is null ? string.Empty : req.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            calls.Add((req.Method, req.RequestUri!.AbsolutePath, body));

            if (req.RequestUri.AbsolutePath == "/api/gates/5550100/settings" && req.Method == HttpMethod.Put)
            {
                return StubHttpMessageHandler.JsonResponse("""{"changedBlocks":[1]}""");
            }

            if (req.RequestUri.AbsolutePath == "/api/gates/5550100/prefs" && req.Method == HttpMethod.Get)
            {
                return StubHttpMessageHandler.JsonResponse("""{"relayLabels":{"0":"Front Gate Long"}}""");
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""", HttpStatusCode.InternalServerError);
        });

        var vm = new BoardSettingsViewModel(api)
        {
            GatePhone = "5550100",
            SystemFamily = SystemFamilies.Series1812,
            Capabilities = new GateCapabilities { MaxRelays = 8, WritesEnabled = true },
            Prefs = new GatePrefsDto
            {
                RelayLabels = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["0"] = "Front",
                    ["1"] = "Side Gate",
                    ["2"] = "Unchanged",
                },
            },
        };

        vm.SettingsResource.AdoptRead(new SettingsReply { Revision = "srev-1", SystemFamily = SystemFamilies.Series1812 });

        // Unchanged labels produce zero API calls.
        await vm.SaveRelayLabelsAsync(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["0"] = "Front",
            ["1"] = "Side Gate",
            ["2"] = "Unchanged",
        });
        Assert.Empty(calls);

        // Changed relay 0 (clamped to 15 chars) and cleared relay 1 ('') send ONLY relay0Name and relay1Name via PUT /settings.
        await vm.SaveRelayLabelsAsync(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["0"] = "Front Gate Long Name Over Limit",
            ["1"] = "   ",
            ["2"] = "Unchanged",
        });

        Assert.Equal(3, calls.Count);
        Assert.Equal(HttpMethod.Put, calls[0].Method);
        Assert.Equal("/api/gates/5550100/settings", calls[0].Path);

        using var doc = JsonDocument.Parse(calls[0].Body);
        var values = doc.RootElement.TryGetProperty("values", out var v) ? v : doc.RootElement;
        Assert.Equal("Front Gate Long", values.GetProperty("relay0Name").GetString());
        Assert.Equal(string.Empty, values.GetProperty("relay1Name").GetString());
        Assert.False(values.TryGetProperty("relay2Name", out _));

        // Follow-up calls reload GET /prefs then GET /settings (so Settings.Revision advances), never PUT /prefs.
        Assert.Equal(HttpMethod.Get, calls[1].Method);
        Assert.Equal("/api/gates/5550100/prefs", calls[1].Path);
        Assert.Equal(HttpMethod.Get, calls[2].Method);
        Assert.Equal("/api/gates/5550100/settings", calls[2].Path);
        Assert.DoesNotContain(calls, c => c.Method == HttpMethod.Put && c.Path.EndsWith("/prefs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BoardSettingsViewModel_SaveRelayLabelsAsync_OnlyPatchesChangedAndClearedLabels()
    {
        var calls = new List<(HttpMethod Method, string Path, string Body)>();
        var api = CreateApi(req =>
        {
            calls.Add((req.Method, req.RequestUri!.AbsolutePath, req.Content!.ReadAsStringAsync().GetAwaiter().GetResult()));
            return StubHttpMessageHandler.JsonResponse("""{"revision":"rev-2","relayLabels":{"0":"Main"}}""");
        });

        var vm = new BoardSettingsViewModel(api)
        {
            GatePhone = "5550101",
            SystemFamily = SystemFamilies.Series30,
        };
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-1",
            AdminPhone = "5550199",
            RelayLabels = new() { ["1"] = "Clear me", ["2"] = "Keep me" },
        });

        await vm.SaveRelayLabelsAsync(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["0"] = "Main",
            ["2"] = "Keep me",
        });

        var call = Assert.Single(calls);
        Assert.Equal(HttpMethod.Put, call.Method);
        Assert.Equal("/api/gates/5550101/prefs", call.Path);
        using var body = JsonDocument.Parse(call.Body);
        Assert.Equal("rev-1", body.RootElement.GetProperty("expectedRevision").GetString());
        var labels = body.RootElement.GetProperty("relayLabels");
        Assert.Equal("Main", labels.GetProperty("0").GetString());
        Assert.Equal(string.Empty, labels.GetProperty("1").GetString());
        Assert.False(labels.TryGetProperty("2", out _));
    }

    [Fact]
    public async Task SystemSettingsViewModel_Exposes1812PropertiesAndGuardsGateConfigAndTracker()
    {
        var called = false;
        var api = CreateApi(_ =>
        {
            called = true;
            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });

        var vm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
            GateLogin = new GateLoginDto
            {
                ConnType = ConnTypes.NetworkTcp,
                SystemFamily = SystemFamilies.Series1812,
                BoardInfo = new BoardInfoDto(boardId: 1812, fwRev: 5)
                {
                    Notices = [new BoardNoticeDto("warning", "fixture_notice", "A server-supplied notice.")],
                },
                Capabilities = new GateCapabilities(
                    systemFamily: SystemFamilies.Series1812,
                    maxRelays: 8,
                    supportsHiddenDirectory: false),
            },
        };

        Assert.True(vm.IsSeries1812);
        Assert.False(vm.SupportsHiddenDirectory);
        Assert.Equal(8, vm.MaxRelays);
        Assert.NotEmpty(vm.BoardSummaryText);
        Assert.Equal("A server-supplied notice.", vm.BoardFirmwareNoticeText);

        vm.SetGateConfigField("siteName", "Ignored");
        await vm.SaveGateConfigEditsAsync();
        await vm.SaveTrackerEnabledAsync(true);
        Assert.False(called);

        // Even when Capabilities is null, SupportsHiddenDirectory stays false on 1812 (G-10).
        vm.GateLogin = new GateLoginDto
        {
            ConnType = ConnTypes.NetworkTcp,
            SystemFamily = SystemFamilies.Series1812,
            Capabilities = null,
        };
        Assert.False(vm.SupportsHiddenDirectory);
    }

    [Fact]
    public void BoardSettingsViewModel_ApplyGateCapabilities_EmptyRestrictedClearsStateAndDisablesWrites()
    {
        var api = CreateApi(_ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""));
        var vm = new BoardSettingsViewModel(api);

        vm.ApplyGateCapabilities(
            new GateCapabilities(systemFamily: SystemFamilies.Series1812, writesEnabled: true),
            new BoardInfoDto(boardId: 1812, fwRev: 5),
            openableRelays: [0, 1],
            gatePhone: "5550100");
        Assert.True(vm.IsSeries1812);
        Assert.True(vm.WritesEnabled);
        Assert.NotNull(vm.BoardInfo);
        Assert.Equal([0, 1], vm.OpenableRelays);

        // Mirrors StaffShellPage clearing active gate: EmptyRestricted with no gatePhone/boardInfo resets stale state.
        vm.ApplyGateCapabilities(GateCapabilities.EmptyRestricted, boardInfo: null, openableRelays: null, gatePhone: null);
        Assert.False(vm.IsSeries1812);
        Assert.Empty(vm.SystemFamily);
        Assert.False(vm.WritesEnabled);
        Assert.Null(vm.BoardInfo);
        Assert.Empty(vm.OpenableRelays);

        // Distinct empty-family restricted instance also resets stale state when no gate is active.
        vm.ApplyGateCapabilities(
            new GateCapabilities(systemFamily: SystemFamilies.Series1812, writesEnabled: false),
            new BoardInfoDto(boardId: 1812, fwRev: 5));
        Assert.True(vm.IsSeries1812);
        vm.ApplyGateCapabilities(new GateCapabilities());
        Assert.False(vm.IsSeries1812);
        Assert.Empty(vm.SystemFamily);
        Assert.Null(vm.BoardInfo);

        // Switching to a different gate with non-null capabilities and no BoardInfo clears stale BoardInfo.
        var gate1812Caps = new GateCapabilities(systemFamily: SystemFamilies.Series1812, writesEnabled: true);
        vm.ApplyGateCapabilities(gate1812Caps, new BoardInfoDto(boardId: 1812, fwRev: 5), gatePhone: "5550100");
        Assert.NotNull(vm.BoardInfo);

        vm.ApplyGateCapabilities(new GateCapabilities(systemFamily: SystemFamilies.Series30, writesEnabled: true), boardInfo: null);
        Assert.Null(vm.BoardInfo);

        // Switching to another gate phone with empty SystemFamily clears stale SystemFamily and BoardInfo.
        vm.ApplyGateCapabilities(gate1812Caps, new BoardInfoDto(boardId: 1812, fwRev: 5), gatePhone: "5550100");
        vm.ApplyGateCapabilities(GateCapabilities.EmptyRestricted, boardInfo: null, gatePhone: "5550200");
        Assert.Empty(vm.SystemFamily);
        Assert.Null(vm.BoardInfo);
    }

    [Fact]
    public async Task BoardSettingsViewModel_SaveDraftsAsync_On1812_RaisesPrefsUpdated()
    {
        var api = CreateApi(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Put && path.EndsWith("/settings", StringComparison.Ordinal))
            {
                return StubHttpMessageHandler.JsonResponse("""{"changedBlocks":[1]}""");
            }

            if (path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return StubHttpMessageHandler.JsonResponse("""{"relayLabels":{"0":"East Gate"}}""");
            }

            if (path.EndsWith("/settings", StringComparison.Ordinal))
            {
                return StubHttpMessageHandler.JsonResponse("""{"revision":"srev-1","systemFamily":"series1812","fields":[{"key":"relay0Name","group":"Relays","name":"Relay 1 Name","kind":"text","value":"Main Gate","editable":true}]}""");
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });

        var vm = new BoardSettingsViewModel(api)
        {
            GatePhone = "5550100",
            SystemFamily = SystemFamilies.Series1812,
        };
        await vm.LoadAsync("5550100");

        GatePrefsDto? updatedPrefs = null;
        vm.PrefsResource.BaselineChanged += change => updatedPrefs = change.Data;

        vm.SetDraftValue("relay0Name", "East Gate");
        var reply = await vm.SaveDraftsAsync();

        Assert.NotNull(reply);
        Assert.NotNull(updatedPrefs);
        Assert.Equal("East Gate", updatedPrefs.RelayLabels["0"]);
    }

    [Fact]
    public async Task BoardSettingsViewModel_SaveRelayLabelsAsync_On1812_WorksWhenWritesDisabled()
    {
        var calls = new List<(HttpMethod Method, string Path)>();
        var api = CreateApi(req =>
        {
            calls.Add((req.Method, req.RequestUri!.AbsolutePath));
            return req.Method == HttpMethod.Put
                ? StubHttpMessageHandler.JsonResponse("""{"changedBlocks":[1]}""")
                : StubHttpMessageHandler.JsonResponse("""{"relayLabels":{"0":"North"}}""");
        });

        var vm = new BoardSettingsViewModel(api)
        {
            GatePhone = "5550100",
            SystemFamily = SystemFamilies.Series1812,
            Capabilities = new GateCapabilities { MaxRelays = 8, WritesEnabled = false },
            Prefs = new GatePrefsDto(),
        };

        vm.SettingsResource.AdoptRead(new SettingsReply { Revision = "srev-1", SystemFamily = SystemFamilies.Series1812 });
        await vm.SaveRelayLabelsAsync(new Dictionary<string, string>(StringComparer.Ordinal) { ["0"] = "North" });

        Assert.Equal(3, calls.Count);
        Assert.Equal(HttpMethod.Put, calls[0].Method);
        Assert.Equal("/api/gates/5550100/settings", calls[0].Path);
        Assert.Equal(HttpMethod.Get, calls[1].Method);
        Assert.Equal("/api/gates/5550100/prefs", calls[1].Path);
        Assert.Equal(HttpMethod.Get, calls[2].Method);
        Assert.Equal("/api/gates/5550100/settings", calls[2].Path);
    }

    [Fact]
    public async Task BoardSettingsViewModel_StripsMaskedSecretsAndBlocksInvalidSchemaDrafts()
    {
        var putCalled = false;
        var api = CreateApi(req =>
        {
            if (req.Method == HttpMethod.Put)
            {
                putCalled = true;
                return StubHttpMessageHandler.JsonResponse("""{"changedBlocks":[1]}""");
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });

        var vm = new BoardSettingsViewModel(api)
        {
            GatePhone = "5550100",
            SystemFamily = SystemFamilies.Series1812,
        };
        vm.AllFields.Add(new GateSettingRowDto
        {
            Key = "masterCode",
            Group = "General",
            Name = "Master Code",
            Value = "\u2022\u2022\u2022\u2022",
            Editable = true,
            Secret = true,
        });
        vm.AllFields.Add(new GateSettingRowDto
        {
            Key = "smtpPort",
            Group = "Board Email",
            Name = "SMTP Port",
            Kind = "number",
            Min = 1,
            Max = 65535,
            Value = "587",
            Editable = true,
        });

        vm.SetDraftValue("masterCode", "\u2022\u2022\u2022\u2022");
        Assert.Equal(0, vm.PendingDraftCount);

        vm.SetDraftValue("smtpPort", "70000");
        Assert.Equal(1, vm.PendingDraftCount);
        var reply = await vm.SaveDraftsAsync();
        Assert.Null(reply);
        Assert.False(putCalled);
        Assert.NotNull(vm.ErrorMessage);
    }

    [Fact]
    public void SettingValue1812_MatchesWebUiTestVectors()
    {
        // bool
        Assert.Equal("Yes", SettingValue1812.FormatBool(true));
        Assert.Equal("No", SettingValue1812.FormatBool(false));
        Assert.True(SettingValue1812.ParseBool("Yes"));
        Assert.True(SettingValue1812.ParseBool("yes"));
        Assert.False(SettingValue1812.ParseBool("No"));

        // timeRange
        Assert.Equal(("08:30", "17:45"), SettingValue1812.ParseTimeRange("08:30-17:45"));
        Assert.Equal("08:30-17:45", SettingValue1812.FormatTimeRange("08:30", "17:45"));
        Assert.Equal(string.Empty, SettingValue1812.FormatTimeRange("", ""));
        Assert.Null(SettingValue1812.ValidateTimeRange(""));
        Assert.Null(SettingValue1812.ValidateTimeRange("00:00-23:59"));
        Assert.NotNull(SettingValue1812.ValidateTimeRange("08:30-"));
        Assert.NotNull(SettingValue1812.ValidateTimeRange("24:00-25:00"));

        // dayMask
        Assert.Equal([false, true, true, true, true, true, false], SettingValue1812.ParseDayMask("-MTWTF-"));
        Assert.Equal("S-----S", SettingValue1812.FormatDayMask([true, false, false, false, false, false, true]));
        Assert.Equal("SMTWTF-", SettingValue1812.ToggleDayMask("-MTWTF-", 0));
        Assert.Equal("SMT-TF-", SettingValue1812.ToggleDayMask("SMTWTF-", 3));
        Assert.Null(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "dayMask", Editable = true }, "-MTWTF-"));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "dayMask", Editable = true }, "XMTWTF-"));

        // relayMask
        Assert.Equal([0, 2, 5], SettingValue1812.ParseRelayMask("5,0,2"));
        Assert.Equal("0,2,5", SettingValue1812.FormatRelayMask([5, 2, 0, 2]));
        Assert.Equal(string.Empty, SettingValue1812.FormatRelayMask([]));
        Assert.Equal("0,2,5", SettingValue1812.ToggleRelayMask("0,5", 2));
        Assert.Equal("0,5", SettingValue1812.ToggleRelayMask("0,2,5", 2));
        Assert.Null(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "relayMask", Editable = true }, "0,2,5", 8));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "relayMask", Editable = true }, "0,8", 8));

        // date
        Assert.Null(SettingValue1812.ValidateDate(""));
        Assert.Null(SettingValue1812.ValidateDate("07-04"));
        Assert.Null(SettingValue1812.ValidateDate("02-29"));
        Assert.NotNull(SettingValue1812.ValidateDate("02-30"));
        Assert.NotNull(SettingValue1812.ValidateDate("13-01"));
        Assert.NotNull(SettingValue1812.ValidateDate("7/4"));

        // time, monthDay, bitMask, floorMask
        Assert.Null(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "time", Editable = true }, ""));
        Assert.Null(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "time", Editable = true }, "8:05"));
        Assert.Null(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "time", Editable = true }, "23:59"));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "time", Editable = true }, "24:00"));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "time", Editable = true }, "12:60"));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "time", Editable = true }, "0800"));

        Assert.Null(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "monthDay", Editable = true }, ""));
        Assert.Null(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "monthDay", Editable = true }, "7/4"));
        Assert.Null(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "monthDay", Editable = true }, "12/31"));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "monthDay", Editable = true }, "0/10"));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "monthDay", Editable = true }, "13/1"));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "monthDay", Editable = true }, "7/32"));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "monthDay", Editable = true }, "07-04"));

        Assert.Null(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "bitMask", Editable = true }, ""));
        Assert.Null(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "bitMask", Editable = true }, "0101010"));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "bitMask", Editable = true }, "0120"));

        Assert.Null(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "floorMask", Editable = true }, ""));
        Assert.Null(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "floorMask", Editable = true }, "1, 16, 64"));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "floorMask", Editable = true }, "0,1"));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "floorMask", Editable = true }, "65"));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(new GateSettingRowDto { Kind = "floorMask", Editable = true }, "1,two"));

        // unedited raw board bytes and integers
        var rawNumRow = new GateSettingRowDto { Kind = "number", Value = "? (0xFF)", Min = 1, Max = 10, Editable = true };
        Assert.Null(SettingValue1812.ValidateSettingValue(rawNumRow, "? (0xFF)"));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(rawNumRow, "? (0xFE)"));

        var outOfRangeNumRow = new GateSettingRowDto { Kind = "number", Value = "99", Min = 1, Max = 10, Editable = true };
        Assert.Null(SettingValue1812.ValidateSettingValue(outOfRangeNumRow, "99"));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(outOfRangeNumRow, "98"));

        var rawTimeRow = new GateSettingRowDto { Kind = "time", Value = "? (0xAA)", Editable = true };
        Assert.Null(SettingValue1812.ValidateSettingValue(rawTimeRow, "? (0xAA)"));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(rawTimeRow, "? (0xAB)"));

        // device
        Assert.Equal(("card", "12345"), SettingValue1812.ParseDevice("card:12345"));
        Assert.Equal("access_code:00042", SettingValue1812.FormatDevice("access_code", "00042"));
        Assert.Equal(string.Empty, SettingValue1812.FormatDevice("", ""));
        Assert.Null(SettingValue1812.ValidateDevice("card:65535"));
        Assert.NotNull(SettingValue1812.ValidateDevice("card:65536"));
        Assert.Null(SettingValue1812.ValidateDevice("transmitter:0"));
        Assert.NotNull(SettingValue1812.ValidateDevice("transmitter:70000"));
        Assert.Null(SettingValue1812.ValidateDevice("access_code:16777214"));
        Assert.NotNull(SettingValue1812.ValidateDevice("access_code:16777215"));
        Assert.Null(SettingValue1812.ValidateDevice("other:16777214"));
        Assert.NotNull(SettingValue1812.ValidateDevice("other:16777215"));
        Assert.Equal(16_777_214L, SettingValue1812.DeviceNumberMax("other"));
        Assert.Equal(65_535L, SettingValue1812.DeviceNumberMax("card"));
        Assert.Equal(16_777_214, Series1812ResidentHelper.DeviceNumberMax("other"));
        Assert.NotNull(SettingValue1812.ValidateDevice("unknown:1"));

        // secret mask
        Assert.True(SettingValue1812.IsMaskedSecret("\u2022\u2022\u2022\u2022"));
        Assert.False(SettingValue1812.IsMaskedSecret("1234"));
        Assert.False(SettingValue1812.IsMaskedSecret("\u2022234"));
        Assert.False(SettingValue1812.IsMaskedSecret(""));

        var secretRow = new GateSettingRowDto { Key = "masterCode", Secret = true, Value = "\u2022\u2022\u2022\u2022", Editable = true };
        Assert.False(SettingValue1812.ShouldSubmitSecretEdit(secretRow, "\u2022\u2022\u2022\u2022"));
        Assert.False(SettingValue1812.ShouldSubmitSecretEdit(secretRow, "\u2022\u2022\u2022\u2022\u2022"));
        Assert.True(SettingValue1812.ShouldSubmitSecretEdit(secretRow, "1234"));

        var filtered = SettingValue1812.StripMaskedSecretEdits(
            [secretRow, new GateSettingRowDto { Key = "accountName", Secret = false }],
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["masterCode"] = "\u2022\u2022\u2022\u2022",
                ["accountName"] = "Main Gate",
            });
        Assert.Single(filtered);
        Assert.Equal("Main Gate", filtered["accountName"]);

        // min/max/maxLength/enum
        var numRow = new GateSettingRowDto { Kind = "number", Min = 1, Max = 65535, Editable = true };
        Assert.Null(SettingValue1812.ValidateSettingValue(numRow, "25"));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(numRow, "0"));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(numRow, "70000"));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(numRow, "abc"));

        var textRow = new GateSettingRowDto { Kind = "text", MaxLength = 15, Editable = true };
        Assert.Null(SettingValue1812.ValidateSettingValue(textRow, "North Gate"));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(textRow, "1234567890123456"));

        var enumRow = new GateSettingRowDto
        {
            Kind = "enum",
            Editable = true,
            Options = [new GateSettingOptionDto("0", "Off"), new GateSettingOptionDto("1", "On")],
        };
        Assert.Null(SettingValue1812.ValidateSettingValue(enumRow, "1"));
        Assert.NotNull(SettingValue1812.ValidateSettingValue(enumRow, "2"));
    }

    [Fact]
    public void SchedulesViewModel_ValidatesSendActionAgainstWritesEnabled()
    {
        var api = CreateApi(_ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""));
        var vm = new SchedulesViewModel(api);

        vm.ApplyGateConnection(new GateInfoDto
        {
            PhoneNumber = "5550100",
            ConnType = ConnTypes.NetworkTcp,
            SystemFamily = SystemFamilies.Series1812,
            Capabilities = new GateCapabilities(systemFamily: SystemFamilies.Series1812, serverInitiated: true, writesEnabled: false),
        });

        Assert.False(vm.WritesEnabled);
        Assert.NotNull(vm.GetScheduleValidationError(new ScheduleInputDto([1], "02:00", ["send"], true)));
        Assert.NotNull(vm.GetScheduleValidationError(new ScheduleInputDto([1], "02:00", ["send_changes"], true)));
        Assert.Null(vm.GetScheduleValidationError(new ScheduleInputDto([1], "02:00", ["residents", "transactions"], true)));

        vm.ApplyGateConnection(new GateInfoDto
        {
            PhoneNumber = "5550101",
            ConnType = ConnTypes.DksCellular,
            SystemFamily = SystemFamilies.Series30,
            Capabilities = new GateCapabilities(serverInitiated: true, writesEnabled: true),
        });

        Assert.True(vm.WritesEnabled);
        Assert.Null(vm.GetScheduleValidationError(new ScheduleInputDto([1], "02:00", ["send"], true)));
    }

    [Fact]
    public async Task SchedulesViewModel_StoredUnavailableAction_AllowedOnUpdateRefusedOnNewAndCreate()
    {
        var api = CreateApi(req =>
        {
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath.EndsWith("/schedules", StringComparison.Ordinal))
            {
                return StubHttpMessageHandler.JsonResponse("""
                {
                  "schedules": [
                    { "id": "sch-1", "days": [1], "time": "02:00", "actions": ["send", "residents"], "enabled": true }
                  ]
                }
                """);
            }

            return StubHttpMessageHandler.JsonResponse("""
            { "id": "sch-1", "days": [1], "time": "02:00", "actions": ["send", "residents"], "enabled": true }
            """);
        });

        var vm = new SchedulesViewModel(api);
        vm.ApplyGateConnection(new GateInfoDto
        {
            PhoneNumber = "5550100",
            ConnType = ConnTypes.NetworkTcp,
            SystemFamily = SystemFamilies.Series1812,
            Capabilities = new GateCapabilities(systemFamily: SystemFamilies.Series1812, serverInitiated: true, writesEnabled: false),
        });

        await vm.LoadAsync("5550100");
        Assert.Single(vm.Schedules);

        // Keeping stored unavailable "send" on PUT succeeds.
        var kept = await vm.UpdateScheduleAsync("sch-1", new ScheduleInputDto([1], "02:00", ["send", "residents"], true));
        Assert.NotNull(kept);

        // Removing stored unavailable "send" on PUT succeeds.
        var removed = await vm.UpdateScheduleAsync("sch-1", new ScheduleInputDto([1], "02:00", ["residents"], true));
        Assert.NotNull(removed);

        // Adding a non-stored unavailable action ("send_changes") on PUT is refused.
        var added = await vm.UpdateScheduleAsync("sch-1", new ScheduleInputDto([1], "02:00", ["send_changes"], true));
        Assert.Null(added);
        Assert.Equal(SchedulesViewModel.WritesDisabledSchedulesNote, vm.ErrorMessage);

        // Creating a new schedule with an unavailable action is refused.
        var created = await vm.CreateScheduleAsync(new ScheduleInputDto([1], "02:00", ["send"], true));
        Assert.Null(created);
        Assert.Equal(SchedulesViewModel.WritesDisabledSchedulesNote, vm.ErrorMessage);

        // Legacy alias tokens ("send_changes", "pull_residents") must match exact stored tokens.
        var aliasApi = CreateApi(req =>
        {
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath.EndsWith("/schedules", StringComparison.Ordinal))
            {
                return StubHttpMessageHandler.JsonResponse("""
                {
                  "schedules": [
                    { "id": "sch-2", "days": [1], "time": "02:00", "actions": ["send_changes", "pull_residents"], "enabled": true }
                  ]
                }
                """);
            }

            return StubHttpMessageHandler.JsonResponse("""
            { "id": "sch-2", "days": [1], "time": "02:00", "actions": ["send_changes", "pull_residents"], "enabled": true }
            """);
        });

        var aliasVm = new SchedulesViewModel(aliasApi);
        aliasVm.ApplyGateConnection(new GateInfoDto
        {
            PhoneNumber = "5550100",
            ConnType = ConnTypes.LocalSerial,
            SystemFamily = SystemFamilies.Series30,
            Capabilities = new GateCapabilities(systemFamily: SystemFamilies.Series30, serverInitiated: false, writesEnabled: false),
        });

        await aliasVm.LoadAsync("5550100");
        Assert.NotNull(await aliasVm.UpdateScheduleAsync("sch-2", new ScheduleInputDto([1], "02:00", ["send_changes", "pull_residents"], true)));
        Assert.Null(await aliasVm.UpdateScheduleAsync("sch-2", new ScheduleInputDto([1], "02:00", ["send", "pull_residents"], true)));
        Assert.Null(await aliasVm.UpdateScheduleAsync("sch-2", new ScheduleInputDto([1], "02:00", ["send_changes", "residents"], true)));
    }

    [Fact]
    public async Task BoardSettingsViewModel_SaveDraftsAsync_OmitsBlank1812SecretsAndSubmitsNonEmptyReplacement()
    {
        const string masked = "\u2022\u2022\u2022\u2022";
        var putBodies = new List<string>();
        var api = CreateApi(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/gates/5550100/settings" && req.Method == HttpMethod.Get)
            {
                return StubHttpMessageHandler.JsonResponse("""
                {
                  "revision": "srev-1",
                  "systemFamily": "1812",
                  "pulled": "2026-01-01T00:00:00Z",
                  "saved": "2026-01-01T00:00:00Z",
                  "fields": [
                    {"key":"masterCode","name":"Master Code","group":"System","kind":"text","value":"••••","editable":true,"secret":true,"maxLength":4},
                    {"key":"password","name":"Password","group":"Network","kind":"text","value":"••••","editable":true,"secret":true},
                    {"key":"dslPassword","name":"DSL Password","group":"Network","kind":"text","value":"••••","editable":true,"secret":true},
                    {"key":"accountName","name":"Account Name","group":"System","kind":"text","value":"Old Name","editable":true,"secret":false}
                  ]
                }
                """);
            }

            if (path == "/api/gates/5550100/prefs" && req.Method == HttpMethod.Get)
            {
                return StubHttpMessageHandler.JsonResponse("""{"revision":"prev-1"}""");
            }

            if (path == "/api/gates/5550100/settings" && req.Method == HttpMethod.Put)
            {
                putBodies.Add(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                return StubHttpMessageHandler.JsonResponse("""{"changedBlocks":[1]}""");
            }

            return StubHttpMessageHandler.JsonResponse("""{}""", HttpStatusCode.NotFound);
        });

        var vm = new BoardSettingsViewModel(api);
        await vm.LoadAsync("5550100");

        Assert.False(SettingValue1812.ShouldSubmitSecretEdit(vm.GetField("masterCode"), ""));
        Assert.False(SettingValue1812.ShouldSubmitSecretEdit(vm.GetField("password"), "   "));
        Assert.False(SettingValue1812.ShouldSubmitSecretEdit(vm.GetField("dslPassword"), masked));

        // Attempting to blank or mask secrets must not enter DraftValues.
        vm.SetDraftValue("masterCode", "");
        vm.SetDraftValue("password", "   ");
        vm.SetDraftValue("dslPassword", masked);
        Assert.Equal(0, vm.PendingDraftCount);
        Assert.Empty(vm.DraftValues);

        // Non-empty secret replacement and non-secret edit are submitted; blank secrets remain stripped.
        vm.SetDraftValue("masterCode", "5678");
        vm.SetDraftValue("accountName", "North Gate");
        var stripped = SettingValue1812.StripMaskedSecretEdits(
            vm.AllFields,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["masterCode"] = "5678",
                ["password"] = "",
                ["dslPassword"] = "  ",
                ["accountName"] = "North Gate",
            });
        Assert.Equal(2, stripped.Count);
        Assert.Equal("5678", stripped["masterCode"]);
        Assert.Equal("North Gate", stripped["accountName"]);

        var reply = await vm.SaveDraftsAsync();
        Assert.NotNull(reply);
        Assert.Single(putBodies);

        using var doc = JsonDocument.Parse(putBodies[0]);
        var values = doc.RootElement.TryGetProperty("values", out var v) ? v : doc.RootElement;
        Assert.Equal("5678", values.GetProperty("masterCode").GetString());
        Assert.Equal("North Gate", values.GetProperty("accountName").GetString());
        Assert.False(values.TryGetProperty("password", out _));
        Assert.False(values.TryGetProperty("dslPassword", out _));
    }

    [Fact]
    public async Task SystemSettingsViewModel_EditorWith403Login_UsesGateCapabilitiesForTrackerSave()
    {
        var savedBodies = new List<string>();
        var api = CreateApi(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/gates/5550130/login")
            {
                return StubHttpMessageHandler.JsonResponse("""{"error":"Admin required"}""", HttpStatusCode.Forbidden);
            }

            if (req.RequestUri.AbsolutePath == "/api/gates")
            {
                return StubHttpMessageHandler.JsonResponse(
                    """{"gates":[{"phoneNumber":"5550130","role":"editor","systemFamily":"series30","openableRelays":[0,1,2],"capabilities":{"systemFamily":"series30","supportsTracker":true,"maxRelays":19}}]}""");
            }

            if (req.RequestUri.AbsolutePath == "/api/gates/5550130/prefs" && req.Method == HttpMethod.Put)
            {
                savedBodies.Add(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                return StubHttpMessageHandler.JsonResponse("""{"revision":"rev-2","tracker":{"enabled":true}}""");
            }

            if (req.RequestUri.AbsolutePath == "/api/gates/5550130/prefs" && req.Method == HttpMethod.Get)
            {
                return StubHttpMessageHandler.JsonResponse("""{"revision":"rev-1"}""");
            }

            return StubHttpMessageHandler.JsonResponse("""{}""");
        });

        var vm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry()) { GatePhone = "5550130", IsAdmin = false };
        await vm.LoadAsync("5550130");

        Assert.Null(vm.GateLogin);
        Assert.True(vm.SupportsTracker);
        Assert.False(vm.IsSeries1812);
        Assert.Equal([0, 1, 2], vm.OpenableRelays);

        await vm.SaveTrackerEnabledAsync(true);

        var body = Assert.Single(savedBodies);
        using var doc = JsonDocument.Parse(body);
        Assert.True(doc.RootElement.GetProperty("tracker").GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task SystemSettingsViewModel_PortalSaveAfterFailedLoginAndGates_SendsOnlyChangedKeyAndPreservesRelays()
    {
        var savedBodies = new List<string>();
        var failGates = false;
        var api = CreateApi(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/gates/5550130/login")
            {
                return StubHttpMessageHandler.JsonResponse("""{"error":"Unavailable"}""", HttpStatusCode.BadGateway);
            }

            if (req.RequestUri.AbsolutePath == "/api/gates")
            {
                return failGates
                    ? StubHttpMessageHandler.JsonResponse("""{"error":"Unavailable"}""", HttpStatusCode.BadGateway)
                    : StubHttpMessageHandler.JsonResponse(
                        """{"gates":[{"phoneNumber":"5550130","role":"admin","systemFamily":"series30","openableRelays":[0,1,2],"capabilities":{"systemFamily":"series30","supportsTracker":true,"maxRelays":19}}]}""");
            }

            if (req.RequestUri.AbsolutePath == "/api/gates/5550130/prefs" && req.Method == HttpMethod.Put)
            {
                savedBodies.Add(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                return StubHttpMessageHandler.JsonResponse("""{"revision":"rev-2","residentPortal":{"enabled":true,"buzzEnabled":true,"allowRequests":false,"buzzRelays":[0,1]}}""");
            }

            if (req.RequestUri.AbsolutePath == "/api/gates/5550130/prefs" && req.Method == HttpMethod.Get)
            {
                return StubHttpMessageHandler.JsonResponse("""{"revision":"rev-1","residentPortal":{"enabled":true,"buzzEnabled":true,"buzzRelays":[0,1]}}""");
            }

            return StubHttpMessageHandler.JsonResponse("""{}""");
        });

        var vm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry()) { GatePhone = "5550130", IsAdmin = true };
        await vm.LoadAsync("5550130");
        Assert.Equal([0, 1, 2], vm.OpenableRelays);

        failGates = true;
        await vm.RefreshAsync();
        Assert.Equal([0, 1, 2], vm.OpenableRelays);
        Assert.True(vm.SupportsTracker);

        vm.SetPortalField("allowRequests", "false");
        await vm.SavePortalEditsAsync();

        var body = Assert.Single(savedBodies);
        using var doc = JsonDocument.Parse(body);
        var portal = doc.RootElement.GetProperty("residentPortal");
        Assert.Equal("allowRequests", Assert.Single(portal.EnumerateObject()).Name);
        Assert.False(portal.GetProperty("allowRequests").GetBoolean());
        Assert.False(portal.TryGetProperty("buzzRelays", out _));
    }

    [Fact]
    public async Task SystemSettingsViewModel_ApplyOpenableRelays_AndLoadAsync_DistinguishEmptyFromNull()
    {
        var api = CreateApi(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/gates")
            {
                return StubHttpMessageHandler.JsonResponse(
                    """{"gates":[{"phoneNumber":"5550131","role":"admin","systemFamily":"series30","openableRelays":[],"capabilities":{"systemFamily":"series30","supportsTracker":true,"supportsElevators":true,"maxRelays":19}}]}""");
            }

            return StubHttpMessageHandler.JsonResponse("""{}""");
        });

        var vm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry()) { GatePhone = "5550131", IsAdmin = true };
        vm.ApplyOpenableRelays([]);
        Assert.True(vm.HasLoadedOpenableRelays);
        Assert.Empty(vm.OpenableRelays);

        vm.ApplyOpenableRelays(null);
        Assert.False(vm.HasLoadedOpenableRelays);
        Assert.Empty(vm.OpenableRelays);

        await vm.LoadAsync("5550131");
        Assert.True(vm.HasLoadedOpenableRelays);
        Assert.Empty(vm.OpenableRelays);
    }

    [Theory]
    [InlineData("series30", true, true)]
    [InlineData("series4e", false, false)]
    [InlineData("series30", false, false)]
    public void ViewModels_SupportsTrackerAndSupportsElevators_ReflectCapabilities(
        string systemFamily,
        bool supportsTracker,
        bool supportsElevators)
    {
        var api = CreateApi(_ => StubHttpMessageHandler.JsonResponse("""{}"""));
        var caps = new GateCapabilities
        {
            SystemFamily = systemFamily,
            SupportsTracker = supportsTracker,
            SupportsElevators = supportsElevators,
        };

        var boardVm = new BoardSettingsViewModel(api);
        boardVm.ApplyGateCapabilities(caps);
        Assert.Equal(supportsTracker, boardVm.SupportsTracker);

        var sysVm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry());
        sysVm.GateLogin = new GateLoginDto { SystemFamily = systemFamily, Capabilities = caps };
        Assert.Equal(supportsElevators, sysVm.SupportsElevators);
    }
}
