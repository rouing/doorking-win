using System.Net;
using System.Text.Json;
using Doorking.Core.Auth;
using Doorking.Core.Bridge;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class Wave6HardeningTests
{
    private const string SampleInviteJson =
        """{"id":"inv-1","phone":"5550100","targetUsername":"alex","role":"editor","portalCode":null,"invitedBy":"admin","invitedByKind":"user","status":"pending","createdAt":"2026-12-29T10:00:00Z","expiresAt":"2027-01-05T10:00:00Z","respondedAt":null}""";

    private static (DoorkingApiClient Api, InMemorySessionStore Store, StubHttpMessageHandler Stub) CreateApi(
        Func<HttpRequestMessage, HttpResponseMessage> handler)
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "tok-synthetic"));
        var stub = new StubHttpMessageHandler(handler);
        var http = new HttpClient(stub);
        var api = new DoorkingApiClient(http, store);
        return (api, store, stub);
    }

    private static BridgeDeviceInfo MakeBridge() => new()
    {
        Id = "0123456789abcdef",
        Name = "Front Bridge",
        BoardVariant = "p4-eth",
        Firmware = "1.20.0",
    };

    [Fact]
    public void DoorkingJsonContext_RoundTripsNewHardeningDtos()
    {
        var session = JsonSerializer.Deserialize(
            """{"loggedIn":true,"user":"admin","isServerAdmin":true,"pendingShareInviteCount":3}""",
            DoorkingJsonContext.Default.SessionResponse);
        Assert.NotNull(session);
        Assert.True(session.IsServerAdmin);
        Assert.Equal(3, session.PendingShareInviteCount);

        var me = JsonSerializer.Deserialize(
            """{"username":"admin","isServerAdmin":true,"pendingShareInviteCount":2}""",
            DoorkingJsonContext.Default.MeProfileDto);
        Assert.NotNull(me);
        Assert.True(me.IsServerAdmin);
        Assert.Equal(2, me.PendingShareInviteCount);

        var invite = JsonSerializer.Deserialize(SampleInviteJson, DoorkingJsonContext.Default.GateShareInvite);
        Assert.NotNull(invite);
        Assert.Equal("inv-1", invite.Id);
        Assert.Equal("5550100", invite.Phone);
        Assert.Equal("alex", invite.TargetUsername);
        Assert.Equal("editor", invite.Role);
        Assert.Null(invite.PortalCode);
        Assert.Equal("pending", invite.Status);
        Assert.Null(invite.RespondedAt);

        var share200 = JsonSerializer.Deserialize(
            """{"users":[{"username":"alex","role":"editor"}],"invited":false}""",
            DoorkingJsonContext.Default.ShareGateResult);
        Assert.NotNull(share200);
        Assert.False(share200.Invited);
        Assert.Null(share200.ShareInvite);
        Assert.Single(share200.Users);

        var share202 = JsonSerializer.Deserialize(
            $$"""{"users":[],"invited":true,"shareInvite":{{SampleInviteJson}}}""",
            DoorkingJsonContext.Default.ShareGateResult);
        Assert.NotNull(share202);
        Assert.True(share202.Invited);
        Assert.Equal("inv-1", share202.ShareInvite?.Id);

        var invitesResp = JsonSerializer.Deserialize(
            $$"""{"invites":[{{SampleInviteJson}}]}""",
            DoorkingJsonContext.Default.ShareInvitesResponse);
        Assert.NotNull(invitesResp);
        Assert.Single(invitesResp.Invites);

        var release = JsonSerializer.Deserialize(
            """{"id":"rel-1","boardVariant":"p4-eth","version":"1.20.2","sha256":"abc","sizeBytes":1024,"createdAt":"2026-12-29T10:00:00Z","gatePhone":"5550100","source":"custom"}""",
            DoorkingJsonContext.Default.BridgeOtaRelease);
        Assert.NotNull(release);
        Assert.Equal("5550100", release.GatePhone);
        Assert.Equal("custom", release.Source);

        var delReqJson = JsonSerializer.Serialize(new DeleteAccountRequest(), DoorkingJsonContext.Default.DeleteAccountRequest);
        Assert.Contains("\"confirm\":true", delReqJson, StringComparison.Ordinal);

        var delResp = JsonSerializer.Deserialize("""{"deleted":true}""", DoorkingJsonContext.Default.DeleteAccountResponse);
        Assert.True(delResp?.Deleted);

        var apiErr = JsonSerializer.Deserialize(
            """{"error":"Re-auth required","code":"REAUTH_REQUIRED","reauthProvider":true}""",
            DoorkingJsonContext.Default.ApiErrorResponse);
        Assert.NotNull(apiErr);
        Assert.Equal("REAUTH_REQUIRED", apiErr.Code);
        Assert.True(apiErr.ReauthProvider);
    }

    [Fact]
    public async Task DoorkingApiClient_ShareInvitesAndGateOtaAndDeleteMe()
    {
        var shareAttempt = 0;
        var (api, _, stub) = CreateApi(req =>
        {
            var key = $"{req.Method.Method} {req.RequestUri!.AbsolutePath}{req.RequestUri.Query}";
            return key switch
            {
                "POST /api/gates/5550100/share" => ++shareAttempt == 1
                    ? StubHttpMessageHandler.JsonResponse("""{"users":[{"username":"alex","role":"editor"}],"invited":false}""", HttpStatusCode.OK)
                    : StubHttpMessageHandler.JsonResponse($$"""{"users":[],"invited":true,"shareInvite":{{SampleInviteJson}}}""", HttpStatusCode.Accepted),
                "GET /api/gates/5550100/share-invites" => StubHttpMessageHandler.JsonResponse($$"""{"invites":[{{SampleInviteJson}}]}"""),
                "DELETE /api/gates/5550100/share-invites/inv-1" => StubHttpMessageHandler.JsonResponse("""{"invites":[]}"""),
                "GET /api/me/share-invites" => StubHttpMessageHandler.JsonResponse($$"""{"invites":[{{SampleInviteJson}}]}"""),
                "POST /api/me/share-invites/inv-1/accept" => StubHttpMessageHandler.JsonResponse($$"""{"shareInvite":{{SampleInviteJson}}}"""),
                "POST /api/me/share-invites/inv-1/decline" => StubHttpMessageHandler.JsonResponse($$"""{"shareInvite":{{SampleInviteJson}}}"""),
                "GET /api/admin/bridge-ota/releases?boardVariant=p4-eth&gatePhone=5550100" => StubHttpMessageHandler.JsonResponse(
                    """{"releases":[{"id":"rel-g","boardVariant":"p4-eth","version":"1.20.2","sha256":"abc","sizeBytes":512,"createdAt":"2026-12-29T00:00:00Z","gatePhone":"5550100","source":"custom"}]}"""),
                "POST /api/gates/5550100/bridges/ota/releases" => StubHttpMessageHandler.JsonResponse(
                    """{"release":{"id":"rel-up","boardVariant":"p4-eth","version":"1.20.3","sha256":"abc","sizeBytes":16,"createdAt":"2026-12-29T00:00:00Z","gatePhone":"5550100","source":"custom"}}""",
                    HttpStatusCode.Created),
                "DELETE /api/me" => StubHttpMessageHandler.JsonResponse("""{"deleted":true}"""),
                _ => StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound),
            };
        });

        var share200 = await api.ShareGateAsync("5550100", new ShareGateRequest("alex", "editor"));
        Assert.False(share200.Invited);
        Assert.Single(share200.Users);

        var share202 = await api.ShareGateAsync("5550100", new ShareGateRequest("alex", "editor"));
        Assert.True(share202.Invited);
        Assert.Equal("inv-1", share202.ShareInvite?.Id);

        Assert.Single((await api.ListGateShareInvitesAsync("5550100")).Invites);
        Assert.Empty((await api.RevokeGateShareInviteAsync("5550100", "inv-1")).Invites);
        Assert.Single((await api.ListMyShareInvitesAsync()).Invites);
        Assert.Equal("inv-1", (await api.AcceptShareInviteAsync("inv-1")).ShareInvite.Id);
        var acceptRequest = stub.Requests.Last();
        Assert.Equal("{}", acceptRequest.Body);
        Assert.Equal("application/json", acceptRequest.ContentType);

        Assert.Equal("inv-1", (await api.DeclineShareInviteAsync("inv-1")).ShareInvite.Id);
        var declineRequest = stub.Requests.Last();
        Assert.Equal("{}", declineRequest.Body);
        Assert.Equal("application/json", declineRequest.ContentType);

        var scoped = await api.ListBridgeOtaReleasesAsync("p4-eth", "5550100", CancellationToken.None);
        Assert.Single(scoped);
        Assert.Equal("5550100", scoped[0].GatePhone);
        Assert.Equal("custom", scoped[0].Source);

        var uploaded = await api.UploadGateBridgeOtaReleaseAsync("5550100", new UploadBridgeOtaRequest
        {
            Version = "1.20.3",
            BoardVariant = "p4-eth",
            BinaryBase64 = Convert.ToBase64String([1, 2, 3, 4]),
        });
        Assert.Equal("rel-up", uploaded.Release.Id);

        var deleted = await api.DeleteMeAsync();
        Assert.True(deleted.Deleted);
        var deleteRequest = stub.Requests.Last();
        Assert.Equal(HttpMethod.Delete, deleteRequest.Method);
        Assert.Contains("\"confirm\":true", deleteRequest.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, """{"error":"reauth","code":"REAUTH_REQUIRED","reauthProvider":true}""", "REAUTH_REQUIRED", true)]
    [InlineData(HttpStatusCode.Conflict, """{"error":"last gate admin","code":"LAST_GATE_ADMIN"}""", "LAST_GATE_ADMIN", false)]
    [InlineData(HttpStatusCode.Conflict, """{"error":"last server admin","code":"LAST_SERVER_ADMIN"}""", "LAST_SERVER_ADMIN", false)]
    [InlineData(HttpStatusCode.Conflict, """{"error":"changed","code":"ACCOUNT_ACCESS_CHANGED"}""", "ACCOUNT_ACCESS_CHANGED", false)]
    public async Task DoorkingApiClient_DeleteMe_PreservesApiErrorCodeAndReauthProvider(
        HttpStatusCode status,
        string body,
        string expectedCode,
        bool expectedReauth)
    {
        var (api, _, _) = CreateApi(_ => StubHttpMessageHandler.JsonResponse(body, status));
        var ex = await Assert.ThrowsAsync<DoorkingApiException>(() => api.DeleteMeAsync());
        Assert.Equal(status, ex.StatusCode);
        Assert.Equal(expectedCode, ex.ErrorResponse?.Code);
        Assert.Equal(expectedReauth, ex.ErrorResponse?.ReauthProvider == true);
    }

    [Fact]
    public async Task DoorkingApiClient_AcceptAdminShareInvite_ReplaysEmptyJsonOnStepUp()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "tok-synthetic"));
        var coordinator = new DoorkingAuthHandlerTests.FakeStepUpCoordinator(result: true);
        var attempt = 0;
        var stub = new StubHttpMessageHandler(_ => ++attempt == 1
            ? StubHttpMessageHandler.JsonResponse(
                """{"error":"Step-up needed","stepUp":true,"canUsePassword":true}""",
                HttpStatusCode.Forbidden)
            : StubHttpMessageHandler.JsonResponse($$"""{"shareInvite":{{SampleInviteJson}}}"""));
        using var handler = new DoorkingAuthHandler(store, stub, coordinator);
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var api = new DoorkingApiClient(http, store);

        var reply = await api.AcceptShareInviteAsync("inv-1");
        Assert.Equal("inv-1", reply.ShareInvite.Id);
        Assert.Single(coordinator.Challenges);
        Assert.Equal(2, stub.Requests.Count);
        Assert.All(stub.Requests, r =>
        {
            Assert.Equal("{}", r.Body);
            Assert.Equal("application/json", r.ContentType);
        });
    }

    [Fact]
    public async Task AccountSettingsViewModel_AcceptStaffInvite_RefreshesSessionAndFlipsResidentOnly()
    {
        var sessionFail = false;
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "tok-synthetic"));
        var stub = new StubHttpMessageHandler(req =>
        {
            var key = $"{req.Method.Method} {req.RequestUri!.AbsolutePath}";
            return key switch
            {
                "POST /api/me/share-invites/inv-1/accept" => StubHttpMessageHandler.JsonResponse($$"""{"shareInvite":{{SampleInviteJson}}}"""),
                "GET /api/session" when sessionFail => StubHttpMessageHandler.JsonResponse("""{"error":"boom"}""", HttpStatusCode.InternalServerError),
                "GET /api/session" => StubHttpMessageHandler.JsonResponse(
                    """{"loggedIn":true,"user":"alex","isResidentOnly":false,"hasPortalUnit":true}"""),
                _ => StubHttpMessageHandler.JsonResponse("""{}"""),
            };
        });
        using var handler = new DoorkingAuthHandler(store, stub);
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var api = new DoorkingApiClient(http, store);
        using var shell = new AppShellViewModel(api, store, handler)
        {
            Session = new SessionResponse { LoggedIn = true, User = "alex", IsResidentOnly = true, HasPortalUnit = true },
        };
        var vm = new AccountSettingsViewModel(api, store, shell);
        vm.MyShareInvites.Add(new GateShareInvite { Id = "inv-1", Phone = "5550100", Role = "editor" });

        Assert.True(await vm.AcceptShareInviteAsync("inv-1"));
        Assert.False(shell.Session.IsResidentOnly);
        Assert.False(store.Current.CachedUserIsResidentOnly);

        sessionFail = true;
        vm.MyShareInvites.Add(new GateShareInvite { Id = "inv-1", Phone = "5550100", Role = "editor" });
        Assert.True(await vm.AcceptShareInviteAsync("inv-1"));
        Assert.Empty(vm.MyShareInvites);
    }

    [Fact]
    public async Task SystemSettingsViewModel_ShareGate202_Revoke_AndErrorMapping()
    {
        var errorCode = (string?)null;
        var putPromote202 = false;
        var putWarning200 = false;
        var (api, _, _) = CreateApi(req =>
        {
            var key = $"{req.Method.Method} {req.RequestUri!.AbsolutePath}";
            if (key == "POST /api/gates/5550100/share")
            {
                return StubHttpMessageHandler.JsonResponse(
                    $$"""{"users":[],"invited":true,"shareInvite":{{SampleInviteJson}}}""",
                    HttpStatusCode.Accepted);
            }

            if (key == "GET /api/gates/5550100/share-invites")
            {
                return StubHttpMessageHandler.JsonResponse($$"""{"invites":[{{SampleInviteJson}}]}""");
            }

            if (key == "DELETE /api/gates/5550100/share-invites/inv-1")
            {
                return StubHttpMessageHandler.JsonResponse("""{"invites":[]}""");
            }

            if (key == "PUT /api/gates/5550100/users/alex")
            {
                if (putPromote202)
                {
                    return StubHttpMessageHandler.JsonResponse(
                        $$"""{"users":[{"username":"alex","role":"resident"}],"invited":true,"shareInvite":{{SampleInviteJson}}}""",
                        HttpStatusCode.Accepted);
                }

                if (putWarning200)
                {
                    return StubHttpMessageHandler.JsonResponse(
                        """{"users":[{"username":"alex","role":"editor"}],"warning":"Check SSO mapping"}""",
                        HttpStatusCode.OK);
                }

                if (errorCode is not null)
                {
                    var status = errorCode == "USER_SHARED_ACROSS_GATES" ? HttpStatusCode.Conflict : HttpStatusCode.Forbidden;
                    return StubHttpMessageHandler.JsonResponse(
                        $$"""{"error":"blocked","code":"{{errorCode}}"}""",
                        status);
                }
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });

        using var locks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, locks) { GatePhone = "5550100" };
        vm.ApplySessionContext(new SessionResponse { IsServerAdmin = true });

        await vm.ShareGateAsync("alex", "editor");
        Assert.Equal("Invitation sent — waiting for recipient to accept.", vm.BannerMessage);
        Assert.Single(vm.PendingShareInvites);

        await vm.RevokeShareInviteAsync("inv-1");
        Assert.Empty(vm.PendingShareInvites);
        Assert.Equal("Share invitation revoked.", vm.BannerMessage);

        putPromote202 = true;
        var promoted = await vm.UpdateGateUserAsync("alex", new UpdateGateUserRequest { Role = "editor" });
        Assert.True(promoted?.Invited);
        Assert.Equal("inv-1", promoted?.ShareInvite?.Id);
        Assert.Equal("Invitation sent — waiting for recipient to accept.", vm.BannerMessage);
        Assert.Single(vm.PendingShareInvites);
        putPromote202 = false;

        putWarning200 = true;
        var warned = await vm.UpdateGateUserAsync("alex", new UpdateGateUserRequest { Role = "editor" });
        Assert.Equal("Check SSO mapping", warned?.Warning);
        Assert.Equal("Check SSO mapping", vm.WarningMessage);
        Assert.Equal("Updated user alex.", vm.BannerMessage);
        putWarning200 = false;

        errorCode = "USER_SHARED_ACROSS_GATES";
        await vm.UpdateGateUserAsync("alex", new UpdateGateUserRequest { Role = "readonly" });
        Assert.Contains("other gates", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        errorCode = "SERVER_ADMIN_REQUIRED";
        await vm.UpdateGateUserAsync("alex", new UpdateGateUserRequest { Role = "readonly" });
        Assert.Contains("server administrator", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AccountSettingsViewModel_ShareInvitesAndDeleteAccountErrorsAndSignOut()
    {
        var deleteResponse = (HttpStatusCode.OK, """{"deleted":true}""");
        var (api, store, _) = CreateApi(req =>
        {
            var key = $"{req.Method.Method} {req.RequestUri!.AbsolutePath}";
            return key switch
            {
                "GET /api/me" => StubHttpMessageHandler.JsonResponse("""{"username":"alex","pendingShareInviteCount":1}"""),
                "GET /api/me/share-invites" => StubHttpMessageHandler.JsonResponse($$"""{"invites":[{{SampleInviteJson}}]}"""),
                "POST /api/me/share-invites/inv-1/accept" => StubHttpMessageHandler.JsonResponse($$"""{"shareInvite":{{SampleInviteJson}}}"""),
                "POST /api/me/share-invites/inv-1/decline" => StubHttpMessageHandler.JsonResponse($$"""{"shareInvite":{{SampleInviteJson}}}"""),
                "DELETE /api/me" => StubHttpMessageHandler.JsonResponse(deleteResponse.Item2, deleteResponse.Item1),
                _ => StubHttpMessageHandler.JsonResponse("""{}"""),
            };
        });

        var vm = new AccountSettingsViewModel(api, store);
        await vm.LoadAsync();
        Assert.Single(vm.MyShareInvites);

        Assert.True(await vm.AcceptShareInviteAsync("inv-1"));
        Assert.Empty(vm.MyShareInvites);
        Assert.Contains("5550100", vm.BannerMessage, StringComparison.Ordinal);

        await vm.RefreshAsync();
        Assert.Single(vm.MyShareInvites);
        Assert.True(await vm.DeclineShareInviteAsync("inv-1"));
        Assert.Empty(vm.MyShareInvites);

        deleteResponse = (HttpStatusCode.Forbidden, """{"error":"reauth","code":"REAUTH_REQUIRED","reauthProvider":true}""");
        Assert.False(await vm.DeleteAccountAsync());
        Assert.Contains("provider", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.True(store.Current.HasToken);

        deleteResponse = (HttpStatusCode.Conflict, """{"error":"last gate","code":"LAST_GATE_ADMIN"}""");
        Assert.False(await vm.DeleteAccountAsync());
        Assert.Contains("last administrator on one or more gates", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        deleteResponse = (HttpStatusCode.Conflict, """{"error":"last server","code":"LAST_SERVER_ADMIN"}""");
        Assert.False(await vm.DeleteAccountAsync());
        Assert.Contains("last server administrator", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        deleteResponse = (HttpStatusCode.Conflict, """{"error":"changed","code":"ACCOUNT_ACCESS_CHANGED"}""");
        Assert.False(await vm.DeleteAccountAsync());
        Assert.Contains("gate access changed", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        deleteResponse = (HttpStatusCode.OK, """{"deleted":true}""");
        Assert.True(await vm.DeleteAccountAsync());
        Assert.False(store.Current.HasToken);
    }

    [Fact]
    public async Task BridgeAdminViewModel_LoadsAndImportsGithubForGateAdmins_AndUploadsCustomOta()
    {
        var githubLatestCalls = 0;
        var (api, _, stub) = CreateApi(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/admin/bridge-ota/releases")
            {
                return StubHttpMessageHandler.JsonResponse(
                    """{"releases":[{"id":"rel-1","boardVariant":"p4-eth","version":"1.20.1","sha256":"abc","sizeBytes":100,"createdAt":"2026-12-29T00:00:00Z","gatePhone":null,"source":"github"}]}""");
            }

            if (path == "/api/bridge/ota-releases/github-latest")
            {
                githubLatestCalls++;
                return StubHttpMessageHandler.JsonResponse("""{"tag":"v1.20.1","publishedAt":"2026-12-29T00:00:00Z","variants":[]}""");
            }

            if (path == "/api/bridge/ota-releases/github-import")
            {
                return StubHttpMessageHandler.JsonResponse(
                    """{"tag":"v1.20.1","imported":[{"id":"rel-gh","version":"1.20.1","boardVariant":"p4-eth","sizeBytes":100,"createdAt":"2026-12-29T00:00:00Z"}],"skipped":[]}""");
            }

            if (path.EndsWith("/ota/status", StringComparison.Ordinal))
            {
                return StubHttpMessageHandler.JsonResponse("""{"ota":{"state":"idle"}}""");
            }

            if (req.Method == HttpMethod.Post && path == "/api/gates/5550100/bridges/ota/releases")
            {
                return StubHttpMessageHandler.JsonResponse(
                    """{"release":{"id":"rel-custom","boardVariant":"p4-eth","version":"1.20.2-custom","sha256":"abc","sizeBytes":16,"createdAt":"2026-12-29T00:00:00Z","gatePhone":"5550100","source":"custom"}}""",
                    HttpStatusCode.Created);
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });

        using var locks = new BridgeAdminLockRegistry();
        using var vm = new BridgeAdminViewModel(api, locks);
        vm.Initialize("5550100", MakeBridge(), initialTab: BridgeAdminTab.Ota);

        var selectedNotifications = new List<IReadOnlyList<string>>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BridgeAdminViewModel.SelectedReleaseId))
            {
                selectedNotifications.Add(vm.OtaReleases.Select(r => r.Id).ToList());
            }
        };

        await vm.LoadOtaTabAsync();
        Assert.Equal(1, githubLatestCalls);
        Assert.Contains(stub.Requests, r => r.RequestUri!.Query.Contains("gatePhone=5550100", StringComparison.Ordinal));
        Assert.Equal("rel-1", vm.SelectedReleaseId);

        var imported = await vm.ImportGithubReleaseAsync();
        Assert.NotNull(imported);
        Assert.Equal("rel-1", vm.SelectedReleaseId);

        var uploaded = await vm.UploadCustomOtaReleaseAsync("1.20.2-custom", "p4-eth", new byte[16], "test build");
        Assert.NotNull(uploaded);
        Assert.Equal("rel-custom", vm.SelectedReleaseId);
        Assert.Equal("5550100", vm.OtaReleases[0].GatePhone);
        Assert.Contains("rel-custom", selectedNotifications.Last());
    }

    [Fact]
    public async Task BridgeAdminViewModel_OverlappingLoadOtaAfterUploadAndGithubImport_KeepsNewestReleaseAndFeedback()
    {
        var releaseOldJson = """{"releases":[{"id":"rel-old","boardVariant":"p4-eth","version":"1.20.0","sha256":"aaa","sizeBytes":100,"createdAt":"2026-12-28T00:00:00Z","gatePhone":null,"source":"github"}]}""";
        var releaseUploadedJson = """{"releases":[{"id":"rel-custom","boardVariant":"p4-eth","version":"1.20.2-custom","sha256":"abc","sizeBytes":16,"createdAt":"2026-12-29T00:00:00Z","gatePhone":"5550100","source":"custom"},{"id":"rel-old","boardVariant":"p4-eth","version":"1.20.0","sha256":"aaa","sizeBytes":100,"createdAt":"2026-12-28T00:00:00Z","gatePhone":null,"source":"github"}]}""";
        var releaseImportedJson = """{"releases":[{"id":"rel-gh","boardVariant":"p4-eth","version":"1.20.3","sha256":"def","sizeBytes":100,"createdAt":"2026-12-29T01:00:00Z","gatePhone":null,"source":"github"},{"id":"rel-custom","boardVariant":"p4-eth","version":"1.20.2-custom","sha256":"abc","sizeBytes":16,"createdAt":"2026-12-29T00:00:00Z","gatePhone":"5550100","source":"custom"}]}""";

        var currentReleasesJson = releaseOldJson;
        var githubLatestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var githubLatestGate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "tok-synthetic"));
        var stub = new StubHttpMessageHandler(async (req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/admin/bridge-ota/releases")
            {
                return StubHttpMessageHandler.JsonResponse(currentReleasesJson);
            }

            if (path == "/api/bridge/ota-releases/github-latest")
            {
                githubLatestStarted.TrySetResult();
                return await githubLatestGate.Task;
            }

            if (path == "/api/bridge/ota-releases/github-import")
            {
                return StubHttpMessageHandler.JsonResponse(
                    """{"tag":"v1.20.3","imported":[{"id":"rel-gh","version":"1.20.3","boardVariant":"p4-eth","sizeBytes":100,"createdAt":"2026-12-29T01:00:00Z"}],"skipped":[]}""");
            }

            if (path.EndsWith("/ota/status", StringComparison.Ordinal))
            {
                return StubHttpMessageHandler.JsonResponse("""{"ota":{"state":"idle"}}""");
            }

            if (req.Method == HttpMethod.Post && path == "/api/gates/5550100/bridges/ota/releases")
            {
                return StubHttpMessageHandler.JsonResponse(
                    """{"release":{"id":"rel-custom","boardVariant":"p4-eth","version":"1.20.2-custom","sha256":"abc","sizeBytes":16,"createdAt":"2026-12-29T00:00:00Z","gatePhone":"5550100","source":"custom"}}""",
                    HttpStatusCode.Created);
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });
        var api = new DoorkingApiClient(new HttpClient(stub), store);

        using var locks = new BridgeAdminLockRegistry();
        using var vm = new BridgeAdminViewModel(api, locks);
        vm.Initialize("5550100", MakeBridge(), initialTab: BridgeAdminTab.Ota);

        var firstLoad = vm.LoadOtaTabAsync();
        await githubLatestStarted.Task;

        var uploaded = await vm.UploadCustomOtaReleaseAsync("1.20.2-custom", "p4-eth", new byte[16], "test build");
        Assert.NotNull(uploaded);
        currentReleasesJson = releaseUploadedJson;
        await vm.LoadOtaTabAsync(uploaded.Id);

        githubLatestGate.SetResult(
            StubHttpMessageHandler.JsonResponse("""{"tag":"v1.20.3","publishedAt":"2026-12-29T00:00:00Z","variants":[]}"""));
        await firstLoad;

        Assert.Contains(vm.OtaReleases, r => r.Id == "rel-custom");
        Assert.Equal("rel-custom", vm.SelectedReleaseId);
        Assert.Equal(BridgeFeedbackSeverity.Success, vm.FeedbackSeverity);
        Assert.Contains("1.20.2-custom", vm.FeedbackMessage, StringComparison.Ordinal);

        // Repeat the same overlap for GitHub import.
        currentReleasesJson = releaseOldJson;
        githubLatestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        githubLatestGate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        var secondLoad = vm.LoadOtaTabAsync();
        await githubLatestStarted.Task;

        var imported = await vm.ImportGithubReleaseAsync(refreshLatest: false);
        Assert.NotNull(imported);
        currentReleasesJson = releaseImportedJson;
        await vm.LoadOtaTabAsync("rel-gh");

        githubLatestGate.SetResult(
            StubHttpMessageHandler.JsonResponse("""{"tag":"v1.20.3","publishedAt":"2026-12-29T00:00:00Z","variants":[]}"""));
        await secondLoad;

        Assert.Contains(vm.OtaReleases, r => r.Id == "rel-gh");
        Assert.Equal("rel-gh", vm.SelectedReleaseId);
        Assert.Equal(BridgeFeedbackSeverity.Success, vm.FeedbackSeverity);
        Assert.Contains("Imported v1.20.3", vm.FeedbackMessage, StringComparison.Ordinal);
    }
}
