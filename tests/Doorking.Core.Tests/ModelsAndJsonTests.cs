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

    [Fact]
    public void AdminAndAuditDtos_RoundTripThroughSourceGeneratedContext()
    {
        const string auditJson = """
            {
              "days": 30,
              "dormant": [{ "directoryCode": "101", "name": "Alice", "cards": ["10001"], "totalEvents": 0 }],
              "unknownCards": [{ "cardNumber": "99999", "uses": 4, "admits": 0, "denies": 4, "lastSeen": "2026-11-29T12:00:00Z" }],
              "entryCodes": [{ "entryCode": "4829", "directoryCode": "101", "name": "Alice", "uses": 12, "distinctDays": 5, "offHoursUses": 3, "flagged": true }],
              "traffic": {
                "totalEvents": 50,
                "admits": 42,
                "denies": 8,
                "holds": 2,
                "openCycles": 44,
                "byHour": [1, 2, 3],
                "byDay": [{ "date": "2026-11-28", "admits": 20, "denies": 3 }, { "date": "2026-11-29", "admits": 22, "denies": 5 }]
              }
            }
            """;

        var audit = JsonSerializer.Deserialize(auditJson, DoorkingJsonContext.Default.AccessAuditReply);
        Assert.NotNull(audit);
        Assert.Equal(30, audit.Days);
        Assert.Single(audit.Dormant);
        Assert.Single(audit.UnknownCards);
        Assert.True(audit.EntryCodes[0].Flagged);
        Assert.Equal(2, audit.Traffic.ByDay.Count);
        Assert.Equal("2026-11-29", audit.Traffic.ByDay[1].Date);
        Assert.Equal(22, audit.Traffic.ByDay[1].Admits);

        var updateMe = new UpdateMeRequest
        {
            HiddenRelays = new Dictionary<string, List<int>> { ["5550100"] = [1, 2] },
        };
        var updateJson = JsonSerializer.Serialize(updateMe, DoorkingJsonContext.Default.UpdateMeRequest);
        using var doc = JsonDocument.Parse(updateJson);
        Assert.True(doc.RootElement.TryGetProperty("hiddenRelays", out var hiddenRelays));
        Assert.Equal(2, hiddenRelays.GetProperty("5550100").GetArrayLength());
        Assert.False(doc.RootElement.TryGetProperty("email", out _));
    }

    [Fact]
    public void EnrichedGateUserAndAdminUserManagementDtos_RoundTripThroughSourceGeneratedContext()
    {
        const string userJson = """
            {
              "username": "unit101",
              "email": "alice@example.com",
              "pendingEmail": "alice.new@example.com",
              "phone": "555-0101",
              "invited": true,
              "role": "resident",
              "lastSignIn": "2026-11-29T18:30:00Z",
              "ssoProviders": ["google"],
              "passkeyCount": 2,
              "biometricKeyCount": 1,
              "portalUnits": ["101", "102"]
            }
            """;

        var user = JsonSerializer.Deserialize(userJson, DoorkingJsonContext.Default.GateUserDto);
        Assert.NotNull(user);
        Assert.Equal("unit101", user.Username);
        Assert.Equal("alice@example.com", user.Email);
        Assert.Equal("alice.new@example.com", user.PendingEmail);
        Assert.Equal("555-0101", user.Phone);
        Assert.True(user.Invited);
        Assert.Equal("resident", user.Role);
        Assert.Equal(2, user.PasskeyCount);
        Assert.Equal(1, user.BiometricKeyCount);
        Assert.Equal(["101", "102"], user.PortalUnits);

        var partialUser = JsonSerializer.Deserialize("""{"username":"bob"}""", DoorkingJsonContext.Default.GateUserDto);
        Assert.NotNull(partialUser);
        Assert.Equal(0, partialUser.PasskeyCount);
        Assert.Equal(0, partialUser.BiometricKeyCount);
        Assert.NotNull(partialUser.PortalUnits);
        Assert.Empty(partialUser.PortalUnits);

        var updateReq = new UpdateGateUserRequest(role: "editor", email: null, phone: "555-9999");
        var updateReqJson = JsonSerializer.Serialize(updateReq, DoorkingJsonContext.Default.UpdateGateUserRequest);
        using (var doc = JsonDocument.Parse(updateReqJson))
        {
            Assert.Equal("editor", doc.RootElement.GetProperty("role").GetString());
            Assert.False(doc.RootElement.TryGetProperty("email", out _));
            Assert.Equal("555-9999", doc.RootElement.GetProperty("phone").GetString());
        }

        var emptyResetJson = JsonSerializer.Serialize(new ForcePasswordResetRequest(), DoorkingJsonContext.Default.ForcePasswordResetRequest);
        using (var doc = JsonDocument.Parse(emptyResetJson))
        {
            Assert.False(doc.RootElement.TryGetProperty("password", out _));
        }

        var tempResetJson = JsonSerializer.Serialize(new ForcePasswordResetRequest("TempPass12345!"), DoorkingJsonContext.Default.ForcePasswordResetRequest);
        using (var doc = JsonDocument.Parse(tempResetJson))
        {
            Assert.Equal("TempPass12345!", doc.RootElement.GetProperty("password").GetString());
        }

        var updateReply = JsonSerializer.Deserialize(
            """{"users":[{"username":"bob","role":"editor","passkeyCount":1,"biometricKeyCount":0,"portalUnits":[]}],"warning":"Email verification pending"}""",
            DoorkingJsonContext.Default.UpdateGateUserReply);
        Assert.NotNull(updateReply);
        Assert.Single(updateReply.Users);
        Assert.Equal("Email verification pending", updateReply.Warning);

        var resetReply = JsonSerializer.Deserialize(
            """{"users":[{"username":"bob","role":"editor"}],"resetEmailSent":true,"sessionsRevoked":3,"warning":null}""",
            DoorkingJsonContext.Default.ForcePasswordResetReply);
        Assert.NotNull(resetReply);
        Assert.True(resetReply.ResetEmailSent);
        Assert.Equal(3, resetReply.SessionsRevoked);
        Assert.Null(resetReply.Warning);

        var mfaReply = JsonSerializer.Deserialize(
            """{"users":[{"username":"bob","passkeyCount":0,"biometricKeyCount":0}],"passkeysRemoved":2,"biometricKeysRemoved":1}""",
            DoorkingJsonContext.Default.ClearUserMfaReply);
        Assert.NotNull(mfaReply);
        Assert.Equal(2, mfaReply.PasskeysRemoved);
        Assert.Equal(1, mfaReply.BiometricKeysRemoved);

        var removeReply = JsonSerializer.Deserialize(
            """{"users":[],"portalDeactivated":true,"userDeleted":true}""",
            DoorkingJsonContext.Default.RemoveGateUserReply);
        Assert.NotNull(removeReply);
        Assert.Empty(removeReply.Users);
        Assert.True(removeReply.PortalDeactivated);
        Assert.True(removeReply.UserDeleted);
    }

    [Fact]
    public void AlertCategories_Resolve_AppliesFallbackDefaultsAndOverrides()
    {
        Assert.Equal(6, AlertCategories.All.Count);
        Assert.Equal("Gate & schedule failures", AlertCategories.LabelFor(AlertCategories.GateFailures));
        Assert.Equal("Admin audit changes", AlertCategories.LabelFor(AlertCategories.AdminAudit));
        Assert.Equal("customKey", AlertCategories.LabelFor("customKey"));

        // Default fallback when notifyAlerts is true: operational categories on, adminAudit off
        var defaultsOn = AlertCategories.Resolve(alertPrefs: null, notifyAlerts: true);
        Assert.Equal(6, defaultsOn.Count);
        Assert.True(defaultsOn[AlertCategories.GateFailures].Email);
        Assert.True(defaultsOn[AlertCategories.GateFailures].Push);
        Assert.True(defaultsOn[AlertCategories.SuspiciousReports].Email);
        Assert.True(defaultsOn[AlertCategories.ResidentRequests].Email);
        Assert.True(defaultsOn[AlertCategories.ResidentChanges].Email);
        Assert.True(defaultsOn[AlertCategories.RepeatedDenied].Email);
        Assert.False(defaultsOn[AlertCategories.AdminAudit].Email);
        Assert.False(defaultsOn[AlertCategories.AdminAudit].Push);

        // When notifyAlerts is false: all categories default off
        var defaultsOff = AlertCategories.Resolve(alertPrefs: null, notifyAlerts: false);
        Assert.All(defaultsOff.Values, pref =>
        {
            Assert.False(pref.Email);
            Assert.False(pref.Push);
        });

        // Partial alertPrefs overrides only the specified categories
        var partial = new Dictionary<string, AlertChannelPref>(StringComparer.Ordinal)
        {
            [AlertCategories.GateFailures] = new AlertChannelPref { Email = true, Push = false },
            [AlertCategories.AdminAudit] = new AlertChannelPref { Email = true, Push = true },
        };
        var resolved = AlertCategories.Resolve(partial, notifyAlerts: true);
        Assert.True(resolved[AlertCategories.GateFailures].Email);
        Assert.False(resolved[AlertCategories.GateFailures].Push);
        Assert.True(resolved[AlertCategories.AdminAudit].Email);
        Assert.True(resolved[AlertCategories.AdminAudit].Push);
        Assert.True(resolved[AlertCategories.RepeatedDenied].Email);
        Assert.True(resolved[AlertCategories.RepeatedDenied].Push);
    }

    [Fact]
    public void GateAlertSettingsAndOutboxEmailModels_SerializeAndDeserializeExpectedJsonContract()
    {
        var alertSettings = new GateAlertSettings
        {
            RepeatedDenied = new RepeatedDeniedRule
            {
                Enabled = true,
                Threshold = 5,
                WindowMinutes = 15,
            },
            ExtraRecipients =
            [
                new AlertExtraRecipient
                {
                    Email = "security@example.com",
                    Label = "Security Desk",
                    Categories = [AlertCategories.GateFailures, AlertCategories.RepeatedDenied],
                },
            ],
        };

        var prefsReq = new GatePrefsUpdate { Alerts = alertSettings };
        var json = JsonSerializer.Serialize(prefsReq, DoorkingJsonContext.Default.GatePrefsUpdate);
        using (var doc = JsonDocument.Parse(json))
        {
            var alertsEl = doc.RootElement.GetProperty("alerts");
            var ruleEl = alertsEl.GetProperty("repeatedDenied");
            Assert.True(ruleEl.GetProperty("enabled").GetBoolean());
            Assert.Equal(5, ruleEl.GetProperty("threshold").GetInt32());
            Assert.Equal(15, ruleEl.GetProperty("windowMinutes").GetInt32());

            var recipientEl = alertsEl.GetProperty("extraRecipients")[0];
            Assert.Equal("security@example.com", recipientEl.GetProperty("email").GetString());
            Assert.Equal("Security Desk", recipientEl.GetProperty("label").GetString());
            Assert.Equal(2, recipientEl.GetProperty("categories").GetArrayLength());
            Assert.Equal("gateFailures", recipientEl.GetProperty("categories")[0].GetString());
        }

        var prefsReply = JsonSerializer.Deserialize(
            """
            {
              "alerts": {
                "extraRecipients": [
                  { "email": "ops@example.com", "label": "Ops", "categories": ["suspiciousReports"] }
                ],
                "repeatedDenied": { "enabled": false, "threshold": 4, "windowMinutes": 20 }
              }
            }
            """,
            DoorkingJsonContext.Default.GatePrefsDto);
        Assert.NotNull(prefsReply?.Alerts);
        Assert.False(prefsReply.Alerts.RepeatedDenied.Enabled);
        Assert.Equal(4, prefsReply.Alerts.RepeatedDenied.Threshold);
        Assert.Equal(20, prefsReply.Alerts.RepeatedDenied.WindowMinutes);
        Assert.Single(prefsReply.Alerts.ExtraRecipients);
        Assert.Equal("ops@example.com", prefsReply.Alerts.ExtraRecipients[0].Email);

        var emailsReply = JsonSerializer.Deserialize(
            """
            {
              "emailEnabled": true,
              "emails": [
                {
                  "id": 42,
                  "to": "admin@example.com",
                  "subject": "Gate sync failed",
                  "kind": "alert",
                  "category": "gateFailures",
                  "status": "sent",
                  "attempts": 1,
                  "error": null,
                  "createdAt": "2026-12-01T10:15:00Z",
                  "sentAt": "2026-12-01T10:15:02Z"
                }
              ]
            }
            """,
            DoorkingJsonContext.Default.GateEmailsReply);
        Assert.NotNull(emailsReply);
        Assert.True(emailsReply.EmailEnabled);
        var email = Assert.Single(emailsReply.Emails);
        Assert.Equal(42, email.Id);
        Assert.Equal("admin@example.com", email.To);
        Assert.Equal("gateFailures", email.Category);
        Assert.Equal("sent", email.Status);
        Assert.Equal(1, email.Attempts);

        var testAlertReply = JsonSerializer.Deserialize(
            """{"ok":true,"emailed":2,"pushed":1}""",
            DoorkingJsonContext.Default.TestAlertReply);
        Assert.NotNull(testAlertReply);
        Assert.True(testAlertReply.Ok);
        Assert.Equal(2, testAlertReply.Emailed);
        Assert.Equal(1, testAlertReply.Pushed);

        var meReply = JsonSerializer.Deserialize(
            """
            {
              "username": "alice",
              "notifyAlerts": true,
              "alertPrefs": {
                "gateFailures": { "email": true, "push": false }
              }
            }
            """,
            DoorkingJsonContext.Default.MeProfileDto);
        Assert.NotNull(meReply?.AlertPrefs);
        Assert.True(meReply.AlertPrefs["gateFailures"].Email);
        Assert.False(meReply.AlertPrefs["gateFailures"].Push);
    }
}
