using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;

namespace Doorking.WinUI;

public static class Program
{
    private const string InstanceKey = "DoorkingGateMain";
    private const uint CwmoDefault = 0;
    private const uint Infinite = 0xFFFFFFFF;

    [STAThread]
    public static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();

        var isRedirected = DecideRedirection();
        if (isRedirected)
        {
            return 0;
        }

        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });

        return 0;
    }

    private static bool DecideRedirection()
    {
        try
        {
            var activationArgs = AppInstance.GetCurrent().GetActivatedEventArgs();
            var keyInstance = AppInstance.FindOrRegisterForKey(InstanceKey);

            if (keyInstance.IsCurrent)
            {
                keyInstance.Activated += OnInstanceActivated;
                return false;
            }

            RedirectActivationTo(activationArgs, keyInstance);
            return true;
        }
        catch
        {
            // Fall back to normal startup if app lifecycle redirection is unavailable.
            return false;
        }
    }

    private static void OnInstanceActivated(object? sender, AppActivationArguments args)
    {
        var uri = ExtractProtocolUri(args);
        App.HandleExternalActivation(uri);
    }

    internal static Uri? ExtractProtocolUri(AppActivationArguments? args)
    {
        if (args is { Kind: ExtendedActivationKind.Protocol, Data: IProtocolActivatedEventArgs protocolArgs })
        {
            return protocolArgs.Uri;
        }

        return null;
    }

    private static void RedirectActivationTo(AppActivationArguments args, AppInstance keyInstance)
    {
        var redirectEventHandle = CreateEvent(IntPtr.Zero, true, false, null);
        if (redirectEventHandle == IntPtr.Zero)
        {
            return;
        }

        try
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await keyInstance.RedirectActivationToAsync(args).AsTask().ConfigureAwait(false);
                }
                finally
                {
                    _ = SetEvent(redirectEventHandle);
                }
            });

            _ = CoWaitForMultipleObjects(CwmoDefault, Infinite, 1, [redirectEventHandle], out _);
        }
        finally
        {
            _ = CloseHandle(redirectEventHandle);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateEvent(
        IntPtr lpEventAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bManualReset,
        [MarshalAs(UnmanagedType.Bool)] bool bInitialState,
        string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetEvent(IntPtr hEvent);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("ole32.dll")]
    private static extern uint CoWaitForMultipleObjects(
        uint dwFlags,
        uint dwMilliseconds,
        uint nHandles,
        IntPtr[] pHandles,
        out uint dwIndex);
}
