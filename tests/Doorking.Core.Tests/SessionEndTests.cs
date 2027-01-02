using System.Net;
using System.Text;
using Doorking.Core.Auth;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Doorking.Core.Tests;

/// <summary>Requests and live updates share one sign-in handler, so the app hears about an ended session from either.</summary>
public sealed class SessionEndTests
{
    private const string Phone = "5550185";
    private const string Expired = """{"error":"Sign in."}""";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExpiryFoundByEitherSide_ShowsSignInOnce(bool liveUpdatesFirst)
    {
        using var app = new TestApp();
        var request = app.Api.ListGatesAsync();
        var live = app.ReadLiveUpdatesAsync();
        var (first, second) = liveUpdatesFirst ? (app.LiveReply, app.RequestReply) : (app.RequestReply, app.LiveReply);

        first.SetResult(Json(Expired, HttpStatusCode.Unauthorized));
        await EndAsync(liveUpdatesFirst ? live : request);

        Assert.Equal(AppScreen.SignIn, app.Shell.CurrentScreen);
        Assert.Null(app.Shell.ActiveGate);
        Assert.Equal("Your session expired. Please sign in again.", app.Shell.ErrorMessage);

        second.SetResult(Json(Expired, HttpStatusCode.Unauthorized));
        await EndAsync(liveUpdatesFirst ? request : live);

        Assert.Equal(1, app.Expiries);
    }

    [Fact]
    public async Task ExpiryFoundByBothSidesAtOnce_ShowsSignInOnce()
    {
        using var app = new TestApp();
        var request = app.Api.ListGatesAsync();
        var live = app.ReadLiveUpdatesAsync();
        app.Store.HoldUpdates();

        // Both replies see the expired token before either has cleared it.
        app.LiveReply.SetResult(Json(Expired, HttpStatusCode.Unauthorized));
        app.RequestReply.SetResult(Json(Expired, HttpStatusCode.Unauthorized));
        await app.Store.WaitForUpdatesAsync(2);
        app.Store.ReleaseUpdates();
        await live;
        await Assert.ThrowsAsync<DoorkingApiException>(() => request);

        Assert.Equal(1, app.Expiries);
        Assert.Equal(AppScreen.SignIn, app.Shell.CurrentScreen);
        Assert.False(app.Store.Current.HasToken);
    }

    [Theory]
    [InlineData(true, HttpStatusCode.Unauthorized, Expired)]
    [InlineData(false, HttpStatusCode.Unauthorized, Expired)]
    [InlineData(true, HttpStatusCode.Forbidden, """{"error":"Change it.","mustChangePassword":true}""")]
    [InlineData(false, HttpStatusCode.Forbidden, """{"error":"Change it.","mustChangePassword":true}""")]
    public async Task LateReplyToAnEarlierSignIn_DoesNotSignOutTheNextUser(bool fromLiveUpdates, HttpStatusCode code, string reply)
    {
        using var app = new TestApp();
        Task request = fromLiveUpdates ? app.ReadLiveUpdatesAsync() : app.Api.ListGatesAsync();
        await app.Store.SaveAsync(app.Store.Current.WithSignIn(app.Store.Current.ServerUrl, "next-user"));

        (fromLiveUpdates ? app.LiveReply : app.RequestReply).SetResult(Json(reply, code));
        await EndAsync(request);

        Assert.Equal(0, app.Expiries);
        Assert.Equal("next-user", app.Store.Current.Token);
        Assert.Equal(AppScreen.StaffConsole, app.Shell.CurrentScreen);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, Expired)]
    [InlineData(HttpStatusCode.Forbidden, """{"error":"Change it.","mustChangePassword":true}""")]
    public async Task LiveUpdatesEndingDuringSignOut_LetSignOutFinish(HttpStatusCode code, string reply)
    {
        using var app = new TestApp();
        var live = app.ReadLiveUpdatesAsync();
        var signOut = app.Shell.SignOutAsync();

        app.LiveReply.SetResult(Json(reply, code));
        await live;
        app.RequestReply.SetResult(Json("""{"ok":true}"""));
        await signOut;

        Assert.Equal(AppScreen.SignIn, app.Shell.CurrentScreen);
        Assert.Null(app.Shell.ErrorMessage);
        Assert.Null(app.Shell.ActiveGate);
        Assert.False(app.Shell.IsBusy);
        Assert.False(app.Store.Current.HasToken);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GateChangeStartedDuringSignOut_IsIgnored(bool opensAnother)
    {
        using var app = new TestApp();
        var live = app.ReadLiveUpdatesAsync();
        var signOut = app.Shell.SignOutAsync();
        var requests = app.Requests;

        Task change = opensAnother ? app.Shell.OpenGateAsync(new GateInfoDto { PhoneNumber = "5550199" }) : app.Shell.CloseGateAsync();
        Assert.Equal(requests, app.Requests);
        await change;

        app.LiveReply.SetResult(Json(Expired, HttpStatusCode.Unauthorized));
        await live;
        app.RequestReply.SetResult(Json("""{"ok":true}"""));
        await signOut;

        Assert.Equal(AppScreen.SignIn, app.Shell.CurrentScreen);
        Assert.Null(app.Shell.ActiveGate);
        Assert.False(app.Shell.IsBusy);
        Assert.False(app.Store.Current.HasToken);
    }

    [Fact]
    public async Task SecondSignOut_JoinsTheFirst()
    {
        using var app = new TestApp();
        var first = app.Shell.SignOutAsync();
        var second = app.Shell.SignOutAsync();
        Assert.Equal(1, app.Requests);
        Assert.False(second.IsCompleted);

        app.RequestReply.SetResult(Json("""{"ok":true}"""));
        await Task.WhenAll(first, second);

        Assert.Equal(AppScreen.SignIn, app.Shell.CurrentScreen);
        Assert.Null(app.Shell.ErrorMessage);
        Assert.False(app.Shell.IsBusy);

        // Gate changes are possible again.
        var requests = app.Requests;
        await app.Shell.CloseGateAsync();
        Assert.Equal(requests + 1, app.Requests);
    }

    [Theory]
    [InlineData("https://gate.example.com")]
    [InlineData("https://other.example.com")]
    public async Task InviteLinkDuringSignOut_WaitsForItAndKeepsTheInvite(string server)
    {
        using var app = new TestApp();
        app.Shell.ConfirmServerSwitchAsync = (_, _) => Task.FromResult(true);
        var signOut = app.Shell.SignOutAsync();

        var link = app.Shell.HandleDeepLinkAsync(new Uri(
            $"doorking://invite?server={Uri.EscapeDataString(server)}&token=InviteToken_0123456789"));
        Assert.Equal(1, app.Requests);
        Assert.Equal(AppScreen.StaffConsole, app.Shell.CurrentScreen);

        app.RequestReply.SetResult(Json("""{"ok":true}"""));
        await Task.WhenAll(signOut, link);

        Assert.Equal(AppScreen.SignIn, app.Shell.CurrentScreen);
        Assert.Equal(server, app.Store.Current.ServerUrl);
        Assert.Equal("InviteToken_0123456789", app.Shell.PendingInviteToken);
        Assert.False(app.Store.Current.HasToken);
    }

    [Fact]
    public async Task ConfigureLinkForTheSameServerDuringSignOut_KeepsItsGate()
    {
        using var app = new TestApp();
        var signOut = app.Shell.SignOutAsync();

        var link = app.Shell.HandleDeepLinkAsync(new Uri(
            "doorking://configure?server=https%3A%2F%2Fgate.example.com&gate=east-entry"));
        app.RequestReply.SetResult(Json("""{"ok":true}"""));
        await Task.WhenAll(signOut, link);

        Assert.Equal(AppScreen.SignIn, app.Shell.CurrentScreen);
        Assert.Equal("east-entry", app.Shell.PendingGateSlug);
        Assert.Null(app.Shell.StatusNotice);
    }

    [Fact]
    public async Task ConfigureLinkAfterSignOutClearedTheToken_StillJoinsIt()
    {
        using var app = new TestApp();
        app.Shell.ConfirmServerSwitchAsync = (_, _) => Task.FromResult(true);
        var opened = new List<string>();
        app.Shell.ServerConfigured += (_, server) => opened.Add(server);
        var first = app.Shell.HandleDeepLinkAsync(new Uri("doorking://configure?server=https%3A%2F%2Fone.example.com"));
        app.Store.HoldUpdates();
        app.RequestReply.SetResult(Json("""{"ok":true}"""));
        await app.Store.WaitForUpdatesAsync(1);
        Assert.False(app.Store.Current.HasToken);

        var second = app.Shell.HandleDeepLinkAsync(new Uri("doorking://configure?server=https%3A%2F%2Ftwo.example.com"));
        Assert.Equal(AppScreen.StaffConsole, app.Shell.CurrentScreen);
        app.Store.ReleaseUpdates();
        await Task.WhenAll(first, second);

        Assert.Equal("https://two.example.com", app.Store.Current.ServerUrl);
        Assert.Equal("https://two.example.com", app.Shell.PendingServerUrl);
        Assert.Equal(["https://two.example.com"], opened);
        Assert.Equal(AppScreen.SignIn, app.Shell.CurrentScreen);
    }

    [Fact]
    public async Task TwoConfirmedServerSwitches_LeadToTheNewestOnly()
    {
        using var app = new TestApp();
        app.Shell.ConfirmServerSwitchAsync = (_, _) => Task.FromResult(true);
        var opened = new List<string>();
        app.Shell.ServerConfigured += (_, server) => opened.Add(server);

        var first = app.Shell.HandleDeepLinkAsync(new Uri("doorking://configure?server=https%3A%2F%2Fone.example.com"));
        var second = app.Shell.HandleDeepLinkAsync(new Uri("doorking://configure?server=https%3A%2F%2Ftwo.example.com"));
        app.RequestReply.SetResult(Json("""{"ok":true}"""));
        await Task.WhenAll(first, second);

        Assert.Equal("https://two.example.com", app.Store.Current.ServerUrl);
        Assert.Equal(["https://two.example.com"], opened);
        Assert.Equal(1, app.Requests);
    }

    [Fact]
    public async Task LiveUpdatesEndingDuringAConfirmedServerSwitch_KeepTheNewServer()
    {
        using var app = new TestApp();
        app.Shell.ConfirmServerSwitchAsync = (_, _) => Task.FromResult(true);
        var live = app.ReadLiveUpdatesAsync();
        var link = app.Shell.HandleDeepLinkAsync(new Uri(
            "doorking://invite?server=https%3A%2F%2Fother.example.com&token=InviteToken_0123456789"));

        app.LiveReply.SetResult(Json(Expired, HttpStatusCode.Unauthorized));
        await live;
        app.RequestReply.SetResult(Json("""{"ok":true}"""));
        await link;

        Assert.Equal("https://other.example.com", app.Store.Current.ServerUrl);
        Assert.Equal("InviteToken_0123456789", app.Shell.PendingInviteToken);
        Assert.Equal(AppScreen.SignIn, app.Shell.CurrentScreen);
        Assert.Null(app.Shell.ErrorMessage);
    }

    [Fact]
    public async Task RequiredPasswordChangeFoundByLiveUpdates_IsShown()
    {
        using var app = new TestApp();
        var live = app.ReadLiveUpdatesAsync();

        app.LiveReply.SetResult(Json("""{"error":"Change it.","mustChangePassword":true}""", HttpStatusCode.Forbidden));
        await live;

        Assert.Equal(AppScreen.ForcedPasswordChange, app.Shell.CurrentScreen);
    }

    [Fact]
    public async Task LiveUpdates_AreNotLimitedByTheRequestTimeout()
    {
        using var app = new TestApp();
        app.Auth.DefaultRequestTimeout = TimeSpan.FromMilliseconds(20);
        var live = app.ReadLiveUpdatesAsync(stopAfterFirst: true);

        await Task.Delay(200);
        app.LiveReply.SetResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                "event: job\ndata: {\"job\":{\"state\":\"running\",\"what\":\"residents\"}}\n\n", Encoding.UTF8, "text/event-stream"),
        });

        Assert.Equal(1, await live.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(1, app.LiveRequests);
    }

    [Fact]
    public async Task LiveUpdates_DoNotAskTheUserToConfirmTheirIdentity()
    {
        using var app = new TestApp();
        var live = app.ReadLiveUpdatesAsync();

        app.LiveReply.SetResult(Json("""{"error":"Confirm.","stepUp":true,"canUsePassword":true}""", HttpStatusCode.Forbidden));
        await live;

        Assert.Equal(0, app.StepUp.Requests);
        Assert.Equal(1, app.LiveRequests);
    }

    [Theory]
    [InlineData("doorking://configure?server=https%3A%2F%2Fother.example.com", false)]
    [InlineData("doorking://invite?server=https%3A%2F%2Fgate.example.com&token=InviteToken_0123456789", false)]
    [InlineData("doorking://invite?server=https%3A%2F%2Fgate.example.com&token=InviteToken_0123456789", true)]
    public async Task LinkOpenedDuringAGateChange_LeavesTheAppReady(string link, bool signedIn)
    {
        using var app = new TestApp();
        if (!signedIn)
        {
            await app.Store.ClearAuthAsync();
        }

        var opening = app.Shell.OpenGateAsync(new GateInfoDto { PhoneNumber = Phone, Role = "admin" });
        Assert.True(app.Shell.IsBusy);

        await app.Shell.HandleDeepLinkAsync(new Uri(link));
        Assert.False(app.Shell.IsBusy);

        app.RequestReply.SetResult(Json("{}"));
        await opening;

        Assert.False(app.Shell.IsBusy);
        Assert.Equal(AppScreen.SignIn, app.Shell.CurrentScreen);
    }

    /// <summary>Waits for a request that the server refuses, or for live updates, which end without an error.</summary>
    private static async Task EndAsync(Task task)
    {
        try
        {
            await task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (DoorkingApiException)
        {
        }
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    /// <summary>The app as it is registered for real, signed in with a gate open. Only the network is replaced.</summary>
    private sealed class TestApp : IDisposable
    {
        private readonly ServiceProvider _services;
        private int _expiries;
        private int _liveRequests;
        private int _requests;

        public TestApp()
        {
            // Without a context, posted work runs at once instead of some time after a reply.
            SynchronizationContext.SetSynchronizationContext(null);
            _services = new ServiceCollection()
                .AddSingleton<ISessionStore>(Store)
                .AddSingleton<IStepUpCoordinator>(StepUp)
                .AddDoorkingCore()
                .BuildServiceProvider();
            Auth = _services.GetRequiredService<DoorkingAuthHandler>();
            Auth.InnerHandler?.Dispose();
            Auth.InnerHandler = new Network(this);
            Auth.SessionExpired += (_, _) => Interlocked.Increment(ref _expiries);
            Api = _services.GetRequiredService<DoorkingApiClient>();
            Shell = _services.GetRequiredService<AppShellViewModel>();
            Shell.ActiveGate = new GateInfoDto { PhoneNumber = Phone, Role = "admin" };
            Shell.CurrentScreen = AppScreen.StaffConsole;
        }

        public HeldSessionStore Store { get; } = new();
        public CountingStepUp StepUp { get; } = new();
        public DoorkingAuthHandler Auth { get; }
        public DoorkingApiClient Api { get; }
        public AppShellViewModel Shell { get; }
        public TaskCompletionSource<HttpResponseMessage> LiveReply { get; } = new();
        public TaskCompletionSource<HttpResponseMessage> RequestReply { get; } = new();
        public int Expiries => Volatile.Read(ref _expiries);
        public int Requests => Volatile.Read(ref _requests);
        public int LiveRequests => Volatile.Read(ref _liveRequests);

        /// <summary>Reads live updates until they end or 10 seconds pass, and returns how many arrived.</summary>
        public async Task<int> ReadLiveUpdatesAsync(bool stopAfterFirst = false)
        {
            var count = 0;
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await foreach (var _ in _services.GetRequiredService<GateSseClient>().StreamGateEventsAsync(Phone, limit.Token))
            {
                count++;
                if (stopAfterFirst)
                {
                    break;
                }
            }

            return count;
        }

        public void Dispose()
        {
            _services.Dispose();
            Store.Dispose();
        }

        private sealed class Network(TestApp app) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var isLive = request.RequestUri?.AbsolutePath.EndsWith("/events", StringComparison.Ordinal) == true;
                Interlocked.Increment(ref isLive ? ref app._liveRequests : ref app._requests);

                return (isLive ? app.LiveReply : app.RequestReply).Task.WaitAsync(cancellationToken);
            }
        }
    }

    private sealed class CountingStepUp : IStepUpCoordinator
    {
        public int Requests { get; private set; }

        public Task<bool> RequestStepUpAsync(StepUpChallenge challenge, CancellationToken ct = default)
        {
            Requests++;
            return Task.FromResult(true);
        }
    }

    /// <summary>Writes one at a time after an await, like the session file in the app. A test can hold the writes back.</summary>
    private sealed class HeldSessionStore : ISessionStore, IDisposable
    {
        private readonly InMemorySessionStore _inner = new(new SessionState("https://gate.example.com", "test-token"));
        private readonly SemaphoreSlim _arrived = new(0);
        private TaskCompletionSource? _hold;

        public SessionState Current => _inner.Current;

        public event EventHandler<SessionState>? StateChanged
        {
            add => _inner.StateChanged += value;
            remove => _inner.StateChanged -= value;
        }

        public void Dispose() => _arrived.Dispose();

        public void HoldUpdates() => _hold = new TaskCompletionSource();

        public void ReleaseUpdates() => _hold?.SetResult();

        public async Task WaitForUpdatesAsync(int count)
        {
            for (var i = 0; i < count; i++)
            {
                Assert.True(await _arrived.WaitAsync(TimeSpan.FromSeconds(10)), "A reply did not try to end the session.");
            }
        }

        public Task<SessionState> LoadAsync(CancellationToken ct = default) => _inner.LoadAsync(ct);

        public Task SaveAsync(SessionState state, CancellationToken ct = default) => _inner.SaveAsync(state, ct);

        public Task ClearAuthAsync(CancellationToken ct = default) => _inner.ClearAuthAsync(ct);

        public async Task<SessionState> UpdateAsync(Func<SessionState, SessionState> updater, CancellationToken ct = default)
        {
            _arrived.Release();
            if (_hold is { } hold)
            {
                await hold.Task;
            }

            return await _inner.UpdateAsync(updater, ct);
        }
    }
}
