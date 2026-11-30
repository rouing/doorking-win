using System.Net;
using Doorking.Core;
using Doorking.Core.Auth;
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

        var safeCode = vm.GenerateSafeEntryCode();
        Assert.NotEqual("4829", safeCode);
        Assert.NotEqual("7391", safeCode);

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
                  "gate": { "phoneNumber": "5550100", "siteName": "North Gate" },
                  "units": [{ "directoryCode": "101", "name": "Unit 101" }],
                  "unit": { "directoryCode": "101", "name": "Unit 101", "entryCode": "4829" },
                  "portal": { "enabled": true, "buzzEnabled": true, "buzzRelayLabels": [{ "relay": 0, "name": "Main Gate" }] },
                  "reroll": { "usedToday": 0, "maxPerDay": 2, "remainingToday": 2 }
                }
                """),
            "/api/portal/gates/5550100/status" => StubHttpMessageHandler.JsonResponse("""{"available":true,"cooldownSeconds":0}"""),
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
}
