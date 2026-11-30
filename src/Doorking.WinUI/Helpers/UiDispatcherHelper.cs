using System.Collections.ObjectModel;
using Microsoft.UI.Dispatching;

namespace Doorking.WinUI.Helpers;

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

        target.Clear();
        foreach (var item in snapshot)
        {
            target.Add(item);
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

    private static void InvokeGuarded(Action action, string context)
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
