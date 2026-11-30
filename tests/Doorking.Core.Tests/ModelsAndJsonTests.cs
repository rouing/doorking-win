using System.Text.Json;
using Doorking.Core.Models;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class ModelsAndJsonTests
{
    [Fact]
    public void ResidentRowDto_HandlesNumericAndStringFlexibleFields()
    {
        const string numericJson = """
            {
              "directoryCode": "101",
              "name": "Alice Smith",
              "type": "Resident",
              "securityLevel": 5,
              "floor": 12,
              "elevatorRef": 3,
              "cards": ["12345", "67890"],
              "portalEnabled": true
            }
            """;

        var fromNumbers = JsonSerializer.Deserialize(numericJson, DoorkingJsonContext.Default.ResidentRowDto);
        Assert.NotNull(fromNumbers);
        Assert.Equal("101", fromNumbers.DirectoryCode);
        Assert.Equal("5", fromNumbers.SecurityLevel);
        Assert.Equal(5, fromNumbers.SecurityLevelNumber);
        Assert.Equal("12", fromNumbers.Floor);
        Assert.Equal(12, fromNumbers.FloorNumber);
        Assert.Equal("3", fromNumbers.ElevatorRef);
        Assert.Equal(3, fromNumbers.ElevatorRefNumber);
        Assert.Equal(["12345", "67890"], fromNumbers.Cards);

        const string stringJson = """
            {
              "directoryCode": "102",
              "name": "Bob Jones",
              "securityLevel": "07",
              "floor": "B2",
              "elevatorRef": null
            }
            """;

        var fromStrings = JsonSerializer.Deserialize(stringJson, DoorkingJsonContext.Default.ResidentRowDto);
        Assert.NotNull(fromStrings);
        Assert.Equal("07", fromStrings.SecurityLevel);
        Assert.Equal(7, fromStrings.SecurityLevelNumber);
        Assert.Equal("B2", fromStrings.Floor);
        Assert.Null(fromStrings.FloorNumber);
        Assert.Null(fromStrings.ElevatorRef);
        Assert.Null(fromStrings.ElevatorRefNumber);
    }

    [Fact]
    public void SetRelayRequest_SerializesToDoorKingRelayWireFormatAndRoundTrips()
    {
        var hold = new SetRelayRequest(relay: 0, active: true, holdMinutes: 30);
        var json = JsonSerializer.Serialize(hold, DoorkingJsonContext.Default.SetRelayRequest);

        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.GetProperty("0").GetBoolean());
        Assert.Equal(30, doc.RootElement.GetProperty("holdMinutes").GetInt32());
        Assert.False(doc.RootElement.TryGetProperty("releaseAt", out _));

        var parsed = JsonSerializer.Deserialize(json, DoorkingJsonContext.Default.SetRelayRequest);
        Assert.Equal(hold, parsed);

        var release = new SetRelayRequest(relay: 2, active: false);
        var releaseJson = JsonSerializer.Serialize(release, DoorkingJsonContext.Default.SetRelayRequest);
        using var releaseDoc = JsonDocument.Parse(releaseJson);
        Assert.False(releaseDoc.RootElement.GetProperty("2").GetBoolean());
        Assert.False(releaseDoc.RootElement.TryGetProperty("holdMinutes", out _));
    }

    [Fact]
    public void ChangePasswordRequest_UsesExpectedWirePropertyNames()
    {
        var req = new ChangePasswordRequest("old-password-123", "new-password-456");
        var json = JsonSerializer.Serialize(req, DoorkingJsonContext.Default.ChangePasswordRequest);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal("old-password-123", doc.RootElement.GetProperty("current").GetString());
        Assert.Equal("new-password-456", doc.RootElement.GetProperty("password").GetString());
    }

    [Fact]
    public void SessionResponse_AndPortalMeReply_DeserializeFromCamelCaseApiPayloads()
    {
        const string sessionJson = """
            {
              "loggedIn": true,
              "user": "admin",
              "email": "admin@example.com",
              "mustChangePassword": false,
              "isResidentOnly": false,
              "hasPortalUnit": true,
              "sso": [{ "id": "oidc", "name": "Example SSO" }],
              "gate": { "phoneNumber": "5550100", "siteName": "North Gate", "role": "admin" }
            }
            """;

        var session = JsonSerializer.Deserialize(sessionJson, DoorkingJsonContext.Default.SessionResponse);
        Assert.NotNull(session);
        Assert.True(session.LoggedIn);
        Assert.Equal("admin", session.User);
        Assert.Single(session.Sso);
        Assert.Equal("oidc", session.Sso[0].Id);
        Assert.Equal("5550100", session.Gate?.PhoneNumber);

        const string portalJson = """
            {
              "gate": { "phoneNumber": "5550100", "siteName": "North Gate", "grantAccessDigit": "9" },
              "units": [{ "directoryCode": "101", "name": "Unit 101" }],
              "unit": { "directoryCode": "101", "name": "Unit 101", "entryCode": "4829", "cards": [{ "number": "00123", "device": "Fob" }] },
              "portal": { "enabled": true, "buzzEnabled": true, "buzzRelays": [0], "buzzRelayLabels": [{ "relay": 0, "name": "Main Entry" }] },
              "reroll": { "usedToday": 0, "maxPerDay": 2, "remainingToday": 2 }
            }
            """;

        var portal = JsonSerializer.Deserialize(portalJson, DoorkingJsonContext.Default.PortalMeReply);
        Assert.NotNull(portal);
        Assert.Equal("North Gate", portal.Gate.SiteName);
        Assert.Equal("4829", portal.Unit.EntryCode);
        Assert.Single(portal.Unit.Cards);
        Assert.Equal("Main Entry", portal.Portal.BuzzRelayLabels[0].Name);
        Assert.Equal(2, portal.Reroll.RemainingToday);
    }

    [Fact]
    public void PartialJsonPayloads_PreserveDeclaredPropertyDefaults()
    {
        var session = JsonSerializer.Deserialize("{}", DoorkingJsonContext.Default.SessionResponse);
        Assert.NotNull(session);
        Assert.True(session.PasswordAllowed);
        Assert.True(session.HasPassword);
        Assert.Equal(180, session.StepUpMinutes);
        Assert.NotNull(session.Sso);

        var resident = JsonSerializer.Deserialize("""{"directoryCode":"101"}""", DoorkingJsonContext.Default.ResidentRowDto);
        Assert.NotNull(resident);
        Assert.Equal("Resident", resident.Type);
        Assert.Equal(string.Empty, resident.Phone);
        Assert.NotNull(resident.Cards);
        Assert.Empty(resident.Cards);

        var reply = JsonSerializer.Deserialize("{}", DoorkingJsonContext.Default.ResidentsReply);
        Assert.NotNull(reply);
        Assert.Equal(3, reply.DirDigits);
        Assert.NotNull(reply.Rows);
        Assert.NotNull(reply.Cache);

        var status = JsonSerializer.Deserialize("{}", DoorkingJsonContext.Default.PortalStatusReply);
        Assert.NotNull(status);
        Assert.True(status.Available);
    }
}
