using System.Net;
using System.Text;
using Doorking.Core.Auth;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class DoorkingAuthHandlerTests
{
    internal sealed class FakeStepUpCoordinator : IStepUpCoordinator
    {
        private readonly Func<StepUpChallenge, CancellationToken, Task<bool>> _handler;
        public List<StepUpChallenge> Challenges { get; } = [];

        public FakeStepUpCoordinator(bool result)
            : this((_, _) => Task.FromResult(result))
        {
        }

        public FakeStepUpCoordinator(Func<StepUpChallenge, CancellationToken, Task<bool>> handler)
        {
            _handler = handler;
        }

        public Task<bool> RequestStepUpAsync(StepUpChallenge challenge, CancellationToken ct = default)
        {
            Challenges.Add(challenge);
            return _handler(challenge, ct);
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

    [Fact]
    public async Task On403StepUp_SkipsBufferingWhenBodyExceeds256KiBWithKnownLength()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_valid_token"));
        var coordinator = new FakeStepUpCoordinator(result: true);
        var payload = new byte[DoorkingAuthHandler.MaxBufferedBodyBytes + 1];
        for (var i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)(i % 251);
        }

        byte[]? received = null;
        var stub = new StubHttpMessageHandler(req =>
        {
            received = req.Content!.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            return StubHttpMessageHandler.JsonResponse(
                """{"error":"Step-up needed","stepUp":true,"canUsePassword":true}""",
                HttpStatusCode.Forbidden);
        });

        using var handler = new DoorkingAuthHandler(store, stub, coordinator);
        using var client = new HttpClient(handler);

        using var content = new ByteArrayContent(payload);
        var response = await client.PostAsync("https://gate.example.com/api/firmware", content);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Single(stub.Requests);
        Assert.Empty(coordinator.Challenges);
        Assert.Equal(payload, received);
    }

    [Fact]
    public async Task On403StepUp_SkipsBufferingWhenStreamingBodyExceeds256KiBWithoutContentLength()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_valid_token"));
        var coordinator = new FakeStepUpCoordinator(result: true);
        var payload = new byte[DoorkingAuthHandler.MaxBufferedBodyBytes + 1024];
        for (var i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)((i * 7) % 251);
        }

        byte[]? received = null;
        var stub = new StubHttpMessageHandler(req =>
        {
            received = req.Content!.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            return StubHttpMessageHandler.JsonResponse(
                """{"error":"Step-up needed","stepUp":true,"canUsePassword":true}""",
                HttpStatusCode.Forbidden);
        });

        using var handler = new DoorkingAuthHandler(store, stub, coordinator);
        using var client = new HttpClient(handler);

        using var nonSeekable = new NonSeekableMemoryStream(payload);
        using var content = new StreamContent(nonSeekable);
        Assert.Null(content.Headers.ContentLength);

        var response = await client.PostAsync("https://gate.example.com/api/firmware", content);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Single(stub.Requests);
        Assert.Empty(coordinator.Challenges);
        Assert.Equal(payload, received);
    }

    [Fact]
    public async Task On403StepUp_BuffersBodyAt256KiBAndRetriesWhenConfirmed()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_valid_token"));
        var coordinator = new FakeStepUpCoordinator(result: true);
        var payload = new byte[DoorkingAuthHandler.MaxBufferedBodyBytes];
        for (var i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)(i % 199);
        }

        var receivedBodies = new List<byte[]>();
        var attempt = 0;
        var stub = new StubHttpMessageHandler(req =>
        {
            attempt++;
            receivedBodies.Add(req.Content!.ReadAsByteArrayAsync().GetAwaiter().GetResult());
            return attempt == 1
                ? StubHttpMessageHandler.JsonResponse(
                    """{"error":"Step-up needed","stepUp":true,"canUsePassword":true}""",
                    HttpStatusCode.Forbidden)
                : StubHttpMessageHandler.JsonResponse("""{"ok":true}""", HttpStatusCode.OK);
        });

        using var handler = new DoorkingAuthHandler(store, stub, coordinator);
        using var client = new HttpClient(handler);

        using var content = new ByteArrayContent(payload);
        var response = await client.PostAsync("https://gate.example.com/api/gates/5550100/send", content);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, stub.Requests.Count);
        Assert.Single(coordinator.Challenges);
        Assert.Equal(payload, receivedBodies[0]);
        Assert.Equal(payload, receivedBodies[1]);
    }

    [Fact]
    public async Task On403StepUp_WhenRetryReturns401_ClearsAuthAndFiresSessionExpired()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_valid_token",
            LastGatePhone: "5550100"));
        var coordinator = new FakeStepUpCoordinator(result: true);
        var attempt = 0;
        var stub = new StubHttpMessageHandler(_ =>
        {
            attempt++;
            return attempt == 1
                ? StubHttpMessageHandler.JsonResponse(
                    """{"error":"Confirm identity","stepUp":true,"canUsePassword":true}""",
                    HttpStatusCode.Forbidden)
                : StubHttpMessageHandler.JsonResponse("""{"error":"Unauthorized"}""", HttpStatusCode.Unauthorized);
        });

        using var handler = new DoorkingAuthHandler(store, stub, coordinator);
        using var client = new HttpClient(handler);

        var expiredCount = 0;
        handler.SessionExpired += (_, _) => expiredCount++;

        var response = await client.PostAsync(
            "https://gate.example.com/api/gates/5550100/send",
            new StringContent("""{"confirm":true}""", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(2, stub.Requests.Count);
        Assert.Equal(1, expiredCount);
        Assert.Null(store.Current.Token);
        Assert.Null(store.Current.LastGatePhone);
    }

    [Fact]
    public async Task On403StepUp_WhenServerSwitchedDuringStepUp_AbortsRetryAndPreservesNewSession()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://old.example.com",
            Token: "dks_old_token",
            LastGatePhone: "5550100"));
        var coordinator = new FakeStepUpCoordinator(async (_, ct) =>
        {
            await store.SaveAsync(
                new SessionState(
                    ServerUrl: "https://new.example.com",
                    Token: "dks_new_token",
                    LastGatePhone: "5550200"),
                ct);
            return true;
        });

        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse(
            """{"error":"Confirm identity","stepUp":true,"canUsePassword":true}""",
            HttpStatusCode.Forbidden));

        using var handler = new DoorkingAuthHandler(store, stub, coordinator);
        using var client = new HttpClient(handler);

        var expiredCount = 0;
        handler.SessionExpired += (_, _) => expiredCount++;

        var response = await client.PostAsync(
            "https://old.example.com/api/gates/5550100/send",
            new StringContent("""{"confirm":true}""", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Single(stub.Requests);
        Assert.Equal(0, expiredCount);
        Assert.Equal("https://new.example.com", store.Current.ServerUrl);
        Assert.Equal("dks_new_token", store.Current.Token);
        Assert.Equal("5550200", store.Current.LastGatePhone);
    }

    [Fact]
    public async Task On403StepUp_WhenSignedOutDuringStepUp_AbortsRetryAndReturnsOriginal403()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_old_token",
            LastGatePhone: "5550100"));
        var coordinator = new FakeStepUpCoordinator(async (_, ct) =>
        {
            await store.ClearAuthAsync(ct);
            return true;
        });

        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse(
            """{"error":"Confirm identity","stepUp":true,"canUsePassword":true}""",
            HttpStatusCode.Forbidden));

        using var handler = new DoorkingAuthHandler(store, stub, coordinator);
        using var client = new HttpClient(handler);

        var expiredCount = 0;
        handler.SessionExpired += (_, _) => expiredCount++;

        var response = await client.PostAsync(
            "https://gate.example.com/api/gates/5550100/send",
            new StringContent("""{"confirm":true}""", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Single(stub.Requests);
        Assert.Equal(0, expiredCount);
        Assert.Null(store.Current.Token);
        Assert.Contains("Confirm identity", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task On403StepUp_ReplaysBodyExceeding256KiBWhenRequestOptsInto6MiBCap()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_valid_token"));
        var coordinator = new FakeStepUpCoordinator(result: true);
        var payload = new byte[DoorkingAuthHandler.MaxBufferedBodyBytes + 32_768];
        for (var i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)((i * 13) % 251);
        }

        var receivedBodies = new List<byte[]>();
        var attempt = 0;
        var stub = new StubHttpMessageHandler(req =>
        {
            attempt++;
            receivedBodies.Add(req.Content!.ReadAsByteArrayAsync().GetAwaiter().GetResult());
            return attempt == 1
                ? StubHttpMessageHandler.JsonResponse(
                    """{"error":"Step-up needed","stepUp":true,"canUsePassword":true}""",
                    HttpStatusCode.Forbidden)
                : StubHttpMessageHandler.JsonResponse("""{"ok":true}""", HttpStatusCode.OK);
        });

        using var handler = new DoorkingAuthHandler(store, stub, coordinator);
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "https://gate.example.com/api/gates/5550100/bridges/ota/releases")
        {
            Content = new ByteArrayContent(payload),
        };
        request.Options.Set(DoorkingAuthHandler.MaxBufferedBodyBytesOption, 6 * 1024 * 1024);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Single(coordinator.Challenges);
        Assert.Equal(2, stub.Requests.Count);
        Assert.Equal(payload, receivedBodies[0]);
        Assert.Equal(payload, receivedBodies[1]);
    }

    [Fact]
    public async Task RequestDeadline_PausesDuringStepUpAndReportsTimeout()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_valid_token"));
        var coordinator = new FakeStepUpCoordinator(async (_, ct) =>
        {
            await Task.Delay(180, ct);
            return true;
        });

        var attempt = 0;
        var stub = new StubHttpMessageHandler(_ => ++attempt == 1
            ? StubHttpMessageHandler.JsonResponse(
                """{"error":"Step-up needed","stepUp":true,"canUsePassword":true}""",
                HttpStatusCode.Forbidden)
            : StubHttpMessageHandler.JsonResponse("""{"ok":true}"""));

        using var handler = new DoorkingAuthHandler(store, stub, coordinator)
        {
            DefaultRequestTimeout = TimeSpan.FromMilliseconds(100),
        };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };

        var ok = await client.PostAsync(
            "https://gate.example.com/api/me/share-invites/inv-1/accept",
            new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(2, stub.Requests.Count);

        var slowStub = new StubHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });
        using var slowHandler = new DoorkingAuthHandler(store, slowStub)
        {
            DefaultRequestTimeout = TimeSpan.FromMilliseconds(80),
        };
        using var slowClient = new HttpClient(slowHandler) { Timeout = Timeout.InfiniteTimeSpan };

        var ex = await Assert.ThrowsAsync<TaskCanceledException>(() =>
            slowClient.GetAsync("https://gate.example.com/api/session"));
        Assert.IsType<TimeoutException>(ex.InnerException);
    }

    [Fact]
    public async Task RequestDeadline_TimesOutWhenOkResponseBodyStalls()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_valid_token"));
        var stub = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StallingHttpContent(),
        });

        using var handler = new DoorkingAuthHandler(store, stub)
        {
            DefaultRequestTimeout = TimeSpan.FromMilliseconds(80),
        };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://gate.example.com/api/session");

        var ex = await Assert.ThrowsAsync<TaskCanceledException>(() =>
            client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead));
        Assert.IsType<TimeoutException>(ex.InnerException);
    }

    [Fact]
    public async Task RequestDeadline_TimesOutWhenForbiddenBodyStallsEvenWithStreamResponse()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_valid_token"));
        var stub = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StallingHttpContent(),
        });

        using var handler = new DoorkingAuthHandler(store, stub)
        {
            DefaultRequestTimeout = TimeSpan.FromMilliseconds(80),
        };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://gate.example.com/api/session");
        request.Options.Set(DoorkingAuthHandler.StreamResponseOption, true);

        var ex = await Assert.ThrowsAsync<TaskCanceledException>(() =>
            client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead));
        Assert.IsType<TimeoutException>(ex.InnerException);
    }

    [Fact]
    public async Task StreamResponse_ReturnsAtHeadersDirectlyAndAfterStepUpRetry()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_valid_token"));
        var directStub = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StallingHttpContent(),
        });

        using var directHandler = new DoorkingAuthHandler(store, directStub)
        {
            DefaultRequestTimeout = TimeSpan.FromMilliseconds(80),
        };
        using var directClient = new HttpClient(directHandler) { Timeout = Timeout.InfiniteTimeSpan };
        using var directRequest = new HttpRequestMessage(HttpMethod.Get, "https://gate.example.com/api/gates/5550100/cameras/live/0");
        directRequest.Options.Set(DoorkingAuthHandler.StreamResponseOption, true);

        using var directResponse = await directClient.SendAsync(directRequest, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, directResponse.StatusCode);

        var coordinator = new FakeStepUpCoordinator(true);
        var attempt = 0;
        var retryStub = new StubHttpMessageHandler(_ => ++attempt == 1
            ? StubHttpMessageHandler.JsonResponse(
                """{"error":"Step-up needed","stepUp":true,"canUsePassword":true}""",
                HttpStatusCode.Forbidden)
            : new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StallingHttpContent(),
            });

        using var retryHandler = new DoorkingAuthHandler(store, retryStub, coordinator)
        {
            DefaultRequestTimeout = TimeSpan.FromMilliseconds(80),
        };
        using var retryClient = new HttpClient(retryHandler) { Timeout = Timeout.InfiniteTimeSpan };
        using var retryRequest = new HttpRequestMessage(HttpMethod.Get, "https://gate.example.com/api/gates/5550100/cameras/live/0");
        retryRequest.Options.Set(DoorkingAuthHandler.StreamResponseOption, true);

        using var retryResponse = await retryClient.SendAsync(retryRequest, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, retryResponse.StatusCode);
        Assert.Single(coordinator.Challenges);
        Assert.Equal(2, retryStub.Requests.Count);
    }

    [Fact]
    public async Task On401WithStalledBody_ClearsAuthAndTimesOut()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_expired_token",
            LastGatePhone: "5550100"));
        var stub = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StallingHttpContent(),
        });

        using var handler = new DoorkingAuthHandler(store, stub)
        {
            DefaultRequestTimeout = TimeSpan.FromMilliseconds(80),
        };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://gate.example.com/api/gates");

        var expiredCount = 0;
        handler.SessionExpired += (_, _) => expiredCount++;

        var ex = await Assert.ThrowsAsync<TaskCanceledException>(() =>
            client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead));

        Assert.IsType<TimeoutException>(ex.InnerException);
        Assert.Equal(1, expiredCount);
        Assert.Null(store.Current.Token);
        Assert.Null(store.Current.LastGatePhone);
    }

    [Fact]
    public async Task On403StepUpRetry401WithStalledBody_ClearsAuthAndTimesOut()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_expired_token",
            LastGatePhone: "5550100"));
        var coordinator = new FakeStepUpCoordinator(result: true);
        var attempt = 0;
        var stub = new StubHttpMessageHandler(_ => ++attempt == 1
            ? StubHttpMessageHandler.JsonResponse(
                """{"error":"Step-up needed","stepUp":true,"canUsePassword":true}""",
                HttpStatusCode.Forbidden)
            : new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StallingHttpContent(),
            });

        using var handler = new DoorkingAuthHandler(store, stub, coordinator)
        {
            DefaultRequestTimeout = TimeSpan.FromMilliseconds(80),
        };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://gate.example.com/api/gates/5550100/send")
        {
            Content = new StringContent("""{"confirm":true}""", Encoding.UTF8, "application/json"),
        };

        var expiredCount = 0;
        handler.SessionExpired += (_, _) => expiredCount++;

        var ex = await Assert.ThrowsAsync<TaskCanceledException>(() =>
            client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead));

        Assert.IsType<TimeoutException>(ex.InnerException);
        Assert.Equal(1, expiredCount);
        Assert.Null(store.Current.Token);
        Assert.Null(store.Current.LastGatePhone);
        Assert.Equal(2, stub.Requests.Count);
    }

    [Fact]
    public async Task On401WithInfiniteTimeout_ClearsAuthAndReturns401()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_expired_token",
            LastGatePhone: "5550100"));
        var stub = new StubHttpMessageHandler(_ =>
            StubHttpMessageHandler.JsonResponse("""{"error":"Unauthorized"}""", HttpStatusCode.Unauthorized));

        using var handler = new DoorkingAuthHandler(store, stub)
        {
            DefaultRequestTimeout = Timeout.InfiniteTimeSpan,
        };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };

        var expiredCount = 0;
        handler.SessionExpired += (_, _) => expiredCount++;

        using var response = await client.GetAsync("https://gate.example.com/api/events");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(1, expiredCount);
        Assert.Null(store.Current.Token);
        Assert.Null(store.Current.LastGatePhone);
    }

    private sealed class StallingHttpContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Task.Delay(TimeSpan.FromSeconds(5));

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) =>
            Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class NonSeekableMemoryStream(byte[] data) : Stream
    {
        private int _offset;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var available = data.Length - _offset;
            if (available <= 0)
            {
                return 0;
            }

            var toCopy = Math.Min(count, available);
            Buffer.BlockCopy(data, _offset, buffer, offset, toCopy);
            _offset += toCopy;
            return toCopy;
        }
    }
}
