using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI.Dispatching;

namespace Doorking.WinUI.Helpers;

public sealed class RangeObservableCollection<T> : ObservableCollection<T>
{
    public RangeObservableCollection()
    {
    }

    public RangeObservableCollection(IEnumerable<T> collection)
        : base(collection)
    {
    }

    public void ReplaceAll(IReadOnlyList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        CheckReentrancy();

        Items.Clear();
        if (Items is List<T> list && list.Capacity < items.Count)
        {
            list.Capacity = items.Count;
        }

        for (var i = 0; i < items.Count; i++)
        {
            Items.Add(items[i]);
        }

        OnPropertyChanged(new PropertyChangedEventArgs("Count"));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

public sealed class UiCoalescer
{
    private int _scheduled;
    private Action? _latestAction;
    private string _latestContext = "UiCoalescer.Request";

    public void Request(DispatcherQueue? dispatcher, Action action, string context = "UiCoalescer.Request")
    {
        ArgumentNullException.ThrowIfNull(action);

        Volatile.Write(ref _latestAction, action);
        Volatile.Write(ref _latestContext, context);

        if (Interlocked.Exchange(ref _scheduled, 1) != 0)
        {
            return;
        }

        if (dispatcher is null)
        {
            Flush();
            return;
        }

        if (!dispatcher.TryEnqueue(DispatcherQueuePriority.Normal, Flush))
        {
            Interlocked.Exchange(ref _scheduled, 0);
        }
    }

    private void Flush()
    {
        Interlocked.Exchange(ref _scheduled, 0);
        var action = Volatile.Read(ref _latestAction);
        var context = Volatile.Read(ref _latestContext);
        if (action is not null)
        {
            UiDispatcherHelper.InvokeGuarded(action, context);
        }
    }
}

public static class UiDispatcherHelper
{
    public static void RunOnUi(DispatcherQueue? dispatcher, Action action, string context = "UiDispatcherHelper.RunOnUi")
    {
        ArgumentNullException.ThrowIfNull(action);

        if (dispatcher is null || dispatcher.HasThreadAccess)
        {
            InvokeGuarded(action, context);
            return;
        }

        dispatcher.TryEnqueue(() => InvokeGuarded(action, context));
    }

    public static void EnqueueOnUi(DispatcherQueue? dispatcher, Action action, string context = "UiDispatcherHelper.EnqueueOnUi")
    {
        ArgumentNullException.ThrowIfNull(action);

        if (dispatcher is null)
        {
            InvokeGuarded(action, context);
            return;
        }

        dispatcher.TryEnqueue(DispatcherQueuePriority.Normal, () => InvokeGuarded(action, context));
    }

    public static Task<T> RunOnUiAsync<T>(DispatcherQueue dispatcher, Func<Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(action);

        if (dispatcher.HasThreadAccess)
        {
            return action();
        }

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dispatcher.TryEnqueue(async () =>
        {
            try
            {
                var result = await action();
                tcs.TrySetResult(result);
            }
            catch (Exception ex)
            {
                UiErrorGuard.Report(ex, "UiDispatcherHelper.RunOnUiAsync");
                tcs.TrySetException(ex);
            }
        }))
        {
            tcs.TrySetCanceled();
        }

        return tcs.Task;
    }

    public static void SyncCollection<T>(
        ObservableCollection<T> target,
        IEnumerable<T> source,
        IEqualityComparer<T>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);

        if (ReferenceEquals(target, source))
        {
            return;
        }

        var snapshot = SafeSnapshot(source);
        var eq = comparer ?? EqualityComparer<T>.Default;

        if (target.Count == snapshot.Count)
        {
            var identical = true;
            for (var i = 0; i < snapshot.Count; i++)
            {
                if (!eq.Equals(target[i], snapshot[i]))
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

        if (target is RangeObservableCollection<T> rangeTarget
            && (target.Count == 0 || snapshot.Count == 0 || Math.Abs(target.Count - snapshot.Count) > 8))
        {
            rangeTarget.ReplaceAll(snapshot);
            return;
        }

        if (snapshot.Count == 0)
        {
            if (target.Count > 0)
            {
                target.Clear();
            }

            return;
        }

        var commonCount = Math.Min(target.Count, snapshot.Count);
        for (var i = 0; i < commonCount; i++)
        {
            if (!eq.Equals(target[i], snapshot[i]))
            {
                target[i] = snapshot[i];
            }
        }

        for (var i = target.Count - 1; i >= snapshot.Count; i--)
        {
            target.RemoveAt(i);
        }

        for (var i = commonCount; i < snapshot.Count; i++)
        {
            target.Add(snapshot[i]);
        }
    }

    private static List<T> SafeSnapshot<T>(IEnumerable<T> source)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                return [.. source];
            }
            catch (InvalidOperationException ex) when (attempt < 2)
            {
                UiErrorGuard.Report(ex, "UiDispatcherHelper.SyncCollection.Retry");
            }
        }

        return [];
    }

    internal static void InvokeGuarded(Action action, string context)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            UiErrorGuard.Report(ex, context);
        }
    }
}
