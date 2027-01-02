using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Doorking.Core.Auth;
using Doorking.Core.Bridge;
using Doorking.Core.Domain;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.Network;
using static Doorking.Core.ViewModels.ViewModelApiHelper;

namespace Doorking.Core.ViewModels;

public sealed class GateBrandingChangedEventArgs : EventArgs
{
    public GateBrandingChangedEventArgs(
        string gatePhone,
        string? logoUrl,
        string logoMode,
        string? logoSlug,
        string? logoDarkUrl = null,
        string? bannerUrl = null,
        string? bannerDarkUrl = null)
    {
        GatePhone = gatePhone ?? string.Empty;
        LogoUrl = logoUrl;
        LogoDarkUrl = logoDarkUrl;
        BannerUrl = bannerUrl;
        BannerDarkUrl = bannerDarkUrl;
        LogoMode = string.IsNullOrWhiteSpace(logoMode) ? "with_name" : logoMode;
        LogoSlug = logoSlug;
    }

    public string GatePhone { get; }
    public string? LogoUrl { get; }
    public string? LogoDarkUrl { get; }
    public string? BannerUrl { get; }
    public string? BannerDarkUrl { get; }
    public string LogoMode { get; }
    public string? LogoSlug { get; }
}

public enum SaveGateLoginResult
{
    Committed,
    Checking,
    Failed,
}

public sealed partial class SystemSettingsViewModel : ObservableObject
{
    public const int MaxDeviceAssociations = 10;
    public const int MaxExtraAlertRecipients = 10;
    public const int MinRepeatedDeniedThreshold = 2;
    public const int MaxRepeatedDeniedThreshold = 20;
    public const int MinRepeatedDeniedWindowMinutes = 1;
    public const int MaxRepeatedDeniedWindowMinutes = 120;
    public const int MaxLogoBytes = BrandSlots.MaxIconBytes;
    public const int MaxBannerBytes = BrandSlots.MaxBannerBytes;

    private static readonly HashSet<string> AllowedLogoContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png",
        "image/jpeg",
        "image/webp",
    };

    private readonly DoorkingApiClient _api;
    private readonly BridgeAdminLockRegistry _bridgeLocks;
    private readonly AppShellViewModel? _shell;
    private readonly SynchronizationContext? _bridgeUiContext = SynchronizationContext.Current;
    private readonly object _syncLock = new();
    private readonly LoadCancellationScope _loadScope = new();
    private string? _loadedGatePhone;
    private (string? ServerUrl, string? Token) _loadedSession;
    private bool _suppressEmailPortAutoAdjust;
    private GateInfoDto? _activeGate;

    private readonly GateResourceRegistry _resources;
    private GateResources _activeResources;
    private Action<ResourceSnapshot<CameraResourceData>>? _camerasBaselineHandler;
    private Action<ResourceSnapshot<GateEmailSettingsReply>>? _gateEmailBaselineHandler;

    public GateResources Resources => _activeResources;
    public VersionedResource<GatePrefsDto> PrefsResource => _activeResources.Prefs;
    public VersionedResource<GateLoginDto> LoginResource => _activeResources.Login;

    public string? PrefsLoadError => _activeResources.Prefs.LoadError;
    public bool HasPrefsLoadError => !string.IsNullOrWhiteSpace(_activeResources.Prefs.LoadError);

    /// <summary>Per-field drafts for Alert rules and email-keyed extra recipients.</summary>
    public KeyedDraftMap<string, string> AlertsDraft { get; } =
        new(StringComparer.Ordinal, StringComparer.Ordinal);

    /// <summary>Per-field drafts for Resident Portal preferences.</summary>
    public KeyedDraftMap<string, string> PortalDraft { get; } =
        new(StringComparer.Ordinal, StringComparer.Ordinal);

    public SystemSettingsViewModel(
        DoorkingApiClient api,
        BridgeAdminLockRegistry bridgeLocks,
        AppShellViewModel? shell = null,
        GateResourceRegistry? resources = null)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _bridgeLocks = bridgeLocks;
        _shell = shell;
        _resources = resources ?? new GateResourceRegistry(api);
        _activeResources = _resources.ForGate(string.Empty);
        LoginDraft.Changed += () =>
        {
            Interlocked.Increment(ref _loginDraftVersion);
            OnPropertyChanged(nameof(LoginDraftVersion));
        };
        PortalDraft.Changed += () =>
        {
            Interlocked.Increment(ref _portalDraftVersion);
            OnPropertyChanged(nameof(PortalDraftVersion));
            OnPropertyChanged(nameof(PortalAllowSocialLogin));
        };
        AlertsDraft.Changed += () =>
        {
            Interlocked.Increment(ref _alertsDraftVersion);
            OnPropertyChanged(nameof(AlertsDraftVersion));
            OnPropertyChanged(nameof(RepeatedDeniedEnabled));
            OnPropertyChanged(nameof(RepeatedDeniedThreshold));
            OnPropertyChanged(nameof(RepeatedDeniedWindowMinutes));
        };
        GateConfigDraft.Changed += () =>
        {
            Interlocked.Increment(ref _gateConfigDraftVersion);
            OnPropertyChanged(nameof(GateConfigDraftVersion));
        };
        AttachResourceEvents();
        GatePhone = string.Empty;
    }

    private int _loginDraftVersion;
    private int _portalDraftVersion;
    private int _alertsDraftVersion;
    private int _gateConfigDraftVersion;

    /// <summary>Bumped whenever <see cref="LoginDraft"/> effective values change.</summary>
    public int LoginDraftVersion => Volatile.Read(ref _loginDraftVersion);

    /// <summary>Bumped whenever <see cref="PortalDraft"/> effective values change.</summary>
    public int PortalDraftVersion => Volatile.Read(ref _portalDraftVersion);

    /// <summary>Bumped whenever <see cref="AlertsDraft"/> effective values change.</summary>
    public int AlertsDraftVersion => Volatile.Read(ref _alertsDraftVersion);

    /// <summary>Bumped whenever <see cref="GateConfigDraft"/> effective values change.</summary>
    public int GateConfigDraftVersion => Volatile.Read(ref _gateConfigDraftVersion);

    private readonly SynchronizationContext? _syncContext = SynchronizationContext.Current;
    private bool _resourcesAttached;
    private string? _displayedPrefsRevision;
    private string? _displayedLoginRevision;
    private GateEmailSettingsReply? _displayedGateEmail;
    private (Guid Id, GateLoginUpdateRequest Request)? _pendingLoginSubmission;

    /// <summary>Subscribes to the shared gate resource registry and reconciles drafts against the current snapshots.</summary>
    public void AttachResourceEvents()
    {
        _resources.Cleared -= OnResourcesCleared;
        _resources.Cleared += OnResourcesCleared;
        _resourcesAttached = true;
        var next = _resources.ForGate(GatePhone);
        if (ReferenceEquals(_activeResources, next))
        {
            AttachResources(next);
        }
        else
        {
            // The registry was cleared while detached.
            ApplyResourcesCleared();
        }

        if (_activeResources.Prefs.Snapshot is { } currentPrefs)
        {
            ApplyPrefsSnapshot(currentPrefs);
        }

        if (_activeResources.Login.Snapshot is { } currentLogin)
        {
            ApplyLoginSnapshot(currentLogin);
        }

        if (_activeResources.Cameras.Snapshot is { } currentCameras)
        {
            ApplyCamerasSnapshot(currentCameras);
        }
        else
        {
            NotifyCamerasStatusChanged();
        }

        if (_activeResources.GateEmail.Snapshot is { } currentEmail)
        {
            ApplyGateEmailSnapshot(currentEmail);
        }
        else
        {
            NotifyGateEmailStatusChanged();
        }
    }

    /// <summary>Unsubscribes from the shared gate resource registry and active gate resources so a closed page can be collected.</summary>
    public void DetachResourceEvents()
    {
        _resourcesAttached = false;
        _resources.Cleared -= OnResourcesCleared;
        _activeResources.Prefs.BaselineChanged -= OnPrefsBaselineChanged;
        _activeResources.Login.BaselineChanged -= OnLoginBaselineChanged;
        DetachCameraAndEmailHandlers();
    }

    private void DetachCameraAndEmailHandlers()
    {
        if (_camerasBaselineHandler is not null)
        {
            _activeResources.Cameras.BaselineChanged -= _camerasBaselineHandler;
            _camerasBaselineHandler = null;
        }

        if (_gateEmailBaselineHandler is not null)
        {
            _activeResources.GateEmail.BaselineChanged -= _gateEmailBaselineHandler;
            _gateEmailBaselineHandler = null;
        }
    }

    private void OnResourcesCleared(object? sender, EventArgs e) =>
        ViewModelSyncHelper.PostToContext(_syncContext, ApplyResourcesCleared);

    private void ApplyResourcesCleared()
    {
        _loadScope.CancelActive();
        IsLoading = false;
        _loadedGatePhone = null;
        _loadedSession = default;
        _displayedPrefsRevision = null;
        _displayedLoginRevision = null;
        ClearDkCloudDiscovery();
        ResetSelectedConnTypeCapabilities();
        LoginDraft.Reset(null);
        GateConfigDraft.Clear();
        PortalDraft.Clear();
        AlertsDraft.Clear();
        DeviceAssociationRows.Clear();
        AlertRecipientRows.Clear();
        ClearBridgeClaimAssignSilently();
        PortalDroppedEditsNotice = null;
        AlertsDroppedEditsNotice = null;
        DeviceAssociationDroppedEditsNotice = null;
        LoginDroppedEditsNotice = null;
        AttachResources(_resources.ForGate(GatePhone));
        GateLogin = null;
        Prefs = null;
        Cameras = null;
        LastCameraTest = null;
        ResetGateEmailLocalState();
        OnPropertyChanged(nameof(LoginBaselineError));
        OnPropertyChanged(nameof(PrefsLoadError));
        OnPropertyChanged(nameof(HasPrefsLoadError));
        OnPropertyChanged(nameof(HasPrefsBaseline));
        NotifyCamerasStatusChanged();
        NotifyGateEmailStatusChanged();
        NotifyRowVersionsChanged();
    }

    private void AttachResources(GateResources next)
    {
        _activeResources.Prefs.BaselineChanged -= OnPrefsBaselineChanged;
        _activeResources.Login.BaselineChanged -= OnLoginBaselineChanged;
        DetachCameraAndEmailHandlers();
        _activeResources = next;
        if (_resourcesAttached)
        {
            _activeResources.Prefs.BaselineChanged += OnPrefsBaselineChanged;
            _activeResources.Login.BaselineChanged += OnLoginBaselineChanged;
            _camerasBaselineHandler = snapshot =>
                ViewModelSyncHelper.PostToContext(_syncContext, () =>
                {
                    if (ReferenceEquals(_activeResources, next))
                    {
                        ApplyCamerasSnapshot(snapshot);
                    }
                });
            _gateEmailBaselineHandler = snapshot =>
                ViewModelSyncHelper.PostToContext(_syncContext, () =>
                {
                    if (ReferenceEquals(_activeResources, next))
                    {
                        ApplyGateEmailSnapshot(snapshot);
                    }
                });
            _activeResources.Cameras.BaselineChanged += _camerasBaselineHandler;
            _activeResources.GateEmail.BaselineChanged += _gateEmailBaselineHandler;
        }
    }

    private void OnPrefsBaselineChanged(ResourceSnapshot<GatePrefsDto> snapshot) =>
        ViewModelSyncHelper.PostToContext(_syncContext, () => ApplyPrefsSnapshot(snapshot));

    private void ApplyPrefsSnapshot(ResourceSnapshot<GatePrefsDto> snapshot)
    {
        var prefs = snapshot.Data;
        var dropped = 0;

        if (snapshot.Origin == ResourceChangeOrigin.Save && snapshot.SubmittedTag is Dictionary<string, string> submittedGateConfig)
        {
            GateConfigDraft.AcknowledgeSubmitted(submittedGateConfig, (k, v) => k == "siteName" ? v.Trim() : v);
        }
        else if (snapshot.Origin == ResourceChangeOrigin.Save && snapshot.SubmittedTag is PortalSubmittedTag portalTag)
        {
            PortalDraft.AcknowledgeSubmitted(portalTag.Fields);
        }
        else if (snapshot.Origin == ResourceChangeOrigin.Save && snapshot.SubmittedTag is AlertsSubmittedTag alertsTag)
        {
            AlertsDraft.AcknowledgeSubmitted(alertsTag.Fields);
        }
        var ownDeviceTag = snapshot.Origin == ResourceChangeOrigin.Save
            && snapshot.SubmittedTag is DeviceAssocRowsSubmittedTag deviceTag
            && _pendingDeviceAssocSubmissionId == deviceTag.SubmissionId
                ? deviceTag
                : null;
        if (ownDeviceTag is not null)
        {
            _pendingDeviceAssocSubmissionId = null;
        }
        var ownAlertsTag = snapshot.Origin == ResourceChangeOrigin.Save
            ? snapshot.SubmittedTag as AlertsSubmittedTag
            : null;

        var droppedGateConfig = ReconcileGateConfigDraft(prefs);
        var droppedPortal = ReconcilePortalDraft(prefs);
        var droppedAlerts = ReconcileAlertsDraft(prefs) + ReconcileAlertRecipientRows(prefs, ownAlertsTag);
        var droppedDeviceAssoc = ReconcileDeviceAssociationRows(prefs, ownDeviceTag);
        dropped = droppedGateConfig + droppedPortal + droppedAlerts + droppedDeviceAssoc;

        _displayedPrefsRevision = snapshot.Revision;
        Prefs = prefs;
        OnPropertyChanged(nameof(HasPrefsBaseline));
        NotifyRowVersionsChanged();
        const string droppedSettingsMsg = "Some unsaved settings edits were cleared because another change was saved.";
        if (droppedPortal > 0)
        {
            PortalDroppedEditsNotice = droppedSettingsMsg;
        }

        if (droppedAlerts > 0)
        {
            AlertsDroppedEditsNotice = droppedSettingsMsg;
        }

        if (droppedDeviceAssoc > 0)
        {
            DeviceAssociationDroppedEditsNotice = droppedSettingsMsg;
        }

        if (dropped > 0)
        {
            WarningMessage = droppedSettingsMsg;
        }

        OnPropertyChanged(nameof(PrefsLoadError));
        OnPropertyChanged(nameof(HasPrefsLoadError));
    }

    private sealed record PortalSubmittedTag(Dictionary<string, string> Fields);
    /// <summary>Single authoritative editable rows for Device Association.</summary>
    public ObservableCollection<DeviceAssociationRow> DeviceAssociationRows { get; } = [];

    /// <summary>Single authoritative editable rows for Alert Extra Recipients.</summary>
    public ObservableCollection<AlertRecipientRow> AlertRecipientRows { get; } = [];

    /// <summary>Monotonic counter raised whenever <see cref="AlertRecipientRows"/> or <see cref="DeviceAssociationRows"/> changes.</summary>
    public int AlertRecipientRowsVersion { get; private set; }
    public int DeviceAssociationRowsVersion { get; private set; }

    /// <summary>Displayed login snapshot revision for callers capturing choice bases.</summary>
    public string? DisplayedLoginRevision => _displayedLoginRevision;

    /// <summary>Displayed preferences snapshot revision for callers capturing choice bases.</summary>
    public string? DisplayedPrefsRevision => _displayedPrefsRevision;

    /// <summary>True when preferences have a loaded baseline revision allowing saves.</summary>
    public bool HasPrefsBaseline => _activeResources.Prefs.HasBaseline;

    /// <summary>Combined state of the page-level "Assign to this gate" checkbox and its captured login revision.</summary>
    public sealed record BridgeClaimAssignChoice(bool Enabled, string? BasedOnRevision);

    private BridgeClaimAssignChoice _bridgeClaimAssign = new(false, null);
    private Guid? _pendingClaimAssignSubmissionId;

    public bool IsBridgeClaimAssignChecked => _bridgeClaimAssign.Enabled;
    public string? BridgeClaimAssignBasedOn => _bridgeClaimAssign.BasedOnRevision;
    public string? BridgeClaimAssignNotice { get; private set; }

    public void SetBridgeClaimAssign(bool enabled)
    {
        _bridgeClaimAssign = enabled
            ? new BridgeClaimAssignChoice(true, _displayedLoginRevision)
            : new BridgeClaimAssignChoice(false, null);
        if (!enabled)
        {
            BridgeClaimAssignNotice = null;
        }

        OnPropertyChanged(nameof(IsBridgeClaimAssignChecked));
        OnPropertyChanged(nameof(BridgeClaimAssignBasedOn));
        OnPropertyChanged(nameof(BridgeClaimAssignNotice));
    }

    public void DismissBridgeClaimAssignNotice()
    {
        BridgeClaimAssignNotice = null;
        OnPropertyChanged(nameof(BridgeClaimAssignNotice));
    }

    private void ClearBridgeClaimAssignSilently()
    {
        _bridgeClaimAssign = new BridgeClaimAssignChoice(false, null);
        BridgeClaimAssignNotice = null;
        OnPropertyChanged(nameof(IsBridgeClaimAssignChecked));
        OnPropertyChanged(nameof(BridgeClaimAssignBasedOn));
        OnPropertyChanged(nameof(BridgeClaimAssignNotice));
    }
    private sealed record DeviceAssocRowSubmission(Guid RowId, DeviceRangeDto? SubmittedDto, bool WasRemoved);
    private sealed record DeviceAssocRowsSubmittedTag(Guid SubmissionId, List<DeviceAssocRowSubmission> Rows);
    private Guid? _pendingDeviceAssocSubmissionId;
    private sealed record AlertRecipientRowSubmission(Guid RowId, AlertExtraRecipient? SubmittedDto, bool WasRemoved);
    private sealed record AlertsSubmittedTag(Dictionary<string, string> Fields, List<AlertRecipientRowSubmission>? Recipients = null);

    private bool IsGateConfigFieldEditable(string key) =>
        key != "antiPassBack" || !HasLoadedCapabilities || Capabilities.SupportsApb;

    private int ReconcileGateConfigDraft(GatePrefsDto prefs) =>
        GateConfigDraft.ReconcileWithSaved(
            key => GetSavedGateConfigField(key, prefs.GateConfig),
            IsGateConfigFieldEditable,
            normalize: (k, v) => k == "siteName" ? v.Trim() : v);

    private string DefaultBuzzRelaysCsv
    {
        get
        {
            if (!HasLoadedOpenableRelays)
            {
                return string.Empty;
            }

            var maxRelays = MaxRelays > 0 ? MaxRelays : int.MaxValue;
            var first = OpenableRelays.Where(r => r < maxRelays).Order().FirstOrDefault(-1);
            return first >= 0
                ? first.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : string.Empty;
        }
    }

    private string GetSavedPortalField(string key, ResidentPortalPrefsDto? portal) => key switch
    {
        "enabled" => (portal?.Enabled ?? false).ToString(),
        "buzzEnabled" => (portal?.BuzzEnabled ?? false).ToString(),
        "buzzRelays" => portal?.BuzzRelays is { } relays
            ? string.Join(',', relays.Order())
            : DefaultBuzzRelaysCsv,
        "pulseSeconds" => (portal?.PulseSeconds ?? 4).ToString(System.Globalization.CultureInfo.InvariantCulture),
        "maxRerollsPerDay" => (portal?.MaxRerollsPerDay ?? 2).ToString(System.Globalization.CultureInfo.InvariantCulture),
        "autoSendReroll" => (portal?.AutoSendReroll ?? false).ToString(),
        "autoSendVisibility" => (portal?.AutoSendVisibility ?? false).ToString(),
        "showSnapshots" => (portal?.ShowSnapshots ?? false).ToString(),
        "allowRequests" => (portal?.AllowRequests ?? true).ToString(),
        "requirePasskeyForBuzz" => (portal?.RequirePasskeyForBuzz ?? false).ToString(),
        "allowSocialLogin" => (portal?.AllowSocialLogin ?? true).ToString(),
        _ => string.Empty,
    };

    public string? PortalDroppedEditsNotice
    {
        get => _portalDroppedEditsNotice;
        private set => SetProperty(ref _portalDroppedEditsNotice, value);
    }

    public string? AlertsDroppedEditsNotice
    {
        get => _alertsDroppedEditsNotice;
        private set => SetProperty(ref _alertsDroppedEditsNotice, value);
    }

    public string? DeviceAssociationDroppedEditsNotice
    {
        get => _deviceAssociationDroppedEditsNotice;
        private set => SetProperty(ref _deviceAssociationDroppedEditsNotice, value);
    }

    public string? LoginDroppedEditsNotice
    {
        get => _loginDroppedEditsNotice;
        private set => SetProperty(ref _loginDroppedEditsNotice, value);
    }

    private string? _portalDroppedEditsNotice;
    private string? _alertsDroppedEditsNotice;
    private string? _deviceAssociationDroppedEditsNotice;
    private string? _loginDroppedEditsNotice;

    public void DismissPortalDroppedEditsNotice() => PortalDroppedEditsNotice = null;
    public void DismissAlertsDroppedEditsNotice() => AlertsDroppedEditsNotice = null;
    public void DismissDeviceAssociationDroppedEditsNotice() => DeviceAssociationDroppedEditsNotice = null;
    public void DismissLoginDroppedEditsNotice() => LoginDroppedEditsNotice = null;

    public string GetEffectivePortalField(string key) =>
        PortalDraft.TryGetEdit(key, out var draft)
            ? draft
            : GetSavedPortalField(key, Prefs?.ResidentPortal);

    public bool GetEffectivePortalBool(string key) =>
        bool.TryParse(GetEffectivePortalField(key), out var parsed) && parsed;

    public int GetEffectivePortalInt(string key, int fallback) =>
        int.TryParse(GetEffectivePortalField(key), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : fallback;

    private HashSet<int> IntersectWithOpenableIfUnstored(HashSet<int> relays)
    {
        if (Prefs?.ResidentPortal?.BuzzRelays is not null || !HasLoadedOpenableRelays)
        {
            return relays;
        }

        var maxRelays = MaxRelays > 0 ? MaxRelays : int.MaxValue;
        relays.RemoveWhere(r => !OpenableRelays.Contains(r) || r >= maxRelays);
        return relays;
    }

    public HashSet<int> GetEffectivePortalBuzzRelays()
    {
        var raw = GetEffectivePortalField("buzzRelays");
        var set = new HashSet<int>();
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(part, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var relay))
            {
                set.Add(relay);
            }
        }

        return IntersectWithOpenableIfUnstored(set);
    }

    private bool IsPortalFieldEditable(string key)
    {
        if (key == "enabled")
        {
            return true;
        }

        var portal = Prefs?.ResidentPortal;
        var enabled = PortalDraft.TryGetEdit("enabled", out var enDraft)
            ? bool.TryParse(enDraft, out var enParsed) && enParsed
            : portal?.Enabled == true;
        if (!enabled)
        {
            return false;
        }

        if (key is "buzzEnabled" or "buzzRelays" or "pulseSeconds" or "requirePasskeyForBuzz"
            && !HasLoadedOpenableRelays)
        {
            return false;
        }

        if (key is "buzzRelays" or "pulseSeconds" or "requirePasskeyForBuzz")
        {
            return PortalDraft.TryGetEdit("buzzEnabled", out var bzDraft)
                ? bool.TryParse(bzDraft, out var bzParsed) && bzParsed
                : portal?.BuzzEnabled == true;
        }

        if (!HasLoadedCapabilities)
        {
            return true;
        }

        if (key == "autoSendReroll")
        {
            return SupportsServerInitiated;
        }

        if (key == "autoSendVisibility")
        {
            return SupportsServerInitiated && SupportsHiddenDirectory;
        }

        return true;
    }

    private static readonly HashSet<string> BuzzRelaysKeySet = new(StringComparer.Ordinal) { "buzzRelays" };

    public void SetPortalField(string key, string value)
    {
        if (!IsPortalFieldEditable(key))
        {
            return;
        }

        var keepWhenEqual = key == "buzzRelays" && Prefs?.ResidentPortal?.BuzzRelays is null;
        PortalDraft.SetEdit(key, value ?? string.Empty, GetSavedPortalField(key, Prefs?.ResidentPortal), keepWhenEqual);
    }

    private int ReconcilePortalDraft(GatePrefsDto prefs)
    {
        var preserve = prefs.ResidentPortal?.BuzzRelays is null ? BuzzRelaysKeySet : null;
        return PortalDraft.ReconcileWithSaved(
            key => GetSavedPortalField(key, prefs.ResidentPortal),
            preserveKeys: preserve);
    }

    /// <summary>Saves only edited, currently editable Resident Portal fields.</summary>
    public async Task SavePortalEditsAsync(CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        var submitted = PortalDraft.BeginSubmit(IsPortalFieldEditable);
        var resultingEnabled = GetEffectivePortalBool("enabled");
        var resultingBuzz = GetEffectivePortalBool("buzzEnabled");
        var mustPersistBuzzRelays = Prefs?.ResidentPortal?.BuzzRelays is null
            && resultingEnabled
            && resultingBuzz
            && HasLoadedOpenableRelays;
        if (submitted.Count == 0 && !mustPersistBuzzRelays)
        {
            return;
        }

        List<int>? buzzRelaysPatch = null;
        if (submitted.TryGetValue("buzzRelays", out var br))
        {
            var parsed = new HashSet<int>(
                br.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(s => int.Parse(s, System.Globalization.CultureInfo.InvariantCulture)));
            buzzRelaysPatch = IntersectWithOpenableIfUnstored(parsed)
                .Order()
                .ToList();
        }
        else if (mustPersistBuzzRelays)
        {
            buzzRelaysPatch = GetEffectivePortalBuzzRelays()
                .Order()
                .ToList();
        }

        var patch = new ResidentPortalPrefsUpdate
        {
            Enabled = submitted.TryGetValue("enabled", out var en) ? bool.Parse(en) : null,
            BuzzEnabled = submitted.TryGetValue("buzzEnabled", out var bz) ? bool.Parse(bz) : null,
            BuzzRelays = buzzRelaysPatch,
            PulseSeconds = submitted.TryGetValue("pulseSeconds", out var ps) ? int.Parse(ps, System.Globalization.CultureInfo.InvariantCulture) : null,
            MaxRerollsPerDay = submitted.TryGetValue("maxRerollsPerDay", out var mr) ? int.Parse(mr, System.Globalization.CultureInfo.InvariantCulture) : null,
            AutoSendReroll = submitted.TryGetValue("autoSendReroll", out var asr) ? bool.Parse(asr) : null,
            AutoSendVisibility = submitted.TryGetValue("autoSendVisibility", out var asv) ? bool.Parse(asv) : null,
            ShowSnapshots = submitted.TryGetValue("showSnapshots", out var ss) ? bool.Parse(ss) : null,
            AllowRequests = submitted.TryGetValue("allowRequests", out var ar) ? bool.Parse(ar) : null,
            RequirePasskeyForBuzz = submitted.TryGetValue("requirePasskeyForBuzz", out var rp) ? bool.Parse(rp) : null,
            AllowSocialLogin = submitted.TryGetValue("allowSocialLogin", out var sl) ? bool.Parse(sl) : null,
        };

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        try
        {
            if (await UpdatePrefsWithRevisionAsync(new GatePrefsUpdate { ResidentPortal = patch }, new PortalSubmittedTag(submitted), ct))
            {
                BannerMessage = "Resident portal settings saved.";
            }
            else
            {
                var preserve = Prefs?.ResidentPortal?.BuzzRelays is null ? BuzzRelaysKeySet : null;
                PortalDraft.EndSubmitFailed(k => GetSavedPortalField(k, Prefs?.ResidentPortal), preserve);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string GetSavedAlertField(string key, GateAlertSettings? alerts)
    {
        if (key == "repeatedDenied.enabled") return (alerts?.RepeatedDenied.Enabled ?? true).ToString();
        if (key == "repeatedDenied.threshold") return (alerts?.RepeatedDenied.Threshold ?? 3).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (key == "repeatedDenied.windowMinutes") return (alerts?.RepeatedDenied.WindowMinutes ?? 10).ToString(System.Globalization.CultureInfo.InvariantCulture);

        return string.Empty;
    }

    public string GetEffectiveAlertRuleField(string key) =>
        AlertsDraft.TryGetEdit(key, out var draft)
            ? draft
            : GetSavedAlertField(key, Prefs?.Alerts);

    public bool GetEffectiveAlertRuleEnabled() =>
        bool.TryParse(GetEffectiveAlertRuleField("repeatedDenied.enabled"), out var parsed) && parsed;

    public int GetEffectiveAlertRuleThreshold() =>
        int.TryParse(GetEffectiveAlertRuleField("repeatedDenied.threshold"), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 3;

    public int GetEffectiveAlertRuleWindowMinutes() =>
        int.TryParse(GetEffectiveAlertRuleField("repeatedDenied.windowMinutes"), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 10;

    private void NotifyRowVersionsChanged()
    {
        AlertRecipientRowsVersion++;
        DeviceAssociationRowsVersion++;
        OnPropertyChanged(nameof(AlertRecipientRowsVersion));
        OnPropertyChanged(nameof(DeviceAssociationRowsVersion));
    }

    public List<AlertExtraRecipient> GetEffectiveAlertRecipients() =>
        [.. AlertRecipientRows.Where(r => !r.IsRemoved).Select(r => r.ToDto())];

    public IReadOnlyList<AlertRecipientRow> GetVisibleAlertRecipientRows() =>
        [.. AlertRecipientRows.Where(r => !r.IsRemoved)];

    private bool IsAlertFieldEditable(string key)
    {
        if (key is "repeatedDenied.threshold" or "repeatedDenied.windowMinutes")
        {
            var alerts = Prefs?.Alerts;
            return AlertsDraft.TryGetEdit("repeatedDenied.enabled", out var enDraft)
                ? bool.TryParse(enDraft, out var enParsed) && enParsed
                : alerts?.RepeatedDenied.Enabled == true;
        }

        return true;
    }

    public void SetAlertRuleField(string key, string value)
    {
        if (!IsAlertFieldEditable(key))
        {
            return;
        }

        AlertsDraft.SetEdit(key, value ?? string.Empty, GetSavedAlertField(key, Prefs?.Alerts));
    }

    /// <summary>
    /// Adds or edits an alert recipient row by immutable <paramref name="rowId"/>.
    /// When <paramref name="expectedPrefsRevision"/> is supplied and the baseline moved while an
    /// edit dialog was open, refuses if the target row was changed or removed by another admin.
    /// Returns an error message when refused, or null on success.
    /// </summary>
    public string? SetAlertRecipientRow(Guid? rowId, AlertExtraRecipient recipient, string? expectedPrefsRevision = null, AlertExtraRecipient? expectedOriginal = null)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        var trimmedEmail = (recipient.Email ?? string.Empty).Trim();

        if (rowId is { } id)
        {
            var existing = AlertRecipientRows.FirstOrDefault(r => r.Id == id);
            if (existing is null || existing.IsRemoved)
            {
                return "This recipient was removed by another change. Review the updated list and try again.";
            }

            if (expectedOriginal is not null)
            {
                if (!AreAlertRecipientsEqual(existing.ToDto(), expectedOriginal))
                {
                    return "This recipient was changed elsewhere while you were editing. Review the updated list and try again.";
                }
            }
            else if (!string.IsNullOrWhiteSpace(expectedPrefsRevision)
                && !string.Equals(expectedPrefsRevision, _displayedPrefsRevision, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(existing.LastServerRevision)
                && !string.Equals(existing.LastServerRevision, expectedPrefsRevision, StringComparison.Ordinal))
            {
                return "This recipient was changed elsewhere while you were editing. Review the updated list and try again.";
            }

            if (AlertRecipientRows.Any(r => !r.IsRemoved && r.Id != id
                && string.Equals(r.Email.Trim(), trimmedEmail, StringComparison.OrdinalIgnoreCase)))
            {
                return "This email address is already in the extra recipients list.";
            }

            existing.Email = trimmedEmail;
            existing.Label = recipient.Label ?? string.Empty;
            existing.Categories = [.. recipient.Categories];
            NotifyRowVersionsChanged();
            return null;
        }

        if (AlertRecipientRows.Any(r => !r.IsRemoved
            && string.Equals(r.Email.Trim(), trimmedEmail, StringComparison.OrdinalIgnoreCase)))
        {
            return "This email address is already in the extra recipients list.";
        }

        AlertRecipientRows.Add(new AlertRecipientRow(null, trimmedEmail, recipient.Label, recipient.Categories));
        NotifyRowVersionsChanged();
        return null;
    }

    /// <summary>
    /// Removes an alert recipient row by immutable <paramref name="rowId"/>.
    /// When <paramref name="expectedPrefsRevision"/> is supplied and the row was changed or removed
    /// elsewhere since the confirmation dialog opened, refuses and returns a user-facing message.
    /// </summary>
    public string? RemoveAlertRecipientRow(Guid rowId, string? expectedPrefsRevision = null, AlertExtraRecipient? expectedOriginal = null)
    {
        var existing = AlertRecipientRows.FirstOrDefault(r => r.Id == rowId);
        if (existing is null || existing.IsRemoved)
        {
            return "This recipient was already removed by another change.";
        }

        if (expectedOriginal is not null)
        {
            if (!AreAlertRecipientsEqual(existing.ToDto(), expectedOriginal))
            {
                return "This recipient was changed elsewhere while you were confirming removal. Review the updated list and try again.";
            }
        }
        else if (!string.IsNullOrWhiteSpace(expectedPrefsRevision)
            && !string.Equals(expectedPrefsRevision, _displayedPrefsRevision, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(existing.LastServerRevision)
            && !string.Equals(existing.LastServerRevision, expectedPrefsRevision, StringComparison.Ordinal))
        {
            return "This recipient was changed elsewhere while you were confirming removal. Review the updated list and try again.";
        }

        if (existing.Original is null)
        {
            AlertRecipientRows.Remove(existing);
        }
        else
        {
            existing.IsRemoved = true;
        }

        NotifyRowVersionsChanged();
        return null;
    }

    public void SetAlertRecipientDraft(AlertExtraRecipient recipient)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        var match = AlertRecipientRows.FirstOrDefault(r => !r.IsRemoved
            && string.Equals(r.Email.Trim(), (recipient.Email ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase));
        SetAlertRecipientRow(match?.Id, recipient);
    }

    private int ReconcileAlertRecipientRows(GatePrefsDto prefs, AlertsSubmittedTag? ownSubmitted)
    {
        var savedList = prefs.Alerts?.ExtraRecipients ?? [];
        var ownById = ownSubmitted?.Recipients?.ToDictionary(r => r.RowId)
            ?? [];
        var matchedSaved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var removedSavedEmails = AlertRecipientRows
            .Where(r => r.IsRemoved && r.Original is not null)
            .Select(r => r.Original!.Email.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var dropped = 0;

        foreach (var row in AlertRecipientRows.ToArray())
        {
            if (ownById.TryGetValue(row.Id, out var sub))
            {
                if (sub.WasRemoved && row.IsRemoved)
                {
                    AlertRecipientRows.Remove(row);
                    continue;
                }

                if (!sub.WasRemoved && sub.SubmittedDto is { } subDto)
                {
                    // Take normalized values (lowercased email, trimmed/capped label) from the server reply.
                    var serverNormalized = savedList.FirstOrDefault(s =>
                        string.Equals(s.Email.Trim(), subDto.Email.Trim(), StringComparison.OrdinalIgnoreCase)) ?? subDto;
                    row.Original = new AlertExtraRecipient
                    {
                        Email = serverNormalized.Email.Trim(),
                        Label = serverNormalized.Label,
                        Categories = [.. serverNormalized.Categories],
                    };
                    var unchangedSinceSubmit =
                        string.Equals(row.Email.Trim(), subDto.Email.Trim(), StringComparison.OrdinalIgnoreCase)
                        && string.Equals(row.Label.Trim(), (subDto.Label ?? string.Empty).Trim(), StringComparison.Ordinal)
                        && row.Categories.OrderBy(c => c, StringComparer.Ordinal)
                            .SequenceEqual(subDto.Categories.OrderBy(c => c, StringComparer.Ordinal), StringComparer.Ordinal);
                    if (unchangedSinceSubmit)
                    {
                        row.Email = row.Original.Email;
                        row.Label = row.Original.Label ?? string.Empty;
                        row.Categories = [.. row.Original.Categories];
                    }

                    matchedSaved.Add(row.Original.Email.Trim());
                    continue;
                }
            }

            if (row.Original is null)
            {
                // Do not treat a saved recipient whose row is marked removed as a collision.
                var collided = savedList.FirstOrDefault(s =>
                    !removedSavedEmails.Contains(s.Email.Trim())
                    && string.Equals(s.Email.Trim(), row.Email.Trim(), StringComparison.OrdinalIgnoreCase));
                if (collided is not null)
                {
                    AlertRecipientRows.Remove(row);
                    dropped++;
                }

                continue;
            }

            var serverMatch = savedList.FirstOrDefault(s => row.MatchesSaved(s));
            if (serverMatch is null)
            {
                if (row.IsDirty)
                {
                    dropped++;
                }

                AlertRecipientRows.Remove(row);
                continue;
            }

            matchedSaved.Add(serverMatch.Email.Trim());
            if (!row.IsDirty)
            {
                if (!row.IsOriginalEqualTo(serverMatch))
                {
                    row.LastServerRevision = prefs.Revision;
                }

                row.Original = new AlertExtraRecipient
                {
                    Email = serverMatch.Email.Trim(),
                    Label = serverMatch.Label,
                    Categories = [.. serverMatch.Categories],
                };
                row.Email = serverMatch.Email.Trim();
                row.Label = serverMatch.Label ?? string.Empty;
                row.Categories = [.. serverMatch.Categories];
            }
            else if (!row.IsOriginalEqualTo(serverMatch))
            {
                // Another admin changed this row under our local edit: drop edit, adopt server row.
                row.LastServerRevision = prefs.Revision;
                row.Original = new AlertExtraRecipient
                {
                    Email = serverMatch.Email.Trim(),
                    Label = serverMatch.Label,
                    Categories = [.. serverMatch.Categories],
                };
                row.Email = serverMatch.Email.Trim();
                row.Label = serverMatch.Label ?? string.Empty;
                row.Categories = [.. serverMatch.Categories];
                row.IsRemoved = false;
                dropped++;
            }
        }

        foreach (var saved in savedList)
        {
            if (matchedSaved.Add(saved.Email.Trim()))
            {
                AlertRecipientRows.Add(new AlertRecipientRow(saved, saved.Email, saved.Label, saved.Categories));
            }
        }

        // Enforce email uniqueness across the whole effective list after reconciliation so a
        // foreign addition colliding with a locally renamed recipient drops the colliding edit.
        var seenEmails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in AlertRecipientRows.Where(r => !r.IsRemoved && !r.IsDirty).ToArray())
        {
            seenEmails.Add(row.Email.Trim());
        }

        foreach (var row in AlertRecipientRows.Where(r => !r.IsRemoved && r.IsDirty).ToArray())
        {
            if (!seenEmails.Add(row.Email.Trim()))
            {
                if (row.Original is { } orig)
                {
                    row.Email = orig.Email;
                    row.Label = orig.Label ?? string.Empty;
                    row.Categories = [.. orig.Categories];
                }
                else
                {
                    AlertRecipientRows.Remove(row);
                }

                dropped++;
            }
        }

        return dropped;
    }

    private int ReconcileAlertsDraft(GatePrefsDto prefs) =>
        AlertsDraft.ReconcileWithSaved(key => GetSavedAlertField(key, prefs.Alerts));

    /// <summary>Saves edited alert rule fields and email-keyed recipient changes merged over the current baseline.</summary>
    public async Task SaveAlertEditsAsync(CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        var submitted = AlertsDraft.BeginSubmit(IsAlertFieldEditable);
        var hasDirtyRecipients = AlertRecipientRows.Any(r => r.IsDirty);
        if (submitted.Count == 0 && !hasDirtyRecipients)
        {
            return;
        }

        var current = Prefs?.Alerts ?? new GateAlertSettings();
        var nextRule = new RepeatedDeniedRule
        {
            Enabled = submitted.TryGetValue("repeatedDenied.enabled", out var en) ? bool.Parse(en) : current.RepeatedDenied.Enabled,
            Threshold = submitted.TryGetValue("repeatedDenied.threshold", out var th) ? int.Parse(th, System.Globalization.CultureInfo.InvariantCulture) : current.RepeatedDenied.Threshold,
            WindowMinutes = submitted.TryGetValue("repeatedDenied.windowMinutes", out var wm) ? int.Parse(wm, System.Globalization.CultureInfo.InvariantCulture) : current.RepeatedDenied.WindowMinutes,
        };
        var submittedRecipients = AlertRecipientRows
            .Select(r => new AlertRecipientRowSubmission(r.Id, r.IsRemoved ? null : r.ToDto(), r.IsRemoved))
            .ToList();
        var nextRecipients = AlertRecipientRows.Where(r => !r.IsRemoved).Select(r => r.ToDto()).ToList();

        var uniqueCheck = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in nextRecipients)
        {
            if (!uniqueCheck.Add(r.Email.Trim()))
            {
                ErrorMessage = $"Duplicate alert recipient email \"{r.Email}\". Remove or rename the duplicate before saving.";
                return;
            }
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        try
        {
            var sanitized = SanitizeGateAlertSettings(new GateAlertSettings
            {
                RepeatedDenied = nextRule,
                ExtraRecipients = nextRecipients,
            });
            if (await UpdatePrefsWithRevisionAsync(new GatePrefsUpdate { Alerts = sanitized }, new AlertsSubmittedTag(submitted, submittedRecipients), ct))
            {
                BannerMessage = "Alert settings saved.";
            }
            else
            {
                AlertsDraft.EndSubmitFailed(k => GetSavedAlertField(k, Prefs?.Alerts));
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static bool AreAlertRecipientsEqual(AlertExtraRecipient a, AlertExtraRecipient b) =>
        string.Equals(a.Email.Trim(), b.Email.Trim(), StringComparison.OrdinalIgnoreCase)
        && string.Equals((a.Label ?? string.Empty).Trim(), (b.Label ?? string.Empty).Trim(), StringComparison.Ordinal)
        && a.Categories.OrderBy(c => c, StringComparer.Ordinal)
            .SequenceEqual(b.Categories.OrderBy(c => c, StringComparer.Ordinal), StringComparer.Ordinal);

    private static string EncodeLengthPrefixed(string value) =>
        $"{value.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)}:{value}";

    private static string DeviceAssocKey(DeviceRangeDto r) =>
        EncodeLengthPrefixed((r.Name ?? string.Empty).Trim())
        + EncodeLengthPrefixed((r.From ?? string.Empty).Trim())
        + EncodeLengthPrefixed((r.To ?? string.Empty).Trim());

    private static string? ValidateDeviceAssociationRange(DeviceRangeDto r)
    {
        var name = (r.Name ?? string.Empty).Trim();
        var fromText = (r.From ?? string.Empty).Trim();
        var toText = (r.To ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            return "Each device association needs a name.";
        }

        if (!long.TryParse(fromText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var from)
            || !long.TryParse(toText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var to))
        {
            return $"Device association \"{name}\" needs numeric From and To values.";
        }

        if (from > to)
        {
            return $"Device association \"{name}\" has a From value greater than To.";
        }

        return null;
    }

    /// <summary>Adds a new device association row with an immutable identity.</summary>
    public DeviceAssociationRow AddDeviceAssociationRow(DeviceRangeDto range)
    {
        ArgumentNullException.ThrowIfNull(range);
        var row = new DeviceAssociationRow(
            original: null,
            (range.Name ?? string.Empty).Trim(),
            (range.From ?? string.Empty).Trim(),
            (range.To ?? string.Empty).Trim());
        DeviceAssociationRows.Add(row);
        NotifyRowVersionsChanged();
        return row;
    }

    /// <summary>Updates a device association row in place by immutable <paramref name="rowId"/>.</summary>
    public void UpdateDeviceAssociationRow(Guid rowId, string name, string from, string to)
    {
        var row = DeviceAssociationRows.FirstOrDefault(r => r.Id == rowId);
        if (row is null)
        {
            return;
        }

        row.Name = name ?? string.Empty;
        row.From = from ?? string.Empty;
        row.To = to ?? string.Empty;
    }

    /// <summary>Removes a device association row by immutable <paramref name="rowId"/>.</summary>
    public void RemoveDeviceAssociationRow(Guid rowId)
    {
        var row = DeviceAssociationRows.FirstOrDefault(r => r.Id == rowId);
        if (row is null)
        {
            return;
        }

        if (row.Original is null)
        {
            DeviceAssociationRows.Remove(row);
        }
        else
        {
            row.IsRemoved = true;
        }

        NotifyRowVersionsChanged();
    }

    public IReadOnlyList<DeviceAssociationRow> GetVisibleDeviceAssociationRows() =>
        [.. DeviceAssociationRows.Where(r => !r.IsRemoved)];

    public void AddDeviceAssociationDraft(DeviceRangeDto range) => AddDeviceAssociationRow(range);

    public List<DeviceRangeDto> GetEffectiveDeviceAssociations() =>
        [.. DeviceAssociationRows.Where(r => !r.IsRemoved).Select(r => r.ToDto())];

    private int ReconcileDeviceAssociationRows(GatePrefsDto prefs, DeviceAssocRowsSubmittedTag? ownSubmitted)
    {
        var savedList = prefs.DeviceAssociation ?? [];
        var dropped = 0;

        if (ownSubmitted is not null)
        {
            // After an own save the server preserves row order and normalizes values (e.g. pads
            // card numbers to five digits). Match submitted non-removed rows in order against the
            // server answer so no duplicate row is created.
            var ownById = ownSubmitted.Rows.ToDictionary(r => r.RowId);
            var serverIndex = 0;
            foreach (var row in DeviceAssociationRows.ToArray())
            {
                if (!ownById.TryGetValue(row.Id, out var sub))
                {
                    continue;
                }

                if (sub.WasRemoved)
                {
                    if (row.IsRemoved)
                    {
                        DeviceAssociationRows.Remove(row);
                    }

                    continue;
                }

                if (serverIndex < savedList.Count)
                {
                    var normalized = savedList[serverIndex++];
                    var unchangedSinceSubmit = sub.SubmittedDto is { } subDto
                        && string.Equals(row.Name.Trim(), (subDto.Name ?? string.Empty).Trim(), StringComparison.Ordinal)
                        && string.Equals(row.From.Trim(), (subDto.From ?? string.Empty).Trim(), StringComparison.Ordinal)
                        && string.Equals(row.To.Trim(), (subDto.To ?? string.Empty).Trim(), StringComparison.Ordinal);

                    row.Original = new DeviceRangeDto
                    {
                        Name = (normalized.Name ?? string.Empty).Trim(),
                        From = (normalized.From ?? string.Empty).Trim(),
                        To = (normalized.To ?? string.Empty).Trim(),
                    };
                    if (unchangedSinceSubmit)
                    {
                        row.Name = row.Original.Name ?? string.Empty;
                        row.From = row.Original.From ?? string.Empty;
                        row.To = row.Original.To ?? string.Empty;
                    }
                }
            }

            while (serverIndex < savedList.Count)
            {
                var extra = savedList[serverIndex++];
                DeviceAssociationRows.Add(new DeviceAssociationRow(extra, extra.Name ?? string.Empty, extra.From ?? string.Empty, extra.To ?? string.Empty));
            }

            return 0;
        }

        var matchedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in DeviceAssociationRows.ToArray())
        {
            if (row.Original is null)
            {
                // Drop unsaved addition if another admin saved the exact same range.
                var collided = savedList.FirstOrDefault(s =>
                    string.Equals(DeviceAssocKey(s), DeviceAssocKey(row.ToDto()), StringComparison.Ordinal));
                if (collided is not null)
                {
                    DeviceAssociationRows.Remove(row);
                    dropped++;
                }

                continue;
            }

            var serverMatch = savedList.FirstOrDefault(s => row.MatchesSaved(s));
            if (serverMatch is null)
            {
                if (row.IsDirty)
                {
                    dropped++;
                }

                DeviceAssociationRows.Remove(row);
                continue;
            }

            matchedKeys.Add(DeviceAssocKey(serverMatch));
        }

        foreach (var saved in savedList)
        {
            var key = DeviceAssocKey(saved);
            if (matchedKeys.Add(key))
            {
                DeviceAssociationRows.Add(new DeviceAssociationRow(saved, saved.Name ?? string.Empty, saved.From ?? string.Empty, saved.To ?? string.Empty));
            }
        }

        return dropped;
    }

    /// <summary>Saves device association rows built directly from <see cref="DeviceAssociationRows"/>.</summary>
    public async Task SaveDeviceAssociationEditsAsync(CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        if (!DeviceAssociationRows.Any(r => r.IsDirty))
        {
            return;
        }

        var candidate = GetEffectiveDeviceAssociations();
        if (candidate.Count > MaxDeviceAssociations)
        {
            ErrorMessage = $"At most {MaxDeviceAssociations} device association ranges are allowed.";
            return;
        }

        foreach (var range in candidate)
        {
            if (ValidateDeviceAssociationRange(range) is { } validationError)
            {
                ErrorMessage = validationError;
                return;
            }
        }

        var submissionId = Guid.NewGuid();
        _pendingDeviceAssocSubmissionId = submissionId;
        var submitted = DeviceAssociationRows
            .Select(r => new DeviceAssocRowSubmission(r.Id, r.IsRemoved ? null : r.ToDto(), r.IsRemoved))
            .ToList();

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        try
        {
            if (await UpdatePrefsWithRevisionAsync(
                    new GatePrefsUpdate { DeviceAssociation = candidate },
                    new DeviceAssocRowsSubmittedTag(submissionId, submitted),
                    ct))
            {
                BannerMessage = "Device association ranges saved.";
            }
        }
        finally
        {
            if (_pendingDeviceAssocSubmissionId == submissionId)
            {
                _pendingDeviceAssocSubmissionId = null;
            }

            IsBusy = false;
        }
    }

    private void OnLoginBaselineChanged(ResourceSnapshot<GateLoginDto> snapshot) =>
        ViewModelSyncHelper.PostToContext(_syncContext, () => ApplyLoginSnapshot(snapshot));

    private void ApplyLoginSnapshot(ResourceSnapshot<GateLoginDto> snapshot)
    {
        if (snapshot.Origin == ResourceChangeOrigin.Save
            && snapshot.SubmittedTag is LoginSubmittedTag loginTag
            && _pendingLoginSubmission is { } pending
            && pending.Id == loginTag.SubmissionId)
        {
            if (loginTag.IsPartial202)
            {
                LoginDraft.SavePartial202Accepted(snapshot.Data, pending.Request);
            }
            else
            {
                LoginDraft.SaveOk(snapshot.Data, pending.Request);
                _pendingLoginSubmission = null;
            }
        }
        else
        {
            if (snapshot.Origin == ResourceChangeOrigin.ConflictReload)
            {
                // The server rejected our PUT with 409; end the submitted state before reconciling
                // so reloaded values from another admin replace our conflicting edits.
                LoginDraft.SaveFailed();
                _pendingLoginSubmission = null;
            }

            LoginDraft.Reloaded(snapshot.Data);
            SurfaceDroppedLoginEditsNotice();
        }

        var isOwnClaimAssign = snapshot.Origin == ResourceChangeOrigin.Save
            && snapshot.SubmittedTag is ClaimAssignSubmittedTag claimTag
            && _pendingClaimAssignSubmissionId == claimTag.SubmissionId;
        if (isOwnClaimAssign)
        {
            _pendingClaimAssignSubmissionId = null;
            ClearBridgeClaimAssignSilently();
        }
        else if (_bridgeClaimAssign.Enabled
            && !string.IsNullOrWhiteSpace(_bridgeClaimAssign.BasedOnRevision)
            && !string.Equals(_bridgeClaimAssign.BasedOnRevision, snapshot.Revision, StringComparison.Ordinal))
        {
            _bridgeClaimAssign = new BridgeClaimAssignChoice(false, null);
            BridgeClaimAssignNotice = "Connection settings changed elsewhere. Review and tick Assign again.";
            OnPropertyChanged(nameof(IsBridgeClaimAssignChecked));
            OnPropertyChanged(nameof(BridgeClaimAssignBasedOn));
            OnPropertyChanged(nameof(BridgeClaimAssignNotice));
        }

        _displayedLoginRevision = snapshot.Revision;
        GateLogin = snapshot.Data;
        OnPropertyChanged(nameof(LoginBaselineError));
    }

    private void SurfaceDroppedLoginEditsNotice()
    {
        if (!string.IsNullOrWhiteSpace(LoginDraft.DroppedEditsNotice))
        {
            LoginDroppedEditsNotice = LoginDraft.DroppedEditsNotice;
            WarningMessage = LoginDraft.DroppedEditsNotice;
        }
    }

    public IReadOnlyList<T> Snapshot<T>(ObservableCollection<T> source) =>
        ViewModelSyncHelper.Snapshot(_syncLock, source);

    public event EventHandler? GateDataRefreshRequested;

    public event EventHandler? CameraDataChanged;
    public event EventHandler<GateBrandingChangedEventArgs>? BrandingChanged;

    public ObservableCollection<GateUserDto> GateUsers { get; } = [];
    public ObservableCollection<GateShareInvite> PendingShareInvites { get; } = [];
    public ObservableCollection<ApiKeyInfoDto> ApiKeys { get; } = [];
    public ObservableCollection<WebhookInfoDto> Webhooks { get; } = [];
    public ObservableCollection<string> AvailableWebhookEvents { get; } = [];
    public ObservableCollection<SuspiciousReportDto> SuspiciousReports { get; } = [];
    public ObservableCollection<ResidentRequestDto> ResidentRequests { get; } = [];
    public ObservableCollection<AlertExtraRecipient> ExtraRecipients { get; } = [];
    public ObservableCollection<GateSsoProviderDto> GateSsoProviders { get; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<string> ApiKeyScopes { get; private set; } = [];

    [ObservableProperty]
    public partial string? AvailableWebhookEventsError { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveDomain))]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanResetGateEmail))]
    public partial bool IsAdmin { get; set; } = true;

    [ObservableProperty]
    public partial string SsoCallbackBaseUrl { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool SsoBusy { get; set; }

    [ObservableProperty]
    public partial string? SsoStatusMessage { get; set; }

    [ObservableProperty]
    public partial string? SsoErrorMessage { get; set; }

    [ObservableProperty]
    public partial GateSsoTestReply? LastSsoTestResult { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveDomain))]
    [NotifyPropertyChangedFor(nameof(DirectSignIn))]
    public partial GateDomainReply? GateDomain { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveDomain))]
    public partial string DomainInput { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveDomain))]
    public partial bool DomainBusy { get; set; }

    [ObservableProperty]
    public partial string? DomainError { get; set; }

    [ObservableProperty]
    public partial string? DomainStatusMessage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEmailChanges))]
    [NotifyPropertyChangedFor(nameof(HasCustomEmailSettings))]
    [NotifyPropertyChangedFor(nameof(HasDormantSmtpSettings))]
    [NotifyPropertyChangedFor(nameof(DormantSmtpMessage))]
    [NotifyPropertyChangedFor(nameof(EmailSmtpCredentialsChanged))]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanResetGateEmail))]
    public partial GateEmailSettingsReply? GateEmailSettings { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSmtpEmailMode))]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEmailChanges))]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    public partial string EmailMode { get; set; } = "default";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEmailChanges))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    public partial string EmailFromName { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEmailChanges))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    public partial string EmailReplyTo { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEmailChanges))]
    [NotifyPropertyChangedFor(nameof(EmailSmtpCredentialsChanged))]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    public partial string EmailSmtpHost { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEmailChanges))]
    [NotifyPropertyChangedFor(nameof(EmailSmtpCredentialsChanged))]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    public partial int EmailSmtpPort { get; set; } = 587;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEmailChanges))]
    [NotifyPropertyChangedFor(nameof(EmailSmtpCredentialsChanged))]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    public partial string EmailSmtpSecurity { get; set; } = "starttls";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEmailChanges))]
    [NotifyPropertyChangedFor(nameof(EmailSmtpCredentialsChanged))]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    public partial string EmailSmtpUsername { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEmailChanges))]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    public partial string EmailSmtpPassword { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEmailChanges))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    public partial string EmailFromAddress { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmailSmtpCredentialsChanged))]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    public partial bool EmailHasSavedPassword { get; set; }

    [ObservableProperty]
    public partial string? EmailTestedAt { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    public partial bool EmailPlatformEnabled { get; set; }

    [ObservableProperty]
    public partial string? EmailPlatformFromAddress { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanResetGateEmail))]
    public partial bool EmailBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanTestGateEmail))]
    [NotifyPropertyChangedFor(nameof(CanResetGateEmail))]
    public partial bool EmailTestBusy { get; set; }

    [ObservableProperty]
    public partial string? EmailStatusMessage { get; set; }

    [ObservableProperty]
    public partial bool EmailStatusIsError { get; set; }

    public bool IsSmtpEmailMode =>
        string.Equals(EmailMode, "smtp", StringComparison.OrdinalIgnoreCase);

    public bool HasCustomEmailSettings =>
        GateEmailSettings is { } saved
        && (string.Equals(saved.Mode, "smtp", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrWhiteSpace(saved.FromName)
            || !string.IsNullOrWhiteSpace(saved.ReplyTo)
            || saved.Smtp is not null);

    /// <summary>True when Platform Email is the saved mode while custom SMTP configuration remains stored on the server.</summary>
    public bool HasDormantSmtpSettings =>
        GateEmailSettings is { } saved
        && !string.Equals(saved.Mode, "smtp", StringComparison.OrdinalIgnoreCase)
        && saved.Smtp is not null;

    /// <summary>Informational message describing preserved custom SMTP settings while Platform Email is active.</summary>
    public string DormantSmtpMessage
    {
        get
        {
            if (!HasDormantSmtpSettings)
            {
                return string.Empty;
            }

            var serverMessage = SettingDormancyEvaluator.FormatNotesMessage(GateEmailSettings?.Notes);
            if (!string.IsNullOrEmpty(serverMessage))
            {
                return serverMessage;
            }

            var smtp = GateEmailSettings?.Smtp;
            var hostLabel = !string.IsNullOrWhiteSpace(smtp?.Host)
                ? $"{smtp.Host.Trim()}:{smtp.Port}"
                : "Custom SMTP";
            return $"Saved custom SMTP configuration ({hostLabel}) is retained on the server while Platform Email is active. Switch back to Custom SMTP (BYO) to reuse it, or click Reset to Default to clear it.";
        }
    }

    /// <summary>Dormant notes from <see cref="Prefs"/> with scope <c>"tracker"</c>.</summary>
    public IReadOnlyList<DormantNoteDto> TrackerDormantNotes =>
        SettingDormancyEvaluator.FilterNotesByScope(Prefs?.Notes, "tracker");

    /// <summary>Dormant notes from <see cref="Prefs"/> with scope <c>"gateConfig"</c>.</summary>
    public IReadOnlyList<DormantNoteDto> GateConfigDormantNotes =>
        SettingDormancyEvaluator.FilterNotesByScope(Prefs?.Notes, "gateConfig");

    /// <summary>Dormant notes from <see cref="Prefs"/> with scope <c>"portal"</c>.</summary>
    public IReadOnlyList<DormantNoteDto> PortalDormantNotes =>
        SettingDormancyEvaluator.FilterNotesByScope(Prefs?.Notes, "portal");

    /// <summary>
    /// Informational notice when saved <see cref="GateLoginDto.MemPlus"/> (<c>"Y"</c>/<c>"N"</c>) is hidden
    /// because the current board profile does not support MemPLUS.
    /// </summary>
    public string? DormantMemPlusNotice
    {
        get
        {
            if (SupportsMemPlus || GateLogin is null)
            {
                return null;
            }

            var saved = GateLogin.MemPlus?.Trim();
            if (string.Equals(saved, "Y", StringComparison.OrdinalIgnoreCase))
            {
                return "MemPLUS is stored as On (Y) on this gate, not in use for this board profile.";
            }

            if (string.Equals(saved, "N", StringComparison.OrdinalIgnoreCase))
            {
                return "MemPLUS is stored as Off (N) on this gate, not in use for this board profile.";
            }

            return null;
        }
    }

    /// <summary>True when Elevators are supported on this gate but hidden in app navigation via Show Elevators.</summary>
    public bool ShowElevatorsHiddenHint =>
        SupportsElevators && Prefs?.Features?.Elevators == false;

    public bool EmailSmtpCredentialsChanged
    {
        get
        {
            if (!EmailHasSavedPassword || GateEmailSettings?.Smtp is not { } saved)
            {
                return false;
            }

            return !string.Equals(
                    (EmailSmtpHost ?? string.Empty).Trim(),
                    (saved.Host ?? string.Empty).Trim(),
                    StringComparison.OrdinalIgnoreCase)
                || EmailSmtpPort != saved.Port
                || !string.Equals(
                    NormalizeSmtpSecurity(EmailSmtpSecurity),
                    NormalizeSmtpSecurity(saved.Security),
                    StringComparison.OrdinalIgnoreCase)
                || !string.Equals(
                    (EmailSmtpUsername ?? string.Empty).Trim(),
                    (saved.Username ?? string.Empty).Trim(),
                    StringComparison.Ordinal);
        }
    }

    public bool HasUnsavedEmailChanges
    {
        get
        {
            var saved = GateEmailSettings;
            var savedMode = NormalizeEmailMode(saved?.Mode);
            var currentMode = NormalizeEmailMode(EmailMode);
            if (!string.Equals(currentMode, savedMode, StringComparison.Ordinal))
            {
                return true;
            }

            if (!string.Equals((EmailFromName ?? string.Empty).Trim(), (saved?.FromName ?? string.Empty).Trim(), StringComparison.Ordinal))
            {
                return true;
            }

            if (!string.Equals((EmailReplyTo ?? string.Empty).Trim(), (saved?.ReplyTo ?? string.Empty).Trim(), StringComparison.Ordinal))
            {
                return true;
            }

            if (!string.Equals(currentMode, "smtp", StringComparison.Ordinal))
            {
                return false;
            }

            var savedSmtp = saved?.Smtp;
            var savedPort = savedSmtp is { Port: >= 1 and <= 65535 } ? savedSmtp.Port : 587;
            var savedSecurity = NormalizeSmtpSecurity(savedSmtp?.Security);
            var currentSecurity = NormalizeSmtpSecurity(EmailSmtpSecurity);

            return !string.Equals((EmailSmtpHost ?? string.Empty).Trim(), (savedSmtp?.Host ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)
                || EmailSmtpPort != savedPort
                || !string.Equals(currentSecurity, savedSecurity, StringComparison.Ordinal)
                || !string.Equals((EmailSmtpUsername ?? string.Empty).Trim(), (savedSmtp?.Username ?? string.Empty).Trim(), StringComparison.Ordinal)
                || !string.Equals((EmailFromAddress ?? string.Empty).Trim(), (savedSmtp?.FromAddress ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrEmpty(EmailSmtpPassword);
        }
    }

    public string? GateEmailLoadError => _activeResources.GateEmail.LoadError;

    public bool HasLoadedGateEmail => _activeResources.GateEmail.HasBaseline;

    public bool HasGateEmailLoadError => !string.IsNullOrWhiteSpace(_activeResources.GateEmail.LoadError);

    public bool CanSaveGateEmail =>
        IsAdmin && !EmailBusy && !EmailTestBusy && HasLoadedGateEmail && !HasGateEmailLoadError;

    public string? CamerasLoadError => _activeResources.Cameras.LoadError;

    public bool HasLoadedCameras => _activeResources.Cameras.HasBaseline;

    public bool HasCamerasLoadError => !string.IsNullOrWhiteSpace(_activeResources.Cameras.LoadError);

    public bool CanSaveCameras => !IsBusy && HasLoadedCameras && !HasCamerasLoadError;

    public bool CanTestGateEmail =>
        IsAdmin
        && !EmailBusy
        && !EmailTestBusy
        && !HasUnsavedEmailChanges
        && (IsSmtpEmailMode || EmailPlatformEnabled);

    public bool CanResetGateEmail =>
        IsAdmin && !EmailBusy && !EmailTestBusy && HasCustomEmailSettings;

    public static string? SuggestSmtpSecurityForPort(int port) => port switch
    {
        465 => "smtps",
        587 or 2525 => "starttls",
        _ => null,
    };

    partial void OnEmailSmtpPortChanged(int value)
    {
        if (_suppressEmailPortAutoAdjust)
        {
            return;
        }

        if (SuggestSmtpSecurityForPort(value) is { } suggested)
        {
            EmailSmtpSecurity = suggested;
        }
    }

    public static string NormalizeDomainInput(string? raw) =>
        (raw ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();

    public bool CanSaveDomain
    {
        get
        {
            if (!IsAdmin || DomainBusy || GateDomain?.Enabled != true)
            {
                return false;
            }

            var normalizedInput = NormalizeDomainInput(DomainInput);
            if (string.IsNullOrWhiteSpace(normalizedInput))
            {
                return false;
            }

            var savedDomain = NormalizeDomainInput(GateDomain.Domain?.Domain);
            return !string.Equals(normalizedInput, savedDomain, StringComparison.OrdinalIgnoreCase);
        }
    }

    public string CurrentServerHost =>
        ServerUrlHelper.GetDisplayHost(_api.CurrentSessionIdentity.ServerUrl);

    public bool IsCurrentServerHost(string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain))
        {
            return false;
        }

        if (!ServerUrlHelper.TryParseServerUri(_api.CurrentSessionIdentity.ServerUrl, out var serverUri)
            || serverUri is null)
        {
            return false;
        }

        var normalizedDomain = domain.Trim().TrimEnd('.');
        var normalizedHost = serverUri.Host.Trim().TrimEnd('.');
        return string.Equals(normalizedHost, normalizedDomain, StringComparison.OrdinalIgnoreCase);
    }

    [ObservableProperty]
    public partial string GatePhone { get; set; }

    partial void OnGatePhoneChanged(string value)
    {
        _displayedPrefsRevision = null;
        _displayedLoginRevision = null;
        ClearDkCloudDiscovery();
        ResetSelectedConnTypeCapabilities();
        LoginDraft.Reset(null);
        GateConfigDraft.Clear();
        PortalDraft.Clear();
        AlertsDraft.Clear();
        DeviceAssociationRows.Clear();
        AlertRecipientRows.Clear();
        ClearBridgeClaimAssignSilently();
        PortalDroppedEditsNotice = null;
        AlertsDroppedEditsNotice = null;
        DeviceAssociationDroppedEditsNotice = null;
        LoginDroppedEditsNotice = null;
        AttachResources(_resources.ForGate(value));
        NotifyRowVersionsChanged();
        if (_activeResources.Prefs.Snapshot is { } currentPrefs)
        {
            ApplyPrefsSnapshot(currentPrefs);
        }
        else
        {
            Prefs = null;
        }

        if (_activeResources.Login.Snapshot is { } currentLogin)
        {
            ApplyLoginSnapshot(currentLogin);
        }
        else
        {
            GateLogin = null;
        }

        if (_activeResources.Cameras.Snapshot is { } currentCameras)
        {
            LastCameraTest = null;
            ApplyCamerasSnapshot(currentCameras);
        }
        else
        {
            Cameras = null;
            LastCameraTest = null;
        }

        if (_activeResources.GateEmail.Snapshot is { } currentEmail)
        {
            EmailStatusMessage = null;
            EmailStatusIsError = false;
            ApplyGateEmailSnapshot(currentEmail);
        }
        else
        {
            ResetGateEmailLocalState();
        }

        OnPropertyChanged(nameof(LoginBaselineError));
        OnPropertyChanged(nameof(PrefsLoadError));
        OnPropertyChanged(nameof(HasPrefsLoadError));
        NotifyCamerasStatusChanged();
        NotifyGateEmailStatusChanged();
    }

    public GateLoginDraftState LoginDraft { get; } = new();

    [ObservableProperty]
    public partial int DirDigits { get; set; } = 3;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveRelaysSupported))]
    [NotifyPropertyChangedFor(nameof(LiveRelaysUnavailableNote))]
    [NotifyPropertyChangedFor(nameof(SupportsServerInitiated))]
    [NotifyPropertyChangedFor(nameof(GateConnTypeLabel))]
    [NotifyPropertyChangedFor(nameof(ConnTypeOptions))]
    [NotifyPropertyChangedFor(nameof(IsConnTypeKnown))]
    [NotifyPropertyChangedFor(nameof(ShowBridgeSection))]
    [NotifyPropertyChangedFor(nameof(SystemFamily))]
    [NotifyPropertyChangedFor(nameof(IsSeries1812))]
    [NotifyPropertyChangedFor(nameof(BoardInfo))]
    [NotifyPropertyChangedFor(nameof(BoardRevision))]
    [NotifyPropertyChangedFor(nameof(ProfileMismatchNotice))]
    [NotifyPropertyChangedFor(nameof(AvailableSerialBauds))]
    [NotifyPropertyChangedFor(nameof(SupportsMemPlus))]
    [NotifyPropertyChangedFor(nameof(SupportsApb))]
    [NotifyPropertyChangedFor(nameof(AreaCodeModes))]
    [NotifyPropertyChangedFor(nameof(BoardSummaryText))]
    [NotifyPropertyChangedFor(nameof(BoardFirmwareNotices))]
    [NotifyPropertyChangedFor(nameof(BoardFirmwareNoticeText))]
    [NotifyPropertyChangedFor(nameof(SupportsHiddenDirectory))]
    [NotifyPropertyChangedFor(nameof(SupportsTracker))]
    [NotifyPropertyChangedFor(nameof(SupportsElevators))]
    [NotifyPropertyChangedFor(nameof(SupportsDirDigits))]
    [NotifyPropertyChangedFor(nameof(SupportsDkCloud))]
    [NotifyPropertyChangedFor(nameof(EffectiveSupportsDkCloud))]
    [NotifyPropertyChangedFor(nameof(CanEnableOrDiscoverSelectedDkCloud))]
    [NotifyPropertyChangedFor(nameof(DkCloudEnabled))]
    [NotifyPropertyChangedFor(nameof(DkCloudEntrySystemId))]
    [NotifyPropertyChangedFor(nameof(MaxRelays))]
    [NotifyPropertyChangedFor(nameof(AllowedPortsHint))]
    public partial GateLoginDto? GateLogin { get; set; }

    partial void OnGateLoginChanged(GateLoginDto? value)
    {
        RelayHolds = value?.RelayHolds ?? [];
        if (value is null || !LoginDraft.HasUnsavedTargetEdit)
        {
            ResetSelectedConnTypeCapabilities();
        }
        else
        {
            SyncTargetCapabilitiesForCurrentTarget();
        }

        SettleCapabilityDependentDrafts(settleLogin: value is not null);
    }

    private void SettleCapabilityDependentDrafts(bool settleLogin)
    {
        if (settleLogin && HasLoadedCapabilities)
        {
            LoginDraft.SetSupportsMemPlus(SupportsMemPlus);
            SurfaceDroppedLoginEditsNotice();
        }

        GateConfigDraft.PruneLocked(IsGateConfigFieldEditable);
    }

    [ObservableProperty]
    public partial IReadOnlyList<BoardModelInfoDto> BoardModels { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<string> BoardRevisions { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<RelayHoldDto> RelayHolds { get; set; } = [];

    [ObservableProperty]
    public partial GateInfoDto? MatchedGate { get; set; }

    partial void OnMatchedGateChanged(GateInfoDto? value) => NotifyGateCapabilitiesChanged();

    /// <summary>Direct-link transports the server allows; null on older servers (DKS Cloud types only).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnTypeOptions))]
    [NotifyPropertyChangedFor(nameof(AllowedPortsHint))]
    [NotifyPropertyChangedFor(nameof(ShowBridgeSection))]
    [NotifyPropertyChangedFor(nameof(CanEnableOrDiscoverSelectedDkCloud))]
    public partial TransportsInfo? Transports { get; set; }

    private GateInfoDto? FallbackGate =>
        MatchesCurrentGate(MatchedGate) ? MatchedGate
        : MatchesCurrentGate(_activeGate) ? _activeGate
        : null;

    private bool MatchesCurrentGate(GateInfoDto? gate) =>
        gate is not null
        && (string.IsNullOrWhiteSpace(GatePhone)
            || string.Equals(gate.PhoneNumber, GatePhone, StringComparison.Ordinal));

    private void NotifyGateCapabilitiesChanged()
    {
        OnPropertyChanged(nameof(LiveRelaysSupported));
        OnPropertyChanged(nameof(LiveRelaysUnavailableNote));
        OnPropertyChanged(nameof(SupportsServerInitiated));
        OnPropertyChanged(nameof(ConnTypeOptions));
        OnPropertyChanged(nameof(SystemFamily));
        OnPropertyChanged(nameof(IsSeries1812));
        OnPropertyChanged(nameof(BoardInfo));
        OnPropertyChanged(nameof(BoardRevision));
        OnPropertyChanged(nameof(ProfileMismatchNotice));
        OnPropertyChanged(nameof(AvailableSerialBauds));
        OnPropertyChanged(nameof(HasLoadedCapabilities));
        OnPropertyChanged(nameof(SupportsMemPlus));
        OnPropertyChanged(nameof(CanEditAutoSendReroll));
        OnPropertyChanged(nameof(CanEditAutoSendVisibility));
        SettleCapabilityDependentDrafts(settleLogin: GateLogin is not null || FallbackGate is not null);
        OnPropertyChanged(nameof(SupportsApb));
        OnPropertyChanged(nameof(AreaCodeModes));
        OnPropertyChanged(nameof(BoardSummaryText));
        OnPropertyChanged(nameof(BoardFirmwareNotices));
        OnPropertyChanged(nameof(BoardFirmwareNoticeText));
        OnPropertyChanged(nameof(SupportsHiddenDirectory));
        OnPropertyChanged(nameof(SupportsTracker));
        OnPropertyChanged(nameof(SupportsElevators));
        OnPropertyChanged(nameof(SupportsDirDigits));
        OnPropertyChanged(nameof(SupportsDkCloud));
        OnPropertyChanged(nameof(EffectiveSupportsDkCloud));
        OnPropertyChanged(nameof(CanEnableOrDiscoverSelectedDkCloud));
        OnPropertyChanged(nameof(MaxRelays));
        OnPropertyChanged(nameof(AllowedPortsHint));
    }

    public string SystemFamily => SystemFamilies.Normalize(
        !string.IsNullOrWhiteSpace(GateLogin?.SystemFamily)
            ? GateLogin.SystemFamily
            : !string.IsNullOrWhiteSpace(FallbackGate?.SystemFamily)
                ? FallbackGate.SystemFamily
                : Capabilities.SystemFamily);

    public bool IsSeries1812 => SystemFamilies.IsSeries1812(SystemFamily);

    public BoardInfoDto? BoardInfo => GateLogin?.BoardInfo ?? FallbackGate?.BoardInfo;

    public string BoardSummaryText => Series1812Helper.FormatBoardSummary(BoardInfo) ?? string.Empty;

    public IReadOnlyList<string> BoardFirmwareNotices => BoardInfo?.Notices.Select(notice => notice.Message).ToArray() ?? [];

    public string BoardFirmwareNoticeText => string.Join(" ", BoardFirmwareNotices);

    private GateCapabilities Capabilities =>
        GateLogin?.Capabilities ?? FallbackGate?.Capabilities ?? GateCapabilities.EmptyRestricted;

    public bool HasLoadedCapabilities =>
        GateLogin?.Capabilities is not null || FallbackGate?.Capabilities is not null;

    public bool CanEditAutoSendReroll => !HasLoadedCapabilities || SupportsServerInitiated;

    public bool CanEditAutoSendVisibility => !HasLoadedCapabilities || (SupportsServerInitiated && SupportsHiddenDirectory);

    public string? BoardRevision => GateLogin is not null ? GateLogin.BoardRevision : FallbackGate?.BoardRevision;

    public string? ProfileMismatchNotice =>
        ConnTypeHelper.FormatProfileMismatchNotice(SystemFamily, GateLogin?.ProfileCheck);

    public enum TargetCapabilitiesState
    {
        PENDING,
        READY,
        FAILED,
    }

    public readonly record struct TargetCapabilitiesKey(
        string SystemFamily,
        string ConnType,
        string BoardModel,
        string BoardRevision,
        string MemPlus);

    public sealed record TargetCapabilitiesResult(
        TargetCapabilitiesKey Key,
        TargetCapabilitiesState State,
        GateCapabilities? Value = null,
        string? Error = null);

    public TargetCapabilitiesKey CurrentTargetKey => new(
        SystemFamily,
        ConnTypeHelper.Normalize(LoginDraft.ConnType),
        LoginDraft.BoardModel?.Trim() ?? string.Empty,
        LoginDraft.BoardRevision?.Trim() ?? string.Empty,
        LoginDraft.MemPlus?.Trim() ?? string.Empty);

    public TargetCapabilitiesKey SavedTargetKey => new(
        SystemFamily,
        ConnTypeHelper.Normalize(GateLogin?.ConnType),
        GateLogin?.BoardModel?.Trim() ?? string.Empty,
        GateLogin?.BoardRevision?.Trim() ?? string.Empty,
        GateLogin?.MemPlus?.Trim() ?? string.Empty);

    private TargetCapabilitiesResult? ActiveMatchedTarget =>
        ActiveTargetCapabilities is { } target && target.Key == CurrentTargetKey
            ? target
            : null;

    public IReadOnlyList<int> AvailableSerialBauds
    {
        get
        {
            if (CurrentTargetKey == SavedTargetKey && GateLogin?.Capabilities is { } savedCaps)
            {
                return ConnTypeHelper.NormalizeSerialBauds(savedCaps.SerialBauds);
            }

            var source = ActiveMatchedTarget is { State: TargetCapabilitiesState.READY, Value: { } targetCaps }
                ? targetCaps.SerialBauds
                : Capabilities.SerialBauds;
            return ConnTypeHelper.NormalizeSerialBauds(source);
        }
    }

    public bool SupportsMemPlus => Capabilities.SupportsMemPlus;

    public bool SupportsApb => Capabilities.SupportsApb;

    public IReadOnlyList<int> AreaCodeModes => Capabilities.AreaCodeModes;

    public bool SupportsHiddenDirectory => Capabilities.SupportsHiddenDirectory;

    public bool SupportsTracker => Capabilities.SupportsTracker;

    public bool SupportsElevators => Capabilities.SupportsElevators;

    public bool SupportsDirDigits => Capabilities.SupportsDirDigits;

    public bool SupportsDkCloud => Capabilities.SupportsDkCloud;

    public bool EffectiveSupportsDkCloud =>
        SelectedConnTypeSupportsDkCloud ?? SupportsDkCloud;

    public bool CanEnableOrDiscoverSelectedDkCloud =>
        Transports?.CloudWebEnabled == true && EffectiveSupportsDkCloud;

    public bool DkCloudEnabled => GateLogin?.DkCloudEnabled == true;

    public string? DkCloudEntrySystemId => GateLogin?.DkCloudEntrySystemId;

    private int _dkCloudDiscoverVersion;
    private int _connTypeCapsVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AvailableSerialBauds))]
    [NotifyPropertyChangedFor(nameof(SelectedConnTypeSupportsDkCloud))]
    [NotifyPropertyChangedFor(nameof(EffectiveSupportsDkCloud))]
    [NotifyPropertyChangedFor(nameof(CanEnableOrDiscoverSelectedDkCloud))]
    [NotifyPropertyChangedFor(nameof(IsCheckingSelectedConnTypeCaps))]
    [NotifyPropertyChangedFor(nameof(SelectedConnTypeCapsError))]
    public partial TargetCapabilitiesResult? ActiveTargetCapabilities { get; set; }

    public bool? SelectedConnTypeSupportsDkCloud =>
        CurrentTargetKey == SavedTargetKey
            ? null
            : ActiveMatchedTarget is { State: TargetCapabilitiesState.READY, Value: { } v }
                ? v.SupportsDkCloud
                : null;

    public bool IsCheckingSelectedConnTypeCaps =>
        CurrentTargetKey != SavedTargetKey
        && ActiveMatchedTarget is { State: TargetCapabilitiesState.PENDING };

    public string? SelectedConnTypeCapsError =>
        CurrentTargetKey != SavedTargetKey
        && ActiveMatchedTarget is { State: TargetCapabilitiesState.FAILED, Error: { } err }
            ? err
            : null;

    public bool HasReadyTargetCapabilitiesForCurrentTarget =>
        (CurrentTargetKey == SavedTargetKey && GateLogin?.Capabilities is not null)
        || ActiveMatchedTarget is { State: TargetCapabilitiesState.READY, Value: not null };

    public void ResetSelectedConnTypeCapabilities()
    {
        Interlocked.Increment(ref _connTypeCapsVersion);
        ActiveTargetCapabilities = CurrentTargetKey == SavedTargetKey && GateLogin?.Capabilities is { } savedCaps
            ? new TargetCapabilitiesResult(CurrentTargetKey, TargetCapabilitiesState.READY, savedCaps)
            : null;
    }

    /// <summary>
    /// Ensures <see cref="ActiveTargetCapabilities"/> matches <see cref="CurrentTargetKey"/>.
    /// Restores saved capabilities immediately when returning to <see cref="SavedTargetKey"/>;
    /// otherwise starts a request when there is no pending or ready answer (or always when
    /// <paramref name="force"/> is true).
    /// </summary>
    public void SyncTargetCapabilitiesForCurrentTarget(bool force = false)
    {
        if (CurrentTargetKey == SavedTargetKey)
        {
            ResetSelectedConnTypeCapabilities();
            return;
        }

        if (!force
            && ActiveMatchedTarget is { State: TargetCapabilitiesState.PENDING or TargetCapabilitiesState.READY })
        {
            return;
        }

        _ = FetchSelectedConnTypeCapabilitiesAsync(
            LoginDraft.ConnType,
            LoginDraft.BoardModel,
            LoginDraft.BoardRevision,
            LoginDraft.MemPlus);
    }

    public async Task<bool?> FetchSelectedConnTypeCapabilitiesAsync(
        string connType,
        string? boardModel = null,
        string? boardRevision = null,
        string? memPlus = null,
        CancellationToken ct = default)
    {
        var phone = GatePhone;
        var key = new TargetCapabilitiesKey(
            SystemFamily,
            ConnTypeHelper.Normalize(connType),
            boardModel?.Trim() ?? string.Empty,
            boardRevision?.Trim() ?? string.Empty,
            memPlus?.Trim() ?? string.Empty);

        if (key == SavedTargetKey && GateLogin?.Capabilities is { } savedCaps)
        {
            Interlocked.Increment(ref _connTypeCapsVersion);
            ActiveTargetCapabilities = new TargetCapabilitiesResult(key, TargetCapabilitiesState.READY, savedCaps);
            return savedCaps.SupportsDkCloud;
        }

        var version = Interlocked.Increment(ref _connTypeCapsVersion);
        ActiveTargetCapabilities = new TargetCapabilitiesResult(key, TargetCapabilitiesState.PENDING);

        try
        {
            var reply = await _api.GetGateCapabilitiesAsync(
                key.SystemFamily,
                key.ConnType,
                fallbackConnType: false,
                string.IsNullOrEmpty(key.BoardModel) ? null : key.BoardModel,
                string.IsNullOrEmpty(key.BoardRevision) ? null : key.BoardRevision,
                string.IsNullOrEmpty(key.MemPlus) ? null : key.MemPlus,
                ct);
            if (version != Volatile.Read(ref _connTypeCapsVersion)
                || !string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
                return null;
            }

            ActiveTargetCapabilities = new TargetCapabilitiesResult(key, TargetCapabilitiesState.READY, reply.Capabilities);
            return reply.Capabilities.SupportsDkCloud;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (version == Volatile.Read(ref _connTypeCapsVersion))
            {
                ActiveTargetCapabilities = null;
            }

            return null;
        }
        catch (Exception ex)
        {
            if (version == Volatile.Read(ref _connTypeCapsVersion)
                && string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
                ActiveTargetCapabilities = new TargetCapabilitiesResult(key, TargetCapabilitiesState.FAILED, Error: ex.Message);
            }

            return null;
        }
    }

    [ObservableProperty]
    public partial IReadOnlyList<DkCloudDiscoverSystemDto> DkCloudSystems { get; set; } = [];

    public string? SelectedDkCloudSystemId
    {
        get => LoginDraft.DkCloudEntrySystemId;
        set
        {
            LoginDraft.SetDkCloudEntrySystemId(value);
            OnPropertyChanged();
        }
    }

    [ObservableProperty]
    public partial bool IsDiscoveringDkCloud { get; set; }

    [ObservableProperty]
    public partial string? DkCloudDiscoverError { get; set; }

    public string? LoginBaselineError => LoginDraft.ReloadError;

    /// <summary>
    /// Refreshes only <c>GET /api/gates/{phone}/login</c> through <see cref="LoginResource"/>
    /// without reloading unrelated settings tabs or clearing user edits in <see cref="LoginDraft"/>.
    /// </summary>
    public async Task<bool> RefreshGateLoginOnlyAsync(CancellationToken ct = default)
    {
        var phone = GatePhone;
        if (string.IsNullOrWhiteSpace(phone))
        {
            return false;
        }

        var owner = _activeResources;
        var status = await owner.Login.LoadWithStatusAsync(ct);
        if (!ReferenceEquals(_activeResources, owner) || !string.Equals(GatePhone, phone, StringComparison.Ordinal))
        {
            return false;
        }

        if (status == ResourceLoadStatus.Loaded)
        {
            if (!_resourcesAttached && owner.Login.Snapshot is { } s)
            {
                ApplyLoginSnapshot(s);
            }

            OnPropertyChanged(nameof(LoginBaselineError));
            return true;
        }

        if (status == ResourceLoadStatus.Failed)
        {
            LoginDraft.ReloadFailed(owner.Login.LoadError);
            OnPropertyChanged(nameof(LoginBaselineError));
        }

        return false;
    }

    public void ClearDkCloudDiscovery()
    {
        Interlocked.Increment(ref _dkCloudDiscoverVersion);
        DkCloudSystems = [];
        LoginDraft.SetDkCloudEntrySystemId(null);
        DkCloudDiscoverError = null;
        IsDiscoveringDkCloud = false;
        OnPropertyChanged(nameof(SelectedDkCloudSystemId));
    }

    public async Task<IReadOnlyList<DkCloudDiscoverSystemDto>?> DiscoverDkCloudForGateAsync(
        string? dksUser = null,
        string? dksPassword = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(GatePhone) || !CanEnableOrDiscoverSelectedDkCloud)
        {
            return null;
        }

        var version = Interlocked.Increment(ref _dkCloudDiscoverVersion);
        var phone = GatePhone;
        IsDiscoveringDkCloud = true;
        DkCloudDiscoverError = null;
        DkCloudSystems = [];
        LoginDraft.SetDkCloudEntrySystemId(null);
        OnPropertyChanged(nameof(SelectedDkCloudSystemId));

        try
        {
            var request = new EditGateDkCloudDiscoverRequest(
                string.IsNullOrWhiteSpace(dksUser) ? null : dksUser.Trim(),
                string.IsNullOrEmpty(dksPassword) ? null : dksPassword);
            var reply = await _api.DiscoverDkCloudForGateAsync(phone, request, ct);
            if (version != Volatile.Read(ref _dkCloudDiscoverVersion)
                || !string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
                return null;
            }

            DkCloudSystems = reply.Systems;
            LoginDraft.SetDkCloudEntrySystemId(DkCloudHelper.GetPreselectedSystemId(reply.Systems));
            OnPropertyChanged(nameof(SelectedDkCloudSystemId));
            return reply.Systems;
        }
        catch (OperationCanceledException)
        {
            if (version == Volatile.Read(ref _dkCloudDiscoverVersion))
            {
                IsDiscoveringDkCloud = false;
            }

            return null;
        }
        catch (Exception ex)
        {
            if (version == Volatile.Read(ref _dkCloudDiscoverVersion)
                && string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
                DkCloudDiscoverError = ex.Message;
            }

            return null;
        }
        finally
        {
            if (version == Volatile.Read(ref _dkCloudDiscoverVersion))
            {
                IsDiscoveringDkCloud = false;
            }
        }
    }

    public int MaxRelays => Capabilities.MaxRelays;

    public bool HasLoadedOpenableRelays { get; private set; }

    public void ApplyOpenableRelays(IReadOnlyList<int>? openableRelays)
    {
        var nextLoaded = openableRelays is not null;
        var nextRelays = openableRelays ?? [];
        var loadedChanged = HasLoadedOpenableRelays != nextLoaded;
        var listChanged = !OpenableRelays.SequenceEqual(nextRelays);
        HasLoadedOpenableRelays = nextLoaded;
        OpenableRelays = nextRelays;
        if (loadedChanged)
        {
            OnPropertyChanged(nameof(HasLoadedOpenableRelays));
        }

        if (listChanged && ReferenceEquals(OpenableRelays, nextRelays))
        {
            OnPropertyChanged(nameof(OpenableRelays));
        }
    }

    public string AllowedPortsHint => ConnTypeHelper.FormatAllowedPortsHint(Transports, SystemFamily);

    /// <summary>True while a residents pull checks a new master code or connection type (HTTP 202 from the login save).</summary>
    [ObservableProperty]
    public partial bool IsGateLoginChecking { get; set; }

    /// <summary>Delay between gate job polls while a login check runs.</summary>
    public TimeSpan GateLoginCheckPollInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Longest time a login check is polled before the user is told to look at the gate job.</summary>
    public TimeSpan GateLoginCheckTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Connection types the server offers, always including the gate's saved type.</summary>
    public IReadOnlyList<ConnTypeOption> ConnTypeOptions
    {
        get
        {
            var current = GateLogin?.ConnType;
            return ConnTypeHelper.GetAvailableOptions(Transports, current, Capabilities.AllowedConnTypes);
        }
    }

    public string GateConnTypeLabel => ConnTypeHelper.GetLabel(GateLogin?.ConnType);

    /// <summary>False when the gate's connection type has no live relays, so Buzz Me In cannot work.</summary>
    public bool LiveRelaysSupported => Capabilities.LiveRelays;

    public string LiveRelaysUnavailableNote =>
        LiveRelaysSupported
            ? string.Empty
            : ConnTypeHelper.GetLiveRelaysUnavailableNote(
                GateLogin?.ConnType ?? FallbackGate?.ConnType,
                SystemFamily,
                Capabilities.LiveRelaysReason,
                BoardRevision,
                Capabilities.LiveRelaysMessage);

    /// <summary>False when the gate is synced from a desktop browser via Web Serial (Local RS-232).</summary>
    public bool SupportsServerInitiated => Capabilities.ServerInitiated;

    [ObservableProperty]
    public partial IReadOnlyList<int> OpenableRelays { get; set; } = [];

    [ObservableProperty]
    public partial GatePrefsDto? Prefs { get; set; }


    public bool PortalAllowSocialLogin => GetEffectivePortalBool("allowSocialLogin");

    public bool RepeatedDeniedEnabled => GetEffectiveAlertRuleEnabled();

    public int RepeatedDeniedThreshold => GetEffectiveAlertRuleThreshold();

    public int RepeatedDeniedWindowMinutes => GetEffectiveAlertRuleWindowMinutes();

    [ObservableProperty]
    public partial TestAlertReply? LastTestAlertResult { get; set; }

    [ObservableProperty]
    public partial CameraSettingsDto? Cameras { get; set; }

    [ObservableProperty]
    public partial CameraTestReply? LastCameraTest { get; set; }

    [ObservableProperty]
    public partial CreateApiKeyResponse? LastCreatedApiKey { get; set; }

    [ObservableProperty]
    public partial CreateWebhookResponse? LastCreatedWebhook { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? BannerMessage { get; set; }

    [ObservableProperty]
    public partial string? WarningMessage { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogoUri))]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    [NotifyPropertyChangedFor(nameof(HasLogo))]
    [NotifyPropertyChangedFor(nameof(HasAnyBrandingAsset))]
    public partial string? LogoUrl { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogoDarkUri))]
    [NotifyPropertyChangedFor(nameof(HasIconDark))]
    [NotifyPropertyChangedFor(nameof(HasLogo))]
    [NotifyPropertyChangedFor(nameof(HasAnyBrandingAsset))]
    public partial string? LogoDarkUrl { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BannerUri))]
    [NotifyPropertyChangedFor(nameof(HasBanner))]
    [NotifyPropertyChangedFor(nameof(HasLogo))]
    [NotifyPropertyChangedFor(nameof(HasAnyBrandingAsset))]
    public partial string? BannerUrl { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BannerDarkUri))]
    [NotifyPropertyChangedFor(nameof(HasBannerDark))]
    [NotifyPropertyChangedFor(nameof(HasLogo))]
    [NotifyPropertyChangedFor(nameof(HasAnyBrandingAsset))]
    public partial string? BannerDarkUrl { get; set; }

    [ObservableProperty]
    public partial bool SeparateIconDarkVariant { get; set; }

    [ObservableProperty]
    public partial bool SeparateBannerDarkVariant { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DirectSignIn))]
    public partial string? GateCustomDomain { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DirectSignIn))]
    public partial string? SessionHubOrigin { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DirectSignIn))]
    public partial int? SessionVerifiedGateCount { get; set; }

    public Uri? LogoUri =>
        ServerUrlHelper.ResolveBrandingImageUri(_api.CurrentSessionIdentity.ServerUrl, LogoUrl);

    public Uri? LogoDarkUri =>
        ServerUrlHelper.ResolveBrandingImageUri(_api.CurrentSessionIdentity.ServerUrl, LogoDarkUrl);

    public Uri? BannerUri =>
        ServerUrlHelper.ResolveBrandingImageUri(_api.CurrentSessionIdentity.ServerUrl, BannerUrl);

    public Uri? BannerDarkUri =>
        ServerUrlHelper.ResolveBrandingImageUri(_api.CurrentSessionIdentity.ServerUrl, BannerDarkUrl);

    public bool HasIcon => LogoUri is not null;

    public bool HasIconDark => LogoDarkUri is not null;

    public bool HasBanner => BannerUri is not null;

    public bool HasBannerDark => BannerDarkUri is not null;

    public bool HasAnyBrandingAsset => HasIcon || HasIconDark || HasBanner || HasBannerDark;

    public bool HasLogo => HasAnyBrandingAsset;

    public string? EffectiveVerifiedCustomDomain
    {
        get
        {
            if (GateDomain is not null)
            {
                return GateDomain.Domain is { } rec
                    && string.Equals(rec.Status, "verified", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(rec.Domain)
                    ? rec.Domain
                    : null;
            }

            return string.IsNullOrWhiteSpace(GateCustomDomain) ? null : GateCustomDomain;
        }
    }

    public string? EffectiveHubOrigin =>
        !string.IsNullOrWhiteSpace(GateDomain?.HubOrigin) ? GateDomain!.HubOrigin : SessionHubOrigin;

    public int? EffectiveVerifiedGateCount =>
        GateDomain?.VerifiedGateCount ?? SessionVerifiedGateCount;

    public DirectSignInContext DirectSignIn => BrandHelper.ResolveDirectSignInContext(
        EffectiveVerifiedCustomDomain,
        EffectiveHubOrigin,
        _api.CurrentSessionIdentity.ServerUrl,
        EffectiveVerifiedGateCount,
        LogoSlug);

    public ResolvedBrandUri ResolvePreviewAsset(BrandSurface surface, bool isDark) =>
        BrandHelper.ResolveBrandUri(
            _api.CurrentSessionIdentity.ServerUrl,
            surface,
            isDark,
            LogoUrl,
            SeparateIconDarkVariant ? LogoDarkUrl : null,
            BannerUrl,
            SeparateBannerDarkVariant ? BannerDarkUrl : null,
            LogoMode);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReplaceGateName))]
    public partial string LogoMode { get; set; } = "with_name";

    public bool ReplaceGateName
    {
        get => string.Equals(LogoMode, "replace_name", StringComparison.OrdinalIgnoreCase);
        set
        {
            var next = value ? "replace_name" : "with_name";
            if (!string.Equals(LogoMode, next, StringComparison.Ordinal))
            {
                LogoMode = next;
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DirectSignIn))]
    public partial string LogoSlug { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool LogoBusy { get; set; }

    [ObservableProperty]
    public partial string? LogoStatusMessage { get; set; }

    [ObservableProperty]
    public partial string? LogoErrorMessage { get; set; }

    public void ApplySessionContext(SessionResponse? session)
    {
        SessionHubOrigin = session?.HubOrigin;
        SessionVerifiedGateCount = session?.VerifiedGateCount;
        Transports = session?.Transports;
        BoardModels = session?.BoardModels ?? [];
        BoardRevisions = session?.BoardRevisions ?? [];
    }

    /// <summary>
    /// Returns a user-facing error when the login change leaves the gate without the link fields its connection type
    /// needs (values not given fall back to the saved ones when the type is unchanged or stays a DKS Cloud type), or null when it can be sent.
    /// </summary>
    public string? GetGateLoginValidationError(GateLoginUpdateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var savedType = ConnTypeHelper.Normalize(GateLogin?.ConnType);
        var targetType = string.IsNullOrWhiteSpace(request.ConnType) ? savedType : ConnTypeHelper.Normalize(request.ConnType);
        if (Capabilities.AllowedConnTypes.Count > 0
            && !string.Equals(targetType, savedType, StringComparison.Ordinal)
            && !Capabilities.AllowedConnTypes.Contains(targetType))
        {
            return $"{ConnTypeHelper.GetLabel(targetType)} is not supported for {SystemFamilies.FamilyShortLabel(SystemFamily)} gates.";
        }

        var saved = targetType == savedType
            || (!ConnTypeHelper.IsDirect(targetType) && !ConnTypeHelper.IsClient(targetType)
                && !ConnTypeHelper.IsDirect(savedType) && !ConnTypeHelper.IsClient(savedType))
            ? GateLogin
            : null;

        static bool Has(string? value) => !string.IsNullOrWhiteSpace(value);

        switch (targetType)
        {
            case ConnTypes.LocalSerial:
                if (Has(request.MasterCode))
                {
                    return ConnTypeHelper.LocalSerialMasterCodeError;
                }

                if (AvailableSerialBauds.Count == 0)
                {
                    return ConnTypeHelper.NoSerialBaudAvailableError;
                }

                return request.SerialBaud is { } localBaud && !AvailableSerialBauds.Contains(localBaud)
                    ? $"Serial baud rate must be {string.Join(" or ", AvailableSerialBauds)}."
                    : null;
            case ConnTypes.NetworkTcp:
                if (!Has(request.NetHost ?? saved?.NetHost))
                {
                    return "Gate host is required for a network link.";
                }

                return request.NetPort is < 1 or > 65535 ? "Gate port must be a whole number from 1 to 65535." : null;
            case ConnTypes.Rs232:
                if (!Has(request.SerialDevice ?? saved?.SerialDevice))
                {
                    return "Serial device is required for an RS-232 link (e.g. COM3 or /dev/ttyUSB0).";
                }

                if (AvailableSerialBauds.Count == 0)
                {
                    return ConnTypeHelper.NoSerialBaudAvailableError;
                }

                return request.SerialBaud is { } baud && !AvailableSerialBauds.Contains(baud)
                    ? $"Serial baud rate must be {string.Join(" or ", AvailableSerialBauds)}."
                    : null;
            case ConnTypes.SerialBridge:
                // A bridge must already be claimed for this gate (Claim bridge below); the choice is sent as bridgeDevice.
                return Has(request.BridgeDevice) || Snapshot(Bridges).Any(b => !b.IsRevoked)
                    ? null
                    : "Claim a bridge first";
            default:
                if (!Has(request.DksUser ?? saved?.DksUser))
                {
                    return "DKS Cloud username is required.";
                }

                return GateLogin is not null && string.IsNullOrEmpty(request.DksPassword) && saved?.DksPasswordSet != true
                    ? "DKS Cloud password is required."
                    : null;
        }
    }

    public void ApplyGateBranding(GateInfoDto? gate)
    {
        _activeGate = gate;
        if (gate is null)
        {
            IsAdmin = true;
            LogoUrl = null;
            LogoDarkUrl = null;
            BannerUrl = null;
            BannerDarkUrl = null;
            SeparateIconDarkVariant = false;
            SeparateBannerDarkVariant = false;
            GateCustomDomain = null;
            LogoMode = "with_name";
            LogoSlug = string.Empty;
            NotifyGateCapabilitiesChanged();
            return;
        }

        IsAdmin = string.Equals(gate.Role, "admin", StringComparison.OrdinalIgnoreCase);
        LogoUrl = gate.LogoUrl;
        LogoDarkUrl = gate.LogoDarkUrl;
        BannerUrl = gate.BannerUrl;
        BannerDarkUrl = gate.BannerDarkUrl;
        SeparateIconDarkVariant = !string.IsNullOrWhiteSpace(gate.LogoDarkUrl);
        SeparateBannerDarkVariant = !string.IsNullOrWhiteSpace(gate.BannerDarkUrl);
        GateCustomDomain = gate.CustomDomain;
        LogoMode = string.IsNullOrWhiteSpace(gate.LogoMode) ? "with_name" : gate.LogoMode;
        LogoSlug = gate.LogoSlug ?? string.Empty;
        NotifyGateCapabilitiesChanged();
    }

    public void InvalidateCache()
    {
        _loadedGatePhone = null;
        _loadedSession = default;
        _loadScope.CancelActive();
        _activeResources.Cameras.Reset(GatePhone);
        _activeResources.GateEmail.Reset(GatePhone);
        IsLoading = false;
        ClearDkCloudDiscovery();
        ResetSelectedConnTypeCapabilities();
        LoginDraft.Reset(null);
        GateConfigDraft.Clear();
        PortalDraft.Clear();
        AlertsDraft.Clear();
        DeviceAssociationRows.Clear();
        AlertRecipientRows.Clear();
        ClearBridgeClaimAssignSilently();
        PortalDroppedEditsNotice = null;
        AlertsDroppedEditsNotice = null;
        DeviceAssociationDroppedEditsNotice = null;
        LoginDroppedEditsNotice = null;
        Prefs = _activeResources.Prefs.Data;
        Cameras = null;
        LastCameraTest = null;
        ResetGateEmailLocalState();
        NotifyRowVersionsChanged();
        OnPropertyChanged(nameof(LoginBaselineError));
        OnPropertyChanged(nameof(PrefsLoadError));
        OnPropertyChanged(nameof(HasPrefsLoadError));
        NotifyCamerasStatusChanged();
        NotifyGateEmailStatusChanged();
    }

    /// <summary>Refreshes only <c>GET /api/gates/{phone}/prefs</c> through <see cref="PrefsResource"/>.</summary>
    public async Task<bool> RefreshPrefsOnlyAsync(CancellationToken ct = default)
    {
        var phone = GatePhone;
        if (string.IsNullOrWhiteSpace(phone))
        {
            return false;
        }

        var ok = await _activeResources.Prefs.LoadAsync(ct);
        OnPropertyChanged(nameof(PrefsLoadError));
        OnPropertyChanged(nameof(HasPrefsLoadError));
        return ok;
    }

    /// <summary>
    /// Activates a Serial Bridge through the revision-bound login save flow using only the
    /// connection type and chosen bridge.
    /// </summary>
    public Task<SaveGateLoginResult> ActivateBridgeAsync(string bridgeId, string? basedOn, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bridgeId);
        if (string.IsNullOrWhiteSpace(basedOn))
        {
            ErrorMessage = "Cannot activate a bridge until connection settings are loaded. Retry loading first.";
            return Task.FromResult(SaveGateLoginResult.Failed);
        }

        var req = new GateLoginUpdateRequest(
            dksUser: null,
            connType: ConnTypes.SerialBridge,
            bridgeDevice: bridgeId,
            expectedRevision: basedOn);
        return SaveGateLoginAsync(req, ct);
    }

    /// <summary>Returns true when <paramref name="gatePhone"/> has already completed a load for the active session.</summary>
    public bool IsLoadedForGate(string gatePhone) =>
        string.Equals(_loadedGatePhone, gatePhone, StringComparison.Ordinal)
        && _loadedSession == _api.CurrentSessionIdentity;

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

        if (!string.Equals(_loadedGatePhone, targetPhone, StringComparison.Ordinal) || _loadedSession != session)
        {
            _loadedGatePhone = null;
            LogoStatusMessage = null;
            LogoErrorMessage = null;
            SsoStatusMessage = null;
            SsoErrorMessage = null;
            LastSsoTestResult = null;
            SsoCallbackBaseUrl = string.Empty;
            ViewModelSyncHelper.SafeReplace(_syncLock, GateSsoProviders, null);
            ResetBridgeState();
            GateDomain = null;
            DomainInput = string.Empty;
            DomainError = null;
            DomainStatusMessage = null;
            if (_loadedSession != default && _loadedSession != session)
            {
                _activeResources.Cameras.Reset(targetPhone);
                _activeResources.GateEmail.Reset(targetPhone);
            }

            if (_activeResources.Cameras.Snapshot is { } cachedCameras)
            {
                ApplyCamerasSnapshot(cachedCameras);
            }
            else
            {
                Cameras = null;
            }

            LastCameraTest = null;
            if (_activeResources.GateEmail.Snapshot is { } cachedEmail)
            {
                ApplyGateEmailSnapshot(cachedEmail);
            }
            else
            {
                ResetGateEmailLocalState();
            }

            NotifyCamerasStatusChanged();
            NotifyGateEmailStatusChanged();
            ClearDkCloudDiscovery();
            ResetSelectedConnTypeCapabilities();
            GateLogin = null;
            if (!string.Equals(MatchedGate?.PhoneNumber, targetPhone, StringComparison.Ordinal))
            {
                MatchedGate = null;
            }

            var hasLoadedRelays = MatchesCurrentGate(_activeGate) && _activeGate?.OpenableRelays is not null;
            ApplyOpenableRelays(hasLoadedRelays ? _activeGate!.OpenableRelays : null);
            ApiKeyScopes = [];
            AvailableWebhookEventsError = null;
            ViewModelSyncHelper.SafeReplace(_syncLock, AvailableWebhookEvents, null);
        }

        var (loadCts, version) = _loadScope.Begin(ct);
        var loadToken = loadCts.Token;

        IsLoading = true;
        ErrorMessage = null;

        try
        {
            var loginTask = _activeResources.Login.LoadWithStatusAsync(loadToken);
            var usersTask = TryApiCallAsync(() => _api.GetGateUsersAsync(targetPhone, loadToken), loadToken);
            var shareInvitesTask = IsAdmin
                ? TryApiCallAsync(() => _api.ListGateShareInvitesAsync(targetPhone, loadToken), loadToken)
                : Task.FromResult<ShareInvitesResponse?>(null);
            var prefsTask = _activeResources.Prefs.LoadWithStatusAsync(loadToken);
            var camerasTask = _activeResources.Cameras.LoadWithStatusAsync(loadToken);
            var apiKeysTask = TryApiCallAsync(() => _api.GetApiKeysAsync(targetPhone, loadToken), loadToken);
            var versionTask = TryApiCallAsync(() => _api.GetVersionAsync(loadToken), loadToken);
            var webhooksTask = TryApiCallAsync(() => _api.GetWebhooksAsync(targetPhone, loadToken), loadToken);
            var reportsTask = TryApiCallAsync(() => _api.GetSuspiciousReportsAsync(targetPhone, loadToken), loadToken);
            var requestsTask = TryApiCallAsync(() => _api.GetAdminResidentRequestsAsync(targetPhone, loadToken), loadToken);
            var residentsTask = TryApiCallAsync(() => _api.GetResidentsAsync(targetPhone, loadToken), loadToken);
            var gatesTask = TryApiCallAsync(() => _api.ListGatesAsync(loadToken), loadToken);
            var ssoTask = IsAdmin
                ? TryApiCallAsync(() => _api.GetGateSsoProvidersAsync(targetPhone, loadToken), loadToken)
                : Task.FromResult<GateSsoListReply?>(null);
            var domainTask = IsAdmin
                ? TryApiCallAsync(() => _api.GetGateDomainAsync(targetPhone, loadToken), loadToken)
                : Task.FromResult<GateDomainReply?>(null);
            var emailTask = IsAdmin
                ? _activeResources.GateEmail.LoadWithStatusAsync(loadToken)
                : Task.FromResult(ResourceLoadStatus.Superseded);

            await Task.WhenAll(
                loginTask,
                usersTask,
                shareInvitesTask,
                prefsTask,
                camerasTask,
                apiKeysTask,
                versionTask,
                webhooksTask,
                reportsTask,
                requestsTask,
                residentsTask,
                gatesTask,
                ssoTask,
                domainTask,
                emailTask);

            if (loadToken.IsCancellationRequested || !_loadScope.IsCurrent(version))
            {
                return;
            }

            if (loginTask.Result == ResourceLoadStatus.Loaded)
            {
                if (!_resourcesAttached && _activeResources.Login.Snapshot is { } ls)
                {
                    ApplyLoginSnapshot(ls);
                }
            }
            else if (loginTask.Result == ResourceLoadStatus.Failed && _activeResources.Login.LoadError is { } loginErr)
            {
                LoginDraft.ReloadFailed(loginErr);
                OnPropertyChanged(nameof(LoginBaselineError));
            }

            if (prefsTask.Result == ResourceLoadStatus.Loaded && !_resourcesAttached && _activeResources.Prefs.Snapshot is { } ps)
            {
                ApplyPrefsSnapshot(ps);
            }

            OnPropertyChanged(nameof(PrefsLoadError));
            OnPropertyChanged(nameof(HasPrefsLoadError));

            if (camerasTask.Result == ResourceLoadStatus.Loaded
                && !_resourcesAttached
                && _activeResources.Cameras.Snapshot is { } cs)
            {
                ApplyCamerasSnapshot(cs);
            }

            NotifyCamerasStatusChanged();
            if (residentsTask.Result is { DirDigits: > 0 } resReply)
            {
                DirDigits = resReply.DirDigits;
            }

            var matchedGate = gatesTask.Result?.Gates.FirstOrDefault(
                g => string.Equals(g.PhoneNumber, targetPhone, StringComparison.Ordinal));
            if (matchedGate is not null)
            {
                MatchedGate = matchedGate;
                ApplyOpenableRelays(matchedGate.OpenableRelays);
                ApplyGateBranding(matchedGate);
            }

            ViewModelSyncHelper.SafeReplace(_syncLock, GateUsers, usersTask.Result?.Users);
            ViewModelSyncHelper.SafeReplace(_syncLock, PendingShareInvites, shareInvitesTask.Result?.Invites);
            ViewModelSyncHelper.SafeReplace(_syncLock, ApiKeys, apiKeysTask.Result?.ApiKeys);
            ApiKeyScopes = versionTask.Result?.ApiKeyScopes ?? [];
            ReplaceWebhooks(webhooksTask.Result);
            ViewModelSyncHelper.SafeReplace(_syncLock, SuspiciousReports, reportsTask.Result?.Reports);
            ViewModelSyncHelper.SafeReplace(_syncLock, ResidentRequests, requestsTask.Result?.Requests);
            if (IsAdmin)
            {
                ApplyGateSsoList(ssoTask.Result);
                GateDomain = domainTask.Result;
                DomainInput = GateDomain?.Domain?.Domain ?? string.Empty;
                if (emailTask.Result == ResourceLoadStatus.Loaded
                    && !_resourcesAttached
                    && _activeResources.GateEmail.Snapshot is { } es)
                {
                    ApplyGateEmailSnapshot(es);
                }

                NotifyGateEmailStatusChanged();
            }
            else
            {
                ApplyGateSsoList(null);
                GateDomain = null;
                DomainInput = string.Empty;
                if (IsCurrentGateSession(targetPhone, session))
                {
                    _activeResources.GateEmail.Reset(targetPhone);
                    ApplyGateEmailSettings(null);
                    NotifyGateEmailStatusChanged();
                }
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
                _loadedGatePhone = null;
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

    public async Task<SaveGateLoginResult> SaveGateLoginAsync(GateLoginUpdateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return SaveGateLoginResult.Failed;
        }

        var validationError = GetGateLoginValidationError(request);
        if (validationError is not null)
        {
            BannerMessage = null;
            WarningMessage = null;
            ErrorMessage = validationError;
            LoginDraft.SaveFailed();
            return SaveGateLoginResult.Failed;
        }

        IsBusy = true;
        ErrorMessage = null;
        WarningMessage = null;
        BannerMessage = null;

        var phone = GatePhone;
        var owner = _activeResources;
        var basedOn = !string.IsNullOrWhiteSpace(request.ExpectedRevision)
            ? request.ExpectedRevision
            : _displayedLoginRevision;
        bool IsSameOwner() => ReferenceEquals(_activeResources, owner) && string.Equals(GatePhone, phone, StringComparison.Ordinal);

        var submissionId = Guid.NewGuid();
        _pendingLoginSubmission = (submissionId, request);
        LoginDraft.ClearDroppedEditsNotice();
        try
        {
            var save = await owner.SaveLoginAsync(request, basedOn, submissionId, ct);
            if (!IsSameOwner())
            {
                return SaveGateLoginResult.Failed;
            }

            if (!save.Succeeded || save.Reply is not { } reply)
            {
                _pendingLoginSubmission = null;
                LoginDraft.SaveFailed();
                SurfaceDroppedLoginEditsNotice();
                ErrorMessage = save.ErrorMessage;
                OnPropertyChanged(nameof(LoginBaselineError));
                if (save.WasConflict && !save.Reloaded)
                {
                    // Refresh only RelayHolds on non-revision 409 so unsaved form state and the refusal message remain intact.
                    var refreshed = await TryApiCallAsync(() => _api.GetGateLoginAsync(phone, ct), ct);
                    if (refreshed is not null && IsSameOwner())
                    {
                        RelayHolds = refreshed.RelayHolds;
                    }
                }

                return SaveGateLoginResult.Failed;
            }

            if (!reply.Checking)
            {
                // 200 reply was already adopted by owner.SaveLoginAsync when reply.Login was non-null.
                if (reply.Login is { } committedLogin)
                {
                    if (!_resourcesAttached && owner.Login.Snapshot is { } s)
                    {
                        ApplyLoginSnapshot(s);
                    }

                    BannerMessage = "Gate connection updated.";
                    await ApplySavedGateConnectionToShellAsync(phone, committedLogin, ct);
                }
                else
                {
                    LoginDraft.SaveOk(null, request);
                    BannerMessage = "Gate connection updated.";
                    var status = await owner.Login.LoadWithStatusAsync(ct);
                    if (!IsSameOwner())
                    {
                        return SaveGateLoginResult.Failed;
                    }

                    if (status == ResourceLoadStatus.Loaded && owner.Login.Data is { } refreshed)
                    {
                        if (!_resourcesAttached && owner.Login.Snapshot is { } s)
                        {
                            ApplyLoginSnapshot(s);
                        }

                        await ApplySavedGateConnectionToShellAsync(phone, refreshed, ct);
                    }
                    else if (status == ResourceLoadStatus.Failed)
                    {
                        LoginDraft.ReloadFailed("Saved, but could not refresh connection settings.");
                    }
                }

                OnPropertyChanged(nameof(LoginBaselineError));
                if (!IsSameOwner())
                {
                    return SaveGateLoginResult.Failed;
                }

                GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
                return SaveGateLoginResult.Committed;
            }

            // HTTP 202: partial profile commit was already adopted by owner.SaveLoginAsync.
            if (reply.Login is not null && !_resourcesAttached && owner.Login.Snapshot is { } partialSnap)
            {
                ApplyLoginSnapshot(partialSnap);
            }

            IsGateLoginChecking = true;
            BannerMessage = "Checking the new master code or connection type with a residents pull. It is saved when the pull succeeds.";
            var checkOutcome = await WaitForGateJobAsync(phone, reply.JobId, ct);
            if (!IsSameOwner())
            {
                return SaveGateLoginResult.Failed;
            }

            var checkReloadStatus = ResourceLoadStatus.Superseded;
            var result = SaveGateLoginResult.Checking;
            switch (checkOutcome.Status)
            {
                case LoginCheckStatus.Succeeded:
                    checkReloadStatus = await owner.Login.LoadAfterOwnSaveAsync(
                        new LoginSubmittedTag(submissionId, IsPartial202: false),
                        ct);
                    if (!IsSameOwner())
                    {
                        SettlePendingLoginSubmission(submissionId, succeeded: false, latestLogin: null, request);
                        return SaveGateLoginResult.Failed;
                    }

                    if (checkReloadStatus == ResourceLoadStatus.Loaded && !_resourcesAttached && owner.Login.Snapshot is { } s)
                    {
                        ApplyLoginSnapshot(s);
                    }

                    // Settle independently of whether the tagged GET or a concurrent ordinary GET won.
                    SettlePendingLoginSubmission(
                        submissionId,
                        succeeded: true,
                        checkReloadStatus == ResourceLoadStatus.Failed ? null : owner.Login.Data,
                        request);

                    if (checkReloadStatus == ResourceLoadStatus.Failed)
                    {
                        if (LoginDraft.Saved is { } confirmed)
                        {
                            GateLogin = confirmed;
                            OnPropertyChanged(nameof(LoginDraftVersion));
                        }

                        LoginDraft.ReloadFailed("Gate login saved, but could not refresh connection settings.");
                    }

                    var committedLabel = ConnTypeHelper.GetLabel(LoginDraft.Saved?.ConnType ?? LoginDraft.ConnType);
                    BannerMessage = $"Gate login saved. Connection type: {committedLabel}.";
                    result = SaveGateLoginResult.Committed;
                    break;

                case LoginCheckStatus.Failed:
                    // End submission first so a foreign revision adopted during or after the check
                    // clears submitted secrets, while same-revision failures after a 202 partial
                    // commit still preserve the user's secret for retry.
                    SettlePendingLoginSubmission(submissionId, succeeded: false, latestLogin: null, request);
                    checkReloadStatus = await owner.Login.LoadWithStatusAsync(ct);
                    if (!IsSameOwner())
                    {
                        return SaveGateLoginResult.Failed;
                    }

                    if (checkReloadStatus == ResourceLoadStatus.Loaded && !_resourcesAttached && owner.Login.Snapshot is { } fs)
                    {
                        ApplyLoginSnapshot(fs);
                    }

                    BannerMessage = null;
                    ErrorMessage = string.IsNullOrWhiteSpace(checkOutcome.Job?.Error)
                        ? "Not saved: the residents pull failed."
                        : $"Not saved: {checkOutcome.Job.Error}";
                    result = SaveGateLoginResult.Failed;
                    break;

                case LoginCheckStatus.Unknown:
                    SettlePendingLoginSubmission(submissionId, succeeded: false, latestLogin: null, request);
                    checkReloadStatus = await owner.Login.LoadWithStatusAsync(ct);
                    if (!IsSameOwner())
                    {
                        return SaveGateLoginResult.Failed;
                    }

                    if (checkReloadStatus == ResourceLoadStatus.Loaded && !_resourcesAttached && owner.Login.Snapshot is { } us)
                    {
                        ApplyLoginSnapshot(us);
                    }

                    BannerMessage = null;
                    var reloadedNote = checkReloadStatus == ResourceLoadStatus.Loaded
                        ? " Connection settings were reloaded."
                        : string.Empty;
                    WarningMessage = string.IsNullOrWhiteSpace(LoginDraft.DroppedEditsNotice)
                        ? $"Could not confirm whether the check finished.{reloadedNote}"
                        : $"Could not confirm whether the check finished.{reloadedNote} {LoginDraft.DroppedEditsNotice}";
                    result = SaveGateLoginResult.Failed;
                    break;

                case LoginCheckStatus.StillRunning:
                    SettlePendingLoginSubmission(submissionId, succeeded: false, latestLogin: null, request);
                    checkReloadStatus = await owner.Login.LoadWithStatusAsync(ct);
                    if (!IsSameOwner())
                    {
                        return SaveGateLoginResult.Failed;
                    }

                    if (checkReloadStatus == ResourceLoadStatus.Loaded && !_resourcesAttached && owner.Login.Snapshot is { } rs)
                    {
                        ApplyLoginSnapshot(rs);
                    }

                    BannerMessage = "The check is still running. See the gate job for progress.";
                    result = SaveGateLoginResult.Checking;
                    break;
            }

            if (checkReloadStatus == ResourceLoadStatus.Failed && checkOutcome.Status != LoginCheckStatus.Succeeded)
            {
                LoginDraft.ReloadFailed("Could not refresh connection settings after check.");
            }

            OnPropertyChanged(nameof(LoginBaselineError));
            if (checkReloadStatus == ResourceLoadStatus.Loaded && owner.Login.Data is { } reloadedLogin)
            {
                await ApplySavedGateConnectionToShellAsync(phone, reloadedLogin, ct);
            }

            if (result == SaveGateLoginResult.Committed)
            {
                GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
            }

            return result;
        }
        catch (Exception ex)
        {
            SettlePendingLoginSubmission(submissionId, succeeded: false, latestLogin: null, request);
            if (IsSameOwner())
            {
                ErrorMessage = ex.Message;
            }

            return SaveGateLoginResult.Failed;
        }
        finally
        {
            SettlePendingLoginSubmission(submissionId, succeeded: false, latestLogin: null, request);
            IsGateLoginChecking = false;
            IsBusy = false;
        }
    }

    private void SettlePendingLoginSubmission(
        Guid submissionId,
        bool succeeded,
        GateLoginDto? latestLogin,
        GateLoginUpdateRequest request)
    {
        if (_pendingLoginSubmission?.Id != submissionId)
        {
            return;
        }

        _pendingLoginSubmission = null;
        if (succeeded)
        {
            LoginDraft.SaveOk(latestLogin, request);
        }
        else
        {
            LoginDraft.SaveFailed();
            SurfaceDroppedLoginEditsNotice();
        }
    }

    private async Task ApplySavedGateConnectionToShellAsync(string phone, GateLoginDto login, CancellationToken ct)
    {
        if (_shell is null)
        {
            return;
        }

        try
        {
            await _shell.ApplySavedGateConnectionAsync(phone, login, ct);
        }
        catch (Exception ex)
        {
            if (string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
                WarningMessage = $"Saved the gate connection, but could not refresh relays: {ex.Message}";
            }
        }
    }

    public async Task RemoveRelayHoldRecordAsync(int relay, CancellationToken ct = default)
    {
        if (!IsAdmin || IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        var phone = GatePhone;

        try
        {
            var holds = await _api.RemoveRelayHoldRecordAsync(phone, relay, ct);
            if (string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
                RelayHolds = holds;
                BannerMessage = $"Removed hold record for relay {relay}.";
            }
        }
        catch (DoorkingApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            if (string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
                ErrorMessage = ex.Message;
            }

            var refreshed = await TryApiCallAsync(() => _api.GetGateLoginAsync(phone, ct), ct);
            if (refreshed is not null && string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
                RelayHolds = refreshed.RelayHolds;
            }
        }
        catch (Exception ex)
        {
            if (string.Equals(GatePhone, phone, StringComparison.Ordinal))
            {
                ErrorMessage = ex.Message;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private enum LoginCheckStatus
    {
        Succeeded,
        Failed,
        Unknown,
        StillRunning,
    }

    private readonly record struct LoginCheckOutcome(LoginCheckStatus Status, JobDto? Job);

    private async Task<LoginCheckOutcome> WaitForGateJobAsync(string phone, string? expectedJobId, CancellationToken ct)
    {
        const int maxConsecutivePollErrors = 10;
        var deadline = DateTimeOffset.UtcNow + GateLoginCheckTimeout;
        var consecutiveErrors = 0;
        var hasExpectedId = !string.IsNullOrWhiteSpace(expectedJobId);
        var firstCheck = true;

        while (true)
        {
            if (!firstCheck)
            {
                if (DateTimeOffset.UtcNow >= deadline)
                {
                    return new LoginCheckOutcome(LoginCheckStatus.StillRunning, null);
                }

                await Task.Delay(GateLoginCheckPollInterval, ct);
            }

            firstCheck = false;
            JobDto? job;
            try
            {
                job = await _api.GetJobAsync(phone, ct);
                consecutiveErrors = 0;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                consecutiveErrors++;
                if (consecutiveErrors >= maxConsecutivePollErrors)
                {
                    return new LoginCheckOutcome(LoginCheckStatus.Unknown, null);
                }

                continue;
            }

            if (job is null)
            {
                return new LoginCheckOutcome(LoginCheckStatus.Unknown, null);
            }

            var state = job.State ?? string.Empty;
            if (hasExpectedId)
            {
                if (!string.Equals(job.Id, expectedJobId, StringComparison.Ordinal))
                {
                    return new LoginCheckOutcome(LoginCheckStatus.Unknown, job);
                }

                if (string.Equals(state, "running", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (string.Equals(state, "done", StringComparison.OrdinalIgnoreCase))
                {
                    return new LoginCheckOutcome(LoginCheckStatus.Succeeded, job);
                }

                if (string.Equals(state, "failed", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(state, "error", StringComparison.OrdinalIgnoreCase))
                {
                    return new LoginCheckOutcome(LoginCheckStatus.Failed, job);
                }

                return new LoginCheckOutcome(LoginCheckStatus.Unknown, job);
            }

            // Fallback when server omits jobId.
            if (string.Equals(state, "running", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(state, "done", StringComparison.OrdinalIgnoreCase))
            {
                return new LoginCheckOutcome(LoginCheckStatus.Succeeded, job);
            }

            if (string.Equals(state, "failed", StringComparison.OrdinalIgnoreCase)
                || string.Equals(state, "error", StringComparison.OrdinalIgnoreCase))
            {
                return new LoginCheckOutcome(LoginCheckStatus.Failed, job);
            }

            return new LoginCheckOutcome(LoginCheckStatus.Unknown, job);
        }
    }

    public async Task<CreateGateUserReply?> CreateGateUserAsync(
        CreateGateUserRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        var trimmedUser = (request.Username ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmedUser))
        {
            ErrorMessage = "Username is required.";
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        WarningMessage = null;

        try
        {
            var reply = await _api.CreateGateUserAsync(
                GatePhone,
                new CreateGateUserRequest(
                    username: trimmedUser,
                    role: string.IsNullOrWhiteSpace(request.Role) ? "readonly" : request.Role.Trim(),
                    email: string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim(),
                    password: string.IsNullOrEmpty(request.Password) ? null : request.Password),
                ct);
            ReplaceUsers(reply.Users);
            BannerMessage = reply.Invited
                ? $"Invitation sent for {trimmedUser}."
                : $"Account {trimmedUser} created.";
            return reply;
        }
        catch (Exception ex)
        {
            ErrorMessage = FormatUserMutationError(ex);
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ShareGateAsync(string username, string role, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(role))
        {
            ErrorMessage = "Username and role are required.";
            return;
        }

        var targetPhone = GatePhone;
        var session = _api.CurrentSessionIdentity;
        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.ShareGateAsync(
                targetPhone,
                new ShareGateRequest(username.Trim(), role.Trim()),
                ct);
            if (!IsCurrentGateSession(targetPhone, session))
            {
                return;
            }

            ReplaceUsers(reply.Users);
            if (reply.Invited)
            {
                await HandlePendingShareInviteAsync(targetPhone, session, reply.ShareInvite, ct);
            }
            else
            {
                BannerMessage = $"Updated gate access for {username.Trim()}.";
            }
        }
        catch (Exception ex)
        {
            if (IsCurrentGateSession(targetPhone, session))
            {
                ErrorMessage = FormatUserMutationError(ex);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task RevokeShareInviteAsync(string inviteId, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(inviteId))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.RevokeGateShareInviteAsync(GatePhone, inviteId.Trim(), ct);
            ReplacePendingShareInvites(reply.Invites);
            BannerMessage = "Share invitation revoked.";
        }
        catch (Exception ex)
        {
            ErrorMessage = FormatUserMutationError(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<UpdateGateUserReply?> UpdateGateUserAsync(
        string username,
        UpdateGateUserRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        var trimmed = username.Trim();
        var existingUser = Snapshot(GateUsers).FirstOrDefault(u =>
            string.Equals(u.Username, trimmed, StringComparison.OrdinalIgnoreCase));
        var effectiveRole = !string.IsNullOrWhiteSpace(request.Role)
            ? request.Role.Trim()
            : existingUser?.Role;
        var isResidentTarget = string.Equals(effectiveRole, "resident", StringComparison.OrdinalIgnoreCase);

        var payload = request;
        if (isResidentTarget)
        {
            var hadNonOffSso = existingUser is not null
                && (!string.Equals(existingUser.SsoMode, "off", StringComparison.OrdinalIgnoreCase)
                    || !string.IsNullOrWhiteSpace(existingUser.SsoProviderId));
            if (payload.SsoMode is not null || payload.SsoProviderId is not null || hadNonOffSso)
            {
                payload = payload with { SsoMode = "off", SsoProviderId = null };
            }
        }
        else if (payload.SsoMode is not null || payload.SsoProviderId is not null)
        {
            var normalizedMode = string.IsNullOrWhiteSpace(payload.SsoMode)
                ? null
                : payload.SsoMode.Trim().ToLowerInvariant();
            var normalizedProviderId = string.Equals(normalizedMode, "off", StringComparison.Ordinal)
                ? null
                : (string.IsNullOrWhiteSpace(payload.SsoProviderId) ? null : payload.SsoProviderId.Trim());
            payload = payload with
            {
                SsoMode = normalizedMode,
                SsoProviderId = normalizedProviderId,
            };
        }

        var targetPhone = GatePhone;
        var session = _api.CurrentSessionIdentity;
        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        WarningMessage = null;

        try
        {
            var reply = await _api.UpdateGateUserAsync(targetPhone, trimmed, payload, ct);
            if (!IsCurrentGateSession(targetPhone, session))
            {
                return null;
            }

            ReplaceUsers(reply.Users);
            if (IsAdmin)
            {
                var refreshedSso = await TryApiCallAsync(() => _api.GetGateSsoProvidersAsync(targetPhone, ct), ct);
                if (!IsCurrentGateSession(targetPhone, session))
                {
                    return null;
                }

                if (refreshedSso is not null)
                {
                    ApplyGateSsoList(refreshedSso);
                }
            }

            if (reply.Invited)
            {
                await HandlePendingShareInviteAsync(targetPhone, session, reply.ShareInvite, ct);
                if (!IsCurrentGateSession(targetPhone, session))
                {
                    return null;
                }
            }
            else
            {
                BannerMessage = $"Updated user {trimmed}.";
            }

            if (!string.IsNullOrWhiteSpace(reply.Warning))
            {
                WarningMessage = reply.Warning;
            }

            return reply;
        }
        catch (Exception ex)
        {
            if (IsCurrentGateSession(targetPhone, session))
            {
                ErrorMessage = FormatUserMutationError(ex);
            }

            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<ForcePasswordResetReply?> ForcePasswordResetAsync(
        string username,
        string? temporaryPassword = null,
        CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        var trimmed = username.Trim();
        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        WarningMessage = null;

        try
        {
            var hasTempPassword = !string.IsNullOrEmpty(temporaryPassword);
            var body = hasTempPassword ? new ForcePasswordResetRequest(temporaryPassword) : null;
            var reply = await _api.ForceGateUserPasswordResetAsync(GatePhone, trimmed, body, ct);
            ReplaceUsers(reply.Users);

            var statusParts = new List<string>(2);
            if (hasTempPassword)
            {
                statusParts.Add($"Temporary password set for {trimmed} (password change required on next sign-in)");
            }
            else if (reply.ResetEmailSent)
            {
                statusParts.Add($"Password reset email sent to {trimmed}");
            }
            else
            {
                statusParts.Add($"Password reset triggered for {trimmed}");
            }

            if (reply.SessionsRevoked > 0)
            {
                statusParts.Add($"{reply.SessionsRevoked} active session(s) revoked");
            }

            BannerMessage = string.Join(" · ", statusParts) + ".";
            if (!string.IsNullOrWhiteSpace(reply.Warning))
            {
                WarningMessage = reply.Warning;
            }

            return reply;
        }
        catch (Exception ex)
        {
            ErrorMessage = FormatUserMutationError(ex);
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<ClearUserMfaReply?> ClearUserMfaAsync(
        string username,
        CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        var trimmed = username.Trim();
        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        WarningMessage = null;

        try
        {
            var reply = await _api.ClearGateUserMfaAsync(GatePhone, trimmed, ct);
            ReplaceUsers(reply.Users);

            var total = reply.PasskeysRemoved + reply.BiometricKeysRemoved;
            BannerMessage = total > 0
                ? $"Cleared MFA for {trimmed} ({reply.PasskeysRemoved} passkey(s), {reply.BiometricKeysRemoved} biometric key(s) removed)."
                : $"No MFA credentials were registered for {trimmed}.";
            return reply;
        }
        catch (Exception ex)
        {
            ErrorMessage = FormatUserMutationError(ex);
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> ResendInviteAsync(string username, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(username))
        {
            return false;
        }

        var trimmed = username.Trim();
        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        WarningMessage = null;

        try
        {
            await _api.ResendGateUserInviteAsync(GatePhone, trimmed, ct);
            BannerMessage = $"Invite resent to {trimmed}.";
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = FormatUserMutationError(ex);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task<RemoveGateUserReply?> RemoveGateUserAsync(string? username, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        var trimmed = username.Trim();
        var wasResident = Snapshot(GateUsers).Any(u =>
            string.Equals(u.Username, trimmed, StringComparison.OrdinalIgnoreCase)
            && (string.Equals(u.Role, "resident", StringComparison.OrdinalIgnoreCase) || u.PortalUnits is { Count: > 0 }));

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        WarningMessage = null;

        try
        {
            var reply = await _api.RemoveGateUserAsync(GatePhone, trimmed, ct);
            ReplaceUsers(reply.Users);

            if (reply.PortalDeactivated)
            {
                BannerMessage = reply.UserDeleted
                    ? $"Removed {trimmed}: portal access deactivated and portal account removed."
                    : $"Removed {trimmed}: portal access deactivated for this gate.";
                GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                BannerMessage = reply.UserDeleted
                    ? $"Removed {trimmed} from gate and deleted unused account."
                    : $"Removed {trimmed} from gate.";
                if (wasResident)
                {
                    GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
                }
            }

            return reply;
        }
        catch (Exception ex)
        {
            ErrorMessage = FormatUserMutationError(ex);
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task SaveRequireStrongAdminAsync(bool enabled, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            if (await UpdatePrefsWithRevisionAsync(new GatePrefsUpdate { RequireStrongAdmin = enabled }, ct))
            {
                BannerMessage = enabled
                    ? "Strong sign-in is now required for admin actions on this gate."
                    : "Standard step-up rules restored.";
                GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ResolveSuspiciousReportAsync(
        long reportId,
        string reviewNote = "",
        CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.ResolveSuspiciousReportAsync(GatePhone, reportId, reviewNote, ct);
            var reply = await _api.GetSuspiciousReportsAsync(GatePhone, ct);
            ViewModelSyncHelper.SafeReplace(_syncLock, SuspiciousReports, reply.Reports);
            BannerMessage = "Suspicious report resolved.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ReviewResidentRequestAsync(
        long requestId,
        string decision,
        bool apply = false,
        string reviewNote = "",
        CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.ReviewResidentRequestAsync(
                GatePhone,
                requestId,
                new ReviewResidentRequestBody(decision, apply, reviewNote),
                ct);
            var reply = await _api.GetAdminResidentRequestsAsync(GatePhone, ct);
            ViewModelSyncHelper.SafeReplace(_syncLock, ResidentRequests, reply.Requests);
            BannerMessage = string.Equals(decision, "approved", StringComparison.OrdinalIgnoreCase)
                ? (apply ? "Resident request approved and applied to working copy." : "Resident request approved.")
                : "Resident request rejected.";
            if (apply)
            {
                GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public KeyedDraftMap<string, string> GateConfigDraft { get; } =
        new(StringComparer.Ordinal, StringComparer.Ordinal);

    private static string GetSavedGateConfigField(string key, GateConfigDto? cfg) => key switch
    {
        "siteName" => cfg?.SiteName ?? string.Empty,
        "memorySize" => cfg?.MemorySize ?? string.Empty,
        "areaCodes" => cfg?.AreaCodes ?? string.Empty,
        "antiPassBack" => cfg?.AntiPassBack ?? "N",
        "interface1816" => cfg?.Interface1816 ?? "N",
        _ => string.Empty,
    };

    public string GetEffectiveGateConfigField(string key, string fallback = "")
    {
        if (GateConfigDraft.TryGetEdit(key, out var draft))
        {
            return draft;
        }

        var saved = GetSavedGateConfigField(key, Prefs?.GateConfig);
        return string.IsNullOrWhiteSpace(saved) ? fallback : saved;
    }

    public void SetGateConfigField(string key, string value)
    {
        if (!IsGateConfigFieldEditable(key))
        {
            return;
        }

        var saved = GetSavedGateConfigField(key, Prefs?.GateConfig);
        GateConfigDraft.SetEdit(key, value ?? string.Empty, saved);
        GateConfigDraft.PruneLocked(IsGateConfigFieldEditable);
    }

    private static GateConfigPatchDto BuildGateConfigPatch(Dictionary<string, string> submitted) =>
        new()
        {
            SiteName = submitted.TryGetValue("siteName", out var s) ? s.Trim() : null,
            MemorySize = submitted.TryGetValue("memorySize", out var m) ? m : null,
            AreaCodes = submitted.TryGetValue("areaCodes", out var ac) ? ac : null,
            AntiPassBack = submitted.TryGetValue("antiPassBack", out var a) ? a : null,
            Interface1816 = submitted.TryGetValue("interface1816", out var iface) ? iface : null,
        };

    /// <summary>Saves only the edited Gate Configuration fields with <c>expectedRevision</c>.</summary>
    public async Task SaveGateConfigEditsAsync(CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || IsSeries1812)
        {
            return;
        }

        GateConfigDraft.PruneLocked(IsGateConfigFieldEditable);
        var submitted = GateConfigDraft.BeginSubmit();
        if (submitted.Count == 0)
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;
        try
        {
            var patch = BuildGateConfigPatch(submitted);
            if (await UpdatePrefsWithRevisionAsync(new GatePrefsUpdate { GateConfig = patch }, submitted, ct))
            {
                BannerMessage = "Gate configuration saved.";
                GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                GateConfigDraft.EndSubmitFailed(k => GetSavedGateConfigField(k, Prefs?.GateConfig));
            }
        }
        catch
        {
            GateConfigDraft.EndSubmitFailed();
            throw;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task SaveTrackerEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || (enabled && !Capabilities.SupportsTracker))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            if (await UpdatePrefsWithRevisionAsync(new GatePrefsUpdate { Tracker = new TrackerPrefsUpdate(Enabled: enabled) }, ct))
            {
                BannerMessage = enabled ? "Tracker expansion enabled." : "Tracker expansion disabled.";
                GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task SaveFeaturesAsync(FeaturesPrefsUpdate features, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(features);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            if (await UpdatePrefsWithRevisionAsync(new GatePrefsUpdate { Features = features }, ct))
            {
                BannerMessage = "Display features updated.";
                GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> ChangeDirDigitsAsync(int digits, bool confirm, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.ChangeDirDigitsAsync(GatePhone, digits, confirm, ct);
            DirDigits = digits;
            BannerMessage = $"Changed directory code digits to {digits}. Send to update the gate.";
            GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<byte[]?> DownloadWorkingCopyFileAsync(string fileName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        ErrorMessage = null;
        try
        {
            return await _api.DownloadWorkingCopyFileAsync(GatePhone, fileName, ct);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
    }

    public async Task<CameraSettingsDto?> SaveCamerasAsync(
        SaveCameraSettingsRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        var owner = _activeResources;
        var targetPhone = GatePhone;
        var session = _api.CurrentSessionIdentity;

        if (!owner.Cameras.HasBaseline || !string.IsNullOrWhiteSpace(owner.Cameras.LoadError))
        {
            ErrorMessage = "Cannot save camera settings until the current configuration is loaded. Retry loading first.";
            return null;
        }

        try
        {
            IsBusy = true;
            ErrorMessage = null;
            BannerMessage = null;

            var result = await owner.SaveCamerasAsync(request, ct: ct);
            if (!ReferenceEquals(_activeResources, owner) || !IsCurrentGateSession(targetPhone, session))
            {
                return null;
            }

            if (!result.Succeeded)
            {
                ErrorMessage = result.ErrorMessage;
                NotifyCamerasStatusChanged();
                return null;
            }

            if (result.Reply?.Settings is null)
            {
                var reloadStatus = await owner.Cameras.LoadAfterOwnSaveAsync(ct: ct);
                if (!ReferenceEquals(_activeResources, owner) || !IsCurrentGateSession(targetPhone, session))
                {
                    return null;
                }

                if (reloadStatus != ResourceLoadStatus.Loaded)
                {
                    NotifyCamerasStatusChanged();
                    var detail = owner.Cameras.LoadError;
                    ErrorMessage = string.IsNullOrWhiteSpace(detail)
                        ? "Camera settings were saved, but the latest values could not be loaded."
                        : $"Camera settings were saved, but the latest values could not be loaded. {detail}";
                    return null;
                }
            }

            if (!_resourcesAttached && owner.Cameras.Snapshot is { } saved)
            {
                ApplyCamerasSnapshot(saved);
            }

            NotifyCamerasStatusChanged();
            BannerMessage = "Camera settings saved. Use Test to verify channels.";
            CameraDataChanged?.Invoke(this, EventArgs.Empty);
            return Cameras;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<CameraTestReply?> TestCamerasAsync(CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        var targetPhone = GatePhone;
        var session = _api.CurrentSessionIdentity;
        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.TestCamerasAsync(targetPhone, null, ct);
            if (!IsCurrentGateSession(targetPhone, session))
            {
                return null;
            }

            LastCameraTest = reply;
            var results = reply.Results ?? reply.Channels ?? [];
            var okCount = results.Count(r => r.Ok);
            if (results.Count > 0)
            {
                BannerMessage = $"Camera test completed: {okCount} of {results.Count} channel(s) responded.";
            }
            else if (reply.Ok)
            {
                BannerMessage = "Camera test succeeded.";
            }
            else
            {
                ErrorMessage = string.IsNullOrWhiteSpace(reply.Error) ? "Camera test failed." : reply.Error;
            }

            return reply;
        }
        catch (Exception ex)
        {
            if (IsCurrentGateSession(targetPhone, session))
            {
                ErrorMessage = ex.Message;
            }

            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> DeleteCamerasAsync(CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        var owner = _activeResources;
        var targetPhone = GatePhone;
        var session = _api.CurrentSessionIdentity;

        try
        {
            IsBusy = true;
            ErrorMessage = null;
            BannerMessage = null;

            var result = await owner.DeleteCamerasAsync(ct: ct);
            if (!ReferenceEquals(_activeResources, owner) || !IsCurrentGateSession(targetPhone, session))
            {
                return false;
            }

            if (!result.Succeeded)
            {
                ErrorMessage = result.ErrorMessage;
                NotifyCamerasStatusChanged();
                return false;
            }

            if (!_resourcesAttached && owner.Cameras.Snapshot is { } deleted)
            {
                ApplyCamerasSnapshot(deleted);
            }

            NotifyCamerasStatusChanged();
            LastCameraTest = null;
            BannerMessage = "Camera settings removed. Saved snapshots were kept.";
            GateDataRefreshRequested?.Invoke(this, EventArgs.Empty);
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> DeleteAllSnapshotsAsync(CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.DeleteAllSnapshotsAsync(GatePhone, ct);
            LastCameraTest = null;
            BannerMessage = "All saved camera snapshots deleted.";
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnPrefsChanged(GatePrefsDto? value)
    {
        ApplyAlertSettingsFromPrefs(value);
        OnPropertyChanged(nameof(PortalAllowSocialLogin));
        OnPropertyChanged(nameof(RepeatedDeniedEnabled));
        OnPropertyChanged(nameof(RepeatedDeniedThreshold));
        OnPropertyChanged(nameof(RepeatedDeniedWindowMinutes));
    }

    private Task<bool> UpdatePrefsWithRevisionAsync(GatePrefsUpdate update, CancellationToken ct) =>
        UpdatePrefsWithRevisionAsync(update, submittedTag: null, ct);

    private async Task<bool> UpdatePrefsWithRevisionAsync(GatePrefsUpdate update, object? submittedTag, CancellationToken ct)
    {
        var save = await _activeResources.SavePrefsAsync(update, _displayedPrefsRevision, submittedTag, ct);
        if (save.Succeeded && !_resourcesAttached && _activeResources.Prefs.Snapshot is { } ps)
        {
            ApplyPrefsSnapshot(ps);
        }

        OnPropertyChanged(nameof(PrefsLoadError));
        OnPropertyChanged(nameof(HasPrefsLoadError));
        if (!save.Succeeded)
        {
            ErrorMessage = save.ErrorMessage;
            return false;
        }

        return true;
    }

    public async Task<TestAlertReply?> SendTestAlertAsync(
        string category = AlertCategories.GateFailures,
        CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.SendTestGateAlertAsync(GatePhone, category, ct);
            LastTestAlertResult = reply;
            BannerMessage = reply.Emailed > 0 || reply.Pushed > 0
                ? $"Test alert sent (emailed {reply.Emailed}, pushed {reply.Pushed})."
                : "Test alert triggered — no recipients matched this category.";
            return reply;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyAlertSettingsFromPrefs(GatePrefsDto? prefs)
    {
        var alerts = prefs?.Alerts ?? GateAlertSettings.CreateDefault();
        var copied = (alerts.ExtraRecipients ?? [])
            .Take(MaxExtraAlertRecipients)
            .Select(NormalizeExtraRecipient)
            .ToList();
        ViewModelSyncHelper.SafeReplace(_syncLock, ExtraRecipients, copied);
    }

    private static GateAlertSettings SanitizeGateAlertSettings(GateAlertSettings settings)
    {
        var rule = settings.RepeatedDenied ?? new RepeatedDeniedRule();
        return new GateAlertSettings
        {
            RepeatedDenied = new RepeatedDeniedRule
            {
                Enabled = rule.Enabled,
                Threshold = Math.Clamp(rule.Threshold, MinRepeatedDeniedThreshold, MaxRepeatedDeniedThreshold),
                WindowMinutes = Math.Clamp(rule.WindowMinutes, MinRepeatedDeniedWindowMinutes, MaxRepeatedDeniedWindowMinutes),
            },
            ExtraRecipients = (settings.ExtraRecipients ?? [])
                .Select(NormalizeExtraRecipient)
                .Where(static r => !string.IsNullOrWhiteSpace(r.Email))
                .ToList(),
        };
    }

    private static AlertExtraRecipient NormalizeExtraRecipient(AlertExtraRecipient recipient)
    {
        var validKeys = new HashSet<string>(AlertCategories.All.Select(static c => c.Key), StringComparer.Ordinal);
        var categories = (recipient.Categories ?? [])
            .Where(c => !string.IsNullOrWhiteSpace(c) && validKeys.Contains(c))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var trimmedLabel = (recipient.Label ?? string.Empty).Trim();
        return new AlertExtraRecipient
        {
            Email = (recipient.Email ?? string.Empty).Trim(),
            Label = trimmedLabel.Length > 0 ? trimmedLabel : null,
            Categories = categories,
        };
    }

    public async Task<CreateApiKeyResponse?> CreateApiKeyAsync(
        CreateApiKeyRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var created = await _api.CreateApiKeyAsync(GatePhone, request, ct);
            LastCreatedApiKey = created;
            var reply = await _api.GetApiKeysAsync(GatePhone, ct);
            ReplaceApiKeys(reply.ApiKeys);
            BannerMessage = $"API key \"{created.ApiKey.Name}\" created.";
            return created;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task RevokeApiKeyAsync(string? id, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.RevokeApiKeyAsync(GatePhone, id, ct);
            ReplaceApiKeys(reply.ApiKeys);
            BannerMessage = "API key revoked.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<CreateWebhookResponse?> CreateWebhookAsync(
        CreateWebhookRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var created = await _api.CreateWebhookAsync(GatePhone, request, ct);
            LastCreatedWebhook = created;
            var reply = await TryApiCallAsync(() => _api.GetWebhooksAsync(GatePhone, ct), ct);
            if (reply is not null)
            {
                ReplaceWebhooks(reply);
            }
            BannerMessage = $"Webhook \"{request.Name}\" added.";
            return created;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task DeleteWebhookAsync(string? id, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.DeleteWebhookAsync(GatePhone, id, ct);
            ViewModelSyncHelper.SafeRemoveFirst(_syncLock, Webhooks, w => string.Equals(w.Id, id, StringComparison.Ordinal));

            BannerMessage = "Webhook deleted.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task<WebhookTestReply?> TestWebhookAsync(string? id, CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            var reply = await _api.TestWebhookAsync(GatePhone, id, ct);
            if (reply.Ok)
            {
                BannerMessage = $"Test webhook delivered (HTTP {reply.Status}).";
            }
            else
            {
                ErrorMessage = string.IsNullOrWhiteSpace(reply.Error)
                    ? $"Test webhook failed (HTTP {reply.Status})."
                    : reply.Error;
            }

            return reply;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public Task<bool> UploadLogoAsync(
        byte[] bytes,
        string contentType,
        CancellationToken ct = default) =>
        UploadLogoAsync(bytes, contentType, BrandSlots.Icon, ct);

    public async Task<bool> UploadLogoAsync(
        byte[] bytes,
        string contentType,
        string slot,
        CancellationToken ct = default)
    {
        if (LogoBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        var normalizedSlot = (slot ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(normalizedSlot))
        {
            normalizedSlot = BrandSlots.Icon;
        }

        if (!BrandSlots.IsValid(normalizedSlot))
        {
            LogoErrorMessage = "Invalid branding slot.";
            LogoStatusMessage = null;
            return false;
        }

        var isBanner = BrandSlots.IsBannerSlot(normalizedSlot);
        var maxBytes = BrandSlots.MaxBytesFor(normalizedSlot);

        if (bytes is null || bytes.Length == 0)
        {
            LogoErrorMessage = isBanner
                ? "Select a banner image file to upload."
                : "Select a logo image file to upload.";
            LogoStatusMessage = null;
            return false;
        }

        if (bytes.Length > maxBytes)
        {
            LogoErrorMessage = isBanner
                ? "Banner image must be 1 MB or smaller."
                : "Logo image must be 512 KB or smaller.";
            LogoStatusMessage = null;
            return false;
        }

        var normalizedType = (contentType ?? string.Empty).Trim().ToLowerInvariant();
        if (!AllowedLogoContentTypes.Contains(normalizedType))
        {
            LogoErrorMessage = "Image must be a PNG, JPEG, or WebP file.";
            LogoStatusMessage = null;
            return false;
        }

        var hideSlug = DirectSignIn.HideHubSlug;
        var normalizedSlug = (LogoSlug ?? string.Empty).Trim().ToLowerInvariant();
        if (!hideSlug && !string.IsNullOrEmpty(normalizedSlug) && !BrandHelper.IsValidSlug(normalizedSlug))
        {
            LogoErrorMessage = "Direct sign-in URL slug must be 1-64 lowercase letters, digits, or hyphens and start with a letter or digit.";
            LogoStatusMessage = null;
            return false;
        }

        LogoBusy = true;
        LogoErrorMessage = null;
        LogoStatusMessage = null;

        try
        {
            var request = new LogoUploadRequest(
                Convert.ToBase64String(bytes),
                normalizedType,
                LogoMode,
                hideSlug || string.IsNullOrEmpty(normalizedSlug) ? null : normalizedSlug,
                normalizedSlot);

            var reply = await _api.UploadGateLogoAsync(GatePhone, request, ct);
            ApplyLogoReply(reply);
            LogoStatusMessage = normalizedSlot switch
            {
                BrandSlots.IconDark => "Dark-mode icon uploaded.",
                BrandSlots.Banner => "Gate banner uploaded.",
                BrandSlots.BannerDark => "Dark-mode banner uploaded.",
                _ => "Gate icon uploaded.",
            };

            RaiseBrandingChanged();
            return true;
        }
        catch (Exception ex)
        {
            LogoErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            LogoBusy = false;
        }
    }

    [RelayCommand]
    public async Task<bool> SaveLogoSettingsAsync(CancellationToken ct = default)
    {
        if (LogoBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        var hideSlug = DirectSignIn.HideHubSlug;
        var normalizedSlug = (LogoSlug ?? string.Empty).Trim().ToLowerInvariant();
        if (!hideSlug && !string.IsNullOrEmpty(normalizedSlug) && !BrandHelper.IsValidSlug(normalizedSlug))
        {
            LogoErrorMessage = "Direct sign-in URL slug must be 1-64 lowercase letters, digits, or hyphens and start with a letter or digit.";
            LogoStatusMessage = null;
            return false;
        }

        LogoBusy = true;
        LogoErrorMessage = null;
        LogoStatusMessage = null;

        try
        {
            var shouldDeleteIconDark = !SeparateIconDarkVariant && !string.IsNullOrWhiteSpace(LogoDarkUrl);
            var shouldDeleteBannerDark = !SeparateBannerDarkVariant && !string.IsNullOrWhiteSpace(BannerDarkUrl);

            var request = new LogoSettingsRequest(
                LogoMode,
                hideSlug ? (string.IsNullOrEmpty(normalizedSlug) ? null : normalizedSlug) : normalizedSlug);
            var reply = await _api.UpdateGateLogoSettingsAsync(GatePhone, request, ct);
            ApplyLogoReply(reply, preserveExistingOnMissing: true);

            if (shouldDeleteIconDark)
            {
                var delReply = await _api.DeleteGateLogoAsync(GatePhone, BrandSlots.IconDark, ct);
                ApplyLogoReply(delReply);
                SeparateIconDarkVariant = false;
            }

            if (shouldDeleteBannerDark)
            {
                var delReply = await _api.DeleteGateLogoAsync(GatePhone, BrandSlots.BannerDark, ct);
                ApplyLogoReply(delReply);
                SeparateBannerDarkVariant = false;
            }

            LogoStatusMessage = "Branding settings saved.";
            RaiseBrandingChanged();
            return true;
        }
        catch (Exception ex)
        {
            LogoErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            LogoBusy = false;
        }
    }

    [RelayCommand]
    public Task<bool> DeleteLogoAsync(CancellationToken ct = default) =>
        DeleteLogoSlotAsync(slot: null, ct);

    public async Task<bool> DeleteLogoSlotAsync(string? slot, CancellationToken ct = default)
    {
        if (LogoBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        var trimmedSlot = string.IsNullOrWhiteSpace(slot) ? null : slot.Trim().ToLowerInvariant();
        if (trimmedSlot is not null && !BrandSlots.IsValid(trimmedSlot))
        {
            LogoErrorMessage = "Invalid branding slot.";
            LogoStatusMessage = null;
            return false;
        }

        LogoBusy = true;
        LogoErrorMessage = null;
        LogoStatusMessage = null;

        try
        {
            var reply = await _api.DeleteGateLogoAsync(GatePhone, trimmedSlot, ct);
            if (trimmedSlot is null)
            {
                LogoUrl = null;
                LogoDarkUrl = null;
                BannerUrl = null;
                BannerDarkUrl = null;
                SeparateIconDarkVariant = false;
                SeparateBannerDarkVariant = false;
                LogoMode = "with_name";
                LogoSlug = string.Empty;
                LogoStatusMessage = "Gate branding removed.";
            }
            else
            {
                ApplyLogoReply(reply);
                if (string.Equals(trimmedSlot, BrandSlots.IconDark, StringComparison.Ordinal))
                {
                    SeparateIconDarkVariant = false;
                }
                else if (string.Equals(trimmedSlot, BrandSlots.BannerDark, StringComparison.Ordinal))
                {
                    SeparateBannerDarkVariant = false;
                }

                LogoStatusMessage = trimmedSlot switch
                {
                    BrandSlots.IconDark => "Dark-mode icon removed.",
                    BrandSlots.Banner => "Gate banner removed.",
                    BrandSlots.BannerDark => "Dark-mode banner removed.",
                    _ => "Gate icon removed.",
                };
            }

            RaiseBrandingChanged();
            return true;
        }
        catch (Exception ex)
        {
            LogoErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            LogoBusy = false;
        }
    }

    private void ApplyLogoReply(
        LogoActionResponse reply,
        bool preserveExistingOnMissing = false)
    {
        LogoUrl = preserveExistingOnMissing ? (reply.LogoUrl ?? LogoUrl) : reply.LogoUrl;
        LogoDarkUrl = preserveExistingOnMissing ? (reply.LogoDarkUrl ?? LogoDarkUrl) : reply.LogoDarkUrl;
        BannerUrl = preserveExistingOnMissing ? (reply.BannerUrl ?? BannerUrl) : reply.BannerUrl;
        BannerDarkUrl = preserveExistingOnMissing ? (reply.BannerDarkUrl ?? BannerDarkUrl) : reply.BannerDarkUrl;
        LogoMode = string.IsNullOrWhiteSpace(reply.LogoMode) ? (preserveExistingOnMissing ? LogoMode : "with_name") : reply.LogoMode;
        LogoSlug = reply.LogoSlug ?? string.Empty;

        if (!string.IsNullOrWhiteSpace(LogoDarkUrl))
        {
            SeparateIconDarkVariant = true;
        }

        if (!string.IsNullOrWhiteSpace(BannerDarkUrl))
        {
            SeparateBannerDarkVariant = true;
        }
    }

    private void RaiseBrandingChanged() =>
        BrandingChanged?.Invoke(
            this,
            new GateBrandingChangedEventArgs(
                GatePhone,
                LogoUrl,
                LogoMode,
                string.IsNullOrWhiteSpace(LogoSlug) ? null : LogoSlug,
                LogoDarkUrl,
                BannerUrl,
                BannerDarkUrl));

    // --- Per-Gate OAuth / OIDC SSO (Staff/Admin Only) ---

    [RelayCommand]
    public async Task LoadGateSsoAsync(CancellationToken ct = default)
    {
        if (!IsAdmin || string.IsNullOrWhiteSpace(GatePhone))
        {
            ApplyGateSsoList(null);
            return;
        }

        SsoBusy = true;
        SsoErrorMessage = null;

        try
        {
            var reply = await _api.GetGateSsoProvidersAsync(GatePhone, ct);
            ApplyGateSsoList(reply);
        }
        catch (Exception ex)
        {
            SsoErrorMessage = ex.Message;
        }
        finally
        {
            SsoBusy = false;
        }
    }

    public async Task<GateSsoProviderDto?> SaveGateSsoProviderAsync(
        string? editId,
        GateSsoWriteRequest req,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (!IsAdmin || SsoBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        var trimmedName = (req.Name ?? string.Empty).Trim();
        var trimmedIssuer = (req.Issuer ?? string.Empty).Trim();
        var trimmedClientId = (req.ClientId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmedName))
        {
            SsoErrorMessage = "Provider name is required.";
            return null;
        }

        if (!IsValidSsoIssuerUri(trimmedIssuer))
        {
            SsoErrorMessage = "Enter a valid https:// OIDC issuer URL.";
            return null;
        }

        if (string.IsNullOrWhiteSpace(trimmedClientId))
        {
            SsoErrorMessage = "Client ID is required.";
            return null;
        }

        var domains = (req.AllowedDomains ?? [])
            .Select(static d => (d ?? string.Empty).Trim().ToLowerInvariant().TrimStart('@'))
            .Where(static d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var strongAcrs = req.StrongAcrs?
            .Select(static a => (a ?? string.Empty).Trim())
            .Where(static a => !string.IsNullOrWhiteSpace(a))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        GateSsoRoleMapDto? normalizedRoleMap = null;
        if (req.RoleMap is not null)
        {
            var cleanMap = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (groupKey, roleValue) in req.RoleMap.Map)
            {
                var k = (groupKey ?? string.Empty).Trim();
                var v = (roleValue ?? string.Empty).Trim().ToLowerInvariant();
                if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
                {
                    cleanMap[k] = v;
                }
            }

            var claim = string.IsNullOrWhiteSpace(req.RoleMap.Claim) ? null : req.RoleMap.Claim.Trim();
            normalizedRoleMap = new GateSsoRoleMapDto(claim, cleanMap);
        }

        var normalizedReq = new GateSsoWriteRequest(
            name: trimmedName,
            issuer: trimmedIssuer,
            clientId: trimmedClientId,
            clientSecret: string.IsNullOrEmpty(req.ClientSecret) ? null : req.ClientSecret,
            allowedDomains: domains,
            autoCreate: req.AutoCreate,
            roleMap: normalizedRoleMap,
            strongAcrs: strongAcrs,
            maxAgeHours: Math.Clamp(req.MaxAgeHours, 0, 720),
            passwords: req.Passwords,
            defaultForNew: req.DefaultForNew,
            showOnLogin: req.ShowOnLogin,
            nativeGoogle: req.NativeGoogle,
            enabled: req.Enabled);

        SsoBusy = true;
        SsoErrorMessage = null;
        SsoStatusMessage = null;

        try
        {
            var isUpdate = !string.IsNullOrWhiteSpace(editId);
            var reply = isUpdate
                ? await _api.UpdateGateSsoProviderAsync(GatePhone, editId!.Trim(), normalizedReq, ct)
                : await _api.CreateGateSsoProviderAsync(GatePhone, normalizedReq, ct);

            var refreshed = await TryApiCallAsync(() => _api.GetGateSsoProvidersAsync(GatePhone, ct), ct);
            if (refreshed is not null)
            {
                ApplyGateSsoList(refreshed);
            }

            SsoStatusMessage = isUpdate
                ? $"SSO provider \"{reply.Provider.Name}\" updated."
                : $"SSO provider \"{reply.Provider.Name}\" created.";
            return reply.Provider;
        }
        catch (Exception ex)
        {
            SsoErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            SsoBusy = false;
        }
    }

    public async Task<bool> DeleteGateSsoProviderAsync(string id, CancellationToken ct = default)
    {
        if (!IsAdmin || SsoBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        var trimmedId = id.Trim();
        SsoBusy = true;
        SsoErrorMessage = null;
        SsoStatusMessage = null;

        try
        {
            await _api.DeleteGateSsoProviderAsync(GatePhone, trimmedId, ct);
            LastSsoTestResult = null;

            var ssoTask = TryApiCallAsync(() => _api.GetGateSsoProvidersAsync(GatePhone, ct), ct);
            var usersTask = TryApiCallAsync(() => _api.GetGateUsersAsync(GatePhone, ct), ct);
            await Task.WhenAll(ssoTask, usersTask);

            if (ssoTask.Result is not null)
            {
                ApplyGateSsoList(ssoTask.Result);
            }

            if (usersTask.Result is not null)
            {
                ReplaceUsers(usersTask.Result.Users);
            }

            SsoStatusMessage = "SSO provider deleted.";
            return true;
        }
        catch (Exception ex)
        {
            SsoErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            SsoBusy = false;
        }
    }

    public async Task<GateSsoTestReply?> TestGateSsoProviderAsync(string id, CancellationToken ct = default)
    {
        if (!IsAdmin || SsoBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var trimmedId = id.Trim();
        SsoBusy = true;
        SsoErrorMessage = null;
        SsoStatusMessage = null;

        try
        {
            var reply = await _api.TestGateSsoProviderAsync(GatePhone, trimmedId, ct);
            LastSsoTestResult = reply;

            var refreshed = await TryApiCallAsync(() => _api.GetGateSsoProvidersAsync(GatePhone, ct), ct);
            if (refreshed is not null)
            {
                ApplyGateSsoList(refreshed);
            }

            if (reply.Ok)
            {
                SsoStatusMessage = reply.IssuerMatch
                    ? $"OIDC discovery passed ({reply.JwksCount} signing key(s))."
                    : $"OIDC discovery reachable ({reply.JwksCount} signing key(s)), but issuer mismatch detected.";
            }
            else
            {
                SsoErrorMessage = string.IsNullOrWhiteSpace(reply.Error)
                    ? "OIDC discovery test failed."
                    : reply.Error;
            }

            return reply;
        }
        catch (Exception ex)
        {
            SsoErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            SsoBusy = false;
        }
    }

    public async Task<GateSsoApplyAllReply?> ApplyAllGateSsoAsync(
        string id,
        string ssoMode,
        CancellationToken ct = default)
    {
        if (!IsAdmin || SsoBusy || string.IsNullOrWhiteSpace(GatePhone) || string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var normalizedMode = (ssoMode ?? string.Empty).Trim().ToLowerInvariant();
        if (!string.Equals(normalizedMode, "optional", StringComparison.Ordinal)
            && !string.Equals(normalizedMode, "required", StringComparison.Ordinal))
        {
            SsoErrorMessage = "SSO mode must be optional or required.";
            return null;
        }

        SsoBusy = true;
        SsoErrorMessage = null;
        SsoStatusMessage = null;

        try
        {
            var reply = await _api.ApplyAllGateSsoAsync(GatePhone, id.Trim(), normalizedMode, ct);
            ReplaceUsers(reply.Users);
            SsoStatusMessage = $"Applied SSO ({normalizedMode}) to {reply.UpdatedCount} staff user(s).";
            return reply;
        }
        catch (Exception ex)
        {
            SsoErrorMessage = ex.Message;
            return null;
        }
        finally
        {
            SsoBusy = false;
        }
    }

    private void ApplyGateSsoList(GateSsoListReply? reply)
    {
        SsoCallbackBaseUrl = reply?.CallbackBaseUrl ?? string.Empty;
        ViewModelSyncHelper.SafeReplace(_syncLock, GateSsoProviders, reply?.Providers);
    }

    // --- Per-Gate Custom Domain ---

    [RelayCommand]
    public async Task LoadGateDomainAsync(CancellationToken ct = default)
    {
        if (!IsAdmin || string.IsNullOrWhiteSpace(GatePhone))
        {
            GateDomain = null;
            DomainInput = string.Empty;
            return;
        }

        DomainBusy = true;
        DomainError = null;

        try
        {
            GateDomain = await _api.GetGateDomainAsync(GatePhone, ct);
            DomainInput = GateDomain?.Domain?.Domain ?? string.Empty;
        }
        catch (Exception ex)
        {
            DomainError = ex.Message;
        }
        finally
        {
            DomainBusy = false;
        }
    }

    public async Task<GateDomainReply?> SaveGateDomainAsync(string domain, CancellationToken ct = default)
    {
        if (!IsAdmin || DomainBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        var normalized = NormalizeDomainInput(domain);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            DomainError = "Enter a custom domain name (e.g. gate.example.com).";
            return null;
        }

        var wasVerified = string.Equals(GateDomain?.Domain?.Status, "verified", StringComparison.OrdinalIgnoreCase);

        DomainBusy = true;
        DomainError = null;
        DomainStatusMessage = null;

        try
        {
            var reply = await _api.SetGateDomainAsync(GatePhone, normalized, ct);
            GateDomain = reply;
            DomainInput = reply.Domain?.Domain ?? normalized;

            if (wasVerified)
            {
                var refreshedSso = await TryApiCallAsync(() => _api.GetGateSsoProvidersAsync(GatePhone, ct), ct);
                if (refreshedSso is not null)
                {
                    ApplyGateSsoList(refreshedSso);
                }
            }

            var savedName = reply.Domain?.Domain ?? normalized;
            DomainStatusMessage = $"Saved {savedName}. Configure the DNS records below, then click Verify DNS.";
            return reply;
        }
        catch (Exception ex)
        {
            DomainError = ex.Message;
            return null;
        }
        finally
        {
            DomainBusy = false;
        }
    }

    public async Task<GateDomainVerifyReply?> VerifyGateDomainAsync(CancellationToken ct = default)
    {
        if (!IsAdmin || DomainBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        DomainBusy = true;
        DomainError = null;
        DomainStatusMessage = null;

        try
        {
            var reply = await _api.VerifyGateDomainAsync(GatePhone, ct);
            GateDomain = new GateDomainReply
            {
                Enabled = reply.Enabled,
                Domain = reply.Domain,
                Expected = reply.Expected ?? GateDomain?.Expected,
                HubOrigin = reply.HubOrigin ?? GateDomain?.HubOrigin,
                VerifiedGateCount = reply.VerifiedGateCount ?? GateDomain?.VerifiedGateCount,
            };

            if (reply.Ok)
            {
                var refreshedSso = await TryApiCallAsync(() => _api.GetGateSsoProvidersAsync(GatePhone, ct), ct);
                if (refreshedSso is not null)
                {
                    ApplyGateSsoList(refreshedSso);
                }

                var verifiedName = reply.Domain?.Domain;
                DomainStatusMessage = string.IsNullOrWhiteSpace(verifiedName)
                    ? "Custom domain verified. HTTPS is now active."
                    : $"{verifiedName} verified. HTTPS is now active.";
            }
            else
            {
                DomainError = !string.IsNullOrWhiteSpace(reply.Error)
                    ? reply.Error
                    : !string.IsNullOrWhiteSpace(reply.Domain?.LastError)
                        ? reply.Domain.LastError
                        : "DNS verification failed. Check your DNS records and try again.";
            }

            return reply;
        }
        catch (Exception ex)
        {
            DomainError = ex.Message;
            return null;
        }
        finally
        {
            DomainBusy = false;
        }
    }

    public async Task<bool> DeleteGateDomainAsync(CancellationToken ct = default)
    {
        if (!IsAdmin || DomainBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        DomainBusy = true;
        DomainError = null;
        DomainStatusMessage = null;

        try
        {
            await _api.DeleteGateDomainAsync(GatePhone, ct);

            var domainTask = TryApiCallAsync(() => _api.GetGateDomainAsync(GatePhone, ct), ct);
            var ssoTask = TryApiCallAsync(() => _api.GetGateSsoProvidersAsync(GatePhone, ct), ct);
            await Task.WhenAll(domainTask, ssoTask);

            if (domainTask.Result is not null)
            {
                GateDomain = domainTask.Result;
            }
            else if (GateDomain is not null)
            {
                GateDomain = GateDomain with
                {
                    Domain = null,
                    Expected = GateDomain.Expected is not null
                        ? GateDomain.Expected with { TxtName = null, TxtValue = null }
                        : null,
                };
            }

            if (ssoTask.Result is not null)
            {
                ApplyGateSsoList(ssoTask.Result);
            }

            DomainInput = GateDomain?.Domain?.Domain ?? string.Empty;
            DomainStatusMessage = "Custom domain removed.";
            return true;
        }
        catch (Exception ex)
        {
            DomainError = ex.Message;
            return false;
        }
        finally
        {
            DomainBusy = false;
        }
    }

    // --- Per-Gate Outbound Email ---

    public static string NormalizeEmailMode(string? raw) =>
        string.Equals(raw?.Trim(), "smtp", StringComparison.OrdinalIgnoreCase)
            ? "smtp"
            : "default";

    public static string NormalizeSmtpSecurity(string? raw) =>
        (raw ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "smtps" => "smtps",
            "auto" => "auto",
            _ => "starttls",
        };

    private static bool IsBasicEmailAddress(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        var atIndex = trimmed.IndexOf('@');
        if (atIndex <= 0 || atIndex != trimmed.LastIndexOf('@') || atIndex >= trimmed.Length - 1)
        {
            return false;
        }

        var domain = trimmed[(atIndex + 1)..];
        var dotIndex = domain.IndexOf('.');
        return dotIndex > 0 && dotIndex < domain.Length - 1 && !trimmed.Any(char.IsWhiteSpace);
    }

    private bool IsCurrentGateSession(string gatePhone, (string? ServerUrl, string? Token) session) =>
        string.Equals(GatePhone, gatePhone, StringComparison.Ordinal)
        && _api.CurrentSessionIdentity == session;

    private void ApplyCamerasSnapshot(ResourceSnapshot<CameraResourceData> snapshot)
    {
        Cameras = snapshot.Data.Settings;
        NotifyCamerasStatusChanged();
    }

    private void ApplyGateEmailSnapshot(ResourceSnapshot<GateEmailSettingsReply> snapshot)
    {
        if (!ReferenceEquals(_displayedGateEmail, snapshot.Data))
        {
            ApplyGateEmailSettings(snapshot.Data);
        }

        NotifyGateEmailStatusChanged();
    }

    private void NotifyCamerasStatusChanged()
    {
        OnPropertyChanged(nameof(HasLoadedCameras));
        OnPropertyChanged(nameof(CamerasLoadError));
        OnPropertyChanged(nameof(HasCamerasLoadError));
        OnPropertyChanged(nameof(CanSaveCameras));
    }

    private void NotifyGateEmailStatusChanged()
    {
        OnPropertyChanged(nameof(HasLoadedGateEmail));
        OnPropertyChanged(nameof(GateEmailLoadError));
        OnPropertyChanged(nameof(HasGateEmailLoadError));
        OnPropertyChanged(nameof(CanSaveGateEmail));
    }

    /// <summary>Refreshes only <c>GET /api/gates/{phone}/email</c> so Retry clears load errors without discarding other tabs.</summary>
    public async Task<bool> RefreshGateEmailAsync(CancellationToken ct = default)
    {
        if (!IsAdmin || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        var owner = _activeResources;
        var targetPhone = GatePhone;
        var session = _api.CurrentSessionIdentity;
        var status = await owner.GateEmail.LoadWithStatusAsync(ct);
        if (!ReferenceEquals(_activeResources, owner) || !IsCurrentGateSession(targetPhone, session))
        {
            return false;
        }

        if (status == ResourceLoadStatus.Loaded)
        {
            await ViewModelSyncHelper.InvokeOnContextAsync(_syncContext, () =>
            {
                if (ReferenceEquals(_activeResources, owner)
                    && IsCurrentGateSession(targetPhone, session)
                    && owner.GateEmail.Snapshot is { } current)
                {
                    ApplyGateEmailSnapshot(current);
                }
            });
        }

        NotifyGateEmailStatusChanged();
        return status == ResourceLoadStatus.Loaded;
    }

    /// <summary>Refreshes only <c>GET /api/gates/{phone}/cameras</c> so Retry clears load errors without discarding other tabs.</summary>
    public async Task<bool> RefreshCamerasAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        var owner = _activeResources;
        var targetPhone = GatePhone;
        var session = _api.CurrentSessionIdentity;
        var status = await owner.Cameras.LoadWithStatusAsync(ct);
        if (!ReferenceEquals(_activeResources, owner) || !IsCurrentGateSession(targetPhone, session))
        {
            return false;
        }

        if (status == ResourceLoadStatus.Loaded)
        {
            await ViewModelSyncHelper.InvokeOnContextAsync(_syncContext, () =>
            {
                if (ReferenceEquals(_activeResources, owner)
                    && IsCurrentGateSession(targetPhone, session)
                    && owner.Cameras.Snapshot is { } current)
                {
                    ApplyCamerasSnapshot(current);
                }
            });
        }

        NotifyCamerasStatusChanged();
        return status == ResourceLoadStatus.Loaded;
    }

    private void ResetGateEmailLocalState()
    {
        EmailStatusMessage = null;
        EmailStatusIsError = false;
        ApplyGateEmailSettings(null);
    }

    private void ApplyGateEmailSettings(GateEmailSettingsReply? reply)
    {
        _displayedGateEmail = reply;
        _suppressEmailPortAutoAdjust = true;
        try
        {
            GateEmailSettings = reply;
            EmailMode = NormalizeEmailMode(reply?.Mode);
            EmailFromName = reply?.FromName ?? string.Empty;
            EmailReplyTo = reply?.ReplyTo ?? string.Empty;
            EmailSmtpHost = reply?.Smtp?.Host ?? string.Empty;
            EmailSmtpPort = reply?.Smtp is { Port: >= 1 and <= 65535 } smtp ? smtp.Port : 587;
            EmailSmtpSecurity = NormalizeSmtpSecurity(reply?.Smtp?.Security);
            EmailSmtpUsername = reply?.Smtp?.Username ?? string.Empty;
            EmailSmtpPassword = string.Empty;
            EmailFromAddress = reply?.Smtp?.FromAddress ?? string.Empty;
            EmailHasSavedPassword = reply?.Smtp?.HasPassword == true;
            EmailTestedAt = reply?.TestedAt;
            EmailPlatformEnabled = reply?.PlatformEmailEnabled == true;
            EmailPlatformFromAddress = reply?.PlatformFromAddress;
        }
        finally
        {
            _suppressEmailPortAutoAdjust = false;
        }
    }

    [RelayCommand]
    public async Task<GateEmailSettingsReply?> SaveGateEmailAsync(CancellationToken ct = default)
    {
        if (!IsAdmin || EmailBusy || EmailTestBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        if (!HasLoadedGateEmail || HasGateEmailLoadError)
        {
            EmailStatusIsError = true;
            EmailStatusMessage = "Cannot save outbound email settings until the current configuration is loaded. Retry loading first.";
            return null;
        }

        var mode = NormalizeEmailMode(EmailMode);
        var fromName = (EmailFromName ?? string.Empty).Trim();
        var replyTo = (EmailReplyTo ?? string.Empty).Trim();

        if (!string.IsNullOrEmpty(replyTo) && !IsBasicEmailAddress(replyTo))
        {
            EmailStatusIsError = true;
            EmailStatusMessage = "Reply-To must be a valid email address.";
            return null;
        }

        GateSmtpWriteRequest? smtpRequest = null;
        if (string.Equals(mode, "smtp", StringComparison.Ordinal))
        {
            var host = (EmailSmtpHost ?? string.Empty).Trim();
            var username = (EmailSmtpUsername ?? string.Empty).Trim();
            var fromAddress = (EmailFromAddress ?? string.Empty).Trim();
            var security = NormalizeSmtpSecurity(EmailSmtpSecurity);
            var password = string.IsNullOrEmpty(EmailSmtpPassword) ? null : EmailSmtpPassword;

            if (string.IsNullOrWhiteSpace(host))
            {
                EmailStatusIsError = true;
                EmailStatusMessage = "SMTP host is required.";
                return null;
            }

            if (EmailSmtpPort is < 1 or > 65535)
            {
                EmailStatusIsError = true;
                EmailStatusMessage = "SMTP port must be between 1 and 65535.";
                return null;
            }

            if (!IsBasicEmailAddress(fromAddress))
            {
                EmailStatusIsError = true;
                EmailStatusMessage = "From email address must be a valid email address.";
                return null;
            }

            if (!string.IsNullOrEmpty(username) && password is null)
            {
                if (!EmailHasSavedPassword)
                {
                    EmailStatusIsError = true;
                    EmailStatusMessage = "SMTP password is required.";
                    return null;
                }

                if (EmailSmtpCredentialsChanged)
                {
                    EmailStatusIsError = true;
                    EmailStatusMessage = "Re-enter the SMTP password after changing the SMTP host, port, security mode, or username.";
                    return null;
                }
            }

            smtpRequest = new GateSmtpWriteRequest(
                host,
                EmailSmtpPort,
                security,
                username,
                password,
                fromAddress);
        }

        var request = new UpdateGateEmailRequest(mode, fromName, replyTo, smtpRequest);

        var owner = _activeResources;
        var targetPhone = GatePhone;
        var session = _api.CurrentSessionIdentity;

        try
        {
            EmailBusy = true;
            EmailStatusMessage = null;
            EmailStatusIsError = false;

            var result = await owner.SaveGateEmailAsync(request, ct: ct);
            if (!ReferenceEquals(_activeResources, owner) || !IsCurrentGateSession(targetPhone, session))
            {
                return null;
            }

            if (!result.Succeeded || result.Reply is not { } reply)
            {
                EmailStatusIsError = true;
                EmailStatusMessage = result.ErrorMessage;
                NotifyGateEmailStatusChanged();
                return null;
            }

            if (!_resourcesAttached && owner.GateEmail.Snapshot is { } saved)
            {
                ApplyGateEmailSnapshot(saved);
            }

            NotifyGateEmailStatusChanged();
            EmailStatusIsError = false;
            EmailStatusMessage = string.Equals(reply.Mode, "smtp", StringComparison.OrdinalIgnoreCase)
                ? "Custom SMTP settings saved."
                : "Outbound email settings saved.";
            return reply;
        }
        finally
        {
            EmailBusy = false;
        }
    }

    [RelayCommand]
    public async Task<GateEmailTestReply?> TestGateEmailAsync(CancellationToken ct = default)
    {
        if (!IsAdmin || EmailBusy || EmailTestBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return null;
        }

        if (HasUnsavedEmailChanges)
        {
            EmailStatusIsError = true;
            EmailStatusMessage = "Save your email settings before sending a test email.";
            return null;
        }

        if (!IsSmtpEmailMode && !EmailPlatformEnabled)
        {
            EmailStatusIsError = true;
            EmailStatusMessage = "Platform email is disabled on this server. Configure custom SMTP to send emails.";
            return null;
        }

        var targetPhone = GatePhone;
        var session = _api.CurrentSessionIdentity;
        EmailTestBusy = true;
        EmailStatusMessage = null;
        EmailStatusIsError = false;

        try
        {
            var reply = await _api.TestGateEmailAsync(targetPhone, ct);
            if (!IsCurrentGateSession(targetPhone, session))
            {
                return null;
            }

            if (reply.Ok)
            {
                if (!string.IsNullOrWhiteSpace(reply.TestedAt))
                {
                    EmailTestedAt = reply.TestedAt;
                    if (GateEmailSettings is not null)
                    {
                        GateEmailSettings = GateEmailSettings with { TestedAt = reply.TestedAt };
                    }
                }

                EmailStatusIsError = false;
                EmailStatusMessage = !string.IsNullOrWhiteSpace(reply.SentTo)
                    ? $"Test email sent to {reply.SentTo}."
                    : "Test email sent successfully.";
            }
            else
            {
                EmailStatusIsError = true;
                EmailStatusMessage = !string.IsNullOrWhiteSpace(reply.Error)
                    ? reply.Error
                    : "Failed to send test email.";
            }

            return reply;
        }
        catch (Exception ex)
        {
            if (IsCurrentGateSession(targetPhone, session))
            {
                EmailStatusIsError = true;
                EmailStatusMessage = ex.Message;
            }

            return null;
        }
        finally
        {
            EmailTestBusy = false;
        }
    }

    [RelayCommand]
    public async Task<bool> ResetGateEmailAsync(CancellationToken ct = default)
    {
        if (!IsAdmin || EmailBusy || EmailTestBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        var owner = _activeResources;
        var targetPhone = GatePhone;
        var session = _api.CurrentSessionIdentity;

        try
        {
            EmailBusy = true;
            EmailStatusMessage = null;
            EmailStatusIsError = false;

            var result = await owner.ResetGateEmailAsync(ct: ct);
            if (!ReferenceEquals(_activeResources, owner) || !IsCurrentGateSession(targetPhone, session))
            {
                return false;
            }

            if (!result.Succeeded || result.Reply is not { } reply)
            {
                EmailStatusIsError = true;
                EmailStatusMessage = result.ErrorMessage;
                NotifyGateEmailStatusChanged();
                return false;
            }

            if (reply.Email is null)
            {
                var reloadStatus = await owner.GateEmail.LoadAfterOwnSaveAsync(ct: ct);
                if (!ReferenceEquals(_activeResources, owner) || !IsCurrentGateSession(targetPhone, session))
                {
                    return false;
                }

                if (reloadStatus != ResourceLoadStatus.Loaded)
                {
                    NotifyGateEmailStatusChanged();
                    EmailStatusIsError = true;
                    var detail = owner.GateEmail.LoadError;
                    EmailStatusMessage = string.IsNullOrWhiteSpace(detail)
                        ? "Outbound email was reset, but the latest values could not be loaded."
                        : $"Outbound email was reset, but the latest values could not be loaded. {detail}";
                    return false;
                }
            }

            if (!_resourcesAttached && owner.GateEmail.Snapshot is { } saved)
            {
                ApplyGateEmailSnapshot(saved);
            }

            NotifyGateEmailStatusChanged();
            EmailStatusIsError = false;
            EmailStatusMessage = "Outbound email reset to platform default.";
            return reply.Ok;
        }
        finally
        {
            EmailBusy = false;
        }
    }

    private static bool IsValidSsoIssuerUri(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && (uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase));
    }

    [RelayCommand]
    public async Task<bool> DeleteGateDataAsync(CancellationToken ct = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(GatePhone))
        {
            return false;
        }

        var owner = _activeResources;
        var targetPhone = GatePhone;
        var session = _api.CurrentSessionIdentity;
        IsBusy = true;
        ErrorMessage = null;
        BannerMessage = null;

        try
        {
            await _api.DeleteGateDataAsync(targetPhone, ct);
            owner.Cameras.Reset(targetPhone);
            owner.GateEmail.Reset(targetPhone);
            if (!ReferenceEquals(_activeResources, owner) || !IsCurrentGateSession(targetPhone, session))
            {
                return true;
            }

            _loadScope.CancelActive();
            IsLoading = false;
            _loadedGatePhone = null;
            _loadedSession = default;
            Cameras = null;
            LastCameraTest = null;
            ResetGateEmailLocalState();
            NotifyCamerasStatusChanged();
            NotifyGateEmailStatusChanged();
            BannerMessage = "Local gate data deleted.";
            return true;
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_activeResources, owner) && IsCurrentGateSession(targetPhone, session))
            {
                ErrorMessage = ex.Message;
            }

            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ReplaceUsers(IReadOnlyList<GateUserDto> users) =>
        ViewModelSyncHelper.SafeReplace(_syncLock, GateUsers, users);

    private async Task HandlePendingShareInviteAsync(
        string targetPhone,
        (string? ServerUrl, string? Token) session,
        GateShareInvite? createdInvite,
        CancellationToken ct)
    {
        var invitesReply = await TryApiCallAsync(() => _api.ListGateShareInvitesAsync(targetPhone, ct), ct);
        if (!IsCurrentGateSession(targetPhone, session))
        {
            return;
        }

        if (invitesReply is not null)
        {
            ReplacePendingShareInvites(invitesReply.Invites);
        }
        else if (createdInvite is not null)
        {
            var updated = Snapshot(PendingShareInvites)
                .Where(i => !string.Equals(i.Id, createdInvite.Id, StringComparison.Ordinal))
                .Prepend(createdInvite)
                .ToList();
            ReplacePendingShareInvites(updated);
        }

        BannerMessage = "Invitation sent — waiting for recipient to accept.";
    }

    private void ReplacePendingShareInvites(IReadOnlyList<GateShareInvite> invites) =>
        ViewModelSyncHelper.SafeReplace(_syncLock, PendingShareInvites, invites);

    private static string FormatUserMutationError(Exception ex) =>
        ex is DoorkingApiException apiEx
            ? apiEx.ErrorResponse?.Code switch
            {
                "USER_SHARED_ACROSS_GATES" => "This user has access to other gates. Only a server administrator can change their account details.",
                "SERVER_ADMIN_REQUIRED" => "Only a server administrator can perform this action.",
                _ => apiEx.Message,
            }
            : ex.Message;

    private void ReplaceApiKeys(IReadOnlyList<ApiKeyInfoDto> keys) =>
        ViewModelSyncHelper.SafeReplace(_syncLock, ApiKeys, keys);

    private void ReplaceWebhooks(WebhooksReply? reply)
    {
        ViewModelSyncHelper.SafeReplace(_syncLock, Webhooks, reply?.Webhooks);
        ViewModelSyncHelper.SafeReplace(_syncLock, AvailableWebhookEvents, reply?.AvailableEvents);
        AvailableWebhookEventsError = reply?.AvailableEvents is { Count: > 0 }
            ? null
            : "Could not load available webhook events. Refresh settings to try again.";
    }
}
