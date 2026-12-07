using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;

namespace Doorking.WinUI;

public static class Program
{
    private const string InstanceKey = "DoorkingGateMain";
    private const string ActivateSentinel = "__ACTIVATE__";
    private const uint CwmoDefault = 0;
    private const uint Infinite = 0xFFFFFFFF;

    private static Mutex? _singleInstanceMutex;
    private static CancellationTokenSource? _pipeCts;

    internal static bool PackagedActivationCaptured { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        CrashReporter.InstallEarlyHandlers();
        WinRT.ComWrappersSupport.InitializeComWrappers();

        var cliUri = TryExtractProtocolUriFromArgs(args);
        Uri? launchUri = cliUri;
        var isPackaged = ProtocolRegistrationService.IsPackaged();

        if (isPackaged)
        {
            if (DecidePackagedRedirection(out var packagedLaunchUri))
            {
                return 0;
            }

            if (packagedLaunchUri is not null)
            {
                launchUri = packagedLaunchUri;
            }
        }
        else
        {
            if (DecideUnpackagedRedirection(cliUri))
            {
                return 0;
            }

            ProtocolRegistrationService.EnsureRegisteredInBackground();
        }

        if (launchUri is not null)
        {
            App.HandleExternalActivation(launchUri);
        }

        try
        {
            Application.Start(p =>
            {
                var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                _ = new App();
            });
        }
        catch (Exception ex)
        {
            CrashReporter.ReportFatal("Program.Main", ex);
            throw;
        }
        finally
        {
            CleanupUnpackagedSingleInstance();
        }

        return 0;
    }

    internal static Uri? TryExtractProtocolUriFromArgs(string[]? args)
    {
        if (args is null || args.Length == 0)
        {
            return null;
        }

        foreach (var raw in args)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var candidate = raw.Trim().Trim('"');
            if (!candidate.StartsWith($"{ProtocolRegistrationService.Scheme}://", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri)
                && string.Equals(uri.Scheme, ProtocolRegistrationService.Scheme, StringComparison.OrdinalIgnoreCase))
            {
                return uri;
            }
        }

        return null;
    }

    private static bool DecidePackagedRedirection(out Uri? packagedLaunchUri)
    {
        packagedLaunchUri = null;
        try
        {
            var activationArgs = AppInstance.GetCurrent().GetActivatedEventArgs();
            var keyInstance = AppInstance.FindOrRegisterForKey(InstanceKey);

            if (keyInstance.IsCurrent)
            {
                keyInstance.Activated += OnInstanceActivated;
                packagedLaunchUri = ExtractProtocolUri(activationArgs);
                PackagedActivationCaptured = true;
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

    private static bool DecideUnpackagedRedirection(Uri? cliUri)
    {
        var userKey = GetSanitizedUserKey();
        var mutexName = $@"Local\DoorkingGate_SingleInstance_{userKey}";
        var pipeName = $"DoorkingGate_Activation_{userKey}";

        try
        {
            var mutex = new Mutex(initiallyOwned: true, name: mutexName, out var createdNew);
            if (!createdNew)
            {
                mutex.Dispose();
                ForwardActivationOverPipe(pipeName, cliUri);
                return true;
            }

            _singleInstanceMutex = mutex;
            _pipeCts = new CancellationTokenSource();
            StartPipeListener(pipeName, _pipeCts.Token);
            return false;
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("DecideUnpackagedRedirection", ex);
            return false;
        }
    }

    private static void ForwardActivationOverPipe(string pipeName, Uri? cliUri)
    {
        var payload = cliUri?.AbsoluteUri ?? ActivateSentinel;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.None);
                client.Connect(timeout: 2500);
                using var writer = new StreamWriter(client, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
                {
                    AutoFlush = true,
                };
                writer.WriteLine(payload);
                return;
            }
            catch
            {
                if (attempt == 0)
                {
                    Thread.Sleep(200);
                }
            }
        }
    }

    private static void StartPipeListener(string pipeName, CancellationToken ct)
    {
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        pipeName,
                        PipeDirection.In,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    var trimmed = line.Trim();
                    if (string.Equals(trimmed, ActivateSentinel, StringComparison.Ordinal))
                    {
                        App.HandleExternalActivation(null);
                    }
                    else if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
                        && string.Equals(uri.Scheme, ProtocolRegistrationService.Scheme, StringComparison.OrdinalIgnoreCase))
                    {
                        App.HandleExternalActivation(uri);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    if (!ct.IsCancellationRequested)
                    {
                        try
                        {
                            await Task.Delay(150, ct).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                    }
                }
            }
        }, ct);
    }

    private static void CleanupUnpackagedSingleInstance()
    {
        var cts = Interlocked.Exchange(ref _pipeCts, null);
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch
            {
                // Ignore cancellation exceptions on shutdown.
            }

            cts.Dispose();
        }

        var mutex = Interlocked.Exchange(ref _singleInstanceMutex, null);
        if (mutex is not null)
        {
            try
            {
                mutex.ReleaseMutex();
            }
            catch
            {
                // Ignore if mutex was not owned on this thread.
            }

            mutex.Dispose();
        }
    }

    private static string GetSanitizedUserKey()
    {
        var raw = $"{Environment.UserDomainName}_{Environment.UserName}";
        if (string.IsNullOrWhiteSpace(raw) || raw == "_")
        {
            return "default";
        }

        var sb = new StringBuilder(Math.Min(raw.Length, 64));
        foreach (var ch in raw)
        {
            if (sb.Length >= 64)
            {
                break;
            }

            sb.Append(char.IsLetterOrDigit(ch) ? ch : '_');
        }

        return sb.Length > 0 ? sb.ToString() : "default";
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
