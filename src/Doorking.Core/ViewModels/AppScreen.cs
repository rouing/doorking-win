using System.Collections.ObjectModel;

namespace Doorking.Core.ViewModels;

public enum AppScreen
{
    Loading,
    SignIn,
    ForcedPasswordChange,
    GatePicker,
    ResidentPortal,
    StaffConsole,
}

internal static class ViewModelSyncHelper
{
    public static void SafeReplace<T>(object syncLock, ObservableCollection<T> target, IEnumerable<T>? items)
    {
        IList<T> copy = items is null ? Array.Empty<T>() : items.ToList();
        lock (syncLock)
        {
            if (target.Count == copy.Count)
            {
                var comparer = EqualityComparer<T>.Default;
                var identical = true;
                for (var i = 0; i < copy.Count; i++)
                {
                    if (!comparer.Equals(target[i], copy[i]))
                    {
                        identical = false;
                        break;
                    }
                }

                if (identical)
                {
                    return;
                }
            }

            target.Clear();
            foreach (var item in copy)
            {
                target.Add(item);
            }
        }
    }

    public static void SafeAddRange<T>(object syncLock, ObservableCollection<T> target, IEnumerable<T>? items)
    {
        if (items is null)
        {
            return;
        }

        var copy = items.ToList();
        lock (syncLock)
        {
            foreach (var item in copy)
            {
                target.Add(item);
            }
        }
    }

    public static bool SafeRemoveFirst<T>(object syncLock, ObservableCollection<T> target, Func<T, bool> predicate)
    {
        lock (syncLock)
        {
            var existing = target.FirstOrDefault(predicate);
            return existing is not null && target.Remove(existing);
        }
    }

    public static IReadOnlyList<T> Snapshot<T>(object syncLock, ObservableCollection<T> source)
    {
        lock (syncLock)
        {
            return [.. source];
        }
    }

    public static void PostToContext(SynchronizationContext? context, Action action)
    {
        if (context is null || ReferenceEquals(SynchronizationContext.Current, context))
        {
            action();
            return;
        }

        context.Post(static state => ((Action)state!)(), action);
    }

    // Runs state changes on the captured UI context and propagates completion to the caller.
    public static Task<T> InvokeOnContextAsync<T>(SynchronizationContext? context, Func<Task<T>> action)
    {
        if (context is null || ReferenceEquals(SynchronizationContext.Current, context))
        {
            return action();
        }

        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        PostToContext(context, async () =>
        {
            try
            {
                completion.TrySetResult(await action());
            }
            catch (OperationCanceledException ex)
            {
                completion.TrySetCanceled(ex.CancellationToken);
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        });
        return completion.Task;
    }

    public static Task InvokeOnContextAsync(SynchronizationContext? context, Action action) =>
        InvokeOnContextAsync(context, () =>
        {
            action();
            return Task.FromResult(true);
        });

    public static Task InvokeOnContextAsync(SynchronizationContext? context, Func<Task> action) =>
        InvokeOnContextAsync(context, async () =>
        {
            await action();
            return true;
        });
}

internal sealed class LoadCancellationScope
{
    private readonly object _lock = new();
    private CancellationTokenSource? _active;
    private long _version;

    public (CancellationTokenSource Cts, long Version) Begin(CancellationToken externalCt)
    {
        CancellationTokenSource? previous;
        CancellationTokenSource next;
        long version;
        lock (_lock)
        {
            version = ++_version;
            previous = _active;
            next = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
            _active = next;
        }

        if (previous is not null)
        {
            try
            {
                previous.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        return (next, version);
    }

    public bool IsCurrent(long version)
    {
        lock (_lock)
        {
            return _version == version;
        }
    }

    public void CancelActive()
    {
        CancellationTokenSource? previous;
        lock (_lock)
        {
            ++_version;
            previous = _active;
            _active = null;
        }

        if (previous is not null)
        {
            try
            {
                previous.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public void End(CancellationTokenSource cts)
    {
        lock (_lock)
        {
            if (ReferenceEquals(_active, cts))
            {
                _active = null;
            }
        }

        cts.Dispose();
    }
}
