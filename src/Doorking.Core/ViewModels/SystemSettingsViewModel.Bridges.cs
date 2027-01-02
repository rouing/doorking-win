using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Doorking.Core.Domain;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed record BridgeActionOutcome(bool Succeeded, string Message);

/// <summary>Outcome of <see cref="SystemSettingsViewModel.ClaimBridgeAsync"/>.</summary>
public enum ClaimBridgeResult
{
    Claimed,
    SettingsChanged,
    Conflict,
    Failed,
}

/// <summary>One Gate-Owned Bridge row in System Settings, with display text and the actions its capabilities allow.</summary>
public sealed class BridgeRowItem
{
    public BridgeRowItem(BridgeDeviceInfo bridge, GithubBridgeOtaVariant? latestVariant)
    {
        Bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        Title = string.IsNullOrWhiteSpace(bridge.Name) ? bridge.DisplayId : bridge.Name;
        var revoked = string.Equals(bridge.State, BridgeWire.StateRevoked, StringComparison.OrdinalIgnoreCase);
        StatusText = revoked ? "Revoked" : bridge.Online ? "Online" : "Offline";
        var firmware = string.IsNullOrWhiteSpace(bridge.Firmware) ? "Firmware unknown" : $"Firmware {bridge.Firmware!.Trim()}";
        HasUpdate = !revoked
            && latestVariant is not null
            && ConnTypeHelper.IsNewerSemver(latestVariant.Version, bridge.Firmware);
        UpdateBadgeText = HasUpdate ? $"Update v{latestVariant!.Version.TrimStart('v', 'V')}" : string.Empty;
        CanIdentify = !revoked && bridge.Online && bridge.Features?.Contains("identify_led") == true;
        IsRevoked = revoked;
        CanRevoke = !revoked;
        CanActivate = !revoked;
        DetailText = $"{ConnTypeHelper.FormatBoardVariant(bridge.BoardVariant)} · {ConnTypeHelper.FormatKeySource(bridge.KeySource)} · {firmware}";
    }

    public BridgeDeviceInfo Bridge { get; }

    public string Title { get; }

    public string StatusText { get; }

    public bool IsRevoked { get; }

    public string DetailText { get; }

    public bool HasUpdate { get; }

    public string UpdateBadgeText { get; }

    public bool CanIdentify { get; }

    public bool CanRevoke { get; }

    /// <summary>True when this bridge can be made the gate's active connection.</summary>
    public bool CanActivate { get; }
}

/// <summary>Gate-Owned Bridges (<c>/api/gates/{phone}/bridges</c>): list, claim, rename, identify, revoke, forget, admin and OTA.</summary>
public sealed partial class SystemSettingsViewModel
{
    /// <summary>Shown in place of the connection editor when the gate's connection type is newer than this app (<c>UD-B10</c>).</summary>
    public const string UnknownConnTypeNote = "Manage this gate's connection from the web app.";

    public ObservableCollection<BridgeRowItem> Bridges { get; } = [];

    /// <summary>False when the gate's saved connection type is unknown to this app; Gate Login is then read-only.</summary>
    public bool IsConnTypeKnown => ConnTypeHelper.IsKnown(GateLogin?.ConnType);

    /// <summary>True when the Gate-Owned Bridges section is shown: the server accepts bridges or the gate already uses one.</summary>
    public bool ShowBridgeSection =>
        IsConnTypeKnown
        && (Transports?.BridgeEnabled == true
            || string.Equals(ConnTypeHelper.Normalize(GateLogin?.ConnType), ConnTypes.SerialBridge, StringComparison.Ordinal));

    [ObservableProperty]
    public partial bool BridgeBusy { get; set; }

    /// <summary>True when the last bridge list load failed; the view then waits for an explicit Refresh instead of retrying.</summary>
    public bool HasBridgeLoadError { get; private set; }

    [ObservableProperty]
    public partial string? BridgeErrorMessage { get; set; }

    [ObservableProperty]
    public partial string? BridgeStatusMessage { get; set; }

    [ObservableProperty]
    public partial GithubBridgeOtaLatest? GithubLatest { get; set; }

    /// <summary>Clears bridge state when the active gate changes.</summary>
    private void ResetBridgeState()
    {
        ViewModelSyncHelper.SafeReplace(_syncLock, Bridges, []);
        GithubLatest = null;
        BridgeErrorMessage = null;
        BridgeStatusMessage = null;
        HasBridgeLoadError = false;
    }

    /// <summary>Loads this gate's bridges and the latest GitHub OTA release (the release is best effort).</summary>
    public Task LoadBridgesAsync(CancellationToken ct = default) =>
        ViewModelSyncHelper.InvokeOnContextAsync(_bridgeUiContext, () => LoadBridgesOnUiAsync(ct));

    private async Task LoadBridgesOnUiAsync(CancellationToken ct)
    {
        if (!ShowBridgeSection || string.IsNullOrWhiteSpace(GatePhone))
        {
            ViewModelSyncHelper.SafeReplace(_syncLock, Bridges, []);
            return;
        }

        BridgeErrorMessage = null;
        HasBridgeLoadError = false;
        await _page.RunAsync(
            _activeResources,
            busy => BridgeBusy = busy,
            error =>
            {
                HasBridgeLoadError = true;
                BridgeErrorMessage = error;
            },
            false,
            async action =>
            {
                var listTask = _api.ListBridgesAsync(action.Phone, ct);
                var latestTask = ViewModelApiHelper.TryApiCallAsync(() => _api.GetGithubBridgeOtaLatestAsync(false, ct), ct);
                var list = await action.ReadAsync(listTask);
                GithubLatest = await action.ReadAsync(latestTask);
                ApplyBridges(list);
                return true;
            },
            ct: ct);
    }

    private void ApplyBridges(IReadOnlyList<BridgeDeviceInfo> list)
    {
        var rows = list.Select(b => new BridgeRowItem(b, FindLatestVariant(b))).ToList();
        ViewModelSyncHelper.SafeReplace(_syncLock, Bridges, rows);
    }

    private GithubBridgeOtaVariant? FindLatestVariant(BridgeDeviceInfo bridge) => FindVariant(GithubLatest, bridge);

    private static GithubBridgeOtaVariant? FindVariant(GithubBridgeOtaLatest? release, BridgeDeviceInfo bridge) =>
        release?.Variants.FirstOrDefault(v => string.Equals(v.BoardVariant, bridge.BoardVariant, StringComparison.Ordinal));

    /// <summary>False, with the reason shown, when a bridge action cannot start now.</summary>
    private bool CanStartBridgeAction()
    {
        if (IsAdmin && !BridgeBusy && !string.IsNullOrWhiteSpace(GatePhone))
        {
            return true;
        }

        BridgeStatusMessage = null;
        BridgeErrorMessage = BridgeBusy
            ? "Another bridge action is running. Try again when it finishes."
            : "Select a gate you administer before managing its bridges.";
        return false;
    }

    private Task<T> RunBridgeActionAsync<T>(
        T whenStopped,
        Func<GateAction, Task<T>> body,
        Func<Exception, string>? formatError = null,
        CancellationToken ct = default)
    {
        BridgeErrorMessage = null;
        BridgeStatusMessage = null;
        return _page.RunAsync(
            _activeResources, busy => BridgeBusy = busy, error => BridgeErrorMessage = error, whenStopped, body, formatError, ct);
    }

    /// <summary>Claims a pending bridge (<c>AC-3</c>); refused unless <c>deviceId</c>, <c>name</c> and a full code are given.</summary>
    public Task<ClaimBridgeResult> ClaimBridgeAsync(string? deviceId, string? name, string? claimCode, bool assign = false, string? basedOn = null, CancellationToken ct = default) =>
        ViewModelSyncHelper.InvokeOnContextAsync(_bridgeUiContext, () => ClaimBridgeOnUiAsync(deviceId, name, claimCode, assign, basedOn, ct));

    private async Task<ClaimBridgeResult> ClaimBridgeOnUiAsync(string? deviceId, string? name, string? claimCode, bool assign, string? basedOn, CancellationToken ct)
    {
        var id = (deviceId ?? string.Empty).Trim();
        var label = (name ?? string.Empty).Trim();
        var code = CrockfordCodeHelper.FormatPartial(claimCode);
        if (id.Length == 0 || label.Length == 0 || code.Length != 9)
        {
            BridgeErrorMessage = "Enter the bridge device ID, a name, and the 8-character claim code (XXXX-XXXX).";
            return ClaimBridgeResult.Failed;
        }

        if (assign && string.IsNullOrWhiteSpace(basedOn))
        {
            BridgeErrorMessage = "Cannot assign a bridge until connection settings are loaded. Retry loading first.";
            return ClaimBridgeResult.Failed;
        }

        var request = new ClaimBridgeRequest
        {
            DeviceId = id,
            Name = label,
            ClaimCode = code,
            Assign = assign,
            ExpectedRevision = assign ? basedOn : null,
        };

        var submissionId = assign ? Guid.NewGuid() : (Guid?)null;
        if (submissionId is { } claimSubmissionId)
        {
            _pendingClaimAssignSubmissionId = claimSubmissionId;
        }

        return await RunBridgeActionAsync(ClaimBridgeResult.Failed, async action =>
        {
            var owner = action.Gate;
            GateLoginDto? inlineLogin = null;
            try
            {
                if (submissionId is { } assignId)
                {
                    var save = await action.SaveVersionedAsync(owner.ClaimAndAssignBridgeAsync(request, basedOn, assignId, ct));
                    if (!save.Succeeded)
                    {
                        return save.IsSettingsChanged
                            ? ClaimBridgeResult.SettingsChanged
                            : (save.WasConflict ? ClaimBridgeResult.Conflict : ClaimBridgeResult.Failed);
                    }

                    inlineLogin = save.Reply?.Login;
                }
                else
                {
                    await action.SaveAsync(_api.ClaimBridgeAsync(action.Phone, request, ct));
                }
            }
            finally
            {
                if (submissionId is { } doneId && _pendingClaimAssignSubmissionId == doneId)
                {
                    _pendingClaimAssignSubmissionId = null;
                }
            }

            BridgeStatusMessage = $"Claimed bridge {label}.";
            await ReloadBridgesQuietlyAsync(action, ct);
            if (!assign)
            {
                return ClaimBridgeResult.Claimed;
            }

            ClearBridgeClaimAssignSilently();
            if (inlineLogin is { } savedNow)
            {
                await ApplySavedGateConnectionToShellAsync(action, savedNow, ct);
            }
            else
            {
                var status = await action.ReadAsync(owner.Login.LoadWithStatusAsync(ct));
                if (status == ResourceLoadStatus.Loaded && owner.Login.Data is { } saved)
                {
                    if (!_resourcesAttached && owner.Login.Snapshot is { } s)
                    {
                        ApplyLoginSnapshot(s);
                    }

                    await ApplySavedGateConnectionToShellAsync(action, saved, ct);
                }
            }

            return ClaimBridgeResult.Claimed;
        }, ct: ct);
    }

    public Task RenameBridgeAsync(BridgeDeviceInfo bridge, string name, CancellationToken ct = default) =>
        ViewModelSyncHelper.InvokeOnContextAsync(_bridgeUiContext, () => RenameBridgeOnUiAsync(bridge, name, ct));

    private async Task RenameBridgeOnUiAsync(BridgeDeviceInfo bridge, string name, CancellationToken ct)
    {
        var label = (name ?? string.Empty).Trim();
        if (label.Length == 0)
        {
            BridgeErrorMessage = "Enter a name for the bridge.";
            return;
        }

        if (!CanStartBridgeAction())
        {
            return;
        }

        await RunBridgeActionAsync(false, async action =>
        {
            await action.SaveAsync(_api.RenameBridgeAsync(action.Phone, bridge.Id, label, ct));
            BridgeStatusMessage = "Bridge renamed.";
            await ReloadBridgesQuietlyAsync(action, ct);
            return true;
        }, ct: ct);
    }

    public Task<BridgeActionOutcome> IdentifyBridgeAsync(BridgeDeviceInfo bridge, bool showInList = true, CancellationToken ct = default) =>
        RunRegistrationOpAsync(bridge.Id, async (phone, token) =>
        {
            if (bridge.Features?.Contains("identify_led") != true)
            {
                return new BridgeActionOutcome(false, "This bridge has no identify LED.");
            }

            var reply = await _api.IdentifyBridgeAsync(phone, bridge.Id, null, token);
            return reply.LedSupported
                ? new BridgeActionOutcome(true, "The bridge LED is blinking.")
                : new BridgeActionOutcome(false, "This bridge has no identify LED.");
        }, showInList, isChange: false, ct);

    public Task<BridgeActionOutcome> RevokeBridgeAsync(BridgeDeviceInfo bridge, bool showInList = true, CancellationToken ct = default) =>
        RunRegistrationOpAsync(bridge.Id, async (phone, token) =>
        {
            await _api.RevokeBridgeAsync(phone, bridge.Id, token);
            return new BridgeActionOutcome(true, "Bridge revoked.");
        }, showInList, isChange: true, ct, action => ReloadBridgesQuietlyAsync(action, ct));

    public Task<BridgeActionOutcome> ForgetBridgeAsync(BridgeDeviceInfo bridge, bool showInList = true, CancellationToken ct = default)
    {
        IReadOnlyList<BridgeDeviceInfo> remaining = [];
        return RunRegistrationOpAsync(bridge.Id, async (phone, token) =>
        {
            remaining = await _api.ForgetBridgeAsync(phone, bridge.Id, token);
            return new BridgeActionOutcome(true, "Bridge forgotten.");
        }, showInList, isChange: true, ct, _ =>
        {
            ApplyBridges(remaining);
            return Task.CompletedTask;
        });
    }

    // The overlay owns its feedback; the app-scoped lock still serializes its bridge operations.
    private Task<BridgeActionOutcome> RunRegistrationOpAsync(
        string bridgeId,
        Func<string, CancellationToken, Task<BridgeActionOutcome>> operation,
        bool showInList,
        bool isChange,
        CancellationToken ct,
        Func<GateAction, Task>? updateList = null) =>
        ViewModelSyncHelper.InvokeOnContextAsync(_bridgeUiContext, async () =>
        {
            var phone = GatePhone;
            if (!IsAdmin || string.IsNullOrWhiteSpace(phone))
            {
                return Report(new BridgeActionOutcome(false, "Select a gate you administer before managing its bridges."));
            }

            if (showInList && BridgeBusy)
            {
                return Report(new BridgeActionOutcome(false, "Another bridge action is running. Try again when it finishes."));
            }

            if (showInList)
            {
                BridgeErrorMessage = BridgeStatusMessage = null;
            }

            // The overlay shows the outcome itself, also when the page has moved on.
            var outcome = new BridgeActionOutcome(false, "The bridge action did not finish.");
            await _page.RunAsync(
                _activeResources,
                busy =>
                {
                    if (showInList)
                    {
                        BridgeBusy = busy;
                    }
                },
                error => Report(new BridgeActionOutcome(false, error ?? string.Empty)),
                false,
                async action =>
                {
                    await (isChange ? action.SaveAsync(RunLockedAsync(action)) : action.ReadAsync(RunLockedAsync(action)));
                    Report(outcome);
                    if (outcome.Succeeded && updateList is not null)
                    {
                        await updateList(action);
                    }

                    return true;
                },
                ex => (outcome = new BridgeActionOutcome(false, BridgeAdminViewModel.FormatBridgeError(ex))).Message,
                ct);
            return outcome;

            // The wait for the lock can outlast the sign-in, so that is checked once the lock is held.
            async Task<BridgeActionOutcome> RunLockedAsync(GateAction action) =>
                outcome = await _bridgeLocks.WithLockAsync(
                    bridgeId,
                    token =>
                    {
                        action.ThrowIfSignedOut();
                        return operation(phone, token);
                    },
                    ct);

            BridgeActionOutcome Report(BridgeActionOutcome outcome)
            {
                if (showInList)
                {
                    BridgeErrorMessage = outcome.Succeeded ? null : outcome.Message;
                    BridgeStatusMessage = outcome.Succeeded ? outcome.Message : null;
                }

                return outcome;
            }
        });

    public void SetBridgeStatusMessage(string message) =>
        ViewModelSyncHelper.PostToContext(_bridgeUiContext, () =>
        {
            BridgeErrorMessage = null;
            BridgeStatusMessage = message;
        });

    // Starts the latest compatible OTA without selecting or changing the gate's active bridge.
    public Task<bool> OneClickUpdateBridgeAsync(BridgeDeviceInfo bridge, CancellationToken ct = default) =>
        ViewModelSyncHelper.InvokeOnContextAsync(_bridgeUiContext, () => OneClickUpdateOnUiAsync(bridge, ct));

    private async Task<bool> OneClickUpdateOnUiAsync(BridgeDeviceInfo bridge, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        if (!CanStartBridgeAction())
        {
            return false;
        }

        var knownRelease = GithubLatest;
        var variant = FindVariant(knownRelease, bridge);
        if (variant is null || !ConnTypeHelper.IsNewerSemver(variant.Version, bridge.Firmware))
        {
            BridgeErrorMessage = "This bridge is already on the latest firmware release.";
            return false;
        }

        return await RunBridgeActionAsync(false, async action =>
        {
            var version = await action.SaveAsync(ImportAndStartAsync(action));
            BridgeStatusMessage = $"Update to v{version.TrimStart('v', 'V')} started.";
            return true;
        }, BridgeAdminViewModel.FormatBridgeError, ct);

        async Task<string> ImportAndStartAsync(GateAction action)
        {
            var releaseId = variant.ReleaseId;
            if (!variant.AlreadyImported || string.IsNullOrWhiteSpace(releaseId))
            {
                var imported = await _api.ImportGithubBridgeOtaAsync(knownRelease?.Tag, bridge.BoardVariant, ct);
                releaseId = imported.Imported.FirstOrDefault(r => string.Equals(r.BoardVariant, bridge.BoardVariant, StringComparison.Ordinal))?.Id
                    ?? imported.Skipped.FirstOrDefault(r => string.Equals(r.BoardVariant, bridge.BoardVariant, StringComparison.Ordinal))?.Id;
                action.ThrowIfSignedOut();
                var release = await ViewModelApiHelper.TryApiCallAsync(() => _api.GetGithubBridgeOtaLatestAsync(true, ct), ct) ?? knownRelease;
                if (action.IsCurrent)
                {
                    GithubLatest = release;
                }

                releaseId ??= FindVariant(release, bridge)?.ReleaseId;
            }

            if (string.IsNullOrWhiteSpace(releaseId))
            {
                throw new InvalidOperationException("Could not locate an imported firmware release for this board.");
            }

            var reply = await _bridgeLocks.WithLockAsync(
                bridge.Id,
                token =>
                {
                    action.ThrowIfSignedOut();
                    return _api.StartBridgeOtaAsync(action.Phone, bridge.Id, releaseId, token);
                },
                ct);
            return reply.Version;
        }
    }

    /// <summary>
    /// Polls <c>GET .../bridges/pending/:id</c> until the bridge reports <c>ready: true</c> or
    /// <c>alreadyRegistered: true</c>, or <paramref name="timeout"/> elapses.
    /// </summary>
    public async Task<PendingBridgeStatus?> PollPendingBridgeReadyAsync(
        string deviceId,
        TimeSpan timeout,
        Action<int>? onElapsedSeconds = null,
        TimeSpan? pollInterval = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(deviceId))
        {
            return null;
        }

        var interval = pollInterval ?? TimeSpan.FromSeconds(2);
        var phone = GatePhone;
        var started = DateTimeOffset.UtcNow;
        var deadline = started + timeout;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var elapsedS = Math.Max(0, (int)(DateTimeOffset.UtcNow - started).TotalSeconds);
            if (onElapsedSeconds is not null)
            {
                await ViewModelSyncHelper.InvokeOnContextAsync(_bridgeUiContext, () => onElapsedSeconds(elapsedS)).ConfigureAwait(false);
            }

            var status = await _api.GetPendingBridgeStatusAsync(phone, deviceId.Trim(), ct).ConfigureAwait(false);
            if (status.Ready || status.AlreadyRegistered == true)
            {
                return status;
            }

            var remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                return status;
            }

            var delay = remaining < interval ? remaining : interval;
            await Task.Delay(delay, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Patches <c>SerialReady</c> and <c>Firmware</c> in-place on the matching bridge row without triggering a list reload.
    /// </summary>
    public void PatchBridgeFromStatus(string bridgeId, bool? serialReady, string? firmware) =>
        ViewModelSyncHelper.PostToContext(_bridgeUiContext, () => PatchBridgeOnUi(bridgeId, serialReady, firmware));

    private void PatchBridgeOnUi(string bridgeId, bool? serialReady, string? firmware)
    {
        if (string.IsNullOrWhiteSpace(bridgeId))
        {
            return;
        }

        var existingRows = Snapshot(Bridges);
        if (existingRows.Count > 0)
        {
            var patched = false;
            var updatedRows = new List<BridgeRowItem>(existingRows.Count);
            foreach (var row in existingRows)
            {
                if (string.Equals(row.Bridge.Id, bridgeId, StringComparison.Ordinal))
                {
                    var updatedBridge = row.Bridge with
                    {
                        SerialReady = serialReady ?? row.Bridge.SerialReady,
                        Firmware = !string.IsNullOrWhiteSpace(firmware) ? firmware.Trim() : row.Bridge.Firmware,
                    };
                    updatedRows.Add(new BridgeRowItem(updatedBridge, FindLatestVariant(updatedBridge)));
                    patched = true;
                }
                else
                {
                    updatedRows.Add(row);
                }
            }

            if (patched)
            {
                ViewModelSyncHelper.SafeReplace(_syncLock, Bridges, updatedRows);
            }
        }

    }

    // Shows a failed reload itself, so that the change before it still counts as done.
    private async Task ReloadBridgesQuietlyAsync(GateAction action, CancellationToken ct)
    {
        try
        {
            ApplyBridges(await action.ReadAsync(_api.ListBridgesAsync(action.Phone, ct)));
        }
        catch (Exception ex) when (ex is not GateActionLeftException && !(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            action.ThrowIfLeft();
            BridgeErrorMessage = ex.Message;
        }
    }
}
