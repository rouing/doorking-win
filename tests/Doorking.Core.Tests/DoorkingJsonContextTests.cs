using System.Text.Json;
using Doorking.Core.Models;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class DoorkingJsonContextTests
{
    [Fact]
    public void Wave14Dtos_SerializeAndDeserializeViaSourceGenContext()
    {
        var status = JsonSerializer.Deserialize(
            """
            {
              "firmware":"1.20.1","idf":"v6.1.1","boardVariant":"p4-wifi6","chipRev":"v3.2","keySource":"ecdsa_efuse",
              "features":["admin","device_admin","e220_config","ble","wifi"],"flashEncryptionEnabled":true,"nvsEncrypted":true,
              "uptimeS":42,"resetReason":"power_on","bleActive":true,
              "heap":{"internalFree":100,"internalMinFree":90,"psramFree":200},
              "network":{"link":"wifi","ethLinkUp":false,"ipv4Mode":"dhcp","ipv4":"192.168.1.50","gateway":"192.168.1.1","dns":"1.1.1.1","wifiSsid":"SiteWifi","wifiRssi":-55},
              "server":{"host":"bridge.example.test","state":"connected"},
              "serial":{"ready":true,"baud":19200,"usbVid":"10c4","usbPid":"ea60","rxBytes":10,"txBytes":20,"dropped":0},
              "radio":{"state":"ok","profileVerified":true,"lastResult":null},
              "config":{"configured":true,"linked":true,"lastChange":"committed"},
              "clock":{"floorSet":true,"lastServerTimeAt":1767225600000}
            }
            """,
            DoorkingJsonContext.Default.BridgeAdminStatus)!;
        Assert.True(status.BleActive);
        Assert.Equal("10c4", status.Serial.UsbVid);
        Assert.Equal("ea60", status.Serial.UsbPid);

        var pending = JsonSerializer.Deserialize(
            """{"deviceId":"0123456789abcdef","ready":true,"alreadyRegistered":false,"boardVariant":"p4-eth","firmware":"1.20.1"}""",
            DoorkingJsonContext.Default.PendingBridgeStatus)!;
        Assert.True(pending.Ready);
        Assert.Equal("p4-eth", pending.BoardVariant);

        var cfg = JsonSerializer.Deserialize(
            """{"hostname":"gate-1","netMode":"static","ip":"10.0.0.5","mask":"255.255.255.0","gw":"10.0.0.1","dns":"1.1.1.1","serverHost":"b.example.test","configured":true,"mdnsEnabled":true,"mdnsHostname":"","dnsPrimary":"1.1.1.1","dnsBackup":"8.8.8.8","ethPhyMode":1,"watchdogEnabled":true,"watchdogTimeoutS":300,"ntpEnabled":true,"ntpServer":"pool.ntp.org","timezone":"UTC0","syslogEnabled":true,"syslogHost":"10.0.0.2","syslogPort":514}""",
            DoorkingJsonContext.Default.BridgeAdminConfig)!;
        Assert.Equal(514, cfg.SyslogPort);
        Assert.Equal("", cfg.MdnsHostname);

        var updateJson = JsonSerializer.Serialize(
            new BridgeAdminConfigUpdate { Hostname = "gate-2", MdnsHostname = "" },
            DoorkingJsonContext.Default.BridgeAdminConfigUpdate);
        Assert.Contains("\"hostname\":\"gate-2\"", updateJson);
        Assert.Contains("\"mdnsHostname\":\"\"", updateJson);
        Assert.DoesNotContain("\"wifi", updateJson);

        var setReply = JsonSerializer.Deserialize(
            """{"ok":true,"trialId":"tr-1","trialSeconds":300,"restarting":true}""",
            DoorkingJsonContext.Default.BridgeConfigSetReply)!;
        Assert.Equal("tr-1", setReply.TrialId);
        Assert.True(setReply.Restarting);

        var trial = JsonSerializer.Deserialize(
            """{"status":"pending","trialId":"tr-1","trialSeconds":300,"remainingS":240,"startedAt":"t1"}""",
            DoorkingJsonContext.Default.BridgeConfigTrialStatus)!;
        Assert.Equal(240, trial.RemainingS);

        var logs = JsonSerializer.Deserialize(
            """{"lines":["line1","line2"],"next":2,"lost":false}""",
            DoorkingJsonContext.Default.BridgeLogsPage)!;
        Assert.Equal(2, logs.Lines.Count);

        var radioInfo = JsonSerializer.Deserialize(
            """{"readSupported":true,"radio":"ok","cached":{"sf":7,"bw":0,"cr":1,"pwr":22,"netId":1,"txCh":10,"rxCh":10,"addr":0,"lbt":0,"key":0},"cachedAt":"t","cachedSource":"set"}""",
            DoorkingJsonContext.Default.BridgeRadioInfo)!;
        Assert.Equal(7, radioInfo.Cached!.Sf);
        var radioUpdJson = JsonSerializer.Serialize(
            new BridgeRadioUpdateRequest { Sf = 9, FarUnitAcknowledged = true },
            DoorkingJsonContext.Default.BridgeRadioUpdateRequest);
        Assert.Contains("\"farUnitAcknowledged\":true", radioUpdJson);
        var radioAtJson = JsonSerializer.Serialize(
            new BridgeRadioAtRequest { Commands = ["AT+VER"], FarUnitAcknowledged = false },
            DoorkingJsonContext.Default.BridgeRadioAtRequest);
        // STJ escapes '+' as \u002B, so assert on the round-trip, not the raw JSON text.
        var radioAtBack = JsonSerializer.Deserialize(radioAtJson, DoorkingJsonContext.Default.BridgeRadioAtRequest)!;
        Assert.Equal(["AT+VER"], radioAtBack.Commands);
        Assert.Contains("\"farUnitAcknowledged\":false", radioAtJson);

        var e220Reply = JsonSerializer.Deserialize(
            """{"e220":{"address":1,"baudIdx":4,"parityIdx":0,"airRateIdx":5,"packetSizeIdx":0,"channelRssi":false,"powerIdx":0,"channel":18,"rssiByte":false,"fixedMode":false,"lbt":true,"worTx":false,"worCycleIdx":0,"keySet":true,"verMajor":1,"verMinor":2,"bandCode":11,"capDbm":30,"fwCode":"E220-900T30S","devType":"SH-L1A","freqKhz":915000}}""",
            DoorkingJsonContext.Default.BridgeE220Reply)!;
        Assert.Equal("E220-900T30S", e220Reply.E220.FwCode);
        Assert.Equal("SH-L1A", e220Reply.E220.DevType);

        var e220NoKeyJson = JsonSerializer.Serialize(
            new BridgeE220WriteRequest { Address = 1, Channel = 18, Key = null },
            DoorkingJsonContext.Default.BridgeE220WriteRequest);
        Assert.DoesNotContain("\"key\"", e220NoKeyJson);
        var e220ZeroKeyJson = JsonSerializer.Serialize(
            new BridgeE220WriteRequest { Address = 1, Channel = 18, Key = 0 },
            DoorkingJsonContext.Default.BridgeE220WriteRequest);
        Assert.Contains("\"key\":0", e220ZeroKeyJson);

        var bleReply = JsonSerializer.Deserialize(
            """{"ble":{"enabled":false},"bleActive":false}""",
            DoorkingJsonContext.Default.BridgeBleSetReply)!;
        Assert.False(bleReply.Ble!.Enabled);

        // 64-bit Epoch > Int32.MaxValue (2_147_483_647)
        const long futureEpoch = 3_000_000_000L;
        var rtcReply = JsonSerializer.Deserialize(
            """{"rtc":{"epoch":3000000000,"iso":"2065-01-24T05:20:00Z","sntpSynced":true,"timezone":"UTC0"}}""",
            DoorkingJsonContext.Default.BridgeRtcReply)!;
        Assert.Equal(futureEpoch, rtcReply.Rtc.Epoch);
        var rtcReqJson = JsonSerializer.Serialize(
            new BridgeRtcSetRequest { Epoch = futureEpoch },
            DoorkingJsonContext.Default.BridgeRtcSetRequest);
        Assert.Contains("3000000000", rtcReqJson);

        var logReply = JsonSerializer.Deserialize(
            """{"loglevel":{"tag":"ws_link","level":"debug"}}""",
            DoorkingJsonContext.Default.BridgeLogLevelReply)!;
        Assert.Equal("debug", logReply.Loglevel.Level);

        var coredump = JsonSerializer.Deserialize(
            """{"coredump":{"present":true,"totalBytes":65536,"summary":{"task":"main","pc":"0x40001234"}}}""",
            DoorkingJsonContext.Default.BridgeCoredumpReply)!;
        Assert.True(coredump.Coredump.Present);
        Assert.Equal("main", coredump.Coredump.Summary!.Task);
        var erase = JsonSerializer.Deserialize("""{"erased":true}""", DoorkingJsonContext.Default.BridgeCoredumpEraseReply)!;
        Assert.True(erase.Erased);

        var audit = JsonSerializer.Deserialize(
            """
            {
              "entries": [
                {"id":9001,"deviceId":"d1","gatePhone":"5550100","actor":"alice","action":"e220_write","detail":{"channel":18,"keyChanged":false},"createdAt":"2026-01-01T00:00:00Z"},
                {"id":9000,"deviceId":"d1","gatePhone":null,"actor":null,"action":"coredump_erased","detail":null,"createdAt":"2026-01-01T00:00:00Z"}
              ],
              "nextBefore": 9000
            }
            """,
            DoorkingJsonContext.Default.BridgeAuditPage)!;
        Assert.Equal(9000L, audit.NextBefore);
        Assert.Equal(JsonValueKind.Object, audit.Entries[0].Detail!.Value.ValueKind);
        Assert.Null(audit.Entries[1].Detail);

        var otaList = JsonSerializer.Deserialize(
            """{"releases":[{"id":"r1","version":"1.20.1","boardVariant":"p4-eth","sha256":"ab","sizeBytes":1024,"createdAt":"t"}]}""",
            DoorkingJsonContext.Default.BridgeOtaListReply)!;
        Assert.Single(otaList.Releases);

        var authInfo = JsonSerializer.Deserialize(
            """{"code":"ABCD-EFGH","deviceId":"0123456789abcdef","deviceName":"Gate","boardVariant":"p4-eth","linked":true,"gatePhone":"5550100","status":"pending","expiresAt":"t"}""",
            DoorkingJsonContext.Default.BridgeConsoleAuthInfo)!;
        Assert.Equal("ABCD-EFGH", authInfo.Code);
        var approveReqJson = JsonSerializer.Serialize(
            new BridgeConsoleAuthApproveRequest { Approve = true, GatePhone = "5550100", Name = "Gate" },
            DoorkingJsonContext.Default.BridgeConsoleAuthApproveRequest);
        Assert.Contains("\"approve\":true", approveReqJson);
        var approveReply = JsonSerializer.Deserialize(
            """{"status":"approved","claimed":true,"gatesSent":2}""",
            DoorkingJsonContext.Default.BridgeConsoleAuthApproveReply)!;
        Assert.Equal(2, approveReply.GatesSent);
    }

    [Fact]
    public void AiClientSessionDto_ClientType_DeserializesAndDefaultsToMcp()
    {
        var alexa = JsonSerializer.Deserialize(
            """{"id":"c1","clientName":"Alexa","clientType":"alexa","scopes":["relay:0"]}""",
            DoorkingJsonContext.Default.AiClientSessionDto)!;
        Assert.Equal("alexa", alexa.ClientType);

        var omitted = JsonSerializer.Deserialize(
            """{"id":"c2","clientName":"MCP","scopes":["relay:0"]}""",
            DoorkingJsonContext.Default.AiClientSessionDto)!;
        Assert.Equal("mcp", omitted.ClientType);
    }
}
