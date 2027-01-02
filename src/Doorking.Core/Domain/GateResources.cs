using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.Domain;

/// <summary>Opaque submission tag carried on <see cref="GateResources.Login"/> save snapshots (never holds secrets).</summary>
public sealed record LoginSubmittedTag(Guid SubmissionId, bool IsPartial202);

/// <summary>
/// Tag on the <see cref="GateResources.Settings"/> snapshot that holds just-saved values until settings are read again
/// (never holds secrets). <paramref name="CommittedRevision"/> is the server's revision after the save.
/// Only <paramref name="ChangedKeys"/> differ between <paramref name="BasedOnRevision"/> and that revision.
/// <paramref name="ReloadFailed"/> is set when that read failed, so every page asks for a reload.
/// </summary>
public sealed record SettingsSaveTag(
    Guid SubmissionId,
    string? BasedOnRevision,
    string? CommittedRevision,
    IReadOnlyList<string> ChangedKeys,
    bool ReloadFailed = false);

/// <summary>Opaque submission tag for a register-and-assign bridge claim.</summary>
public sealed record ClaimAssignSubmittedTag(Guid SubmissionId);

/// <summary>Loaded camera settings snapshot payload (allows distinguishing unloaded from empty/null settings).</summary>
public sealed record CameraResourceData(CameraSettingsDto? Settings);

/// <summary>
/// Single gate-scoped owner of <c>/login</c>, <c>/prefs</c>, <c>/settings</c>, <c>/cameras</c>, and <c>/email</c>.
/// This is the sole production caller of <see cref="DoorkingApiClient.UpdateGateLoginAsync"/>,
/// <see cref="DoorkingApiClient.UpdatePrefsAsync"/>, <see cref="DoorkingApiClient.SaveSettingsAsync"/>,
/// <see cref="DoorkingApiClient.SaveCamerasAsync"/>, <see cref="DoorkingApiClient.DeleteCamerasAsync"/>,
/// <see cref="DoorkingApiClient.UpdateGateEmailAsync"/>, and <see cref="DoorkingApiClient.DeleteGateEmailAsync"/>.
/// </summary>
public sealed class GateResources
{
    private readonly DoorkingApiClient _api;

    public GateResources(string gatePhone, DoorkingApiClient api)
    {
        GatePhone = gatePhone ?? string.Empty;
        _api = api ?? throw new ArgumentNullException(nameof(api));

        Login = new VersionedResource<GateLoginDto>(
            GatePhone,
            "connection settings",
            l => l.Revision,
            (phone, ct) => _api.GetGateLoginAsync(phone, ct));

        Prefs = new VersionedResource<GatePrefsDto>(
            GatePhone,
            "gate preferences",
            p => p.Revision,
            (phone, ct) => _api.GetPrefsAsync(phone, ct));

        Settings = new VersionedResource<SettingsReply>(
            GatePhone,
            "board settings",
            s => s.Revision,
            (phone, ct) => _api.GetSettingsAsync(phone, ct));

        Cameras = new VersionedResource<CameraResourceData>(
            GatePhone,
            "camera settings",
            _ => null,
            async (phone, ct) => new CameraResourceData((await _api.GetCamerasAsync(phone, ct)).Settings),
            requiresRevision: false);

        GateEmail = new VersionedResource<GateEmailSettingsReply>(
            GatePhone,
            "outbound email settings",
            _ => null,
            (phone, ct) => _api.GetGateEmailAsync(phone, ct),
            requiresRevision: false);
    }

    public string GatePhone { get; }
    public VersionedResource<GateLoginDto> Login { get; }
    public VersionedResource<GatePrefsDto> Prefs { get; }
    public VersionedResource<SettingsReply> Settings { get; }
    public VersionedResource<CameraResourceData> Cameras { get; }
    public VersionedResource<GateEmailSettingsReply> GateEmail { get; }

    /// <summary>Saves preferences built from <paramref name="basedOn"/>.</summary>
    public Task<VersionedSaveResult<GatePrefsDto>> SavePrefsAsync(
        GatePrefsUpdate update,
        string? basedOn,
        object? submittedTag = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        return Prefs.SaveAsync(
            basedOn,
            (expectedRev, token) =>
            {
                update.ExpectedRevision = expectedRev;
                return _api.UpdatePrefsAsync(GatePhone, update, token);
            },
            reply => reply,
            submittedTag,
            ct);
    }

    /// <summary>
    /// Saves board settings built from <paramref name="basedOn"/>, then reads them again.
    /// <c>PUT /settings</c> returns the changed values and the new revision, not the full settings. Until the read ends,
    /// the snapshot therefore holds those values without a revision, tagged with <see cref="SettingsSaveTag"/>,
    /// and nothing can be saved from it. The gate does this rather than a page, so every page sharing the gate, or
    /// opened later, shows the saved values. A failed read does not fail the save. <paramref name="reloadPrefs"/> also
    /// reads preferences again, for boards that keep relay names in the settings.
    /// </summary>
    public async Task<VersionedSaveResult<SettingsSaveReply>> SaveSettingsAsync(
        Dictionary<string, string> changes,
        string? basedOn,
        Guid submissionId,
        bool reloadPrefs,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var save = await Settings.SaveAsync(
            basedOn,
            (expectedRev, token) => _api.SaveSettingsAsync(GatePhone, changes, expectedRev, token),
            reply => Settings.Data is { } current ? WithSavedValues(current, reply.Changed) : null,
            reply => new SettingsSaveTag(submissionId, basedOn, reply.Revision, [.. reply.Changed.Select(change => change.Key)]),
            ct);

        // The tag is gone once sign-out cleared the gate or another read already brought newer settings.
        // Preferences come first because pages check their load error when the settings arrive.
        if (reloadPrefs && HeldSave(submissionId) is not null)
        {
            await Prefs.LoadWithStatusAsync(ct);
        }

        if (HeldSave(submissionId) is not null
            && await Settings.LoadWithStatusAsync(ct) != ResourceLoadStatus.Loaded
            && HeldSave(submissionId) is { } tag)
        {
            Settings.Retag(tag with { ReloadFailed = true });
        }

        return save;
    }

    private SettingsSaveTag? HeldSave(Guid submissionId) =>
        Settings.Snapshot is { SubmittedTag: SettingsSaveTag tag } && tag.SubmissionId == submissionId ? tag : null;

    private static SettingsReply WithSavedValues(SettingsReply settings, IReadOnlyList<SavedSettingDto> changed) =>
        settings with
        {
            Revision = string.Empty,
            Fields =
            [
                .. settings.Fields.Select(row =>
                    !row.Secret && changed.LastOrDefault(change => change.Key == row.Key) is { } saved
                        ? row with { Value = saved.To }
                        : row),
            ],
        };

    /// <summary>
    /// Saves gate login settings built from <paramref name="basedOn"/> through the single owner.
    /// Adopts both HTTP 200 committed logins and HTTP 202 partial profile commits immediately.
    /// </summary>
    public Task<VersionedSaveResult<GateLoginUpdateReply>> SaveLoginAsync(
        GateLoginUpdateRequest request,
        string? basedOn,
        Guid submissionId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Login.SaveAsync(
            basedOn,
            (expectedRev, token) =>
            {
                request.ExpectedRevision = expectedRev;
                return _api.UpdateGateLoginAsync(GatePhone, request, token);
            },
            reply => reply.Login,
            reply => new LoginSubmittedTag(submissionId, reply.Checking),
            ct);
    }

    /// <summary>
    /// Registers and assigns a bridge against <paramref name="basedOn"/> through the login owner.
    /// Because <c>POST /bridges</c> returns no full login DTO, older reads are voided and the old snapshot
    /// is kept until the follow-up reload completes.
    /// </summary>
    public Task<VersionedSaveResult<BridgeReply>> ClaimAndAssignBridgeAsync(
        ClaimBridgeRequest request,
        string? basedOn,
        Guid submissionId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Login.SaveAsync(
            basedOn,
            (expectedRev, token) => _api.ClaimBridgeAsync(GatePhone, request with { ExpectedRevision = expectedRev }, token),
            reply => reply.Login,
            new ClaimAssignSubmittedTag(submissionId),
            ct);
    }

    /// <summary>Saves camera settings through the single gate-scoped owner.</summary>
    public Task<VersionedSaveResult<CameraSettingsReply>> SaveCamerasAsync(
        SaveCameraSettingsRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Cameras.SaveUnversionedAsync(
            token => _api.SaveCamerasAsync(GatePhone, request, token),
            reply => reply?.Settings is { } s ? new CameraResourceData(s) : null,
            ct);
    }

    /// <summary>Deletes camera settings through the single gate-scoped owner.</summary>
    public Task<VersionedSaveResult<OkResponse>> DeleteCamerasAsync(CancellationToken ct = default) =>
        Cameras.SaveUnversionedAsync(
            token => _api.DeleteCamerasAsync(GatePhone, token),
            _ => new CameraResourceData(null),
            ct);

    /// <summary>Saves outbound email settings through the single gate-scoped owner.</summary>
    public Task<VersionedSaveResult<GateEmailSettingsReply>> SaveGateEmailAsync(
        UpdateGateEmailRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return GateEmail.SaveUnversionedAsync(
            token => _api.UpdateGateEmailAsync(GatePhone, request, token),
            reply => reply,
            ct);
    }

    /// <summary>Resets outbound email settings to platform default through the single gate-scoped owner.</summary>
    public Task<VersionedSaveResult<DeleteGateEmailReply>> ResetGateEmailAsync(CancellationToken ct = default) =>
        GateEmail.SaveUnversionedAsync(
            token => _api.DeleteGateEmailAsync(GatePhone, token),
            reply => reply?.Email,
            ct);

    /// <summary>Invalidates all baselines and drops any in-flight reads or saves for this gate.</summary>
    public void Invalidate()
    {
        Login.Reset(GatePhone);
        Prefs.Reset(GatePhone);
        Settings.Reset(GatePhone);
        Cameras.Reset(GatePhone);
        GateEmail.Reset(GatePhone);
    }
}

/// <summary>
/// Registry returning the single <see cref="GateResources"/> instance per gate phone number.
/// Shared by <c>SystemSettingsViewModel</c>, <c>BoardSettingsViewModel</c>, and <c>StaffGateViewModel</c>.
/// </summary>
public sealed class GateResourceRegistry
{
    private readonly DoorkingApiClient _api;
    private readonly object _lock = new();
    private readonly Dictionary<string, GateResources> _byPhone = new(StringComparer.Ordinal);

    public GateResourceRegistry(DoorkingApiClient api)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
    }

    /// <summary>Raised after all cached gate resources are invalidated and cleared.</summary>
    public event EventHandler? Cleared;

    /// <summary>Raised when a change failed after the user left its gate, so only the app can still show the error.</summary>
    public event EventHandler<UnseenGateFailure>? ChangeFailedUnseen;

    internal (string? ServerUrl, string? Token) CurrentSessionIdentity => _api.CurrentSessionIdentity;

    /// <summary>Changes each time the user opens a gate or leaves its page. Opening the same gate again counts too.</summary>
    public int GateView { get; private set; }

    /// <summary>Called by the shell when the user opens a gate or leaves its page.</summary>
    public void BeginGateView() => GateView++;

    internal void ReportUnseenFailure(GateResources gate, string error) =>
        ChangeFailedUnseen?.Invoke(this, new UnseenGateFailure(gate, error));

    /// <summary>False once sign-out has removed these resources. They then belong to an earlier user.</summary>
    public bool IsRegistered(GateResources gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        lock (_lock)
        {
            return _byPhone.TryGetValue(gate.GatePhone, out var registered) && ReferenceEquals(registered, gate);
        }
    }

    public GateResources ForGate(string phone)
    {
        var key = phone ?? string.Empty;
        lock (_lock)
        {
            if (!_byPhone.TryGetValue(key, out var resources))
            {
                resources = new GateResources(key, _api);
                _byPhone[key] = resources;
            }

            return resources;
        }
    }

    /// <summary>Invalidates every cached gate resource, removes all entries, and notifies subscribers.</summary>
    public void Clear()
    {
        List<GateResources> removed;
        lock (_lock)
        {
            removed = [.. _byPhone.Values];
            _byPhone.Clear();
        }

        foreach (var resources in removed)
        {
            resources.Invalidate();
        }

        Cleared?.Invoke(this, EventArgs.Empty);
    }
}
