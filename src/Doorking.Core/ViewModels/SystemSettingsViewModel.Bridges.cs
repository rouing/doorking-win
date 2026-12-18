using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Doorking.Core.Domain;
using Doorking.Core.Helpers;
using Doorking.Core.Models;

namespace Doorking.Core.ViewModels;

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

    [ObservableProperty]
    public partial BridgeDeviceInfo? SelectedBridge { get; set; }

    [ObservableProperty]
    public partial BridgeOtaStatus? BridgeOta { get; set; }

    /// <summary>Clears bridge state when the active gate changes.</summary>
    private void ResetBridgeState()
    {
        ViewModelSyncHelper.SafeReplace(_syncLock, Bridges, []);
        SelectBridge(null);
        GithubLatest = null;
        BridgeErrorMessage = null;
        BridgeStatusMessage = null;
        HasBridgeLoadError = false;
    }

    /// <summary>Loads this gate's bridges and the latest GitHub OTA release (the release is best effort).</summary>
    public async Task LoadBridgesAsync(CancellationToken ct = default)
    {
        if (!ShowBridgeSection || string.IsNullOrWhiteSpace(GatePhone))
        {
            ViewModelSyncHelper.SafeReplace(_syncLock, Bridges, []);
            return;
        }

        var phone = GatePhone;
        BridgeBusy = true;
        BridgeErrorMessage = null;
        HasBridgeLoadError = false;
        try
        {
            var listTask = _api.ListBridgesAsync(phone, ct);
            var latestTask = SafeCallAsync(() => _api.GetGithubBridgeOtaLatestAsync(false, ct), ct);
            var list = await listTask.ConfigureAwait(false);
            GithubLatest = await latestTask.ConfigureAwait(false);
            ApplyBridges(list);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            HasBridgeLoadError = true;
            BridgeErrorMessage = ex.Message;
        }
        finally
        {
            BridgeBusy = false;
        }
    }

    private void ApplyBridges(IReadOnlyList<BridgeDeviceInfo> list)
    {
        var rows = list.Select(b => new BridgeRowItem(b, FindLatestVariant(b))).ToList();
        ViewModelSyncHelper.SafeReplace(_syncLock, Bridges, rows);
        if (SelectedBridge is { } selected)
        {
            SelectedBridge = list.FirstOrDefault(b => b.Id == selected.Id);
            if (SelectedBridge is null)
            {
                BridgeOta = null;
            }
        }
    }

    private GithubBridgeOtaVariant? FindLatestVariant(BridgeDeviceInfo bridge) =>
        GithubLatest?.Variants.FirstOrDefault(v => string.Equals(v.BoardVariant, bridge.BoardVariant, StringComparison.Ordinal));

    /// <summary>Runs a bridge action with the shared busy flag and error reporting. Step-up prompts come from the API client.</summary>
    private async Task<T?> RunBridgeAsync<T>(Func<Task<T>> action, string? success = null)
        where T : class
    {
        if (!IsAdmin || BridgeBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        BridgeBusy = true;
        BridgeErrorMessage = null;
        BridgeStatusMessage = null;
        try
        {
            var result = await action().ConfigureAwait(false);
            BridgeStatusMessage = success;
            return result;
        }
        catch (Exception ex)
        {
            BridgeErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            BridgeBusy = false;
        }
    }

    /// <summary>Claims a pending bridge (<c>AC-3</c>); refused unless <c>deviceId</c>, <c>name</c> and a full code are given.</summary>
    public async Task<bool> ClaimBridgeAsync(string? deviceId, string? name, string? claimCode, bool assign = false, CancellationToken ct = default)
    {
        var id = (deviceId ?? string.Empty).Trim();
        var label = (name ?? string.Empty).Trim();
        var code = ConnTypeHelper.FormatClaimCode(claimCode);
        if (id.Length == 0 || label.Length == 0 || code.Length != 9)
        {
            BridgeErrorMessage = "Enter the bridge device ID, a name, and the 8-character claim code (XXXX-XXXX).";
            return false;
        }

        var reply = await RunBridgeAsync(
            () => _api.ClaimBridgeAsync(GatePhone, new ClaimBridgeRequest { DeviceId = id, Name = label, ClaimCode = code, Assign = assign }, ct),
            $"Claimed bridge {label}.").ConfigureAwait(false);
        if (reply is null)
        {
            return false;
        }

        await ReloadBridgesQuietlyAsync(ct).ConfigureAwait(false);
        if (assign)
        {
            // The server switched the gate to serial_bridge; refresh the saved connection shown in Gate Login.
            GateLogin = await SafeCallAsync(() => _api.GetGateLoginAsync(GatePhone, ct), ct).ConfigureAwait(false) ?? GateLogin;
        }

        return true;
    }

    public async Task RenameBridgeAsync(BridgeDeviceInfo bridge, string name, CancellationToken ct = default)
    {
        var label = (name ?? string.Empty).Trim();
        if (label.Length == 0)
        {
            BridgeErrorMessage = "Enter a name for the bridge.";
            return;
        }

        if (await RunBridgeAsync(() => _api.RenameBridgeAsync(GatePhone, bridge.Id, label, ct), "Bridge renamed.").ConfigureAwait(false) is not null)
        {
            await ReloadBridgesQuietlyAsync(ct).ConfigureAwait(false);
        }
    }

    public async Task IdentifyBridgeAsync(BridgeDeviceInfo bridge, CancellationToken ct = default)
    {
        if (bridge.Features?.Contains("identify_led") != true)
        {
            return;
        }

        var reply = await RunBridgeAsync(() => _api.IdentifyBridgeAsync(GatePhone, bridge.Id, null, ct)).ConfigureAwait(false);
        if (reply is not null)
        {
            BridgeStatusMessage = reply.LedSupported ? "The bridge LED is blinking." : "This bridge has no identify LED.";
        }
    }

    public async Task RevokeBridgeAsync(BridgeDeviceInfo bridge, CancellationToken ct = default)
    {
        if (await RunBridgeAsync(() => _api.RevokeBridgeAsync(GatePhone, bridge.Id, ct), "Bridge revoked.").ConfigureAwait(false) is not null)
        {
            await ReloadBridgesQuietlyAsync(ct).ConfigureAwait(false);
        }
    }

    public async Task ForgetBridgeAsync(BridgeDeviceInfo bridge, CancellationToken ct = default)
    {
        var list = await RunBridgeAsync(() => _api.ForgetBridgeAsync(GatePhone, bridge.Id, ct), "Bridge forgotten.").ConfigureAwait(false);
        if (list is not null)
        {
            ApplyBridges(list);
        }
    }

    /// <summary>Chooses the bridge the OTA status refresh acts on.</summary>
    public void SelectBridge(BridgeDeviceInfo? bridge)
    {
        SelectedBridge = bridge;
        BridgeOta = null;
    }

    public void SetBridgeStatusMessage(string message)
    {
        BridgeErrorMessage = null;
        BridgeStatusMessage = message;
    }

    /// <summary>Reads the live OTA status of the selected bridge.</summary>
    public async Task RefreshBridgeOtaStatusAsync(CancellationToken ct = default)
    {
        if (SelectedBridge is not { } bridge || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        try
        {
            BridgeOta = await _api.GetBridgeOtaStatusAsync(GatePhone, bridge.Id, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            BridgeErrorMessage = ex.Message;
        }
    }

    /// <summary>
    /// 1-click GitHub OTA update for a bridge row: imports the release if <c>!AlreadyImported</c>,
    /// starts OTA on the bridge, and refreshes live OTA status.
    /// </summary>
    public async Task<bool> OneClickUpdateBridgeAsync(BridgeDeviceInfo bridge, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        if (!IsAdmin || BridgeBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        var variant = FindLatestVariant(bridge);
        if (variant is null || !ConnTypeHelper.IsNewerSemver(variant.Version, bridge.Firmware))
        {
            BridgeErrorMessage = "This bridge is already on the latest firmware release.";
            return false;
        }

        BridgeBusy = true;
        BridgeErrorMessage = null;
        BridgeStatusMessage = null;
        try
        {
            var releaseId = variant.ReleaseId;
            if (!variant.AlreadyImported || string.IsNullOrWhiteSpace(releaseId))
            {
                var imported = await _api.ImportGithubBridgeOtaAsync(GithubLatest?.Tag, bridge.BoardVariant, ct).ConfigureAwait(false);
                releaseId = imported.Imported.FirstOrDefault(r => string.Equals(r.BoardVariant, bridge.BoardVariant, StringComparison.Ordinal))?.Id
                    ?? imported.Skipped.FirstOrDefault(r => string.Equals(r.BoardVariant, bridge.BoardVariant, StringComparison.Ordinal))?.Id;
                GithubLatest = await SafeCallAsync(() => _api.GetGithubBridgeOtaLatestAsync(true, ct), ct).ConfigureAwait(false) ?? GithubLatest;
                releaseId ??= FindLatestVariant(bridge)?.ReleaseId;
            }

            if (string.IsNullOrWhiteSpace(releaseId))
            {
                BridgeErrorMessage = "Could not locate an imported firmware release for this board.";
                return false;
            }

            SelectBridge(bridge);
            var reply = await _api.StartBridgeOtaAsync(GatePhone, bridge.Id, releaseId, ct).ConfigureAwait(false);
            BridgeStatusMessage = $"Update to v{reply.Version.TrimStart('v', 'V')} started.";
            await RefreshBridgeOtaStatusAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            BridgeErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            BridgeBusy = false;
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
        var started = DateTimeOffset.UtcNow;
        var deadline = started + timeout;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var elapsedS = Math.Max(0, (int)(DateTimeOffset.UtcNow - started).TotalSeconds);
            onElapsedSeconds?.Invoke(elapsedS);

            var status = await _api.GetPendingBridgeStatusAsync(GatePhone, deviceId.Trim(), ct).ConfigureAwait(false);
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
    public void PatchBridgeFromStatus(string bridgeId, bool? serialReady, string? firmware)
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

        if (SelectedBridge is { } selected && string.Equals(selected.Id, bridgeId, StringComparison.Ordinal))
        {
            SelectedBridge = selected with
            {
                SerialReady = serialReady ?? selected.SerialReady,
                Firmware = !string.IsNullOrWhiteSpace(firmware) ? firmware.Trim() : selected.Firmware,
            };
        }
    }

    private async Task ReloadBridgesQuietlyAsync(CancellationToken ct)
    {
        try
        {
            ApplyBridges(await _api.ListBridgesAsync(GatePhone, ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            BridgeErrorMessage = ex.Message;
        }
    }
}
