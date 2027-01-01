using System.Net;
using System.Text;
using System.Text.Json;
using Doorking.Core.Auth;
using Doorking.Core.Bridge;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class DkCloudTests
{
    private sealed class FuncHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            fn(request, cancellationToken);
    }

    /// <summary>Waits for a condition set by a background continuation; a fixed delay is too short on a busy machine.</summary>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The expected state was not reached within 10 seconds.");
            await Task.Delay(5);
        }
    }

    private static InMemorySessionStore CreateStore() =>
        new(new SessionState { ServerUrl = "https://example.test/" });

    private static HttpResponseMessage JsonReply(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public void JsonDecoding_HandlesMissingPresentAndUnknownFields()
    {
        // Missing fields default to false / empty / null.
        var emptyCaps = JsonSerializer.Deserialize("{}", DoorkingJsonContext.Default.GateCapabilities)!;
        Assert.False(emptyCaps.SupportsDkCloud);
        Assert.False(emptyCaps.SupportsLocalSerialSend);

        var caps = JsonSerializer.Deserialize(
            """{"supportsDkCloud":true,"supportsLocalSerialSend":true}""",
            DoorkingJsonContext.Default.GateCapabilities)!;
        Assert.True(caps.SupportsDkCloud);
        Assert.True(caps.SupportsLocalSerialSend);

        var emptyGate = JsonSerializer.Deserialize("""{"phoneNumber":"5550100"}""", DoorkingJsonContext.Default.GateInfoDto)!;
        Assert.False(emptyGate.DkCloudEnabled);

        var gate = JsonSerializer.Deserialize(
            """{"phoneNumber":"5550100","dkCloudEnabled":true}""",
            DoorkingJsonContext.Default.GateInfoDto)!;
        Assert.True(gate.DkCloudEnabled);

        var emptyTransports = JsonSerializer.Deserialize("{}", DoorkingJsonContext.Default.TransportsInfo)!;
        Assert.False(emptyTransports.CloudWebEnabled);

        var transports = JsonSerializer.Deserialize(
            """{"cloudWebEnabled":true}""",
            DoorkingJsonContext.Default.TransportsInfo)!;
        Assert.True(transports.CloudWebEnabled);

        var emptyLogin = JsonSerializer.Deserialize("{}", DoorkingJsonContext.Default.GateLoginDto)!;
        Assert.False(emptyLogin.DkCloudEnabled);
        Assert.Null(emptyLogin.DkCloudEntrySystemId);

        var login = JsonSerializer.Deserialize(
            """{"dkCloudEnabled":true,"dkCloudEntrySystemId":"sys-1"}""",
            DoorkingJsonContext.Default.GateLoginDto)!;
        Assert.True(login.DkCloudEnabled);
        Assert.Equal("sys-1", login.DkCloudEntrySystemId);

        var emptyCache = JsonSerializer.Deserialize("{}", DoorkingJsonContext.Default.WorkingCopyCacheDto)!;
        Assert.False(emptyCache.PortalReconcilePending);
        Assert.False(emptyCache.NonBinaryPending);

        var cache = JsonSerializer.Deserialize(
            """{"exists":true,"portalReconcilePending":true,"nonBinaryPending":true}""",
            DoorkingJsonContext.Default.WorkingCopyCacheDto)!;
        Assert.True(cache.PortalReconcilePending);
        Assert.True(cache.NonBinaryPending);

        // Unknown SendBlocker source and unknown Job recovery decode safely.
        var preview = JsonSerializer.Deserialize(
            """{"sendBlockers":[{"source":"future_source","code":"X","message":"Blocked"}],"portalReconcilePending":true,"nonBinaryPending":true,"clockWarning":true}""",
            DoorkingJsonContext.Default.SendPreviewDto)!;
        Assert.Equal("future_source", Assert.Single(preview.SendBlockers).Source);
        Assert.True(preview.PortalReconcilePending);
        Assert.True(preview.NonBinaryPending);
        Assert.True(preview.ClockWarning);

        var job = JsonSerializer.Deserialize(
            """{"state":"failed","errorCode":"CLOUD_STATE_CONFLICT","recovery":"future_action","conflicts":[{"kind":"resident","directoryCode":"101","fields":["phone"]}]}""",
            DoorkingJsonContext.Default.JobDto)!;
        Assert.Equal(JobErrorCodes.CloudStateConflict, job.ErrorCode);
        Assert.Equal("future_action", job.Recovery);
        Assert.Null(DkCloudHelper.ResolveJobRecovery(job, isAdmin: true));
        Assert.Equal("101", Assert.Single(job.Conflicts).DirectoryCode);
        Assert.Equal(["phone"], job.Conflicts[0].Fields);

        var discover = JsonSerializer.Deserialize(
            """{"systems":[{"id":"s1","name":"Main Gate","systemPhone":"5550101","permission":"admin","status":"active","matched":true}]}""",
            DoorkingJsonContext.Default.DkCloudDiscoverReply)!;
        Assert.Equal("s1", Assert.Single(discover.Systems).Id);
        Assert.True(discover.Systems[0].Matched);
    }

    [Fact]
    public void GateLoginUpdateRequest_SerializesNullableDkCloudPatchFields()
    {
        var omitted = JsonSerializer.Serialize(
            new GateLoginUpdateRequest(dksUser: null),
            DoorkingJsonContext.Default.GateLoginUpdateRequest);
        Assert.DoesNotContain("dkCloudEnabled", omitted, StringComparison.Ordinal);
        Assert.DoesNotContain("dkCloudEntrySystemId", omitted, StringComparison.Ordinal);

        var disabled = JsonSerializer.Serialize(
            new GateLoginUpdateRequest(dksUser: null, dkCloudEnabled: false),
            DoorkingJsonContext.Default.GateLoginUpdateRequest);
        Assert.Contains("\"dkCloudEnabled\":false", disabled, StringComparison.Ordinal);
        Assert.DoesNotContain("dkCloudEntrySystemId", disabled, StringComparison.Ordinal);

        var enabled = JsonSerializer.Serialize(
            new GateLoginUpdateRequest(dksUser: null, dkCloudEnabled: true, dkCloudEntrySystemId: "sys-42"),
            DoorkingJsonContext.Default.GateLoginUpdateRequest);
        Assert.Contains("\"dkCloudEnabled\":true", enabled, StringComparison.Ordinal);
        Assert.Contains("\"dkCloudEntrySystemId\":\"sys-42\"", enabled, StringComparison.Ordinal);
    }

    [Fact]
    public void TransportsInfo_EqualityAndHashCodeIncludeCloudWebEnabled()
    {
        var a = new TransportsInfo(networkEnabled: true, allowedPorts: [1040]) { CloudWebEnabled = false };
        var b = new TransportsInfo(networkEnabled: true, allowedPorts: [1040]) { CloudWebEnabled = true };
        var c = new TransportsInfo(networkEnabled: true, allowedPorts: [1040]) { CloudWebEnabled = true };

        Assert.NotEqual(a, b);
        Assert.Equal(b, c);
        Assert.Equal(b.GetHashCode(), c.GetHashCode());
    }

    [Fact]
    public void CanOfferSendAndReset_HonorsPendingFlagsAndConflicts()
    {
        Assert.False(DkCloudHelper.CanOfferSend(false, false, false, 0));
        Assert.True(DkCloudHelper.CanOfferSend(true, false, false, 0));
        Assert.True(DkCloudHelper.CanOfferSend(false, true, false, 0));
        Assert.True(DkCloudHelper.CanOfferSend(false, false, true, 0));
        Assert.False(DkCloudHelper.CanOfferSend(true, true, true, 1));

        // Reset still depends only on edited or conflicts.
        Assert.False(DkCloudHelper.CanOfferReset(exists: true, edited: false, undecidedConflictCount: 0));
        Assert.True(DkCloudHelper.CanOfferReset(exists: true, edited: true, undecidedConflictCount: 0));
        Assert.True(DkCloudHelper.CanOfferReset(exists: true, edited: false, undecidedConflictCount: 1));
        Assert.False(DkCloudHelper.CanOfferReset(exists: false, edited: true, undecidedConflictCount: 1));
    }

    [Fact]
    public async Task AddGateDiscovery_PreselectsOnlySingleMatchAndIgnoresStaleReply()
    {
        var firstReply = new TaskCompletionSource<HttpResponseMessage>();
        var callCount = 0;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (_, _) =>
        {
            var n = Interlocked.Increment(ref callCount);
            if (n == 1)
            {
                return await firstReply.Task;
            }

            return JsonReply(
                """{"systems":[{"id":"s1","name":"A","systemPhone":"1","permission":"admin","status":"ok","matched":true},{"id":"s2","name":"B","systemPhone":"2","permission":"admin","status":"ok","matched":true}]}""");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new GatePickerViewModel(new DoorkingApiClient(http, store), store)
        {
            Transports = new TransportsInfo { CloudWebEnabled = true },
            AddGateCapabilities = new GateCapabilities(supportsDkCloud: true),
        };

        var staleTask = vm.DiscoverAddGateDkCloudAsync("user1", "pass1");
        var freshTask = vm.DiscoverAddGateDkCloudAsync("user2", "pass2");

        var fresh = await freshTask;
        Assert.NotNull(fresh);
        Assert.Equal(2, vm.AddGateDkCloudSystems.Count);
        Assert.Null(vm.SelectedAddGateDkCloudSystemId); // Two matches => do not preselect.

        firstReply.SetResult(JsonReply(
            """{"systems":[{"id":"stale-id","name":"Stale","systemPhone":"9","permission":"admin","status":"ok","matched":true}]}"""));
        var stale = await staleTask;
        Assert.Null(stale);
        Assert.Equal(2, vm.AddGateDkCloudSystems.Count);

        Assert.Equal("only", DkCloudHelper.GetPreselectedSystemId(
        [
            new DkCloudDiscoverSystemDto { Id = "only", Matched = true },
            new DkCloudDiscoverSystemDto { Id = "other", Matched = false },
        ]));
    }

    [Fact]
    public async Task EditGateDiscovery_IgnoresStaleReply()
    {
        var firstReply = new TaskCompletionSource<HttpResponseMessage>();
        var callCount = 0;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (_, _) =>
        {
            var n = Interlocked.Increment(ref callCount);
            if (n == 1)
            {
                return await firstReply.Task;
            }

            return JsonReply(
                """{"systems":[{"id":"fresh","name":"Fresh","systemPhone":"5550101","permission":"admin","status":"ok","matched":true}]}""");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
            Transports = new TransportsInfo { CloudWebEnabled = true },
            GateLogin = new GateLoginDto { Capabilities = new GateCapabilities(supportsDkCloud: true) },
        };

        var staleTask = vm.DiscoverDkCloudForGateAsync();
        var freshTask = vm.DiscoverDkCloudForGateAsync();
        await freshTask;

        Assert.Equal("fresh", vm.SelectedDkCloudSystemId);

        firstReply.SetResult(JsonReply(
            """{"systems":[{"id":"stale","name":"Stale","systemPhone":"5550199","permission":"admin","status":"ok","matched":true}]}"""));
        Assert.Null(await staleTask);
        Assert.Equal("fresh", vm.SelectedDkCloudSystemId);
    }

    [Fact]
    public async Task OverwriteCloudConflictAsync_ChecksAdminAndAcknowledgedConflictKey()
    {
        string? sendBody = null;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/send", StringComparison.Ordinal))
            {
                sendBody = await req.Content!.ReadAsStringAsync(ct);
                return JsonReply("""{"ok":true}""");
            }

            return JsonReply("""{"state":"running","what":"send","log":[]}""");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var validHash = new string('a', 64);
        var vm = new StaffGateViewModel(new DoorkingApiClient(http, store), new GateSseClient(http, store))
        {
            GatePhone = "5550100",
        };
        vm.ApplyGateConnection(new GateInfoDto
        {
            PhoneNumber = "5550100",
            Role = "editor",
            ConnType = ConnTypes.DksCellular,
            Capabilities = new GateCapabilities(serverInitiated: true, writesEnabled: true),
        });
        vm.CurrentJob = new JobDto
        {
            State = "failed",
            ErrorCode = JobErrorCodes.CloudStateConflict,
            Recovery = CloudRecoveryActions.Overwrite,
            StartedAt = "t1",
            FinishedAt = "t2",
            Conflicts = [new CloudConflictItemDto { Kind = "resident", DirectoryCode = "101", Fields = ["phone"] }],
        };

        // Non-admin still sees banner + conflicts, but CanCloudOverwrite is false.
        Assert.False(vm.IsAdmin);
        Assert.True(vm.HasCloudRecoveryBanner);
        Assert.Single(vm.CloudConflicts);
        Assert.False(vm.CanCloudOverwrite);
        Assert.Null(vm.CloudOverwriteConflict);

        // Role derived directly from ApplyGateConnection on admin gate open.
        vm.ApplyGateConnection(new GateInfoDto
        {
            PhoneNumber = "5550100",
            Role = "admin",
            ConnType = ConnTypes.DksCellular,
            Capabilities = new GateCapabilities(serverInitiated: true, writesEnabled: true),
        });
        Assert.True(vm.IsAdmin);
        Assert.True(vm.CanCloudOverwrite);
        var key = vm.CloudOverwriteConflict!;

        // Non-admin role on VM blocks overwrite even with valid key.
        vm.ApplyGateConnection(new GateInfoDto
        {
            PhoneNumber = "5550100",
            Role = "editor",
            ConnType = ConnTypes.DksCellular,
            Capabilities = new GateCapabilities(serverInitiated: true, writesEnabled: true),
        });
        await vm.OverwriteCloudConflictAsync(key, validHash);
        Assert.Null(sendBody);

        vm.ApplyGateConnection(new GateInfoDto
        {
            PhoneNumber = "5550100",
            Role = "admin",
            ConnType = ConnTypes.DksCellular,
            Capabilities = new GateCapabilities(serverInitiated: true, writesEnabled: true),
        });
        await vm.OverwriteCloudConflictAsync(new OutOfBandConflictKey("5550100", "t0", "t2"), validHash);
        Assert.Null(sendBody);

        vm.SendPreview = new SendPreviewDto { DiffHash = validHash };
        await vm.OverwriteCloudConflictAsync(key, expectedDiffHash: null, vm.SendPreviewGateEventVersion);
        Assert.Null(sendBody);

        await vm.OverwriteCloudConflictAsync(key, validHash, vm.SendPreviewGateEventVersion);
        Assert.Equal($"{{\"confirm\":true,\"forceOverwrite\":true,\"expectedDiffHash\":\"{validHash}\"}}", sendBody);
    }

    [Fact]
    public async Task StaffGateViewModel_ClearsStalePreviewAndJobOnGateSwitchAndIgnoresLatePreview()
    {
        var firstPreview = new TaskCompletionSource<HttpResponseMessage>();
        var callCount = 0;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/send", StringComparison.Ordinal))
            {
                var n = Interlocked.Increment(ref callCount);
                if (n == 1)
                {
                    return await firstPreview.Task;
                }

                return JsonReply("""{"diffHash":"hash-b","changes":[]}""");
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new StaffGateViewModel(new DoorkingApiClient(http, store), new GateSseClient(http, store))
        {
            GatePhone = "5550100",
            SupportsServerInitiated = true,
            PortalReconcilePending = true,
            NonBinaryPending = true,
            HasWorkingCopyEdits = true,
            CurrentJob = new JobDto { State = "failed", Recovery = CloudRecoveryActions.Retry },
        };

        var staleTask = vm.FetchSendPreviewAsync();
        vm.ApplyGateConnection(new GateInfoDto { PhoneNumber = "5550200", ConnType = ConnTypes.DksCellular, Capabilities = new GateCapabilities(serverInitiated: true) });

        Assert.Null(vm.SendPreview);
        Assert.Null(vm.CurrentJob);
        Assert.False(vm.PortalReconcilePending);
        Assert.False(vm.NonBinaryPending);
        Assert.False(vm.HasWorkingCopyEdits);

        firstPreview.SetResult(JsonReply("""{"diffHash":"hash-a","changes":[]}"""));
        Assert.Null(await staleTask);
        Assert.Null(vm.SendPreview);
        Assert.False(vm.IsSendPreviewBusy);

        // Subsequent preview for the new supported gate must succeed.
        var nextPreview = await vm.FetchSendPreviewAsync();
        Assert.NotNull(nextPreview);
        Assert.Equal("hash-b", nextPreview!.DiffHash);
    }

    [Fact]
    public async Task EditGateDiscovery_ClearsOnGatePhoneChangeEvenWhenLoginIsNull()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((_, _) => Task.FromResult(
            JsonReply("""{"systems":[{"id":"s1","name":"A","systemPhone":"1","permission":"admin","status":"ok","matched":true}]}"""))))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
            Transports = new TransportsInfo { CloudWebEnabled = true },
            MatchedGate = new GateInfoDto
            {
                PhoneNumber = "5550100",
                Capabilities = new GateCapabilities(supportsDkCloud: true),
            },
        };

        Assert.Null(vm.GateLogin);
        await vm.DiscoverDkCloudForGateAsync();
        Assert.Equal("s1", vm.SelectedDkCloudSystemId);

        vm.GatePhone = "5550200";
        Assert.Empty(vm.DkCloudSystems);
        Assert.Null(vm.SelectedDkCloudSystemId);
    }

    [Fact]
    public async Task StaffGateViewModel_AutoRefreshesCacheFlagsOnFirstObservedTerminalJob()
    {
        var refreshedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var infoRefreshRequested = false;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/residents", StringComparison.Ordinal))
            {
                refreshedTcs.TrySetResult(true);
                return Task.FromResult(JsonReply("""{"rows":[{"directoryCode":"101","name":"Alice"}],"cache":{"exists":true,"edited":false,"portalReconcilePending":true,"nonBinaryPending":true,"conflicts":[]}}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new StaffGateViewModel(new DoorkingApiClient(http, store), new GateSseClient(http, store))
        {
            GatePhone = "5550100",
        };
        vm.GateInfoRefreshRequested += (_, _) => infoRefreshRequested = true;

        var doneTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StaffGateViewModel.NonBinaryPending) && vm.NonBinaryPending)
            {
                doneTcs.TrySetResult(true);
            }
        };

        // No preceding running event: first observed state is already failed.
        // Finished jobs refresh working-copy state; gate-info reload is driven by SSE `gate`.
        vm.CurrentJob = new JobDto { State = "failed", What = "send", StartedAt = "t1", FinishedAt = "t2", Recovery = CloudRecoveryActions.Retry };
        await refreshedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await doneTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(infoRefreshRequested);
        Assert.True(vm.PortalReconcilePending);
        Assert.True(vm.NonBinaryPending);
        Assert.True(vm.CanOfferSend);
        Assert.Equal("Alice", Assert.Single(vm.Residents).Name);
    }

    [Fact]
    public async Task GateEvent_HandlesInitialEqualDifferentLaterAndRefusesStaleConfirm()
    {
        var infoRefreshCount = 0;
        var workingCopyRefreshed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sendPosts = 0;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/residents", StringComparison.Ordinal))
            {
                workingCopyRefreshed.TrySetResult(true);
                return Task.FromResult(JsonReply("""{"rows":[],"cache":{"exists":true,"edited":false,"portalReconcilePending":false,"nonBinaryPending":true,"conflicts":[]}}"""));
            }

            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/send", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref sendPosts);
                return Task.FromResult(JsonReply("""{"ok":true}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var caps = new GateCapabilities(serverInitiated: true, writesEnabled: true, supportsDkCloud: true);
        var vm = new StaffGateViewModel(new DoorkingApiClient(http, store), new GateSseClient(http, store))
        {
            GatePhone = "5550100",
        };
        vm.ApplyGateConnection(new GateInfoDto
        {
            PhoneNumber = "5550100",
            Role = "admin",
            ConnType = ConnTypes.DksCellular,
            DkCloudEnabled = true,
            Capabilities = caps,
        });
        vm.GateInfoRefreshRequested += (_, _) => infoRefreshCount++;

        // 1. First event equal to held state: no refresh, version unchanged.
        var initialVersion = vm.GateEventVersion;
        vm.HandleGateEvent(new GateEventPayload { ConnType = ConnTypes.DksCellular, DkCloudEnabled = true, Capabilities = caps }, isInitialOnConnect: true);
        Assert.Equal(0, infoRefreshCount);
        Assert.Equal(initialVersion, vm.GateEventVersion);

        // 2. First event different: updates held state & capabilities, reloads gate info, increments version.
        var nextCaps = new GateCapabilities(serverInitiated: true, writesEnabled: true, supportsDkCloud: false, supportsDirDigits: true);
        vm.HandleGateEvent(new GateEventPayload { ConnType = ConnTypes.NetworkTcp, DkCloudEnabled = false, Capabilities = nextCaps }, isInitialOnConnect: true);
        Assert.Equal(1, infoRefreshCount);
        Assert.Equal(initialVersion + 1, vm.GateEventVersion);
        Assert.Equal(ConnTypes.NetworkTcp, vm.ConnType);
        Assert.False(vm.DkCloudEnabled);
        Assert.Equal(nextCaps, vm.Capabilities);

        // 2b. Repeat of the now-held state when initial is true is a no-op (reconnect emits isInitialOnConnect: false).
        var afterDiffVersion = vm.GateEventVersion;
        vm.HandleGateEvent(new GateEventPayload { ConnType = ConnTypes.NetworkTcp, DkCloudEnabled = false, Capabilities = nextCaps }, isInitialOnConnect: true);
        Assert.Equal(1, infoRefreshCount);
        Assert.Equal(afterDiffVersion, vm.GateEventVersion);

        // 3. Later event (even equal): invalidates preview unconditionally, increments version, requests refresh.
        var beforeLater = vm.GateEventVersion;
        vm.SendPreview = new SendPreviewDto { DiffHash = new string('b', 64) };
        vm.HandleGateEvent(new GateEventPayload { ConnType = ConnTypes.NetworkTcp, DkCloudEnabled = false, Capabilities = nextCaps }, isInitialOnConnect: false);
        Assert.Null(vm.SendPreview);
        Assert.Equal(2, infoRefreshCount);
        Assert.Equal(beforeLater + 1, vm.GateEventVersion);

        // 4. Open Send confirmation taken before the later `gate` event is refused.
        await vm.ConfirmSendAsync(new string('b', 64), "5550100", expectedGateEventVersion: beforeLater);
        Assert.Equal(0, sendPosts);
        Assert.Contains("Gate settings changed", vm.ErrorMessage);
    }

    [Fact]
    public async Task BoardSettingsViewModel_ForcedRefreshPreservesOnlyStillEditableDrafts()
    {
        var call = 0;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/settings", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref call) == 1)
                {
                    return Task.FromResult(JsonReply("""{"fields":[{"key":"displayLine1","name":"L1","value":"Old1","editable":true},{"key":"other","name":"Other","value":"Old2","editable":true}]}"""));
                }

                return Task.FromResult(JsonReply("""{"fields":[{"key":"displayLine1","name":"L1","value":"Old1","editable":false},{"key":"other","name":"Other","value":"Old2","editable":true}]}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new BoardSettingsViewModel(new DoorkingApiClient(http, store)) { GatePhone = "5550100" };
        await vm.LoadAsync("5550100");
        vm.SetDraftValue("displayLine1", "Draft1");
        vm.SetDraftValue("other", "Draft2");

        await vm.RefreshAsync();

        Assert.False(vm.DraftValues.ContainsKey("displayLine1"));
        Assert.Equal("Draft2", vm.DraftValues["other"]);
        Assert.False(vm.GetField("displayLine1")!.Editable);
    }

    [Fact]
    public async Task GateSseClient_DecodesGateEventAndIgnoresUnknownEventTypes()
    {
        var sseBody =
            "event: unknown_future\n"
            + "data: {\"foo\":\"bar\"}\n\n"
            + "event: gate\n"
            + "data: {\"connType\":\"dks_cellular\",\"dkCloudEnabled\":true,\"capabilities\":{\"supportsDkCloud\":true}}\n\n"
            + "event: gate\n"
            + "data: {\"connType\":\"dks_cellular\",\"dkCloudEnabled\":false,\"capabilities\":{\"supportsDkCloud\":true}}\n\n";

        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((_, _) =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sseBody, Encoding.UTF8, "text/event-stream"),
            };
            return Task.FromResult(resp);
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var client = new GateSseClient(http, store, backoffSchedule: [TimeSpan.FromMilliseconds(10)]);
        var received = new List<GateStreamEvent.GateUpdate>();
        await foreach (var ev in client.StreamGateEventsAsync("5550100", cts.Token))
        {
            if (ev is GateStreamEvent.GateUpdate g)
            {
                received.Add(g);
                if (received.Count == 2)
                {
                    break;
                }
            }
        }

        Assert.Equal(2, received.Count);
        Assert.True(received[0].IsInitialOnConnect);
        Assert.True(received[0].Gate.DkCloudEnabled);
        Assert.False(received[1].IsInitialOnConnect);
        Assert.False(received[1].Gate.DkCloudEnabled);
    }

    [Fact]
    public void DkCloudHelper_FormattersWorkWithoutDtos()
    {
        Assert.Equal("Blocked message", DkCloudHelper.FormatSendBlocker(null, "Blocked message"));
        Assert.Equal("Relay 0: Unsupported", DkCloudHelper.FormatSendBlocker("Relay 0", "Unsupported"));
        Assert.Equal("resident 101: phone, name", DkCloudHelper.FormatConflictItem("resident", "101", ["phone", "name"]));
    }

    [Fact]
    public async Task ConfirmSendAsync_PostsShownHashEvenIfPreviewChangesAndReloadsOn409()
    {
        string? sendBody = null;
        var postCount = 0;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/send", StringComparison.Ordinal))
            {
                sendBody = await req.Content!.ReadAsStringAsync(ct);
                if (Interlocked.Increment(ref postCount) == 1)
                {
                    return JsonReply("""{"error":"Changes changed since preview"}""", HttpStatusCode.Conflict);
                }

                return JsonReply("""{"ok":true}""");
            }

            var reloadedHash = new string('e', 64);
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath.EndsWith("/send", StringComparison.Ordinal))
            {
                return JsonReply($"{{\"diffHash\":\"{reloadedHash}\",\"changes\":[]}}");
            }

            return JsonReply("""{"state":"running","what":"send","log":[]}""");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var shownHash = new string('a', 64);
        var differentHash = new string('d', 64);
        var vm = new StaffGateViewModel(new DoorkingApiClient(http, store), new GateSseClient(http, store))
        {
            GatePhone = "5550100",
            SupportsServerInitiated = true,
            Capabilities = new GateCapabilities(serverInitiated: true, writesEnabled: true),
            SendPreview = new SendPreviewDto { DiffHash = shownHash },
        };

        // Preview changes after user read it; ConfirmSendAsync must still post shownHash.
        vm.SendPreview = new SendPreviewDto { DiffHash = differentHash };
        await vm.ConfirmSendAsync(shownHash, "5550100", vm.SendPreviewGateEventVersion);

        Assert.Equal($"{{\"confirm\":true,\"expectedDiffHash\":\"{shownHash}\"}}", sendBody);
        Assert.Equal(new string('e', 64), vm.SendPreview?.DiffHash);
        Assert.Contains("Changes changed", vm.ErrorMessage);
    }

    [Fact]
    public async Task RefreshWorkingCopyStateAsync_DropsStaleAnswer()
    {
        var first = new TaskCompletionSource<HttpResponseMessage>();
        var call = 0;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (_, _) =>
        {
            if (Interlocked.Increment(ref call) == 1)
            {
                return await first.Task;
            }

            return JsonReply("""{"rows":[],"cache":{"exists":true,"edited":false,"portalReconcilePending":false,"nonBinaryPending":true,"conflicts":[]}}""");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new StaffGateViewModel(new DoorkingApiClient(http, store), new GateSseClient(http, store))
        {
            GatePhone = "5550100",
        };

        var staleTask = vm.RefreshWorkingCopyStateAsync();
        await vm.RefreshWorkingCopyStateAsync();

        Assert.False(vm.PortalReconcilePending);
        Assert.True(vm.NonBinaryPending);

        first.SetResult(JsonReply("""{"rows":[],"cache":{"exists":true,"edited":true,"portalReconcilePending":true,"nonBinaryPending":false,"conflicts":[]}}"""));
        await staleTask;

        Assert.False(vm.PortalReconcilePending);
        Assert.True(vm.NonBinaryPending);
        Assert.False(vm.HasWorkingCopyEdits);
    }

    [Fact]
    public void GateLoginDraftState_EditsSurviveBaselineReloadsAndBuildEditsOnlyRequest()
    {
        var draft = new GateLoginDraftState();
        draft.Reset(new GateLoginDto
        {
            DksUser = "user-a",
            DksPhone = "5550100",
            NetHost = "old.host",
            NetPort = 1040,
            ConnType = ConnTypes.DksCellular,
            BoardModel = "1835",
            BoardRevision = "A",
            DkCloudEnabled = false,
        });

        // User edits DksUser and toggles DK Cloud on with a system ID.
        draft.SetDksUser("user-edited");
        draft.SetDkCloudEnabled(true);
        draft.SetDkCloudEntrySystemId("sys-9");

        // Another admin changes DksPhone, NetHost, and BoardRevision across multiple reloads.
        draft.Reloaded(new GateLoginDto
        {
            DksUser = "user-other-admin",
            DksPhone = "5550199",
            NetHost = "new.host",
            NetPort = 2040,
            ConnType = ConnTypes.DksCellular,
            BoardModel = "1835",
            BoardRevision = "B",
            DkCloudEnabled = false,
        });

        // DksUser changed under our edit so it ends and follows the new baseline;
        // DK Cloud edits on untouched fields survive; untouched fields follow the new baseline.
        Assert.Equal("user-other-admin", draft.DksUser);
        Assert.NotNull(draft.DroppedEditsNotice);
        Assert.True(draft.DkCloudEnabled);
        Assert.Equal("sys-9", draft.DkCloudEntrySystemId);
        Assert.Equal("5550199", draft.DksPhone);
        Assert.Equal("new.host", draft.NetHost);
        Assert.Equal(2040, draft.NetPort);
        Assert.Equal("B", draft.BoardRevision);

        // Save request contains only surviving user edits.
        var req = draft.BuildUpdateRequest(selectedConnTypeSupportsDkCloud: true);
        Assert.Null(req.DksUser);
        Assert.True(req.DkCloudEnabled);
        Assert.Equal("sys-9", req.DkCloudEntrySystemId);
        Assert.Null(req.DksPhone);
        Assert.Null(req.NetHost);
        Assert.Null(req.NetPort);
        Assert.Null(req.BoardRevision);

        // Reload error flag blocks Save until cleared by a successful baseline apply.
        draft.ReloadFailed("network down");
        Assert.True(draft.HasReloadError);
        draft.Reloaded(draft.Saved!);
        Assert.False(draft.HasReloadError);
    }

    [Fact]
    public async Task StartPullAsync_DoesNotOverwriteNewerTerminalSseJobOrLeakAcrossGateSwitch()
    {
        var jobGetTcs = new TaskCompletionSource<HttpResponseMessage>();
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/pull", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"ok":true}"""));
            }

            if (req.RequestUri!.AbsolutePath.EndsWith("/job", StringComparison.Ordinal))
            {
                return jobGetTcs.Task;
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new StaffGateViewModel(new DoorkingApiClient(http, store), new GateSseClient(http, store))
        {
            GatePhone = "5550100",
            SupportsServerInitiated = true,
        };

        var pullTask = vm.StartPullAsync("residents");

        // Switch gate while /job GET is in flight.
        vm.ApplyGateConnection(new GateInfoDto { PhoneNumber = "5550200", ConnType = ConnTypes.DksCellular, Capabilities = new GateCapabilities(serverInitiated: true) });
        jobGetTcs.SetResult(JsonReply("""{"state":"running","what":"residents","log":[]}"""));
        await pullTask;

        Assert.Null(vm.CurrentJob);
    }

    [Fact]
    public async Task BoardSettingsViewModel_DraftsSurviveFailedForcedReload()
    {
        var call = 0;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/settings", StringComparison.Ordinal))
            {
                var n = Interlocked.Increment(ref call);
                if (n == 2)
                {
                    return Task.FromResult(JsonReply("""{"error":"offline"}""", HttpStatusCode.ServiceUnavailable));
                }

                return Task.FromResult(JsonReply("""{"fields":[{"key":"other","name":"Other","value":"Saved","editable":true}]}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new BoardSettingsViewModel(new DoorkingApiClient(http, store)) { GatePhone = "5550100" };
        await vm.LoadAsync("5550100");
        vm.SetDraftValue("other", "Draft");

        await vm.RefreshAsync(); // fails
        Assert.Equal("Draft", vm.DraftValues["other"]);

        await vm.RefreshAsync(); // succeeds after failure
        Assert.Equal("Draft", vm.DraftValues["other"]);
    }

    [Fact]
    public void GateLoginDraftState_BaudAndProfileEditsBuildEditsOnlyRequest()
    {
        var draft = new GateLoginDraftState();
        draft.Reset(new GateLoginDto
        {
            ConnType = ConnTypes.Rs232,
            SerialBaud = 9600,
            BoardModel = "1835",
            BoardRevision = "A",
            MemPlus = "N",
        });

        draft.SetSerialBaud(19200);
        draft.SetBoardRevision("B");

        // Another admin updates BoardModel; user edits survive and untouched BoardModel follows baseline.
        draft.Reloaded(new GateLoginDto
        {
            ConnType = ConnTypes.Rs232,
            SerialBaud = 9600,
            BoardModel = "1837",
            BoardRevision = "A",
            MemPlus = "N",
        });

        Assert.Equal("1837", draft.BoardModel);
        Assert.Equal(19200, draft.SerialBaud);
        Assert.Equal("B", draft.BoardRevision);

        var req = draft.BuildUpdateRequest(selectedConnTypeSupportsDkCloud: false);
        Assert.Equal(19200, req.SerialBaud);
        Assert.Equal("B", req.BoardRevision);
        Assert.Null(req.BoardModel);
        Assert.Null(req.MemPlus);
        Assert.Null(req.ConnType);
    }

    [Fact]
    public async Task BoardSettingsViewModel_RelayNameDraftsSurviveForcedReload()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/settings", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"fields":[]}"""));
            }

            if (req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"relayLabels":{"0":"Saved Gate"}}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new BoardSettingsViewModel(new DoorkingApiClient(http, store)) { GatePhone = "5550100" };
        await vm.LoadAsync("5550100");
        vm.SetRelayNameDraft(0, "My Draft Gate");

        await vm.RefreshAsync();
        Assert.Equal("My Draft Gate", vm.GetEffectiveRelayLabel(0));
    }

    [Fact]
    public void GateLoginDraftState_EventOrderMatrix_PreservesAllInvariants()
    {
        var baseline0 = new GateLoginDto { DksUser = "a0", DksPhone = "b0", ConnType = ConnTypes.DksCellular };
        var baselineOtherB = new GateLoginDto { DksUser = "a0", DksPhone = "b1", ConnType = ConnTypes.DksCellular };
        var baselineOtherA = new GateLoginDto { DksUser = "a2", DksPhone = "b1", ConnType = ConnTypes.DksCellular };

        // Scenario 1: edit A -> submit -> other changes B -> reload ok -> saveOk(null)
        // Untouched B never in request; confirmed A cleared and never reappears; B follows baseline.
        {
            var d = new GateLoginDraftState();
            d.Reset(baseline0);
            d.SetDksUser("a1");
            var req1 = d.Submit(true);
            Assert.Equal("a1", req1.DksUser);
            Assert.Null(req1.DksPhone);
            d.Reloaded(baselineOtherB);
            Assert.Equal("b1", d.DksPhone);
            d.SaveOk(null);
            var req2 = d.BuildUpdateRequest(true);
            Assert.Null(req2.DksUser);
            Assert.Null(req2.DksPhone);
        }

        // Scenario 2: edit A -> submit -> edit A again before saveOk -> saveOk(baselineWithFirstA)
        // Newer unsubmitted edit A ("a3") must NOT be lost.
        {
            var d = new GateLoginDraftState();
            d.Reset(baseline0);
            d.SetDksUser("a1");
            d.Submit(true);
            d.SetDksUser("a3");
            d.SaveOk(baseline0 with { DksUser = "a1" });
            Assert.Equal("a3", d.DksUser);
            Assert.Equal("a3", d.BuildUpdateRequest(true).DksUser);
        }

        // Scenario 3: edit A -> submit -> saveFailed -> other changes A -> reload ok
        // another admin changing A ends edit A and notifies the user.
        {
            var d = new GateLoginDraftState();
            d.Reset(baseline0);
            d.SetDksUser("a1");
            d.Submit(true);
            d.SaveFailed();
            d.Reloaded(baselineOtherA);
            Assert.Equal("a2", d.DksUser);
            Assert.Null(d.BuildUpdateRequest(true).DksUser);
            Assert.NotNull(d.DroppedEditsNotice);
        }

        // Scenario 4: edit A -> reload fails -> save blocked flag set -> reload ok clears flag and keeps A
        {
            var d = new GateLoginDraftState();
            d.Reset(baseline0);
            d.SetDksUser("a1");
            d.ReloadFailed("timeout");
            Assert.True(d.HasReloadError);
            Assert.Equal("a1", d.DksUser);
            d.Reloaded(baselineOtherB);
            Assert.False(d.HasReloadError);
            Assert.Equal("a1", d.DksUser);
            Assert.Equal("b1", d.DksPhone);
        }
    }

    [Fact]
    public void GateLoginDraftState_ScopesFieldsByConnType()
    {
        var d = new GateLoginDraftState();
        d.Reset(new GateLoginDto { ConnType = ConnTypes.DksCellular, DksUser = "u0" });
        d.SetMasterCode("1234");
        d.SetDksPassword("pw");
        d.SetConnType(ConnTypes.LocalSerial);

        var localReq = d.BuildUpdateRequest(selectedConnTypeSupportsDkCloud: false);
        Assert.Equal(ConnTypes.LocalSerial, localReq.ConnType);
        Assert.Null(localReq.MasterCode);
        Assert.Null(localReq.DksPassword);
        Assert.Null(localReq.DksUser);

        d.SetNetHost("gate.example.test");
        d.SetConnType(ConnTypes.NetworkTcp);
        var tcpReq = d.BuildUpdateRequest(selectedConnTypeSupportsDkCloud: false);
        Assert.Equal("gate.example.test", tcpReq.NetHost);
        Assert.Null(tcpReq.DksPassword);
        Assert.Null(tcpReq.SerialDevice);
    }

    [Fact]
    public async Task DiscoverDkCloudForGateAsync_SingleMatchWritesIntoLoginDraftAndRequest()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/dk-cloud/discover", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply(
                    """{"systems":[{"id":"sys-solo","name":"Solo Gate","systemPhone":"5550100","permission":"admin","status":"ok","matched":true}]}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
            Transports = new TransportsInfo { CloudWebEnabled = true },
            GateLogin = new GateLoginDto
            {
                ConnType = ConnTypes.DksCellular,
                DkCloudEnabled = false,
                Capabilities = new GateCapabilities(supportsDkCloud: true),
            },
        };

        vm.LoginDraft.SetDkCloudEnabled(true);
        await vm.DiscoverDkCloudForGateAsync();

        var req = vm.LoginDraft.BuildUpdateRequest(selectedConnTypeSupportsDkCloud: true);
        Assert.True(req.DkCloudEnabled);
        Assert.Equal("sys-solo", req.DkCloudEntrySystemId);

        vm.ClearDkCloudDiscovery();
        Assert.Null(vm.LoginDraft.DkCloudEntrySystemId);
    }

    [Fact]
    public async Task BoardSettingsViewModel_Series30RelayAckAndReloadRequiredBlockSave()
    {
        var prefsCall = 0;
        var settingsCall = 0;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"relayLabels":{"1":"A"}}"""));
            }

            if (req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                var n = Interlocked.Increment(ref prefsCall);
                var json = n == 1
                    ? """{"relayLabels":{"1":"Old"}}"""
                    : """{"relayLabels":{"1":"B"}}""";
                return Task.FromResult(JsonReply(json));
            }

            if (req.RequestUri!.AbsolutePath.EndsWith("/settings", StringComparison.Ordinal))
            {
                var n = Interlocked.Increment(ref settingsCall);
                if (n == 3)
                {
                    return Task.FromResult(JsonReply("""{"error":"offline"}""", HttpStatusCode.ServiceUnavailable));
                }

                return Task.FromResult(JsonReply("""{"systemFamily":"series30","fields":[{"key":"k","name":"K","value":"V","editable":true}]}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new BoardSettingsViewModel(new DoorkingApiClient(http, store)) { GatePhone = "5550100" };
        await vm.LoadAsync("5550100");
        vm.SetRelayNameDraft(1, "A");
        await vm.SaveRelayLabelsAsync(new Dictionary<string, string> { ["1"] = "A" });

        // Another admin saved "B"; reload shows "B" (submitted draft "A" was acknowledged and cleared).
        await vm.RefreshAsync();
        Assert.Equal("B", vm.GetEffectiveRelayLabel(1));

        // Failed reload sets ReloadRequired and blocks SaveDraftsAsync & SaveRelayLabelsAsync.
        vm.SetDraftValue("k", "Edited");
        await vm.RefreshAsync();
        Assert.True(vm.ReloadRequired);
        Assert.Null(await vm.SaveDraftsAsync());
        Assert.Contains("Reload", vm.ErrorMessage);
    }

    [Fact]
    public async Task LoadInternalAsync_DoesNotOverwriteNewerRefreshGateLoginOnlyAsync()
    {
        var loginGate = new TaskCompletionSource<HttpResponseMessage>();
        var loginCalls = 0;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/login", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref loginCalls) == 1)
                {
                    return loginGate.Task;
                }

                return Task.FromResult(JsonReply("""{"dksUser":"newer-user","connType":"dks_cellular"}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
        };

        var loadTask = vm.LoadAsync("5550100");
        await vm.RefreshGateLoginOnlyAsync();
        Assert.Equal("newer-user", vm.GateLogin?.DksUser);

        // Delayed full-load login response arrives after RefreshGateLoginOnlyAsync; newer must win.
        loginGate.SetResult(JsonReply("""{"dksUser":"older-user","connType":"dks_cellular"}"""));
        await loadTask;

        Assert.Equal("newer-user", vm.GateLogin?.DksUser);
        Assert.Equal("newer-user", vm.LoginDraft.DksUser);
    }

    [Fact]
    public async Task SaveTrackerEnabledAsync_SendsOnlyEnabledField()
    {
        string? body = null;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                body = await req.Content!.ReadAsStringAsync(ct);
                return JsonReply("""{"tracker":{"enabled":false}}""");
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
            GateLogin = new GateLoginDto { Capabilities = new GateCapabilities(supportsTracker: true) },
        };
        vm.PrefsResource.AdoptRead(new GatePrefsDto { Revision = "rev-1" });

        await vm.SaveTrackerEnabledAsync(false);
        Assert.Equal("""{"expectedRevision":"rev-1","tracker":{"enabled":false}}""", body);
    }

    [Fact]
    public async Task StartPullAsync_DoesNotOverwriteTerminalSseJobArrivingBeforeJobGet()
    {
        var jobGetStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var jobGetRelease = new TaskCompletionSource<HttpResponseMessage>();
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/pull", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"ok":true}"""));
            }

            if (req.RequestUri!.AbsolutePath.EndsWith("/job", StringComparison.Ordinal))
            {
                jobGetStarted.TrySetResult(true);
                return jobGetRelease.Task;
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new StaffGateViewModel(new DoorkingApiClient(http, store), new GateSseClient(http, store))
        {
            GatePhone = "5550100",
            SupportsServerInitiated = true,
        };

        var pullTask = vm.StartPullAsync("residents");
        await jobGetStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Simulate same-gate terminal SSE job arriving before the pull's /job GET returns.
        vm.ApplyJobEvent(new JobDto { State = "failed", What = "residents", StartedAt = "t1", FinishedAt = "t2", Error = "Boom" });
        jobGetRelease.SetResult(JsonReply("""{"state":"running","what":"residents","log":[]}"""));
        await pullTask;

        Assert.Equal("failed", vm.CurrentJob?.State);
    }

    [Fact]
    public async Task StaffGateViewModel_RefreshCamerasAsync_UpdatesConfiguredCamerasForCurrentGate()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/cameras", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"settings":{"channels":[{"channel":1,"name":"Front"}]}}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new StaffGateViewModel(new DoorkingApiClient(http, store), new GateSseClient(http, store))
        {
            GatePhone = "5550100",
        };

        await vm.RefreshCamerasAsync();
        Assert.Equal("Front", Assert.Single(vm.ConfiguredCameras).Name);
    }

    [Fact]
    public async Task SaveFeaturesAsync_SendsOnlyChangedSwitchAndOmitsOther()
    {
        string? lastBody = null;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                lastBody = await req.Content!.ReadAsStringAsync(ct);
                return JsonReply("""{"revision":"rev-2","features":{"floors":false,"elevators":true}}""");
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
        };
        vm.PrefsResource.AdoptRead(new GatePrefsDto { Revision = "rev-1" });

        await vm.SaveFeaturesAsync(new FeaturesPrefsUpdate(Floors: false));
        Assert.Equal("""{"expectedRevision":"rev-1","features":{"floors":false}}""", lastBody);

        await vm.SaveFeaturesAsync(new FeaturesPrefsUpdate(Elevators: true));
        Assert.Equal("""{"expectedRevision":"rev-2","features":{"elevators":true}}""", lastBody);
    }

    [Fact]
    public void BoardSettingsViewModel_RejectsDraftForLockedSetting()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((_, _) => Task.FromResult(JsonReply("{}"))))
        {
            BaseAddress = new Uri("https://example.test/"),
        };
        var vm = new BoardSettingsViewModel(new DoorkingApiClient(http, store))
        {
            GatePhone = "5550100",
        };
        vm.AllFields.Add(new GateSettingRowDto { Key = "displayLine1", Name = "Line 1", Value = "Hello", Editable = false });

        vm.SetDraftValue("displayLine1", "Changed");
        Assert.Empty(vm.DraftValues);
        Assert.Equal("Hello", vm.GetEffectiveValue("displayLine1"));
    }

    [Fact]
    public void KeyedDraftMap_EnforcesC1AndC2LifecycleRules()
    {
        var map = new KeyedDraftMap<string, string>(StringComparer.Ordinal, StringComparer.Ordinal);
        map.SetEdit("a", "newA", "oldA");
        map.SetEdit("b", "newB", "oldB");

        // Another admin changes "a" to a different value -> "a" ends (dropped=1); "b" stays.
        var dropped = map.ReconcileWithSaved(key => key == "a" ? "otherA" : "oldB");
        Assert.Equal(1, dropped);
        Assert.False(map.TryGetEdit("a", out _));
        Assert.True(map.TryGetEdit("b", out var bVal) && bVal == "newB");

        // Another admin saves "b" equal to our edit -> "b" ends silently (dropped=0).
        dropped = map.ReconcileWithSaved(_ => "newB");
        Assert.Equal(0, dropped);
        Assert.False(map.HasEdits);

        // Typing old value back while a save is in flight stays an edit after AcknowledgeSubmitted.
        map.SetEdit("c", "v1", "v0");
        var submitted = map.BeginSubmit();
        map.SetEdit("c", "v0", "v0");
        Assert.True(map.TryGetEdit("c", out var cVal) && cVal == "v0");
        map.AcknowledgeSubmitted(submitted);
        Assert.True(map.TryGetEdit("c", out cVal) && cVal == "v0");

        // Non-editable field drops on reload without counting as other-admin conflict.
        dropped = map.ReconcileWithSaved(_ => "v0", isEditable: _ => false);
        Assert.Equal(0, dropped);
        Assert.False(map.HasEdits);
    }

    [Fact]
    public void GateLoginDraftState_RevisionSecretsNullEqualsEmptyAndHiddenDrop()
    {
        var secretsClearedCount = 0;
        var draft = new GateLoginDraftState();
        draft.SecretsCleared += () => secretsClearedCount++;
        draft.Reloaded(new GateLoginDto
        {
            Revision = "rev-1",
            ConnType = ConnTypes.DksCellular,
            DksUser = "alice",
            BoardModel = "1835",
            BoardRevision = null,
            MemPlus = null,
        });

        // null == "" for cleared profile fields.
        draft.SetBoardRevision("");
        Assert.Null(draft.BuildUpdateRequest(true).BoardRevision);

        draft.SetBoardModel("");
        draft.SetDksPassword("secret1");
        Assert.Equal("rev-1", draft.BuildUpdateRequest(true).ExpectedRevision);

        // Own 202 answer keeps secret edits even when revision changes.
        draft.Reloaded(new GateLoginDto
        {
            Revision = "rev-2",
            ConnType = ConnTypes.DksCellular,
            DksUser = "alice",
            BoardModel = null,
        }, isOwn202Answer: true);
        Assert.Equal("secret1", draft.DksPassword);
        Assert.Null(draft.BuildUpdateRequest(true).BoardModel);

        // External reload with new revision clears secret edits and notifies UI.
        draft.Reloaded(new GateLoginDto
        {
            Revision = "rev-3",
            ConnType = ConnTypes.DksCellular,
            DksUser = "alice",
            BoardModel = null,
        }, isOwn202Answer: false);
        Assert.Empty(draft.DksPassword);
        Assert.Equal(1, secretsClearedCount);
        Assert.NotNull(draft.DroppedEditsNotice);

        // Switching to a non-SOAP connType drops hidden SOAP edits immediately.
        draft.SetDksUser("bob");
        draft.SetDksPassword("secret2");
        draft.SetConnType(ConnTypes.NetworkTcp);
        draft.SetConnType(ConnTypes.DksCellular);
        Assert.Equal("alice", draft.DksUser);
        Assert.Empty(draft.DksPassword);
        Assert.Equal(2, secretsClearedCount);
    }

    [Fact]
    public async Task SaveGateLoginAsync_200AdoptsInlineBodyWithoutFollowUpGet()
    {
        var store = CreateStore();
        var getLoginCalls = 0;
        string? putBody = null;
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Put && path.EndsWith("/login", StringComparison.Ordinal))
            {
                putBody = await req.Content!.ReadAsStringAsync(ct);
                return JsonReply("""{"changed":true,"checking":false,"revision":"rev-2","dksUser":"bob","connType":"dks_cellular"}""");
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("/login", StringComparison.Ordinal))
            {
                getLoginCalls++;
                return new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError);
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
        };
        var secretsCleared = 0;
        vm.LoginDraft.SecretsCleared += () => secretsCleared++;
        var initial200Login = new GateLoginDto
        {
            Revision = "rev-1",
            ConnType = ConnTypes.DksCellular,
            DksUser = "alice",
        };
        vm.LoginResource.AdoptRead(initial200Login);
        vm.LoginDraft.SetDksUser("bob");
        vm.LoginDraft.SetDksPassword("pw123");

        var reqBody = vm.LoginDraft.Submit(true);
        var result = await vm.SaveGateLoginAsync(reqBody);

        Assert.Equal(SaveGateLoginResult.Committed, result);
        Assert.Equal(0, getLoginCalls);
        Assert.Equal("rev-2", vm.GateLogin?.Revision);
        Assert.Equal("bob", vm.GateLogin?.DksUser);
        Assert.Empty(vm.LoginDraft.DksPassword);
        Assert.Equal(1, secretsCleared);
        Assert.Contains("\"expectedRevision\":\"rev-1\"", putBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveGateLoginAsync_202CorrelatesJobIdAndHandlesUnknownOrDone()
    {
        var store = CreateStore();
        var jobCalls = 0;
        var mode = "done";
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Put && path.EndsWith("/login", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Accepted)
                {
                    Content = new StringContent(
                        """{"checking":true,"jobId":"job-42","revision":"rev-2","dksUser":"alice","connType":"dks_cellular"}""",
                        System.Text.Encoding.UTF8,
                        "application/json"),
                });
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("/job", StringComparison.Ordinal))
            {
                jobCalls++;
                if (mode == "done")
                {
                    return Task.FromResult(JsonReply("""{"id":"job-42","state":"done"}"""));
                }

                return Task.FromResult(JsonReply("""{"id":"other-job","state":"done"}"""));
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("/login", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"revision":"rev-3","dksUser":"alice","dksPasswordSet":true,"connType":"dks_cellular"}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
        };
        var initial202Login = new GateLoginDto { Revision = "rev-1", ConnType = ConnTypes.DksCellular, DksUser = "alice", DksPasswordSet = true };
        vm.LoginResource.AdoptRead(initial202Login);
        vm.LoginDraft.SetMasterCode("1234");
        var resDone = await vm.SaveGateLoginAsync(vm.LoginDraft.Submit(true));
        Assert.Equal(SaveGateLoginResult.Committed, resDone);
        Assert.Equal(1, jobCalls);
        Assert.Empty(vm.LoginDraft.MasterCode);

        // Another job id -> result unknown (never treated as success), login reloaded.
        mode = "other";
        vm.LoginDraft.SetMasterCode("5678");
        var resUnknown = await vm.SaveGateLoginAsync(vm.LoginDraft.Submit(true));
        Assert.Equal(SaveGateLoginResult.Failed, resUnknown);
        Assert.Contains("Could not confirm", vm.WarningMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SaveGateLoginAsync_409SettingsChangedReloadsAndKeepsSurvivingEdits()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Put && path.EndsWith("/login", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
                {
                    Content = new StringContent(
                        """{"error":"Settings changed.","code":"SETTINGS_CHANGED"}""",
                        System.Text.Encoding.UTF8,
                        "application/json"),
                });
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("/login", StringComparison.Ordinal))
            {
                // Another admin changed DksUser only; DksPhone is untouched.
                return Task.FromResult(JsonReply("""{"revision":"rev-2","dksUser":"charlie","dksPhone":"5550100","connType":"dks_cellular"}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
        };
        var initial409Login = new GateLoginDto
        {
            Revision = "rev-1",
            ConnType = ConnTypes.DksCellular,
            DksUser = "alice",
            DksPasswordSet = true,
            DksPhone = "5550100",
        };
        vm.LoginResource.AdoptRead(initial409Login);
        vm.LoginDraft.SetDksUser("bob");
        vm.LoginDraft.SetDksPhone("5550199");

        var result = await vm.SaveGateLoginAsync(vm.LoginDraft.Submit(true));
        Assert.Equal(SaveGateLoginResult.Failed, result);
        Assert.Equal("charlie", vm.LoginDraft.DksUser);
        Assert.Equal("5550199", vm.LoginDraft.DksPhone);
        Assert.Equal("rev-2", vm.GateLogin?.Revision);
    }

    [Fact]
    public async Task BoardSettingsViewModel_FailedPrefsReloadPreservesLastGoodPrefs()
    {
        var store = CreateStore();
        var failPrefs = false;
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (path.EndsWith("/settings", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"revision":"srev-1","pulled":"2026-01-01","saved":"2026-01-01","systemFamily":"series30","fields":[{"key":"f1","name":"Field 1","group":"G","value":"v1","editable":true}]}"""));
            }

            if (path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                if (failPrefs)
                {
                    return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError));
                }

                return Task.FromResult(JsonReply("""{"revision":"prev-1","relayLabels":{"1":"Main Gate"}}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new BoardSettingsViewModel(new DoorkingApiClient(http, store));
        await vm.LoadAsync("5550100");
        Assert.Equal("Main Gate", vm.GetEffectiveRelayLabel(1));

        failPrefs = true;
        await vm.RefreshAsync();
        Assert.Equal("Main Gate", vm.GetEffectiveRelayLabel(1));
        Assert.Equal("prev-1", vm.Prefs?.Revision);
    }

    [Fact]
    public async Task SaveGateConfigEditsAsync_409ReloadKeepsOnlyEditedFieldAndShowsOtherAdminsField()
    {
        var store = CreateStore();
        var putBodies = new List<string>();
        var putCount = 0;
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Put && path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                putBodies.Add(await req.Content!.ReadAsStringAsync(ct));
                putCount++;
                if (putCount == 1)
                {
                    return new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
                    {
                        Content = new StringContent(
                            """{"error":"Settings changed.","code":"SETTINGS_CHANGED"}""",
                            System.Text.Encoding.UTF8,
                            "application/json"),
                    };
                }

                return JsonReply("""{"revision":"rev-3","gateConfig":{"siteName":"Edited Site","memorySize":"2000","areaCodes":"10 Area Codes","antiPassBack":"N","interface1816":"N"}}""");
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                // Admin B changed memorySize to 2000; siteName is untouched.
                return JsonReply("""{"revision":"rev-2","gateConfig":{"siteName":"Old Site","memorySize":"2000","areaCodes":"10 Area Codes","antiPassBack":"N","interface1816":"N"}}""");
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
        };
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-1",
            GateConfig = new GateConfigDto
            {
                SiteName = "Old Site",
                MemorySize = "1000",
                AreaCodes = "10 Area Codes",
                AntiPassBack = "N",
                Interface1816 = "N",
            },
        });

        vm.SetGateConfigField("siteName", "Edited Site");
        await vm.SaveGateConfigEditsAsync();

        // Reloaded Admin B's memorySize while keeping Admin A's siteName edit.
        Assert.Equal("2000", vm.GetEffectiveGateConfigField("memorySize"));
        Assert.Equal("Edited Site", vm.GetEffectiveGateConfigField("siteName"));

        await vm.SaveGateConfigEditsAsync();
        Assert.Equal(2, putBodies.Count);
        Assert.Contains("\"siteName\":\"Edited Site\"", putBodies[1], StringComparison.Ordinal);
        Assert.DoesNotContain("\"memorySize\"", putBodies[1], StringComparison.Ordinal);
        Assert.Contains("\"expectedRevision\":\"rev-2\"", putBodies[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ToggleTrackerExpansionAsync_409SettingsChangedReloadsPrefsAndShowsError()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Put && path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
                {
                    Content = new StringContent(
                        """{"error":"Settings changed.","code":"SETTINGS_CHANGED"}""",
                        System.Text.Encoding.UTF8,
                        "application/json"),
                });
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"revision":"rev-2","tracker":{"enabled":true,"tracker1":false,"tracker2":true}}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new StaffGateViewModel(new DoorkingApiClient(http, store), new GateSseClient(new HttpClient(), store))
        {
            GatePhone = "5550100",
            Prefs = new GatePrefsDto
            {
                Revision = "rev-1",
                Tracker = new GateTrackerDto { Enabled = true, Tracker1 = true, Tracker2 = false },
            },
        };
        vm.ApplyGateConnection(new GateInfoDto
        {
            PhoneNumber = "5550100",
            Role = "admin",
            Capabilities = new GateCapabilities { SupportsTracker = true },
        });

        await vm.ToggleTrackerExpansionAsync(1, false);
        Assert.Equal("rev-2", vm.Prefs?.Revision);
        Assert.True(vm.Prefs?.Tracker?.Tracker2);
        Assert.Contains("Settings changed.", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("reloaded", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Architecture_ResourcePutsRestrictedToOwnerViewModels()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Doorking.slnx")) && !Directory.Exists(Path.Combine(dir.FullName, "src", "Doorking.Core")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var srcRoot = Path.Combine(dir.FullName, "src");
        var allowedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "DoorkingApiClient.cs",
            "GateResources.cs",
        };
        string[] forbiddenCalls =
        [
            "_api.UpdatePrefsAsync(",
            "_api.SaveSettingsAsync(",
            "_api.UpdateGateLoginAsync(",
            "_api.SaveCamerasAsync(",
            "_api.DeleteCamerasAsync(",
            "_api.UpdateGateEmailAsync(",
            "_api.DeleteGateEmailAsync(",
        ];
        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = Path.GetFileName(file);
            if (allowedFiles.Contains(name))
            {
                continue;
            }

            var text = File.ReadAllText(file);
            foreach (var call in forbiddenCalls)
            {
                if (text.Contains(call, StringComparison.Ordinal))
                {
                    violations.Add($"{file} calls {call}");
                }
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public async Task GateSwitchClearsGateConfigDraft_AndFirstFailedPrefsReadBlocksWrites()
    {
        var store = CreateStore();
        var putCount = 0;
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Put && path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                putCount++;
                return Task.FromResult(JsonReply("""{"revision":"rev-2"}"""));
            }

            if (path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
        };

        // edits on Gate A must not survive switching to Gate B.
        vm.SetGateConfigField("siteName", "Gate A Draft");
        vm.GatePhone = "5550200";
        Assert.Equal(string.Empty, vm.GetEffectiveGateConfigField("siteName"));

        // failed initial /prefs read blocks all /prefs writes (0 PUTs).
        await vm.LoadAsync("5550200");
        Assert.True(vm.HasPrefsLoadError);

        vm.SetAlertRuleField("repeatedDenied.enabled", "true");
        await vm.SaveAlertEditsAsync();
        vm.AddDeviceAssociationDraft(new DeviceRangeDto { Name = "R", From = "1", To = "2" });
        await vm.SaveDeviceAssociationEditsAsync();
        vm.SetPortalField("enabled", "false");
        await vm.SavePortalEditsAsync();
        Assert.Equal(0, putCount);
        Assert.Contains("Retry loading", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ActivateBridgeSendsExpectedRevision_AndTrailingSpaceSaveHasNoFalseConflict()
    {
        var store = CreateStore();
        string? loginPutBody = null;
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Put && path.EndsWith("/login", StringComparison.Ordinal))
            {
                loginPutBody = await req.Content!.ReadAsStringAsync(ct);
                return JsonReply("""{"changed":true,"checking":false,"revision":"lrev-2","connType":"serial_bridge"}""");
            }

            if (req.Method == HttpMethod.Put && path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return JsonReply("""{"revision":"prev-2","gateConfig":{"siteName":"North Gate","memorySize":"1000","areaCodes":"10 Area Codes","antiPassBack":"N","interface1816":"N"}}""");
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
        };
        var login = new GateLoginDto { Revision = "lrev-1", ConnType = ConnTypes.DksCellular, DksUser = "alice", DksPasswordSet = true };
        vm.LoginResource.Reset("5550100");
        vm.LoginResource.AdoptRead(login);

        var res = await vm.ActivateBridgeAsync("br-1", vm.DisplayedLoginRevision);
        Assert.Equal(SaveGateLoginResult.Committed, res);
        Assert.Contains("\"expectedRevision\":\"lrev-1\"", loginPutBody, StringComparison.Ordinal);

        // trailing-space Site Name save must not show a false "another change was saved" warning.
        vm.WarningMessage = null;
        vm.PrefsResource.Reset("5550100");
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "prev-1",
            GateConfig = new GateConfigDto { SiteName = "Old", MemorySize = "1000", AreaCodes = "10 Area Codes", AntiPassBack = "N", Interface1816 = "N" },
        });
        vm.SetGateConfigField("siteName", "North Gate ");
        await vm.SaveGateConfigEditsAsync();
        Assert.Null(vm.WarningMessage);
    }

    [Fact]
    public async Task KeyedDraftMap_SecretEndsOnRevisionChange_AndOlderGetIgnoredAfterSave()
    {
        // secret edit ends when revision changes even with unchanged mask.
        var map = new KeyedDraftMap<string, string>(StringComparer.Ordinal, StringComparer.Ordinal);
        var secrets = new HashSet<string>(StringComparer.Ordinal) { "password" };
        map.SetEdit("password", "newPw1", "******");
        var dropped = map.ReconcileWithSaved(
            _ => "******",
            secretKeys: secrets,
            revisionChanged: true,
            isOwn202Answer: false);
        Assert.Equal(1, dropped);
        Assert.False(map.HasEdits);

        // older in-flight GET must not overwrite a newer PUT answer.
        var releaseGet = new TaskCompletionSource<GatePrefsDto>();
        var resource = new VersionedResource<GatePrefsDto>(
            "5550100",
            "gate preferences",
            p => p.Revision,
            (_, _) => releaseGet.Task);
        resource.AdoptRead(new GatePrefsDto { Revision = "rev-1" });

        var getTask = resource.LoadAsync();
        await resource.SaveAsync(
            "rev-1",
            (_, _) => Task.FromResult(new GatePrefsDto { Revision = "rev-2" }),
            reply => reply);
        Assert.Equal("rev-2", resource.Snapshot?.Revision);

        releaseGet.SetResult(new GatePrefsDto { Revision = "rev-1" });
        var adoptedOld = await getTask;
        Assert.False(adoptedOld);
        Assert.Equal("rev-2", resource.Snapshot?.Revision);
    }

    [Fact]
    public void BoardSettingsViewModel_SharedPrefsAdoptReconcilesRelayDraft()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((_, _) => Task.FromResult(JsonReply("{}"))))
        {
            BaseAddress = new Uri("https://example.test/"),
        };
        var vm = new BoardSettingsViewModel(new DoorkingApiClient(http, store))
        {
            GatePhone = "5550100",
        };
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-1",
            RelayLabels = new Dictionary<string, string> { ["1"] = "Old Gate" },
        });
        vm.SetRelayNameDraft(1, "Admin A Gate");
        Assert.Equal("Admin A Gate", vm.GetEffectiveRelayLabel(1));

        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-2",
            RelayLabels = new Dictionary<string, string> { ["1"] = "Admin B Gate" },
        });
        Assert.Equal("Admin B Gate", vm.GetEffectiveRelayLabel(1));
        Assert.Contains("relay name", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SharedGateResourceRegistry_PropagatesSaveBetweenViewModels()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Put && path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"revision":"rev-2","relayLabels":{"1":"New Name"}}"""));
            }

            return Task.FromResult(JsonReply("""{"revision":"rev-1","relayLabels":{"1":"Old Name"}}"""));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var api = new DoorkingApiClient(http, store);
        var registry = new GateResourceRegistry(api);
        var sysVm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry(), resources: registry) { GatePhone = "5550100" };
        var boardVm = new BoardSettingsViewModel(api, registry) { GatePhone = "5550100" };
        var staffVm = new StaffGateViewModel(api, new GateSseClient(new HttpClient(), store), registry) { GatePhone = "5550100" };

        await registry.ForGate("5550100").Prefs.LoadAsync();
        Assert.Equal("rev-1", sysVm.Prefs?.Revision);
        Assert.Equal("rev-1", boardVm.Prefs?.Revision);

        // Save through BoardSettingsViewModel updates SystemSettingsViewModel automatically via shared GateResources.
        await boardVm.SaveRelayLabelsAsync(new Dictionary<string, string> { ["1"] = "New Name" });
        Assert.Equal("rev-2", sysVm.Prefs?.Revision);
        Assert.Equal("New Name", boardVm.GetEffectiveRelayLabel(1));
        Assert.Same(sysVm.Resources, boardVm.Resources);
        Assert.Same(sysVm.Resources.Prefs, registry.ForGate("5550100").Prefs);
        Assert.NotNull(staffVm);
    }

    [Fact]
    public async Task ClaimBridgeWithAssignRequiresLoginBaselineAndSendsExpectedRevision()
    {
        var store = CreateStore();
        string? claimBody = null;
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Post && path.EndsWith("/bridges", StringComparison.Ordinal))
            {
                claimBody = await req.Content!.ReadAsStringAsync(ct);
                return JsonReply("""{"bridge":{"id":"br-1","name":"North"}}""");
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("/login", StringComparison.Ordinal))
            {
                return JsonReply("""{"revision":"lrev-2","connType":"serial_bridge","bridge":{"id":"br-1","name":"North"}}""");
            }

            return JsonReply("""{"bridges":[]}""");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
        };

        // Without loaded login baseline, assign=true refuses to post.
        var denied = await vm.ClaimBridgeAsync("br-1", "North", "ABCD-1234", assign: true, basedOn: vm.DisplayedLoginRevision);
        Assert.Equal(ClaimBridgeResult.Failed, denied);
        Assert.Null(claimBody);

        vm.LoginResource.AdoptRead(new GateLoginDto { Revision = "lrev-1", ConnType = ConnTypes.DksCellular, DksUser = "alice", DksPasswordSet = true });
        var ok = await vm.ClaimBridgeAsync("br-1", "North", "ABCD-1234", assign: true, basedOn: vm.DisplayedLoginRevision);
        Assert.Equal(ClaimBridgeResult.Claimed, ok);
        Assert.Contains("\"expectedRevision\":\"lrev-1\"", claimBody, StringComparison.Ordinal);
        Assert.Equal("lrev-2", vm.LoginResource.Snapshot?.Revision);
    }

    [Fact]
    public async Task FakeServer_Alerts_PerFieldAndEmailKeyedDrafts_Survive409AndMerge()
    {
        var store = CreateStore();
        var serverRev = 1;
        var lastPut = string.Empty;
        var threshold = 4;
        var window = 10;
        var recipients = new List<(string Email, string Label)> { ("a@example.test", "A") };

        string BuildPrefsJson() => $$"""
            {
              "revision": "rev-{{serverRev}}",
              "alerts": {
                "repeatedDenied": { "enabled": true, "threshold": {{threshold}}, "windowMinutes": {{window}} },
                "extraRecipients": [{{string.Join(',', recipients.Select(r => $$"""{"email":"{{r.Email}}","label":"{{r.Label}}","categories":["gate_failures"]}"""))}}]
              }
            }
            """;

        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Get && path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return JsonReply(BuildPrefsJson());
            }

            if (req.Method == HttpMethod.Put && path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                lastPut = await req.Content!.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(lastPut);
                var exp = doc.RootElement.TryGetProperty("expectedRevision", out var er) ? er.GetString() : null;
                if (exp != $"rev-{serverRev}")
                {
                    return new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
                    {
                        Content = new StringContent("""{"error":"Settings changed.","code":"SETTINGS_CHANGED"}""", System.Text.Encoding.UTF8, "application/json"),
                    };
                }

                serverRev++;
                return JsonReply(BuildPrefsJson());
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        await vm.RefreshPrefsOnlyAsync();

        // Admin A edits threshold + adds c@example.test. Admin B saves window=30 + adds b@example.test.
        vm.SetAlertRuleField("repeatedDenied.threshold", "7");
        vm.SetAlertRecipientDraft(new AlertExtraRecipient { Email = "c@example.test", Label = "C", Categories = ["gate_failures"] });
        window = 30;
        recipients.Add(("b@example.test", "B"));
        serverRev = 2;

        // First save hits 409 and reloads B's changes while keeping A's untouched-by-B edits.
        await vm.SaveAlertEditsAsync();
        Assert.Equal("rev-2", vm.PrefsResource.Snapshot?.Revision);

        await vm.SaveAlertEditsAsync();
        Assert.Contains("\"threshold\":7", lastPut, StringComparison.Ordinal);
        Assert.Contains("\"windowMinutes\":30", lastPut, StringComparison.Ordinal);
        Assert.Contains("b@example.test", lastPut, StringComparison.Ordinal);
        Assert.Contains("c@example.test", lastPut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FakeServer_DeviceAssociation_ContentKeyedDrafts_Survive409AndMerge()
    {
        var store = CreateStore();
        var serverRev = 1;
        var lastPut = string.Empty;
        var ranges = new List<DeviceRangeDto> { new() { Name = "Base", From = "100", To = "199" } };

        string BuildPrefsJson() => $$"""
            {
              "revision": "rev-{{serverRev}}",
              "deviceAssociation": [{{string.Join(',', ranges.Select(r => $$"""{"name":"{{r.Name}}","from":"{{r.From}}","to":"{{r.To}}"}"""))}}]
            }
            """;

        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Get && path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return JsonReply(BuildPrefsJson());
            }

            if (req.Method == HttpMethod.Put && path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                lastPut = await req.Content!.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(lastPut);
                var exp = doc.RootElement.TryGetProperty("expectedRevision", out var er) ? er.GetString() : null;
                if (exp != $"rev-{serverRev}")
                {
                    return new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
                    {
                        Content = new StringContent("""{"error":"Settings changed.","code":"SETTINGS_CHANGED"}""", System.Text.Encoding.UTF8, "application/json"),
                    };
                }

                serverRev++;
                return JsonReply(BuildPrefsJson());
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        await vm.RefreshPrefsOnlyAsync();

        vm.AddDeviceAssociationDraft(new DeviceRangeDto { Name = "AdminA", From = "300", To = "399" });
        ranges.Add(new DeviceRangeDto { Name = "AdminB", From = "200", To = "299" });
        serverRev = 2;

        await vm.SaveDeviceAssociationEditsAsync();
        Assert.Equal("rev-2", vm.PrefsResource.Snapshot?.Revision);

        await vm.SaveDeviceAssociationEditsAsync();
        Assert.Contains("\"name\":\"AdminB\"", lastPut, StringComparison.Ordinal);
        Assert.Contains("\"name\":\"AdminA\"", lastPut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FakeServer_ResidentPortal_PerFieldDrafts_Survive409AndSendOnlyEditedFields()
    {
        var store = CreateStore();
        var serverRev = 1;
        var lastPut = string.Empty;
        var buzzEnabled = true;
        var allowRequests = true;

        string BuildPrefsJson() => $$"""
            {
              "revision": "rev-{{serverRev}}",
              "residentPortal": {
                "enabled": true,
                "buzzEnabled": {{buzzEnabled.ToString().ToLowerInvariant()}},
                "allowRequests": {{allowRequests.ToString().ToLowerInvariant()}}
              }
            }
            """;

        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Get && path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return JsonReply(BuildPrefsJson());
            }

            if (req.Method == HttpMethod.Put && path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                lastPut = await req.Content!.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(lastPut);
                var exp = doc.RootElement.TryGetProperty("expectedRevision", out var er) ? er.GetString() : null;
                if (exp != $"rev-{serverRev}")
                {
                    return new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
                    {
                        Content = new StringContent("""{"error":"Settings changed.","code":"SETTINGS_CHANGED"}""", System.Text.Encoding.UTF8, "application/json"),
                    };
                }

                serverRev++;
                return JsonReply(BuildPrefsJson());
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.ApplyOpenableRelays([0, 1, 2]);
        await vm.RefreshPrefsOnlyAsync();

        // Admin A disables buzzEnabled; Admin B disables allowRequests.
        vm.SetPortalField("buzzEnabled", "False");
        allowRequests = false;
        serverRev = 2;

        await vm.SavePortalEditsAsync();
        Assert.Equal("rev-2", vm.PrefsResource.Snapshot?.Revision);
        Assert.Equal("False", vm.GetEffectivePortalField("allowRequests"));
        Assert.Equal("False", vm.GetEffectivePortalField("buzzEnabled"));

        await vm.SavePortalEditsAsync();
        Assert.Contains("\"buzzEnabled\":false", lastPut, StringComparison.Ordinal);
        Assert.DoesNotContain("\"allowRequests\"", lastPut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeviceAssociation_InvalidOrUnfinishedRowStaysInDraftAndBlocksSave()
    {
        var store = CreateStore();
        var putCount = 0;
        string? lastPut = null;
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Get && path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return JsonReply("""{"revision":"rev-1","deviceAssociation":[]}""");
            }

            if (req.Method == HttpMethod.Put && path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                putCount++;
                lastPut = await req.Content!.ReadAsStringAsync(ct);
                return JsonReply("""{"revision":"rev-2","deviceAssociation":[{"name":"Gate|North","from":"100","to":"199"}]}""");
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        await vm.RefreshPrefsOnlyAsync();

        // Unfinished row stays in the draft as typed; Save blocks with an error and 0 PUTs.
        var unfinished = new DeviceRangeDto { Name = "Gate|North", From = "100", To = "" };
        vm.AddDeviceAssociationDraft(unfinished);
        await vm.SaveDeviceAssociationEditsAsync();
        Assert.Equal(0, putCount);
        Assert.False(string.IsNullOrWhiteSpace(vm.ErrorMessage));
        Assert.Single(vm.GetEffectiveDeviceAssociations());
        Assert.Equal("Gate|North", vm.GetEffectiveDeviceAssociations()[0].Name);
        Assert.Equal("", vm.GetEffectiveDeviceAssociations()[0].To);

        var draftRow = Assert.Single(vm.GetVisibleDeviceAssociationRows());

        // From > To also stays in the draft and blocks Save.
        vm.UpdateDeviceAssociationRow(draftRow.Id, "Gate|North", "200", "100");
        await vm.SaveDeviceAssociationEditsAsync();
        Assert.Equal(0, putCount);
        Assert.Contains("greater than", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Single(vm.GetEffectiveDeviceAssociations());

        // Fixing the range (keeping '|' in name) succeeds and sends the row intact.
        vm.UpdateDeviceAssociationRow(draftRow.Id, "Gate|North", "100", "199");
        await vm.SaveDeviceAssociationEditsAsync();
        Assert.Equal(1, putCount);
        Assert.Contains("Gate|North", lastPut, StringComparison.Ordinal);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public void DraftEncoding_PipeCharacterInAlertRecipientLabelPreservesCategories()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((_, _) => Task.FromResult(JsonReply("{}"))))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.Prefs = new GatePrefsDto { Revision = "rev-1" };
        vm.SetAlertRecipientDraft(new AlertExtraRecipient
        {
            Email = "ops@example.test",
            Label = "Ops | Night",
            Categories = [AlertCategories.GateFailures, AlertCategories.RepeatedDenied],
        });

        var recipients = vm.GetEffectiveAlertRecipients();
        var item = Assert.Single(recipients);
        Assert.Equal("Ops | Night", item.Label);
        Assert.Contains(AlertCategories.GateFailures, item.Categories);
        Assert.Contains(AlertCategories.RepeatedDenied, item.Categories);
    }

    [Fact]
    public async Task SignOutAndDifferentUserClearSharedResourcesAndReattachViewModels()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://server-a.example.test/",
            Token: "tok-alice"));
        using var authHandler = new DoorkingAuthHandler(store)
        {
            InnerHandler = new FuncHandler((req, _) =>
            {
                var path = req.RequestUri?.AbsolutePath ?? string.Empty;
                if (path.EndsWith("/sign-out", StringComparison.Ordinal))
                {
                    return Task.FromResult(JsonReply("""{"ok":true}"""));
                }

                return Task.FromResult(JsonReply("{}"));
            }),
        };
        using var http = new HttpClient(authHandler) { BaseAddress = new Uri("https://server-a.example.test/") };
        var api = new DoorkingApiClient(http, store);
        var registry = new GateResourceRegistry(api);
        using var shell = new AppShellViewModel(api, store, authHandler, registry);

        var sysVm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry(), shell, registry) { GatePhone = "5550100" };
        var boardVm = new BoardSettingsViewModel(api, registry) { GatePhone = "5550100" };
        var oldResources = registry.ForGate("5550100");
        oldResources.Prefs.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-alice",
            GateConfig = new GateConfigDto { SiteName = "Alice Gate" },
        });
        sysVm.SetGateConfigField("siteName", "Alice Draft");
        boardVm.SetRelayNameDraft(0, "Alice Relay");

        shell.Session = new SessionResponse { LoggedIn = true, User = "alice" };
        await shell.SignOutAsync();

        var afterSignOut = registry.ForGate("5550100");
        Assert.NotSame(oldResources, afterSignOut);
        Assert.Null(afterSignOut.Prefs.Data);
        Assert.Null(sysVm.Prefs);
        Assert.Null(boardVm.Prefs);
        Assert.Equal(string.Empty, sysVm.GetEffectiveGateConfigField("siteName"));
        Assert.Empty(sysVm.GateConfigDraft.SnapshotValues());

        // Switching directly to another user on the same session also clears cached resources.
        afterSignOut.Prefs.AdoptRead(new GatePrefsDto { Revision = "rev-bob-old" });
        shell.Session = new SessionResponse { LoggedIn = true, User = "bob" };
        shell.Session = new SessionResponse { LoggedIn = true, User = "carol" };

        var afterUserSwitch = registry.ForGate("5550100");
        Assert.NotSame(afterSignOut, afterUserSwitch);
        Assert.Null(afterUserSwitch.Prefs.Data);
    }

    [Fact]
    public async Task SamePhoneOnDifferentServerClearsSharedResources()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://server-a.example.test/",
            Token: "tok-a"));
        using var authHandler = new DoorkingAuthHandler(store) { InnerHandler = new FuncHandler((_, _) => Task.FromResult(JsonReply("{}"))) };
        using var http = new HttpClient(authHandler) { BaseAddress = new Uri("https://server-a.example.test/") };
        var api = new DoorkingApiClient(http, store);
        var registry = new GateResourceRegistry(api);
        using var shell = new AppShellViewModel(api, store, authHandler, registry);

        var serverAResources = registry.ForGate("5550100");
        serverAResources.Login.AdoptRead(new GateLoginDto { Revision = "login-a", DksUser = "user-a" });
        serverAResources.Prefs.AdoptRead(new GatePrefsDto { Revision = "prefs-a" });

        // Changing server URL in session store clears cached resources for the same phone number.
        await store.SaveAsync(store.Current with { ServerUrl = "https://server-b.example.test/" });

        var serverBResources = registry.ForGate("5550100");
        Assert.NotSame(serverAResources, serverBResources);
        Assert.Null(serverBResources.Login.Data);
        Assert.Null(serverBResources.Prefs.Data);
        Assert.Null(serverAResources.Login.Data);
    }

    [Fact]
    public async Task LateGetAndPutAnswersAfterClearAreDropped()
    {
        var getGate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var putGate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Get)
            {
                return getGate.Task;
            }

            if (req.Method == HttpMethod.Put)
            {
                return putGate.Task;
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var api = new DoorkingApiClient(http, store);
        var registry = new GateResourceRegistry(api);
        var res = registry.ForGate("5550100");
        res.Prefs.AdoptRead(new GatePrefsDto { Revision = "rev-1" });

        var inFlightGet = res.Prefs.LoadAsync();
        var inFlightPut = res.SavePrefsAsync(new GatePrefsUpdate { RequireStrongAdmin = true }, "rev-1");

        registry.Clear();

        getGate.SetResult(JsonReply("""{"revision":"rev-stale-get","gateConfig":{"siteName":"Stale GET"}}"""));
        putGate.SetResult(JsonReply("""{"revision":"rev-stale-put","gateConfig":{"siteName":"Stale PUT"}}"""));

        var loaded = await inFlightGet;
        var saved = await inFlightPut;

        Assert.False(loaded);
        Assert.False(saved.Succeeded);
        Assert.Null(res.Prefs.Data);
        Assert.Null(registry.ForGate("5550100").Prefs.Data);
    }

    [Fact]
    public void DetachStopsEventsAndReattachReconcilesWithCurrentBaseline()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((_, _) => Task.FromResult(JsonReply("{}"))))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var api = new DoorkingApiClient(http, store);
        var registry = new GateResourceRegistry(api);
        var sysVm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry(), resources: registry) { GatePhone = "5550100" };
        var boardVm = new BoardSettingsViewModel(api, registry) { GatePhone = "5550100" };

        var res = registry.ForGate("5550100");
        res.Prefs.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-1",
            GateConfig = new GateConfigDto { SiteName = "Initial Site", MemorySize = "1000" },
            RelayLabels = new Dictionary<string, string>(StringComparer.Ordinal) { ["0"] = "Old Relay" },
        });
        sysVm.SetGateConfigField("siteName", "My Site Draft");
        sysVm.SetGateConfigField("memorySize", "2000");
        boardVm.SetRelayNameDraft(0, "My Relay Draft");

        // Detach both view models: changes and Clear() must not reach them.
        sysVm.DetachResourceEvents();
        boardVm.DetachResourceEvents();

        res.Prefs.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-2",
            GateConfig = new GateConfigDto { SiteName = "Other Admin Site", MemorySize = "1000" },
            RelayLabels = new Dictionary<string, string>(StringComparer.Ordinal) { ["0"] = "Other Admin Relay" },
        });
        Assert.Equal("rev-1", sysVm.Prefs?.Revision);
        Assert.Equal("rev-1", boardVm.Prefs?.Revision);

        // Reattach: shows current data and reconciles own drafts (conflicting field dropped, unrelated kept).
        sysVm.AttachResourceEvents();
        boardVm.AttachResourceEvents();

        Assert.Equal("rev-2", sysVm.Prefs?.Revision);
        Assert.Equal("Other Admin Site", sysVm.GetEffectiveGateConfigField("siteName"));
        Assert.Equal("2000", sysVm.GetEffectiveGateConfigField("memorySize"));
        Assert.Equal("rev-2", boardVm.Prefs?.Revision);
        Assert.Equal("Other Admin Relay", boardVm.GetEffectiveRelayLabel(0));
    }

    [Fact]
    public async Task DelayedLoginPutAcrossClearIsDropped()
    {
        var putGate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Put && path.EndsWith("/login", StringComparison.Ordinal))
            {
                return putGate.Task;
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var api = new DoorkingApiClient(http, store);
        var registry = new GateResourceRegistry(api);
        var vm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry(), resources: registry) { GatePhone = "5550100" };
        var oldRes = registry.ForGate("5550100");
        oldRes.Login.AdoptRead(new GateLoginDto
        {
            Revision = "lrev-1",
            ConnType = ConnTypes.DksCellular,
            DksUser = "alice",
            DksPasswordSet = true,
        });
        vm.LoginDraft.SetDksUser("alice-new");

        var saveTask = vm.SaveGateLoginAsync(new GateLoginUpdateRequest { DksUser = "alice-new" });
        registry.Clear();

        putGate.SetResult(JsonReply("""{"ok":true,"checking":false,"login":{"revision":"lrev-stale","connType":"dks_cellular","dksUser":"alice-new","dksPasswordSet":true}}"""));
        var result = await saveTask;

        Assert.Equal(SaveGateLoginResult.Failed, result);
        Assert.Null(oldRes.Login.Data);
        Assert.Null(registry.ForGate("5550100").Login.Data);
        Assert.Null(vm.GateLogin);
    }

    public enum SettingsFormKind
    {
        BoardSettings,
        RelayLabels,
        GateConfig,
        ResidentPortal,
        Alerts,
        DeviceAssociation,
        GateLogin,
    }

    [Theory]
    [InlineData(SettingsFormKind.BoardSettings)]
    [InlineData(SettingsFormKind.RelayLabels)]
    [InlineData(SettingsFormKind.GateConfig)]
    [InlineData(SettingsFormKind.ResidentPortal)]
    [InlineData(SettingsFormKind.Alerts)]
    [InlineData(SettingsFormKind.DeviceAssociation)]
    [InlineData(SettingsFormKind.GateLogin)]
    public async Task AllForms_FirstLoadFailed_SendsZeroPuts(SettingsFormKind form)
    {
        var putCount = 0;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Put)
            {
                putCount++;
            }

            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent("""{"error":"Down"}""", System.Text.Encoding.UTF8, "application/json"),
            });
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var api = new DoorkingApiClient(http, store);
        var registry = new GateResourceRegistry(api);
        var boardVm = new BoardSettingsViewModel(api, registry) { GatePhone = "5550100", SystemFamily = SystemFamilies.Series30 };
        var sysVm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry(), resources: registry) { GatePhone = "5550100" };

        await SaveFormEditAsync(form, boardVm, sysVm, "A");
        Assert.Equal(0, putCount);
    }

    [Theory]
    [InlineData(SettingsFormKind.BoardSettings)]
    [InlineData(SettingsFormKind.RelayLabels)]
    [InlineData(SettingsFormKind.GateConfig)]
    [InlineData(SettingsFormKind.ResidentPortal)]
    [InlineData(SettingsFormKind.Alerts)]
    [InlineData(SettingsFormKind.DeviceAssociation)]
    [InlineData(SettingsFormKind.GateLogin)]
    public async Task AllForms_OwnerHasNewerUnhandledSnapshot_SendsZeroPuts(SettingsFormKind form)
    {
        var putCount = 0;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Put)
            {
                putCount++;
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var api = new DoorkingApiClient(http, store);
        var registry = new GateResourceRegistry(api);
        var boardVm = new BoardSettingsViewModel(api, registry) { GatePhone = "5550100", SystemFamily = SystemFamilies.Series30 };
        var sysVm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry(), resources: registry) { GatePhone = "5550100" };
        sysVm.ApplyOpenableRelays([0, 1, 2]);
        var res = registry.ForGate("5550100");

        SeedFormBaseline(res, "rev-1");
        boardVm.DetachResourceEvents();
        sysVm.DetachResourceEvents();

        // Owner advances to rev-2 while the form is detached and still shows rev-1.
        SeedFormBaseline(res, "rev-2");

        await SaveFormEditAsync(form, boardVm, sysVm, "A");
        Assert.Equal(0, putCount);
    }

    [Theory]
    [InlineData(SettingsFormKind.BoardSettings)]
    [InlineData(SettingsFormKind.RelayLabels)]
    [InlineData(SettingsFormKind.GateConfig)]
    [InlineData(SettingsFormKind.ResidentPortal)]
    [InlineData(SettingsFormKind.Alerts)]
    [InlineData(SettingsFormKind.DeviceAssociation)]
    [InlineData(SettingsFormKind.GateLogin)]
    public async Task AllForms_409Conflict_OtherFieldSurvives_SameFieldEnds(SettingsFormKind form)
    {
        var store = CreateStore();
        var serverRev = 1;
        var bValueX = "init-x";
        var bValueY = "init-y";
        var putBodies = new List<string>();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Put)
            {
                var body = await req.Content!.ReadAsStringAsync(ct);
                putBodies.Add(body);
                if (body.Contains($"\"expectedRevision\":\"rev-{serverRev}\"", StringComparison.Ordinal))
                {
                    serverRev++;
                    return JsonReply(BuildServerPayload(path, $"rev-{serverRev}", bValueX, bValueY));
                }

                return new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
                {
                    Content = new StringContent(
                        """{"error":"Settings changed.","code":"SETTINGS_CHANGED"}""",
                        System.Text.Encoding.UTF8,
                        "application/json"),
                };
            }

            return JsonReply(BuildServerPayload(path, $"rev-{serverRev}", bValueX, bValueY));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var api = new DoorkingApiClient(http, store);
        var registry = new GateResourceRegistry(api);
        var boardVm = new BoardSettingsViewModel(api, registry) { GatePhone = "5550100", SystemFamily = SystemFamilies.Series30 };
        var sysVm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry(), resources: registry) { GatePhone = "5550100" };
        sysVm.ApplyOpenableRelays([0, 1, 2]);
        var res = registry.ForGate("5550100");
        SeedFormBaseline(res, "rev-1", bValueX, bValueY);

        // Case 1: Admin B changes Y; Admin A edits X -> 409 reloads Y, A's X survives and second PUT sends rev-2.
        bValueY = "b-y";
        serverRev = 2;
        await SaveFormEditAsync(form, boardVm, sysVm, "a-x");
        await SaveFormEditAsync(form, boardVm, sysVm, null);

        Assert.Equal(2, putBodies.Count);
        Assert.Contains("\"expectedRevision\":\"rev-1\"", putBodies[0], StringComparison.Ordinal);
        Assert.Contains("\"expectedRevision\":\"rev-2\"", putBodies[1], StringComparison.Ordinal);

        // Case 2: Admin B changes X; Admin A edits X -> 409 reloads B's X and ends A's conflicting edit.
        bValueX = "b-x";
        serverRev = 4;
        await SaveFormEditAsync(form, boardVm, sysVm, "stale-a-x");
        AssertFormShowsX(form, boardVm, sysVm, "b-x");
    }

    [Fact]
    public void SameRevisionNewlyLockedField_EndsDraft_AndOpaqueLoginTagHidesSecrets()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((_, _) => Task.FromResult(JsonReply("{}"))))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var api = new DoorkingApiClient(http, store);
        var registry = new GateResourceRegistry(api);
        var boardVm = new BoardSettingsViewModel(api, registry) { GatePhone = "5550100", SystemFamily = SystemFamilies.Series30 };

        boardVm.SettingsResource.AdoptRead(new SettingsReply
        {
            Revision = "srev-1",
            SystemFamily = SystemFamilies.Series30,
            Fields = [new GateSettingRowDto { Key = "f1", Group = "G", Name = "F1", Value = "old", Editable = true }],
        });
        boardVm.SetDraftValue("f1", "draft");
        Assert.Equal(1, boardVm.PendingDraftCount);

        // Same revision, field becomes locked -> edit ends.
        boardVm.SettingsResource.AdoptRead(new SettingsReply
        {
            Revision = "srev-1",
            SystemFamily = SystemFamilies.Series30,
            Fields = [new GateSettingRowDto { Key = "f1", Group = "G", Name = "F1", Value = "old", Editable = false }],
        });
        Assert.Equal(0, boardVm.PendingDraftCount);

        // Shared Login snapshot tag carries only an opaque Guid, never the request/secrets.
        var tag = new LoginSubmittedTag(Guid.NewGuid(), IsPartial202: true);
        Assert.True(tag.IsPartial202);
        Assert.NotEqual(Guid.Empty, tag.SubmissionId);
        Assert.DoesNotContain("Password", string.Join(",", typeof(LoginSubmittedTag).GetProperties().Select(p => p.Name)), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TypingDuringOwnSave_SurvivesSaveAcknowledgement()
    {
        var putGate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return putGate.Task;
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var api = new DoorkingApiClient(http, store);
        var registry = new GateResourceRegistry(api);
        var vm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry(), resources: registry) { GatePhone = "5550100" };
        vm.PrefsResource.AdoptRead(new GatePrefsDto { Revision = "rev-1", GateConfig = new GateConfigDto { SiteName = "Initial" } });

        vm.SetGateConfigField("siteName", "First");
        var saveTask = vm.SaveGateConfigEditsAsync();

        // User types a newer value while "First" is in flight.
        vm.SetGateConfigField("siteName", "Second");
        putGate.SetResult(JsonReply("""{"revision":"rev-2","gateConfig":{"siteName":"First"}}"""));
        await saveTask;

        Assert.Equal("Second", vm.GetEffectiveGateConfigField("siteName"));
    }

    private static void SeedFormBaseline(GateResources res, string revision, string valX = "init-x", string valY = "init-y")
    {
        res.Settings.AdoptRead(new SettingsReply
        {
            Revision = revision,
            SystemFamily = SystemFamilies.Series30,
            Fields =
            [
                new GateSettingRowDto { Key = "fieldX", Group = "G", Name = "X", Value = valX, Editable = true },
                new GateSettingRowDto { Key = "fieldY", Group = "G", Name = "Y", Value = valY, Editable = true },
            ],
        });
        res.Prefs.AdoptRead(new GatePrefsDto
        {
            Revision = revision,
            RelayLabels = new Dictionary<string, string>(StringComparer.Ordinal) { ["0"] = valX, ["1"] = valY },
            GateConfig = new GateConfigDto { SiteName = valX, MemorySize = valY },
            ResidentPortal = new ResidentPortalPrefsDto { PulseSeconds = valX == "b-x" ? 9 : 2, Enabled = true, BuzzEnabled = true, ShowSnapshots = valY == "b-y" },
            Alerts = new GateAlertSettings
            {
                RepeatedDenied = new RepeatedDeniedRule { Threshold = valX == "b-x" ? 9 : 5, WindowMinutes = valY == "b-y" ? 30 : 10 },
            },
            DeviceAssociation = [new DeviceRangeDto { Name = valX, From = "100", To = "199" }],
        });
        res.Login.AdoptRead(new GateLoginDto
        {
            Revision = revision,
            ConnType = ConnTypes.DksCellular,
            DksUser = valX,
            DksPhone = valY,
            DksPasswordSet = true,
        });
    }

    private static string BuildServerPayload(string path, string revision, string valX, string valY)
    {
        if (path.EndsWith("/settings", StringComparison.Ordinal))
        {
            return $$"""{"revision":"{{revision}}","changedBlocks":[1],"systemFamily":"series30","fields":[{"key":"fieldX","group":"G","name":"X","value":"{{valX}}","editable":true},{"key":"fieldY","group":"G","name":"Y","value":"{{valY}}","editable":true}]}""";
        }

        if (path.EndsWith("/login", StringComparison.Ordinal))
        {
            return $$"""{"ok":true,"checking":false,"login":{"revision":"{{revision}}","connType":"dks_cellular","dksUser":"{{valX}}","dksPhone":"{{valY}}","dksPasswordSet":true},"revision":"{{revision}}","connType":"dks_cellular","dksUser":"{{valX}}","dksPhone":"{{valY}}","dksPasswordSet":true}""";
        }

        var showSnapshots = valY == "b-y" ? "true" : "false";
        var threshold = valX == "b-x" ? 9 : 5;
        var window = valY == "b-y" ? 30 : 10;
        var pulse = valX == "b-x" ? 9 : 2;
        return $$"""{"revision":"{{revision}}","relayLabels":{"0":"{{valX}}","1":"{{valY}}"},"gateConfig":{"siteName":"{{valX}}","memorySize":"{{valY}}"},"residentPortal":{"pulseSeconds":{{pulse}},"enabled":true,"buzzEnabled":true,"showSnapshots":{{showSnapshots}} },"alerts":{"repeatedDenied":{"threshold":{{threshold}},"windowMinutes":{{window}} } },"deviceAssociation":[{"name":"{{valX}}","from":"100","to":"199"}]}""";
    }

    private static async Task SaveFormEditAsync(SettingsFormKind form, BoardSettingsViewModel boardVm, SystemSettingsViewModel sysVm, string? editX)
    {
        switch (form)
        {
            case SettingsFormKind.BoardSettings:
                if (editX is not null)
                {
                    boardVm.SetDraftValue("fieldX", editX);
                }

                await boardVm.SaveDraftsAsync();
                break;
            case SettingsFormKind.RelayLabels:
                if (editX is not null)
                {
                    boardVm.SetRelayNameDraft(0, editX);
                }

                await boardVm.SaveRelayLabelsAsync(new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["0"] = boardVm.GetEffectiveRelayLabel(0),
                    ["1"] = boardVm.GetEffectiveRelayLabel(1),
                });
                break;
            case SettingsFormKind.GateConfig:
                if (editX is not null)
                {
                    sysVm.SetGateConfigField("siteName", editX);
                }

                await sysVm.SaveGateConfigEditsAsync();
                break;
            case SettingsFormKind.ResidentPortal:
                if (editX is not null)
                {
                    sysVm.SetPortalField("pulseSeconds", editX == "b-x" ? "9" : "5");
                }

                await sysVm.SavePortalEditsAsync();
                break;
            case SettingsFormKind.Alerts:
                if (editX is not null)
                {
                    sysVm.SetAlertRuleField("repeatedDenied.threshold", editX == "b-x" ? "9" : "7");
                }

                await sysVm.SaveAlertEditsAsync();
                break;
            case SettingsFormKind.DeviceAssociation:
                if (editX is not null)
                {
                    sysVm.AddDeviceAssociationDraft(new DeviceRangeDto { Name = editX, From = "200", To = "299" });
                }

                await sysVm.SaveDeviceAssociationEditsAsync();
                break;
            case SettingsFormKind.GateLogin:
                if (editX is not null)
                {
                    sysVm.LoginDraft.SetDksUser(editX);
                }

                await sysVm.SaveGateLoginAsync(sysVm.LoginDraft.Submit(true));
                break;
        }
    }

    private static void AssertFormShowsX(SettingsFormKind form, BoardSettingsViewModel boardVm, SystemSettingsViewModel sysVm, string expected)
    {
        switch (form)
        {
            case SettingsFormKind.BoardSettings:
                Assert.Equal(expected, boardVm.AllFields.First(f => f.Key == "fieldX").Value);
                Assert.Equal(0, boardVm.PendingDraftCount);
                break;
            case SettingsFormKind.RelayLabels:
                Assert.Equal(expected, boardVm.GetEffectiveRelayLabel(0));
                break;
            case SettingsFormKind.GateConfig:
                Assert.Equal(expected, sysVm.GetEffectiveGateConfigField("siteName"));
                break;
            case SettingsFormKind.ResidentPortal:
                Assert.Equal("9", sysVm.GetEffectivePortalField("pulseSeconds"));
                break;
            case SettingsFormKind.Alerts:
                Assert.Equal("9", sysVm.GetEffectiveAlertRuleField("repeatedDenied.threshold"));
                break;
            case SettingsFormKind.DeviceAssociation:
                Assert.Contains(sysVm.GetEffectiveDeviceAssociations(), r => r.Name == expected);
                break;
            case SettingsFormKind.GateLogin:
                Assert.Equal(expected, sysVm.LoginDraft.DksUser);
                break;
        }
    }

    [Fact]
    public async Task ConflictThenSecondClick_AlertRecipients_UnaffectedNewEntrySavesOnSecondClick()
    {
        var serverRev = 1;
        var putBodies = new List<string>();
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                var body = await req.Content!.ReadAsStringAsync(ct);
                putBodies.Add(body);
                if (body.Contains($"\"expectedRevision\":\"rev-{serverRev}\"", StringComparison.Ordinal))
                {
                    serverRev++;
                    return JsonReply($$$"""{"revision":"rev-{{{serverRev}}}","alerts":{"extraRecipients":[{"email":"b@example.test","categories":["gate_failures"]},{"email":"c@example.test","categories":["gate_failures"]}]}}""");
                }

                return new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
                {
                    Content = new StringContent("""{"error":"Settings changed.","code":"SETTINGS_CHANGED"}""", System.Text.Encoding.UTF8, "application/json"),
                };
            }

            return JsonReply($$$"""{"revision":"rev-{{{serverRev}}}","alerts":{"extraRecipients":[{"email":"b@example.test","categories":["gate_failures"]}]}}""");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var api = new DoorkingApiClient(http, store);
        var vm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.PrefsResource.AdoptRead(new GatePrefsDto { Revision = "rev-1", Alerts = new GateAlertSettings() });

        vm.SetAlertRecipientDraft(new AlertExtraRecipient { Email = "c@example.test", Categories = ["gate_failures"] });
        serverRev = 2; // Another admin added b@example.test.

        await vm.SaveAlertEditsAsync();
        Assert.Equal("rev-2", vm.PrefsResource.Snapshot?.Revision);

        await vm.SaveAlertEditsAsync();
        Assert.Equal(2, putBodies.Count);
        Assert.Contains("\"expectedRevision\":\"rev-2\"", putBodies[1], StringComparison.Ordinal);
        Assert.Contains("b@example.test", putBodies[1], StringComparison.Ordinal);
        Assert.Contains("c@example.test", putBodies[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConflictThenSecondClick_DeviceAssociation_UnaffectedRowSavesOnSecondClick()
    {
        var serverRev = 1;
        var putBodies = new List<string>();
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                var body = await req.Content!.ReadAsStringAsync(ct);
                putBodies.Add(body);
                if (body.Contains($"\"expectedRevision\":\"rev-{serverRev}\"", StringComparison.Ordinal))
                {
                    serverRev++;
                    return JsonReply($$"""{"revision":"rev-{{serverRev}}","deviceAssociation":[{"name":"B","from":"200","to":"299"},{"name":"C","from":"300","to":"399"}]}""");
                }

                return new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
                {
                    Content = new StringContent("""{"error":"Settings changed.","code":"SETTINGS_CHANGED"}""", System.Text.Encoding.UTF8, "application/json"),
                };
            }

            return JsonReply($$"""{"revision":"rev-{{serverRev}}","deviceAssociation":[{"name":"B","from":"200","to":"299"}]}""");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var api = new DoorkingApiClient(http, store);
        var vm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.PrefsResource.AdoptRead(new GatePrefsDto { Revision = "rev-1", DeviceAssociation = [] });

        vm.AddDeviceAssociationDraft(new DeviceRangeDto { Name = "C", From = "300", To = "399" });
        serverRev = 2;

        await vm.SaveDeviceAssociationEditsAsync();
        Assert.Equal("rev-2", vm.PrefsResource.Snapshot?.Revision);

        await vm.SaveDeviceAssociationEditsAsync();
        Assert.Equal(2, putBodies.Count);
        Assert.Contains("\"expectedRevision\":\"rev-2\"", putBodies[1], StringComparison.Ordinal);
        Assert.Contains("\"name\":\"B\"", putBodies[1], StringComparison.Ordinal);
        Assert.Contains("\"name\":\"C\"", putBodies[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConflictThenSecondClick_DeviceAssociation_ReplaceAVsB_DropsCWithNotice()
    {
        var serverRev = 1;
        var putBodies = new List<string>();
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                putBodies.Add(await req.Content!.ReadAsStringAsync(ct));
                return new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
                {
                    Content = new StringContent("""{"error":"Settings changed.","code":"SETTINGS_CHANGED"}""", System.Text.Encoding.UTF8, "application/json"),
                };
            }

            // Admin B replaced A (100-199) with B (100-150).
            return JsonReply($$"""{"revision":"rev-{{serverRev}}","deviceAssociation":[{"name":"B","from":"100","to":"150"}]}""");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var api = new DoorkingApiClient(http, store);
        var vm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        var rowA = new DeviceRangeDto { Name = "A", From = "100", To = "199" };
        vm.PrefsResource.AdoptRead(new GatePrefsDto { Revision = "rev-1", DeviceAssociation = [rowA] });

        // Admin A replaces A -> C while Admin B replaces A -> B.
        var editableRow = Assert.Single(vm.GetVisibleDeviceAssociationRows());
        vm.UpdateDeviceAssociationRow(editableRow.Id, "C", "100", "299");
        serverRev = 2;

        await vm.SaveDeviceAssociationEditsAsync();
        Assert.Equal("rev-2", vm.PrefsResource.Snapshot?.Revision);
        Assert.NotNull(vm.DeviceAssociationDroppedEditsNotice);
        var effective = Assert.Single(vm.GetEffectiveDeviceAssociations());
        Assert.Equal("B", effective.Name);
        Assert.Equal("150", effective.To);

        // Second click sends nothing because A's conflicting replacement edit was dropped.
        await vm.SaveDeviceAssociationEditsAsync();
        Assert.Single(putBodies);
    }

    [Fact]
    public async Task ConflictThenSecondClick_RelayNames_UnaffectedRelaySavesOnSecondClick()
    {
        var serverRev = 1;
        var putBodies = new List<string>();
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                var body = await req.Content!.ReadAsStringAsync(ct);
                putBodies.Add(body);
                if (body.Contains($"\"expectedRevision\":\"rev-{serverRev}\"", StringComparison.Ordinal))
                {
                    serverRev++;
                    return JsonReply($$$"""{"revision":"rev-{{{serverRev}}}","relayLabels":{"0":"Mine","1":"Theirs"}}""");
                }

                return new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
                {
                    Content = new StringContent("""{"error":"Settings changed.","code":"SETTINGS_CHANGED"}""", System.Text.Encoding.UTF8, "application/json"),
                };
            }

            return JsonReply($$$"""{"revision":"rev-{{{serverRev}}}","relayLabels":{"0":"Old0","1":"Theirs"}}""");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var api = new DoorkingApiClient(http, store);
        var vm = new BoardSettingsViewModel(api) { GatePhone = "5550100", SystemFamily = SystemFamilies.Series30 };
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-1",
            RelayLabels = new Dictionary<string, string>(StringComparer.Ordinal) { ["0"] = "Old0", ["1"] = "Old1" },
        });

        vm.SetRelayNameDraft(0, "Mine");
        serverRev = 2;

        await vm.SaveRelayLabelsAsync(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["0"] = vm.GetEffectiveRelayLabel(0),
            ["1"] = vm.GetEffectiveRelayLabel(1),
        });
        Assert.Equal("rev-2", vm.PrefsResource.Snapshot?.Revision);
        Assert.Equal("Mine", vm.GetEffectiveRelayLabel(0));
        Assert.Equal("Theirs", vm.GetEffectiveRelayLabel(1));

        await vm.SaveRelayLabelsAsync(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["0"] = vm.GetEffectiveRelayLabel(0),
            ["1"] = vm.GetEffectiveRelayLabel(1),
        });
        Assert.Equal(2, putBodies.Count);
        Assert.Contains("\"expectedRevision\":\"rev-2\"", putBodies[1], StringComparison.Ordinal);
        Assert.Contains("\"0\":\"Mine\"", putBodies[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConflictThenSecondClick_BridgeActivateAndClaim_ReloadsAndUsesNewRevision()
    {
        var loginRev = 1;
        var putRevs = new List<string>();
        var claimRevs = new List<string>();
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Put && path.EndsWith("/login", StringComparison.Ordinal))
            {
                var body = await req.Content!.ReadAsStringAsync(ct);
                putRevs.Add(body);
                if (body.Contains($"\"expectedRevision\":\"lrev-{loginRev}\"", StringComparison.Ordinal))
                {
                    loginRev++;
                    return JsonReply($$$"""{"ok":true,"checking":false,"login":{"revision":"lrev-{{{loginRev}}}","connType":"serial_bridge","bridgeDevice":"br-1"}}""");
                }

                return new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
                {
                    Content = new StringContent("""{"error":"Settings changed.","code":"SETTINGS_CHANGED"}""", System.Text.Encoding.UTF8, "application/json"),
                };
            }

            if (req.Method == HttpMethod.Post && path.EndsWith("/bridges", StringComparison.Ordinal))
            {
                var body = await req.Content!.ReadAsStringAsync(ct);
                claimRevs.Add(body);
                if (body.Contains($"\"expectedRevision\":\"lrev-{loginRev}\"", StringComparison.Ordinal))
                {
                    loginRev++;
                    return JsonReply("""{"bridge":{"id":"br-2","name":"South","state":"active"}}""");
                }

                return new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
                {
                    Content = new StringContent("""{"error":"Settings changed.","code":"SETTINGS_CHANGED"}""", System.Text.Encoding.UTF8, "application/json"),
                };
            }

            if (path.EndsWith("/login", StringComparison.Ordinal))
            {
                return JsonReply($$"""{"revision":"lrev-{{loginRev}}","connType":"dks_cellular","dksUser":"alice","dksPasswordSet":true}""");
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var api = new DoorkingApiClient(http, store);
        var vm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.LoginResource.AdoptRead(new GateLoginDto { Revision = "lrev-1", ConnType = ConnTypes.DksCellular, DksUser = "alice", DksPasswordSet = true });

        // Bridge activation: 409 reloads lrev-2, second click sends lrev-2.
        loginRev = 2;
        Assert.Equal(SaveGateLoginResult.Failed, await vm.ActivateBridgeAsync("br-1", vm.DisplayedLoginRevision));
        Assert.Equal("lrev-2", vm.LoginResource.Snapshot?.Revision);
        Assert.Equal(SaveGateLoginResult.Committed, await vm.ActivateBridgeAsync("br-1", vm.DisplayedLoginRevision));
        Assert.Contains("\"expectedRevision\":\"lrev-2\"", putRevs[1], StringComparison.Ordinal);

        // Bridge claim with assign: true: 409 reloads lrev-4, second click sends lrev-4.
        loginRev = 4;
        Assert.Equal(ClaimBridgeResult.SettingsChanged, await vm.ClaimBridgeAsync("br-2", "South", "ABCD-1234", assign: true, basedOn: vm.DisplayedLoginRevision));
        Assert.Equal("lrev-4", vm.LoginResource.Snapshot?.Revision);
        Assert.Equal(ClaimBridgeResult.Claimed, await vm.ClaimBridgeAsync("br-2", "South", "ABCD-1234", assign: true, basedOn: vm.DisplayedLoginRevision));
        Assert.Contains("\"expectedRevision\":\"lrev-4\"", claimRevs[1], StringComparison.Ordinal);
    }

    [Fact]
    public void SecretClearedNotice_UsesExactPlainEnglishWordingOnForeignRevisionChange()
    {
        var draft = new GateLoginDraftState();
        draft.Reloaded(new GateLoginDto { Revision = "lrev-1", ConnType = ConnTypes.DksCellular, DksUser = "alice", DksPasswordSet = true });
        draft.SetDksPassword("new-secret");
        draft.Reloaded(new GateLoginDto { Revision = "lrev-2", ConnType = ConnTypes.DksCellular, DksUser = "alice", DksPasswordSet = true });
        Assert.Equal("Settings changed elsewhere. Enter the password again.", draft.DroppedEditsNotice);

        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((_, _) => Task.FromResult(JsonReply("{}"))))
        {
            BaseAddress = new Uri("https://example.test/"),
        };
        var boardVm = new BoardSettingsViewModel(new DoorkingApiClient(http, store)) { GatePhone = "5550100", SystemFamily = SystemFamilies.Series1812 };
        boardVm.SettingsResource.AdoptRead(new SettingsReply
        {
            Revision = "srev-1",
            SystemFamily = SystemFamilies.Series1812,
            Fields = [new GateSettingRowDto { Key = "smtpPass", Group = "Email", Name = "SMTP Password", Value = "", Editable = true, Secret = true }],
        });
        boardVm.SetDraftValue("smtpPass", "secret-123");
        boardVm.SettingsResource.AdoptRead(new SettingsReply
        {
            Revision = "srev-2",
            SystemFamily = SystemFamilies.Series1812,
            Fields = [new GateSettingRowDto { Key = "smtpPass", Group = "Email", Name = "SMTP Password", Value = "", Editable = true, Secret = true }],
        });
        Assert.Equal("Settings changed elsewhere. Enter the password again.", boardVm.ErrorMessage);
    }

    [Fact]
    public async Task DeviceAssociationRows_RetainsIdentityAcross409ValidationDeleteAndRedraw()
    {
        var serverRev = 1;
        var putBodies = new List<string>();
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                var body = await req.Content!.ReadAsStringAsync(ct);
                putBodies.Add(body);
                if (body.Contains($"\"expectedRevision\":\"rev-{serverRev}\"", StringComparison.Ordinal))
                {
                    serverRev++;
                    return JsonReply($$"""{"revision":"rev-{{serverRev}}","deviceAssociation":[{"name":"C","from":"150","to":"199"}]}""");
                }

                return new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
                {
                    Content = new StringContent("""{"error":"Settings changed.","code":"SETTINGS_CHANGED"}""", System.Text.Encoding.UTF8, "application/json"),
                };
            }

            return JsonReply($$"""{"revision":"rev-{{serverRev}}","deviceAssociation":[{"name":"A","from":"100","to":"199"}]}""");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var api = new DoorkingApiClient(http, store);
        var vm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-1",
            DeviceAssociation = [new DeviceRangeDto { Name = "A", From = "100", To = "199" }],
        });

        var row = Assert.Single(vm.GetVisibleDeviceAssociationRows());
        var rowId = row.Id;

        // A -> B, foreign 409 (unrelated field), then B -> C -> sends EXACTLY C (never [B, C]).
        vm.UpdateDeviceAssociationRow(rowId, "B", "100", "250");
        serverRev = 2;
        await vm.SaveDeviceAssociationEditsAsync();
        Assert.Equal("rev-2", vm.DisplayedPrefsRevision);

        // Unrelated redraw/typing: editing keeps exact row identity and text.
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-3",
            AdminPhone = "5550999",
            DeviceAssociation = [new DeviceRangeDto { Name = "A", From = "100", To = "199" }],
        });
        serverRev = 3;
        var stillSame = Assert.Single(vm.GetVisibleDeviceAssociationRows());
        Assert.Equal(rowId, stillSame.Id);
        Assert.Equal("B", stillSame.Name);

        // Invalid input refused -> corrected -> saved cleanly.
        vm.UpdateDeviceAssociationRow(rowId, "C", "300", "199");
        await vm.SaveDeviceAssociationEditsAsync();
        Assert.NotNull(vm.ErrorMessage);
        Assert.Single(putBodies);

        vm.UpdateDeviceAssociationRow(rowId, "C", "150", "199");
        await vm.SaveDeviceAssociationEditsAsync();
        Assert.Equal(2, putBodies.Count);
        Assert.Contains("\"name\":\"C\"", putBodies[1], StringComparison.Ordinal);
        Assert.DoesNotContain("\"name\":\"B\"", putBodies[1], StringComparison.Ordinal);
        Assert.DoesNotContain("\"name\":\"A\"", putBodies[1], StringComparison.Ordinal);

        // Delete a corrected row removes it from visible rows.
        vm.UpdateDeviceAssociationRow(rowId, "D", "150", "199");
        vm.RemoveDeviceAssociationRow(rowId);
        Assert.Empty(vm.GetVisibleDeviceAssociationRows());
    }

    [Fact]
    public void AlertRecipientRows_IdentitySurvivesRemoveAndForeignEdit()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((_, _) => Task.FromResult(JsonReply("{}"))))
        {
            BaseAddress = new Uri("https://example.test/"),
        };
        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-1",
            Alerts = new GateAlertSettings
            {
                ExtraRecipients =
                [
                    new AlertExtraRecipient { Email = "a@example.test", Label = "A", Categories = ["gate_failures"] },
                    new AlertExtraRecipient { Email = "b@example.test", Label = "B", Categories = ["gate_failures"] },
                ],
            },
        });

        var rows = vm.GetVisibleAlertRecipientRows();
        var rowA = rows[0];
        var rowB = rows[1];
        var openedRev = vm.DisplayedPrefsRevision;

        // Remove A -> visible list immediately contains only B.
        vm.RemoveAlertRecipientRow(rowA.Id);
        Assert.Single(vm.GetVisibleAlertRecipientRows());

        // Editing removed A by its identity is refused and leaves B intact.
        var removedErr = vm.SetAlertRecipientRow(rowA.Id, new AlertExtraRecipient { Email = "b@example.test", Label = "StaleA", Categories = ["gate_failures"] }, openedRev);
        Assert.NotNull(removedErr);
        var onlyB = Assert.Single(vm.GetVisibleAlertRecipientRows());
        Assert.Equal("b@example.test", onlyB.Email);
        Assert.Equal("B", onlyB.Label);

        // Foreign change to B while dialog is open at rev-1 -> refused with message.
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-2",
            Alerts = new GateAlertSettings
            {
                ExtraRecipients =
                [
                    new AlertExtraRecipient { Email = "b@example.test", Label = "B-remote", Categories = ["gate_failures"] },
                ],
            },
        });
        var staleErr = vm.SetAlertRecipientRow(rowB.Id, new AlertExtraRecipient { Email = "b@example.test", Label = "B-stale", Categories = ["gate_failures"] }, openedRev);
        Assert.NotNull(staleErr);
        Assert.Equal("B-remote", Assert.Single(vm.GetVisibleAlertRecipientRows()).Label);
    }

    [Fact]
    public async Task ClaimBridgeAssign_RefusesWhenLoginMovedDuringProvisionWait()
    {
        var postCalls = 0;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/bridges", StringComparison.Ordinal))
            {
                postCalls++;
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.LoginResource.AdoptRead(new GateLoginDto { Revision = "lrev-1", ConnType = ConnTypes.DksCellular, DksUser = "alice", DksPasswordSet = true });

        // Capture revision at the moment provisioning dialog opened.
        var capturedBase = vm.DisplayedLoginRevision;

        // Another admin assigns a different bridge during the 30-60s wait.
        vm.LoginResource.AdoptRead(new GateLoginDto { Revision = "lrev-2", ConnType = ConnTypes.SerialBridge });

        // Passing captured lrev-1 sends ZERO POSTs and reports conflict.
        var ok = await vm.ClaimBridgeAsync("br-new", "New", "ABCD-1234", assign: true, basedOn: capturedBase);
        Assert.Equal(ClaimBridgeResult.SettingsChanged, ok);
        Assert.Equal(0, postCalls);
        Assert.Contains("changed", vm.BridgeErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Series1812OwnRelaySave_DoesNotDropPendingPasswordEdit()
    {
        var settingsRev = 1;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Put && path.EndsWith("/settings", StringComparison.Ordinal))
            {
                settingsRev = 2;
                return Task.FromResult(JsonReply("""{"changedBlocks":[1],"revision":"srev-2"}"""));
            }

            if (path.EndsWith("/settings", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply($$$"""{"revision":"srev-{{{settingsRev}}}","systemFamily":"series1812","fields":[{"key":"relay0Name","group":"Relays","name":"Relay 1","value":"East","editable":true},{"key":"smtpPass","group":"Email","name":"SMTP Password","value":"","editable":true,"secret":true}]}"""));
            }

            return Task.FromResult(JsonReply("""{"revision":"prev-1","relayLabels":{"0":"East"}}"""));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new BoardSettingsViewModel(new DoorkingApiClient(http, store))
        {
            GatePhone = "5550100",
            SystemFamily = SystemFamilies.Series1812,
            Capabilities = new GateCapabilities { MaxRelays = 8, WritesEnabled = true },
        };
        vm.SettingsResource.AdoptRead(new SettingsReply
        {
            Revision = "srev-1",
            SystemFamily = SystemFamilies.Series1812,
            Fields =
            [
                new GateSettingRowDto { Key = "relay0Name", Group = "Relays", Name = "Relay 1", Value = "Main", Editable = true },
                new GateSettingRowDto { Key = "smtpPass", Group = "Email", Name = "SMTP Password", Value = "", Editable = true, Secret = true },
            ],
        });

        // User types a new 1812 password, then saves relay names via their own button.
        vm.SetDraftValue("smtpPass", "my-new-password");
        await vm.SaveRelayLabelsAsync(new Dictionary<string, string>(StringComparer.Ordinal) { ["0"] = "East" });

        Assert.Equal("srev-2", vm.SettingsRevision);
        Assert.True(vm.DraftValues.TryGetValue("smtpPass", out var kept));
        Assert.Equal("my-new-password", kept);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task BridgeClaimAssignChoice_ClearsWithNoticeOnForeignChange_AndSilentlyOnOwnSuccess()
    {
        var store = CreateStore();
        var loginRev = 1;
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Post && path.EndsWith("/bridges", StringComparison.Ordinal))
            {
                loginRev++;
                return Task.FromResult(JsonReply($$$"""{"bridge":{"id":"br-1","name":"North","state":"active"},"login":{"revision":"lrev-{{{loginRev}}}","connType":"serial_bridge"}}"""));
            }

            return Task.FromResult(JsonReply($$$"""{"revision":"lrev-{{{loginRev}}}","connType":"dks_cellular","dksUser":"alice","dksPasswordSet":true}"""));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.LoginResource.AdoptRead(new GateLoginDto { Revision = "lrev-1", ConnType = ConnTypes.DksCellular, DksUser = "alice", DksPasswordSet = true });

        vm.SetBridgeClaimAssign(true);
        Assert.True(vm.IsBridgeClaimAssignChecked);
        Assert.Equal("lrev-1", vm.BridgeClaimAssignBasedOn);

        // Foreign login change clears the tick with a notice.
        vm.LoginResource.AdoptRead(new GateLoginDto { Revision = "lrev-2", ConnType = ConnTypes.SerialBridge });
        Assert.False(vm.IsBridgeClaimAssignChecked);
        Assert.Null(vm.BridgeClaimAssignBasedOn);
        Assert.NotNull(vm.BridgeClaimAssignNotice);

        // Re-tick and complete own claim-and-assign -> clears silently without notice.
        loginRev = 2;
        vm.SetBridgeClaimAssign(true);
        var result = await vm.ClaimBridgeAsync("br-1", "North", "ABCD-1234", assign: true, basedOn: vm.BridgeClaimAssignBasedOn);
        Assert.Equal(ClaimBridgeResult.Claimed, result);
        Assert.False(vm.IsBridgeClaimAssignChecked);
        Assert.Null(vm.BridgeClaimAssignNotice);
    }

    [Fact]
    public async Task DeviceAssociation_OwnSaveWithFiveDigitPadding_KeepsExactlyOneRow()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                // Server normalizes card numbers to five digits.
                return Task.FromResult(JsonReply("""{"revision":"rev-2","deviceAssociation":[{"name":"Clickers","from":"00300","to":"00399"}]}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.PrefsResource.AdoptRead(new GatePrefsDto { Revision = "rev-1", DeviceAssociation = [] });

        vm.AddDeviceAssociationRow(new DeviceRangeDto { Name = "Clickers", From = "300", To = "399" });
        await vm.SaveDeviceAssociationEditsAsync();

        var onlyRow = Assert.Single(vm.GetVisibleDeviceAssociationRows());
        Assert.Equal("00300", onlyRow.From);
        Assert.Equal("00399", onlyRow.To);
        Assert.False(onlyRow.IsDirty);
    }

    [Fact]
    public void AlertRecipients_RemoveDialogRefusesChangedRow_AndReconcileEnforcesUniqueness()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((_, _) => Task.FromResult(JsonReply("{}"))))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-1",
            Alerts = new GateAlertSettings
            {
                ExtraRecipients =
                [
                    new AlertExtraRecipient { Email = "ops@example.test", Label = "Ops", Categories = ["gate_failures"] },
                ],
            },
        });

        var openedRev = vm.DisplayedPrefsRevision;
        var row = Assert.Single(vm.GetVisibleAlertRecipientRows());

        // Foreign update changes ops@example.test while Remove confirmation dialog is open.
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-2",
            Alerts = new GateAlertSettings
            {
                ExtraRecipients =
                [
                    new AlertExtraRecipient { Email = "ops@example.test", Label = "Ops Updated", Categories = ["gate_failures", "low_battery"] },
                ],
            },
        });

        var removeErr = vm.RemoveAlertRecipientRow(row.Id, openedRev);
        Assert.NotNull(removeErr);
        Assert.Single(vm.GetVisibleAlertRecipientRows());

        // Remove ops@example.test and add ops@example.test again; foreign reload must not drop the addition.
        Assert.Null(vm.RemoveAlertRecipientRow(row.Id, vm.DisplayedPrefsRevision));
        Assert.Null(vm.SetAlertRecipientRow(null, new AlertExtraRecipient { Email = "ops@example.test", Label = "Ops New", Categories = ["gate_failures"] }));
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-3",
            AdminPhone = "5550999",
            Alerts = new GateAlertSettings
            {
                ExtraRecipients =
                [
                    new AlertExtraRecipient { Email = "ops@example.test", Label = "Ops Updated", Categories = ["gate_failures", "low_battery"] },
                ],
            },
        });
        Assert.Equal("Ops New", Assert.Single(vm.GetVisibleAlertRecipientRows()).Label);
    }

    [Fact]
    public void DkCloudPendingOffChoice_EndsWithNoticeWhenBindingChanges()
    {
        var draft = new GateLoginDraftState();
        draft.Reloaded(new GateLoginDto
        {
            Revision = "lrev-1",
            ConnType = ConnTypes.DksCellular,
            DksUser = "alice",
            DksPasswordSet = true,
            DkCloudEnabled = true,
            DkCloudEntrySystemId = "sys-1",
        });

        draft.SetDkCloudEnabled(false);
        Assert.False(draft.DkCloudEnabled);

        draft.Reloaded(new GateLoginDto
        {
            Revision = "lrev-2",
            ConnType = ConnTypes.DksCellular,
            DksUser = "alice",
            DksPasswordSet = true,
            DkCloudEnabled = true,
            DkCloudEntrySystemId = "sys-2",
        });

        Assert.True(draft.DkCloudEnabled);
        Assert.Equal("sys-2", draft.DkCloudEntrySystemId);
        Assert.Equal("Connection settings changed elsewhere. Review your DK Cloud choice.", draft.DroppedEditsNotice);
    }

    [Fact]
    public void Architecture_NoticeAndChoicePropertiesAreReferencedInWinUi()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var winUiDir = Path.Combine(repoRoot, "src", "Doorking.WinUI");
        var allWinUiText = string.Concat(
            Directory.EnumerateFiles(winUiDir, "*.*", SearchOption.AllDirectories)
                .Where(p => p.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)
                    || p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                .Select(File.ReadAllText));

        string[] requiredUiProperties =
        [
            nameof(SystemSettingsViewModel.PortalDroppedEditsNotice),
            nameof(SystemSettingsViewModel.AlertsDroppedEditsNotice),
            nameof(SystemSettingsViewModel.DeviceAssociationDroppedEditsNotice),
            nameof(SystemSettingsViewModel.LoginDroppedEditsNotice),
            nameof(SystemSettingsViewModel.BridgeClaimAssignNotice),
            nameof(SystemSettingsViewModel.IsBridgeClaimAssignChecked),
            nameof(SystemSettingsViewModel.BridgeClaimAssignBasedOn),
            nameof(SystemSettingsViewModel.LoginBaselineError),
            nameof(SystemSettingsViewModel.PrefsLoadError),
            nameof(SystemSettingsViewModel.HasPrefsLoadError),
            nameof(SystemSettingsViewModel.HasPrefsBaseline),
            nameof(SystemSettingsViewModel.AlertRecipientRowsVersion),
            nameof(SystemSettingsViewModel.DeviceAssociationRowsVersion),
            nameof(BoardSettingsViewModel.SettingsRevision),
            nameof(BoardSettingsViewModel.PrefsLoadError),
            nameof(BoardSettingsViewModel.HasPrefsLoadError),
        ];

        foreach (var prop in requiredUiProperties)
        {
            // Require a real XAML binding, code-behind VM read/assignment, or OnVmPropertyChanged sync mapping.
            var hasBinding = allWinUiText.Contains($"{{x:Bind {prop}", StringComparison.Ordinal)
                || allWinUiText.Contains($"({prop})", StringComparison.Ordinal);
            var hasVmRead = allWinUiText.Contains($"_vm.{prop}", StringComparison.Ordinal);
            var hasSyncMapping = allWinUiText.Contains($".{prop}) => SyncFlags.", StringComparison.Ordinal)
                || allWinUiText.Contains($".{prop})", StringComparison.Ordinal) && prop == nameof(BoardSettingsViewModel.SettingsRevision);
            Assert.True(hasBinding || hasVmRead || hasSyncMapping, $"Property '{prop}' has no XAML binding, _vm read, or sync mapping in src/Doorking.WinUI.");
        }
    }

    [Fact]
    public async Task CheckedLoginFailure_ForeignRevisionDuringCheck_ClearsSecretsAndKeepsOtherEdits()
    {
        var store = CreateStore();
        var putBodies = new List<string>();
        var currentLoginJson = """{"revision":"r2","connType":"dks_cellular","dksUser":"alice","dksPasswordSet":true,"dksPhone":"5550100"}""";
        SystemSettingsViewModel? vmRef = null;
        var injectedForeign = false;

        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Put && path.EndsWith("/login", StringComparison.Ordinal))
            {
                putBodies.Add(await req.Content!.ReadAsStringAsync(ct));
                return new HttpResponseMessage(System.Net.HttpStatusCode.Accepted)
                {
                    Content = new StringContent(
                        """{"checking":true,"jobId":"job-1","revision":"r1a","connType":"dks_cellular","dksUser":"alice","dksPasswordSet":true,"dksPhone":"5550100"}""",
                        System.Text.Encoding.UTF8,
                        "application/json"),
                };
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("/job", StringComparison.Ordinal))
            {
                if (!injectedForeign && vmRef is not null)
                {
                    injectedForeign = true;
                    // Foreign login change arrives during the check job.
                    vmRef.LoginResource.AdoptRead(new GateLoginDto
                    {
                        Revision = "r2",
                        ConnType = ConnTypes.DksCellular,
                        DksUser = "alice",
                        DksPasswordSet = true,
                        DksPhone = "5550100",
                    });
                }

                return JsonReply("""{"id":"job-1","state":"failed","error":"pull failed"}""");
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("/login", StringComparison.Ordinal))
            {
                return JsonReply(currentLoginJson);
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
            GateLoginCheckPollInterval = TimeSpan.FromMilliseconds(1),
        };
        vmRef = vm;
        vm.LoginResource.AdoptRead(new GateLoginDto
        {
            Revision = "r1",
            ConnType = ConnTypes.DksCellular,
            DksUser = "alice",
            DksPasswordSet = true,
            DksPhone = "5550100",
        });

        vm.LoginDraft.SetDksPassword("secret-pw");
        vm.LoginDraft.SetMasterCode("9999");
        vm.LoginDraft.SetDksPhone("5550199");

        var firstResult = await vm.SaveGateLoginAsync(vm.LoginDraft.Submit(true));
        Assert.Equal(SaveGateLoginResult.Failed, firstResult);
        Assert.Empty(vm.LoginDraft.DksPassword);
        Assert.Empty(vm.LoginDraft.MasterCode);
        Assert.Equal("5550199", vm.LoginDraft.DksPhone);
        Assert.Equal("Settings changed elsewhere. Enter the password again.", vm.LoginDroppedEditsNotice);

        var retryReq = vm.LoginDraft.Submit(true);
        Assert.Null(retryReq.DksPassword);
        Assert.Null(retryReq.MasterCode);
        Assert.Equal("5550199", retryReq.DksPhone);
    }

    [Fact]
    public async Task CheckedLoginFailure_NoForeignRevision_KeepsSecretsForRetry()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Put && path.EndsWith("/login", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Accepted)
                {
                    Content = new StringContent(
                        """{"checking":true,"jobId":"job-2","revision":"r1a","connType":"dks_cellular","dksUser":"alice","dksPasswordSet":true}""",
                        System.Text.Encoding.UTF8,
                        "application/json"),
                });
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("/job", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"id":"job-2","state":"failed","error":"bad code"}"""));
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("/login", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"revision":"r1a","connType":"dks_cellular","dksUser":"alice","dksPasswordSet":true}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
            GateLoginCheckPollInterval = TimeSpan.FromMilliseconds(1),
        };
        vm.LoginResource.AdoptRead(new GateLoginDto
        {
            Revision = "r1",
            ConnType = ConnTypes.DksCellular,
            DksUser = "alice",
            DksPasswordSet = true,
        });

        vm.LoginDraft.SetMasterCode("1234");
        var result = await vm.SaveGateLoginAsync(vm.LoginDraft.Submit(true));
        Assert.Equal(SaveGateLoginResult.Failed, result);
        Assert.Equal("1234", vm.LoginDraft.MasterCode);
    }

    [Fact]
    public async Task DeviceAssociation_ReplayedOwnSaveSnapshotOnNewVm_DoesNotDuplicateRows()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"revision":"rev-2","deviceAssociation":[{"name":"Clickers","from":"00300","to":"00399"}]}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var api = new DoorkingApiClient(http, store);
        var registry = new GateResourceRegistry(api);
        var vm1 = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry(), resources: registry) { GatePhone = "5550100" };
        vm1.PrefsResource.AdoptRead(new GatePrefsDto { Revision = "rev-1", DeviceAssociation = [] });
        vm1.AddDeviceAssociationRow(new DeviceRangeDto { Name = "Clickers", From = "300", To = "399" });
        await vm1.SaveDeviceAssociationEditsAsync();

        // New view model attaches to the same gate carrying vm1's own-save snapshot tag.
        var vm2 = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry(), resources: registry) { GatePhone = "5550100" };
        vm2.AttachResourceEvents();

        Assert.Single(vm2.GetVisibleDeviceAssociationRows());
    }

    [Fact]
    public void AlertRecipient_EditThenEditAndEditThenRemove_SucceedsWithoutRemoteChange()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((_, _) => Task.FromResult(JsonReply("{}"))))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-1",
            Alerts = new GateAlertSettings
            {
                ExtraRecipients =
                [
                    new AlertExtraRecipient { Email = "ops@example.test", Label = "Ops", Categories = ["gate_failures"] },
                ],
            },
        });

        var rev = vm.DisplayedPrefsRevision;
        var row = Assert.Single(vm.GetVisibleAlertRecipientRows());
        var initialDisplayed = row.ToDto();

        // First edit.
        Assert.Null(vm.SetAlertRecipientRow(
            row.Id,
            new AlertExtraRecipient { Email = "ops@example.test", Label = "Ops 1", Categories = ["gate_failures"] },
            rev,
            initialDisplayed));

        // Second edit using the updated displayed DTO (no remote change).
        var afterFirst = Assert.Single(vm.GetVisibleAlertRecipientRows()).ToDto();
        Assert.Null(vm.SetAlertRecipientRow(
            row.Id,
            new AlertExtraRecipient { Email = "ops@example.test", Label = "Ops 2", Categories = ["gate_failures"] },
            rev,
            afterFirst));

        // Remove using the updated displayed DTO (no remote change).
        var afterSecond = Assert.Single(vm.GetVisibleAlertRecipientRows()).ToDto();
        Assert.Null(vm.RemoveAlertRecipientRow(row.Id, rev, afterSecond));
        Assert.Empty(vm.GetVisibleAlertRecipientRows());
    }

    [Fact]
    public async Task DkCloudDisable_ForeignRebindThen400_DropsPendingDisableAndPasswordWithNotice()
    {
        var store = CreateStore();
        SystemSettingsViewModel? vmRef = null;
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/login", StringComparison.Ordinal))
            {
                // Foreign rebind to Y/R2 arrives before the non-409 validation failure returns.
                vmRef?.LoginResource.AdoptRead(new GateLoginDto
                {
                    Revision = "r2",
                    ConnType = ConnTypes.DksCellular,
                    DksUser = "alice",
                    DksPasswordSet = true,
                    DkCloudEnabled = true,
                    DkCloudEntrySystemId = "sys-y",
                });
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"error":"Invalid credentials"}""", System.Text.Encoding.UTF8, "application/json"),
                });
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vmRef = vm;
        vm.LoginResource.AdoptRead(new GateLoginDto
        {
            Revision = "r1",
            ConnType = ConnTypes.DksCellular,
            DksUser = "alice",
            DksPasswordSet = true,
            DkCloudEnabled = true,
            DkCloudEntrySystemId = "sys-x",
        });

        vm.LoginDraft.SetDkCloudEnabled(false);
        vm.LoginDraft.SetDksPassword("bad-pw");

        var result = await vm.SaveGateLoginAsync(vm.LoginDraft.Submit(true));
        Assert.Equal(SaveGateLoginResult.Failed, result);
        Assert.Empty(vm.LoginDraft.DksPassword);
        Assert.True(vm.LoginDraft.DkCloudEnabled);
        Assert.Equal("sys-y", vm.LoginDraft.DkCloudEntrySystemId);
        Assert.NotNull(vm.LoginDroppedEditsNotice);

        var retryReq = vm.LoginDraft.Submit(true);
        Assert.Null(retryReq.DkCloudEnabled);
        Assert.Null(retryReq.DkCloudEntrySystemId);
        Assert.Null(retryReq.DksPassword);
    }

    [Fact]
    public async Task DkCloudDisable_FailedCheckWithUnavailableFinalGet_DropsPendingDisableAndPasswordWithNotice()
    {
        var store = CreateStore();
        SystemSettingsViewModel? vmRef = null;
        var injectedForeign = false;
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (req.Method == HttpMethod.Put && path.EndsWith("/login", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Accepted)
                {
                    Content = new StringContent(
                        """{"checking":true,"jobId":"job-9","revision":"r1a","connType":"dks_cellular","dksUser":"alice","dksPasswordSet":true,"dkCloudEnabled":true,"dkCloudEntrySystemId":"sys-x"}""",
                        System.Text.Encoding.UTF8,
                        "application/json"),
                });
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("/job", StringComparison.Ordinal))
            {
                if (!injectedForeign)
                {
                    injectedForeign = true;
                    vmRef?.LoginResource.AdoptRead(new GateLoginDto
                    {
                        Revision = "r2",
                        ConnType = ConnTypes.DksCellular,
                        DksUser = "alice",
                        DksPasswordSet = true,
                        DkCloudEnabled = true,
                        DkCloudEntrySystemId = "sys-y",
                    });
                }

                return Task.FromResult(JsonReply("""{"id":"job-9","state":"failed","error":"pull failed"}"""));
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("/login", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
            GateLoginCheckPollInterval = TimeSpan.FromMilliseconds(1),
        };
        vmRef = vm;
        vm.LoginResource.AdoptRead(new GateLoginDto
        {
            Revision = "r1",
            ConnType = ConnTypes.DksCellular,
            DksUser = "alice",
            DksPasswordSet = true,
            DkCloudEnabled = true,
            DkCloudEntrySystemId = "sys-x",
        });

        vm.LoginDraft.SetDkCloudEnabled(false);
        vm.LoginDraft.SetDksPassword("pw-1");

        var result = await vm.SaveGateLoginAsync(vm.LoginDraft.Submit(true));
        Assert.Equal(SaveGateLoginResult.Failed, result);
        Assert.Empty(vm.LoginDraft.DksPassword);
        Assert.True(vm.LoginDraft.DkCloudEnabled);
        Assert.Equal("sys-y", vm.LoginDraft.DkCloudEntrySystemId);
        Assert.NotNull(vm.LoginDroppedEditsNotice);
    }

    [Fact]
    public async Task PortalPasskeyEdit_ForeignDisablesBuzz_409ReloadRetainsEditWithoutNotice()
    {
        var store = CreateStore();
        var serverRev = 1;
        var putBodies = new List<string>();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                var body = await req.Content!.ReadAsStringAsync(ct);
                putBodies.Add(body);
                if (body.Contains($"\"expectedRevision\":\"rev-{serverRev}\"", StringComparison.Ordinal))
                {
                    serverRev++;
                    return JsonReply($$$"""{"revision":"rev-{{{serverRev}}}","residentPortal":{"enabled":true,"buzzEnabled":false,"requirePasskeyForBuzz":true,"maxRerollsPerDay":5}}""");
                }

                return new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
                {
                    Content = new StringContent("""{"error":"Settings changed.","code":"SETTINGS_CHANGED"}""", System.Text.Encoding.UTF8, "application/json"),
                };
            }

            return JsonReply($$$"""{"revision":"rev-{{{serverRev}}}","residentPortal":{"enabled":true,"buzzEnabled":false,"requirePasskeyForBuzz":true,"maxRerollsPerDay":1}}""");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.ApplyOpenableRelays([0, 1, 2]);
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-1",
            ResidentPortal = new ResidentPortalPrefsDto { Enabled = true, BuzzEnabled = true, RequirePasskeyForBuzz = true, MaxRerollsPerDay = 1 },
        });

        vm.SetPortalField("requirePasskeyForBuzz", "False");
        serverRev = 2; // Admin B disables Buzz.

        await vm.SavePortalEditsAsync();
        Assert.Null(vm.PortalDroppedEditsNotice);
        Assert.Equal("False", vm.GetEffectivePortalField("requirePasskeyForBuzz"));

        vm.SetPortalField("maxRerollsPerDay", "5");
        await vm.SavePortalEditsAsync();
        Assert.Equal(2, putBodies.Count);
        Assert.Contains("\"maxRerollsPerDay\":5", putBodies[1], StringComparison.Ordinal);
        Assert.DoesNotContain("requirePasskeyForBuzz", putBodies[1], StringComparison.Ordinal);
        Assert.Equal("False", vm.GetEffectivePortalField("requirePasskeyForBuzz"));
    }

    [Fact]
    public async Task PortalPasskeyEdit_ForeignDisablesPortal_409ReloadRetainsChildEditsWithoutNotice()
    {
        var store = CreateStore();
        var serverRev = 1;
        var putBodies = new List<string>();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                var body = await req.Content!.ReadAsStringAsync(ct);
                putBodies.Add(body);
                return new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
                {
                    Content = new StringContent("""{"error":"Settings changed.","code":"SETTINGS_CHANGED"}""", System.Text.Encoding.UTF8, "application/json"),
                };
            }

            return JsonReply($$$"""{"revision":"rev-{{{serverRev}}}","residentPortal":{"enabled":false,"buzzEnabled":true,"requirePasskeyForBuzz":true,"maxRerollsPerDay":1}}""");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.ApplyOpenableRelays([0, 1, 2]);
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-1",
            ResidentPortal = new ResidentPortalPrefsDto { Enabled = true, BuzzEnabled = true, RequirePasskeyForBuzz = true, MaxRerollsPerDay = 1 },
        });

        vm.SetPortalField("requirePasskeyForBuzz", "False");
        vm.SetPortalField("maxRerollsPerDay", "5");
        serverRev = 2; // Admin B disables the entire portal.

        await vm.SavePortalEditsAsync();
        Assert.Null(vm.PortalDroppedEditsNotice);
        Assert.Equal("False", vm.GetEffectivePortalField("requirePasskeyForBuzz"));
        Assert.Equal("5", vm.GetEffectivePortalField("maxRerollsPerDay"));

        // Retry sends nothing because all edited child fields are locked while portal is off.
        await vm.SavePortalEditsAsync();
        Assert.Single(putBodies);
    }

    [Fact]
    public async Task PortalPasskeyEdit_ParentOffSaveReloadParentOn_RetainsChildEditWithoutNotice()
    {
        var store = CreateStore();
        var serverBuzzEnabled = true;
        var serverRev = 1;
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                var body = await req.Content!.ReadAsStringAsync(ct);
                if (body.Contains("\"buzzEnabled\":false", StringComparison.Ordinal))
                {
                    serverBuzzEnabled = false;
                }

                serverRev++;
                return JsonReply($$$"""{"revision":"rev-{{{serverRev}}}","residentPortal":{"enabled":true,"buzzEnabled":{{{(serverBuzzEnabled ? "true" : "false")}}},"requirePasskeyForBuzz":true}}""");
            }

            return JsonReply($$$"""{"revision":"rev-{{{serverRev}}}","residentPortal":{"enabled":true,"buzzEnabled":{{{(serverBuzzEnabled ? "true" : "false")}}},"requirePasskeyForBuzz":true}}""");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.ApplyOpenableRelays([0, 1, 2]);
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-1",
            ResidentPortal = new ResidentPortalPrefsDto { Enabled = true, BuzzEnabled = true, RequirePasskeyForBuzz = true },
        });

        vm.SetPortalField("requirePasskeyForBuzz", "False");
        vm.SetPortalField("buzzEnabled", "False");
        await vm.SavePortalEditsAsync();
        Assert.Null(vm.PortalDroppedEditsNotice);

        await vm.RefreshPrefsOnlyAsync();
        Assert.Null(vm.PortalDroppedEditsNotice);

        vm.SetPortalField("buzzEnabled", "True");
        Assert.Equal("False", vm.GetEffectivePortalField("requirePasskeyForBuzz"));
        Assert.Null(vm.PortalDroppedEditsNotice);
    }

    [Fact]
    public void PortalPasskeyEdit_SingleAdminBuzzOnOffOn_RetainsChildEdit()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((_, _) => Task.FromResult(JsonReply("{}"))))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.ApplyOpenableRelays([0, 1, 2]);
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-1",
            ResidentPortal = new ResidentPortalPrefsDto { Enabled = true, BuzzEnabled = true, RequirePasskeyForBuzz = true },
        });

        vm.SetPortalField("requirePasskeyForBuzz", "False");
        Assert.Equal("False", vm.GetEffectivePortalField("requirePasskeyForBuzz"));

        vm.SetPortalField("buzzEnabled", "False");
        vm.SetPortalField("buzzEnabled", "True");
        Assert.Equal("False", vm.GetEffectivePortalField("requirePasskeyForBuzz"));
    }

    [Fact]
    public void MemPlusEdit_SameRevisionCapabilityLoss_OmitsMemPlusAndSetsNotice()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((_, _) => Task.FromResult(JsonReply("{}"))))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        var supported = new GateLoginDto
        {
            DksUser = "u",
            ConnType = ConnTypes.DksCellular,
            Revision = "rev-1",
            MemPlus = "N",
            Capabilities = new GateCapabilities(systemFamily: SystemFamilies.Series4e, supportsMemPlus: true),
        };

        vm.LoginResource.AdoptRead(supported);
        vm.LoginDraft.SetMemPlus("Y");
        Assert.Equal("Y", vm.LoginDraft.MemPlus);
        Assert.Equal("Y", vm.LoginDraft.BuildUpdateRequest(selectedConnTypeSupportsDkCloud: true).MemPlus);

        // Same login revision, but capability flips false.
        var unsupported = new GateLoginDto
        {
            DksUser = "u",
            ConnType = ConnTypes.DksCellular,
            Revision = "rev-1",
            MemPlus = "N",
            Capabilities = new GateCapabilities(systemFamily: SystemFamilies.Series4e, supportsMemPlus: false),
        };
        vm.LoginResource.AdoptRead(unsupported);

        Assert.Equal("N", vm.LoginDraft.MemPlus);
        Assert.Null(vm.LoginDraft.BuildUpdateRequest(selectedConnTypeSupportsDkCloud: true).MemPlus);
        Assert.NotNull(vm.LoginDroppedEditsNotice);

        // Further attempts while unsupported are ignored.
        vm.LoginDraft.SetMemPlus("Y");
        Assert.Null(vm.LoginDraft.BuildUpdateRequest(selectedConnTypeSupportsDkCloud: true).MemPlus);
    }

    [Fact]
    public async Task DraftChangedEvents_FireOnSettleEndingEdits_WithEffectiveValuesAndRequests()
    {
        var putBodies = new List<string>();
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                var body = await req.Content!.ReadAsStringAsync(ct);
                putBodies.Add(body);
                return JsonReply("""{"revision":"rev-2","residentPortal":{"enabled":true,"buzzEnabled":true,"requirePasskeyForBuzz":false,"maxRerollsPerDay":3},"alerts":{"repeatedDenied":{"enabled":true,"threshold":3,"windowMinutes":10}},"gateConfig":{"antiPassBack":"Y"}}""");
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.ApplyOpenableRelays([0, 1, 2]);
        var portalChanged = 0;
        var alertsChanged = 0;
        var gateConfigChanged = 0;
        var loginChanged = 0;
        vm.PortalDraft.Changed += () => portalChanged++;
        vm.AlertsDraft.Changed += () => alertsChanged++;
        vm.GateConfigDraft.Changed += () => gateConfigChanged++;
        vm.LoginDraft.Changed += () => loginChanged++;

        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-1",
            ResidentPortal = new ResidentPortalPrefsDto { Enabled = true, BuzzEnabled = false, RequirePasskeyForBuzz = false, MaxRerollsPerDay = 3 },
            Alerts = new GateAlertSettings { RepeatedDenied = new RepeatedDeniedRule { Enabled = true, Threshold = 3, WindowMinutes = 10 } },
            GateConfig = new GateConfigDto { AntiPassBack = "Y" },
        });
        vm.LoginResource.AdoptRead(new GateLoginDto
        {
            ConnType = ConnTypes.NetworkTcp,
            NetHost = "host-a.test",
            NetPort = 3000,
            Revision = "l-1",
            Capabilities = new GateCapabilities(systemFamily: SystemFamilies.Series30, supportsApb: true, serverInitiated: true),
        });

        // 1. Buzz off-on retains requirePasskeyForBuzz and fires Changed.
        vm.SetPortalField("buzzEnabled", "True");
        vm.SetPortalField("requirePasskeyForBuzz", "True");
        var beforeBuzzOff = portalChanged;
        vm.SetPortalField("buzzEnabled", "False");
        Assert.True(portalChanged > beforeBuzzOff);
        vm.SetPortalField("buzzEnabled", "True");
        Assert.True(vm.GetEffectivePortalBool("requirePasskeyForBuzz"));
        await vm.SavePortalEditsAsync();
        Assert.Contains("requirePasskeyForBuzz", putBodies.Last(), StringComparison.Ordinal);

        // 2. Portal off-on retains maxRerollsPerDay and fires Changed.
        vm.SetPortalField("maxRerollsPerDay", "7");
        var beforePortalOff = portalChanged;
        vm.SetPortalField("enabled", "False");
        Assert.True(portalChanged > beforePortalOff);
        vm.SetPortalField("enabled", "True");
        Assert.Equal(7, vm.GetEffectivePortalInt("maxRerollsPerDay", 3));

        // 3. Alert rule off-on retains threshold and fires Changed.
        vm.SetAlertRuleField("repeatedDenied.threshold", "9");
        var beforeAlertOff = alertsChanged;
        vm.SetAlertRuleField("repeatedDenied.enabled", "False");
        Assert.True(alertsChanged > beforeAlertOff);
        vm.SetAlertRuleField("repeatedDenied.enabled", "True");
        Assert.Equal(9, vm.GetEffectiveAlertRuleThreshold());

        // 4. TCP -> RS-232 -> TCP drops NetHost and fires Changed.
        vm.LoginDraft.SetNetHost("host-b.test");
        var beforeConnSwitch = loginChanged;
        vm.LoginDraft.SetConnType(ConnTypes.Rs232);
        Assert.True(loginChanged > beforeConnSwitch);
        vm.LoginDraft.SetConnType(ConnTypes.NetworkTcp);
        Assert.Equal("host-a.test", vm.LoginDraft.NetHost);
        Assert.Null(vm.LoginDraft.BuildUpdateRequest(selectedConnTypeSupportsDkCloud: false).NetHost);

        // 5. Capability loss (SupportsApb true -> false) omits antiPassBack instead of clamping to "N".
        vm.SetGateConfigField("antiPassBack", "N");
        var beforeCapLoss = gateConfigChanged;
        vm.LoginResource.AdoptRead(new GateLoginDto
        {
            ConnType = ConnTypes.NetworkTcp,
            NetHost = "host-a.test",
            NetPort = 3000,
            Revision = "l-1",
            Capabilities = new GateCapabilities(systemFamily: SystemFamilies.Series30, supportsApb: false, serverInitiated: true),
        });
        Assert.True(gateConfigChanged > beforeCapLoss);
        Assert.False(vm.GateConfigDraft.TryGetEdit("antiPassBack", out _));
        await vm.SaveGateConfigEditsAsync();
    }

    [Fact]
    public void BoardRevisionEdit_WhenBoardModelCleared_PrunesAndOmitsBoardRevision()
    {
        var draft = new GateLoginDraftState();
        var changes = 0;
        draft.Changed += () => changes++;
        draft.Reset(new GateLoginDto
        {
            ConnType = ConnTypes.DksCellular,
            BoardModel = "1837",
            BoardRevision = null,
            Revision = "rev-1",
        });

        draft.SetBoardRevision("K");
        Assert.Equal("K", draft.BoardRevision);

        var beforeReload = changes;
        draft.Reloaded(new GateLoginDto
        {
            ConnType = ConnTypes.DksCellular,
            BoardModel = null,
            BoardRevision = null,
            Revision = "rev-2",
        });

        Assert.True(changes > beforeReload);
        Assert.Null(draft.BoardRevision);
        Assert.Null(draft.BuildUpdateRequest(selectedConnTypeSupportsDkCloud: true).BoardRevision);
    }

    [Fact]
    public void Own200Save_WithPendingDkCloudChoice_AdvancesBaseWithoutForeignNotice()
    {
        var draft = new GateLoginDraftState();
        draft.Reset(new GateLoginDto
        {
            ConnType = ConnTypes.DksCellular,
            DksPhone = "5550100",
            DkCloudEnabled = true,
            DkCloudEntrySystemId = "sys-1",
            Revision = "rev-1",
        });

        draft.SetDkCloudEnabled(false);
        draft.SetDksPhone("5550199");
        var submitted = new GateLoginUpdateRequest(dksUser: null, dksPhone: "5550199", expectedRevision: "rev-1");
        draft.SaveOk(
            new GateLoginDto
            {
                ConnType = ConnTypes.DksCellular,
                DksPhone = "5550199",
                DkCloudEnabled = true,
                DkCloudEntrySystemId = "sys-1",
                Revision = "rev-2",
            },
            submitted);

        Assert.False(draft.DkCloudEnabled);
        Assert.Null(draft.DroppedEditsNotice);
    }

    [Fact]
    public void UnloadedCapabilities_DoNotLockAutoSendOrApb()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((_, _) => Task.FromResult(JsonReply("{}"))))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "rev-1",
            ResidentPortal = new ResidentPortalPrefsDto { Enabled = true, BuzzEnabled = true, AutoSendReroll = false },
            GateConfig = new GateConfigDto { AntiPassBack = "N" },
        });

        Assert.False(vm.HasLoadedCapabilities);
        Assert.True(vm.CanEditAutoSendReroll);
        Assert.True(vm.CanEditAutoSendVisibility);

        vm.SetPortalField("autoSendReroll", "True");
        Assert.True(vm.GetEffectivePortalBool("autoSendReroll"));

        vm.SetGateConfigField("antiPassBack", "Y");
        Assert.True(vm.GateConfigDraft.TryGetEdit("antiPassBack", out var apb) && apb == "Y");
    }

    [Fact]
    public void Architecture_SystemSettingsControlHasNoEditableDraftBackingFields()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var viewsDir = Path.Combine(root, "src", "Doorking.WinUI", "Views");
        var files = Directory.GetFiles(viewsDir, "SystemSettingsControl*.cs");
        Assert.NotEmpty(files);

        string[] forbidden =
        [
            "_portalEnabled",
            "_portalBuzzEnabled",
            "_portalRequirePasskeyForBuzz",
            "_portalShowSnapshots",
            "_portalAllowRequests",
            "_portalAllowSocialLogin",
            "_portalAutoSendReroll",
            "_portalAutoSendVisibility",
            "_portalMaxRerollsPerDay",
            "_repeatedDeniedEnabled",
            "_repeatedDeniedThreshold",
            "_repeatedDeniedWindowMinutes",
            "_dksUser",
            "_gateDksPhone",
            "_gateNetHost",
            "_gateNetPort",
            "_gateSerialDevice",
            "_dkCloudDraftEnabled",
            "_selectedGateConnType",
            "_selectedGateBoardModel",
            "_selectedGateBoardRevision",
            "_selectedGateMemPlus",
        ];

        var hits = new List<string>();
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            foreach (var name in forbidden)
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(text, $@"\b{System.Text.RegularExpressions.Regex.Escape(name)}\b"))
                {
                    hits.Add($"{Path.GetFileName(file)}:{name}");
                }
            }
        }

        Assert.True(hits.Count == 0, "Forbidden editable backing fields found: " + string.Join(", ", hits));
    }

    [Fact]
    public async Task BoardSettings_FacilityCodeEdit_WhenForeignTurnsFacilityOff_StaysVisibleAndKeepsClear()
    {
        var savedBodies = new List<string>();
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/settings", StringComparison.Ordinal))
            {
                savedBodies.Add(await req.Content!.ReadAsStringAsync(ct));
                return JsonReply("""{"revision":"s-2"}""");
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new BoardSettingsViewModel(new DoorkingApiClient(http, store)) { GatePhone = "5550100" };
        var fieldsV1 = new List<GateSettingRowDto>
        {
            new() { Key = "facilityEnabled", Group = "Facility Codes", Name = "Facility Codes", Value = "Yes", Editable = true },
            new() { Key = "facilityCode1", Group = "Facility Codes", Name = "Code 1", Value = "10", Editable = true },
            new() { Key = "siteTitle", Group = "General", Name = "Title", Value = "A", Editable = true },
        };
        vm.SettingsResource.AdoptRead(new SettingsReply { Revision = "s-1", Fields = fieldsV1 });
        vm.AttachResourceEvents();

        // Edit code 1 and an unrelated field.
        vm.SetDraftValue("facilityCode1", "99");
        vm.SetDraftValue("siteTitle", "B");

        // Foreign save turns facilityEnabled off at s-2.
        var fieldsV2 = new List<GateSettingRowDto>
        {
            new() { Key = "facilityEnabled", Group = "Facility Codes", Name = "Facility Codes", Value = "No", Editable = true },
            new() { Key = "facilityCode1", Group = "Facility Codes", Name = "Code 1", Value = "10", Editable = true },
            new() { Key = "siteTitle", Group = "General", Name = "Title", Value = "A", Editable = true },
        };
        vm.SettingsResource.AdoptRead(new SettingsReply { Revision = "s-2", Fields = fieldsV2 });

        // Facility code draft stays visible and preserved even after foreign switch off.
        Assert.True(vm.ShowDependent("facilityEnabled", BoardSettingsViewModel.FacilityCodeDependentKeys));
        Assert.True(vm.DraftValues.ContainsKey("facilityCode1"));
        await vm.SaveDraftsAsync();
        Assert.Single(savedBodies);
        Assert.Contains("facilityCode1", savedBodies[0], StringComparison.Ordinal);
        Assert.Contains("siteTitle", savedBodies[0], StringComparison.Ordinal);

        // Explicit ClearFacilityCodes sends facilityEnabled=No and an empty code; the emptied code stays visible until saved.
        vm.SettingsResource.AdoptRead(new SettingsReply { Revision = "s-3", Fields = fieldsV1 });
        vm.ClearFacilityCodes();
        Assert.True(vm.ShowDependent("facilityEnabled", BoardSettingsViewModel.FacilityCodeDependentKeys));
        await vm.SaveDraftsAsync();
        Assert.Equal(2, savedBodies.Count);
        Assert.Contains("\"facilityEnabled\":\"No\"", savedBodies[1], StringComparison.Ordinal);
        Assert.Contains("\"facilityCode1\":\"\"", savedBodies[1], StringComparison.Ordinal);

        // APB dependent panels stay visible when a dependent key has an unsaved edit.
        var apbFields = new List<GateSettingRowDto>
        {
            new() { Key = "apbMode", Group = "APB", Name = "Mode", Value = "Timed", Editable = true },
            new() { Key = "apbResyncAll", Group = "APB", Name = "Resync All", Value = "Yes", Editable = true },
            new() { Key = "apbResyncList", Group = "APB", Name = "Resync List", Value = "", Editable = true },
            new() { Key = "apbScheduleEnabled", Group = "APB", Name = "Schedule", Value = "Yes", Editable = true },
            new() { Key = "apbScheduleTime", Group = "APB", Name = "Time", Value = "", Editable = true },
        };
        vm.SettingsResource.AdoptRead(new SettingsReply { Revision = "s-4", Fields = apbFields });
        vm.SetDraftValue("apbResyncList", "101");
        vm.SetDraftValue("apbScheduleTime", "08:00");
        vm.SetDraftValue("apbResyncAll", "No");
        vm.SetDraftValue("apbScheduleEnabled", "No");
        vm.SetDraftValue("apbMode", "Off");
        Assert.True(vm.ShowDependent("apbMode", BoardSettingsViewModel.ApbDependentKeys));
        Assert.True(vm.ShowDependent("apbResyncAll", BoardSettingsViewModel.ApbResyncDependentKeys));
        Assert.True(vm.ShowDependent("apbScheduleEnabled", BoardSettingsViewModel.ApbScheduleDependentKeys));
    }

    [Fact]
    public void Architecture_BoardSettingsDependentVisibilityUsesShowDependent()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var viewsDir = Path.Combine(root, "src", "Doorking.WinUI", "Views");
        string[] dependentPanels =
        [
            "FacilityCodesGridBorder.Visibility",
            "ApbDetailsPanel.Visibility",
            "ApbResyncSlotsContainer.Visibility",
            "ApbScheduleDetailsPanel.Visibility",
        ];

        var violations = new List<string>();
        foreach (var file in Directory.GetFiles(viewsDir, "BoardSettingsControl*.cs"))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                foreach (var panel in dependentPanels)
                {
                    if (lines[i].Contains(panel + " =", StringComparison.Ordinal)
                        && !lines[i].Contains("_vm.ShowDependent(", StringComparison.Ordinal))
                    {
                        violations.Add($"{Path.GetFileName(file)}:{i + 1}: {lines[i].Trim()}");
                    }
                }
            }
        }

        Assert.True(violations.Count == 0, "Dependent Visibility must use _vm.ShowDependent: " + string.Join("; ", violations));
    }

    [Fact]
    public async Task LoginCheckSucceeded_WhenFinalGetFails_ShowsConfirmedValues()
    {
        var store = CreateStore();
        var putCalled = false;
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Put && path == "/api/gates/5550100100/login")
            {
                putCalled = true;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted)
                {
                    Content = new StringContent(
                        """{"jobId":"job-ok","login":{"dksUser":"u","connType":"dks_cellular","dksPhone":"5550100100","revision":"r-1a"}}""",
                        System.Text.Encoding.UTF8,
                        "application/json"),
                });
            }

            if (req.Method == HttpMethod.Get && path == "/api/gates/5550100100/job")
            {
                return Task.FromResult(JsonReply("""{"id":"job-ok","state":"done"}"""));
            }

            if (req.Method == HttpMethod.Get && path == "/api/gates/5550100100/login")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)
                {
                    Content = new StringContent("""{"error":"unavailable"}""", System.Text.Encoding.UTF8, "application/json"),
                });
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100100" };
        vm.LoginResource.AdoptRead(new GateLoginDto
        {
            DksUser = "u",
            DksPasswordSet = true,
            ConnType = ConnTypes.DksCellular,
            DksPhone = "5550100100",
            Revision = "r-1",
        });

        vm.LoginDraft.SetDksPhone("5550100199");
        var res = await vm.SaveGateLoginAsync(vm.LoginDraft.Submit(selectedConnTypeSupportsDkCloud: true));

        Assert.True(putCalled);
        Assert.Equal(SaveGateLoginResult.Committed, res);
        Assert.Equal("5550100199", vm.LoginDraft.DksPhone);
        Assert.Equal("5550100199", vm.GateLogin?.DksPhone);
        Assert.NotNull(vm.LoginBaselineError);
    }

    [Fact]
    public void ClearingBoardModel_WithSavedRevision_SendsEmptyBoardRevisionClear()
    {
        var draft = new GateLoginDraftState();
        draft.Reset(new GateLoginDto
        {
            ConnType = ConnTypes.DksCellular,
            BoardModel = "1837",
            BoardRevision = "K",
            Revision = "rev-1",
        });

        draft.SetBoardModel(null);
        var req = draft.BuildUpdateRequest(selectedConnTypeSupportsDkCloud: true);
        Assert.Equal(string.Empty, req.BoardModel);
        Assert.Equal(string.Empty, req.BoardRevision);
    }

    [Fact]
    public void BoardSettings_TrackerLockedRelay_RejectsEditAndPrunesOnPrefsChange()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((_, _) => Task.FromResult(JsonReply("{}"))))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new BoardSettingsViewModel(new DoorkingApiClient(http, store)) { GatePhone = "5550100" };
        var fields = new List<GateSettingRowDto>
        {
            new() { Key = "relay1Name", Group = "Relays", Name = "Relay 1", Value = "Main", Editable = true },
            new() { Key = "relay10Name", Group = "Relays", Name = "Relay 10", Value = "Aux", Editable = true },
            new() { Key = "siteTitle", Group = "General", Name = "Title", Value = "A", Editable = true },
        };
        vm.SettingsResource.AdoptRead(new SettingsReply { Revision = "s-1", Fields = fields });
        vm.AttachResourceEvents();

        // Initially unlocked: edit relay1 and relay10 (prefix boundary check).
        vm.SetDraftValue("relay1Name", "Edited1");
        vm.SetDraftValue("relay10Name", "Edited10");
        Assert.True(vm.DraftValues.ContainsKey("relay1Name"));
        Assert.True(vm.DraftValues.ContainsKey("relay10Name"));

        Assert.True(BoardSettingsViewModel.IsRelayKeyLocked("relay1Name", new HashSet<int> { 1 }));
        Assert.False(BoardSettingsViewModel.IsRelayKeyLocked("relay10Name", new HashSet<int> { 1 }));
    }

    [Fact]
    public void Architecture_SystemSettingsControlHasNoDraftWritingTextChangedHandler()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var viewsDir = Path.Combine(root, "src", "Doorking.WinUI", "Views");
        var siteNameFile = Path.Combine(viewsDir, "SystemSettingsControl.Portal.cs");
        var siteNameText = File.ReadAllText(siteNameFile);
        Assert.DoesNotContain("OnGateConfigSiteNameChanged", siteNameText, StringComparison.Ordinal);

        var xamlText = File.ReadAllText(Path.Combine(viewsDir, "SystemSettingsControl.xaml"));
        Assert.DoesNotContain("OnGateConfigSiteNameChanged", xamlText, StringComparison.Ordinal);
        Assert.Contains("Text=\"{x:Bind GateConfigSiteName, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}\"", xamlText, StringComparison.Ordinal);
        Assert.Contains("Maximum=\"10\"", xamlText, StringComparison.Ordinal);
    }

    [Fact]
    public void SerialBaud_ConnTypeAndProfileChange_SendsResolvedEffectiveRate()
    {
        var draft = new GateLoginDraftState();
        draft.Reset(new GateLoginDto
        {
            ConnType = ConnTypes.DksCellular,
            BoardModel = "1837",
            BoardRevision = "K",
            SerialBaud = null,
            Revision = "rev-1",
        });

        draft.SetConnType(ConnTypes.LocalSerial);
        draft.SetBoardRevision("M");

        var req = draft.BuildUpdateRequest(selectedConnTypeSupportsDkCloud: false, allowedSerialBauds: [9600, 19200]);
        Assert.Equal(19200, req.SerialBaud);

        // If target profile allows only 9600, sends 9600.
        var reqRestricted = draft.BuildUpdateRequest(selectedConnTypeSupportsDkCloud: false, allowedSerialBauds: [9600]);
        Assert.Equal(9600, reqRestricted.SerialBaud);
    }

    [Fact]
    public void BoardSettings_PrefsChangeToTracker_PrunesLockedRelayAndUnavailableElevatorMask()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((_, _) => Task.FromResult(JsonReply("{}"))))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new BoardSettingsViewModel(new DoorkingApiClient(http, store)) { GatePhone = "5550100" };
        vm.ApplyGateCapabilities(
            new GateCapabilities(systemFamily: SystemFamilies.Series30, supportsTracker: true, supportsElevators: true, maxRelays: 19),
            openableRelays: [0, 1, 2]);
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "p-1",
            Tracker = new GateTrackerDto { Enabled = false },
        });
        vm.SettingsResource.AdoptRead(new SettingsReply
        {
            Revision = "s-1",
            Fields =
            [
                new GateSettingRowDto { Key = "relay1Time", Group = "Relays", Name = "R1 Time", Value = "05", Editable = true },
                new GateSettingRowDto { Key = "relay1Elevators", Group = "Elevators", Name = "R1 Elev", Value = "00000000", Editable = true },
                new GateSettingRowDto { Key = "relay5Elevators", Group = "Elevators", Name = "R5 Elev", Value = "00000000", Editable = true },
            ],
        });
        vm.AttachResourceEvents();

        vm.SetDraftValue("relay1Time", "10");
        vm.SetDraftValue("relay1Elevators", "10000000");
        Assert.True(vm.DraftValues.ContainsKey("relay1Time"));
        Assert.True(vm.DraftValues.ContainsKey("relay1Elevators"));

        // Tracker enabled via Prefs change: relay 1 becomes a Tracker command relay -> drafts pruned + notice.
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "p-2",
            Tracker = new GateTrackerDto { Enabled = true, Tracker1 = true },
        });

        Assert.False(vm.DraftValues.ContainsKey("relay1Time"));
        Assert.False(vm.DraftValues.ContainsKey("relay1Elevators"));
        Assert.NotNull(vm.ErrorMessage);

        // Unavailable relay 5 elevator mask is rejected when HasLoadedOpenableRelays && Prefs is not null.
        vm.SetDraftValue("relay5Elevators", "10000000");
        Assert.False(vm.DraftValues.ContainsKey("relay5Elevators"));
    }

    [Fact]
    public async Task BoardSettings_LoadInternalAsync_AdoptsPrefsBeforeSettings()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"revision":"p-1","tracker":{"enabled":true,"tracker1":true}}"""));
            }

            if (path.EndsWith("/settings", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"revision":"s-1","fields":[{"key":"relay1Time","group":"Relays","name":"R1","value":"05","editable":true}]}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new BoardSettingsViewModel(new DoorkingApiClient(http, store)) { GatePhone = "5550100" };
        var order = new List<string>();
        vm.PrefsResource.BaselineChanged += _ => order.Add("prefs");
        vm.SettingsResource.BaselineChanged += _ => order.Add("settings");

        await vm.LoadAsync("5550100");
        Assert.Equal(["prefs", "settings"], order);
    }

    [Fact]
    public async Task PortalBuzzRelays_NeverConfigured_UsesFirstOpenableAndAlwaysPersists()
    {
        var putBodies = new List<string>();
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                putBodies.Add(await req.Content!.ReadAsStringAsync(ct));
                return JsonReply("""{"revision":"p-2","residentPortal":{"enabled":true,"buzzEnabled":true,"buzzRelays":[1]}}""");
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.ApplyOpenableRelays([1, 2]);
        vm.PrefsResource.AdoptRead(new GatePrefsDto { Revision = "p-1", ResidentPortal = null });

        // Absent residentPortal on 1834/1818 ([1,2]) defaults to first openable relay 1.
        Assert.Contains(1, vm.GetEffectivePortalBuzzRelays());
        Assert.DoesNotContain(0, vm.GetEffectivePortalBuzzRelays());
        Assert.Equal(2, vm.GetEffectivePortalInt("maxRerollsPerDay", 2));
        Assert.False(vm.GetEffectivePortalBool("showSnapshots"));

        // Enable portal + buzz untouched: still persists buzzRelays:[1].
        vm.SetPortalField("enabled", "True");
        vm.SetPortalField("buzzEnabled", "True");
        await vm.SavePortalEditsAsync();
        Assert.Single(putBodies);
        Assert.Contains("\"buzzRelays\":[1]", putBodies[0], StringComparison.Ordinal);

        // Unticking relay 1 sends buzzRelays:[].
        vm.PrefsResource.AdoptRead(new GatePrefsDto { Revision = "p-2", ResidentPortal = null });
        vm.SetPortalField("enabled", "True");
        vm.SetPortalField("buzzEnabled", "True");
        vm.SetPortalField("buzzRelays", string.Empty);
        await vm.SavePortalEditsAsync();
        Assert.Equal(2, putBodies.Count);
        Assert.Contains("\"buzzRelays\":[]", putBodies[1], StringComparison.Ordinal);

        // Stored list [3, 11] untouched is NOT resent.
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "p-3",
            ResidentPortal = new ResidentPortalPrefsDto { Enabled = true, BuzzEnabled = true, BuzzRelays = [3, 11] },
        });
        vm.SetPortalField("allowRequests", "False");
        await vm.SavePortalEditsAsync();
        Assert.Equal(3, putBodies.Count);
        Assert.DoesNotContain("buzzRelays", putBodies[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task TargetCapabilities_RevertToSavedWhilePendingOrFailed_RestoresSavedBaud()
    {
        var capsCalls = 0;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/gate-capabilities", StringComparison.Ordinal))
            {
                capsCalls++;
                if (capsCalls == 1)
                {
                    return Task.FromResult(JsonReply("""{"connType":"local_serial","capabilities":{"systemFamily":"series30","serialBauds":[9600]}}"""));
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)
                {
                    Content = new StringContent("""{"error":"down"}""", System.Text.Encoding.UTF8, "application/json"),
                });
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.LoginResource.AdoptRead(new GateLoginDto
        {
            ConnType = ConnTypes.LocalSerial,
            BoardModel = "1837",
            BoardRevision = "M",
            SerialBaud = 19200,
            Revision = "l-1",
            Capabilities = new GateCapabilities(systemFamily: SystemFamilies.Series30, serialBauds: [9600, 19200]),
        });

        // Switch to K -> ready with [9600].
        vm.LoginDraft.SetBoardRevision("K");
        await vm.FetchSelectedConnTypeCapabilitiesAsync(ConnTypes.LocalSerial, "1837", "K", null);
        Assert.Equal([9600], vm.AvailableSerialBauds);
        Assert.True(vm.HasReadyTargetCapabilitiesForCurrentTarget);

        // Revert to M -> immediately uses saved capabilities [9600, 19200] even without network probe.
        vm.LoginDraft.SetBoardRevision("M");
        Assert.Equal([9600, 19200], vm.AvailableSerialBauds);
        Assert.True(vm.HasReadyTargetCapabilitiesForCurrentTarget);
        var req = vm.LoginDraft.BuildUpdateRequest(selectedConnTypeSupportsDkCloud: false, allowedSerialBauds: vm.AvailableSerialBauds);
        Assert.Null(req.SerialBaud);

        // Switch to L with failing probe -> not ready.
        vm.LoginDraft.SetBoardRevision("L");
        await vm.FetchSelectedConnTypeCapabilitiesAsync(ConnTypes.LocalSerial, "1837", "L", null);
        Assert.False(vm.HasReadyTargetCapabilitiesForCurrentTarget);
        Assert.NotNull(vm.SelectedConnTypeCapsError);
    }

    [Fact]
    public async Task PortalBuzzRelays_StoredRelaysBeyondStaleOpenable_PreservedOnTick()
    {
        var putBodies = new List<string>();
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                putBodies.Add(await req.Content!.ReadAsStringAsync(ct));
                return JsonReply("""{"revision":"p-2","residentPortal":{"enabled":true,"buzzEnabled":true,"buzzRelays":[0,3,11]}}""");
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        vm.ApplyOpenableRelays([0, 1, 2, 3]);
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "p-1",
            ResidentPortal = new ResidentPortalPrefsDto { Enabled = true, BuzzEnabled = true, BuzzRelays = [3, 11] },
        });

        // Ticking relay 0 preserves stored relay 11 even though stale OpenableRelays lacks 11.
        var next = vm.GetEffectivePortalBuzzRelays();
        next.Add(0);
        vm.SetPortalField("buzzRelays", string.Join(',', next.Order()));
        await vm.SavePortalEditsAsync();

        var body = Assert.Single(putBodies);
        Assert.Contains("\"buzzRelays\":[0,3,11]", body, StringComparison.Ordinal);
    }

    [Fact]
    public void BoardSettings_DraftProjectionVersion_SkipsAcceptedEditsAndFiresOnRefusalPruneAndClear()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((_, _) => Task.FromResult(JsonReply("{}"))))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new BoardSettingsViewModel(new DoorkingApiClient(http, store)) { GatePhone = "5550100" };
        vm.ApplyGateCapabilities(
            new GateCapabilities(systemFamily: SystemFamilies.Series30, supportsTracker: true, maxRelays: 19),
            openableRelays: [0, 1, 2]);
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "p-1",
            Tracker = new GateTrackerDto { Enabled = false },
        });
        vm.SettingsResource.AdoptRead(new SettingsReply
        {
            Revision = "s-1",
            Fields =
            [
                new GateSettingRowDto { Key = "siteTitle", Group = "General", Name = "Title", Value = "A", Editable = true },
                new GateSettingRowDto { Key = "relay1Time", Group = "Relays", Name = "R1 Time", Value = "05", Editable = true },
                new GateSettingRowDto { Key = "readOnly", Group = "General", Name = "RO", Value = "X", Editable = false },
            ],
        });
        vm.AttachResourceEvents();

        // Accepted edit does NOT bump DraftProjectionVersion.
        var afterLoad = vm.DraftProjectionVersion;
        vm.SetDraftValue("siteTitle", "B");
        vm.SetDraftValue("relay1Time", "10");
        Assert.Equal(afterLoad, vm.DraftProjectionVersion);

        // Refused edit bumps DraftProjectionVersion.
        vm.SetDraftValue("readOnly", "Y");
        Assert.Equal(afterLoad + 1, vm.DraftProjectionVersion);

        // Prune on Tracker enable bumps DraftProjectionVersion.
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "p-2",
            Tracker = new GateTrackerDto { Enabled = true, Tracker1 = true },
        });
        Assert.Equal(afterLoad + 2, vm.DraftProjectionVersion);

        // Clear/discard bumps DraftProjectionVersion.
        vm.DiscardDrafts();
        Assert.Equal(afterLoad + 3, vm.DraftProjectionVersion);
    }

    [Fact]
    public void Architecture_BoardSettingsDirtyCheckExcludesDraftValues()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var file = Path.Combine(root, "src", "Doorking.WinUI", "Views", "BoardSettingsControl.xaml.cs");
        var text = File.ReadAllText(file);
        var match = System.Text.RegularExpressions.Regex.Match(
            text,
            @"private void OnVmPropertyChanged\([\s\S]*?Interlocked\.Exchange\(ref _pendingDataDirty, 1\);");
        Assert.True(match.Success);
        Assert.DoesNotContain("BoardSettingsViewModel.DraftValues", match.Value, StringComparison.Ordinal);
        Assert.Contains("BoardSettingsViewModel.DraftProjectionVersion", match.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void ResidentPortalPrefsDto_MissingBuzzRelaysStaysNull_AndMatchesServerDefaults()
    {
        var dto = JsonSerializer.Deserialize(
            """{"enabled":true}""",
            DoorkingJsonContext.Default.ResidentPortalPrefsDto);
        Assert.NotNull(dto);
        Assert.True(dto.Enabled);
        Assert.Null(dto.BuzzRelays);
        Assert.Equal(4, dto.PulseSeconds);
        Assert.Equal(2, dto.MaxRerollsPerDay);
        Assert.False(dto.ShowSnapshots);
        Assert.True(dto.AllowRequests);
        Assert.True(dto.AllowSocialLogin);
    }

    [Theory]
    [InlineData("""{"residentPortal":{"enabled":true}}""", "untouched", "\"buzzRelays\":[1]")]
    [InlineData("""{"residentPortal":{"enabled":true}}""", "tick", "\"buzzRelays\":[1,2]")]
    [InlineData("""{"residentPortal":{"enabled":true}}""", "untick", "\"buzzRelays\":[]")]
    [InlineData("""{"residentPortal":{"enabled":true}}""", "tick_untick", "\"buzzRelays\":[1]")]
    [InlineData("""{"residentPortal":{"enabled":true,"buzzRelays":[]}}""", "untouched", null)]
    [InlineData("""{"residentPortal":{"enabled":true,"buzzRelays":[]}}""", "tick", "\"buzzRelays\":[1]")]
    [InlineData("""{"residentPortal":{"enabled":true,"buzzRelays":[]}}""", "untick", null)]
    [InlineData("""{"residentPortal":{"enabled":true,"buzzRelays":[]}}""", "tick_untick", null)]
    [InlineData("""{"residentPortal":{"enabled":true,"buzzRelays":[1]}}""", "untouched", null)]
    [InlineData("""{"residentPortal":{"enabled":true,"buzzRelays":[1]}}""", "tick", "\"buzzRelays\":[1,2]")]
    [InlineData("""{"residentPortal":{"enabled":true,"buzzRelays":[1]}}""", "untick", "\"buzzRelays\":[]")]
    [InlineData("""{"residentPortal":{"enabled":true,"buzzRelays":[1]}}""", "tick_untick", null)]
    [InlineData("""{"residentPortal":{"enabled":true,"buzzRelays":[3,11]}}""", "untouched", null)]
    [InlineData("""{"residentPortal":{"enabled":true,"buzzRelays":[3,11]}}""", "tick", "\"buzzRelays\":[1,3,11]")]
    [InlineData("""{"residentPortal":{"enabled":true,"buzzRelays":[3,11]}}""", "untick", null)]
    [InlineData("""{"residentPortal":{"enabled":true,"buzzRelays":[3,11]}}""", "tick_untick", null)]
    public async Task PortalBuzzRelays_RealJsonDeserialization_MatchesExpectedPutBody(
        string prefsJson,
        string action,
        string? expectedBuzzRelaysFragment)
    {
        var putBodies = new List<string>();
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                putBodies.Add(await req.Content!.ReadAsStringAsync(ct));
                return JsonReply("""{"revision":"p-2","prefs":{"revision":"p-2","residentPortal":{"enabled":true,"buzzEnabled":true,"buzzRelays":[1]}}}""");
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var parsed = JsonSerializer.Deserialize(prefsJson, DoorkingJsonContext.Default.GatePrefsDto)!;
        parsed.Revision = "p-1";

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
        };
        vm.AttachResourceEvents();
        vm.ApplyOpenableRelays([1, 2]);
        vm.PrefsResource.AdoptRead(parsed);
        vm.SetPortalField("buzzEnabled", "True");

        switch (action)
        {
            case "tick":
                {
                    var next = vm.GetEffectivePortalBuzzRelays();
                    next.Add(next.Contains(1) ? 2 : 1);
                    vm.SetPortalField("buzzRelays", string.Join(',', next.Order()));
                    break;
                }
            case "untick":
                {
                    var next = vm.GetEffectivePortalBuzzRelays();
                    next.Remove(1);
                    vm.SetPortalField("buzzRelays", string.Join(',', next.Order()));
                    break;
                }
            case "tick_untick":
                {
                    var next = vm.GetEffectivePortalBuzzRelays();
                    if (next.Remove(1))
                    {
                        vm.SetPortalField("buzzRelays", string.Join(',', next.Order()));
                        next.Add(1);
                        vm.SetPortalField("buzzRelays", string.Join(',', next.Order()));
                    }
                    else
                    {
                        next.Add(1);
                        vm.SetPortalField("buzzRelays", string.Join(',', next.Order()));
                        next.Remove(1);
                        vm.SetPortalField("buzzRelays", string.Join(',', next.Order()));
                    }

                    break;
                }
        }

        await vm.SavePortalEditsAsync();

        var body = Assert.Single(putBodies);
        if (expectedBuzzRelaysFragment is null)
        {
            Assert.DoesNotContain("\"buzzRelays\"", body, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains(expectedBuzzRelaysFragment, body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task PortalBuzzRelays_OpenableRelaysChangeWithPendingPrefs_UntouchedUsesNewDefaultAndHandMadeStays()
    {
        var putBodies = new List<string>();
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                putBodies.Add(await req.Content!.ReadAsStringAsync(ct));
                return JsonReply("""{"revision":"p-2","prefs":{"revision":"p-2","residentPortal":{"enabled":true,"buzzEnabled":true,"buzzRelays":[0]}}}""");
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var api = new DoorkingApiClient(http, store);
        var untouchedVm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        untouchedVm.AttachResourceEvents();
        untouchedVm.ApplyOpenableRelays([1, 2]);
        untouchedVm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "p-1",
            ResidentPortal = new ResidentPortalPrefsDto { Enabled = true, BuzzEnabled = true, BuzzRelays = null },
        });
        untouchedVm.ApplyOpenableRelays([0, 1, 2]);
        Assert.Equal([0], untouchedVm.GetEffectivePortalBuzzRelays());
        await untouchedVm.SavePortalEditsAsync();
        Assert.Contains("\"buzzRelays\":[0]", putBodies[^1], StringComparison.Ordinal);

        var handMadeVm = new SystemSettingsViewModel(api, new BridgeAdminLockRegistry()) { GatePhone = "5550100" };
        handMadeVm.AttachResourceEvents();
        handMadeVm.ApplyOpenableRelays([1, 2]);
        handMadeVm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "p-1",
            ResidentPortal = new ResidentPortalPrefsDto { Enabled = true, BuzzEnabled = true, BuzzRelays = null },
        });
        handMadeVm.SetPortalField("buzzRelays", string.Empty);
        handMadeVm.SetPortalField("buzzRelays", "1");
        handMadeVm.ApplyOpenableRelays([0, 1, 2]);
        Assert.Equal([1], handMadeVm.GetEffectivePortalBuzzRelays());
        await handMadeVm.SavePortalEditsAsync();
        Assert.Contains("\"buzzRelays\":[1]", putBodies[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void Architecture_OpenableRelaysMapToPrefsPortal_AndConnTypeSyncSkipsCapsFetch()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var vmHandler = File.ReadAllText(Path.Combine(root, "src", "Doorking.WinUI", "Views", "SystemSettingsControl.xaml.cs"));
        Assert.Contains("nameof(SystemSettingsViewModel.OpenableRelays)", vmHandler, StringComparison.Ordinal);
        Assert.Contains("nameof(SystemSettingsViewModel.HasLoadedOpenableRelays)", vmHandler, StringComparison.Ordinal);
        Assert.Contains("SyncFlags.PrefsPortal", vmHandler, StringComparison.Ordinal);

        var users = File.ReadAllText(Path.Combine(root, "src", "Doorking.WinUI", "Views", "SystemSettingsControl.Users.cs"));
        Assert.Contains("if (changed && !_isSyncingGateConnType && !_isSyncingGateLogin)", users, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TargetCapabilities_PendingReloadAndRetryFlow_RecoversWithoutStrandingSave()
    {
        var capsCalls = 0;
        var failNext = false;
        var pendingTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/api/gate-capabilities", StringComparison.Ordinal))
            {
                capsCalls++;
                if (failNext)
                {
                    return Task.FromResult(JsonReply("""{"error":"temporary"}""", System.Net.HttpStatusCode.InternalServerError));
                }

                if (!pendingTcs.Task.IsCompleted && req.RequestUri.Query.Contains("boardRevision=K", StringComparison.Ordinal))
                {
                    return pendingTcs.Task;
                }

                return Task.FromResult(JsonReply("""{"capabilities":{"systemFamily":"series30","serialBauds":[9600],"supportsDkCloud":false}}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
        };
        vm.AttachResourceEvents();
        vm.LoginResource.AdoptRead(new GateLoginDto
        {
            Revision = "l-1",
            SystemFamily = SystemFamilies.Series30,
            ConnType = ConnTypes.Rs232,
            BoardModel = "1837",
            BoardRevision = "M",
            DksUser = "admin",
            DksPasswordSet = true,
            Capabilities = new GateCapabilities(systemFamily: SystemFamilies.Series30, serialBauds: [9600, 19200]),
        });

        // Pending K + login reload keeps the in-flight request for K.
        vm.LoginDraft.SetBoardModel("1837");
        vm.LoginDraft.SetBoardRevision("K");
        vm.SyncTargetCapabilitiesForCurrentTarget();
        Assert.True(vm.IsCheckingSelectedConnTypeCaps);
        vm.LoginResource.AdoptRead(new GateLoginDto
        {
            Revision = "l-2",
            SystemFamily = SystemFamilies.Series30,
            ConnType = ConnTypes.Rs232,
            BoardModel = "1837",
            BoardRevision = "M",
            DksUser = "admin",
            DksPasswordSet = true,
            Capabilities = new GateCapabilities(systemFamily: SystemFamilies.Series30, serialBauds: [9600, 19200]),
        });
        Assert.True(vm.IsCheckingSelectedConnTypeCaps);
        Assert.Equal(1, capsCalls);

        // Switching connection type away and back with revision K still pending stays on K.
        vm.LoginDraft.SetConnType(ConnTypes.DksCellular);
        vm.SyncTargetCapabilitiesForCurrentTarget();
        vm.LoginDraft.SetConnType(ConnTypes.Rs232);
        vm.SyncTargetCapabilitiesForCurrentTarget();
        Assert.True(vm.IsCheckingSelectedConnTypeCaps);

        // Complete with failure, then Retry transitions to READY.
        pendingTcs.SetResult(JsonReply("""{"error":"temporary"}""", System.Net.HttpStatusCode.InternalServerError));
        await WaitUntilAsync(() => !string.IsNullOrWhiteSpace(vm.SelectedConnTypeCapsError));
        Assert.False(vm.HasReadyTargetCapabilitiesForCurrentTarget);

        failNext = false;
        vm.SyncTargetCapabilitiesForCurrentTarget(force: true);
        await WaitUntilAsync(() => vm.HasReadyTargetCapabilitiesForCurrentTarget);
        Assert.Equal([9600], vm.AvailableSerialBauds);
    }

    [Fact]
    public async Task VersionedResource_SupersededRead_AwaitsLatestLoadResult()
    {
        var first = new TaskCompletionSource<GatePrefsDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<GatePrefsDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = 0;

        var resource = new VersionedResource<GatePrefsDto>(
            "5550100",
            "preferences",
            p => p.Revision,
            (_, _) =>
            {
                var n = Interlocked.Increment(ref call);
                return n == 1 ? first.Task : second.Task;
            });

        var firstLoad = resource.LoadWithStatusAsync();
        var secondLoad = resource.LoadWithStatusAsync();

        first.SetResult(new GatePrefsDto { Revision = "p-1" });
        Assert.False(firstLoad.IsCompleted);

        second.SetResult(new GatePrefsDto { Revision = "p-2" });
        Assert.Equal(ResourceLoadStatus.Loaded, await firstLoad);
        Assert.Equal(ResourceLoadStatus.Loaded, await secondLoad);
        Assert.Equal("p-2", resource.Snapshot?.Revision);
    }

    [Fact]
    public async Task BoardSettings_LoadAsync_WaitsForNewerPrefsReadBeforeStartingSettings()
    {
        var firstPrefs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondPrefs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var prefsCalls = 0;
        var settingsStarted = false;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                var n = Interlocked.Increment(ref prefsCalls);
                return n == 1 ? firstPrefs.Task : secondPrefs.Task;
            }

            if (req.RequestUri.AbsolutePath.EndsWith("/settings", StringComparison.Ordinal))
            {
                settingsStarted = true;
                return Task.FromResult(JsonReply("""{"revision":"s-1","fields":[]}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new BoardSettingsViewModel(new DoorkingApiClient(http, store)) { GatePhone = "5550100" };
        vm.AttachResourceEvents();

        var boardLoad = vm.LoadAsync("5550100");
        var newerPrefsLoad = vm.PrefsResource.LoadWithStatusAsync();

        firstPrefs.SetResult(JsonReply("""{"revision":"p-1","tracker":{"enabled":false}}"""));
        await Task.Delay(50);
        Assert.False(settingsStarted);

        secondPrefs.SetResult(JsonReply("""{"revision":"p-2","tracker":{"enabled":true,"tracker1":true}}"""));
        await boardLoad;
        Assert.Equal(ResourceLoadStatus.Loaded, await newerPrefsLoad);
        Assert.True(settingsStarted);
        Assert.Equal("p-2", vm.PrefsResource.Snapshot?.Revision);
    }

    [Fact]
    public async Task BoardSettings_FirstLoadThenSaveRelayLabels_SendsExpectedRevision()
    {
        var putBodies = new List<string>();
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return JsonReply("""{"revision":"p-1","relayLabels":{"0":"Main"}}""");
            }

            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath.EndsWith("/settings", StringComparison.Ordinal))
            {
                return JsonReply("""{"revision":"s-1","fields":[]}""");
            }

            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                putBodies.Add(await req.Content!.ReadAsStringAsync(ct));
                return JsonReply("""{"revision":"p-2","relayLabels":{"0":"Front"}}""");
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new BoardSettingsViewModel(new DoorkingApiClient(http, store)) { GatePhone = "5550100" };
        vm.AttachResourceEvents();
        await vm.LoadAsync("5550100");

        await vm.SaveRelayLabelsAsync(new Dictionary<string, string> { ["0"] = "Front" });

        var body = Assert.Single(putBodies);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal("p-1", doc.RootElement.GetProperty("expectedRevision").GetString());
    }

    [Fact]
    public async Task PortalBuzzRelays_UnstoredChoiceWithDisappearedRelay_IntersectsOpenableOnViewAndSave()
    {
        var putBodies = new List<string>();
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                putBodies.Add(await req.Content!.ReadAsStringAsync(ct));
                return JsonReply("""{"revision":"p-2","prefs":{"revision":"p-2","residentPortal":{"enabled":true,"buzzEnabled":true,"buzzRelays":[]}}}""");
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
        };
        vm.AttachResourceEvents();
        vm.ApplyOpenableRelays([0, 1, 2]);
        vm.PrefsResource.AdoptRead(new GatePrefsDto
        {
            Revision = "p-1",
            ResidentPortal = new ResidentPortalPrefsDto { Enabled = true, BuzzEnabled = true, BuzzRelays = null },
        });

        // Hand-made [0] on 1837 ([0,1,2]).
        vm.SetPortalField("buzzRelays", string.Empty);
        vm.SetPortalField("buzzRelays", "0");

        // Profile changes to 1834 ([1,2]); view shows empty and tick+untick 1 still sends [].
        vm.ApplyOpenableRelays([1, 2]);
        Assert.Empty(vm.GetEffectivePortalBuzzRelays());
        var afterTick = vm.GetEffectivePortalBuzzRelays();
        afterTick.Add(1);
        vm.SetPortalField("buzzRelays", string.Join(',', afterTick.Order()));
        afterTick.Remove(1);
        vm.SetPortalField("buzzRelays", string.Join(',', afterTick.Order()));
        Assert.Empty(vm.GetEffectivePortalBuzzRelays());

        await vm.SavePortalEditsAsync();
        var body = Assert.Single(putBodies);
        Assert.Contains("\"buzzRelays\":[]", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TargetCapabilities_TimeoutWithoutCallerCancellation_SetsFailedErrorWithRetry()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/api/gate-capabilities", StringComparison.Ordinal))
            {
                return Task.FromException<HttpResponseMessage>(new TaskCanceledException("Request timed out."));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
        };
        vm.AttachResourceEvents();
        vm.LoginResource.AdoptRead(new GateLoginDto
        {
            Revision = "l-1",
            SystemFamily = SystemFamilies.Series30,
            ConnType = ConnTypes.Rs232,
            BoardModel = "1837",
            BoardRevision = "M",
            DksUser = "admin",
            DksPasswordSet = true,
            Capabilities = new GateCapabilities(systemFamily: SystemFamilies.Series30, serialBauds: [9600, 19200]),
        });

        vm.LoginDraft.SetBoardRevision("K");
        await vm.FetchSelectedConnTypeCapabilitiesAsync(ConnTypes.Rs232, "1837", "K", null);

        Assert.False(string.IsNullOrWhiteSpace(vm.SelectedConnTypeCapsError));
        Assert.False(vm.IsCheckingSelectedConnTypeCaps);
        Assert.False(vm.HasReadyTargetCapabilitiesForCurrentTarget);
    }

    [Fact]
    public async Task StaffGateViewModel_DelayedInitialPrefsFailure_DoesNotClearNewerSharedPrefs()
    {
        var residentsTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var prefsCalls = 0;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/residents", StringComparison.Ordinal))
            {
                return residentsTcs.Task;
            }

            if (req.RequestUri.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                var n = Interlocked.Increment(ref prefsCalls);
                return Task.FromResult(n == 1
                    ? JsonReply("""{"error":"boom"}""", System.Net.HttpStatusCode.InternalServerError)
                    : JsonReply("""{"revision":"p-2","relayLabels":{"0":"Main"}}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var api = new DoorkingApiClient(http, store);
        var registry = new GateResourceRegistry(api);
        var sse = new GateSseClient(http, store);
        using var vm = new StaffGateViewModel(api, sse, registry) { GatePhone = "5550100" };
        vm.AttachResourceEvents();

        var initialLoad = vm.LoadAsync("5550100");
        await WaitUntilAsync(() => registry.ForGate("5550100").Prefs.LoadError is not null);

        // Newer shared prefs load succeeds while residents is still pending.
        Assert.Equal(ResourceLoadStatus.Loaded, await registry.ForGate("5550100").Prefs.LoadWithStatusAsync());
        residentsTcs.SetResult(JsonReply("""{"rows":[]}"""));
        await initialLoad;

        Assert.NotNull(vm.Prefs);
        Assert.Equal("p-2", vm.Prefs.Revision);
    }

    [Fact]
    public async Task SaveGateLoginAsync_Overtaken202Success_SettlesDraftAndDoesNotResendDkCloudOrMasterCode()
    {
        var putBodies = new List<string>();
        var firstLoginGet = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loginGetCount = 0;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Put && path.EndsWith("/login", StringComparison.Ordinal))
            {
                var body = await req.Content!.ReadAsStringAsync(ct);
                putBodies.Add(body);
                if (putBodies.Count == 1)
                {
                    return JsonReply(
                        """{"checking":true,"jobId":"job-1","revision":"l-2","dksUser":"admin","dksPasswordSet":true,"connType":"dks_cellular","systemFamily":"series30","dkCloudEnabled":true,"dkCloudEntrySystemId":"sys-1","boardModel":"1837","boardRevision":"M"}""",
                        System.Net.HttpStatusCode.Accepted);
                }

                return JsonReply(
                    """{"revision":"l-4","dksUser":"admin","dksPasswordSet":true,"connType":"dks_cellular","systemFamily":"series30","dkCloudEnabled":true,"dkCloudEntrySystemId":"sys-b","boardModel":"1837","boardRevision":"K"}""");
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("/job", StringComparison.Ordinal))
            {
                return JsonReply("""{"id":"job-1","state":"done"}""");
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("/login", StringComparison.Ordinal))
            {
                var n = Interlocked.Increment(ref loginGetCount);
                if (n == 1)
                {
                    return await firstLoginGet.Task;
                }

                return JsonReply("""{"revision":"l-3","dksUser":"admin","dksPasswordSet":true,"connType":"dks_cellular","systemFamily":"series30","dkCloudEnabled":false,"boardModel":"1837","boardRevision":"M"}""");
            }

            return JsonReply("{}");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
            GateLoginCheckPollInterval = TimeSpan.Zero,
        };
        vm.AttachResourceEvents();
        vm.LoginResource.AdoptRead(new GateLoginDto
        {
            Revision = "l-1",
            SystemFamily = SystemFamilies.Series30,
            ConnType = ConnTypes.DksCellular,
            BoardModel = "1837",
            BoardRevision = "M",
            DksUser = "admin",
            DksPasswordSet = true,
            DkCloudEnabled = true,
            DkCloudEntrySystemId = "sys-1",
            Capabilities = new GateCapabilities(systemFamily: SystemFamilies.Series30, supportsDkCloud: true),
        });

        vm.LoginDraft.SetDkCloudEnabled(false);
        vm.LoginDraft.SetMasterCode("1234");
        var saveTask = vm.SaveGateLoginAsync(vm.LoginDraft.Submit(true));

        // Let the tagged GET start, then overtake it with an ordinary untagged GET.
        await WaitUntilAsync(() => Volatile.Read(ref loginGetCount) == 1);
        var ordinaryLoad = vm.LoginResource.LoadWithStatusAsync();
        await ordinaryLoad;
        firstLoginGet.SetResult(JsonReply("""{"revision":"l-3","dksUser":"admin","dksPasswordSet":true,"connType":"dks_cellular","systemFamily":"series30","dkCloudEnabled":false,"boardModel":"1837","boardRevision":"M"}"""));
        Assert.Equal(SaveGateLoginResult.Committed, await saveTask);

        // Another admin re-enables DK Cloud; A edits only boardRevision and saves.
        vm.LoginResource.AdoptRead(new GateLoginDto
        {
            Revision = "l-3b",
            SystemFamily = SystemFamilies.Series30,
            ConnType = ConnTypes.DksCellular,
            BoardModel = "1837",
            BoardRevision = "M",
            DksUser = "admin",
            DksPasswordSet = true,
            DkCloudEnabled = true,
            DkCloudEntrySystemId = "sys-b",
            Capabilities = new GateCapabilities(systemFamily: SystemFamilies.Series30, supportsDkCloud: true),
        });
        vm.LoginDraft.SetBoardRevision("K");
        await vm.SaveGateLoginAsync(vm.LoginDraft.Submit(true));

        Assert.Equal(2, putBodies.Count);
        Assert.DoesNotContain("\"dkCloudEnabled\"", putBodies[1], StringComparison.Ordinal);
        Assert.DoesNotContain("\"masterCode\"", putBodies[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveGateLoginAsync_202SuccessWithFailedFinalRead_ClearsSecretAndBannerNamesNewConnType()
    {
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Put && path.EndsWith("/login", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply(
                    """{"checking":true,"jobId":"job-2","revision":"l-2","dksUser":"admin","dksPasswordSet":true,"connType":"dks_cellular","systemFamily":"series30","boardModel":"1837","boardRevision":"M"}""",
                    System.Net.HttpStatusCode.Accepted));
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("/job", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"id":"job-2","state":"done"}"""));
            }

            if (req.Method == HttpMethod.Get && path.EndsWith("/login", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"error":"temporary"}""", System.Net.HttpStatusCode.InternalServerError));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var vm = new SystemSettingsViewModel(new DoorkingApiClient(http, store), new BridgeAdminLockRegistry())
        {
            GatePhone = "5550100",
            GateLoginCheckPollInterval = TimeSpan.Zero,
        };
        vm.AttachResourceEvents();
        vm.LoginResource.AdoptRead(new GateLoginDto
        {
            Revision = "l-1",
            SystemFamily = SystemFamilies.Series30,
            ConnType = ConnTypes.DksCellular,
            BoardModel = "1837",
            BoardRevision = "M",
            DksUser = "admin",
            DksPasswordSet = true,
            Capabilities = new GateCapabilities(systemFamily: SystemFamilies.Series30, serialBauds: [9600, 19200]),
        });

        vm.LoginDraft.SetConnType(ConnTypes.Rs232);
        vm.LoginDraft.SetSerialDevice("COM3");
        vm.LoginDraft.SetMasterCode("5678");
        var res = await vm.SaveGateLoginAsync(vm.LoginDraft.Submit(false, [9600, 19200]));

        Assert.Equal(SaveGateLoginResult.Committed, res);
        Assert.Equal(string.Empty, vm.LoginDraft.MasterCode);
        Assert.Contains(ConnTypeHelper.GetLabel(ConnTypes.Rs232), vm.BannerMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BoardSettings_RegistryClearDuringPendingPrefs_StopsLoadingAndSkipsSettings()
    {
        var prefsTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var settingsStarted = false;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return prefsTcs.Task;
            }

            if (req.RequestUri.AbsolutePath.EndsWith("/settings", StringComparison.Ordinal))
            {
                settingsStarted = true;
                return Task.FromResult(JsonReply("""{"revision":"s-1","fields":[]}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var api = new DoorkingApiClient(http, store);
        var registry = new GateResourceRegistry(api);
        var vm = new BoardSettingsViewModel(api, registry) { GatePhone = "5550100" };
        vm.AttachResourceEvents();

        var loadTask = vm.LoadAsync("5550100");
        Assert.True(vm.IsLoading);

        registry.Clear();
        Assert.False(vm.IsLoading);

        prefsTcs.SetResult(JsonReply("""{"revision":"p-1"}"""));
        await loadTask;

        Assert.False(vm.IsLoading);
        Assert.False(settingsStarted);
    }

    [Fact]
    public async Task StaffGateViewModel_LoadOlderDuringRefresh_RefusedAndThenLoadsPage2()
    {
        var page3Tcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshStarted = false;
        var beforeArgs = new List<string>();
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            var query = req.RequestUri.Query;
            if (path.EndsWith("/data", StringComparison.Ordinal))
            {
                beforeArgs.Add(query);
                if (query.Contains("before=200", StringComparison.Ordinal))
                {
                    return Task.FromResult(JsonReply("""{"transactions":{"rows":[{"ts":2,"user":"p2"}],"next":100}}"""));
                }

                if (query.Contains("before=100", StringComparison.Ordinal))
                {
                    return page3Tcs.Task;
                }

                if (refreshStarted)
                {
                    return refreshTcs.Task;
                }

                return Task.FromResult(JsonReply("""{"transactions":{"rows":[{"ts":3,"user":"p1"}],"next":200}}"""));
            }

            if (path.EndsWith("/residents", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"rows":[]}"""));
            }

            if (path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"revision":"p-1"}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        var api = new DoorkingApiClient(http, store);
        var sse = new GateSseClient(http, store);
        using var vm = new StaffGateViewModel(api, sse) { GatePhone = "5550100" };

        await vm.LoadAsync("5550100");
        await vm.LoadOlderTransactionsAsync();
        Assert.Equal([3L, 2L], vm.Transactions.Select(r => r.Ts).ToArray());

        // Start page 3, then Refresh.
        var page3Task = vm.LoadOlderTransactionsAsync();
        refreshStarted = true;
        var refreshTask = vm.RefreshAsync();

        // While Refresh is running, LoadOlder is refused and does not request before=100 again.
        Assert.False(vm.CanLoadOlderTransactions);
        var countBeforeRefused = beforeArgs.Count;
        await vm.LoadOlderTransactionsAsync();
        Assert.Equal(countBeforeRefused, beforeArgs.Count);

        // Refresh completes with page 1; retrying LoadOlder loads page 2 (before=200), not page 3.
        refreshTcs.SetResult(JsonReply("""{"transactions":{"rows":[{"ts":4}],"next":200}}"""));
        page3Tcs.SetResult(JsonReply("""{"transactions":{"rows":[{"ts":1}],"next":null}}"""));
        await Task.WhenAll(page3Task, refreshTask);

        Assert.Equal([4L], vm.Transactions.Select(r => r.Ts).ToArray());
        Assert.Equal(200, vm.TxNextBefore);
        Assert.True(vm.CanLoadOlderTransactions);

        await vm.LoadOlderTransactionsAsync();
        Assert.Equal([4L, 2L], vm.Transactions.Select(r => r.Ts).ToArray());
        Assert.Equal(100, vm.TxNextBefore);
    }

    [Fact]
    public async Task StaffGateViewModel_StaleOlderPageAfterRefresh_IsNotAppendedAndKeepsNewCursor()
    {
        var olderTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshStarted = false;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            var query = req.RequestUri.Query;
            if (path.EndsWith("/data", StringComparison.Ordinal))
            {
                if (query.Contains("before=200", StringComparison.Ordinal))
                {
                    return olderTcs.Task;
                }

                return Task.FromResult(refreshStarted
                    ? JsonReply("""{"transactions":{"rows":[{"ts":9,"user":"fresh-p1"}],"next":500}}""")
                    : JsonReply("""{"transactions":{"rows":[{"ts":3,"user":"old-p1"}],"next":200}}"""));
            }

            if (path.EndsWith("/residents", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"rows":[]}"""));
            }

            if (path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"revision":"p-1"}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        using var vm = new StaffGateViewModel(new DoorkingApiClient(http, store), new GateSseClient(http, store))
        {
            GatePhone = "5550100",
        };

        await vm.LoadAsync("5550100");
        var olderTask = vm.LoadOlderTransactionsAsync();

        // Refresh replaces list before the older request resolves.
        refreshStarted = true;
        await vm.RefreshAsync();
        Assert.Equal([9L], vm.Transactions.Select(r => r.Ts).ToArray());
        Assert.Equal(500, vm.TxNextBefore);

        olderTcs.SetResult(JsonReply("""{"transactions":{"rows":[{"ts":1}],"next":null}}"""));
        await olderTask;

        Assert.Equal([9L], vm.Transactions.Select(r => r.Ts).ToArray());
        Assert.Equal(500, vm.TxNextBefore);
    }

    [Fact]
    public async Task StaffGateViewModel_CanLoadOlderTransactions_FollowsLoadRefreshErrorAndCancel()
    {
        var gate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failOlder = false;
        var holdNext = false;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            var query = req.RequestUri.Query;
            if (path.EndsWith("/data", StringComparison.Ordinal))
            {
                if (query.Contains("before=200", StringComparison.Ordinal) && failOlder)
                {
                    return Task.FromResult(JsonReply("""{"error":"boom"}""", System.Net.HttpStatusCode.InternalServerError));
                }

                return holdNext
                    ? gate.Task
                    : Task.FromResult(JsonReply("""{"transactions":{"rows":[{"ts":3,"user":"p1"}],"next":200}}"""));
            }

            if (path.EndsWith("/residents", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"rows":[]}"""));
            }

            if (path.EndsWith("/prefs", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonReply("""{"revision":"p-1"}"""));
            }

            return Task.FromResult(JsonReply("{}"));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        using var vm = new StaffGateViewModel(new DoorkingApiClient(http, store), new GateSseClient(http, store))
        {
            GatePhone = "5550100",
        };

        Assert.False(vm.CanLoadOlderTransactions);
        await vm.LoadAsync("5550100");
        Assert.True(vm.CanLoadOlderTransactions);

        // Error on LoadOlder recovers CanLoadOlderTransactions.
        failOlder = true;
        await vm.LoadOlderTransactionsAsync();
        Assert.True(vm.CanLoadOlderTransactions);

        // Refresh disables CanLoadOlderTransactions while running and re-enables on cancel.
        failOlder = false;
        holdNext = true;
        var refreshTask = vm.RefreshAsync();
        Assert.False(vm.CanLoadOlderTransactions);
        vm.InvalidateCache();
        Assert.True(vm.CanLoadOlderTransactions);
        gate.SetResult(JsonReply("""{"transactions":{"rows":[{"ts":3,"user":"p1"}],"next":200}}"""));
        await refreshTask;
        Assert.True(vm.CanLoadOlderTransactions);
    }

    [Fact]
    public void JsonDecoding_DecodesSendResultCheckGateFirstAndAccountFence()
    {
        var job = JsonSerializer.Deserialize(
            """{"state":"failed","what":"send","errorCode":"CLOUD_TRANSMIT_UNKNOWN","recovery":"check_pull","sendResult":"earlierSendArrivedChangesLeft","accountFenceUntil":"2027-01-01T23:32:00Z"}""",
            DoorkingJsonContext.Default.JobDto)!;
        Assert.Equal(JobSendResults.EarlierSendArrivedChangesLeft, job.SendResult);
        Assert.Equal("2027-01-01T23:32:00Z", job.AccountFenceUntil);

        var preview = JsonSerializer.Deserialize(
            """{"checkGateFirst":true,"accountFenceUntil":"2027-01-01T23:32:00Z","sendBlockers":[{"source":"dk_cloud","code":"CLOUD_OPERATION_FENCED","message":"Fenced"}]}""",
            DoorkingJsonContext.Default.SendPreviewDto)!;
        Assert.True(preview.CheckGateFirst);
        Assert.Equal("2027-01-01T23:32:00Z", preview.AccountFenceUntil);
        Assert.Equal(JobErrorCodes.CloudOperationFenced, Assert.Single(preview.SendBlockers).Code);
    }

    [Theory]
    [InlineData("send", "done", "earlierSendArrived", "The last send had arrived. Nothing more to send.")]
    [InlineData("send", "done", "sent", "Sent to gate")]
    [InlineData("send", "done", null, "Sent to gate")]
    [InlineData("send", "failed", "earlierSendArrivedChangesLeft", "The last send had arrived. Changes are still waiting.")]
    [InlineData("send", "failed", "stoppedBeforeSend", "Nothing was sent")]
    [InlineData("residents", "done", null, "Residents pulled")]
    [InlineData("transactions", "done", null, "Transactions pulled")]
    [InlineData("send", "running", null, "Sending to gate")]
    [InlineData(null, "idle", null, "Gate connection")]
    public void FormatJobTitle_ReturnsExactTexts(string? what, string? state, string? sendResult, string expected) =>
        Assert.Equal(expected, DkCloudHelper.FormatJobTitle(what, state, sendResult));

    [Fact]
    public void ActiveAccountFenceLabel_RejectsExpiredMissingInvalidAndDateOnly()
    {
        var now = new DateTimeOffset(2027, 1, 1, 23, 30, 0, TimeSpan.Zero);
        var active = DkCloudHelper.ActiveAccountFenceLabel("2027-01-01T23:32:00Z", now);
        Assert.NotNull(active);
        Assert.Equal(
            $"The last send may still be running. You can send again or pull residents at {active}.",
            DkCloudHelper.AccountFenceMessage(active!));

        Assert.Null(DkCloudHelper.ActiveAccountFenceLabel("2027-01-01T23:30:00Z", now));
        Assert.Null(DkCloudHelper.ActiveAccountFenceLabel("2027-01-01T23:29:00Z", now));
        Assert.Null(DkCloudHelper.ActiveAccountFenceLabel("2027-01-01T23:32Z", now));
        Assert.Null(DkCloudHelper.ActiveAccountFenceLabel("2027-01-01T23:32+00:00", now));
        Assert.Null(DkCloudHelper.ActiveAccountFenceLabel("2027-01-02", now));
        Assert.Null(DkCloudHelper.ActiveAccountFenceLabel("not-a-timestamp", now));
        Assert.Null(DkCloudHelper.ActiveAccountFenceLabel(null, now));
        Assert.Null(DkCloudHelper.ActiveAccountFenceLabel(string.Empty, now));
    }

    [Fact]
    public void SendSummaryCopy_MatchesConditionalContractVerbatim()
    {
        var normal = DkCloudHelper.SendSummaryCopy(checkGateFirst: false);
        Assert.Equal("This send is a full transfer and will also set the gate's clock.", normal.ClockWarning);
        Assert.Equal("This changes the physical gate.", normal.PhysicalGate);
        Assert.Equal("A residents pull runs afterwards to verify the gate holds these changes.", normal.PostSendCheck);
        Assert.Equal("This override is recorded in History.", normal.OverrideHistory);
        Assert.Equal("Overwriting replaces those changes with this app's copy.", normal.CloudOverwrite);

        var checkFirst = DkCloudHelper.SendSummaryCopy(checkGateFirst: true);
        Assert.Equal("If the changes are sent, this is a full transfer and will also set the gate's clock.", checkFirst.ClockWarning);
        Assert.Equal("If the changes are sent, this changes the physical gate.", checkFirst.PhysicalGate);
        Assert.Equal("If the changes are sent, a residents pull runs afterwards to verify the gate holds these changes.", checkFirst.PostSendCheck);
        Assert.Equal("If the changes are sent, this override is recorded in History.", checkFirst.OverrideHistory);
        Assert.Equal("If the changes are sent, overwriting replaces those changes with this app's copy.", checkFirst.CloudOverwrite);
    }

    [Fact]
    public void ResolveSendDialogFence_StripsFenceBlockerOnlyWhenTimestampValid()
    {
        var now = new DateTimeOffset(2027, 1, 1, 23, 30, 0, TimeSpan.Zero);
        var fencedBlocker = new SendBlockerDto { Source = SendBlockerSources.DkCloud, Code = JobErrorCodes.CloudOperationFenced, Message = "Fenced" };
        var otherBlocker = new SendBlockerDto { Source = SendBlockerSources.BoardProfile, Code = "RELAY0", Message = "Other" };

        // Valid future timestamp strips CLOUD_OPERATION_FENCED, keeps other blockers, disables via timed notice.
        var activeState = DkCloudHelper.ResolveSendDialogFence(
            new SendPreviewDto
            {
                AccountFenceUntil = "2027-01-01T23:32:00Z",
                SendBlockers = [fencedBlocker, otherBlocker],
            },
            now);
        Assert.NotNull(activeState.FenceLabel);
        Assert.NotNull(activeState.ActiveFenceUntil);
        Assert.Equal("RELAY0", Assert.Single(activeState.SendBlockers).Code);
        Assert.True(activeState.ActionDisabled);

        // Valid expired timestamp strips CLOUD_OPERATION_FENCED and unlocks when no other blockers exist.
        var expiredState = DkCloudHelper.ResolveSendDialogFence(
            new SendPreviewDto
            {
                AccountFenceUntil = "2027-01-01T23:29:00Z",
                SendBlockers = [fencedBlocker],
            },
            now);
        Assert.Null(expiredState.FenceLabel);
        Assert.Null(expiredState.ActiveFenceUntil);
        Assert.Empty(expiredState.SendBlockers);
        Assert.False(expiredState.ActionDisabled);

        // BridgeUnsafeSection still disables even after fence expiry.
        var bridgeState = DkCloudHelper.ResolveSendDialogFence(
            new SendPreviewDto
            {
                AccountFenceUntil = "2027-01-01T23:29:00Z",
                BridgeUnsafeSection = "directory",
                SendBlockers = [fencedBlocker],
            },
            now);
        Assert.True(bridgeState.ActionDisabled);

        // Missing, invalid, offsetless, or malformed-but-parseable past timestamps fail closed and keep CLOUD_OPERATION_FENCED.
        foreach (var badFence in new string?[]
        {
            null,
            "",
            "not-iso",
            "2027-01-02",
            "2020-01-01 01:00 PM",
            "2020-01-01T01:00 PM",
            "2020-01-01 13:00:00Z",
            "2020-01-01T13:00:00",
            "2020-01-01T13:00:00.Z",
            "2020-01-01T13:00Z",
            "2027-01-01T23:32Z",
            "2027-01-01T23:32+00:00",
        })
        {
            var failClosed = DkCloudHelper.ResolveSendDialogFence(
                new SendPreviewDto
                {
                    AccountFenceUntil = badFence,
                    SendBlockers = [fencedBlocker],
                },
                now);
            Assert.Null(failClosed.FenceLabel);
            Assert.Null(failClosed.ActiveFenceUntil);
            Assert.Equal(JobErrorCodes.CloudOperationFenced, Assert.Single(failClosed.SendBlockers).Code);
            Assert.True(failClosed.ActionDisabled);
        }
    }

    [Fact]
    public void ResolveJobRecovery_CoversAllSendResultsAndFenceTransitions()
    {
        var now = new DateTimeOffset(2027, 1, 1, 23, 30, 0, TimeSpan.Zero);
        var conflict = new CloudConflictItemDto { Kind = "resident", DirectoryCode = "101", Fields = ["phone"] };

        // Done and out-of-band return null.
        Assert.Null(DkCloudHelper.ResolveJobRecovery(new JobDto { State = "done", What = "send", SendResult = "earlierSendArrived" }, isAdmin: true, now));
        Assert.Null(DkCloudHelper.ResolveJobRecovery(new JobDto { State = "failed", ErrorCode = JobErrorCodes.BoardChangedOutOfBand }, isAdmin: true, now));

        // stoppedBeforeSend without recovery returns null (no spurious buttons).
        Assert.Null(DkCloudHelper.ResolveJobRecovery(new JobDto { State = "failed", What = "send", SendResult = "stoppedBeforeSend", Error = "Stopped" }, isAdmin: true, now));

        // earlierSendArrivedChangesLeft: admin gets Send again only; non-admin gets instruction only.
        var arrivedLeftJob = new JobDto
        {
            State = "failed",
            What = "send",
            SendResult = JobSendResults.EarlierSendArrivedChangesLeft,
            Recovery = CloudRecoveryActions.CheckPull,
            Conflicts = [conflict],
        };
        var arrivedAdmin = DkCloudHelper.ResolveJobRecovery(arrivedLeftJob, isAdmin: true, now)!;
        Assert.True(arrivedAdmin.ShowRetry);
        Assert.False(arrivedAdmin.RetryDisabled);
        Assert.False(arrivedAdmin.ShowPull);
        Assert.False(arrivedAdmin.ShowOverwrite);
        Assert.False(arrivedAdmin.ShowPortalLink);
        Assert.Empty(arrivedAdmin.Conflicts);
        Assert.Equal(string.Empty, arrivedAdmin.Instruction);

        var arrivedNonAdmin = DkCloudHelper.ResolveJobRecovery(arrivedLeftJob, isAdmin: false, now)!;
        Assert.False(arrivedNonAdmin.ShowRetry);
        Assert.False(arrivedNonAdmin.ShowPull);
        Assert.False(arrivedNonAdmin.ShowOverwrite);
        Assert.False(arrivedNonAdmin.ShowPortalLink);
        Assert.Empty(arrivedNonAdmin.Conflicts);
        Assert.Equal("Ask a gate admin to check the remaining changes and send again.", arrivedNonAdmin.Instruction);

        // overwrite, retry, repair_in_portal.
        var overwriteAdmin = DkCloudHelper.ResolveJobRecovery(new JobDto { State = "failed", Recovery = CloudRecoveryActions.Overwrite, Conflicts = [conflict] }, isAdmin: true, now)!;
        Assert.True(overwriteAdmin.ShowOverwrite);
        Assert.Single(overwriteAdmin.Conflicts);
        Assert.False(DkCloudHelper.ResolveJobRecovery(new JobDto { State = "failed", Recovery = CloudRecoveryActions.Overwrite }, isAdmin: false, now)!.ShowOverwrite);
        Assert.True(DkCloudHelper.ResolveJobRecovery(new JobDto { State = "failed", Recovery = CloudRecoveryActions.Retry }, isAdmin: true, now)!.ShowRetry);
        Assert.False(DkCloudHelper.ResolveJobRecovery(new JobDto { State = "failed", Recovery = CloudRecoveryActions.Retry }, isAdmin: false, now)!.ShowRetry);
        Assert.True(DkCloudHelper.ResolveJobRecovery(new JobDto { State = "failed", Recovery = CloudRecoveryActions.RepairInPortal }, isAdmin: false, now)!.ShowPortalLink);

        // check_pull + CLOUD_PARTIAL_APPLY: pull enabled, no retry, ignores fence.
        var partialApply = DkCloudHelper.ResolveJobRecovery(
            new JobDto
            {
                State = "failed",
                ErrorCode = JobErrorCodes.CloudPartialApply,
                Recovery = CloudRecoveryActions.CheckPull,
                AccountFenceUntil = "2027-01-01T23:35:00Z",
            },
            isAdmin: true,
            now)!;
        Assert.True(partialApply.ShowPull);
        Assert.False(partialApply.PullDisabled);
        Assert.False(partialApply.ShowRetry);
        Assert.Null(partialApply.ActiveFenceUntil);
        Assert.Equal("Pull residents to check what the gate holds before sending.", partialApply.Instruction);

        // check_pull with active fence: BOTH pull and retry (for admin) shown and DISABLED.
        var fencedJob = new JobDto
        {
            State = "failed",
            ErrorCode = JobErrorCodes.CloudTransmitUnknown,
            Recovery = CloudRecoveryActions.CheckPull,
            AccountFenceUntil = "2027-01-01T23:32:00Z",
        };
        var fencedAdmin = DkCloudHelper.ResolveJobRecovery(fencedJob, isAdmin: true, now)!;
        Assert.True(fencedAdmin.ShowPull);
        Assert.True(fencedAdmin.PullDisabled);
        Assert.True(fencedAdmin.ShowRetry);
        Assert.True(fencedAdmin.RetryDisabled);
        Assert.NotNull(fencedAdmin.ActiveFenceUntil);
        Assert.StartsWith("The last send may still be running. You can send again or pull residents at ", fencedAdmin.Instruction, StringComparison.Ordinal);

        var fencedNonAdmin = DkCloudHelper.ResolveJobRecovery(fencedJob, isAdmin: false, now)!;
        Assert.True(fencedNonAdmin.ShowPull);
        Assert.True(fencedNonAdmin.PullDisabled);
        Assert.False(fencedNonAdmin.ShowRetry);

        // check_pull with expired fence: BOTH pull and retry (for admin) ENABLED.
        var expiredNow = now.AddMinutes(3);
        var expiredAdmin = DkCloudHelper.ResolveJobRecovery(fencedJob, isAdmin: true, expiredNow)!;
        Assert.True(expiredAdmin.ShowPull);
        Assert.False(expiredAdmin.PullDisabled);
        Assert.True(expiredAdmin.ShowRetry);
        Assert.False(expiredAdmin.RetryDisabled);
        Assert.Null(expiredAdmin.ActiveFenceUntil);
        Assert.Equal(
            "It is not known whether the gate received the change. Send again reads the gate first, or pull residents to check what the gate holds.",
            expiredAdmin.Instruction);

        var expiredNonAdmin = DkCloudHelper.ResolveJobRecovery(fencedJob, isAdmin: false, expiredNow)!;
        Assert.True(expiredNonAdmin.ShowPull);
        Assert.False(expiredNonAdmin.PullDisabled);
        Assert.False(expiredNonAdmin.ShowRetry);
        Assert.Equal(
            "It is not known whether the gate received the change. Pull residents to check what the gate holds.",
            expiredNonAdmin.Instruction);

        // check_pull with no valid fence: pull enabled, no retry even for admin.
        var noFenceAdmin = DkCloudHelper.ResolveJobRecovery(
            new JobDto { State = "failed", ErrorCode = JobErrorCodes.CloudTransmitUnknown, Recovery = CloudRecoveryActions.CheckPull },
            isAdmin: true,
            now)!;
        Assert.True(noFenceAdmin.ShowPull);
        Assert.False(noFenceAdmin.PullDisabled);
        Assert.False(noFenceAdmin.ShowRetry);
        Assert.Equal(
            "It is not known whether the gate received the change. Pull residents to check what the gate holds.",
            noFenceAdmin.Instruction);
    }

    [Fact]
    public async Task StaffGateViewModel_RefreshFenceStateAndSendGuardWorkEndToEnd()
    {
        var sendPosts = 0;
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/send", StringComparison.Ordinal))
            {
                sendPosts++;
                return Task.FromResult(JsonReply("""{"ok":true}"""));
            }

            return Task.FromResult(JsonReply("""{"state":"running","what":"send","log":[]}"""));
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        using var vm = new StaffGateViewModel(new DoorkingApiClient(http, store), new GateSseClient(http, store))
        {
            GatePhone = "5550100",
        };
        vm.ApplyGateConnection(new GateInfoDto
        {
            PhoneNumber = "5550100",
            Role = "admin",
            ConnType = ConnTypes.DksCellular,
            Capabilities = new GateCapabilities(serverInitiated: true, writesEnabled: true),
        });

        var futureFence = DateTimeOffset.UtcNow.AddMinutes(5);
        var fenceIso = futureFence.ToString("O");

        // Job fence disables both Pull and Send again until RefreshFenceState past expiry.
        vm.CurrentJob = new JobDto
        {
            State = "failed",
            What = "send",
            ErrorCode = JobErrorCodes.CloudTransmitUnknown,
            Recovery = CloudRecoveryActions.CheckPull,
            AccountFenceUntil = fenceIso,
        };
        Assert.True(vm.HasCloudRecoveryBanner);
        Assert.True(vm.CanCloudCheckPull);
        Assert.True(vm.IsCloudCheckPullDisabled);
        Assert.True(vm.CanCloudRetry);
        Assert.True(vm.IsCloudRetryDisabled);
        Assert.NotNull(vm.ActiveJobFenceUntil);

        var notified = new List<string?>();
        vm.PropertyChanged += (_, e) => notified.Add(e.PropertyName);

        vm.RefreshFenceState(futureFence.AddSeconds(1));
        Assert.True(vm.CanCloudCheckPull);
        Assert.False(vm.IsCloudCheckPullDisabled);
        Assert.True(vm.CanCloudRetry);
        Assert.False(vm.IsCloudRetryDisabled);
        Assert.Null(vm.ActiveJobFenceUntil);
        Assert.Contains(nameof(StaffGateViewModel.IsCloudCheckPullDisabled), notified);
        Assert.Contains(nameof(StaffGateViewModel.IsCloudRetryDisabled), notified);

        // stoppedBeforeSend exposes exact title + job.Error with no recovery buttons.
        vm.CurrentJob = new JobDto
        {
            State = "failed",
            What = "send",
            SendResult = JobSendResults.StoppedBeforeSend,
            Error = "Board busy before send",
        };
        Assert.True(vm.IsStoppedBeforeSend);
        Assert.True(vm.HasCloudRecoveryBanner);
        Assert.Equal("Nothing was sent", vm.JobTitle);
        Assert.Equal("Board busy before send", vm.CloudRecoveryErrorMessage);
        Assert.False(vm.CanCloudRetry);
        Assert.False(vm.CanCloudCheckPull);
        Assert.False(vm.CanCloudOverwrite);
        Assert.False(vm.CanCloudRepairInPortal);

        // SendPreview with valid future fence strips CLOUD_OPERATION_FENCED, exposes conditional copy, and fails closed on ConfirmSendAsync.
        vm.SendPreview = new SendPreviewDto
        {
            CheckGateFirst = true,
            ClockWarning = true,
            AccountFenceUntil = fenceIso,
            DiffHash = new string('b', 64),
            SendBlockers = [new SendBlockerDto { Source = SendBlockerSources.DkCloud, Code = JobErrorCodes.CloudOperationFenced, Message = "Fenced" }],
        };
        Assert.Empty(vm.SendBlockers);
        Assert.False(vm.HasSendBlockers);
        Assert.False(vm.CanConfirmSend);
        Assert.NotEmpty(vm.PreviewFenceNotice);
        Assert.NotNull(vm.ActivePreviewFenceUntil);
        Assert.Equal(DkCloudHelper.CheckGateFirstBannerText, vm.CheckGateFirstNotice);
        Assert.Equal(
            "If the changes are sent, this is a full transfer and will also set the gate's clock.",
            vm.ClockWarningNote);

        await vm.ConfirmSendAsync(vm.SendPreview.DiffHash, vm.GatePhone, vm.SendPreviewGateEventVersion);
        Assert.Equal(0, sendPosts);
        Assert.Equal(vm.PreviewFenceNotice, vm.ErrorMessage);

        vm.RefreshFenceState(futureFence.AddSeconds(1));
        Assert.Empty(vm.PreviewFenceNotice);
        Assert.Null(vm.ActivePreviewFenceUntil);
        Assert.True(vm.CanConfirmSend);
    }

    [Fact]
    public async Task StaffGateViewModel_BannerTitleAndStoppedBeforeSendWithRecoveryAndPullFenceGuard()
    {
        var pullRequests = new List<string>();
        var store = CreateStore();
        using var http = new HttpClient(new FuncHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/pull", StringComparison.Ordinal))
            {
                pullRequests.Add(await req.Content!.ReadAsStringAsync(ct));
                return JsonReply("""{"ok":true}""");
            }

            return JsonReply("""{"state":"running","what":"pull","log":[]}""");
        }))
        {
            BaseAddress = new Uri("https://example.test/"),
        };

        using var vm = new StaffGateViewModel(new DoorkingApiClient(http, store), new GateSseClient(http, store))
        {
            GatePhone = "5550100",
        };
        vm.ApplyGateConnection(new GateInfoDto
        {
            PhoneNumber = "5550100",
            Role = "admin",
            ConnType = ConnTypes.DksCellular,
            Capabilities = new GateCapabilities(serverInitiated: true, writesEnabled: true),
        });

        // stoppedBeforeSend paired with recovery="overwrite" keeps recovery button and uses "Nothing was sent" title.
        vm.CurrentJob = new JobDto
        {
            State = "failed",
            What = "send",
            SendResult = JobSendResults.StoppedBeforeSend,
            ErrorCode = JobErrorCodes.CloudStateConflict,
            Recovery = CloudRecoveryActions.Overwrite,
            Error = "Conflict before send",
        };
        Assert.True(vm.HasCloudRecoveryBanner);
        Assert.False(vm.IsStoppedBeforeSend);
        Assert.Equal("Nothing was sent", vm.CloudRecoveryBannerTitle);
        Assert.Equal("Conflict before send", vm.CloudRecoveryErrorMessage);
        Assert.True(vm.CanCloudOverwrite);

        // stoppedBeforeSend paired with recovery="check_pull" keeps pull recovery and uses "Nothing was sent" title.
        vm.CurrentJob = new JobDto
        {
            State = "failed",
            What = "send",
            SendResult = JobSendResults.StoppedBeforeSend,
            ErrorCode = JobErrorCodes.CloudTransmitUnknown,
            Recovery = CloudRecoveryActions.CheckPull,
            Error = "Unknown before send",
        };
        Assert.True(vm.HasCloudRecoveryBanner);
        Assert.False(vm.IsStoppedBeforeSend);
        Assert.Equal("Nothing was sent", vm.CloudRecoveryBannerTitle);
        Assert.Equal("Unknown before send", vm.CloudRecoveryErrorMessage);
        Assert.True(vm.CanCloudCheckPull);

        // check_pull with SendResult == null never shows "Sending to gate" as the banner title.
        var futureFence = DateTimeOffset.UtcNow.AddMinutes(5);
        vm.CurrentJob = new JobDto
        {
            State = "failed",
            What = "send",
            ErrorCode = JobErrorCodes.CloudTransmitUnknown,
            Recovery = CloudRecoveryActions.CheckPull,
            SendResult = null,
            AccountFenceUntil = futureFence.ToString("O"),
        };
        Assert.Equal("Sending to gate", vm.JobTitle);
        Assert.Equal("DK Cloud send needs attention", vm.CloudRecoveryBannerTitle);

        // Active check_pull fence blocks StartPullAsync("residents") without calling API, but allows "transactions".
        await vm.StartPullAsync("residents");
        Assert.Empty(pullRequests);
        Assert.StartsWith("The last send may still be running. You can send again or pull residents at ", vm.ErrorMessage, StringComparison.Ordinal);

        await vm.StartPullAsync("transactions");
        Assert.Single(pullRequests);
        Assert.Contains("transactions", pullRequests[0], StringComparison.Ordinal);

        // CLOUD_PARTIAL_APPLY with omitted sendResult also uses neutral banner title and allows "residents" pull even with future fence.
        vm.CurrentJob = new JobDto
        {
            State = "failed",
            What = "send",
            ErrorCode = JobErrorCodes.CloudPartialApply,
            Recovery = CloudRecoveryActions.CheckPull,
            SendResult = null,
            AccountFenceUntil = futureFence.ToString("O"),
        };
        Assert.Equal("DK Cloud send needs attention", vm.CloudRecoveryBannerTitle);
        await vm.StartPullAsync("residents");
        Assert.Equal(2, pullRequests.Count);
        Assert.Contains("residents", pullRequests[1], StringComparison.Ordinal);

        // After fence expiry, StartPullAsync("residents") is allowed for check_pull.
        vm.CurrentJob = new JobDto
        {
            State = "failed",
            What = "send",
            ErrorCode = JobErrorCodes.CloudTransmitUnknown,
            Recovery = CloudRecoveryActions.CheckPull,
            AccountFenceUntil = futureFence.ToString("O"),
        };
        vm.RefreshFenceState(futureFence.AddSeconds(1));
        await vm.StartPullAsync("residents");
        Assert.Equal(3, pullRequests.Count);
    }
}
