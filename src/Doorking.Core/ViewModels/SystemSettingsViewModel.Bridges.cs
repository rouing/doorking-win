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
    [NotifyPropertyChangedFor(nameof(HasSelectedBridge))]
    [NotifyPropertyChangedFor(nameof(ShowBridgeWifi))]
    public partial BridgeDeviceInfo? SelectedBridge { get; set; }

    public bool HasSelectedBridge => SelectedBridge is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBridgeWifi))]
    public partial BridgeAdminStatus? BridgeAdmin { get; set; }

    /// <summary><c>RC-26</c>: Wi-Fi details are hidden for the <c>p4-eth</c> board.</summary>
    public bool ShowBridgeWifi =>
        BridgeAdmin is { } admin
            ? admin.BoardVariant != BridgeWire.BoardP4Eth
            : SelectedBridge is not null && SelectedBridge.BoardVariant != BridgeWire.BoardP4Eth;

    [ObservableProperty]
    public partial BridgeOtaStatus? BridgeOta { get; set; }

    /// <summary>One-time local sign-in grant or break-glass credential, shown until dismissed.</summary>
    [ObservableProperty]
    public partial string? BridgeCredentialText { get; set; }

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
                BridgeAdmin = null;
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

    /// <summary>Chooses the bridge the admin and OTA controls act on.</summary>
    public void SelectBridge(BridgeDeviceInfo? bridge)
    {
        SelectedBridge = bridge;
        BridgeAdmin = null;
        BridgeOta = null;
        BridgeCredentialText = null;
    }

    /// <summary><c>RC-26</c>: loads the selected bridge's status.</summary>
    public async Task LoadBridgeAdminStatusAsync(CancellationToken ct = default)
    {
        if (SelectedBridge is not { } bridge)
        {
            return;
        }

        var status = await RunBridgeAsync(() => _api.GetBridgeStatusAsync(GatePhone, bridge.Id, ct)).ConfigureAwait(false);
        if (status is not null && SelectedBridge?.Id == bridge.Id)
        {
            BridgeAdmin = status;
        }
    }

    public async Task RecoverBridgeRadioAsync(CancellationToken ct = default)
    {
        if (SelectedBridge is not { } bridge)
        {
            return;
        }

        var result = await RunBridgeAsync(() => _api.RecoverBridgeRadioAsync(GatePhone, bridge.Id, ct)).ConfigureAwait(false);
        if (result is not null)
        {
            BridgeStatusMessage = result.Ok ? "Radio recovered." : "Radio recovery did not complete. Check the bridge status.";
        }
    }

    public async Task RestartBridgeAsync(CancellationToken ct = default)
    {
        if (SelectedBridge is not { } bridge)
        {
            return;
        }

        var result = await RunBridgeAsync(() => _api.RestartBridgeAsync(GatePhone, bridge.Id, ct)).ConfigureAwait(false);
        if (result is not null)
        {
            BridgeStatusMessage = result.Restarting ? "The bridge is restarting." : "The bridge did not restart.";
        }
    }

    /// <summary><c>AC-31</c>: issues a one-time Security 2 local sign-in grant.</summary>
    public async Task IssueBridgeLocalGrantAsync(CancellationToken ct = default)
    {
        if (SelectedBridge is not { } bridge)
        {
            return;
        }

        var grant = await RunBridgeAsync(() => _api.IssueBridgeLocalAuthGrantAsync(GatePhone, bridge.Id, null, ct)).ConfigureAwait(false);
        if (grant is not null)
        {
            BridgeCredentialText = $"One-time local sign-in (valid {grant.TtlS} s)\nUser: {grant.Username}\nPassword: {grant.Password}";
        }
    }

    /// <summary><c>AC-32</c>: reveals the offline break-glass user.</summary>
    public async Task RevealBridgeLocalUserAsync(CancellationToken ct = default)
    {
        if (SelectedBridge is not { } bridge)
        {
            return;
        }

        var user = await RunBridgeAsync(() => _api.RevealBridgeLocalUserAsync(GatePhone, bridge.Id, ct)).ConfigureAwait(false);
        if (user is not null)
        {
            BridgeCredentialText = $"Offline break-glass user (generation {user.Generation})\nUser: {user.Username}\nPassword: {user.Password}";
        }
    }

    public void SetBridgeStatusMessage(string message)
    {
        BridgeErrorMessage = null;
        BridgeStatusMessage = message;
    }

    public void ClearBridgeCredential() => BridgeCredentialText = null;

    /// <summary>Imports the latest GitHub firmware release into the server.</summary>
    public async Task PullBridgeFirmwareFromGithubAsync(CancellationToken ct = default)
    {
        var result = await RunBridgeAsync(() => _api.ImportGithubBridgeOtaAsync(GithubLatest?.Tag, null, ct)).ConfigureAwait(false);
        if (result is null)
        {
            return;
        }

        BridgeStatusMessage = $"Pulled {result.Tag}: {result.Imported.Count} imported, {result.Skipped.Count} already present.";
        GithubLatest = await SafeCallAsync(() => _api.GetGithubBridgeOtaLatestAsync(true, ct), ct).ConfigureAwait(false) ?? GithubLatest;
        ApplyBridges([.. Snapshot(Bridges).Select(r => r.Bridge)]);
    }

    /// <summary>Starts an OTA to the selected bridge using the pulled release for its board.</summary>
    public async Task StartBridgeOtaAsync(CancellationToken ct = default)
    {
        if (SelectedBridge is not { } bridge)
        {
            return;
        }

        var releaseId = FindLatestVariant(bridge)?.ReleaseId;
        if (string.IsNullOrWhiteSpace(releaseId))
        {
            BridgeErrorMessage = "Pull the latest release from GitHub first.";
            return;
        }

        var reply = await RunBridgeAsync(() => _api.StartBridgeOtaAsync(GatePhone, bridge.Id, releaseId, ct)).ConfigureAwait(false);
        if (reply is not null)
        {
            BridgeStatusMessage = $"Update to v{reply.Version.TrimStart('v', 'V')} started.";
            await RefreshBridgeOtaStatusAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>Asks the server to abort the selected bridge's running OTA.</summary>
    public async Task AbortBridgeOtaAsync(CancellationToken ct = default)
    {
        if (SelectedBridge is not { } bridge)
        {
            return;
        }

        var reply = await RunBridgeAsync(() => _api.AbortBridgeOtaAsync(GatePhone, bridge.Id, ct)).ConfigureAwait(false);
        if (reply is not null)
        {
            BridgeStatusMessage = reply.Aborted ? "Update aborted." : "There was no update to abort.";
            await RefreshBridgeOtaStatusAsync(ct).ConfigureAwait(false);
        }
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

    /// <summary>True while an OTA is running, so the UI keeps polling.</summary>
    public bool IsBridgeOtaActive =>
        BridgeOta?.State is "starting" or "downloading" or "verifying" or "rebooting";

    public static string FormatBridgeOtaStatus(BridgeOtaStatus? ota) =>
        ota is null || ota.State == "idle"
            ? "No update in progress."
            : ota.State is "failed" && !string.IsNullOrWhiteSpace(ota.Error)
                ? $"Update failed: {ota.Error}"
                : ota.Total > 0
                    ? $"Update {ota.State}: {ota.Percent:0}% ({ota.Bytes / 1024} of {ota.Total / 1024} KB)"
                    : $"Update {ota.State}.";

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
