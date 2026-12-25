using System.Net;
using System.Text;
using System.Text.Json;
using Doorking.Core.Auth;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class DoorkingApiClientTests
{
    [Fact]
    public async Task ExecutesEndpointsWithExpectedPathsPayloadsAndDeserialization()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com/",
            Token: "dks_tok"));

        var stub = new StubHttpMessageHandler(req =>
        {
            var path = req.RequestUri!.PathAndQuery;
            return (req.Method.Method, path) switch
            {
                ("POST", "/api/session") => StubHttpMessageHandler.JsonResponse("""{"ok":true,"sessionToken":"dks_new","gates":2}"""),
                ("GET", "/api/gates/5550100/data?before=1700000000000") => StubHttpMessageHandler.JsonResponse(
                    """{"transactions":{"updated":"2026-01-01","rows":[{"ts":1699999000000,"eventType":"Entry Code","number":"9999"}],"next":null}}"""),
                ("PUT", "/api/gates/5550100/relays") => StubHttpMessageHandler.JsonResponse(
                    """{"checkedAt":"2026-01-01T00:00:00Z","relays":[{"relay":0,"code":"1","state":"Active","name":"Main"}],"timers":[]}"""),
                ("POST", "/api/portal/gates/5550100/buzz") => StubHttpMessageHandler.JsonResponse(
                    """{"ok":true,"alreadyOpen":false,"cooldownSeconds":10}"""),
                ("POST", "/api/gates/5550100/residents/instructions.pdf") => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent("%PDF-1.7"u8.ToArray()),
                },
                _ => StubHttpMessageHandler.JsonResponse("""{"error":"Not found"}""", HttpStatusCode.NotFound),
            };
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);

        var login = await api.SignInAsync("alice", "super-secret-password");
        Assert.Equal("dks_new", login.SessionToken);
        Assert.Equal(2, login.Gates);

        var tx = await api.GetTransactionsAsync("5550100", before: 1700000000000);
        Assert.Single(tx.Transactions!.Rows);
        Assert.Equal("9999", tx.Transactions.Rows[0].Number);

        var relays = await api.SetRelayAsync("5550100", new SetRelayRequest(0, true, holdMinutes: 15));
        Assert.Single(relays.Relays);
        Assert.Contains("\"0\":true", stub.Requests[2].Body);
        Assert.Contains("\"holdMinutes\":15", stub.Requests[2].Body);

        var buzz = await api.PortalBuzzAsync("5550100", new BuzzRequest(0, "101"));
        Assert.True(buzz.Ok);
        Assert.Equal(10, buzz.CooldownSeconds);

        var pdf = await api.DownloadResidentInstructionsPdfAsync("5550100", new InstructionsPdfRequest(directoryCode: "101"));
        Assert.Equal("%PDF-1.7", Encoding.ASCII.GetString(pdf));
        Assert.Equal("""{"directoryCode":"101"}""", stub.Requests[4].Body);
    }

    [Theory]
    [InlineData(null, true, null)]
    [InlineData(3, false, "2026-12-22T15:00:03.000Z")]
    public async Task PulseRelayAsync_SendsOnePulseRequestAndReadsServerOutcome(int? seconds, bool alreadyOpen, string? releaseAt)
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com"));
        var releaseAtJson = JsonSerializer.Serialize(releaseAt, DoorkingJsonContext.Default.String);
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse(
            $$"""{"ok":true,"relay":2,"pulseSeconds":3,"alreadyOpen":{{(alreadyOpen ? "true" : "false")}},"releaseAt":{{releaseAtJson}}}"""));
        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);

        var reply = await api.PulseRelayAsync("5550100", 2, seconds);

        var sent = Assert.Single(stub.Requests);
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal("/api/gates/5550100/relays/2/pulse", sent.RequestUri!.AbsolutePath);
        Assert.Equal(seconds.HasValue ? """{"pulseSeconds":3}""" : "{}", sent.Body);
        Assert.True(reply.Ok);
        Assert.Equal(2, reply.Relay);
        Assert.Equal(3, reply.PulseSeconds);
        Assert.Equal(alreadyOpen, reply.AlreadyOpen);
        Assert.Equal(releaseAt, reply.ReleaseAt);
    }

    [Fact]
    public async Task ThrowsDoorkingApiExceptionWithParsedServerError()
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: "dks_tok"));
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse(
            """{"error":"Gate is busy","stepUp":false}""",
            HttpStatusCode.Conflict));
        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);

        var ex = await Assert.ThrowsAsync<DoorkingApiException>(() => api.StartPullAsync("5550100", "residents"));
        Assert.Equal(HttpStatusCode.Conflict, ex.StatusCode);
        Assert.Equal("Gate is busy", ex.Message);
        Assert.False(ex.IsStepUpRequired);
    }

    [Fact]
    public void ResolveUrl_CombinesNormalizedServerUrlAndRelativePath()
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "gate.example.com/"));
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)));
        var api = new DoorkingApiClient(httpClient, store);

        Assert.Equal(new Uri("https://gate.example.com/api/session"), api.ResolveUrl("api/session"));
        Assert.Equal(new Uri("https://gate.example.com/api/session"), api.ResolveUrl("/api/session"));
    }

    [Fact]
    public async Task SaveResidentNoteAsync_SendsPutRequestWithNoteBody()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "tok_test"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("PUT", "/api/gates/5550100/residents/101/note") => StubHttpMessageHandler.JsonResponse("""{"note":"Issued remote"}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);

        await api.SaveResidentNoteAsync("5550100", "101", "Issued remote");

        var sent = Assert.Single(stub.Requests);
        Assert.Equal(HttpMethod.Put, sent.Method);
        Assert.Equal("/api/gates/5550100/residents/101/note", sent.RequestUri!.AbsolutePath);
        Assert.Contains("\"note\":\"Issued remote\"", sent.Body);
    }

    [Fact]
    public async Task AdminGateUserManagementEndpoints_UseExpectedMethodsPathsAndPayloads()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "[redacted]]"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("PUT", "/api/gates/5550100/users/alice") => StubHttpMessageHandler.JsonResponse(
                """{"users":[{"username":"alice","role":"editor","email":"alice@example.com","phone":"5550101","passkeyCount":1,"biometricKeyCount":1,"portalUnits":["101"]}],"warning":"Synced"}"""),
            ("POST", "/api/gates/5550100/users/alice/force-password-reset") => StubHttpMessageHandler.JsonResponse(
                """{"users":[{"username":"alice","role":"editor"}],"resetEmailSent":true,"sessionsRevoked":2}"""),
            ("DELETE", "/api/gates/5550100/users/alice/mfa") => StubHttpMessageHandler.JsonResponse(
                """{"users":[{"username":"alice","role":"editor","passkeyCount":0,"biometricKeyCount":0}],"passkeysRemoved":1,"biometricKeysRemoved":1}"""),
            ("POST", "/api/gates/5550100/users/alice/invite") => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            ("DELETE", "/api/gates/5550100/users/alice") => StubHttpMessageHandler.JsonResponse(
                """{"users":[],"portalDeactivated":true,"userDeleted":true}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);

        var updated = await api.UpdateGateUserAsync("5550100", "alice", new UpdateGateUserRequest(role: "editor", phone: "5550101"));
        Assert.Single(updated.Users);
        Assert.Equal("Synced", updated.Warning);
        Assert.Contains("\"role\":\"editor\"", stub.Requests[0].Body);
        Assert.DoesNotContain("\"email\"", stub.Requests[0].Body);

        var resetEmail = await api.ForceGateUserPasswordResetAsync("5550100", "alice");
        Assert.True(resetEmail.ResetEmailSent);
        Assert.Equal(2, resetEmail.SessionsRevoked);
        Assert.Equal("{}", stub.Requests[1].Body);

        var resetTemp = await api.ForceGateUserPasswordResetAsync("5550100", "alice", new ForcePasswordResetRequest("TempPassword123!"));
        Assert.Contains("\"password\":\"TempPassword123!\"", stub.Requests[2].Body);

        var mfaCleared = await api.ClearGateUserMfaAsync("5550100", "alice");
        Assert.Equal(1, mfaCleared.PasskeysRemoved);
        Assert.Equal(1, mfaCleared.BiometricKeysRemoved);

        var invite = await api.ResendGateUserInviteAsync("5550100", "alice");
        Assert.True(invite.Ok);
        Assert.Equal("{}", stub.Requests[4].Body);

        var removed = await api.RemoveGateUserAsync("5550100", "alice");
        Assert.Empty(removed.Users);
        Assert.True(removed.PortalDeactivated);
        Assert.True(removed.UserDeleted);
    }

    [Fact]
    public async Task GateEmailsAndTestAlertEndpoints_UseExpectedMethodsPathsAndPayloads()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "[redacted]"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/gates/5550100/emails") => StubHttpMessageHandler.JsonResponse("""
                {
                  "emailEnabled": true,
                  "emails": [
                    {
                      "id": 101,
                      "to": "ops@example.com",
                      "subject": "Repeated denied codes",
                      "kind": "alert",
                      "category": "repeatedDenied",
                      "status": "sent",
                      "attempts": 1,
                      "error": null,
                      "createdAt": "2026-12-01T12:00:00Z",
                      "sentAt": "2026-12-01T12:00:01Z"
                    }
                  ]
                }
                """),
            ("POST", "/api/gates/5550100/alerts/test") => StubHttpMessageHandler.JsonResponse(
                """{"ok":true,"emailed":3,"pushed":2}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);

        var emails = await api.GetGateEmailsAsync("5550100", limit: 25);
        Assert.True(emails.EmailEnabled);
        Assert.Single(emails.Emails);
        Assert.Equal("?limit=25", stub.Requests[0].RequestUri!.Query);

        var testReply = await api.SendTestGateAlertAsync("5550100", AlertCategories.RepeatedDenied);
        Assert.True(testReply.Ok);
        Assert.Equal(3, testReply.Emailed);
        Assert.Equal(2, testReply.Pushed);
        Assert.Contains("\"category\":\"repeatedDenied\"", stub.Requests[1].Body);
    }

    [Fact]
    public async Task BrandingEndpoints_UseExpectedAuthQueryPathsAndPayloads()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "secret-bearer-token"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/session") => StubHttpMessageHandler.JsonResponse("""
                {
                  "loggedIn": false,
                  "branding": {
                    "siteName": "Oakwood Estates",
                    "logoUrl": "/api/branding/0123456789abcdef0123456789abcdef",
                    "logoMode": "replace_name",
                    "slug": "oakwood-estates"
                  }
                }
                """),
            ("POST", "/api/auth/lookup") => StubHttpMessageHandler.JsonResponse("""
                {
                  "branding": {
                    "siteName": "Maple Ridge",
                    "logoUrl": "/api/branding/fedcba9876543210fedcba9876543210",
                    "logoMode": "with_name",
                    "slug": "maple-ridge"
                  },
                  "providers": [
                    { "id": "oidc-1", "name": "Okta", "type": "oidc" }
                  ]
                }
                """),
            ("PUT", "/api/gates/5550100/logo") => StubHttpMessageHandler.JsonResponse("""
                {
                  "ok": true,
                  "logoUrl": "/api/branding/0123456789abcdef0123456789abcdef",
                  "logoMode": "with_name",
                  "logoSlug": "oakwood"
                }
                """),
            ("PUT", "/api/gates/5550100/logo/settings") => StubHttpMessageHandler.JsonResponse("""
                {
                  "ok": true,
                  "logoUrl": "/api/branding/0123456789abcdef0123456789abcdef",
                  "logoMode": "replace_name",
                  "logoSlug": "oakwood-estates"
                }
                """),
            ("DELETE", "/api/gates/5550100/logo") => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound),
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);

        var session = await api.GetSessionAsync(gateSlug: "oakwood-estates");
        Assert.Equal("?gate=oakwood-estates", stub.Requests[0].RequestUri!.Query);
        Assert.NotNull(session.Branding);
        Assert.Equal("Oakwood Estates", session.Branding!.SiteName);
        Assert.Equal("replace_name", session.Branding.LogoMode);

        var lookup = await api.LookupAuthAsync("alice@example.com");
        Assert.False(stub.Requests[1].Headers.ContainsKey("Authorization"));
        Assert.Contains("\"identifier\":\"alice@example.com\"", stub.Requests[1].Body);
        Assert.Equal("Maple Ridge", lookup.Branding?.SiteName);
        Assert.Single(lookup.Providers);

        var upload = await api.UploadGateLogoAsync(
            "5550100",
            new LogoUploadRequest("AQID", "image/png", "with_name", "oakwood"));
        Assert.True(upload.Ok);
        Assert.True(stub.Requests[2].Headers.ContainsKey("Authorization"));
        Assert.Contains("\"data\":\"AQID\"", stub.Requests[2].Body);
        Assert.Contains("\"contentType\":\"image/png\"", stub.Requests[2].Body);
        Assert.Equal("oakwood", upload.LogoSlug);

        var settings = await api.UpdateGateLogoSettingsAsync(
            "5550100",
            new LogoSettingsRequest("replace_name", "oakwood-estates"));
        Assert.True(settings.Ok);
        Assert.Equal("replace_name", settings.LogoMode);
        Assert.Equal("oakwood-estates", settings.LogoSlug);
        Assert.Contains("\"logoMode\":\"replace_name\"", stub.Requests[3].Body);

        var deleted = await api.DeleteGateLogoAsync("5550100");
        Assert.True(deleted.Ok);
        Assert.Equal(HttpMethod.Delete, stub.Requests[4].Method);
    }

    [Fact]
    public async Task GateSsoEndpoints_CrudTestApplyAllDiscoverAndAuthLookup_UseExpectedPathsAndPayloads()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "[redacted]]"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("POST", "/api/auth/lookup") => StubHttpMessageHandler.JsonResponse("""
                {
                  "branding": { "siteName": "Acme HQ", "logoMode": "with_name" },
                  "providers": [
                    { "id": "gate-okta", "name": "Acme Okta" }
                  ],
                  "ssoRequired": true
                }
                """),
            ("POST", "/api/sso/discover") => StubHttpMessageHandler.JsonResponse("""
                {
                  "providers": [
                    { "id": "gate-okta", "name": "Acme Okta" }
                  ],
                  "ssoRequired": true
                }
                """),
            ("GET", "/api/gates/5550100/sso") => StubHttpMessageHandler.JsonResponse("""
                {
                  "providers": [
                    {
                      "id": "gate-okta",
                      "name": "Acme Okta",
                      "issuer": "https://acme.okta.com/oauth2/default",
                      "clientId": "cid-1",
                      "hasClientSecret": true,
                      "redirectUri": "https://gate.example.com/api/sso/gate-okta/callback",
                      "redirectUris": [
                        "https://gate.example.com/api/sso/gate-okta/callback",
                        "https://hub.example.com/api/sso/gate-okta/callback"
                      ],
                      "allowedDomains": ["acme.com"],
                      "autoCreate": true,
                      "roleMap": { "claim": "groups", "map": { "gate-admins": "admin" } },
                      "strongAcrs": ["urn:acr:strong"],
                      "maxAgeHours": 12,
                      "passwords": false,
                      "defaultForNew": true,
                      "showOnLogin": false,
                      "nativeGoogle": false,
                      "enabled": true,
                      "testedAt": "2026-05-01T10:00:00Z",
                      "createdAt": "2026-05-01T09:00:00Z",
                      "updatedAt": "2026-05-01T10:00:00Z"
                    }
                  ],
                  "callbackBaseUrl": "https://gate.example.com/api/sso"
                }
                """),
            ("POST", "/api/gates/5550100/sso") => StubHttpMessageHandler.JsonResponse("""
                {
                  "provider": {
                    "id": "gate-okta",
                    "name": "Acme Okta",
                    "issuer": "https://acme.okta.com/oauth2/default",
                    "clientId": "cid-1",
                    "hasClientSecret": true,
                    "redirectUri": "https://gate.example.com/api/sso/gate-okta/callback",
                    "allowedDomains": ["acme.com"],
                    "enabled": true
                  }
                }
                """),
            ("PUT", "/api/gates/5550100/sso/gate-okta") => StubHttpMessageHandler.JsonResponse("""
                {
                  "provider": {
                    "id": "gate-okta",
                    "name": "Acme Okta Updated",
                    "issuer": "https://acme.okta.com/oauth2/default",
                    "clientId": "cid-1",
                    "hasClientSecret": true,
                    "redirectUri": "https://gate.example.com/api/sso/gate-okta/callback",
                    "allowedDomains": ["acme.com"],
                    "enabled": true
                  }
                }
                """),
            ("POST", "/api/gates/5550100/sso/gate-okta/test") => StubHttpMessageHandler.JsonResponse("""
                {
                  "ok": true,
                  "issuerMatch": true,
                  "issuer": "https://acme.okta.com/oauth2/default",
                  "authorizationEndpoint": "https://acme.okta.com/oauth2/default/v1/authorize",
                  "tokenEndpoint": "https://acme.okta.com/oauth2/default/v1/token",
                  "jwksCount": 2,
                  "testedAt": "2026-05-01T12:00:00Z",
                  "error": null
                }
                """),
            ("POST", "/api/gates/5550100/sso/gate-okta/apply-all") => StubHttpMessageHandler.JsonResponse("""
                {
                  "ok": true,
                  "updatedCount": 2,
                  "users": [
                    { "username": "alice", "role": "admin", "ssoProviderId": "gate-okta", "ssoMode": "required" },
                    { "username": "res1", "role": "resident", "ssoProviderId": null, "ssoMode": "off" }
                  ]
                }
                """),
            ("DELETE", "/api/gates/5550100/sso/gate-okta") => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            ("PUT", "/api/gates/5550100/users/alice") => StubHttpMessageHandler.JsonResponse("""
                {
                  "users": [
                    { "username": "alice", "role": "admin", "ssoProviderId": "gate-okta", "ssoMode": "optional" }
                  ]
                }
                """),
            _ => StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound),
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);

        var lookup = await api.LookupAuthAsync("alice@acme.com");
        Assert.False(stub.Requests[0].Headers.ContainsKey("Authorization"));
        Assert.True(lookup.SsoRequired);
        Assert.Single(lookup.Providers);
        Assert.Equal("gate-okta", lookup.Providers[0].Id);

        var discovered = await api.DiscoverSsoAsync("alice@acme.com");
        Assert.False(stub.Requests[1].Headers.ContainsKey("Authorization"));
        Assert.True(discovered.SsoRequired);
        Assert.Single(discovered.Providers);

        var list = await api.GetGateSsoProvidersAsync("5550100");
        Assert.True(stub.Requests[2].Headers.ContainsKey("Authorization"));
        Assert.Equal("https://gate.example.com/api/sso", list.CallbackBaseUrl);
        Assert.Single(list.Providers);
        Assert.Equal(2, list.Providers[0].RedirectUris.Count);
        Assert.Equal("https://hub.example.com/api/sso/gate-okta/callback", list.Providers[0].RedirectUris[1]);
        Assert.Equal("groups", list.Providers[0].RoleMap?.Claim);
        Assert.Equal("admin", list.Providers[0].RoleMap?.Map["gate-admins"]);
        Assert.Equal(12, list.Providers[0].MaxAgeHours);
        Assert.False(list.Providers[0].ShowOnLogin);

        var createReq = new GateSsoWriteRequest(
            name: "Acme Okta",
            issuer: "https://acme.okta.com/oauth2/default",
            clientId: "cid-1",
            clientSecret: "top-secret-value",
            allowedDomains: ["acme.com"],
            autoCreate: true,
            roleMap: new GateSsoRoleMapDto("groups", new Dictionary<string, string> { ["gate-admins"] = "admin" }),
            strongAcrs: ["urn:acr:strong"],
            maxAgeHours: 12,
            passwords: false,
            defaultForNew: true,
            showOnLogin: false,
            nativeGoogle: false,
            enabled: true);
        var created = await api.CreateGateSsoProviderAsync("5550100", createReq);
        Assert.Equal("gate-okta", created.Provider.Id);
        Assert.Contains("\"clientSecret\":\"top-secret-value\"", stub.Requests[3].Body);
        Assert.Contains("\"showOnLogin\":false", stub.Requests[3].Body);

        var updateReq = new GateSsoWriteRequest(
            name: "Acme Okta Updated",
            issuer: "https://acme.okta.com/oauth2/default",
            clientId: "cid-1",
            clientSecret: null,
            allowedDomains: ["acme.com"]);
        var updated = await api.UpdateGateSsoProviderAsync("5550100", "gate-okta", updateReq);
        Assert.Equal("Acme Okta Updated", updated.Provider.Name);
        Assert.DoesNotContain("\"clientSecret\"", stub.Requests[4].Body);

        var test = await api.TestGateSsoProviderAsync("5550100", "gate-okta");
        Assert.True(test.Ok);
        Assert.True(test.IssuerMatch);
        Assert.Equal(2, test.JwksCount);
        Assert.Equal("2026-05-01T12:00:00Z", test.TestedAt);

        var applied = await api.ApplyAllGateSsoAsync("5550100", "gate-okta", "required");
        Assert.True(applied.Ok);
        Assert.Equal(2, applied.UpdatedCount);
        Assert.Equal(2, applied.Users.Count);
        Assert.Equal("required", applied.Users[0].SsoMode);
        Assert.Equal("gate-okta", applied.Users[0].SsoProviderId);
        Assert.Equal("off", applied.Users[1].SsoMode);
        Assert.Contains("\"ssoMode\":\"required\"", stub.Requests[6].Body);

        var deleted = await api.DeleteGateSsoProviderAsync("5550100", "gate-okta");
        Assert.True(deleted.Ok);
        Assert.Equal(HttpMethod.Delete, stub.Requests[7].Method);

        var userUpdated = await api.UpdateGateUserAsync(
            "5550100",
            "alice",
            new UpdateGateUserRequest(ssoMode: "optional", ssoProviderId: "gate-okta"));
        Assert.Equal("optional", userUpdated.Users[0].SsoMode);
        Assert.Equal("gate-okta", userUpdated.Users[0].SsoProviderId);
        Assert.Contains("\"ssoMode\":\"optional\"", stub.Requests[8].Body);
        Assert.Contains("\"ssoProviderId\":\"gate-okta\"", stub.Requests[8].Body);
    }

    [Fact]
    public async Task GateDomainEndpoints_GetSetVerifyAndDelete_UseExpectedPathsAndPayloads()
    {
        var store = new InMemorySessionStore(new SessionState("https://hub.example.com", "tok-domain"));
        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/gates/5550100/domain") => StubHttpMessageHandler.JsonResponse("""
                {
                  "enabled": true,
                  "domain": null,
                  "expected": {
                    "cnameTarget": "hub.example.com",
                    "aTargets": ["203.0.113.10"],
                    "txtName": null,
                    "txtValue": null,
                    "requireTxt": true
                  }
                }
                """),
            ("PUT", "/api/gates/5550100/domain") => StubHttpMessageHandler.JsonResponse("""
                {
                  "enabled": true,
                  "domain": {
                    "domain": "gate.example.com",
                    "status": "pending",
                    "recordType": null,
                    "verifiedAt": null,
                    "lastCheckedAt": null,
                    "lastError": null
                  },
                  "expected": {
                    "cnameTarget": "hub.example.com",
                    "aTargets": ["203.0.113.10"],
                    "txtName": "_doorking-verify.gate.example.com",
                    "txtValue": "doorking-verify=deadbeef",
                    "requireTxt": true
                  }
                }
                """),
            ("POST", "/api/gates/5550100/domain/verify") => StubHttpMessageHandler.JsonResponse("""
                {
                  "ok": true,
                  "error": null,
                  "enabled": true,
                  "domain": {
                    "domain": "gate.example.com",
                    "status": "verified",
                    "recordType": "cname",
                    "verifiedAt": "2026-12-03T11:00:00Z",
                    "lastCheckedAt": "2026-12-03T11:00:00Z",
                    "lastError": null
                  },
                  "expected": {
                    "cnameTarget": "hub.example.com",
                    "aTargets": ["203.0.113.10"],
                    "txtName": "_doorking-verify.gate.example.com",
                    "txtValue": "doorking-verify=deadbeef",
                    "requireTxt": true
                  }
                }
                """),
            ("DELETE", "/api/gates/5550100/domain") => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound),
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);

        var initial = await api.GetGateDomainAsync("5550100");
        Assert.Equal(HttpMethod.Get, stub.Requests[0].Method);
        Assert.True(stub.Requests[0].Headers.ContainsKey("Authorization"));
        Assert.True(initial.Enabled);
        Assert.Null(initial.Domain);
        Assert.Equal("hub.example.com", initial.Expected?.CnameTarget);
        Assert.Equal(["203.0.113.10"], initial.Expected?.ATargets);

        var saved = await api.SetGateDomainAsync("5550100", "gate.example.com");
        Assert.Equal(HttpMethod.Put, stub.Requests[1].Method);
        Assert.Equal("/api/gates/5550100/domain", stub.Requests[1].RequestUri!.AbsolutePath);
        Assert.Contains("\"domain\":\"gate.example.com\"", stub.Requests[1].Body);
        Assert.Equal("pending", saved.Domain?.Status);
        Assert.Equal("_doorking-verify.gate.example.com", saved.Expected?.TxtName);

        var verified = await api.VerifyGateDomainAsync("5550100");
        Assert.Equal(HttpMethod.Post, stub.Requests[2].Method);
        Assert.Equal("/api/gates/5550100/domain/verify", stub.Requests[2].RequestUri!.AbsolutePath);
        Assert.Equal("{}", stub.Requests[2].Body);
        Assert.True(verified.Ok);
        Assert.Equal("verified", verified.Domain?.Status);
        Assert.Equal("cname", verified.Domain?.RecordType);

        var deleted = await api.DeleteGateDomainAsync("5550100");
        Assert.Equal(HttpMethod.Delete, stub.Requests[3].Method);
        Assert.Equal("/api/gates/5550100/domain", stub.Requests[3].RequestUri!.AbsolutePath);
        Assert.True(deleted.Ok);
    }

    [Fact]
    public async Task GateEmailEndpoints_CallExpectedRoutesAndParseResponses()
    {
        var store = new InMemorySessionStore(new SessionState("https://hub.example.com", "tok-email"));
        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/gates/5550100/email") => StubHttpMessageHandler.JsonResponse("""
                {
                  "mode": "default",
                  "fromName": null,
                  "replyTo": null,
                  "smtp": null,
                  "testedAt": null,
                  "updatedBy": null,
                  "updatedAt": null,
                  "platformEmailEnabled": true,
                  "platformFromAddress": "gate@example.net"
                }
                """),
            ("PUT", "/api/gates/5550100/email") => StubHttpMessageHandler.JsonResponse("""
                {
                  "mode": "smtp",
                  "fromName": "Oak Park",
                  "replyTo": "board@example.org",
                  "smtp": {
                    "host": "smtp.gmail.com",
                    "port": 587,
                    "security": "starttls",
                    "username": "gate@example.org",
                    "hasPassword": true,
                    "fromAddress": "gate@example.org"
                  },
                  "testedAt": null,
                  "updatedBy": "admin",
                  "updatedAt": "2026-12-03T12:00:00.000Z",
                  "platformEmailEnabled": true,
                  "platformFromAddress": "gate@example.net"
                }
                """),
            ("POST", "/api/gates/5550100/email/test") => StubHttpMessageHandler.JsonResponse("""
                {
                  "ok": true,
                  "mode": "smtp",
                  "sentTo": "admin@example.org",
                  "testedAt": "2026-12-03T12:05:00.000Z",
                  "error": null
                }
                """),
            ("DELETE", "/api/gates/5550100/email") => StubHttpMessageHandler.JsonResponse("""
                {
                  "ok": true,
                  "email": {
                    "mode": "default",
                    "fromName": null,
                    "replyTo": null,
                    "smtp": null,
                    "testedAt": null,
                    "updatedBy": "admin",
                    "updatedAt": "2026-12-03T12:10:00.000Z",
                    "platformEmailEnabled": true,
                    "platformFromAddress": "gate@example.net"
                  }
                }
                """),
            _ => StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound),
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);

        var initial = await api.GetGateEmailAsync("5550100");
        Assert.Equal(HttpMethod.Get, stub.Requests[0].Method);
        Assert.True(stub.Requests[0].Headers.ContainsKey("Authorization"));
        Assert.Equal("default", initial.Mode);
        Assert.True(initial.PlatformEmailEnabled);
        Assert.Equal("gate@example.net", initial.PlatformFromAddress);

        var saved = await api.UpdateGateEmailAsync(
            "5550100",
            new UpdateGateEmailRequest(
                "smtp",
                "Oak Park",
                "board@example.org",
                new GateSmtpWriteRequest("smtp.gmail.com", 587, "starttls", "gate@example.org", "pw123", "gate@example.org")));
        Assert.Equal(HttpMethod.Put, stub.Requests[1].Method);
        Assert.Equal("/api/gates/5550100/email", stub.Requests[1].RequestUri!.AbsolutePath);
        Assert.Contains("\"host\":\"smtp.gmail.com\"", stub.Requests[1].Body);
        Assert.Contains("\"password\":\"pw123\"", stub.Requests[1].Body);
        Assert.Equal("smtp", saved.Mode);
        Assert.True(saved.Smtp?.HasPassword);

        var tested = await api.TestGateEmailAsync("5550100");
        Assert.Equal(HttpMethod.Post, stub.Requests[2].Method);
        Assert.Equal("/api/gates/5550100/email/test", stub.Requests[2].RequestUri!.AbsolutePath);
        Assert.Equal("{}", stub.Requests[2].Body);
        Assert.True(tested.Ok);
        Assert.Equal("admin@example.org", tested.SentTo);
        Assert.Equal("2026-12-03T12:05:00.000Z", tested.TestedAt);

        var deleted = await api.DeleteGateEmailAsync("5550100");
        Assert.Equal(HttpMethod.Delete, stub.Requests[3].Method);
        Assert.Equal("/api/gates/5550100/email", stub.Requests[3].RequestUri!.AbsolutePath);
        Assert.True(deleted.Ok);
        Assert.Equal("default", deleted.Email?.Mode);
    }

    [Fact]
    public async Task BrandingV2Endpoints_SendSlotOnUploadAndQueryStringOnSlotDelete()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://hub.example.com",
            Token: "[redacted]"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.PathAndQuery) switch
        {
            ("PUT", "/api/gates/5550100/logo") => StubHttpMessageHandler.JsonResponse("""
                {
                  "ok": true,
                  "logoUrl": "/api/branding/11111111111111111111111111111111",
                  "logoDarkUrl": "/api/branding/22222222222222222222222222222222",
                  "bannerUrl": "/api/branding/33333333333333333333333333333333",
                  "bannerDarkUrl": "/api/branding/44444444444444444444444444444444",
                  "logoMode": "with_name",
                  "logoSlug": "oakwood"
                }
                """),
            ("DELETE", "/api/gates/5550100/logo?slot=banner_dark") => StubHttpMessageHandler.JsonResponse("""
                {
                  "ok": true,
                  "logoUrl": "/api/branding/11111111111111111111111111111111",
                  "logoDarkUrl": "/api/branding/22222222222222222222222222222222",
                  "bannerUrl": "/api/branding/33333333333333333333333333333333",
                  "bannerDarkUrl": null,
                  "logoMode": "with_name",
                  "logoSlug": "oakwood"
                }
                """),
            ("DELETE", "/api/gates/5550100/logo") => StubHttpMessageHandler.JsonResponse("""
                {
                  "ok": true,
                  "logoUrl": null,
                  "logoDarkUrl": null,
                  "bannerUrl": null,
                  "bannerDarkUrl": null,
                  "logoMode": "with_name",
                  "logoSlug": null
                }
                """),
            _ => StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound),
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);

        // Default slot = "icon"
        var defaultUpload = await api.UploadGateLogoAsync("5550100", new LogoUploadRequest("AQID", "image/png"));
        Assert.True(defaultUpload.Ok);
        Assert.Contains("\"slot\":\"icon\"", stub.Requests[0].Body);

        // Explicit slot overload = "banner_dark"
        var bannerDarkUpload = await api.UploadGateLogoAsync(
            "5550100",
            new LogoUploadRequest("AQID", "image/png", "with_name", "oakwood"),
            slot: "banner_dark");
        Assert.True(bannerDarkUpload.Ok);
        Assert.Contains("\"slot\":\"banner_dark\"", stub.Requests[1].Body);
        Assert.Equal("/api/branding/44444444444444444444444444444444", bannerDarkUpload.BannerDarkUrl);

        // Single-slot delete appends ?slot=banner_dark and returns remaining slots
        var slotDelete = await api.DeleteGateLogoAsync("5550100", slot: "banner_dark");
        Assert.True(slotDelete.Ok);
        Assert.Equal("?slot=banner_dark", stub.Requests[2].RequestUri!.Query);
        Assert.Null(slotDelete.BannerDarkUrl);
        Assert.Equal("/api/branding/33333333333333333333333333333333", slotDelete.BannerUrl);

        // Full delete omits query string and clears all slots
        var fullDelete = await api.DeleteGateLogoAsync("5550100");
        Assert.True(fullDelete.Ok);
        Assert.Equal(string.Empty, stub.Requests[3].RequestUri!.Query);
        Assert.Null(fullDelete.LogoUrl);
        Assert.Null(fullDelete.BannerUrl);
    }

    [Fact]
    public async Task SocialLoginEndpoints_SendExpectedPayloadsHeadersAndParseResponses()
    {
        var store = new InMemorySessionStore();
        await store.SaveAsync(new SessionState("https://gate.example.com", "dks_existing_token"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("POST", "/api/social/start") => StubHttpMessageHandler.JsonResponse("""
                {
                  "url": "https://hub.example.com/api/social/begin?t=ticket-1",
                  "nativeVerifier": "verifier-abc"
                }
                """),
            ("POST", "/api/social/native-exchange") => StubHttpMessageHandler.JsonResponse("""
                {
                  "ok": true,
                  "sessionToken": "dks_social_123",
                  "authClass": "social_resident"
                }
                """),
            ("GET", "/api/me/social") => StubHttpMessageHandler.JsonResponse("""
                {
                  "enabled": true,
                  "providers": [{ "id": "google", "kind": "google", "name": "Google" }],
                  "identities": [{
                    "provider": "google",
                    "providerKind": "google",
                    "providerName": "Google",
                    "subject": "sub/with+chars",
                    "email": "resident@example.com",
                    "linkedAt": "2026-12-01T00:00:00Z"
                  }],
                  "canLink": true,
                  "lockReason": null
                }
                """),
            ("POST", "/api/me/social/start") => StubHttpMessageHandler.JsonResponse("""
                {
                  "url": "https://hub.example.com/api/social/begin?t=link-ticket"
                }
                """),
            ("DELETE", "/api/me/social/google/sub%2Fwith%2Bchars") => StubHttpMessageHandler.JsonResponse("""
                {
                  "identities": []
                }
                """),
            _ => StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound),
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);

        var start = await api.StartSocialAsync("google", invite: "inv_1234567890", native: true, gateSlug: "oakwood");
        Assert.Equal("https://hub.example.com/api/social/begin?t=ticket-1", start.Url);
        Assert.Equal("verifier-abc", start.NativeVerifier);
        Assert.False(stub.Requests[0].Headers.ContainsKey("Authorization"));
        Assert.Contains("\"provider\":\"google\"", stub.Requests[0].Body);
        Assert.Contains("\"invite\":\"inv_1234567890\"", stub.Requests[0].Body);
        Assert.Contains("\"native\":true", stub.Requests[0].Body);
        Assert.Contains("\"gateSlug\":\"oakwood\"", stub.Requests[0].Body);

        var exchange = await api.ExchangeSocialNativeAsync("SocialCode_123456", "verifier-abc");
        Assert.True(exchange.Ok);
        Assert.Equal("dks_social_123", exchange.SessionToken);
        Assert.Equal("social_resident", exchange.AuthClass);
        Assert.False(stub.Requests[1].Headers.ContainsKey("Authorization"));
        Assert.True(stub.Requests[1].Headers.TryGetValue("X-Client-Auth", out var authHeader));
        Assert.Contains("bearer", authHeader);

        var accounts = await api.GetSocialAccountsAsync();
        Assert.True(accounts.Enabled);
        Assert.True(accounts.CanLink);
        Assert.Single(accounts.Identities);
        Assert.StartsWith("Bearer ", stub.Requests[2].Headers["Authorization"], StringComparison.Ordinal);

        var linkStart = await api.StartSocialLinkAsync("google", "CorrectHorseBattery1!");
        Assert.Equal("https://hub.example.com/api/social/begin?t=link-ticket", linkStart.Url);
        Assert.Contains("\"provider\":\"google\"", stub.Requests[3].Body);
        Assert.Contains("\"password\":\"CorrectHorseBattery1!\"", stub.Requests[3].Body);
        Assert.Contains("\"native\":true", stub.Requests[3].Body);

        var unlink = await api.UnlinkSocialIdentityAsync("google", "sub/with+chars");
        Assert.Empty(unlink.Identities);
        Assert.Equal("/api/me/social/google/sub%2Fwith%2Bchars", stub.Requests[4].RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task BridgeEndpoints_UseGateOwnedPathsAndBodies()
    {
        const string bridge = """{"id":"a1b2","displayId":"A1B2","name":"Gate","state":"assigned","online":true,"registeredBy":"alice","registeredAt":"t"}""";
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com/", Token: "dks_token"));
        var stub = new StubHttpMessageHandler(req =>
        {
            var route = $"{req.Method.Method} {req.RequestUri!.PathAndQuery}";
            return route switch
            {
                "GET /api/gates/5550100/bridges" or "DELETE /api/gates/5550100/bridges/a1b2" =>
                    StubHttpMessageHandler.JsonResponse($$"""{"bridges":[{{bridge}}]}"""),
                "POST /api/gates/5550100/bridges" => StubHttpMessageHandler.JsonResponse($$"""{"bridge":{{bridge}}}""", HttpStatusCode.Created),
                "PUT /api/gates/5550100/bridges/a1b2" => StubHttpMessageHandler.JsonResponse($$"""{"bridge":{{bridge}}}"""),
                "POST /api/gates/5550100/bridges/a1b2/identify" => StubHttpMessageHandler.JsonResponse("""{"ok":true,"ledSupported":true}""", HttpStatusCode.Accepted),
                "POST /api/gates/5550100/bridges/a1b2/revoke" => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
                "GET /api/gates/5550100/bridges/a1b2/status" => StubHttpMessageHandler.JsonResponse("""{"firmware":"1.2.0","boardVariant":"p4-eth"}"""),
                "POST /api/gates/5550100/bridges/a1b2/radio/recover" => StubHttpMessageHandler.JsonResponse("""{"ok":true,"radio":"ok","exitConfirmed":true,"results":[]}"""),
                "POST /api/gates/5550100/bridges/a1b2/restart" => StubHttpMessageHandler.JsonResponse("""{"ok":true,"restarting":true}"""),
                "POST /api/gates/5550100/bridges/a1b2/local-auth-grant" => StubHttpMessageHandler.JsonResponse("""{"grantId":"g","username":"u","password":"p","ttlS":60,"expiresAt":"t"}"""),
                "POST /api/gates/5550100/bridges/a1b2/local-user/reveal" => StubHttpMessageHandler.JsonResponse("""{"username":"u","password":"p","generation":1,"revealedAt":"t"}"""),
                "POST /api/gates/5550100/bridges/a1b2/ota/start" => StubHttpMessageHandler.JsonResponse("""{"releaseId":"r1","boardVariant":"p4-eth","version":"1.2.0","status":"started"}"""),
                "GET /api/gates/5550100/bridges/a1b2/ota/status" => StubHttpMessageHandler.JsonResponse("""{"ota":null}"""),
                "POST /api/gates/5550100/bridges/a1b2/ota/abort" => StubHttpMessageHandler.JsonResponse("""{"aborted":true}"""),
                "GET /api/bridge/ota-releases/github-latest?refresh=1" => StubHttpMessageHandler.JsonResponse("""{"repo":"o/r","tag":"v1","version":"1","releaseUrl":"u","variants":[]}"""),
                "POST /api/bridge/ota-releases/github-import" => StubHttpMessageHandler.JsonResponse("""{"repo":"o/r","tag":"v1","version":"1","imported":[],"skipped":[]}"""),
                _ => StubHttpMessageHandler.JsonResponse("""{"error":"Not found"}""", HttpStatusCode.NotFound),
            };
        });
        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        const string phone = "5550100";

        Assert.Single(await api.ListBridgesAsync(phone));
        var claimed = await api.ClaimBridgeAsync(phone, new ClaimBridgeRequest { DeviceId = "a1b2", ClaimCode = "ABCD-EFGH", Assign = true });
        Assert.Equal("A1B2", claimed.Bridge!.DisplayId);
        Assert.Equal("""{"deviceId":"a1b2","claimCode":"ABCD-EFGH","assign":true}""", stub.Requests[^1].Body);
        await api.RenameBridgeAsync(phone, "a1b2", "Front gate");
        Assert.Equal("""{"name":"Front gate"}""", stub.Requests[^1].Body);
        Assert.Single(await api.ForgetBridgeAsync(phone, "a1b2"));
        Assert.True((await api.IdentifyBridgeAsync(phone, "a1b2", 5)).LedSupported);
        Assert.Equal("""{"seconds":5}""", stub.Requests[^1].Body);
        Assert.True((await api.RevokeBridgeAsync(phone, "a1b2")).Ok);
        Assert.Equal("""{"confirm":true}""", stub.Requests[^1].Body);
        Assert.Equal("1.2.0", (await api.GetBridgeStatusAsync(phone, "a1b2")).Firmware);
        Assert.True((await api.RecoverBridgeRadioAsync(phone, "a1b2")).ExitConfirmed);
        Assert.Equal("{}", stub.Requests[^1].Body);
        Assert.True((await api.RestartBridgeAsync(phone, "a1b2")).Restarting);
        Assert.Equal("{}", stub.Requests[^1].Body);
        Assert.Equal(60, (await api.IssueBridgeLocalAuthGrantAsync(phone, "a1b2", 60)).TtlS);
        Assert.Equal("""{"ttlS":60}""", stub.Requests[^1].Body);
        Assert.Equal(1, (await api.RevealBridgeLocalUserAsync(phone, "a1b2")).Generation);
        Assert.Equal("started", (await api.StartBridgeOtaAsync(phone, "a1b2", "r1")).Status);
        Assert.Equal("""{"releaseId":"r1"}""", stub.Requests[^1].Body);
        Assert.Null(await api.GetBridgeOtaStatusAsync(phone, "a1b2"));
        Assert.True((await api.AbortBridgeOtaAsync(phone, "a1b2")).Aborted);

        Assert.Equal("v1", (await api.GetGithubBridgeOtaLatestAsync(refresh: true)).Tag);
        Assert.Empty((await api.ImportGithubBridgeOtaAsync("v1", "p4-eth")).Imported);
        Assert.Equal("""{"tag":"v1","boardVariant":"p4-eth"}""", stub.Requests[^1].Body);
    }

    [Fact]
    public async Task Wave4_CapabilitiesHoldRecordAndStartSend_SendExpectedRequests()
    {
        var store = new InMemorySessionStore(new SessionState("https://gate.example.com", "dks_test_token"));
        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/gate-capabilities") => StubHttpMessageHandler.JsonResponse("""{"connType":"rs232","capabilities":{"systemFamily":"series4e","serialBauds":[9600],"supportsMemPlus":true}}"""),
            ("DELETE", "/api/gates/5550100/relays/1/hold-record") => StubHttpMessageHandler.JsonResponse("""{"relayHolds":[{"phone":"5550100","relay":0,"releaseAt":null,"setBy":"admin","createdAt":"t","attempts":2}]}"""),
            ("POST", "/api/gates/5550100/send") => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"error":"Not found"}""", HttpStatusCode.NotFound),
        });
        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);

        var capsWithModel = await api.GetGateCapabilitiesAsync(
            SystemFamilies.Series4e,
            connType: ConnTypes.Rs232,
            fallbackConnType: true,
            boardModel: "1815",
            boardRevision: "B",
            memPlus: "Y");
        Assert.Equal("rs232", capsWithModel.ConnType);
        Assert.Equal([9600], capsWithModel.Capabilities.SerialBauds);
        Assert.True(capsWithModel.Capabilities.SupportsMemPlus);
        Assert.Equal(
            "?systemFamily=series4e&connType=rs232&fallbackConnType=true&boardModel=1815&boardRevision=B&memPlus=Y",
            stub.Requests[^1].RequestUri!.Query);

        await api.GetGateCapabilitiesAsync(SystemFamilies.Series30, boardRevision: "G");
        Assert.Equal("?systemFamily=series30", stub.Requests[^1].RequestUri!.Query);

        var holds = await api.RemoveRelayHoldRecordAsync("5550100", 1);
        Assert.Equal(HttpMethod.Delete, stub.Requests[^1].Method);
        Assert.Equal("/api/gates/5550100/relays/1/hold-record", stub.Requests[^1].RequestUri!.AbsolutePath);
        Assert.Equal(0, Assert.Single(holds).Relay);

        await api.StartSendAsync("5550100");
        Assert.Equal("""{"confirm":true}""", stub.Requests[^1].Body);
        await api.StartSendAsync("5550100", forceOverwrite: true);
        Assert.Equal("""{"confirm":true,"forceOverwrite":true}""", stub.Requests[^1].Body);
    }

    [Fact]
    public async Task OpenGateAsync_DeserializesOpenGateReply()
    {
        var store = new InMemorySessionStore(new SessionState("https://gate.example.com", "dks_test_token"));
        var calls = 0;
        var stub = new StubHttpMessageHandler(req =>
        {
            Assert.Equal(HttpMethod.Put, req.Method);
            Assert.Equal("/api/session/gate", req.RequestUri!.AbsolutePath);
            calls++;
            return calls == 1
                ? StubHttpMessageHandler.JsonResponse("""{"gate":{"phoneNumber":"5550100","siteName":"Main Gate","connType":"network_tcp"}}""")
                : StubHttpMessageHandler.JsonResponse("""{}""");
        });
        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);

        var reply = await api.OpenGateAsync("5550100");
        Assert.NotNull(reply.Gate);
        Assert.Equal("5550100", reply.Gate!.PhoneNumber);
        Assert.Equal("Main Gate", reply.Gate.SiteName);
        Assert.Equal("""{"phoneNumber":"5550100"}""", stub.Requests[0].Body);

        var emptyReply = await api.OpenGateAsync("5550100");
        Assert.Null(emptyReply.Gate);
    }
}
