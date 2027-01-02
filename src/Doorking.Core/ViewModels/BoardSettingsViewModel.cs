using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

public sealed partial class BoardSettingsViewModel : ObservableObject
{
    private readonly DoorkingApiClient _api;
    private readonly object _syncLock = new();
    private readonly SynchronizationContext? _syncContext = SynchronizationContext.Current;
    private readonly GateResourceRegistry _resources;
    private GateResources _activeResources;
    private readonly KeyedDraftMap<string, string> _draftValues = new(StringComparer.Ordinal, StringComparer.Ordinal);
    private readonly KeyedDraftMap<int, string> _relayNameDrafts = new(null, StringComparer.Ordinal);
    private const string NoLongerEditableNotice =
        "Some unsaved board settings edits were cleared because they can no longer be edited.";

    private string? _displayedSettingsRevision;
    private string? _displayedPrefsRevision;

    // Revision the unsaved edits were last compared with. After a save it is the saved revision, although the displayed
    // one is empty until settings are read again.
    private string? _editBasisRevision;

    // The running settings save and how to end the edits it sent. Null once its result reached this page.
    private (Guid Id, Action EndSentEdits)? _pendingSubmission;
    private Action<ResourceSnapshot<GatePrefsDto>>? _prefsBaselineHandler;
    private Action<ResourceSnapshot<SettingsReply>>? _settingsBaselineHandler;
    private int _editSession;

    public GateResources Resources => _activeResources;
    public VersionedResource<GatePrefsDto> PrefsResource => _activeResources.Prefs;
    public VersionedResource<SettingsReply> SettingsResource => _activeResources.Settings;
    public string? SettingsRevision => _displayedSettingsRevision;
    public string? PrefsLoadError => _activeResources.Prefs.LoadError;
    public bool HasPrefsLoadError => !string.IsNullOrWhiteSpace(_activeResources.Prefs.LoadError);

    [ObservableProperty]
    public partial bool ReloadRequired { get; private set; }

    private string GetSavedRelayLabel(int relay)
    {
        if (IsSeries1812)
        {
            var settingKey = Series1812Helper.RelayNameSettingKey(relay);
            var field = Snapshot(AllFields).FirstOrDefault(f => string.Equals(f.Key, settingKey, StringComparison.Ordinal));
            if (field is not null)
            {
                return field.Value;
            }
        }

        var key = relay.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Prefs?.RelayLabels is not null && Prefs.RelayLabels.TryGetValue(key, out var saved)
            ? saved
            : string.Empty;
    }

    public string GetEffectiveRelayLabel(int relay)
    {
        if (_relayNameDrafts.TryGetEdit(relay, out var draft))
        {
            return draft;
        }

        return GetSavedRelayLabel(relay);
    }

    public void SetRelayNameDraft(int relay, string? value) =>
        _relayNameDrafts.SetEdit(relay, value ?? string.Empty, GetSavedRelayLabel(relay));

    private readonly LoadCancellationScope _loadScope = new();
    private string? _loadedGatePhone;
    private (string? ServerUrl, string? Token) _loadedSession;

    public BoardSettingsViewModel(DoorkingApiClient api, GateResourceRegistry? resources = null)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _resources = resources ?? new GateResourceRegistry(api);
        _activeResources = _resources.ForGate(string.Empty);
        AttachResourceEvents();
        GatePhone = string.Empty;
        SelectedGroup = string.Empty;
        PulledAt = string.Empty;
        SavedAt = string.Empty;
    }

    private bool _resourcesAttached;
    private int _draftProjectionVersion;

    /// <summary>Bumped only when the view model itself changes displayed draft values (refusal, prune, reconcile, clear/reset).</summary>
    public int DraftProjectionVersion => Volatile.Read(ref _draftProjectionVersion);

    private void NotifyDraftProjectionChanged()
    {
        Interlocked.Increment(ref _draftProjectionVersion);
        OnPropertyChanged(nameof(DraftProjectionVersion));
    }

    /// <summary>Subscribes to the shared gate resource registry and reconciles drafts against the current snapshots.</summary>
    public void AttachResourceEvents()
    {
        _resources.Cleared -= OnResourcesCleared;
        _resources.Cleared += OnResourcesCleared;
        _resourcesAttached = true;
        AttachResources(_resources.ForGate(GatePhone));
        ApplyCurrentSnapshots();
    }

    private void ApplyCurrentSnapshots()
    {
        if (_activeResources.Prefs.Snapshot is { } currentPrefs)
        {
            ApplyPrefsSnapshot(currentPrefs);
        }

        if (_activeResources.Settings.Snapshot is { } currentSettings)
        {
            ApplySettingsSnapshot(currentSettings);
        }
    }

    /// <summary>Unsubscribes from the shared gate resource registry and active gate resources so a closed page can be collected.</summary>
    public void DetachResourceEvents()
    {
        _resourcesAttached = false;
        _resources.Cleared -= OnResourcesCleared;
        UnsubscribeBaselines();
    }

    private void UnsubscribeBaselines()
    {
        _activeResources.Prefs.BaselineChanged -= _prefsBaselineHandler;
        _activeResources.Settings.BaselineChanged -= _settingsBaselineHandler;
    }

    private void OnResourcesCleared(object? sender, EventArgs e) =>
        ViewModelSyncHelper.PostToContext(_syncContext, () =>
        {
            _loadScope.CancelActive();
            IsLoading = false;
            BeginEditSession();
            _loadedGatePhone = null;
            AttachResources(_resources.ForGate(GatePhone));
            Prefs = null;
            OnPropertyChanged(nameof(PrefsLoadError));
            OnPropertyChanged(nameof(HasPrefsLoadError));
        });

    private void AttachResources(GateResources next)
    {
        UnsubscribeBaselines();
        _activeResources = next;
        if (_resourcesAttached)
        {
            var session = _editSession;
            _prefsBaselineHandler = snapshot => PostForSession(session, () => ApplyPrefsSnapshot(snapshot));
            _settingsBaselineHandler = snapshot => PostForSession(session, () => ApplySettingsUpdate(snapshot));
            _activeResources.Prefs.BaselineChanged += _prefsBaselineHandler;
            _activeResources.Settings.BaselineChanged += _settingsBaselineHandler;
        }
    }

    // Unsubscribing cannot take back an update that is already queued, so one from an earlier gate is dropped here.
    private void PostForSession(int session, Action apply) =>
        ViewModelSyncHelper.PostToContext(_syncContext, () =>
        {
            if (session == _editSession)
            {
                apply();
            }
        });

    private void ApplyPrefsSnapshot(ResourceSnapshot<GatePrefsDto> snapshot)
    {
        var prefs = snapshot.Data;
        var dropped = 0;
        if (!IsSeries1812)
        {
            if (snapshot.Origin == ResourceChangeOrigin.Save && snapshot.SubmittedTag is Dictionary<int, string> submittedRelays)
            {
                _relayNameDrafts.AcknowledgeSubmitted(submittedRelays);
            }

            dropped = _relayNameDrafts.ReconcileWithSaved(relay =>
            {
                var k = relay.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return prefs.RelayLabels.TryGetValue(k, out var s) ? s : string.Empty;
            });
        }

        _displayedPrefsRevision = snapshot.Revision;
        Prefs = prefs;
        OnPropertyChanged(nameof(HiddenSectionDormantNotes));
        RecomputeRelayEntryCodeRangeErrors();
        if (dropped > 0)
        {
            DroppedEditsNotice = "Some unsaved relay name edits were cleared because another change was saved.";
        }

        UpdateReloadRequired();
        OnPropertyChanged(nameof(PrefsLoadError));
        OnPropertyChanged(nameof(HasPrefsLoadError));
    }

    // Preferences and settings fail and recover separately, and another page may reload either one.
    private void UpdateReloadRequired() =>
        ReloadRequired = HasPrefsLoadError
            || !string.IsNullOrWhiteSpace(_activeResources.Settings.LoadError)
            || _activeResources.Settings.Snapshot is { SubmittedTag: SettingsSaveTag { ReloadFailed: true } };

    /// <summary>Ends the edits a successful save sent and bases the remaining ones on the saved revision.</summary>
    private void AcknowledgeSubmission(Guid submissionId, string? committedRevision)
    {
        if (_pendingSubmission is { } pending && pending.Id == submissionId)
        {
            _pendingSubmission = null;
            pending.EndSentEdits();
            _editBasisRevision = committedRevision;
        }
    }

    // A queued update may be older than what the gate holds by now. Take only the save result from it, so older settings
    // are never compared with edits made since.
    private void ApplySettingsUpdate(ResourceSnapshot<SettingsReply> update)
    {
        if (update.SubmittedTag is SettingsSaveTag tag)
        {
            AcknowledgeSubmission(tag.SubmissionId, tag.CommittedRevision);
        }

        ApplySettingsSnapshot(_activeResources.Settings.Snapshot ?? update);
    }

    private void ApplySettingsSnapshot(ResourceSnapshot<SettingsReply> snapshot)
    {
        var reply = snapshot.Data;
        var saveTag = snapshot.SubmittedTag as SettingsSaveTag;
        if (saveTag is not null)
        {
            AcknowledgeSubmission(saveTag.SubmissionId, saveTag.CommittedRevision);
        }

        // At an unchanged revision a value can only differ because the server stored our saved text in another form.
        var revision = saveTag is null ? snapshot.Revision : saveTag.CommittedRevision;
        var hasBasis = !string.IsNullOrWhiteSpace(_editBasisRevision);
        var sameRevision = hasBasis && string.Equals(_editBasisRevision, revision, StringComparison.Ordinal);
        var revisionChanged = hasBasis && !sameRevision;
        var otherPageSave = revisionChanged && string.Equals(_editBasisRevision, saveTag?.BasedOnRevision, StringComparison.Ordinal)
            ? saveTag
            : null;
        _editBasisRevision = revision;
        _displayedSettingsRevision = snapshot.Revision;
        if (!string.IsNullOrWhiteSpace(reply.SystemFamily))
        {
            SystemFamily = SystemFamilies.Normalize(reply.SystemFamily);
        }

        UpdateReloadRequired();
        BoardInfo = reply.BoardInfo;
        PulledAt = reply.Pulled;
        SavedAt = reply.Saved;

        var fieldByKey = reply.Fields.ToDictionary(f => f.Key, StringComparer.Ordinal);
        var secretKeys = reply.Fields.Where(f => f.Secret).Select(f => f.Key).ToHashSet(StringComparer.Ordinal);

        // Another page of this app saved, so what changed is known: a password typed here stays unless it was changed too.
        var unchangedSecrets = otherPageSave is null
            ? null
            : secretKeys.Except(otherPageSave.ChangedKeys).ToHashSet(StringComparer.Ordinal);
        string[] secretDrafts = revisionChanged ? [.. _draftValues.Keys.Where(secretKeys.Contains)] : [];
        bool IsStillEditable(string key) => fieldByKey.TryGetValue(key, out var f) && IsSettingEditable(f);
        var hadLockedDraft = _draftValues.Keys.Any(key => !IsStillEditable(key));
        var dropped = _draftValues.ReconcileWithSaved(
            key => fieldByKey.TryGetValue(key, out var f) ? f.Value : string.Empty,
            IsStillEditable,
            secretKeys: secretKeys,
            revisionChanged: revisionChanged,
            preserveKeys: unchangedSecrets,
            rebaseOnDifference: sameRevision);
        var secretDroppedByRevision = secretDrafts.Except(_draftValues.Keys).Any();

        if (IsSeries1812)
        {
            dropped += _relayNameDrafts.ReconcileWithSaved(
                relay =>
                {
                    var key = Series1812Helper.RelayNameSettingKey(relay);
                    return fieldByKey.TryGetValue(key, out var f) ? f.Value : string.Empty;
                },
                relay =>
                {
                    var key = Series1812Helper.RelayNameSettingKey(relay);
                    return fieldByKey.TryGetValue(key, out var f) && f.Editable;
                },
                rebaseOnDifference: sameRevision);
        }

        if (secretDroppedByRevision)
        {
            DroppedEditsNotice = "Settings changed elsewhere. Enter the password again.";
        }
        else if (dropped > 0)
        {
            DroppedEditsNotice = "Some unsaved edits were cleared because another change was saved.";
        }
        else if (hadLockedDraft)
        {
            DroppedEditsNotice = NoLongerEditableNotice;
        }

        PendingDraftCount = _draftValues.Count;
        OnPropertyChanged(nameof(DraftValues));
        NotifyDraftProjectionChanged();

        var seenGroups = new HashSet<string>(StringComparer.Ordinal);
        var orderedGroups = new List<string>();
        foreach (var field in reply.Fields)
        {
            if (!string.IsNullOrWhiteSpace(field.Group) && seenGroups.Add(field.Group))
            {
                orderedGroups.Add(field.Group);
            }
        }

        ViewModelSyncHelper.SafeReplace(_syncLock, AllFields, reply.Fields);
        if (reply.OpenableRelays is { } openableRelays)
        {
            ApplyOpenableRelays(GatePhone, openableRelays);
            PruneHiddenDrafts();
        }

        RecomputeRelayEntryCodeRangeErrors();
        ViewModelSyncHelper.SafeReplace(_syncLock, Groups, orderedGroups);

        if (string.IsNullOrWhiteSpace(SelectedGroup) || !seenGroups.Contains(SelectedGroup))
        {
            SelectedGroup = orderedGroups.Count > 0 ? orderedGroups[0] : string.Empty;
        }

        RebuildVisibleFields();
        OnPropertyChanged(nameof(HiddenSectionDormantNotes));
        OnPropertyChanged(nameof(IsEightLineDisplayPreferred));
        OnPropertyChanged(nameof(HasSchemaFields));
        OnPropertyChanged(nameof(BoardFirmwareNotices));
        OnPropertyChanged(nameof(SettingsRevision));
        OnPropertyChanged(nameof(PrefsLoadError));
        OnPropertyChanged(nameof(HasPrefsLoadError));
    }

    /// <summary>
    /// Drops all unsaved edits and starts over for a new gate or session. A save still running from before no longer
    /// belongs to this page: when it ends, it must not change edits, messages or the saving state.
    /// </summary>
    private void BeginEditSession()
    {
        _editSession++;
        _draftValues.Clear();
        _relayNameDrafts.Clear();
        _hiddenRelayEdits.Clear();
        _pendingSubmission = null;
        _editBasisRevision = null;
        _displayedSettingsRevision = null;
        _displayedPrefsRevision = null;
        DroppedEditsNotice = null;
        ReloadRequired = false;
        PendingDraftCount = 0;
        RecomputeRelayEntryCodeRangeErrors();
        IsSaving = false;
        OnPropertyChanged(nameof(DraftValues));
        NotifyDraftProjectionChanged();
    }

    /// <summary>
    /// Saves settings and ends the sent edits if that worked. Returns null when the gate or session changed meanwhile,
    /// so the caller must leave the page alone. <see cref="GateResources"/> has then still updated the saved gate.
    /// </summary>
    private async Task<VersionedSaveResult<SettingsSaveReply>?> SubmitSettingsAsync(
        Dictionary<string, string> changes,
        Action endSentEdits,
        CancellationToken ct)
    {
        var session = _editSession;
        var owner = _activeResources;
        var submissionId = Guid.NewGuid();
        _pendingSubmission = (submissionId, endSentEdits);
        var save = await owner.SaveSettingsAsync(
            changes,
            _displayedSettingsRevision,
            submissionId,
            reloadPrefs: IsSeries1812,
            ct);
        if (session != _editSession)
        {
            // The user may be back on the saved gate, but not after sign-out, which replaces its resources.
            if (save.Succeeded && ReferenceEquals(owner, _activeResources))
            {
                WorkingCopyChanged?.Invoke(this, EventArgs.Empty);
            }

            return null;
        }

        if (save.Succeeded && _pendingSubmission is not null)
        {
            // The gate's updates have not reached this page: it is detached or they are still queued.
            AcknowledgeSubmission(submissionId, save.Reply?.Revision);
            ApplyCurrentSnapshots();
        }

        _pendingSubmission = null;
        return save;
    }

    partial void OnGatePhoneChanged(string value)
    {
        BeginEditSession();
        AttachResources(_resources.ForGate(value));
        Prefs = _activeResources.Prefs.Data;
        ApplyCurrentSnapshots();
        OnPropertyChanged(nameof(HiddenSectionDormantNotes));
        OnPropertyChanged(nameof(PrefsLoadError));
        OnPropertyChanged(nameof(HasPrefsLoadError));
    }

    public IReadOnlyList<T> Snapshot<T>(ObservableCollection<T> source) =>
        ViewModelSyncHelper.Snapshot(_syncLock, source);

    public ObservableCollection<string> Groups { get; } = [];
    public ObservableCollection<GateSettingRowDto> AllFields { get; } = [];
    public ObservableCollection<GateSettingRowDto> VisibleFields { get; } = [];

    public IReadOnlyDictionary<string, string> DraftValues => _draftValues.SnapshotValues();

    public event EventHandler? WorkingCopyChanged;

    public bool IsEightLineDisplayPreferred => DisplayModeHelper.PreferEightLineDisplay(Snapshot(AllFields));

    public bool IsSeries1812 => SystemFamilies.IsSeries1812(SystemFamily);
    public int MaxRelays => Capabilities.MaxRelays;
    public bool SupportsTracker => Capabilities.SupportsTracker;
    public int RelayNameMaxLength => Series1812Helper.RelayNameMaxLength(SystemFamily);
    public IReadOnlyList<string> BoardFirmwareNotices => BoardInfo?.Notices.Select(notice => notice.Message).ToArray() ?? [];
    public bool HasSchemaFields => Snapshot(AllFields).Any(static f => !string.IsNullOrWhiteSpace(f.Kind));

    /// <summary>
    /// Evaluates live non-secret effective draft values against current capabilities and Tracker state
    /// in a single O(N) pass over captured fields.
    /// </summary>
    public IReadOnlyList<DormantNoteDto> ComputeEffectiveDormantNotes()
    {
        var fields = Snapshot(AllFields);
        if (fields.Count == 0)
        {
            return [];
        }

        var is1812 = IsSeries1812;
        var effectiveSettings = new Dictionary<string, string>(fields.Count, StringComparer.Ordinal);
        var inferredTracker1 = false;
        var inferredTracker2 = false;

        foreach (var field in fields)
        {
            if (field is null || field.Secret || string.IsNullOrWhiteSpace(field.Key))
            {
                continue;
            }

            var hasDraft = _draftValues.TryGetEdit(field.Key, out var draftValue);
            var effective = hasDraft ? draftValue : field.Value ?? string.Empty;

            if (field.Key == "relay1Time")
            {
                if (string.Equals(field.Dormant?.Code, "TRACKER_LOCKED", StringComparison.Ordinal))
                {
                    inferredTracker1 = true;
                }

                if (!hasDraft && !string.IsNullOrWhiteSpace(field.Dormant?.StoredValue))
                {
                    effective = field.Dormant.StoredValue;
                }
            }
            else if (field.Key == "relay2Time")
            {
                if (string.Equals(field.Dormant?.Code, "TRACKER_LOCKED", StringComparison.Ordinal))
                {
                    inferredTracker2 = true;
                }

                if (!hasDraft && !string.IsNullOrWhiteSpace(field.Dormant?.StoredValue))
                {
                    effective = field.Dormant.StoredValue;
                }
            }
            else if (is1812
                && field.Key == "emailDisabled"
                && string.Equals(effective, "? (0xff)", StringComparison.OrdinalIgnoreCase))
            {
                // Mirror API projectDormancySettings: erased 0xFF byte means board email is disabled,
                // while the displayed/saved field value remains raw "? (0xff)".
                effective = "1";
            }

            effectiveSettings[field.Key] = effective;
        }

        var effectiveTracker = Prefs is not null && !HasPrefsLoadError
            ? Prefs.Tracker
            : (inferredTracker1 || inferredTracker2)
                ? new GateTrackerDto
                {
                    Enabled = true,
                    Tracker1 = inferredTracker1,
                    Tracker2 = inferredTracker2,
                }
                : null;

        var ctx = new SettingDormancyContext(
            SystemFamily,
            effectiveSettings,
            Capabilities,
            effectiveTracker);
        return SettingDormancyEvaluator.CollectNotes(ctx);
    }

    /// <summary>
    /// Returns dormant-value notes relevant to a Board Settings UI section or 1812 schema group,
    /// evaluated live against effective unsaved draft values.
    /// </summary>
    public IReadOnlyList<DormantNoteDto> DormantNotesForGroup(string group)
    {
        if (string.IsNullOrWhiteSpace(group))
        {
            return [];
        }

        var effectiveNotes = ComputeEffectiveDormantNotes();
        if (effectiveNotes.Count == 0)
        {
            return [];
        }

        var normalized = group.Trim();
        var lower = normalized.ToLowerInvariant();
        if (!IsSeries1812)
        {
            var matched = new List<DormantNoteDto>();
            foreach (var note in effectiveNotes)
            {
                if (MatchesSeries30Group(lower, note))
                {
                    matched.Add(note);
                }
            }

            return matched;
        }

        var groupFieldKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in Snapshot(AllFields))
        {
            if (string.Equals(field.Group, normalized, StringComparison.OrdinalIgnoreCase))
            {
                groupFieldKeys.Add(field.Key);
            }
        }

        var schemaMatched = new List<DormantNoteDto>();
        foreach (var note in effectiveNotes)
        {
            if (note.Keys is { Count: > 0 } keys && keys.Any(groupFieldKeys.Contains))
            {
                schemaMatched.Add(note);
            }
        }

        return schemaMatched;
    }

    /// <summary>
    /// Returns dormant-value notes belonging to Board Settings navigation sections currently hidden by gate capability.
    /// </summary>
    public IReadOnlyList<DormantNoteDto> HiddenSectionDormantNotes
    {
        get
        {
            var effectiveNotes = ComputeEffectiveDormantNotes();
            if (effectiveNotes.Count == 0)
            {
                return [];
            }

            var hidden = new List<DormantNoteDto>();
            foreach (var note in effectiveNotes)
            {
                if (IsHiddenSectionNote(note, Capabilities))
                {
                    hidden.Add(note);
                }
            }

            return hidden;
        }
    }

    /// <summary>
    /// Returns a dormant notice when the currently unselected Display mode tab (2-Line vs 8-Line) contains stored text.
    /// </summary>
    public string? GetUnselectedDisplayTabNotice(bool isEightLineDisplay)
    {
        if (isEightLineDisplay)
        {
            var hasTwoLine = !string.IsNullOrEmpty(GetEffectiveValue("systemMessage"))
                || !string.IsNullOrEmpty(GetEffectiveValue("systemInstruction"));
            return hasTwoLine
                ? "2-Line System Message or System Instruction contains stored text (stored, not shown on the 8-Line tab)."
                : null;
        }

        for (var i = 1; i <= 8; i++)
        {
            if (!string.IsNullOrEmpty(GetEffectiveValue($"displayLine{i}")))
            {
                return "8-Line display lines contain stored text (stored, not shown on the 2-Line tab).";
            }
        }

        return null;
    }

    private static bool MatchesSeries30Group(string lowerGroup, DormantNoteDto note) => lowerGroup switch
    {
        "facility" => string.Equals(note.Key, "facilityCodes", StringComparison.Ordinal),
        "holidays" => note.Key is "holidays" or "holidaysRaw",
        "security" => note.Key is "security" or "securitySchedules" or "securityRelays",
        "holdopen" => note.Key is "holdOpenTracker1" or "holdOpenTracker2" or "holdOpenSchedules",
        "apb" => note.Key is "apb" or "apbMode" or "apbCounterReset" or "apbSchedule" or "apbRelays",
        "relays" => note.Key is "relay0" or "relay1Time" or "relay2Time" or "relayPostalSwitch" or "relayRotaryDial9",
        "elevator" => string.Equals(note.Key, "elevators", StringComparison.Ordinal),
        "relayelevator" => note.Key is "elevators" or "elevatorTracker1" or "elevatorTracker2",
        "system" => string.Equals(note.Key, "outsideLineDigit", StringComparison.Ordinal),
        _ => false,
    };

    private static bool IsHiddenSectionNote(DormantNoteDto note, GateCapabilities capabilities) => note.Key switch
    {
        "security" or "securitySchedules" or "securityRelays" => !capabilities.SupportsSecurityLevels,
        "apb" or "apbMode" or "apbCounterReset" or "apbSchedule" or "apbRelays" => !capabilities.SupportsApb,
        "elevators" or "elevatorTracker1" or "elevatorTracker2" => !capabilities.SupportsElevators,
        _ => false,
    };

    /// <summary>Openable relays plus the Tracker command relays, whose own settings are shown read-only.</summary>
    public IReadOnlyList<int> VisibleRelayIndices
    {
        get
        {
            var locked = LockedRelays;
            return locked.Count == 0 ? OpenableRelays : [.. OpenableRelays.Concat(locked).Order()];
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSeries1812))]
    [NotifyPropertyChangedFor(nameof(RelayNameMaxLength))]
    public partial string SystemFamily { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BoardFirmwareNotices))]
    public partial BoardInfoDto? BoardInfo { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MaxRelays))]
    [NotifyPropertyChangedFor(nameof(SupportsTracker))]
    [NotifyPropertyChangedFor(nameof(WritesEnabled))]
    [NotifyPropertyChangedFor(nameof(VisibleRelayIndices))]
    public partial GateCapabilities Capabilities { get; set; } = GateCapabilities.EmptyRestricted;

    public bool WritesEnabled => Capabilities.WritesEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleRelayIndices))]
    public partial IReadOnlyList<int> OpenableRelays { get; set; } = [];

    [ObservableProperty]
    public partial GatePrefsDto? Prefs { get; set; }

    [ObservableProperty]
    public partial string GatePhone { get; set; }

    [ObservableProperty]
    public partial string SelectedGroup { get; set; }

    [ObservableProperty]
    public partial string PulledAt { get; set; }

    [ObservableProperty]
    public partial string SavedAt { get; set; }

    [ObservableProperty]
    public partial int PendingDraftCount { get; set; }

    [ObservableProperty]
    public partial IReadOnlyDictionary<int, string> RelayEntryCodeRangeErrors { get; set; } =
        new Dictionary<int, string>();

    [ObservableProperty]
    public partial bool HasRelayEntryCodeRangeErrors { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsSaving { get; set; }

    [ObservableProperty]
    public partial string? BannerMessage { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    /// <summary>
    /// Says that unsaved edits were cleared. Kept apart from <see cref="ErrorMessage"/> so a reload of the same gate,
    /// which often follows, does not erase it. Ends on discard, the next save, a gate or session change, or dismissal.
    /// </summary>
    [ObservableProperty]
    public partial string? DroppedEditsNotice { get; set; }

    partial void OnSelectedGroupChanged(string value) => RebuildVisibleFields();

    public void InvalidateCache()
    {
        _loadedGatePhone = null;
        _loadedSession = default;
        _loadScope.CancelActive();
        IsLoading = false;
    }

    [RelayCommand]
    public Task LoadAsync(string? phone = null, CancellationToken ct = default) =>
        LoadInternalAsync(phone, force: false, ct);

    [RelayCommand]
    public Task RefreshAsync(CancellationToken ct = default) =>
        LoadInternalAsync(GatePhone, force: true, ct);

    private async Task LoadInternalAsync(string? phone, bool force, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(phone))
        {
            GatePhone = phone;
        }

        var targetPhone = GatePhone;
        if (string.IsNullOrWhiteSpace(targetPhone))
        {
            return;
        }

        var session = _api.CurrentSessionIdentity;
        if (!force
            && string.Equals(_loadedGatePhone, targetPhone, StringComparison.Ordinal)
            && _loadedSession == session)
        {
            return;
        }

        if (!string.Equals(_loadedGatePhone, targetPhone, StringComparison.Ordinal))
        {
            _loadedGatePhone = null;
        }

        var (loadCts, version) = _loadScope.Begin(ct);
        var loadToken = loadCts.Token;
        IsLoading = true;
        ErrorMessage = null;

        try
        {
            // Read preferences before settings through VersionedResource so a superseded read
            // waits for the newer preferences read before settings loads.
            var prefsStatus = await _activeResources.Prefs.LoadWithStatusAsync(loadToken);
            if (loadToken.IsCancellationRequested || !_loadScope.IsCurrent(version))
            {
                return;
            }

            if (prefsStatus == ResourceLoadStatus.Loaded)
            {
                if (!_resourcesAttached && _activeResources.Prefs.Snapshot is { } prefsSnapshot)
                {
                    ApplyPrefsSnapshot(prefsSnapshot);
                }
            }
            else if (prefsStatus == ResourceLoadStatus.Failed)
            {
                ErrorMessage = "Could not refresh gate preferences. Retry loading.";
            }

            OnPropertyChanged(nameof(PrefsLoadError));
            OnPropertyChanged(nameof(HasPrefsLoadError));

            var settingsStatus = await _activeResources.Settings.LoadWithStatusAsync(loadToken);
            if (loadToken.IsCancellationRequested || !_loadScope.IsCurrent(version))
            {
                return;
            }

            if (settingsStatus == ResourceLoadStatus.Failed)
            {
                if (!force || !string.Equals(_loadedGatePhone, targetPhone, StringComparison.Ordinal))
                {
                    _loadedGatePhone = null;
                }

                ReloadRequired = true;
                ErrorMessage = _activeResources.Settings.LoadError ?? "Could not load board settings.";
                return;
            }

            if (!_resourcesAttached && _activeResources.Settings.Snapshot is { } settingsSnapshot)
            {
                ApplySettingsSnapshot(settingsSnapshot);
            }

            _loadedGatePhone = targetPhone;
            _loadedSession = session;
        }
        catch (OperationCanceledException) when (loadToken.IsCancellationRequested)
        {
            // Superseded by a newer load or cancelled by caller.
        }
        catch (Exception ex)
        {
            if (_loadScope.IsCurrent(version))
            {
                if (!force || !string.Equals(_loadedGatePhone, targetPhone, StringComparison.Ordinal))
                {
                    _loadedGatePhone = null;
                }

                ReloadRequired = true;
                ErrorMessage = ex.Message;
            }
        }
        finally
        {
            if (_loadScope.IsCurrent(version))
            {
                IsLoading = false;
            }

            _loadScope.End(loadCts);
        }
    }

    public bool IsSettingVisible(GateSettingRowDto row) =>
        row is null || Capabilities.SupportsCapability(row.Requires);

    public static readonly string[] FacilityCodeDependentKeys =
    [
        "facilityCode1", "facilityCode2", "facilityCode3", "facilityCode4", "facilityCode5",
        "facilityCode6", "facilityCode7", "facilityCode8", "facilityCode9", "facilityCode10",
    ];

    public static readonly string[] ApbDependentKeys =
    [
        "apbRelaysIn", "apbRelaysOut", "apbCounterEvery", "apbCounterReset",
        "apbResyncAll", "apbResyncList", "apbScheduleEnabled", "apbScheduleTime", "apbScheduleDays",
    ];

    public static readonly string[] ApbScheduleDependentKeys = ["apbScheduleTime", "apbScheduleDays"];

    /// <summary>
    /// True when a dependent settings section should stay visible: the controlling switch is on
    /// or any dependent key has an unsaved edit. An emptied value counts too: saving it deletes the
    /// stored one, so it must not be hidden.
    /// </summary>
    public bool ShowDependent(string controllingKey, IReadOnlyList<string> dependentKeys)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(controllingKey);
        ArgumentNullException.ThrowIfNull(dependentKeys);

        if (IsControllingSwitchOn(controllingKey))
        {
            return true;
        }

        foreach (var key in dependentKeys)
        {
            if (_draftValues.TryGetEdit(key, out _))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsControllingSwitchOn(string controllingKey)
    {
        var controlling = GetEffectiveValue(controllingKey);
        return !string.IsNullOrWhiteSpace(controlling)
            && !string.Equals(controlling, "No", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(controlling, "Off", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(controlling, SettingDormancyEvaluator.RawZeroApb, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(controlling, "false", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(controlling, "0", StringComparison.Ordinal);
    }

    /// <summary>
    /// Matches the web client rule: locks the settings of a relay that commands a Tracker, except its elevators.
    /// </summary>
    public static bool IsRelayKeyLocked(string key, IReadOnlySet<int> lockedRelays)
    {
        if (string.IsNullOrEmpty(key)
            || lockedRelays.Count == 0
            || BoardFieldCodec.TryParseElevatorMaskRelay(key, out _))
        {
            return false;
        }

        foreach (var relay in lockedRelays)
        {
            var prefix = $"relay{relay}";
            if (key.StartsWith(prefix, StringComparison.Ordinal)
                && (key.Length == prefix.Length || !char.IsDigit(key[prefix.Length])))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Relays 1 and 2 while they command a Tracker: on a Tracker board they are missing from the openable relays.
    /// Read from that list, not from preferences, so the locks match the settings revision. Empty until it is loaded.
    /// </summary>
    public IReadOnlySet<int> LockedRelays
    {
        get
        {
            var locked = new HashSet<int>();
            if (SupportsTracker && OpenableRelays.Count > 0)
            {
                for (var relay = 1; relay <= 2 && relay < MaxRelays; relay++)
                {
                    if (!OpenableRelays.Contains(relay))
                    {
                        locked.Add(relay);
                    }
                }
            }

            return locked;
        }
    }

    public bool HasLoadedOpenableRelays { get; private set; }

    // Last relay list applied and the gate it belongs to. Survives a no-gate reset, which empties OpenableRelays.
    private (string GatePhone, IReadOnlyList<int> Relays) _relayScope = (string.Empty, []);

    // Relays that stopped being openable, per unsaved edit made before that. Restored once no save is running.
    private readonly Dictionary<string, HashSet<int>> _hiddenRelayEdits = new(StringComparer.Ordinal);

    partial void OnIsSavingChanged(bool value)
    {
        if (!value && _hiddenRelayEdits.Count > 0)
        {
            PruneHiddenDrafts();
        }
    }

    /// <summary>
    /// Applies the relays a gate offers to open and records which unsaved edits may select relays that just became
    /// hidden. Call <see cref="PruneHiddenDrafts"/> afterwards to restore them.
    /// </summary>
    private void ApplyOpenableRelays(string gatePhone, IReadOnlyList<int> relays)
    {
        if (string.Equals(_relayScope.GatePhone, gatePhone, StringComparison.Ordinal))
        {
            foreach (var pending in _hiddenRelayEdits.Values)
            {
                pending.ExceptWith(relays);
            }

            var hidden = _relayScope.Relays.Except(relays).ToArray();
            if (hidden.Length > 0)
            {
                foreach (var key in _draftValues.Keys)
                {
                    if (!_hiddenRelayEdits.TryGetValue(key, out var pending))
                    {
                        _hiddenRelayEdits[key] = pending = [];
                    }

                    pending.UnionWith(hidden);
                }
            }
        }

        _relayScope = (gatePhone, relays);
        OpenableRelays = relays;
        HasLoadedOpenableRelays = true;
    }

    private bool IsUnavailableElevatorMask(string key) =>
        HasLoadedOpenableRelays
        && BoardFieldCodec.TryParseElevatorMaskRelay(key, out var elevRelay)
        && !VisibleRelayIndices.Contains(elevRelay);

    public bool IsSettingEditable(GateSettingRowDto row) =>
        row is not null
        && row.Editable
        && IsSettingVisible(row)
        && !IsRelayKeyLocked(row.Key, LockedRelays)
        && !IsUnavailableElevatorMask(row.Key);

    public bool HasField(string key) => GetField(key) is not null;

    public GateSettingRowDto? GetField(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        foreach (var field in Snapshot(AllFields))
        {
            if (string.Equals(field.Key, key, StringComparison.Ordinal))
            {
                return field;
            }
        }

        return null;
    }

    /// <summary>
    /// Turns Facility Codes off and blanks the codes. If the switch is already off, stored codes are kept,
    /// even when an unsaved edit keeps them visible. Matches the web client.
    /// </summary>
    public void ClearFacilityCodes()
    {
        var wasEnabled = IsControllingSwitchOn("facilityEnabled");
        foreach (var field in Snapshot(AllFields))
        {
            if (!field.Editable || !IsSettingVisible(field) || !string.Equals(field.Group, "Facility Codes", StringComparison.Ordinal))
            {
                continue;
            }

            if (string.Equals(field.Key, "facilityEnabled", StringComparison.Ordinal))
            {
                SetDraftValue(field.Key, "No");
            }
            else if (wasEnabled)
            {
                SetDraftValue(field.Key, string.Empty);
            }
        }
    }

    /// <summary>
    /// Counts the time zones (1-4) of a security level that have a begin or end time. Days or relays without a
    /// schedule do not make a time zone active. Matches the web client.
    /// </summary>
    public int CountActiveSecurityTimeZones(int level)
    {
        var count = 0;
        for (var timeZone = 1; timeZone <= 4; timeZone++)
        {
            var prefix = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"sec{level}tz{timeZone}");
            if (!string.IsNullOrWhiteSpace(GetEffectiveValue($"{prefix}Begin"))
                || !string.IsNullOrWhiteSpace(GetEffectiveValue($"{prefix}End")))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// Clears one security time zone's schedule and its openable relays. Relays the page does not show and
    /// stored floors keep their values.
    /// </summary>
    public void ClearSecurityTimeZone(int level, int timeZone)
    {
        var prefix = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"sec{level}tz{timeZone}");
        SetDraftValue($"{prefix}Begin", string.Empty);
        SetDraftValue($"{prefix}End", string.Empty);
        SetDraftValue($"{prefix}Days", string.Empty);

        var relaysKey = $"{prefix}Relays";
        SetDraftValue(relaysKey, BoardFieldCodec.ClearRelayMaskBits(GetEffectiveValue(relaysKey), OpenableRelays));
    }

    public void FillUsHolidays(int year)
    {
        var holidays = HolidayHelper.GetUsHolidays(year);
        var slotIndex = 0;
        foreach (var field in Snapshot(AllFields))
        {
            if (!field.Editable
                || !string.Equals(field.Group, "Holidays", StringComparison.Ordinal)
                || string.Equals(field.Key, "holidaysForSecurity", StringComparison.Ordinal))
            {
                continue;
            }

            var value = slotIndex < holidays.Count ? holidays[slotIndex].MonthDay : string.Empty;
            SetDraftValue(field.Key, value);
            slotIndex++;
        }
    }

    public void ClearHolidays()
    {
        foreach (var field in Snapshot(AllFields))
        {
            if (!field.Editable
                || !string.Equals(field.Group, "Holidays", StringComparison.Ordinal)
                || string.Equals(field.Key, "holidaysForSecurity", StringComparison.Ordinal))
            {
                continue;
            }

            SetDraftValue(field.Key, string.Empty);
        }
    }

    /// <summary>
    /// Clears every hold-open schedule row and the row selections of openable relays. Relays the page does not
    /// show, such as Tracker expansion relays while Tracker is off, keep their stored selections.
    /// </summary>
    public void ClearHoldOpen()
    {
        const string relayPrefix = "holdOpenRelay";
        foreach (var field in Snapshot(AllFields))
        {
            if (!field.Editable || !string.Equals(field.Group, "Hold Open", StringComparison.Ordinal))
            {
                continue;
            }

            if (field.Key.EndsWith("Begin", StringComparison.Ordinal)
                || field.Key.EndsWith("End", StringComparison.Ordinal)
                || field.Key.EndsWith("Days", StringComparison.Ordinal))
            {
                SetDraftValue(field.Key, string.Empty);
            }
            else if (field.Key.StartsWith(relayPrefix, StringComparison.Ordinal)
                && int.TryParse(
                    field.Key.AsSpan(relayPrefix.Length),
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var relay)
                && OpenableRelays.Contains(relay))
            {
                SetDraftValue(field.Key, "00000000");
            }
        }
    }

    public void ClearElevatorReference()
    {
        for (var i = 1; i <= 8; i++)
        {
            var elevKey = $"elevator{i}Elevators";
            if (GetField(elevKey) is { Editable: true })
            {
                SetDraftValue(elevKey, "00000000");
            }

            var timeKey = $"elevator{i}Time";
            if (GetField(timeKey) is { Editable: true })
            {
                SetDraftValue(timeKey, string.Empty);
            }
        }
    }

    public void ClearRelayElevator()
    {
        foreach (var relay in VisibleRelayIndices)
        {
            var key = $"relay{relay}Elevators";
            if (GetField(key) is { Editable: true })
            {
                SetDraftValue(key, "00000000");
            }
        }
    }

    public (HashSet<string> ClashKeys, List<string> ClashMessages) GetToneClashes()
    {
        var byDigit = new Dictionary<string, List<GateSettingRowDto>>(StringComparer.Ordinal);
        string[] suffixes = ["ToneMomentary", "ToneHold", "ToneRelease", "ToneHold1Hr"];

        foreach (var relay in OpenableRelays)
        {
            foreach (var suffix in suffixes)
            {
                var key = $"relay{relay}{suffix}";
                var field = GetField(key);
                if (field is null)
                {
                    continue;
                }

                var val = GetEffectiveValue(key).Trim();
                if (val.Length == 0)
                {
                    continue;
                }

                if (!byDigit.TryGetValue(val, out var list))
                {
                    list = [];
                    byDigit[val] = list;
                }

                list.Add(field);
            }
        }

        var clashKeys = new HashSet<string>(StringComparer.Ordinal);
        var clashMessages = new List<string>();
        foreach (var (digit, list) in byDigit)
        {
            if (list.Count <= 1)
            {
                continue;
            }

            foreach (var f in list)
            {
                clashKeys.Add(f.Key);
            }

            var labels = string.Join(", ", list.Select(f => f.Name.Replace(" tone open: ", " ", StringComparison.Ordinal)));
            clashMessages.Add($"Digit {digit}: {labels}");
        }

        return (clashKeys, clashMessages);
    }

    // Applies server capabilities and board info; EmptyRestricted with no gatePhone/boardInfo clears stale gate state.
    // Preserves BoardInfo loaded from SettingsReply when called with boardInfo: null for the same gate.
    public void ApplyGateCapabilities(
        GateCapabilities capabilities,
        BoardInfoDto? boardInfo = null,
        IReadOnlyList<int>? openableRelays = null,
        string? gatePhone = null)
    {
        ArgumentNullException.ThrowIfNull(capabilities);

        var isNoGateReset = gatePhone is null
            && boardInfo is null
            && capabilities == GateCapabilities.EmptyRestricted;
        if (isNoGateReset)
        {
            SystemFamily = string.Empty;
            Capabilities = GateCapabilities.EmptyRestricted;
            BoardInfo = null;
            OpenableRelays = [];
            HasLoadedOpenableRelays = false;
            PruneHiddenDrafts();
            RecomputeRelayEntryCodeRangeErrors();
            OnPropertyChanged(nameof(HiddenSectionDormantNotes));
            return;
        }

        var isGatePhoneSwitch = gatePhone is not null
            && !string.Equals(gatePhone, GatePhone, StringComparison.Ordinal)
            && !string.Equals(gatePhone, _loadedGatePhone, StringComparison.Ordinal);
        var nextFamily = !string.IsNullOrWhiteSpace(capabilities.SystemFamily)
            ? SystemFamilies.Normalize(capabilities.SystemFamily)
            : (isGatePhoneSwitch ? string.Empty : SystemFamily);
        var isGateSwitch = isGatePhoneSwitch
            || !string.Equals(nextFamily, SystemFamily, StringComparison.Ordinal);

        SystemFamily = nextFamily;
        Capabilities = capabilities;
        if (boardInfo is not null)
        {
            BoardInfo = boardInfo;
        }
        else if (isGateSwitch)
        {
            BoardInfo = null;
        }

        // The list read with the settings revision wins over the gate's own list, which may be older.
        var relayGate = gatePhone ?? GatePhone;
        var settingsRelays = string.Equals(relayGate, GatePhone, StringComparison.Ordinal)
            ? _activeResources.Settings.Data?.OpenableRelays
            : null;
        if ((settingsRelays ?? openableRelays) is { } relays)
        {
            ApplyOpenableRelays(relayGate, relays);
        }
        else if (isGateSwitch)
        {
            OpenableRelays = [];
            HasLoadedOpenableRelays = false;
        }

        PruneHiddenDrafts();
        RecomputeRelayEntryCodeRangeErrors();
        OnPropertyChanged(nameof(HiddenSectionDormantNotes));
    }

    /// <summary>
    /// Puts back the saved selection for relays that stopped being openable, for example after Tracker is turned off,
    /// so Save cannot write relays the page no longer shows. Edits to relays still shown are kept. Waits while a save
    /// is running, because changing a submitted edit would leave it pending after the save. Uses the saved value each
    /// edit is based on, which stays correct when the reload after a save fails.
    /// </summary>
    private bool RestoreHiddenRelayDrafts()
    {
        if (IsSaving)
        {
            return false;
        }

        var changed = false;
        foreach (var (key, relays) in _hiddenRelayEdits)
        {
            // A relay that now commands a Tracker is no longer openable, but its elevators stay shown and editable.
            if (!_draftValues.TryGetEntry(key, out var entry)
                || (BoardFieldCodec.TryParseElevatorMaskRelay(key, out var relay) && VisibleRelayIndices.Contains(relay)))
            {
                continue;
            }

            var restored = BoardFieldCodec.RestoreRelays(key, entry.Value, entry.StartSaved, relays);
            if (!string.Equals(restored, entry.Value, StringComparison.Ordinal))
            {
                _draftValues.SetEdit(key, restored, entry.StartSaved);
                changed = true;
            }
        }

        _hiddenRelayEdits.Clear();
        return changed;
    }

    private void PruneHiddenDrafts()
    {
        var removed = RestoreHiddenRelayDrafts();
        foreach (var key in _draftValues.Keys.ToArray())
        {
            var field = GetField(key);
            if ((field is not null && !IsSettingVisible(field))
                || IsRelayKeyLocked(key, LockedRelays)
                || IsUnavailableElevatorMask(key))
            {
                _draftValues.Remove(key);
                removed = true;
            }
        }

        if (removed)
        {
            PendingDraftCount = _draftValues.Count;
            DroppedEditsNotice = NoLongerEditableNotice;
            OnPropertyChanged(nameof(DraftValues));
            NotifyDraftProjectionChanged();
        }
    }


    public async Task SaveRelayLabelsAsync(Dictionary<string, string> relayLabels, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(relayLabels);
        if (IsSaving || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        if (IsSeries1812)
        {
            var currentSaved = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var relay = 0; relay < MaxRelays; relay++)
            {
                currentSaved[relay.ToString(System.Globalization.CultureInfo.InvariantCulture)] = GetSavedRelayLabel(relay);
            }

            var patch = Series1812Helper.ChangedRelayNameSettings(currentSaved, relayLabels, MaxRelays);
            if (patch.Count == 0)
            {
                return;
            }

            IsSaving = true;
            ErrorMessage = null;
            DroppedEditsNotice = null;
            BannerMessage = null;

            var session1812 = _editSession;
            var submitted1812 = _relayNameDrafts.BeginSubmit();
            try
            {
                if (await SubmitSettingsAsync(
                    new Dictionary<string, string>(patch),
                    () => _relayNameDrafts.AcknowledgeSubmitted(submitted1812),
                    ct) is not { } save)
                {
                    return;
                }

                if (!save.Succeeded)
                {
                    _relayNameDrafts.EndSubmitFailed();
                    ErrorMessage = save.ErrorMessage;
                    return;
                }

                WorkingCopyChanged?.Invoke(this, EventArgs.Empty);
                BannerMessage = "Relay names saved.";
            }
            catch (Exception ex)
            {
                if (session1812 == _editSession)
                {
                    _relayNameDrafts.EndSubmitFailed();
                    ErrorMessage = ex.Message;
                }
            }
            finally
            {
                if (session1812 == _editSession)
                {
                    IsSaving = false;
                }
            }

            return;
        }

        IsSaving = true;
        ErrorMessage = null;
        DroppedEditsNotice = null;
        BannerMessage = null;
        var session = _editSession;

        try
        {
            var cleaned = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (k, v) in relayLabels)
            {
                var trimmed = (v ?? string.Empty).Trim();
                if (trimmed != (Prefs?.RelayLabels.GetValueOrDefault(k)?.Trim() ?? string.Empty))
                {
                    cleaned[k] = trimmed;
                }
            }

            if (Prefs is { } prefs)
            {
                foreach (var (key, value) in prefs.RelayLabels)
                {
                    if (!string.IsNullOrWhiteSpace(value) && !relayLabels.ContainsKey(key))
                    {
                        cleaned[key] = string.Empty;
                    }
                }
            }

            if (cleaned.Count == 0)
            {
                return;
            }

            var submitted = _relayNameDrafts.BeginSubmit();
            var save = await _activeResources.SavePrefsAsync(
                new GatePrefsUpdate { RelayLabels = cleaned },
                _displayedPrefsRevision,
                submitted,
                ct);
            if (session != _editSession)
            {
                return;
            }

            if (save.Succeeded && Prefs is not null)
            {
                BannerMessage = "Relay names saved.";
            }
            else
            {
                _relayNameDrafts.EndSubmitFailed(relay =>
                {
                    var k = relay.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    return Prefs?.RelayLabels.TryGetValue(k, out var s) == true ? s : string.Empty;
                });
                ErrorMessage = save.ErrorMessage;
            }
        }
        catch (Exception ex)
        {
            if (session == _editSession)
            {
                _relayNameDrafts.EndSubmitFailed();
                ErrorMessage = ex.Message;
            }
        }
        finally
        {
            if (session == _editSession)
            {
                IsSaving = false;
            }
        }
    }

    public void SetDraftValue(string key, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        value ??= string.Empty;

        var original = GetField(key);
        if (original is not null && !IsSettingEditable(original))
        {
            OnPropertyChanged(nameof(DraftValues));
            NotifyDraftProjectionChanged();
            return;
        }

        if (original is { Secret: true }
            && (SettingValue1812.IsMaskedSecret(value) || string.IsNullOrWhiteSpace(value)))
        {
            _draftValues.Remove(key);
            PendingDraftCount = _draftValues.Count;
            RecomputeRelayEntryCodeRangeErrors();
            OnPropertyChanged(nameof(DraftValues));
            return;
        }

        // Stored APB relays that are not openable can still be unticked, so a choice made after hiding must stay.
        if (key is "apbRelaysIn" or "apbRelaysOut" && _hiddenRelayEdits.TryGetValue(key, out var hiddenRelays))
        {
            var chosen = BoardFieldCodec.ParseRelayList(GetEffectiveValue(key));
            chosen.SymmetricExceptWith(BoardFieldCodec.ParseRelayList(value));
            hiddenRelays.ExceptWith(chosen);
        }

        _draftValues.SetEdit(key, value, original?.Value ?? string.Empty);

        PendingDraftCount = _draftValues.Count;
        RecomputeRelayEntryCodeRangeErrors();
        OnPropertyChanged(nameof(DraftValues));
    }

    private void RecomputeRelayEntryCodeRangeErrors()
    {
        var touched = new HashSet<int>();
        for (var relay = 0; relay <= 2; relay++)
        {
            if (_draftValues.TryGetEdit($"relay{relay}EntryCodeRangeFrom", out _)
                || _draftValues.TryGetEdit($"relay{relay}EntryCodeRangeTo", out _))
            {
                touched.Add(relay);
            }
        }

        if (touched.Count == 0)
        {
            RelayEntryCodeRangeErrors = new Dictionary<int, string>();
            HasRelayEntryCodeRangeErrors = false;
            return;
        }

        var visible = Capabilities.SupportsRelay0
            ? new HashSet<int> { 0, 1, 2 }
            : new HashSet<int> { 1, 2 };
        var effective = new Dictionary<string, string>(6, StringComparer.Ordinal);
        for (var relay = 0; relay <= 2; relay++)
        {
            var fromKey = $"relay{relay}EntryCodeRangeFrom";
            var toKey = $"relay{relay}EntryCodeRangeTo";
            effective[fromKey] = GetEffectiveValue(fromKey);
            effective[toKey] = GetEffectiveValue(toKey);
        }

        var errors = BoardFieldCodec.ValidateRelayEntryCodeRanges(effective, touched, visible);
        RelayEntryCodeRangeErrors = errors;
        HasRelayEntryCodeRangeErrors = errors.Count > 0;
    }

    // Returns the first schema validation error across pending drafts, or null when valid.
    public string? GetFirstDraftValidationError()
    {
        var fields = Snapshot(AllFields);
        var maxRelays = MaxRelays;
        var filtered = SettingValue1812.StripMaskedSecretEdits(fields, _draftValues.SnapshotValues());
        foreach (var (key, value) in filtered)
        {
            var field = fields.FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.Ordinal));
            var error = SettingValue1812.ValidateSettingValue(field, value, maxRelays);
            if (error is not null)
            {
                var label = string.IsNullOrWhiteSpace(field?.Name) ? key : field.Name;
                return $"{label}: {error}";
            }
        }

        return null;
    }

    public string GetEffectiveValue(string key)
    {
        if (_draftValues.TryGetEdit(key, out var draft))
        {
            return draft;
        }

        var field = GetField(key);
        return field?.Value ?? string.Empty;
    }

    [RelayCommand]
    public void DiscardDrafts()
    {
        _draftValues.Clear();
        PendingDraftCount = 0;
        RecomputeRelayEntryCodeRangeErrors();
        ErrorMessage = null;
        DroppedEditsNotice = null;
        OnPropertyChanged(nameof(DraftValues));
        NotifyDraftProjectionChanged();
    }

    [RelayCommand]
    public async Task<SettingsSaveReply?> SaveDraftsAsync(CancellationToken ct = default)
    {
        if (IsSaving || string.IsNullOrWhiteSpace(GatePhone) || _draftValues.Count == 0)
        {
            return null;
        }

        if (!_activeResources.Settings.HasBaseline)
        {
            ErrorMessage = "Reload board settings before saving.";
            return null;
        }

        DroppedEditsNotice = null;
        PruneHiddenDrafts();
        var submitted = _draftValues.BeginSubmit();
        var fields = Snapshot(AllFields);
        var changes = SettingValue1812.StripMaskedSecretEdits(fields, submitted);
        foreach (var field in fields)
        {
            if (!IsSettingEditable(field))
            {
                changes.Remove(field.Key);
            }
        }

        if (changes.Count == 0)
        {
            _draftValues.Clear();
            PendingDraftCount = 0;
            RecomputeRelayEntryCodeRangeErrors();
            OnPropertyChanged(nameof(DraftValues));
            NotifyDraftProjectionChanged();
            return null;
        }

        RecomputeRelayEntryCodeRangeErrors();
        if (HasRelayEntryCodeRangeErrors)
        {
            _draftValues.EndSubmitFailed();
            ErrorMessage = RelayEntryCodeRangeErrors.Values.First();
            BannerMessage = null;
            return null;
        }

        var validationError = GetFirstDraftValidationError();
        if (validationError is not null)
        {
            _draftValues.EndSubmitFailed();
            ErrorMessage = validationError;
            BannerMessage = null;
            return null;
        }

        IsSaving = true;
        ErrorMessage = null;
        BannerMessage = null;
        var session = _editSession;

        try
        {
            if (await SubmitSettingsAsync(
                changes,
                () => _draftValues.AcknowledgeSubmitted(submitted),
                ct) is not { } save)
            {
                return null;
            }

            if (!save.Succeeded || save.Reply is not { } reply)
            {
                _draftValues.EndSubmitFailed();
                ErrorMessage = save.ErrorMessage;
                return null;
            }

            BannerMessage = $"Saved changes to {reply.ChangedBlocks.Count} block(s) in working copy.";
            WorkingCopyChanged?.Invoke(this, EventArgs.Empty);
            return reply;
        }
        catch (Exception ex)
        {
            if (session == _editSession)
            {
                _draftValues.EndSubmitFailed();
                ErrorMessage = ex.Message;
            }

            return null;
        }
        finally
        {
            if (session == _editSession)
            {
                IsSaving = false;
            }
        }
    }

    private void RebuildVisibleFields()
    {
        var group = SelectedGroup;
        var filtered = Snapshot(AllFields)
            .Where(field => string.IsNullOrWhiteSpace(group)
                || string.Equals(field.Group, group, StringComparison.Ordinal))
            .ToList();
        ViewModelSyncHelper.SafeReplace(_syncLock, VisibleFields, filtered);
    }

}
