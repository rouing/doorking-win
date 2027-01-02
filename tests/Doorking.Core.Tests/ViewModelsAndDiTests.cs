using System.Net;
using System.Text.Json;
using Doorking.Core;
using Doorking.Core.Auth;
using Doorking.Core.Bridge;
using Doorking.Core.Domain;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class ViewModelsAndDiTests
{
    [Fact]
    public void AddDoorkingCore_RegistersAllServicesAndViewModels()
    {
        var services = new ServiceCollection();
        services.AddDoorkingCore();

        using var provider = services.BuildServiceProvider();
        Assert.NotNull(provider.GetRequiredService<ISessionStore>());
        Assert.NotNull(provider.GetRequiredService<DoorkingAuthHandler>());
        Assert.NotNull(provider.GetRequiredService<DoorkingApiClient>());
        Assert.NotNull(provider.GetRequiredService<GateSseClient>());
        Assert.NotNull(provider.GetRequiredService<AppShellViewModel>());
        Assert.NotNull(provider.GetRequiredService<SignInViewModel>());
        Assert.NotNull(provider.GetRequiredService<GatePickerViewModel>());
        Assert.NotNull(provider.GetRequiredService<ResidentPortalViewModel>());
        Assert.NotNull(provider.GetRequiredService<StaffGateViewModel>());
        Assert.NotNull(provider.GetRequiredService<AccountSettingsViewModel>());
        Assert.NotNull(provider.GetRequiredService<InsightsViewModel>());
        Assert.NotNull(provider.GetRequiredService<HistoryViewModel>());
        Assert.NotNull(provider.GetRequiredService<SchedulesViewModel>());
        Assert.NotNull(provider.GetRequiredService<BoardSettingsViewModel>());
        Assert.NotNull(provider.GetRequiredService<SystemSettingsViewModel>());
    }

    [Fact]
    public async Task AppShellViewModel_RoutesBySessionAndHandlesAuthEvents()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_valid_token"));

        var stub = new StubHttpMessageHandler(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/session" when req.Method == HttpMethod.Get => StubHttpMessageHandler.JsonResponse(
                """{"loggedIn":true,"user":"resident","isResidentOnly":true,"gate":{"phoneNumber":"5550100","siteName":"Main","role":"resident"}}"""),
            "/api/gates" => StubHttpMessageHandler.JsonResponse(
                """{"error":"Expired"}""", HttpStatusCode.Unauthorized),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        using var shell = new AppShellViewModel(api, store, authHandler);

        await shell.InitializeAsync();
        Assert.Equal(AppScreen.ResidentPortal, shell.CurrentScreen);
        Assert.Equal("5550100", shell.ActiveGate?.PhoneNumber);

        // Trigger 401 -> SessionExpired -> routes back to SignIn
        await Assert.ThrowsAsync<DoorkingApiException>(() => api.ListGatesAsync());
        Assert.Equal(AppScreen.SignIn, shell.CurrentScreen);
        Assert.Null(shell.ActiveGate);

        // Deep link invite populates pending invite state
        await shell.HandleDeepLinkAsync(new Uri(
            "doorking://invite?server=https%3A%2F%2Fgate.example.com&token=InviteToken_0123456789"));
        Assert.Equal("https://gate.example.com", shell.PendingInviteServerUrl);
        Assert.Equal("InviteToken_0123456789", shell.PendingInviteToken);
    }

    [Fact]
    public async Task StaffGateViewModel_PreservesObservableCollectionInstancesAndFiltersResidents()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_valid_token"));

        const long baseTs = 1_700_000_000_000L;
        var stub = new StubHttpMessageHandler(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/gates/5550100/residents" => StubHttpMessageHandler.JsonResponse("""
                {
                  "rows": [
                    { "directoryCode": "101", "name": "Alice", "entryCode": "4829", "securityLevel": 5 },
                    { "directoryCode": "102", "name": "Bob", "entryCode": "7391", "securityLevel": "3" }
                  ],
                  "dirDigits": 3,
                  "cache": { "exists": true, "edited": true }
                }
                """),
            "/api/gates/5550100/data" => StubHttpMessageHandler.JsonResponse($$"""
                {
                  "transactions": {
                    "rows": [
                      { "ts": {{baseTs + 5000}}, "eventType": "Hold End", "relay": "0" },
                      { "ts": {{baseTs + 1000}}, "eventType": "Hold Begin", "relay": "0" },
                      { "ts": {{baseTs}}, "eventType": "Portal Open", "source": "portal", "name": "Alice", "relay": "0" }
                    ]
                  }
                }
                """),
            "/api/gates/5550100/residents/suggest-code" => StubHttpMessageHandler.JsonResponse("""{"code":"5831","codes":["5831"],"digits":4}"""),
            "/api/gates/5550100/job" => StubHttpMessageHandler.JsonResponse("""{"state":"idle"}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var sse = new GateSseClient(httpClient, store);
        using var vm = new StaffGateViewModel(api, sse);

        var residentsRef = vm.Residents;
        var filteredRef = vm.FilteredResidents;
        var visibleTxRef = vm.VisibleTransactions;

        await vm.LoadAsync("5550100");

        Assert.Same(residentsRef, vm.Residents);
        Assert.Same(filteredRef, vm.FilteredResidents);
        Assert.Same(visibleTxRef, vm.VisibleTransactions);
        Assert.Equal(2, vm.Residents.Count);
        Assert.Single(vm.VisibleTransactions);
        Assert.True(vm.HasWorkingCopyEdits);

        vm.SearchQuery = "bob";
        Assert.Single(vm.FilteredResidents);
        Assert.Equal("102", vm.FilteredResidents[0].DirectoryCode);

        var safeCode = await vm.SuggestEntryCodeAsync();
        Assert.Equal("5831", safeCode);

        var csv = vm.ExportResidentsCsv();
        Assert.Contains("Alice", csv);
        Assert.Contains("Bob", csv);
    }

    [Fact]
    public async Task ResidentPortalViewModel_LoadsAndBuzzesGate()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_valid_token"));

        var stub = new StubHttpMessageHandler(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/portal/gates/5550100/me" => StubHttpMessageHandler.JsonResponse("""
                {
                  "gate": {
                    "phoneNumber": "5550100", "siteName": "North Gate", "systemFamily": "series30",
                    "capabilities": { "liveRelays": true, "maxRelays": 19 }
                  },
                  "units": [{ "directoryCode": "101", "name": "Unit 101" }],
                  "unit": { "directoryCode": "101", "name": "Unit 101", "entryCode": "4829" },
                  "portal": { "enabled": true, "buzzEnabled": true, "buzzRelayLabels": [{ "relay": 0, "name": "Main Gate" }] },
                  "reroll": { "usedToday": 0, "maxPerDay": 2, "remainingToday": 2 }
                }
                """),
            "/api/portal/gates/5550100/status" => StubHttpMessageHandler.JsonResponse("""{"available":true,"cooldownSeconds":0,"liveRelaysSupported":true}"""),
            "/api/portal/gates/5550100/activity" => StubHttpMessageHandler.JsonResponse("""{"rows":[],"showSnapshots":false}"""),
            "/api/portal/gates/5550100/requests" => StubHttpMessageHandler.JsonResponse("""{"requests":[]}"""),
            "/api/portal/gates/5550100/buzz" => StubHttpMessageHandler.JsonResponse("""{"ok":true,"alreadyOpen":false,"cooldownSeconds":12}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var sse = new GateSseClient(httpClient, store);
        using var vm = new ResidentPortalViewModel(api, sse);

        var relaysRef = vm.Relays;
        await vm.LoadAsync("5550100");

        Assert.Same(relaysRef, vm.Relays);
        Assert.Single(vm.Relays);
        Assert.Equal("101", vm.SelectedUnitCode);

        await vm.BuzzAsync(vm.Relays[0]);
        Assert.Equal("Main Gate opened.", vm.BannerMessage);
        Assert.Equal(12, vm.Status.CooldownSeconds);
    }

    [Fact]
    public async Task AccountSettingsViewModel_ValidatesPasswordAndSavesPreferences()
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: "dks_tok"));
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""));
        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var vm = new AccountSettingsViewModel(api, store)
        {
            NewPassword = "short",
            ConfirmNewPassword = "short",
        };

        await vm.ChangePasswordAsync();
        Assert.Contains("at least 12 characters", vm.ErrorMessage);
        Assert.Empty(stub.Requests);

        vm.CurrentPassword = "old-password-1234";
        vm.NewPassword = "new-strong-password-1234";
        vm.ConfirmNewPassword = "new-strong-password-1234";
        await vm.ChangePasswordAsync();

        Assert.Null(vm.ErrorMessage);
        Assert.Equal("Password updated.", vm.BannerMessage);
        Assert.Single(stub.Requests);

        vm.SelectedTheme = AppThemePreference.Dark;
        vm.WindowsHelloLockEnabled = true;
        await vm.SavePreferencesAsync();
        Assert.Equal(AppThemePreference.Dark, store.Current.Theme);
        Assert.True(store.Current.WindowsHelloLockEnabled);
    }

    [Fact]
    public async Task AppShellViewModel_SwitchesStaffAndPortalModesAndSurfacesDeepLinkErrors()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "[redacted]]"));

        var stub = new StubHttpMessageHandler(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/session" => StubHttpMessageHandler.JsonResponse("""
                {
                  "loggedIn": true,
                  "user": "staff_resident",
                  "isResidentOnly": false,
                  "hasPortalUnit": true,
                  "gate": { "phoneNumber": "5550100", "siteName": "North Gate", "role": "admin" }
                }
                """),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        using var shell = new AppShellViewModel(api, store, authHandler);

        await shell.InitializeAsync();
        Assert.Equal(AppScreen.StaffConsole, shell.CurrentScreen);
        Assert.True(shell.CanSwitchPortalMode);

        shell.SwitchToPortalMode();
        Assert.Equal(AppScreen.ResidentPortal, shell.CurrentScreen);

        shell.SwitchToStaffMode();
        Assert.Equal(AppScreen.StaffConsole, shell.CurrentScreen);

        // Resident-only user cannot switch to StaffConsole
        await shell.ApplySessionAsync(new SessionResponse
        {
            LoggedIn = true,
            User = "res_only",
            IsResidentOnly = true,
            HasPortalUnit = true,
            Gate = new GateInfoDto("5550100", "North Gate", "", "resident"),
        });
        Assert.Equal(AppScreen.ResidentPortal, shell.CurrentScreen);
        Assert.False(shell.CanSwitchPortalMode);
        shell.SwitchToStaffMode();
        Assert.Equal(AppScreen.ResidentPortal, shell.CurrentScreen);

        // SSO error deep link surfaces via ErrorMessage and DeepLinkFailed event
        string? capturedError = null;
        shell.DeepLinkFailed += (_, reason) => capturedError = reason;
        await shell.HandleDeepLinkAsync(new Uri("doorking://sso/callback?error=Provider+rejected+login"));
        Assert.Equal("Provider rejected login", shell.ErrorMessage);
        Assert.Equal("Provider rejected login", capturedError);
    }

    [Fact]
    public async Task GatePickerViewModel_AddsGateAndPollsJobToCompletion()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "[redacted]]"));

        var pollCount = 0;
        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("POST", "/api/gates") => StubHttpMessageHandler.JsonResponse("""{"ok":true}""", HttpStatusCode.Accepted),
            ("GET", "/api/gate-add") => (++pollCount) == 1
                ? StubHttpMessageHandler.JsonResponse("""{"job":{"state":"running","what":"residents","log":["Connecting...","Pulling directory..."]}}""")
                : StubHttpMessageHandler.JsonResponse("""{"job":{"state":"done","what":"residents","log":["Connecting...","Pulling directory...","Saved gate"]}}"""),
            ("GET", "/api/gates") => StubHttpMessageHandler.JsonResponse(
                """{"gates":[{"phoneNumber":"5550199","siteName":"West Gate","role":"admin"}]}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var vm = new GatePickerViewModel(api, store);

        var logRef = vm.AddGateLog;
        var started = await vm.AddGateAsync(new AddGateRequest("5550199", "1234", "dks-user", "dks-pass"));
        Assert.True(started);
        Assert.True(vm.IsAddingGate);
        Assert.Same(logRef, vm.AddGateLog);
        Assert.Equal(2, vm.AddGateLog.Count);

        var doneJob = await vm.PollGateAddJobAsync();
        Assert.Equal("done", doneJob?.State);
        Assert.False(vm.IsAddingGate);
        Assert.Equal(3, vm.AddGateLog.Count);
        Assert.Single(vm.Gates);
        Assert.Equal("5550199", vm.Gates[0].PhoneNumber);
    }

    [Fact]
    public async Task StaffGateViewModel_HidesUnit000AndEmptySlotsResolvesConflictsAndImportsCsv()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "[redacted]]"));

        var conflictResolved = false;
        var stub = new StubHttpMessageHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            return (req.Method.Method, path) switch
            {
                ("GET", "/api/gates/5550100/residents") => StubHttpMessageHandler.JsonResponse(conflictResolved
                    ? """
                      {
                        "rows": [
                          { "directoryCode": "000", "name": "System", "type": "Resident" },
                          { "directoryCode": "101", "name": "Alice", "entryCode": "4829" },
                          { "directoryCode": "102", "name": "", "phone": "", "entryCode": "", "cards": [] }
                        ],
                        "dirDigits": 3,
                        "cache": { "exists": true, "edited": true, "conflicts": [] }
                      }
                      """
                    : """
                      {
                        "rows": [
                          { "directoryCode": "000", "name": "System", "type": "Resident" },
                          { "directoryCode": "101", "name": "Alice", "entryCode": "4829" },
                          { "directoryCode": "102", "name": "", "phone": "", "entryCode": "", "cards": [] }
                        ],
                        "dirDigits": 3,
                        "cache": {
                          "exists": true,
                          "edited": true,
                          "conflicts": [{ "kind": "resident", "key": "101", "label": "Unit 101", "gate": "4829", "mine": "7391" }]
                        }
                      }
                      """),
                ("POST", "/api/gates/5550100/working-copy/conflicts") => Execute(() =>
                {
                    conflictResolved = true;
                    return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
                }),
                ("POST", "/api/gates/5550100/residents/import") => StubHttpMessageHandler.JsonResponse("""{"added":1,"updated":0}"""),
                ("GET", "/api/gates/5550100/cameras") => StubHttpMessageHandler.JsonResponse(
                    """{"settings":{"enabled":true,"channels":[{"channel":1,"name":"Entry Cam","relays":[0]}]}}"""),
                ("GET", "/api/gates/5550100/data") => StubHttpMessageHandler.JsonResponse("""{"transactions":{"rows":[]}}"""),
                ("GET", "/api/gates/5550100/job") => StubHttpMessageHandler.JsonResponse("""{"state":"idle"}"""),
                _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            };
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var sse = new GateSseClient(httpClient, store);
        using var vm = new StaffGateViewModel(api, sse);

        var conflictsRef = vm.Conflicts;
        var camerasRef = vm.ConfiguredCameras;
        await vm.LoadAsync("5550100");

        // Unit 000 and blank slot 102 hidden by default
        Assert.Equal(3, vm.Residents.Count);
        Assert.Single(vm.FilteredResidents);
        Assert.Equal("101", vm.FilteredResidents[0].DirectoryCode);
        Assert.Single(vm.ConfiguredCameras);
        Assert.Same(camerasRef, vm.ConfiguredCameras);

        // ShowEmptySlots reveals Unit 000 and blank slots
        vm.ShowEmptySlots = true;
        Assert.Equal(3, vm.FilteredResidents.Count);
        vm.ShowEmptySlots = false;
        Assert.Single(vm.FilteredResidents);

        // Conflict resolution mutates Conflicts in-place
        Assert.Same(conflictsRef, vm.Conflicts);
        Assert.Single(vm.Conflicts);
        await vm.DecideConflictAsync(vm.Conflicts[0], "mine");
        Assert.Empty(vm.Conflicts);
        Assert.Contains("Kept working copy", vm.BannerMessage);

        // CSV import
        var importReply = await vm.ImportResidentsCsvAsync("directoryCode,name,entryCode\n103,Charlie,5094\n");
        Assert.NotNull(importReply);
        Assert.Equal(1, importReply.Added);
        Assert.Contains("1 added", vm.BannerMessage);
    }

    [Fact]
    public async Task AccountSettingsViewModel_LoadsPortalRelaysAndTogglesHiddenState()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "[redacted]]"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/me") => StubHttpMessageHandler.JsonResponse("""
                {
                  "username": "alice",
                  "hiddenRelays": {},
                  "portalRelays": [{
                    "phone": "5550100",
                    "siteName": "North Gate",
                    "relays": [{ "relay": 0, "name": "Main Gate", "hidden": false }, { "relay": 1, "name": "Pedestrian", "hidden": false }]
                  }]
                }
                """),
            ("PUT", "/api/me") => StubHttpMessageHandler.JsonResponse("""
                {
                  "username": "alice",
                  "hiddenRelays": { "5550100": [1] }
                }
                """),
            ("GET", "/api/me/passkeys") => StubHttpMessageHandler.JsonResponse("""{"passkeys":[]}"""),
            ("GET", "/api/me/biometric-keys") => StubHttpMessageHandler.JsonResponse("""{"keys":[]}"""),
            ("GET", "/api/me/ai-clients") => StubHttpMessageHandler.JsonResponse("""{"clients":[]}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var vm = new AccountSettingsViewModel(api, store);

        var portalRelaysRef = vm.PortalRelays;
        await vm.LoadAsync();
        Assert.Same(portalRelaysRef, vm.PortalRelays);
        Assert.Single(vm.PortalRelays);
        Assert.False(vm.PortalRelays[0].Relays[1].Hidden);

        await vm.SetRelayHiddenAsync("5550100", 1, true);
        Assert.True(vm.PortalRelays[0].Relays[1].Hidden);
        Assert.False(vm.PortalRelays[0].Relays[0].Hidden);
        Assert.Contains("\"5550100\":[1]", stub.Requests.Last().Body);
    }

    [Fact]
    public async Task InsightsViewModel_LoadsAuditReportsRequestsAndHandlesActions()
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: "[redacted]]"));
        var reportResolved = false;
        var requestReviewed = false;

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.PathAndQuery) switch
        {
            ("GET", "/api/gates/5550100/audit?days=30") => StubHttpMessageHandler.JsonResponse("""
                {
                  "days": 30,
                  "dormant": [{ "directoryCode": "105", "name": "Dormant User" }],
                  "unknownCards": [{ "cardNumber": "88888", "uses": 3, "denies": 3 }],
                  "entryCodes": [{ "entryCode": "4829", "directoryCode": "101", "name": "Alice", "uses": 9, "flagged": true }],
                  "traffic": {
                    "totalEvents": 12,
                    "admits": 9,
                    "denies": 3,
                    "byHour": [0, 1, 2],
                    "byDay": [{ "date": "2026-11-29", "admits": 9, "denies": 3 }]
                  }
                }
                """),
            ("GET", "/api/gates/5550100/suspicious-reports") => StubHttpMessageHandler.JsonResponse(reportResolved
                ? """{"reports":[{"id":7,"directoryCode":"101","status":"resolved","reviewNote":"Checked"}]}"""
                : """{"reports":[{"id":7,"directoryCode":"101","status":"open"}]}"""),
            ("POST", "/api/gates/5550100/suspicious-reports/7/resolve") => Execute(() =>
            {
                reportResolved = true;
                return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
            }),
            ("GET", "/api/gates/5550100/resident-requests") => StubHttpMessageHandler.JsonResponse(requestReviewed
                ? """{"requests":[{"id":9,"directoryCode":"101","kind":"phone","status":"approved"}]}"""
                : """{"requests":[{"id":9,"directoryCode":"101","kind":"phone","status":"pending"}]}"""),
            ("POST", "/api/gates/5550100/resident-requests/9/review") => Execute(() =>
            {
                requestReviewed = true;
                return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
            }),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var vm = new InsightsViewModel(api);

        await vm.LoadAsync("5550100", 30);
        Assert.Equal(30, vm.Days);
        Assert.NotNull(vm.Audit);
        Assert.Single(vm.Audit.Traffic.ByDay);
        Assert.Single(vm.Dormant);
        Assert.Single(vm.UnknownCards);
        Assert.Single(vm.EntryCodes);
        Assert.Single(vm.SuspiciousReports);
        Assert.Single(vm.ResidentRequests);

        await vm.ResolveReportAsync(7, "Checked");
        Assert.Equal("resolved", vm.SuspiciousReports[0].Status);

        await vm.ReviewRequestAsync(9, "approved", apply: true, reviewNote: "Applied");
        Assert.Equal("approved", vm.ResidentRequests[0].Status);
    }

    [Fact]
    public async Task HistoryViewModel_LoadsHistoryPullsDiffsRevertsAndRestores()
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: "[redacted]]"));
        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/gates/5550100/history") => StubHttpMessageHandler.JsonResponse("""
                {
                  "events": [{ "id": "ev-1", "time": "2026-11-29T10:00:00Z", "user": "admin", "action": "edit", "summary": "Edited #101", "revertible": true }],
                  "users": [{ "username": "admin", "role": "admin" }]
                }
                """),
            ("GET", "/api/gates/5550100/pull-archive") => StubHttpMessageHandler.JsonResponse(
                """{"pulls":[{"id":42,"pulledAt":"2026-11-28T10:00:00Z","actor":"admin","residentsCount":50,"cardsCount":60}]}"""),
            ("GET", "/api/gates/5550100/pull-archive/42/diff") => StubHttpMessageHandler.JsonResponse(
                """{"pull":{"id":42,"residentsCount":50},"changes":[{"key":"101","label":"Unit 101","change":"updated"}]}"""),
            ("POST", "/api/gates/5550100/history/ev-1/revert") => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            ("POST", "/api/gates/5550100/pull-archive/42/restore") => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var vm = new HistoryViewModel(api);

        await vm.LoadAsync("5550100");
        Assert.Single(vm.Events);
        Assert.Single(vm.PastPulls);

        var diff = await vm.DiffPullAsync(42);
        Assert.NotNull(diff);
        Assert.Single(diff.Changes);
        Assert.Same(diff, vm.SelectedPullDiff);

        await vm.RevertEventAsync("ev-1");
        Assert.Contains("reverted", vm.BannerMessage, StringComparison.OrdinalIgnoreCase);

        await vm.RestorePullAsync(42);
        Assert.Null(vm.SelectedPullDiff);
        Assert.Contains("restored", vm.BannerMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SchedulesViewModel_SupportsFullCrudToggleAndRunNow()
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: "[redacted]]"));
        var enabled = true;
        var created = false;

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/gates/5550100/schedules") => StubHttpMessageHandler.JsonResponse(created
                ? $$"""{"schedules":[{"id":"sch-1","days":[1,3,5],"time":"06:00","actions":["pull"],"enabled":{{(enabled ? "true" : "false")}}}]}"""
                : """{"schedules":[]}"""),
            ("POST", "/api/gates/5550100/schedules") => Execute(() =>
            {
                created = true;
                return StubHttpMessageHandler.JsonResponse(
                    """{"id":"sch-1","days":[1,3,5],"time":"06:00","actions":["pull"],"enabled":true}""",
                    HttpStatusCode.Created);
            }),
            ("PUT", "/api/gates/5550100/schedules/sch-1") => Execute(() =>
            {
                enabled = !enabled;
                return StubHttpMessageHandler.JsonResponse(
                    $$"""{"id":"sch-1","days":[1,3,5],"time":"06:00","actions":["pull"],"enabled":{{(enabled ? "true" : "false")}}}""");
            }),
            ("POST", "/api/gates/5550100/schedules/sch-1/run") => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            ("DELETE", "/api/gates/5550100/schedules/sch-1") => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var vm = new SchedulesViewModel(api);
        vm.ApplyGateConnection(new GateInfoDto("5550100",
            capabilities: new GateCapabilities(serverInitiated: true, writesEnabled: true)));

        await vm.LoadAsync("5550100");
        Assert.Empty(vm.Schedules);

        var added = await vm.CreateScheduleAsync(new ScheduleInputDto([1, 3, 5], "06:00", ["pull"], true));
        Assert.NotNull(added);
        Assert.Single(vm.Schedules);
        Assert.True(vm.Schedules[0].Enabled);

        await vm.ToggleEnabledAsync(vm.Schedules[0]);
        Assert.False(vm.Schedules[0].Enabled);

        await vm.RunNowAsync("sch-1");
        Assert.Contains("queued", vm.BannerMessage, StringComparison.OrdinalIgnoreCase);

        await vm.DeleteScheduleAsync("sch-1");
        Assert.Empty(vm.Schedules);
    }

    [Fact]
    public async Task BoardSettingsViewModel_FiltersGroupsTracksDraftsAndSavesChanges()
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: "[redacted]]"));
        var talkTime = "1:00";

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/gates/5550100/settings") => StubHttpMessageHandler.JsonResponse($$"""
                {
                  "revision": "srev-1",
                  "pulled": "2026-11-29T10:00:00Z",
                  "saved": "2026-11-29T10:05:00Z",
                  "fields": [
                    { "key": "talkTime", "group": "System", "name": "Talk Time", "offset": 10, "size": 1, "value": "{{talkTime}}", "gate": "1:00", "editable": true },
                    { "key": "greeting", "group": "Display", "name": "Greeting", "offset": 20, "size": 16, "value": "WELCOME", "gate": "WELCOME", "editable": true }
                  ]
                }
                """),
            ("PUT", "/api/gates/5550100/settings") => Execute(() =>
            {
                talkTime = "1:30";
                return StubHttpMessageHandler.JsonResponse("""{"revision":"srev-2","changedBlocks":[0]}""");
            }),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var vm = new BoardSettingsViewModel(api);

        await vm.LoadAsync("5550100");
        Assert.Equal(["System", "Display"], vm.Groups);
        Assert.Equal("System", vm.SelectedGroup);
        Assert.Single(vm.VisibleFields);
        Assert.Equal("talkTime", vm.VisibleFields[0].Key);

        vm.SelectedGroup = "Display";
        Assert.Single(vm.VisibleFields);
        Assert.Equal("greeting", vm.VisibleFields[0].Key);

        vm.SetDraftValue("talkTime", "1:30");
        Assert.Equal(1, vm.PendingDraftCount);
        Assert.Equal("1:30", vm.DraftValues["talkTime"]);

        // Setting back to original removes the draft
        vm.SetDraftValue("talkTime", "1:00");
        Assert.Equal(0, vm.PendingDraftCount);

        vm.SetDraftValue("talkTime", "1:30");
        vm.DiscardDrafts();
        Assert.Equal(0, vm.PendingDraftCount);

        vm.SetDraftValue("talkTime", "1:30");
        var saveReply = await vm.SaveDraftsAsync();
        Assert.NotNull(saveReply);
        Assert.Equal([0], saveReply.ChangedBlocks);
        Assert.Equal(0, vm.PendingDraftCount);
        Assert.Equal("1:30", vm.AllFields[0].Value);
    }

    [Fact]
    public async Task SystemSettingsViewModel_LoadsAndManagesUsersPrefsApiKeysWebhooksAndDataDelete()
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: "[redacted]]"));
        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/gates/5550100/login") => StubHttpMessageHandler.JsonResponse("""{"revision":"lrev-1","dksUser":"dks_admin","dksPasswordSet":true}"""),
            ("PUT", "/api/gates/5550100/login") => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            ("GET", "/api/gates/5550100/users") => StubHttpMessageHandler.JsonResponse("""{"users":[{"username":"admin","role":"admin"}]}"""),
            ("POST", "/api/gates/5550100/share") => StubHttpMessageHandler.JsonResponse(
                """{"users":[{"username":"admin","role":"admin"},{"username":"bob","role":"editor"}]}"""),
            ("DELETE", "/api/gates/5550100/users/bob") => StubHttpMessageHandler.JsonResponse(
                """{"users":[{"username":"admin","role":"admin"}]}"""),
            ("GET", "/api/gates/5550100/prefs") => StubHttpMessageHandler.JsonResponse(
                """{"revision":"prev-1","adminPhone":"5550101","residentPortal":{"enabled":false,"buzzEnabled":false}}"""),
            ("PUT", "/api/gates/5550100/prefs") => StubHttpMessageHandler.JsonResponse(
                """{"revision":"prev-2","adminPhone":"5550101","residentPortal":{"enabled":true,"buzzEnabled":true,"buzzRelays":[0]}}"""),
            ("GET", "/api/gates/5550100/cameras") => StubHttpMessageHandler.JsonResponse(
                """{"settings":{"enabled":true,"serial":"CAM123","channels":[{"channel":1,"name":"Front"}]}}"""),
            ("GET", "/api/gates/5550100/api-keys") => StubHttpMessageHandler.JsonResponse(
                """{"apiKeys":[{"id":"key-1","name":"Home Assistant","role":"readonly"}]}"""),
            ("POST", "/api/gates/5550100/api-keys") => StubHttpMessageHandler.JsonResponse(
                """{"key":"dks_secret_once","apiKey":{"id":"key-2","name":"CI","role":"editor"}}"""),
            ("DELETE", "/api/gates/5550100/api-keys/key-1") => StubHttpMessageHandler.JsonResponse("""{"apiKeys":[]}"""),
            ("GET", "/api/gates/5550100/webhooks") => StubHttpMessageHandler.JsonResponse(
                """{"webhooks":[{"id":"wh-1","name":"Alerts","url":"https://hooks.example.com/dk","events":["pull.completed"]}],"availableEvents":["pull.completed","relay.changed"]}"""),
            ("POST", "/api/gates/5550100/webhooks") => StubHttpMessageHandler.JsonResponse(
                """{"webhook":{"id":"wh-2","name":"Ops","url":"https://hooks.example.com/ops","events":["relay.changed"]},"secret":"whsec_123"}"""),
            ("POST", "/api/gates/5550100/webhooks/wh-1/test") => StubHttpMessageHandler.JsonResponse(
                """{"ok":true,"status":200}"""),
            ("DELETE", "/api/gates/5550100/webhooks/wh-1") => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            ("GET", "/api/gates/5550100/login-audit") => StubHttpMessageHandler.JsonResponse(
                """{"entries":[{"id":1,"username":"admin","method":"password","outcome":"success","ip":"127.0.0.1"}]}"""),
            ("POST", "/api/gates/5550100/delete-data") => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks);

        await vm.LoadAsync("5550100");
        Assert.Equal("dks_admin", vm.GateLogin?.DksUser);
        Assert.Single(vm.GateUsers);
        Assert.Equal("CAM123", vm.Cameras?.Serial);
        Assert.Single(vm.ApiKeys);
        Assert.Single(vm.Webhooks);
        Assert.Equal(2, vm.AvailableWebhookEvents.Count);

        var historyVm = new HistoryViewModel(api);
        await historyVm.LoadAsync("5550100");
        await historyVm.LoadLoginAuditAsync();
        Assert.Single(historyVm.LoginAudit);

        await vm.SaveGateLoginAsync(new GateLoginUpdateRequest("dks_admin", "newpass", "1234"));
        Assert.Null(vm.ErrorMessage);

        await vm.ShareGateAsync("bob", "editor");
        Assert.Equal(2, vm.GateUsers.Count);

        await vm.RemoveGateUserAsync("bob");
        Assert.Single(vm.GateUsers);

        vm.SetPortalField("enabled", "true");
        vm.SetPortalField("buzzEnabled", "true");
        vm.SetPortalField("buzzRelays", "0");
        await vm.SavePortalEditsAsync();
        Assert.True(vm.Prefs?.ResidentPortal?.Enabled);

        var createdKey = await vm.CreateApiKeyAsync(new CreateApiKeyRequest("CI", "editor", 90));
        Assert.Equal("dks_secret_once", createdKey?.Key);

        await vm.RevokeApiKeyAsync("key-1");
        Assert.Empty(vm.ApiKeys);

        var createdHook = await vm.CreateWebhookAsync(new CreateWebhookRequest("Ops", "https://hooks.example.com/ops", ["relay.changed"]));
        Assert.Equal("whsec_123", createdHook?.Secret);

        var testReply = await vm.TestWebhookAsync("wh-1");
        Assert.True(testReply?.Ok);

        await vm.DeleteWebhookAsync("wh-1");
        Assert.Empty(vm.Webhooks);

        var deleted = await vm.DeleteGateDataAsync();
        Assert.True(deleted);
    }

    [Fact]
    public async Task SystemSettingsViewModel_ManagesUserUpdatesResetsMfaInvitesAndResidentRemovalRefresh()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "[redacted]]]]"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/gates/5550100/users") => StubHttpMessageHandler.JsonResponse("""
                {
                  "users": [
                    { "username": "admin", "role": "admin", "email": "admin@example.com", "passkeyCount": 1, "biometricKeyCount": 0, "portalUnits": [] },
                    { "username": "bob", "role": "editor", "email": "bob@example.com", "invited": true, "passkeyCount": 2, "biometricKeyCount": 1, "portalUnits": [] },
                    { "username": "unit101", "role": "resident", "email": "res@example.com", "passkeyCount": 0, "biometricKeyCount": 1, "portalUnits": ["101"] }
                  ]
                }
                """),
            ("PUT", "/api/gates/5550100/users/bob") => StubHttpMessageHandler.JsonResponse("""
                {
                  "users": [
                    { "username": "admin", "role": "admin", "passkeyCount": 1, "biometricKeyCount": 0, "portalUnits": [] },
                    { "username": "bob", "role": "admin", "email": "bob2@example.com", "phone": "5550199", "invited": true, "passkeyCount": 2, "biometricKeyCount": 1, "portalUnits": [] },
                    { "username": "unit101", "role": "resident", "email": "res@example.com", "passkeyCount": 0, "biometricKeyCount": 1, "portalUnits": ["101"] }
                  ],
                  "warning": "Email change requires verification"
                }
                """),
            ("POST", "/api/gates/5550100/users/bob/force-password-reset") => StubHttpMessageHandler.JsonResponse("""
                {
                  "users": [
                    { "username": "admin", "role": "admin", "passkeyCount": 1, "biometricKeyCount": 0, "portalUnits": [] },
                    { "username": "bob", "role": "admin", "email": "bob2@example.com", "phone": "5550199", "invited": true, "passkeyCount": 2, "biometricKeyCount": 1, "portalUnits": [] },
                    { "username": "unit101", "role": "resident", "email": "res@example.com", "passkeyCount": 0, "biometricKeyCount": 1, "portalUnits": ["101"] }
                  ],
                  "resetEmailSent": true,
                  "sessionsRevoked": 2,
                  "warning": "SMTP rate warning"
                }
                """),
            ("DELETE", "/api/gates/5550100/users/bob/mfa") => StubHttpMessageHandler.JsonResponse("""
                {
                  "users": [
                    { "username": "admin", "role": "admin", "passkeyCount": 1, "biometricKeyCount": 0, "portalUnits": [] },
                    { "username": "bob", "role": "admin", "email": "bob2@example.com", "phone": "5550199", "invited": true, "passkeyCount": 0, "biometricKeyCount": 0, "portalUnits": [] },
                    { "username": "unit101", "role": "resident", "email": "res@example.com", "passkeyCount": 0, "biometricKeyCount": 1, "portalUnits": ["101"] }
                  ],
                  "passkeysRemoved": 2,
                  "biometricKeysRemoved": 1
                }
                """),
            ("POST", "/api/gates/5550100/users/bob/invite") => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            ("DELETE", "/api/gates/5550100/users/bob") => StubHttpMessageHandler.JsonResponse("""
                {
                  "users": [
                    { "username": "admin", "role": "admin", "passkeyCount": 1, "biometricKeyCount": 0, "portalUnits": [] },
                    { "username": "unit101", "role": "resident", "email": "res@example.com", "passkeyCount": 0, "biometricKeyCount": 1, "portalUnits": ["101"] }
                  ],
                  "portalDeactivated": false,
                  "userDeleted": false
                }
                """),
            ("DELETE", "/api/gates/5550100/users/unit101") => StubHttpMessageHandler.JsonResponse("""
                {
                  "users": [
                    { "username": "admin", "role": "admin", "passkeyCount": 1, "biometricKeyCount": 0, "portalUnits": [] }
                  ],
                  "portalDeactivated": true,
                  "userDeleted": true
                }
                """),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks);

        var refreshRequests = 0;
        vm.GateDataRefreshRequested += (_, _) => refreshRequests++;

        await vm.LoadAsync("5550100");
        Assert.Equal(3, vm.GateUsers.Count);

        var updated = await vm.UpdateGateUserAsync("bob", new UpdateGateUserRequest("admin", "bob2@example.com", "5550199"));
        Assert.NotNull(updated);
        Assert.Equal("admin", vm.GateUsers.Single(u => u.Username == "bob").Role);
        Assert.Equal("Email change requires verification", vm.WarningMessage);
        Assert.Null(vm.ErrorMessage);

        var resetEmail = await vm.ForcePasswordResetAsync("bob");
        Assert.NotNull(resetEmail);
        Assert.True(resetEmail.ResetEmailSent);
        Assert.Contains("2 active session(s) revoked", vm.BannerMessage);
        Assert.Equal("SMTP rate warning", vm.WarningMessage);

        var resetTemp = await vm.ForcePasswordResetAsync("bob", "TempPassword9876!");
        Assert.NotNull(resetTemp);
        Assert.DoesNotContain("TempPassword9876!", vm.BannerMessage ?? string.Empty);

        var mfaReply = await vm.ClearUserMfaAsync("bob");
        Assert.NotNull(mfaReply);
        Assert.Equal(2, mfaReply.PasskeysRemoved);
        Assert.Equal(1, mfaReply.BiometricKeysRemoved);
        var bobAfterMfa = vm.GateUsers.Single(u => u.Username == "bob");
        Assert.Equal(0, bobAfterMfa.PasskeyCount);
        Assert.Equal(0, bobAfterMfa.BiometricKeyCount);

        var resent = await vm.ResendInviteAsync("bob");
        Assert.True(resent);
        Assert.Contains("Invite resent", vm.BannerMessage);

        // Removing a staff user does not trigger directory refresh
        var staffRemove = await vm.RemoveGateUserAsync("bob");
        Assert.NotNull(staffRemove);
        Assert.False(staffRemove.PortalDeactivated);
        Assert.Equal(0, refreshRequests);

        // Removing a resident user triggers GateDataRefreshRequested so Directory reflects Portal Access = OFF
        var residentRemove = await vm.RemoveGateUserAsync("unit101");
        Assert.NotNull(residentRemove);
        Assert.True(residentRemove.PortalDeactivated);
        Assert.True(residentRemove.UserDeleted);
        Assert.Single(vm.GateUsers);
        Assert.Equal(1, refreshRequests);
        Assert.Contains("portal access deactivated", vm.BannerMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StaffGateViewModel_FiltersAndNamesRelaysGetsResidentTransactionsAndSavesNote()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "tok_test"));

        var savedNote = "Initial note";
        var allRelaysJson = string.Join(
            ",",
            Enumerable.Range(0, 19).Select(i => $$"""{"relay":{{i}},"code":"0","state":"Closed","name":""}"""));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/gates/5550100/prefs") => StubHttpMessageHandler.JsonResponse("""
                {
                  "relayLabels": { "0": "Main Gate", "3": "Pool Gate" },
                  "tracker": { "enabled": true, "tracker1": false, "tracker2": true },
                  "deviceAssociation": [{ "name": "Clickers", "from": "10000", "to": "19999" }]
                }
                """),
            ("GET", "/api/gates/5550100/residents") => StubHttpMessageHandler.JsonResponse($$"""
                {
                  "rows": [
                    { "directoryCode": "101", "name": "Alice", "entryCode": "4829", "cards": ["15000"], "note": "{{savedNote}}" }
                  ],
                  "dirDigits": 3,
                  "cache": { "exists": true, "edited": false }
                }
                """),
            ("PUT", "/api/gates/5550100/residents/101/note") => Execute(() =>
            {
                savedNote = "Gate clicker #15000";
                return StubHttpMessageHandler.JsonResponse("""{"note":"Gate clicker #15000"}""");
            }),
            ("GET", "/api/gates/5550100/data") => StubHttpMessageHandler.JsonResponse("""
                {
                  "transactions": {
                    "rows": [
                      { "ts": 1700000030000, "directoryCode": "101", "name": "Alice", "eventType": "Card", "access": "Admit" },
                      { "ts": 1700000020000, "directoryCode": "102", "name": "Bob", "eventType": "Entry Code", "access": "Admit" },
                      { "ts": 1700000010000, "directoryCode": "0101", "name": "Alice", "eventType": "Entry Code", "access": "Admit" }
                    ]
                  }
                }
                """),
            ("GET", "/api/gates/5550100/relays") => StubHttpMessageHandler.JsonResponse($$"""
                {
                  "checkedAt": "2026-11-30T10:00:00Z",
                  "relays": [{{allRelaysJson}}],
                  "timers": []
                }
                """),
            ("GET", "/api/gates/5550100/job") => StubHttpMessageHandler.JsonResponse("""{"state":"idle"}"""),
            ("GET", "/api/gates/5550100/cameras") => StubHttpMessageHandler.JsonResponse("""{"settings":null}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var sse = new GateSseClient(httpClient, store);
        using var vm = new StaffGateViewModel(api, sse);

        var visibleRelaysRef = vm.VisibleRelays;
        vm.ApplyGateConnection(new GateInfoDto("5550100", systemFamily: SystemFamilies.Series30,
            capabilities: new GateCapabilities { LiveRelays = true, ServerInitiated = true, SupportsTracker = true, MaxRelays = 19 },
            openableRelays: [0, 1, 3, 4, 5, 6, 7, 8, 9, 10]));

        await vm.LoadAsync("5550100");
        Assert.NotNull(vm.Prefs);
        Assert.Equal([0, 1, 3, 4, 5, 6, 7, 8, 9, 10], vm.GetOpenableRelays());
        Assert.Equal("Main Gate", vm.GetRelayDisplayName(0));
        Assert.Equal("Pool Gate", vm.GetRelayDisplayName(3));
        Assert.Equal("Relay 4", vm.GetRelayDisplayName(4));
        Assert.Equal("Clickers", vm.GetCardDeviceName("15000"));
        Assert.Equal("Card", vm.GetCardDeviceName("50000"));

        await vm.RefreshRelaysAsync();
        Assert.Same(visibleRelaysRef, vm.VisibleRelays);
        Assert.Equal(11, vm.VisibleRelays.Count);
        Assert.Equal(0, vm.VisibleRelays[0].Relay);
        Assert.Equal("Main Gate", vm.VisibleRelays[0].Name);
        Assert.True(vm.VisibleRelays[0].CanControl);
        Assert.False(vm.VisibleRelays[0].IsTrackerCommandRelay);

        var relay2 = vm.VisibleRelays.Single(r => r.Relay == 2);
        Assert.True(relay2.IsTrackerCommandRelay);
        Assert.False(relay2.CanControl);
        Assert.Contains("3-10", relay2.TrackerNote);

        var relay3 = vm.VisibleRelays.Single(r => r.Relay == 3);
        Assert.Equal("Pool Gate", relay3.Name);
        Assert.True(relay3.CanControl);
        Assert.DoesNotContain(vm.VisibleRelays, r => r.Relay >= 11);

        // Pref changes rename relays, but only fresh server metadata updates openability.
        vm.Prefs = new GatePrefsDto
        {
            RelayLabels = new Dictionary<string, string> { ["0"] = "South Gate" },
            Tracker = new GateTrackerDto { Enabled = false },
        };
        Assert.Same(visibleRelaysRef, vm.VisibleRelays);
        Assert.Equal(10, vm.VisibleRelays.Count);
        Assert.Equal("South Gate", vm.VisibleRelays[0].Name);
        vm.OpenableRelays = [0, 1, 2];
        Assert.Equal(3, vm.VisibleRelays.Count);
        Assert.Equal("South Gate", vm.VisibleRelays[0].Name);

        // Resident transaction lookup matches normalized directory codes and honors maxCount
        var aliceTx = vm.GetRecentTransactionsForResident("101");
        Assert.Equal(2, aliceTx.Count);
        Assert.Single(vm.GetRecentTransactionsForResident("0101", maxCount: 1));
        Assert.Empty(vm.GetRecentTransactionsForResident("999"));

        // Saving a resident note calls PUT /note and refreshes Residents
        await vm.SaveResidentNoteAsync("101", "Gate clicker #15000");
        Assert.Null(vm.ErrorMessage);
        Assert.Contains("#101", vm.BannerMessage);
        Assert.Equal("Gate clicker #15000", vm.Residents[0].Note);
    }

    [Fact]
    public async Task BoardSettingsViewModel_LoadsPrefsSupportsHelpersClearActionsAndUsHolidays()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "tok_test"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/gates/5550100/prefs") => StubHttpMessageHandler.JsonResponse("""
                {
                  "relayLabels": { "0": "Main Gate" },
                  "tracker": { "enabled": true, "tracker2": true }
                }
                """),
            ("GET", "/api/gates/5550100/settings") => StubHttpMessageHandler.JsonResponse("""
                {
                  "pulled": "2026-11-30T08:00:00Z",
                  "saved": "2026-11-30T08:05:00Z",
                  "fields": [
                    { "key": "facilityEnabled", "group": "Facility Codes", "name": "Enabled", "value": "Yes", "gate": "Yes", "editable": true },
                    { "key": "facilityCode1", "group": "Facility Codes", "name": "Code 1", "value": "123", "gate": "123", "editable": true },
                    { "key": "holidaysForSecurity", "group": "Holidays", "name": "Holidays for SL", "value": "Yes", "gate": "Yes", "editable": true },
                    { "key": "holiday1", "group": "Holidays", "name": "Holiday 1", "value": "3/17", "gate": "3/17", "editable": true },
                    { "key": "holiday2", "group": "Holidays", "name": "Holiday 2", "value": "", "gate": "", "editable": true },
                    { "key": "holiday3", "group": "Holidays", "name": "Holiday 3", "value": "", "gate": "", "editable": true },
                    { "key": "holiday4", "group": "Holidays", "name": "Holiday 4", "value": "", "gate": "", "editable": true },
                    { "key": "holiday5", "group": "Holidays", "name": "Holiday 5", "value": "", "gate": "", "editable": true },
                    { "key": "holiday6", "group": "Holidays", "name": "Holiday 6", "value": "", "gate": "", "editable": true },
                    { "key": "holiday7", "group": "Holidays", "name": "Holiday 7", "value": "", "gate": "", "editable": true },
                    { "key": "holiday8", "group": "Holidays", "name": "Holiday 8", "value": "", "gate": "", "editable": true },
                    { "key": "holiday9", "group": "Holidays", "name": "Holiday 9", "value": "", "gate": "", "editable": true },
                    { "key": "holiday10", "group": "Holidays", "name": "Holiday 10", "value": "", "gate": "", "editable": true },
                    { "key": "holiday11", "group": "Holidays", "name": "Holiday 11", "value": "", "gate": "", "editable": true },
                    { "key": "holiday12", "group": "Holidays", "name": "Holiday 12", "value": "12/31", "gate": "12/31", "editable": true },
                    { "key": "holdOpen1Begin", "group": "Hold Open", "name": "Row 1 begin", "value": "08:00", "gate": "08:00", "editable": true },
                    { "key": "holdOpen1End", "group": "Hold Open", "name": "Row 1 end", "value": "17:00", "gate": "17:00", "editable": true },
                    { "key": "holdOpen1Days", "group": "Hold Open", "name": "Row 1 days", "value": "0111110", "gate": "0111110", "editable": true },
                    { "key": "holdOpenRelay0", "group": "Hold Open", "name": "Relay 0", "value": "10000000", "gate": "10000000", "editable": true },
                    { "key": "displayLine1", "group": "Display (8 line)", "name": "Line 1", "value": "WELCOME TO PALM VIEW", "gate": "WELCOME TO PALM VIEW", "editable": true },
                    { "key": "systemMessage", "group": "Display (single line)", "name": "System message", "value": "", "gate": "", "editable": true }
                  ]
                }
                """),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var vm = new BoardSettingsViewModel(api);

        await vm.LoadAsync("5550100");
        Assert.NotNull(vm.Prefs);
        Assert.Equal("Main Gate", vm.Prefs.RelayLabels["0"]);
        Assert.True(vm.Prefs.Tracker?.Tracker2);
        Assert.True(vm.HasField("facilityEnabled"));
        Assert.False(vm.HasField("nonexistent"));
        Assert.Equal("123", vm.GetField("facilityCode1")?.Value);
        Assert.True(vm.IsEightLineDisplayPreferred);

        // ClearFacilityCodes
        vm.ClearFacilityCodes();
        Assert.Equal("No", vm.GetEffectiveValue("facilityEnabled"));
        Assert.Equal(string.Empty, vm.GetEffectiveValue("facilityCode1"));

        // FillUsHolidays(2026) populates 11 US federal holidays, clears extra slots, leaves holidaysForSecurity intact
        vm.FillUsHolidays(2026);
        Assert.Equal("Yes", vm.GetEffectiveValue("holidaysForSecurity"));
        Assert.Equal("1/1", vm.GetEffectiveValue("holiday1"));
        Assert.Equal("5/25", vm.GetEffectiveValue("holiday4"));
        Assert.Equal("11/26", vm.GetEffectiveValue("holiday10"));
        Assert.Equal("12/25", vm.GetEffectiveValue("holiday11"));
        Assert.Equal(string.Empty, vm.GetEffectiveValue("holiday12"));

        // ClearHolidays clears holiday slots while preserving holidaysForSecurity
        vm.ClearHolidays();
        Assert.Equal("Yes", vm.GetEffectiveValue("holidaysForSecurity"));
        Assert.Equal(string.Empty, vm.GetEffectiveValue("holiday1"));
        Assert.Equal(string.Empty, vm.GetEffectiveValue("holiday11"));

        // ClearHoldOpen clears times/days to "" and openable holdOpenRelay* to "00000000"
        vm.OpenableRelays = [0];
        vm.ClearHoldOpen();
        Assert.Equal(string.Empty, vm.GetEffectiveValue("holdOpen1Begin"));
        Assert.Equal(string.Empty, vm.GetEffectiveValue("holdOpen1End"));
        Assert.Equal(string.Empty, vm.GetEffectiveValue("holdOpen1Days"));
        Assert.Equal("00000000", vm.GetEffectiveValue("holdOpenRelay0"));
    }

    [Fact]
    public async Task HistoryViewModel_LoadEmailsAsync_LoadsCachesRefreshesAndResetsOnGateSwitch()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "[redacted]"));

        var emailCalls = 0;
        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/gates/5550100/history") => StubHttpMessageHandler.JsonResponse("""{"events":[]}"""),
            ("GET", "/api/gates/5550100/pulls") => StubHttpMessageHandler.JsonResponse("""{"pulls":[]}"""),
            ("GET", "/api/gates/5550100/emails") => Execute(() =>
            {
                emailCalls++;
                return StubHttpMessageHandler.JsonResponse("""
                    {
                      "emailEnabled": true,
                      "emails": [
                        {
                          "id": 7,
                          "to": "admin@example.com",
                          "subject": "Gate sync failed",
                          "kind": "alert",
                          "category": "gateFailures",
                          "status": "failed",
                          "attempts": 3,
                          "error": "SMTP timeout",
                          "createdAt": "2026-12-01T14:00:00Z",
                          "sentAt": null
                        }
                      ]
                    }
                    """);
            }),
            ("GET", "/api/gates/5550200/history") => StubHttpMessageHandler.JsonResponse("""{"events":[]}"""),
            ("GET", "/api/gates/5550200/pulls") => StubHttpMessageHandler.JsonResponse("""{"pulls":[]}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var vm = new HistoryViewModel(api);

        await vm.LoadAsync("5550100");
        Assert.False(vm.EmailsLoaded);
        Assert.Empty(vm.Emails);

        await vm.LoadEmailsAsync();
        Assert.True(vm.EmailsLoaded);
        Assert.True(vm.EmailEnabled);
        Assert.False(vm.EmailsLoading);
        Assert.Null(vm.EmailsError);
        var email = Assert.Single(vm.Emails);
        Assert.Equal("admin@example.com", email.To);
        Assert.Equal("SMTP timeout", email.Error);
        Assert.Equal(1, emailCalls);

        // Second non-forced call is a cache hit
        await vm.LoadEmailsAsync();
        Assert.Equal(1, emailCalls);

        // Forced call reloads from API
        await vm.LoadEmailsAsync(force: true);
        Assert.Equal(2, emailCalls);

        // Switching gates clears cached emails
        await vm.LoadAsync("5550200");
        Assert.False(vm.EmailsLoaded);
        Assert.Empty(vm.Emails);
    }

    [Fact]
    public async Task AccountSettingsViewModel_LoadsAndSavesPerCategoryAlertPrefs()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "[redacted]"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/me") => StubHttpMessageHandler.JsonResponse("""
                {
                  "username": "alice",
                  "email": "alice@example.com",
                  "notifyAccess": true,
                  "notifyAlerts": true,
                  "alertPrefs": {
                    "gateFailures": { "email": true, "push": false }
                  }
                }
                """),
            ("GET", "/api/me/sessions") => StubHttpMessageHandler.JsonResponse("""{"sessions":[]}"""),
            ("GET", "/api/passkeys") => StubHttpMessageHandler.JsonResponse("""{"passkeys":[]}"""),
            ("GET", "/api/me/biometric-keys") => StubHttpMessageHandler.JsonResponse("""{"keys":[]}"""),
            ("GET", "/api/me/ai-clients") => StubHttpMessageHandler.JsonResponse("""{"clients":[]}"""),
            ("GET", "/api/me/push") => StubHttpMessageHandler.JsonResponse("""{"enabled":false,"subscriptions":[],"fcmEnabled":false,"fcmTokens":[]}"""),
            ("PUT", "/api/me") => StubHttpMessageHandler.JsonResponse("""
                {
                  "username": "alice",
                  "email": "alice@example.com",
                  "notifyAccess": true,
                  "notifyAlerts": true,
                  "alertPrefs": {
                    "gateFailures": { "email": true, "push": false },
                    "suspiciousReports": { "email": true, "push": true },
                    "residentRequests": { "email": true, "push": true },
                    "residentChanges": { "email": true, "push": true },
                    "repeatedDenied": { "email": true, "push": true },
                    "adminAudit": { "email": true, "push": false }
                  }
                }
                """),
            _ => StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var vm = new AccountSettingsViewModel(api, store);

        await vm.LoadAsync();
        Assert.Equal(6, vm.AlertPrefRows.Count);
        Assert.False(vm.AlertPrefRows.Single(r => r.Key == AlertCategories.GateFailures).Push);
        Assert.False(vm.AlertPrefRows.Single(r => r.Key == AlertCategories.AdminAudit).Email);

        await vm.UpdateAlertCategoryAsync(AlertCategories.AdminAudit, email: true);
        Assert.Null(vm.ErrorMessage);
        var putReq = stub.Requests.Last(r => r.Method == HttpMethod.Put && r.RequestUri!.AbsolutePath == "/api/me");
        Assert.NotNull(putReq.Body);
        Assert.Contains("\"alertPrefs\"", putReq.Body);
        Assert.Contains("\"adminAudit\":{\"email\":true,\"push\":false}", putReq.Body);
        Assert.True(vm.AlertPrefRows.Single(r => r.Key == AlertCategories.AdminAudit).Email);
    }

    [Fact]
    public async Task SystemSettingsViewModel_ManagesAlertSettingsAndSendsTestAlert()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "[redacted]"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/gates/5550100/prefs") => StubHttpMessageHandler.JsonResponse("""
                {
                  "revision": "prev-1",
                  "alerts": {
                    "extraRecipients": [
                      { "email": "desk@example.com", "label": "Front Desk", "categories": ["gateFailures"] }
                    ],
                    "repeatedDenied": { "enabled": true, "threshold": 4, "windowMinutes": 15 }
                  }
                }
                """),
            ("GET", "/api/gates/5550100/users") => StubHttpMessageHandler.JsonResponse("""{"users":[]}"""),
            ("GET", "/api/gates/5550100/keys") => StubHttpMessageHandler.JsonResponse("""{"keys":[]}"""),
            ("GET", "/api/gates/5550100/schedules") => StubHttpMessageHandler.JsonResponse("""{"schedules":[]}"""),
            ("GET", "/api/gates/5550100/webhooks") => StubHttpMessageHandler.JsonResponse("""{"webhooks":[]}"""),
            ("GET", "/api/gates/5550100/cameras") => StubHttpMessageHandler.JsonResponse("""{"cameras":null}"""),
            ("GET", "/api/gates/5550100/portal/reports") => StubHttpMessageHandler.JsonResponse("""{"reports":[]}"""),
            ("GET", "/api/gates/5550100/portal/requests") => StubHttpMessageHandler.JsonResponse("""{"requests":[]}"""),
            ("PUT", "/api/gates/5550100/prefs") => StubHttpMessageHandler.JsonResponse("""
                {
                  "revision": "prev-2",
                  "alerts": {
                    "extraRecipients": [
                      { "email": "desk@example.com", "label": "Front Desk", "categories": ["gateFailures"] },
                      { "email": "ops@example.com", "label": "Ops", "categories": ["repeatedDenied"] }
                    ],
                    "repeatedDenied": { "enabled": true, "threshold": 6, "windowMinutes": 20 }
                  }
                }
                """),
            ("POST", "/api/gates/5550100/alerts/test") => StubHttpMessageHandler.JsonResponse("""{"ok":true,"emailed":2,"pushed":1}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks);

        await vm.LoadAsync("5550100");
        Assert.True(vm.RepeatedDeniedEnabled);
        Assert.Equal(4, vm.RepeatedDeniedThreshold);
        Assert.Equal(15, vm.RepeatedDeniedWindowMinutes);
        Assert.Single(vm.ExtraRecipients);

        vm.SetAlertRuleField("repeatedDenied.threshold", "6");
        vm.SetAlertRuleField("repeatedDenied.windowMinutes", "20");
        vm.SetAlertRecipientDraft(new AlertExtraRecipient
        {
            Email = "ops@example.com",
            Label = "Ops",
            Categories = [AlertCategories.RepeatedDenied],
        });

        await vm.SaveAlertEditsAsync();
        Assert.Null(vm.ErrorMessage);
        var prefsPut = stub.Requests.Last(r => r.Method == HttpMethod.Put && r.RequestUri!.AbsolutePath == "/api/gates/5550100/prefs");
        Assert.NotNull(prefsPut.Body);
        Assert.Contains("\"alerts\"", prefsPut.Body);
        Assert.Contains("\"threshold\":6", prefsPut.Body);
        Assert.Contains("\"windowMinutes\":20", prefsPut.Body);
        Assert.Contains("ops@example.com", prefsPut.Body);
        Assert.Equal(2, vm.ExtraRecipients.Count);

        var reply = await vm.SendTestAlertAsync(AlertCategories.RepeatedDenied);
        Assert.NotNull(reply);
        Assert.Equal(2, reply.Emailed);
        Assert.Equal(1, reply.Pushed);
        var testAlertPost = stub.Requests.Last(r => r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath == "/api/gates/5550100/alerts/test");
        Assert.Contains("\"category\":\"repeatedDenied\"", testAlertPost.Body);
        Assert.Contains("emailed 2, pushed 1", vm.BannerMessage);
    }

    [Fact]
    public async Task TabViewModels_CacheSameGateAndRefetchOnRefreshOrGateSwitch()
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: "tok-1"));
        var stub = new StubHttpMessageHandler(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/gates/5550100/settings" => StubHttpMessageHandler.JsonResponse("""
                {"fields":[{"key":"talkTime","label":"Talk Time","group":"Facility","value":"01:00","gateValue":"01:00"}]}
                """),
            "/api/gates/5550200/settings" => StubHttpMessageHandler.JsonResponse("""
                {"fields":[{"key":"talkTime","label":"Talk Time","group":"Facility","value":"02:00","gateValue":"02:00"}]}
                """),
            "/api/gates/5550100/prefs" or "/api/gates/5550200/prefs" => StubHttpMessageHandler.JsonResponse("""{"displayMode":8}"""),
            "/api/gates/5550100/history" or "/api/gates/5550200/history" => StubHttpMessageHandler.JsonResponse("""{"events":[],"users":[]}"""),
            "/api/gates/5550100/pull-archive" or "/api/gates/5550200/pull-archive" => StubHttpMessageHandler.JsonResponse("""{"pulls":[]}"""),
            "/api/gates/5550100/audit" or "/api/gates/5550200/audit" => StubHttpMessageHandler.JsonResponse("""{"days":30,"unknownCards":[]}"""),
            "/api/gates/5550100/snapshots" or "/api/gates/5550200/snapshots" => StubHttpMessageHandler.JsonResponse("""{"snapshots":{}}"""),
            "/api/gates/5550100/data" or "/api/gates/5550200/data" => StubHttpMessageHandler.JsonResponse("""{"transactions":{"rows":[]}}"""),
            "/api/gates/5550100/residents" or "/api/gates/5550200/residents" => StubHttpMessageHandler.JsonResponse("""{"dirDigits":4,"rows":[],"cache":{"edited":false,"conflicts":[]}}"""),
            "/api/gates/5550100/job" or "/api/gates/5550200/job" => StubHttpMessageHandler.JsonResponse("""{"running":false}"""),
            "/api/gates/5550100/cameras" or "/api/gates/5550200/cameras" => StubHttpMessageHandler.JsonResponse("""{"cameras":{"channels":[]}}"""),
            "/api/gates/5550100/login" or "/api/gates/5550200/login" => StubHttpMessageHandler.JsonResponse("""{"configured":true}"""),
            "/api/gates/5550100/users" or "/api/gates/5550200/users" => StubHttpMessageHandler.JsonResponse("""{"users":[]}"""),
            "/api/gates/5550100/api-keys" or "/api/gates/5550200/api-keys" => StubHttpMessageHandler.JsonResponse("""{"apiKeys":[]}"""),
            "/api/gates/5550100/webhooks" or "/api/gates/5550200/webhooks" => StubHttpMessageHandler.JsonResponse("""{"webhooks":[]}"""),
            "/api/gates/5550100/portal/reports" or "/api/gates/5550200/portal/reports" => StubHttpMessageHandler.JsonResponse("""{"reports":[]}"""),
            "/api/gates/5550100/portal/requests" or "/api/gates/5550200/portal/requests" => StubHttpMessageHandler.JsonResponse("""{"requests":[]}"""),
            "/api/me/sessions" => StubHttpMessageHandler.JsonResponse("""{"sessions":[]}"""),
            "/api/me/passkeys" => StubHttpMessageHandler.JsonResponse("""{"passkeys":[]}"""),
            "/api/me/security" => StubHttpMessageHandler.JsonResponse("""{"totpEnabled":false}"""),
            "/api/me/notifications" => StubHttpMessageHandler.JsonResponse("""{"preferences":{"email":true}}"""),
            "/api/me/profile" => StubHttpMessageHandler.JsonResponse("""{"username":"admin"}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);

        // BoardSettingsViewModel
        var boardVm = new BoardSettingsViewModel(api);
        await boardVm.LoadAsync("5550100");
        var afterFirst = stub.Requests.Count;
        Assert.True(afterFirst > 0);
        await boardVm.LoadAsync("5550100");
        Assert.Equal(afterFirst, stub.Requests.Count);
        await boardVm.RefreshAsync();
        Assert.True(stub.Requests.Count > afterFirst);
        var afterRefresh = stub.Requests.Count;
        await boardVm.LoadAsync("5550200");
        Assert.True(stub.Requests.Count > afterRefresh);
        Assert.Equal("02:00", boardVm.AllFields[0].Value);

        // HistoryViewModel
        var historyVm = new HistoryViewModel(api);
        var beforeHistory = stub.Requests.Count;
        await historyVm.LoadAsync("5550100");
        var afterHistoryFirst = stub.Requests.Count;
        Assert.True(afterHistoryFirst > beforeHistory);
        await historyVm.LoadAsync("5550100");
        Assert.Equal(afterHistoryFirst, stub.Requests.Count);
        await historyVm.RefreshAsync();
        Assert.True(stub.Requests.Count > afterHistoryFirst);

        // SystemSettingsViewModel
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var sysVm = new SystemSettingsViewModel(api, bridgeLocks);
        var beforeSys = stub.Requests.Count;
        await sysVm.LoadAsync("5550100");
        var afterSysFirst = stub.Requests.Count;
        Assert.True(afterSysFirst > beforeSys);
        await sysVm.LoadAsync("5550100");
        Assert.Equal(afterSysFirst, stub.Requests.Count);
        await sysVm.LoadAsync("5550200");
        Assert.True(stub.Requests.Count > afterSysFirst);

        // InsightsViewModel
        var insightsVm = new InsightsViewModel(api);
        var beforeInsights = stub.Requests.Count;
        await insightsVm.LoadAsync("5550100", 30);
        var afterInsightsFirst = stub.Requests.Count;
        Assert.True(afterInsightsFirst > beforeInsights);
        await insightsVm.LoadAsync("5550100", 30);
        Assert.Equal(afterInsightsFirst, stub.Requests.Count);
        await insightsVm.SetDaysAsync(60);
        Assert.True(stub.Requests.Count > afterInsightsFirst);

        // StaffGateViewModel
        using var staffVm = new StaffGateViewModel(api, new GateSseClient(httpClient, store));
        var beforeStaff = stub.Requests.Count;
        await staffVm.LoadAsync("5550100");
        var afterStaffFirst = stub.Requests.Count;
        Assert.True(afterStaffFirst > beforeStaff);
        await staffVm.LoadAsync("5550100");
        Assert.Equal(afterStaffFirst, stub.Requests.Count);
        await staffVm.RefreshAsync();
        Assert.True(stub.Requests.Count > afterStaffFirst);

        // AccountSettingsViewModel (also verifies session token change invalidates cache)
        var accountVm = new AccountSettingsViewModel(api, store);
        var beforeAccount = stub.Requests.Count;
        await accountVm.LoadAsync();
        var afterAccountFirst = stub.Requests.Count;
        Assert.True(afterAccountFirst > beforeAccount);
        await accountVm.LoadAsync();
        Assert.Equal(afterAccountFirst, stub.Requests.Count);
        await accountVm.RefreshAsync();
        var afterAccountRefresh = stub.Requests.Count;
        Assert.True(afterAccountRefresh > afterAccountFirst);
        await store.SaveAsync(new SessionState(ServerUrl: "https://gate.example.com", Token: "tok-2"));
        await accountVm.LoadAsync();
        Assert.True(stub.Requests.Count > afterAccountRefresh);
    }

    [Fact]
    public async Task LoadAsync_CancelsSupersededLoadAndPreventsStaleOverwrite()
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: "tok-1"));
        var gateAStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseGateA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateACancelled = false;

        var stub = new StubHttpMessageHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/gates/5550100/settings")
            {
                gateAStarted.TrySetResult();
                using var reg = ct.Register(() => gateACancelled = true);
                // Intentionally ignore ct here so we test BOTH ct cancellation propagation AND version guard!
                await releaseGateA.Task;
                return StubHttpMessageHandler.JsonResponse("""
                    {"fields":[{"key":"talkTime","label":"Old Gate","group":"Facility","value":"00:30","gateValue":"00:30"}]}
                    """);
            }

            if (req.RequestUri!.AbsolutePath == "/api/gates/5550200/settings")
            {
                return StubHttpMessageHandler.JsonResponse("""
                    {"fields":[{"key":"talkTime","label":"New Gate","group":"Facility","value":"03:00","gateValue":"03:00"}]}
                    """);
            }

            return StubHttpMessageHandler.JsonResponse("""{"displayMode":8}""");
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var vm = new BoardSettingsViewModel(api);

        var loadATask = vm.LoadAsync("5550100");
        await gateAStarted.Task;

        var loadBTask = vm.LoadAsync("5550200");
        await loadBTask;

        Assert.True(gateACancelled);
        Assert.Equal("5550200", vm.GatePhone);
        Assert.Single(vm.AllFields);
        Assert.Equal("03:00", vm.AllFields[0].Value);

        // Now let the stale slow response finish; it must NOT overwrite Gate B's state or set ErrorMessage.
        releaseGateA.TrySetResult();
        await loadATask;

        Assert.Equal("5550200", vm.GatePhone);
        Assert.Single(vm.AllFields);
        Assert.Equal("03:00", vm.AllFields[0].Value);
        Assert.Null(vm.ErrorMessage);
        Assert.False(vm.IsLoading);
    }

    [Fact]
    public async Task ResidentPortalViewModel_FetchesInParallelAndPopulatesAllState()
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: "tok-1"));
        var statusAndRequestsDispatched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allFourDispatchedForUnitSwitch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var initialParallelHits = 0;
        var switchParallelHits = 0;

        var stub = new StubHttpMessageHandler(async (req, ct) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            var query = req.RequestUri.Query;

            if (path == "/api/portal/gates/5550100/me")
            {
                if (query.Contains("code=202", StringComparison.Ordinal))
                {
                    // Wait until status, requests, and activity have all started in parallel before me returns.
                    await allFourDispatchedForUnitSwitch.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                    return StubHttpMessageHandler.JsonResponse("""
                        {
                          "gate": { "phone": "5550100", "name": "Oak Gate" },
                          "unit": { "directoryCode": "202", "name": "Unit 202", "entryCode": "5678", "cards": [{ "number": "9002", "device": "Card" }] },
                          "units": [
                            { "directoryCode": "101", "name": "Unit 101" },
                            { "directoryCode": "202", "name": "Unit 202" }
                          ],
                          "portal": { "enabled": true, "buzzRelayLabels": [{ "relay": 0, "name": "Main" }] }
                        }
                        """);
                }

                // Wait until status and requests have both started in parallel before me returns.
                await statusAndRequestsDispatched.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                return StubHttpMessageHandler.JsonResponse("""
                    {
                      "gate": { "phone": "5550100", "name": "Oak Gate" },
                      "unit": { "directoryCode": "101", "name": "Unit 101", "entryCode": "1234", "cards": [{ "number": "9001", "device": "Card" }] },
                      "units": [
                        { "directoryCode": "101", "name": "Unit 101" },
                        { "directoryCode": "202", "name": "Unit 202" }
                      ],
                      "portal": { "enabled": true, "buzzRelayLabels": [{ "relay": 0, "name": "Main" }] }
                    }
                    """);
            }

            if (path == "/api/portal/gates/5550100/status")
            {
                if (Interlocked.Increment(ref initialParallelHits) >= 2)
                {
                    statusAndRequestsDispatched.TrySetResult();
                }

                if (statusAndRequestsDispatched.Task.IsCompleted && Interlocked.Increment(ref switchParallelHits) >= 3)
                {
                    allFourDispatchedForUnitSwitch.TrySetResult();
                }

                return StubHttpMessageHandler.JsonResponse("""{"available":true,"cooldownSeconds":5}""");
            }

            if (path == "/api/portal/gates/5550100/requests")
            {
                if (Interlocked.Increment(ref initialParallelHits) >= 2)
                {
                    statusAndRequestsDispatched.TrySetResult();
                }

                if (statusAndRequestsDispatched.Task.IsCompleted && Interlocked.Increment(ref switchParallelHits) >= 3)
                {
                    allFourDispatchedForUnitSwitch.TrySetResult();
                }

                return StubHttpMessageHandler.JsonResponse("""
                    {"requests":[{"id":7,"kind":"card","status":"open","note":"Need spare card"}]}
                    """);
            }

            if (path == "/api/portal/gates/5550100/activity")
            {
                if (query.Contains("code=202", StringComparison.Ordinal))
                {
                    if (Interlocked.Increment(ref switchParallelHits) >= 3)
                    {
                        allFourDispatchedForUnitSwitch.TrySetResult();
                    }

                    return StubHttpMessageHandler.JsonResponse("""
                        {"showSnapshots":true,"rows":[{"ts":200,"type":"Cards","access":"Admit","number":"9002"}]}
                        """);
                }

                return StubHttpMessageHandler.JsonResponse("""
                    {"showSnapshots":true,"rows":[{"ts":100,"type":"Cards","access":"Admit","number":"9001"}]}
                    """);
            }

            return StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound);
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        using var vm = new ResidentPortalViewModel(api, new GateSseClient(httpClient, store));

        // Initial load: status + requests start in parallel with me; activity follows once unit code is known.
        await vm.LoadAsync("5550100");
        Assert.NotNull(vm.Me);
        Assert.Equal("101", vm.Me.Unit.DirectoryCode);
        Assert.Equal("101", vm.SelectedUnitCode);
        Assert.NotNull(vm.Status);
        Assert.True(vm.Status.Available);
        Assert.Equal(5, vm.Status.CooldownSeconds);
        Assert.Single(vm.Activity);
        Assert.Equal("9001", vm.Activity[0].Number);
        Assert.Single(vm.Requests);
        Assert.Equal(7, vm.Requests[0].Id);
        Assert.True(vm.ShowSnapshots);

        // Repeated LoadAsync for the same gate hits cache without new HTTP requests.
        var countAfterInitial = stub.Requests.Count;
        await vm.LoadAsync("5550100");
        Assert.Equal(countAfterInitial, stub.Requests.Count);

        // Reset switch counter accurately before SelectUnitAsync("202") so all 3 companions must fire alongside me.
        Volatile.Write(ref switchParallelHits, 0);
        await vm.SelectUnitAsync("202");
        Assert.Equal("202", vm.Me.Unit.DirectoryCode);
        Assert.Single(vm.Activity);
        Assert.Equal("9002", vm.Activity[0].Number);
        Assert.Single(vm.Requests);
    }

    [Fact]
    public async Task InsightsViewModel_UnknownCardMatching_ResolvesTxSnapshotsAndTimestamps()
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: "tok-1"));
        var stub = new StubHttpMessageHandler(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/gates/5550100/audit" => StubHttpMessageHandler.JsonResponse("""
                {
                  "days": 30,
                  "unknownCards": [
                    { "cardNumber": " 11111 ", "attempts": 3, "lastSeen": "2026-11-29T10:00:00Z" },
                    { "cardNumber": "22222", "attempts": 2, "lastSeen": "2026-11-29T11:00:00Z" },
                    { "cardNumber": "33333", "attempts": 1, "lastSeen": "2026-11-29T12:15:00Z" },
                    { "cardNumber": "44444", "attempts": 4, "lastSeen": "2026-11-29T12:15:00Z" },
                    { "cardNumber": "55555", "attempts": 1, "lastSeen": "not-a-timestamp" }
                  ]
                }
                """),
            "/api/gates/5550100/data" => StubHttpMessageHandler.JsonResponse("""
                {
                  "transactions": {
                    "rows": [
                      { "number": "11111", "minute": "20261129-1000", "snapshotFiles": ["cam1.jpg"], "camera": true },
                      { "number": "11111", "minute": "20261129-0900", "snapshotFiles": ["older.jpg"], "camera": true },
                      { "number": "22222", "minute": "20261129-1100", "camera": true }
                    ]
                  }
                }
                """),
            "/api/gates/5550100/snapshots" => StubHttpMessageHandler.JsonResponse("""
                {
                  "snapshots": {
                    "20261129-1000": { "files": ["cam1.jpg"] },
                    "20261129-1215": { "files": ["utc-snap.jpg"] }
                  }
                }
                """),
            "/api/gates/5550100/portal/reports" => StubHttpMessageHandler.JsonResponse("""{"reports":[]}"""),
            "/api/gates/5550100/portal/requests" => StubHttpMessageHandler.JsonResponse("""{"requests":[]}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var vm = new InsightsViewModel(api);

        await vm.LoadAsync("5550100", 30);

        Assert.Equal(5, vm.UnknownCardItems.Count);

        // Card 11111 matches the first transaction (not the older duplicate) with trimmed lookup.
        var c1 = vm.UnknownCardItems[0];
        Assert.Equal("20261129-1000", c1.LastMinute);
        Assert.True(c1.HasSnapshot);
        Assert.Equal(["cam1.jpg"], c1.SnapshotFiles);

        // Card 22222 matches tx with camera=true even without snapshots map entry.
        var c2 = vm.UnknownCardItems[1];
        Assert.Equal("20261129-1100", c2.LastMinute);
        Assert.True(c2.HasSnapshot);

        // Cards 33333 and 44444 share the same LastSeen timestamp and resolve from UTC snapshots map.
        var c3 = vm.UnknownCardItems[2];
        var c4 = vm.UnknownCardItems[3];
        Assert.Equal("20261129-1215", c3.LastMinute);
        Assert.True(c3.HasSnapshot);
        Assert.Equal(["utc-snap.jpg"], c3.SnapshotFiles);
        Assert.Equal("20261129-1215", c4.LastMinute);
        Assert.True(c4.HasSnapshot);
        Assert.Equal(["utc-snap.jpg"], c4.SnapshotFiles);

        // Card 55555 has no tx match and unparseable timestamp -> empty minute, no snapshot.
        var c5 = vm.UnknownCardItems[4];
        Assert.Equal(string.Empty, c5.LastMinute);
        Assert.False(c5.HasSnapshot);
        Assert.Empty(c5.SnapshotFiles);
    }

    [Fact]
    public async Task ViewModelSyncHelper_SafeReplace_SkipsCollectionChangedWhenIdentical()
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: "tok-1"));
        var groupName = "Facility";
        var stub = new StubHttpMessageHandler(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/gates/5550100/settings" => StubHttpMessageHandler.JsonResponse(
                $$"""{"fields":[{"key":"talkTime","label":"Talk Time","group":"{{groupName}}","value":"01:00","gateValue":"01:00"}]}"""),
            "/api/gates/5550100/prefs" => StubHttpMessageHandler.JsonResponse("""{"displayMode":8}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var vm = new BoardSettingsViewModel(api);

        await vm.LoadAsync("5550100");
        Assert.Equal(["Facility"], vm.Groups);

        var groupChangeEvents = 0;
        vm.Groups.CollectionChanged += (_, _) => groupChangeEvents++;

        // Refreshing with identical groups must not emit Clear/Add notifications.
        await vm.RefreshAsync();
        Assert.Equal(0, groupChangeEvents);

        // Refreshing with a changed group must update and emit CollectionChanged.
        groupName = "Security";
        await vm.RefreshAsync();
        Assert.True(groupChangeEvents > 0);
        Assert.Equal(["Security"], vm.Groups);
    }

    [Fact]
    public async Task AppShellViewModel_CachedGateSummary_EntersScreenImmediatelyAndUpdatesAfterBackgroundValidation()
    {
        // Staff cached startup
        var staffStore = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "token-staff",
            LastGatePhone: "5550100",
            CachedUserEmail: "admin@example.com",
            CachedUserName: "admin",
            CachedUserIsResidentOnly: false,
            CachedUserHasPortalUnit: true,
            CachedGateName: "Cached North",
            CachedGateSiteName: "Cached North",
            CachedGateRole: "admin",
            CachedGatePortalOnly: false));

        var staffSessionStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStaffSession = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var staffStub = new StubHttpMessageHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/session")
            {
                staffSessionStarted.TrySetResult();
                await releaseStaffSession.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                return StubHttpMessageHandler.JsonResponse("""
                    {
                      "loggedIn": true,
                      "user": "admin",
                      "email": "admin@example.com",
                      "isResidentOnly": false,
                      "hasPortalUnit": true,
                      "gate": { "phoneNumber": "5550100", "siteName": "North Gate Live", "role": "admin" }
                    }
                    """);
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });

        using var staffAuth = new DoorkingAuthHandler(staffStore, staffStub);
        using var staffHttp = new HttpClient(staffAuth);
        var staffApi = new DoorkingApiClient(staffHttp, staffStore);
        using var staffShell = new AppShellViewModel(staffApi, staffStore, staffAuth);

        await staffShell.InitializeAsync();
        await staffSessionStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Immediately rendered from cached summary while /api/session is still in flight
        Assert.Equal(AppScreen.StaffConsole, staffShell.CurrentScreen);
        Assert.False(staffShell.IsBusy);
        Assert.Equal("5550100", staffShell.ActiveGate?.PhoneNumber);
        Assert.Equal("Cached North", staffShell.ActiveGate?.SiteName);
        Assert.NotNull(staffShell.BackgroundValidationTask);
        Assert.False(staffShell.BackgroundValidationTask.IsCompleted);

        releaseStaffSession.TrySetResult();
        await staffShell.BackgroundValidationTask;

        Assert.Equal(AppScreen.StaffConsole, staffShell.CurrentScreen);
        Assert.Equal("North Gate Live", staffShell.ActiveGate?.SiteName);
        Assert.Equal("North Gate Live", staffStore.Current.CachedGateSiteName);

        // Resident cached startup
        var residentStore = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "token-resident",
            LastGatePhone: "5550200",
            CachedUserEmail: "res@example.com",
            CachedUserName: "unit101",
            CachedUserIsResidentOnly: true,
            CachedUserHasPortalUnit: true,
            CachedGateName: "Cached South",
            CachedGateSiteName: "Cached South",
            CachedGateRole: "resident",
            CachedGatePortalOnly: true));

        var releaseResidentSession = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var residentStub = new StubHttpMessageHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/session")
            {
                await releaseResidentSession.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                return StubHttpMessageHandler.JsonResponse("""
                    {
                      "loggedIn": true,
                      "user": "unit101",
                      "email": "res@example.com",
                      "isResidentOnly": true,
                      "hasPortalUnit": true,
                      "gate": { "phoneNumber": "5550200", "siteName": "South Gate Live", "role": "resident" }
                    }
                    """);
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });

        using var residentAuth = new DoorkingAuthHandler(residentStore, residentStub);
        using var residentHttp = new HttpClient(residentAuth);
        var residentApi = new DoorkingApiClient(residentHttp, residentStore);
        using var residentShell = new AppShellViewModel(residentApi, residentStore, residentAuth);

        await residentShell.InitializeAsync();
        Assert.Equal(AppScreen.ResidentPortal, residentShell.CurrentScreen);
        Assert.Equal("Cached South", residentShell.ActiveGate?.SiteName);
        Assert.NotNull(residentShell.BackgroundValidationTask);

        releaseResidentSession.TrySetResult();
        await residentShell.BackgroundValidationTask;

        Assert.Equal(AppScreen.ResidentPortal, residentShell.CurrentScreen);
        Assert.Equal("South Gate Live", residentShell.ActiveGate?.SiteName);
    }

    [Fact]
    public async Task AppShellViewModel_CachedGateSummary_RollsBackToSignInOnBackgroundUnauthorized()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "expired-token",
            LastGatePhone: "5550100",
            CachedUserName: "admin",
            CachedGateSiteName: "North Gate",
            CachedGateRole: "admin"));

        var releaseSession = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stub = new StubHttpMessageHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/session")
            {
                await releaseSession.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                return StubHttpMessageHandler.JsonResponse("""{"error":"Unauthorized"}""", HttpStatusCode.Unauthorized);
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        using var shell = new AppShellViewModel(api, store, authHandler);

        await shell.InitializeAsync();
        Assert.Equal(AppScreen.StaffConsole, shell.CurrentScreen);
        Assert.NotNull(shell.ActiveGate);
        Assert.NotNull(shell.BackgroundValidationTask);

        releaseSession.TrySetResult();
        await shell.BackgroundValidationTask;

        Assert.Equal(AppScreen.SignIn, shell.CurrentScreen);
        Assert.Null(shell.ActiveGate);
        Assert.Null(shell.Session);
        Assert.False(store.Current.HasToken);
        Assert.Null(store.Current.CachedGateRole);
    }

    [Fact]
    public async Task AppShellViewModel_WindowsHelloEnabled_DoesNotPrematurelyEnterCachedGate()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "hello-token",
            LastGatePhone: "5550100",
            WindowsHelloLockEnabled: true,
            CachedUserName: "admin",
            CachedGateSiteName: "North Gate",
            CachedGateRole: "admin"));

        var sessionStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSession = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var stub = new StubHttpMessageHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/session")
            {
                sessionStarted.TrySetResult();
                await releaseSession.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                return StubHttpMessageHandler.JsonResponse("""
                    {
                      "loggedIn": true,
                      "user": "admin",
                      "gate": { "phoneNumber": "5550100", "siteName": "North Gate", "role": "admin" }
                    }
                    """);
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        using var shell = new AppShellViewModel(api, store, authHandler);

        var initTask = shell.InitializeAsync();
        await sessionStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(initTask.IsCompleted);
        Assert.Equal(AppScreen.Loading, shell.CurrentScreen);
        Assert.Null(shell.ActiveGate);
        Assert.Null(shell.BackgroundValidationTask);

        releaseSession.TrySetResult();
        await initTask;

        Assert.Equal(AppScreen.StaffConsole, shell.CurrentScreen);
        Assert.Equal("5550100", shell.ActiveGate?.PhoneNumber);
    }

    [Fact]
    public async Task AppShellViewModel_ManualSignOut_InvalidatesInFlightBackgroundValidation()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "active-token",
            LastGatePhone: "5550100",
            CachedUserName: "admin",
            CachedGateSiteName: "North Gate",
            CachedGateRole: "admin"));

        var sessionStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSession = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var stub = new StubHttpMessageHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/api/session")
            {
                sessionStarted.TrySetResult();
                await releaseSession.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                return StubHttpMessageHandler.JsonResponse("""
                    {
                      "loggedIn": true,
                      "user": "admin",
                      "gate": { "phoneNumber": "5550100", "siteName": "North Gate", "role": "admin" }
                    }
                    """);
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        using var shell = new AppShellViewModel(api, store, authHandler);

        await shell.InitializeAsync();
        await sessionStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var validationTask = shell.BackgroundValidationTask;
        Assert.NotNull(validationTask);
        Assert.Equal(AppScreen.StaffConsole, shell.CurrentScreen);

        // User signs out while background validation is still in flight
        await shell.SignOutAsync();
        Assert.Equal(AppScreen.SignIn, shell.CurrentScreen);
        Assert.Null(shell.ActiveGate);
        Assert.Null(shell.Session);
        Assert.Null(store.Current.CachedGateRole);

        // Now let the stale /api/session response complete; it must NOT overwrite SignIn
        releaseSession.TrySetResult();
        await validationTask;

        Assert.Equal(AppScreen.SignIn, shell.CurrentScreen);
        Assert.Null(shell.ActiveGate);
        Assert.Null(shell.Session);
    }

    [Fact]
    public async Task AppShellViewModel_FreshInstallDefaultsServerUrlAndPreservesSavedUrl()
    {
        // Fresh install: no saved ServerUrl -> starts empty (DoorkingDefaults.DefaultServerUrl)
        var freshStore = new InMemorySessionStore(new SessionState());
        var freshStub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""));
        using var freshAuth = new DoorkingAuthHandler(freshStore, freshStub);
        using var freshHttp = new HttpClient(freshAuth);
        var freshApi = new DoorkingApiClient(freshHttp, freshStore);
        using var freshShell = new AppShellViewModel(freshApi, freshStore, freshAuth);

        var signInBeforeInit = new SignInViewModel(freshApi, freshStore);
        Assert.Equal(DoorkingDefaults.DefaultServerUrl, signInBeforeInit.ServerUrl);

        await freshShell.InitializeAsync();
        Assert.Equal(AppScreen.SignIn, freshShell.CurrentScreen);
        Assert.Equal(DoorkingDefaults.DefaultServerUrl, freshStore.Current.ServerUrl);
        Assert.Empty(freshStub.Requests);

        var signInAfterInit = new SignInViewModel(freshApi, freshStore);
        Assert.Equal(DoorkingDefaults.DefaultServerUrl, signInAfterInit.ServerUrl);

        // Existing saved ServerUrl must be preserved untouched
        const string savedUrl = "https://gate.example-condos.test";
        var savedStore = new InMemorySessionStore(new SessionState(ServerUrl: savedUrl));
        var savedStub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""));
        using var savedAuth = new DoorkingAuthHandler(savedStore, savedStub);
        using var savedHttp = new HttpClient(savedAuth);
        var savedApi = new DoorkingApiClient(savedHttp, savedStore);
        using var savedShell = new AppShellViewModel(savedApi, savedStore, savedAuth);

        await savedShell.InitializeAsync();
        Assert.Equal(AppScreen.SignIn, savedShell.CurrentScreen);
        Assert.Equal(savedUrl, savedStore.Current.ServerUrl);

        var savedSignIn = new SignInViewModel(savedApi, savedStore);
        Assert.Equal(savedUrl, savedSignIn.ServerUrl);

        // Corrupted state with empty ServerUrl and orphaned token must never send token to DefaultServerUrl
        var orphanStore = new InMemorySessionStore(new SessionState(ServerUrl: "", Token: "orphaned-token"));
        var orphanStub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""));
        using var orphanAuth = new DoorkingAuthHandler(orphanStore, orphanStub);
        using var orphanHttp = new HttpClient(orphanAuth);
        var orphanApi = new DoorkingApiClient(orphanHttp, orphanStore);
        using var orphanShell = new AppShellViewModel(orphanApi, orphanStore, orphanAuth);

        await orphanShell.InitializeAsync();
        Assert.Equal(AppScreen.SignIn, orphanShell.CurrentScreen);
        Assert.Equal(DoorkingDefaults.DefaultServerUrl, orphanStore.Current.ServerUrl);
        Assert.False(orphanStore.Current.HasToken);
        Assert.Empty(orphanStub.Requests);
    }

    [Fact]
    public void PrivacyPolicyUri_UsesHttpsServerUrlOrFallsBackToDefault()
    {
        var store = new InMemorySessionStore(new SessionState());
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""));
        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        using var shell = new AppShellViewModel(api, store, authHandler);
        var accountVm = new AccountSettingsViewModel(api, store);

        Assert.Equal(new Uri(DoorkingDefaults.DefaultPrivacyPolicyUrl), shell.GetPrivacyPolicyUri());
        Assert.Equal(new Uri(DoorkingDefaults.DefaultPrivacyPolicyUrl), shell.GetPrivacyPolicyUri(""));
        Assert.Equal(new Uri(DoorkingDefaults.DefaultPrivacyPolicyUrl), shell.GetPrivacyPolicyUri("not a url"));
        Assert.Equal(new Uri(DoorkingDefaults.DefaultPrivacyPolicyUrl), shell.GetPrivacyPolicyUri("http://gate.example.com"));
        Assert.Equal(new Uri(DoorkingDefaults.DefaultPrivacyPolicyUrl), shell.GetPrivacyPolicyUri("https://user:pass@gate.example.com"));
        Assert.Equal(new Uri(DoorkingDefaults.DefaultPrivacyPolicyUrl), accountVm.GetPrivacyPolicyUri());

        Assert.Equal(
            new Uri("https://gate.example.com/privacy"),
            shell.GetPrivacyPolicyUri("https://gate.example.com"));
        Assert.Equal(
            new Uri("https://gate.example.com:8443/privacy"),
            shell.GetPrivacyPolicyUri("https://gate.example.com:8443/"));

        var savedStore = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.custom.example"));
        var savedAccountVm = new AccountSettingsViewModel(api, savedStore);
        Assert.Equal(new Uri("https://gate.custom.example/privacy"), savedAccountVm.GetPrivacyPolicyUri());
    }

    [Fact]
    public async Task AppShellViewModel_HandleDeepLinkConfigure_SignedOutSetsServerAndNotifies()
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: DoorkingDefaults.DefaultServerUrl));
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""));
        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        using var shell = new AppShellViewModel(api, store, authHandler);
        var signInVm = new SignInViewModel(api, store)
        {
            IsInviteMode = true,
            InviteToken = "stale-token",
        };

        var confirmCalled = false;
        shell.ConfirmServerSwitchAsync = (_, _) =>
        {
            confirmCalled = true;
            return Task.FromResult(true);
        };

        string? configuredEventUrl = null;
        shell.ServerConfigured += (_, url) =>
        {
            configuredEventUrl = url;
            signInVm.ApplyConfiguredServer(url);
        };

        await shell.HandleDeepLinkAsync(new Uri(
            "doorking://configure?server=https%3A%2F%2Fgate.new.example.com%2Fsub&gate=North-Entry"));

        Assert.False(confirmCalled);
        Assert.Equal(AppScreen.SignIn, shell.CurrentScreen);
        Assert.Equal("https://gate.new.example.com", store.Current.ServerUrl);
        Assert.Equal("https://gate.new.example.com", shell.PendingServerUrl);
        Assert.Equal("north-entry", shell.PendingGateSlug);
        Assert.Equal("https://gate.new.example.com", configuredEventUrl);
        Assert.Equal("https://gate.new.example.com", signInVm.ServerUrl);
        Assert.False(signInVm.IsInviteMode);
        Assert.Null(shell.ErrorMessage);
    }

    [Fact]
    public async Task AppShellViewModel_HandleDeepLinkConfigure_SignedInSameOriginIsBenignNoOp()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "active-session-token"));

        var stub = new StubHttpMessageHandler(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/session" => StubHttpMessageHandler.JsonResponse("""
                {
                  "loggedIn": true,
                  "user": "admin",
                  "gate": { "phoneNumber": "5550100", "siteName": "North Gate", "role": "admin" }
                }
                """),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        using var shell = new AppShellViewModel(api, store, authHandler);

        await shell.InitializeAsync();
        Assert.Equal(AppScreen.StaffConsole, shell.CurrentScreen);

        var confirmCalled = false;
        shell.ConfirmServerSwitchAsync = (_, _) =>
        {
            confirmCalled = true;
            return Task.FromResult(true);
        };

        string? receivedNotice = null;
        shell.StatusNoticeReceived += (_, notice) => receivedNotice = notice;

        var requestsBefore = stub.Requests.Count;
        await shell.HandleDeepLinkAsync(new Uri(
            "doorking://configure?server=https%3A%2F%2FGATE.EXAMPLE.COM%3A443%2F&gate=north"));

        Assert.False(confirmCalled);
        Assert.Equal(requestsBefore, stub.Requests.Count);
        Assert.Equal(AppScreen.StaffConsole, shell.CurrentScreen);
        Assert.True(store.Current.HasToken);
        Assert.Equal("5550100", shell.ActiveGate?.PhoneNumber);
        Assert.Null(shell.PendingServerUrl);
        Assert.Null(shell.PendingGateSlug);
        Assert.Contains("gate.example.com", shell.StatusNotice);
        Assert.Equal(shell.StatusNotice, receivedNotice);
    }

    [Fact]
    public async Task AppShellViewModel_HandleDeepLinkConfigure_SignedInDifferentOriginRequiresConfirmation()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.old.example.com",
            Token: "active-session-token"));

        var logoutHosts = new List<string>();
        var stub = new StubHttpMessageHandler(req =>
        {
            if (req.Method == HttpMethod.Delete && req.RequestUri!.AbsolutePath == "/api/session")
            {
                logoutHosts.Add(req.RequestUri.Host);
                return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
            }

            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/api/session")
            {
                return StubHttpMessageHandler.JsonResponse("""
                    {
                      "loggedIn": true,
                      "user": "admin",
                      "gate": { "phoneNumber": "5550100", "siteName": "Old Gate", "role": "admin" }
                    }
                    """);
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        using var shell = new AppShellViewModel(api, store, authHandler);

        await shell.InitializeAsync();
        Assert.Equal(AppScreen.StaffConsole, shell.CurrentScreen);

        var targetUri = new Uri(
            "doorking://configure?server=https%3A%2F%2Fgate.new.example.com%3A8443&gate=East-Entry");

        // Unassigned confirmation callback defaults to false (does not sign out)
        await shell.HandleDeepLinkAsync(targetUri);
        Assert.Equal(AppScreen.StaffConsole, shell.CurrentScreen);
        Assert.Equal("https://gate.old.example.com", store.Current.ServerUrl);
        Assert.True(store.Current.HasToken);
        Assert.Empty(logoutHosts);

        // Explicitly cancelled by user
        (string Current, string New)? cancelArgs = null;
        shell.ConfirmServerSwitchAsync = (currentHost, newHost) =>
        {
            cancelArgs = (currentHost, newHost);
            return Task.FromResult(false);
        };

        await shell.HandleDeepLinkAsync(targetUri);
        Assert.Equal(("gate.old.example.com", "gate.new.example.com:8443"), cancelArgs);
        Assert.Equal(AppScreen.StaffConsole, shell.CurrentScreen);
        Assert.Equal("https://gate.old.example.com", store.Current.ServerUrl);
        Assert.True(store.Current.HasToken);
        Assert.Null(shell.PendingServerUrl);
        Assert.Empty(logoutHosts);

        // Confirmed by user -> signs out of old server, switches to new server, navigates to SignIn
        (string Current, string New)? confirmArgs = null;
        shell.ConfirmServerSwitchAsync = (currentHost, newHost) =>
        {
            confirmArgs = (currentHost, newHost);
            return Task.FromResult(true);
        };

        string? configuredUrl = null;
        shell.ServerConfigured += (_, url) => configuredUrl = url;

        await shell.HandleDeepLinkAsync(targetUri);

        Assert.Equal(("gate.old.example.com", "gate.new.example.com:8443"), confirmArgs);
        Assert.Equal(["gate.old.example.com"], logoutHosts);
        Assert.False(store.Current.HasToken);
        Assert.Equal("https://gate.new.example.com:8443", store.Current.ServerUrl);
        Assert.Null(shell.Session);
        Assert.Null(shell.ActiveGate);
        Assert.Equal(AppScreen.SignIn, shell.CurrentScreen);
        Assert.Equal("https://gate.new.example.com:8443", shell.PendingServerUrl);
        Assert.Equal("east-entry", shell.PendingGateSlug);
        Assert.Equal("https://gate.new.example.com:8443", configuredUrl);
    }

    [Fact]
    public async Task AppShellViewModel_HandleDeepLinkInvite_SignedInDifferentOriginRequiresConfirmation()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.old.example.com",
            Token: "active-session-token"));

        var logoutHosts = new List<string>();
        var stub = new StubHttpMessageHandler(req =>
        {
            if (req.Method == HttpMethod.Delete && req.RequestUri!.AbsolutePath == "/api/session")
            {
                logoutHosts.Add(req.RequestUri.Host);
                return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
            }

            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/api/session")
            {
                return StubHttpMessageHandler.JsonResponse("""
                    {
                      "loggedIn": true,
                      "user": "admin",
                      "gate": { "phoneNumber": "5550100", "siteName": "Old Gate", "role": "admin" }
                    }
                    """);
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        using var shell = new AppShellViewModel(api, store, authHandler);

        await shell.InitializeAsync();
        Assert.Equal(AppScreen.StaffConsole, shell.CurrentScreen);

        var inviteUri = new Uri(
            "doorking://invite?server=https%3A%2F%2Fgate.other.example.com&token=InviteToken_0123456789");

        // Unassigned callback -> cancelled safely
        await shell.HandleDeepLinkAsync(inviteUri);
        Assert.Equal(AppScreen.StaffConsole, shell.CurrentScreen);
        Assert.True(store.Current.HasToken);
        Assert.Null(shell.PendingInviteToken);

        // Confirmed -> signs out of old server and applies pending invite
        (string Current, string New)? confirmArgs = null;
        shell.ConfirmServerSwitchAsync = (currentHost, newHost) =>
        {
            confirmArgs = (currentHost, newHost);
            return Task.FromResult(true);
        };

        await shell.HandleDeepLinkAsync(inviteUri);

        Assert.Equal(("gate.old.example.com", "gate.other.example.com"), confirmArgs);
        Assert.Equal(["gate.old.example.com"], logoutHosts);
        Assert.False(store.Current.HasToken);
        Assert.Null(shell.Session);
        Assert.Null(shell.ActiveGate);
        Assert.Equal(AppScreen.SignIn, shell.CurrentScreen);
        Assert.Equal("https://gate.other.example.com", store.Current.ServerUrl);
        Assert.Equal("https://gate.other.example.com", shell.PendingInviteServerUrl);
        Assert.Equal("InviteToken_0123456789", shell.PendingInviteToken);
    }

    [Fact]
    public async Task SignInAndAppShell_SingleGateAndPendingSlugBranding_ForwardedAndClearedOnSignIn()
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com"));
        var stub = new StubHttpMessageHandler(req =>
        {
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/api/session")
            {
                if (req.RequestUri.Query == "?gate=oakwood")
                {
                    return StubHttpMessageHandler.JsonResponse("""
                        {
                          "loggedIn": false,
                          "branding": {
                            "siteName": "Oakwood Estates",
                            "logoUrl": "/api/branding/0123456789abcdef0123456789abcdef",
                            "logoMode": "replace_name",
                            "slug": "oakwood"
                          }
                        }
                        """);
                }

                return StubHttpMessageHandler.JsonResponse("""
                    {
                      "loggedIn": false,
                      "branding": {
                        "siteName": "Default Gate",
                        "logoUrl": "/api/branding/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                        "logoMode": "with_name",
                        "slug": null
                      }
                    }
                    """);
            }

            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/api/sso/providers")
            {
                return StubHttpMessageHandler.JsonResponse("""{"providers":[],"passwordAllowed":true}""");
            }

            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/api/auth/lookup")
            {
                throw new InvalidOperationException("LookupAuthAsync should not be called when session branding is present.");
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        using var shell = new AppShellViewModel(api, store, authHandler);
        var signIn = new SignInViewModel(api, store);

        // Deep link configures server + gate slug before sign-in
        await shell.HandleDeepLinkAsync(new Uri("doorking://configure?server=https%3A%2F%2Fgate.example.com&gate=oakwood"));
        Assert.Equal("oakwood", shell.PendingGateSlug);

        // AppShell probe forwards ?gate=oakwood
        var probe = await shell.ProbeServerAsync("https://gate.example.com");
        Assert.Equal("Oakwood Estates", probe.Branding?.SiteName);
        Assert.Contains(stub.Requests, r => r.RequestUri!.AbsolutePath == "/api/session" && r.RequestUri.Query == "?gate=oakwood");

        // SignInViewModel reflects replace_name branding and ignores lookup when session branding is set
        signIn.ServerUrl = "https://gate.example.com";
        await signIn.LoadServerInfoAsync(shell.PendingGateSlug);
        Assert.Equal("Oakwood Estates", signIn.BrandingTitle);
        Assert.True(signIn.ShowBrandingLogo);
        Assert.False(signIn.ShowBrandText);
        Assert.Equal(
            new Uri("https://gate.example.com/api/branding/0123456789abcdef0123456789abcdef"),
            signIn.BrandingLogoUri);

        // Lookup is skipped when session branding is already active
        await signIn.LookupBrandingAsync("user@example.com");
        Assert.DoesNotContain(stub.Requests, r => r.RequestUri!.AbsolutePath == "/api/auth/lookup");

        // Completing sign-in clears PendingGateSlug
        await shell.ApplySessionAsync(new SessionResponse
        {
            LoggedIn = true,
            User = "admin",
            Gate = new GateInfoDto(
                phoneNumber: "5550100",
                siteName: "Oakwood Estates",
                addedAt: "",
                role: "admin",
                logoUrl: "/api/branding/0123456789abcdef0123456789abcdef",
                logoMode: "replace_name",
                logoSlug: "oakwood"),
        });

        Assert.Null(shell.PendingGateSlug);
        Assert.Equal(
            new Uri("https://gate.example.com/api/branding/0123456789abcdef0123456789abcdef"),
            shell.ActiveGateLogoUri);
        Assert.True(shell.ShowActiveGateLogo);
        Assert.False(shell.ShowActiveGateSiteName);
    }

    [Fact]
    public async Task SignInViewModel_LookupBrandingAsync_MultiGateCancelsStaleAndSwallowsErrors()
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com"));
        var firstLookupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstLookup = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var stub = new StubHttpMessageHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/api/session")
            {
                return StubHttpMessageHandler.JsonResponse("""{"loggedIn":false,"branding":null}""");
            }

            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/api/sso/providers")
            {
                return StubHttpMessageHandler.JsonResponse("""{"providers":[],"passwordAllowed":true}""");
            }

            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/api/auth/lookup")
            {
                var body = req.Content is null ? "" : await req.Content.ReadAsStringAsync(ct);
                if (body.Contains("slow@example.com"))
                {
                    firstLookupStarted.TrySetResult();
                    using var reg = ct.Register(() => releaseFirstLookup.TrySetCanceled(ct));
                    await releaseFirstLookup.Task;
                    return StubHttpMessageHandler.JsonResponse("""
                        {
                          "branding": {
                            "siteName": "Stale Slow Gate",
                            "logoUrl": "/api/branding/11111111111111111111111111111111",
                            "logoMode": "with_name"
                          },
                          "providers": []
                        }
                        """);
                }

                if (body.Contains("fast@example.com"))
                {
                    return StubHttpMessageHandler.JsonResponse("""
                        {
                          "branding": {
                            "siteName": "Fast Gate",
                            "logoUrl": "/api/branding/22222222222222222222222222222222",
                            "logoMode": "with_name",
                            "slug": "fast"
                          },
                          "providers": []
                        }
                        """);
                }

                if (body.Contains("boom@example.com"))
                {
                    return StubHttpMessageHandler.JsonResponse("""{"error":"Server exploded"}""", HttpStatusCode.InternalServerError);
                }
            }

            return StubHttpMessageHandler.JsonResponse("""{"branding":null,"providers":[]}""");
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        var signIn = new SignInViewModel(api, store) { ServerUrl = "https://gate.example.com" };

        await signIn.LoadServerInfoAsync();
        Assert.False(signIn.HasSessionBranding);
        Assert.False(signIn.ShowBrandingLogo);
        Assert.True(signIn.ShowBrandText);
        Assert.Equal("DoorKing Gate Manager", signIn.BrandingTitle);

        // Start a slow lookup, then supersede it with a fast lookup
        var slowTask = signIn.LookupBrandingAsync("slow@example.com");
        await firstLookupStarted.Task;

        var fastTask = signIn.LookupBrandingAsync("fast@example.com");
        await Task.WhenAll(slowTask, fastTask);

        Assert.Equal("Fast Gate", signIn.BrandingTitle);
        Assert.True(signIn.ShowBrandingLogo);
        Assert.True(signIn.ShowBrandText);
        Assert.Equal(
            new Uri("https://gate.example.com/api/branding/22222222222222222222222222222222"),
            signIn.BrandingLogoUri);

        // Error in lookup never throws and never surfaces ErrorMessage
        await signIn.LookupBrandingAsync("boom@example.com");
        Assert.Null(signIn.ErrorMessage);

        // Clearing identifier resets dynamic branding
        await signIn.LookupBrandingAsync("   ");
        Assert.Null(signIn.ActiveBranding);
        Assert.False(signIn.ShowBrandingLogo);
        Assert.Equal("DoorKing Gate Manager", signIn.BrandingTitle);
    }

    [Fact]
    public async Task SystemSettingsViewModel_BrandingUploadSaveAndDelete_ValidateAndRaiseBrandingChanged()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "admin-token"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("PUT", "/api/gates/5550100/logo") => StubHttpMessageHandler.JsonResponse("""
                {
                  "ok": true,
                  "logoUrl": "/api/branding/abcdef0123456789abcdef0123456789",
                  "logoMode": "with_name",
                  "logoSlug": "oakwood"
                }
                """),
            ("PUT", "/api/gates/5550100/logo/settings") => StubHttpMessageHandler.JsonResponse("""
                {
                  "ok": true,
                  "logoUrl": "/api/branding/abcdef0123456789abcdef0123456789",
                  "logoMode": "replace_name",
                  "logoSlug": "oakwood-estates"
                }
                """),
            ("DELETE", "/api/gates/5550100/logo") => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks) { GatePhone = "5550100" };

        var events = new List<GateBrandingChangedEventArgs>();
        vm.BrandingChanged += (_, args) => events.Add(args);

        // Reject oversized upload locally without sending network request
        var oversized = new byte[SystemSettingsViewModel.MaxLogoBytes + 1];
        Assert.False(await vm.UploadLogoAsync(oversized, "image/png"));
        Assert.Contains("512 KB", vm.LogoErrorMessage);
        Assert.Empty(stub.Requests);

        // Reject invalid slug locally without sending network request
        vm.LogoSlug = "Bad_Slug!";
        Assert.False(await vm.SaveLogoSettingsAsync());
        Assert.Contains("lowercase letters", vm.LogoErrorMessage);
        Assert.Empty(stub.Requests);

        // Valid upload succeeds and raises BrandingChanged
        vm.LogoSlug = "oakwood";
        vm.ReplaceGateName = false;
        Assert.True(await vm.UploadLogoAsync([1, 2, 3, 4], "image/png"));
        Assert.True(vm.HasLogo);
        Assert.Equal("/api/branding/abcdef0123456789abcdef0123456789", vm.LogoUrl);
        Assert.Equal(
            new Uri("https://gate.example.com/api/branding/abcdef0123456789abcdef0123456789"),
            vm.LogoUri);
        Assert.Equal("with_name", vm.LogoMode);
        Assert.False(vm.ReplaceGateName);
        Assert.Equal("oakwood", vm.LogoSlug);
        Assert.Single(events);
        Assert.Equal("5550100", events[0].GatePhone);

        // Valid settings update succeeds and raises BrandingChanged
        vm.ReplaceGateName = true;
        vm.LogoSlug = "oakwood-estates";
        Assert.True(await vm.SaveLogoSettingsAsync());
        Assert.Equal("replace_name", vm.LogoMode);
        Assert.True(vm.ReplaceGateName);
        Assert.Equal("oakwood-estates", vm.LogoSlug);
        Assert.Equal(2, events.Count);
        Assert.Equal("replace_name", events[1].LogoMode);
        Assert.Equal("oakwood-estates", events[1].LogoSlug);

        // Delete logo clears state and raises BrandingChanged
        Assert.True(await vm.DeleteLogoAsync());
        Assert.False(vm.HasLogo);
        Assert.Null(vm.LogoUrl);
        Assert.Null(vm.LogoUri);
        Assert.Equal("with_name", vm.LogoMode);
        Assert.False(vm.ReplaceGateName);
        Assert.Equal(string.Empty, vm.LogoSlug);
        Assert.Equal(3, events.Count);
        Assert.Null(events[2].LogoUrl);
    }

    [Fact]
    public async Task ResidentPortalAndGatePicker_BrandingLogoModeAndFallbackVisibility()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "resident-token"));

        var mode = "replace_name";
        var logoUrl = "\"/api/branding/0123456789abcdef0123456789abcdef\"";
        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/portal/gates/5550100/me") => StubHttpMessageHandler.JsonResponse($$"""
                {
                  "gate": { "phoneNumber": "5550100", "siteName": "Oakwood Estates", "logoUrl": {{logoUrl}}, "logoMode": "{{mode}}" },
                  "unit": { "directoryCode": "101", "name": "Jane Doe", "cards": [] },
                  "units": [{ "directoryCode": "101", "name": "Jane Doe" }],
                  "portal": { "buzzRelayLabels": [] },
                  "logoUrl": {{logoUrl}},
                  "logoMode": "{{mode}}"
                }
                """),
            ("GET", "/api/portal/gates/5550100/status") => StubHttpMessageHandler.JsonResponse("""{"available":true}"""),
            ("GET", "/api/portal/gates/5550100/activity") => StubHttpMessageHandler.JsonResponse("""{"rows":[],"showSnapshots":false}"""),
            ("GET", "/api/portal/gates/5550100/requests") => StubHttpMessageHandler.JsonResponse("""{"requests":[]}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        var sseClient = new GateSseClient(httpClient, store);
        using var portal = new ResidentPortalViewModel(api, sseClient);

        // replace_name with valid logo -> ShowLogo = true, ShowSiteName = false
        await portal.LoadAsync("5550100");
        Assert.True(portal.ShowLogo);
        Assert.False(portal.ShowSiteName);
        Assert.Equal("replace_name", portal.LogoMode);
        Assert.Equal(
            new Uri("https://gate.example.com/api/branding/0123456789abcdef0123456789abcdef"),
            portal.LogoUri);

        // with_name with valid logo -> ShowLogo = true, ShowSiteName = true
        mode = "with_name";
        await portal.RefreshAsync();
        Assert.True(portal.ShowLogo);
        Assert.True(portal.ShowSiteName);

        // invalid / untrusted external logo URL even in replace_name -> falls back to showing site name!
        mode = "replace_name";
        logoUrl = "\"https://evil.example.com/logo.png\"";
        await portal.RefreshAsync();
        Assert.Null(portal.LogoUri);
        Assert.False(portal.ShowLogo);
        Assert.True(portal.ShowSiteName);

        // GatePickerItem per-gate logo & fallback visibility
        var brandedGate = new GateInfoDto(
            phoneNumber: "5550100",
            siteName: "Oakwood Estates",
            addedAt: "",
            role: "admin",
            logoUrl: "/api/branding/0123456789abcdef0123456789abcdef",
            logoMode: "replace_name");
        var plainGate = new GateInfoDto(
            phoneNumber: "5550200",
            siteName: "Plain Gate",
            addedAt: "",
            role: "viewer");

        var brandedItem = new GatePickerItem(brandedGate, "https://gate.example.com");
        var plainItem = new GatePickerItem(plainGate, "https://gate.example.com");

        Assert.Equal(
            new Uri("https://gate.example.com/api/branding/0123456789abcdef0123456789abcdef"),
            brandedItem.LogoUri);
        Assert.True(brandedItem.ShowLogo);
        Assert.False(brandedItem.ShowSiteName);
        brandedItem.MarkLogoLoadFailed();
        Assert.False(brandedItem.ShowLogo);
        Assert.True(brandedItem.ShowSiteName);

        Assert.Null(plainItem.LogoUri);
        Assert.False(plainItem.ShowLogo);
        Assert.True(plainItem.ShowSiteName);
    }

    [Fact]
    public async Task SignInViewModel_DynamicSsoDiscovery_OptionalRequiredAndResetBehavior()
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com"));
        var includeSessionProvider = true;

        var stub = new StubHttpMessageHandler(req =>
        {
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/api/session")
            {
                return StubHttpMessageHandler.JsonResponse(includeSessionProvider
                    ? """{"loggedIn":false,"sso":[{"id":"global-google","name":"Google"}]}"""
                    : """{"loggedIn":false,"sso":[]}""");
            }

            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/api/sso/providers")
            {
                return StubHttpMessageHandler.JsonResponse(includeSessionProvider
                    ? """{"providers":[{"id":"global-google","name":"Google"}],"passwordAllowed":true}"""
                    : """{"providers":[],"passwordAllowed":true}""");
            }

            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/api/auth/lookup")
            {
                var body = req.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty;
                if (body.Contains("\"optional@acme.com\"", StringComparison.Ordinal))
                {
                    return StubHttpMessageHandler.JsonResponse("""
                        {
                          "providers": [
                            { "id": "global-google", "name": "Google" },
                            { "id": "gate-okta", "name": "Acme Okta" }
                          ],
                          "ssoRequired": false
                        }
                        """);
                }

                if (body.Contains("\"required@acme.com\"", StringComparison.Ordinal))
                {
                    return StubHttpMessageHandler.JsonResponse("""
                        {
                          "providers": [
                            { "id": "gate-okta", "name": "Acme Okta" }
                          ],
                          "ssoRequired": true
                        }
                        """);
                }

                if (body.Contains("\"empty-required@acme.com\"", StringComparison.Ordinal))
                {
                    return StubHttpMessageHandler.JsonResponse("""
                        {
                          "providers": [],
                          "ssoRequired": true
                        }
                        """);
                }

                if (body.Contains("\"fail@acme.com\"", StringComparison.Ordinal))
                {
                    return StubHttpMessageHandler.JsonResponse("""{"error":"boom"}""", HttpStatusCode.InternalServerError);
                }

                return StubHttpMessageHandler.JsonResponse("""{"providers":[],"ssoRequired":false}""");
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        var vm = new SignInViewModel(api, store) { ServerUrl = "https://gate.example.com" };

        await vm.LoadServerInfoAsync();
        Assert.Single(vm.EffectiveSsoProviders);
        Assert.Equal("global-google", vm.EffectiveSsoProviders[0].Id);
        Assert.False(vm.IsSsoRequired);
        Assert.True(vm.ShowPasswordForm);

        // Optional SSO: merges & deduplicates providers, keeps password form visible
        vm.Username = "optional@acme.com";
        await vm.LookupAuthAsync(vm.Username);
        Assert.Equal(2, vm.EffectiveSsoProviders.Count);
        Assert.Contains(vm.EffectiveSsoProviders, p => p.Id == "global-google");
        Assert.Contains(vm.EffectiveSsoProviders, p => p.Id == "gate-okta");
        Assert.False(vm.IsSsoRequired);
        Assert.True(vm.ShowPasswordForm);

        // Required SSO: collapses password form and exposes discovered provider
        vm.Username = "required@acme.com";
        await vm.LookupAuthAsync(vm.Username);
        Assert.True(vm.IsSsoRequired);
        Assert.False(vm.ShowPasswordForm);
        Assert.Contains(vm.EffectiveSsoProviders, p => p.Id == "gate-okta");

        // Clearing username resets lookup providers and restores password form
        vm.Username = string.Empty;
        Assert.False(vm.IsSsoRequired);
        Assert.True(vm.ShowPasswordForm);
        Assert.Single(vm.EffectiveSsoProviders);
        Assert.Equal("global-google", vm.EffectiveSsoProviders[0].Id);

        // Lookup failure resets discovered providers & ssoRequired cleanly
        vm.Username = "required@acme.com";
        await vm.LookupAuthAsync(vm.Username);
        Assert.True(vm.IsSsoRequired);
        vm.Username = "fail@acme.com";
        await vm.LookupAuthAsync(vm.Username);
        Assert.False(vm.IsSsoRequired);
        Assert.True(vm.ShowPasswordForm);
        Assert.Single(vm.EffectiveSsoProviders);

        // Server switch resets discovered SSO state cleanly
        vm.Username = "required@acme.com";
        await vm.LookupAuthAsync(vm.Username);
        Assert.True(vm.IsSsoRequired);
        vm.ServerUrl = "https://other.example.com";
        Assert.False(vm.IsSsoRequired);
        Assert.True(vm.ShowPasswordForm);
        Assert.Empty(vm.LookupSsoProviders);

        // Safety guard: ssoRequired=true with ZERO effective providers keeps password form visible
        includeSessionProvider = false;
        vm.ServerUrl = "https://gate.example.com";
        await vm.LoadServerInfoAsync();
        Assert.Empty(vm.EffectiveSsoProviders);
        vm.Username = "empty-required@acme.com";
        await vm.LookupAuthAsync(vm.Username);
        Assert.False(vm.IsSsoRequired);
        Assert.True(vm.ShowPasswordForm);
    }

    [Fact]
    public async Task SystemSettingsViewModel_GateSsoLifecycle_AndResidentSsoExclusion()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "[redacted]]"));

        var providersJson = "[]";
        var usersJson = """
            [
              { "username": "admin1", "role": "admin", "email": "admin1@acme.com", "ssoMode": "off", "ssoProviderId": null },
              { "username": "res1", "role": "resident", "email": "res1@example.com", "ssoMode": "off", "ssoProviderId": null }
            ]
            """;
        var ssoGetCount = 0;

        var stub = new StubHttpMessageHandler(req =>
        {
            var method = req.Method.Method;
            var path = req.RequestUri!.AbsolutePath;
            return (method, path) switch
            {
                ("GET", "/api/gates/5550100/login") => StubHttpMessageHandler.JsonResponse("""{"hasLogin":true}"""),
                ("GET", "/api/gates/5550100/prefs") => StubHttpMessageHandler.JsonResponse("""{"prefs":{}}"""),
                ("GET", "/api/gates/5550100/cameras") => StubHttpMessageHandler.JsonResponse("""{"cameras":[],"snapshotSeconds":0,"clipSeconds":0}"""),
                ("GET", "/api/gates/5550100/users") => StubHttpMessageHandler.JsonResponse($$"""{"users":{{usersJson}}}"""),
                ("GET", "/api/gates/5550100/apikeys") => StubHttpMessageHandler.JsonResponse("""{"keys":[]}"""),
                ("GET", "/api/gates/5550100/webhooks") => StubHttpMessageHandler.JsonResponse("""{"webhooks":[]}"""),
                ("GET", "/api/gates/5550100/reports") => StubHttpMessageHandler.JsonResponse("""{"reports":[]}"""),
                ("GET", "/api/gates/5550100/requests") => StubHttpMessageHandler.JsonResponse("""{"requests":[]}"""),
                ("GET", "/api/gates/5550100/sso") => Execute(() =>
                {
                    ssoGetCount++;
                    return StubHttpMessageHandler.JsonResponse($$"""
                        {
                          "providers": {{providersJson}},
                          "callbackBaseUrl": "https://gate.example.com/api/sso"
                        }
                        """);
                }),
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
                ("POST", "/api/gates/5550100/sso") => Execute(() =>
                {
                    providersJson = """
                        [
                          {
                            "id": "gate-okta",
                            "name": "Acme Okta",
                            "issuer": "https://acme.okta.com/oauth2/default",
                            "clientId": "cid-1",
                            "hasClientSecret": true,
                            "redirectUri": "https://gate.example.com/api/sso/gate-okta/callback",
                            "allowedDomains": ["acme.com"],
                            "enabled": true,
                            "showOnLogin": false
                          }
                        ]
                        """;
                    return StubHttpMessageHandler.JsonResponse("""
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
                        """);
                }),
                ("PUT", "/api/gates/5550100/sso/gate-okta") => Execute(() =>
                {
                    providersJson = """
                        [
                          {
                            "id": "gate-okta",
                            "name": "Acme Okta v2",
                            "issuer": "https://acme.okta.com/oauth2/default",
                            "clientId": "cid-1",
                            "hasClientSecret": true,
                            "redirectUri": "https://gate.example.com/api/sso/gate-okta/callback",
                            "allowedDomains": ["acme.com"],
                            "enabled": true,
                            "showOnLogin": true
                          }
                        ]
                        """;
                    return StubHttpMessageHandler.JsonResponse("""
                        {
                          "provider": {
                            "id": "gate-okta",
                            "name": "Acme Okta v2",
                            "issuer": "https://acme.okta.com/oauth2/default",
                            "clientId": "cid-1",
                            "hasClientSecret": true,
                            "enabled": true,
                            "showOnLogin": true
                          }
                        }
                        """);
                }),
                ("POST", "/api/gates/5550100/sso/gate-okta/test") => Execute(() =>
                {
                    providersJson = """
                        [
                          {
                            "id": "gate-okta",
                            "name": "Acme Okta v2",
                            "issuer": "https://acme.okta.com/oauth2/default",
                            "clientId": "cid-1",
                            "hasClientSecret": true,
                            "redirectUri": "https://gate.example.com/api/sso/gate-okta/callback",
                            "allowedDomains": ["acme.com"],
                            "enabled": true,
                            "showOnLogin": true,
                            "testedAt": "2026-05-01T12:30:00Z"
                          }
                        ]
                        """;
                    return StubHttpMessageHandler.JsonResponse("""
                        {
                          "ok": true,
                          "issuerMatch": true,
                          "issuer": "https://acme.okta.com/oauth2/default",
                          "jwksCount": 2,
                          "testedAt": "2026-05-01T12:30:00Z"
                        }
                        """);
                }),
                ("POST", "/api/gates/5550100/sso/gate-okta/apply-all") => Execute(() =>
                {
                    usersJson = """
                        [
                          { "username": "admin1", "role": "admin", "email": "admin1@acme.com", "ssoMode": "required", "ssoProviderId": "gate-okta" },
                          { "username": "res1", "role": "resident", "email": "res1@example.com", "ssoMode": "off", "ssoProviderId": null }
                        ]
                        """;
                    return StubHttpMessageHandler.JsonResponse($$"""
                        {
                          "ok": true,
                          "updatedCount": 1,
                          "users": {{usersJson}}
                        }
                        """);
                }),
                ("PUT", "/api/gates/5550100/users/res1") => StubHttpMessageHandler.JsonResponse($$"""{"users":{{usersJson}}}"""),
                ("DELETE", "/api/gates/5550100/sso/gate-okta") => Execute(() =>
                {
                    providersJson = "[]";
                    usersJson = """
                        [
                          { "username": "admin1", "role": "admin", "email": "admin1@acme.com", "ssoMode": "off", "ssoProviderId": null },
                          { "username": "res1", "role": "resident", "email": "res1@example.com", "ssoMode": "off", "ssoProviderId": null }
                        ]
                        """;
                    return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
                }),
                _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            };
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks);

        // Non-admin load skips Gate SSO endpoint
        vm.IsAdmin = false;
        await vm.LoadAsync("5550100");
        Assert.Equal(0, ssoGetCount);
        Assert.Empty(vm.GateSsoProviders);

        // Admin load fetches Gate SSO providers + callbackBaseUrl
        vm.IsAdmin = true;
        vm.InvalidateCache();
        await vm.LoadAsync("5550100");
        Assert.Equal(1, ssoGetCount);
        Assert.Equal("https://gate.example.com/api/sso", vm.SsoCallbackBaseUrl);
        Assert.Empty(vm.GateSsoProviders);

        // Create provider
        var created = await vm.SaveGateSsoProviderAsync(
            null,
            new GateSsoWriteRequest("Acme Okta", "https://acme.okta.com/oauth2/default", "cid-1", "secret"));
        Assert.NotNull(created);
        Assert.Single(vm.GateSsoProviders);
        Assert.Equal("Acme Okta", vm.GateSsoProviders[0].Name);

        // Update provider
        var updated = await vm.SaveGateSsoProviderAsync(
            "gate-okta",
            new GateSsoWriteRequest("Acme Okta v2", "https://acme.okta.com/oauth2/default", "cid-1", showOnLogin: true));
        Assert.NotNull(updated);
        Assert.Equal("Acme Okta v2", vm.GateSsoProviders[0].Name);
        Assert.True(vm.GateSsoProviders[0].ShowOnLogin);

        // Test discovery populates LastSsoTestResult and reloads testedAt
        var test = await vm.TestGateSsoProviderAsync("gate-okta");
        Assert.NotNull(test);
        Assert.True(test.Ok);
        Assert.Equal(2, vm.LastSsoTestResult?.JwksCount);
        Assert.Equal("2026-05-01T12:30:00Z", vm.GateSsoProviders[0].TestedAt);

        // Apply-all updates GateUsers immediately (staff updated, resident stays off)
        var applied = await vm.ApplyAllGateSsoAsync("gate-okta", "required");
        Assert.NotNull(applied);
        Assert.Equal(1, applied.UpdatedCount);
        var adminUser = Assert.Single(vm.GateUsers, u => u.Username == "admin1");
        var resUser = Assert.Single(vm.GateUsers, u => u.Username == "res1");
        Assert.Equal("required", adminUser.SsoMode);
        Assert.Equal("gate-okta", adminUser.SsoProviderId);
        Assert.Equal("off", resUser.SsoMode);
        Assert.Null(resUser.SsoProviderId);

        // Resident exclusion guard: trying to assign SSO to a resident forces ssoMode=off & ssoProviderId=null
        await vm.UpdateGateUserAsync(
            "res1",
            new UpdateGateUserRequest(email: "res1@example.com", ssoMode: "required", ssoProviderId: "gate-okta"));
        var resPut = Assert.Single(stub.Requests, r => r.Method == HttpMethod.Put && r.RequestUri!.AbsolutePath == "/api/gates/5550100/users/res1");
        Assert.Contains("\"ssoMode\":\"off\"", resPut.Body);
        Assert.DoesNotContain("gate-okta", resPut.Body);

        // Delete provider reloads providers AND gate users
        var deleted = await vm.DeleteGateSsoProviderAsync("gate-okta");
        Assert.True(deleted);
        Assert.Empty(vm.GateSsoProviders);
        Assert.Equal("off", Assert.Single(vm.GateUsers, u => u.Username == "admin1").SsoMode);
    }

    [Fact]
    public async Task SystemSettingsViewModel_GateDomainLifecycle_SaveVerifyPassFailSsoReloadAndDelete()
    {
        var store = new InMemorySessionStore(new SessionState("https://gate.example.com", "tok-domain-vm"));
        var domainGetCount = 0;
        var ssoGetCount = 0;
        var verifyAttempt = 0;
        string? currentDomain = null;
        var currentStatus = "pending";
        string? currentRecordType = null;
        string? currentVerifiedAt = null;
        string? currentLastError = null;
        var redirectUrisJson = """["https://hub.example.com/api/sso/g-okta/callback"]""";

        string BuildDomainJson()
        {
            var domainBlock = currentDomain is null
                ? "null"
                : $$"""
                  {
                    "domain": "{{currentDomain}}",
                    "status": "{{currentStatus}}",
                    "recordType": {{(currentRecordType is null ? "null" : $"\"{currentRecordType}\"")}},
                    "verifiedAt": {{(currentVerifiedAt is null ? "null" : $"\"{currentVerifiedAt}\"")}},
                    "lastCheckedAt": "2026-12-03T12:00:00Z",
                    "lastError": {{(currentLastError is null ? "null" : $"\"{currentLastError}\"")}}
                  }
                  """;
            var txtName = currentDomain is null ? "null" : $"\"_doorking-verify.{currentDomain}\"";
            var txtValue = currentDomain is null ? "null" : "\"doorking-verify=abcd1234\"";
            return $$"""
                {
                  "enabled": true,
                  "domain": {{domainBlock}},
                  "expected": {
                    "cnameTarget": "hub.example.com",
                    "aTargets": ["203.0.113.10"],
                    "txtName": {{txtName}},
                    "txtValue": {{txtValue}},
                    "requireTxt": true
                  }
                }
                """;
        }

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/gates") => StubHttpMessageHandler.JsonResponse("""{"gates":[{"phoneNumber":"5550100","siteName":"Main","role":"admin"}]}"""),
            ("GET", "/api/gates/5550100/residents") => StubHttpMessageHandler.JsonResponse("""{"dirDigits":3,"residents":[]}"""),
            ("GET", "/api/gates/5550100/login") => StubHttpMessageHandler.JsonResponse("""{"dksUser":"u","dksPasswordSet":true}"""),
            ("GET", "/api/gates/5550100/prefs") => StubHttpMessageHandler.JsonResponse("""{"prefs":{}}"""),
            ("GET", "/api/gates/5550100/cameras") => StubHttpMessageHandler.JsonResponse("""{"cameras":[],"snapshotSeconds":0,"clipSeconds":0}"""),
            ("GET", "/api/gates/5550100/users") => StubHttpMessageHandler.JsonResponse("""{"users":[]}"""),
            ("GET", "/api/gates/5550100/apikeys") => StubHttpMessageHandler.JsonResponse("""{"keys":[]}"""),
            ("GET", "/api/gates/5550100/webhooks") => StubHttpMessageHandler.JsonResponse("""{"webhooks":[]}"""),
            ("GET", "/api/gates/5550100/reports") => StubHttpMessageHandler.JsonResponse("""{"reports":[]}"""),
            ("GET", "/api/gates/5550100/requests") => StubHttpMessageHandler.JsonResponse("""{"requests":[]}"""),
            ("GET", "/api/gates/5550100/sso") => Execute(() =>
            {
                ssoGetCount++;
                return StubHttpMessageHandler.JsonResponse($$"""
                    {
                      "providers": [
                        {
                          "id": "g-okta",
                          "name": "Acme Okta",
                          "issuer": "https://acme.okta.com/oauth2/default",
                          "clientId": "cid-1",
                          "hasClientSecret": true,
                          "redirectUri": "https://hub.example.com/api/sso/g-okta/callback",
                          "redirectUris": {{redirectUrisJson}},
                          "allowedDomains": ["acme.com"],
                          "enabled": true
                        }
                      ],
                      "callbackBaseUrl": "https://hub.example.com/api/sso"
                    }
                    """);
            }),
            ("GET", "/api/gates/5550100/domain") => Execute(() =>
            {
                domainGetCount++;
                return StubHttpMessageHandler.JsonResponse(BuildDomainJson());
            }),
            ("PUT", "/api/gates/5550100/domain") => Execute(() =>
            {
                currentDomain = "gate.example.com";
                currentStatus = "pending";
                currentRecordType = null;
                currentVerifiedAt = null;
                currentLastError = null;
                return StubHttpMessageHandler.JsonResponse(BuildDomainJson());
            }),
            ("POST", "/api/gates/5550100/domain/verify") => Execute(() =>
            {
                verifyAttempt++;
                if (verifyAttempt == 1)
                {
                    currentStatus = "pending";
                    currentLastError = "CNAME record not found yet";
                    return StubHttpMessageHandler.JsonResponse($$"""
                        {
                          "ok": false,
                          "error": "CNAME record not found yet",
                          "enabled": true,
                          "domain": {
                            "domain": "gate.example.com",
                            "status": "pending",
                            "recordType": null,
                            "verifiedAt": null,
                            "lastCheckedAt": "2026-12-03T12:01:00Z",
                            "lastError": "CNAME record not found yet"
                          },
                          "expected": {
                            "cnameTarget": "hub.example.com",
                            "aTargets": ["203.0.113.10"],
                            "txtName": "_doorking-verify.gate.example.com",
                            "txtValue": "doorking-verify=abcd1234",
                            "requireTxt": true
                          }
                        }
                        """);
                }

                currentStatus = "verified";
                currentRecordType = "cname";
                currentVerifiedAt = "2026-12-03T12:02:00Z";
                currentLastError = null;
                redirectUrisJson = """["https://gate.example.com/api/sso/g-okta/callback","https://hub.example.com/api/sso/g-okta/callback"]""";
                return StubHttpMessageHandler.JsonResponse($$"""
                    {
                      "ok": true,
                      "error": null,
                      "enabled": true,
                      "domain": {
                        "domain": "gate.example.com",
                        "status": "verified",
                        "recordType": "cname",
                        "verifiedAt": "2026-12-03T12:02:00Z",
                        "lastCheckedAt": "2026-12-03T12:02:00Z",
                        "lastError": null
                      },
                      "expected": {
                        "cnameTarget": "hub.example.com",
                        "aTargets": ["203.0.113.10"],
                        "txtName": "_doorking-verify.gate.example.com",
                        "txtValue": "doorking-verify=abcd1234",
                        "requireTxt": true
                      }
                    }
                    """);
            }),
            ("DELETE", "/api/gates/5550100/domain") => Execute(() =>
            {
                currentDomain = null;
                currentStatus = "pending";
                currentRecordType = null;
                currentVerifiedAt = null;
                currentLastError = null;
                redirectUrisJson = """["https://hub.example.com/api/sso/g-okta/callback"]""";
                return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
            }),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks);

        // Non-admin load skips Gate Domain endpoint
        vm.IsAdmin = false;
        await vm.LoadAsync("5550100");
        Assert.Equal(0, domainGetCount);
        Assert.Null(vm.GateDomain);

        // Admin load fetches Gate Domain + Gate SSO in parallel
        vm.IsAdmin = true;
        vm.InvalidateCache();
        await vm.LoadAsync("5550100");
        Assert.Equal(1, domainGetCount);
        Assert.Equal(1, ssoGetCount);
        Assert.True(vm.GateDomain?.Enabled);
        Assert.Null(vm.GateDomain?.Domain);
        Assert.Single(vm.GateSsoProviders[0].RedirectUris);

        // Blank domain fails validation locally without hitting the server
        var blank = await vm.SaveGateDomainAsync("   ");
        Assert.Null(blank);
        Assert.False(string.IsNullOrWhiteSpace(vm.DomainError));
        Assert.DoesNotContain(stub.Requests, r => r.Method == HttpMethod.Put && r.RequestUri!.AbsolutePath == "/api/gates/5550100/domain");

        // Save normalizes domain to lowercase without trailing dot
        var saved = await vm.SaveGateDomainAsync("  GATE.Example.com. ");
        Assert.NotNull(saved);
        Assert.Null(vm.DomainError);
        Assert.False(string.IsNullOrWhiteSpace(vm.DomainStatusMessage));
        Assert.Equal("gate.example.com", vm.GateDomain?.Domain?.Domain);
        Assert.Equal("pending", vm.GateDomain?.Domain?.Status);
        var putReq = Assert.Single(stub.Requests, r => r.Method == HttpMethod.Put && r.RequestUri!.AbsolutePath == "/api/gates/5550100/domain");
        Assert.Contains("\"domain\":\"gate.example.com\"", putReq.Body);

        // Connected-host helper matches current server URL host case-insensitively
        Assert.True(vm.IsCurrentServerHost("GATE.EXAMPLE.COM."));
        Assert.False(vm.IsCurrentServerHost("other.example.com"));

        // Verify failure records DomainError and does NOT reload SSO providers
        var failedVerify = await vm.VerifyGateDomainAsync();
        Assert.NotNull(failedVerify);
        Assert.False(failedVerify.Ok);
        Assert.Equal("CNAME record not found yet", vm.DomainError);
        Assert.Null(vm.DomainStatusMessage);
        Assert.Equal("pending", vm.GateDomain?.Domain?.Status);
        Assert.Equal(1, ssoGetCount);

        // Verify success updates domain to verified AND reloads SSO providers so RedirectUris updates
        var passedVerify = await vm.VerifyGateDomainAsync();
        Assert.NotNull(passedVerify);
        Assert.True(passedVerify.Ok);
        Assert.Null(vm.DomainError);
        Assert.Contains("verified", vm.DomainStatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("verified", vm.GateDomain?.Domain?.Status);
        Assert.Equal("cname", vm.GateDomain?.Domain?.RecordType);
        Assert.Equal(2, ssoGetCount);
        Assert.Equal(2, vm.GateSsoProviders[0].RedirectUris.Count);
        Assert.Contains("https://gate.example.com/api/sso/g-okta/callback", vm.GateSsoProviders[0].RedirectUris);

        // Delete clears domain and reloads SSO providers back to single redirect URI
        var deletedDomain = await vm.DeleteGateDomainAsync();
        Assert.True(deletedDomain);
        Assert.Null(vm.DomainError);
        Assert.Null(vm.GateDomain?.Domain);
        Assert.Equal(string.Empty, vm.DomainInput);
        Assert.False(vm.CanSaveDomain);
        Assert.Equal(3, ssoGetCount);
        Assert.Single(vm.GateSsoProviders[0].RedirectUris);
    }

    [Fact]
    public void SystemSettingsViewModel_CanSaveDomain_DisablesWhenUnchangedOrNotEditable()
    {
        var store = new InMemorySessionStore(new SessionState("https://hub.example.com", "tok-domain-cansave"));
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse("{}"));
        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks) { IsAdmin = true };

        // Disabled / unloaded / blank input cannot save
        Assert.False(vm.CanSaveDomain);
        vm.DomainInput = "gate.example.com";
        Assert.False(vm.CanSaveDomain);

        vm.GateDomain = new GateDomainReply { Enabled = false };
        Assert.False(vm.CanSaveDomain);

        vm.GateDomain = new GateDomainReply { Enabled = true, Domain = null };
        Assert.True(vm.CanSaveDomain);

        vm.DomainInput = "   ";
        Assert.False(vm.CanSaveDomain);

        vm.DomainInput = "...";
        Assert.False(vm.CanSaveDomain);

        // Matches saved pending domain (exact, case-insensitive, whitespace, trailing dot) -> false
        vm.GateDomain = new GateDomainReply
        {
            Enabled = true,
            Domain = new GateDomainRecordDto { Domain = "gate.example.com", Status = "pending" },
        };
        vm.DomainInput = "gate.example.com";
        Assert.False(vm.CanSaveDomain);
        vm.DomainInput = "  GATE.Example.COM. ";
        Assert.False(vm.CanSaveDomain);

        // Matches saved verified domain -> false
        vm.GateDomain = new GateDomainReply
        {
            Enabled = true,
            Domain = new GateDomainRecordDto { Domain = "gate.example.com", Status = "verified" },
        };
        vm.DomainInput = "gate.example.com";
        Assert.False(vm.CanSaveDomain);
        vm.DomainInput = "GATE.EXAMPLE.COM.";
        Assert.False(vm.CanSaveDomain);

        // Different domain -> true (unless busy or non-admin)
        vm.DomainInput = "portal.example.com";
        Assert.True(vm.CanSaveDomain);

        vm.DomainBusy = true;
        Assert.False(vm.CanSaveDomain);
        vm.DomainBusy = false;
        Assert.True(vm.CanSaveDomain);

        vm.IsAdmin = false;
        Assert.False(vm.CanSaveDomain);
    }

    [Fact]
    public async Task SystemSettingsViewModel_GateEmail_LoadSavePortHelperTestAndResetFlows()
    {
        var store = new InMemorySessionStore(new SessionState("https://hub.example.com", "tok-gate-email-vm"));
        var putBodies = new List<string?>();
        var testCallCount = 0;

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/gates/5550100/login") => StubHttpMessageHandler.JsonResponse("""{"dksUser":"u","dksPasswordSet":true}"""),
            ("GET", "/api/gates/5550100/users") => StubHttpMessageHandler.JsonResponse("""{"users":[]}"""),
            ("GET", "/api/gates/5550100/prefs") => StubHttpMessageHandler.JsonResponse("""{}"""),
            ("GET", "/api/gates/5550100/cameras") => StubHttpMessageHandler.JsonResponse("""{"settings":null}"""),
            ("GET", "/api/gates/5550100/apikeys") => StubHttpMessageHandler.JsonResponse("""{"apiKeys":[]}"""),
            ("GET", "/api/gates/5550100/webhooks") => StubHttpMessageHandler.JsonResponse("""{"webhooks":[],"availableEvents":[]}"""),
            ("GET", "/api/gates/5550100/reports") => StubHttpMessageHandler.JsonResponse("""{"reports":[]}"""),
            ("GET", "/api/gates/5550100/requests") => StubHttpMessageHandler.JsonResponse("""{"requests":[]}"""),
            ("GET", "/api/gates/5550100/residents") => StubHttpMessageHandler.JsonResponse("""{"residents":[],"dirDigits":3}"""),
            ("GET", "/api/gates") => StubHttpMessageHandler.JsonResponse("""{"gates":[{"phoneNumber":"5550100","role":"admin","siteName":"Main"}]}"""),
            ("GET", "/api/gates/5550100/sso") => StubHttpMessageHandler.JsonResponse("""{"providers":[],"callbackBaseUrl":"https://hub.example.com/api/sso"}"""),
            ("GET", "/api/gates/5550100/domain") => StubHttpMessageHandler.JsonResponse("""{"enabled":false,"domain":null,"expected":null}"""),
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
            ("PUT", "/api/gates/5550100/email") => Execute(() =>
            {
                var body = req.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
                putBodies.Add(body);
                if (body is not null && body.Contains("\"mode\":\"default\"", StringComparison.Ordinal))
                {
                    return StubHttpMessageHandler.JsonResponse("""
                        {
                          "mode": "default",
                          "fromName": "Main Gate",
                          "replyTo": "board@example.org",
                          "smtp": null,
                          "testedAt": null,
                          "updatedBy": "admin",
                          "updatedAt": "2026-12-03T12:00:00.000Z",
                          "platformEmailEnabled": true,
                          "platformFromAddress": "gate@example.net"
                        }
                        """);
                }

                using var doc = JsonDocument.Parse(body!);
                var root = doc.RootElement;
                var fromName = root.TryGetProperty("fromName", out var fn) ? fn.GetString() : "Oak Park";
                var replyTo = root.TryGetProperty("replyTo", out var rt) ? rt.GetString() : "board@example.org";
                var smtp = root.GetProperty("smtp");
                var host = smtp.GetProperty("host").GetString() ?? "smtp.gmail.com";
                var port = smtp.GetProperty("port").GetInt32();
                var security = smtp.GetProperty("security").GetString() ?? "smtps";
                var username = smtp.GetProperty("username").GetString() ?? "gate@example.org";
                var fromAddress = smtp.GetProperty("fromAddress").GetString() ?? "gate@example.org";
                return StubHttpMessageHandler.JsonResponse($$"""
                    {
                      "mode": "smtp",
                      "fromName": "{{fromName}}",
                      "replyTo": "{{replyTo}}",
                      "smtp": {
                        "host": "{{host}}",
                        "port": {{port}},
                        "security": "{{security}}",
                        "username": "{{username}}",
                        "hasPassword": true,
                        "fromAddress": "{{fromAddress}}"
                      },
                      "testedAt": null,
                      "updatedBy": "admin",
                      "updatedAt": "2026-12-03T12:02:00.000Z",
                      "platformEmailEnabled": true,
                      "platformFromAddress": "gate@example.net"
                    }
                    """);
            }),
            ("POST", "/api/gates/5550100/email/test") => Execute(() =>
            {
                testCallCount++;
                return testCallCount == 1
                    ? StubHttpMessageHandler.JsonResponse("""
                        {
                          "ok": true,
                          "mode": "smtp",
                          "sentTo": "admin@example.org",
                          "testedAt": "2026-12-03T12:05:00.000Z",
                          "error": null
                        }
                        """)
                    : StubHttpMessageHandler.JsonResponse("""
                        {
                          "ok": false,
                          "mode": "smtp",
                          "sentTo": null,
                          "testedAt": null,
                          "error": "535 Authentication failed"
                        }
                        """);
            }),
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

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks) { IsAdmin = true };

        // 1. Load initial platform default state
        await vm.LoadAsync("5550100");
        Assert.NotNull(vm.GateEmailSettings);
        Assert.Equal("default", vm.EmailMode);
        Assert.True(vm.EmailPlatformEnabled);
        Assert.Equal("gate@example.net", vm.EmailPlatformFromAddress);
        Assert.False(vm.HasUnsavedEmailChanges);
        Assert.False(vm.HasCustomEmailSettings);
        Assert.True(vm.CanTestGateEmail);
        Assert.False(vm.CanResetGateEmail);

        // 2. Save default mode with custom FromName + ReplyTo
        vm.EmailFromName = "Main Gate";
        vm.EmailReplyTo = "board@example.org";
        Assert.True(vm.HasUnsavedEmailChanges);
        Assert.False(vm.CanTestGateEmail);

        await vm.SaveGateEmailCommand.ExecuteAsync(null);
        Assert.False(vm.EmailStatusIsError);
        Assert.False(vm.HasUnsavedEmailChanges);
        Assert.True(vm.HasCustomEmailSettings);
        Assert.True(vm.CanTestGateEmail);
        Assert.True(vm.CanResetGateEmail);
        Assert.Single(putBodies);
        Assert.DoesNotContain("\"smtp\"", putBodies[0]);

        // 3. Port -> Security helper auto-adjusts on 465 / 587 / 2525 and preserves on 25
        vm.EmailMode = "smtp";
        vm.EmailSmtpPort = 465;
        Assert.Equal("smtps", vm.EmailSmtpSecurity);
        vm.EmailSmtpPort = 587;
        Assert.Equal("starttls", vm.EmailSmtpSecurity);
        vm.EmailSmtpPort = 2525;
        Assert.Equal("starttls", vm.EmailSmtpSecurity);
        vm.EmailSmtpSecurity = "auto";
        vm.EmailSmtpPort = 25;
        Assert.Equal("auto", vm.EmailSmtpSecurity);
        vm.EmailSmtpPort = 465;
        Assert.Equal("smtps", vm.EmailSmtpSecurity);

        // 4. Save SMTP mode with credentials
        vm.EmailFromName = "Oak Park";
        vm.EmailSmtpHost = "smtp.gmail.com";
        vm.EmailFromAddress = "gate@example.org";
        vm.EmailSmtpUsername = "gate@example.org";
        vm.EmailSmtpPassword = "app-password-secret";

        await vm.SaveGateEmailCommand.ExecuteAsync(null);
        Assert.False(vm.EmailStatusIsError);
        Assert.Equal(string.Empty, vm.EmailSmtpPassword);
        Assert.True(vm.EmailHasSavedPassword);
        Assert.False(vm.HasUnsavedEmailChanges);
        Assert.Equal(2, putBodies.Count);
        Assert.Contains("\"password\":\"app-password-secret\"", putBodies[1]);

        // 5. Updating host, port, or security mode with blank password blocks save until password is re-entered
        var changedProps = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not null)
            {
                changedProps.Add(e.PropertyName);
            }
        };

        vm.EmailSmtpHost = "smtp.other.org";
        Assert.True(vm.EmailSmtpCredentialsChanged);
        await vm.SaveGateEmailCommand.ExecuteAsync(null);
        Assert.True(vm.EmailStatusIsError);
        Assert.Contains("Re-enter", vm.EmailStatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, putBodies.Count);

        vm.EmailSmtpHost = "smtp.gmail.com";
        Assert.False(vm.EmailSmtpCredentialsChanged);

        // Changing port alone (465 -> 25 preserves "smtps") flips EmailSmtpCredentialsChanged and notifies bindings
        changedProps.Clear();
        vm.EmailSmtpPort = 25;
        Assert.Equal("smtps", vm.EmailSmtpSecurity);
        Assert.Contains(nameof(SystemSettingsViewModel.EmailSmtpCredentialsChanged), changedProps);
        Assert.Contains(nameof(SystemSettingsViewModel.CanSaveGateEmail), changedProps);
        Assert.True(vm.EmailSmtpCredentialsChanged);
        await vm.SaveGateEmailCommand.ExecuteAsync(null);
        Assert.True(vm.EmailStatusIsError);
        Assert.Contains("Re-enter", vm.EmailStatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("port", vm.EmailStatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, putBodies.Count);

        vm.EmailSmtpPassword = "port-change-secret";
        await vm.SaveGateEmailCommand.ExecuteAsync(null);
        Assert.False(vm.EmailStatusIsError);
        Assert.Equal(string.Empty, vm.EmailSmtpPassword);
        Assert.True(vm.EmailHasSavedPassword);
        Assert.False(vm.EmailSmtpCredentialsChanged);
        Assert.Equal(3, putBodies.Count);
        Assert.Contains("\"port\":25", putBodies[2]);
        Assert.Contains("\"password\":\"port-change-secret\"", putBodies[2]);

        // Changing security mode alone ("smtps" -> "auto") flips EmailSmtpCredentialsChanged and notifies bindings
        changedProps.Clear();
        vm.EmailSmtpSecurity = "auto";
        Assert.Contains(nameof(SystemSettingsViewModel.EmailSmtpCredentialsChanged), changedProps);
        Assert.Contains(nameof(SystemSettingsViewModel.CanSaveGateEmail), changedProps);
        Assert.True(vm.EmailSmtpCredentialsChanged);
        await vm.SaveGateEmailCommand.ExecuteAsync(null);
        Assert.True(vm.EmailStatusIsError);
        Assert.Contains("Re-enter", vm.EmailStatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("security mode", vm.EmailStatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, putBodies.Count);

        vm.EmailSmtpPassword = "security-change-secret";
        await vm.SaveGateEmailCommand.ExecuteAsync(null);
        Assert.False(vm.EmailStatusIsError);
        Assert.Equal(string.Empty, vm.EmailSmtpPassword);
        Assert.True(vm.EmailHasSavedPassword);
        Assert.False(vm.EmailSmtpCredentialsChanged);
        Assert.Equal(4, putBodies.Count);
        Assert.Contains("\"security\":\"auto\"", putBodies[3]);
        Assert.Contains("\"password\":\"security-change-secret\"", putBodies[3]);

        // Updating only FromName and ReplyTo keeps EmailSmtpCredentialsChanged == false and preserves saved password
        vm.EmailFromName = "Oak Park HOA";
        vm.EmailReplyTo = "ops@example.org";
        Assert.False(vm.EmailSmtpCredentialsChanged);
        await vm.SaveGateEmailCommand.ExecuteAsync(null);
        Assert.False(vm.EmailStatusIsError);
        Assert.Equal(5, putBodies.Count);
        Assert.DoesNotContain("\"password\"", putBodies[4]);
        Assert.Contains("\"fromName\":\"Oak Park HOA\"", putBodies[4]);
        Assert.Contains("\"replyTo\":\"ops@example.org\"", putBodies[4]);

        // 6. Test email success + failure
        await vm.TestGateEmailCommand.ExecuteAsync(null);
        Assert.False(vm.EmailStatusIsError);
        Assert.Contains("admin@example.org", vm.EmailStatusMessage);
        Assert.Equal("2026-12-03T12:05:00.000Z", vm.EmailTestedAt);

        await vm.TestGateEmailCommand.ExecuteAsync(null);
        Assert.True(vm.EmailStatusIsError);
        Assert.Equal("535 Authentication failed", vm.EmailStatusMessage);

        // 7. Reset back to default
        await vm.ResetGateEmailCommand.ExecuteAsync(null);
        Assert.False(vm.EmailStatusIsError);
        Assert.Equal("default", vm.EmailMode);
        Assert.False(vm.EmailHasSavedPassword);
        Assert.Null(vm.EmailTestedAt);
        Assert.False(vm.HasCustomEmailSettings);
        Assert.False(vm.HasUnsavedEmailChanges);
        Assert.False(vm.CanResetGateEmail);
    }

    [Fact]
    public async Task SystemSettingsViewModel_GateEmail_HandlesLoadFailureGracefully_AndBlocksTestWhenPlatformEmailDisabled()
    {
        var store = new InMemorySessionStore(new SessionState("https://hub.example.com", "tok-gate-email-err"));
        var emailCalls = 0;

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/gates/5550100/login") => StubHttpMessageHandler.JsonResponse("""{"dksUser":"u","dksPasswordSet":true}"""),
            ("GET", "/api/gates/5550100/users") => StubHttpMessageHandler.JsonResponse("""{"users":[]}"""),
            ("GET", "/api/gates/5550100/prefs") => StubHttpMessageHandler.JsonResponse("""{"adminPhone":"5559999"}"""),
            ("GET", "/api/gates/5550100/cameras") => StubHttpMessageHandler.JsonResponse("""{"settings":null}"""),
            ("GET", "/api/gates/5550100/apikeys") => StubHttpMessageHandler.JsonResponse("""{"apiKeys":[]}"""),
            ("GET", "/api/gates/5550100/webhooks") => StubHttpMessageHandler.JsonResponse("""{"webhooks":[],"availableEvents":[]}"""),
            ("GET", "/api/gates/5550100/reports") => StubHttpMessageHandler.JsonResponse("""{"reports":[]}"""),
            ("GET", "/api/gates/5550100/requests") => StubHttpMessageHandler.JsonResponse("""{"requests":[]}"""),
            ("GET", "/api/gates/5550100/residents") => StubHttpMessageHandler.JsonResponse("""{"residents":[],"dirDigits":4}"""),
            ("GET", "/api/gates") => StubHttpMessageHandler.JsonResponse("""{"gates":[{"phoneNumber":"5550100","role":"admin","siteName":"Main"}]}"""),
            ("GET", "/api/gates/5550100/sso") => StubHttpMessageHandler.JsonResponse("""{"providers":[],"callbackBaseUrl":"https://hub.example.com/api/sso"}"""),
            ("GET", "/api/gates/5550100/domain") => StubHttpMessageHandler.JsonResponse("""{"enabled":false,"domain":null,"expected":null}"""),
            ("GET", "/api/gates/5550100/email") => Execute(() =>
            {
                emailCalls++;
                return emailCalls == 1
                    ? StubHttpMessageHandler.JsonResponse("""{"error":"Temporarily unavailable"}""", HttpStatusCode.InternalServerError)
                    : StubHttpMessageHandler.JsonResponse("""
                        {
                          "mode": "default",
                          "fromName": null,
                          "replyTo": null,
                          "smtp": null,
                          "testedAt": null,
                          "updatedBy": null,
                          "updatedAt": null,
                          "platformEmailEnabled": false,
                          "platformFromAddress": null
                        }
                        """);
            }),
            _ => StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks) { IsAdmin = true };

        // Load failure on /email must not break Prefs or DirDigits
        await vm.LoadAsync("5550100");
        Assert.Null(vm.ErrorMessage);
        Assert.Equal("5559999", vm.Prefs?.AdminPhone);
        Assert.Equal(4, vm.DirDigits);
        Assert.Null(vm.GateEmailSettings);

        // Refresh loads platformEmailEnabled = false -> CanTestGateEmail must be false
        await vm.RefreshAsync();
        Assert.NotNull(vm.GateEmailSettings);
        Assert.False(vm.EmailPlatformEnabled);
        Assert.False(vm.CanTestGateEmail);

        var testReply = await vm.TestGateEmailAsync();
        Assert.Null(testReply);
        Assert.True(vm.EmailStatusIsError);
        Assert.DoesNotContain(stub.Requests, r => r.RequestUri!.AbsolutePath.EndsWith("/email/test", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BrandingV2_ViewModelsPropagateSlotsThemeSwitchingAndDirectSignInVisibility()
    {
        const string icon = "/api/branding/11111111111111111111111111111111";
        const string iconDark = "/api/branding/22222222222222222222222222222222";
        const string banner = "/api/branding/33333333333333333333333333333333";
        const string bannerDark = "/api/branding/44444444444444444444444444444444";

        var store = new InMemorySessionStore(new SessionState("https://gate.example.com", "tok-brand-v2"));
        var deletedSlots = new List<string?>();
        var uploadedSlots = new List<string>();

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("PUT", "/api/gates/5550100/logo") => Execute(() =>
            {
                var bodyText = req.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? "{}";
                using var doc = JsonDocument.Parse(bodyText);
                var slot = doc.RootElement.GetProperty("slot").GetString() ?? "icon";
                uploadedSlots.Add(slot);
                return StubHttpMessageHandler.JsonResponse($$"""
                    {
                      "ok": true,
                      "logoUrl": "{{icon}}",
                      "logoDarkUrl": "{{iconDark}}",
                      "bannerUrl": "{{banner}}",
                      "bannerDarkUrl": "{{bannerDark}}",
                      "logoMode": "with_name",
                      "logoSlug": "oakwood"
                    }
                    """);
            }),
            ("PUT", "/api/gates/5550100/logo/settings") => StubHttpMessageHandler.JsonResponse($$"""
                {
                  "ok": true,
                  "logoUrl": "{{icon}}",
                  "logoDarkUrl": "{{iconDark}}",
                  "bannerUrl": "{{banner}}",
                  "bannerDarkUrl": "{{bannerDark}}",
                  "logoMode": "replace_name",
                  "logoSlug": "oakwood"
                }
                """),
            ("DELETE", "/api/gates/5550100/logo") => Execute(() =>
            {
                var query = req.RequestUri!.Query;
                string? slot = query.StartsWith("?slot=", StringComparison.Ordinal)
                    ? Uri.UnescapeDataString(query["?slot=".Length..])
                    : null;
                deletedSlots.Add(slot);
                return StubHttpMessageHandler.JsonResponse($$"""
                    {
                      "ok": true,
                      "logoUrl": "{{(slot is null ? "" : icon)}}",
                      "logoDarkUrl": {{(slot is null or "icon_dark" ? "null" : $"\"{iconDark}\"")}},
                      "bannerUrl": "{{(slot is null ? "" : banner)}}",
                      "bannerDarkUrl": {{(slot is null or "banner_dark" ? "null" : $"\"{bannerDark}\"")}},
                      "logoMode": "replace_name",
                      "logoSlug": "oakwood"
                    }
                    """);
            }),
            _ => StubHttpMessageHandler.JsonResponse("{}"),
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);

        // 1. AppShellViewModel propagates HubOrigin, VerifiedGateCount, CustomDomain, and 4 brand slots
        var shell = new AppShellViewModel(api, store, authHandler);
        var gate = new GateInfoDto(
            "5550100",
            "Oakwood Estates",
            "",
            "admin",
            logoUrl: icon,
            logoMode: "with_name",
            logoSlug: "oakwood",
            logoDarkUrl: iconDark,
            bannerUrl: banner,
            bannerDarkUrl: bannerDark,
            customDomain: "gate.example.com");

        await shell.ApplySessionAsync(new SessionResponse
        {
            LoggedIn = true,
            User = "admin",
            HubOrigin = "https://hub.example.com",
            VerifiedGateCount = 1,
            Gate = gate,
        });

        Assert.Equal("https://hub.example.com", shell.HubOrigin);
        Assert.Equal(1, shell.VerifiedGateCount);
        Assert.Equal(new Uri("https://gate.example.com" + icon), shell.ResolveActiveGateBrand(BrandSurface.Compact, isDark: false).Uri);
        Assert.Equal(new Uri("https://gate.example.com" + iconDark), shell.ResolveActiveGateBrand(BrandSurface.Compact, isDark: true).Uri);
        Assert.True(shell.ShowActiveGateSiteName);
        Assert.True(shell.ResolveActiveGateBrand(BrandSurface.Hero, isDark: true).IsBanner);
        Assert.Equal(new Uri("https://gate.example.com" + bannerDark), shell.ResolveActiveGateBrand(BrandSurface.Hero, isDark: true).Uri);

        // Option A: AppShellViewModel switches Compact resolution to banner when LogoMode = replace_name
        shell.UpdateActiveGateBranding(icon, iconDark, banner, bannerDark, "replace_name", "oakwood");
        Assert.True(shell.ResolveActiveGateBrand(BrandSurface.Compact, isDark: false).IsBanner);
        Assert.Equal(new Uri("https://gate.example.com" + banner), shell.ResolveActiveGateBrand(BrandSurface.Compact, isDark: false).Uri);
        Assert.True(shell.ResolveActiveGateBrand(BrandSurface.Compact, isDark: true).IsBanner);
        Assert.Equal(new Uri("https://gate.example.com" + bannerDark), shell.ResolveActiveGateBrand(BrandSurface.Compact, isDark: true).Uri);
        Assert.False(shell.ShowActiveGateSiteName);

        // Banner-only in with_name still hides gate name
        shell.UpdateActiveGateBranding(null, null, banner, bannerDark, "with_name", "oakwood");
        Assert.True(shell.ResolveActiveGateBrand(BrandSurface.Compact, isDark: false).IsBanner);
        Assert.False(shell.ShowActiveGateSiteName);
        shell.UpdateActiveGateBranding(icon, iconDark, banner, bannerDark, "with_name", "oakwood");

        // 2. SignInViewModel resolves Hero assets dynamically for Light vs Dark and hides text for banners
        var signIn = new SignInViewModel(api, store)
        {
            ServerUrl = "https://hub.example.com",
            ActiveBranding = new GateBranding("Oakwood", icon, "with_name", "oakwood", iconDark, banner, bannerDark),
        };
        var signInLight = signIn.ResolveBrandingAsset(isDark: false);
        var signInDark = signIn.ResolveBrandingAsset(isDark: true);
        Assert.True(signInLight.IsBanner);
        Assert.Equal(new Uri("https://hub.example.com" + banner), signInLight.Uri);
        Assert.True(signInDark.IsBanner);
        Assert.Equal(new Uri("https://hub.example.com" + bannerDark), signInDark.Uri);
        Assert.False(signIn.ShowBrandText);

        // Icon-only Hero shows brand text in with_name, hides in replace_name
        signIn.ActiveBranding = new GateBranding("Oakwood", icon, "with_name", "oakwood");
        Assert.False(signIn.BrandingIsBanner);
        Assert.True(signIn.ShowBrandText);
        signIn.ActiveBranding = new GateBranding("Oakwood", icon, "replace_name", "oakwood");
        Assert.False(signIn.ShowBrandText);

        // 3. GatePickerItem switches dynamically on UpdateTheme, prefers banner in replace_name,
        //    and hides site name whenever a banner is rendered
        var bannerOnlyGate = new GateInfoDto("5550200", "Banner Gate", "", "admin", bannerUrl: banner, bannerDarkUrl: bannerDark);
        var pickerCard = new GatePickerItem(bannerOnlyGate, "https://hub.example.com", isDark: false);
        Assert.True(pickerCard.IsBanner);
        Assert.False(pickerCard.ShowSiteName);
        Assert.Equal(new Uri("https://hub.example.com" + banner), pickerCard.LogoUri);
        pickerCard.UpdateTheme(isDark: true);
        Assert.True(pickerCard.IsBanner);
        Assert.False(pickerCard.ShowSiteName);
        Assert.Equal(new Uri("https://hub.example.com" + bannerDark), pickerCard.LogoUri);
        pickerCard.MarkLogoLoadFailed();
        Assert.True(pickerCard.ShowSiteName);

        var replaceBothGate = new GateInfoDto(
            "5550201",
            "Wordmark Gate",
            "",
            "admin",
            logoUrl: icon,
            logoMode: "replace_name",
            logoDarkUrl: iconDark,
            bannerUrl: banner,
            bannerDarkUrl: bannerDark);
        var replacePickerCard = new GatePickerItem(replaceBothGate, "https://hub.example.com", isDark: false);
        Assert.True(replacePickerCard.IsBanner);
        Assert.Equal(new Uri("https://hub.example.com" + banner), replacePickerCard.LogoUri);
        Assert.False(replacePickerCard.ShowSiteName);
        replacePickerCard.UpdateTheme(isDark: true);
        Assert.True(replacePickerCard.IsBanner);
        Assert.Equal(new Uri("https://hub.example.com" + bannerDark), replacePickerCard.LogoUri);

        // 4. ResidentPortalViewModel resolves Compact Light vs Dark and obeys Option A logoMode
        var sseClient = new GateSseClient(httpClient, store);
        using var portalVm = new ResidentPortalViewModel(api, sseClient)
        {
            Me = new PortalMeReply
            {
                Gate = new PortalGateDto { PhoneNumber = "5550100", SiteName = "Oakwood" },
                LogoUrl = icon,
                LogoDarkUrl = iconDark,
                BannerUrl = banner,
                BannerDarkUrl = bannerDark,
                LogoMode = "with_name",
            },
        };
        Assert.Equal(new Uri("https://gate.example.com" + icon), portalVm.ResolveBrand(isDark: false).Uri);
        Assert.Equal(new Uri("https://gate.example.com" + iconDark), portalVm.ResolveBrand(isDark: true).Uri);
        Assert.False(portalVm.ResolveBrand(isDark: true).IsBanner);
        Assert.True(portalVm.ShowSiteName);

        portalVm.Me = new PortalMeReply
        {
            Gate = new PortalGateDto { PhoneNumber = "5550100", SiteName = "Oakwood" },
            LogoUrl = icon,
            LogoDarkUrl = iconDark,
            BannerUrl = banner,
            BannerDarkUrl = bannerDark,
            LogoMode = "replace_name",
        };
        Assert.Equal(new Uri("https://gate.example.com" + banner), portalVm.ResolveBrand(isDark: false).Uri);
        Assert.Equal(new Uri("https://gate.example.com" + bannerDark), portalVm.ResolveBrand(isDark: true).Uri);
        Assert.True(portalVm.ResolveBrand(isDark: true).IsBanner);
        Assert.False(portalVm.ShowSiteName);

        // 4b. StaffGateViewModel obeys Option A and raises LogoUri change when LogoMode toggles
        using var staffVm = new StaffGateViewModel(api, sseClient);
        staffVm.ApplyGateBranding(icon, iconDark, banner, bannerDark, "with_name");
        Assert.Equal(new Uri("https://gate.example.com" + icon), staffVm.LogoUri);
        Assert.True(staffVm.ShowSiteName);

        var staffChangedProps = new List<string?>();
        staffVm.PropertyChanged += (_, args) => staffChangedProps.Add(args.PropertyName);
        staffVm.LogoMode = "replace_name";
        Assert.Contains(nameof(StaffGateViewModel.LogoUri), staffChangedProps);
        Assert.Contains(nameof(StaffGateViewModel.ShowSiteName), staffChangedProps);
        Assert.Equal(new Uri("https://gate.example.com" + banner), staffVm.LogoUri);
        Assert.True(staffVm.ResolveBrand(isDark: true).IsBanner);
        Assert.Equal(new Uri("https://gate.example.com" + bannerDark), staffVm.ResolveBrand(isDark: true).Uri);
        Assert.False(staffVm.ShowSiteName);

        // 5. SystemSettingsViewModel: Live Preview obeys Option A, DirectSignIn hides hub slug on single-gate
        //    custom domain, shows HubOrigin-anchored slug on multi-gate, and deletes dark variants when toggled OFF + saved.
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var settingsVm = new SystemSettingsViewModel(api, bridgeLocks) { IsAdmin = true, GatePhone = "5550100" };
        settingsVm.ApplySessionContext(shell.Session);
        settingsVm.ApplyGateBranding(gate);

        Assert.False(settingsVm.ResolvePreviewAsset(BrandSurface.Compact, isDark: false).IsBanner);
        Assert.Equal(new Uri("https://gate.example.com" + icon), settingsVm.ResolvePreviewAsset(BrandSurface.Compact, isDark: false).Uri);
        Assert.Equal(new Uri("https://gate.example.com" + iconDark), settingsVm.ResolvePreviewAsset(BrandSurface.Compact, isDark: true).Uri);
        Assert.True(settingsVm.ResolvePreviewAsset(BrandSurface.Hero, isDark: false).IsBanner);

        settingsVm.ReplaceGateName = true;
        Assert.True(settingsVm.ResolvePreviewAsset(BrandSurface.Compact, isDark: false).IsBanner);
        Assert.Equal(new Uri("https://gate.example.com" + banner), settingsVm.ResolvePreviewAsset(BrandSurface.Compact, isDark: false).Uri);
        Assert.True(settingsVm.ResolvePreviewAsset(BrandSurface.Compact, isDark: true).IsBanner);
        Assert.Equal(new Uri("https://gate.example.com" + bannerDark), settingsVm.ResolvePreviewAsset(BrandSurface.Compact, isDark: true).Uri);
        settingsVm.ReplaceGateName = false;

        Assert.True(settingsVm.SeparateIconDarkVariant);
        Assert.True(settingsVm.SeparateBannerDarkVariant);
        Assert.True(settingsVm.DirectSignIn.HideHubSlug);
        Assert.Equal("https://gate.example.com", settingsVm.DirectSignIn.CustomDomainWebUrl);
        Assert.Null(settingsVm.DirectSignIn.HubSlugWebUrl);

        // Switch to multi-gate -> slug links appear anchored to HubOrigin (NOT gate.example.com!)
        settingsVm.SessionVerifiedGateCount = 3;
        Assert.False(settingsVm.DirectSignIn.HideHubSlug);
        Assert.Equal("https://hub.example.com/?gate=oakwood", settingsVm.DirectSignIn.HubSlugWebUrl);
        Assert.Equal("https://hub.example.com/open-app?gate=oakwood", settingsVm.DirectSignIn.HubSlugOpenAppUrl);

        // Banner allows >512 KB up to 1 MB, while Icon rejects >512 KB
        var bytes700Kb = new byte[700 * 1024];
        Assert.False(await settingsVm.UploadLogoAsync(bytes700Kb, "image/png", BrandSlots.Icon));
        Assert.Contains("512 KB", settingsVm.LogoErrorMessage);
        Assert.True(await settingsVm.UploadLogoAsync(bytes700Kb, "image/png", BrandSlots.Banner));
        Assert.Contains(BrandSlots.Banner, uploadedSlots);

        // Toggle OFF SeparateIconDarkVariant and save -> deletes icon_dark via DELETE ?slot=icon_dark
        settingsVm.ReplaceGateName = true;
        settingsVm.SeparateIconDarkVariant = false;
        Assert.True(await settingsVm.SaveLogoSettingsAsync());
        Assert.Contains(BrandSlots.IconDark, deletedSlots);
        Assert.Null(settingsVm.LogoDarkUrl);
        Assert.False(settingsVm.SeparateIconDarkVariant);
        Assert.True(settingsVm.SeparateBannerDarkVariant);
    }

    [Fact]
    public void GatePickerItem_ComputesLogoDimensionsThemeNotificationsAndFormattedPhone()
    {
        const string icon = "/api/branding/11111111111111111111111111111111";
        const string iconDark = "/api/branding/22222222222222222222222222222222";
        const string banner = "/api/branding/33333333333333333333333333333333";
        const string bannerDark = "/api/branding/44444444444444444444444444444444";

        // Banner item -> 48x300 max dimensions + formatted US 10-digit phone
        var bannerGate = new GateInfoDto(
            "2145550100",
            "Banner Estates",
            "",
            "admin",
            bannerUrl: banner,
            bannerDarkUrl: bannerDark);
        var bannerItem = new GatePickerItem(bannerGate, "https://hub.example.com", isDark: false);
        Assert.True(bannerItem.IsBanner);
        Assert.Equal(48.0, bannerItem.LogoMaxHeight);
        Assert.Equal(300.0, bannerItem.LogoMaxWidth);
        Assert.Equal("(214) 555-0100", bannerItem.FormattedPhoneNumber);

        // Theme change keeping IsBanner == true notifies LogoUri without spurious dimension notifications
        var bannerChanged = new List<string?>();
        bannerItem.PropertyChanged += (_, args) => bannerChanged.Add(args.PropertyName);
        bannerItem.UpdateTheme(isDark: true);
        Assert.Contains(nameof(GatePickerItem.LogoUri), bannerChanged);
        Assert.DoesNotContain(nameof(GatePickerItem.LogoMaxHeight), bannerChanged);
        Assert.DoesNotContain(nameof(GatePickerItem.LogoMaxWidth), bannerChanged);
        Assert.Equal(48.0, bannerItem.LogoMaxHeight);
        Assert.Equal(300.0, bannerItem.LogoMaxWidth);

        // Icon item -> 32x120 max dimensions
        var iconGate = new GateInfoDto(
            "12145550101",
            "Icon Gate",
            "",
            "viewer",
            logoUrl: icon,
            logoMode: "with_name");
        var iconItem = new GatePickerItem(iconGate, "https://hub.example.com", isDark: false);
        Assert.False(iconItem.IsBanner);
        Assert.Equal(32.0, iconItem.LogoMaxHeight);
        Assert.Equal(120.0, iconItem.LogoMaxWidth);
        Assert.Equal("1 (214) 555-0101", iconItem.FormattedPhoneNumber);

        // Theme switch flipping IsBanner (light banner -> dark icon -> light banner) raises LogoMaxHeight & LogoMaxWidth
        var mixedGate = new GateInfoDto(
            "5550102",
            "Mixed Gate",
            "",
            "operator",
            logoUrl: null,
            logoMode: "with_name",
            logoDarkUrl: iconDark,
            bannerUrl: banner,
            bannerDarkUrl: null);
        var mixedItem = new GatePickerItem(mixedGate, "https://hub.example.com", isDark: false);
        Assert.True(mixedItem.IsBanner);
        Assert.Equal(48.0, mixedItem.LogoMaxHeight);
        Assert.Equal(300.0, mixedItem.LogoMaxWidth);
        Assert.Equal("555-0102", mixedItem.FormattedPhoneNumber);

        var mixedChanged = new List<string?>();
        mixedItem.PropertyChanged += (_, args) => mixedChanged.Add(args.PropertyName);

        mixedItem.UpdateTheme(isDark: true);
        Assert.False(mixedItem.IsBanner);
        Assert.Equal(32.0, mixedItem.LogoMaxHeight);
        Assert.Equal(120.0, mixedItem.LogoMaxWidth);
        Assert.Contains(nameof(GatePickerItem.IsBanner), mixedChanged);
        Assert.Contains(nameof(GatePickerItem.LogoMaxHeight), mixedChanged);
        Assert.Contains(nameof(GatePickerItem.LogoMaxWidth), mixedChanged);
        Assert.Contains(nameof(GatePickerItem.ShowSiteName), mixedChanged);

        mixedChanged.Clear();
        mixedItem.UpdateTheme(isDark: false);
        Assert.True(mixedItem.IsBanner);
        Assert.Equal(48.0, mixedItem.LogoMaxHeight);
        Assert.Equal(300.0, mixedItem.LogoMaxWidth);
        Assert.Contains(nameof(GatePickerItem.IsBanner), mixedChanged);
        Assert.Contains(nameof(GatePickerItem.LogoMaxHeight), mixedChanged);
        Assert.Contains(nameof(GatePickerItem.LogoMaxWidth), mixedChanged);

        // Fallback phone formatting cases
        Assert.Equal("12345", GatePickerItem.FormatPhoneNumber("12345"));
        Assert.Equal(string.Empty, GatePickerItem.FormatPhoneNumber("   "));
        Assert.Equal("(214) 555-0100", GatePickerItem.FormatPhoneNumber("214-555-0100"));
    }

    [Fact]
    public async Task SocialLogin_SignInStartAndNativeCallbackExchange_AppliesSocialResidentSessionAndHiddenStaffBanner()
    {
        var store = new InMemorySessionStore();
        await store.SaveAsync(new SessionState("https://gate.example.com", null));

        var authenticated = false;
        string? exchangedCode = null;
        string? exchangedVerifier = null;

        var stub = new StubHttpMessageHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Get && path == "/api/session")
            {
                if (!authenticated)
                {
                    return StubHttpMessageHandler.JsonResponse("""
                        {
                          "user": null,
                          "setupRequired": false,
                          "social": [
                            { "id": "google", "kind": "google", "name": "Google", "googleClientId": "cid-1" },
                            { "id": "apple", "kind": "apple", "name": "Apple" }
                          ]
                        }
                        """);
                }

                return StubHttpMessageHandler.JsonResponse("""
                    {
                      "loggedIn": true,
                      "user": "hybriduser",
                      "isResidentOnly": true,
                      "authClass": "social_resident",
                      "accountSecurityLocked": true,
                      "hasHiddenStaffGates": true,
                      "gate": { "phoneNumber": "5550100", "siteName": "Oakwood", "role": "resident" },
                      "social": [
                        { "id": "google", "kind": "google", "name": "Google" }
                      ]
                    }
                    """);
            }

            if (req.Method == HttpMethod.Post && path == "/api/social/start")
            {
                return StubHttpMessageHandler.JsonResponse("""
                    {
                      "url": "https://hub.example.com/api/social/begin?t=social-ticket-1",
                      "nativeVerifier": "social-verifier-xyz"
                    }
                    """);
            }

            if (req.Method == HttpMethod.Post && path == "/api/social/native-exchange")
            {
                using var doc = JsonDocument.Parse(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                exchangedCode = doc.RootElement.GetProperty("code").GetString();
                exchangedVerifier = doc.RootElement.GetProperty("verifier").GetString();
                authenticated = true;
                return StubHttpMessageHandler.JsonResponse("""
                    {
                      "ok": true,
                      "sessionToken": "dks_social_resident_tok",
                      "authClass": "social_resident"
                    }
                    """);
            }

            return StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound);
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        using var shell = new AppShellViewModel(api, store, authHandler);
        var signIn = new SignInViewModel(api, store, shell) { ServerUrl = "https://gate.example.com" };

        await signIn.LoadServerInfoAsync();
        Assert.True(signIn.HasSocialProviders);
        Assert.Equal(2, signIn.SocialProviders.Count);

        string? launchedUrl = null;
        signIn.SocialLaunchRequested += (_, url) => launchedUrl = url;

        var returnedUrl = await signIn.StartSocialSignInAsync("google");
        Assert.Equal("https://hub.example.com/api/social/begin?t=social-ticket-1", returnedUrl);
        Assert.Equal(returnedUrl, launchedUrl);
        Assert.Equal("social-verifier-xyz", shell.PendingSocialVerifier);

        await shell.HandleDeepLinkAsync(new Uri("doorking://social/callback?code=SocialCode_987654"));

        Assert.Equal("SocialCode_987654", exchangedCode);
        Assert.Equal("social-verifier-xyz", exchangedVerifier);
        Assert.Null(shell.PendingSocialVerifier);
        Assert.Equal("dks_social_resident_tok", store.Current.Token);
        Assert.NotNull(shell.Session);
        Assert.Equal("social_resident", shell.Session!.AuthClass);
        Assert.True(shell.HasHiddenStaffGates);
        Assert.True(shell.AccountSecurityLocked);
        Assert.Equal(AppScreen.ResidentPortal, shell.CurrentScreen);

        var gatePicker = new GatePickerViewModel(api, store, shell);
        Assert.True(gatePicker.HasHiddenStaffGates);

        using var portal = new ResidentPortalViewModel(api, new GateSseClient(httpClient, store), shell);
        Assert.True(portal.HasHiddenStaffGates);
    }

    [Fact]
    public async Task SocialLogin_InviteCheckAndStartSocialInvite_ExposesAllowSocialLoginAndStoresVerifier()
    {
        var store = new InMemorySessionStore();
        string? capturedBody = null;

        var stub = new StubHttpMessageHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Post && path == "/api/invite/check")
            {
                return StubHttpMessageHandler.JsonResponse("""
                    {
                      "username": "newresident",
                      "email": "new@example.com",
                      "isResident": true,
                      "allowSocialLogin": true
                    }
                    """);
            }

            if (req.Method == HttpMethod.Get && path == "/api/session")
            {
                return StubHttpMessageHandler.JsonResponse("""
                    {
                      "user": null,
                      "social": [{ "id": "microsoft", "kind": "microsoft", "name": "Microsoft" }]
                    }
                    """);
            }

            if (req.Method == HttpMethod.Post && path == "/api/social/start")
            {
                capturedBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return StubHttpMessageHandler.JsonResponse("""
                    {
                      "url": "https://hub.example.com/api/social/begin?t=inv-ticket",
                      "nativeVerifier": "inv-verifier-123"
                    }
                    """);
            }

            return StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound);
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        using var shell = new AppShellViewModel(api, store, authHandler);
        var signIn = new SignInViewModel(api, store, shell);

        await signIn.LoadInviteAsync("https://gate.example.com", "InviteToken_0123456789");

        Assert.True(signIn.IsInviteMode);
        Assert.True(signIn.AllowSocialLogin);
        Assert.True(signIn.HasSocialProviders);
        Assert.Single(signIn.SocialProviders);

        var url = await signIn.StartSocialInviteAsync("microsoft", "InviteToken_0123456789");
        Assert.Equal("https://hub.example.com/api/social/begin?t=inv-ticket", url);
        Assert.Equal("inv-verifier-123", shell.PendingSocialVerifier);
        Assert.NotNull(capturedBody);
        Assert.Contains("\"provider\":\"microsoft\"", capturedBody);
        Assert.Contains("\"invite\":\"InviteToken_0123456789\"", capturedBody);
        Assert.Contains("\"native\":true", capturedBody);
    }

    [Fact]
    public async Task SocialLogin_AccountSettings_LoadsLinksUnlinksAndLocksSecurityWhenSocialResident()
    {
        var store = new InMemorySessionStore();
        await store.SaveAsync(new SessionState("https://gate.example.com", "dks_social_tok"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/me/social") => StubHttpMessageHandler.JsonResponse("""
                {
                  "enabled": true,
                  "providers": [
                    { "id": "google", "kind": "google", "name": "Google" },
                    { "id": "microsoft", "kind": "microsoft", "name": "Microsoft" }
                  ],
                  "identities": [
                    {
                      "provider": "google",
                      "providerKind": "google",
                      "providerName": "Google",
                      "subject": "sub-1",
                      "email": "res@gmail.com",
                      "linkedAt": "2026-12-01T12:00:00Z"
                    }
                  ],
                  "canLink": true,
                  "lockReason": null
                }
                """),
            ("POST", "/api/me/social/start") => StubHttpMessageHandler.JsonResponse("""
                {
                  "url": "https://hub.example.com/api/social/begin?t=link-ms"
                }
                """),
            ("DELETE", "/api/me/social/google/sub-1") => StubHttpMessageHandler.JsonResponse("""
                {
                  "identities": []
                }
                """),
            _ => StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound),
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        using var shell = new AppShellViewModel(api, store, authHandler);
        shell.Session = new SessionResponse
        {
            User = "hybriduser",
            IsResidentOnly = true,
            AuthClass = "social_resident",
            AccountSecurityLocked = true,
            HasHiddenStaffGates = true,
        };

        var vm = new AccountSettingsViewModel(api, store, shell);
        Assert.True(vm.AccountSecurityLocked);
        Assert.True(vm.HasHiddenStaffGates);

        await vm.LoadSocialAccountsAsync();
        Assert.True(vm.SocialEnabled);
        Assert.True(vm.CanLinkSocial);
        Assert.Equal(2, vm.SocialProviders.Count);
        Assert.Single(vm.SocialIdentities);
        Assert.Equal("res@gmail.com", vm.SocialIdentities[0].Email);

        var linkUrl = await vm.StartLinkSocialAsync("microsoft");
        Assert.Equal("https://hub.example.com/api/social/begin?t=link-ms", linkUrl);
        Assert.Contains("\"native\":true", stub.Requests[1].Body);

        await vm.UnlinkSocialAsync("google", "sub-1");
        Assert.Empty(vm.SocialIdentities);
        Assert.Equal("Social login unlinked.", vm.BannerMessage);
    }

    [Fact]
    public async Task SocialLogin_SignedInDeepLinkCallback_FiresSocialLinkCompletedAndRefreshesAccountSettings()
    {
        var store = new InMemorySessionStore();
        await store.SaveAsync(new SessionState("https://gate.example.com", "dks_user_tok"));

        var getSocialCalls = 0;
        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/me/social") => Execute(() =>
            {
                getSocialCalls++;
                return StubHttpMessageHandler.JsonResponse("""
                    {
                      "enabled": true,
                      "providers": [
                        { "id": "google", "kind": "google", "name": "Google" }
                      ],
                      "identities": [
                        {
                          "provider": "google",
                          "providerKind": "google",
                          "providerName": "Google",
                          "subject": "sub-google-1",
                          "email": "resident@gmail.com",
                          "linkedAt": "2026-12-04T12:00:00Z"
                        }
                      ],
                      "canLink": true,
                      "lockReason": null
                    }
                    """);
            }),
            _ => StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound),
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        using var shell = new AppShellViewModel(api, store, authHandler)
        {
            Session = new SessionResponse { LoggedIn = true, User = "resident1" },
        };

        string? receivedLinked = null;
        string? receivedError = null;
        var signInCallbackFired = false;
        var deepLinkFailedFired = false;
        shell.SocialLinkCompleted += (linked, err) =>
        {
            receivedLinked = linked;
            receivedError = err;
        };
        shell.SocialCallbackReceived += (_, _) => signInCallbackFired = true;
        shell.DeepLinkFailed += (_, _) => deepLinkFailedFired = true;

        await shell.HandleDeepLinkAsync(new Uri("doorking://social/callback?linked=google"));

        Assert.Equal("google", receivedLinked);
        Assert.Null(receivedError);
        Assert.False(signInCallbackFired);
        Assert.False(deepLinkFailedFired);

        var vm = new AccountSettingsViewModel(api, store, shell);
        await vm.HandleSocialLinkCompletedAsync(receivedLinked, receivedError);

        Assert.Equal(1, getSocialCalls);
        Assert.Single(vm.SocialIdentities);
        Assert.Equal("resident@gmail.com", vm.SocialIdentities[0].Email);
        Assert.Equal("Google was linked to your account.", vm.BannerMessage);
        Assert.Null(vm.ErrorMessage);

        // Signed-in error callback while PendingSocialVerifier is null routes to SocialLinkCompleted
        receivedLinked = "sentinel";
        receivedError = null;
        await shell.HandleDeepLinkAsync(new Uri(
            "doorking://social/callback?error=This+social+account+is+already+linked+to+another+user."));

        Assert.Null(receivedLinked);
        Assert.Equal("This social account is already linked to another DoorKing user.", receivedError);
        Assert.False(deepLinkFailedFired);

        await vm.HandleSocialLinkCompletedAsync(receivedLinked, receivedError);
        Assert.Equal(1, getSocialCalls); // did not re-fetch on error
        Assert.Null(vm.BannerMessage);
        Assert.Equal("This social account is already linked to another DoorKing user.", vm.ErrorMessage);
    }

    [Fact]
    public async Task SocialLogin_SignedOutOrSignInErrorCallback_MapsActionableErrorAndFiresDeepLinkFailed()
    {
        var store = new InMemorySessionStore();
        var stub = new StubHttpMessageHandler(_ =>
            StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound));

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        using var shell = new AppShellViewModel(api, store, authHandler)
        {
            PendingSocialVerifier = "active-signin-verifier",
        };

        var linkCompletedFired = false;
        string? failedReason = null;
        shell.SocialLinkCompleted += (_, _) => linkCompletedFired = true;
        shell.DeepLinkFailed += (_, reason) => failedReason = reason;

        await shell.HandleDeepLinkAsync(new Uri(
            "doorking://social/callback?error=This+email+also+manages+gates+as+staff."));

        Assert.False(linkCompletedFired);
        Assert.Null(shell.PendingSocialVerifier);
        Assert.NotNull(failedReason);
        Assert.Contains("manages gates as staff", failedReason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(failedReason, shell.ErrorMessage);
    }

    [Fact]
    public async Task SocialLogin_SystemSettings_LoadsAndSavesPortalAllowSocialLogin()
    {
        var store = new InMemorySessionStore();
        await store.SaveAsync(new SessionState("https://gate.example.com", "dks_admin_tok"));

        string? savedPrefsBody = null;
        var stub = new StubHttpMessageHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Get && path == "/api/gates/5550100/prefs")
            {
                return StubHttpMessageHandler.JsonResponse("""
                    {
                      "revision": "prev-1",
                      "residentPortal": {
                        "showSnapshots": true,
                        "allowRequests": true,
                        "requirePasskeyForBuzz": false,
                        "allowSocialLogin": false
                      }
                    }
                    """);
            }

            if (req.Method == HttpMethod.Put && path == "/api/gates/5550100/prefs")
            {
                savedPrefsBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return StubHttpMessageHandler.JsonResponse("""{"revision":"prev-2"}""");
            }

            return StubHttpMessageHandler.JsonResponse("""{"error":"Unexpected"}""", HttpStatusCode.NotFound);
        });

        using var authHandler = new DoorkingAuthHandler(store, stub);
        using var httpClient = new HttpClient(authHandler);
        var api = new DoorkingApiClient(httpClient, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks) { IsAdmin = true, GatePhone = "5550100" };

        Assert.True(vm.PortalAllowSocialLogin);

        var loaded = await api.GetPrefsAsync("5550100");
        var loadedPortal = (loaded.ResidentPortal ?? new ResidentPortalPrefsDto()) with { Enabled = true };
        vm.PrefsResource.AdoptRead(loaded with { Revision = loaded.Revision ?? "rev-1", ResidentPortal = loadedPortal });
        Assert.False(vm.PortalAllowSocialLogin);

        vm.SetPortalField("showSnapshots", "true");
        vm.SetPortalField("allowRequests", "true");
        vm.SetPortalField("requirePasskeyForBuzz", "false");
        vm.SetPortalField("allowSocialLogin", "true");
        await vm.SavePortalEditsAsync();

        Assert.True(vm.PortalAllowSocialLogin);
        Assert.NotNull(savedPrefsBody);
        Assert.Contains("\"allowSocialLogin\":true", savedPrefsBody);
    }

    [Fact]
    public async Task StaffGateViewModel_ImServerModem_SkipsRelayCalls()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "test-token"));

        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""));
        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var sse = new GateSseClient(httpClient, store);
        using var vm = new StaffGateViewModel(api, sse) { GatePhone = "5550100" };

        var gate = JsonSerializer.Deserialize(
            """{"phoneNumber":"5550100","connType":"im_server_modem","capabilities":{"liveRelays":false,"fullImageSync":false,"incrementalTransactions":true}}""",
            DoorkingJsonContext.Default.GateInfoDto);
        vm.ApplyGateConnection(gate);

        Assert.False(vm.SupportsLiveRelays);
        Assert.False(vm.UsesFullImageSync);
        Assert.Equal("Live relay control is not available for IM Server Modem connections.", vm.LiveRelaysUnavailableNote);

        await vm.RefreshRelaysAsync();
        await vm.SetRelayAsync(1, active: true);
        await vm.CancelRelayTimerAsync(1);

        Assert.DoesNotContain(stub.Requests, r => r.RequestUri!.AbsolutePath.Contains("/relays", StringComparison.Ordinal));
        Assert.Empty(vm.VisibleRelays);

        vm.ApplyGateConnection(gate! with { ConnType = "dks_data_ip", Capabilities = null });
        Assert.False(vm.SupportsLiveRelays);
        Assert.False(vm.UsesFullImageSync);
        vm.ApplyGateConnection(gate with
        {
            ConnType = "dks_data_ip",
            Capabilities = new GateCapabilities { LiveRelays = true, ServerInitiated = true, FullImageSync = true },
        });
        Assert.True(vm.SupportsLiveRelays);
        Assert.True(vm.UsesFullImageSync);
        Assert.Equal("This connection type syncs the full board image (131 KB) on send.", vm.FullImageSyncNote);
    }

    [Fact]
    public async Task ResidentPortalViewModel_NoLiveRelays_HidesBuzzAndKeepsEntryCode()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "test-token"));

        var stub = new StubHttpMessageHandler(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/portal/gates/5550100/me" => StubHttpMessageHandler.JsonResponse("""
                {
                  "gate": { "phoneNumber": "5550100", "siteName": "North Gate", "connType": "im_server_modem",
                            "capabilities": { "liveRelays": false, "fullImageSync": false, "incrementalTransactions": true } },
                  "units": [{ "directoryCode": "101", "name": "Unit 101" }],
                  "unit": { "directoryCode": "101", "name": "Unit 101", "entryCode": "4829" },
                  "portal": { "enabled": true, "buzzEnabled": false, "buzzRelayLabels": [{ "relay": 0, "name": "Main Gate" }] },
                  "reroll": { "usedToday": 0, "maxPerDay": 2, "remainingToday": 2 }
                }
                """),
            "/api/portal/gates/5550100/status" => StubHttpMessageHandler.JsonResponse(
                """{"available":true,"cooldownSeconds":0,"liveRelaysSupported":false}"""),
            "/api/portal/gates/5550100/activity" => StubHttpMessageHandler.JsonResponse("""{"rows":[],"showSnapshots":false}"""),
            "/api/portal/gates/5550100/requests" => StubHttpMessageHandler.JsonResponse("""{"requests":[]}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var sse = new GateSseClient(httpClient, store);
        using var vm = new ResidentPortalViewModel(api, sse);

        await vm.LoadAsync("5550100");

        Assert.False(vm.SupportsLiveRelays);
        Assert.Empty(vm.Relays);
        Assert.NotEmpty(vm.LiveRelaysUnavailableNote);
        Assert.Equal("101", vm.SelectedUnitCode);
        Assert.Equal("4829", vm.Me?.Unit.EntryCode);

        await vm.BuzzAsync(new BuzzRelayLabelDto { Relay = 0, Name = "Main Gate" });
        Assert.DoesNotContain(stub.Requests, r => r.RequestUri!.AbsolutePath.EndsWith("/buzz", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GatePickerViewModel_AddGateSendsConnTypeAndExposesGating()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "test-token"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("POST", "/api/gates") => StubHttpMessageHandler.JsonResponse("""{"ok":true}""", HttpStatusCode.Accepted),
            ("GET", "/api/gate-add") => StubHttpMessageHandler.JsonResponse(
                """{"job":{"state":"done","what":"residents","log":["Saved gate"]}}"""),
            ("GET", "/api/gates") => StubHttpMessageHandler.JsonResponse(
                """{"gates":[{"phoneNumber":"5550199","siteName":"West Gate","role":"admin","connType":"im_server_modem","capabilities":{"liveRelays":false,"fullImageSync":false,"incrementalTransactions":true}}]}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var vm = new GatePickerViewModel(api, store);

        Assert.Equal(4, vm.ConnTypeOptions.Count);
        var started = await vm.AddGateAsync(
            new AddGateRequest("5550199", "1234", "dks-user", "dks-pass") { ConnType = "im_server_modem" });
        Assert.True(started);

        var post = Assert.Single(stub.Requests, r => r.Method == HttpMethod.Post);
        Assert.Contains("\"connType\":\"im_server_modem\"", post.Body);

        await vm.PollGateAddJobAsync();
        var item = Assert.Single(vm.Gates);
        var pickerItem = new GatePickerItem(item, "https://gate.example.com");
        Assert.False(pickerItem.SupportsLiveRelays);
        Assert.Equal("IM Server Modem", pickerItem.ConnTypeLabel);
    }

    [Fact]
    public async Task SystemSettingsViewModel_ConnTypeChangeWaitsForCheckingPull()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "test-token"));

        var saved = false;
        var jobPolls = 0;
        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("PUT", "/api/gates/5550100/login") => Execute(() =>
            {
                saved = true;
                return StubHttpMessageHandler.JsonResponse("""{"checking":true}""", HttpStatusCode.Accepted);
            }),
            ("GET", "/api/gates/5550100/job") => StubHttpMessageHandler.JsonResponse(
                (++jobPolls) == 1 ? """{"state":"running","what":"residents"}""" : """{"state":"done","what":"residents"}"""),
            ("GET", "/api/gates/5550100/login") => StubHttpMessageHandler.JsonResponse(saved
                ? """{"dksUser":"dks-user","dksPasswordSet":true,"connType":"im_server_modem","capabilities":{"liveRelays":false,"fullImageSync":false,"incrementalTransactions":true}}"""
                : """{"dksUser":"dks-user","dksPasswordSet":true}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks)
        {
            GatePhone = "5550100",
            GateLoginCheckPollInterval = TimeSpan.FromMilliseconds(1),
        };
        vm.LoginResource.AdoptRead(new GateLoginDto { Revision = "lrev-1", DksUser = "dks-user", DksPasswordSet = true, ConnType = ConnTypes.DksCellular });

        await vm.SaveGateLoginAsync(new GateLoginUpdateRequest("dks-user", connType: "im_server_modem"));

        var put = Assert.Single(stub.Requests, r => r.Method == HttpMethod.Put);
        Assert.Contains("\"connType\":\"im_server_modem\"", put.Body);
        Assert.Equal(2, jobPolls);
        Assert.False(vm.IsGateLoginChecking);
        Assert.Equal("im_server_modem", vm.GateLogin?.ConnType);
        Assert.False(vm.LiveRelaysSupported);
        Assert.Equal("Gate login saved. Connection type: IM Server Modem.", vm.BannerMessage);
    }

    [Fact]
    public async Task GatePickerViewModel_DirectLinks_FollowTransportsValidateAndOmitDksFields()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "test-token"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("POST", "/api/gates") => StubHttpMessageHandler.JsonResponse("""{"ok":true}""", HttpStatusCode.Accepted),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var vm = new GatePickerViewModel(api, store);

        var tcpRequest = new AddGateRequest("  ", "1234", "ignored-user", "ignored-pass", connType: ConnTypes.NetworkTcp, netHost: " gate.local ");
        Assert.DoesNotContain(vm.ConnTypeOptions, o => o.IsDirect);
        Assert.False(await vm.AddGateAsync(tcpRequest));
        Assert.Contains("not enabled", vm.ErrorMessage);
        Assert.Empty(stub.Requests);

        vm.Transports = new TransportsInfo(networkEnabled: true, allowedPorts: [1040, 2040], serialEnabled: true);
        Assert.Equal(6, vm.ConnTypeOptions.Count);
        Assert.Equal("Allowed ports: 1040, 2040", vm.AllowedPortsHint);

        Assert.Equal(
            "Gate host is required for a network link.",
            vm.GetAddGateValidationError(tcpRequest with { NetHost = " " }));
        Assert.Equal(
            "Gate port must be a whole number from 1 to 65535.",
            vm.GetAddGateValidationError(tcpRequest with { NetPort = 70000 }));
        Assert.Contains(
            "Serial device is required",
            vm.GetAddGateValidationError(new AddGateRequest(null, "1234", null, null, connType: ConnTypes.Rs232)));
        Assert.Equal(
            "Gate phone number or DKS System Phone is required.",
            vm.GetAddGateValidationError(new AddGateRequest(null, "1234", "u", "p")));
        Assert.Null(vm.GetAddGateValidationError(new AddGateRequest(null, "1234", "u", "p", dksPhone: "5550123")));

        var serial = GatePickerViewModel.NormalizeAddGateRequest(
            new AddGateRequest(null, "1234", "u", "p", connType: ConnTypes.Rs232, serialDevice: "COM3"));
        Assert.Null(serial.SerialBaud);
        Assert.Null(serial.DksUser);
        Assert.Null(serial.DksPassword);

        Assert.True(await vm.AddGateAsync(tcpRequest));
        var post = Assert.Single(stub.Requests, r => r.Method == HttpMethod.Post);
        Assert.Contains("\"connType\":\"network_tcp\"", post.Body);
        Assert.Contains("\"netHost\":\"gate.local\"", post.Body);
        Assert.Contains("\"netPort\":1040", post.Body);
        Assert.DoesNotContain("phoneNumber", post.Body);
        Assert.DoesNotContain("dksUser", post.Body);
        Assert.DoesNotContain("dksPassword", post.Body);
    }

    [Fact]
    public async Task SystemSettingsViewModel_DirectLinks_KeepCurrentTypeAndValidateLinkFields()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "test-token"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("PUT", "/api/gates/5550100/login") => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            ("GET", "/api/gates/5550100/login") => StubHttpMessageHandler.JsonResponse(
                """{"dksUser":"","dksPasswordSet":false,"connType":"rs232","serialDevice":"COM3","serialBaud":19200,"capabilities":{"liveRelays":true,"fullImageSync":true,"incrementalTransactions":false}}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks) { GatePhone = "5550100" };

        vm.ApplySessionContext(new SessionResponse { Transports = new TransportsInfo(networkEnabled: true, allowedPorts: [1040]) });
        Assert.Empty(vm.ConnTypeOptions);
        vm.GateLogin = new GateLoginDto
        {
            Capabilities = new GateCapabilities
            {
                AllowedConnTypes = [ConnTypes.DksCellular, ConnTypes.NetworkTcp, ConnTypes.Rs232],
                SerialBauds = [9600, 19200],
            },
        };
        Assert.Contains(vm.ConnTypeOptions, o => o.Value == ConnTypes.NetworkTcp);
        Assert.DoesNotContain(vm.ConnTypeOptions, o => o.Value == ConnTypes.Rs232);
        Assert.Equal("Allowed ports: 1040", vm.AllowedPortsHint);

        vm.LoginResource.AdoptRead(vm.GateLogin with
        {
            Revision = "lrev-1",
            ConnType = ConnTypes.Rs232,
            SerialDevice = "COM3",
            SerialBaud = 19200,
            Capabilities = vm.GateLogin.Capabilities! with { LiveRelays = true },
        });
        Assert.Contains(vm.ConnTypeOptions, o => o.Value == ConnTypes.Rs232);
        Assert.True(vm.LiveRelaysSupported);
        Assert.Equal("RS-232 Direct", vm.GateConnTypeLabel);

        Assert.Null(vm.GetGateLoginValidationError(new GateLoginUpdateRequest(null, masterCode: "1234")));
        Assert.Equal(
            "Gate host is required for a network link.",
            vm.GetGateLoginValidationError(new GateLoginUpdateRequest(null, connType: ConnTypes.NetworkTcp)));
        Assert.Equal(
            "Serial baud rate must be 9600 or 19200.",
            vm.GetGateLoginValidationError(new GateLoginUpdateRequest(null, serialBaud: 4800)));
        Assert.Equal(
            "DKS Cloud username is required.",
            vm.GetGateLoginValidationError(new GateLoginUpdateRequest(null, connType: ConnTypes.DksCellular)));

        await vm.SaveGateLoginAsync(new GateLoginUpdateRequest(null, connType: ConnTypes.NetworkTcp));
        Assert.Equal("Gate host is required for a network link.", vm.ErrorMessage);
        Assert.DoesNotContain(stub.Requests, r => r.Method == HttpMethod.Put);

        await vm.SaveGateLoginAsync(new GateLoginUpdateRequest(null, serialDevice: "COM4", serialBaud: 9600));
        var put = Assert.Single(stub.Requests, r => r.Method == HttpMethod.Put);
        Assert.Contains("\"serialDevice\":\"COM4\"", put.Body);
        Assert.Contains("\"serialBaud\":9600", put.Body);
        Assert.DoesNotContain("dksUser", put.Body);
        Assert.Null(vm.ErrorMessage);
        Assert.Equal("COM3", vm.GateLogin?.SerialDevice);
    }

    [Fact]
    public async Task SystemSettingsViewModel_SwitchBetweenDksCloudTypes_KeepsStoredPassword()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "test-token"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("PUT", "/api/gates/5550100/login") => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            ("GET", "/api/gates/5550100/login") => StubHttpMessageHandler.JsonResponse(
                """{"dksUser":"dks-user","dksPasswordSet":true,"connType":"dks_data_ip"}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks)
        {
            GatePhone = "5550100",
        };
        vm.LoginResource.AdoptRead(new GateLoginDto { Revision = "lrev-1", DksUser = "dks-user", DksPasswordSet = true, ConnType = ConnTypes.DksCellular });

        var request = new GateLoginUpdateRequest("dks-user", connType: ConnTypes.DksDataIp);
        Assert.Null(vm.GetGateLoginValidationError(request));
        Assert.Equal(
            "DKS Cloud password is required.",
            new SystemSettingsViewModel(api, bridgeLocks)
            {
                GateLogin = new GateLoginDto { ConnType = ConnTypes.NetworkTcp, DksPasswordSet = true },
            }.GetGateLoginValidationError(request));

        await vm.SaveGateLoginAsync(request);

        Assert.Null(vm.ErrorMessage);
        var put = Assert.Single(stub.Requests, r => r.Method == HttpMethod.Put);
        Assert.Contains("\"connType\":\"dks_data_ip\"", put.Body);
        Assert.DoesNotContain("dksPassword", put.Body);
        Assert.DoesNotContain("masterCode", put.Body);
        Assert.Equal(ConnTypes.DksDataIp, vm.GateLogin?.ConnType);
    }

    [Fact]
    public async Task StaffGateViewModel_LocalSerial_BlocksServerInitiatedPullSendAndRelays()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "[redacted]"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("POST", "/api/gates/9000001/pull") => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            ("GET", "/api/gates/9000001/job") => StubHttpMessageHandler.JsonResponse("""{"state":"running","what":"snapshots"}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var sseClient = new GateSseClient(httpClient, store);
        using var vm = new StaffGateViewModel(api, sseClient) { GatePhone = "9000001" };

        var localGate = new GateInfoDto(
            "9000001",
            siteName: "Shop Gate",
            connType: ConnTypes.LocalSerial,
            capabilities: new GateCapabilities(liveRelays: false, fullImageSync: true, incrementalTransactions: false, serverInitiated: false));
        vm.ApplyGateConnection(localGate);

        Assert.False(vm.SupportsServerInitiated);
        Assert.False(vm.SupportsLiveRelays);
        Assert.Equal(ConnTypeHelper.LocalSerialSyncNote, vm.ServerInitiatedUnavailableNote);
        Assert.Equal(ConnTypeHelper.LocalSerialLiveRelaysUnavailableNote, vm.LiveRelaysUnavailableNote);

        await vm.StartPullAsync("residents");
        Assert.Equal(ConnTypeHelper.LocalSerialSyncNote, vm.ErrorMessage);
        await vm.StartPullAsync("transactions");
        Assert.Equal(ConnTypeHelper.LocalSerialSyncNote, vm.ErrorMessage);
        await vm.LoadSendPreviewAsync();
        Assert.Equal(ConnTypeHelper.LocalSerialSyncNote, vm.ErrorMessage);
        await vm.ConfirmSendAsync();
        Assert.Equal(ConnTypeHelper.LocalSerialSyncNote, vm.ErrorMessage);
        await vm.SetRelayAsync(1, active: true);
        Assert.Empty(stub.Requests);

        // Camera snapshot pulls remain allowed from the server.
        await vm.StartPullAsync("snapshots");
        Assert.Contains(stub.Requests, r => r.Method == HttpMethod.Post && r.RequestUri?.AbsolutePath == "/api/gates/9000001/pull");
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task SystemSettingsViewModel_LocalSerial_PreservesConnTypeAllowsBaudAndRejectsMasterCode()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "[redacted]"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("PUT", "/api/gates/9000001/login") => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
            ("GET", "/api/gates/9000001/login") => StubHttpMessageHandler.JsonResponse(
                """{"connType":"local_serial","serialBaud":9600,"capabilities":{"liveRelays":false,"fullImageSync":true,"incrementalTransactions":false,"serverInitiated":false}}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks)
        {
            GatePhone = "9000001",
        };
        vm.LoginResource.AdoptRead(new GateLoginDto
        {
            Revision = "lrev-1",
            ConnType = ConnTypes.LocalSerial,
            SerialBaud = 19200,
            Capabilities = new GateCapabilities(liveRelays: false, fullImageSync: true, incrementalTransactions: false, serverInitiated: false, serialBauds: [9600, 19200]),
        });

        Assert.False(vm.SupportsServerInitiated);
        Assert.False(vm.LiveRelaysSupported);
        Assert.Equal("Local RS-232 (Web Serial)", vm.GateConnTypeLabel);
        Assert.Contains(vm.ConnTypeOptions, o => o.Value == ConnTypes.LocalSerial);

        // Unverified master code change is rejected with a clear Web Serial message.
        var masterCodeErr = vm.GetGateLoginValidationError(new GateLoginUpdateRequest(null, masterCode: "4321", serialBaud: 9600));
        Assert.Equal(ConnTypeHelper.LocalSerialMasterCodeError, masterCodeErr);
        await vm.SaveGateLoginAsync(new GateLoginUpdateRequest(null, masterCode: "4321", serialBaud: 9600));
        Assert.Equal(ConnTypeHelper.LocalSerialMasterCodeError, vm.ErrorMessage);
        Assert.DoesNotContain(stub.Requests, r => r.Method == HttpMethod.Put);

        // Switching to DKS Cellular still demands DKS credentials.
        Assert.Equal(
            "DKS Cloud username is required.",
            vm.GetGateLoginValidationError(new GateLoginUpdateRequest(null, connType: ConnTypes.DksCellular)));

        // Baud-only update succeeds cleanly via PUT /login without DKS fields.
        await vm.SaveGateLoginAsync(new GateLoginUpdateRequest(null, serialBaud: 9600));
        Assert.Null(vm.ErrorMessage);
        var put = Assert.Single(stub.Requests, r => r.Method == HttpMethod.Put);
        Assert.Contains("\"serialBaud\":9600", put.Body);
        Assert.DoesNotContain("dksUser", put.Body);
        Assert.DoesNotContain("masterCode", put.Body);
        Assert.Equal(ConnTypes.LocalSerial, vm.GateLogin?.ConnType);
        Assert.Equal(9600, vm.GateLogin?.SerialBaud);
    }

    [Fact]
    public async Task SchedulesViewModel_LocalSerial_AllowsSnapshotsOnly()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "[redacted]"));

        var stub = new StubHttpMessageHandler(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("POST", "/api/gates/9000001/schedules") => StubHttpMessageHandler.JsonResponse(
                """{"id":"sch-snap","days":[1,2,3],"time":"02:00","actions":["snapshots"],"enabled":true}""",
                HttpStatusCode.Created),
            ("GET", "/api/gates/9000001/schedules") => StubHttpMessageHandler.JsonResponse(
                """{"schedules":[{"id":"sch-snap","days":[1,2,3],"time":"02:00","actions":["snapshots"],"enabled":true}]}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var httpClient = new HttpClient(stub);
        var api = new DoorkingApiClient(httpClient, store);
        var vm = new SchedulesViewModel(api) { GatePhone = "9000001" };
        vm.ApplyGateConnection(new GateInfoDto("9000001", connType: ConnTypes.LocalSerial));

        Assert.False(vm.SupportsServerInitiated);
        Assert.Equal(ConnTypeHelper.LocalSerialSchedulesNote, vm.ServerInitiatedUnavailableNote);

        var blocked = await vm.CreateScheduleAsync(new ScheduleInputDto([1, 2, 3], "02:00", ["residents"], true));
        Assert.Null(blocked);
        Assert.Equal(ConnTypeHelper.LocalSerialSchedulesNote, vm.ErrorMessage);
        Assert.Empty(stub.Requests);

        var allowed = await vm.CreateScheduleAsync(new ScheduleInputDto([1, 2, 3], "02:00", ["snapshots"], true));
        Assert.NotNull(allowed);
        Assert.Null(vm.ErrorMessage);
        Assert.Single(vm.Schedules);
    }

    [Fact]
    public async Task GatePickerViewModel_SerialBridge_ValidatesAndKeepsBridgeFields()
    {
        var (api, _, http) = NewBridgeTestClients(_ => StubHttpMessageHandler.JsonResponse("""{"ok":true}""", HttpStatusCode.Accepted));
        using var _http = http;
        var vm = new GatePickerViewModel(api, new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: "x")))
        {
            Transports = new TransportsInfo { BridgeEnabled = true },
        };

        var request = new AddGateRequest(
            null, "1234", "ignored", "ignored",
            connType: ConnTypes.SerialBridge,
            netHost: "ignored",
            bridgeDevice: " A1B2C3D4E5F60718 ",
            bridgeClaimCode: "abcd2345",
            bridgeName: " Main bridge ");

        var normalized = GatePickerViewModel.NormalizeAddGateRequest(request);
        Assert.Equal("a1b2c3d4e5f60718", normalized.BridgeDevice);
        Assert.Equal("ABCD-2345", normalized.BridgeClaimCode);
        Assert.Equal("Main bridge", normalized.BridgeName);
        Assert.Null(normalized.DksUser);
        Assert.Null(normalized.NetHost);
        Assert.Null(vm.GetAddGateValidationError(request));

        Assert.Contains("16 hexadecimal", vm.GetAddGateValidationError(request with { BridgeDevice = "a1b2" }));
        Assert.Contains("XXXX-XXXX", vm.GetAddGateValidationError(request with { BridgeClaimCode = "ABCD" }));
        Assert.Contains("XXXX-XXXX", vm.GetAddGateValidationError(request with { BridgeClaimCode = "ABCD-ILOU" }));

        // Bridge fields never leak into other connection types.
        var cellular = GatePickerViewModel.NormalizeAddGateRequest(request with { ConnType = ConnTypes.DksCellular });
        Assert.Null(cellular.BridgeDevice);
        Assert.Null(cellular.BridgeClaimCode);

        var json = JsonSerializer.Serialize(normalized, DoorkingJsonContext.Default.AddGateRequest);
        Assert.Contains("\"bridgeClaimCode\":\"ABCD-2345\"", json);
        Assert.Contains("\"bridgeName\":\"Main bridge\"", json);
    }

    [Fact]
    public async Task SystemSettingsViewModel_SerialBridgeGateLogin_NeedsAClaimedBridge()
    {
        var (api, _, http) = NewBridgeTestClients(req => req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath.EndsWith("/bridges", StringComparison.Ordinal)
            ? StubHttpMessageHandler.JsonResponse("""{"bridges":[{"id":"a1b2","displayId":"A1B2","name":"Gate","state":"assigned","online":true,"registeredBy":"alice","registeredAt":"t"}]}""")
            : StubHttpMessageHandler.JsonResponse("""{"ok":true}"""));
        using var _http = http;
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks)
        {
            GatePhone = "5550100",
            Transports = new TransportsInfo { BridgeEnabled = true },
            GateLogin = new GateLoginDto { ConnType = ConnTypes.DksCellular, DksUser = "u" },
        };
        var request = new GateLoginUpdateRequest(null, connType: ConnTypes.SerialBridge);

        Assert.Equal("Claim a bridge first", vm.GetGateLoginValidationError(request));
        Assert.Null(vm.GetGateLoginValidationError(request with { BridgeDevice = "a1b2" }));

        await vm.LoadBridgesAsync();
        Assert.Null(vm.GetGateLoginValidationError(request));

        var body = JsonSerializer.Serialize(request with { BridgeDevice = "a1b2" }, DoorkingJsonContext.Default.GateLoginUpdateRequest);
        Assert.Contains("\"connType\":\"serial_bridge\"", body);
        Assert.Contains("\"bridgeDevice\":\"a1b2\"", body);
        Assert.DoesNotContain("dksUser", body);
    }

    private static (DoorkingApiClient Api, GateSseClient Sse, HttpClient Http) NewBridgeTestClients(
        Func<HttpRequestMessage, HttpResponseMessage> handler)
    {
        var store = new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com", Token: "[redacted]]"));
        var http = new HttpClient(new StubHttpMessageHandler(handler));
        return (new DoorkingApiClient(http, store), new GateSseClient(http, store), http);
    }

    [Fact]
    public void BridgeRowItem_ShowsUpdateBadgeAndCapabilityGatedIdentify()
    {
        var bridge = new BridgeDeviceInfo
        {
            Id = "dev1",
            DisplayId = "DEV1",
            Name = "Main",
            State = BridgeWire.StateAssigned,
            Online = true,
            BoardVariant = BridgeWire.BoardP4Eth,
            KeySource = BridgeWire.KeyEcdsaEfuse,
            Firmware = "1.2.0",
            Features = ["identify_led"],
        };
        var latest = new GithubBridgeOtaVariant { BoardVariant = BridgeWire.BoardP4Eth, Version = "1.3.0" };

        var row = new BridgeRowItem(bridge, latest);
        Assert.True(row.HasUpdate);
        Assert.Equal("Update v1.3.0", row.UpdateBadgeText);
        Assert.True(row.CanIdentify);
        Assert.Equal("Online", row.StatusText);
        Assert.Contains("ECDSA eFuse", row.DetailText);
        Assert.Contains("ESP32-P4-ETH", row.DetailText);

        var current = new BridgeRowItem(bridge with { Firmware = "1.3.0", Features = [] }, latest);
        Assert.False(current.HasUpdate);
        Assert.False(current.CanIdentify);
    }

    [Fact]
    public async Task SystemSettingsViewModel_UnknownConnType_IsReadOnlyAndBridgeSectionFollowsTransports()
    {
        var (api, _, http) = NewBridgeTestClients(_ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""));
        using var _http = http;
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks);

        Assert.True(vm.IsConnTypeKnown);
        Assert.False(vm.ShowBridgeSection);

        vm.Transports = new TransportsInfo { BridgeEnabled = true };
        Assert.True(vm.ShowBridgeSection);

        vm.GateLogin = new GateLoginDto { ConnType = "quantum_link" };
        Assert.False(vm.IsConnTypeKnown);
        Assert.False(vm.ShowBridgeSection);
        Assert.Equal("Manage this gate's connection from the web app.", SystemSettingsViewModel.UnknownConnTypeNote);

        vm.Transports = null;
        vm.GateLogin = new GateLoginDto { ConnType = ConnTypes.SerialBridge };
        Assert.True(vm.ShowBridgeSection);
    }

    [Fact]
    public async Task SystemSettingsViewModel_Bridges_LoadClaimAndRequireCompleteClaimForm()
    {
        var (api, _, http) = NewBridgeTestClients(req => (req.Method.Method, req.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/gates/5550100/bridges") => StubHttpMessageHandler.JsonResponse(
                """{"bridges":[{"id":"dev1","displayId":"DEV1","name":"Main","state":"assigned","online":true,"boardVariant":"p4-eth","firmware":"1.0.0","registeredBy":"a","registeredAt":"x"}]}"""),
            ("GET", "/api/bridge/ota-releases/github-latest") => StubHttpMessageHandler.JsonResponse(
                """{"repo":"r","tag":"v1.1.0","version":"1.1.0","releaseUrl":"u","variants":[{"boardVariant":"p4-eth","version":"1.1.0","filename":"f","size":1,"sha256":"s","alreadyImported":false}]}"""),
            ("POST", "/api/gates/5550100/bridges") => StubHttpMessageHandler.JsonResponse("""{"bridge":null}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });
        using var _http = http;
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks) { GatePhone = "5550100", Transports = new TransportsInfo { BridgeEnabled = true } };

        await vm.LoadBridgesAsync();
        var row = Assert.Single(vm.Bridges);
        Assert.True(row.HasUpdate);
        Assert.Equal("Update v1.1.0", row.UpdateBadgeText);

        Assert.Equal(ClaimBridgeResult.Failed, await vm.ClaimBridgeAsync("dev2", "Spare", "abcd"));
        Assert.Contains("XXXX-XXXX", vm.BridgeErrorMessage);

        Assert.Equal(ClaimBridgeResult.Claimed, await vm.ClaimBridgeAsync("dev2", "Spare", "abcd1234"));
    }

    [Fact]
    public async Task StaffGateViewModel_BridgeUnsafeSection_BlocksConfirmSendAndOfflineJobIsFlagged()
    {
        var (api, sse, http) = NewBridgeTestClients(_ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""));
        using var _http = http;
        using var vm = new StaffGateViewModel(api, sse);
        vm.ApplyGateConnection(new GateInfoDto("5550100", capabilities: new GateCapabilities { WritesEnabled = true }));

        vm.SendPreview = new SendPreviewDto { BridgeUnsafeSection = "cards" };
        Assert.False(vm.CanConfirmSend);
        Assert.Contains("cannot safely send", vm.BridgeUnsafeWarning);

        vm.SendPreview = new SendPreviewDto();
        Assert.True(vm.CanConfirmSend);
        Assert.Equal(string.Empty, vm.BridgeUnsafeWarning);

        vm.CurrentJob = new JobDto { State = "failed", LinkOffline = true };
        Assert.True(vm.IsLinkOffline);
        Assert.NotEqual(string.Empty, vm.LinkOfflineNote);
    }

    [Fact]
    public void ResidentPortalViewModel_OfflineBusyReason_MarksGateOffline()
    {
        var (api, sse, http) = NewBridgeTestClients(_ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""));
        using var _http = http;
        using var vm = new ResidentPortalViewModel(api, sse);

        vm.Status = new PortalStatusReply { Available = false, BusyReason = "offline" };
        Assert.True(vm.IsGateOffline);
        Assert.Equal("Gate offline", ResidentPortalViewModel.GateOfflineText);

        vm.Status = new PortalStatusReply { Available = false, BusyReason = "busy" };
        Assert.False(vm.IsGateOffline);
    }

    [Fact]
    public void HistoryAndGatePicker_MapBridgeLoginMethodAndSerialBridgeAddGate()
    {
        Assert.Equal("Bridge device", HistoryViewModel.FormatEventAction("bridge"));
        Assert.Equal("passkey", HistoryViewModel.FormatEventAction(" passkey "));

        var normalized = GatePickerViewModel.NormalizeAddGateRequest(
            new AddGateRequest(null, "1234", "u", "p", connType: ConnTypes.SerialBridge, dksPhone: "555"));
        Assert.Equal(ConnTypes.SerialBridge, normalized.ConnType);
        Assert.Null(normalized.DksUser);
        Assert.Null(normalized.DksPhone);
        Assert.Null(normalized.BridgeDevice);
    }

    [Fact]
    public async Task GatePickerViewModel_Wave4CapabilitiesStaleDropNormalizeAndBadges()
    {
        var firstReply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondReply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var callCount = 0;
        var store = new InMemorySessionStore(new SessionState("https://gate.example.com", "dks_test_token"));
        using var http = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Interlocked.Increment(ref callCount) == 1 ? firstReply.Task : secondReply.Task));
        var api = new DoorkingApiClient(http, store);
        var vm = new GatePickerViewModel(api, store)
        {
            Transports = new TransportsInfo { NetworkEnabled = true, SerialEnabled = true },
        };

        var task1 = vm.FetchAddGateCapabilitiesAsync(SystemFamilies.Series30);
        var task2 = vm.FetchAddGateCapabilitiesAsync(SystemFamilies.Series4e);

        secondReply.SetResult(StubHttpMessageHandler.JsonResponse(
            """{"connType":"rs232","capabilities":{"systemFamily":"series4e","allowedConnTypes":["rs232"],"serialBauds":[9600],"supportsMemPlus":true}}"""));
        var reply2 = await task2;
        Assert.NotNull(reply2);

        firstReply.SetResult(StubHttpMessageHandler.JsonResponse(
            """{"connType":"network_tcp","capabilities":{"systemFamily":"series30","allowedConnTypes":["network_tcp"],"serialBauds":[19200],"supportsMemPlus":false}}"""));
        Assert.Null(await task1);

        Assert.Equal(SystemFamilies.Series4e, vm.AddGateCapabilities.SystemFamily);
        Assert.Equal([ConnTypes.Rs232], vm.ConnTypeOptions.Select(o => o.Value));
        Assert.Equal([9600], vm.AvailableSerialBauds);
        Assert.True(vm.SupportsMemPlus);

        var cleared = GatePickerViewModel.NormalizeAddGateRequest(
            new AddGateRequest("5550100", "1234", "u", "p", systemFamily: SystemFamilies.Series4e, boardModel: " ", boardRevision: "B", memPlus: "Y"),
            supportsMemPlus: false);
        Assert.Null(cleared.BoardModel);
        Assert.Null(cleared.BoardRevision);
        Assert.Null(cleared.MemPlus);

        var s30Item = new GatePickerItem(new GateInfoDto("1", systemFamily: SystemFamilies.Series30), "https://gate.example.com");
        var s4eItem = new GatePickerItem(new GateInfoDto("2", systemFamily: SystemFamilies.Series4e), "https://gate.example.com");
        var s1812Item = new GatePickerItem(new GateInfoDto("3", systemFamily: SystemFamilies.Series1812), "https://gate.example.com");
        Assert.False(s30Item.ShowFamilyBadge);
        Assert.Equal(string.Empty, s30Item.FamilyBadgeText);
        Assert.True(s4eItem.ShowFamilyBadge);
        Assert.Equal("Series 4E", s4eItem.FamilyBadgeText);
        Assert.True(s1812Item.ShowFamilyBadge);
        Assert.Equal("Series 1812", s1812Item.FamilyBadgeText);
    }

    [Fact]
    public async Task SystemSettingsViewModel_Wave4RelayHolds409PreserveConfigApbAndConnectionEvent()
    {
        var holdDeleteStatus = HttpStatusCode.OK;
        var loginSaveStatus = HttpStatusCode.Conflict;
        string? prefsBody = null;
        var getLoginCalls = 0;

        var store = new InMemorySessionStore(new SessionState("https://gate.example.com", "dks_test_token"));
        var stub = new StubHttpMessageHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Delete && path == "/api/gates/5550100/relays/1/hold-record")
            {
                return holdDeleteStatus == HttpStatusCode.OK
                    ? StubHttpMessageHandler.JsonResponse("""{"relayHolds":[{"phone":"5550100","relay":0,"releaseAt":null,"setBy":"a","createdAt":"t","attempts":0}]}""")
                    : StubHttpMessageHandler.JsonResponse("""{"error":"Hold record missing"}""", HttpStatusCode.NotFound);
            }

            if (req.Method == HttpMethod.Put && path == "/api/gates/5550100/login")
            {
                return loginSaveStatus == HttpStatusCode.Conflict
                    ? StubHttpMessageHandler.JsonResponse("""{"error":"Refused due to hold"}""", HttpStatusCode.Conflict)
                    : StubHttpMessageHandler.JsonResponse("""{"changed":true,"checking":false}""");
            }

            if (req.Method == HttpMethod.Get && path == "/api/gates/5550100/login")
            {
                getLoginCalls++;
                return loginSaveStatus == HttpStatusCode.OK
                    ? StubHttpMessageHandler.JsonResponse("""{"connType":"dks_cellular","systemFamily":"series4e","boardModel":"1815","boardRevision":"B","memPlus":"Y","capabilities":{"systemFamily":"series4e","supportsApb":false,"supportsMemPlus":true}}""")
                    : StubHttpMessageHandler.JsonResponse("""{"connType":"dks_cellular","systemFamily":"series30","boardModel":"1835","relayHolds":[{"phone":"5550100","relay":2,"releaseAt":null,"setBy":"b","createdAt":"t","attempts":1}]}""");
            }

            if (req.Method == HttpMethod.Get && path == "/api/session")
            {
                return StubHttpMessageHandler.JsonResponse("""{"loggedIn":true,"user":"admin","gate":{"phoneNumber":"5550100","connType":"dks_cellular","systemFamily":"series4e","boardModel":"1815","boardRevision":"B","memPlus":"Y","openableRelays":[0,2],"capabilities":{"systemFamily":"series4e","supportsApb":false,"supportsMemPlus":true}}}""");
            }

            if (req.Method == HttpMethod.Put && path == "/api/gates/5550100/prefs")
            {
                prefsBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return StubHttpMessageHandler.JsonResponse("""{"revision":"prev-2","gateConfig":{"antiPassBack":"N"}}""");
            }

            if (req.Method == HttpMethod.Get && path == "/api/gates/5550100/prefs")
            {
                return StubHttpMessageHandler.JsonResponse("""{"revision":"prev-1"}""");
            }

            return StubHttpMessageHandler.JsonResponse("""{"error":"Not found"}""", HttpStatusCode.NotFound);
        });
        using var http = new HttpClient(stub);
        var api = new DoorkingApiClient(http, store);
        using var auth = new DoorkingAuthHandler(store, stub);
        using var shell = new AppShellViewModel(api, store, auth);
        var initialGate = new GateInfoDto("5550100", connType: ConnTypes.DksCellular, systemFamily: SystemFamilies.Series4e, boardModel: "1815", openableRelays: [1]);
        shell.Session = new SessionResponse { LoggedIn = true, User = "admin", Gate = initialGate };
        shell.ActiveGate = initialGate;
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks, shell) { IsAdmin = true, GatePhone = "5550100" };

        var originalLogin = new GateLoginDto
        {
            Revision = "lrev-1",
            DksUser = "testuser",
            DksPasswordSet = true,
            ConnType = ConnTypes.DksCellular,
            SystemFamily = SystemFamilies.Series4e,
            BoardModel = "1815",
            Capabilities = new GateCapabilities { SystemFamily = SystemFamilies.Series4e, SupportsApb = false, SupportsMemPlus = true },
            RelayHolds = [new RelayHoldDto { Phone = "5550100", Relay = 1 }],
        };
        vm.LoginResource.AdoptRead(originalLogin);
        Assert.Equal(1, Assert.Single(vm.RelayHolds).Relay);

        await vm.RemoveRelayHoldRecordAsync(1);
        Assert.Equal(0, Assert.Single(vm.RelayHolds).Relay);

        holdDeleteStatus = HttpStatusCode.NotFound;
        await vm.RemoveRelayHoldRecordAsync(1);
        Assert.Equal(2, Assert.Single(vm.RelayHolds).Relay);
        Assert.Contains("Hold record missing", vm.ErrorMessage);

        var callsBefore409 = getLoginCalls;
        await vm.SaveGateLoginAsync(new GateLoginUpdateRequest(null, connType: ConnTypes.DksCellular, boardModel: "1817"));
        Assert.Equal(callsBefore409 + 1, getLoginCalls);
        Assert.Same(originalLogin, vm.GateLogin);
        Assert.Same(initialGate, shell.ActiveGate);
        Assert.Equal(2, Assert.Single(vm.RelayHolds).Relay);
        Assert.Contains("Refused due to hold", vm.ErrorMessage);

        vm.PrefsResource.AdoptRead(new GatePrefsDto { Revision = "prev-1" });
        vm.SetGateConfigField("antiPassBack", "Y");
        await vm.SaveGateConfigEditsAsync();
        Assert.Null(prefsBody);
        Assert.False(vm.GateConfigDraft.TryGetEdit("antiPassBack", out _));

        loginSaveStatus = HttpStatusCode.OK;
        await vm.SaveGateLoginAsync(new GateLoginUpdateRequest(null, connType: ConnTypes.DksCellular, boardModel: "1815", boardRevision: "B", memPlus: "Y"));
        Assert.Equal("1815", shell.ActiveGate!.BoardModel);
        Assert.Equal("B", shell.ActiveGate.BoardRevision);
        Assert.Equal("Y", shell.ActiveGate.MemPlus);
        Assert.Equal([0, 2], shell.ActiveGate.OpenableRelays);
        Assert.Null(vm.WarningMessage);
    }

    [Fact]
    public async Task BoardSettingsViewModel_Wave4EntryCodeRangeErrorsAndRequiresVisibility()
    {
        var saveCalled = false;
        var store = new InMemorySessionStore(new SessionState("https://gate.example.com", "dks_test_token"));
        using var http = new HttpClient(new StubHttpMessageHandler(_ =>
        {
            saveCalled = true;
            return StubHttpMessageHandler.JsonResponse("""{"changedBlocks":[]}""");
        }));
        var api = new DoorkingApiClient(http, store);
        var vm = new BoardSettingsViewModel(api) { GatePhone = "5550100" };
        vm.ApplyGateCapabilities(new GateCapabilities { SystemFamily = SystemFamilies.Series4e, SupportsRelay0 = false, SupportsOutsideLineDigit = false });

        Assert.False(vm.IsSettingVisible(new GateSettingRowDto { Key = "outsideLine", Requires = "supportsOutsideLineDigit" }));
        Assert.True(vm.IsSettingVisible(new GateSettingRowDto { Key = "siteName", Requires = null }));

        vm.SetDraftValue("relay1EntryCodeRangeFrom", "1000");
        Assert.True(vm.HasRelayEntryCodeRangeErrors);
        Assert.True(vm.RelayEntryCodeRangeErrors.ContainsKey(1));

        var reply = await vm.SaveDraftsAsync();
        Assert.Null(reply);
        Assert.False(saveCalled);
        Assert.NotNull(vm.ErrorMessage);
    }

    [Fact]
    public async Task StaffAndPortalAndShell_Wave4ConflictBlockersNotesSanitizeAndProfilePropagation()
    {
        string? sendBody = null;
        string? updateBody = null;
        var store = new InMemorySessionStore(new SessionState("https://gate.example.com", "dks_test_token"));
        using var http = new HttpClient(new StubHttpMessageHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Post && path == "/api/gates/5550100/send")
            {
                sendBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
            }

            if (req.Method == HttpMethod.Get && path == "/api/gates/5550100/job")
            {
                return StubHttpMessageHandler.JsonResponse("""{"state":"running"}""");
            }

            if (req.Method == HttpMethod.Put && path == "/api/gates/5550100/residents/101")
            {
                updateBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
            }

            if (req.Method == HttpMethod.Get && path == "/api/gates/5550100/residents")
            {
                return StubHttpMessageHandler.JsonResponse("""{"residents":[]}""");
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        }));
        var api = new DoorkingApiClient(http, store);
        var sse = new GateSseClient(http, store);
        using var staff = new StaffGateViewModel(api, sse) { GatePhone = "5550100" };
        staff.ApplyGateConnection(new GateInfoDto(
            "5550100",
            connType: ConnTypes.DksCellular,
            systemFamily: SystemFamilies.Series30,
            boardRevision: "B",
            capabilities: new GateCapabilities
            {
                SystemFamily = SystemFamilies.Series30,
                ServerInitiated = true,
                WritesEnabled = true,
                LiveRelays = false,
                LiveRelaysReason = "boardRevision",
                SupportsCards = false,
                SupportsSecurityLevels = false,
                SupportsElevators = false,
                SupportsAreaCodes = false,
                SupportsHiddenDirectory = false,
                SupportsDeviceTypes = false,
                SupportsResidentTimeZones = false,
            }));

        Assert.Contains("revision B", staff.LiveRelaysUnavailableNote);

        staff.CurrentJob = new JobDto { State = "failed", ErrorCode = JobErrorCodes.BoardChangedOutOfBand, Error = "External edit" };
        Assert.True(staff.IsOutOfBandConflict);
        Assert.Equal("External edit", staff.OutOfBandErrorMessage);

        staff.SendPreview = new SendPreviewDto
        {
            SendBlockers =
            [
                new SendBlockerDto
                {
                    Source = SendBlockerSources.BoardProfile,
                    Code = "RELAY0_UNSUPPORTED",
                    Change = new SendChangeDto { Key = "relay0", Label = "R0", Change = "blocked" },
                    Message = "Relay 0 not supported",
                },
            ],
        };
        Assert.True(staff.HasSendBlockers);
        Assert.False(staff.CanConfirmSend);
        await staff.ConfirmSendAsync();
        Assert.Null(sendBody);
        Assert.Contains("Send blocked", staff.ErrorMessage);

        var oobHash = new string('c', 64);
        staff.SendPreview = new SendPreviewDto { DiffHash = oobHash };
        Assert.True(staff.CanConfirmSend);
        await staff.OverwriteOutOfBandAsync(staff.OutOfBandConflict!, expectedDiffHash: null, staff.SendPreviewGateEventVersion);
        Assert.Null(sendBody);
        await staff.OverwriteOutOfBandAsync(staff.OutOfBandConflict!, oobHash, staff.SendPreviewGateEventVersion);
        Assert.Equal($"{{\"confirm\":true,\"forceOverwrite\":true,\"expectedDiffHash\":\"{oobHash}\"}}", sendBody);

        staff.Residents.Add(new ResidentRowDto { DirectoryCode = "101", Name = "Alice", Cards = ["111", "222"] });
        await staff.UpdateResidentAsync("101", new ResidentEditRequest
        {
            Name = "Alice",
            Cards = ["111", "999"],
            SecurityLevel = "2",
            ElevatorRef = "1",
            Floor = "3",
            AreaCode = "555",
            Hidden = true,
            DevType = "card",
            DeviceNumber = "123",
            DeviceOnly = true,
            TimeZones = [1],
        });
        Assert.NotNull(updateBody);
        using (var doc = JsonDocument.Parse(updateBody!))
        {
            var root = doc.RootElement;
            Assert.Equal<string>(["111"], root.GetProperty("cards").EnumerateArray().Select(e => e.GetString()!).ToArray());
            Assert.True(!root.TryGetProperty("securityLevel", out var sec) || sec.ValueKind == JsonValueKind.Null);
            Assert.True(!root.TryGetProperty("elevatorRef", out var elv) || elv.ValueKind == JsonValueKind.Null);
            Assert.True(!root.TryGetProperty("floor", out var flr) || flr.ValueKind == JsonValueKind.Null);
            Assert.True(!root.TryGetProperty("areaCode", out var ac) || ac.ValueKind == JsonValueKind.Null);
            Assert.True(!root.TryGetProperty("hidden", out var hid) || hid.ValueKind == JsonValueKind.Null);
            Assert.True(!root.TryGetProperty("devType", out var dt) || dt.ValueKind == JsonValueKind.Null);
            Assert.True(!root.TryGetProperty("deviceNumber", out var dn) || dn.ValueKind == JsonValueKind.Null);
            Assert.True(!root.TryGetProperty("deviceOnly", out var doProp) || doProp.ValueKind == JsonValueKind.Null);
            Assert.True(!root.TryGetProperty("timeZones", out var tz) || tz.ValueKind == JsonValueKind.Null);
        }

        using var portal = new ResidentPortalViewModel(api, sse);
        portal.Me = new PortalMeReply
        {
            Gate = new PortalGateDto
            {
                SystemFamily = SystemFamilies.Series30,
                Capabilities = new GateCapabilities { LiveRelays = false, LiveRelaysReason = "boardRevision", SystemFamily = SystemFamilies.Series30 },
            },
        };
        Assert.Equal("Live relay control is not available on this gate.", portal.LiveRelaysUnavailableNote);
        Assert.DoesNotContain("revision", portal.LiveRelaysUnavailableNote, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Gate login", portal.LiveRelaysUnavailableNote, StringComparison.OrdinalIgnoreCase);

        using var auth = new DoorkingAuthHandler(store, new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse("""{"ok":true}""")));
        using var shell = new AppShellViewModel(api, store, auth);
        var initialGate = new GateInfoDto("5550100", connType: ConnTypes.DksCellular, systemFamily: SystemFamilies.Series30, boardModel: "1835", boardRevision: "G", memPlus: "Y");
        shell.Session = new SessionResponse
        {
            LoggedIn = true,
            Gate = initialGate,
        };
        shell.ActiveGate = initialGate;

        await shell.ApplySavedGateConnectionAsync("5550100", new GateLoginDto
        {
            ConnType = ConnTypes.DksCellular,
            Capabilities = new GateCapabilities { SystemFamily = SystemFamilies.Series30 },
            BoardModel = "1835",
            BoardRevision = "G",
            MemPlus = "Y",
        });
        Assert.Equal("1835", shell.ActiveGate!.BoardModel);
        Assert.Equal("G", shell.ActiveGate.BoardRevision);
        Assert.Equal("Y", shell.ActiveGate.MemPlus);

        await shell.ApplySavedGateConnectionAsync("5550100", new GateLoginDto
        {
            ConnType = ConnTypes.DksCellular,
            Capabilities = new GateCapabilities { SystemFamily = SystemFamilies.Series30 },
            BoardModel = "1835",
            BoardRevision = "G",
            MemPlus = null,
        });
        Assert.Null(shell.ActiveGate.MemPlus);
        Assert.Equal("1835", shell.ActiveGate.BoardModel);

        await shell.ApplySavedGateConnectionAsync("5550100", new GateLoginDto
        {
            ConnType = ConnTypes.DksCellular,
            Capabilities = new GateCapabilities { SystemFamily = SystemFamilies.Series30 },
            BoardModel = null,
            BoardRevision = null,
            MemPlus = null,
        });
        Assert.Null(shell.ActiveGate.BoardModel);
        Assert.Null(shell.ActiveGate.BoardRevision);
        Assert.Null(shell.ActiveGate.MemPlus);
    }

    [Fact]
    public async Task SystemSettingsViewModel_SaveTrackerEnabledAsync_AllowsDisablingWhenProfileDisablesTracker()
    {
        var prefsCalls = 0;
        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri?.AbsolutePath == "/api/gates/5550100/prefs")
            {
                prefsCalls++;
                return StubHttpMessageHandler.JsonResponse("""{"revision":"prev-2","tracker":{"enabled":false,"tracker1":false,"tracker2":false}}""");
            }

            if (req.Method == HttpMethod.Get && req.RequestUri?.AbsolutePath == "/api/gates/5550100/prefs")
            {
                return StubHttpMessageHandler.JsonResponse("""{"revision":"prev-1"}""");
            }

            return StubHttpMessageHandler.JsonResponse("""{}""");
        });
        var store = new InMemorySessionStore(new SessionState("https://gate.example.com", "dks_test_token"));
        using var http = new HttpClient(handler);
        var api = new DoorkingApiClient(http, store);
        using var bridgeLocks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(api, bridgeLocks)
        {
            IsAdmin = true,
            GatePhone = "5550100",
            GateLogin = new GateLoginDto
            {
                ConnType = ConnTypes.ImServerModem,
                SystemFamily = SystemFamilies.Series4e,
                Capabilities = new GateCapabilities { SystemFamily = SystemFamilies.Series4e, SupportsTracker = false },
            },
        };
        vm.PrefsResource.AdoptRead(new GatePrefsDto { Revision = "prev-1" });

        await vm.SaveTrackerEnabledAsync(true);
        Assert.Equal(0, prefsCalls);

        await vm.SaveTrackerEnabledAsync(false);
        Assert.Equal(1, prefsCalls);
        Assert.Equal("Tracker expansion disabled.", vm.BannerMessage);
    }

    [Fact]
    public Task SystemSettingsAndShell_Wave4R1LateSaveRefreshNavigation409AndWarning() =>
        SingleThreadSyncContext.RunAsync(async () =>
        {
            var gateAPutStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseGateAPut = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var sessionRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseSession = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var sessionCalls = 0;
            var sessionStatus = HttpStatusCode.OK;
            var delayGateAPut = false;
            var delaySession = false;
            var sessionResponseJson = """{"loggedIn":true,"user":"other","boardModels":[{"model":"9999","systemFamily":"series30"}],"boardRevisions":["Z"],"gate":{"phoneNumber":"5550100","connType":"dks_cellular","systemFamily":"series4e","boardModel":"1815","boardRevision":"B","memPlus":"Y","openableRelays":[0,2,5],"capabilities":{"systemFamily":"series4e","supportsMemPlus":true}}}""";

            var store = new InMemorySessionStore(new SessionState("https://gate.example.com", "dks_test_token"));
            var stub = new StubHttpMessageHandler(async (req, _) =>
            {
                var path = req.RequestUri!.AbsolutePath;
                if (req.Method == HttpMethod.Put && path == "/api/gates/5550100/login")
                {
                    if (delayGateAPut)
                    {
                        gateAPutStarted.TrySetResult();
                        await releaseGateAPut.Task;
                    }

                    return StubHttpMessageHandler.JsonResponse("""{"changed":true,"checking":false}""");
                }

                if (req.Method == HttpMethod.Get && path == "/api/gates/5550100/login")
                {
                    return StubHttpMessageHandler.JsonResponse("""{"connType":"dks_cellular","systemFamily":"series4e","boardModel":"1815","boardRevision":"B","memPlus":"Y","capabilities":{"systemFamily":"series4e","supportsMemPlus":true}}""");
                }

                if (req.Method == HttpMethod.Put && path == "/api/session/gate")
                {
                    return StubHttpMessageHandler.JsonResponse("""{"gate":{"phoneNumber":"5550200","connType":"network_tcp","systemFamily":"series30","boardModel":"1837","openableRelays":[3]}}""");
                }

                if (req.Method == HttpMethod.Get && path == "/api/session")
                {
                    sessionCalls++;
                    if (delaySession)
                    {
                        sessionRequested.TrySetResult();
                        await releaseSession.Task;
                    }

                    return sessionStatus == HttpStatusCode.OK
                        ? StubHttpMessageHandler.JsonResponse(sessionResponseJson)
                        : StubHttpMessageHandler.JsonResponse("""{"error":"session boom"}""", sessionStatus);
                }

                return StubHttpMessageHandler.JsonResponse("""{"error":"Not found"}""", HttpStatusCode.NotFound);
            });

            using var http = new HttpClient(stub);
            var api = new DoorkingApiClient(http, store);
            using var auth = new DoorkingAuthHandler(store, stub);
            using var shell = new AppShellViewModel(api, store, auth);
            using var bridgeLocks = new BridgeAdminLockRegistry();
            var vm = new SystemSettingsViewModel(api, bridgeLocks, shell) { IsAdmin = true, GatePhone = "5550100" };

            var gateA = new GateInfoDto("5550100", connType: ConnTypes.DksCellular, systemFamily: SystemFamilies.Series30, boardModel: "1835", openableRelays: [1]);
            var gateB = new GateInfoDto("5550200", connType: ConnTypes.NetworkTcp, systemFamily: SystemFamilies.Series30, boardModel: "1837", openableRelays: [3]);
            var origModels = new List<BoardModelInfoDto> { new("1835", SystemFamilies.Series30) };
            var origRevs = new List<string> { "A" };
            shell.Session = new SessionResponse { LoggedIn = true, User = "admin", BoardModels = origModels, BoardRevisions = origRevs, Gate = gateA };
            shell.ActiveGate = gateA;

            // 1. Late gate A save leaves active gate B unchanged in both ViewModel and shell.
            delayGateAPut = true;
            vm.LoginResource.AdoptRead(new GateLoginDto { Revision = "rev-1", DksUser = "testuser", DksPasswordSet = true, ConnType = ConnTypes.DksCellular, SystemFamily = SystemFamilies.Series30, BoardModel = "1835" });
            var lateSave = vm.SaveGateLoginAsync(new GateLoginUpdateRequest(null, connType: ConnTypes.DksCellular, boardModel: "1815", boardRevision: "B", memPlus: "Y"));
            await gateAPutStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var gateBLogin = new GateLoginDto { ConnType = ConnTypes.NetworkTcp, SystemFamily = SystemFamilies.Series30, BoardModel = "1837" };
            vm.GatePhone = "5550200";
            vm.GateLogin = gateBLogin;
            shell.ActiveGate = gateB;
            shell.Session = shell.Session with { Gate = gateB };
            releaseGateAPut.TrySetResult();
            await lateSave;

            Assert.Same(gateBLogin, vm.GateLogin);
            Assert.Same(gateB, shell.ActiveGate);
            Assert.Equal("5550200", shell.ActiveGate.PhoneNumber);
            Assert.Equal(0, sessionCalls);

            // 2. Profile save picks up refreshed OpenableRelays without replacing Session non-gate fields.
            delayGateAPut = false;
            vm.GatePhone = "5550100";
            vm.LoginResource.AdoptRead(new GateLoginDto { Revision = "rev-1", DksUser = "testuser", DksPasswordSet = true, ConnType = ConnTypes.DksCellular, SystemFamily = SystemFamilies.Series30, BoardModel = "1835" });
            shell.ActiveGate = gateA;
            shell.Session = new SessionResponse { LoggedIn = true, User = "admin", BoardModels = origModels, BoardRevisions = origRevs, Gate = gateA };
            await vm.SaveGateLoginAsync(new GateLoginUpdateRequest(null, connType: ConnTypes.DksCellular, boardModel: "1815", boardRevision: "B", memPlus: "Y"));

            Assert.Equal(1, sessionCalls);
            Assert.Equal([0, 2, 5], shell.ActiveGate.OpenableRelays);
            Assert.Equal("admin", shell.Session.User);
            Assert.Same(origModels, shell.Session.BoardModels);
            Assert.Same(origRevs, shell.Session.BoardRevisions);
            Assert.Null(vm.WarningMessage);

            // 3. Session refresh superseded by navigation is dropped.
            delaySession = true;
            shell.ActiveGate = gateA;
            shell.Session = new SessionResponse { LoggedIn = true, User = "admin", Gate = gateA };
            var applyTask = shell.ApplySavedGateConnectionAsync("5550100", new GateLoginDto
            {
                ConnType = ConnTypes.DksCellular,
                Capabilities = new GateCapabilities { SystemFamily = SystemFamilies.Series4e, SupportsMemPlus = true },
                BoardModel = "1815",
                BoardRevision = "B",
                MemPlus = "Y",
            });
            await sessionRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await shell.OpenGateAsync(gateB);
            releaseSession.TrySetResult();
            await applyTask;

            Assert.Equal("5550200", shell.ActiveGate.PhoneNumber);
            Assert.Equal([3], shell.ActiveGate.OpenableRelays);

            // 4. Failed GET /api/session after saved login populates WarningMessage while keeping updated GateLogin.
            delaySession = false;
            sessionStatus = HttpStatusCode.InternalServerError;
            vm.GatePhone = "5550100";
            vm.LoginResource.AdoptRead(new GateLoginDto { Revision = "rev-1", DksUser = "testuser", DksPasswordSet = true, ConnType = ConnTypes.DksCellular, SystemFamily = SystemFamilies.Series30, BoardModel = "1835" });
            shell.ActiveGate = gateA;
            shell.Session = new SessionResponse { LoggedIn = true, User = "admin", Gate = gateA };
            await vm.SaveGateLoginAsync(new GateLoginUpdateRequest(null, connType: ConnTypes.DksCellular, boardModel: "1815", boardRevision: "B", memPlus: "Y"));

            Assert.Equal("1815", vm.GateLogin.BoardModel);
            Assert.Contains("Saved the gate connection, but could not refresh relays:", vm.WarningMessage);
        });

    [Fact]
    public async Task AddDoorkingCore_InjectsSingletonAppShellIntoSystemSettingsViewModel()
    {
        var store = new InMemorySessionStore(new SessionState("https://gate.example.com", "dks_test_token"));
        var stub = new StubHttpMessageHandler(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/gates/5550100/login" when req.Method == HttpMethod.Put =>
                StubHttpMessageHandler.JsonResponse("""{"changed":true,"checking":false}"""),
            "/api/gates/5550100/login" when req.Method == HttpMethod.Get =>
                StubHttpMessageHandler.JsonResponse("""{"connType":"dks_cellular","systemFamily":"series4e","boardModel":"1815","boardRevision":"C","memPlus":"Y","capabilities":{"systemFamily":"series4e","supportsMemPlus":true}}"""),
            "/api/session" when req.Method == HttpMethod.Get =>
                StubHttpMessageHandler.JsonResponse("""{"loggedIn":true,"user":"admin","gate":{"phoneNumber":"5550100","connType":"dks_cellular","systemFamily":"series4e","boardModel":"1815","boardRevision":"C","memPlus":"Y","openableRelays":[0,1],"capabilities":{"systemFamily":"series4e","supportsMemPlus":true}}}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"ok":true}"""),
        });

        using var http = new HttpClient(stub);
        var services = new ServiceCollection();
        services.AddSingleton<ISessionStore>(store);
        services.AddSingleton(new DoorkingApiClient(http, store));
        services.AddDoorkingCore();

        using var provider = services.BuildServiceProvider();
        var shell = provider.GetRequiredService<AppShellViewModel>();
        var settings = provider.GetRequiredService<SystemSettingsViewModel>();
        var gate = new GateInfoDto("5550100", connType: ConnTypes.DksCellular, systemFamily: SystemFamilies.Series30, boardModel: "1835", openableRelays: [2]);
        shell.Session = new SessionResponse { LoggedIn = true, User = "admin", Gate = gate };
        shell.ActiveGate = gate;
        settings.IsAdmin = true;
        settings.GatePhone = "5550100";
        settings.LoginResource.AdoptRead(new GateLoginDto { Revision = "lrev-1", DksUser = "testuser", DksPasswordSet = true, ConnType = ConnTypes.DksCellular, SystemFamily = SystemFamilies.Series30, BoardModel = "1835" });

        await settings.SaveGateLoginAsync(new GateLoginUpdateRequest(null, connType: ConnTypes.DksCellular, boardModel: "1815", boardRevision: "C", memPlus: "Y"));

        Assert.Equal("1815", shell.ActiveGate!.BoardModel);
        Assert.Equal("C", shell.ActiveGate.BoardRevision);
        Assert.Equal([0, 1], shell.ActiveGate.OpenableRelays);
    }

    [Fact]
    public async Task StaffGateViewModel_OverwriteOutOfBandAsync_RefusesStaleKeyWithZeroSendRequests()
    {
        var sendCalls = 0;
        var store = new InMemorySessionStore(new SessionState("https://gate.example.com", "dks_test_token"));
        using var http = new HttpClient(new StubHttpMessageHandler(req =>
        {
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/api/gates/5550100/send")
            {
                sendCalls++;
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        }));
        var api = new DoorkingApiClient(http, store);
        var sse = new GateSseClient(http, store);
        using var staff = new StaffGateViewModel(api, sse) { GatePhone = "5550100" };
        staff.ApplyGateConnection(new GateInfoDto(
            "5550100",
            connType: ConnTypes.DksCellular,
            systemFamily: SystemFamilies.Series30,
            capabilities: new GateCapabilities { SystemFamily = SystemFamilies.Series30, ServerInitiated = true, WritesEnabled = true }));

        staff.CurrentJob = new JobDto
        {
            State = "failed",
            ErrorCode = JobErrorCodes.BoardChangedOutOfBand,
            Error = "External edit",
            StartedAt = "2026-12-22T14:00:00Z",
            FinishedAt = "2026-12-22T14:00:05Z",
        };
        var staleKey = staff.OutOfBandConflict!;

        // Simulate SSE replacing CurrentJob with a newer job before overwrite confirmation runs.
        staff.CurrentJob = new JobDto
        {
            State = "failed",
            ErrorCode = JobErrorCodes.BoardChangedOutOfBand,
            Error = "Newer external edit",
            StartedAt = "2026-12-22T14:01:00Z",
            FinishedAt = "2026-12-22T14:01:05Z",
        };

        await staff.OverwriteOutOfBandAsync(staleKey, expectedDiffHash: null);

        Assert.Equal(0, sendCalls);
        Assert.Equal("The gate's status changed. Review it before overwriting.", staff.ErrorMessage);
    }

    [Fact]
    public async Task GatePickerViewModel_FetchAddGateCapabilitiesAsync_DropsSupersededAndHandlesErrors()
    {
        var requests = new List<string>();
        var firstTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var callCount = 0;

        var store = new InMemorySessionStore(new SessionState("https://gate.example.com", "dks_test_token"));
        using var http = new HttpClient(new StubHttpMessageHandler((req, _) =>
        {
            requests.Add(req.RequestUri!.Query);
            var n = Interlocked.Increment(ref callCount);
            return n switch
            {
                1 => firstTcs.Task,
                2 => secondTcs.Task,
                _ => Task.FromResult(StubHttpMessageHandler.JsonResponse("""{"error":"caps down"}""", HttpStatusCode.InternalServerError)),
            };
        }));
        var api = new DoorkingApiClient(http, store);
        var vm = new GatePickerViewModel(api, store);

        // Overlapping requests: keep only newest reply, older returns null.
        var firstTask = vm.FetchAddGateCapabilitiesAsync(SystemFamilies.Series30, ConnTypes.DksCellular);
        Assert.False(vm.HasAddGateCapabilities);
        var secondTask = vm.FetchAddGateCapabilitiesAsync(SystemFamilies.Series4e, ConnTypes.DksCellular);

        secondTcs.SetResult(StubHttpMessageHandler.JsonResponse("""{"connType":"network_tcp","capabilities":{"systemFamily":"series4e","supportsMemPlus":true}}"""));
        var secondReply = await secondTask;
        Assert.NotNull(secondReply);
        Assert.Equal(ConnTypes.NetworkTcp, secondReply!.ConnType);
        Assert.True(vm.HasAddGateCapabilities);
        Assert.Equal(SystemFamilies.Series4e, vm.AddGateCapabilities.SystemFamily);

        // Superseded failure returns null without throwing or clobbering the newer successful reply.
        firstTcs.SetException(new HttpRequestException("old request failed"));
        var firstReply = await firstTask;
        Assert.Null(firstReply);
        Assert.True(vm.HasAddGateCapabilities);
        Assert.Equal(SystemFamilies.Series4e, vm.AddGateCapabilities.SystemFamily);

        // Failed newest request rethrows and leaves HasAddGateCapabilities false with EmptyRestricted.
        await Assert.ThrowsAsync<DoorkingApiException>(() =>
            vm.FetchAddGateCapabilitiesAsync(SystemFamilies.Series4e, ConnTypes.NetworkTcp));
        Assert.False(vm.HasAddGateCapabilities);
        Assert.Equal(GateCapabilities.EmptyRestricted, vm.AddGateCapabilities);

        Assert.Equal(3, requests.Count);
        Assert.All(requests, query => Assert.Contains("fallbackConnType=true", query, StringComparison.Ordinal));
    }

    [Fact]
    public async Task BoardSettingsViewModel_Wave4R1GuardsHiddenDraftsAndPrunesOnCapabilityFlip()
    {
        var store = new InMemorySessionStore(new SessionState("https://gate.example.com", "dks_test_token"));
        using var http = new HttpClient(new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse("""
            {
              "saved": "2026-12-22T14:00:00Z",
              "fields": [
                {"key": "siteName", "label": "Site", "group": "General", "value": "Old", "editable": true},
                {"key": "holidaysForSecurity", "label": "Holidays for security", "group": "Holidays", "value": "No", "editable": true, "requires": "supportsSecurityLevels"},
                {"key": "holdOpenRelay0", "label": "Hold open relay 0", "group": "Hold Open", "value": "00000000", "editable": true, "requires": "supportsRelay0"}
              ]
            }
            """)));
        var api = new DoorkingApiClient(http, store);
        var vm = new BoardSettingsViewModel(api) { GatePhone = "5550100" };
        vm.ApplyGateCapabilities(new GateCapabilities
        {
            SystemFamily = SystemFamilies.Series4e,
            SupportsSecurityLevels = false,
            SupportsRelay0 = false,
        });
        await vm.LoadAsync("5550100");

        // Cannot stage unsupported fields.
        vm.SetDraftValue("holidaysForSecurity", "Yes");
        vm.SetDraftValue("holdOpenRelay0", "11111111");
        Assert.Equal(0, vm.PendingDraftCount);
        Assert.False(vm.DraftValues.ContainsKey("holidaysForSecurity"));
        Assert.False(vm.DraftValues.ContainsKey("holdOpenRelay0"));

        // Enable capabilities, stage both plus a still-visible field.
        vm.ApplyGateCapabilities(new GateCapabilities
        {
            SystemFamily = SystemFamilies.Series30,
            SupportsSecurityLevels = true,
            SupportsRelay0 = true,
        }, gatePhone: "5550100");
        vm.SetDraftValue("siteName", "New");
        vm.SetDraftValue("holidaysForSecurity", "Yes");
        vm.SetDraftValue("holdOpenRelay0", "11111111");
        Assert.Equal(3, vm.PendingDraftCount);

        // Flip only supportsRelay0 off: only holdOpenRelay0 is removed.
        vm.ApplyGateCapabilities(new GateCapabilities
        {
            SystemFamily = SystemFamilies.Series30,
            SupportsSecurityLevels = true,
            SupportsRelay0 = false,
        }, gatePhone: "5550100");
        Assert.Equal(2, vm.PendingDraftCount);
        Assert.True(vm.DraftValues.ContainsKey("siteName"));
        Assert.True(vm.DraftValues.ContainsKey("holidaysForSecurity"));
        Assert.False(vm.DraftValues.ContainsKey("holdOpenRelay0"));

        // Flip supportsSecurityLevels off: holidaysForSecurity is removed, siteName stays.
        vm.ApplyGateCapabilities(new GateCapabilities
        {
            SystemFamily = SystemFamilies.Series30,
            SupportsSecurityLevels = false,
            SupportsRelay0 = false,
        }, gatePhone: "5550100");
        Assert.Equal(1, vm.PendingDraftCount);
        Assert.True(vm.DraftValues.ContainsKey("siteName"));
        Assert.False(vm.DraftValues.ContainsKey("holidaysForSecurity"));
    }

    [Fact]
    public async Task GatePickerAndShell_OpenGateAsync_SingleOwnerValidatesReplyAndHandlesRaces()
    {
        var store = new DeferredUpdateSessionStore(new SessionState("https://gate.example.com", "dks_test_token"));
        var putCalls = 0;
        Func<HttpRequestMessage, Task<HttpResponseMessage>> responder = _ =>
            Task.FromResult(StubHttpMessageHandler.JsonResponse("""{"gate":{"phoneNumber":"5550100","siteName":"Refreshed","connType":"network_tcp","openableRelays":[0,1]}}"""));

        var stub = new StubHttpMessageHandler(async (req, _) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath == "/api/session/gate")
            {
                putCalls++;
                return await responder(req);
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });

        using var http = new HttpClient(stub);
        using var auth = new DoorkingAuthHandler(store, stub);
        var api = new DoorkingApiClient(http, store);
        using var shell = new AppShellViewModel(api, store, auth)
        {
            Session = new SessionResponse { LoggedIn = true, User = "admin" },
            CurrentScreen = AppScreen.GatePicker,
        };
        var picker = new GatePickerViewModel(api, store, shell);
        var gateA = new GateInfoDto("5550100", siteName: "Old");
        var gateB = new GateInfoDto("5550200", siteName: "Other");

        // 1. Single PUT and refreshed server Gate committed to ActiveGate and LastGatePhone.
        await picker.OpenGateAsync(gateA);
        Assert.Equal(1, putCalls);
        Assert.Null(picker.OpeningPhone);
        Assert.Null(picker.ErrorMessage);
        Assert.Equal("Refreshed", shell.ActiveGate?.SiteName);
        Assert.Equal([0, 1], shell.ActiveGate?.OpenableRelays);
        Assert.Equal("5550100", store.Current.LastGatePhone);
        Assert.Equal(AppScreen.StaffConsole, shell.CurrentScreen);

        // 2. Failed PUT propagates error and resets OpeningPhone.
        responder = _ => Task.FromResult(StubHttpMessageHandler.JsonResponse("""{"error":"gate offline"}""", HttpStatusCode.BadGateway));
        await picker.OpenGateAsync(gateB);
        Assert.Equal(2, putCalls);
        Assert.Null(picker.OpeningPhone);
        Assert.Equal("gate offline", picker.ErrorMessage);
        Assert.Null(shell.ErrorMessage);
        Assert.Equal("5550100", shell.ActiveGate?.PhoneNumber);

        // 3. Missing or phone-mismatched reply.Gate is rejected without falling back to requested gate.
        responder = _ => Task.FromResult(StubHttpMessageHandler.JsonResponse("""{}"""));
        await picker.OpenGateAsync(gateB);
        Assert.Null(picker.OpeningPhone);
        Assert.Contains("invalid gate selection", picker.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Null(shell.ErrorMessage);
        Assert.Equal("5550100", shell.ActiveGate?.PhoneNumber);

        responder = _ => Task.FromResult(StubHttpMessageHandler.JsonResponse("""{"gate":{"phoneNumber":"9999999"}}"""));
        await picker.OpenGateAsync(gateB);
        Assert.Null(picker.OpeningPhone);
        Assert.Contains("invalid gate selection", picker.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Null(shell.ErrorMessage);
        Assert.Equal("5550100", shell.ActiveGate?.PhoneNumber);

        // 4. Stale _navigationVersion after cache persistence returns Superseded and leaves newer gate intact.
        var cacheWriteStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCacheWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.BlockNextUpdate(cacheWriteStarted, releaseCacheWrite);
        responder = _ => Task.FromResult(StubHttpMessageHandler.JsonResponse("""{"gate":{"phoneNumber":"5550100","siteName":"Stale"}}"""));

        var staleOpen = shell.OpenGateAsync(gateA);
        await cacheWriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        responder = _ => Task.FromResult(StubHttpMessageHandler.JsonResponse("""{"gate":{"phoneNumber":"5550200","siteName":"Winner"}}"""));
        var winnerResult = await shell.OpenGateAsync(gateB);
        Assert.IsType<OpenGateResult.Opened>(winnerResult);
        Assert.Equal("Winner", shell.ActiveGate?.SiteName);

        releaseCacheWrite.TrySetResult();
        var staleResult = await staleOpen;
        Assert.IsType<OpenGateResult.Superseded>(staleResult);
        Assert.Equal("5550200", shell.ActiveGate?.PhoneNumber);
        Assert.Equal("Winner", shell.ActiveGate?.SiteName);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, """{"error":"gate offline"}""")]
    [InlineData(HttpStatusCode.OK, """{}""")]
    [InlineData(HttpStatusCode.OK, """{"gate":{"phoneNumber":"9999999"}}""")]
    public async Task AppShellViewModel_SingleGateAutoOpenFailure_FallsBackToGatePickerWithError(
        HttpStatusCode putStatus,
        string putBody)
    {
        var store = new InMemorySessionStore(new SessionState("https://gate.example.com", "dks_test_token"));
        var stub = new StubHttpMessageHandler(req =>
        {
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/api/gates")
            {
                return StubHttpMessageHandler.JsonResponse("""{"gates":[{"phoneNumber":"5550100","siteName":"Only Gate"}]}""");
            }

            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath == "/api/session/gate")
            {
                return StubHttpMessageHandler.JsonResponse(putBody, putStatus);
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });

        using var http = new HttpClient(stub);
        using var auth = new DoorkingAuthHandler(store, stub);
        var api = new DoorkingApiClient(http, store);
        using var shell = new AppShellViewModel(api, store, auth);

        await shell.ApplySessionAsync(new SessionResponse { LoggedIn = true, User = "admin" });

        Assert.Equal(AppScreen.GatePicker, shell.CurrentScreen);
        Assert.Null(shell.ActiveGate);
        Assert.False(string.IsNullOrWhiteSpace(shell.ErrorMessage));
    }

    [Theory]
    [InlineData("""{"gate":{"phoneNumber":"9999999"}}""")]
    [InlineData("""{"gate":[]}""")]
    public async Task AppShellViewModel_CachedGateReplacedBySingleInvalidGate_ClearsCacheAndShowsPickerWithError(string invalidReplyJson)
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_test_token",
            LastGatePhone: "5550100",
            CachedUserName: "admin",
            CachedGateSiteName: "Gate A",
            CachedGateRole: "admin"));
        var stub = new StubHttpMessageHandler(req =>
        {
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/api/session")
            {
                return StubHttpMessageHandler.JsonResponse("""{"loggedIn":true,"user":"admin"}""");
            }

            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/api/gates")
            {
                return StubHttpMessageHandler.JsonResponse("""{"gates":[{"phoneNumber":"5550200","siteName":"Gate B"}]}""");
            }

            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath == "/api/session/gate")
            {
                return StubHttpMessageHandler.JsonResponse(invalidReplyJson);
            }

            return StubHttpMessageHandler.JsonResponse("""{"ok":true}""");
        });

        using var http = new HttpClient(stub);
        using var auth = new DoorkingAuthHandler(store, stub);
        var api = new DoorkingApiClient(http, store);
        using var shell = new AppShellViewModel(api, store, auth);

        await shell.InitializeAsync();
        Assert.NotNull(shell.BackgroundValidationTask);
        await shell.BackgroundValidationTask;

        Assert.Equal(AppScreen.GatePicker, shell.CurrentScreen);
        Assert.Null(shell.ActiveGate);
        Assert.Null(store.Current.LastGatePhone);
        Assert.False(string.IsNullOrWhiteSpace(shell.ErrorMessage));
    }

    [Fact]
    public async Task SerialBaudValidation_FailsClosedWhenCapabilitiesLoadOrAllowNoBauds()
    {
        var store = new InMemorySessionStore(new SessionState("https://gate.example.com", "dks_test_token"));
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse(
            """{"connType":"rs232","capabilities":{"systemFamily":"series30","allowedConnTypes":["rs232"],"serialBauds":[0,-9600]}}"""));
        using var http = new HttpClient(stub);
        var api = new DoorkingApiClient(http, store);

        var picker = new GatePickerViewModel(api, store)
        {
            Transports = new TransportsInfo { SerialEnabled = true },
        };
        var rs232Request = new AddGateRequest(null, "1234", null, null, connType: ConnTypes.Rs232, serialDevice: "COM3", serialBaud: 9600);

        Assert.False(picker.HasAddGateCapabilities);
        Assert.Equal("Gate capabilities are still loading.", picker.GetAddGateValidationError(rs232Request));

        await picker.FetchAddGateCapabilitiesAsync(SystemFamilies.Series30, ConnTypes.Rs232);
        Assert.True(picker.HasAddGateCapabilities);
        Assert.Empty(picker.AvailableSerialBauds);
        Assert.Equal(ConnTypeHelper.NoSerialBaudAvailableError, picker.GetAddGateValidationError(rs232Request));

        using var bridgeLocks = new BridgeAdminLockRegistry();
        var settings = new SystemSettingsViewModel(api, bridgeLocks)
        {
            GatePhone = "5550100",
            GateLogin = new GateLoginDto
            {
                ConnType = ConnTypes.Rs232,
                SerialDevice = "COM3",
                SerialBaud = 9600,
                Capabilities = new GateCapabilities { AllowedConnTypes = [ConnTypes.Rs232, ConnTypes.LocalSerial], SerialBauds = [] },
            },
        };
        Assert.Equal(
            ConnTypeHelper.NoSerialBaudAvailableError,
            settings.GetGateLoginValidationError(new GateLoginUpdateRequest(null, connType: ConnTypes.Rs232, serialDevice: "COM3")));
        Assert.Equal(
            ConnTypeHelper.NoSerialBaudAvailableError,
            settings.GetGateLoginValidationError(new GateLoginUpdateRequest(null, connType: ConnTypes.LocalSerial)));
    }

    private sealed class DeferredUpdateSessionStore(SessionState initialState) : ISessionStore
    {
        private sealed record PendingBlock(TaskCompletionSource Started, TaskCompletionSource Release);

        private readonly InMemorySessionStore _inner = new(initialState);
        private PendingBlock? _pendingBlock;

        public SessionState Current => _inner.Current;

        public event EventHandler<SessionState>? StateChanged
        {
            add => _inner.StateChanged += value;
            remove => _inner.StateChanged -= value;
        }

        public void BlockNextUpdate(TaskCompletionSource started, TaskCompletionSource release) =>
            _pendingBlock = new PendingBlock(started, release);

        public Task<SessionState> LoadAsync(CancellationToken ct = default) => _inner.LoadAsync(ct);

        public Task SaveAsync(SessionState state, CancellationToken ct = default) => _inner.SaveAsync(state, ct);

        public async Task<SessionState> UpdateAsync(Func<SessionState, SessionState> updater, CancellationToken ct = default)
        {
            var block = Interlocked.Exchange(ref _pendingBlock, null);
            if (block is not null)
            {
                block.Started.TrySetResult();
                await block.Release.Task.WaitAsync(ct);
            }

            return await _inner.UpdateAsync(updater, ct);
        }

        public Task ClearAuthAsync(CancellationToken ct = default) => _inner.ClearAuthAsync(ct);
    }

    private static HttpResponseMessage Execute(Func<HttpResponseMessage> action) => action();
}
