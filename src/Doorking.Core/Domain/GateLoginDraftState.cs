using Doorking.Core.Models;

namespace Doorking.Core.Domain;

/// <summary>
/// Single life-cycle edit model for Gate Login settings:
/// each edit remembers the saved value it started from, ends when the saved value changes under it
/// or equals it, ends when its field becomes hidden or locked, secrets end when <c>revision</c>
/// changes (except through the own HTTP 202 response), and DK Cloud enable/select/disable choices
/// carry their saved binding base.
/// </summary>
public sealed class GateLoginDraftState
{
    private readonly record struct FieldEdit<T>(T StartSaved, T Value);
    private readonly record struct DkCloudBindingBase(string? Revision, bool Enabled, string? EntrySystemId);

    public GateLoginDto? Saved { get; private set; }
    private DkCloudBindingBase? _dkCloudBase;

    private FieldEdit<string>? _dksUserEdit;
    private string? _dksPasswordEdit;
    private string? _masterCodeEdit;
    private FieldEdit<string>? _connTypeEdit;
    private FieldEdit<string>? _dksPhoneEdit;
    private FieldEdit<string>? _netHostEdit;
    private FieldEdit<int?>? _netPortEdit;
    private FieldEdit<string>? _serialDeviceEdit;
    private FieldEdit<int?>? _serialBaudEdit;
    private FieldEdit<string>? _boardModelEdit;
    private FieldEdit<string>? _boardRevisionEdit;
    private FieldEdit<string>? _memPlusEdit;
    private FieldEdit<bool>? _dkCloudEnabledEdit;
    private FieldEdit<string?>? _dkCloudEntrySystemIdEdit;

    private GateLoginUpdateRequest? _submitted;
    private string? _submittedRevision;
    private bool? _supportsMemPlusOverride;

    private bool EffectiveSupportsMemPlus => _supportsMemPlusOverride ?? Saved?.Capabilities?.SupportsMemPlus ?? true;

    /// <summary>Raised whenever secret edits are cleared (save success, revision change, or hidden field drop).</summary>
    public event Action? SecretsCleared;

    /// <summary>Raised whenever any effective displayed value changes via edit, settle, reconcile, save, or reset.</summary>
    public event Action? Changed;

    private readonly record struct EffectiveSnapshot(
        string DksUser,
        string DksPassword,
        string MasterCode,
        string ConnType,
        string DksPhone,
        string NetHost,
        int? NetPort,
        string SerialDevice,
        int? SerialBaud,
        string? BoardModel,
        string? BoardRevision,
        string? MemPlus,
        bool DkCloudEnabled,
        string? DkCloudEntrySystemId);

    private EffectiveSnapshot CaptureEffective() => new(
        DksUser,
        DksPassword,
        MasterCode,
        ConnType,
        DksPhone,
        NetHost,
        NetPort,
        SerialDevice,
        SerialBaud,
        BoardModel,
        BoardRevision,
        MemPlus,
        DkCloudEnabled,
        DkCloudEntrySystemId);

    private void RaiseIfChanged(EffectiveSnapshot before)
    {
        if (before != CaptureEffective())
        {
            Changed?.Invoke();
        }
    }

    public bool HasReloadError => !string.IsNullOrWhiteSpace(ReloadError);
    public string? ReloadError { get; private set; }
    public string? DroppedEditsNotice { get; private set; }

    public string DksUser => _dksUserEdit?.Value ?? Saved?.DksUser ?? string.Empty;
    public string DksPassword => _dksPasswordEdit ?? string.Empty;
    public string MasterCode => _masterCodeEdit ?? string.Empty;
    public string ConnType => _connTypeEdit?.Value ?? ConnTypeHelper.Normalize(Saved?.ConnType);
    public string DksPhone => _dksPhoneEdit?.Value ?? Saved?.DksPhone ?? string.Empty;
    public string NetHost => _netHostEdit?.Value ?? Saved?.NetHost ?? string.Empty;
    public int? NetPort => _netPortEdit is { } e ? e.Value : Saved?.NetPort;
    public string SerialDevice => _serialDeviceEdit?.Value ?? Saved?.SerialDevice ?? string.Empty;
    public int? SerialBaud => _serialBaudEdit is { } e ? e.Value : Saved?.SerialBaud;
    public string? BoardModel => _boardModelEdit is { } e ? e.Value : Saved?.BoardModel;
    public string? BoardRevision => _boardRevisionEdit is { } e ? e.Value : Saved?.BoardRevision;
    public string? MemPlus => _memPlusEdit is { } e ? e.Value : Saved?.MemPlus;
    public bool DkCloudEnabled => _dkCloudEnabledEdit?.Value ?? (Saved?.DkCloudEnabled == true);
    public string? DkCloudEntrySystemId => _dkCloudEntrySystemIdEdit is { } e
        ? e.Value
        : (DkCloudEnabled ? Saved?.DkCloudEntrySystemId : null);

    public bool HasUnsavedConnTypeEdit => _connTypeEdit is not null;
    public bool HasUnsavedTargetEdit =>
        _connTypeEdit is not null
        || _boardModelEdit is not null
        || _boardRevisionEdit is not null
        || _memPlusEdit is not null;
    public bool HasUnsavedBindingInputs => _dksPhoneEdit is not null || !string.IsNullOrWhiteSpace(_masterCodeEdit);

    public void ClearDroppedEditsNotice() => DroppedEditsNotice = null;

    /// <summary>
    /// Reconciles edits against a reloaded <see cref="GateLoginDto"/> baseline.
    /// When <paramref name="isOwn202Answer"/> is true, secret edits are preserved because the 202
    /// committed only profile fields and the check job has not finished yet.
    /// </summary>
    public void Reloaded(GateLoginDto login, bool isOwn202Answer = false)
    {
        ArgumentNullException.ThrowIfNull(login);
        var before = CaptureEffective();
        var prevRevision = _submitted is not null && !string.IsNullOrWhiteSpace(_submittedRevision)
            ? _submittedRevision
            : Saved?.Revision;
        Saved = login;
        if (login.Capabilities is not null)
        {
            _supportsMemPlusOverride = null;
        }

        ReloadError = null;
        Settle(prevRevision, isOwn202Answer, allowProtectedInFlight: true, beforeOverride: before);
    }

    /// <summary>
    /// Single settlement transition for login edits: reconciles changed saved values, DK Cloud
    /// choice against its binding base, secrets against <paramref name="baselineRevision"/>, and
    /// hidden fields for the resulting connection type and board profile.
    /// </summary>
    private void Settle(
        string? baselineRevision,
        bool isOwn202Answer,
        bool allowProtectedInFlight,
        EffectiveSnapshot? beforeOverride = null)
    {
        var before = beforeOverride ?? CaptureEffective();
        var saved = Saved;
        var revisionChanged = saved is not null
            && !string.IsNullOrWhiteSpace(baselineRevision)
            && !string.Equals(baselineRevision, saved.Revision, StringComparison.Ordinal);

        var dropped = PruneEditsWithBaseline();

        var dkCloudChoiceDropped = false;
        var dkCloudProtectedInFlight = allowProtectedInFlight
            && (_submitted?.DkCloudEnabled is not null || _submitted?.DkCloudEntrySystemId is not null);
        if (saved is not null && _dkCloudBase is { } cloudBase && !dkCloudProtectedInFlight && !isOwn202Answer)
        {
            var bindingChanged = cloudBase.Enabled != (saved.DkCloudEnabled == true)
                || !string.Equals(cloudBase.EntrySystemId, saved.DkCloudEntrySystemId, StringComparison.Ordinal);
            var baseRevChanged = !string.IsNullOrWhiteSpace(cloudBase.Revision)
                && !string.Equals(cloudBase.Revision, saved.Revision, StringComparison.Ordinal);
            if (bindingChanged || baseRevChanged)
            {
                // End silently when the server already holds the exact pending DK Cloud choice.
                var pendingEnabled = _dkCloudEnabledEdit is { } en ? en.Value : (saved.DkCloudEnabled == true);
                var pendingSystemId = _dkCloudEntrySystemIdEdit is { } sid ? sid.Value : saved.DkCloudEntrySystemId;
                var serverMatchesPending = pendingEnabled == (saved.DkCloudEnabled == true)
                    && (!pendingEnabled || string.Equals(pendingSystemId, saved.DkCloudEntrySystemId, StringComparison.Ordinal));
                if (!serverMatchesPending && (_dkCloudEnabledEdit is not null || _dkCloudEntrySystemIdEdit is not null))
                {
                    dkCloudChoiceDropped = true;
                }

                _dkCloudEnabledEdit = null;
                _dkCloudEntrySystemIdEdit = null;
                _dkCloudBase = null;
            }
        }

        var secretDroppedByRevision = false;
        var secretsCleared = false;
        if (revisionChanged && !isOwn202Answer)
        {
            var ownPasswordInFlight = allowProtectedInFlight
                && _submitted?.DksPassword is not null
                && string.Equals(_dksPasswordEdit, _submitted.DksPassword, StringComparison.Ordinal);
            var ownMasterCodeInFlight = allowProtectedInFlight
                && _submitted?.MasterCode is not null
                && string.Equals(_masterCodeEdit, _submitted.MasterCode, StringComparison.Ordinal);

            if (_dksPasswordEdit is not null && !ownPasswordInFlight)
            {
                _dksPasswordEdit = null;
                dropped++;
                secretDroppedByRevision = true;
                secretsCleared = true;
            }

            if (_masterCodeEdit is not null && !ownMasterCodeInFlight)
            {
                _masterCodeEdit = null;
                dropped++;
                secretDroppedByRevision = true;
                secretsCleared = true;
            }
        }

        if (PruneHiddenEdits(out var hiddenDropped))
        {
            secretsCleared = true;
        }

        dropped += hiddenDropped;

        if (secretDroppedByRevision)
        {
            DroppedEditsNotice = "Settings changed elsewhere. Enter the password again.";
        }
        else if (dkCloudChoiceDropped)
        {
            DroppedEditsNotice = "Connection settings changed elsewhere. Review your DK Cloud choice.";
        }
        else if (dropped > 0)
        {
            DroppedEditsNotice = "Some unsaved connection edits were cleared because another change was saved.";
        }

        if (secretsCleared)
        {
            SecretsCleared?.Invoke();
        }

        RaiseIfChanged(before);
    }

    public void ReloadFailed(string? message) =>
        ReloadError = string.IsNullOrWhiteSpace(message) ? "Could not refresh connection settings." : message;

    public void Reset(GateLoginDto? login = null)
    {
        var before = CaptureEffective();
        var hadSecrets = _dksPasswordEdit is not null || _masterCodeEdit is not null;
        Saved = login;
        ReloadError = null;
        DroppedEditsNotice = null;
        _submitted = null;
        _submittedRevision = null;
        _supportsMemPlusOverride = null;
        _dksUserEdit = null;
        _dksPasswordEdit = null;
        _masterCodeEdit = null;
        _connTypeEdit = null;
        _dksPhoneEdit = null;
        _netHostEdit = null;
        _netPortEdit = null;
        _serialDeviceEdit = null;
        _serialBaudEdit = null;
        _boardModelEdit = null;
        _boardRevisionEdit = null;
        _memPlusEdit = null;
        _dkCloudEnabledEdit = null;
        _dkCloudEntrySystemIdEdit = null;
        _dkCloudBase = null;
        if (hadSecrets)
        {
            SecretsCleared?.Invoke();
        }

        RaiseIfChanged(before);
    }

    public void SetDksUser(string value)
    {
        var before = CaptureEffective();
        _dksUserEdit = SetStringEdit(_dksUserEdit, value ?? string.Empty, Saved?.DksUser ?? string.Empty, _submitted?.DksUser is not null);
        RaiseIfChanged(before);
    }

    public void SetDksPassword(string value)
    {
        var before = CaptureEffective();
        _dksPasswordEdit = string.IsNullOrEmpty(value) ? null : value;
        RaiseIfChanged(before);
    }

    public void SetMasterCode(string value)
    {
        var before = CaptureEffective();
        _masterCodeEdit = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        RaiseIfChanged(before);
    }

    public void SetConnType(string connType)
    {
        var before = CaptureEffective();
        var normalized = ConnTypeHelper.Normalize(connType);
        _connTypeEdit = SetStringEdit(_connTypeEdit, normalized, ConnTypeHelper.Normalize(Saved?.ConnType), _submitted?.ConnType is not null);
        Settle(baselineRevision: null, isOwn202Answer: false, allowProtectedInFlight: true, beforeOverride: before);
    }

    public void SetDksPhone(string value)
    {
        var before = CaptureEffective();
        _dksPhoneEdit = SetStringEdit(_dksPhoneEdit, value ?? string.Empty, Saved?.DksPhone ?? string.Empty, _submitted?.DksPhone is not null);
        RaiseIfChanged(before);
    }

    public void SetNetHost(string value)
    {
        var before = CaptureEffective();
        _netHostEdit = SetStringEdit(_netHostEdit, value ?? string.Empty, Saved?.NetHost ?? string.Empty, _submitted?.NetHost is not null);
        RaiseIfChanged(before);
    }

    public void SetNetPort(int? value)
    {
        var before = CaptureEffective();
        _netPortEdit = SetValueEdit(_netPortEdit, value, Saved?.NetPort, _submitted?.NetPort is not null);
        RaiseIfChanged(before);
    }

    public void SetSerialDevice(string value)
    {
        var before = CaptureEffective();
        _serialDeviceEdit = SetStringEdit(_serialDeviceEdit, value ?? string.Empty, Saved?.SerialDevice ?? string.Empty, _submitted?.SerialDevice is not null);
        RaiseIfChanged(before);
    }

    public void SetSerialBaud(int? value)
    {
        var before = CaptureEffective();
        _serialBaudEdit = SetValueEdit(_serialBaudEdit, value, Saved?.SerialBaud, _submitted?.SerialBaud is not null);
        RaiseIfChanged(before);
    }

    public void SetBoardModel(string? value)
    {
        var before = CaptureEffective();
        _boardModelEdit = SetStringEdit(_boardModelEdit, value ?? string.Empty, Saved?.BoardModel ?? string.Empty, _submitted?.BoardModel is not null);
        Settle(baselineRevision: null, isOwn202Answer: false, allowProtectedInFlight: true, beforeOverride: before);
    }

    public void SetBoardRevision(string? value)
    {
        if (string.IsNullOrWhiteSpace(BoardModel))
        {
            var beforeClear = CaptureEffective();
            _boardRevisionEdit = null;
            RaiseIfChanged(beforeClear);
            return;
        }

        var before = CaptureEffective();
        _boardRevisionEdit = SetStringEdit(_boardRevisionEdit, value ?? string.Empty, Saved?.BoardRevision ?? string.Empty, _submitted?.BoardRevision is not null);
        RaiseIfChanged(before);
    }

    /// <summary>Updates effective MemPLUS capability and settles any pending MemPLUS edit when unsupported.</summary>
    public void SetSupportsMemPlus(bool supportsMemPlus)
    {
        var before = CaptureEffective();
        _supportsMemPlusOverride = supportsMemPlus;
        Settle(baselineRevision: null, isOwn202Answer: false, allowProtectedInFlight: true, beforeOverride: before);
    }

    public void SetMemPlus(string? value)
    {
        if (!EffectiveSupportsMemPlus)
        {
            var beforeClear = CaptureEffective();
            _memPlusEdit = null;
            RaiseIfChanged(beforeClear);
            return;
        }

        var before = CaptureEffective();
        _memPlusEdit = SetStringEdit(_memPlusEdit, value ?? string.Empty, Saved?.MemPlus ?? string.Empty, _submitted?.MemPlus is not null);
        RaiseIfChanged(before);
    }

    public void SetDkCloudEnabled(bool enabled)
    {
        var before = CaptureEffective();
        _dkCloudEnabledEdit = SetValueEdit(_dkCloudEnabledEdit, enabled, Saved?.DkCloudEnabled == true, _submitted?.DkCloudEnabled is not null);
        if (!enabled)
        {
            _dkCloudEntrySystemIdEdit = null;
        }

        UpdateDkCloudBase();
        RaiseIfChanged(before);
    }

    public void SetDkCloudEntrySystemId(string? id)
    {
        var before = CaptureEffective();
        if (string.IsNullOrWhiteSpace(id))
        {
            _dkCloudEntrySystemIdEdit = null;
            UpdateDkCloudBase();
            RaiseIfChanged(before);
            return;
        }

        _dkCloudEntrySystemIdEdit = SetNullableStringEdit(_dkCloudEntrySystemIdEdit, id, Saved?.DkCloudEntrySystemId, _submitted?.DkCloudEntrySystemId is not null);
        UpdateDkCloudBase();
        RaiseIfChanged(before);
    }

    private void UpdateDkCloudBase()
    {
        if (_dkCloudEnabledEdit is null && _dkCloudEntrySystemIdEdit is null)
        {
            _dkCloudBase = null;
            return;
        }

        _dkCloudBase ??= new DkCloudBindingBase(
            Saved?.Revision,
            Saved?.DkCloudEnabled == true,
            Saved?.DkCloudEntrySystemId);
    }

    private bool HasSerialRateTriggerEdit =>
        _serialBaudEdit is not null
        || _connTypeEdit is not null
        || _boardModelEdit is not null
        || _boardRevisionEdit is not null
        || _memPlusEdit is not null;

    /// <summary>
    /// Returns the resolved baud rate when the target or baud was edited for RS-232/local_serial
    /// and allowed rates exist; otherwise returns <see cref="SerialBaud"/>.
    /// </summary>
    public int? GetEffectiveSerialBaud(IReadOnlyList<int>? allowedSerialBauds)
    {
        var effectiveConnType = ConnType;
        var isSerialLink = effectiveConnType == ConnTypes.Rs232 || ConnTypeHelper.IsClient(effectiveConnType);
        return isSerialLink && HasSerialRateTriggerEdit && allowedSerialBauds is { Count: > 0 }
            ? ConnTypeHelper.ResolveSerialBaud(allowedSerialBauds, SerialBaud)
            : SerialBaud;
    }

    /// <summary>Builds a connection-type-scoped patch containing only user edits plus <c>expectedRevision</c>.</summary>
    public GateLoginUpdateRequest BuildUpdateRequest(
        bool selectedConnTypeSupportsDkCloud,
        IReadOnlyList<int>? allowedSerialBauds = null)
    {
        var effectiveConnType = ConnType;
        var isClient = ConnTypeHelper.IsClient(effectiveConnType);
        var isDirect = ConnTypeHelper.IsDirect(effectiveConnType);
        var isSoap = !isClient && !isDirect;
        var isTcp = effectiveConnType == ConnTypes.NetworkTcp;
        var isRs232 = effectiveConnType == ConnTypes.Rs232;

        int? effectiveSerialBaud = (isRs232 || isClient)
            && (_serialBaudEdit is not null || (HasSerialRateTriggerEdit && allowedSerialBauds is { Count: > 0 }))
            ? GetEffectiveSerialBaud(allowedSerialBauds)
            : null;

        var savedCloudEnabled = Saved?.DkCloudEnabled == true;
        bool? dkCloudEnabledPatch = null;
        string? dkCloudSystemIdPatch = null;

        if (_dkCloudEnabledEdit?.Value == false && savedCloudEnabled)
        {
            dkCloudEnabledPatch = false;
        }
        else if (savedCloudEnabled && !selectedConnTypeSupportsDkCloud)
        {
            dkCloudEnabledPatch = false;
        }
        else if (selectedConnTypeSupportsDkCloud)
        {
            if (_dkCloudEnabledEdit?.Value == true && !savedCloudEnabled)
            {
                dkCloudEnabledPatch = true;
                dkCloudSystemIdPatch = _dkCloudEntrySystemIdEdit?.Value;
            }
            else if (savedCloudEnabled && _dkCloudEntrySystemIdEdit?.Value is not null)
            {
                dkCloudSystemIdPatch = _dkCloudEntrySystemIdEdit.Value.Value;
            }
        }

        return new GateLoginUpdateRequest(
            dksUser: isSoap ? _dksUserEdit?.Value.Trim() : null,
            dksPassword: isSoap ? _dksPasswordEdit : null,
            masterCode: isClient ? null : _masterCodeEdit,
            connType: _connTypeEdit?.Value,
            dksPhone: isSoap ? _dksPhoneEdit?.Value.Trim() : null,
            netHost: isTcp ? _netHostEdit?.Value.Trim() : null,
            netPort: isTcp ? _netPortEdit?.Value : null,
            serialDevice: isRs232 ? _serialDeviceEdit?.Value.Trim() : null,
            serialBaud: effectiveSerialBaud,
            boardModel: _boardModelEdit?.Value,
            boardRevision: _boardModelEdit is { } modelEdit
                && string.IsNullOrWhiteSpace(modelEdit.Value)
                && !string.IsNullOrWhiteSpace(Saved?.BoardRevision)
                ? string.Empty
                : _boardRevisionEdit?.Value,
            memPlus: EffectiveSupportsMemPlus ? _memPlusEdit?.Value : null,
            dkCloudEnabled: dkCloudEnabledPatch,
            dkCloudEntrySystemId: dkCloudSystemIdPatch,
            expectedRevision: Saved?.Revision);
    }

    /// <summary>Captures and returns the request snapshot being submitted.</summary>
    public GateLoginUpdateRequest Submit(
        bool selectedConnTypeSupportsDkCloud,
        IReadOnlyList<int>? allowedSerialBauds = null)
    {
        var req = BuildUpdateRequest(selectedConnTypeSupportsDkCloud, allowedSerialBauds);
        _submitted = req;
        _submittedRevision = Saved?.Revision;
        return req;
    }

    /// <summary>
    /// Marks a 202 save's profile portion as committed immediately: adopts <paramref name="committedLogin"/>
    /// and clears matching profile edits while keeping secret and connection edits in flight until the
    /// check job completes. Advances submitted revision provenance to this own 202 commit so a later
    /// failed check does not treat it as a foreign secret change.
    /// </summary>
    public void SavePartial202Accepted(GateLoginDto committedLogin, GateLoginUpdateRequest submitted)
    {
        ArgumentNullException.ThrowIfNull(committedLogin);
        ArgumentNullException.ThrowIfNull(submitted);

        Saved = committedLogin;
        ReloadError = null;
        _submitted = submitted;
        _submittedRevision = committedLogin.Revision;
        if (_dkCloudBase is { } cloudBase)
        {
            _dkCloudBase = cloudBase with { Revision = committedLogin.Revision };
        }

        if (submitted.BoardModel is not null && string.Equals(_boardModelEdit?.Value, submitted.BoardModel, StringComparison.Ordinal))
        {
            _boardModelEdit = null;
        }

        if (submitted.BoardRevision is not null && string.Equals(_boardRevisionEdit?.Value, submitted.BoardRevision, StringComparison.Ordinal))
        {
            _boardRevisionEdit = null;
        }

        if (submitted.MemPlus is not null && string.Equals(_memPlusEdit?.Value, submitted.MemPlus, StringComparison.Ordinal))
        {
            _memPlusEdit = null;
        }

        Settle(committedLogin.Revision, isOwn202Answer: true, allowProtectedInFlight: true);
    }

    /// <summary>
    /// Marks the submitted save as succeeded, adopting <paramref name="updatedBaseline"/> immediately
    /// (without waiting for a follow-up GET) and clearing only edits that still match what was submitted.
    /// </summary>
    public void SaveOk(GateLoginDto? updatedBaseline = null, GateLoginUpdateRequest? submittedOverride = null)
    {
        var sub = submittedOverride ?? _submitted;
        _submitted = null;
        _submittedRevision = null;
        var secretsCleared = false;

        if (updatedBaseline is not null)
        {
            Saved = updatedBaseline;
            ReloadError = null;
        }
        else if (sub is not null && Saved is not null)
        {
            Saved = Saved with
            {
                DksUser = sub.DksUser ?? Saved.DksUser,
                DksPhone = sub.DksPhone ?? Saved.DksPhone,
                ConnType = sub.ConnType ?? Saved.ConnType,
                NetHost = sub.NetHost ?? Saved.NetHost,
                NetPort = sub.NetPort ?? Saved.NetPort,
                SerialDevice = sub.SerialDevice ?? Saved.SerialDevice,
                SerialBaud = sub.SerialBaud ?? Saved.SerialBaud,
                BoardModel = sub.BoardModel ?? Saved.BoardModel,
                BoardRevision = sub.BoardRevision ?? Saved.BoardRevision,
                MemPlus = sub.MemPlus ?? Saved.MemPlus,
                DkCloudEnabled = sub.DkCloudEnabled ?? Saved.DkCloudEnabled,
                DkCloudEntrySystemId = sub.DkCloudEnabled == false
                    ? null
                    : (sub.DkCloudEntrySystemId ?? Saved.DkCloudEntrySystemId),
            };
        }

        if (sub is not null)
        {
            AckString(ref _dksUserEdit, sub.DksUser, Saved?.DksUser ?? string.Empty, trim: true);
            if (sub.DksPassword is not null && string.Equals(_dksPasswordEdit, sub.DksPassword, StringComparison.Ordinal))
            {
                _dksPasswordEdit = null;
                secretsCleared = true;
            }

            if (sub.MasterCode is not null && string.Equals(_masterCodeEdit, sub.MasterCode, StringComparison.Ordinal))
            {
                _masterCodeEdit = null;
                secretsCleared = true;
            }

            AckString(ref _connTypeEdit, sub.ConnType, ConnTypeHelper.Normalize(Saved?.ConnType), trim: false);
            AckString(ref _dksPhoneEdit, sub.DksPhone, Saved?.DksPhone ?? string.Empty, trim: true);
            AckString(ref _netHostEdit, sub.NetHost, Saved?.NetHost ?? string.Empty, trim: true);
            AckNullableInt(ref _netPortEdit, sub.NetPort, Saved?.NetPort);
            AckString(ref _serialDeviceEdit, sub.SerialDevice, Saved?.SerialDevice ?? string.Empty, trim: true);
            AckNullableInt(ref _serialBaudEdit, sub.SerialBaud, Saved?.SerialBaud);
            AckString(ref _boardModelEdit, sub.BoardModel, Saved?.BoardModel ?? string.Empty, trim: false);
            AckString(ref _boardRevisionEdit, sub.BoardRevision, Saved?.BoardRevision ?? string.Empty, trim: false);
            AckString(ref _memPlusEdit, sub.MemPlus, Saved?.MemPlus ?? string.Empty, trim: false);
            AckValue(ref _dkCloudEnabledEdit, sub.DkCloudEnabled, Saved?.DkCloudEnabled == true);
            AckNullableString(ref _dkCloudEntrySystemIdEdit, sub.DkCloudEntrySystemId, Saved?.DkCloudEntrySystemId);
        }

        if (_dkCloudEnabledEdit is null && _dkCloudEntrySystemIdEdit is null)
        {
            _dkCloudBase = null;
        }
        else if (updatedBaseline is not null && _dkCloudBase is { } cloudBase)
        {
            _dkCloudBase = cloudBase with { Revision = updatedBaseline.Revision };
        }

        Settle(baselineRevision: null, isOwn202Answer: false, allowProtectedInFlight: false);
        if (secretsCleared)
        {
            SecretsCleared?.Invoke();
        }
    }

    /// <summary>
    /// Marks the submitted save as failed and runs the single settle step against the last accepted
    /// submission revision so secrets, DK Cloud choices, changed values, and hidden fields all
    /// reconcile consistently even without a follow-up GET.
    /// </summary>
    public void SaveFailed()
    {
        var acceptedRevision = _submittedRevision;
        _submitted = null;
        _submittedRevision = null;
        Settle(acceptedRevision, isOwn202Answer: false, allowProtectedInFlight: false);
        if (_dkCloudEnabledEdit is null && _dkCloudEntrySystemIdEdit is null)
        {
            _dkCloudBase = null;
        }
    }

    private static void AckString(ref FieldEdit<string>? edit, string? submitted, string nextSaved, bool trim)
    {
        if (submitted is null || edit is not { } e)
        {
            return;
        }

        var cmpValue = trim ? e.Value.Trim() : e.Value;
        edit = string.Equals(cmpValue, submitted, StringComparison.Ordinal)
            ? null
            : new FieldEdit<string>(nextSaved, e.Value);
    }

    private static void AckNullableString(ref FieldEdit<string?>? edit, string? submitted, string? nextSaved)
    {
        if (submitted is null || edit is not { } e)
        {
            return;
        }

        edit = string.Equals(e.Value, submitted, StringComparison.Ordinal)
            ? null
            : new FieldEdit<string?>(nextSaved, e.Value);
    }

    private static void AckValue<T>(ref FieldEdit<T>? edit, T? submitted, T nextSaved)
        where T : struct
    {
        if (submitted is null || edit is not { } e)
        {
            return;
        }

        edit = EqualityComparer<T>.Default.Equals(e.Value, submitted.Value)
            ? null
            : new FieldEdit<T>(nextSaved, e.Value);
    }

    private static void AckNullableInt(ref FieldEdit<int?>? edit, int? submitted, int? nextSaved)
    {
        if (submitted is null || edit is not { } e)
        {
            return;
        }

        edit = e.Value == submitted.Value
            ? null
            : new FieldEdit<int?>(nextSaved, e.Value);
    }

    private static FieldEdit<string>? SetStringEdit(FieldEdit<string>? existing, string value, string currentSaved, bool inFlight)
    {
        if (existing is { } e)
        {
            if (!inFlight && string.Equals(value, currentSaved, StringComparison.Ordinal))
            {
                return null;
            }

            return new FieldEdit<string>(e.StartSaved, value);
        }

        return string.Equals(value, currentSaved, StringComparison.Ordinal)
            ? null
            : new FieldEdit<string>(currentSaved, value);
    }

    private static FieldEdit<string?>? SetNullableStringEdit(FieldEdit<string?>? existing, string? value, string? currentSaved, bool inFlight)
    {
        if (existing is { } e)
        {
            if (!inFlight && string.Equals(value, currentSaved, StringComparison.Ordinal))
            {
                return null;
            }

            return new FieldEdit<string?>(e.StartSaved, value);
        }

        return string.Equals(value, currentSaved, StringComparison.Ordinal)
            ? null
            : new FieldEdit<string?>(currentSaved, value);
    }

    private static FieldEdit<T>? SetValueEdit<T>(FieldEdit<T>? existing, T value, T currentSaved, bool inFlight)
    {
        var cmp = EqualityComparer<T>.Default;
        if (existing is { } e)
        {
            if (!inFlight && cmp.Equals(value, currentSaved))
            {
                return null;
            }

            return new FieldEdit<T>(e.StartSaved, value);
        }

        return cmp.Equals(value, currentSaved)
            ? null
            : new FieldEdit<T>(currentSaved, value);
    }

    private int PruneEditsWithBaseline()
    {
        if (Saved is null)
        {
            return 0;
        }

        var sub = _submitted;
        var dropped = 0;
        if (sub?.DksUser is null) dropped += ReconcileString(ref _dksUserEdit, Saved.DksUser ?? string.Empty);
        if (sub?.ConnType is null) dropped += ReconcileString(ref _connTypeEdit, ConnTypeHelper.Normalize(Saved.ConnType));
        if (sub?.DksPhone is null) dropped += ReconcileString(ref _dksPhoneEdit, Saved.DksPhone ?? string.Empty);
        if (sub?.NetHost is null) dropped += ReconcileString(ref _netHostEdit, Saved.NetHost ?? string.Empty);
        if (sub?.NetPort is null) dropped += ReconcileValue(ref _netPortEdit, Saved.NetPort);
        if (sub?.SerialDevice is null) dropped += ReconcileString(ref _serialDeviceEdit, Saved.SerialDevice ?? string.Empty);
        if (sub?.SerialBaud is null) dropped += ReconcileValue(ref _serialBaudEdit, Saved.SerialBaud);
        if (sub?.BoardModel is null) dropped += ReconcileString(ref _boardModelEdit, Saved.BoardModel ?? string.Empty);
        if (sub?.BoardRevision is null) dropped += ReconcileString(ref _boardRevisionEdit, Saved.BoardRevision ?? string.Empty);
        if (sub?.MemPlus is null) dropped += ReconcileString(ref _memPlusEdit, Saved.MemPlus ?? string.Empty);
        if (sub?.DkCloudEnabled is null) dropped += ReconcileValue(ref _dkCloudEnabledEdit, Saved.DkCloudEnabled);
        if (sub?.DkCloudEntrySystemId is null) dropped += ReconcileNullableString(ref _dkCloudEntrySystemIdEdit, Saved.DkCloudEntrySystemId);
        return dropped;
    }

    private static int ReconcileString(ref FieldEdit<string>? edit, string nextSaved)
    {
        if (edit is not { } e)
        {
            return 0;
        }

        if (string.Equals(nextSaved, e.Value, StringComparison.Ordinal))
        {
            edit = null;
            return 0;
        }

        if (!string.Equals(nextSaved, e.StartSaved, StringComparison.Ordinal))
        {
            edit = null;
            return 1;
        }

        return 0;
    }

    private static int ReconcileNullableString(ref FieldEdit<string?>? edit, string? nextSaved)
    {
        if (edit is not { } e)
        {
            return 0;
        }

        if (string.Equals(nextSaved, e.Value, StringComparison.Ordinal))
        {
            edit = null;
            return 0;
        }

        if (!string.Equals(nextSaved, e.StartSaved, StringComparison.Ordinal))
        {
            edit = null;
            return 1;
        }

        return 0;
    }

    private static int ReconcileValue<T>(ref FieldEdit<T>? edit, T nextSaved)
    {
        if (edit is not { } e)
        {
            return 0;
        }

        var cmp = EqualityComparer<T>.Default;
        if (cmp.Equals(nextSaved, e.Value))
        {
            edit = null;
            return 0;
        }

        if (!cmp.Equals(nextSaved, e.StartSaved))
        {
            edit = null;
            return 1;
        }

        return 0;
    }

    /// <summary>Drops edits for fields hidden by the current effective connection type or capabilities.</summary>
    private bool PruneHiddenEdits(out int hiddenDropped)
    {
        var effectiveConnType = ConnType;
        var isClient = ConnTypeHelper.IsClient(effectiveConnType);
        var isDirect = ConnTypeHelper.IsDirect(effectiveConnType);
        var isSoap = !isClient && !isDirect;
        var isTcp = effectiveConnType == ConnTypes.NetworkTcp;
        var isRs232 = effectiveConnType == ConnTypes.Rs232;
        var secretsCleared = false;
        hiddenDropped = 0;

        if (!EffectiveSupportsMemPlus && _memPlusEdit is not null)
        {
            _memPlusEdit = null;
            hiddenDropped++;
        }

        if (string.IsNullOrWhiteSpace(BoardModel) && _boardRevisionEdit is not null)
        {
            _boardRevisionEdit = null;
            hiddenDropped++;
        }

        if (!isSoap)
        {
            _dksUserEdit = null;
            _dksPhoneEdit = null;
            if (_dksPasswordEdit is not null)
            {
                _dksPasswordEdit = null;
                secretsCleared = true;
            }
        }

        if (isClient && _masterCodeEdit is not null)
        {
            _masterCodeEdit = null;
            secretsCleared = true;
        }

        if (!isTcp)
        {
            _netHostEdit = null;
            _netPortEdit = null;
        }

        if (!isRs232)
        {
            _serialDeviceEdit = null;
        }

        if (!isRs232 && !isClient)
        {
            _serialBaudEdit = null;
        }

        return secretsCleared;
    }
}
