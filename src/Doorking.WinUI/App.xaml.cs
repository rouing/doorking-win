using Doorking.Core;
using Doorking.Core.Auth;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace Doorking.WinUI;

public partial class App : Application
{
    private static Uri? _pendingLaunchUri;
    private readonly ServiceProvider _serviceProvider;

    public App()
    {
        CrashReporter.AttachApplicationHandlers(this);
        InitializeComponent();

        var services = new ServiceCollection();
        services.AddSingleton<ISessionStore, DpapiSessionStore>();
        services.AddSingleton<DialogService>();
        services.AddSingleton<WindowsHelloService>();
        services.AddSingleton<WinUiStepUpCoordinator>();
        services.AddSingleton<IStepUpCoordinator>(sp => sp.GetRequiredService<WinUiStepUpCoordinator>());
        services.AddSingleton<MediaPreviewService>();
        services.AddSingleton<WinRtBridgeBleClient>();
        services.AddSingleton<OverlayHostService>();
        services.AddDoorkingCore();

        _serviceProvider = services.BuildServiceProvider();
    }

    public static App CurrentApp => (App)Current;

    public IServiceProvider Services => _serviceProvider;

    public MainWindow? MainWindow { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        MainWindow = new MainWindow(_serviceProvider);
        MainWindow.Activate();

        Uri? launchUri = Interlocked.Exchange(ref _pendingLaunchUri, null);
        if (launchUri is null
            && ProtocolRegistrationService.IsPackaged()
            && !Program.PackagedActivationCaptured)
        {
            try
            {
                var appArgs = AppInstance.GetCurrent().GetActivatedEventArgs();
                launchUri = Program.ExtractProtocolUri(appArgs);
            }
            catch
            {
                // Ignore if activation arguments are unavailable.
            }
        }

        _ = InitializeMainWindowAsync(MainWindow, launchUri);
    }

    private static async Task InitializeMainWindowAsync(MainWindow window, Uri? launchUri)
    {
        try
        {
            await window.InitializeAsync(launchUri);
        }
        catch (Exception ex)
        {
            WriteCrashLog("InitializeMainWindowAsync", ex);
            window.ShowFatalStartupError(ex.Message);
        }
    }

    internal static void WriteCrashLog(string source, Exception ex)
    {
        _ = CrashReporter.WriteLog(source, ex, includeRecentFirstChance: false);
    }

    internal static void HandleExternalActivation(Uri? uri)
    {
        if (Current is App app && app.MainWindow is { } window)
        {
            window.HandleRedirectedActivation(uri);
            return;
        }

        if (uri is not null)
        {
            Interlocked.Exchange(ref _pendingLaunchUri, uri);
        }
    }
}
