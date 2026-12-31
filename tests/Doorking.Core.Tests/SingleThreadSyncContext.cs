using System.Collections.Concurrent;

namespace Doorking.Core.Tests;

/// <summary>
/// Single-threaded FIFO <see cref="SynchronizationContext"/> mirroring WinUI's UI thread so
/// view-model <c>PostToContext</c> continuations run serialized on one thread instead of racing on
/// xUnit's thread-pool <c>AsyncTestSyncContext</c>.
/// </summary>
internal static class SingleThreadSyncContext
{
    public static Task RunAsync(Func<Task> testBody)
    {
        ArgumentNullException.ThrowIfNull(testBody);

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queue = new BlockingCollection<(SendOrPostCallback Callback, object? State)>();

        var thread = new Thread(() =>
        {
            var previous = SynchronizationContext.Current;
            var context = new PumpSynchronizationContext(queue);
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                var task = testBody();
                task.ContinueWith(
                    t =>
                    {
                        if (t.IsFaulted)
                        {
                            tcs.TrySetException(t.Exception!.InnerExceptions);
                        }
                        else if (t.IsCanceled)
                        {
                            tcs.TrySetCanceled();
                        }
                        else
                        {
                            tcs.TrySetResult();
                        }

                        queue.CompleteAdding();
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);

                foreach (var (callback, state) in queue.GetConsumingEnumerable())
                {
                    callback(state);
                }
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
                queue.CompleteAdding();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
                queue.Dispose();
            }
        })
        {
            IsBackground = true,
            Name = "DoorkingTestUiThread",
        };

        thread.Start();
        return tcs.Task;
    }

    private sealed class PumpSynchronizationContext(
        BlockingCollection<(SendOrPostCallback Callback, object? State)> queue) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            try
            {
                queue.Add((d, state));
            }
            catch (InvalidOperationException)
            {
                // Pump already completed or disposed after test body finished.
            }
        }

        public override void Send(SendOrPostCallback d, object? state) => d(state);

        public override SynchronizationContext CreateCopy() => this;
    }
}
