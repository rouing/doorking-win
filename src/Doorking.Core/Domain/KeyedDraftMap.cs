namespace Doorking.Core.Domain;

/// <summary>
/// Generic edit-lifecycle map: each edit remembers the saved value it
/// started from, ends when the saved value changes under it or equals it, stays retained while
/// excluded from submit by a predicate (or pruned explicitly via <see cref="PruneLocked"/>),
/// secret edits end on external revision changes, and save acknowledgement
/// rebases newer in-flight edits onto the committed value so own saves never trigger false conflicts.
/// </summary>
public sealed class KeyedDraftMap<TKey, TValue>
    where TKey : notnull
{
    public readonly record struct DraftEntry(TValue StartSaved, TValue Value);

    private readonly Dictionary<TKey, DraftEntry> _edits;
    private readonly IEqualityComparer<TValue> _valueComparer;
    private readonly HashSet<TKey> _inFlightKeys;

    public KeyedDraftMap(
        IEqualityComparer<TKey>? keyComparer = null,
        IEqualityComparer<TValue>? valueComparer = null)
    {
        var kc = keyComparer ?? EqualityComparer<TKey>.Default;
        _edits = new Dictionary<TKey, DraftEntry>(kc);
        _inFlightKeys = new HashSet<TKey>(kc);
        _valueComparer = valueComparer ?? EqualityComparer<TValue>.Default;
    }

    /// <summary>Raised when an edit is added, modified, pruned, cleared, or dropped by reconciliation.</summary>
    public event Action? Changed;

    public int Count => _edits.Count;

    public bool HasEdits => _edits.Count > 0;

    public IEnumerable<TKey> Keys => _edits.Keys;

    public bool TryGetEdit(TKey key, out TValue value)
    {
        if (_edits.TryGetValue(key, out var entry))
        {
            value = entry.Value;
            return true;
        }

        value = default!;
        return false;
    }

    /// <summary>Gets an edit together with the saved value it is based on, which save acknowledgement keeps current.</summary>
    public bool TryGetEntry(TKey key, out DraftEntry entry) => _edits.TryGetValue(key, out entry);

    public Dictionary<TKey, TValue> SnapshotValues()
    {
        var copy = new Dictionary<TKey, TValue>(_edits.Count, _edits.Comparer);
        foreach (var (key, entry) in _edits)
        {
            copy[key] = entry.Value;
        }

        return copy;
    }

    /// <summary>
    /// Records an edit against <paramref name="currentSaved"/>. Typing the old saved value back
    /// while a save for this key is in flight stays an edit until the save ends.
    /// When <paramref name="keepWhenEqualToSaved"/> is true (for example an explicit choice for a
    /// field with no stored server value), the edit stays recorded even when it matches the default.
    /// </summary>
    public void SetEdit(TKey key, TValue value, TValue currentSaved, bool keepWhenEqualToSaved = false)
    {
        if (_edits.TryGetValue(key, out var existing))
        {
            if (!keepWhenEqualToSaved && !_inFlightKeys.Contains(key) && _valueComparer.Equals(value, currentSaved))
            {
                _edits.Remove(key);
                Changed?.Invoke();
                return;
            }

            if (_valueComparer.Equals(existing.Value, value))
            {
                return;
            }

            _edits[key] = new DraftEntry(existing.StartSaved, value);
            Changed?.Invoke();
            return;
        }

        if (!keepWhenEqualToSaved && _valueComparer.Equals(value, currentSaved))
        {
            return;
        }

        _edits[key] = new DraftEntry(currentSaved, value);
        Changed?.Invoke();
    }

    public void Remove(TKey key)
    {
        var removed = _edits.Remove(key);
        _inFlightKeys.Remove(key);
        if (removed)
        {
            Changed?.Invoke();
        }
    }

    public void Clear()
    {
        var hadEdits = _edits.Count > 0;
        _edits.Clear();
        _inFlightKeys.Clear();
        if (hadEdits)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Ends edits whose key is currently locked by the resulting values or capabilities.
    /// Returns the number of edits ended.
    /// </summary>
    public int PruneLocked(Func<TKey, bool> isEditable)
    {
        ArgumentNullException.ThrowIfNull(isEditable);
        if (_edits.Count == 0)
        {
            return 0;
        }

        var removed = 0;
        foreach (var key in _edits.Keys.ToArray())
        {
            if (!isEditable(key))
            {
                _edits.Remove(key);
                _inFlightKeys.Remove(key);
                removed++;
            }
        }

        if (removed > 0)
        {
            Changed?.Invoke();
        }

        return removed;
    }

    /// <summary>
    /// Marks eligible edits as submitted and returns a snapshot to send.
    /// When <paramref name="include"/> is supplied, keys for which it returns <see langword="false"/>
    /// remain retained locally without being sent or marked in-flight.
    /// </summary>
    public Dictionary<TKey, TValue> BeginSubmit(Func<TKey, bool>? include = null)
    {
        var snapshot = new Dictionary<TKey, TValue>(_edits.Count, _edits.Comparer);
        _inFlightKeys.Clear();
        foreach (var (key, entry) in _edits)
        {
            if (include is not null && !include(key))
            {
                continue;
            }

            snapshot[key] = entry.Value;
            _inFlightKeys.Add(key);
        }

        return snapshot;
    }

    /// <summary>
    /// Ends the in-flight state without restoring retired edits or renewing starting values.
    /// Any edit that now equals <paramref name="currentSavedSelector"/> (if provided) ends,
    /// unless it is in <paramref name="preserveKeys"/>.
    /// </summary>
    public void EndSubmitFailed(
        Func<TKey, TValue>? currentSavedSelector = null,
        IReadOnlySet<TKey>? preserveKeys = null)
    {
        if (currentSavedSelector is not null)
        {
            foreach (var key in _inFlightKeys.ToArray())
            {
                if (preserveKeys is not null && preserveKeys.Contains(key))
                {
                    continue;
                }

                if (_edits.TryGetValue(key, out var entry)
                    && _valueComparer.Equals(entry.Value, currentSavedSelector(key)))
                {
                    _edits.Remove(key);
                }
            }
        }

        _inFlightKeys.Clear();
    }

    /// <summary>
    /// Acknowledges a successful save: removes edits that still match <paramref name="submitted"/>
    /// (after optional <paramref name="normalize"/>) and rebases newer in-flight edits onto the
    /// committed value so a follow-up reload never treats our own save as an external conflict.
    /// </summary>
    public void AcknowledgeSubmitted(
        IReadOnlyDictionary<TKey, TValue> submitted,
        Func<TKey, TValue, TValue>? normalize = null)
    {
        ArgumentNullException.ThrowIfNull(submitted);
        foreach (var (key, rawSubmitted) in submitted)
        {
            _inFlightKeys.Remove(key);
            if (!_edits.TryGetValue(key, out var current))
            {
                continue;
            }

            var submittedValue = normalize is not null ? normalize(key, rawSubmitted) : rawSubmitted;
            var currentValue = normalize is not null ? normalize(key, current.Value) : current.Value;
            if (_valueComparer.Equals(currentValue, submittedValue))
            {
                _edits.Remove(key);
            }
            else
            {
                _edits[key] = new DraftEntry(submittedValue, current.Value);
            }
        }
    }

    /// <summary>
    /// Reconciles edits against a reloaded baseline. Secret keys end whenever
    /// <paramref name="revisionChanged"/> is true (unless <paramref name="isOwn202Answer"/>).
    /// Returns the number of edits ended because another admin changed the saved value under them.
    /// With <paramref name="rebaseOnDifference"/>, a changed saved value is the server's form of our own save, so
    /// edits move onto it instead of ending.
    /// </summary>
    public int ReconcileWithSaved(
        Func<TKey, TValue> savedSelector,
        Func<TKey, bool>? isEditable = null,
        IReadOnlySet<TKey>? secretKeys = null,
        bool revisionChanged = false,
        bool isOwn202Answer = false,
        Func<TKey, TValue, TValue>? normalize = null,
        IReadOnlySet<TKey>? preserveKeys = null,
        bool rebaseOnDifference = false)
    {
        ArgumentNullException.ThrowIfNull(savedSelector);
        if (_edits.Count == 0)
        {
            return 0;
        }

        var droppedByOtherAdmin = 0;
        var lockedRemoved = 0;
        foreach (var key in _edits.Keys.ToArray())
        {
            if (isEditable is not null && !isEditable(key))
            {
                _edits.Remove(key);
                _inFlightKeys.Remove(key);
                lockedRemoved++;
                continue;
            }

            if (preserveKeys is not null && preserveKeys.Contains(key))
            {
                continue;
            }

            if (secretKeys is not null && secretKeys.Contains(key))
            {
                if (revisionChanged && !isOwn202Answer)
                {
                    _edits.Remove(key);
                    _inFlightKeys.Remove(key);
                    droppedByOtherAdmin++;
                }

                continue;
            }

            var entry = _edits[key];
            var rawSaved = savedSelector(key);
            var nextSaved = normalize is not null ? normalize(key, rawSaved) : rawSaved;
            var curVal = normalize is not null ? normalize(key, entry.Value) : entry.Value;
            var startVal = normalize is not null ? normalize(key, entry.StartSaved) : entry.StartSaved;

            if (_valueComparer.Equals(nextSaved, curVal))
            {
                _edits.Remove(key);
                _inFlightKeys.Remove(key);
                continue;
            }

            if (!_valueComparer.Equals(nextSaved, startVal))
            {
                if (rebaseOnDifference)
                {
                    _edits[key] = new DraftEntry(rawSaved, entry.Value);
                    continue;
                }

                _edits.Remove(key);
                _inFlightKeys.Remove(key);
                droppedByOtherAdmin++;
            }
        }

        if (droppedByOtherAdmin > 0 || lockedRemoved > 0)
        {
            Changed?.Invoke();
        }

        return droppedByOtherAdmin;
    }
}
