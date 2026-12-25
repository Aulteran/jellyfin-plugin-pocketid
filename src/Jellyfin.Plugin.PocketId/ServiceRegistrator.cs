using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.Passwords;
using Jellyfin.Plugin.PocketId.Scim;
using Jellyfin.Plugin.PocketId.SignIn;
using Jellyfin.Plugin.PocketId.SignOut;
using Jellyfin.Plugin.PocketId.State;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Authentication;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PocketId;

/// <summary>Adds the plugin's services to Jellyfin.</summary>
public sealed class ServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        // In Jellyfin's data folder. It treats every folder below "plugins" as a plugin.
        serviceCollection.AddSingleton(services => new StateStore(
            Path.Combine(services.GetRequiredService<IApplicationPaths>().DataPath, "pocketid"),
            services.GetRequiredService<ILogger<StateStore>>()));
        serviceCollection.AddSingleton<IJellyfinServer, JellyfinServer>();
        serviceCollection.AddSingleton<IAuthenticationProvider, RefusingAuthenticationProvider>();
        AddCore(serviceCollection);
        serviceCollection.AddHostedService<StartupRecovery>();
    }

    /// <summary>Adds the services that do not depend on Jellyfin.</summary>
    /// <param name="services">The services.</param>
    internal static void AddCore(IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<SignInRequests>();
        services.AddSingleton<PocketIdClient>();
        services.AddSingleton<AccountService>();
        services.AddSingleton<LogoutTokenReader>();
        services.AddSingleton<LogoutRefusals>();
        services.AddSingleton<ScimAccess>();
        services.AddSingleton<ScimService>();
        services.Configure<MvcOptions>(options => options.Filters.Add(new UserEditFilter()));
    }

    /// <summary>Runs <see cref="AccountService.RecoverAsync"/> once. It never stops Jellyfin from starting.</summary>
    private sealed class StartupRecovery(StateStore store, AccountService accounts, ILogger<StartupRecovery> logger) : IHostedService
    {
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            if (store.Condition != StoreCondition.Ready)
            {
                return;
            }

            try
            {
                await accounts.RecoverAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                Log.RecoveryFailed(logger, exception);
            }
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
