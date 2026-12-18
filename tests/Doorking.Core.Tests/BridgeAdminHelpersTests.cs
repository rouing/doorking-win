using Doorking.Core.Bridge;
using Doorking.Core.Models;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class BridgeAdminHelpersTests
{
    [Fact]
    public void DetectUsbRadioKind_NormalizesHexPrefixDecimalAndReadyState()
    {
        Assert.Equal(UsbRadioKind.ShL1a, BridgeAdminHelpers.DetectUsbRadioKind(
            new BridgeSerialStatus { Ready = true, UsbVid = "10c4", UsbPid = "ea60" }));
        Assert.Equal(UsbRadioKind.ShL1a, BridgeAdminHelpers.DetectUsbRadioKind(
            new BridgeSerialStatus { Ready = true, UsbVid = "0x10C4", UsbPid = "0xEA60" }));
        Assert.Equal(UsbRadioKind.ShL1a, BridgeAdminHelpers.DetectUsbRadioKind(
            new BridgeSerialStatus { Ready = true, UsbVid = "4292", UsbPid = "60000" }));
        Assert.Equal(UsbRadioKind.ShL1a, BridgeAdminHelpers.DetectUsbRadioKind(true, 0x10c4, 0xea60));

        Assert.Equal(UsbRadioKind.Waveshare, BridgeAdminHelpers.DetectUsbRadioKind(
            new BridgeSerialStatus { Ready = true, UsbVid = "1a86", UsbPid = "55d3" }));
        Assert.Equal(UsbRadioKind.Waveshare, BridgeAdminHelpers.DetectUsbRadioKind(
            new BridgeSerialStatus { Ready = true, UsbVid = "6790", UsbPid = "21971" }));

        Assert.Null(BridgeAdminHelpers.DetectUsbRadioKind(
            new BridgeSerialStatus { Ready = false, UsbVid = "10c4", UsbPid = "ea60" }));
        Assert.Null(BridgeAdminHelpers.DetectUsbRadioKind(
            new BridgeSerialStatus { Ready = true, UsbVid = "1234", UsbPid = "5678" }));
        Assert.Null(BridgeAdminHelpers.DetectUsbRadioKind(null));
    }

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
            ServerUrl = "wss://bridge.example.test/api/bridge/v1",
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
            ServerUrl = "https://not-wss.example.test",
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
        Assert.True(errors.ContainsKey("serverUrl"));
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
            ServerUrl = "wss://bridge.example.test/api/bridge/v1",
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
    }

    [Theory]
    [InlineData("abcd1234", "ABCD-1234")]
    [InlineData(" ab12-cd34 ", "AB12-CD34")]
    [InlineData("ABCD1234EF", "ABCD1234EF")]
    [InlineData("short", null)]
    [InlineData("bad!code", null)]
    [InlineData(null, null)]
    public void NormalizeConsoleAuthCode_NormalizesOrRejects(string? input, string? expected) =>
        Assert.Equal(expected, BridgeAdminHelpers.NormalizeConsoleAuthCode(input));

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
        });

        await gate1.Task;

        // Second op on same bridgeId must wait; op on different bridgeId b2 runs immediately.
        var op2 = registry.WithLockAsync("b1", _ =>
        {
            lock (events) { events.Add("b1-2:run"); }
            return Task.CompletedTask;
        });

        await registry.WithLockAsync("b2", _ =>
        {
            lock (events) { events.Add("b2:run"); }
            return Task.CompletedTask;
        });

        // Cancelled waiter throws OperationCanceledException without waiting for gate2.
        using var cts = new CancellationTokenSource();
        var cancelledWait = registry.WithLockAsync("b1", _ => Task.CompletedTask, cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelledWait);

        gate2.SetResult();
        await Task.WhenAll(op1, op2);

        Assert.Equal(["b1-1:start", "b2:run", "b1-1:end", "b1-2:run"], events);
    }
}
