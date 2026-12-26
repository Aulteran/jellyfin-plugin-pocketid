using System.Net;
using System.Net.WebSockets;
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
using MediaBrowser.Controller.Authentication;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Devices;
using MediaBrowser.Controller.Events;
using MediaBrowser.Controller.Events.Authentication;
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
    public Task SetPasswordProviderAsync(Guid id, string providerId, bool needsPassword) => ChangeAsync(id, user =>
    {
        user.AuthenticationProviderId = providerId;
        if (needsPassword && string.IsNullOrEmpty(user.Password))
        {
            user.Password = crypto.CreatePasswordHash(Secrets.New()).ToString();
        }
    });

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
    public Task SecureNewAccountAsync(Guid id) => ChangeAsync(id, Secure);

    /// <inheritdoc />
    public Task RenameAsync(JellyfinUser user, string name) => users.RenameUser(user.Id, user.Name, name);

    /// <inheritdoc />
    public async Task<uint?> SetDisabledAsync(Guid id, bool disabled)
    {
        var isChange = false;
        var user = await ChangeAsync(id, u =>
        {
            isChange = u.HasPermission(PermissionKind.IsDisabled) != disabled;
            u.SetPermission(PermissionKind.IsDisabled, disabled);
        }).ConfigureAwait(false);
        return isChange ? DisabledVersionOf(user) : null;
    }

    /// <inheritdoc />
    public uint GetDisabledVersion(Guid id) => DisabledVersionOf(Require(id));

    /// <inheritdoc />
    public SignInLimits? GetSignInLimits(Guid id) => users.GetUserById(id) is not { } user ? null : new(
        user.LoginAttemptsBeforeLockout is > 0 and var limit ? limit : null,
        user.HasPermission(PermissionKind.EnableRemoteAccess),
        user.AccessSchedules.Count > 0,
        user.IsParentalScheduleAllowed());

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
    public bool HasPasswordProvider(string id) =>
        users.GetAuthenticationProviders().Any(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <inheritdoc />
    public async Task<bool> CheckPasswordAsync(Guid id, string password, ClientDevice device)
    {
        var (name, address) = (Require(id).Username, device.Address.ToString());
        try
        {
            // Jellyfin uses this in the same way when somebody changes their own password. It counts wrong ones, resets the count
            // after a right one, and saves nothing else about the user unless it disables the account.
            if (await users.AuthenticateUser(name, password, address, isUserSession: false).ConfigureAwait(false) is { } user)
            {
                // It looks for the name, which could have gone to somebody else a moment ago.
                return user.Id == id;
            }
        }
        catch (SecurityException)
        {
            throw new SignInRefusedException(CheckSignIn(id, device.Address) ?? SignInRefusal.Password);
        }
        catch (Exception exception)
        {
            // It can come from the authentication provider of another plugin, and nobody knows what its text holds.
            throw new InvalidOperationException($"Jellyfin could not check the password: {exception.GetType().Name}.");
        }

        // At a login, Jellyfin's SessionManager reports a wrong password, and the activity log in the dashboard shows it.
        await events.PublishAsync(new AuthenticationRequestEventArgs(new AuthenticationRequest
        {
            Username = name,
            App = "Pocket ID for Jellyfin",
            AppVersion = host.ApplicationVersionString,
            DeviceId = device.DeviceId,
            DeviceName = device.DeviceName,
            RemoteEndPoint = address,
        })).ConfigureAwait(false);
        return false;
    }

    /// <inheritdoc />
    public async Task<NewSession> StartSessionAsync(Guid id, ClientDevice device)
    {
        // Otherwise AuthenticateDirect does it, by saving everything about the user as it was a moment before. For a sign-in
        // with a password, Jellyfin notes the time in this way too.
        var context = await database.CreateDbContextAsync().ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            var now = DateTime.UtcNow;
            await context.Users.Where(u => u.Id == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.LastActivityDate, now)).ConfigureAwait(false);
        }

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
    public async Task EndAllSessionsAsync(Guid userId)
    {
        await sessions.RevokeUserTokens(userId, string.Empty).ConfigureAwait(false);

        // Jellyfin has now closed the web sockets of the devices that the tokens were made for. But a client can name another
        // device when it opens one, and that would stay open.
        foreach (var session in FindOpen(userId))
        {
            try
            {
                await sessions.ReportSessionEnded(session.Id).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is WebSocketException or ObjectDisposedException or OperationCanceledException)
            {
                // The connection was gone already. Jellyfin forgets the session before it closes that.
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> GetSessions(Guid userId) =>
        [.. devices.GetDevices(new DeviceQuery { UserId = userId }).Items.Select(d => Secrets.Hash(d.AccessToken))];

    /// <inheritdoc />
    public bool HasSessions(Guid userId) =>
        devices.GetDevices(new DeviceQuery { UserId = userId }).Items.Count > 0 || FindOpen(userId).Count > 0;

    /// <inheritdoc />
    public string PictureFolder => configuration.ApplicationPaths.UserConfigurationDirectoryPath;

    /// <inheritdoc />
    public string? GetPicture(Guid userId) => users.GetUserById(userId)?.ProfileImage?.Path;

    /// <inheritdoc />
    public async Task SetPictureAsync(Guid userId, string? old, string path)
    {
        var context = await database.CreateDbContextAsync().ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            if (old is not null)
            {
                var now = DateTime.UtcNow;
                await context.ImageInfos.Where(i => i.UserId == userId && i.Path == old)
                    .ExecuteUpdateAsync(i => i.SetProperty(x => x.Path, path).SetProperty(x => x.LastModified, now)).ConfigureAwait(false);
            }
            else if (!await context.ImageInfos.AnyAsync(i => i.UserId == userId).ConfigureAwait(false))
            {
                // A user has one row at most, so the database refuses this one if somebody was faster.
                context.Entry(context.ImageInfos.Add(new ImageInfo(path)).Entity).Property(i => i.UserId).CurrentValue = userId;
                await context.SaveChangesAsync().ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public Version GetVersion() => host.ApplicationVersion;

    /// <inheritdoc />
    public (string? Text, string? Css) GetLoginBranding()
    {
        var branding = configuration.GetConfiguration<BrandingOptions>(Branding);
        return (branding.LoginDisclaimer, branding.CustomCss);
    }

    /// <inheritdoc />
    public void SetLoginBranding(string? text, string? css)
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
        changed.CustomCss = css;
        configuration.SaveConfiguration(Branding, changed);
    }

    private static JellyfinUser? Describe(User? user) => user is null ? null : new JellyfinUser(
        user.Id,
        user.Username,
        user.HasPermission(PermissionKind.IsAdministrator),
        user.HasPermission(PermissionKind.IsDisabled),
        !string.IsNullOrEmpty(user.Password),
        user.AuthenticationProviderId);

    private static uint DisabledVersionOf(User user) =>
        user.Permissions.FirstOrDefault(p => p.Kind == PermissionKind.IsDisabled)?.RowVersion ?? 0;

    /// <summary>
    /// Changes a user and saves only what is different then. <c>IUserManager.UpdateUserAsync</c> and <c>UpdatePolicyAsync</c>
    /// save everything, so they undo what an administrator changed since the user was read. If somebody saves the same
    /// thing between reading and saving here, Jellyfin's row versions show it, and the change is made to the newer data.
    /// </summary>
    private async Task<User> ChangeAsync(Guid id, Action<User> change)
    {
        for (var attempt = 1; ; attempt++)
        {
            var context = await database.CreateDbContextAsync().ConfigureAwait(false);
            await using (context.ConfigureAwait(false))
            {
                var user = await context.Users.AsTracking().Include(u => u.Permissions).FirstOrDefaultAsync(u => u.Id == id)
                    .ConfigureAwait(false) ?? throw NoUser();
                change(user);
                try
                {
                    await context.SaveChangesAsync().ConfigureAwait(false);
                    return user;
                }
                catch (DbUpdateConcurrencyException) when (attempt < 5)
                {
                    // Again, with what is there now.
                }
            }
        }
    }

    private static InvalidOperationException NoUser() => new("The Jellyfin user no longer exists.");

    private void Secure(User user)
    {
        user.SetPermission(PermissionKind.IsDisabled, true);
        user.SetPermission(PermissionKind.IsAdministrator, false);
        user.SetPermission(PermissionKind.EnableAllFolders, true);
        user.Password = crypto.CreatePasswordHash(Secrets.New()).ToString();
    }

    private User Require(Guid id) =>
        users.GetUserById(id) ?? throw NoUser();

    private List<SessionInfo> FindOpen(Guid userId) => [.. sessions.Sessions.Where(s => s.UserId == userId)];

    private Device? FindSession(Guid userId, string tokenHash) =>
        devices.GetDevices(new DeviceQuery { UserId = userId }).Items
            .FirstOrDefault(d => Secrets.Hash(d.AccessToken) == tokenHash);
}
