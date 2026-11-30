using System.Net;
using System.Text;
using Doorking.Core.Auth;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class DoorkingAuthHandlerTests
{
    private sealed class FakeStepUpCoordinator : IStepUpCoordinator
    {
        private readonly bool _result;
        public List<StepUpChallenge> Challenges { get; } = [];

        public FakeStepUpCoordinator(bool result) => _result = result;

        public Task<bool> RequestStepUpAsync(StepUpChallenge challenge, CancellationToken ct = default)
        {
            Challenges.Add(challenge);
            return Task.FromResult(_result);
        }
    }

    [Fact]
    public async Task AttachesBearerTokenOnlyWhenOriginMatchesServerUrl()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com:8443",
            Token: "dks_test_token_123"));
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""));
        using var handler = new DoorkingAuthHandler(store, stub);
        using var client = new HttpClient(handler);

        // Matching origin
        await client.GetAsync("https://gate.example.com:8443/api/gates");
        // Different host
        await client.GetAsync("https://evil.example.net:8443/api/gates");
        // Different port
        await client.GetAsync("https://gate.example.com:443/api/gates");
        // Different scheme
        await client.GetAsync("http://gate.example.com:8443/api/gates");

        Assert.Equal(4, stub.Requests.Count);
        Assert.Equal("Bearer dks_test_token_123", stub.Requests[0].Headers["Authorization"]);
        Assert.False(stub.Requests[1].Headers.ContainsKey("Authorization"));
        Assert.False(stub.Requests[2].Headers.ContainsKey("Authorization"));
        Assert.False(stub.Requests[3].Headers.ContainsKey("Authorization"));
    }

    [Fact]
    public async Task AddsClientAuthBearerHeaderOnSignInInviteAndSsoExchangeEndpoints()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_existing_token"));
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""));
        using var handler = new DoorkingAuthHandler(store, stub);
        using var client = new HttpClient(handler);

        await client.PostAsync("https://gate.example.com/api/session", new StringContent("{}", Encoding.UTF8, "application/json"));
        await client.PostAsync("https://gate.example.com/api/invite", new StringContent("{}", Encoding.UTF8, "application/json"));
        await client.PostAsync("https://gate.example.com/api/sso/native-exchange", new StringContent("{}", Encoding.UTF8, "application/json"));
        await client.GetAsync("https://gate.example.com/api/session");

        Assert.Equal("bearer", stub.Requests[0].Headers["X-Client-Auth"]);
        Assert.False(stub.Requests[0].Headers.ContainsKey("Authorization"));

        Assert.Equal("bearer", stub.Requests[1].Headers["X-Client-Auth"]);
        Assert.False(stub.Requests[1].Headers.ContainsKey("Authorization"));

        Assert.Equal("bearer", stub.Requests[2].Headers["X-Client-Auth"]);
        Assert.False(stub.Requests[2].Headers.ContainsKey("Authorization"));

        Assert.False(stub.Requests[3].Headers.ContainsKey("X-Client-Auth"));
        Assert.Equal("Bearer dks_existing_token", stub.Requests[3].Headers["Authorization"]);
    }

    [Fact]
    public async Task On401_ClearsAuthAndFiresSessionExpired()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_expired_token",
            LastGatePhone: "5550100"));
        var stub = new StubHttpMessageHandler(_ =>
            StubHttpMessageHandler.JsonResponse("""{"error":"Unauthorized"}""", HttpStatusCode.Unauthorized));
        using var handler = new DoorkingAuthHandler(store, stub);
        using var client = new HttpClient(handler);

        var expiredCount = 0;
        handler.SessionExpired += (_, _) => expiredCount++;

        var response = await client.GetAsync("https://gate.example.com/api/gates");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(1, expiredCount);
        Assert.Null(store.Current.Token);
        Assert.Null(store.Current.LastGatePhone);
    }

    [Fact]
    public async Task On403MustChangePassword_FiresMustChangePasswordRequired()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_valid_token"));
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse(
            """{"error":"Password change required","mustChangePassword":true}""",
            HttpStatusCode.Forbidden));
        using var handler = new DoorkingAuthHandler(store, stub);
        using var client = new HttpClient(handler);

        var fired = 0;
        handler.MustChangePasswordRequired += (_, _) => fired++;

        var response = await client.GetAsync("https://gate.example.com/api/gates");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(1, fired);
        Assert.Contains("mustChangePassword", body);
    }

    [Fact]
    public async Task On403StepUp_ClonesAndRetriesOriginalRequestOnceWhenConfirmed()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_valid_token"));
        var coordinator = new FakeStepUpCoordinator(result: true);
        var attempt = 0;

        var stub = new StubHttpMessageHandler(_ =>
        {
            attempt++;
            return attempt == 1
                ? StubHttpMessageHandler.JsonResponse(
                    """{"error":"Confirm identity","stepUp":true,"hasPasskey":true,"canUsePassword":true}""",
                    HttpStatusCode.Forbidden)
                : StubHttpMessageHandler.JsonResponse("""{"ok":true}""", HttpStatusCode.OK);
        });

        using var handler = new DoorkingAuthHandler(store, stub, coordinator);
        using var client = new HttpClient(handler);

        using var content = new StringContent("""{"confirm":true}""", Encoding.UTF8, "application/json");
        var response = await client.PostAsync("https://gate.example.com/api/gates/5550100/send", content);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, stub.Requests.Count);
        Assert.Equal("""{"confirm":true}""", stub.Requests[0].Body);
        Assert.Equal("""{"confirm":true}""", stub.Requests[1].Body);
        Assert.Single(coordinator.Challenges);
        Assert.True(coordinator.Challenges[0].HasPasskey);
        Assert.True(coordinator.Challenges[0].CanUsePassword);
        Assert.Equal("Confirm identity", coordinator.Challenges[0].Message);
    }

    [Fact]
    public async Task On403StepUp_DoesNotRetryWhenDeclinedAndPreservesResponseBody()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_valid_token"));
        var coordinator = new FakeStepUpCoordinator(result: false);
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse(
            """{"error":"Step-up needed","stepUp":true,"canUsePassword":true}""",
            HttpStatusCode.Forbidden));

        using var handler = new DoorkingAuthHandler(store, stub, coordinator);
        using var client = new HttpClient(handler);

        var response = await client.PostAsync(
            "https://gate.example.com/api/gates/5550100/send",
            new StringContent("""{"confirm":true}""", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Single(stub.Requests);
        Assert.Single(coordinator.Challenges);
        Assert.Contains("Step-up needed", await response.Content.ReadAsStringAsync());
    }
}
