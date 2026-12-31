using System.Net;
using Doorking.Core.Network;

namespace Doorking.Core.Domain;

/// <summary>Origin of an adopted <see cref="ResourceSnapshot{T}"/>.</summary>
public enum ResourceChangeOrigin
{
    Read,
    Save,
    ConflictReload,
}

/// <summary>Status of a <see cref="VersionedResource{T}.LoadWithStatusAsync"/> call.</summary>
public enum ResourceLoadStatus
{
    Loaded,
    Superseded,
    Failed,
}

/// <summary>
/// Atomic snapshot published by <see cref="VersionedResource{T}"/>: data, revision, origin,
/// and optional submission tag always travel together.
/// </summary>
public readonly record struct ResourceSnapshot<T>(
    T Data,
    string Revision,
    ResourceChangeOrigin Origin,
    object? SubmittedTag)
    where T : class;

/// <summary>Result of a <c>VersionedResource&lt;T&gt;.SaveAsync</c> call.</summary>
public readonly record struct VersionedSaveResult<TReply>(
    bool Succeeded,
    bool WasConflict,
    bool Reloaded,
    string? ErrorMessage,
    TReply? Reply,
    bool IsSettingsChanged = false);

/// <summary>
/// Single owner per gate and resource (<c>/login</c>, <c>/prefs</c>, <c>/settings</c>).
/// Holds the last good snapshot (data + revision together), orders reads and save adoptions with
/// one monotonic version, runs one save at a time, requires <c>basedOn</c> from the form's
/// displayed snapshot (refusing to send when the owner has a newer snapshot), and reloads
/// once on HTTP 409 <c>SETTINGS_CHANGED</c>.
/// </summary>
public sealed class VersionedResource<T>
    where T : class
{
    private readonly Func<T, string?> _revisionSelector;
    private readonly Func<string, CancellationToken, Task<T>> _loadFunc;
    private readonly string _resourceLabel;
    private string _gatePhone;
    private ResourceSnapshot<T>? _snapshot;
    private readonly object _loadLock = new();
    private Task<ResourceLoadStatus>? _latestLoadTask;
    private long _latestLoadVersion;
    private long _version;
    private long _generation;
    private int _activeLoads;

    public VersionedResource(
        string gatePhone,
        string resourceLabel,
        Func<T, string?> revisionSelector,
        Func<string, CancellationToken, Task<T>> loadFunc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceLabel);
        _gatePhone = gatePhone ?? string.Empty;
        _resourceLabel = resourceLabel;
        _revisionSelector = revisionSelector ?? throw new ArgumentNullException(nameof(revisionSelector));
        _loadFunc = loadFunc ?? throw new ArgumentNullException(nameof(loadFunc));
    }

    /// <summary>Raised whenever an authoritative snapshot is adopted, with data, revision, origin, and submission tag together.</summary>
    public event Action<ResourceSnapshot<T>>? BaselineChanged;

    public string GatePhone => _gatePhone;
    public ResourceSnapshot<T>? Snapshot => _snapshot;
    public T? Data => _snapshot?.Data;
    public bool HasBaseline => _snapshot is { } s && !string.IsNullOrWhiteSpace(s.Revision);
    public bool IsSaving { get; private set; }
    public bool IsLoading => Volatile.Read(ref _activeLoads) > 0;
    public string? LoadError { get; private set; }
    public string? SaveError { get; private set; }

    /// <summary>Resets all state so no snapshot, revision, or error leaks across gate switches.</summary>
    public void Reset(string? gatePhone = null)
    {
        Interlocked.Increment(ref _generation);
        Interlocked.Increment(ref _version);
        Interlocked.Exchange(ref _activeLoads, 0);
        lock (_loadLock)
        {
            _latestLoadTask = null;
            _latestLoadVersion = 0;
        }

        _gatePhone = gatePhone ?? string.Empty;
        _snapshot = null;
        IsSaving = false;
        LoadError = null;
        SaveError = null;
    }

    /// <summary>Returns true if <paramref name="version"/> is still current for this gate.</summary>
    public bool IsCurrent(long version) => version == Volatile.Read(ref _version);

    /// <summary>Adopts a snapshot from a read, voiding older reads.</summary>
    public void AdoptRead(T data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Interlocked.Increment(ref _version);
        var snapshot = new ResourceSnapshot<T>(
            data,
            _revisionSelector(data) ?? string.Empty,
            ResourceChangeOrigin.Read,
            SubmittedTag: null);
        _snapshot = snapshot;
        LoadError = null;
        BaselineChanged?.Invoke(snapshot);
    }

    /// <summary>Adopts a snapshot from an own save reply, carrying <paramref name="submittedTag"/> so listeners acknowledge before comparing.</summary>
    public void AdoptFromSave(T data, object? submittedTag = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        Interlocked.Increment(ref _version);
        var snapshot = new ResourceSnapshot<T>(
            data,
            _revisionSelector(data) ?? string.Empty,
            ResourceChangeOrigin.Save,
            submittedTag);
        _snapshot = snapshot;
        LoadError = null;
        SaveError = null;
        BaselineChanged?.Invoke(snapshot);
    }

    /// <summary>Loads the resource with version ordering, returning true only when the new snapshot was adopted.</summary>
    public async Task<bool> LoadAsync(CancellationToken ct = default) =>
        await LoadWithStatusAsync(ct) == ResourceLoadStatus.Loaded;

    /// <summary>
    /// Loads the resource with version ordering and distinguishes a read superseded by a newer one
    /// from an actual failure.
    /// </summary>
    public Task<ResourceLoadStatus> LoadWithStatusAsync(CancellationToken ct = default) =>
        LoadWithStatusCoreAsync(ResourceChangeOrigin.Read, submittedTag: null, ct);

    /// <summary>
    /// Reloads the resource immediately after an own save whose reply omitted full data, tagging
    /// the resulting snapshot with <paramref name="submittedTag"/> so listeners treat it as own.
    /// </summary>
    public Task<ResourceLoadStatus> LoadAfterOwnSaveAsync(object submittedTag, CancellationToken ct = default) =>
        LoadWithStatusCoreAsync(ResourceChangeOrigin.Save, submittedTag, ct);

    private Task<ResourceLoadStatus> LoadWithStatusCoreAsync(
        ResourceChangeOrigin origin,
        object? submittedTag,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_gatePhone))
        {
            return Task.FromResult(ResourceLoadStatus.Failed);
        }

        var generation = Volatile.Read(ref _generation);
        var version = Interlocked.Increment(ref _version);
        Interlocked.Increment(ref _activeLoads);
        var task = RunLoadAsync(generation, version, origin, submittedTag, ct);
        lock (_loadLock)
        {
            if (generation == Volatile.Read(ref _generation) && version >= _latestLoadVersion)
            {
                _latestLoadVersion = version;
                _latestLoadTask = task;
            }
        }

        return task;
    }

    private async Task<ResourceLoadStatus> RunLoadAsync(
        long generation,
        long version,
        ResourceChangeOrigin origin,
        object? submittedTag,
        CancellationToken ct)
    {
        var superseded = false;
        try
        {
            var data = await _loadFunc(_gatePhone, ct);
            if (generation != Volatile.Read(ref _generation))
            {
                return ResourceLoadStatus.Superseded;
            }

            if (!IsCurrent(version))
            {
                superseded = true;
            }
            else
            {
                var snapshot = new ResourceSnapshot<T>(
                    data,
                    _revisionSelector(data) ?? string.Empty,
                    origin,
                    submittedTag);
                _snapshot = snapshot;
                LoadError = null;
                BaselineChanged?.Invoke(snapshot);
                return ResourceLoadStatus.Loaded;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return ResourceLoadStatus.Superseded;
        }
        catch (Exception ex)
        {
            if (generation != Volatile.Read(ref _generation))
            {
                return ResourceLoadStatus.Superseded;
            }

            if (!IsCurrent(version))
            {
                superseded = true;
            }
            else
            {
                LoadError = string.IsNullOrWhiteSpace(ex.Message)
                    ? $"Could not load {_resourceLabel}."
                    : ex.Message;
                return ResourceLoadStatus.Failed;
            }
        }
        finally
        {
            if (generation == Volatile.Read(ref _generation))
            {
                Interlocked.Decrement(ref _activeLoads);
            }
        }

        return superseded
            ? await AwaitLatestIfSupersededAsync(generation, version, ct)
            : ResourceLoadStatus.Superseded;
    }

    private async Task<ResourceLoadStatus> AwaitLatestIfSupersededAsync(long generation, long version, CancellationToken ct)
    {
        while (true)
        {
            if (generation != Volatile.Read(ref _generation) || ct.IsCancellationRequested)
            {
                return ResourceLoadStatus.Superseded;
            }

            Task<ResourceLoadStatus>? latest;
            long latestVersion;
            lock (_loadLock)
            {
                latest = _latestLoadTask;
                latestVersion = _latestLoadVersion;
            }

            if (latest is null || latestVersion <= version)
            {
                return ResourceLoadStatus.Superseded;
            }

            if (latest.IsCompleted)
            {
                return latest.IsCompletedSuccessfully ? latest.Result : ResourceLoadStatus.Superseded;
            }

            ResourceLoadStatus result;
            try
            {
                result = await latest.WaitAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return ResourceLoadStatus.Superseded;
            }

            if (generation != Volatile.Read(ref _generation))
            {
                return ResourceLoadStatus.Superseded;
            }

            if (result != ResourceLoadStatus.Superseded)
            {
                return result;
            }
        }
    }

    /// <summary>
    /// Executes one serialized save against <paramref name="basedOn"/>, which must come from the
    /// snapshot the form displayed. If the owner has no baseline or already holds a newer
    /// snapshot than <paramref name="basedOn"/>, nothing is sent and a conflict is reported.
    /// Adopts returned data immediately (voiding older reads), never pairs a new revision with old
    /// data when the reply omits data, and reloads once on HTTP 409 <c>SETTINGS_CHANGED</c>.
    /// </summary>
    public Task<VersionedSaveResult<TReply>> SaveAsync<TReply>(
        string? basedOn,
        Func<string, CancellationToken, Task<TReply>> putFunc,
        Func<TReply, T?> extractData,
        object? submittedTag = null,
        CancellationToken ct = default) =>
        SaveAsync(basedOn, putFunc, extractData, _ => submittedTag, ct);

    /// <summary>
    /// Executes one serialized save with a reply-derived <paramref name="submittedTagSelector"/>
    /// (for example to distinguish HTTP 200 commits from HTTP 202 partial profile commits).
    /// </summary>
    public async Task<VersionedSaveResult<TReply>> SaveAsync<TReply>(
        string? basedOn,
        Func<string, CancellationToken, Task<TReply>> putFunc,
        Func<TReply, T?> extractData,
        Func<TReply, object?> submittedTagSelector,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(putFunc);
        ArgumentNullException.ThrowIfNull(extractData);
        ArgumentNullException.ThrowIfNull(submittedTagSelector);

        if (string.IsNullOrWhiteSpace(_gatePhone))
        {
            var msg = $"No active gate loaded for {_resourceLabel}.";
            SaveError = msg;
            return new VersionedSaveResult<TReply>(false, false, false, msg, default);
        }

        if (_snapshot is not { } current || string.IsNullOrWhiteSpace(current.Revision))
        {
            var msg = $"Cannot save {_resourceLabel} until the latest settings are loaded. Retry loading first.";
            SaveError = msg;
            return new VersionedSaveResult<TReply>(false, false, false, msg, default);
        }

        if (string.IsNullOrWhiteSpace(basedOn))
        {
            var msg = $"Cannot save {_resourceLabel} until the latest settings are loaded. Retry loading first.";
            SaveError = msg;
            return new VersionedSaveResult<TReply>(false, false, false, msg, default);
        }

        if (!string.Equals(current.Revision, basedOn, StringComparison.Ordinal))
        {
            var msg = $"Someone else changed {_resourceLabel}. Latest saved values were reloaded — review and save again.";
            SaveError = msg;
            BaselineChanged?.Invoke(current);
            return new VersionedSaveResult<TReply>(false, true, true, msg, default, IsSettingsChanged: true);
        }

        if (IsSaving)
        {
            var msg = $"A save for {_resourceLabel} is already in progress.";
            return new VersionedSaveResult<TReply>(false, false, false, msg, default);
        }

        var generation = Volatile.Read(ref _generation);
        IsSaving = true;
        SaveError = null;
        try
        {
            var reply = await putFunc(basedOn, ct);
            if (generation != Volatile.Read(ref _generation))
            {
                return new VersionedSaveResult<TReply>(false, false, false, null, default);
            }

            if (extractData(reply) is { } updated)
            {
                AdoptFromSave(updated, submittedTagSelector(reply));
            }
            else
            {
                // Reply omitted full data (e.g. PUT /settings or POST /bridges): void older reads
                // without pairing a new revision with stale data.
                Interlocked.Increment(ref _version);
            }

            return new VersionedSaveResult<TReply>(true, false, false, null, reply);
        }
        catch (DoorkingApiException ex) when (ex.IsSettingsChanged)
        {
            if (generation != Volatile.Read(ref _generation))
            {
                return new VersionedSaveResult<TReply>(false, false, false, null, default);
            }

            var loadStatus = await LoadWithStatusCoreAsync(ResourceChangeOrigin.ConflictReload, submittedTag: null, ct);
            if (generation != Volatile.Read(ref _generation))
            {
                return new VersionedSaveResult<TReply>(false, false, false, null, default);
            }

            var reloaded = loadStatus == ResourceLoadStatus.Loaded;
            var baseMsg = string.IsNullOrWhiteSpace(ex.Message)
                ? $"Someone else changed {_resourceLabel}."
                : ex.Message;
            var msg = reloaded
                ? $"{baseMsg} Latest saved values were reloaded — review and save again."
                : $"{baseMsg} Could not reload the latest values — retry loading before saving again.";
            SaveError = msg;
            return new VersionedSaveResult<TReply>(false, true, reloaded, msg, default, IsSettingsChanged: true);
        }
        catch (DoorkingApiException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
        {
            if (generation != Volatile.Read(ref _generation))
            {
                return new VersionedSaveResult<TReply>(false, false, false, null, default);
            }

            SaveError = ex.Message;
            return new VersionedSaveResult<TReply>(false, true, false, ex.Message, default);
        }
        catch (Exception ex)
        {
            if (generation != Volatile.Read(ref _generation))
            {
                return new VersionedSaveResult<TReply>(false, false, false, null, default);
            }

            SaveError = ex.Message;
            return new VersionedSaveResult<TReply>(false, false, false, ex.Message, default);
        }
        finally
        {
            if (generation == Volatile.Read(ref _generation))
            {
                IsSaving = false;
            }
        }
    }
}
