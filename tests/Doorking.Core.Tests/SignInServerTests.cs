using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Doorking.Core.Auth;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Doorking.Core.Tests;

/// <summary>
/// A sign-in stays with the server it started with, whatever links are opened meanwhile. Every secret in these tests
/// names its server, so each test also checks that no request carried a secret to another one. They run on one thread,
/// like the app, and only the saving leaves it.
/// </summary>
public sealed class SignInServerTests
{
    private const string One = "https://one.example.com";
    private const string Two = "https://two.example.com";
    private const string OtherPort = "https://one.example.com:8443";
    private const string ConfigureOne = "doorking://configure?server=https%3A%2F%2Fone.example.com";
    private const string ConfigureTwo = "doorking://configure?server=https%3A%2F%2Ftwo.example.com";
    private const string ConfigureOtherPort = "doorking://configure?server=https%3A%2F%2Fone.example.com%3A8443";
    private const string NewInvite = "InviteToken_0123456789";
    private const string InviteTwo = "doorking://invite?server=https%3A%2F%2Ftwo.example.com&token=" + NewInvite;
    private const string TokenOfOne = "token@one";

    public enum SignInKind
    {
        Social,
        Sso,
        Passkey,
        Password,
        Invite,
        FirstSetup,
    }

    public enum LinkTime
    {
        BeforeTheAnswer,
        DuringTheExchange,
        BeforeTheTokenIsSaved,
        WhileTheSessionLoads,
    }

    public static TheoryData<SignInKind, LinkTime, string> Switches()
    {
        var data = new TheoryData<SignInKind, LinkTime, string>();
        foreach (var kind in Enum.GetValues<SignInKind>())
        {
            foreach (var time in Enum.GetValues<LinkTime>())
            {
                if (time == LinkTime.BeforeTheAnswer && !WaitsForTheUser(kind))
                {
                    continue;
                }

                data.Add(kind, time, ConfigureTwo);
                data.Add(kind, time, InviteTwo);
                data.Add(kind, time, ConfigureOtherPort);
            }
        }

        return data;
    }

    public static TheoryData<SignInKind> Kinds() => [.. Enum.GetValues<SignInKind>()];

    /// <summary>True if the user acts in the browser or confirms a passkey between two requests.</summary>
    private static bool WaitsForTheUser(SignInKind kind) => kind is SignInKind.Social or SignInKind.Sso or SignInKind.Passkey;

    private static string TargetOf(string link) => link == ConfigureOtherPort ? OtherPort : Two;

    [Theory]
    [MemberData(nameof(Switches))]
    public Task LinkToAnotherServer_DiscardsTheSignIn(SignInKind kind, LinkTime time, string link) => SingleThreadSyncContext.RunAsync(async () =>
    {
        using var app = new TestApp();
        await app.StartAsync(kind);

        Task signIn;
        switch (time)
        {
            case LinkTime.BeforeTheAnswer:
                await app.OpenAsync(link);
                signIn = app.FinishAsync(kind);
                Assert.DoesNotContain(app.Network.Requests, sent => sent.Path == ExchangePath(kind));
                break;

            case LinkTime.DuringTheExchange:
                var exchange = app.Network.Hold(HttpMethod.Post, ExchangePath(kind));
                signIn = app.FinishAsync(kind);
                await exchange.ArrivedAsync();
                await app.OpenAsync(link);
                exchange.Release();
                break;

            case LinkTime.BeforeTheTokenIsSaved:
                var answer = app.Network.Hold(HttpMethod.Post, ExchangePath(kind));
                signIn = app.FinishAsync(kind);
                await answer.ArrivedAsync();
                await app.Store.HoldWritesAsync();
                answer.Release();
                await app.Store.WriteWaitingAsync();
                var opening = app.OpenAsync(link);
                app.Store.ReleaseWrites();
                await opening;
                break;

            default:
                var session = app.Network.Hold(HttpMethod.Get, "/api/session");
                signIn = app.FinishAsync(kind);
                await session.ArrivedAsync();
                await app.OpenAsync(link);
                session.Release();
                break;
        }

        await signIn.WaitAsync(TimeSpan.FromSeconds(10));
        await app.PageSettledAsync();

        Assert.Equal(new SessionState(TargetOf(link)), app.Store.Current);
        Assert.Equal(TargetOf(link), app.SignIn.ServerUrl);
        Assert.Equal(link == InviteTwo, app.SignIn.IsInviteMode);
        Assert.Equal(link == InviteTwo ? NewInvite : "", app.SignIn.InviteToken);
        Assert.Equal(AppScreen.SignIn, app.Shell.CurrentScreen);
        Assert.NotEqual(true, app.Shell.Session?.LoggedIn);
        if (time != LinkTime.BeforeTheTokenIsSaved)
        {
            // There the sign-in can finish just before the link, which then replaces it.
            Assert.Equal(DoorkingApiClient.ServerChangedMessage, app.Error);
        }

        app.Network.AssertNoSecretReachedAnotherServer();
    });

    [Theory]
    [InlineData(SignInKind.Password, ConfigureTwo)]
    [InlineData(SignInKind.Password, InviteTwo)]
    [InlineData(SignInKind.Social, ConfigureTwo)]
    [InlineData(SignInKind.Social, InviteTwo)]
    public Task SignInFinishedWhileALinkWaitsToBeSaved_EndsWithTheLink(SignInKind kind, string link) => SingleThreadSyncContext.RunAsync(async () =>
    {
        using var app = new TestApp();
        await app.StartAsync(kind);
        var exchange = app.Network.Hold(HttpMethod.Post, ExchangePath(kind));
        var signIn = app.FinishAsync(kind);
        await exchange.ArrivedAsync();
        await app.Store.HoldWritesAsync();
        exchange.Release();
        await app.Store.WriteWaitingAsync();

        // The token is saved next, then the writes stop again before the link's turn.
        var holdAgain = app.Store.HoldWritesAsync();
        var opening = app.OpenAsync(link);
        app.Store.ReleaseWrites();
        await holdAgain;
        for (var i = 0; i < 500 && app.Shell.Session?.LoggedIn != true; i++)
        {
            await Task.Delay(10);
        }

        Assert.True(app.Shell.Session?.LoggedIn);
        app.Store.ReleaseWrites();
        await opening.WaitAsync(TimeSpan.FromSeconds(10));
        await signIn.WaitAsync(TimeSpan.FromSeconds(10));
        await app.PageSettledAsync();

        Assert.Equal(new SessionState(Two), app.Store.Current);
        Assert.NotEqual(true, app.Shell.Session?.LoggedIn);
        Assert.Null(app.Shell.ActiveGate);
        Assert.Equal(AppScreen.SignIn, app.Shell.CurrentScreen);
        app.Network.AssertNoSecretReachedAnotherServer();
    });

    [Theory]
    [MemberData(nameof(Kinds))]
    public Task ServerChangedAndBack_SignsInToTheFirstServer(SignInKind kind) => SingleThreadSyncContext.RunAsync(async () =>
    {
        using var app = new TestApp();
        await app.StartAsync(kind);
        await app.OpenAsync(ConfigureTwo);
        await app.OpenAsync(ConfigureOne);
        var exchange = app.Network.Hold(HttpMethod.Post, ExchangePath(kind));
        var signIn = app.FinishAsync(kind);
        await exchange.ArrivedAsync();
        await app.OpenAsync(ConfigureTwo);
        await app.OpenAsync(ConfigureOne);
        exchange.Release();
        await signIn.WaitAsync(TimeSpan.FromSeconds(10));
        await app.PageSettledAsync();

        Assert.Null(app.Error);
        Assert.Equal(One, app.Store.Current.ServerUrl);
        Assert.Equal(TokenOfOne, app.Store.Current.Token);
        Assert.True(app.Shell.Session?.LoggedIn);
        Assert.Equal(AppScreen.StaffConsole, app.Shell.CurrentScreen);
        Assert.Equal(One, Assert.Single(app.Network.Requests, sent => sent.IsPostTo(ExchangePath(kind))).Origin);
        Assert.Single(app.Network.Requests, sent =>
            sent is { Method: "GET", Path: "/api/session", Origin: One, Authorization: "Bearer " + TokenOfOne });
        app.Network.AssertNoSecretReachedAnotherServer();
    });

    [Theory]
    [MemberData(nameof(Kinds))]
    public Task LinkSavedRightAfterTheSignInStarts_DoesNotRedirectTheFirstRequest(SignInKind kind) => SingleThreadSyncContext.RunAsync(async () =>
    {
        using var app = new TestApp();
        await app.Store.HoldWritesAsync();
        var signIn = WaitsForTheUser(kind) ? app.StartAsync(kind) : app.FinishAsync(kind);
        await app.Store.WriteWaitingAsync();
        var opening = app.OpenAsync(ConfigureTwo);
        app.Store.ReleaseWrites();
        await opening.WaitAsync(TimeSpan.FromSeconds(10));
        await signIn.WaitAsync(TimeSpan.FromSeconds(10));
        await app.PageSettledAsync();

        var first = WaitsForTheUser(kind) ? StartPath(kind) : ExchangePath(kind);
        Assert.Equal(One, Assert.Single(app.Network.Requests, sent => sent.IsPostTo(first)).Origin);
        Assert.Equal(new SessionState(Two), app.Store.Current);
        Assert.Equal(Two, app.SignIn.ServerUrl);
        app.Network.AssertNoSecretReachedAnotherServer();
    });

    public static TheoryData<SignInKind, string> KindsAndLinks()
    {
        var data = new TheoryData<SignInKind, string>();
        foreach (var kind in Enum.GetValues<SignInKind>())
        {
            data.Add(kind, ConfigureTwo);
            data.Add(kind, InviteTwo);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(KindsAndLinks))]
    public Task SignInStartedWhileALinkWaitsToBeSaved_SendsItsOwnFormToItsOwnServer(SignInKind kind, string link) => SingleThreadSyncContext.RunAsync(async () =>
    {
        using var app = new TestApp();
        await app.Store.HoldWritesAsync();
        var opening = app.OpenAsync(link);
        await app.Store.WriteWaitingAsync();
        var signIn = WaitsForTheUser(kind) ? app.StartAsync(kind) : app.FinishAsync(kind);
        app.Store.ReleaseWrites();
        await opening.WaitAsync(TimeSpan.FromSeconds(10));
        await signIn.WaitAsync(TimeSpan.FromSeconds(10));
        await app.PageSettledAsync();

        var first = Assert.Single(app.Network.Requests, sent => sent.IsPostTo(WaitsForTheUser(kind) ? StartPath(kind) : ExchangePath(kind)));
        Assert.Equal(One, first.Origin);
        Assert.Equal(!WaitsForTheUser(kind), first.Body.Contains("password@one", StringComparison.Ordinal));
        Assert.DoesNotContain(NewInvite, first.Body, StringComparison.Ordinal);
        Assert.Equal(new SessionState(Two), app.Store.Current);
        Assert.Equal(Two, app.SignIn.ServerUrl);
        Assert.Equal(link == InviteTwo, app.SignIn.IsInviteMode);
        app.Network.AssertNoSecretReachedAnotherServer();
    });

    [Theory]
    [InlineData(SignInKind.Social)]
    [InlineData(SignInKind.Sso)]
    public Task LinkOpenedBeforeTheBrowserStarts_DoesNotOpenTheBrowser(SignInKind kind) => SingleThreadSyncContext.RunAsync(async () =>
    {
        using var app = new TestApp();
        var launched = false;
        app.SignIn.SsoLaunchRequested += (_, _) => launched = true;
        app.SignIn.SocialLaunchRequested += (_, _) => launched = true;
        var starting = app.Network.Hold(HttpMethod.Post, StartPath(kind));
        var signIn = app.StartAsync(kind);
        await starting.ArrivedAsync();
        await app.OpenAsync(ConfigureTwo);
        starting.Release();
        await signIn.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(launched);
        Assert.Equal(DoorkingApiClient.ServerChangedMessage, app.Error);
    });

    [Fact]
    public Task RefusedInvite_ShowsTheNormalFormOfItsServer() => SingleThreadSyncContext.RunAsync(async () =>
    {
        using var app = new TestApp();
        app.Network.RefuseInvites = true;
        app.SignIn.PasswordAllowed = false;
        app.SignIn.ServerRequiresSetup = true;
        await app.OpenAsync(InviteTwo);
        await app.PageSettledAsync();
        await app.SignIn.LookupAuthAsync("alice");

        Assert.Equal(Two, app.Store.Current.ServerUrl);
        Assert.Equal(Two, app.SignIn.ServerUrl);
        Assert.False(app.SignIn.IsInviteMode);
        Assert.True(app.SignIn.PasswordAllowed);
        Assert.False(app.SignIn.ServerRequiresSetup);
        Assert.True(app.SignIn.EmailEnabled);
        Assert.Equal("This invite has expired.", app.Error);
        Assert.Equal(Two, Assert.Single(app.Network.Requests, sent => sent.IsPostTo("/api/auth/lookup")).Origin);
    });

    [Fact]
    public Task InviteLoadedLate_DoesNotReplaceANewerServer() => SingleThreadSyncContext.RunAsync(async () =>
    {
        using var app = new TestApp();
        var check = app.Network.Hold(HttpMethod.Post, "/api/invite/check");
        await app.OpenAsync(InviteTwo);
        await check.ArrivedAsync();
        await app.OpenAsync(ConfigureOne);
        await app.FinishAsync(SignInKind.Password);

        check.Release();
        await app.PageSettledAsync();

        Assert.True(app.Store.Current.IsSignIn(One, TokenOfOne));
        Assert.Equal(One, app.SignIn.ServerUrl);
        Assert.False(app.SignIn.IsInviteMode);
        app.Network.AssertNoSecretReachedAnotherServer();
    });

    [Fact]
    public Task Lookup_AsksTheServerShownInTheForm() => SingleThreadSyncContext.RunAsync(async () =>
    {
        using var app = new TestApp();
        app.SignIn.ServerUrl = Two;

        await app.SignIn.LookupAuthAsync("alice");

        Assert.Equal(Two, Assert.Single(app.Network.Requests).Origin);
    });

    [Fact]
    public Task LinkOpenedDuringTheFirstStart_IsNotReplacedByTheDefaultServer() => SingleThreadSyncContext.RunAsync(async () =>
    {
        using var app = new TestApp();
        await app.Store.SaveAsync(new SessionState());
        await app.Store.HoldWritesAsync();
        var opening = app.OpenAsync(InviteTwo);
        var startup = app.Shell.InitializeAsync();
        app.Store.ReleaseWrites();
        await opening.WaitAsync(TimeSpan.FromSeconds(10));
        await startup.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(Two, app.Store.Current.ServerUrl);
    });

    [Fact]
    public Task SignInFinishedDuringASignOut_EndsOnTheSignInPage() => SingleThreadSyncContext.RunAsync(async () =>
    {
        using var app = new TestApp();
        app.Network.SessionHasGate = false;
        var session = app.Network.Hold(HttpMethod.Get, "/api/session");
        var ending = app.Network.Hold(HttpMethod.Delete, "/api/session");
        var gates = app.Network.Hold(HttpMethod.Get, "/api/gates");
        var signIn = app.FinishAsync(SignInKind.Password);
        await session.ArrivedAsync();
        var signOut = app.Shell.SignOutAsync();
        await ending.ArrivedAsync();
        session.Release();
        await gates.ArrivedAsync();
        ending.Release();
        await signOut.WaitAsync(TimeSpan.FromSeconds(10));
        gates.Release();
        await signIn.WaitAsync(TimeSpan.FromSeconds(10));
        await app.PageSettledAsync();

        Assert.Null(app.Store.Current.Token);
        Assert.Null(app.Shell.Session);
        Assert.Equal(AppScreen.SignIn, app.Shell.CurrentScreen);
    });

    [Theory]
    [InlineData(One + "/", "token")]
    [InlineData("https://ONE.example.com", "token")]
    [InlineData("http://one.example.com", null)]
    [InlineData(OtherPort, null)]
    [InlineData(Two, null)]
    [InlineData("", null)]
    public void ChangingTheServer_KeepsTheTokenOnlyOnTheSameOne(string server, string? token)
    {
        var state = new SessionState(One, "token", LastGatePhone: "5550100", CachedUserName: "alice").WithServer(server);

        Assert.Equal(server, state.ServerUrl);
        Assert.Equal(token, state.Token);
        Assert.Equal(token is null ? null : "alice", state.CachedUserName);
    }

    [Fact]
    public Task TokenWithoutAServer_IsNeverSent() => SingleThreadSyncContext.RunAsync(async () =>
    {
        using var app = new TestApp();
        await app.Store.SaveAsync(new SessionState("", TokenOfOne));

        await app.Api.GetSessionAsync(Two, gateSlug: null);

        Assert.Null(Assert.Single(app.Network.Requests).Authorization);
    });

    [Fact]
    public void TokenFromAnUnknownServer_IsNotSaved() =>
        Assert.Null(new SessionState().WithSignIn("", "token").Token);

    [Fact]
    public Task UserChangedWhileConfirmingTheirIdentity_DoesNotSendTheEarlierUsersRequest() => SingleThreadSyncContext.RunAsync(async () =>
    {
        using var app = new TestApp();
        await app.Store.SaveAsync(new SessionState(One, TokenOfOne));
        app.Network.StepUpOnce = true;
        app.Auth.StepUpCoordinator = new StepUp(async (_, _) =>
        {
            await app.Store.UpdateAsync(current => current.WithSignIn(One, "next-user"), CancellationToken.None);
            return true;
        });

        await Assert.ThrowsAsync<DoorkingApiException>(() => app.Api.ChangePasswordAsync("old", "new"));

        Assert.Equal("Bearer " + TokenOfOne, Assert.Single(app.Network.Requests).Authorization);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ServerChangedWhileConfirmingIdentity_DoesNotSendThePasswordOrPasskey(bool passkey) => SingleThreadSyncContext.RunAsync(async () =>
    {
        using var app = new TestApp();
        await app.Store.SaveAsync(new SessionState(One, TokenOfOne));
        app.Network.StepUpOnce = true;
        app.Auth.StepUpCoordinator = new StepUp(async (challenge, _) =>
        {
            await app.Store.UpdateAsync(current => current.WithServer(Two), CancellationToken.None);
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                if (passkey)
                {
                    await app.Api.VerifyStepUpPasskeyAsync(challenge.ServerUrl, Passkey());
                }
                else
                {
                    await app.Api.ConfirmStepUpWithPasswordAsync(challenge.ServerUrl, "password@one");
                }
            });
            return false;
        });

        await Assert.ThrowsAsync<DoorkingApiException>(() => app.Api.ListGatesAsync());

        Assert.Equal("/api/gates", Assert.Single(app.Network.Requests).Path);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task SignInEndedWhileConfirmingIdentity_CancelsTheQuestion(bool anotherUser) => SingleThreadSyncContext.RunAsync(async () =>
    {
        using var app = new TestApp();
        await app.Store.SaveAsync(new SessionState(One, TokenOfOne));
        app.Network.StepUpOnce = true;
        app.Auth.StepUpCoordinator = new StepUp(async (_, ct) =>
        {
            await app.Store.UpdateAsync(
                current => anotherUser ? current.WithSignIn(One, "next-user") : current.WithoutAuth(), CancellationToken.None);
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return true;
        });

        var error = await Assert.ThrowsAsync<DoorkingApiException>(() => app.Api.ListGatesAsync().WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        Assert.Single(app.Network.Requests);
    });

    [Theory]
    [InlineData(ConfigureTwo)]
    [InlineData(InviteTwo)]
    public Task SessionEndedWhileAskingToSwitchServer_StillOpensTheLink(string link) => SingleThreadSyncContext.RunAsync(async () =>
    {
        using var app = new TestApp();
        await app.FinishAsync(SignInKind.Password);
        app.Shell.ConfirmServerSwitchAsync = async (_, _) =>
        {
            await app.Store.ClearAuthAsync();
            return false;
        };

        await app.OpenAsync(link);
        await app.PageSettledAsync();

        Assert.Equal(new SessionState(Two), app.Store.Current);
        Assert.Equal(Two, app.SignIn.ServerUrl);
        Assert.Equal(AppScreen.SignIn, app.Shell.CurrentScreen);
    });

    [Fact]
    public Task ServerChangedWhileAddingAPasskey_DoesNotSendIt() => SingleThreadSyncContext.RunAsync(async () =>
    {
        using var app = new TestApp();
        await app.Store.SaveAsync(new SessionState(One, TokenOfOne));
        var account = new AccountSettingsViewModel(app.Api, app.Store, app.Shell);

        var added = await account.RegisterPasskeyFlowAsync("PC", "password@one", approvalCode: null, async (_, _, ct) =>
        {
            await app.Store.UpdateAsync(current => current.WithServer(Two), ct);
            return Passkey();
        });

        Assert.False(added);
        Assert.Equal(DoorkingApiClient.ServerChangedMessage, account.ErrorMessage);
        Assert.DoesNotContain(app.Network.Requests, sent => sent.Path == "/api/me/passkeys");
        app.Network.AssertNoSecretReachedAnotherServer();
    });

    [Fact]
    public async Task Redirect_DoesNotCarryThePasswordToAnotherServer()
    {
        using var asked = Listen(out var askedUrl);
        using var other = Listen(out var otherUrl);
        await using var services = new ServiceCollection()
            .AddSingleton<ISessionStore>(new InMemorySessionStore(new SessionState(askedUrl)))
            .AddDoorkingCore()
            .BuildServiceProvider();
        var reachedOther = other.GetContextAsync();
        var signIn = services.GetRequiredService<DoorkingApiClient>().SignInAsync(askedUrl, "alice", "password");

        var request = await asked.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
        request.Response.StatusCode = (int)HttpStatusCode.TemporaryRedirect;
        request.Response.RedirectLocation = otherUrl + "/api/session";
        request.Response.Close();

        var error = await Assert.ThrowsAsync<DoorkingApiException>(() => signIn.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(HttpStatusCode.TemporaryRedirect, error.StatusCode);
        Assert.False(reachedOther.IsCompleted);
    }

    [Fact]
    public void SavedSignIn_SurvivesARestart()
    {
        var saved = new SessionState(One, "token", LastGatePhone: "5550100", WindowsHelloLockEnabled: true);

        var json = JsonSerializer.Serialize(saved, SavedStateContext.Default.SessionState);

        Assert.Equal(saved, JsonSerializer.Deserialize(json, SavedStateContext.Default.SessionState));
    }

    private static HttpListener Listen(out string url)
    {
        using var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        url = $"http://127.0.0.1:{((IPEndPoint)free.LocalEndpoint).Port}";
        free.Stop();
        var listener = new HttpListener();
        listener.Prefixes.Add(url + "/");
        listener.Start();
        return listener;
    }

    private static JsonElement Passkey()
    {
        using var passkey = JsonDocument.Parse("""{"id":"passkey@one"}""");
        return passkey.RootElement.Clone();
    }

    private static string StartPath(SignInKind kind) => kind switch
    {
        SignInKind.Social => "/api/social/start",
        SignInKind.Sso => "/api/sso/start",
        _ => "/api/passkey/options",
    };

    private static string ExchangePath(SignInKind kind) => kind switch
    {
        SignInKind.Social => "/api/social/native-exchange",
        SignInKind.Sso => "/api/sso/native-exchange",
        SignInKind.Passkey => "/api/passkey/session",
        SignInKind.Invite => "/api/invite",
        SignInKind.FirstSetup => "/api/setup",
        _ => "/api/session",
    };

    private sealed class StepUp(Func<StepUpChallenge, CancellationToken, Task<bool>> confirm) : IStepUpCoordinator
    {
        public Task<bool> RequestStepUpAsync(StepUpChallenge challenge, CancellationToken ct = default) => confirm(challenge, ct);
    }

    /// <summary>The shell and the sign-in form, which reacts to links like the sign-in page does.</summary>
    private sealed class TestApp : IDisposable
    {
        private readonly HttpClient _http;
        private readonly List<Task> _page = [];
        private string? _thrown;

        public TestApp()
        {
            Auth = new DoorkingAuthHandler(Store, Network);
            _http = new HttpClient(Auth);
            Api = new DoorkingApiClient(_http, Store);
            Shell = new AppShellViewModel(Api, Store, Auth)
            {
                CurrentScreen = AppScreen.SignIn,
                ConfirmServerSwitchAsync = (_, _) => Task.FromResult(true),
            };
            SignIn = new SignInViewModel(Api, Store, Shell);

            Shell.SsoCallbackReceived += (_, code) => _page.Add(SignIn.CompleteSsoCallbackAsync(code));
            SignIn.SignedIn += (_, session) => _page.Add(Shell.ApplySessionAsync(session));
            Shell.ServerConfigured += (_, server) =>
            {
                SignIn.ApplyConfiguredServer(server);
                _page.Add(SignIn.LoadServerInfoAsync());
            };
            Shell.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(Shell.PendingInviteToken)
                    && Shell is { PendingInviteServerUrl: { } server, PendingInviteToken: { } token })
                {
                    Shell.PendingInviteServerUrl = null;
                    Shell.PendingInviteToken = null;
                    _page.Add(SignIn.LoadInviteAsync(server, token));
                }
            };
        }

        public OneAtATimeStore Store { get; } = new();
        public RecordingNetwork Network { get; } = new();
        public DoorkingAuthHandler Auth { get; }
        public DoorkingApiClient Api { get; }
        public AppShellViewModel Shell { get; }
        public SignInViewModel SignIn { get; }
        public string? Error => _thrown ?? SignIn.ErrorMessage ?? Shell.ErrorMessage;

        public Task OpenAsync(string link) => Shell.HandleDeepLinkAsync(new Uri(link));

        /// <summary>Waits for everything the page started by itself.</summary>
        public async Task PageSettledAsync()
        {
            for (var i = 0; i < _page.Count; i++)
            {
                await _page[i].WaitAsync(TimeSpan.FromSeconds(10));
            }
        }

        /// <summary>The part before the user acts in the browser or confirms the passkey.</summary>
        public Task StartAsync(SignInKind kind) => kind switch
        {
            SignInKind.Social => SignIn.StartSocialSignInAsync("google"),
            SignInKind.Sso => SignIn.StartSsoAsync("entra"),
            SignInKind.Passkey => Shell.GetPasskeyLoginOptionsAsync(One),
            _ => Task.CompletedTask,
        };

        public async Task FinishAsync(SignInKind kind)
        {
            try
            {
                switch (kind)
                {
                    case SignInKind.Social:
                        await OpenAsync("doorking://social/callback?code=Code_for_one_123456");
                        break;
                    case SignInKind.Sso:
                        await OpenAsync("doorking://sso/callback?code=Code_for_one_123456");
                        await _page[^1];
                        break;
                    case SignInKind.Passkey:
                        await Shell.CompletePasskeySignInAsync(One, Passkey());
                        break;
                    case SignInKind.Password:
                        SignIn.Username = "alice";
                        SignIn.Password = "password@one";
                        await SignIn.SignInAsync();
                        break;
                    case SignInKind.Invite:
                        SignIn.InviteToken = "invite@one";
                        SignIn.Password = "password@one";
                        await SignIn.AcceptInviteAsync();
                        break;
                    default:
                        await Shell.CompleteFirstSetupAsync(One, new FirstSetupRequest("setup@one", "alice", "password@one"));
                        break;
                }
            }
            catch (InvalidOperationException ex)
            {
                _thrown = ex.Message;
            }
        }

        public void Dispose()
        {
            Shell.Dispose();
            _http.Dispose();
            Auth.Dispose();
            Store.Dispose();
        }
    }

    private sealed record SentRequest(string Method, string Origin, string Path, string? Authorization, string Body)
    {
        public bool IsPostTo(string path) => Method == "POST" && Path == path;
    }

    private sealed class HeldRequest
    {
        private readonly TaskCompletionSource _arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task ArrivedAsync() => _arrived.Task.WaitAsync(TimeSpan.FromSeconds(10));

        public void Release() => _release.SetResult();

        public Task WaitAsync(CancellationToken ct)
        {
            _arrived.SetResult();
            return _release.Task.WaitAsync(ct);
        }
    }

    /// <summary>Servers that sign everyone in. Each puts its own name into what it issues.</summary>
    private sealed class RecordingNetwork : HttpMessageHandler
    {
        private static readonly Dictionary<string, string> Names = new() { [One] = "one", [Two] = "two", [OtherPort] = "port" };

        private readonly ConcurrentQueue<SentRequest> _requests = new();
        private readonly ConcurrentDictionary<(HttpMethod Method, string Path), HeldRequest> _held = new();

        public IReadOnlyCollection<SentRequest> Requests => _requests;

        public bool StepUpOnce { get; set; }

        public bool RefuseInvites { get; set; }

        public bool SessionHasGate { get; set; } = true;

        /// <summary>Holds back the answer to the next such request.</summary>
        public HeldRequest Hold(HttpMethod method, string path) => _held[(method, path)] = new HeldRequest();

        public void AssertNoSecretReachedAnotherServer()
        {
            foreach (var request in _requests)
            {
                var sent = $"{request.Authorization} {request.Body}".Replace("Code_for_one", "code@one", StringComparison.Ordinal);
                foreach (var (origin, name) in Names)
                {
                    Assert.False(
                        origin != request.Origin && sent.Contains("@" + name, StringComparison.Ordinal),
                        $"{request.Origin}{request.Path} received {sent}");
                }
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var origin = request.RequestUri!.GetLeftPart(UriPartial.Authority);
            var path = request.RequestUri.AbsolutePath;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            var authorization = request.Headers.Authorization?.ToString();
            _requests.Enqueue(new SentRequest(request.Method.Method, origin, path, authorization, body));
            if (_held.TryRemove((request.Method, path), out var held))
            {
                await held.WaitAsync(cancellationToken);
            }

            if (StepUpOnce)
            {
                StepUpOnce = false;
                return Json("""{"error":"Confirm.","stepUp":true,"canUsePassword":true}""", HttpStatusCode.Forbidden);
            }

            if (RefuseInvites && path == "/api/invite/check")
            {
                return Json("""{"error":"This invite has expired."}""", HttpStatusCode.NotFound);
            }

            var name = Names[origin];
            return Json(path switch
            {
                "/api/session" when request.Method == HttpMethod.Get => authorization is null
                    ? """{"loggedIn":false,"emailEnabled":true}"""
                    : SessionHasGate
                        ? """{"loggedIn":true,"user":"alice","gate":{"phoneNumber":"5550100","role":"admin"}}"""
                        : """{"loggedIn":true,"user":"alice"}""",
                "/api/gates" => """{"gates":[]}""",
                "/api/auth/lookup" => "{}",
                "/api/sso/start" or "/api/social/start" =>
                    $$"""{"url":"https://login.example.com/","nativeVerifier":"verifier@{{name}}"}""",
                "/api/passkey/options" or "/api/me/passkeys/options" => "{}",
                "/api/invite/check" => """{"username":"alice","email":"alice@example.com","allowSocialLogin":true}""",
                _ => $$"""{"ok":true,"sessionToken":"token@{{name}}"}""",
            });
        }

        private static HttpResponseMessage Json(string json, HttpStatusCode code = HttpStatusCode.OK) =>
            new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    /// <summary>Writes one at a time and in order, like the session file in the app. A test can hold the writes back.</summary>
    private sealed class OneAtATimeStore : ISessionStore, IDisposable
    {
        private readonly InMemorySessionStore _inner = new(new SessionState(One));
        private readonly SemaphoreSlim _turn = new(1, 1);
        private readonly SemaphoreSlim _waiting = new(0);
        private bool _held;

        public SessionState Current => _inner.Current;

        public event EventHandler<SessionState>? StateChanged
        {
            add => _inner.StateChanged += value;
            remove => _inner.StateChanged -= value;
        }

        public async Task HoldWritesAsync()
        {
            await _turn.WaitAsync();
            _held = true;
        }

        public void ReleaseWrites()
        {
            _held = false;
            _turn.Release();
        }

        public async Task WriteWaitingAsync() =>
            Assert.True(await _waiting.WaitAsync(TimeSpan.FromSeconds(10)), "Nothing tried to save.");

        public Task<SessionState> LoadAsync(CancellationToken ct = default) => _inner.LoadAsync(ct);

        public Task SaveAsync(SessionState state, CancellationToken ct = default) => UpdateAsync(_ => state, ct);

        public Task ClearAuthAsync(CancellationToken ct = default) => UpdateAsync(static current => current.WithoutAuth(), ct);

        public async Task<SessionState> UpdateAsync(Func<SessionState, SessionState> updater, CancellationToken ct = default)
        {
            var turn = _turn.WaitAsync(ct);
            if (_held)
            {
                _waiting.Release();
            }

            await turn.ConfigureAwait(false);
            try
            {
                return await _inner.UpdateAsync(updater, ct).ConfigureAwait(false);
            }
            finally
            {
                _turn.Release();
            }
        }

        public void Dispose()
        {
            _turn.Dispose();
            _waiting.Dispose();
        }
    }
}

[JsonSerializable(typeof(SessionState))]
internal sealed partial class SavedStateContext : JsonSerializerContext;
