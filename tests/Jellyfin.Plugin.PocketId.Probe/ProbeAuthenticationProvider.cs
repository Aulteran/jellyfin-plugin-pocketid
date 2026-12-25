using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Authentication;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.PocketId.Probe;

/// <summary>Registers the probe's services in Jellyfin's container.</summary>
public sealed class ProbeServices : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost) =>
        serviceCollection.AddSingleton<IAuthenticationProvider, ProbeAuthenticationProvider>();
}

/// <summary>Refuses every password and records that Jellyfin asked.</summary>
public sealed class ProbeAuthenticationProvider : IAuthenticationProvider
{
    /// <inheritdoc />
    public string Name => "Pocket ID lab probe";

    /// <inheritdoc />
    public bool IsEnabled => true;

    /// <inheritdoc />
    public Task<ProviderAuthenticationResult> Authenticate(string username, string password)
    {
        ProbeRecords.Add("password", username, null, null, null);
        throw new AuthenticationException("The probe refuses every password.");
    }

    /// <inheritdoc />
    public Task ChangePassword(User user, string newPassword) => throw new NotSupportedException();
}

/// <summary>Never registered, to show whether Jellyfin finds providers by scanning for the type.</summary>
public sealed class UnregisteredAuthenticationProvider : IAuthenticationProvider
{
    /// <inheritdoc />
    public string Name => "Pocket ID lab probe (unregistered)";

    /// <inheritdoc />
    public bool IsEnabled => true;

    /// <inheritdoc />
    public Task<ProviderAuthenticationResult> Authenticate(string username, string password) =>
        throw new AuthenticationException("The probe refuses every password.");

    /// <inheritdoc />
    public Task ChangePassword(User user, string newPassword) => throw new NotSupportedException();
}
