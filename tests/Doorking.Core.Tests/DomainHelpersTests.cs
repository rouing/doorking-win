using System.Globalization;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class DomainHelpersTests
{
    [Theory]
    [InlineData("0000", true)]
    [InlineData("1111", true)]
    [InlineData("1234", true)]
    [InlineData("4321", true)]
    [InlineData("1122", true)]
    [InlineData("1212", true)]
    [InlineData("1221", true)]
    [InlineData("2025", true)]
    [InlineData("2580", true)]
    [InlineData("0001", true)]
    [InlineData("123", true)]
    [InlineData("abcd", true)]
    [InlineData("", true)]
    [InlineData("4829", false)]
    [InlineData("7391", false)]
    [InlineData("5094", false)]
    public void EntryCodeHelper_ClassifiesWeakAndStrongCodes(string code, bool expectedWeak)
    {
        Assert.Equal(expectedWeak, EntryCodeHelper.IsWeakEntryCode(code));
    }

    [Fact]
    public void EntryCodeHelper_GenerateSafeEntryCode_AvoidsWeakAndExistingCodes()
    {
        var existing = new HashSet<string>(["4829", "7391", "101", "0102"]);
        for (var i = 0; i < 100; i++)
        {
            var generated = EntryCodeHelper.GenerateSafeEntryCode(existing);
            Assert.Equal(4, generated.Length);
            Assert.False(EntryCodeHelper.IsWeakEntryCode(generated));
            Assert.DoesNotContain(generated, existing);
            Assert.NotEqual("0101", generated);
            existing.Add(generated);
        }
    }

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
}
