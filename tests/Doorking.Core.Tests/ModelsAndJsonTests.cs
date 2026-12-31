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

    [Fact]
    public void GateDomainModelsAndSsoRedirectUris_SerializeAndDeserializeViaSourceGenContext()
    {
        var writeReq = new GateDomainWriteRequest("gate.example.com");
        var writeJson = JsonSerializer.Serialize(writeReq, DoorkingJsonContext.Default.GateDomainWriteRequest);
        using (var doc = JsonDocument.Parse(writeJson))
        {
            Assert.Equal("gate.example.com", doc.RootElement.GetProperty("domain").GetString());
        }

        var domainReply = JsonSerializer.Deserialize(
            """
            {
              "enabled": true,
              "domain": {
                "domain": "gate.example.com",
                "status": "pending",
                "recordType": null,
                "verifiedAt": null,
                "lastCheckedAt": "2026-12-03T10:00:00Z",
                "lastError": "TXT record not found"
              },
              "expected": {
                "cnameTarget": "hub.example.com",
                "aTargets": ["203.0.113.10", "2001:db8::10"],
                "txtName": "_doorking-verify.gate.example.com",
                "txtValue": "doorking-verify=0123456789abcdef0123456789abcdef",
                "requireTxt": true
              }
            }
            """,
            DoorkingJsonContext.Default.GateDomainReply);

        Assert.NotNull(domainReply);
        Assert.True(domainReply.Enabled);
        Assert.NotNull(domainReply.Domain);
        Assert.Equal("gate.example.com", domainReply.Domain.Domain);
        Assert.Equal("pending", domainReply.Domain.Status);
        Assert.Null(domainReply.Domain.RecordType);
        Assert.Null(domainReply.Domain.VerifiedAt);
        Assert.Equal("2026-12-03T10:00:00Z", domainReply.Domain.LastCheckedAt);
        Assert.Equal("TXT record not found", domainReply.Domain.LastError);

        Assert.NotNull(domainReply.Expected);
        Assert.Equal("hub.example.com", domainReply.Expected.CnameTarget);
        Assert.Equal(["203.0.113.10", "2001:db8::10"], domainReply.Expected.ATargets);
        Assert.Equal("_doorking-verify.gate.example.com", domainReply.Expected.TxtName);
        Assert.Equal("doorking-verify=0123456789abcdef0123456789abcdef", domainReply.Expected.TxtValue);
        Assert.True(domainReply.Expected.RequireTxt);

        var serializedReply = JsonSerializer.Serialize(domainReply, DoorkingJsonContext.Default.GateDomainReply);
        using (var doc = JsonDocument.Parse(serializedReply))
        {
            var expectedEl = doc.RootElement.GetProperty("expected");
            Assert.Equal("hub.example.com", expectedEl.GetProperty("cnameTarget").GetString());
            Assert.Equal(2, expectedEl.GetProperty("aTargets").GetArrayLength());
            Assert.Equal("203.0.113.10", expectedEl.GetProperty("aTargets")[0].GetString());
        }

        var verifyOk = JsonSerializer.Deserialize(
            """
            {
              "ok": true,
              "error": null,
              "enabled": true,
              "domain": {
                "domain": "gate.example.com",
                "status": "verified",
                "recordType": "cname",
                "verifiedAt": "2026-12-03T10:05:00Z",
                "lastCheckedAt": "2026-12-03T10:05:00Z",
                "lastError": null
              },
              "expected": {
                "cnameTarget": "hub.example.com",
                "aTargets": ["203.0.113.10"],
                "txtName": null,
                "txtValue": null,
                "requireTxt": false
              }
            }
            """,
            DoorkingJsonContext.Default.GateDomainVerifyReply);

        Assert.NotNull(verifyOk);
        Assert.True(verifyOk.Ok);
        Assert.Null(verifyOk.Error);
        Assert.True(verifyOk.Enabled);
        Assert.Equal("verified", verifyOk.Domain?.Status);
        Assert.Equal("cname", verifyOk.Domain?.RecordType);
        Assert.False(verifyOk.Expected?.RequireTxt);

        var verifyFail = JsonSerializer.Deserialize(
            """
            {
              "ok": false,
              "error": "CNAME does not point to hub.example.com",
              "enabled": true,
              "domain": {
                "domain": "gate.example.com",
                "status": "pending",
                "recordType": null,
                "verifiedAt": null,
                "lastCheckedAt": "2026-12-03T10:06:00Z",
                "lastError": "CNAME does not point to hub.example.com"
              },
              "expected": {
                "cnameTarget": "hub.example.com",
                "aTargets": ["203.0.113.10"],
                "txtName": "_doorking-verify.gate.example.com",
                "txtValue": "doorking-verify=abc",
                "requireTxt": true
              }
            }
            """,
            DoorkingJsonContext.Default.GateDomainVerifyReply);

        Assert.NotNull(verifyFail);
        Assert.False(verifyFail.Ok);
        Assert.Equal("CNAME does not point to hub.example.com", verifyFail.Error);
        Assert.Equal("pending", verifyFail.Domain?.Status);

        var ssoList = JsonSerializer.Deserialize(
            """
            {
              "providers": [
                {
                  "id": "g-okta",
                  "name": "Acme Okta",
                  "issuer": "https://acme.okta.com/oauth2/default",
                  "clientId": "cid-1",
                  "hasClientSecret": true,
                  "redirectUri": "https://gate.example.com/api/sso/g-okta/callback",
                  "redirectUris": [
                    "https://gate.example.com/api/sso/g-okta/callback",
                    "https://hub.example.com/api/sso/g-okta/callback"
                  ],
                  "allowedDomains": ["acme.com"],
                  "enabled": true
                }
              ],
              "callbackBaseUrl": "https://gate.example.com/api/sso"
            }
            """,
            DoorkingJsonContext.Default.GateSsoListReply);

        Assert.NotNull(ssoList);
        var provider = Assert.Single(ssoList.Providers);
        Assert.Equal(2, provider.RedirectUris.Count);
        Assert.Equal("https://gate.example.com/api/sso/g-okta/callback", provider.RedirectUris[0]);
        Assert.Equal("https://hub.example.com/api/sso/g-okta/callback", provider.RedirectUris[1]);
    }

    [Fact]
    public void GateEmailDtos_JsonRoundTrip_WithSourceGeneratedContext()
    {
        var smtpReply = JsonSerializer.Deserialize(
            """
            {
              "mode": "smtp",
              "fromName": "Oak Park",
              "replyTo": "board@example.org",
              "smtp": {
                "host": "smtp.gmail.com",
                "port": 587,
                "security": "starttls",
                "username": "gate@example.org",
                "hasPassword": true,
                "fromAddress": "gate@example.org"
              },
              "testedAt": "2026-12-03T12:00:00.000Z",
              "updatedBy": "admin",
              "updatedAt": "2026-12-03T12:00:00.000Z",
              "platformEmailEnabled": true,
              "platformFromAddress": "gate@example.net"
            }
            """,
            DoorkingJsonContext.Default.GateEmailSettingsReply);

        Assert.NotNull(smtpReply);
        Assert.Equal("smtp", smtpReply.Mode);
        Assert.Equal("Oak Park", smtpReply.FromName);
        Assert.Equal("board@example.org", smtpReply.ReplyTo);
        Assert.NotNull(smtpReply.Smtp);
        Assert.Equal("smtp.gmail.com", smtpReply.Smtp.Host);
        Assert.Equal(587, smtpReply.Smtp.Port);
        Assert.Equal("starttls", smtpReply.Smtp.Security);
        Assert.Equal("gate@example.org", smtpReply.Smtp.Username);
        Assert.True(smtpReply.Smtp.HasPassword);
        Assert.Equal("gate@example.org", smtpReply.Smtp.FromAddress);
        Assert.Equal("2026-12-03T12:00:00.000Z", smtpReply.TestedAt);
        Assert.Equal("admin", smtpReply.UpdatedBy);
        Assert.Equal("2026-12-03T12:00:00.000Z", smtpReply.UpdatedAt);
        Assert.True(smtpReply.PlatformEmailEnabled);
        Assert.Equal("gate@example.net", smtpReply.PlatformFromAddress);

        var smtpReplyRoundTrip = JsonSerializer.Deserialize(
            JsonSerializer.Serialize(smtpReply, DoorkingJsonContext.Default.GateEmailSettingsReply),
            DoorkingJsonContext.Default.GateEmailSettingsReply);
        Assert.Equal(smtpReply, smtpReplyRoundTrip);

        var defaultWrite = new UpdateGateEmailRequest("default", "Gate Alerts", "board@example.org", smtp: null);
        var defaultWriteJson = JsonSerializer.Serialize(defaultWrite, DoorkingJsonContext.Default.UpdateGateEmailRequest);
        Assert.DoesNotContain("\"smtp\"", defaultWriteJson);
        Assert.Contains("\"mode\":\"default\"", defaultWriteJson);
        Assert.Equal(
            defaultWrite,
            JsonSerializer.Deserialize(defaultWriteJson, DoorkingJsonContext.Default.UpdateGateEmailRequest));

        var smtpWriteNoPass = new UpdateGateEmailRequest(
            "smtp",
            "Gate Alerts",
            "board@example.org",
            new GateSmtpWriteRequest("smtp.gmail.com", 465, "smtps", "gate@example.org", password: null, "gate@example.org"));
        var smtpWriteNoPassJson = JsonSerializer.Serialize(smtpWriteNoPass, DoorkingJsonContext.Default.UpdateGateEmailRequest);
        Assert.DoesNotContain("\"password\"", smtpWriteNoPassJson);
        Assert.Contains("\"port\":465", smtpWriteNoPassJson);
        Assert.Contains("\"security\":\"smtps\"", smtpWriteNoPassJson);
        Assert.Equal(
            smtpWriteNoPass,
            JsonSerializer.Deserialize(smtpWriteNoPassJson, DoorkingJsonContext.Default.UpdateGateEmailRequest));

        var smtpWriteWithPass = new UpdateGateEmailRequest(
            "smtp",
            "Gate Alerts",
            null,
            new GateSmtpWriteRequest("smtp.gmail.com", 587, "starttls", "gate@example.org", "app-pw-123", "gate@example.org"));
        var smtpWriteWithPassJson = JsonSerializer.Serialize(smtpWriteWithPass, DoorkingJsonContext.Default.UpdateGateEmailRequest);
        Assert.Contains("\"password\":\"app-pw-123\"", smtpWriteWithPassJson);
        Assert.Equal(
            smtpWriteWithPass,
            JsonSerializer.Deserialize(smtpWriteWithPassJson, DoorkingJsonContext.Default.UpdateGateEmailRequest));

        var deleteReply = JsonSerializer.Deserialize(
            """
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
            """,
            DoorkingJsonContext.Default.DeleteGateEmailReply);
        Assert.NotNull(deleteReply);
        Assert.True(deleteReply.Ok);
        Assert.NotNull(deleteReply.Email);
        Assert.Equal("default", deleteReply.Email.Mode);
        Assert.Null(deleteReply.Email.Smtp);

        var testOk = JsonSerializer.Deserialize(
            """
            {
              "ok": true,
              "mode": "smtp",
              "sentTo": "admin@example.org",
              "testedAt": "2026-12-03T12:15:00.000Z",
              "error": null
            }
            """,
            DoorkingJsonContext.Default.GateEmailTestReply);
        Assert.NotNull(testOk);
        Assert.True(testOk.Ok);
        Assert.Equal("smtp", testOk.Mode);
        Assert.Equal("admin@example.org", testOk.SentTo);
        Assert.Equal("2026-12-03T12:15:00.000Z", testOk.TestedAt);
        Assert.Null(testOk.Error);

        var testFail = JsonSerializer.Deserialize(
            """
            {
              "ok": false,
              "mode": "smtp",
              "error": "535 Authentication failed"
            }
            """,
            DoorkingJsonContext.Default.GateEmailTestReply);
        Assert.NotNull(testFail);
        Assert.False(testFail.Ok);
        Assert.Equal("535 Authentication failed", testFail.Error);
    }

    [Fact]
    public void GateBrandingV2Models_DeserializeAndSerializeAllSlotsAndDirectSignInMetadata()
    {
        const string sessionJson = """
            {
              "loggedIn": true,
              "user": "admin",
              "hubOrigin": "https://hub.example.com",
              "verifiedGateCount": 2,
              "branding": {
                "siteName": "Oakwood Estates",
                "logoUrl": null,
                "logoDarkUrl": "/api/branding/11111111111111111111111111111111",
                "bannerUrl": "/api/branding/22222222222222222222222222222222",
                "bannerDarkUrl": "/api/branding/33333333333333333333333333333333",
                "logoMode": "replace_name",
                "slug": "oakwood"
              },
              "gate": {
                "phoneNumber": "5550100",
                "siteName": "Oakwood Estates",
                "role": "admin",
                "logoUrl": "/api/branding/00000000000000000000000000000000",
                "logoDarkUrl": "/api/branding/11111111111111111111111111111111",
                "bannerUrl": "/api/branding/22222222222222222222222222222222",
                "bannerDarkUrl": "/api/branding/33333333333333333333333333333333",
                "logoMode": "with_name",
                "logoSlug": "oakwood",
                "customDomain": "gate.oakwood.example"
              }
            }
            """;

        var session = JsonSerializer.Deserialize(sessionJson, DoorkingJsonContext.Default.SessionResponse);
        Assert.NotNull(session);
        Assert.Equal("https://hub.example.com", session.HubOrigin);
        Assert.Equal(2, session.VerifiedGateCount);

        Assert.NotNull(session.Branding);
        Assert.Null(session.Branding.LogoUrl);
        Assert.Equal("/api/branding/11111111111111111111111111111111", session.Branding.LogoDarkUrl);
        Assert.Equal("/api/branding/22222222222222222222222222222222", session.Branding.BannerUrl);
        Assert.Equal("/api/branding/33333333333333333333333333333333", session.Branding.BannerDarkUrl);
        Assert.Equal("replace_name", session.Branding.LogoMode);
        Assert.Equal("oakwood", session.Branding.Slug);

        Assert.NotNull(session.Gate);
        Assert.Equal("/api/branding/00000000000000000000000000000000", session.Gate.LogoUrl);
        Assert.Equal("/api/branding/11111111111111111111111111111111", session.Gate.LogoDarkUrl);
        Assert.Equal("/api/branding/22222222222222222222222222222222", session.Gate.BannerUrl);
        Assert.Equal("/api/branding/33333333333333333333333333333333", session.Gate.BannerDarkUrl);
        Assert.Equal("gate.oakwood.example", session.Gate.CustomDomain);

        const string logoReplyJson = """
            {
              "ok": true,
              "logoUrl": "/api/branding/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
              "logoDarkUrl": null,
              "bannerUrl": "/api/branding/bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
              "bannerDarkUrl": "/api/branding/cccccccccccccccccccccccccccccccc",
              "logoMode": "replace_name",
              "logoSlug": "oakwood"
            }
            """;

        var logoReply = JsonSerializer.Deserialize(logoReplyJson, DoorkingJsonContext.Default.LogoActionResponse);
        Assert.NotNull(logoReply);
        Assert.True(logoReply.Ok);
        Assert.Equal("/api/branding/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", logoReply.LogoUrl);
        Assert.Null(logoReply.LogoDarkUrl);
        Assert.Equal("/api/branding/bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", logoReply.BannerUrl);
        Assert.Equal("/api/branding/cccccccccccccccccccccccccccccccc", logoReply.BannerDarkUrl);
        Assert.Equal("replace_name", logoReply.LogoMode);
        Assert.Equal("oakwood", logoReply.LogoSlug);

        const string domainReplyJson = """
            {
              "enabled": true,
              "hubOrigin": "https://hub.example.com",
              "verifiedGateCount": 1,
              "domain": {
                "domain": "gate.oakwood.example",
                "status": "verified"
              }
            }
            """;

        var domainReply = JsonSerializer.Deserialize(domainReplyJson, DoorkingJsonContext.Default.GateDomainReply);
        Assert.NotNull(domainReply);
        Assert.True(domainReply.Enabled);
        Assert.Equal("https://hub.example.com", domainReply.HubOrigin);
        Assert.Equal(1, domainReply.VerifiedGateCount);
        Assert.Equal("gate.oakwood.example", domainReply.Domain?.Domain);

        const string portalJson = """
            {
              "gate": {
                "phoneNumber": "5550100",
                "siteName": "Oakwood",
                "logoUrl": "/api/branding/00000000000000000000000000000000",
                "logoDarkUrl": "/api/branding/11111111111111111111111111111111",
                "bannerUrl": "/api/branding/22222222222222222222222222222222",
                "bannerDarkUrl": "/api/branding/33333333333333333333333333333333",
                "logoMode": "with_name"
              },
              "logoDarkUrl": "/api/branding/44444444444444444444444444444444",
              "bannerUrl": "/api/branding/55555555555555555555555555555555",
              "bannerDarkUrl": "/api/branding/66666666666666666666666666666666",
              "logoMode": "replace_name"
            }
            """;

        var portal = JsonSerializer.Deserialize(portalJson, DoorkingJsonContext.Default.PortalMeReply);
        Assert.NotNull(portal);
        Assert.Equal("/api/branding/44444444444444444444444444444444", portal.LogoDarkUrl);
        Assert.Equal("/api/branding/55555555555555555555555555555555", portal.BannerUrl);
        Assert.Equal("/api/branding/66666666666666666666666666666666", portal.BannerDarkUrl);
        Assert.Equal("/api/branding/11111111111111111111111111111111", portal.Gate.LogoDarkUrl);
        Assert.Equal("/api/branding/22222222222222222222222222222222", portal.Gate.BannerUrl);
        Assert.Equal("/api/branding/33333333333333333333333333333333", portal.Gate.BannerDarkUrl);

        var uploadJson = JsonSerializer.Serialize(
            new LogoUploadRequest("AQID", "image/png", "with_name", "oakwood", slot: "banner_dark"),
            DoorkingJsonContext.Default.LogoUploadRequest);
        using var uploadDoc = JsonDocument.Parse(uploadJson);
        Assert.Equal("banner_dark", uploadDoc.RootElement.GetProperty("slot").GetString());
        Assert.Equal("AQID", uploadDoc.RootElement.GetProperty("data").GetString());
    }

    [Fact]
    public void SocialLoginDtos_RoundTripAndDeserializeSessionInviteAndPrefs()
    {
        const string sessionJson = """
            {
              "user": "alex",
              "role": "resident",
              "authClass": "social_resident",
              "accountSecurityLocked": true,
              "hasHiddenStaffGates": true,
              "social": [
                { "id": "google", "kind": "google", "name": "Google", "googleClientId": "123.apps.googleusercontent.com" },
                { "id": "ms", "kind": "microsoft", "name": "Microsoft" }
              ]
            }
            """;

        var session = JsonSerializer.Deserialize(sessionJson, DoorkingJsonContext.Default.SessionResponse);
        Assert.NotNull(session);
        Assert.Equal("social_resident", session.AuthClass);
        Assert.True(session.AccountSecurityLocked);
        Assert.True(session.HasHiddenStaffGates);
        Assert.Equal(2, session.Social.Count);
        Assert.Equal("google", session.Social[0].Kind);
        Assert.Equal("123.apps.googleusercontent.com", session.Social[0].GoogleClientId);
        Assert.Equal("Microsoft", session.Social[1].Name);

        var invite = JsonSerializer.Deserialize(
            """{"username":"alex","email":"alex@example.com","isResident":true,"allowSocialLogin":true}""",
            DoorkingJsonContext.Default.InviteCheckResponse);
        Assert.NotNull(invite);
        Assert.True(invite.AllowSocialLogin);

        var defaultPrefs = JsonSerializer.Deserialize(
            """{"showSnapshots":true}""",
            DoorkingJsonContext.Default.ResidentPortalPrefsDto);
        Assert.NotNull(defaultPrefs);
        Assert.True(defaultPrefs.AllowSocialLogin);

        var disabledPrefs = JsonSerializer.Deserialize(
            """{"allowSocialLogin":false}""",
            DoorkingJsonContext.Default.ResidentPortalPrefsDto);
        Assert.NotNull(disabledPrefs);
        Assert.False(disabledPrefs.AllowSocialLogin);

        var startReqJson = JsonSerializer.Serialize(
            new SocialStartRequest("google", invite: "inv_1234567890", native: true, gateSlug: "oakwood"),
            DoorkingJsonContext.Default.SocialStartRequest);
        using (var doc = JsonDocument.Parse(startReqJson))
        {
            Assert.Equal("google", doc.RootElement.GetProperty("provider").GetString());
            Assert.Equal("inv_1234567890", doc.RootElement.GetProperty("invite").GetString());
            Assert.True(doc.RootElement.GetProperty("native").GetBoolean());
            Assert.Equal("oakwood", doc.RootElement.GetProperty("gateSlug").GetString());
        }

        var linkStartReqJson = JsonSerializer.Serialize(
            new SocialLinkStartRequest("google", "CorrectHorseBattery1!"),
            DoorkingJsonContext.Default.SocialLinkStartRequest);
        using (var doc = JsonDocument.Parse(linkStartReqJson))
        {
            Assert.Equal("google", doc.RootElement.GetProperty("provider").GetString());
            Assert.Equal("CorrectHorseBattery1!", doc.RootElement.GetProperty("password").GetString());
            Assert.True(doc.RootElement.GetProperty("native").GetBoolean());
        }

        var defaultLinkReq = new SocialLinkStartRequest { Provider = "microsoft" };
        Assert.True(defaultLinkReq.Native);
        var defaultLinkReqJson = JsonSerializer.Serialize(
            defaultLinkReq,
            DoorkingJsonContext.Default.SocialLinkStartRequest);
        using (var doc = JsonDocument.Parse(defaultLinkReqJson))
        {
            Assert.Equal("microsoft", doc.RootElement.GetProperty("provider").GetString());
            Assert.True(doc.RootElement.GetProperty("native").GetBoolean());
        }

        var exchangeReply = JsonSerializer.Deserialize(
            """{"ok":true,"sessionToken":"dks_social_tok","authClass":"social_resident"}""",
            DoorkingJsonContext.Default.SocialNativeExchangeResponse);
        Assert.NotNull(exchangeReply);
        Assert.True(exchangeReply.Ok);
        Assert.Equal("dks_social_tok", exchangeReply.SessionToken);
        Assert.Equal("social_resident", exchangeReply.AuthClass);

        var accounts = JsonSerializer.Deserialize(
            """
            {
              "enabled": true,
              "providers": [{ "id": "google", "kind": "google", "name": "Google" }],
              "identities": [{
                "provider": "google",
                "providerKind": "google",
                "providerName": "Google",
                "subject": "sub-123",
                "email": "alex@gmail.com",
                "linkedAt": "2026-12-01T10:00:00Z",
                "lastUsedAt": "2026-12-04T09:00:00Z"
              }],
              "canLink": true,
              "lockReason": null
            }
            """,
            DoorkingJsonContext.Default.SocialAccountsResponse);
        Assert.NotNull(accounts);
        Assert.True(accounts.Enabled);
        Assert.True(accounts.CanLink);
        Assert.Single(accounts.Providers);
        Assert.Single(accounts.Identities);
        Assert.Equal("alex@gmail.com", accounts.Identities[0].Email);
        Assert.Equal("google", accounts.Identities[0].ProviderKind);
    }


    [Fact]
    public void GateInfo_WithoutConnType_DefaultsToDksCellular()
    {
        var gate = JsonSerializer.Deserialize(
            """{"phoneNumber":"5550100","siteName":"North Gate","role":"admin"}""",
            DoorkingJsonContext.Default.GateInfoDto);

        Assert.NotNull(gate);
        Assert.Equal(ConnTypes.DksCellular, gate.ConnType);
        Assert.False(gate.Capabilities.LiveRelays);
        Assert.Empty(gate.OpenableRelays);
    }

    [Fact]
    public void GateInfo_WithConnTypeAndCapabilities_Deserializes()
    {
        var gate = JsonSerializer.Deserialize(
            """
            {
              "phoneNumber": "5550100",
              "role": "admin",
              "connType": "im_server_modem",
              "capabilities": { "liveRelays": false, "fullImageSync": false, "incrementalTransactions": true }
            }
            """,
            DoorkingJsonContext.Default.GateInfoDto);

        Assert.NotNull(gate);
        Assert.Equal(ConnTypes.ImServerModem, gate.ConnType);
        Assert.NotNull(gate.Capabilities);
        Assert.False(gate.Capabilities.LiveRelays);
        Assert.False(gate.Capabilities.FullImageSync);
        Assert.True(gate.Capabilities.IncrementalTransactions);
    }

    [Fact]
    public void GateCapabilities_MissingFields_DoNotEnableControls()
    {
        var caps = JsonSerializer.Deserialize("{}", DoorkingJsonContext.Default.GateCapabilities);

        Assert.NotNull(caps);
        Assert.False(caps.LiveRelays);
        Assert.False(caps.ServerInitiated);
        Assert.False(caps.WritesEnabled);
        Assert.False(caps.SupportsTracker);
        Assert.Equal(0, caps.MaxRelays);
        Assert.Empty(caps.AllowedConnTypes);
    }

    [Fact]
    public void GateLogin_DeserializesConnTypeWithAndWithoutCapabilities()
    {
        var legacy = JsonSerializer.Deserialize(
            """{"dksUser":"dks_admin","dksPasswordSet":true}""",
            DoorkingJsonContext.Default.GateLoginDto);
        Assert.NotNull(legacy);
        Assert.Equal(ConnTypes.DksCellular, legacy.ConnType);
        Assert.False(legacy.Capabilities.WritesEnabled);

        var dataIp = JsonSerializer.Deserialize(
            """
            {
              "dksUser": "dks_admin",
              "dksPasswordSet": true,
              "connType": "dks_data_ip",
              "capabilities": { "liveRelays": true, "fullImageSync": true, "incrementalTransactions": false }
            }
            """,
            DoorkingJsonContext.Default.GateLoginDto);
        Assert.NotNull(dataIp);
        Assert.Equal(ConnTypes.DksDataIp, dataIp.ConnType);
        Assert.True(dataIp.Capabilities.FullImageSync);
    }

    [Fact]
    public void PortalMeReply_GateCarriesConnTypeAndCapabilities()
    {
        var legacy = JsonSerializer.Deserialize(
            """{"gate":{"phoneNumber":"5550100"},"portal":{"buzzEnabled":true}}""",
            DoorkingJsonContext.Default.PortalMeReply);
        Assert.NotNull(legacy);
        Assert.Equal(ConnTypes.DksCellular, legacy.Gate.ConnType);
        Assert.False(legacy.Gate.Capabilities.LiveRelays);

        var modem = JsonSerializer.Deserialize(
            """
            {
              "gate": {
                "phoneNumber": "5550100",
                "connType": "im_server_modem",
                "capabilities": { "liveRelays": false, "fullImageSync": false, "incrementalTransactions": true }
              },
              "portal": { "buzzEnabled": false }
            }
            """,
            DoorkingJsonContext.Default.PortalMeReply);
        Assert.NotNull(modem);
        Assert.Equal(ConnTypes.ImServerModem, modem.Gate.ConnType);
        Assert.False(modem.Gate.Capabilities.LiveRelays);
        Assert.False(modem.Portal.BuzzEnabled);
    }

    [Fact]
    public void PortalStatusReply_LiveRelaysSupportedDefaultsToFalse()
    {
        var legacy = JsonSerializer.Deserialize(
            """{"available":true,"cooldownSeconds":0}""",
            DoorkingJsonContext.Default.PortalStatusReply);
        Assert.NotNull(legacy);
        Assert.False(legacy.LiveRelaysSupported);

        var modem = JsonSerializer.Deserialize(
            """{"available":true,"cooldownSeconds":0,"liveRelaysSupported":false}""",
            DoorkingJsonContext.Default.PortalStatusReply);
        Assert.NotNull(modem);
        Assert.False(modem.LiveRelaysSupported);
    }

    [Fact]
    public void GateRequests_SerializeConnTypeOnlyWhenSet()
    {
        var addJson = JsonSerializer.Serialize(
            new AddGateRequest("5550199", "1234", "dks-user", "dks-pass", connType: ConnTypes.DksVoip),
            DoorkingJsonContext.Default.AddGateRequest);
        Assert.Contains("\"connType\":\"dks_voip\"", addJson);

        var loginJson = JsonSerializer.Serialize(
            new GateLoginUpdateRequest("dks_admin"),
            DoorkingJsonContext.Default.GateLoginUpdateRequest);
        Assert.DoesNotContain("connType", loginJson);

        var loginWithType = JsonSerializer.Serialize(
            new GateLoginUpdateRequest("dks_admin", connType: ConnTypes.ImServerModem),
            DoorkingJsonContext.Default.GateLoginUpdateRequest);
        Assert.Contains("\"connType\":\"im_server_modem\"", loginWithType);
    }

    [Fact]
    public void SessionResponse_Transports_DeserializeWhenPresentAndNullWhenMissing()
    {
        var session = JsonSerializer.Deserialize(
            """{"transports":{"networkEnabled":true,"allowedPorts":[1040,2040],"serialEnabled":false}}""",
            DoorkingJsonContext.Default.SessionResponse);
        Assert.NotNull(session?.Transports);
        Assert.True(session.Transports.NetworkEnabled);
        Assert.Equal([1040, 2040], session.Transports.AllowedPorts);
        Assert.False(session.Transports.SerialEnabled);
        Assert.Equal(new TransportsInfo(true, [1040, 2040], false), session.Transports);

        Assert.Null(JsonSerializer.Deserialize("{}", DoorkingJsonContext.Default.SessionResponse)?.Transports);

        var partial = JsonSerializer.Deserialize("""{"serialEnabled":true}""", DoorkingJsonContext.Default.TransportsInfo);
        Assert.NotNull(partial);
        Assert.True(partial.SerialEnabled);
        Assert.False(partial.NetworkEnabled);
        Assert.Empty(partial.AllowedPorts);
    }

    [Fact]
    public void GateLogin_DeserializesDirectLinkFields()
    {
        var tcp = JsonSerializer.Deserialize(
            """{"dksUser":"","dksPasswordSet":false,"connType":"network_tcp","netHost":"10.0.0.5","netPort":1040,"dksPhone":null}""",
            DoorkingJsonContext.Default.GateLoginDto);
        Assert.NotNull(tcp);
        Assert.Equal("network_tcp", tcp.ConnType);
        Assert.Equal("10.0.0.5", tcp.NetHost);
        Assert.Equal(1040, tcp.NetPort);
        Assert.Null(tcp.DksPhone);

        var serial = JsonSerializer.Deserialize(
            """{"connType":"rs232","serialDevice":"COM3","serialBaud":19200}""",
            DoorkingJsonContext.Default.GateLoginDto);
        Assert.Equal("COM3", serial?.SerialDevice);
        Assert.Equal(19200, serial?.SerialBaud);

        var soap = JsonSerializer.Deserialize(
            """{"dksUser":"dks_admin","dksPasswordSet":true,"dksPhone":"5550123"}""",
            DoorkingJsonContext.Default.GateLoginDto);
        Assert.Equal("5550123", soap?.DksPhone);
        Assert.Null(soap?.NetHost);
    }

    [Fact]
    public void AddGateRequest_DirectLinks_OmitDksFieldsAndBlankPhone()
    {
        var tcpJson = JsonSerializer.Serialize(
            new AddGateRequest(null, "1234", null, null, connType: ConnTypes.NetworkTcp, netHost: "gate.local", netPort: 1040),
            DoorkingJsonContext.Default.AddGateRequest);
        Assert.Contains("\"netHost\":\"gate.local\"", tcpJson);
        Assert.Contains("\"netPort\":1040", tcpJson);
        Assert.DoesNotContain("dksUser", tcpJson);
        Assert.DoesNotContain("dksPassword", tcpJson);
        Assert.DoesNotContain("phoneNumber", tcpJson);
        Assert.DoesNotContain("serial", tcpJson);

        var serialJson = JsonSerializer.Serialize(
            new AddGateRequest(null, "1234", null, null, connType: ConnTypes.Rs232, serialDevice: "/dev/ttyUSB0", serialBaud: 19200),
            DoorkingJsonContext.Default.AddGateRequest);
        Assert.Contains("\"serialDevice\":\"/dev/ttyUSB0\"", serialJson);
        Assert.Contains("\"serialBaud\":19200", serialJson);
        Assert.DoesNotContain("netHost", serialJson);
        Assert.DoesNotContain("dksUser", serialJson);

        var soapJson = JsonSerializer.Serialize(
            new AddGateRequest(null, "1234", "dks-user", "dks-pass", dksPhone: "5550123"),
            DoorkingJsonContext.Default.AddGateRequest);
        Assert.Contains("\"dksPhone\":\"5550123\"", soapJson);
        Assert.Contains("\"dksUser\":\"dks-user\"", soapJson);
        Assert.DoesNotContain("phoneNumber", soapJson);
    }

    [Fact]
    public void GateLoginUpdateRequest_SerializesOnlyGivenLinkFields()
    {
        var tcpJson = JsonSerializer.Serialize(
            new GateLoginUpdateRequest(null, connType: ConnTypes.NetworkTcp, netHost: "10.0.0.5", netPort: 2040),
            DoorkingJsonContext.Default.GateLoginUpdateRequest);
        Assert.Contains("\"connType\":\"network_tcp\"", tcpJson);
        Assert.Contains("\"netHost\":\"10.0.0.5\"", tcpJson);
        Assert.Contains("\"netPort\":2040", tcpJson);
        Assert.DoesNotContain("dksUser", tcpJson);
        Assert.DoesNotContain("dksPhone", tcpJson);
        Assert.DoesNotContain("serial", tcpJson);
        Assert.DoesNotContain("dksPassword", tcpJson);
        Assert.DoesNotContain("masterCode", tcpJson);

        var serialJson = JsonSerializer.Serialize(
            new GateLoginUpdateRequest(null, serialDevice: "COM3", serialBaud: 9600),
            DoorkingJsonContext.Default.GateLoginUpdateRequest);
        Assert.Contains("\"serialDevice\":\"COM3\"", serialJson);
        Assert.Contains("\"serialBaud\":9600", serialJson);
        Assert.DoesNotContain("dksPassword", serialJson);
        Assert.DoesNotContain("masterCode", serialJson);

        var withCode = JsonSerializer.Serialize(
            new GateLoginUpdateRequest(null, masterCode: "1234", connType: ConnTypes.Rs232),
            DoorkingJsonContext.Default.GateLoginUpdateRequest);
        Assert.Contains("\"masterCode\":\"1234\"", withCode);
        Assert.DoesNotContain("dksPassword", withCode);

        var clearPhone = JsonSerializer.Serialize(
            new GateLoginUpdateRequest("dks_admin", dksPhone: string.Empty),
            DoorkingJsonContext.Default.GateLoginUpdateRequest);
        Assert.Contains("\"dksPhone\":\"\"", clearPhone);
        Assert.DoesNotContain("netHost", clearPhone);
    }

    [Fact]
    public void GateInfo_And_GateLogin_LocalSerial_DeserializeServerInitiated()
    {
        var gate = JsonSerializer.Deserialize(
            """
            {"phoneNumber":"9000001","siteName":"Shop Gate","connType":"local_serial",
             "capabilities":{"liveRelays":false,"fullImageSync":true,"incrementalTransactions":false,"serverInitiated":false}}
            """,
            DoorkingJsonContext.Default.GateInfoDto);
        Assert.NotNull(gate);
        Assert.Equal(ConnTypes.LocalSerial, gate.ConnType);
        Assert.NotNull(gate.Capabilities);
        Assert.False(gate.Capabilities.LiveRelays);
        Assert.True(gate.Capabilities.FullImageSync);
        Assert.False(gate.Capabilities.IncrementalTransactions);
        Assert.False(gate.Capabilities.ServerInitiated);

        // An incomplete capability response must not grant server-initiated actions.
        var legacy = JsonSerializer.Deserialize(
            """{"phoneNumber":"5550100","connType":"dks_cellular","capabilities":{"liveRelays":true,"fullImageSync":false,"incrementalTransactions":false}}""",
            DoorkingJsonContext.Default.GateInfoDto);
        Assert.NotNull(legacy?.Capabilities);
        Assert.False(legacy.Capabilities.ServerInitiated);

        var login = JsonSerializer.Deserialize(
            """{"connType":"local_serial","serialBaud":9600,"capabilities":{"liveRelays":false,"fullImageSync":true,"incrementalTransactions":false,"serverInitiated":false}}""",
            DoorkingJsonContext.Default.GateLoginDto);
        Assert.NotNull(login);
        Assert.Equal(ConnTypes.LocalSerial, login.ConnType);
        Assert.Equal(9600, login.SerialBaud);
        Assert.False(login.Capabilities.ServerInitiated);
    }

    [Fact]
    public void GateLoginAndAddGate_CarryBridgeFields()
    {
        var login = JsonSerializer.Deserialize(
            """{"connType":"serial_bridge","bridge":{"id":"a1b2","displayId":"A1B2","name":"Gate","state":"assigned","online":true,"features":["identify_led"],"registeredBy":"alice","registeredAt":"t"}}""",
            DoorkingJsonContext.Default.GateLoginDto)!;
        Assert.Equal(ConnTypes.SerialBridge, login.ConnType);
        Assert.Equal("A1B2", login.Bridge!.DisplayId);
        Assert.Equal(["identify_led"], login.Bridge.Features);

        var json = JsonSerializer.Serialize(
            new AddGateRequest(null, "1234", null, null, connType: ConnTypes.SerialBridge, bridgeDevice: "a1b2c3d4e5f60718", bridgeClaimCode: "ABCD-2345", bridgeName: "Main"),
            DoorkingJsonContext.Default.AddGateRequest);
        Assert.Contains("\"bridgeDevice\":\"a1b2c3d4e5f60718\"", json);
        Assert.Contains("\"bridgeClaimCode\":\"ABCD-2345\"", json);
        Assert.Contains("\"bridgeName\":\"Main\"", json);
        Assert.DoesNotContain("netHost", json);
    }

    [Fact]
    public void TransportsJobAndPreview_CarryBridgeFields()
    {
        var transports = JsonSerializer.Deserialize(
            """{"networkEnabled":true,"allowedPorts":[1040],"serialEnabled":false,"bridgeEnabled":true,"bridgeHost":"bridge.example.test","radioUpdateEnabled":true}""",
            DoorkingJsonContext.Default.TransportsInfo)!;
        Assert.True(transports.BridgeEnabled);
        Assert.Equal("bridge.example.test", transports.BridgeHost);
        Assert.True(transports.RadioUpdateEnabled);
        Assert.NotEqual(transports, transports with { BridgeEnabled = false });

        var job = JsonSerializer.Deserialize("""{"state":"failed","linkOffline":true}""", DoorkingJsonContext.Default.JobDto)!;
        Assert.True(job.LinkOffline);
        Assert.Null(JsonSerializer.Deserialize("""{"state":"idle"}""", DoorkingJsonContext.Default.JobDto)!.LinkOffline);

        var preview = JsonSerializer.Deserialize("""{"bridgeUnsafeSection":"relays"}""", DoorkingJsonContext.Default.SendPreviewDto)!;
        Assert.Equal("relays", preview.BridgeUnsafeSection);
    }

    [Fact]
    public void BridgeRequests_SerializeExactWireShapes()
    {
        Assert.Equal(
            """{"deviceId":"a1b2c3d4e5f6","claimCode":"ABCD-EFGH","assign":true}""",
            JsonSerializer.Serialize(
                new ClaimBridgeRequest { DeviceId = "a1b2c3d4e5f6", ClaimCode = "ABCD-EFGH", Assign = true },
                DoorkingJsonContext.Default.ClaimBridgeRequest));
        Assert.Equal("""{"confirm":true}""", JsonSerializer.Serialize(new RevokeBridgeRequest(), DoorkingJsonContext.Default.RevokeBridgeRequest));
    }

    [Fact]
    public void BridgeAdminStatus_Deserializes()
    {
        var status = JsonSerializer.Deserialize(
            """
            {"deviceId":"d","firmware":"1.2.0","idf":"v6.1.1","boardVariant":"p4-eth","keySource":"ecdsa_efuse","uptimeS":10,"resetReason":"power_on",
             "network":{"link":"ethernet","ethLinkUp":true,"ipv4Mode":"dhcp","ipv4":"192.0.2.10","gateway":"192.0.2.1","dns":"192.0.2.1"},
             "server":{"host":"bridge.example.test","state":"connected"},
             "serial":{"ready":true,"baud":19200,"rxBytes":1,"txBytes":2,"dropped":0},
             "radio":{"state":"ok","profileVerified":true,"lastResult":null},
             "config":{"configured":true,"linked":true,"lastChange":"committed"},
             "clock":{"floorSet":true,"lastServerTimeAt":1767225600000}}
            """,
            DoorkingJsonContext.Default.BridgeAdminStatus)!;
        Assert.Equal("v6.1.1", status.Idf);
        Assert.Null(status.Radio.LastResult);
        Assert.Equal("committed", status.Config.LastChange);

        var grant = JsonSerializer.Deserialize(
            """{"grantId":"g1","username":"dks-grant","password":"p","ttlS":300,"expiresAt":"2026-01-01T00:05:00Z"}""",
            DoorkingJsonContext.Default.BridgeLocalAuthGrant)!;
        Assert.Equal(300, grant.TtlS);

        var atResult = JsonSerializer.Deserialize(
            """{"ok":true,"radio":"ok","exitConfirmed":true,"results":[{"command":"AT+SF?","reply":"7","ok":true}]}""",
            DoorkingJsonContext.Default.BridgeAtResult)!;
        Assert.Equal("AT+SF?", Assert.Single(atResult.Results).Command);
    }


    [Fact]
    public void BridgeOtaReplies_Deserialize()
    {
        var latest = JsonSerializer.Deserialize(
            """
            {"repo":"owner/repo","tag":"v1.2.0","version":"1.2.0","publishedAt":null,"releaseUrl":"https://example.test/r","notes":null,
             "variants":[{"boardVariant":"p4-eth","version":"1.2.0","filename":"eth.bin","size":1024,"sha256":"ab","alreadyImported":true,"releaseId":"r1"}]}
            """,
            DoorkingJsonContext.Default.GithubBridgeOtaLatest)!;
        Assert.True(latest.Variants[0].AlreadyImported);
        Assert.Equal("r1", latest.Variants[0].ReleaseId);

        var release = """{"id":"r1","version":"1.2.0","boardVariant":"p4-eth","sha256":"ab","sizeBytes":1024,"notes":null,"pqSig":{"alg":"ml-dsa","keyId":"k","sigB64":"c2ln"},"createdAt":"t"}""";
        var import = JsonSerializer.Deserialize(
            $$"""{"repo":"o/r","tag":"v1.2.0","version":"1.2.0","imported":[{{release}}],"skipped":[]}""",
            DoorkingJsonContext.Default.GithubBridgeOtaImportResult)!;
        Assert.Equal("ml-dsa", import.Imported[0].PqSig!.Alg);
        Assert.Empty(import.Skipped);

        var ota = JsonSerializer.Deserialize(
            """{"ota":{"deviceId":"d","state":"downloading","releaseId":"r1","version":"1.2.0","boardVariant":"p4-eth","bytes":5,"total":10,"percent":50,"error":null,"restarting":false,"updatedAt":"t"}}""",
            DoorkingJsonContext.Default.BridgeOtaStatusReply)!;
        Assert.Equal(50, ota.Ota!.Percent);
        Assert.Null(JsonSerializer.Deserialize("""{"ota":null}""", DoorkingJsonContext.Default.BridgeOtaStatusReply)!.Ota);

        Assert.Equal(
            """{"releaseId":"r1"}""",
            JsonSerializer.Serialize(new BridgeOtaStartRequest { ReleaseId = "r1" }, DoorkingJsonContext.Default.BridgeOtaStartRequest));
        Assert.Equal(
            """{"tag":"v1.2.0"}""",
            JsonSerializer.Serialize(new GithubBridgeOtaImportRequest { Tag = "v1.2.0" }, DoorkingJsonContext.Default.GithubBridgeOtaImportRequest));
    }

    [Fact]
    public void BridgeProvisioningDtos_RoundTrip()
    {
        var info = JsonSerializer.Deserialize(
            """{"ok":true,"deviceId":"d","firmware":"1","boardVariant":"p4-wifi6","chipRev":"v1","keySource":"nvs_sw","features":["wifi"],"configured":true,"linked":true,"network":{"link":"wifi","ipv4Mode":"static","hostname":"h"},"server":{"host":"bridge.example.test","stage":"connected","state":"assigned"},"serialReady":true,"unknownField":1}""",
            DoorkingJsonContext.Default.BridgeProvisionInfo)!;
        Assert.True(info.IsSec2Required);
        Assert.Equal("static", info.Network.Ipv4Mode);

        Assert.Equal(
            """{"op":"configure","wifiSsid":"Office","wifiPass":"password123","hostname":"gate-1"}""",
            JsonSerializer.Serialize(
                new BridgeConfigureRequest { WifiSsid = "Office", WifiPass = "password123", Hostname = "gate-1" },
                DoorkingJsonContext.Default.BridgeConfigureRequest));
        var err = JsonSerializer.Deserialize("""{"ok":false,"error":"field_not_allowed","field":"wifiSsid"}""", DoorkingJsonContext.Default.BridgeConfigureReply)!;
        Assert.False(err.Ok);
        Assert.Equal("wifiSsid", err.Field);
    }

    [Fact]
    public void Series1812_BoardInfo_AndSettingsDtos_RoundTripViaJsonContext()
    {
        var board = new BoardInfoDto(1812, 14, "AB")
        {
            Notices = [new BoardNoticeDto("warning", "fixture_notice", "Check the board before sending.")],
        };
        var boardJson = JsonSerializer.Serialize(board, DoorkingJsonContext.Default.BoardInfoDto);
        var parsedBoard = JsonSerializer.Deserialize(boardJson, DoorkingJsonContext.Default.BoardInfoDto)!;
        Assert.Equal((board.BoardId, board.FwRev, board.CompatSuffix),
            (parsedBoard.BoardId, parsedBoard.FwRev, parsedBoard.CompatSuffix));
        Assert.Equal(Assert.Single(board.Notices), Assert.Single(parsedBoard.Notices));

        var setting = new GateSettingRowDto
        {
            Key = "relayMode",
            Group = "Relays",
            Name = "Relay Mode",
            Value = "momentary",
            Editable = true,
            Kind = "enum",
            Min = 0,
            Max = 1,
            Options =
            [
                new GateSettingOptionDto("momentary", "Momentary"),
                new GateSettingOptionDto("hold", "Hold"),
            ],
            MinFwRev = 12,
            MaxFwRev = 20,
            Help = "Select relay activation behavior.",
        };
        var reply = new SettingsReply
        {
            Pulled = "2026-01-01T00:00:00Z",
            SystemFamily = SystemFamilies.Series1812,
            BoardInfo = board,
            Fields = [setting],
        };
        var replyJson = JsonSerializer.Serialize(reply, DoorkingJsonContext.Default.SettingsReply);
        var parsedReply = JsonSerializer.Deserialize(replyJson, DoorkingJsonContext.Default.SettingsReply)!;
        Assert.Equal(SystemFamilies.Series1812, parsedReply.SystemFamily);
        Assert.Equal(board, parsedReply.BoardInfo);
        Assert.Single(parsedReply.Fields);
        Assert.Equal("enum", parsedReply.Fields[0].Kind);
        Assert.Equal(2, parsedReply.Fields[0].Options!.Count);
        Assert.Equal("hold", parsedReply.Fields[0].Options![1].Value);
        Assert.Equal(12, parsedReply.Fields[0].MinFwRev);
        Assert.Equal(20, parsedReply.Fields[0].MaxFwRev);

        // Legacy Series-30 row without 1812 fields defaults cleanly.
        const string legacyJson = """{"pulled":"t","saved":"","fields":[{"key":"siteName","group":"General","name":"Site","offset":0,"size":10,"value":"Main","gate":"Main","editable":true,"secret":false}]}""";
        var legacy = JsonSerializer.Deserialize(legacyJson, DoorkingJsonContext.Default.SettingsReply)!;
        Assert.Equal(SystemFamilies.Series30, legacy.SystemFamily);
        Assert.Null(legacy.BoardInfo);
        Assert.Null(legacy.Fields[0].Kind);
        Assert.Null(legacy.Fields[0].Options);
    }

    [Fact]
    public void Series1812_Resident_AndTransactionDtos_HandleOptionalFields()
    {
        const string residentJson = """{"directoryCode":"dev-51","name":"Gate Card","slotIndex":50,"dirCodeByte":50,"deviceOnly":true,"devType":"card","deviceNumber":"12345","timeZones":[0,2,6],"relayMode":"hold"}""";
        var resident = JsonSerializer.Deserialize(residentJson, DoorkingJsonContext.Default.ResidentRowDto)!;
        Assert.Equal(50, resident.SlotIndex);
        Assert.Equal(50, resident.DirCodeByte);
        Assert.True(resident.DeviceOnly);
        Assert.Equal("card", resident.DevType);
        Assert.Equal("12345", resident.DeviceNumber);
        Assert.Equal([0, 2, 6], resident.TimeZones);
        Assert.Equal("hold", resident.RelayMode);

        var tx = JsonSerializer.Deserialize("""{"eventType":"Entry Code","emailSent":true}""", DoorkingJsonContext.Default.TransactionRowDto)!;
        Assert.True(tx.EmailSent);
    }

    [Fact]
    public void SystemFamilies_AndGateCapabilities_Wave4DefaultsEqualityAndJsonRoundTrip()
    {
        Assert.True(SystemFamilies.IsSeries4e("series4e"));
        Assert.True(SystemFamilies.IsSeries4e(" SERIES4E "));
        Assert.False(SystemFamilies.IsSeries4e(SystemFamilies.Series30));
        Assert.Equal("Series 4E (1803PC/1815/1817/1818)", SystemFamilies.FamilyLabel(SystemFamilies.Series4e));
        Assert.Equal("Series 4E", SystemFamilies.FamilyShortLabel(SystemFamilies.Series4e));
        Assert.Equal("Series 30", SystemFamilies.FamilyShortLabel(SystemFamilies.Series30));
        Assert.Equal("Series 1812", SystemFamilies.FamilyShortLabel(SystemFamilies.Series1812));

        var restricted = GateCapabilities.EmptyRestricted;
        Assert.Empty(restricted.AreaCodeModes);
        Assert.Empty(restricted.SerialBauds);
        Assert.False(restricted.SupportsOutsideLineDigit);
        Assert.False(restricted.SupportsDownloadStamps);
        Assert.False(restricted.SupportsMemPlus);
        Assert.False(restricted.SupportsRelay0);
        Assert.False(restricted.LocalRelays);
        Assert.Null(restricted.LiveRelaysMessage);
        Assert.False(restricted.SupportsCapability("supportsRelay0"));
        Assert.False(restricted.SupportsCapability("supportsMemPlus"));
        Assert.True(restricted.SupportsCapability(null));
        Assert.True(restricted.SupportsCapability(""));
        Assert.True(restricted.SupportsCapability("supportsFutureFeature"));

        var caps = new GateCapabilities(
            liveRelays: true,
            systemFamily: SystemFamilies.Series4e,
            areaCodeModes: [0, 1],
            serialBauds: [9600, 19200],
            supportsOutsideLineDigit: true,
            supportsDownloadStamps: true,
            supportsMemPlus: true,
            supportsRelay0: true,
            localRelays: true,
            liveRelaysMessage: "Custom server note");
        Assert.True(caps.SupportsCapability("supportsOutsideLineDigit"));
        Assert.True(caps.SupportsCapability("localRelays"));
        Assert.False(caps.SupportsCapability("supportsTracker"));

        var json = JsonSerializer.Serialize(caps, DoorkingJsonContext.Default.GateCapabilities);
        var roundTripped = JsonSerializer.Deserialize(json, DoorkingJsonContext.Default.GateCapabilities)!;
        Assert.Equal(caps, roundTripped);
        Assert.Equal(caps.GetHashCode(), roundTripped.GetHashCode());

        var differentModes = caps with { AreaCodeModes = [1, 0] };
        var differentBauds = caps with { SerialBauds = [19200] };
        Assert.NotEqual(caps, differentModes);
        Assert.NotEqual(caps, differentBauds);
    }

    [Fact]
    public void Wave4_Dtos_AndThreeStateRequests_SerializeAndDeserialize()
    {
        var gateJson = """{"phoneNumber":"5550100","siteName":"Main","systemFamily":"series4e","boardModel":"1815","boardRevision":"B","memPlus":"Y"}""";
        var gate = JsonSerializer.Deserialize(gateJson, DoorkingJsonContext.Default.GateInfoDto)!;
        Assert.Equal("1815", gate.BoardModel);
        Assert.Equal("B", gate.BoardRevision);
        Assert.Equal("Y", gate.MemPlus);

        var addReq = new AddGateRequest("5550100", "1234", "u", "p", systemFamily: SystemFamilies.Series4e, boardModel: "1815", boardRevision: "B", memPlus: "N");
        var addJson = JsonSerializer.Serialize(addReq, DoorkingJsonContext.Default.AddGateRequest);
        var addParsed = JsonSerializer.Deserialize(addJson, DoorkingJsonContext.Default.AddGateRequest)!;
        Assert.Equal("1815", addParsed.BoardModel);
        Assert.Equal("B", addParsed.BoardRevision);
        Assert.Equal("N", addParsed.MemPlus);

        var loginJson = """
            {
              "connType":"dks_cellular",
              "systemFamily":"series30",
              "boardModel":"1835",
              "boardRevision":"G",
              "memPlus":"Y",
              "profileCheck":{"state":"mismatch","chip":1},
              "relayHolds":[
                {"phone":"5550100","relay":0,"releaseAt":"2026-12-22T15:00:00Z","setBy":"admin","createdAt":"2026-12-22T14:00:00Z","attempts":1,"lastError":null},
                {"phone":"5550100","relay":1,"releaseAt":null,"setBy":"admin","createdAt":"2026-12-22T14:05:00Z","attempts":0,"lastError":"timeout"}
              ]
            }
            """;
        var login = JsonSerializer.Deserialize(loginJson, DoorkingJsonContext.Default.GateLoginDto)!;
        Assert.Equal("1835", login.BoardModel);
        Assert.Equal("G", login.BoardRevision);
        Assert.Equal("Y", login.MemPlus);
        Assert.Equal("mismatch", login.ProfileCheck!.State);
        Assert.Equal(1, login.ProfileCheck.Chip);
        Assert.Equal(2, login.RelayHolds.Count);
        Assert.Equal("2026-12-22T15:00:00Z", login.RelayHolds[0].ReleaseAt);
        Assert.Null(login.RelayHolds[1].ReleaseAt);
        Assert.Equal("timeout", login.RelayHolds[1].LastError);

        var updateReply = JsonSerializer.Deserialize("""{"changed":true,"checking":false}""", DoorkingJsonContext.Default.GateLoginUpdateReply)!;
        Assert.True(updateReply.Changed);
        Assert.False(updateReply.Checking);

        var removeReply = JsonSerializer.Deserialize("""{"relayHolds":[{"phone":"5550100","relay":1,"releaseAt":null,"setBy":"a","createdAt":"t","attempts":0}]}""", DoorkingJsonContext.Default.RemoveRelayHoldReply)!;
        Assert.Single(removeReply.RelayHolds);
        Assert.Null(removeReply.RelayHolds[0].ReleaseAt);

        var capsReply = JsonSerializer.Deserialize("""{"connType":"rs232","capabilities":{"systemFamily":"series4e","serialBauds":[9600]}}""", DoorkingJsonContext.Default.GateCapabilitiesReply)!;
        Assert.Equal("rs232", capsReply.ConnType);
        Assert.Equal([9600], capsReply.Capabilities.SerialBauds);

        var session = JsonSerializer.Deserialize("""{"boardModels":[{"model":"1815","systemFamily":"series4e"}],"boardRevisions":["A","B"]}""", DoorkingJsonContext.Default.SessionResponse)!;
        Assert.Equal("1815", Assert.Single(session.BoardModels).Model);
        Assert.Equal(SystemFamilies.Series4e, session.BoardModels[0].SystemFamily);
        Assert.Equal(["A", "B"], session.BoardRevisions);

        var job = JsonSerializer.Deserialize("""{"state":"failed","errorCode":"BOARD_CHANGED_OUT_OF_BAND","error":"changed"}""", DoorkingJsonContext.Default.JobDto)!;
        Assert.Equal(JobErrorCodes.BoardChangedOutOfBand, job.ErrorCode);

        var preview = JsonSerializer.Deserialize("""{"sendBlockers":[{"source":"board_profile","code":"RELAY0_UNSUPPORTED","change":{"key":"relay0","label":"Relay 0","change":"blocked"},"message":"Relay 0 not supported"}]}""", DoorkingJsonContext.Default.SendPreviewDto)!;
        var blocker = Assert.Single(preview.SendBlockers);
        Assert.Equal(SendBlockerSources.BoardProfile, blocker.Source);
        Assert.Equal("RELAY0_UNSUPPORTED", blocker.Code);
        Assert.Equal("relay0", blocker.Change!.Key);
        Assert.Equal("Relay 0 not supported", blocker.Message);

        var setting = JsonSerializer.Deserialize("""{"key":"outsideLine","requires":"supportsOutsideLineDigit"}""", DoorkingJsonContext.Default.GateSettingRowDto)!;
        Assert.Equal("supportsOutsideLineDigit", setting.Requires);

        var threeState = new GateLoginUpdateRequest(dksUser: null, boardModel: null, boardRevision: "", memPlus: "Y");
        var threeStateJson = JsonSerializer.Serialize(threeState, DoorkingJsonContext.Default.GateLoginUpdateRequest);
        Assert.DoesNotContain("\"boardModel\"", threeStateJson, StringComparison.Ordinal);
        Assert.Contains("\"boardRevision\":\"\"", threeStateJson, StringComparison.Ordinal);
        Assert.Contains("\"memPlus\":\"Y\"", threeStateJson, StringComparison.Ordinal);

        var sendNormal = JsonSerializer.Serialize(new SendGateRequest(true, null), DoorkingJsonContext.Default.SendGateRequest);
        Assert.Equal("""{"confirm":true}""", sendNormal);
        var sendForce = JsonSerializer.Serialize(new SendGateRequest(true, true), DoorkingJsonContext.Default.SendGateRequest);
        Assert.Equal("""{"confirm":true,"forceOverwrite":true}""", sendForce);

        var openReply = JsonSerializer.Deserialize(
            """{"gate":{"phoneNumber":"5550100","siteName":"North"}}""",
            DoorkingJsonContext.Default.OpenGateReply)!;
        Assert.Equal("5550100", openReply.Gate!.PhoneNumber);
        Assert.Equal("North", openReply.Gate.SiteName);

        var nullOpenReply = JsonSerializer.Deserialize("""{"gate":null}""", DoorkingJsonContext.Default.OpenGateReply)!;
        Assert.Null(nullOpenReply.Gate);
    }
}
