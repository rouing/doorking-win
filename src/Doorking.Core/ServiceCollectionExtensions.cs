using Doorking.Core.Auth;
using Doorking.Core.Bridge;
using Doorking.Core.Domain;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Doorking.Core;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers <c>Doorking.Core</c> networking, authentication, SSE streaming, and ViewModels.
    /// Platform heads (such as <c>Doorking.WinUI</c>) may register a custom <see cref="ISessionStore"/>
    /// or <see cref="IStepUpCoordinator"/> before calling this method.
    /// </summary>
    public static IServiceCollection AddDoorkingCore(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<ISessionStore, InMemorySessionStore>();

        services.TryAddSingleton(sp =>
        {
            var store = sp.GetRequiredService<ISessionStore>();
            var stepUp = sp.GetService<IStepUpCoordinator>();
            var sockets = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                AutomaticDecompression = System.Net.DecompressionMethods.All,
            };
            return new DoorkingAuthHandler(store, sockets, stepUp);
        });

        services.TryAddSingleton(sp =>
        {
            var authHandler = sp.GetRequiredService<DoorkingAuthHandler>();
            var httpClient = new HttpClient(authHandler, disposeHandler: false)
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            return new DoorkingApiClient(httpClient, sp.GetRequiredService<ISessionStore>());
        });

        services.TryAddSingleton(sp =>
        {
            var store = sp.GetRequiredService<ISessionStore>();
            var sockets = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                KeepAlivePingDelay = TimeSpan.FromSeconds(30),
                KeepAlivePingTimeout = TimeSpan.FromSeconds(15),
                KeepAlivePingPolicy = HttpKeepAlivePingPolicy.Always,
            };
            var sseAuthHandler = new DoorkingAuthHandler(store, sockets, stepUpCoordinator: null)
            {
                DefaultRequestTimeout = Timeout.InfiniteTimeSpan,
            };
            var sseHttpClient = new HttpClient(sseAuthHandler, disposeHandler: true)
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            return new GateSseClient(sseHttpClient, store);
        });

        services.TryAddSingleton<BridgeAdminLockRegistry>();
        services.TryAddSingleton(sp => new GateResourceRegistry(sp.GetRequiredService<DoorkingApiClient>()));
        services.TryAddSingleton<AppShellViewModel>();
        services.TryAddTransient<SignInViewModel>();
        services.TryAddTransient<GatePickerViewModel>();
        services.TryAddTransient<ResidentPortalViewModel>();
        services.TryAddTransient<StaffGateViewModel>();
        services.TryAddTransient<AccountSettingsViewModel>();
        services.TryAddTransient<InsightsViewModel>();
        services.TryAddTransient<HistoryViewModel>();
        services.TryAddTransient<SchedulesViewModel>();
        services.TryAddTransient<BoardSettingsViewModel>();
        services.TryAddTransient<SystemSettingsViewModel>();

        return services;
    }
}
