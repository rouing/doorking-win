using System.Net;
using System.Text;
using System.Text.Json;
using Doorking.Core.Auth;
using Doorking.Core.Bridge;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class Stage1HiddenSettingsTests
{
    [Fact]
    public void ResidentEditDiffBuilder_Series30_OmitsUntouchedAreaCodeAndEntryCode()
    {
        var existing = new ResidentRowDto
        {
            DirectoryCode = "101",
            Name = "Alice",
            Type = "Resident",
            AreaCode = string.Empty,
            AreaCodeIndex = 5,
            Phone = "5550100",
            EntryCode = "12",
            Cards = ["1001"],
            Note = "Gate note",
        };

        var edited = new ResidentEditRequest
        {
            DirectoryCode = "101",
            Name = "Alice Updated",
            Type = "Resident",
            Hidden = false,
            AreaCode = string.Empty,
            Phone = "5550100",
            EntryCode = "12",
            Cards = ["1001"],
            Note = "Gate note",
        };

        Assert.False(ResidentEditDiffBuilder.ShouldValidateEntryCode(existing, "12"));
        Assert.True(ResidentEditDiffBuilder.ShouldValidateEntryCode(existing, "1234"));
        Assert.True(ResidentEditDiffBuilder.ShouldValidateEntryCode(null, "12"));

        var patch = ResidentEditDiffBuilder.BuildSeries30Update(existing, edited);
        Assert.NotNull(patch);
        Assert.Equal("Alice Updated", patch.Name);
        Assert.Null(patch.AreaCode);
        Assert.Null(patch.Phone);
        Assert.Null(patch.EntryCode);
        Assert.Null(patch.Cards);
        Assert.Null(patch.Note);

        var untouched = ResidentEditDiffBuilder.BuildSeries30Update(existing, edited with { Name = "Alice" });
        Assert.Null(untouched);
    }

    [Fact]
    public void ResidentEditDiffBuilder_Series1812_OmitsDormantPhoneAndUntouchedOrphanDevType()
    {
        var existing = new ResidentRowDto
        {
            DirectoryCode = "05",
            SlotIndex = 4,
            Name = "Bob",
            Phone = "5550100",
            DevType = "card",
            DeviceNumber = string.Empty,
            TimeZones = [1, 2],
            RelayMode = "momentary",
        };

        var edited = new ResidentEditRequest
        {
            DirectoryCode = "05",
            SlotIndex = 4,
            Name = "Bob Updated",
            Phone = string.Empty,
            DevType = "card",
            DeviceNumber = string.Empty,
            TimeZones = [2, 1],
            RelayMode = "momentary",
        };

        var patch = ResidentEditDiffBuilder.BuildSeries1812Update(existing, edited, phoneAllowed: false);
        Assert.NotNull(patch);
        Assert.Equal("Bob Updated", patch.Name);
        Assert.Null(patch.Phone);
        Assert.Null(patch.DevType);
        Assert.Null(patch.DeviceNumber);
        Assert.Null(patch.TimeZones);
        Assert.Null(patch.RelayMode);

        var withNumber = existing with { DeviceNumber = "42" };
        var clearPatch = ResidentEditDiffBuilder.BuildSeries1812Update(withNumber, edited, phoneAllowed: false);
        Assert.NotNull(clearPatch);
        Assert.Equal("card", clearPatch.DevType);
        Assert.Equal(string.Empty, clearPatch.DeviceNumber);
    }

    [Fact]
    public void BoardFieldCodec_FormatDayMask_DistinguishesAllOffFromUnset()
    {
        Assert.Equal("0000000", BoardFieldCodec.FormatDayMask([false, false, false, false, false, false, false]));
        Assert.Equal(string.Empty, BoardFieldCodec.FormatDayMask(null));
        Assert.Equal(string.Empty, BoardFieldCodec.FormatDayMask([]));
        Assert.Equal("1000001", BoardFieldCodec.FormatDayMask([true, false, false, false, false, false, true]));
    }

    [Fact]
    public void GateLoginDraftState_UnrelatedRs232Save_DoesNotWriteSerialBaudWhenSavedIsNullOrDisallowed()
    {
        var draft = new GateLoginDraftState();
        draft.Reloaded(new GateLoginDto
        {
            Revision = "r1",
            ConnType = ConnTypes.Rs232,
            SerialDevice = "/dev/ttyUSB0",
            SerialBaud = null,
        });

        draft.SetSerialDevice("/dev/ttyUSB1");
        var reqNull = draft.BuildUpdateRequest(selectedConnTypeSupportsDkCloud: false, allowedSerialBauds: [9600, 19200]);
        Assert.Equal("/dev/ttyUSB1", reqNull.SerialDevice);
        Assert.Null(reqNull.SerialBaud);

        draft.Reloaded(new GateLoginDto
        {
            Revision = "r2",
            ConnType = ConnTypes.Rs232,
            SerialDevice = "/dev/ttyUSB0",
            SerialBaud = 4800,
        });
        draft.SetSerialDevice("/dev/ttyUSB2");
        var reqDisallowed = draft.BuildUpdateRequest(selectedConnTypeSupportsDkCloud: false, allowedSerialBauds: [9600, 19200]);
        Assert.Equal("/dev/ttyUSB2", reqDisallowed.SerialDevice);
        Assert.Null(reqDisallowed.SerialBaud);

        draft.SetSerialBaud(9600);
        var reqExplicit = draft.BuildUpdateRequest(selectedConnTypeSupportsDkCloud: false, allowedSerialBauds: [9600, 19200]);
        Assert.Equal(9600, reqExplicit.SerialBaud);
    }

    [Fact]
    public void KeyedDraftMap_BeginSubmitWithPredicate_RetainsExcludedChildDrafts()
    {
        var map = new KeyedDraftMap<string, string>(StringComparer.Ordinal);
        map.SetEdit("enabled", "false", "true");
        map.SetEdit("pulseSeconds", "9", "5");

        var submitted = map.BeginSubmit(k => k == "enabled");
        Assert.Single(submitted);
        Assert.Equal("false", submitted["enabled"]);

        map.AcknowledgeSubmitted(submitted);
        Assert.False(map.TryGetEdit("enabled", out _));
        Assert.True(map.TryGetEdit("pulseSeconds", out var retained));
        Assert.Equal("9", retained);
    }

    [Theory]
    [InlineData("=1+1")]
    [InlineData("+5550100")]
    [InlineData("-100")]
    [InlineData("-Unit")]
    [InlineData("'-Unit")]
    [InlineData("''-Unit")]
    [InlineData("'=1")]
    [InlineData("@user")]
    [InlineData("  =SUM(A1:A2)")]
    [InlineData("'alreadyQuoted")]
    [InlineData("O'Brien")]
    [InlineData("Normal Name")]
    public void CsvResidentExporter_UnsanitizeFormulaCell_InvertsSanitizeFormulaCell(string raw)
    {
        var sanitized = CsvResidentExporter.SanitizeFormulaCell(raw);
        Assert.Equal(raw, CsvResidentExporter.UnsanitizeFormulaCell(sanitized));
    }

    [Fact]
    public void CsvResidentImporter_MissingOrBlankName_EmitsNullNameAndStripsFormulaPrefix()
    {
        const string csv = "directoryCode,phone\n101,5550100\n";
        var missingNameRows = CsvResidentImporter.Parse(csv, isSeries1812: false);
        Assert.Single(missingNameRows);
        Assert.Null(missingNameRows[0].Name);

        const string formulaCsv = "directoryCode,name,phone\n102,'-Unit,5550101\n";
        var formulaRows = CsvResidentImporter.Parse(formulaCsv, isSeries1812: false);
        Assert.Single(formulaRows);
        Assert.Equal("-Unit", formulaRows[0].Name);

        const string csv1812 = "slot,name\n01,\n";
        var rows1812 = CsvResidentImporter.Parse(csv1812, isSeries1812: true);
        Assert.Single(rows1812);
        Assert.Null(rows1812[0].Name);
    }

    [Fact]
    public void GateSsoWriteRequest_ClearedRoleMapAndStrongAcrs_SerializeExplicitly()
    {
        var req = new GateSsoWriteRequest(
            name: "Corp SSO",
            issuer: "https://idp.example.com",
            clientId: "client-1",
            clientSecret: null,
            allowedDomains: ["example.com"],
            autoCreate: false,
            roleMap: new GateSsoRoleMapDto(null, new Dictionary<string, string>()),
            strongAcrs: [],
            maxAgeHours: 0,
            passwords: true,
            defaultForNew: false,
            showOnLogin: true,
            nativeGoogle: false,
            enabled: true);

        var json = JsonSerializer.Serialize(req, DoorkingJsonContext.Default.GateSsoWriteRequest);
        Assert.Contains("\"roleMap\":{\"map\":{}}", json, StringComparison.Ordinal);
        Assert.Contains("\"strongAcrs\":[]", json, StringComparison.Ordinal);
    }

    [Fact]
    public void GatePickerViewModel_NormalizeAddGateRequest_FiltersUnsupportedMemPlusAndDkCloud()
    {
        var req = new AddGateRequest(
            phoneNumber: "5550100",
            masterCode: "1234",
            dksUser: "u",
            dksPassword: "p",
            connType: ConnTypes.DksCellular,
            memPlus: "Y",
            dkCloudEnabled: true,
            dkCloudEntrySystemId: "sys-1");

        var filtered = GatePickerViewModel.NormalizeAddGateRequest(req, supportsMemPlus: false, supportsDkCloud: false);
        Assert.Null(filtered.MemPlus);
        Assert.Null(filtered.DkCloudEnabled);
        Assert.Null(filtered.DkCloudEntrySystemId);

        var kept = GatePickerViewModel.NormalizeAddGateRequest(req, supportsMemPlus: true, supportsDkCloud: true);
        Assert.Equal("Y", kept.MemPlus);
        Assert.True(kept.DkCloudEnabled);
        Assert.Equal("sys-1", kept.DkCloudEntrySystemId);
    }

    [Fact]
    public void BridgeConfigureRequest_OmittedUnchangedStatic_ValidatesCleanly()
    {
        var req = new BridgeConfigureRequest
        {
            ServerHost = "gates.example.com",
            Hostname = "dks-bridge-01",
            EthUseStatic = null,
            EthIp = null,
            EthNetmask = null,
            EthGateway = null,
            EthDns = null,
        };

        Assert.Null(BridgeAdminHelpers.ValidateProvisioningConfig(req));
        var json = JsonSerializer.Serialize(req, DoorkingJsonContext.Default.BridgeConfigureRequest);
        Assert.DoesNotContain("ethUseStatic", json, StringComparison.Ordinal);
        Assert.DoesNotContain("ethIp", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StaffGateViewModel_ImportResidentsCsvAsync_DryRunDoesNotRefreshOrMutate()
    {
        var requests = new List<string>();
        var handler = new StubHandler(async (req, ct) =>
        {
            var body = req.Content is not null ? await req.Content.ReadAsStringAsync(ct) : string.Empty;
            requests.Add($"{req.Method} {req.RequestUri?.AbsolutePath} {body}");
            if (req.RequestUri?.AbsolutePath.EndsWith("/residents/import", StringComparison.Ordinal) == true)
            {
                return StubHandler.Json("""{"added":1,"updated":0,"dryRun":true,"errors":[],"changes":[{"key":"101","label":"Unit 101","change":"add"}]}""");
            }

            return StubHandler.Json("{}");
        });

        var store = new InMemorySessionStore(new SessionState("https://gates.example.com", "dks_test_token"));
        using var http = new HttpClient(handler);
        var api = new DoorkingApiClient(http, store);
        var sse = new GateSseClient(http, store);
        using var vm = new StaffGateViewModel(api, sse) { GatePhone = "5550100" };

        var preview = await vm.ImportResidentsCsvAsync("directoryCode,name\n101,Alice\n", dryRun: true);
        Assert.NotNull(preview);
        Assert.True(preview.DryRun);
        Assert.Equal(1, preview.Added);
        Assert.Single(requests);
        Assert.Contains("\"dryRun\":true", requests[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task SystemSettingsViewModel_FailedEmailAndCamerasGet_DisablesSave()
    {
        var handler = new StubHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (path.EndsWith("/email", StringComparison.Ordinal) || path.EndsWith("/cameras", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
                {
                    Content = new StringContent("""{"error":"Server error"}""", Encoding.UTF8, "application/json"),
                });
            }

            if (path.EndsWith("/login", StringComparison.Ordinal))
            {
                return Task.FromResult(StubHandler.Json("""{"revision":"r1","connType":"dks_cloud"}"""));
            }

            if (path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return Task.FromResult(StubHandler.Json("""{"revision":"p1"}"""));
            }

            return Task.FromResult(StubHandler.Json("{}"));
        });

        var store = new InMemorySessionStore(new SessionState("https://gates.example.com", "dks_test_token"));
        using var http = new HttpClient(handler);
        var api = new DoorkingApiClient(http, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks) { IsAdmin = true };

        await vm.LoadAsync("5550100");
        Assert.False(vm.HasLoadedGateEmail);
        Assert.True(vm.HasGateEmailLoadError);
        Assert.False(vm.CanSaveGateEmail);
        Assert.False(vm.HasLoadedCameras);
        Assert.True(vm.HasCamerasLoadError);
        Assert.False(vm.CanSaveCameras);
    }

    [Fact]
    public async Task SystemSettingsViewModel_GateSwitchAndLateReply_DoNotLeakCamerasOrEmail()
    {
        var gateACamTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateAEmailTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var deferGateARefresh = false;

        var handler = new StubHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (path == "/api/gates/5550100/cameras")
            {
                return deferGateARefresh
                    ? gateACamTcs.Task
                    : Task.FromResult(StubHandler.Json("""{"settings":{"serial":"CAM-A","enabled":true}}"""));
            }

            if (path == "/api/gates/5550100/email")
            {
                return deferGateARefresh
                    ? gateAEmailTcs.Task
                    : Task.FromResult(StubHandler.Json("""{"mode":"smtp","fromName":"Gate A"}"""));
            }

            if (path == "/api/gates/5550200/cameras")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
                {
                    Content = new StringContent("""{"error":"Server error"}""", Encoding.UTF8, "application/json"),
                });
            }

            if (path == "/api/gates/5550200/email")
            {
                return Task.FromResult(StubHandler.Json("""{"mode":"default","fromName":"Gate B"}"""));
            }

            if (path.EndsWith("/login", StringComparison.Ordinal))
            {
                return Task.FromResult(StubHandler.Json("""{"revision":"r1","connType":"dks_cloud"}"""));
            }

            if (path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return Task.FromResult(StubHandler.Json("""{"revision":"p1"}"""));
            }

            return Task.FromResult(StubHandler.Json("{}"));
        });

        var store = new InMemorySessionStore(new SessionState("https://gates.example.com", "dks_test_token"));
        using var http = new HttpClient(handler);
        var api = new DoorkingApiClient(http, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks) { IsAdmin = true };

        await vm.LoadAsync("5550100");
        Assert.Equal("CAM-A", vm.Cameras?.Serial);
        Assert.Equal("Gate A", vm.EmailFromName);

        deferGateARefresh = true;
        var lateCamRefresh = vm.RefreshCamerasAsync();
        var lateEmailRefresh = vm.RefreshGateEmailAsync();

        await vm.LoadAsync("5550200");
        Assert.Null(vm.Cameras);
        Assert.False(vm.HasLoadedCameras);
        Assert.True(vm.HasCamerasLoadError);
        Assert.Equal("Gate B", vm.EmailFromName);

        gateACamTcs.SetResult(StubHandler.Json("""{"settings":{"serial":"CAM-A-LATE","enabled":true}}"""));
        gateAEmailTcs.SetResult(StubHandler.Json("""{"mode":"smtp","fromName":"Gate A Late"}"""));
        Assert.False(await lateCamRefresh);
        Assert.False(await lateEmailRefresh);
        Assert.Null(vm.Cameras);
        Assert.False(vm.HasLoadedCameras);
        Assert.True(vm.HasCamerasLoadError);
        Assert.Equal("Gate B", vm.EmailFromName);
    }

    [Fact]
    public async Task SystemSettingsViewModel_RefreshCamerasAndEmail_ReversedCompletion_IgnoresOlderFailure()
    {
        var camCall = 0;
        var emailCall = 0;
        var camRetry1Tcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var emailRetry1Tcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new StubHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (path.EndsWith("/cameras", StringComparison.Ordinal))
            {
                camCall++;
                return camCall switch
                {
                    1 => Task.FromResult(StubHandler.Json("""{"settings":{"serial":"CAM-INITIAL","enabled":true}}""")),
                    2 => camRetry1Tcs.Task,
                    _ => Task.FromResult(StubHandler.Json("""{"settings":{"serial":"CAM-RETRY-2","enabled":true}}""")),
                };
            }

            if (path.EndsWith("/email", StringComparison.Ordinal))
            {
                emailCall++;
                return emailCall switch
                {
                    1 => Task.FromResult(StubHandler.Json("""{"mode":"smtp","fromName":"Email Initial"}""")),
                    2 => emailRetry1Tcs.Task,
                    _ => Task.FromResult(StubHandler.Json("""{"mode":"smtp","fromName":"Email Retry 2"}""")),
                };
            }

            if (path.EndsWith("/login", StringComparison.Ordinal))
            {
                return Task.FromResult(StubHandler.Json("""{"revision":"l1"}"""));
            }

            if (path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return Task.FromResult(StubHandler.Json("""{"revision":"p1"}"""));
            }

            return Task.FromResult(StubHandler.Json("{}"));
        });

        var store = new InMemorySessionStore(new SessionState("https://gates.example.com", "dks_test_token"));
        using var http = new HttpClient(handler);
        var api = new DoorkingApiClient(http, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks) { IsAdmin = true };

        await vm.LoadAsync("5550100");

        var camRetry1 = vm.RefreshCamerasAsync();
        var emailRetry1 = vm.RefreshGateEmailAsync();

        Assert.True(await vm.RefreshCamerasAsync());
        Assert.True(await vm.RefreshGateEmailAsync());
        Assert.Equal("CAM-RETRY-2", vm.Cameras?.Serial);
        Assert.Equal("Email Retry 2", vm.EmailFromName);

        camRetry1Tcs.SetResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        emailRetry1Tcs.SetResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));

        Assert.True(await camRetry1);
        Assert.True(await emailRetry1);
        Assert.Equal("CAM-RETRY-2", vm.Cameras?.Serial);
        Assert.True(vm.HasLoadedCameras);
        Assert.False(vm.HasCamerasLoadError);
        Assert.Equal("Email Retry 2", vm.EmailFromName);
        Assert.True(vm.HasLoadedGateEmail);
        Assert.False(vm.HasGateEmailLoadError);
    }

    [Fact]
    public async Task SystemSettingsViewModel_RefreshCamerasAndEmail_GateSwitchABA_IgnoresStaleGateAResponse()
    {
        var camACall = 0;
        var emailACall = 0;
        var gateACamTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateAEmailTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new StubHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (path.Contains("/5550100/cameras", StringComparison.Ordinal))
            {
                camACall++;
                return camACall switch
                {
                    1 => Task.FromResult(StubHandler.Json("""{"settings":{"serial":"CAM-A-1","enabled":true}}""")),
                    2 => gateACamTcs.Task,
                    _ => Task.FromResult(StubHandler.Json("""{"settings":{"serial":"CAM-A-FRESH","enabled":true}}""")),
                };
            }

            if (path.Contains("/5550100/email", StringComparison.Ordinal))
            {
                emailACall++;
                return emailACall switch
                {
                    1 => Task.FromResult(StubHandler.Json("""{"mode":"smtp","fromName":"Email A 1"}""")),
                    2 => gateAEmailTcs.Task,
                    _ => Task.FromResult(StubHandler.Json("""{"mode":"smtp","fromName":"Email A Fresh"}""")),
                };
            }

            if (path.Contains("/5550200/cameras", StringComparison.Ordinal))
            {
                return Task.FromResult(StubHandler.Json("""{"settings":{"serial":"CAM-B","enabled":true}}"""));
            }

            if (path.Contains("/5550200/email", StringComparison.Ordinal))
            {
                return Task.FromResult(StubHandler.Json("""{"mode":"smtp","fromName":"Email B"}"""));
            }

            if (path.EndsWith("/login", StringComparison.Ordinal))
            {
                return Task.FromResult(StubHandler.Json("""{"revision":"l1"}"""));
            }

            if (path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return Task.FromResult(StubHandler.Json("""{"revision":"p1"}"""));
            }

            return Task.FromResult(StubHandler.Json("{}"));
        });

        var store = new InMemorySessionStore(new SessionState("https://gates.example.com", "dks_test_token"));
        using var http = new HttpClient(handler);
        var api = new DoorkingApiClient(http, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks) { IsAdmin = true };

        await vm.LoadAsync("5550100");
        var staleCamA = vm.RefreshCamerasAsync();
        var staleEmailA = vm.RefreshGateEmailAsync();

        await vm.LoadAsync("5550200");
        Assert.Equal("CAM-B", vm.Cameras?.Serial);

        await vm.LoadAsync("5550100");
        Assert.Equal("CAM-A-FRESH", vm.Cameras?.Serial);
        Assert.Equal("Email A Fresh", vm.EmailFromName);

        gateACamTcs.SetResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        gateAEmailTcs.SetResult(StubHandler.Json("""{"mode":"smtp","fromName":"Email A Stale"}"""));

        Assert.True(await staleCamA);
        Assert.True(await staleEmailA);
        Assert.Equal("CAM-A-FRESH", vm.Cameras?.Serial);
        Assert.True(vm.HasLoadedCameras);
        Assert.False(vm.HasCamerasLoadError);
        Assert.Equal("Email A Fresh", vm.EmailFromName);
        Assert.True(vm.HasLoadedGateEmail);
        Assert.False(vm.HasGateEmailLoadError);
    }

    [Fact]
    public async Task SystemSettingsViewModel_UpdateGateUserAsync_GateSwitchDuringInviteGet_DoesNotLeakInvitesOrBanner()
    {
        var inviteGetRequested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var inviteGetTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestedInvitePhones = new List<string>();

        var handler = new StubHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Put && path.Contains("/5550100/users/alice", StringComparison.Ordinal))
            {
                return Task.FromResult(StubHandler.Json(
                    """{"ok":true,"invited":true,"users":[],"shareInvite":{"id":"inv-a","username":"alice","role":"staff"}}"""));
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("/share-invites", StringComparison.Ordinal))
            {
                requestedInvitePhones.Add(path);
                if (path.Contains("/5550100/", StringComparison.Ordinal))
                {
                    inviteGetRequested.TrySetResult(true);
                    return inviteGetTcs.Task;
                }

                return Task.FromResult(StubHandler.Json("""{"invites":[{"id":"inv-b","username":"bob","role":"staff"}]}"""));
            }

            return Task.FromResult(StubHandler.Json("{}"));
        });

        var store = new InMemorySessionStore(new SessionState("https://gates.example.com", "dks_test_token"));
        using var http = new HttpClient(handler);
        var api = new DoorkingApiClient(http, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks) { IsAdmin = false, GatePhone = "5550100" };

        var updateTask = vm.UpdateGateUserAsync("alice", new UpdateGateUserRequest { Email = "alice@example.test" });
        await inviteGetRequested.Task;

        // Switch to gate B while gate A's invite GET is still in flight.
        vm.GatePhone = "5550200";
        vm.PendingShareInvites.Clear();
        vm.BannerMessage = null;

        inviteGetTcs.SetResult(StubHandler.Json("""{"invites":[{"id":"inv-a","username":"alice","role":"staff"}]}"""));
        Assert.Null(await updateTask);
        Assert.Contains(requestedInvitePhones, p => p.Contains("/5550100/", StringComparison.Ordinal));
        Assert.Empty(vm.PendingShareInvites);
        Assert.Null(vm.BannerMessage);
    }

    [Fact]
    public void GateLoginDraftState_GetEffectiveSerialBaud_MatchesSentRateAndOmitsUnrelatedSave()
    {
        var draft = new GateLoginDraftState();
        draft.Reloaded(new GateLoginDto
        {
            Revision = "r1",
            ConnType = ConnTypes.DksCellular,
            SerialBaud = null,
        });

        draft.SetConnType(ConnTypes.Rs232);
        int[] allowed = [9600, 19200];
        var displayed = draft.GetEffectiveSerialBaud(allowed);
        var reqSwitch = draft.BuildUpdateRequest(selectedConnTypeSupportsDkCloud: false, allowedSerialBauds: allowed);
        Assert.Equal(displayed, reqSwitch.SerialBaud);
        Assert.Equal(ConnTypeHelper.ResolveSerialBaud(allowed, null), reqSwitch.SerialBaud);

        draft.Reloaded(new GateLoginDto
        {
            Revision = "r2",
            ConnType = ConnTypes.Rs232,
            BoardModel = "1835",
            SerialBaud = 4800,
        });

        // Unrelated edit omits serialBaud.
        draft.SetSerialDevice("/dev/ttyUSB1");
        Assert.Null(draft.BuildUpdateRequest(selectedConnTypeSupportsDkCloud: false, allowedSerialBauds: allowed).SerialBaud);

        // Board change with disallowed stored rate displays and sends the resolved rate.
        draft.SetBoardModel("1837");
        var boardDisplayed = draft.GetEffectiveSerialBaud(allowed);
        var reqBoard = draft.BuildUpdateRequest(selectedConnTypeSupportsDkCloud: false, allowedSerialBauds: allowed);
        Assert.Equal(boardDisplayed, reqBoard.SerialBaud);
        Assert.Equal(ConnTypeHelper.ResolveSerialBaud(allowed, 4800), reqBoard.SerialBaud);
    }

    [Fact]
    public async Task GatePickerViewModel_FetchAddGateCapabilities_PreservesDkCloudDiscovery()
    {
        var handler = new StubHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (path.EndsWith("/discover", StringComparison.Ordinal))
            {
                return Task.FromResult(StubHandler.Json(
                    """{"systems":[{"id":"sys-1","name":"Main","systemPhone":"5550100","permission":"admin","status":"ok","matched":true}]}"""));
            }

            return Task.FromResult(StubHandler.Json(
                """{"systemFamily":"series30","connType":"dks_cellular","capabilities":{"allowedConnTypes":["dks_cellular"],"supportsDkCloud":true}}"""));
        });

        var store = new InMemorySessionStore(new SessionState("https://gates.example.com", "dks_test_token"));
        using var http = new HttpClient(handler);
        var vm = new GatePickerViewModel(new DoorkingApiClient(http, store), store)
        {
            Transports = new TransportsInfo { CloudWebEnabled = true },
            AddGateCapabilities = new GateCapabilities(supportsDkCloud: true),
        };

        var systems = await vm.DiscoverAddGateDkCloudAsync("user", "pass");
        Assert.NotNull(systems);
        Assert.Single(vm.AddGateDkCloudSystems);
        Assert.Equal("sys-1", vm.SelectedAddGateDkCloudSystemId);

        var caps = await vm.FetchAddGateCapabilitiesAsync(SystemFamilies.Series30, connType: ConnTypes.DksCellular);
        Assert.NotNull(caps);
        Assert.Single(vm.AddGateDkCloudSystems);
        Assert.Equal("sys-1", vm.SelectedAddGateDkCloudSystemId);
    }

    public static TheoryData<bool, bool, bool, bool> MutationRefreshRaceMatrix => new()
    {
        { true, true, false, false },
        { true, true, true, false },
        { true, false, false, false },
        { true, false, true, false },
        { false, true, false, false },
        { false, true, true, false },
        { false, false, false, false },
        { false, true, false, true },
        { false, false, false, true },
    };

    [Theory]
    [MemberData(nameof(MutationRefreshRaceMatrix))]
    public async Task SystemSettingsViewModel_SaveGateEmailAsync_OutranksOverlappingRefresh(
        bool mutationSucceeds,
        bool readFinishesFirst,
        bool readFails,
        bool fullRefresh)
    {
        var result = await RunMutationRefreshRaceAsync(
            HttpMethod.Put,
            "/email",
            """{"mode":"default","fromName":"Init"}""",
            """{"mode":"default","fromName":"Stale"}""",
            """{"mode":"smtp","fromName":"Saved","smtp":{"host":"smtp.example.com","port":587,"security":"starttls","username":"user","hasPassword":true,"fromAddress":"alerts@example.com"}}""",
            "Email save boom",
            mutationSucceeds,
            readFinishesFirst,
            readFails,
            fullRefresh,
            prepareDraft: vm =>
            {
                vm.EmailMode = "smtp";
                vm.EmailFromName = "Saved";
                vm.EmailSmtpHost = "smtp.example.com";
                vm.EmailSmtpPort = 587;
                vm.EmailSmtpSecurity = "starttls";
                vm.EmailSmtpUsername = "user";
                vm.EmailSmtpPassword = "secret-password";
                vm.EmailFromAddress = "alerts@example.com";
            },
            runMutation: async vm => await vm.SaveGateEmailAsync() is not null);

        var vm = result.Vm;
        Assert.Equal(fullRefresh, result.ReadResult);
        Assert.Equal(mutationSucceeds, result.MutationResult);
        Assert.True(vm.HasLoadedGateEmail);
        Assert.False(vm.HasGateEmailLoadError);
        Assert.Equal("smtp", vm.EmailMode);
        Assert.Equal("Saved", vm.EmailFromName);

        if (mutationSucceeds)
        {
            Assert.False(vm.EmailStatusIsError);
            Assert.True(vm.EmailHasSavedPassword);
            Assert.Equal(string.Empty, vm.EmailSmtpPassword);
        }
        else
        {
            Assert.True(vm.EmailStatusIsError);
            Assert.Contains("Email save boom", vm.EmailStatusMessage, StringComparison.Ordinal);
            Assert.Equal("secret-password", vm.EmailSmtpPassword);
        }
    }

    [Theory]
    [MemberData(nameof(MutationRefreshRaceMatrix))]
    public async Task SystemSettingsViewModel_ResetGateEmailAsync_OutranksOverlappingRefresh(
        bool mutationSucceeds,
        bool readFinishesFirst,
        bool readFails,
        bool fullRefresh)
    {
        var result = await RunMutationRefreshRaceAsync(
            HttpMethod.Delete,
            "/email",
            """{"mode":"smtp","fromName":"Custom"}""",
            """{"mode":"smtp","fromName":"Stale"}""",
            """{"ok":true,"email":{"mode":"default","fromName":""}}""",
            "Email reset boom",
            mutationSucceeds,
            readFinishesFirst,
            readFails,
            fullRefresh,
            prepareDraft: null,
            runMutation: vm => vm.ResetGateEmailAsync());

        var vm = result.Vm;
        Assert.Equal(fullRefresh, result.ReadResult);
        Assert.Equal(mutationSucceeds, result.MutationResult);
        Assert.True(vm.HasLoadedGateEmail);
        Assert.False(vm.HasGateEmailLoadError);

        if (mutationSucceeds)
        {
            Assert.Equal("default", vm.EmailMode);
            Assert.Equal(string.Empty, vm.EmailFromName);
            Assert.False(vm.EmailStatusIsError);
        }
        else
        {
            Assert.Equal("smtp", vm.EmailMode);
            Assert.Equal("Custom", vm.EmailFromName);
            Assert.True(vm.EmailStatusIsError);
            Assert.Contains("Email reset boom", vm.EmailStatusMessage, StringComparison.Ordinal);
        }
    }

    [Theory]
    [MemberData(nameof(MutationRefreshRaceMatrix))]
    public async Task SystemSettingsViewModel_DeleteCamerasAsync_OutranksOverlappingRefresh(
        bool mutationSucceeds,
        bool readFinishesFirst,
        bool readFails,
        bool fullRefresh)
    {
        var result = await RunMutationRefreshRaceAsync(
            HttpMethod.Delete,
            "/cameras",
            """{"settings":{"serial":"CAM-INIT","enabled":true}}""",
            """{"settings":{"serial":"CAM-STALE","enabled":true}}""",
            """{"ok":true}""",
            "Camera delete boom",
            mutationSucceeds,
            readFinishesFirst,
            readFails,
            fullRefresh,
            prepareDraft: null,
            runMutation: vm => vm.DeleteCamerasAsync());

        var vm = result.Vm;
        Assert.Equal(fullRefresh, result.ReadResult);
        Assert.Equal(mutationSucceeds, result.MutationResult);
        Assert.True(vm.HasLoadedCameras);
        Assert.False(vm.HasCamerasLoadError);

        if (mutationSucceeds)
        {
            Assert.Null(vm.Cameras);
        }
        else
        {
            Assert.Equal("CAM-INIT", vm.Cameras?.Serial);
            Assert.Contains("Camera delete boom", vm.ErrorMessage, StringComparison.Ordinal);
        }
    }

    [Theory]
    [MemberData(nameof(MutationRefreshRaceMatrix))]
    public async Task SystemSettingsViewModel_SaveCamerasAsync_OutranksOverlappingRefresh(
        bool mutationSucceeds,
        bool readFinishesFirst,
        bool readFails,
        bool fullRefresh)
    {
        var result = await RunMutationRefreshRaceAsync(
            HttpMethod.Put,
            "/cameras",
            """{"settings":{"serial":"CAM-INIT","enabled":true}}""",
            """{"settings":{"serial":"CAM-STALE","enabled":true}}""",
            """{"ok":true,"settings":{"serial":"CAM-SAVED","enabled":true}}""",
            "Camera save boom",
            mutationSucceeds,
            readFinishesFirst,
            readFails,
            fullRefresh,
            prepareDraft: null,
            runMutation: async vm => await vm.SaveCamerasAsync(new SaveCameraSettingsRequest { Serial = "CAM-SAVED", Enabled = true }) is not null);

        var vm = result.Vm;
        Assert.Equal(fullRefresh, result.ReadResult);
        Assert.Equal(mutationSucceeds, result.MutationResult);
        Assert.True(vm.HasLoadedCameras);
        Assert.False(vm.HasCamerasLoadError);

        if (mutationSucceeds)
        {
            Assert.Equal("CAM-SAVED", vm.Cameras?.Serial);
        }
        else
        {
            Assert.Equal("CAM-INIT", vm.Cameras?.Serial);
            Assert.Contains("Camera save boom", vm.ErrorMessage, StringComparison.Ordinal);
        }
    }

    private sealed record MutationRefreshRaceResult(
        SystemSettingsViewModel Vm,
        bool MutationResult,
        bool ReadResult);

    private static async Task<MutationRefreshRaceResult> RunMutationRefreshRaceAsync(
        HttpMethod mutationMethod,
        string resourceSuffix,
        string initialGetJson,
        string staleReadJson,
        string mutationSuccessJson,
        string mutationErrorText,
        bool mutationSucceeds,
        bool readFinishesFirst,
        bool readFails,
        bool fullRefresh,
        Action<SystemSettingsViewModel>? prepareDraft,
        Func<SystemSettingsViewModel, Task<bool>> runMutation)
    {
        var mutationStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var mutationTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var readStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var readTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resourceGetCount = 0;

        var handler = new StubHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == mutationMethod && path.EndsWith(resourceSuffix, StringComparison.Ordinal))
            {
                mutationStarted.TrySetResult(true);
                return mutationTcs.Task;
            }

            if (req.Method == HttpMethod.Get && path.EndsWith(resourceSuffix, StringComparison.Ordinal))
            {
                resourceGetCount++;
                if (resourceGetCount == 1)
                {
                    return Task.FromResult(StubHandler.Json(initialGetJson));
                }

                readStarted.TrySetResult(true);
                return readTcs.Task;
            }

            return Task.FromResult(StubHandler.Json(
                path.EndsWith("/login", StringComparison.Ordinal) ? """{"revision":"l1"}"""
                : path.EndsWith("/prefs", StringComparison.Ordinal) ? """{"revision":"p1"}"""
                : "{}"));
        });

        var store = new InMemorySessionStore(new SessionState("https://gates.example.com", "dks_test_token"));
        using var http = new HttpClient(handler);
        var api = new DoorkingApiClient(http, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks) { IsAdmin = true };

        await vm.LoadAsync("5550100");
        prepareDraft?.Invoke(vm);

        var mutationTask = runMutation(vm);
        await mutationStarted.Task;

        var readTask = fullRefresh
            ? RefreshFullAsync(vm)
            : resourceSuffix == "/email"
                ? vm.RefreshGateEmailAsync()
                : vm.RefreshCamerasAsync();
        await readStarted.Task;

        HttpResponseMessage MutationResponse() => mutationSucceeds
            ? StubHandler.Json(mutationSuccessJson)
            : new HttpResponseMessage(HttpStatusCode.BadGateway)
            {
                Content = new StringContent($$"""{"error":"{{mutationErrorText}}"}""", Encoding.UTF8, "application/json"),
            };

        HttpResponseMessage ReadResponse() => readFails
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("""{"error":"Read boom"}""", Encoding.UTF8, "application/json"),
            }
            : StubHandler.Json(staleReadJson);

        bool mutationResult;
        bool readResult;
        if (readFinishesFirst)
        {
            readTcs.SetResult(ReadResponse());
            readResult = await readTask;
            mutationTcs.SetResult(MutationResponse());
            mutationResult = await mutationTask;
        }
        else
        {
            mutationTcs.SetResult(MutationResponse());
            mutationResult = await mutationTask;
            readTcs.SetResult(ReadResponse());
            readResult = await readTask;
        }

        return new MutationRefreshRaceResult(vm, mutationResult, readResult);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SystemSettingsViewModel_GateSwitchABA_FailedCameraAndEmailMutations_IgnoreOverlappingReads(
        bool readFinishesFirst)
    {
        var camMutationStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var emailMutationStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var camMutationTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var emailMutationTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var camReadStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var emailReadStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var camReadTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var emailReadTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var camAGetCount = 0;
        var emailAGetCount = 0;

        var handler = new StubHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Put && path == "/api/gates/5550100/cameras")
            {
                camMutationStarted.TrySetResult(true);
                return camMutationTcs.Task;
            }

            if (req.Method == HttpMethod.Put && path == "/api/gates/5550100/email")
            {
                emailMutationStarted.TrySetResult(true);
                return emailMutationTcs.Task;
            }

            if (req.Method == HttpMethod.Get && path == "/api/gates/5550100/cameras")
            {
                camAGetCount++;
                if (camAGetCount == 1)
                {
                    return Task.FromResult(StubHandler.Json("""{"settings":{"serial":"CAM-A-INIT","enabled":true}}"""));
                }

                camReadStarted.TrySetResult(true);
                return camReadTcs.Task;
            }

            if (req.Method == HttpMethod.Get && path == "/api/gates/5550100/email")
            {
                emailAGetCount++;
                if (emailAGetCount == 1)
                {
                    return Task.FromResult(StubHandler.Json("""{"mode":"smtp","fromName":"Email A Init","smtp":{"host":"smtp.example.com","port":587,"security":"starttls","username":"user","hasPassword":true,"fromAddress":"alerts@example.com"}}"""));
                }

                emailReadStarted.TrySetResult(true);
                return emailReadTcs.Task;
            }

            if (path == "/api/gates/5550200/cameras")
            {
                return Task.FromResult(StubHandler.Json("""{"settings":{"serial":"CAM-B","enabled":true}}"""));
            }

            if (path == "/api/gates/5550200/email")
            {
                return Task.FromResult(StubHandler.Json("""{"mode":"default","fromName":"Email B"}"""));
            }

            return Task.FromResult(StubHandler.Json(
                path.EndsWith("/login", StringComparison.Ordinal) ? """{"revision":"l1"}"""
                : path.EndsWith("/prefs", StringComparison.Ordinal) ? """{"revision":"p1"}"""
                : "{}"));
        });

        var store = new InMemorySessionStore(new SessionState("https://gates.example.com", "dks_test_token"));
        using var http = new HttpClient(handler);
        var api = new DoorkingApiClient(http, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var registry = new GateResourceRegistry(api);
        var vm = new SystemSettingsViewModel(api, bridgeLocks, resources: registry) { IsAdmin = true };

        await vm.LoadAsync("5550100");
        Assert.Equal("CAM-A-INIT", vm.Cameras?.Serial);
        Assert.Equal("Email A Init", vm.EmailFromName);

        var camMutationTask = vm.SaveCamerasAsync(new SaveCameraSettingsRequest { Serial = "CAM-A-NEW", Enabled = true });
        await camMutationStarted.Task;
        var emailMutationTask = vm.SaveGateEmailAsync();
        await emailMutationStarted.Task;

        // Switch to gate B while both gate A mutations are still in flight.
        await vm.LoadAsync("5550200");
        Assert.Equal("CAM-B", vm.Cameras?.Serial);
        Assert.Equal("Email B", vm.EmailFromName);
        Assert.True(vm.HasLoadedCameras);
        Assert.True(vm.HasLoadedGateEmail);

        // Switch back to gate A while gate A mutations remain in flight.
        var loadATask = vm.LoadAsync("5550100");
        await camReadStarted.Task;
        await emailReadStarted.Task;

        static HttpResponseMessage ErrorReply(HttpStatusCode code, string message) => new(code)
        {
            Content = new StringContent($$"""{"error":"{{message}}"}""", Encoding.UTF8, "application/json"),
        };

        // The page started over, so the failed saves are reported to the app instead of this page.
        var unseen = new System.Collections.Concurrent.ConcurrentQueue<string>();
        registry.ChangeFailedUnseen += (_, failure) => unseen.Enqueue($"{failure.Gate.GatePhone}: {failure.Error}");

        if (readFinishesFirst)
        {
            camReadTcs.SetResult(ErrorReply(HttpStatusCode.InternalServerError, "Stale cam read boom"));
            emailReadTcs.SetResult(StubHandler.Json("""{"mode":"default","fromName":"Email A Stale"}"""));
            await loadATask;

            camMutationTcs.SetResult(ErrorReply(HttpStatusCode.BadGateway, "Cam save A boom"));
            emailMutationTcs.SetResult(ErrorReply(HttpStatusCode.BadGateway, "Email save A boom"));
            Assert.Null(await camMutationTask);
            Assert.Null(await emailMutationTask);
        }
        else
        {
            camMutationTcs.SetResult(ErrorReply(HttpStatusCode.BadGateway, "Cam save A boom"));
            emailMutationTcs.SetResult(ErrorReply(HttpStatusCode.BadGateway, "Email save A boom"));
            Assert.Null(await camMutationTask);
            Assert.Null(await emailMutationTask);

            camReadTcs.SetResult(ErrorReply(HttpStatusCode.InternalServerError, "Stale cam read boom"));
            emailReadTcs.SetResult(StubHandler.Json("""{"mode":"default","fromName":"Email A Stale"}"""));
            await loadATask;
        }

        Assert.Equal("CAM-A-INIT", vm.Cameras?.Serial);
        Assert.True(vm.HasLoadedCameras);
        Assert.False(vm.HasCamerasLoadError);
        Assert.Null(vm.ErrorMessage);

        Assert.Equal("Email A Init", vm.EmailFromName);
        Assert.True(vm.HasLoadedGateEmail);
        Assert.False(vm.HasGateEmailLoadError);
        Assert.False(vm.EmailStatusIsError);
        Assert.Equal(["5550100: Cam save A boom", "5550100: Email save A boom"], unseen.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SystemSettingsViewModel_ReadStartedBeforeMutation_CannotOverwriteDraftOrSetLoadError(
        bool mutationSucceeds)
    {
        var camReadStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var emailReadStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var camReadTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var emailReadTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var camMutationTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var emailMutationTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var camGetCount = 0;
        var emailGetCount = 0;

        var handler = new StubHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Put && path.EndsWith("/cameras", StringComparison.Ordinal))
            {
                return camMutationTcs.Task;
            }

            if (req.Method == HttpMethod.Put && path.EndsWith("/email", StringComparison.Ordinal))
            {
                return emailMutationTcs.Task;
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("/cameras", StringComparison.Ordinal))
            {
                camGetCount++;
                if (camGetCount == 1)
                {
                    return Task.FromResult(StubHandler.Json("""{"settings":{"serial":"CAM-INIT","enabled":true}}"""));
                }

                camReadStarted.TrySetResult(true);
                return camReadTcs.Task;
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("/email", StringComparison.Ordinal))
            {
                emailGetCount++;
                if (emailGetCount == 1)
                {
                    return Task.FromResult(StubHandler.Json("""{"mode":"default","fromName":"Init"}"""));
                }

                emailReadStarted.TrySetResult(true);
                return emailReadTcs.Task;
            }

            return Task.FromResult(StubHandler.Json(
                path.EndsWith("/login", StringComparison.Ordinal) ? """{"revision":"l1"}"""
                : path.EndsWith("/prefs", StringComparison.Ordinal) ? """{"revision":"p1"}"""
                : "{}"));
        });

        var store = new InMemorySessionStore(new SessionState("https://gates.example.com", "dks_test_token"));
        using var http = new HttpClient(handler);
        var api = new DoorkingApiClient(http, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks) { IsAdmin = true };

        await vm.LoadAsync("5550100");

        // Start reads BEFORE mutations begin.
        var camReadTask = vm.RefreshCamerasAsync();
        var emailReadTask = vm.RefreshGateEmailAsync();
        await camReadStarted.Task;
        await emailReadStarted.Task;

        vm.EmailMode = "smtp";
        vm.EmailFromName = "Draft";
        vm.EmailSmtpHost = "smtp.example.com";
        vm.EmailSmtpPort = 587;
        vm.EmailSmtpSecurity = "starttls";
        vm.EmailSmtpUsername = "user";
        vm.EmailSmtpPassword = "secret-password";
        vm.EmailFromAddress = "alerts@example.com";

        var camMutationTask = vm.SaveCamerasAsync(new SaveCameraSettingsRequest { Serial = "CAM-SAVED", Enabled = true });
        var emailMutationTask = vm.SaveGateEmailAsync();

        // Reads finish while mutations are still in flight.
        camReadTcs.SetResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent("""{"error":"Earlier cam read boom"}""", Encoding.UTF8, "application/json"),
        });
        emailReadTcs.SetResult(StubHandler.Json("""{"mode":"default","fromName":"Earlier Stale"}"""));

        Assert.False(await camReadTask);
        Assert.False(await emailReadTask);
        Assert.False(vm.HasCamerasLoadError);
        Assert.False(vm.HasGateEmailLoadError);
        Assert.Equal("Draft", vm.EmailFromName);
        Assert.Equal("secret-password", vm.EmailSmtpPassword);

        if (mutationSucceeds)
        {
            camMutationTcs.SetResult(StubHandler.Json("""{"settings":{"serial":"CAM-SAVED","enabled":true}}"""));
            emailMutationTcs.SetResult(StubHandler.Json("""{"mode":"smtp","fromName":"Draft","smtp":{"host":"smtp.example.com","port":587,"security":"starttls","username":"user","hasPassword":true,"fromAddress":"alerts@example.com"}}"""));
            Assert.NotNull(await camMutationTask);
            Assert.NotNull(await emailMutationTask);
            Assert.Equal("CAM-SAVED", vm.Cameras?.Serial);
            Assert.Equal(string.Empty, vm.EmailSmtpPassword);
            Assert.True(vm.EmailHasSavedPassword);
        }
        else
        {
            camMutationTcs.SetResult(new HttpResponseMessage(HttpStatusCode.BadGateway)
            {
                Content = new StringContent("""{"error":"Cam save boom"}""", Encoding.UTF8, "application/json"),
            });
            emailMutationTcs.SetResult(new HttpResponseMessage(HttpStatusCode.BadGateway)
            {
                Content = new StringContent("""{"error":"Email save boom"}""", Encoding.UTF8, "application/json"),
            });
            Assert.Null(await camMutationTask);
            Assert.Null(await emailMutationTask);
            Assert.Equal("CAM-INIT", vm.Cameras?.Serial);
            Assert.Equal("Draft", vm.EmailFromName);
            Assert.Equal("secret-password", vm.EmailSmtpPassword);
            Assert.Contains("Cam save boom", vm.ErrorMessage, StringComparison.Ordinal);
            Assert.Contains("Email save boom", vm.EmailStatusMessage, StringComparison.Ordinal);
        }

        Assert.True(vm.HasLoadedCameras);
        Assert.False(vm.HasCamerasLoadError);
        Assert.True(vm.HasLoadedGateEmail);
        Assert.False(vm.HasGateEmailLoadError);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SystemSettingsViewModel_DeleteGateDataAsync_GateSwitchMidDelete_DoesNotClobberNewGate(
        bool deleteSucceeds)
    {
        var deleteStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var deleteTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new StubHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Post && path == "/api/gates/5550100/delete-data")
            {
                deleteStarted.TrySetResult(true);
                return deleteTcs.Task;
            }

            if (path == "/api/gates/5550100/cameras")
            {
                return Task.FromResult(StubHandler.Json("""{"settings":{"serial":"CAM-A","enabled":true}}"""));
            }

            if (path == "/api/gates/5550100/email")
            {
                return Task.FromResult(StubHandler.Json("""{"mode":"smtp","fromName":"Email A"}"""));
            }

            if (path == "/api/gates/5550200/cameras")
            {
                return Task.FromResult(StubHandler.Json("""{"settings":{"serial":"CAM-B","enabled":true}}"""));
            }

            if (path == "/api/gates/5550200/email")
            {
                return Task.FromResult(StubHandler.Json("""{"mode":"smtp","fromName":"Email B"}"""));
            }

            return Task.FromResult(StubHandler.Json(
                path.EndsWith("/login", StringComparison.Ordinal) ? """{"revision":"l1"}"""
                : path.EndsWith("/prefs", StringComparison.Ordinal) ? """{"revision":"p1"}"""
                : "{}"));
        });

        var store = new InMemorySessionStore(new SessionState("https://gates.example.com", "dks_test_token"));
        using var http = new HttpClient(handler);
        var api = new DoorkingApiClient(http, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var resources = new GateResourceRegistry(api);
        var vm = new SystemSettingsViewModel(api, bridgeLocks, resources: resources) { IsAdmin = true };

        await vm.LoadAsync("5550100");
        var gateA = resources.ForGate("5550100");
        Assert.True(gateA.Cameras.HasBaseline);
        Assert.True(gateA.GateEmail.HasBaseline);

        var deleteTask = vm.DeleteGateDataAsync();
        await deleteStarted.Task;

        // Switch to gate B and edit an unsaved email draft while gate A delete is still in flight.
        await vm.LoadAsync("5550200");
        vm.EmailFromName = "Email B Draft";
        vm.EmailSmtpPassword = "b-secret-password";
        vm.BannerMessage = null;
        vm.ErrorMessage = null;

        deleteTcs.SetResult(deleteSucceeds
            ? StubHandler.Json("""{"ok":true}""")
            : new HttpResponseMessage(HttpStatusCode.BadGateway)
            {
                Content = new StringContent("""{"error":"Delete A boom"}""", Encoding.UTF8, "application/json"),
            });

        Assert.Equal(deleteSucceeds, await deleteTask);

        // Gate B's state, drafts, banner, and error must stay untouched.
        Assert.Equal("CAM-B", vm.Cameras?.Serial);
        Assert.True(vm.HasLoadedCameras);
        Assert.Equal("Email B Draft", vm.EmailFromName);
        Assert.Equal("b-secret-password", vm.EmailSmtpPassword);
        Assert.True(vm.HasLoadedGateEmail);
        Assert.Null(vm.BannerMessage);
        Assert.Null(vm.ErrorMessage);

        // Gate A's cached cameras/email are reset only when DELETE succeeded.
        Assert.Equal(!deleteSucceeds, gateA.Cameras.HasBaseline);
        Assert.Equal(!deleteSucceeds, gateA.GateEmail.HasBaseline);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VersionedResource_ConflictReloadOverlappingOrdinaryRead_AdoptsNewRevision(bool ordinaryReadFinishesFirst)
    {
        var loadCall = 0;
        var conflictReloadStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var conflictReloadTcs = new TaskCompletionSource<GatePrefsDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ordinaryReadStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ordinaryReadTcs = new TaskCompletionSource<GatePrefsDto>(TaskCreationOptions.RunContinuationsAsynchronously);

        var resource = new VersionedResource<GatePrefsDto>(
            gatePhone: "5550100",
            resourceLabel: "preferences",
            revisionSelector: static p => p.Revision,
            loadFunc: (_, _) =>
            {
                loadCall++;
                return loadCall switch
                {
                    1 => Task.FromResult(new GatePrefsDto { Revision = "rev-1" }),
                    2 => WaitConflictReloadAsync(),
                    _ => WaitOrdinaryReadAsync(),
                };
            },
            requiresRevision: true);

        Task<GatePrefsDto> WaitConflictReloadAsync()
        {
            conflictReloadStarted.TrySetResult(true);
            return conflictReloadTcs.Task;
        }

        Task<GatePrefsDto> WaitOrdinaryReadAsync()
        {
            ordinaryReadStarted.TrySetResult(true);
            return ordinaryReadTcs.Task;
        }

        Assert.Equal(ResourceLoadStatus.Loaded, await resource.LoadWithStatusAsync());

        var saveTask = resource.SaveAsync(
            "rev-1",
            (_, _) => Task.FromException<GatePrefsDto>(new DoorkingApiException(
                HttpStatusCode.Conflict,
                "Settings changed.",
                new ApiErrorResponse { Error = "Settings changed.", Code = "SETTINGS_CHANGED" })),
            static reply => reply);

        await conflictReloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var ordinaryReadTask = resource.LoadWithStatusAsync();
        await ordinaryReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        if (ordinaryReadFinishesFirst)
        {
            ordinaryReadTcs.SetResult(new GatePrefsDto { Revision = "rev-3" });
            Assert.Equal(ResourceLoadStatus.Loaded, await ordinaryReadTask);
            conflictReloadTcs.SetResult(new GatePrefsDto { Revision = "rev-2" });
        }
        else
        {
            conflictReloadTcs.SetResult(new GatePrefsDto { Revision = "rev-2" });
            ordinaryReadTcs.SetResult(new GatePrefsDto { Revision = "rev-3" });
            Assert.Equal(ResourceLoadStatus.Loaded, await ordinaryReadTask);
        }

        var saveResult = await saveTask;
        Assert.False(saveResult.Succeeded);
        Assert.True(saveResult.WasConflict);
        Assert.True(saveResult.Reloaded);
        Assert.Equal("rev-3", resource.Snapshot?.Revision);
        Assert.Null(resource.LoadError);
    }

    [Fact]
    public async Task SystemSettingsViewModel_EmailDraftAndPasswordSurviveDetachReattachWithSameOwner()
    {
        var handler = new StubHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Put && path.EndsWith("/email", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
                {
                    Content = new StringContent("""{"error":"SMTP boom"}""", Encoding.UTF8, "application/json"),
                });
            }

            if (path.EndsWith("/email", StringComparison.Ordinal))
            {
                return Task.FromResult(StubHandler.Json("""{"mode":"smtp","fromName":"Server Email","smtp":{"host":"smtp.example.com","port":587,"security":"starttls","username":"user","fromAddress":"gate@example.com"}}"""));
            }

            if (path.EndsWith("/cameras", StringComparison.Ordinal))
            {
                return Task.FromResult(StubHandler.Json("""{"settings":{"serial":"CAM-1","enabled":true}}"""));
            }

            return Task.FromResult(StubHandler.Json(
                path.EndsWith("/login", StringComparison.Ordinal) ? """{"revision":"l1"}"""
                : path.EndsWith("/prefs", StringComparison.Ordinal) ? """{"revision":"p1"}"""
                : "{}"));
        });

        var store = new InMemorySessionStore(new SessionState("https://gates.example.com", "dks_test_token"));
        using var http = new HttpClient(handler);
        var api = new DoorkingApiClient(http, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var resources = new GateResourceRegistry(api);
        var vm = new SystemSettingsViewModel(api, bridgeLocks, resources: resources) { IsAdmin = true };

        await vm.LoadAsync("5550100");
        vm.EmailFromName = "Draft Sender";
        vm.EmailSmtpPassword = "draft-secret-password";

        Assert.Null(await vm.SaveGateEmailAsync());
        Assert.True(vm.EmailStatusIsError);

        vm.DetachResourceEvents();
        vm.AttachResourceEvents();

        Assert.Equal("Draft Sender", vm.EmailFromName);
        Assert.Equal("draft-secret-password", vm.EmailSmtpPassword);
    }

    [Fact]
    public async Task SystemSettingsViewModel_RegistryClearedWhileDetached_ClearsCameraEmailAndPasswordOnReattach()
    {
        var camGetCount = 0;
        var emailGetCount = 0;
        var handler = new StubHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (path.EndsWith("/email", StringComparison.Ordinal))
            {
                emailGetCount++;
                return Task.FromResult(StubHandler.Json(
                    "{\"mode\":\"smtp\",\"fromName\":\"Server Email " + emailGetCount + "\",\"smtp\":{\"host\":\"smtp.example.com\",\"port\":587,\"security\":\"starttls\",\"username\":\"user\",\"fromAddress\":\"gate@example.com\"}}"));
            }

            if (path.EndsWith("/cameras", StringComparison.Ordinal))
            {
                camGetCount++;
                return Task.FromResult(StubHandler.Json(
                    "{\"settings\":{\"serial\":\"CAM-" + camGetCount + "\",\"enabled\":true}}"));
            }

            return Task.FromResult(StubHandler.Json(
                path.EndsWith("/login", StringComparison.Ordinal) ? """{"revision":"l1"}"""
                : path.EndsWith("/prefs", StringComparison.Ordinal) ? """{"revision":"p1"}"""
                : "{}"));
        });

        var store = new InMemorySessionStore(new SessionState("https://gates.example.com", "dks_test_token"));
        using var http = new HttpClient(handler);
        var api = new DoorkingApiClient(http, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var resources = new GateResourceRegistry(api);
        var vm = new SystemSettingsViewModel(api, bridgeLocks, resources: resources) { IsAdmin = true };

        Assert.False(vm.IsLoadedForGate("5550100"));

        await vm.LoadAsync("5550100");
        Assert.True(vm.IsLoadedForGate("5550100"));
        vm.EmailFromName = "Unsaved Email";
        vm.EmailSmtpPassword = "unsaved-password";
        Assert.NotNull(vm.Cameras);
        Assert.True(vm.HasLoadedCameras);
        Assert.True(vm.HasLoadedGateEmail);
        Assert.Equal(1, camGetCount);
        Assert.Equal(1, emailGetCount);

        vm.DetachResourceEvents();
        resources.Clear();
        vm.AttachResourceEvents();

        Assert.False(vm.IsLoadedForGate("5550100"));
        Assert.Null(vm.Cameras);
        Assert.False(vm.HasLoadedCameras);
        Assert.Null(vm.GateEmailSettings);
        Assert.False(vm.HasLoadedGateEmail);
        Assert.Equal(string.Empty, vm.EmailFromName);
        Assert.Equal(string.Empty, vm.EmailSmtpPassword);

        // Reloading the same phone and session after reattach must fetch fresh baselines.
        await vm.LoadAsync("5550100");
        Assert.True(vm.IsLoadedForGate("5550100"));
        Assert.Equal(2, camGetCount);
        Assert.Equal(2, emailGetCount);
        Assert.True(vm.HasLoadedCameras);
        Assert.True(vm.HasLoadedGateEmail);
        Assert.Equal("CAM-2", vm.Cameras?.Serial);
        Assert.Equal("Server Email 2", vm.EmailFromName);
    }

    [Theory]
    [InlineData("loaded")]
    [InlineData("failed")]
    [InlineData("cancelled")]
    [InlineData("superseded")]
    public async Task SystemSettingsViewModel_SaveCamerasAsync_EmptyReply_HandlesFollowUpGetStatus(string mode)
    {
        var camGetCall = 0;
        var reloadStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reloadTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new StubHandler((req, ct) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Put && path.EndsWith("/cameras", StringComparison.Ordinal))
            {
                return Task.FromResult(StubHandler.Json("""{"settings":null}"""));
            }

            if (path.EndsWith("/cameras", StringComparison.Ordinal))
            {
                camGetCall++;
                if (camGetCall == 1)
                {
                    return Task.FromResult(StubHandler.Json("""{"settings":{"serial":"CAM-INIT","enabled":true}}"""));
                }

                if (camGetCall == 2)
                {
                    reloadStarted.TrySetResult(true);
                    return mode switch
                    {
                        "loaded" => Task.FromResult(StubHandler.Json("""{"settings":{"serial":"CAM-RELOADED","enabled":true}}""")),
                        "failed" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
                        {
                            Content = new StringContent("""{"error":"Cam reload boom"}""", Encoding.UTF8, "application/json"),
                        }),
                        "cancelled" => WaitForCancelAsync(ct),
                        "superseded" => reloadTcs.Task,
                        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
                    };
                }

                return Task.FromResult(StubHandler.Json("""{"settings":{"serial":"CAM-NEWER","enabled":true}}"""));
            }

            return Task.FromResult(StubHandler.Json(
                path.EndsWith("/login", StringComparison.Ordinal) ? """{"revision":"l1"}"""
                : path.EndsWith("/prefs", StringComparison.Ordinal) ? """{"revision":"p1"}"""
                : "{}"));
        });

        static async Task<HttpResponseMessage> WaitForCancelAsync(CancellationToken token)
        {
            await Task.Delay(Timeout.Infinite, token);
            return StubHandler.Json("{}");
        }

        var store = new InMemorySessionStore(new SessionState("https://gates.example.com", "dks_test_token"));
        using var http = new HttpClient(handler);
        var api = new DoorkingApiClient(http, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks) { IsAdmin = true };

        await vm.LoadAsync("5550100");
        using var cts = new CancellationTokenSource();
        var saveTask = vm.SaveCamerasAsync(new SaveCameraSettingsRequest { Serial = "CAM-SAVED", Enabled = true }, cts.Token);

        await reloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (mode == "cancelled")
        {
            cts.Cancel();
        }
        else if (mode == "superseded")
        {
            Assert.True(await vm.RefreshCamerasAsync());
            reloadTcs.SetResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }

        var saved = await saveTask;
        switch (mode)
        {
            case "loaded":
                Assert.Equal("CAM-RELOADED", saved?.Serial);
                Assert.Equal("CAM-RELOADED", vm.Cameras?.Serial);
                Assert.Null(vm.ErrorMessage);
                break;
            case "superseded":
                Assert.Equal("CAM-NEWER", saved?.Serial);
                Assert.Equal("CAM-NEWER", vm.Cameras?.Serial);
                Assert.Null(vm.ErrorMessage);
                break;
            case "failed":
                Assert.Null(saved);
                Assert.Contains("saved", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("could not be loaded", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("Cam reload boom", vm.ErrorMessage, StringComparison.Ordinal);
                break;
            case "cancelled":
                Assert.Null(saved);
                Assert.Contains("saved", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("could not be loaded", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);
                Assert.False(vm.HasLoadedCameras);
                Assert.False(vm.CanSaveCameras);
                Assert.True(vm.HasCamerasLoadError);
                Assert.False(string.IsNullOrWhiteSpace(vm.CamerasLoadError));

                Assert.True(await vm.RefreshCamerasAsync());
                Assert.True(vm.HasLoadedCameras);
                Assert.True(vm.CanSaveCameras);
                Assert.False(vm.HasCamerasLoadError);
                Assert.Equal("CAM-NEWER", vm.Cameras?.Serial);
                break;
        }
    }

    [Theory]
    [InlineData("loaded")]
    [InlineData("failed")]
    [InlineData("cancelled")]
    [InlineData("superseded")]
    public async Task SystemSettingsViewModel_ResetGateEmailAsync_EmptyReply_HandlesFollowUpGetStatus(string mode)
    {
        var emailGetCall = 0;
        var reloadStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reloadTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new StubHandler((req, ct) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Delete && path.EndsWith("/email", StringComparison.Ordinal))
            {
                return Task.FromResult(StubHandler.Json("""{"ok":true}"""));
            }

            if (path.EndsWith("/email", StringComparison.Ordinal))
            {
                emailGetCall++;
                if (emailGetCall == 1)
                {
                    return Task.FromResult(StubHandler.Json("""{"mode":"smtp","fromName":"Email Initial"}"""));
                }

                if (emailGetCall == 2)
                {
                    reloadStarted.TrySetResult(true);
                    return mode switch
                    {
                        "loaded" => Task.FromResult(StubHandler.Json("""{"mode":"platform","fromName":"Email Reloaded"}""")),
                        "failed" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
                        {
                            Content = new StringContent("""{"error":"Email reload boom"}""", Encoding.UTF8, "application/json"),
                        }),
                        "cancelled" => WaitForCancelAsync(ct),
                        "superseded" => reloadTcs.Task,
                        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
                    };
                }

                return Task.FromResult(StubHandler.Json("""{"mode":"platform","fromName":"Email Newer"}"""));
            }

            return Task.FromResult(StubHandler.Json(
                path.EndsWith("/login", StringComparison.Ordinal) ? """{"revision":"l1"}"""
                : path.EndsWith("/prefs", StringComparison.Ordinal) ? """{"revision":"p1"}"""
                : "{}"));
        });

        static async Task<HttpResponseMessage> WaitForCancelAsync(CancellationToken token)
        {
            await Task.Delay(Timeout.Infinite, token);
            return StubHandler.Json("{}");
        }

        var store = new InMemorySessionStore(new SessionState("https://gates.example.com", "dks_test_token"));
        using var http = new HttpClient(handler);
        var api = new DoorkingApiClient(http, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks) { IsAdmin = true };

        await vm.LoadAsync("5550100");
        using var cts = new CancellationTokenSource();
        var resetTask = vm.ResetGateEmailAsync(cts.Token);

        await reloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (mode == "cancelled")
        {
            cts.Cancel();
        }
        else if (mode == "superseded")
        {
            Assert.True(await vm.RefreshGateEmailAsync());
            reloadTcs.SetResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }

        var ok = await resetTask;
        switch (mode)
        {
            case "loaded":
                Assert.True(ok);
                Assert.Equal("Email Reloaded", vm.EmailFromName);
                Assert.False(vm.EmailStatusIsError);
                break;
            case "superseded":
                Assert.True(ok);
                Assert.Equal("Email Newer", vm.EmailFromName);
                Assert.False(vm.EmailStatusIsError);
                break;
            case "failed":
                Assert.False(ok);
                Assert.True(vm.EmailStatusIsError);
                Assert.Contains("reset", vm.EmailStatusMessage, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("could not be loaded", vm.EmailStatusMessage, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("Email reload boom", vm.EmailStatusMessage, StringComparison.Ordinal);
                break;
            case "cancelled":
                Assert.False(ok);
                Assert.True(vm.EmailStatusIsError);
                Assert.Contains("reset", vm.EmailStatusMessage, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("could not be loaded", vm.EmailStatusMessage, StringComparison.OrdinalIgnoreCase);
                Assert.False(vm.HasLoadedGateEmail);
                Assert.False(vm.CanSaveGateEmail);
                Assert.True(vm.HasGateEmailLoadError);
                Assert.False(string.IsNullOrWhiteSpace(vm.GateEmailLoadError));

                Assert.True(await vm.RefreshGateEmailAsync());
                Assert.True(vm.HasLoadedGateEmail);
                Assert.True(vm.CanSaveGateEmail);
                Assert.False(vm.HasGateEmailLoadError);
                Assert.Equal("Email Newer", vm.EmailFromName);
                break;
        }
    }

    [Fact]
    public async Task SystemSettingsViewModel_DeleteGateDataDuringRefresh_ReloadsBaselinesOnNextLoad()
    {
        var camGetCount = 0;
        var emailGetCount = 0;
        var refreshCamStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshCamTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new StubHandler((req, ct) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Post && path == "/api/gates/5550100/delete-data")
            {
                return Task.FromResult(StubHandler.Json("""{"ok":true}"""));
            }

            if (path.EndsWith("/cameras", StringComparison.Ordinal))
            {
                camGetCount++;
                if (camGetCount == 2)
                {
                    refreshCamStarted.TrySetResult(true);
                    return refreshCamTcs.Task.WaitAsync(ct);
                }

                return Task.FromResult(StubHandler.Json(
                    "{\"settings\":{\"serial\":\"CAM-" + camGetCount + "\",\"enabled\":true}}"));
            }

            if (path.EndsWith("/email", StringComparison.Ordinal))
            {
                emailGetCount++;
                return Task.FromResult(StubHandler.Json(
                    "{\"mode\":\"smtp\",\"fromName\":\"Email " + emailGetCount + "\"}"));
            }

            return Task.FromResult(StubHandler.Json(
                path.EndsWith("/login", StringComparison.Ordinal) ? """{"revision":"l1"}"""
                : path.EndsWith("/prefs", StringComparison.Ordinal) ? """{"revision":"p1"}"""
                : "{}"));
        });

        var store = new InMemorySessionStore(new SessionState("https://gates.example.com", "dks_test_token"));
        using var http = new HttpClient(handler);
        var api = new DoorkingApiClient(http, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var resources = new GateResourceRegistry(api);
        var vm = new SystemSettingsViewModel(api, bridgeLocks, resources: resources) { IsAdmin = true };

        await vm.LoadAsync("5550100");
        var gate = resources.ForGate("5550100");
        Assert.Equal(1, camGetCount);
        Assert.Equal(1, emailGetCount);

        var refreshTask = vm.RefreshAsync();
        await refreshCamStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(await vm.DeleteGateDataAsync());
        Assert.False(gate.Cameras.HasBaseline);
        Assert.False(gate.GateEmail.HasBaseline);

        refreshCamTcs.SetResult(StubHandler.Json("""{"settings":{"serial":"CAM-STALE-REFRESH","enabled":true}}"""));
        await refreshTask;

        var camCallsBeforeReload = camGetCount;
        var emailCallsBeforeReload = emailGetCount;
        await vm.LoadAsync("5550100");

        Assert.True(camGetCount > camCallsBeforeReload);
        Assert.True(emailGetCount > emailCallsBeforeReload);
        Assert.True(gate.Cameras.HasBaseline);
        Assert.True(gate.GateEmail.HasBaseline);
        Assert.Equal($"CAM-{camGetCount}", vm.Cameras?.Serial);
        Assert.Equal($"Email {emailGetCount}", vm.EmailFromName);
    }

    private static async Task<bool> RefreshFullAsync(SystemSettingsViewModel vm)
    {
        await vm.RefreshAsync();
        return true;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);

        public static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
    }
}
