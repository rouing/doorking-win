using System.Net;
using System.Text;
using Doorking.Core.Auth;
using Doorking.Core.Bridge;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Xunit;

namespace Doorking.Core.Tests;

/// <summary>Changes that end after the user left their gate: who shows the error, and what they may still touch.</summary>
public sealed class GatePageSessionTests
{
    private const string PhoneA = "5550185";
    private const string PhoneB = "5550186";

    public static TheoryData<string> Saves =>
    [
        "board settings", "relay names", "preferences", "gate connection", "branding", "sign-in provider", "domain",
        "domain check", "cameras", "email", "bridge name", "bridge removal", "bridge update", "resident", "tracker",
        "conflict", "working copy reset", "schedule", "history",
    ];

    [Theory]
    [MemberData(nameof(Saves))]
    public async Task SaveFailingAfterGateIsClosed_IsShownByTheApp(string kind)
    {
        using var app = new TestApp();
        var save = app.StartSave(kind);

        await app.Shell.CloseGateAsync();
        app.Shell.ActiveGate = Gate(PhoneB);
        app.FailChange("Server said no.");
        await save;

        Assert.Equal(
            $"Your change to Main Gate ({GatePickerItem.FormatPhoneNumber(PhoneA)}) may not have been saved. Server said no.",
            app.Shell.FailedChangeNotice);
    }

    [Theory]
    [MemberData(nameof(Saves))]
    public async Task SaveFailingWhileGateIsOpen_IsShownByThePageOnly(string kind)
    {
        using var app = new TestApp();
        var save = app.StartSave(kind);

        app.FailChange("Server said no.");
        await save;

        Assert.Null(app.Shell.FailedChangeNotice);
        Assert.Contains("Server said no.", app.PageErrors());
    }

    [Fact]
    public async Task SaveFailingAfterSameGateIsReopened_IsShownByTheApp()
    {
        using var app = new TestApp();
        var save = app.StartSave("preferences");

        await app.Shell.CloseGateAsync();
        app.Shell.ActiveGate = Gate(PhoneA);
        app.FailChange("Server said no.");
        await save;

        Assert.NotNull(app.Shell.FailedChangeNotice);
    }

    [Fact]
    public async Task SaveFailingAfterSwitchToResidentPortal_IsShownByTheApp()
    {
        using var app = new TestApp();
        app.Shell.CurrentScreen = AppScreen.StaffConsole;
        var save = app.StartSave("preferences");

        app.Shell.CurrentScreen = AppScreen.ResidentPortal;
        app.FailChange("Server said no.");
        await save;

        Assert.NotNull(app.Shell.FailedChangeNotice);
    }

    [Theory]
    [MemberData(nameof(Saves))]
    public async Task SaveEndingAfterGateIsClosed_StopsThere(string kind)
    {
        using var app = new TestApp();
        var save = app.StartSave(kind);
        await app.Shell.CloseGateAsync();
        var requests = app.Requests.Count;

        app.CompleteChange("""{"ok":true,"revision":"x-2","id":"1","version":"2.0.0"}""");
        await save;

        // Board settings are kept per gate, not per page, and read themselves again after a save.
        Assert.Equal(
            kind == "board settings" ? [$"GET /api/gates/{PhoneA}/settings"] : [],
            app.Requests.Skip(requests));
        Assert.Empty(app.SystemStatuses());
        Assert.Empty(app.PageErrors());
        Assert.Null(app.Shell.FailedChangeNotice);
    }

    [Fact]
    public async Task FailurePostedBeforeSignOut_IsNotShownAfterIt()
    {
        var ui = new QueuedContext();
        using var app = ui.Run(() => new TestApp());
        var save = app.StartSave("preferences");
        await app.Shell.CloseGateAsync();
        app.FailChange("Server said no.");
        await save;

        ui.Run(() =>
        {
            app.Registry.Clear();
            return true;
        });
        ui.RunQueued();

        Assert.Null(app.Shell.FailedChangeNotice);
    }

    [Fact]
    public async Task RefusedDomainCheckAfterGateIsClosed_IsShownByTheApp()
    {
        using var app = new TestApp();
        var save = app.StartSave("domain check");
        await app.Shell.CloseGateAsync();

        app.CompleteChange("""{"ok":false,"error":"No DNS record found."}""");
        await save;

        Assert.Contains("No DNS record found.", app.Shell.FailedChangeNotice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefreshedGateInfo_DoesNotCountAsLeavingTheGate()
    {
        using var app = new TestApp();
        var save = app.StartSave("preferences");

        app.Shell.ActiveGate = Gate(PhoneA) with { SiteName = "Renamed" };
        app.FailChange("Server said no.");
        await save;

        Assert.Null(app.Shell.FailedChangeNotice);
    }

    [Theory]
    [MemberData(nameof(Saves))]
    public async Task SaveFailingAfterSignOut_SaysNothing(string kind)
    {
        using var app = new TestApp();
        var save = app.StartSave(kind);

        await app.Shell.CloseGateAsync();
        app.Registry.Clear();
        app.FailChange("Server said no.");
        await save;

        Assert.Null(app.Shell.FailedChangeNotice);
    }

    [Fact]
    public async Task SignOut_RemovesFailuresOfTheEarlierUser()
    {
        using var app = new TestApp();
        var save = app.StartSave("preferences");
        await app.Shell.CloseGateAsync();
        app.FailChange("Server said no.");
        await save;
        Assert.NotNull(app.Shell.FailedChangeNotice);

        app.Registry.Clear();

        Assert.Null(app.Shell.FailedChangeNotice);
    }

    [Fact]
    public async Task TwoFailedSaves_AreBothListed()
    {
        using var app = new TestApp();
        var resident = app.StartSave("resident");
        var schedule = app.StartSave("schedule");
        await app.Shell.CloseGateAsync();

        app.FailChange("First.");
        await Task.WhenAll(resident, schedule);

        Assert.Equal(2, app.Shell.FailedChangeNotice?.Split('\n').Length);
    }

    [Fact]
    public async Task SavedChangeWhoseReloadFailsAfterClosing_SaysNothing()
    {
        using var app = new TestApp();
        var save = app.StartSave("schedule");
        await app.Shell.CloseGateAsync();

        app.ReadsFail = true;
        app.CompleteChange("""{"id":"s1","days":[1],"time":"02:00","actions":["residents"],"enabled":true}""");
        await save;

        Assert.Null(app.Shell.FailedChangeNotice);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConnectionCheckFailingAfterGateIsClosed_IsShownByTheApp(bool closedBeforeCheckStarts)
    {
        using var app = new TestApp();
        var save = app.StartSave("gate connection");
        app.JobJson = """{"id":"job-1","state":"running"}""";
        if (closedBeforeCheckStarts)
        {
            await app.Shell.CloseGateAsync();
        }

        app.CompleteChange("""{"checking":true,"jobId":"job-1"}""", HttpStatusCode.Accepted);
        if (!closedBeforeCheckStarts)
        {
            await app.Shell.CloseGateAsync();
        }

        app.JobJson = """{"id":"job-1","state":"failed","error":"Wrong master code."}""";
        await save.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Contains("Not saved: Wrong master code.", app.Shell.FailedChangeNotice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConnectionCheckOutlastingTheWaitAfterGateIsClosed_IsShownByTheApp()
    {
        using var app = new TestApp();
        app.System.GateLoginCheckTimeout = TimeSpan.FromMilliseconds(50);
        var save = app.StartSave("gate connection");
        await app.Shell.CloseGateAsync();

        app.JobJson = """{"id":"job-1","state":"running"}""";
        app.CompleteChange("""{"checking":true,"jobId":"job-1"}""", HttpStatusCode.Accepted);
        await save.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Contains("The check is still running.", app.Shell.FailedChangeNotice, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("preferences", true)]
    [InlineData("preferences", false)]
    [InlineData("gate connection", true)]
    [InlineData("gate connection", false)]
    [InlineData("branding", true)]
    [InlineData("branding", false)]
    [InlineData("sign-in provider", true)]
    [InlineData("sign-in provider", false)]
    [InlineData("domain", true)]
    [InlineData("domain", false)]
    [InlineData("domain check", true)]
    [InlineData("domain check", false)]
    [InlineData("cameras", true)]
    [InlineData("cameras", false)]
    [InlineData("email", true)]
    [InlineData("email", false)]
    [InlineData("bridge name", true)]
    [InlineData("bridge name", false)]
    [InlineData("bridge removal", true)]
    [InlineData("bridge removal", false)]
    public async Task SystemSettingsSaveEndingAfterGateChange_LeavesTheNewGateAlone(string kind, bool succeeds)
    {
        using var app = new TestApp();
        var first = app.StartSave(kind);
        var firstChange = app.TakeChange();
        app.System.GatePhone = PhoneB;
        Assert.False(app.IsSystemBusy());
        var second = app.StartSave(kind, PhoneB);
        Assert.True(app.IsSystemBusy());
        var requests = app.Requests.Count;

        firstChange.SetResult(succeeds
            ? Json("""{"ok":true,"revision":"x-2","provider":{"id":"1","name":"Old"},"domain":{"domain":"old.example.com"}}""")
            : Error("Server said no."));
        await first;

        Assert.True(app.IsSystemBusy());
        Assert.Empty(app.PageErrors());
        Assert.Empty(app.SystemStatuses());
        Assert.Null(app.System.GateDomain);
        Assert.Equal(requests, app.Requests.Count);

        app.FailChange("Second failed.");
        await second;
        Assert.False(app.IsSystemBusy());
        Assert.Contains("Second failed.", app.PageErrors());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BrandingSaveAfterGateIsClosed_FinishesForItsOwnGate(bool succeeds)
    {
        using var app = new TestApp();
        app.System.LogoDarkUrl = "/logo-dark.png";
        app.System.SeparateIconDarkVariant = false;
        var save = app.StartSave("branding");

        await app.Shell.CloseGateAsync();
        app.Shell.ActiveGate = Gate(PhoneB);
        app.CompleteChange("""{"ok":true}""");
        Assert.StartsWith("DELETE", app.Requests[^1], StringComparison.Ordinal);
        Assert.Contains(PhoneA, app.Requests[^1], StringComparison.Ordinal);
        if (succeeds)
        {
            app.CompleteChange("""{"ok":true}""");
        }
        else
        {
            app.FailChange("Server said no.");
        }

        await save;

        Assert.Equal(succeeds, app.Shell.FailedChangeNotice is null);
        Assert.DoesNotContain(app.Requests, request => request.Contains(PhoneB, StringComparison.Ordinal));
    }

    [Fact]
    public async Task BrandingSaveAfterSignOut_SendsNothingMore()
    {
        using var app = new TestApp();
        app.System.LogoDarkUrl = "/logo-dark.png";
        app.System.SeparateIconDarkVariant = false;
        var save = app.StartSave("branding");

        await app.SignInAsAsync("other-token");
        var requests = app.Requests.Count;
        app.CompleteChange("""{"ok":true}""");
        await save;

        Assert.Equal(requests, app.Requests.Count);
        Assert.Null(app.Shell.FailedChangeNotice);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BridgeChangeWaitingForAnotherBridgeAction_IsNotSentAfterSignOut(bool isUpdate)
    {
        using var app = new TestApp();
        var bridge = new BridgeDeviceInfo { Id = "b1", BoardVariant = "p4-eth", Firmware = "1.0.0" };
        var running = app.BridgeLocks.SemaphoreFor(bridge.Id);
        await running.WaitAsync();
        Task change = isUpdate ? app.System.OneClickUpdateBridgeAsync(bridge) : app.System.RevokeBridgeAsync(bridge);

        await app.SignInAsAsync("other-token");
        var requests = app.Requests.Count;
        running.Release();
        await change.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(requests, app.Requests.Count);
        Assert.Null(app.Shell.FailedChangeNotice);
    }

    [Theory]
    [InlineData(PhoneA, true)]
    [InlineData(PhoneB, false)]
    public async Task DeletedGate_IsClosedOnlyWhileItIsOpen(string openGate, bool closes)
    {
        using var app = new TestApp();
        app.Shell.ActiveGate = Gate(openGate);

        await app.Shell.CloseDeletedGateAsync(PhoneA);

        Assert.Equal(closes, app.Shell.ActiveGate is null);
    }

    [Fact]
    public async Task GateDeletedDuringSignOut_LetsSignOutFinish()
    {
        using var app = new TestApp();
        app.Shell.CurrentScreen = AppScreen.StaffConsole;
        var signOutReply = app.HoldSignOut();
        var signOut = app.Shell.SignOutAsync();

        await app.Shell.CloseDeletedGateAsync(PhoneA);
        signOutReply.SetResult(Json("""{"ok":true}"""));
        await signOut;

        Assert.Null(app.Shell.ActiveGate);
        Assert.Equal(AppScreen.SignIn, app.Shell.CurrentScreen);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GateDelete_CountsOnlyForTheSignInThatStartedIt(bool signInChanges)
    {
        using var app = new TestApp();
        var delete = app.System.DeleteGateDataAsync();
        if (signInChanges)
        {
            await app.SignInAsAsync("other-token");
        }

        app.CompleteChange("""{"ok":true}""");

        Assert.Equal(!signInChanges, await delete);
    }

    public static TheoryData<string> BridgePanelChanges =>
    [
        "config", "bluetooth", "clock", "log level", "coredump", "restart", "radio", "radio settings", "radio command", "radio recovery",
        "firmware upload", "firmware start", "firmware abort", "revoke", "forget",
    ];

    [Theory]
    [MemberData(nameof(BridgePanelChanges))]
    public async Task BridgePanelChangeFailingAfterThePanelIsClosed_IsShownByTheApp(string kind)
    {
        using var app = new TestApp();
        var change = app.StartBridgePanelChange(kind);

        app.BridgePanel.Dispose();
        app.FailChange("Bridge said no.");
        await change;

        Assert.StartsWith(
            $"Your change to Main Gate ({GatePickerItem.FormatPhoneNumber(PhoneA)}) may not have been saved.",
            app.Shell.FailedChangeNotice,
            StringComparison.Ordinal);
        Assert.Single(app.Shell.FailedChangeNotice?.Split('\n') ?? []);
        Assert.Contains("Bridge said no.", app.Shell.FailedChangeNotice, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(BridgePanelChanges))]
    public async Task BridgePanelChangeFailingAfterGateIsClosed_IsShownOnce(string kind)
    {
        using var app = new TestApp();
        var change = app.StartBridgePanelChange(kind);

        app.BridgePanel.Dispose();
        await app.Shell.CloseGateAsync();
        app.FailChange("Bridge said no.");
        await change;

        Assert.Single(app.Shell.FailedChangeNotice?.Split('\n') ?? []);
    }

    [Theory]
    [MemberData(nameof(BridgePanelChanges))]
    public async Task BridgePanelChangeFailingWhileThePanelIsOpen_IsShownByThePanelOnly(string kind)
    {
        using var app = new TestApp();
        var change = app.StartBridgePanelChange(kind);

        app.FailChange("Bridge said no.");
        await change;

        Assert.Null(app.Shell.FailedChangeNotice);
        Assert.Equal(BridgeFeedbackSeverity.Error, app.BridgePanel.FeedbackSeverity);
        Assert.Contains("Bridge said no.", app.BridgePanel.FeedbackMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("restart", """{"restarting":false}""")]
    [InlineData("radio command", """{"ok":true,"results":[{"command":"AT+SF=7","reply":"ERROR","ok":false}]}""")]
    [InlineData("radio settings", """{"ok":true,"results":[{"command":"AT+SF=7","reply":"ERROR","ok":false}]}""")]
    [InlineData("radio recovery", """{"ok":false,"results":[]}""")]
    public async Task BridgeRefusingAChangeAfterThePanelIsClosed_IsShownByTheApp(string kind, string reply)
    {
        using var app = new TestApp();
        var change = app.StartBridgePanelChange(kind);

        app.BridgePanel.Dispose();
        app.CompleteChange(reply);
        await change;

        Assert.NotNull(app.Shell.FailedChangeNotice);
    }

    [Theory]
    [InlineData("reverted", true, "The bridge reverted to its previous settings.")]
    [InlineData("reverted", false, "The bridge reverted to its previous settings.")]
    [InlineData("timed_out", false, "The bridge settings trial timed out.")]
    [InlineData("none", false, "No confirmed settings trial was found.")]
    [InlineData("pending", false, "Timed out waiting for bridge trial confirmation.")]
    [InlineData("committed", true, null)]
    [InlineData("committed", false, null)]
    public async Task BridgeSettingsTrial_IsFollowedAfterThePanelIsClosed(string result, bool closedBeforeReply, string? notice)
    {
        using var app = new TestApp();
        var nextPoll = new TaskCompletionSource();
        app.BridgePanel.PollDelayAsync = (_, _) => nextPoll.Task;
        app.BridgePanel.MaxTrialPolls = 2;
        app.TrialJson = """{"status":"pending"}""";
        var change = app.StartBridgePanelChange("config");
        if (closedBeforeReply)
        {
            app.BridgePanel.Dispose();
        }

        app.CompleteChange("""{"trialId":"t1","trialSeconds":300,"restarting":true}""");
        await change;
        app.BridgePanel.Dispose();
        app.TrialJson = $$"""{"status":"{{result}}","trialId":{{(result == "none" ? "null" : "\"t1\"")}}}""";
        nextPoll.SetResult();
        await app.BridgePanel.TrialPollingTask.WaitAsync(TimeSpan.FromSeconds(10));

        if (notice is null)
        {
            Assert.Null(app.Shell.FailedChangeNotice);
        }
        else
        {
            Assert.Contains(notice, app.Shell.FailedChangeNotice, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("""{"status":"reverted","trialId":"t2"}""", HttpStatusCode.OK)]
    [InlineData("""{"error":"Not found."}""", HttpStatusCode.NotFound)]
    [InlineData("""{"error":"This bridge was revoked.","code":"BRIDGE_REVOKED"}""", HttpStatusCode.Conflict)]
    public async Task BridgeSettingsTrial_EndsQuietlyWhenItNoLongerMatters(string reply, HttpStatusCode code)
    {
        using var app = new TestApp();
        var nextPoll = new TaskCompletionSource();
        app.BridgePanel.PollDelayAsync = (_, _) => nextPoll.Task;
        app.TrialJson = """{"status":"pending","trialId":"t1"}""";
        var change = app.StartBridgePanelChange("config");
        app.CompleteChange("""{"trialId":"t1","trialSeconds":300,"restarting":true}""");
        await change;
        app.BridgePanel.Dispose();

        app.ReplyToAll = () => Json(reply, code);
        var requests = app.Requests.Count;
        nextPoll.SetResult();
        await app.BridgePanel.TrialPollingTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(requests + 1, app.Requests.Count);
        Assert.Null(app.BridgePanel.Trial);
        Assert.Null(app.Shell.FailedChangeNotice);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, """{"error":"Sign in."}""")]
    [InlineData(HttpStatusCode.Forbidden, """{"error":"Change it.","mustChangePassword":true}""")]
    public async Task LateReplyToAnEarlierSignIn_LeavesTheCurrentOneAlone(HttpStatusCode code, string reply)
    {
        using var app = new TestApp();
        app.Shell.CurrentScreen = AppScreen.StaffConsole;
        var save = app.StartSave("preferences");
        await app.SignInAsAsync("other-token");

        app.CompleteChange(reply, code);
        await save;

        Assert.Equal("other-token", app.Token);
        Assert.Equal(AppScreen.StaffConsole, app.Shell.CurrentScreen);
    }

    [Theory]
    [InlineData(BridgeAdminTab.Status)]
    [InlineData(BridgeAdminTab.Logs)]
    [InlineData(BridgeAdminTab.Network)]
    [InlineData(BridgeAdminTab.Device)]
    public async Task BridgePanelReadWaitingForTheLock_IsNotSentAfterSignOut(BridgeAdminTab tab)
    {
        using var app = new TestApp();
        var running = app.BridgeLocks.SemaphoreFor("b1");
        await running.WaitAsync();
        var load = app.BridgePanel.SelectTabAsync(tab);

        await app.SignInAsAsync("other-token");
        var requests = app.Requests.Count;
        running.Release();
        await load.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(requests, app.Requests.Count);
    }

    [Fact]
    public async Task BridgeSettingsTrial_StopsAtSignOut()
    {
        using var app = new TestApp();
        var nextPoll = new TaskCompletionSource();
        app.BridgePanel.PollDelayAsync = (_, _) => nextPoll.Task;
        app.TrialJson = """{"status":"pending"}""";
        var change = app.StartBridgePanelChange("config");
        app.CompleteChange("""{"trialId":"t1","trialSeconds":300,"restarting":true}""");
        await change;
        app.BridgePanel.Dispose();

        await app.SignInAsAsync("other-token");
        app.TrialJson = """{"status":"reverted"}""";
        var requests = app.Requests.Count;
        nextPoll.SetResult();
        await app.BridgePanel.TrialPollingTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(requests, app.Requests.Count);
        Assert.Null(app.Shell.FailedChangeNotice);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, """{"error":"Sign in."}""", AppScreen.SignIn)]
    [InlineData(HttpStatusCode.Forbidden, """{"error":"Change it.","mustChangePassword":true}""", AppScreen.ForcedPasswordChange)]
    public async Task SessionEndingWhileAGateOpens_LeavesTheAppReady(HttpStatusCode code, string reply, AppScreen screen)
    {
        using var app = new TestApp();
        app.ReplyToAll = () => Json(reply, code);

        await app.Shell.OpenGateAsync(Gate(PhoneB));

        Assert.Equal(screen, app.Shell.CurrentScreen);
        Assert.False(app.Shell.IsBusy);
    }

    private static GateInfoDto Gate(string phone) => new() { PhoneNumber = phone, SiteName = "Main Gate", Role = "admin" };

    private static HttpResponseMessage Json(string json, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Error(string message) =>
        Json($$"""{"error":"{{message}}"}""", HttpStatusCode.InternalServerError);

    /// <summary>The app with gate A open. Every change to a gate waits until the test ends it. The rest answers at once.</summary>
    private sealed class TestApp : IDisposable
    {
        private readonly HttpClient _http;
        private readonly HttpClient _sseHttp = new();
        private readonly DoorkingAuthHandler _auth;
        private readonly InMemorySessionStore _store = new(new SessionState("https://gate.example.com", "test-token"));
        private List<TaskCompletionSource<HttpResponseMessage>> _changes = [];
        private TaskCompletionSource<HttpResponseMessage>? _signOut;

        public TestApp()
        {
            // Without a context, posted work runs at once instead of some time after the save ends.
            if (SynchronizationContext.Current is not QueuedContext)
            {
                SynchronizationContext.SetSynchronizationContext(null);
            }
            _auth = new DoorkingAuthHandler(_store, new Handler(RespondAsync));
            _http = new HttpClient(_auth) { BaseAddress = new Uri("https://gate.example.com/") };
            var api = new DoorkingApiClient(_http, _store);
            Registry = new GateResourceRegistry(api);
            Shell = new AppShellViewModel(api, _store, _auth, Registry) { ActiveGate = Gate(PhoneA) };
            foreach (var phone in new[] { PhoneA, PhoneB })
            {
                var gate = Registry.ForGate(phone);
                gate.Prefs.AdoptRead(new GatePrefsDto { Revision = "p-1", GateConfig = new GateConfigDto { SiteName = "Main Gate" } });
                gate.Login.AdoptRead(new GateLoginDto { Revision = "l-1", ConnType = ConnTypes.DksCellular });
                gate.Cameras.AdoptRead(new CameraResourceData(null));
                gate.GateEmail.AdoptRead(new GateEmailSettingsReply());
                gate.Settings.AdoptRead(new SettingsReply
                {
                    Revision = "s-1",
                    SystemFamily = SystemFamilies.Series30,
                    OpenableRelays = [0, 1, 2],
                    Fields = [new GateSettingRowDto { Key = "holdOpenRelay0", Group = "Hold Open", Name = "Hold", Value = "00000000", Editable = true }],
                });
            }

            System = new SystemSettingsViewModel(api, BridgeLocks, resources: Registry)
            {
                GatePhone = PhoneA,
                GateLoginCheckPollInterval = TimeSpan.FromMilliseconds(5),
                GithubLatest = new GithubBridgeOtaLatest
                {
                    Variants = [new GithubBridgeOtaVariant { BoardVariant = "p4-eth", Version = "2.0.0", AlreadyImported = true, ReleaseId = "r1" }],
                },
            };
            BridgePanel = new BridgeAdminViewModel(api, BridgeLocks, Registry);
            BridgePanel.Initialize(PhoneA, new BridgeDeviceInfo { Id = "b1", BoardVariant = "p4-eth", Firmware = "1.0.0" });
            BridgePanel.Config = new BridgeAdminConfig { Hostname = "bridge-old", ServerHost = "gate.example.com", Timezone = "UTC0" };
            Board = new BoardSettingsViewModel(api, Registry) { GatePhone = PhoneA };
            Staff = new StaffGateViewModel(api, new GateSseClient(_sseHttp, _store), Registry) { GatePhone = PhoneA };
            Schedules = new SchedulesViewModel(api, Registry) { GatePhone = PhoneA };
            History = new HistoryViewModel(api, Registry) { GatePhone = PhoneA };
            Staff.ApplyGateConnection(Gate(PhoneA) with
            {
                Capabilities = new GateCapabilities { SystemFamily = SystemFamilies.Series30, SupportsTracker = true, MaxRelays = 19 },
            });
        }

        public BridgeAdminLockRegistry BridgeLocks { get; } = new();
        public GateResourceRegistry Registry { get; }
        public AppShellViewModel Shell { get; }
        public SystemSettingsViewModel System { get; }
        public BoardSettingsViewModel Board { get; }
        public BridgeAdminViewModel BridgePanel { get; }
        public StaffGateViewModel Staff { get; }
        public SchedulesViewModel Schedules { get; }
        public HistoryViewModel History { get; }
        public List<string> Requests { get; } = [];
        public bool ReadsFail { get; set; }
        public string JobJson { get; set; } = "{}";
        public string TrialJson { get; set; } = "{}";
        public Func<HttpResponseMessage>? ReplyToAll { get; set; }
        public string? Token => _store.Current.Token;

        public Task StartSave(string kind, string phone = PhoneA)
        {
            var before = _changes.Count;
            var save = kind switch
            {
                "board settings" => SaveBoardSettings(),
                "relay names" => Board.SaveRelayLabelsAsync(new Dictionary<string, string> { ["1"] = "Main" }),
                "preferences" => System.SaveRequireStrongAdminAsync(true),
                "gate connection" => System.SaveGateLoginAsync(new GateLoginUpdateRequest(dksUser: "user", dksPassword: "synthetic")),
                "branding" => System.SaveLogoSettingsAsync(),
                "sign-in provider" => System.DeleteGateSsoProviderAsync("1"),
                "domain" => System.SaveGateDomainAsync("new.example.com"),
                "domain check" => System.VerifyGateDomainAsync(),
                "cameras" => System.SaveCamerasAsync(new SaveCameraSettingsRequest()),
                "email" => System.SaveGateEmailAsync(),
                "bridge name" => System.RenameBridgeAsync(new BridgeDeviceInfo { Id = "b1" }, "North"),
                "bridge removal" => System.RevokeBridgeAsync(new BridgeDeviceInfo { Id = $"b-{phone}" }),
                "bridge update" => System.OneClickUpdateBridgeAsync(
                    new BridgeDeviceInfo { Id = "b1", BoardVariant = "p4-eth", Firmware = "1.0.0" }),
                "resident" => Staff.DeleteResidentAsync("001"),
                "tracker" => Staff.ToggleTrackerExpansionAsync(1, enabled: true),
                "conflict" => Staff.DecideConflictAsync(new ConflictViewDto { Kind = "resident", Key = "001", Label = "001" }, "mine"),
                "working copy reset" => Staff.ResetWorkingCopyAsync(),
                "schedule" => Schedules.CreateScheduleAsync(new ScheduleInputDto([1], "02:00", ["snapshots"], true)),
                "history" => History.RevertEventAsync("e1"),
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
            };
            Assert.Equal(before + 1, _changes.Count);
            Assert.Contains(phone, Requests[^1], StringComparison.Ordinal);
            return save;
        }

        public Task StartBridgePanelChange(string kind)
        {
            var bridge = new BridgeDeviceInfo { Id = "b1" };
            Task change = kind switch
            {
                "config" => BridgePanel.SaveConfigAsync(BridgePanel.Config! with { Hostname = "bridge-new" }),
                "bluetooth" => BridgePanel.SetBleEnabledAsync(true),
                "clock" => BridgePanel.SyncRtcFromDeviceClockAsync(),
                "log level" => BridgePanel.SetLogLevelAsync("*", "info"),
                "coredump" => BridgePanel.EraseCoredumpAsync(),
                "restart" => BridgePanel.RestartBridgeAsync(),
                "radio" => BridgePanel.SaveE220Async(new BridgeE220WriteRequest(), null),
                "radio command" => BridgePanel.RunRadioAtAsync(["AT+SF=7"], farUnitAcknowledged: true),
                "radio settings" => BridgePanel.UpdateWaveshareRadioAsync(new BridgeRadioSettings { Sf = 7 }, farUnitAcknowledged: true),
                "radio recovery" => BridgePanel.RecoverRadioAsync(),
                "firmware upload" => BridgePanel.UploadCustomOtaReleaseAsync("2.0.0", "p4-eth", new byte[512 * 1024]),
                "firmware start" => BridgePanel.StartOtaAsync("r1"),
                "firmware abort" => BridgePanel.AbortOtaAsync(),
                "revoke" => BridgePanel.RunRegistrationAsync(() => System.RevokeBridgeAsync(bridge, showInList: false), isChange: true),
                "forget" => BridgePanel.RunRegistrationAsync(() => System.ForgetBridgeAsync(bridge, showInList: false), isChange: true),
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
            };
            Assert.True(_changes.Count == 1, BridgePanel.FeedbackMessage);
            return change;
        }

        public Task SignInAsAsync(string token) => _store.SaveAsync(_store.Current.WithSignIn(_store.Current.ServerUrl, token));

        public TaskCompletionSource<HttpResponseMessage> TakeChange()
        {
            var change = Assert.Single(_changes);
            _changes = [];
            return change;
        }

        public TaskCompletionSource<HttpResponseMessage> HoldSignOut() => _signOut = new();

        public void FailChange(string message) => EndChanges(() => Error(message));

        public void CompleteChange(string json, HttpStatusCode code = HttpStatusCode.OK) => EndChanges(() => Json(json, code));

        public bool IsSystemBusy() =>
            System.IsBusy || System.LogoBusy || System.SsoBusy || System.DomainBusy || System.EmailBusy || System.BridgeBusy;

        public IReadOnlyList<string> PageErrors() => NotBlank(
            System.ErrorMessage,
            System.LogoErrorMessage,
            System.SsoErrorMessage,
            System.DomainError,
            System.BridgeErrorMessage,
            System.EmailStatusIsError ? System.EmailStatusMessage : null,
            Board.ErrorMessage,
            Staff.ErrorMessage,
            Schedules.ErrorMessage,
            History.ErrorMessage);

        public IReadOnlyList<string> SystemStatuses() => NotBlank(
            System.BannerMessage,
            System.WarningMessage,
            System.LogoStatusMessage,
            System.SsoStatusMessage,
            System.DomainStatusMessage,
            System.BridgeStatusMessage,
            System.EmailStatusMessage);

        public void Dispose()
        {
            BridgePanel.Dispose();
            Staff.Dispose();
            Shell.Dispose();
            BridgeLocks.Dispose();
            _sseHttp.Dispose();
            _http.Dispose();
            _auth.Dispose();
        }

        private static IReadOnlyList<string> NotBlank(params string?[] messages) =>
            [.. messages.OfType<string>().Where(message => message.Length > 0)];

        private Task<SettingsSaveReply?> SaveBoardSettings()
        {
            Board.SetDraftValue("holdOpenRelay0", "01000000");
            return Board.SaveDraftsAsync();
        }

        private void EndChanges(Func<HttpResponseMessage> reply)
        {
            var changes = _changes;
            _changes = [];
            Assert.NotEmpty(changes);
            foreach (var change in changes)
            {
                change.SetResult(reply());
            }
        }

        private Task<HttpResponseMessage> RespondAsync(HttpRequestMessage request)
        {
            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            Requests.Add($"{request.Method} {path}");
            if (ReplyToAll is { } replyToAll)
            {
                return Task.FromResult(replyToAll());
            }

            if (request.Method != HttpMethod.Get && path.Contains("/555", StringComparison.Ordinal))
            {
                var change = new TaskCompletionSource<HttpResponseMessage>();
                _changes.Add(change);
                return change.Task;
            }

            if (_signOut is { } signOut && path == "/api/session")
            {
                return signOut.Task;
            }

            return Task.FromResult(ReadsFail
                ? Error("Read failed.")
                : Json(path.EndsWith("/job", StringComparison.Ordinal) ? JobJson
                    : path.EndsWith("/config/trial", StringComparison.Ordinal) ? TrialJson : "{}"));
        }
    }

    /// <summary>A UI thread whose posted work waits until the test runs it.</summary>
    private sealed class QueuedContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _queue = new();

        public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue((d, state));

        public T Run<T>(Func<T> action)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                return action();
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }

        public void RunQueued()
        {
            while (_queue.TryDequeue(out var work))
            {
                work.Callback(work.State);
            }
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request);
    }
}
