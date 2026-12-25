using System.Net;
using Jellyfin.Data;
using Jellyfin.Data.Events.Users;
using Jellyfin.Data.Queries;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Entities.Security;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.PocketId.Passwords;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Devices;
using MediaBrowser.Controller.Events;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Branding;
using MediaBrowser.Model.Cryptography;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Plugin.PocketId.Accounts;

/// <summary>The real Jellyfin.</summary>
/// <param name="users">Jellyfin's users.</param>
/// <param name="database">Jellyfin's database.</param>
/// <param name="events">Jellyfin's events.</param>
/// <param name="sessions">Jellyfin's sessions.</param>
/// <param name="devices">Jellyfin's access tokens; it calls them devices.</param>
/// <param name="network">Jellyfin's network rules.</param>
/// <param name="crypto">Jellyfin's password hashing.</param>
/// <param name="host">The server.</param>
/// <param name="configuration">Jellyfin's settings.</param>
public sealed class JellyfinServer(
    IUserManager users,
    IDbContextFactory<JellyfinDbContext> database,
    IEventManager events,
    ISessionManager sessions,
    IDeviceManager devices,
    INetworkManager network,
    ICryptoProvider crypto,
    IServerApplicationHost host,
    IServerConfigurationManager configuration) : IJellyfinServer
{
    private const string Branding = "branding";
    private const string PasswordResetProvider = "Jellyfin.Server.Implementations.Users.DefaultPasswordResetProvider";

    /// <inheritdoc />
    public JellyfinUser? Find(Guid id) => id == Guid.Empty ? null : Describe(users.GetUserById(id));

    /// <inheritdoc />
    public JellyfinUser? FindByName(string name) => Describe(users.GetUserByName(name));

    /// <inheritdoc />
    public IReadOnlyList<JellyfinUser> GetUsers() => [.. users.GetUsers().Select(u => Describe(u)!)];

    /// <inheritdoc />
    public Task SetPasswordProviderAsync(Guid id, string providerId, bool needsPassword)
    {
        var user = Require(id);
        user.AuthenticationProviderId = providerId;
        if (needsPassword && string.IsNullOrEmpty(user.Password))
        {
            user.Password = crypto.CreatePasswordHash(Secrets.New()).ToString();
        }

        return users.UpdateUserAsync(user);
    }

    /// <inheritdoc />
    public async Task<Guid> CreateAsync(string name)
    {
        // As UserManager.CreateUserAsync in Jellyfin 12.0. But that one saves the account enabled and without a password,
        // and whoever calls it has to close it afterwards. Here it is closed in the same step that makes it.
        User user;
        var context = await database.CreateDbContextAsync().ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            var last = await context.Users.MaxAsync(u => (long?)u.InternalId).ConfigureAwait(false);
            user = new User(name, RefusingAuthenticationProvider.JellyfinId, PasswordResetProvider) { InternalId = (last ?? 0) + 1 };
            user.AddDefaultPermissions();
            user.AddDefaultPreferences();
            Secure(user);
            context.Users.Add(user);

            // The database refuses a name that exists.
            await context.SaveChangesAsync().ConfigureAwait(false);
        }

        await events.PublishAsync(new UserCreatedEventArgs(user)).ConfigureAwait(false);
        return user.Id;
    }

    /// <inheritdoc />
    public Task SecureNewAccountAsync(Guid id)
    {
        var user = Require(id);
        Secure(user);
        return users.UpdateUserAsync(user);
    }

    /// <inheritdoc />
    public Task RenameAsync(JellyfinUser user, string name) => users.RenameUser(user.Id, user.Name, name);

    /// <inheritdoc />
    public Task SetDisabledAsync(Guid id, bool disabled)
    {
        // Not UpdatePolicyAsync, which would write every other setting of the user too.
        var user = Require(id);
        user.SetPermission(PermissionKind.IsDisabled, disabled);
        return users.UpdateUserAsync(user);
    }

    /// <inheritdoc />
    public uint GetDisabledVersion(Guid id) =>
        Require(id).Permissions.FirstOrDefault(p => p.Kind == PermissionKind.IsDisabled)?.RowVersion ?? 0;

    /// <inheritdoc />
    public SignInRefusal? CheckSignIn(Guid id, IPAddress address)
    {
        // The same checks, in the same order, as UserManager.AuthenticateUser in Jellyfin 12.0.
        if (users.GetUserById(id) is not { } user || user.HasPermission(PermissionKind.IsDisabled))
        {
            return SignInRefusal.AccountDisabled;
        }

        if (!user.HasPermission(PermissionKind.EnableRemoteAccess) && !network.IsInLocalNetwork(address))
        {
            return SignInRefusal.RemoteAccess;
        }

        return user.IsParentalScheduleAllowed() ? null : SignInRefusal.Schedule;
    }

    /// <inheritdoc />
    public async Task<NewSession> StartSessionAsync(Guid id, ClientDevice device)
    {
        try
        {
            // Only the ID: with a name, Jellyfin would fall back to it if the ID were gone.
            var result = await sessions.AuthenticateDirect(new AuthenticationRequest
            {
                UserId = Require(id).Id,
                App = "Jellyfin Web",
                AppVersion = host.ApplicationVersionString,
                DeviceId = device.DeviceId,
                DeviceName = device.DeviceName,
                RemoteEndPoint = device.Address.ToString(),
            }).ConfigureAwait(false);
            return new NewSession(result.ServerId, result.AccessToken);
        }
        catch (SecurityException)
        {
            throw new SignInRefusedException(SignInRefusal.SessionNotAllowed);
        }
    }

    /// <inheritdoc />
    public bool SessionExists(Guid userId, string tokenHash) => FindSession(userId, tokenHash) is not null;

    /// <inheritdoc />
    public Task EndSessionAsync(Guid userId, string tokenHash) =>
        FindSession(userId, tokenHash) is { } device ? sessions.Logout(device) : Task.CompletedTask;

    /// <inheritdoc />
    public Task EndAllSessionsAsync(Guid userId) => sessions.RevokeUserTokens(userId, string.Empty);

    /// <inheritdoc />
    public string PictureFolder => configuration.ApplicationPaths.UserConfigurationDirectoryPath;

    /// <inheritdoc />
    public string? GetPicture(Guid userId) => users.GetUserById(userId)?.ProfileImage?.Path;

    /// <inheritdoc />
    public Task SetPictureAsync(Guid userId, string path)
    {
        // As ImageController.PostUserImage in Jellyfin 12.0, but without a moment in which there is no picture.
        var user = Require(userId);
        user.ProfileImage = new ImageInfo(path);
        return users.UpdateUserAsync(user);
    }

    /// <inheritdoc />
    public Version GetVersion() => host.ApplicationVersion;

    /// <inheritdoc />
    public string? GetLoginText() => configuration.GetConfiguration<BrandingOptions>(Branding).LoginDisclaimer;

    /// <inheritdoc />
    public void SetLoginText(string? text)
    {
        // A copy, because Jellyfin goes on using the object it handed out even if saving fails. With every property, also
        // one that a later version adds.
        var old = configuration.GetConfiguration<BrandingOptions>(Branding);
        var changed = new BrandingOptions();
        foreach (var property in typeof(BrandingOptions).GetProperties().Where(p => p is { CanRead: true, CanWrite: true }))
        {
            property.SetValue(changed, property.GetValue(old));
        }

        changed.LoginDisclaimer = text;
        configuration.SaveConfiguration(Branding, changed);
    }

    private static JellyfinUser? Describe(User? user) => user is null ? null : new JellyfinUser(
        user.Id,
        user.Username,
        user.HasPermission(PermissionKind.IsAdministrator),
        user.HasPermission(PermissionKind.IsDisabled),
        !string.IsNullOrEmpty(user.Password),
        user.AuthenticationProviderId);

    private void Secure(User user)
    {
        user.SetPermission(PermissionKind.IsDisabled, true);
        user.SetPermission(PermissionKind.IsAdministrator, false);
        user.SetPermission(PermissionKind.EnableAllFolders, true);
        user.Password = crypto.CreatePasswordHash(Secrets.New()).ToString();
    }

    private User Require(Guid id) =>
        users.GetUserById(id) ?? throw new InvalidOperationException("The Jellyfin user no longer exists.");

    private Device? FindSession(Guid userId, string tokenHash) =>
        devices.GetDevices(new DeviceQuery { UserId = userId }).Items
            .FirstOrDefault(d => Secrets.Hash(d.AccessToken) == tokenHash);
}
