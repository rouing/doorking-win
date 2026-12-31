using System.Net;
using System.Text.Json;
using Doorking.Core.Auth;
using Doorking.Core.Bridge;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class CoreApiContractTests
{
    [Theory]
    [InlineData("series30", SystemFamilies.Series30)]
    [InlineData(" SERIES4E ", SystemFamilies.Series4e)]
    [InlineData("series1812", SystemFamilies.Series1812)]
    [InlineData(" futureFamily ", "futureFamily")]
    [InlineData(null, "")]
    public void SystemFamilies_NormalizesWithoutDefaultingToSeries30(string? source, string expected) =>
        Assert.Equal(expected, SystemFamilies.Normalize(source));

    [Fact]
    public void CrockfordFormatting_DistinguishesPartialInputFromStrictApprovalCodes()
    {
        Assert.Equal("AB27-X", CrockfordCodeHelper.FormatPartial("ab 27-x"));
        Assert.Equal("AB27-X0MZ", CrockfordCodeHelper.FormatPartial("ab 27-x0mz9"));
        Assert.Equal("AB27-X0MZ", CrockfordCodeHelper.Normalize(" ab27x0mz "));
        Assert.Equal("AB27-X0MZ", CrockfordCodeHelper.Normalize("ab27-x0mz"));
        Assert.Null(CrockfordCodeHelper.Normalize("a-b27x0mz"));
        Assert.Null(CrockfordCodeHelper.Normalize("ab27-xomz"));
        Assert.Null(CrockfordCodeHelper.Normalize("ab27-x0mz9"));
        Assert.False(CrockfordCodeHelper.IsCanonical("ab27-x0mz"));
    }

    [Fact]
    public async Task TryApiCallAsync_SurfacesStatusButDoesNotAbsorbCallerCancellation()
    {
        ApiCallFailure? reported = null;
        var result = await ViewModelApiHelper.TryApiCallAsync(
            () => Task.FromException<VersionInfoDto>(new DoorkingApiException(HttpStatusCode.Conflict, "Busy.")),
            CancellationToken.None,
            failure => reported = failure,
            operation: "Load metadata");
        Assert.Null(result);
        Assert.Equal(new ApiCallFailure("Load metadata", HttpStatusCode.Conflict, nameof(DoorkingApiException)), reported);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        reported = null;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ViewModelApiHelper.TryApiCallAsync(
            () => Task.FromCanceled<VersionInfoDto>(cts.Token),
            cts.Token,
            failure => reported = failure));
        Assert.Null(reported);
    }

    [Fact]
    public async Task SystemSettings_UsesVersionScopesAndClearsWebhookEventsOnFailure()
    {
        var webhookAvailable = true;
        var stub = new StubHttpMessageHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/version" => StubHttpMessageHandler.JsonResponse("""{"version":"1.2.3","apiVersion":"v1","apiKeyScopes":["gate:read","relays:trigger"]}"""),
            "/api/gates/5550100/webhooks" when webhookAvailable => StubHttpMessageHandler.JsonResponse("""{"webhooks":[],"availableEvents":["relay.changed"]}"""),
            _ => StubHttpMessageHandler.JsonResponse("""{"error":"Unavailable"}""", HttpStatusCode.ServiceUnavailable),
        });
        using var httpClient = new HttpClient(stub);
        using var locks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(CreateApi(httpClient), locks);

        await vm.LoadAsync("5550100");
        Assert.Equal(["gate:read", "relays:trigger"], vm.ApiKeyScopes);
        Assert.Equal(["relay.changed"], vm.AvailableWebhookEvents);
        Assert.Null(vm.AvailableWebhookEventsError);

        webhookAvailable = false;
        await vm.RefreshAsync();
        Assert.Empty(vm.AvailableWebhookEvents);
        Assert.NotNull(vm.AvailableWebhookEventsError);
    }

    [Fact]
    public async Task SystemSettings_SendsOnlyThePreferenceSectionBeingSaved()
    {
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.JsonResponse("""{"revision":"rev-2","adminPhone":"5550199"}"""));
        using var httpClient = new HttpClient(stub);
        using var locks = new BridgeAdminLockRegistry();
        var vm = new SystemSettingsViewModel(CreateApi(httpClient), locks)
        {
            GatePhone = "5550100",
        };
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-1",
            AdminPhone = "5550199",
            RequireStrongAdmin = true,
            ResidentPortal = new ResidentPortalPrefsDto { Enabled = true, BuzzEnabled = true },
        });

        vm.SetPortalField("allowRequests", "false");
        await vm.SavePortalEditsAsync();
        vm.AddDeviceAssociationDraft(new DeviceRangeDto { Name = "Card", From = "100", To = "199" });
        await vm.SaveDeviceAssociationEditsAsync();

        Assert.Collection(stub.Requests,
            request => AssertPrefsPatch(request, "residentPortal"),
            request => AssertPrefsPatch(request, "deviceAssociation"));
    }
    private static void AssertPrefsPatch(CapturedRequest request, string property)
    {
        Assert.Equal(HttpMethod.Put, request.Method);
        Assert.Equal("/api/gates/5550100/prefs", request.RequestUri!.AbsolutePath);
        using var json = JsonDocument.Parse(request.Body!);
        var names = json.RootElement.EnumerateObject()
            .Select(p => p.Name)
            .Where(name => name != "expectedRevision")
            .ToArray();
        Assert.Equal(new[] { property }, names);
        Assert.True(json.RootElement.TryGetProperty("expectedRevision", out _));
    }

    private static DoorkingApiClient CreateApi(HttpClient httpClient) =>
        new(httpClient, new InMemorySessionStore(new SessionState(ServerUrl: "https://gate.example.com")));
}
