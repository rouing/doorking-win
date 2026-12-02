using System.Net;
using System.Text;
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

        var pdf = await api.DownloadResidentInstructionsPdfAsync("5550100", new InstructionsPdfRequest("101", "4829"));
        Assert.Equal("%PDF-1.7", Encoding.ASCII.GetString(pdf));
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
}
