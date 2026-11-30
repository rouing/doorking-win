using Doorking.Core;
using Doorking.Core.Auth;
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
        InitializeComponent();

        var services = new ServiceCollection();
        services.AddSingleton<ISessionStore, DpapiSessionStore>();
        services.AddSingleton<WindowsHelloService>();
        services.AddSingleton<WinUiStepUpCoordinator>();
        services.AddSingleton<IStepUpCoordinator>(sp => sp.GetRequiredService<WinUiStepUpCoordinator>());
        services.AddSingleton<MediaPreviewService>();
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
        if (launchUri is null)
        {
            try
            {
                var appArgs = AppInstance.GetCurrent().GetActivatedEventArgs();
                launchUri = Program.ExtractProtocolUri(appArgs);
            }
            catch
            {
                // Ignore if activation arguments are unavailable in unpackaged mode.
            }
        }

        _ = MainWindow.InitializeAsync(launchUri);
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
