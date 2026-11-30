using System.Collections.ObjectModel;
using Microsoft.UI.Dispatching;

namespace Doorking.WinUI.Helpers;

public static class UiDispatcherHelper
{
    public static void RunOnUi(DispatcherQueue? dispatcher, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (dispatcher is null || dispatcher.HasThreadAccess)
        {
            action();
            return;
        }

        dispatcher.TryEnqueue(() => action());
    }

    public static void EnqueueOnUi(DispatcherQueue? dispatcher, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (dispatcher is null)
        {
            action();
            return;
        }

        dispatcher.TryEnqueue(DispatcherQueuePriority.Normal, () => action());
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

        var snapshot = source as IList<T> ?? source.ToList();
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
}
