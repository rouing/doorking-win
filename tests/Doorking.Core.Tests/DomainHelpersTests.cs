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
}
