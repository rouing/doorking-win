namespace Doorking.Core.Domain;

/// <summary>A change that failed after the user left the gate, when its page could no longer show the error.</summary>
public sealed record UnseenGateFailure(GateResources Gate, string Error);

/// <summary>Stops an action after the user left its gate or signed out. Nothing is left for it to update.</summary>
public sealed class GateActionLeftException : OperationCanceledException;

/// <summary>
/// Ties the actions a page starts to the gate and sign-in it showed at that time. An action that ends later cannot
/// change the busy state or messages of what the page shows by then.
/// </summary>
public sealed class GatePageSession
{
    private readonly GateResourceRegistry _registry;

    public GatePageSession(GateResourceRegistry registry) =>
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));

    /// <summary>Changes each time the page starts over for another gate or sign-in.</summary>
    public int Version { get; private set; }

    /// <summary>Starts over. The page must reset its own busy state, because running actions no longer do.</summary>
    public void Restart() => Version++;

    /// <summary>
    /// Runs <paramref name="body"/> for <paramref name="gate"/>. Errors go to <paramref name="showError"/> while the page
    /// still shows that gate. A failed change is also reported through <see cref="GateResourceRegistry"/> when the user
    /// has left the gate. Returns <paramref name="whenStopped"/> after an error or when the page moved on. Cancelling
    /// <paramref name="ct"/> throws and shows nothing.
    /// </summary>
    public async Task<T> RunAsync<T>(
        GateResources gate,
        Action<bool> setBusy,
        Action<string?> showError,
        T whenStopped,
        Func<GateAction, Task<T>> body,
        Func<Exception, string>? formatError = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(setBusy);
        ArgumentNullException.ThrowIfNull(showError);
        ArgumentNullException.ThrowIfNull(body);

        var version = Version;
        var action = new GateAction(this, _registry, gate, showError);
        setBusy(true);
        try
        {
            return await body(action);
        }
        catch (GateActionLeftException)
        {
            return whenStopped;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            action.EndWithError(ex, formatError?.Invoke(ex) ?? ex.Message);
            return whenStopped;
        }
        finally
        {
            if (version == Version)
            {
                setBusy(false);
            }
        }
    }
}

/// <summary>One running action of a <see cref="GatePageSession"/>.</summary>
public sealed class GateAction
{
    private readonly GatePageSession _page;
    private readonly GateResourceRegistry _registry;
    private readonly Action<string?> _showError;
    private readonly int _pageVersion;
    private readonly int _gateView;
    private readonly (string? ServerUrl, string? Token) _signIn;
    private Exception? _changeError;

    internal GateAction(GatePageSession page, GateResourceRegistry registry, GateResources gate, Action<string?> showError)
    {
        _page = page;
        _registry = registry;
        _showError = showError;
        _pageVersion = page.Version;
        _gateView = registry.GateView;
        _signIn = registry.CurrentSessionIdentity;
        Gate = gate;
    }

    /// <summary>The gate the action was started on. Use this, not the page's current gate, for every request.</summary>
    public GateResources Gate { get; }

    public string Phone => Gate.GatePhone;

    public bool IsSignedIn => _registry.CurrentSessionIdentity == _signIn;

    /// <summary>True while the user is still on the page, gate and sign-in the action was started on.</summary>
    public bool IsCurrent => _page.Version == _pageVersion && _registry.GateView == _gateView && IsSignedIn;

    /// <summary>
    /// Awaits the change. If it throws, or <paramref name="getError"/> finds an error in the reply, the change counts as
    /// failed. Pass a change that takes several requests as one task, so that it finishes after the user leaves the gate.
    /// </summary>
    public async Task<T> SaveAsync<T>(Task<T> change, Func<T, string?>? getError = null)
    {
        ArgumentNullException.ThrowIfNull(change);
        T reply;
        try
        {
            reply = await change;
        }
        catch (Exception ex)
        {
            _changeError = ex;
            throw;
        }

        if (getError?.Invoke(reply) is { } error)
        {
            Fail(error);
        }

        ThrowIfLeft();
        return reply;
    }

    /// <summary>Awaits a change that returns nothing. If it throws, the change counts as failed.</summary>
    public async Task SaveAsync(Task change)
    {
        ArgumentNullException.ThrowIfNull(change);
        try
        {
            await change;
        }
        catch (Exception ex)
        {
            _changeError = ex;
            throw;
        }

        ThrowIfLeft();
    }

    /// <summary>Awaits a save through <see cref="VersionedResource{T}"/> and reports its error if it failed.</summary>
    public async Task<VersionedSaveResult<TReply>> SaveVersionedAsync<TReply>(Task<VersionedSaveResult<TReply>> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var save = await change;
        if (!save.Succeeded)
        {
            Fail(save.ErrorMessage);
        }

        ThrowIfLeft();
        return save;
    }

    /// <summary>Awaits a read or test that changes nothing, so its failure matters only to the page.</summary>
    public async Task<T> ReadAsync<T>(Task<T> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var reply = await read;
        ThrowIfLeft();
        return reply;
    }

    /// <inheritdoc cref="ReadAsync{T}(Task{T})"/>
    public async Task ReadAsync(Task read)
    {
        ArgumentNullException.ThrowIfNull(read);
        await read;
        ThrowIfLeft();
    }

    public void ThrowIfLeft()
    {
        if (!IsCurrent)
        {
            throw new GateActionLeftException();
        }
    }

    /// <summary>Stops a change between two requests, so the next one is not sent for another user.</summary>
    public void ThrowIfSignedOut()
    {
        if (!IsSignedIn)
        {
            throw new GateActionLeftException();
        }
    }

    /// <summary>Reports that the change failed, on the page or, if the user has left the gate, in the app.</summary>
    public void Fail(string? error)
    {
        if (IsCurrent)
        {
            _showError(error);
        }

        ReportIfUnseen(error);
    }

    /// <summary>Reports a failed change in the app only if the user has left the gate. Says nothing after sign-out.</summary>
    public void ReportIfUnseen(string? error)
    {
        if (!string.IsNullOrWhiteSpace(error) && IsSignedIn && !IsCurrent)
        {
            _registry.ReportUnseenFailure(Gate, error);
        }
    }

    internal void EndWithError(Exception exception, string error)
    {
        if (ReferenceEquals(exception, _changeError))
        {
            Fail(error);
        }
        else if (IsCurrent)
        {
            _showError(error);
        }
    }
}
