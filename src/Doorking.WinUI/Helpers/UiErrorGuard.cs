namespace Doorking.WinUI.Helpers;

/// <summary>
/// Wraps <c>async void</c> UI event handlers and inline async lambdas so unhandled exceptions
/// never escape into <c>CoreMessagingXP.dll</c> (<c>0xc000027b</c>).
/// </summary>
public static class UiErrorGuard
{
    public static void Report(Exception ex, string context = "UI")
    {
        ArgumentNullException.ThrowIfNull(ex);
        if (ex is OperationCanceledException)
        {
            return;
        }

        App.WriteCrashLog(context, ex);
    }

    public static async Task RunAsync(
        Func<Task> action,
        Action<string>? onError = null,
        string context = "UI")
    {
        ArgumentNullException.ThrowIfNull(action);

        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            // Expected cancellation when navigating away or closing dialogs.
        }
        catch (Exception ex)
        {
            Report(ex, context);
            onError?.Invoke(ex.Message);
        }
    }
}
