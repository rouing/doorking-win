using System.Globalization;
using Doorking.Core.Auth;
using Doorking.Core.Domain;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.ViewModels;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class DomainHelpersTests
{
    [Fact]
    public void TransactionHelper_HidePortalHoldNoise_HidesMatchedPairWithin90s()
    {
        const long baseTs = 1_700_000_000_000L;
        var rows = new List<TransactionRowDto>
        {
            new() { Ts = baseTs + 15_000, EventType = "Hold End", Relay = "0" },
            new() { Ts = baseTs + 5_000, EventType = "Hold Begin", Relay = "0" },
            new() { Ts = baseTs, EventType = "Portal Open", Source = "portal", Name = "Alice", Relay = "0" },
            // Unmatched Hold Begin (outside 90s window) must remain visible.
            new() { Ts = baseTs - 300_000, EventType = "Hold Begin", Relay = "0" },
            new() { Ts = baseTs - 295_000, EventType = "Hold End", Relay = "0" },
            // Different relay must remain visible.
            new() { Ts = baseTs + 2_000, EventType = "Hold Begin", Relay = "1" },
            new() { Ts = baseTs + 8_000, EventType = "Hold End", Relay = "1" },
        };

        var filtered = TransactionHelper.HidePortalHoldNoise(rows);

        Assert.Equal(5, filtered.Count);
        Assert.Contains(filtered, r => r.Source == "portal");
        Assert.Equal(2, filtered.Count(r => r.Relay == "1"));
        Assert.Equal(2, filtered.Count(r => r.Ts < baseTs));
    }

    [Fact]
    public void TransactionHelper_FormatHeadline_HandlesMatchedAndFailedEntryCodes()
    {
        Assert.Equal(
            "Alice Smith · #101",
            TransactionHelper.FormatHeadline(new TransactionRowDto { Name = "Alice Smith", DirectoryCode = "101", EventType = "Entry Code" }));

        Assert.Equal(
            "Entry Code · #9999",
            TransactionHelper.FormatHeadline(new TransactionRowDto { EventType = "Entry Code", Number = "9999" }));

        Assert.Equal(
            "Gate Event",
            TransactionHelper.FormatHeadline(new TransactionRowDto()));
    }

    [Fact]
    public void TransactionHelper_GetPortalEventLabel_FormatsPortalAndIgnoresNonPortal()
    {
        Assert.Equal("Alexa Open", TransactionHelper.GetPortalEventLabel("portal", "Alexa Open"));
        Assert.Equal("Alexa Open", TransactionHelper.GetPortalEventLabel("PORTAL", "  Alexa Open  "));
        Assert.Equal("Portal Open", TransactionHelper.GetPortalEventLabel("portal", null));
        Assert.Equal("Portal Open", TransactionHelper.GetPortalEventLabel("portal", "   "));
        Assert.Equal(string.Empty, TransactionHelper.GetPortalEventLabel("gate", "Entry Code"));
        Assert.Equal(string.Empty, TransactionHelper.GetPortalEventLabel(null, "Portal Open"));
    }

    [Fact]
    public void CsvResidentExporter_WritesEscapedRfc4180Csv()
    {
        var residents = new[]
        {
            new ResidentRowDto
            {
                DirectoryCode = "101",
                Name = "Smith, \"Alice\"",
                Type = "Resident",
                Hidden = false,
                AreaCode = "555",
                Phone = "0101234",
                EntryCode = "4829",
                SecurityLevel = "5",
                Floor = "3",
                ElevatorRef = "1",
                Cards = ["10001", "10002"],
                Email = "alice@example.com",
                Note = "Unit A\nCorner",
            },
        };

        var csv = CsvResidentExporter.Export(residents);
        Assert.StartsWith("DirectoryCode,Name,Type,Hidden,AreaCode,Phone,EntryCode,SecurityLevel,Floor,ElevatorRef,Cards,Email,Note\n", csv);
        Assert.Contains("\"Smith, \"\"Alice\"\"\"", csv);
        Assert.Contains("10001; 10002", csv);
        Assert.Contains("\"Unit A\nCorner\"", csv);
    }

    [Fact]
    public void DeepLinkParser_ValidatesSsoAndInviteLinksAndRejectsUnsafeUrls()
    {
        var sso = DeepLinkParser.Parse(new Uri("doorking://sso/callback?code=AbCdEfGh123456"));
        var ssoResult = Assert.IsType<DeepLinkResult.SsoCallback>(sso);
        Assert.Equal("AbCdEfGh123456", ssoResult.Code);

        var invite = DeepLinkParser.Parse(
            new Uri("doorking://invite?server=https%3A%2F%2Fgate.example.com%2F&token=InviteToken_0123456789"));
        var inviteResult = Assert.IsType<DeepLinkResult.Invite>(invite);
        Assert.Equal("https://gate.example.com", inviteResult.ServerUrl);
        Assert.Equal("InviteToken_0123456789", inviteResult.Token);

        var localInvite = DeepLinkParser.Parse(
            new Uri("doorking://invite?server=http%3A%2F%2Flocalhost%3A3000&token=InviteToken_0123456789"));
        var localResult = Assert.IsType<DeepLinkResult.Invite>(localInvite);
        Assert.Equal("http://localhost:3000", localResult.ServerUrl);

        var loopInvite = DeepLinkParser.Parse(
            new Uri("doorking://invite?server=http%3A%2F%2F127.0.0.1%3A8080&token=InviteToken_0123456789"));
        Assert.IsType<DeepLinkResult.Invite>(loopInvite);

        // Reject non-HTTPS remote server
        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://invite?server=http%3A%2F%2Fgate.example.com&token=InviteToken_0123456789")));

        // Reject embedded credentials/userinfo
        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://invite?server=https%3A%2F%2Fuser%3Apass%40gate.example.com&token=InviteToken_0123456789")));

        // Reject short/invalid token
        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://invite?server=https%3A%2F%2Fgate.example.com&token=short")));

        // Reject wrong scheme
        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("https://sso/callback?code=AbCdEfGh123456")));
    }

    [Fact]
    public void DeepLinkParser_HandlesSsoCallbackErrorWithDecodedMessage()
    {
        var result = DeepLinkParser.Parse(
            new Uri("doorking://sso/callback?error=Account+is+not+linked%3A+contact+admin"));

        var invalid = Assert.IsType<DeepLinkResult.Invalid>(result);
        Assert.Equal("Account is not linked: contact admin", invalid.Reason);

        var percentOnly = DeepLinkParser.Parse(
            new Uri("doorking://sso/callback?error=Access%20denied"));
        var invalidPercent = Assert.IsType<DeepLinkResult.Invalid>(percentOnly);
        Assert.Equal("Access denied", invalidPercent.Reason);
    }

    [Fact]
    public void DeepLinkParser_ValidatesSocialCallbackCodeLinkedErrorAndRejectsMalformed()
    {
        var valid = DeepLinkParser.Parse(new Uri("doorking://social/callback?code=SocialCode_123456"));
        var callback = Assert.IsType<DeepLinkResult.SocialCallback>(valid);
        Assert.Equal("SocialCode_123456", callback.Code);
        Assert.Null(callback.Linked);
        Assert.Null(callback.Error);

        var linked = DeepLinkParser.Parse(new Uri("doorking://social/callback?linked=google"));
        var linkedCallback = Assert.IsType<DeepLinkResult.SocialCallback>(linked);
        Assert.Equal("google", linkedCallback.Linked);
        Assert.Null(linkedCallback.Code);
        Assert.Null(linkedCallback.Error);

        var linkedNormalized = DeepLinkParser.Parse(new Uri("doorking://social/callback?linked=Custom_OIDC-1"));
        var linkedNormalizedCallback = Assert.IsType<DeepLinkResult.SocialCallback>(linkedNormalized);
        Assert.Equal("custom_oidc-1", linkedNormalizedCallback.Linked);

        var errGateDisabled = DeepLinkParser.Parse(
            new Uri("doorking://social/callback?error=Social+sign-in+is+not+enabled+for+this+gate."));
        var cbGateDisabled = Assert.IsType<DeepLinkResult.SocialCallback>(errGateDisabled);
        Assert.Equal("Social sign-in is not enabled for this gate.", cbGateDisabled.Error);
        Assert.Null(cbGateDisabled.Code);
        Assert.Null(cbGateDisabled.Linked);

        var errStaff = DeepLinkParser.Parse(
            new Uri("doorking://social/callback?error=This+email+belongs+to+a+staff+account."));
        var cbStaff = Assert.IsType<DeepLinkResult.SocialCallback>(errStaff);
        Assert.Contains("manages gates as staff", cbStaff.Error, StringComparison.OrdinalIgnoreCase);

        var errResidentOnly = DeepLinkParser.Parse(
            new Uri("doorking://social/callback?error=Social+sign-in+is+only+available+for+Resident+Portal+access."));
        var cbResidentOnly = Assert.IsType<DeepLinkResult.SocialCallback>(errResidentOnly);
        Assert.Contains("Resident Portal access", cbResidentOnly.Error, StringComparison.OrdinalIgnoreCase);

        var errInviteExpired = DeepLinkParser.Parse(
            new Uri("doorking://social/callback?error=This+invitation+link+is+invalid%2C+used+or+expired."));
        var cbInviteExpired = Assert.IsType<DeepLinkResult.SocialCallback>(errInviteExpired);
        Assert.Contains("invitation link is invalid", cbInviteExpired.Error, StringComparison.OrdinalIgnoreCase);

        var errDiffGate = DeepLinkParser.Parse(
            new Uri("doorking://social/callback?error=This+invitation+belongs+to+a+different+gate."));
        var cbDiffGate = Assert.IsType<DeepLinkResult.SocialCallback>(errDiffGate);
        Assert.Contains("different community gate", cbDiffGate.Error, StringComparison.OrdinalIgnoreCase);

        var errAlreadyLinked = DeepLinkParser.Parse(
            new Uri("doorking://social/callback?error=This+social+account+is+already+linked+to+another+account."));
        var cbAlreadyLinked = Assert.IsType<DeepLinkResult.SocialCallback>(errAlreadyLinked);
        Assert.Contains("already linked to another DoorKing user", cbAlreadyLinked.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(cbAlreadyLinked.Error, DeepLinkParser.MapSocialError(cbAlreadyLinked.Error));

        var errNoResidentAccount = DeepLinkParser.Parse(
            new Uri("doorking://social/callback?error=No+Resident+Portal+account+linked+to+this+social+login."));
        var cbNoResidentAccount = Assert.IsType<DeepLinkResult.SocialCallback>(errNoResidentAccount);
        Assert.Contains("No Resident Portal account is linked", cbNoResidentAccount.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(cbNoResidentAccount.Error, DeepLinkParser.MapSocialError(cbNoResidentAccount.Error));

        var errExpired = DeepLinkParser.Parse(
            new Uri("doorking://social/callback?error=Sign-in+link+expired.+Please+try+again."));
        var cbExpired = Assert.IsType<DeepLinkResult.SocialCallback>(errExpired);
        Assert.Contains("expired or was already used", cbExpired.Error, StringComparison.OrdinalIgnoreCase);

        // Unknown / untrusted raw errors collapse safely to generic message
        var errUntrusted = DeepLinkParser.Parse(
            new Uri("doorking://social/callback?error=Click+https%3A%2F%2Fevil.example%2Fphish"));
        var cbUntrusted = Assert.IsType<DeepLinkResult.SocialCallback>(errUntrusted);
        Assert.Equal(DeepLinkParser.SocialGenericError, cbUntrusted.Error);

        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://social/callback")));
        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://social/callback?linked=")));
        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://social/callback?linked=-bad")));
        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://social/callback?linked=bad%20provider")));
        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri($"doorking://social/callback?linked={new string('a', 33)}")));
        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://social/callback?code=short")));
        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://social/callback?code=invalid!chars$here")));
        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://social/other?code=SocialCode_123456")));
        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("https://social/callback?code=SocialCode_123456")));
    }

    [Fact]
    public void DeepLinkParser_ValidatesConfigureLinksAndRejectsUnsafeInputs()
    {
        // Valid HTTPS with uppercase host, default port, and path -> normalized to origin
        var basic = DeepLinkParser.Parse(
            new Uri("doorking://configure?server=https%3A%2F%2FGATE.Example.COM%3A443%2Fsome%2Fpath%2F"));
        var basicResult = Assert.IsType<DeepLinkResult.Configure>(basic);
        Assert.Equal("https://gate.example.com", basicResult.ServerUrl);
        Assert.Null(basicResult.GateSlug);

        // Valid HTTPS with non-default port and optional gate slug (lowercased)
        var withGate = DeepLinkParser.Parse(
            new Uri("doorking://configure?server=https%3A%2F%2Fgate.example.com%3A8443%2Fapp&gate=North-Gate-1"));
        var withGateResult = Assert.IsType<DeepLinkResult.Configure>(withGate);
        Assert.Equal("https://gate.example.com:8443", withGateResult.ServerUrl);
        Assert.Equal("north-gate-1", withGateResult.GateSlug);

        // Valid localhost / 127.0.0.1 over HTTP and 1-char / 64-char slugs
        var local = DeepLinkParser.Parse(
            new Uri("doorking://configure?server=http%3A%2F%2Flocalhost%3A3000%2F&gate=a"));
        var localResult = Assert.IsType<DeepLinkResult.Configure>(local);
        Assert.Equal("http://localhost:3000", localResult.ServerUrl);
        Assert.Equal("a", localResult.GateSlug);

        var maxSlug = new string('a', 64);
        var loopback = DeepLinkParser.Parse(
            new Uri($"doorking://configure?server=http%3A%2F%2F127.0.0.1%3A8080&gate={maxSlug}"));
        var loopbackResult = Assert.IsType<DeepLinkResult.Configure>(loopback);
        Assert.Equal("http://127.0.0.1:8080", loopbackResult.ServerUrl);
        Assert.Equal(maxSlug, loopbackResult.GateSlug);

        // Empty gate parameter treated as omitted
        var emptyGate = DeepLinkParser.Parse(
            new Uri("doorking://configure?server=https%3A%2F%2Fgate.example.com&gate="));
        var emptyGateResult = Assert.IsType<DeepLinkResult.Configure>(emptyGate);
        Assert.Null(emptyGateResult.GateSlug);

        // Missing server URL
        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://configure?gate=north")));

        // Invalid gate slugs (leading hyphen, underscore, slash, >64 chars, whitespace)
        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://configure?server=https%3A%2F%2Fgate.example.com&gate=-leading")));
        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://configure?server=https%3A%2F%2Fgate.example.com&gate=bad_slug")));
        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://configure?server=https%3A%2F%2Fgate.example.com&gate=bad%2Fslug")));
        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri($"doorking://configure?server=https%3A%2F%2Fgate.example.com&gate={new string('a', 65)}")));
        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://configure?server=https%3A%2F%2Fgate.example.com&gate=%20")));

        // Reject non-HTTPS remote server & unsupported schemes
        var httpRemote = Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://configure?server=http%3A%2F%2Fgate.example.com")));
        Assert.Contains("Non-HTTPS", httpRemote.Reason);

        var ftpScheme = Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://configure?server=ftp%3A%2F%2Fgate.example.com")));
        Assert.StartsWith("Server URL ", ftpScheme.Reason);

        // Reject embedded credentials, query string, fragment, and unexpected path
        var creds = Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://configure?server=https%3A%2F%2Fuser%3Apass%40gate.example.com")));
        Assert.StartsWith("Server URL ", creds.Reason);

        var withQuery = Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://configure?server=https%3A%2F%2Fgate.example.com%3Ffoo%3Dbar")));
        Assert.StartsWith("Server URL ", withQuery.Reason);

        var withFragment = Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://configure?server=https%3A%2F%2Fgate.example.com%23frag")));
        Assert.StartsWith("Server URL ", withFragment.Reason);

        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://configure/extra?server=https%3A%2F%2Fgate.example.com")));
    }

    [Fact]
    public void CsvResidentImporter_ParsesSimpleAndDoorKingCsvFormats()
    {
        const string simpleCsv =
            "directoryCode,name,phone,entryCode,cards,type,note\n"
            + "101,\"Smith, Alice\",(555) 234-5678,4829,\"10001, 10002; 10003 10004\",Resident,\"Line 1\nLine 2\"\n"
            + "205,Acme Delivery,5559876543,7391,20001,Vendor,Back gate\n";

        var simpleRows = CsvResidentImporter.Parse(simpleCsv);
        Assert.Equal(2, simpleRows.Count);

        var alice = simpleRows[0];
        Assert.Equal("101", alice.DirectoryCode);
        Assert.Equal("Smith, Alice", alice.Name);
        Assert.Equal("555", alice.AreaCode);
        Assert.Equal("2345678", alice.Phone);
        Assert.Equal("4829", alice.EntryCode);
        Assert.Equal(["10001", "10002", "10003", "10004"], alice.Cards);
        Assert.Equal("Resident", alice.Type);
        Assert.False(alice.Vendor);
        Assert.Equal("Line 1\nLine 2", alice.Note);

        var vendor = simpleRows[1];
        Assert.Equal("205", vendor.DirectoryCode);
        Assert.Equal("Vendor", vendor.Type);
        Assert.True(vendor.Vendor);
        Assert.Equal(["20001"], vendor.Cards);

        const string doorKingShortCsv =
            "DC,N,AC,P,EC,SL,H,FL,ER,DEVICE1,DEVICE2\n"
            + "301,Jones Bob,212,5550199,6194,5,Y,4,2,30001,\"30002; 30003 30001\"\n";

        var dkRows = CsvResidentImporter.Parse(doorKingShortCsv);
        var bob = Assert.Single(dkRows);
        Assert.Equal("301", bob.DirectoryCode);
        Assert.Equal("Jones Bob", bob.Name);
        Assert.Equal("212", bob.AreaCode);
        Assert.Equal("5550199", bob.Phone);
        Assert.Equal("6194", bob.EntryCode);
        Assert.Equal("5", bob.SecurityLevel);
        Assert.True(bob.Hidden);
        Assert.Equal("4", bob.Floor);
        Assert.Equal("2", bob.ElevatorRef);
        Assert.Equal(["30001", "30002", "30003"], bob.Cards);

        // Round-trip from CsvResidentExporter
        var exported = CsvResidentExporter.Export([
            new ResidentRowDto
            {
                DirectoryCode = "401",
                Name = "Cara \"C\"",
                Type = "Resident",
                Hidden = false,
                AreaCode = "310",
                Phone = "5550111",
                EntryCode = "8472",
                SecurityLevel = "2",
                Floor = "1",
                ElevatorRef = "0",
                Cards = ["40001", "40002"],
                Email = "cara@example.com",
                Note = "North wing",
            },
        ]);

        var roundTripped = CsvResidentImporter.Parse(exported);
        var cara = Assert.Single(roundTripped);
        Assert.Equal("401", cara.DirectoryCode);
        Assert.Equal("Cara \"C\"", cara.Name);
        Assert.Equal("310", cara.AreaCode);
        Assert.Equal("5550111", cara.Phone);
        Assert.Equal(["40001", "40002"], cara.Cards);
        Assert.Equal("cara@example.com", cara.Email);
        Assert.Equal("North wing", cara.Note);

        Assert.Empty(CsvResidentImporter.Parse(string.Empty));
        Assert.Empty(CsvResidentImporter.Parse("   \n"));
    }

    [Fact]
    public void CsvResidentExporter_NeutralizesFormulaInjectionPrefixes()
    {
        var residents = new[]
        {
            new ResidentRowDto
            {
                DirectoryCode = "101",
                Name = "=SUM(A1:A2)",
                Type = "Resident",
                Phone = "+15551234567",
                EntryCode = "-1234",
                Email = "@cmd",
                Note = "\tindented",
                Floor = "\rlead",
                AreaCode = " =CMD(1)",
                ElevatorRef = "\n=SUM(A1)",
            },
        };

        var csv = CsvResidentExporter.Export(residents);
        Assert.Contains("'=SUM(A1:A2)", csv);
        Assert.Contains("'+15551234567", csv);
        Assert.Contains("'-1234", csv);
        Assert.Contains("'@cmd", csv);
        Assert.Contains("'\tindented", csv);
        Assert.Contains("'\rlead", csv);
        Assert.Contains("' =CMD(1)", csv);
        Assert.Contains("'\n=SUM(A1)", csv);
    }

    [Fact]
    public void CsvResidentExporter_Series1812_ExportsAndRoundTripsWithoutSplittingPhone()
    {
        var rows = new[]
        {
            new ResidentRowDto
            {
                DirectoryCode = "dev-51",
                SlotIndex = 50,
                DeviceOnly = true,
                Name = "Spare Fob",
                DevType = "transmitter",
                DeviceNumber = "42",
                TimeZones = [1, 2],
                RelayMode = "hold",
                Note = "North gate",
            },
            new ResidentRowDto
            {
                DirectoryCode = "24",
                SlotIndex = 23,
                DeviceOnly = false,
                Name = "Alice",
                Phone = "5551234567",
                DevType = "access_code",
                DeviceNumber = "04829",
                EntryCode = "04829",
                TimeZones = [0],
                RelayMode = "momentary",
                Email = "alice@example.com",
                Note = "Call box",
            },
        };

        var csv = CsvResidentExporter.Export(rows, isSeries1812: true);
        Assert.StartsWith("DirectoryCode,DeviceOnly,Name,Phone,DeviceType,DeviceNumber,EntryCode,TimeZone,RelayMode,Email,Note\n", csv);

        var parsed = CsvResidentImporter.Parse(csv, isSeries1812: true);
        Assert.Equal(2, parsed.Count);

        var alice = parsed[0];
        Assert.Equal("24", alice.DirectoryCode);
        Assert.Equal(23, alice.SlotIndex);
        Assert.Null(alice.DeviceOnly);
        Assert.Null(alice.AreaCode);
        Assert.Equal("5551234567", alice.Phone);
        Assert.Equal("access_code", alice.DevType);
        Assert.Equal("04829", alice.DeviceNumber);
        Assert.Equal("04829", alice.EntryCode);
        Assert.Equal([0], alice.TimeZones);
        Assert.Equal("momentary", alice.RelayMode);
        Assert.Equal("alice@example.com", alice.Email);
        Assert.Equal("Call box", alice.Note);

        var device = parsed[1];
        Assert.Equal("dev-51", device.DirectoryCode);
        Assert.Equal(50, device.SlotIndex);
        Assert.True(device.DeviceOnly);
        Assert.Equal("transmitter", device.DevType);
        Assert.Equal("42", device.DeviceNumber);
        Assert.Equal([1, 2], device.TimeZones);
        Assert.Equal("hold", device.RelayMode);
    }

    [Fact]
    public void CsvResidentImporter_Series1812_SlotIndexWinsOverDeviceOnlyAndNormalizesDevType()
    {
        const string csv = """
            DirectoryCode,DeviceOnly,Name,DeviceType,DeviceNumber
            dev-51,false,Spare Fob,Access code,04829
            dev-52,false,Other Fob,access-code,01234
            """;

        var parsed = CsvResidentImporter.Parse(csv, isSeries1812: true);
        Assert.Equal(2, parsed.Count);

        Assert.Equal("dev-51", parsed[0].DirectoryCode);
        Assert.Equal(50, parsed[0].SlotIndex);
        Assert.True(parsed[0].DeviceOnly);
        Assert.Equal("access_code", parsed[0].DevType);

        Assert.Equal("dev-52", parsed[1].DirectoryCode);
        Assert.Equal(51, parsed[1].SlotIndex);
        Assert.True(parsed[1].DeviceOnly);
        Assert.Equal("access_code", parsed[1].DevType);
    }

    [Fact]
    public void DeepLinkParser_HandlesSigninLinksIdenticallyToConfigure()
    {
        var withGate = DeepLinkParser.Parse(
            new Uri("doorking://signin?server=https%3A%2F%2Fgate.example.com%2F&gate=Main-Gate"));
        var withGateResult = Assert.IsType<DeepLinkResult.Configure>(withGate);
        Assert.Equal("https://gate.example.com", withGateResult.ServerUrl);
        Assert.Equal("main-gate", withGateResult.GateSlug);

        var withoutGate = DeepLinkParser.Parse(
            new Uri("doorking://signin?server=https%3A%2F%2Fgate.example.com"));
        var withoutGateResult = Assert.IsType<DeepLinkResult.Configure>(withoutGate);
        Assert.Equal("https://gate.example.com", withoutGateResult.ServerUrl);
        Assert.Null(withoutGateResult.GateSlug);

        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://signin?server=http%3A%2F%2Fgate.example.com")));
        Assert.IsType<DeepLinkResult.Invalid>(DeepLinkParser.Parse(
            new Uri("doorking://signin?server=https%3A%2F%2Fgate.example.com&gate=bad%20slug")));
    }

    [Fact]
    public void TimestampFormatter_ConvertsUtcIsoToTargetTimezone()
    {
        var cst = TimeZoneInfo.CreateCustomTimeZone("CST-Test", TimeSpan.FromHours(-6), "CST", "CST");
        var enUs = CultureInfo.GetCultureInfo("en-US");

        var formattedDateTime = TimestampFormatter.FormatLocalDateTime("2026-11-30T05:09:31.000Z", cst, enUs);
        Assert.Equal("11/29/2026 11:09 PM", formattedDateTime);

        var formattedDate = TimestampFormatter.FormatLocalDate("2026-11-30T05:09:31.000Z", cst, enUs);
        Assert.Equal("11/29/2026", formattedDate);

        // Space-separated UTC timestamp (e.g. SQLite CURRENT_TIMESTAMP) also converts to target timezone.
        var formattedSpaceUtc = TimestampFormatter.FormatLocalDateTime("2026-11-30 05:09:31", cst, enUs);
        Assert.Equal("11/29/2026 11:09 PM", formattedSpaceUtc);
    }

    [Fact]
    public void TimestampFormatter_PreservesPlainIsoDatesWithoutShifting()
    {
        var cst = TimeZoneInfo.CreateCustomTimeZone("CST-Test", TimeSpan.FromHours(-6), "CST", "CST");
        var tokyo = TimeZoneInfo.CreateCustomTimeZone("JST-Test", TimeSpan.FromHours(9), "JST", "JST");
        var enUs = CultureInfo.GetCultureInfo("en-US");

        Assert.Equal("11/29/2026", TimestampFormatter.FormatLocalDateTime("2026-11-29", cst, enUs));
        Assert.Equal("11/29/2026", TimestampFormatter.FormatLocalDate("2026-11-29", cst, enUs));
        Assert.Equal("11/29/2026", TimestampFormatter.FormatLocalDateTime("2026-11-29", tokyo, enUs));
        Assert.Equal("11/29/2026", TimestampFormatter.FormatLocalDate("2026-11-29", tokyo, enUs));
    }

    [Fact]
    public void TimestampFormatter_HandlesNullEmptyAndNonIsoSafely()
    {
        var cst = TimeZoneInfo.CreateCustomTimeZone("CST-Test", TimeSpan.FromHours(-6), "CST", "CST");
        var enUs = CultureInfo.GetCultureInfo("en-US");

        Assert.Equal(string.Empty, TimestampFormatter.FormatLocalDateTime(null, cst, enUs));
        Assert.Equal(string.Empty, TimestampFormatter.FormatLocalDateTime(string.Empty, cst, enUs));
        Assert.Equal(string.Empty, TimestampFormatter.FormatLocalDateTime("   ", cst, enUs));
        Assert.Equal(string.Empty, TimestampFormatter.FormatLocalDate(null, cst, enUs));
        Assert.Equal(string.Empty, TimestampFormatter.FormatLocalDate("   ", cst, enUs));

        Assert.Equal("not-a-timestamp", TimestampFormatter.FormatLocalDateTime("  not-a-timestamp  ", cst, enUs));
        Assert.Equal("Never", TimestampFormatter.FormatLocalDate("  Never  ", cst, enUs));
        Assert.Equal("2026-99-99T99:99:99Z", TimestampFormatter.FormatLocalDateTime("2026-99-99T99:99:99Z", cst, enUs));
    }

    [Fact]
    public void RelayHelper_ResolvesRelayDisplayLabels()
    {
        var labels = new Dictionary<string, string> { ["0"] = "  Main Gate  ", ["1"] = "   " };
        Assert.Equal("Main Gate", RelayHelper.GetRelayLabel(0, labels, "Fallback"));
        Assert.Equal("Pedestrian", RelayHelper.GetRelayLabel(1, labels, "  Pedestrian "));
        Assert.Equal("Relay 1", RelayHelper.GetRelayLabel(1, labels, "relay 1"));
        Assert.Equal("Relay 2", RelayHelper.GetRelayLabel(2, labels, "Relay"));
        Assert.Equal("Relay 3", RelayHelper.GetRelayLabel(3, null, null));
    }

    [Fact]
    public void DeviceAssociationHelper_ResolvesCustomAndDefaultRanges()
    {
        Assert.Single(DeviceAssociationHelper.DefaultRanges);
        Assert.Equal("65405", DeviceAssociationHelper.DefaultRanges[0].To);
        Assert.Equal("Cards", DeviceAssociationHelper.GetDeviceName(null, "00001"));
        Assert.Equal("Cards", DeviceAssociationHelper.GetDeviceName([], "65405"));
        Assert.Equal("Card", DeviceAssociationHelper.GetDeviceName([], "65406"));
        Assert.Equal("Card", DeviceAssociationHelper.GetDeviceName(null, "99999"));
        Assert.Equal("Card", DeviceAssociationHelper.GetDeviceName(null, "not-a-card"));
        Assert.Equal("Card", DeviceAssociationHelper.GetDeviceName(null, ""));

        var custom = new[]
        {
            new DeviceRangeDto { Name = "Clickers", From = "10000", To = "19999" },
            new DeviceRangeDto { Name = "Key Fobs", From = "20000", To = "29999" },
        };
        Assert.Equal("Clickers", DeviceAssociationHelper.GetDeviceName(custom, "10000"));
        Assert.Equal("Clickers", DeviceAssociationHelper.GetDeviceName(custom, "15432"));
        Assert.Equal("Key Fobs", DeviceAssociationHelper.GetDeviceName(custom, "29999"));
        Assert.Equal("Card", DeviceAssociationHelper.GetDeviceName(custom, "05000"));
    }

    [Fact]
    public void HolidayHelper_ComputesAll11UsFederalHolidaysAccurately()
    {
        var holidays2026 = HolidayHelper.GetUsHolidays(2026);
        Assert.Equal(11, holidays2026.Count);
        Assert.Equal(
            [
                ("New Year's Day", "1/1"),
                ("MLK Day", "1/19"),
                ("Presidents' Day", "2/16"),
                ("Memorial Day", "5/25"),
                ("Juneteenth", "6/19"),
                ("Independence Day", "7/4"),
                ("Labor Day", "9/7"),
                ("Columbus Day", "10/12"),
                ("Veterans Day", "11/11"),
                ("Thanksgiving", "11/26"),
                ("Christmas Day", "12/25"),
            ],
            holidays2026.Select(h => (h.Name, h.MonthDay)).ToArray());

        var holidays2027 = HolidayHelper.GetUsHolidays(2027);
        Assert.Equal("5/31", holidays2027.Single(h => h.Name == "Memorial Day").MonthDay);
        Assert.Equal("11/25", holidays2027.Single(h => h.Name == "Thanksgiving").MonthDay);

        Assert.Throws<ArgumentOutOfRangeException>(() => HolidayHelper.GetUsHolidays(0));
    }

    [Fact]
    public void DisplayModeHelper_IgnoresFactoryDefaultsAndSelectsActiveLayout()
    {
        var factoryEightLine = new List<GateSettingRowDto>
        {
            new() { Key = "displayLine1", Group = DisplayModeHelper.EightLineGroupName, Value = "This Space is" },
            new() { Key = "displayLine2", Group = DisplayModeHelper.EightLineGroupName, Value = "For   Your User" },
            new() { Key = "displayLine3", Group = DisplayModeHelper.EightLineGroupName, Value = "Programmable" },
            new() { Key = "displayLine4", Group = DisplayModeHelper.EightLineGroupName, Value = "Message" },
            new() { Key = "displayLine5", Group = DisplayModeHelper.EightLineGroupName, Value = "Use A-Z to find name" },
            new() { Key = "displayLine6", Group = DisplayModeHelper.EightLineGroupName, Value = "Or number-enter code" },
            new() { Key = "displayLine7", Group = DisplayModeHelper.EightLineGroupName, Value = "Or push call-if busy" },
            new() { Key = "displayLine8", Group = DisplayModeHelper.EightLineGroupName, Value = "Press # - try again." },
        };

        // 2-Line customized + 8-Line factory placeholders => prefer 2-Line (false)
        var twoLineCustom = new List<GateSettingRowDto>(factoryEightLine)
        {
            new() { Key = "systemMessage", Group = DisplayModeHelper.TwoLineGroupName, Value = "WELCOME TO OAK RIDGE" },
            new() { Key = "systemInstruction", Group = DisplayModeHelper.TwoLineGroupName, Value = "Push A-Z to find name or No. enter code or push call" },
        };
        Assert.False(DisplayModeHelper.PreferEightLineDisplay(twoLineCustom));

        // 8-Line customized + 2-Line factory default => prefer 8-Line (true)
        var eightLineCustom = new List<GateSettingRowDto>
        {
            new() { Key = "displayLine1", Group = DisplayModeHelper.EightLineGroupName, Value = "WELCOME RESIDENTS" },
            new() { Key = "systemMessage", Group = DisplayModeHelper.TwoLineGroupName, Value = "" },
            new() { Key = "systemInstruction", Group = DisplayModeHelper.TwoLineGroupName, Value = "Push A-Z to find name or No. enter code or push call" },
        };
        Assert.True(DisplayModeHelper.PreferEightLineDisplay(eightLineCustom));

        // Neither customized, 2-Line blank, 8-Line non-blank => prefer 8-Line (true)
        var onlyEightPopulated = new List<GateSettingRowDto>(factoryEightLine)
        {
            new() { Key = "systemMessage", Group = DisplayModeHelper.TwoLineGroupName, Value = "" },
            new() { Key = "systemInstruction", Group = DisplayModeHelper.TwoLineGroupName, Value = "" },
        };
        Assert.True(DisplayModeHelper.PreferEightLineDisplay(onlyEightPopulated));

        // Empty / null => false
        Assert.False(DisplayModeHelper.PreferEightLineDisplay([]));
        Assert.False(DisplayModeHelper.PreferEightLineDisplay(null));
    }

    [Fact]
    public void BoardFieldCodec_ParsesAndFormatsAllBoardSettingFieldEncodings()
    {
        // Hold time
        Assert.Equal(new TimeSpan(8, 30, 0), BoardFieldCodec.ParseHoldTime("08:30"));
        Assert.Equal(new TimeSpan(8, 5, 0), BoardFieldCodec.ParseHoldTime("8:05"));
        Assert.Equal(new TimeSpan(23, 59, 0), BoardFieldCodec.ParseHoldTime("23:59"));
        Assert.Null(BoardFieldCodec.ParseHoldTime(""));
        Assert.Null(BoardFieldCodec.ParseHoldTime("24:00"));
        Assert.Null(BoardFieldCodec.ParseHoldTime("12:60"));
        Assert.Equal("08:05", BoardFieldCodec.FormatHoldTime(new TimeSpan(8, 5, 0)));
        Assert.Equal(string.Empty, BoardFieldCodec.FormatHoldTime(null));

        // Day mask (Sun..Sat)
        var weekdays = BoardFieldCodec.ParseDayMask("0111110");
        Assert.Equal([false, true, true, true, true, true, false], weekdays);
        Assert.Equal("0111110", BoardFieldCodec.FormatDayMask(weekdays));
        Assert.Equal(string.Empty, BoardFieldCodec.FormatDayMask([false, false, false, false, false, false, false]));
        Assert.Equal([false, false, false, false, false, false, false], BoardFieldCodec.ParseDayMask(null));

        // 19-bit relay mask
        var relayMask = BoardFieldCodec.FormatRelayMask([0, 2, 18, -1, 19]);
        Assert.Equal(19, relayMask.Length);
        Assert.Equal("1010000000000000001", relayMask);
        Assert.Equal(new HashSet<int>([0, 2, 18]), BoardFieldCodec.ParseRelayMask(relayMask));
        Assert.Empty(BoardFieldCodec.ParseRelayMask(null));

        // APB comma-separated relay list (sorted, max 10)
        Assert.Equal(new HashSet<int>([0, 5, 12]), BoardFieldCodec.ParseRelayList("12, 0, 5, 5, 99, bad"));
        Assert.Equal("0,1,2,3,4,5,6,7,8,9", BoardFieldCodec.FormatRelayList([12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 0, 0]));
        Assert.Equal(string.Empty, BoardFieldCodec.FormatRelayList([]));

        // 8-bit hold-open relay mask (rows 1..7 + Hol)
        var holdRows = BoardFieldCodec.ParseHoldOpenRelayMask("10000001");
        Assert.Equal([true, false, false, false, false, false, false, true], holdRows);
        Assert.Equal("10000001", BoardFieldCodec.FormatHoldOpenRelayMask(holdRows));
        Assert.Equal("00000000", BoardFieldCodec.FormatHoldOpenRelayMask(null));

        // Month/Day
        Assert.Equal((12, 25), BoardFieldCodec.ParseMonthDay("12/25"));
        Assert.Equal((2, 29), BoardFieldCodec.ParseMonthDay("2/29"));
        Assert.Null(BoardFieldCodec.ParseMonthDay("2/30"));
        Assert.Null(BoardFieldCodec.ParseMonthDay("13/1"));
        Assert.Null(BoardFieldCodec.ParseMonthDay(""));
        Assert.Equal("7/4", BoardFieldCodec.FormatMonthDay(7, 4));
        Assert.Equal(string.Empty, BoardFieldCodec.FormatMonthDay(2, 30));

        // APB re-sync 5 slots
        Assert.Equal(["1001", "", "2002", "", ""], BoardFieldCodec.ParseResyncSlots("1001, , 2002,,"));
        Assert.Equal(["", "", "", "", ""], BoardFieldCodec.ParseResyncSlots(""));
        Assert.Equal("1001,,2002,,", BoardFieldCodec.FormatResyncSlots(["1001", "", "2002"]));
        Assert.Equal(string.Empty, BoardFieldCodec.FormatResyncSlots(["", " ", ""]));
    }

    [Fact]
    public void ServerUrlHelper_ResolveBrandingImageUri_ValidatesStrictBrandingPathAndServerOrigin()
    {
        const string validPath = "/api/branding/0123456789abcdef0123456789abcdef";

        var resolved = ServerUrlHelper.ResolveBrandingImageUri("https://gate.example.com/", validPath);
        Assert.Equal(new Uri("https://gate.example.com/api/branding/0123456789abcdef0123456789abcdef"), resolved);

        var resolvedLocal = ServerUrlHelper.ResolveBrandingImageUri("http://127.0.0.1:8080", validPath);
        Assert.Equal(new Uri("http://127.0.0.1:8080/api/branding/0123456789abcdef0123456789abcdef"), resolvedLocal);

        // External URLs, protocol-relative URLs, path traversal, uppercase/invalid token length, whitespace, query strings, invalid server URLs
        Assert.Null(ServerUrlHelper.ResolveBrandingImageUri("https://gate.example.com", "https://evil.example.com/logo.png"));
        Assert.Null(ServerUrlHelper.ResolveBrandingImageUri("https://gate.example.com", "//evil.example.com/api/branding/0123456789abcdef0123456789abcdef"));
        Assert.Null(ServerUrlHelper.ResolveBrandingImageUri("https://gate.example.com", "/api/branding/../admin"));
        Assert.Null(ServerUrlHelper.ResolveBrandingImageUri("https://gate.example.com", "/api/branding/0123456789abcdef0123456789abcdef/../secret"));
        Assert.Null(ServerUrlHelper.ResolveBrandingImageUri("https://gate.example.com", "/api/branding/0123456789ABCDEF0123456789abcdef"));
        Assert.Null(ServerUrlHelper.ResolveBrandingImageUri("https://gate.example.com", "/api/branding/0123456789abcdef"));
        Assert.Null(ServerUrlHelper.ResolveBrandingImageUri("https://gate.example.com", "/api/branding/0123456789abcdef0123456789abcdef0"));
        Assert.Null(ServerUrlHelper.ResolveBrandingImageUri("https://gate.example.com", "/api/branding/0123456789abcdef0123456789abcdef?v=1"));
        Assert.Null(ServerUrlHelper.ResolveBrandingImageUri("https://gate.example.com", $" {validPath} "));
        Assert.Null(ServerUrlHelper.ResolveBrandingImageUri("https://gate.example.com", ""));
        Assert.Null(ServerUrlHelper.ResolveBrandingImageUri("https://gate.example.com", null));
        Assert.Null(ServerUrlHelper.ResolveBrandingImageUri("https://user:pass@gate.example.com", validPath));
        Assert.Null(ServerUrlHelper.ResolveBrandingImageUri("https://gate.example.com?foo=bar", validPath));
        Assert.Null(ServerUrlHelper.ResolveBrandingImageUri("https://gate.example.com#frag", validPath));
        Assert.Null(ServerUrlHelper.ResolveBrandingImageUri("javascript:alert(1)", validPath));
        Assert.Null(ServerUrlHelper.ResolveBrandingImageUri("", validPath));
    }

    [Fact]
    public void BrandHelper_ResolveBrandAsset_FollowsHeroAndCompactLightDarkPriorities()
    {
        const string icon = "/api/branding/11111111111111111111111111111111";
        const string iconDark = "/api/branding/22222222222222222222222222222222";
        const string banner = "/api/branding/33333333333333333333333333333333";
        const string bannerDark = "/api/branding/44444444444444444444444444444444";

        // Hero (null, with_name, and replace_name): always banner-first
        foreach (var mode in new string?[] { null, "with_name", "replace_name", "REPLACE_NAME" })
        {
            // All 4 present -> banner in light, bannerDark in dark
            Assert.Equal(
                new ResolvedBrandAsset(banner, IsBanner: true),
                BrandHelper.ResolveBrandAsset(BrandSurface.Hero, isDark: false, icon, iconDark, banner, bannerDark, mode));
            Assert.Equal(
                new ResolvedBrandAsset(bannerDark, IsBanner: true),
                BrandHelper.ResolveBrandAsset(BrandSurface.Hero, isDark: true, icon, iconDark, banner, bannerDark, mode));

            // Dark falls back to light banner -> dark icon -> light icon
            Assert.Equal(
                new ResolvedBrandAsset(banner, IsBanner: true),
                BrandHelper.ResolveBrandAsset(BrandSurface.Hero, isDark: true, icon, iconDark, banner, null, mode));
            Assert.Equal(
                new ResolvedBrandAsset(iconDark, IsBanner: false),
                BrandHelper.ResolveBrandAsset(BrandSurface.Hero, isDark: true, icon, iconDark, null, null, mode));
            Assert.Equal(
                new ResolvedBrandAsset(icon, IsBanner: false),
                BrandHelper.ResolveBrandAsset(BrandSurface.Hero, isDark: true, icon, null, null, null, mode));

            // Light falls back to icon -> bannerDark -> iconDark
            Assert.Equal(
                new ResolvedBrandAsset(icon, IsBanner: false),
                BrandHelper.ResolveBrandAsset(BrandSurface.Hero, isDark: false, icon, iconDark, null, bannerDark, mode));
            Assert.Equal(
                new ResolvedBrandAsset(bannerDark, IsBanner: true),
                BrandHelper.ResolveBrandAsset(BrandSurface.Hero, isDark: false, null, iconDark, null, bannerDark, mode));
            Assert.Equal(
                new ResolvedBrandAsset(iconDark, IsBanner: false),
                BrandHelper.ResolveBrandAsset(BrandSurface.Hero, isDark: false, null, iconDark, null, null, mode));
        }

        // Compact + with_name (and default null): icon-first
        foreach (var mode in new string?[] { null, "with_name" })
        {
            // All 4 present -> icon in light, iconDark in dark
            Assert.Equal(
                new ResolvedBrandAsset(icon, IsBanner: false),
                BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: false, icon, iconDark, banner, bannerDark, mode));
            Assert.Equal(
                new ResolvedBrandAsset(iconDark, IsBanner: false),
                BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: true, icon, iconDark, banner, bannerDark, mode));

            // Dark falls back to light icon -> dark banner -> light banner
            Assert.Equal(
                new ResolvedBrandAsset(icon, IsBanner: false),
                BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: true, icon, null, banner, bannerDark, mode));
            Assert.Equal(
                new ResolvedBrandAsset(bannerDark, IsBanner: true),
                BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: true, null, null, banner, bannerDark, mode));
            Assert.Equal(
                new ResolvedBrandAsset(banner, IsBanner: true),
                BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: true, null, null, banner, null, mode));

            // Light falls back to banner -> iconDark -> bannerDark
            Assert.Equal(
                new ResolvedBrandAsset(banner, IsBanner: true),
                BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: false, null, iconDark, banner, bannerDark, mode));
            Assert.Equal(
                new ResolvedBrandAsset(iconDark, IsBanner: false),
                BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: false, null, iconDark, null, bannerDark, mode));
            Assert.Equal(
                new ResolvedBrandAsset(bannerDark, IsBanner: true),
                BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: false, null, null, null, bannerDark, mode));
        }

        // Compact + replace_name (Option A): banner-first
        foreach (var mode in new[] { "replace_name", "REPLACE_NAME" })
        {
            // All 4 present -> banner in light, bannerDark in dark
            Assert.Equal(
                new ResolvedBrandAsset(banner, IsBanner: true),
                BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: false, icon, iconDark, banner, bannerDark, mode));
            Assert.Equal(
                new ResolvedBrandAsset(bannerDark, IsBanner: true),
                BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: true, icon, iconDark, banner, bannerDark, mode));

            // Dark falls back to light banner -> dark icon -> light icon
            Assert.Equal(
                new ResolvedBrandAsset(banner, IsBanner: true),
                BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: true, icon, iconDark, banner, null, mode));
            Assert.Equal(
                new ResolvedBrandAsset(iconDark, IsBanner: false),
                BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: true, icon, iconDark, null, null, mode));
            Assert.Equal(
                new ResolvedBrandAsset(icon, IsBanner: false),
                BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: true, icon, null, null, null, mode));

            // Light falls back to icon -> bannerDark -> iconDark
            Assert.Equal(
                new ResolvedBrandAsset(icon, IsBanner: false),
                BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: false, icon, iconDark, null, bannerDark, mode));
            Assert.Equal(
                new ResolvedBrandAsset(bannerDark, IsBanner: true),
                BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: false, null, iconDark, null, bannerDark, mode));
            Assert.Equal(
                new ResolvedBrandAsset(iconDark, IsBanner: false),
                BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: false, null, iconDark, null, null, mode));
        }

        // Empty / whitespace -> null
        Assert.Equal(
            new ResolvedBrandAsset(null, IsBanner: false),
            BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: false, "", "   ", null, "\t", "with_name"));
        Assert.Equal(
            new ResolvedBrandAsset(null, IsBanner: false),
            BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: true, "", "   ", null, "\t", "replace_name"));
    }

    [Fact]
    public void BrandHelper_ShouldShowGateName_HidesForBannersAndReplaceNameAndShowsFallback()
    {
        // No logo shown -> always show gate name regardless of isBanner or logoMode
        Assert.True(BrandHelper.ShouldShowGateName(showLogo: false, isBanner: false, logoMode: null));
        Assert.True(BrandHelper.ShouldShowGateName(showLogo: false, isBanner: false, logoMode: "with_name"));
        Assert.True(BrandHelper.ShouldShowGateName(showLogo: false, isBanner: false, logoMode: "replace_name"));
        Assert.True(BrandHelper.ShouldShowGateName(showLogo: false, isBanner: true, logoMode: "with_name"));
        Assert.True(BrandHelper.ShouldShowGateName(showLogo: false, isBanner: true, logoMode: "replace_name"));

        // Banner rendered -> always hide gate name even in with_name mode
        Assert.False(BrandHelper.ShouldShowGateName(showLogo: true, isBanner: true, logoMode: null));
        Assert.False(BrandHelper.ShouldShowGateName(showLogo: true, isBanner: true, logoMode: "with_name"));
        Assert.False(BrandHelper.ShouldShowGateName(showLogo: true, isBanner: true, logoMode: "replace_name"));

        // Icon rendered -> show gate name unless logoMode is replace_name (case-insensitive)
        Assert.True(BrandHelper.ShouldShowGateName(showLogo: true, isBanner: false, logoMode: null));
        Assert.True(BrandHelper.ShouldShowGateName(showLogo: true, isBanner: false, logoMode: "with_name"));
        Assert.False(BrandHelper.ShouldShowGateName(showLogo: true, isBanner: false, logoMode: "replace_name"));
        Assert.False(BrandHelper.ShouldShowGateName(showLogo: true, isBanner: false, logoMode: "REPLACE_NAME"));

        // Combined with ResolveBrandAsset (Option A behavior across Hero & Compact)
        const string icon = "/api/branding/11111111111111111111111111111111";
        const string banner = "/api/branding/33333333333333333333333333333333";

        var compactWithNameBoth = BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: false, icon, null, banner, null, "with_name");
        Assert.False(compactWithNameBoth.IsBanner);
        Assert.True(BrandHelper.ShouldShowGateName(compactWithNameBoth.Url is not null, compactWithNameBoth.IsBanner, "with_name"));

        var compactWithNameBannerOnly = BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: false, null, null, banner, null, "with_name");
        Assert.True(compactWithNameBannerOnly.IsBanner);
        Assert.False(BrandHelper.ShouldShowGateName(compactWithNameBannerOnly.Url is not null, compactWithNameBannerOnly.IsBanner, "with_name"));

        var compactReplaceNameBoth = BrandHelper.ResolveBrandAsset(BrandSurface.Compact, isDark: false, icon, null, banner, null, "replace_name");
        Assert.True(compactReplaceNameBoth.IsBanner);
        Assert.False(BrandHelper.ShouldShowGateName(compactReplaceNameBoth.Url is not null, compactReplaceNameBoth.IsBanner, "replace_name"));

        var heroWithNameBoth = BrandHelper.ResolveBrandAsset(BrandSurface.Hero, isDark: false, icon, null, banner, null, "with_name");
        Assert.True(heroWithNameBoth.IsBanner);
        Assert.False(BrandHelper.ShouldShowGateName(heroWithNameBoth.Url is not null, heroWithNameBoth.IsBanner, "with_name"));

        var heroWithNameIconOnly = BrandHelper.ResolveBrandAsset(BrandSurface.Hero, isDark: false, icon, null, null, null, "with_name");
        Assert.False(heroWithNameIconOnly.IsBanner);
        Assert.True(BrandHelper.ShouldShowGateName(heroWithNameIconOnly.Url is not null, heroWithNameIconOnly.IsBanner, "with_name"));
    }

    [Fact]
    public void BrandHelper_ResolveBrandUri_SkipsInvalidPathsAndFallsBackToValidAsset()
    {
        const string validBanner = "/api/branding/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string validIcon = "/api/branding/bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

        var resolvedHero = BrandHelper.ResolveBrandUri(
            "https://hub.example.com",
            BrandSurface.Hero,
            isDark: true,
            logoUrl: validIcon,
            logoDarkUrl: null,
            bannerUrl: validBanner,
            bannerDarkUrl: "https://evil.example.com/bad.png");

        Assert.Equal(new Uri("https://hub.example.com" + validBanner), resolvedHero.Uri);
        Assert.True(resolvedHero.IsBanner);

        // Compact + with_name prefers icon; Compact + replace_name prefers banner
        var compactWithName = BrandHelper.ResolveBrandUri(
            "https://hub.example.com",
            BrandSurface.Compact,
            isDark: false,
            logoUrl: validIcon,
            logoDarkUrl: null,
            bannerUrl: validBanner,
            bannerDarkUrl: null,
            logoMode: "with_name");
        Assert.Equal(new Uri("https://hub.example.com" + validIcon), compactWithName.Uri);
        Assert.False(compactWithName.IsBanner);

        var compactReplaceName = BrandHelper.ResolveBrandUri(
            "https://hub.example.com",
            BrandSurface.Compact,
            isDark: false,
            logoUrl: validIcon,
            logoDarkUrl: null,
            bannerUrl: validBanner,
            bannerDarkUrl: null,
            logoMode: "replace_name");
        Assert.Equal(new Uri("https://hub.example.com" + validBanner), compactReplaceName.Uri);
        Assert.True(compactReplaceName.IsBanner);

        // Compact + replace_name skips untrusted banner and falls back to valid icon
        var compactReplaceFallback = BrandHelper.ResolveBrandUri(
            "https://hub.example.com",
            BrandSurface.Compact,
            isDark: false,
            logoUrl: validIcon,
            logoDarkUrl: null,
            bannerUrl: "https://evil.example.com/bad-banner.png",
            bannerDarkUrl: null,
            logoMode: "replace_name");
        Assert.Equal(new Uri("https://hub.example.com" + validIcon), compactReplaceFallback.Uri);
        Assert.False(compactReplaceFallback.IsBanner);
    }

    [Fact]
    public void BrandHelper_ResolveDirectSignInContext_HandlesCustomDomainSingleGateMultiGateAndHubOrigin()
    {
        // Verified custom domain + 1 gate -> hides hub slug completely
        var singleGateCustom = BrandHelper.ResolveDirectSignInContext(
            customDomain: "gate.example.com",
            hubOrigin: "https://hub.example.com",
            fallbackServerUrl: "https://gate.example.com",
            verifiedGateCount: 1,
            slug: "oakwood");

        Assert.True(singleGateCustom.HideHubSlug);
        Assert.Equal("gate.example.com", singleGateCustom.CustomDomain);
        Assert.Equal("https://gate.example.com", singleGateCustom.CustomDomainWebUrl);
        Assert.Equal("https://gate.example.com/open-app", singleGateCustom.CustomDomainOpenAppUrl);
        Assert.Equal("https://hub.example.com", singleGateCustom.HubBaseOrigin);
        Assert.Null(singleGateCustom.HubSlugWebUrl);
        Assert.Null(singleGateCustom.HubSlugOpenAppUrl);

        // Verified custom domain + multi-gate -> keeps slug anchored to HubOrigin (NEVER custom domain)
        var multiGateCustom = BrandHelper.ResolveDirectSignInContext(
            customDomain: "gate.example.com",
            hubOrigin: "https://hub.example.com/",
            fallbackServerUrl: "https://gate.example.com",
            verifiedGateCount: 3,
            slug: "Oakwood-Estates");

        Assert.False(multiGateCustom.HideHubSlug);
        Assert.Equal("https://gate.example.com", multiGateCustom.CustomDomainWebUrl);
        Assert.Equal("https://gate.example.com/open-app", multiGateCustom.CustomDomainOpenAppUrl);
        Assert.Equal("https://hub.example.com", multiGateCustom.HubBaseOrigin);
        Assert.Equal("https://hub.example.com/?gate=oakwood-estates", multiGateCustom.HubSlugWebUrl);
        Assert.Equal("https://hub.example.com/open-app?gate=oakwood-estates", multiGateCustom.HubSlugOpenAppUrl);

        // Verified custom domain + multi-gate WITHOUT hubOrigin -> HubBaseOrigin must NOT fall back to custom domain
        var multiGateNoHubOrigin = BrandHelper.ResolveDirectSignInContext(
            customDomain: "gate.example.com",
            hubOrigin: null,
            fallbackServerUrl: "https://gate.example.com",
            verifiedGateCount: 2,
            slug: "oakwood");

        Assert.False(multiGateNoHubOrigin.HideHubSlug);
        Assert.Null(multiGateNoHubOrigin.HubBaseOrigin);
        Assert.Null(multiGateNoHubOrigin.HubSlugWebUrl);
        Assert.Null(multiGateNoHubOrigin.HubSlugOpenAppUrl);

        // No custom domain -> uses HubOrigin when present, else fallbackServerUrl
        var hubOnly = BrandHelper.ResolveDirectSignInContext(
            customDomain: null,
            hubOrigin: "https://hub.example.com",
            fallbackServerUrl: "https://alt.example.com",
            verifiedGateCount: 1,
            slug: "north-gate");

        Assert.False(hubOnly.HideHubSlug);
        Assert.Null(hubOnly.CustomDomainWebUrl);
        Assert.Null(hubOnly.CustomDomainOpenAppUrl);
        Assert.Equal("https://hub.example.com", hubOnly.HubBaseOrigin);
        Assert.Equal("https://hub.example.com/?gate=north-gate", hubOnly.HubSlugWebUrl);
        Assert.Equal("https://hub.example.com/open-app?gate=north-gate", hubOnly.HubSlugOpenAppUrl);

        var fallbackOnly = BrandHelper.ResolveDirectSignInContext(
            customDomain: "",
            hubOrigin: null,
            fallbackServerUrl: "https://fallback.example.com/",
            verifiedGateCount: 1,
            slug: "north-gate");

        Assert.Equal("https://fallback.example.com", fallbackOnly.HubBaseOrigin);
        Assert.Equal("https://fallback.example.com/?gate=north-gate", fallbackOnly.HubSlugWebUrl);

        // Invalid slug -> no slug links
        var invalidSlug = BrandHelper.ResolveDirectSignInContext(
            customDomain: null,
            hubOrigin: "https://hub.example.com",
            fallbackServerUrl: null,
            verifiedGateCount: 2,
            slug: "-bad slug!");

        Assert.Null(invalidSlug.HubSlugWebUrl);
        Assert.Null(invalidSlug.HubSlugOpenAppUrl);
    }


    [Fact]
    public void ConnTypeHelper_ListsAllModesWithLabels()
    {
        Assert.Equal(
            [ConnTypes.DksCellular, ConnTypes.DksDataIp, ConnTypes.DksVoip, ConnTypes.ImServerModem, ConnTypes.NetworkTcp, ConnTypes.Rs232, ConnTypes.SerialBridge, ConnTypes.LocalSerial],
            ConnTypeHelper.Options.Select(o => o.Value).ToArray());
        Assert.Equal("DKS Cellular", ConnTypeHelper.GetLabel(ConnTypes.DksCellular));
        Assert.Equal("DKS Data over IP", ConnTypeHelper.GetLabel(ConnTypes.DksDataIp));
        Assert.Equal("DKS VoIP Voice + Data", ConnTypeHelper.GetLabel(ConnTypes.DksVoip));
        Assert.Equal("IM Server Modem", ConnTypeHelper.GetLabel(ConnTypes.ImServerModem));
        Assert.Equal("Network (TCP)", ConnTypeHelper.GetLabel(ConnTypes.NetworkTcp));
        Assert.Equal("RS-232 Direct", ConnTypeHelper.GetLabel(ConnTypes.Rs232));
        Assert.Equal("Local RS-232 (Web Serial)", ConnTypeHelper.GetLabel(ConnTypes.LocalSerial));
        Assert.Equal("Local RS-232 (Web Serial)", ConnTypeHelper.Label(ConnTypes.LocalSerial));
        Assert.Empty(ConnTypeHelper.GetDescription(ConnTypes.DksCellular));
        Assert.NotEmpty(ConnTypeHelper.GetDescription(ConnTypes.ImServerModem));
        Assert.NotEmpty(ConnTypeHelper.GetDescription(ConnTypes.DksDataIp));
        Assert.NotEmpty(ConnTypeHelper.GetDescription(ConnTypes.LocalSerial));
    }

    [Fact]
    public void ConnTypeHelper_AvailableOptions_FollowTransportsAndKeepCurrentType()
    {
        static string[] Values(IReadOnlyList<ConnTypeOption> options) => options.Select(o => o.Value).ToArray();
        string[] soap = [ConnTypes.DksCellular, ConnTypes.DksDataIp, ConnTypes.DksVoip, ConnTypes.ImServerModem];

        Assert.Equal(soap, Values(ConnTypeHelper.GetAvailableOptions(null)));
        Assert.Equal(
            [.. soap, ConnTypes.NetworkTcp],
            Values(ConnTypeHelper.GetAvailableOptions(new TransportsInfo(networkEnabled: true, allowedPorts: [1040]))));
        Assert.Equal(
            [.. soap, ConnTypes.NetworkTcp, ConnTypes.Rs232],
            Values(ConnTypeHelper.GetAvailableOptions(new TransportsInfo(true, [1040], true))));
        Assert.Equal(
            [.. soap, ConnTypes.Rs232],
            Values(ConnTypeHelper.GetAvailableOptions(new TransportsInfo(), ConnTypes.Rs232)));

        var options = ConnTypeHelper.GetAvailableOptions(new TransportsInfo(serialEnabled: true));
        Assert.Equal(4, ConnTypeHelper.IndexOf(options, ConnTypes.Rs232));
        Assert.Equal(0, ConnTypeHelper.IndexOf(options, ConnTypes.NetworkTcp));

        Assert.Equal("Allowed ports: 1040, 2040", ConnTypeHelper.FormatAllowedPortsHint(new TransportsInfo(true, [1040, 2040])));
        Assert.Equal("Default port: 1040", ConnTypeHelper.FormatAllowedPortsHint(null));
    }

    [Theory]
    [InlineData(null, "dks_cellular", 0)]
    [InlineData("", "dks_cellular", 0)]
    [InlineData("bogus", "bogus", 0)]
    [InlineData(" IM_SERVER_MODEM ", "im_server_modem", 3)]
    [InlineData("dks_voip", "dks_voip", 2)]
    public void ConnTypeHelper_NormalizesBlankToCellularAndKeepsUnknownNames(string? input, string expected, int index)
    {
        Assert.Equal(expected, ConnTypeHelper.Normalize(input));
        Assert.Equal(index, ConnTypeHelper.IndexOf(input));
    }

    [Fact]
    public void ConnTypeHelper_LocalSerial_OnlyOfferedForCurrentConnection()
    {
        Assert.Equal(ConnTypes.LocalSerial, ConnTypeHelper.Normalize("local_serial"));
        Assert.Equal(ConnTypes.LocalSerial, ConnTypeHelper.Normalize(" LOCAL_SERIAL "));
        Assert.Equal(7, ConnTypeHelper.IndexOf(ConnTypes.LocalSerial));
        Assert.True(ConnTypeHelper.IsClient(ConnTypes.LocalSerial));
        Assert.False(ConnTypeHelper.IsDirect(ConnTypes.LocalSerial));

        var option = ConnTypeHelper.GetOption(ConnTypes.LocalSerial);
        Assert.NotNull(option);
        Assert.Equal(ConnTypes.LocalSerial, option.Value);
        Assert.Equal("Local RS-232 (Web Serial)", option.Label);

        // Add Gate never offers local_serial on Windows; Gate Login keeps it when it is the gate's current type (M5).
        var allServerTransports = new TransportsInfo(networkEnabled: true, allowedPorts: [1040], serialEnabled: true);
        Assert.DoesNotContain(ConnTypeHelper.GetAvailableOptions(allServerTransports), o => o.Value == ConnTypes.LocalSerial);
        var withCurrent = ConnTypeHelper.GetAvailableOptions(allServerTransports, ConnTypes.LocalSerial);
        Assert.Contains(withCurrent, o => o.Value == ConnTypes.LocalSerial);
        Assert.Equal(6, ConnTypeHelper.IndexOf(withCurrent, ConnTypes.LocalSerial));
    }

    [Fact]
    public void ConnTypeHelper_SerialBridge_IsOfferedOnlyWhenBridgeEnabledOrCurrent()
    {
        static string[] Values(IReadOnlyList<ConnTypeOption> options) => options.Select(o => o.Value).ToArray();

        Assert.DoesNotContain(ConnTypes.SerialBridge, Values(ConnTypeHelper.GetAvailableOptions(new TransportsInfo(true, [1040], true))));
        Assert.Contains(
            ConnTypes.SerialBridge,
            Values(ConnTypeHelper.GetAvailableOptions(new TransportsInfo { BridgeEnabled = true })));
        Assert.Contains(
            ConnTypes.SerialBridge,
            Values(ConnTypeHelper.GetAvailableOptions(new TransportsInfo(), ConnTypes.SerialBridge)));
        Assert.Equal("Serial Bridge", ConnTypeHelper.GetLabel(ConnTypes.SerialBridge));
        Assert.False(ConnTypeHelper.IsClient(ConnTypes.SerialBridge));
    }

    [Fact]
    public void ConnTypeHelper_UnknownType_IsPreservedAndNotKnown()
    {
        Assert.False(ConnTypeHelper.IsKnown("quantum_link"));
        Assert.Equal("quantum_link", ConnTypeHelper.Normalize(" quantum_link "));
        Assert.Equal("quantum_link", ConnTypeHelper.GetLabel("quantum_link"));
        Assert.Null(ConnTypeHelper.GetOption("quantum_link"));
        Assert.Null(ConnTypeHelper.GetOption(null));
        Assert.True(ConnTypeHelper.IsKnown(null));
        Assert.True(ConnTypeHelper.IsKnown(" SERIAL_BRIDGE "));
        Assert.Equal("Serial Bridge", ConnTypeHelper.GetLabel("SERIAL_BRIDGE"));
    }

    [Fact]
    public void ConnTypeHelper_BridgeFormatters()
    {
        Assert.Equal("ESP32-P4-ETH", ConnTypeHelper.FormatBoardVariant("p4-eth"));
        Assert.Equal("ESP32-P4-NANO-WIFI6-DB", ConnTypeHelper.FormatBoardVariant("p4-wifi6"));
        Assert.Equal("ESP32-P4-NANO", ConnTypeHelper.FormatBoardVariant("p4-nano"));
        Assert.Equal("p5", ConnTypeHelper.FormatBoardVariant(" p5 "));
        Assert.Equal("Unknown", ConnTypeHelper.FormatBoardVariant(null));
        Assert.Equal("ECDSA eFuse", ConnTypeHelper.FormatKeySource("ecdsa_efuse"));
        Assert.Equal("Software NVS", ConnTypeHelper.FormatKeySource("nvs_sw"));
        Assert.Equal("Unknown", ConnTypeHelper.FormatKeySource(""));
        Assert.Equal("AB12-CD34", CrockfordCodeHelper.FormatPartial("ab12 cd34 extra"));
        Assert.Equal("AB1", CrockfordCodeHelper.FormatPartial("a-b 1"));
        Assert.Equal(string.Empty, CrockfordCodeHelper.FormatPartial(null));
    }

    [Theory]
    [InlineData("1.2.4", "1.2.3", true)]
    [InlineData("v1.10.0", "1.9.9", true)]
    [InlineData("2.0.0-rc1", "1.99.99", true)]
    [InlineData("1.2.3", "1.2.3", false)]
    [InlineData("1.2.2", "1.2.3", false)]
    [InlineData("1.3", "1.2.9", true)]
    [InlineData("garbage", "1.0.0", false)]
    [InlineData("1.0.0", null, false)]
    public void ConnTypeHelper_IsNewerSemver(string? candidate, string? current, bool expected) =>
        Assert.Equal(expected, ConnTypeHelper.IsNewerSemver(candidate, current));

    [Fact]
    public void RelayHelper_TrackerBadgeRequiresServerTrackerCapability()
    {
        var tracker = new GateTrackerDto { Enabled = true, Tracker1 = true, Tracker2 = true };

        Assert.False(RelayHelper.IsTrackerCommandRelay(1, tracker, supportsTracker: false));
        Assert.True(RelayHelper.IsTrackerCommandRelay(1, tracker, supportsTracker: true));
        Assert.False(RelayHelper.IsTrackerCommandRelay(2, tracker with { Tracker2 = false }, supportsTracker: true));
    }

    [Fact]
    public void ConnTypeHelper_Series1812_FiltersAllowedTypesAndCopy()
    {
        var transports = new TransportsInfo(networkEnabled: true, serialEnabled: true) { BridgeEnabled = true };
        var allowed1812 = new[] { ConnTypes.DksCellular, ConnTypes.ImServerModem, ConnTypes.NetworkTcp, ConnTypes.Rs232, ConnTypes.LocalSerial };
        var options1812 = ConnTypeHelper.GetAvailableOptions(transports, allowedConnTypes: allowed1812);
        var values1812 = options1812.Select(o => o.Value).ToArray();

        Assert.Contains(ConnTypes.DksCellular, values1812);
        Assert.Contains(ConnTypes.ImServerModem, values1812);
        Assert.Contains(ConnTypes.NetworkTcp, values1812);
        Assert.Contains(ConnTypes.Rs232, values1812);
        Assert.DoesNotContain(ConnTypes.DksDataIp, values1812);
        Assert.DoesNotContain(ConnTypes.DksVoip, values1812);
        Assert.DoesNotContain(ConnTypes.SerialBridge, values1812);

        // Saved current type stays selectable even if not normally allowed.
        var withCurrent = ConnTypeHelper.GetAvailableOptions(transports, ConnTypes.DksDataIp, allowed1812);
        Assert.Contains(withCurrent, o => o.Value == ConnTypes.DksDataIp);

        Assert.Equal(
            ConnTypeHelper.Rs232Series1812LiveRelaysUnavailableNote,
            ConnTypeHelper.GetLiveRelaysUnavailableNote(ConnTypes.Rs232, SystemFamilies.Series1812));
        Assert.Equal(
            ConnTypeHelper.Rs232LiveRelaysUnavailableNote,
            ConnTypeHelper.GetLiveRelaysUnavailableNote(ConnTypes.Rs232, SystemFamilies.Series30));
        Assert.DoesNotContain("1812", ConnTypeHelper.GetLiveRelaysUnavailableNote(ConnTypes.Rs232), StringComparison.Ordinal);
        Assert.Equal(
            "Live relay control is not available on this gate.",
            ConnTypeHelper.GetLiveRelaysUnavailableNote(ConnTypes.Rs232, SystemFamilies.Series30, "boardRevision"));
        Assert.Contains("6 KB", ConnTypeHelper.GetFullImageSyncNote(SystemFamilies.Series1812));
        Assert.Contains("131 KB", ConnTypeHelper.GetFullImageSyncNote(SystemFamilies.Series30));
        Assert.Equal("Default port: 1500", ConnTypeHelper.FormatAllowedPortsHint(null, SystemFamilies.Series1812));
        Assert.Equal("Default port: 1040", ConnTypeHelper.FormatAllowedPortsHint(null));
    }

    [Fact]
    public void TransactionHelper_GetEmailSentBadgeText_ReturnsBadgeOnlyWhenTrue()
    {
        Assert.Equal("Email Sent", TransactionHelper.GetEmailSentBadgeText(new TransactionRowDto { EmailSent = true }));
        Assert.Null(TransactionHelper.GetEmailSentBadgeText(new TransactionRowDto { EmailSent = false }));
        Assert.Null(TransactionHelper.GetEmailSentBadgeText(new TransactionRowDto()));
        Assert.Null(TransactionHelper.GetEmailSentBadgeText(null));
    }

    [Fact]
    public void Series1812Helper_LimitsFirmwareAndRelayNamePatch()
    {
        Assert.Equal(15, Series1812Helper.RelayNameMaxLength(SystemFamilies.Series1812));
        Assert.Equal(24, Series1812Helper.RelayNameMaxLength(SystemFamilies.Series30));
        Assert.Equal(24, Series1812Helper.RelayNameMaxLength(null));

        Assert.Equal(1500, Series1812Helper.DefaultNetPort(SystemFamilies.Series1812));
        Assert.Equal(1040, Series1812Helper.DefaultNetPort(SystemFamilies.Series30));
        Assert.Equal(1040, Series1812Helper.DefaultNetPort(null));

        Assert.True(Series1812Helper.IsUnknownRelay("2"));
        Assert.False(Series1812Helper.IsUnknownRelay("0"));
        Assert.False(Series1812Helper.IsUnknownRelay("1"));
        Assert.False(Series1812Helper.IsUnknownRelay(null));

        var fw5 = new BoardInfoDto(1812, 5, "A");
        var setting = new GateSettingRowDto { Key = "smtpPort", MinFwRev = 6 };
        Assert.Equal("Requires firmware 6 or newer (board is on 5).", Series1812Helper.SettingFirmwareNotice(setting, fw5));
        Assert.Null(Series1812Helper.SettingFirmwareNotice(setting, new BoardInfoDto(1812, 6)));

        var prev = new Dictionary<string, string>
        {
            ["0"] = "Main Gate",
            ["1"] = "Side Door",
            ["2"] = "Old Name",
        };
        var next = new Dictionary<string, string>
        {
            ["0"] = "Main Gate",
            ["1"] = "Very Long Relay Name Here",
            ["2"] = "Relay 2",
        };
        var patch = Series1812Helper.ChangedRelayNameSettings(prev, next, maxRelays: 8);
        Assert.Equal(2, patch.Count);
        Assert.False(patch.ContainsKey("relay0Name"));
        Assert.Equal("Very Long Relay", patch["relay1Name"]);
        Assert.Equal(string.Empty, patch["relay2Name"]);
    }

    [Fact]
    public void ConnTypeHelper_Wave4ServerAllowedOptionsNotesDiffAndBauds()
    {
        var transports = new TransportsInfo { NetworkEnabled = true, SerialEnabled = true, BridgeEnabled = true };
        var s30 = ConnTypeHelper.GetAvailableOptions(transports, allowedConnTypes: [ConnTypes.DksCellular, ConnTypes.NetworkTcp]);
        Assert.Equal([ConnTypes.DksCellular, ConnTypes.NetworkTcp], s30.Select(o => o.Value));

        var s4e = ConnTypeHelper.GetAvailableOptions(transports, currentConnType: ConnTypes.ImServerModem, allowedConnTypes: [ConnTypes.Rs232]);
        Assert.Equal([ConnTypes.ImServerModem, ConnTypes.Rs232], s4e.Select(o => o.Value));

        var s1812 = ConnTypeHelper.GetAvailableOptions(transports, allowedConnTypes: [ConnTypes.DksCellular]);
        Assert.Equal([ConnTypes.DksCellular], s1812.Select(o => o.Value));

        Assert.Equal("Server override", ConnTypeHelper.GetLiveRelaysUnavailableNote(ConnTypes.Rs232, SystemFamilies.Series4e, "family", "B", "  Server override  "));
        Assert.Contains("revision B", ConnTypeHelper.GetLiveRelaysUnavailableNote(ConnTypes.DksCellular, SystemFamilies.Series30, "boardRevision", "B"));
        Assert.Equal("Live relay control is not available on this gate.", ConnTypeHelper.GetLiveRelaysUnavailableNote(ConnTypes.DksCellular, SystemFamilies.Series30, "boardRevision", null));
        Assert.Contains("Series 4E", ConnTypeHelper.GetLiveRelaysUnavailableNote(ConnTypes.DksCellular, SystemFamilies.Series4e, "family"));
        Assert.Contains("Series 1812", ConnTypeHelper.GetLiveRelaysUnavailableNote(ConnTypes.DksCellular, SystemFamilies.Series1812, "family"));

        var revNote = ConnTypeHelper.GetResidentBuzzUnavailableNote(new GateCapabilities { LiveRelaysReason = "boardRevision", SystemFamily = SystemFamilies.Series30 });
        Assert.Equal("Live relay control is not available on this gate.", revNote);
        Assert.DoesNotContain("Gate login", revNote, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Series 4E", ConnTypeHelper.GetResidentBuzzUnavailableNote(new GateCapabilities { LiveRelaysReason = "family", SystemFamily = SystemFamilies.Series4e }));
        Assert.Contains("connection type", ConnTypeHelper.GetResidentBuzzUnavailableNote(new GateCapabilities()));

        Assert.Contains("MemPLUS", ConnTypeHelper.FormatProfileMismatchNotice(SystemFamilies.Series4e, new ProfileCheckDto("mismatch")));
        Assert.Contains("board model", ConnTypeHelper.FormatProfileMismatchNotice(SystemFamilies.Series30, new ProfileCheckDto("mismatch")));
        Assert.Contains("board profile", ConnTypeHelper.FormatProfileMismatchNotice(SystemFamilies.Series1812, new ProfileCheckDto("mismatch")));
        Assert.Null(ConnTypeHelper.FormatProfileMismatchNotice(SystemFamilies.Series30, new ProfileCheckDto("ok")));
        Assert.Null(ConnTypeHelper.FormatProfileMismatchNotice(SystemFamilies.Series30, new ProfileCheckDto("unknown")));
        Assert.Null(ConnTypeHelper.FormatProfileMismatchNotice(SystemFamilies.Series30, null));

        Assert.Equal((null, null, null), ConnTypeHelper.BuildBoardProfileDiff("1835", "G", "Y", "1835", "G", "Y", supportsMemPlus: true));
        Assert.Equal(("", "", null), ConnTypeHelper.BuildBoardProfileDiff("1835", "G", null, "", "G", null, supportsMemPlus: false));
        Assert.Equal((null, null, null), ConnTypeHelper.BuildBoardProfileDiff("1815", null, "N", "1815", null, "Y", supportsMemPlus: false));
        Assert.Equal((null, null, "Y"), ConnTypeHelper.BuildBoardProfileDiff("1815", null, "N", "1815", null, "Y", supportsMemPlus: true));
        Assert.Equal((null, null, ""), ConnTypeHelper.BuildBoardProfileDiff("1815", null, "Y", "1815", null, "", supportsMemPlus: true));

        Assert.Equal([4800, 9600], ConnTypeHelper.NormalizeSerialBauds([4800, 9600]));
        Assert.Empty(ConnTypeHelper.NormalizeSerialBauds([]));
        Assert.Empty(ConnTypeHelper.NormalizeSerialBauds(null));
        Assert.Empty(ConnTypeHelper.NormalizeSerialBauds([0, -9600]));
        Assert.Equal([9600], ConnTypeHelper.NormalizeSerialBauds([0, 9600]));

        Assert.Equal(9600, ConnTypeHelper.ResolveSerialBaud([9600], null));
        Assert.Equal(9600, ConnTypeHelper.ResolveSerialBaud([9600], 19200));
        Assert.Equal(9600, ConnTypeHelper.ResolveSerialBaud([9600, 19200], 9600));
        Assert.Null(ConnTypeHelper.ResolveSerialBaud([], 9600));
        Assert.Null(ConnTypeHelper.ResolveSerialBaud([], null));
    }

    [Theory]
    [InlineData("http://localhost:3000", true)]
    [InlineData("http://127.0.0.1:8080", true)]
    [InlineData("http://[::1]:8080", true)]
    [InlineData("https://gate.example.test", true)]
    [InlineData("http://gate.example.test", false)]
    [InlineData("http://192.168.1.50", false)]
    public void ServerUrlHelper_TryParseServerUri_AllowsHttpOnlyOnLoopback(string raw, bool expected)
    {
        var ok = ServerUrlHelper.TryParseServerUri(raw, out var uri);
        Assert.Equal(expected, ok);
        Assert.Equal(expected, uri is not null);
    }

    [Fact]
    public void BoardFieldCodec_ValidateRelayEntryCodeRanges_CoversAllBranches()
    {
        var cleared = new Dictionary<string, string>
        {
            ["relay1EntryCodeRangeFrom"] = "",
            ["relay1EntryCodeRangeTo"] = "",
        };
        Assert.Empty(BoardFieldCodec.ValidateRelayEntryCodeRanges(cleared, new HashSet<int> { 1 }));

        var halfSet = new Dictionary<string, string>
        {
            ["relay1EntryCodeRangeFrom"] = "1000",
            ["relay1EntryCodeRangeTo"] = "",
        };
        Assert.True(BoardFieldCodec.ValidateRelayEntryCodeRanges(halfSet, new HashSet<int> { 1 }).ContainsKey(1));

        var nonFourDigit = new Dictionary<string, string>
        {
            ["relay1EntryCodeRangeFrom"] = "123",
            ["relay1EntryCodeRangeTo"] = "4567",
        };
        Assert.True(BoardFieldCodec.ValidateRelayEntryCodeRanges(nonFourDigit, new HashSet<int> { 1 }).ContainsKey(1));

        var inverted = new Dictionary<string, string>
        {
            ["relay1EntryCodeRangeFrom"] = "5000",
            ["relay1EntryCodeRangeTo"] = "4000",
        };
        Assert.Contains("after to", BoardFieldCodec.ValidateRelayEntryCodeRanges(inverted, new HashSet<int> { 1 })[1]);

        var overlapWithHiddenPeer = new Dictionary<string, string>
        {
            ["relay0EntryCodeRangeFrom"] = "1000",
            ["relay0EntryCodeRangeTo"] = "2000",
            ["relay1EntryCodeRangeFrom"] = "2000",
            ["relay1EntryCodeRangeTo"] = "3000",
        };
        var overlapErrors = BoardFieldCodec.ValidateRelayEntryCodeRanges(
            overlapWithHiddenPeer,
            touchedRelays: new HashSet<int> { 0, 1 },
            visibleRelays: new HashSet<int> { 1, 2 });
        Assert.False(overlapErrors.ContainsKey(0));
        Assert.Contains("overlaps relay 0", overlapErrors[1]);

        var untouchedInvalid = new Dictionary<string, string>
        {
            ["relay2EntryCodeRangeFrom"] = "bad",
            ["relay2EntryCodeRangeTo"] = "1000",
        };
        Assert.Empty(BoardFieldCodec.ValidateRelayEntryCodeRanges(untouchedInvalid, new HashSet<int> { 1 }));
    }

    [Fact]
    public void StaffGateViewModel_ExportTransactionsCsv_PreservesPortalEventTypeAndFallsBack()
    {
        var rows = new List<TransactionRowDto>
        {
            new() { Date = "2026-12-28", Time = "09:00:00", Source = "portal", EventType = "Alexa Open", Name = "Alice", Relay = "0" },
            new() { Date = "2026-12-28", Time = "09:01:00", Source = "portal", EventType = "   ", Name = "Bob", Relay = "0" },
            new() { Date = "2026-12-28", Time = "09:02:00", Source = "portal", EventType = "", Name = "Carol", Relay = "0" },
            new() { Date = "2026-12-28", Time = "09:03:00", Source = "PORTAL", EventType = null!, Name = "Dan", Relay = "0" },
        };

        var csv = StaffGateViewModel.ExportTransactionsCsv(rows);
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5, lines.Length);
        Assert.Contains(",Alexa Open,", lines[1]);
        Assert.Contains(",Portal Open,", lines[2]);
        Assert.Contains(",Portal Open,", lines[3]);
        Assert.Contains(",Portal Open,", lines[4]);
    }

    [Fact]
    public void AiClientFormatting_FormatRelaySummary_HandlesEmptySingleAndMultipleGates()
    {
        Assert.Equal(string.Empty, AiClientFormatting.FormatRelaySummary(null));
        Assert.Equal(string.Empty, AiClientFormatting.FormatRelaySummary([]));
        Assert.Equal(
            string.Empty,
            AiClientFormatting.FormatRelaySummary([new AiClientGateRelaysDto { Phone = "5550100", SiteName = "Main", Relays = [] }]));

        Assert.Equal(
            "Main Gate, Relay 1",
            AiClientFormatting.FormatRelaySummary(
            [
                new AiClientGateRelaysDto
                {
                    Phone = "5550100",
                    SiteName = "Main",
                    Relays =
                    [
                        new AiClientRelayItemDto { Relay = 0, Name = " Main Gate " },
                        new AiClientRelayItemDto { Relay = 1, Name = " " },
                    ],
                },
                new AiClientGateRelaysDto { Phone = "5550101", SiteName = "Empty", Relays = [] },
            ]));

        Assert.Equal(
            "North Entry: Front Gate · 5550102: Relay 0, Side Door",
            AiClientFormatting.FormatRelaySummary(
            [
                new AiClientGateRelaysDto
                {
                    Phone = "5550100",
                    SiteName = "North Entry",
                    Relays = [new AiClientRelayItemDto { Relay = 0, Name = "Front Gate" }],
                },
                new AiClientGateRelaysDto
                {
                    Phone = "5550102",
                    SiteName = " ",
                    Relays =
                    [
                        new AiClientRelayItemDto { Relay = 0, Name = string.Empty },
                        new AiClientRelayItemDto { Relay = 1, Name = "Side Door" },
                    ],
                },
            ]));
    }
}
