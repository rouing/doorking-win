using System.Text.Json;
using Doorking.Core.Bridge;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class BridgeAdminHelpersTests
{
    [Theory]
    [InlineData("\"10c4\"", "\"ea60\"", UsbRadioKind.ShL1a)]
    [InlineData("\"1a86\"", "\"55d3\"", UsbRadioKind.Waveshare)]
    public void DetectUsbRadioKind_MatchesLowercaseStringWireIds(string vid, string pid, UsbRadioKind expected)
    {
        var serial = JsonSerializer.Deserialize(
            $$"""{"ready":true,"usbVid":{{vid}},"usbPid":{{pid}}}""", DoorkingJsonContext.Default.BridgeSerialStatus)!;
        Assert.Equal(expected, BridgeAdminHelpers.DetectUsbRadioKind(serial));
    }

    [Fact]
    public void DetectUsbRadioKind_RequiresReadyAndKnownIds()
    {
        Assert.Null(BridgeAdminHelpers.DetectUsbRadioKind(
            new BridgeSerialStatus { Ready = false, UsbVid = "10c4", UsbPid = "ea60" }));
        Assert.Null(BridgeAdminHelpers.DetectUsbRadioKind(
            new BridgeSerialStatus { Ready = true, UsbVid = "1234", UsbPid = "5678" }));
        Assert.Null(BridgeAdminHelpers.DetectUsbRadioKind(null));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("192.0.2.1", null)]
    [InlineData("192.0.2.256", "Enter a valid IPv4 gateway.")]
    public void ValidateProvisioningConfig_StaticGatewayIsOptional(string? gateway, string? expectedError) =>
        Assert.Equal(expectedError, BridgeAdminHelpers.ValidateProvisioningConfig(new BridgeConfigureRequest
        {
            EthUseStatic = true,
            EthIp = "192.0.2.10",
            EthNetmask = "255.255.255.0",
            EthGateway = gateway,
        }));

    [Fact]
    public void E220BandFrequencyAndPowerCalculations_MatchFirmware()
    {
        var band915 = BridgeAdminHelpers.GetE220BandInfo(11, 915000);
        Assert.Equal("915 MHz", band915.Label);
        Assert.Equal(81, band915.MaxChannel);
        Assert.Equal(1000, band915.StepKhz);

        var band230 = BridgeAdminHelpers.GetE220BandInfo(230, 230000);
        Assert.Equal("230 MHz", band230.Label);
        Assert.Equal(64, band230.MaxChannel);
        Assert.Equal(250, band230.StepKhz);

        var band433 = BridgeAdminHelpers.GetE220BandInfo(0, 433000);
        Assert.Equal("433/470 MHz", band433.Label);
        Assert.Equal(83, band433.MaxChannel);
        Assert.Equal(1000, band433.StepKhz);

        var cfg = new BridgeE220Config { BandCode = 11, Channel = 10, FreqKhz = 910125 };
        Assert.Equal(923125, BridgeAdminHelpers.ComputeE220FreqKhz(cfg, 23));

        Assert.Equal([30, 27, 24, 21], BridgeAdminHelpers.GetE220PowerOptions(30));
        Assert.Equal([22, 17, 13, 10], BridgeAdminHelpers.GetE220PowerOptions(22));
    }

    [Fact]
    public void E220PresetValidationAndBlankKeyPreservation_WorkAsSpecified()
    {
        var original = new BridgeE220WriteRequest
        {
            Address = 1234,
            BaudIdx = 3,
            ParityIdx = 1,
            AirRateIdx = 2,
            PacketSizeIdx = 2,
            ChannelRssi = true,
            PowerIdx = 2,
            Channel = 18,
            RssiByte = true,
            FixedMode = true,
            Lbt = true,
            WorTx = true,
            WorCycleIdx = 4,
            Key = 999,
        };

        Assert.False(BridgeAdminHelpers.MatchesDoorKingE220Preset(original));
        var applied = BridgeAdminHelpers.ApplyDoorKingE220Preset(original);
        Assert.True(BridgeAdminHelpers.MatchesDoorKingE220Preset(applied));
        Assert.Equal(1234, applied.Address);
        Assert.Equal(18, applied.Channel);
        Assert.True(applied.Lbt);
        Assert.True(applied.WorTx);
        Assert.Equal(4, applied.WorCycleIdx);
        Assert.Equal(999, applied.Key);

        Assert.Null(BridgeAdminHelpers.BuildE220WriteRequest(applied, "").Key);
        Assert.Null(BridgeAdminHelpers.BuildE220WriteRequest(applied, "   ").Key);
        Assert.Equal(0, BridgeAdminHelpers.BuildE220WriteRequest(applied, "0").Key);
        Assert.Equal(4242, BridgeAdminHelpers.BuildE220WriteRequest(applied, "4242").Key);

        Assert.Empty(BridgeAdminHelpers.ValidateE220Draft(applied, 81, ""));
        var invalid = applied with { Address = 70000, Channel = 90 };
        var errs = BridgeAdminHelpers.ValidateE220Draft(invalid, 81, "abc");
        Assert.True(errs.ContainsKey("address"));
        Assert.True(errs.ContainsKey("channel"));
        Assert.True(errs.ContainsKey("key"));

        Assert.True(BridgeAdminHelpers.IsE220NoReply("e220_no_reply"));
        Assert.True(BridgeAdminHelpers.IsE220NoReply(new BridgeLanException("e220_no_reply")));
        Assert.False(BridgeAdminHelpers.IsE220NoReply("other_error"));
    }

    [Fact]
    public void ValidateConfigDraft_EnforcesFirmwareBounds()
    {
        var valid = new BridgeAdminConfig
        {
            Hostname = "gate-bridge-1",
            ServerHost = "bridge.example.test",
            NetMode = "static",
            Ip = "192.168.1.50",
            Mask = "255.255.255.0",
            Gw = "192.168.1.1",
            Dns = "1.1.1.1",
            MdnsEnabled = true,
            MdnsHostname = "",
            DnsPrimary = "1.1.1.1",
            DnsBackup = "8.8.8.8",
            EthPhyMode = 0,
            WatchdogEnabled = true,
            WatchdogTimeoutS = 300,
            NtpEnabled = true,
            NtpServer = "pool.ntp.org",
            Timezone = "PST8PDT,M3.2.0,M11.1.0",
            SyslogEnabled = true,
            SyslogHost = "192.168.1.10",
            SyslogPort = 514,
        };
        Assert.Empty(BridgeAdminHelpers.ValidateConfigDraft(valid));

        var invalid = valid with
        {
            Hostname = "Bad_Host",
            ServerHost = "https://bridge.example.test",
            Ip = "192.168.01.50",
            Mask = "",
            MdnsHostname = "-bad-mdns",
            DnsPrimary = "",
            DnsBackup = "8.8.8.8",
            EthPhyMode = 9,
            WatchdogTimeoutS = 60,
            NtpServer = ".bad.",
            Timezone = "bad tz",
            SyslogHost = "",
            SyslogPort = 70000,
        };
        var errors = BridgeAdminHelpers.ValidateConfigDraft(invalid);
        Assert.True(errors.ContainsKey("hostname"));
        Assert.True(errors.ContainsKey("serverHost"));
        Assert.True(errors.ContainsKey("ip"));
        Assert.True(errors.ContainsKey("mask"));
        Assert.True(errors.ContainsKey("mdnsHostname"));
        Assert.True(errors.ContainsKey("dnsBackup"));
        Assert.True(errors.ContainsKey("ethPhyMode"));
        Assert.True(errors.ContainsKey("watchdogTimeoutS"));
        Assert.True(errors.ContainsKey("ntpServer"));
        Assert.True(errors.ContainsKey("timezone"));
        Assert.True(errors.ContainsKey("syslogHost"));
        Assert.True(errors.ContainsKey("syslogPort"));
    }

    [Fact]
    public void BridgeServerHost_EnforcesDc1HostAndAuthorityLimitsBeforeStrippingDot()
    {
        var maxHost = $"{new string('a', 63)}.{new string('b', 63)}";
        Assert.True(BridgeAdminHelpers.IsValidBridgeServerHost(maxHost));
        Assert.True(BridgeAdminHelpers.IsValidBridgeServerHost($"{maxHost}:443"));
        Assert.False(BridgeAdminHelpers.IsValidBridgeServerHost($"{maxHost}."));
        Assert.False(BridgeAdminHelpers.IsValidBridgeServerHost($"{maxHost}.:443"));
        Assert.True(BridgeAdminHelpers.IsValidBridgeServerHost("Bridge.Example.Test.:443"));
        Assert.False(BridgeAdminHelpers.IsValidBridgeServerHost("bridge.example.test:0443"));
        Assert.False(BridgeAdminHelpers.IsValidBridgeServerHost("bridge.example.test:80"));
        Assert.False(BridgeAdminHelpers.IsValidBridgeServerHost("bridge.example.test/path"));
        Assert.False(BridgeAdminHelpers.IsValidBridgeServerHost("bridge..example.test"));
        Assert.False(BridgeAdminHelpers.IsValidBridgeServerHost("brídge.example.test"));
        Assert.True(BridgeAdminHelpers.IsValidBridgeServerHost("  bridge.example.test  "));
    }

    [Fact]
    public void BuildConfigDiff_TrimsAndComparesServerHostCaseInsensitively()
    {
        var current = new BridgeAdminConfig { ServerHost = "Bridge.Example.Test" };
        Assert.Null(BridgeAdminHelpers.BuildConfigDiff(current, current with { ServerHost = "bridge.example.test" }).ServerHost);
        Assert.Null(BridgeAdminHelpers.BuildConfigDiff(current, current with { ServerHost = "  BRIDGE.example.test  " }).ServerHost);
        Assert.Null(BridgeAdminHelpers.BuildConfigDiff(current, current with { ServerHost = "  Bridge.Example.Test.:443  " }).ServerHost);
        Assert.Equal("new.example.test", BridgeAdminHelpers.BuildConfigDiff(
            current, current with { ServerHost = "  New.Example.Test:443 " }).ServerHost);
    }

    [Fact]
    public void BuildConfigDiff_ServerHostWithPort443_NtpOnlyEditDoesNotEmitServerHost()
    {
        var current = new BridgeAdminConfig
        {
            ServerHost = "bridge.example.test:443",
            NtpEnabled = false,
            NtpServer = "pool.ntp.org",
        };
        var draft = current with
        {
            ServerHost = current.ServerHost,
            NtpEnabled = true,
            NtpServer = "time.example.test",
        };

        var diff = BridgeAdminHelpers.BuildConfigDiff(current, draft);

        Assert.Null(diff.ServerHost);
        Assert.True(diff.NtpEnabled);
        Assert.Equal("time.example.test", diff.NtpServer);
    }

    [Fact]
    public void StandaloneRtcAndLogTagValidators_EnforceBounds()
    {
        Assert.Null(BridgeAdminHelpers.ValidateRtcEpoch(1_700_000_000L));
        Assert.Null(BridgeAdminHelpers.ValidateRtcEpoch(4_102_444_800L));
        Assert.NotNull(BridgeAdminHelpers.ValidateRtcEpoch(1_699_999_999L));
        Assert.NotNull(BridgeAdminHelpers.ValidateRtcEpoch(4_102_444_801L));

        Assert.Null(BridgeAdminHelpers.ValidateLogLevelTag("*"));
        Assert.Null(BridgeAdminHelpers.ValidateLogLevelTag(new string('a', 31)));
        Assert.NotNull(BridgeAdminHelpers.ValidateLogLevelTag(""));
        Assert.NotNull(BridgeAdminHelpers.ValidateLogLevelTag(new string('a', 32)));
        Assert.NotNull(BridgeAdminHelpers.ValidateLogLevelTag("bad\u0001tag"));
    }

    [Fact]
    public void BuildConfigDiff_AlwaysIncludesIpAndMaskOnSwitchToStaticAndDetectsRestart()
    {
        var current = new BridgeAdminConfig
        {
            Hostname = "bridge-1",
            NetMode = "dhcp",
            Ip = "192.168.1.50",
            Mask = "255.255.255.0",
            Gw = "",
            Dns = "",
            ServerHost = "bridge.example.test",
            WifiSsid = "IgnoredWifi",
            WifiPassSet = true,
            WatchdogEnabled = false,
            WatchdogTimeoutS = 300,
        };

        // Switch to static keeping same Ip/Mask: diff MUST still include ip and mask!
        var switchStatic = current with { NetMode = "static" };
        var diffStatic = BridgeAdminHelpers.BuildConfigDiff(current, switchStatic);
        Assert.Equal("static", diffStatic.NetMode);
        Assert.Equal("192.168.1.50", diffStatic.Ip);
        Assert.Equal("255.255.255.0", diffStatic.Mask);
        Assert.True(BridgeAdminHelpers.ConfigDiffNeedsRestart(diffStatic));

        // Live-apply field only -> ConfigDiffNeedsRestart is false
        var liveApply = current with { WatchdogEnabled = true, WatchdogTimeoutS = 600 };
        var diffLive = BridgeAdminHelpers.BuildConfigDiff(current, liveApply);
        Assert.False(BridgeAdminHelpers.IsConfigDiffEmpty(diffLive));
        Assert.False(BridgeAdminHelpers.ConfigDiffNeedsRestart(diffLive));
        Assert.True(diffLive.WatchdogEnabled);
        Assert.Equal(600, diffLive.WatchdogTimeoutS);

        // No-op diff
        Assert.True(BridgeAdminHelpers.IsConfigDiffEmpty(BridgeAdminHelpers.BuildConfigDiff(current, current with { })));

        // Clearing gw/dns while already static emits empty strings
        var staticWithGwDns = current with { NetMode = "static", Gw = "192.168.1.1", Dns = "192.168.1.1" };
        var clearedWhileStatic = BridgeAdminHelpers.BuildConfigDiff(
            staticWithGwDns,
            staticWithGwDns with { Gw = "", Dns = "" });
        Assert.Equal("", clearedWhileStatic.Gw);
        Assert.Equal("", clearedWhileStatic.Dns);

        // Clearing previously stored gw/dns during DHCP -> static also emits empty strings
        var dhcpWithStoredGwDns = current with { NetMode = "dhcp", Gw = "192.168.1.1", Dns = "8.8.8.8" };
        var clearedOnSwitch = BridgeAdminHelpers.BuildConfigDiff(
            dhcpWithStoredGwDns,
            dhcpWithStoredGwDns with { NetMode = "static", Gw = "", Dns = "" });
        Assert.Equal("static", clearedOnSwitch.NetMode);
        Assert.Equal("", clearedOnSwitch.Gw);
        Assert.Equal("", clearedOnSwitch.Dns);
    }

    [Theory]
    [InlineData("abcd1234", "ABCD-1234")]
    [InlineData(" ab12-cd34 ", "AB12-CD34")]
    [InlineData("ABCD1234EF", null)]
    [InlineData("ABCDI234", null)]
    [InlineData("ABCDL234", null)]
    [InlineData("ABCDO234", null)]
    [InlineData("ABCDU234", null)]
    [InlineData("short", null)]
    [InlineData("bad!code", null)]
    [InlineData(null, null)]
    public void NormalizeConsoleAuthCode_NormalizesOrRejects(string? input, string? expected) =>
        Assert.Equal(expected, CrockfordCodeHelper.Normalize(input));

    [Fact]
    public void BuildRadioSettingsDiff_OmitsUnchangedAndFlagsOverEightFields()
    {
        var current = new BridgeRadioSettings
        {
            Sf = 7,
            Bw = 0,
            Cr = 1,
            Pwr = 20,
            NetId = 1,
            TxCh = 10,
            RxCh = 10,
            Addr = 1,
            Lbt = 0,
            Key = 0,
        };
        var twoChanged = new BridgeRadioSettings
        {
            Sf = 9,
            Bw = 0,
            Cr = 1,
            Pwr = 22,
            NetId = 1,
            TxCh = 10,
            RxCh = 10,
            Addr = 1,
            Lbt = 0,
            Key = 0,
        };
        var diff = BridgeAdminHelpers.BuildRadioSettingsDiff(current, twoChanged);
        Assert.Equal(2, diff.Count);
        Assert.False(diff.TooMany);
        Assert.Equal(9, diff.Diff.Sf);
        Assert.Equal(22, diff.Diff.Pwr);
        Assert.Null(diff.Diff.Bw);
        Assert.Null(diff.Diff.Key);

        var nineChanged = new BridgeRadioSettings
        {
            Sf = 8,
            Bw = 1,
            Cr = 2,
            Pwr = 21,
            NetId = 2,
            TxCh = 11,
            RxCh = 11,
            Addr = 2,
            Lbt = 1,
            Key = 0,
        };
        var over = BridgeAdminHelpers.BuildRadioSettingsDiff(current, nineChanged);
        Assert.Equal(9, over.Count);
        Assert.True(over.TooMany);
    }

    [Theory]
    [InlineData("AT+NETID=255", true, null)]
    [InlineData("AT+NETID=256", false, "NETID must be from 0 to 255.")]
    [InlineData("AT+TXCH=81", true, null)]
    [InlineData("AT+TXCH=82", false, "TXCH must be from 0 to 81.")]
    [InlineData("AT+RXCH=81", true, null)]
    [InlineData("AT+RXCH=82", false, "RXCH must be from 0 to 81.")]
    [InlineData("AT+KEY=0", true, null)]
    [InlineData("AT+KEY=1", false, "KEY must be 0.")]
    [InlineData("AT+KEY=00", false, "KEY must be 0.")]
    [InlineData("AT+NETID=01", false, "NETID must be from 0 to 255.")]
    [InlineData("AT+COMM=\"8N1\"", true, null)]
    [InlineData("AT+COMM=8N1", false, "AT+COMM only allows \"8N1\".")]
    [InlineData("REBOOT", false, "AT+REBOOT resets the stick and is not allowed.")]
    [InlineData("AT+REBOOT", false, "AT+REBOOT resets the stick and is not allowed.")]
    [InlineData("AT+REBOOT=1", false, "AT+REBOOT resets the stick and is not allowed.")]
    [InlineData("PORT", false, "AT+PORT switches the stick interface and is not allowed.")]
    [InlineData("AT+PORT=1", false, "AT+PORT switches the stick interface and is not allowed.")]
    public void ValidateRc9AtCommand_EnforcesRc9BoundsStrictDecimalsAndRefusals(
        string command,
        bool expectedValid,
        string? expectedReason)
    {
        var result = BridgeAdminHelpers.ValidateRc9AtCommand(command);
        if (expectedValid)
        {
            Assert.IsType<Rc9CommandValidation.Valid>(result);
        }
        else
        {
            var invalid = Assert.IsType<Rc9CommandValidation.Invalid>(result);
            Assert.Equal(expectedReason, invalid.Reason);
        }
    }

    [Fact]
    public void RadioFieldSpecs_MatchRc9Bounds()
    {
        var specs = BridgeAdminHelpers.RadioFieldSpecs.ToDictionary(s => s.AtName);
        Assert.Equal((0, 255), (specs["NETID"].Min, specs["NETID"].Max));
        Assert.Equal((0, 81), (specs["TXCH"].Min, specs["TXCH"].Max));
        Assert.Equal((0, 81), (specs["RXCH"].Min, specs["RXCH"].Max));
        Assert.Equal((0, 0), (specs["KEY"].Min, specs["KEY"].Max));
    }

    [Fact]
    public void ValidateRc9AtCommands_EnforcesBatchSizeTimeBudgetAndPerLineErrors()
    {
        var empty = BridgeAdminHelpers.ValidateRc9AtCommands(["  ", ""]);
        Assert.False(empty.Valid);
        Assert.NotNull(empty.ListError);

        var nine = Enumerable.Repeat("AT+SF?", 9).ToArray();
        var tooMany = BridgeAdminHelpers.ValidateRc9AtCommands(nine);
        Assert.False(tooMany.Valid);
        Assert.NotNull(tooMany.ListError);

        var eightStd = Enumerable.Repeat("AT+SF?", 8).ToArray();
        Assert.True(BridgeAdminHelpers.ValidateRc9AtCommands(eightStd).Valid);

        var fiveSlow = Enumerable.Repeat("AT+VER", 5).ToArray();
        Assert.True(BridgeAdminHelpers.ValidateRc9AtCommands(fiveSlow).Valid);

        var sixSlow = Enumerable.Repeat("AT+VER", 6).ToArray();
        var sixSlowResult = BridgeAdminHelpers.ValidateRc9AtCommands(sixSlow);
        Assert.False(sixSlowResult.Valid);
        Assert.Null(sixSlowResult.ListError);
        Assert.Contains(5, sixSlowResult.Errors.Keys);

        var fiveSlowOneStd = Enumerable.Repeat("AT+HELP", 5).Append("AT+SF?").ToArray();
        var fiveSlowOneStdResult = BridgeAdminHelpers.ValidateRc9AtCommands(fiveSlowOneStd);
        Assert.False(fiveSlowOneStdResult.Valid);
        Assert.Null(fiveSlowOneStdResult.ListError);
        Assert.Contains(5, fiveSlowOneStdResult.Errors.Keys);

        var fourSlowTwoStd = Enumerable.Repeat("AT+VER", 4).Concat(["AT+SF?", "AT+BW?"]).ToArray();
        Assert.True(BridgeAdminHelpers.ValidateRc9AtCommands(fourSlowTwoStd).Valid);

        var fourSlowThreeStd = Enumerable.Repeat("AT+VER", 4).Concat(["AT+SF?", "AT+BW?", "AT+CR?"]).ToArray();
        var fourSlowThreeStdResult = BridgeAdminHelpers.ValidateRc9AtCommands(fourSlowThreeStd);
        Assert.False(fourSlowThreeStdResult.Valid);
        Assert.Null(fourSlowThreeStdResult.ListError);
        Assert.Contains(6, fourSlowThreeStdResult.Errors.Keys);

        var ok = BridgeAdminHelpers.ValidateRc9AtCommands(["at+sf?", "AT+VER"]);
        Assert.True(ok.Valid);
        Assert.Equal(["AT+SF?", "AT+VER"], ok.Commands);
    }

    [Fact]
    public async Task BridgeAdminLockRegistry_SerializesPerBridgeAndRespectsCancellation()
    {
        using var registry = new BridgeAdminLockRegistry();
        var events = new List<string>();
        var gate1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var op1 = registry.WithLockAsync("b1", async _ =>
        {
            lock (events) { events.Add("b1-1:start"); }
            gate1.TrySetResult();
            await gate2.Task;
            lock (events) { events.Add("b1-1:end"); }
            return true;
        });

        await gate1.Task;

        // Second op on same bridgeId must wait; op on different bridgeId b2 runs immediately.
        var op2 = registry.WithLockAsync("b1", _ =>
        {
            lock (events) { events.Add("b1-2:run"); }
            return Task.FromResult(true);
        });

        await registry.WithLockAsync("b2", _ =>
        {
            lock (events) { events.Add("b2:run"); }
            return Task.FromResult(true);
        });

        // Cancelled waiter throws OperationCanceledException without waiting for gate2.
        using var cts = new CancellationTokenSource();
        var cancelledWait = registry.WithLockAsync("b1", _ => Task.FromResult(true), cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelledWait);

        gate2.SetResult();
        await Task.WhenAll(op1, op2);

        Assert.Equal(["b1-1:start", "b2:run", "b1-1:end", "b1-2:run"], events);
    }
}
