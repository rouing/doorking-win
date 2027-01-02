using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Doorking.Core.Auth;
using Doorking.Core.Bridge;
using Doorking.Core.Domain;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class Stage3DormancyTests
{
    private const string ExpectedContractVersion = "1.7.0";
    private const string ExpectedVectorsSha256 = "e6c1a92e94dd12a77a6b296aeb743c1b9d87b8473b699ce201329570aad8334a";

    private static string VectorsPath =>
        Path.Combine(AppContext.BaseDirectory, "TestData", "dormancy-vectors.json");

    [Fact]
    public void DormancyVectors_ContractVersionSha256AndAllVectorsPass()
    {
        Assert.True(File.Exists(VectorsPath), $"Missing vector file at {VectorsPath}");

        var bytes = File.ReadAllBytes(VectorsPath);
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Assert.Equal(ExpectedVectorsSha256, sha256);

        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;
        Assert.Equal(ExpectedContractVersion, root.GetProperty("contractVersion").GetString());

        var vectors = root.GetProperty("vectors");
        Assert.Equal(80, vectors.GetArrayLength());

        foreach (var vec in vectors.EnumerateArray())
        {
            var id = vec.GetProperty("id").GetString() ?? "(unnamed)";
            var key = vec.GetProperty("key").GetString()!;
            var ctxEl = vec.GetProperty("context");

            var systemFamily = ctxEl.GetProperty("systemFamily").GetString()!;
            var settings = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var prop in ctxEl.GetProperty("settings").EnumerateObject())
            {
                settings[prop.Name] = prop.Value.GetString() ?? string.Empty;
            }

            var capEl = ctxEl.GetProperty("capabilities");
            var capabilities = new GateCapabilities
            {
                SystemFamily = systemFamily,
                SupportsRelay0 = capEl.GetProperty("supportsRelay0").GetBoolean(),
                SupportsSecurityLevels = capEl.GetProperty("supportsSecurityLevels").GetBoolean(),
                SupportsApb = capEl.GetProperty("supportsApb").GetBoolean(),
                SupportsElevators = capEl.GetProperty("supportsElevators").GetBoolean(),
                SupportsOutsideLineDigit = capEl.GetProperty("supportsOutsideLineDigit").GetBoolean(),
                SupportsTracker = capEl.GetProperty("supportsTracker").GetBoolean(),
            };

            GateTrackerDto? tracker = null;
            if (ctxEl.TryGetProperty("prefs", out var prefsEl)
                && prefsEl.ValueKind == JsonValueKind.Object
                && prefsEl.TryGetProperty("tracker", out var trackerEl)
                && trackerEl.ValueKind == JsonValueKind.Object)
            {
                tracker = new GateTrackerDto
                {
                    Enabled = trackerEl.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.True,
                    Tracker1 = trackerEl.TryGetProperty("tracker1", out var t1) && t1.ValueKind == JsonValueKind.True,
                    Tracker2 = trackerEl.TryGetProperty("tracker2", out var t2) && t2.ValueKind == JsonValueKind.True,
                };
            }

            bool? portalApb = null;
            if (ctxEl.TryGetProperty("portalAntiPassBackEnabled", out var portalApbEl)
                && portalApbEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                portalApb = portalApbEl.GetBoolean();
            }

            var ctx = new SettingDormancyContext(systemFamily, settings, capabilities, tracker, portalApb);
            var actual = SettingDormancyEvaluator.Evaluate(key, ctx);
            var expectedEl = vec.GetProperty("expected");

            if (expectedEl.ValueKind == JsonValueKind.Null)
            {
                Assert.True(
                    actual is null,
                    $"Vector '{id}' ({key}): expected null dormancy, got {actual?.Code}/{actual?.Extent}/{actual?.ControlledBy}");
                continue;
            }

            Assert.True(actual is not null, $"Vector '{id}' ({key}): expected dormancy, got null");
            var actualValue = actual!;

            var expectedDto = JsonSerializer.Deserialize(
                expectedEl.GetRawText(),
                DoorkingJsonContext.Default.SettingDormancyDto);
            Assert.NotNull(expectedDto);

            Assert.Equal(expectedDto!.Code, actualValue.Code);
            Assert.Equal(expectedDto.Extent, actualValue.Extent);
            Assert.Equal(expectedDto.ControlledBy, actualValue.ControlledBy);

            if (expectedEl.TryGetProperty("storedValue", out var svEl))
            {
                Assert.Equal(svEl.GetString(), actualValue.StoredValue);
            }
            else
            {
                Assert.Null(actualValue.StoredValue);
            }

            if (expectedEl.TryGetProperty("dormantRelays", out var relaysEl) && relaysEl.ValueKind == JsonValueKind.Array)
            {
                var expectedRelays = relaysEl.EnumerateArray().Select(static x => x.GetInt32()).ToArray();
                Assert.NotNull(actualValue.DormantRelays);
                Assert.Equal(expectedRelays, actualValue.DormantRelays);
            }
            else
            {
                Assert.Null(actualValue.DormantRelays);
            }

            // Round-trip evaluated DTO through Native AOT DoorkingJsonContext.
            var serialized = JsonSerializer.Serialize(actualValue, DoorkingJsonContext.Default.SettingDormancyDto);
            var roundTripped = JsonSerializer.Deserialize(serialized, DoorkingJsonContext.Default.SettingDormancyDto);
            Assert.NotNull(roundTripped);
            Assert.Equal(actualValue.Code, roundTripped!.Code);
            Assert.Equal(actualValue.Extent, roundTripped.Extent);
            Assert.Equal(actualValue.ControlledBy, roundTripped.ControlledBy);
            Assert.Equal(actualValue.StoredValue, roundTripped.StoredValue);
        }
    }

    [Fact]
    public void AotJsonDeserialization_DecodesStage3DormantAndNotesAcrossReplies()
    {
        const string settingsJson = """
            {
              "revision": "rev-s3",
              "pulled": "2027-01-01T12:00:00Z",
              "saved": "2027-01-01T12:05:00Z",
              "systemFamily": "series30",
              "fields": [
                {
                  "key": "relay1Time",
                  "group": "Relays",
                  "name": "Relay 1 Time",
                  "offset": 0,
                  "size": 1,
                  "value": "0",
                  "gate": "0",
                  "editable": false,
                  "dormant": {
                    "code": "TRACKER_LOCKED",
                    "extent": "whole",
                    "controlledBy": "tracker.tracker1",
                    "reason": "Tracker 1 locks Relay 1 strike time to 0s.",
                    "storedValue": "7",
                    "dormantRelays": [1]
                  }
                }
              ],
              "notes": [
                {
                  "scope": "setting",
                  "code": "TRACKER_LOCKED",
                  "key": "relay1Time",
                  "label": "Relay 1 Strike Time",
                  "message": "Relay 1 strike time (7s) is stored, not in use while Tracker 1 locks it to 0s.",
                  "keys": ["relay1Time"]
                }
              ]
            }
            """;

        var settings = JsonSerializer.Deserialize(settingsJson, DoorkingJsonContext.Default.SettingsReply);
        Assert.NotNull(settings);
        var field = Assert.Single(settings!.Fields);
        Assert.NotNull(field.Dormant);
        Assert.Equal("TRACKER_LOCKED", field.Dormant!.Code);
        Assert.Equal("whole", field.Dormant.Extent);
        Assert.Equal("tracker.tracker1", field.Dormant.ControlledBy);
        Assert.Equal("7", field.Dormant.StoredValue);
        Assert.Equal([1], field.Dormant.DormantRelays);

        var note = Assert.Single(settings.Notes!);
        Assert.Equal("setting", note.Scope);
        Assert.Equal("relay1Time", note.Key);
        Assert.Equal(["relay1Time"], note.Keys);

        const string previewJson = """
            {
              "changedBlocks": {},
              "residentCounts": [10],
              "changes": [],
              "notes": [
                {
                  "scope": "setting",
                  "code": "PARENT_DISABLED",
                  "key": "facilityCodes",
                  "label": "Facility Codes",
                  "message": "Facility codes are disabled."
                }
              ]
            }
            """;
        var preview = JsonSerializer.Deserialize(previewJson, DoorkingJsonContext.Default.SendPreviewDto);
        Assert.NotNull(preview?.Notes);
        Assert.Equal("facilityCodes", Assert.Single(preview!.Notes!).Key);

        const string prefsJson = """
            {
              "revision": "prefs-1",
              "notes": [
                {
                  "scope": "portal",
                  "code": "RELAY_NOT_OPENABLE",
                  "key": "buzzRelays",
                  "label": "Resident Buzz Relays",
                  "message": "Saved buzz relay 11 is not currently openable on this gate.",
                  "keys": ["11"]
                }
              ]
            }
            """;
        var prefs = JsonSerializer.Deserialize(prefsJson, DoorkingJsonContext.Default.GatePrefsDto);
        Assert.NotNull(prefs?.Notes);
        var portalNote = Assert.Single(prefs!.Notes!);
        Assert.Equal("portal", portalNote.Scope);
        Assert.Equal("buzzRelays", portalNote.Key);

        const string historyWithNotesJson = """
            {
              "id": "ev-1",
              "time": "2027-01-01T12:00:00Z",
              "user": "admin",
              "action": "send",
              "summary": "Sent changes",
              "details": [],
              "revertible": false,
              "notes": [
                {
                  "scope": "setting",
                  "code": "PARENT_DISABLED",
                  "key": "apb",
                  "label": "Anti-Pass Back",
                  "message": "APB settings are stored, not in use."
                }
              ]
            }
            """;
        var evWithNotes = JsonSerializer.Deserialize(historyWithNotesJson, DoorkingJsonContext.Default.HistoryEventDto);
        Assert.NotNull(evWithNotes?.Notes);
        Assert.Empty(evWithNotes!.Details);
        Assert.Equal("apb", Assert.Single(evWithNotes.Notes!).Key);

        const string legacyHistoryJson = """
            {
              "id": "ev-legacy",
              "time": "2026-12-01T12:00:00Z",
              "user": "admin",
              "action": "send",
              "summary": "Legacy event",
              "details": [],
              "revertible": false
            }
            """;
        var legacyEv = JsonSerializer.Deserialize(legacyHistoryJson, DoorkingJsonContext.Default.HistoryEventDto);
        Assert.NotNull(legacyEv);
        Assert.Null(legacyEv!.Notes);

        const string emailJson = """
            {
              "mode": "default",
              "platformEmailEnabled": true,
              "smtp": {
                "host": "smtp.example.com",
                "port": 587,
                "security": "starttls",
                "username": "gate@example.com",
                "fromAddress": "gate@example.com",
                "hasPassword": true
              },
              "notes": [
                {
                  "scope": "email",
                  "code": "MODE_INACTIVE",
                  "key": "smtp",
                  "label": "Custom SMTP",
                  "message": "Custom SMTP settings are saved but inactive while Platform Email is selected."
                }
              ]
            }
            """;
        var emailReply = JsonSerializer.Deserialize(emailJson, DoorkingJsonContext.Default.GateEmailSettingsReply);
        Assert.NotNull(emailReply?.Notes);
        Assert.Equal("smtp", Assert.Single(emailReply!.Notes!).Key);
    }

    [Fact]
    public async Task BoardSettingsViewModel_EvaluatesLiveDraftsHiddenSectionsAndLockedStrikeTimes()
    {
        const string phone = "5550199";
        var settingsReply = new SettingsReply
        {
            Revision = "rev-1",
            SystemFamily = SystemFamilies.Series30,
            Fields =
            [
                new GateSettingRowDto { Key = "facilityEnabled", Group = "Facility", Value = "Yes", Gate = "Yes", Editable = true },
                new GateSettingRowDto { Key = "facilityCode1", Group = "Facility", Value = "42", Gate = "42", Editable = true },
                new GateSettingRowDto { Key = "facilityCode2", Group = "Facility", Value = "77", Gate = "77", Editable = true },
                new GateSettingRowDto { Key = "apbMode", Group = "APB", Value = "? (0x0)", Gate = "? (0x0)", Editable = true },
                new GateSettingRowDto { Key = "apbResyncAll", Group = "APB", Value = "No", Gate = "No", Editable = true },
                new GateSettingRowDto { Key = "apbResyncList", Group = "APB", Value = "101", Gate = "101", Editable = true },
                new GateSettingRowDto { Key = "sec2tz1Begin", Group = "Security", Value = "08:00", Gate = "08:00", Editable = true },
                new GateSettingRowDto { Key = "elevator1Time", Group = "Elevator", Value = "15", Gate = "15", Editable = true },
                new GateSettingRowDto { Key = "relay0Time", Group = "Relays", Value = "5", Gate = "5", Editable = true },
                new GateSettingRowDto { Key = "outsideLineDigit", Group = "System", Value = "9", Gate = "9", Editable = true },
                new GateSettingRowDto
                {
                    Key = "relay1Time",
                    Group = "Relays",
                    Value = "0",
                    Gate = "0",
                    Editable = false,
                    Dormant = new SettingDormancyDto
                    {
                        Code = "TRACKER_LOCKED",
                        Extent = "whole",
                        ControlledBy = "tracker.tracker1",
                        Reason = "Tracker 1 locks Relay 1 strike time to 0s; the saved value is restored when Tracker 1 is turned off.",
                        StoredValue = "7",
                    },
                },
                new GateSettingRowDto { Key = "systemMessage", Group = "Display", Value = "Welcome", Gate = "Welcome", Editable = true },
                new GateSettingRowDto { Key = "displayLine1", Group = "Display", Value = string.Empty, Gate = string.Empty, Editable = true },
            ],
            // Start with empty server notes[] to prove live local draft evaluation works without waiting for a server round-trip.
            Notes = [],
        };

        var api = CreateStubApi(req =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (path.EndsWith("/settings", StringComparison.Ordinal))
            {
                return JsonResponse(JsonSerializer.Serialize(settingsReply, DoorkingJsonContext.Default.SettingsReply));
            }

            if (path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                var prefs = new GatePrefsDto
                {
                    Revision = "p-1",
                    Tracker = new GateTrackerDto { Enabled = true, Tracker1 = true, Tracker2 = false },
                };
                return JsonResponse(JsonSerializer.Serialize(prefs, DoorkingJsonContext.Default.GatePrefsDto));
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var vm = new BoardSettingsViewModel(api);
        vm.ApplyGateCapabilities(
            new GateCapabilities
            {
                SystemFamily = SystemFamilies.Series30,
                SupportsSecurityLevels = false,
                SupportsApb = true,
                SupportsElevators = false,
                SupportsRelay0 = false,
                SupportsOutsideLineDigit = false,
                SupportsTracker = true,
            },
            gatePhone: phone);
        await vm.LoadAsync(phone);

        // Live draft evaluation: Facility Codes initially enabled -> no dormant note.
        Assert.Empty(vm.DormantNotesForGroup("facility"));

        // Turning Facility Codes off as a draft immediately surfaces the aggregated facilityCodes note.
        vm.SetDraftValue("facilityEnabled", "No");
        var facilityNote = Assert.Single(vm.DormantNotesForGroup("facility"));
        Assert.Equal("facilityCodes", facilityNote.Key);
        Assert.Equal("PARENT_DISABLED", facilityNote.Code);
        Assert.Equal("2 facility codes settings are stored, not in use: Facility codes are disabled.", facilityNote.Message);

        // Turning Facility Codes back on immediately clears the note.
        vm.SetDraftValue("facilityEnabled", "Yes");
        Assert.Empty(vm.DormantNotesForGroup("facility"));

        // ShowDependent treats raw zero "? (0x0)" as off; live APB notes report raw mode + dormant apbResyncList.
        Assert.False(vm.ShowDependent("apbMode", BoardSettingsViewModel.ApbDependentKeys));
        var apbNotesRaw = vm.DormantNotesForGroup("apb").Select(static n => n.Key).OrderBy(static k => k, StringComparer.Ordinal).ToArray();
        Assert.Equal(["apb", "apbMode"], apbNotesRaw);

        // Turning APB Active keeps stored apbResyncList active even with apbResyncAll == "No".
        vm.SetDraftValue("apbMode", "Active");
        Assert.True(vm.ShowDependent("apbMode", BoardSettingsViewModel.ApbDependentKeys));
        Assert.Empty(vm.DormantNotesForGroup("apb"));

        // Turning APB back Off marks apbResyncList dormant again.
        vm.SetDraftValue("apbMode", "Off");
        var apbOffNote = Assert.Single(vm.DormantNotesForGroup("apb"));
        Assert.Equal("apb", apbOffNote.Key);
        Assert.Equal("Anti-Pass Back is off.", apbOffNote.Message);

        // Locked relay1Time preserves Dormant.StoredValue ("7") during live evaluation; relay0 appears in Relays (not hidden sections).
        var relayNotes = vm.DormantNotesForGroup("relays");
        var lockedNote = Assert.Single(relayNotes, static n => n.Key == "relay1Time");
        Assert.Equal(
            "Relay 1 strike time (7s) is stored, not in use while Tracker 1 locks it to 0s.",
            lockedNote.Message);
        Assert.Contains(relayNotes, static n => n.Key == "relay0");
        Assert.Equal("outsideLineDigit", Assert.Single(vm.DormantNotesForGroup("system")).Key);

        // HiddenSectionDormantNotes surfaces ONLY truly hidden nav sections (Security + Elevators), never relay0 or outsideLineDigit.
        var hiddenKeys = vm.HiddenSectionDormantNotes.Select(static n => n.Key).OrderBy(static k => k, StringComparer.Ordinal).ToArray();
        Assert.Equal(["elevators", "security"], hiddenKeys);

        // Display unselected tab notice detects stored 2-line text when viewing 8-line tab.
        Assert.NotNull(vm.GetUnselectedDisplayTabNotice(isEightLineDisplay: true));
        Assert.Null(vm.GetUnselectedDisplayTabNotice(isEightLineDisplay: false));
    }

    [Fact]
    public async Task BoardSettingsViewModel_Series1812LiveDraftAndErasedEmailDisabledByte()
    {
        const string phone = "5550181";
        var settingsReply = new SettingsReply
        {
            Revision = "rev-1812",
            SystemFamily = SystemFamilies.Series1812,
            Fields =
            [
                new GateSettingRowDto { Key = "timeZone1Active", Group = "Schedules", Kind = "bool", Value = "Yes", Gate = "Yes", Editable = true },
                new GateSettingRowDto { Key = "timeZone1Time", Group = "Schedules", Kind = "text", Value = "08:00-17:00", Gate = "08:00-17:00", Editable = true },
                new GateSettingRowDto { Key = "emailDisabled", Group = "Email", Kind = "enum", Value = "? (0xff)", Gate = "? (0xff)", Editable = true },
                new GateSettingRowDto { Key = "emailAddress", Group = "Email", Kind = "text", Value = "gate@example.com", Gate = "gate@example.com", Editable = true },
                new GateSettingRowDto { Key = "emailAuthEnabled", Group = "Email", Kind = "bool", Value = "No", Gate = "No", Editable = true },
                new GateSettingRowDto { Key = "dslUserId", Group = "Email", Kind = "text", Value = "smtp-user", Gate = "smtp-user", Editable = true },
                new GateSettingRowDto { Key = "masterCode", Group = "Security", Kind = "secret", Secret = true, Value = "9999", Gate = "9999", Editable = true },
            ],
        };

        var api = CreateStubApi(req =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (path.EndsWith("/settings", StringComparison.Ordinal))
            {
                return JsonResponse(JsonSerializer.Serialize(settingsReply, DoorkingJsonContext.Default.SettingsReply));
            }

            if (path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return JsonResponse(JsonSerializer.Serialize(new GatePrefsDto { Revision = "p-1812" }, DoorkingJsonContext.Default.GatePrefsDto));
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var vm = new BoardSettingsViewModel(api);
        vm.ApplyGateCapabilities(new GateCapabilities { SystemFamily = SystemFamilies.Series1812 }, gatePhone: phone);
        await vm.LoadAsync(phone);

        // Erased 0xFF byte on emailDisabled evaluates as boardEmail disabled (not emailAuth), while keeping the raw field value untouched.
        Assert.Equal("? (0xff)", vm.GetEffectiveValue("emailDisabled"));
        var emailNote = Assert.Single(vm.DormantNotesForGroup("Email"));
        Assert.Equal("boardEmail", emailNote.Key);
        Assert.Equal("PARENT_DISABLED", emailNote.Code);
        Assert.DoesNotContain(vm.DormantNotesForGroup("Email"), static n => n.Key == "emailAuth");

        // Enabling email as a draft ("0") clears boardEmail dormancy (leaving only emailAuth for dslUserId while emailAuthEnabled == "No").
        vm.SetDraftValue("emailDisabled", "0");
        var emailAuthNote = Assert.Single(vm.DormantNotesForGroup("Email"));
        Assert.Equal("emailAuth", emailAuthNote.Key);

        // Discarding the draft restores the erased-byte boardEmail dormancy note and raw value.
        vm.DiscardDrafts();
        Assert.Equal("? (0xff)", vm.GetEffectiveValue("emailDisabled"));
        Assert.Equal("boardEmail", Assert.Single(vm.DormantNotesForGroup("Email")).Key);

        // Active Time Zone 1 -> no Schedules note; toggling inactive as a draft produces timeZone1 note immediately; toggling back clears it.
        Assert.Empty(vm.DormantNotesForGroup("Schedules"));
        vm.SetDraftValue("timeZone1Active", "No");
        var tzNote = Assert.Single(vm.DormantNotesForGroup("Schedules"));
        Assert.Equal("timeZone1", tzNote.Key);
        Assert.Equal("Time Zone 1 is inactive.", tzNote.Message);

        vm.SetDraftValue("timeZone1Active", "Yes");
        Assert.Empty(vm.DormantNotesForGroup("Schedules"));
    }

    [Fact]
    public async Task BoardSettingsViewModel_InfersTrackerFromLockedRelayWhenPrefsFailOrAreStale()
    {
        const string phone = "5550177";
        var prefsShouldFail = true;
        var trackerLockedSettings = new SettingsReply
        {
            Revision = "rev-locked",
            SystemFamily = SystemFamilies.Series30,
            Fields =
            [
                new GateSettingRowDto
                {
                    Key = "relay1Time",
                    Group = "Relays",
                    Value = "0",
                    Gate = "0",
                    Editable = false,
                    Dormant = new SettingDormancyDto
                    {
                        Code = "TRACKER_LOCKED",
                        Extent = "whole",
                        ControlledBy = "tracker.tracker1",
                        Reason = "Tracker 1 locks Relay 1 strike time to 0s; the saved value is restored when Tracker 1 is turned off.",
                        StoredValue = "7",
                    },
                },
                new GateSettingRowDto { Key = "apbMode", Group = "APB", Value = "Active", Gate = "Active", Editable = true },
                new GateSettingRowDto { Key = "apbRelaysIn", Group = "APB", Value = "11", Gate = "11", Editable = true },
            ],
        };
        var unlockedSettings = new SettingsReply
        {
            Revision = "rev-unlocked",
            SystemFamily = SystemFamilies.Series30,
            Fields =
            [
                new GateSettingRowDto { Key = "relay1Time", Group = "Relays", Value = "7", Gate = "7", Editable = true },
                new GateSettingRowDto { Key = "apbMode", Group = "APB", Value = "Active", Gate = "Active", Editable = true },
                new GateSettingRowDto { Key = "apbRelaysIn", Group = "APB", Value = "11", Gate = "11", Editable = true },
            ],
        };
        var currentSettings = trackerLockedSettings;

        var api = CreateStubApi(req =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (path.EndsWith("/settings", StringComparison.Ordinal))
            {
                return JsonResponse(JsonSerializer.Serialize(currentSettings, DoorkingJsonContext.Default.SettingsReply));
            }

            if (path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                if (prefsShouldFail)
                {
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError);
                }

                var prefs = new GatePrefsDto
                {
                    Revision = "p-off",
                    Tracker = new GateTrackerDto { Enabled = false, Tracker1 = false, Tracker2 = false },
                };
                return JsonResponse(JsonSerializer.Serialize(prefs, DoorkingJsonContext.Default.GatePrefsDto));
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var caps = new GateCapabilities
        {
            SystemFamily = SystemFamilies.Series30,
            SupportsApb = true,
            SupportsTracker = true,
            SupportsRelay0 = true,
        };

        // Case 1: Initial load fails /prefs while /settings succeeds with TRACKER_LOCKED on relay1Time (stored "7") and active relay 11.
        var vmNoPrefs = new BoardSettingsViewModel(api);
        vmNoPrefs.ApplyGateCapabilities(caps, gatePhone: phone);
        await vmNoPrefs.LoadAsync(phone);
        Assert.True(vmNoPrefs.HasPrefsLoadError);
        var lockNote = Assert.Single(vmNoPrefs.DormantNotesForGroup("relays"));
        Assert.Equal("relay1Time", lockNote.Key);
        Assert.Equal("Relay 1 strike time (7s) is stored, not in use while Tracker 1 locks it to 0s.", lockNote.Message);
        Assert.Empty(vmNoPrefs.DormantNotesForGroup("apb"));

        // Case 2: Load succeeds with Tracker off, then refresh fails /prefs while new /settings reports TRACKER_LOCKED.
        prefsShouldFail = false;
        currentSettings = unlockedSettings;
        var vmStalePrefs = new BoardSettingsViewModel(api);
        vmStalePrefs.ApplyGateCapabilities(caps, gatePhone: phone);
        await vmStalePrefs.LoadAsync(phone);
        Assert.False(vmStalePrefs.HasPrefsLoadError);
        Assert.Equal("apbRelays", Assert.Single(vmStalePrefs.DormantNotesForGroup("apb")).Key);

        prefsShouldFail = true;
        currentSettings = trackerLockedSettings;
        await vmStalePrefs.RefreshAsync();
        Assert.True(vmStalePrefs.HasPrefsLoadError);
        var staleLockNote = Assert.Single(vmStalePrefs.DormantNotesForGroup("relays"));
        Assert.Equal("relay1Time", staleLockNote.Key);
        Assert.Equal("Relay 1 strike time (7s) is stored, not in use while Tracker 1 locks it to 0s.", staleLockNote.Message);
        Assert.Empty(vmStalePrefs.DormantNotesForGroup("apb"));
    }

    [Fact]
    public void SystemSettingsViewModel_ExposesDormantSmtpMemPlusScopesAndShowElevatorsHint()
    {
        var api = CreateStubApi(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var vm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry());

        vm.GateEmailSettings = new GateEmailSettingsReply
        {
            Mode = "default",
            PlatformEmailEnabled = true,
            Smtp = new GateSmtpPublicInfo
            {
                Host = "smtp.example.com",
                Port = 587,
                Security = "starttls",
                HasPassword = true,
            },
            Notes =
            [
                new DormantNoteDto
                {
                    Scope = "email",
                    Code = "MODE_INACTIVE",
                    Key = "smtp",
                    Label = "Custom SMTP",
                    Message = "Saved SMTP server is retained while Platform Email is active.",
                },
            ],
        };

        Assert.True(vm.HasDormantSmtpSettings);
        Assert.Contains("Saved SMTP server is retained", vm.DormantSmtpMessage, StringComparison.Ordinal);

        // Fallback message when server omits notes[]
        vm.GateEmailSettings = vm.GateEmailSettings with { Notes = null };
        Assert.True(vm.HasDormantSmtpSettings);
        Assert.Contains("smtp.example.com:587", vm.DormantSmtpMessage, StringComparison.Ordinal);

        // Active custom SMTP is not dormant.
        vm.GateEmailSettings = vm.GateEmailSettings with { Mode = "smtp" };
        Assert.False(vm.HasDormantSmtpSettings);
        Assert.Equal(string.Empty, vm.DormantSmtpMessage);

        // Real API scopes ("tracker", "gateConfig", "portal") route strictly to their own collections.
        vm.Prefs = new GatePrefsDto
        {
            Features = new GateFeaturesDto { Elevators = false, Floors = true },
            Notes =
            [
                new DormantNoteDto { Scope = "tracker", Code = "TRACKER_OFF", Key = "tracker", Label = "Tracker", Message = "Tracker child switches are saved as on, but they are inactive while Tracker is off." },
                new DormantNoteDto { Scope = "gateConfig", Code = "CAPABILITY_UNSUPPORTED", Key = "antiPassBack", Label = "Anti-Pass Back", Message = "Anti-Pass Back is saved as enabled, but this gate profile does not support it." },
                new DormantNoteDto { Scope = "portal", Code = "RELAY_NOT_OPENABLE", Key = "buzzRelays", Label = "Resident Buzz Relays", Message = "Saved buzz relay 11 is not currently openable on this gate." },
            ],
        };

        Assert.Equal("tracker", Assert.Single(vm.TrackerDormantNotes).Key);
        Assert.Equal("antiPassBack", Assert.Single(vm.GateConfigDormantNotes).Key);
        Assert.Equal("buzzRelays", Assert.Single(vm.PortalDormantNotes).Key);

        // Show Elevators hidden hint (page preference, not dormancy): true only when SupportsElevators && Features.Elevators == false.
        var series30NoMemPlus = new GateCapabilities { SystemFamily = SystemFamilies.Series30, SupportsElevators = true, SupportsMemPlus = false };
        vm.GateLogin = new GateLoginDto { MemPlus = "Y", Capabilities = series30NoMemPlus };
        Assert.True(vm.ShowElevatorsHiddenHint);

        // Hidden MemPLUS saved "Y" / "N" notice when !SupportsMemPlus and no prefs notes exist.
        vm.Prefs = new GatePrefsDto { Features = new GateFeaturesDto { Elevators = true, Floors = true }, Notes = null };
        Assert.False(vm.ShowElevatorsHiddenHint);
        Assert.Contains("On (Y)", vm.DormantMemPlusNotice, StringComparison.Ordinal);

        vm.GateLogin = new GateLoginDto { MemPlus = "N", Capabilities = series30NoMemPlus };
        Assert.Contains("Off (N)", vm.DormantMemPlusNotice, StringComparison.Ordinal);

        vm.GateLogin = new GateLoginDto { MemPlus = "", Capabilities = series30NoMemPlus };
        Assert.Null(vm.DormantMemPlusNotice);

        vm.GateLogin = new GateLoginDto
        {
            MemPlus = "Y",
            Capabilities = new GateCapabilities { SystemFamily = SystemFamilies.Series4e, SupportsMemPlus = true },
        };
        Assert.Null(vm.DormantMemPlusNotice);
    }

    [Fact]
    public void BrandHelper_ResolveDirectSignInContext_SurfacesDormantHubSlugWhenHidden()
    {
        var hiddenWithSlug = BrandHelper.ResolveDirectSignInContext(
            customDomain: "gate.example.com",
            hubOrigin: "https://hub.example.com",
            fallbackServerUrl: null,
            verifiedGateCount: 1,
            slug: "oakwood-estates");

        Assert.True(hiddenWithSlug.HideHubSlug);
        Assert.Equal("oakwood-estates", hiddenWithSlug.DormantHubSlug);
        Assert.Null(hiddenWithSlug.HubSlugWebUrl);

        var hiddenNoSlug = BrandHelper.ResolveDirectSignInContext(
            customDomain: "gate.example.com",
            hubOrigin: "https://hub.example.com",
            fallbackServerUrl: null,
            verifiedGateCount: 1,
            slug: "   ");

        Assert.True(hiddenNoSlug.HideHubSlug);
        Assert.Null(hiddenNoSlug.DormantHubSlug);

        var visibleWithSlug = BrandHelper.ResolveDirectSignInContext(
            customDomain: "gate.example.com",
            hubOrigin: "https://hub.example.com",
            fallbackServerUrl: null,
            verifiedGateCount: 2,
            slug: "oakwood-estates");

        Assert.False(visibleWithSlug.HideHubSlug);
        Assert.Null(visibleWithSlug.DormantHubSlug);
        Assert.Equal("https://hub.example.com/?gate=oakwood-estates", visibleWithSlug.HubSlugWebUrl);
    }

    [Fact]
    public void FormatNotesMessage_DeduplicatesAndSkipsBlankNotes()
    {
        var notes = new[]
        {
            new DormantNoteDto { Label = "Facility Codes", Message = "Facility codes are disabled." },
            new DormantNoteDto { Label = "Facility Codes", Message = "Facility codes are disabled." },
            new DormantNoteDto { Label = "Empty", Message = "   " },
            new DormantNoteDto { Label = "Custom SMTP", Message = "Custom SMTP is saved." },
        };

        Assert.True(SettingDormancyEvaluator.HasAnyNoteMessage(notes));
        Assert.False(SettingDormancyEvaluator.HasAnyNoteMessage(null));
        Assert.False(SettingDormancyEvaluator.HasAnyNoteMessage([new DormantNoteDto { Message = "   " }]));

        var formatted = SettingDormancyEvaluator.FormatNotesMessage(notes);
        Assert.Equal(
            $"Facility codes are disabled.{Environment.NewLine}Custom SMTP is saved.",
            formatted);
    }

    [Fact]
    public async Task BoardSettingsViewModel_ClearThenSaveKeepsHiddenTrackerRelays()
    {
        const string phone = "5550178";
        const string allRelays = "1111111111111111111";
        var fields = new List<GateSettingRowDto>
        {
            Row("holdOpen1Begin", "Hold Open", "08:00"),
            Row("holdOpen1End", "Hold Open", "17:00"),
            Row("holdOpen1Days", "Hold Open", "0111110"),
            Row("sec2tz1Begin", "Security", "08:00"),
            Row("sec2tz1End", "Security", "17:00"),
            Row("sec2tz1Days", "Security", "0111110"),
            Row("sec2tz1Relays", "Security", allRelays),
            Row("sec2tz1Floors", "Security", "1,2"),
            Row("sec2tz2Relays", "Security", allRelays),
        };
        for (var relay = 0; relay < 19; relay++)
        {
            fields.Add(Row($"holdOpenRelay{relay}", "Hold Open", "10000001"));
            fields.Add(Row($"relay{relay}Elevators", "Relay Elevator", "11000000"));
        }

        var savedBodies = new List<string>();
        var vm = new BoardSettingsViewModel(CreateBoardApi(fields, savedBodies));
        vm.ApplyGateCapabilities(
            new GateCapabilities
            {
                SystemFamily = SystemFamilies.Series30,
                SupportsSecurityLevels = true,
                SupportsElevators = true,
                SupportsTracker = true,
                SupportsRelay0 = true,
            },
            openableRelays: [0, 1, 2],
            gatePhone: phone);
        await vm.LoadAsync(phone);

        Assert.Equal(1, vm.CountActiveSecurityTimeZones(2));

        vm.ClearHoldOpen();
        vm.ClearSecurityTimeZone(2, 1);
        vm.ClearRelayElevator();
        Assert.Equal(0, vm.CountActiveSecurityTimeZones(2));
        await vm.SaveDraftsAsync();

        Assert.Null(vm.ErrorMessage);
        Assert.Null(vm.DroppedEditsNotice);
        var body = Assert.Single(savedBodies);
        for (var relay = 0; relay < 19; relay++)
        {
            var isShown = relay <= 2;
            Assert.Equal(isShown, body.Contains($"\"holdOpenRelay{relay}\":\"00000000\"", StringComparison.Ordinal));
            Assert.Equal(isShown, body.Contains($"\"holdOpenRelay{relay}\"", StringComparison.Ordinal));
            Assert.Equal(isShown, body.Contains($"\"relay{relay}Elevators\"", StringComparison.Ordinal));
        }

        Assert.Contains("\"holdOpen1Begin\":\"\"", body, StringComparison.Ordinal);
        Assert.Contains("\"sec2tz1Begin\":\"\"", body, StringComparison.Ordinal);
        Assert.Contains("\"sec2tz1Relays\":\"0001111111111111111\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("sec2tz1Floors", body, StringComparison.Ordinal);
        Assert.DoesNotContain("sec2tz2", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("No", false)]
    [InlineData("Yes", true)]
    public async Task BoardSettingsViewModel_ClearFacilityCodesKeepsCodesStoredWhileOff(string enabled, bool clearsCode)
    {
        const string phone = "5550179";
        var savedBodies = new List<string>();
        var vm = new BoardSettingsViewModel(CreateBoardApi(
            [
                Row("facilityEnabled", "Facility Codes", enabled),
                Row("facilityCode1", "Facility Codes", "123"),
            ],
            savedBodies));
        vm.ApplyGateCapabilities(new GateCapabilities { SystemFamily = SystemFamilies.Series30 }, gatePhone: phone);
        await vm.LoadAsync(phone);

        vm.ClearFacilityCodes();
        await vm.SaveDraftsAsync();

        if (!clearsCode)
        {
            Assert.Empty(savedBodies);
            Assert.Equal("123", vm.GetEffectiveValue("facilityCode1"));
            return;
        }

        var body = Assert.Single(savedBodies);
        Assert.Contains("\"facilityEnabled\":\"No\"", body, StringComparison.Ordinal);
        Assert.Contains("\"facilityCode1\":\"\"", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("111", "001")]
    [InlineData("1", "0")]
    [InlineData("", "")]
    [InlineData(null, "")]
    [InlineData("? (010001)", "? (010001)")]
    public void ClearRelayMaskBits_ClearsOnlyGivenRelaysAndKeepsUnrecognizedValues(string? value, string expected) =>
        Assert.Equal(expected, BoardFieldCodec.ClearRelayMaskBits(value, [0, 1, 4, 8]));

    [Fact]
    public async Task BoardSettingsViewModel_ClearSecurityTimeZoneKeepsUnrecognizedRelayMask()
    {
        const string phone = "5550180";
        const string rawRelays = "? (010001)";
        var savedBodies = new List<string>();
        var vm = new BoardSettingsViewModel(CreateBoardApi(
            [
                Row("sec2tz1Begin", "Security", "08:00"),
                Row("sec2tz1End", "Security", "17:00"),
                Row("sec2tz1Days", "Security", "0111110"),
                Row("sec2tz1Relays", "Security", rawRelays),
            ],
            savedBodies));
        vm.ApplyGateCapabilities(
            new GateCapabilities { SystemFamily = SystemFamilies.Series30, SupportsSecurityLevels = true },
            openableRelays: [0, 1, 2, 4, 8],
            gatePhone: phone);
        await vm.LoadAsync(phone);
        Assert.Empty(BoardFieldCodec.ParseRelayMask(vm.GetEffectiveValue("sec2tz1Relays")));

        vm.ClearSecurityTimeZone(2, 1);
        Assert.Equal(rawRelays, vm.GetEffectiveValue("sec2tz1Relays"));
        await vm.SaveDraftsAsync();

        var body = Assert.Single(savedBodies);
        Assert.Contains("\"sec2tz1Begin\":\"\"", body, StringComparison.Ordinal);
        Assert.Contains("\"sec2tz1End\":\"\"", body, StringComparison.Ordinal);
        Assert.Contains("\"sec2tz1Days\":\"\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("sec2tz1Relays", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Begin", "08:00", 1)]
    [InlineData("End", "17:00", 1)]
    [InlineData("Days", "0111110", 0)]
    [InlineData("Relays", "1110000000000000000", 0)]
    public async Task BoardSettingsViewModel_CountsSecurityTimeZonesBySchedule(string suffix, string value, int expected)
    {
        const string phone = "5550181";
        var vm = new BoardSettingsViewModel(CreateBoardApi([Row($"sec3tz2{suffix}", "Security", value)], []));
        vm.ApplyGateCapabilities(
            new GateCapabilities { SystemFamily = SystemFamilies.Series30, SupportsSecurityLevels = true },
            gatePhone: phone);
        await vm.LoadAsync(phone);

        Assert.Equal(expected, vm.CountActiveSecurityTimeZones(3));
    }

    private static readonly GateCapabilities TrackerCapabilities = new()
    {
        SystemFamily = SystemFamilies.Series30,
        SupportsSecurityLevels = true,
        SupportsApb = true,
        SupportsTracker = true,
        SupportsRelay0 = true,
        MaxRelays = 19,
    };

    [Fact]
    public async Task BoardSettingsViewModel_TurningTrackerOffRestoresHiddenRelayEditsBeforeSave()
    {
        const string phone = "5550182";
        var savedBodies = new List<string>();
        var vm = new BoardSettingsViewModel(CreateBoardApi(
            [
                Row("holdOpenRelay0", "Hold Open", "00000000"),
                Row("holdOpenRelay11", "Hold Open", "10000000"),
                Row("sec2tz1Relays", "Security", "0000000000010000000"),
                Row("sec2tz2Relays", "Security", "0000000000000000000"),
                Row("apbRelaysIn", "APB", "0,11"),
                Row("relayPostalSwitch", "Relays", "00000000"),
            ],
            savedBodies));
        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0, .. Enumerable.Range(3, 16)], gatePhone: phone);
        await vm.LoadAsync(phone);

        vm.SetDraftValue("holdOpenRelay0", "01000000");
        vm.SetDraftValue("holdOpenRelay11", "00000000");
        vm.SetDraftValue("sec2tz1Relays", "1000000000001000000");
        vm.SetDraftValue("sec2tz2Relays", "0000100000000000000");
        vm.SetDraftValue("apbRelaysIn", "0,5");
        vm.SetDraftValue("relayPostalSwitch", "10001000");

        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0, 1, 2], gatePhone: phone);

        Assert.NotNull(vm.DroppedEditsNotice);
        Assert.Equal(3, vm.PendingDraftCount);
        await vm.SaveDraftsAsync();

        var body = Assert.Single(savedBodies);
        Assert.Contains("\"holdOpenRelay0\":\"01000000\"", body, StringComparison.Ordinal);
        Assert.Contains("\"sec2tz1Relays\":\"1000000000010000000\"", body, StringComparison.Ordinal);
        Assert.Contains("\"relayPostalSwitch\":\"10000000\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("holdOpenRelay11", body, StringComparison.Ordinal);
        Assert.DoesNotContain("sec2tz2Relays", body, StringComparison.Ordinal);
        Assert.DoesNotContain("apbRelaysIn", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BoardSettingsViewModel_TrackerTurnedOffDuringFailedSaveRestoresHiddenRelaysAfterwards()
    {
        const string phone = "5550183";
        BoardSettingsViewModel? vm = null;
        var draftDuringSave = string.Empty;
        var fields = new List<GateSettingRowDto>
        {
            Row("holdOpenRelay0", "Hold Open", "00000000"),
            Row("holdOpenRelay11", "Hold Open", "10000000"),
        };
        var api = CreateStubApi(req =>
        {
            if (req.Method == HttpMethod.Put)
            {
                vm!.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0, 1, 2], gatePhone: phone);
                draftDuringSave = vm.GetEffectiveValue("holdOpenRelay11");
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }

            return req.RequestUri!.AbsolutePath.EndsWith("/settings", StringComparison.Ordinal)
                ? JsonResponse(JsonSerializer.Serialize(
                    new SettingsReply { Revision = "s-1", SystemFamily = SystemFamilies.Series30, Fields = fields },
                    DoorkingJsonContext.Default.SettingsReply))
                : JsonResponse("""{"revision":"p-1"}""");
        });
        vm = new BoardSettingsViewModel(api);
        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0, 1, 11], gatePhone: phone);
        await vm.LoadAsync(phone);
        vm.SetDraftValue("holdOpenRelay0", "01000000");
        vm.SetDraftValue("holdOpenRelay11", "00000000");

        await vm.SaveDraftsAsync();

        Assert.Equal("00000000", draftDuringSave);
        Assert.Equal("10000000", vm.GetEffectiveValue("holdOpenRelay11"));
        Assert.Equal("01000000", vm.GetEffectiveValue("holdOpenRelay0"));
        Assert.Equal(1, vm.PendingDraftCount);
    }

    [Fact]
    public async Task BoardSettingsViewModel_KeepsRemovalOfStoredUnopenableApbRelay()
    {
        const string phone = "5550184";
        var vm = new BoardSettingsViewModel(CreateBoardApi([Row("apbRelaysIn", "APB", "0,11")], []));
        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0, 1, 2], gatePhone: phone);
        await vm.LoadAsync(phone);

        vm.SetDraftValue("apbRelaysIn", "0");
        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0, 1, 2], gatePhone: phone);

        Assert.Equal("0", vm.GetEffectiveValue("apbRelaysIn"));
        Assert.Equal(1, vm.PendingDraftCount);
    }

    [Theory]
    [InlineData("sec2tz1Relays", "0001", "? (010001)", "? (010001)")]
    [InlineData("sec2tz1Relays", "1001", "? (010001)", "1000")]
    [InlineData("apbRelaysOut", "3", "? (0201ffffffffffffffff)", "? (0201ffffffffffffffff)")]
    [InlineData("apbRelaysOut", "0,3", "? (0201ffffffffffffffff)", "0")]
    [InlineData("apbRelaysOut", "0,1,2,5,6,7,8,9,10,11", "0,3", "0,3")]
    [InlineData("apbRelaysOut", "0,1", "0", "0,1")]
    [InlineData("sec2tz1Floors", "3", "", "3")]
    [InlineData("relay3Elevators", "10000000", "01000000", "01000000")]
    [InlineData("relay4Elevators", "10000000", "01000000", "10000000")]
    public void RestoreRelays_RestoresOnlyGivenRelays(string key, string draft, string saved, string expected) =>
        Assert.Equal(expected, BoardFieldCodec.RestoreRelays(key, draft, saved, new HashSet<int> { 3 }));

    [Fact]
    public void ParseDayMask_ReadsNoDaysFromRawValue() =>
        Assert.DoesNotContain(true, BoardFieldCodec.ParseDayMask("? (0x11)"));

    private const string ScopePhone = "5550185";

    [Fact]
    public async Task RelayScope_ConflictReloadWithNarrowerRelaysRestoresHiddenEditsBeforeNextSave()
    {
        var bodies = new List<string>();
        var rows = new[] { Row("holdOpenRelay0", "Hold Open", "00000000"), Row("holdOpenRelay11", "Hold Open", "10000000") };
        var current = ScopedSettings("s-1", [0, 11], rows);
        var vm = CreateScopedVm(_ => current, body =>
        {
            bodies.Add(body);
            if (bodies.Count > 1)
            {
                return Task.FromResult(JsonResponse("""{"revision":"s-3"}"""));
            }

            current = ScopedSettings("s-2", [0, 1, 2], rows);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = new StringContent(
                    """{"error":"Settings changed.","code":"SETTINGS_CHANGED"}""", Encoding.UTF8, "application/json"),
            });
        });
        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0, 11], gatePhone: ScopePhone);
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("holdOpenRelay0", "01000000");
        vm.SetDraftValue("holdOpenRelay11", "00000000");

        await vm.SaveDraftsAsync();

        Assert.NotNull(vm.ErrorMessage);
        Assert.NotNull(vm.DroppedEditsNotice);
        Assert.Equal("10000000", vm.GetEffectiveValue("holdOpenRelay11"));
        Assert.Equal("01000000", vm.GetEffectiveValue("holdOpenRelay0"));

        // A gate list read before the settings reload must not widen the scope again.
        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0, 11], gatePhone: ScopePhone);
        Assert.Equal([0, 1, 2], vm.OpenableRelays);

        await vm.SaveDraftsAsync();

        Assert.Equal(2, bodies.Count);
        Assert.Contains("\"expectedRevision\":\"s-2\"", bodies[1], StringComparison.Ordinal);
        Assert.Contains("\"holdOpenRelay0\":\"01000000\"", bodies[1], StringComparison.Ordinal);
        Assert.DoesNotContain("holdOpenRelay11", bodies[1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RelayScope_NewGateListAppliesUntilItsSettingsSupplyOne(bool settingsHaveList)
    {
        const string otherPhone = "5550186";
        var vm = CreateScopedVm(
            path => path.Contains(otherPhone, StringComparison.Ordinal)
                ? ScopedSettings("b-1", settingsHaveList ? [0, 2] : null)
                : ScopedSettings("a-1", [0, 1]),
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
        await vm.LoadAsync(ScopePhone);
        Assert.Equal([0, 1], vm.OpenableRelays);

        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0, 1, 11], gatePhone: otherPhone);
        Assert.Equal([0, 1, 11], vm.OpenableRelays);

        await vm.LoadAsync(otherPhone);
        Assert.Equal(settingsHaveList ? [0, 2] : [0, 1, 11], vm.OpenableRelays);
    }

    [Fact]
    public async Task RelayScope_GateChangeDuringFailedSaveLeavesNewGateEditsAlone()
    {
        const string otherPhone = "5550186";
        var put = new TaskCompletionSource<HttpResponseMessage>();
        var vm = CreateScopedVm(
            _ => ScopedSettings("s-1", null, Row("holdOpenRelay11", "Hold Open", "10000000")),
            _ => put.Task);
        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0, 11], gatePhone: ScopePhone);
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("holdOpenRelay11", "00000000");
        var save = vm.SaveDraftsAsync();
        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0], gatePhone: ScopePhone);

        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0, 11], gatePhone: otherPhone);
        await vm.LoadAsync(otherPhone);
        vm.SetDraftValue("holdOpenRelay11", "01000000");
        put.SetResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        await save;

        Assert.Equal("01000000", vm.GetEffectiveValue("holdOpenRelay11"));
        Assert.Equal(1, vm.PendingDraftCount);
        Assert.Null(vm.DroppedEditsNotice);
    }

    [Fact]
    public async Task RelayScope_SameGateReturningAfterNoGateResetRestoresHiddenEdits()
    {
        var vm = CreateScopedVm(
            _ => ScopedSettings("s-1", null, Row("holdOpenRelay11", "Hold Open", "10000000")),
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0, 11], gatePhone: ScopePhone);
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("holdOpenRelay11", "00000000");

        vm.ApplyGateCapabilities(GateCapabilities.EmptyRestricted);
        Assert.Empty(vm.OpenableRelays);
        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0], gatePhone: ScopePhone);

        Assert.Equal("10000000", vm.GetEffectiveValue("holdOpenRelay11"));
        Assert.Equal(0, vm.PendingDraftCount);
    }

    [Fact]
    public async Task RelayScope_FailedReloadAfterSaveKeepsJustSavedHiddenRelay()
    {
        var saved = BoardFieldCodec.FormatRelayMask([]);
        var relay11 = BoardFieldCodec.FormatRelayMask([11]);
        var relay0And11 = BoardFieldCodec.FormatRelayMask([0, 11]);
        var bodies = new List<string>();
        var put = new TaskCompletionSource<HttpResponseMessage>();
        SettingsReply? current = ScopedSettings("s-1", null, Row("sec2tz1Relays", "Security", saved));
        var vm = CreateScopedVm(_ => current, body =>
        {
            bodies.Add(body);
            return bodies.Count == 1 ? put.Task : Task.FromResult(JsonResponse("""{"revision":"s-3"}"""));
        });
        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0, 11], gatePhone: ScopePhone);
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("sec2tz1Relays", relay11);
        var save = vm.SaveDraftsAsync();
        vm.SetDraftValue("sec2tz1Relays", relay0And11);
        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0], gatePhone: ScopePhone);
        current = null;
        put.SetResult(SavedReply("s-2", "sec2tz1Relays", relay11));
        await save;
        Assert.Equal(relay0And11, vm.GetEffectiveValue("sec2tz1Relays"));

        current = ScopedSettings("s-2", null, Row("sec2tz1Relays", "Security", relay11));
        await vm.RefreshAsync();
        await vm.SaveDraftsAsync();

        Assert.Equal(2, bodies.Count);
        Assert.Contains($"\"sec2tz1Relays\":\"{relay0And11}\"", bodies[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task RelayScope_RetickDuringSaveLeavesNoHiddenPendingEdit()
    {
        var put = new TaskCompletionSource<HttpResponseMessage>();
        var current = ScopedSettings("s-1", null, Row("holdOpenRelay11", "Hold Open", "10000000"));
        var vm = CreateScopedVm(_ => current, _ => put.Task);
        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0, 11], gatePhone: ScopePhone);
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("holdOpenRelay11", "00000000");
        var save = vm.SaveDraftsAsync();
        vm.SetDraftValue("holdOpenRelay11", "10000000");
        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0], gatePhone: ScopePhone);
        current = ScopedSettings("s-2", null, Row("holdOpenRelay11", "Hold Open", "00000000"));
        put.SetResult(JsonResponse("""{"revision":"s-2"}"""));
        await save;

        Assert.Equal(0, vm.PendingDraftCount);
        Assert.Equal("00000000", vm.GetEffectiveValue("holdOpenRelay11"));
    }

    [Theory]
    [InlineData(false, true, "0")]
    [InlineData(false, false, "0")]
    [InlineData(true, true, "0,5")]
    [InlineData(true, false, "0")]
    public async Task RelayScope_KeepsApbRemovalMadeAfterRelaysWereHidden(bool hadApbDraft, bool saveSucceeds, string expected)
    {
        var put = new TaskCompletionSource<HttpResponseMessage>();
        var current = ScopedSettings("s-1", null, Row("apbRelaysIn", "APB", "0,11"), Row("holdOpenRelay0", "Hold Open", "00000000"));
        var vm = CreateScopedVm(_ => current, _ => put.Task);
        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0, 5, 11], gatePhone: ScopePhone);
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("holdOpenRelay0", "01000000");
        if (hadApbDraft)
        {
            vm.SetDraftValue("apbRelaysIn", "0,5,11");
        }

        var save = vm.SaveDraftsAsync();
        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0], gatePhone: ScopePhone);
        vm.SetDraftValue("apbRelaysIn", hadApbDraft ? "0,5" : "0");
        if (saveSucceeds)
        {
            current = ScopedSettings(
                "s-2",
                null,
                Row("apbRelaysIn", "APB", hadApbDraft ? "0,5,11" : "0,11"),
                Row("holdOpenRelay0", "Hold Open", "01000000"));
        }

        put.SetResult(saveSucceeds
            ? JsonResponse("""{"revision":"s-2"}""")
            : new HttpResponseMessage(HttpStatusCode.InternalServerError));
        await save;

        Assert.Equal(expected, vm.GetEffectiveValue("apbRelaysIn"));
    }

    [Fact]
    public async Task DroppedEditsNotice_SurvivesRefreshAndEndsOnDiscardSaveOrNewGate()
    {
        var vm = CreateScopedVm(
            _ => ScopedSettings("s-1", null, Row("holdOpenRelay0", "Hold Open", "00000000"), Row("holdOpenRelay11", "Hold Open", "10000000")),
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0, 11], gatePhone: ScopePhone);
        await vm.LoadAsync(ScopePhone);

        HideRelay11();
        await vm.RefreshAsync();
        Assert.NotNull(vm.DroppedEditsNotice);
        vm.DiscardDrafts();
        Assert.Null(vm.DroppedEditsNotice);

        HideRelay11();
        vm.SetDraftValue("holdOpenRelay0", "01000000");
        await vm.SaveDraftsAsync();
        Assert.NotNull(vm.ErrorMessage);
        Assert.Null(vm.DroppedEditsNotice);

        HideRelay11();
        await vm.LoadAsync("5550186");
        Assert.Null(vm.DroppedEditsNotice);

        void HideRelay11()
        {
            vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0, 11], gatePhone: ScopePhone);
            vm.SetDraftValue("holdOpenRelay11", "00000000");
            vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0], gatePhone: ScopePhone);
            Assert.NotNull(vm.DroppedEditsNotice);
        }
    }

    [Fact]
    public async Task RelayScope_RestoresHiddenElevatorEditWhenPrefsFailedToLoad()
    {
        var vm = CreateScopedVm(
            _ => ScopedSettings("s-1", null, Row("relay11Elevators", "Relay Elevator", "10000000")),
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)),
            prefs: () => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        vm.ApplyGateCapabilities(TrackerCapabilities with { SupportsElevators = true }, openableRelays: [0, 11], gatePhone: ScopePhone);
        await vm.LoadAsync(ScopePhone);
        Assert.Null(vm.Prefs);
        vm.SetDraftValue("relay11Elevators", "01000000");
        Assert.Equal(1, vm.PendingDraftCount);

        vm.ApplyGateCapabilities(TrackerCapabilities with { SupportsElevators = true }, openableRelays: [0], gatePhone: ScopePhone);

        Assert.Equal("10000000", vm.GetEffectiveValue("relay11Elevators"));
        Assert.Equal(0, vm.PendingDraftCount);
    }

    [Fact]
    public async Task RelayScope_ElevatorsOfTrackerCommandRelayStayEditable()
    {
        var bodies = new List<string>();
        var rows = new[]
        {
            Row("relay2Elevators", "Relay Elevator", "10000000"),
            Row("relay2Time", "Relays", "5"),
        };
        var current = ScopedSettings("s-1", [0, 1, 2], rows);
        var vm = CreateScopedVm(_ => current, body =>
        {
            bodies.Add(body);
            return Task.FromResult(JsonResponse("""{"revision":"s-3"}"""));
        });
        vm.ApplyGateCapabilities(TrackerCapabilities with { SupportsElevators = true }, openableRelays: [0, 1, 2], gatePhone: ScopePhone);
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("relay2Elevators", "01000000");
        vm.SetDraftValue("relay2Time", "9");

        current = ScopedSettings("s-2", [0, 1, .. Enumerable.Range(3, 8)], rows);
        await vm.RefreshAsync();

        Assert.Equal([2], vm.LockedRelays);
        Assert.Equal("01000000", vm.GetEffectiveValue("relay2Elevators"));
        Assert.Equal("5", vm.GetEffectiveValue("relay2Time"));

        vm.SetDraftValue("relay2Elevators", "01100000");
        await vm.SaveDraftsAsync();

        Assert.Contains("\"relay2Elevators\":\"01100000\"", Assert.Single(bodies), StringComparison.Ordinal);
        Assert.DoesNotContain("relay2Time", bodies[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task RelayScope_TrackerTurnedOnElsewhereLocksCommandRelayEditsBeforePrefsRefresh()
    {
        var bodies = new List<string>();
        var rows = new[]
        {
            Row("relay2ToneHold", "Relays", "5"),
            Row("relay2EntryCodeRangeFrom", "Relays", ""),
            Row("relay0ToneHold", "Relays", "7"),
        };
        var current = ScopedSettings("s-1", [0, 1, 2], rows);
        var vm = CreateScopedVm(_ => current, body =>
        {
            bodies.Add(body);
            if (bodies.Count > 1)
            {
                return Task.FromResult(JsonResponse("""{"revision":"s-3"}"""));
            }

            current = ScopedSettings("s-2", [0, 1, .. Enumerable.Range(3, 8)], rows);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = new StringContent(
                    """{"error":"Settings changed.","code":"SETTINGS_CHANGED"}""", Encoding.UTF8, "application/json"),
            });
        });
        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0, 1, 2], gatePhone: ScopePhone);
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("relay2ToneHold", "6");
        vm.SetDraftValue("relay0ToneHold", "8");

        await vm.SaveDraftsAsync();

        // Preferences still say Tracker is off; the lock comes from the relay list read with the settings.
        Assert.NotEqual(true, vm.Prefs?.Tracker?.Enabled);
        Assert.Equal([2], vm.LockedRelays);
        Assert.Contains(2, vm.VisibleRelayIndices);
        Assert.Equal("5", vm.GetEffectiveValue("relay2ToneHold"));
        Assert.NotNull(vm.DroppedEditsNotice);
        vm.SetDraftValue("relay2EntryCodeRangeFrom", "0100");
        Assert.Equal(1, vm.PendingDraftCount);

        await vm.SaveDraftsAsync();

        Assert.Equal(2, bodies.Count);
        Assert.Contains("\"expectedRevision\":\"s-2\"", bodies[1], StringComparison.Ordinal);
        Assert.Contains("\"relay0ToneHold\":\"8\"", bodies[1], StringComparison.Ordinal);
        Assert.DoesNotContain("relay2", bodies[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task RelayScope_LockingRelayClearsItsEntryRangeErrorSoOtherEditsCanSave()
    {
        var rows = new[]
        {
            Row("relay2EntryCodeRangeFrom", "Relays", ""),
            Row("relay2EntryCodeRangeTo", "Relays", ""),
            Row("relay0ToneHold", "Relays", "7"),
        };
        var current = ScopedSettings("s-1", [0, 1, 2], rows);
        var vm = CreateScopedVm(_ => current, _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0, 1, 2], gatePhone: ScopePhone);
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("relay2EntryCodeRangeFrom", "0100");
        vm.SetDraftValue("relay0ToneHold", "8");
        Assert.True(vm.HasRelayEntryCodeRangeErrors);

        current = ScopedSettings("s-2", [0, 1, .. Enumerable.Range(3, 8)], rows);
        await vm.RefreshAsync();

        Assert.False(vm.HasRelayEntryCodeRangeErrors);
        Assert.Equal(1, vm.PendingDraftCount);
        Assert.Equal("8", vm.GetEffectiveValue("relay0ToneHold"));
    }

    [Fact]
    public async Task RelayScope_StrikeTimeEditLockedByTrackerShowsNotice()
    {
        var current = ScopedSettings("s-1", [0, 1, 2], Row("relay2Time", "Relays", "5"));
        var vm = CreateScopedVm(_ => current, _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
        vm.ApplyGateCapabilities(TrackerCapabilities, openableRelays: [0, 1, 2], gatePhone: ScopePhone);
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("relay2Time", "6");

        current = ScopedSettings(
            "s-2",
            [0, 1, .. Enumerable.Range(3, 8)],
            Row("relay2Time", "Relays", "5") with { Editable = false });
        await vm.RefreshAsync();

        Assert.Equal(0, vm.PendingDraftCount);
        Assert.NotNull(vm.DroppedEditsNotice);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public Task EditSession_SaveEndingAfterGateSwitchLeavesNewEditsAlone(bool saveSucceeds, bool returnsToSavedGate) => SingleThreadSyncContext.RunAsync(async () =>
    {
        const string otherPhone = "5550186";
        var put = new TaskCompletionSource<HttpResponseMessage>();
        var savedGateValue = "00000000";
        var vm = CreateScopedVm(
            path => ScopedSettings(
                path.Contains(otherPhone, StringComparison.Ordinal) ? "b-1" : $"a-{savedGateValue}",
                [0, 1, 2],
                Row("holdOpenRelay0", "Hold Open", path.Contains(otherPhone, StringComparison.Ordinal) ? "00000000" : savedGateValue),
                Row("holdOpenRelay1", "Hold Open", "00000000")),
            _ => put.Task);
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("holdOpenRelay0", "01000000");
        var save = vm.SaveDraftsAsync();
        Assert.True(vm.IsSaving);

        await vm.LoadAsync(otherPhone);
        if (returnsToSavedGate)
        {
            await vm.LoadAsync(ScopePhone);
        }

        Assert.False(vm.IsSaving);
        var key = returnsToSavedGate ? "holdOpenRelay1" : "holdOpenRelay0";
        vm.SetDraftValue(key, "01000000");
        if (saveSucceeds)
        {
            savedGateValue = "01000000";
        }

        put.SetResult(saveSucceeds
            ? JsonResponse("""{"revision":"a-01000000"}""")
            : new HttpResponseMessage(HttpStatusCode.InternalServerError));
        await save;

        Assert.True(vm.DraftValues.ContainsKey(key));
        Assert.Equal(1, vm.PendingDraftCount);
        Assert.Null(vm.BannerMessage);
        Assert.Null(vm.ErrorMessage);
        Assert.Null(vm.DroppedEditsNotice);
        if (returnsToSavedGate)
        {
            Assert.Equal(savedGateValue, vm.GetEffectiveValue("holdOpenRelay0"));
        }
    });

    [Fact]
    public async Task EditSession_EarlierGateSaveDoesNotEndNewGateSave()
    {
        const string otherPhone = "5550186";
        var puts = new[] { new TaskCompletionSource<HttpResponseMessage>(), new TaskCompletionSource<HttpResponseMessage>() };
        var putCount = 0;
        var value = "00000000";
        var vm = CreateScopedVm(
            _ => ScopedSettings("s-1", [0, 1, 2], Row("holdOpenRelay0", "Hold Open", value)),
            _ => puts[putCount++].Task);
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("holdOpenRelay0", "01000000");
        var firstSave = vm.SaveDraftsAsync();
        await vm.LoadAsync(otherPhone);
        vm.SetDraftValue("holdOpenRelay0", "00100000");
        var secondSave = vm.SaveDraftsAsync();

        puts[0].SetResult(JsonResponse("""{"revision":"s-2"}"""));
        await firstSave;
        Assert.True(vm.IsSaving);
        Assert.Equal("00100000", vm.GetEffectiveValue("holdOpenRelay0"));

        value = "00100000";
        puts[1].SetResult(JsonResponse("""{"revision":"s-2"}"""));
        await secondSave;
        Assert.False(vm.IsSaving);
        Assert.Equal(0, vm.PendingDraftCount);
        Assert.NotNull(vm.BannerMessage);
    }

    [Theory]
    [InlineData(SystemFamilies.Series30, true)]
    [InlineData(SystemFamilies.Series30, false)]
    [InlineData(SystemFamilies.Series1812, true)]
    [InlineData(SystemFamilies.Series1812, false)]
    public async Task EditSession_RelayNameSaveEndingAfterGateSwitchLeavesNewNamesAlone(string family, bool saveSucceeds)
    {
        var put = new TaskCompletionSource<HttpResponseMessage>();
        var registry = default(GateResourceRegistry);
        var savedName = string.Empty;
        var vm = CreateScopedVm(
            _ => ScopedSettings("s-1", [0, 1, 2], Row("relay1Name", "Relays", "")) with { SystemFamily = family },
            _ => put.Task,
            prefs: () => JsonResponse($$$"""{"revision":"p-1","relayLabels":{"1":"{{{savedName}}}"}}"""),
            registryFactory: api => registry = new GateResourceRegistry(api));
        vm.ApplyGateCapabilities(new GateCapabilities { SystemFamily = family, MaxRelays = 8 }, gatePhone: ScopePhone);
        await vm.LoadAsync(ScopePhone);
        vm.SetRelayNameDraft(1, "Main");
        var save = vm.SaveRelayLabelsAsync(new Dictionary<string, string> { ["1"] = "Main" });
        Assert.True(vm.IsSaving);

        await vm.LoadAsync("5550186");
        vm.SetRelayNameDraft(1, "Main");
        savedName = saveSucceeds ? "Main" : string.Empty;
        put.SetResult(saveSucceeds
            ? JsonResponse("""{"revision":"s-2","relayLabels":{"1":"Main"}}""")
            : new HttpResponseMessage(HttpStatusCode.InternalServerError));
        await save;

        // Live Relays reads names from the saved gate's shared preferences, which the save must have updated.
        Assert.Equal(savedName, registry!.ForGate(ScopePhone).Prefs.Data?.RelayLabels["1"]);

        Assert.Equal("Main", vm.GetEffectiveRelayLabel(1));
        Assert.False(vm.IsSaving);
        Assert.Null(vm.BannerMessage);
        Assert.Null(vm.ErrorMessage);
        Assert.Null(vm.DroppedEditsNotice);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EditSession_SaveEndingAfterSignOutShowsNothing(bool saveSucceeds)
    {
        var put = new TaskCompletionSource<HttpResponseMessage>();
        var registry = default(GateResourceRegistry);
        var settingsReads = 0;
        var vm = CreateScopedVm(
            _ =>
            {
                settingsReads++;
                return ScopedSettings("s-1", [0, 1, 2], Row("holdOpenRelay0", "Hold Open", "00000000"));
            },
            _ => put.Task,
            registryFactory: api => registry = new GateResourceRegistry(api));
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("holdOpenRelay0", "01000000");
        var save = vm.SaveDraftsAsync();

        registry!.Clear();
        put.SetResult(saveSucceeds
            ? JsonResponse("""{"revision":"s-2"}""")
            : new HttpResponseMessage(HttpStatusCode.InternalServerError));
        await save;

        Assert.Equal(1, settingsReads);

        Assert.False(vm.IsSaving);
        Assert.Equal(0, vm.PendingDraftCount);
        Assert.Null(vm.ErrorMessage);
        Assert.Null(vm.DroppedEditsNotice);
    }

    [Fact]
    public async Task FailedReloadAfterSave_ShowsSavedValueAndRecordsGoingBack()
    {
        var bodies = new List<string>();
        SettingsReply? current = ScopedSettings("s-1", [0, 1, 2], Row("holdOpenRelay0", "Hold Open", "00000000"));
        var vm = CreateScopedVm(_ => current, body =>
        {
            bodies.Add(body);
            current = null;
            return Task.FromResult(SavedReply($"s-{bodies.Count + 1}", "holdOpenRelay0", "01000000"));
        });
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("holdOpenRelay0", "01000000");

        await vm.SaveDraftsAsync();

        Assert.True(vm.ReloadRequired);
        Assert.Equal(0, vm.PendingDraftCount);
        Assert.Equal("01000000", vm.GetEffectiveValue("holdOpenRelay0"));

        vm.SetDraftValue("holdOpenRelay0", "00000000");
        Assert.Equal(1, vm.PendingDraftCount);

        current = ScopedSettings("s-2", [0, 1, 2], Row("holdOpenRelay0", "Hold Open", "01000000"));
        await vm.RefreshAsync();
        Assert.False(vm.ReloadRequired);
        await vm.SaveDraftsAsync();

        Assert.Equal(2, bodies.Count);
        Assert.Contains("\"expectedRevision\":\"s-2\"", bodies[1], StringComparison.Ordinal);
        Assert.Contains("\"holdOpenRelay0\":\"00000000\"", bodies[1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedReloadAfterSave_RetryKeepsEditsOnlyAtTheSavedRevision(bool sameRevision)
    {
        var bodies = new List<string>();
        SettingsReply? current = Settings("s-1", "4");
        var vm = CreateScopedVm(_ => current, body =>
        {
            bodies.Add(body);
            current = null;
            return Task.FromResult(SavedReply("s-2", "ringCount", "05"));
        });
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("ringCount", "05");
        await vm.SaveDraftsAsync();
        Assert.True(vm.ReloadRequired);
        vm.SetDraftValue("ringCount", "7");
        vm.SetDraftValue("emailPassword", "new-password");

        await vm.SaveDraftsAsync();
        Assert.Single(bodies);
        Assert.Equal(2, vm.PendingDraftCount);

        // Some boards report the sent "05" as saved but read it back as "5".
        current = Settings(sameRevision ? "s-2" : "s-3", "5");
        await vm.RefreshAsync();

        Assert.False(vm.ReloadRequired);
        if (!sameRevision)
        {
            Assert.Equal(0, vm.PendingDraftCount);
            Assert.Equal("Settings changed elsewhere. Enter the password again.", vm.DroppedEditsNotice);
            return;
        }

        Assert.Null(vm.DroppedEditsNotice);
        await vm.SaveDraftsAsync();
        Assert.Contains("\"ringCount\":\"7\"", bodies[1], StringComparison.Ordinal);
        Assert.Contains("\"emailPassword\":\"new-password\"", bodies[1], StringComparison.Ordinal);

        static SettingsReply Settings(string revision, string ringCount) =>
            ScopedSettings(
                revision,
                null,
                Row("ringCount", "System", ringCount),
                Row("emailPassword", "System", "••••") with { Secret = true }) with
            { SystemFamily = SystemFamilies.Series1812 };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedReloadAfterSave_ReachesEveryPageOfTheGate(bool cancelled)
    {
        using var cts = new CancellationTokenSource();
        var registry = default(GateResourceRegistry);
        var api = default(DoorkingApiClient);
        var reloadFails = false;
        var value = "00000000";
        var vm = CreateScopedVm(
            _ =>
            {
                if (reloadFails && cancelled)
                {
                    cts.Cancel();
                    throw new OperationCanceledException(cts.Token);
                }

                return reloadFails ? null : ScopedSettings("s-2", [0, 1, 2], Row("holdOpenRelay0", "Hold Open", value));
            },
            _ =>
            {
                reloadFails = true;
                return Task.FromResult(SavedReply("s-3", "holdOpenRelay0", "01000000"));
            },
            registryFactory: client =>
            {
                api = client;
                return registry = new GateResourceRegistry(client);
            });
        var otherPage = new BoardSettingsViewModel(api!, registry);
        await vm.LoadAsync(ScopePhone);
        await otherPage.LoadAsync(ScopePhone);
        vm.SetDraftValue("holdOpenRelay0", "01000000");

        Assert.NotNull(await vm.SaveDraftsAsync(cts.Token));

        var laterPage = new BoardSettingsViewModel(api!, registry) { GatePhone = ScopePhone };
        foreach (var page in new[] { vm, otherPage, laterPage })
        {
            Assert.True(page.ReloadRequired);
            Assert.Equal("01000000", page.GetEffectiveValue("holdOpenRelay0"));
        }

        vm.SetDraftValue("holdOpenRelay0", "00000000");
        vm.DetachResourceEvents();
        vm.AttachResourceEvents();
        Assert.True(vm.ReloadRequired);
        Assert.Equal("00000000", vm.DraftValues["holdOpenRelay0"]);

        reloadFails = false;
        value = "01000000";
        await otherPage.RefreshAsync();
        Assert.False(vm.ReloadRequired);
        Assert.False(otherPage.ReloadRequired);
        Assert.Equal("00000000", vm.DraftValues["holdOpenRelay0"]);
    }

    [Fact]
    public async Task FailedReloadAfterSave_ShowsOnSavedGateAfterReturningToIt()
    {
        var put = new TaskCompletionSource<HttpResponseMessage>();
        var reloadFails = false;
        var vm = CreateScopedVm(
            _ => reloadFails
                ? null
                : ScopedSettings("s-1", [0, 1, 2], Row("holdOpenRelay0", "Hold Open", "00000000"), Row("holdOpenRelay1", "Hold Open", "00000000")),
            _ => put.Task);
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("holdOpenRelay0", "01000000");
        var save = vm.SaveDraftsAsync();
        await vm.LoadAsync("5550186");
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("holdOpenRelay1", "01000000");

        reloadFails = true;
        put.SetResult(SavedReply("s-2", "holdOpenRelay0", "01000000"));
        await save;

        Assert.True(vm.ReloadRequired);
        Assert.Equal("01000000", vm.GetEffectiveValue("holdOpenRelay0"));
        Assert.Equal(["holdOpenRelay1"], vm.DraftValues.Keys);

        // The warning belongs to that gate only.
        vm.GatePhone = "5550187";
        Assert.False(vm.ReloadRequired);
    }

    [Fact]
    public async Task Save_ValueTheBoardAlreadyHeldKeepsAnotherPagesEdit()
    {
        var registry = default(GateResourceRegistry);
        var api = default(DoorkingApiClient);
        var current = ScopedSettings("s-1", null, Row("relay0StrikeTime", "Relays", "5"), Row("ringCount", "System", "4"));
        var vm = CreateScopedVm(
            _ => current,
            _ =>
            {
                current = ScopedSettings("s-2", null, Row("relay0StrikeTime", "Relays", "5"), Row("ringCount", "System", "6"));
                return Task.FromResult(SavedReply("s-2", "ringCount", "6"));
            },
            registryFactory: client =>
            {
                api = client;
                return registry = new GateResourceRegistry(client);
            });
        var otherPage = new BoardSettingsViewModel(api!, registry);
        await vm.LoadAsync(ScopePhone);
        await otherPage.LoadAsync(ScopePhone);
        otherPage.SetDraftValue("relay0StrikeTime", "7");
        vm.SetDraftValue("relay0StrikeTime", "05");
        vm.SetDraftValue("ringCount", "6");

        await vm.SaveDraftsAsync();

        Assert.Equal(0, vm.PendingDraftCount);
        Assert.Equal("7", otherPage.DraftValues["relay0StrikeTime"]);
        Assert.Null(otherPage.DroppedEditsNotice);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Save_ClearsAnotherPagesPasswordOnlyWhenItChangedThatPassword(bool changesPassword, bool firstReloadFails)
    {
        var registry = default(GateResourceRegistry);
        var api = default(DoorkingApiClient);
        var bodies = new List<string>();
        SettingsReply? current = Settings("s-1", "5");
        var liveRelays = CreateScopedVm(
            _ => current,
            body =>
            {
                bodies.Add(body);
                current = firstReloadFails ? null : Settings("s-2", changesPassword ? "5" : "7");
                return Task.FromResult(changesPassword
                    ? SavedReply("s-2", "emailPassword", "••••")
                    : SavedReply("s-2", "relay0StrikeTime", "7"));
            },
            registryFactory: client =>
            {
                api = client;
                return registry = new GateResourceRegistry(client);
            });
        var boardSettings = new BoardSettingsViewModel(api!, registry);
        await liveRelays.LoadAsync(ScopePhone);
        await boardSettings.LoadAsync(ScopePhone);
        boardSettings.SetDraftValue("emailPassword", "typed-password");
        boardSettings.SetDraftValue("dslPassword", "typed-dsl-password");
        liveRelays.SetDraftValue(changesPassword ? "emailPassword" : "relay0StrikeTime", changesPassword ? "other-password" : "7");

        await liveRelays.SaveDraftsAsync();

        if (changesPassword)
        {
            Assert.Equal(["dslPassword"], boardSettings.DraftValues.Keys);
            Assert.Equal("Settings changed elsewhere. Enter the password again.", boardSettings.DroppedEditsNotice);
            return;
        }

        if (firstReloadFails)
        {
            Assert.True(boardSettings.ReloadRequired);
            current = Settings("s-2", "7");
            await boardSettings.RefreshAsync();
        }

        Assert.Null(boardSettings.DroppedEditsNotice);
        await boardSettings.SaveDraftsAsync();
        Assert.Contains("\"expectedRevision\":\"s-2\"", bodies[1], StringComparison.Ordinal);
        Assert.Contains("\"emailPassword\":\"typed-password\"", bodies[1], StringComparison.Ordinal);

        static SettingsReply Settings(string revision, string strikeTime) =>
            ScopedSettings(
                revision,
                null,
                Row("relay0StrikeTime", "Relays", strikeTime),
                Row("emailPassword", "System", "••••") with { Secret = true },
                Row("dslPassword", "System", "••••") with { Secret = true }) with
            { SystemFamily = SystemFamilies.Series1812 };
    }

    [Fact]
    public async Task CancelledReloadAfterSave_StillAcceptsNewerRead()
    {
        var reads = new[] { new TaskCompletionSource<HttpResponseMessage>(), new TaskCompletionSource<HttpResponseMessage>() };
        var readCount = 0;
        var api = CreateStubApi(req => req.Method == HttpMethod.Put
            ? Task.FromResult(SavedReply("s-2", "holdOpenRelay0", "01000000"))
            : reads[readCount++].Task);
        var settings = new GateResourceRegistry(api).ForGate(ScopePhone);
        settings.Settings.AdoptRead(ScopedSettings("s-1", null, Row("holdOpenRelay0", "Hold Open", "00000000")));
        using var cts = new CancellationTokenSource();

        var save = settings.SaveSettingsAsync(
            new Dictionary<string, string> { ["holdOpenRelay0"] = "01000000" }, "s-1", Guid.NewGuid(), reloadPrefs: false, cts.Token);
        var retry = settings.Settings.LoadWithStatusAsync();
        await cts.CancelAsync();
        Assert.True((await save).Succeeded);
        Assert.False(settings.Settings.HasBaseline);

        reads[1].SetResult(JsonResponse(JsonSerializer.Serialize(
            ScopedSettings("s-2", null, Row("holdOpenRelay0", "Hold Open", "01000000")), DoorkingJsonContext.Default.SettingsReply)));
        Assert.Equal(ResourceLoadStatus.Loaded, await retry);
        Assert.Null(settings.Settings.Snapshot?.SubmittedTag);
    }

    [Fact]
    public async Task SaveWithWorkingReload_NeverAsksForReload()
    {
        var current = ScopedSettings("s-1", [0, 1, 2], Row("holdOpenRelay0", "Hold Open", "00000000"));
        var vm = CreateScopedVm(_ => current, _ =>
        {
            current = ScopedSettings("s-2", [0, 1, 2], Row("holdOpenRelay0", "Hold Open", "01000000"));
            return Task.FromResult(JsonResponse("""{"revision":"s-2"}"""));
        });
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("holdOpenRelay0", "01000000");
        var asked = false;
        vm.PropertyChanged += (_, _) => asked |= vm.ReloadRequired;

        await vm.SaveDraftsAsync();

        Assert.False(asked);
        Assert.Equal("s-2", vm.SettingsRevision);
    }

    [Fact]
    public async Task Series1812Save_AsksForReloadWhilePreferencesCannotBeRead()
    {
        var prefsFail = false;
        var registry = default(GateResourceRegistry);
        var vm = CreateScopedVm(
            _ => ScopedSettings("s-1", null, Row("ringCount", "System", "4")) with { SystemFamily = SystemFamilies.Series1812 },
            _ =>
            {
                prefsFail = true;
                return Task.FromResult(JsonResponse("""{"revision":"s-2"}"""));
            },
            prefs: () => prefsFail ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : JsonResponse("""{"revision":"p-1"}"""),
            registryFactory: api => registry = new GateResourceRegistry(api));
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("ringCount", "5");

        await vm.SaveDraftsAsync();
        Assert.True(vm.ReloadRequired);
        Assert.True(vm.HasPrefsLoadError);

        // Another page, such as System Settings, reads the preferences again.
        prefsFail = false;
        await registry!.ForGate(ScopePhone).Prefs.LoadAsync();
        Assert.False(vm.ReloadRequired);
    }

    [Fact]
    public async Task PreferencesRead_KeepsReloadWarningWhileSettingsCannotBeRead()
    {
        var registry = default(GateResourceRegistry);
        var vm = CreateScopedVm(
            _ => null,
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)),
            registryFactory: api => registry = new GateResourceRegistry(api));
        await vm.LoadAsync(ScopePhone);

        await registry!.ForGate(ScopePhone).Prefs.LoadAsync();

        Assert.True(vm.ReloadRequired);
    }

    [Fact]
    public async Task EditSession_RetryAfterFailedFirstLoadKeepsEdits()
    {
        var registry = default(GateResourceRegistry);
        var api = default(DoorkingApiClient);
        SettingsReply? current = ScopedSettings("s-1", [0, 1, 2], Row("holdOpenRelay0", "Hold Open", "00000000"));
        var firstPage = CreateScopedVm(
            _ => current,
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)),
            registryFactory: client =>
            {
                api = client;
                return registry = new GateResourceRegistry(client);
            });
        await firstPage.LoadAsync(ScopePhone);
        var vm = new BoardSettingsViewModel(api!, registry);
        var loaded = current;
        current = null;
        await vm.LoadAsync(ScopePhone);
        Assert.True(vm.ReloadRequired);
        vm.SetDraftValue("holdOpenRelay0", "01000000");

        current = loaded;
        await vm.RefreshAsync();

        Assert.False(vm.ReloadRequired);
        Assert.Equal("01000000", vm.DraftValues["holdOpenRelay0"]);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task EditSession_SignOutDuringReloadAfterSaveStopsIt(bool duringPrefs, int expectedSettingsReads)
    {
        var registry = default(GateResourceRegistry);
        var settingsReads = 0;
        var prefsReads = 0;
        var vm = CreateScopedVm(
            _ =>
            {
                if (++settingsReads == 2)
                {
                    registry!.Clear();
                }

                return ScopedSettings("s-1", null, Row("ringCount", "System", "4")) with { SystemFamily = SystemFamilies.Series1812 };
            },
            _ => Task.FromResult(JsonResponse("""{"revision":"s-2"}""")),
            prefs: () =>
            {
                if (++prefsReads == 2 && duringPrefs)
                {
                    registry!.Clear();
                }

                return JsonResponse("""{"revision":"p-1"}""");
            },
            registryFactory: api => registry = new GateResourceRegistry(api));
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("ringCount", "5");
        var workingCopyChanges = 0;
        vm.WorkingCopyChanged += (_, _) => workingCopyChanges++;

        await vm.SaveDraftsAsync();

        Assert.Equal(expectedSettingsReads, settingsReads);
        Assert.Equal(0, workingCopyChanges);
        Assert.Null(vm.BannerMessage);
        Assert.Null(vm.ErrorMessage);
        Assert.Null(registry!.ForGate(ScopePhone).Settings.Data);
    }

    [Fact]
    public void EditSession_UpdateQueuedBeforeGateSwitchIsNotAppliedToNewGate()
    {
        const string otherPhone = "5550186";
        var registry = default(GateResourceRegistry);
        var context = new QueueContext();
        var vm = context.Create(() => CreateScopedVm(
            _ => null,
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)),
            registryFactory: api => registry = new GateResourceRegistry(api)));

        registry!.ForGate(otherPhone).Settings.AdoptRead(ScopedSettings("b-1", [0, 1, 2], Row("holdOpenRelay0", "Hold Open", "00000000")));
        vm.GatePhone = ScopePhone;
        registry.ForGate(ScopePhone).Settings.AdoptRead(ScopedSettings("a-1", [0, 1, 2], Row("holdOpenRelay0", "Hold Open", "00010000")));
        Assert.Null(vm.SettingsRevision);

        vm.GatePhone = otherPhone;
        vm.SetDraftValue("holdOpenRelay0", "01000000");
        context.RunAll();

        Assert.Equal("b-1", vm.SettingsRevision);
        Assert.Equal("01000000", vm.DraftValues["holdOpenRelay0"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveWithQueuedUpdates_KeepsEditsMadeDuringSave(bool readDuringSave)
    {
        var put = new TaskCompletionSource<HttpResponseMessage>();
        var current = Settings("s-1", "00000000");
        var context = new QueueContext();
        var vm = context.Create(() => CreateScopedVm(_ => current, _ => put.Task));
        await vm.LoadAsync(ScopePhone);
        context.RunAll();
        vm.SetDraftValue("holdOpenRelay0", "01000000");
        var save = vm.SaveDraftsAsync();
        vm.SetDraftValue("holdOpenRelay0", "00100000");
        vm.SetDraftValue("emailPassword", "new-password");
        if (readDuringSave)
        {
            await vm.SettingsResource.LoadAsync();
        }

        current = Settings("s-2", "01000000");
        put.SetResult(SavedReply("s-2", "holdOpenRelay0", "01000000"));
        await save;
        context.RunAll();

        Assert.Equal("00100000", vm.DraftValues["holdOpenRelay0"]);
        Assert.Equal("new-password", vm.DraftValues["emailPassword"]);
        Assert.Equal("s-2", vm.SettingsRevision);
        Assert.Null(vm.DroppedEditsNotice);

        static SettingsReply Settings(string revision, string holdOpen) =>
            ScopedSettings(
                revision,
                [0, 1, 2],
                Row("holdOpenRelay0", "Hold Open", holdOpen),
                Row("emailPassword", "System", "••••") with { Secret = true });
    }

    [Fact]
    public async Task SaveEndingWhileDetached_EndsSentEditAndKeepsLaterOne()
    {
        var put = new TaskCompletionSource<HttpResponseMessage>();
        var current = ScopedSettings("s-1", [0, 1, 2], Row("holdOpenRelay0", "Hold Open", "00000000"), Row("holdOpenRelay1", "Hold Open", "00000000"));
        var vm = CreateScopedVm(_ => current, _ => put.Task);
        await vm.LoadAsync(ScopePhone);
        vm.SetDraftValue("holdOpenRelay0", "01000000");
        vm.SetDraftValue("holdOpenRelay1", "01000000");
        var save = vm.SaveDraftsAsync();
        vm.DetachResourceEvents();
        vm.SetDraftValue("holdOpenRelay1", "00100000");

        current = ScopedSettings("s-2", [0, 1, 2], Row("holdOpenRelay0", "Hold Open", "01000000"), Row("holdOpenRelay1", "Hold Open", "01000000"));
        put.SetResult(JsonResponse("""{"revision":"s-2"}"""));
        await save;
        vm.AttachResourceEvents();

        Assert.Equal(["holdOpenRelay1"], vm.DraftValues.Keys);
        Assert.Equal("00100000", vm.DraftValues["holdOpenRelay1"]);
        Assert.Equal("s-2", vm.SettingsRevision);
        Assert.Null(vm.DroppedEditsNotice);
    }

    private sealed class QueueContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _queue = [];

        /// <summary>Creates a view model that receives its updates through this queue.</summary>
        public BoardSettingsViewModel Create(Func<BoardSettingsViewModel> factory)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                return factory();
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }

        public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue((d, state));

        public void RunAll()
        {
            while (_queue.TryDequeue(out var item))
            {
                item.Callback(item.State);
            }
        }
    }

    private static SettingsReply ScopedSettings(string revision, IReadOnlyList<int>? openableRelays, params GateSettingRowDto[] rows) =>
        new() { Revision = revision, SystemFamily = SystemFamilies.Series30, OpenableRelays = openableRelays, Fields = rows };

    private static BoardSettingsViewModel CreateScopedVm(
        Func<string, SettingsReply?> settings,
        Func<string, Task<HttpResponseMessage>> onPut,
        Func<HttpResponseMessage>? prefs = null,
        Func<DoorkingApiClient, GateResourceRegistry>? registryFactory = null)
    {
        var api = CreateStubApi(async req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Put)
            {
                return await onPut(await req.Content!.ReadAsStringAsync());
            }

            if (path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return prefs?.Invoke() ?? JsonResponse("""{"revision":"p-1"}""");
            }

            return settings(path) is { } reply
                ? JsonResponse(JsonSerializer.Serialize(reply, DoorkingJsonContext.Default.SettingsReply))
                : new HttpResponseMessage(HttpStatusCode.InternalServerError);
        });
        var vm = new BoardSettingsViewModel(api, registryFactory?.Invoke(api));
        vm.AttachResourceEvents();
        return vm;
    }

    private static GateSettingRowDto Row(string key, string group, string value) =>
        new() { Key = key, Group = group, Name = key, Value = value, Gate = value, Editable = true };

    private static DoorkingApiClient CreateBoardApi(List<GateSettingRowDto> fields, List<string> savedBodies) =>
        CreateStubApi(req =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                var prefs = new GatePrefsDto { Revision = "p-1", Tracker = new GateTrackerDto { Enabled = false } };
                return JsonResponse(JsonSerializer.Serialize(prefs, DoorkingJsonContext.Default.GatePrefsDto));
            }

            if (req.Method == HttpMethod.Put && req.Content is { } content)
            {
                using var reader = new StreamReader(content.ReadAsStream());
                savedBodies.Add(reader.ReadToEnd());
                return JsonResponse("""{"revision":"s-2"}""");
            }

            var reply = new SettingsReply { Revision = "s-1", SystemFamily = SystemFamilies.Series30, Fields = fields };
            return JsonResponse(JsonSerializer.Serialize(reply, DoorkingJsonContext.Default.SettingsReply));
        });

    private static DoorkingApiClient CreateStubApi(Func<HttpRequestMessage, HttpResponseMessage> responder) =>
        CreateStubApi(req => Task.FromResult(responder(req)));

    private static DoorkingApiClient CreateStubApi(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder)
    {
        var store = new InMemorySessionStore(new SessionState("https://gate.example.com", "test-token"));
        var handler = new DelegateHandler(responder);
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://gate.example.com/") };
        return new DoorkingApiClient(http, store);
    }

    private static HttpResponseMessage SavedReply(string revision, string key, string to) =>
        JsonResponse($$"""{"revision":"{{revision}}","changed":[{"key":"{{key}}","name":"{{key}}","from":"","to":"{{to}}"}],"changedBlocks":[1]}""");

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private sealed class DelegateHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request).WaitAsync(cancellationToken);
    }
}
