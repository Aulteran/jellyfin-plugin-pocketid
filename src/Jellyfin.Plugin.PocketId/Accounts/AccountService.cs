using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.PocketId.Passwords;
using Jellyfin.Plugin.PocketId.State;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PocketId.Accounts;

/// <summary>A person whose ID token has been checked and who is in the group.</summary>
/// <param name="Person">Who they are.</param>
/// <param name="Username">Their Pocket ID username, if it was sent.</param>
/// <param name="SessionId">Their Pocket ID session, if it was sent.</param>
public sealed record PocketIdIdentity(PersonKey Person, string? Username, string? SessionId)
{
    /// <summary>
    /// Gets when Pocket ID was asked, by this server's clock. An answer from before the person lost access
    /// does not give it back. Left out, it counts as old.
    /// </summary>
    public DateTimeOffset AskedAt { get; init; }

    /// <summary>
    /// Gets when the browser was sent to Pocket ID, by this server's clock. A logout since then stops the sign-in.
    /// Left out, it counts as old.
    /// </summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>Gets the <c>picture</c> claim, if it was sent. Not checked yet.</summary>
    public string? Picture { get; init; }
}

/// <summary>Why the plugin did not do what was asked.</summary>
public enum AccountProblem
{
    /// <summary>The person has to wait for an administrator.</summary>
    Waiting,

    /// <summary>A person disabled the Jellyfin account by hand.</summary>
    AccountDisabled,

    /// <summary>The Jellyfin user does not exist.</summary>
    UserNotFound,

    /// <summary>The Jellyfin user is already linked.</summary>
    UserAlreadyLinked,

    /// <summary>The person already has a linked account.</summary>
    PersonAlreadyLinked,

    /// <summary>The Jellyfin user is the recovery administrator.</summary>
    RecoveryAdmin,

    /// <summary>Passwords can be refused only when there is a recovery administrator.</summary>
    NoRecoveryAdmin,

    /// <summary>The user cannot be the recovery administrator.</summary>
    NotSuitableForRecovery,

    /// <summary>There is no such waiting person or link.</summary>
    NotFound,

    /// <summary>The username is taken or not allowed.</summary>
    UsernameNotUsable,

    /// <summary>The link or access was removed while the person was signing in.</summary>
    AccessChanged,

    /// <summary>The account has no password that Jellyfin could check, so its owner cannot link it.</summary>
    PasswordNotUsable,

    /// <summary>No password was sent.</summary>
    PasswordNeeded,

    /// <summary>The password is wrong.</summary>
    WrongPassword,
}

/// <summary>The request was understood and refused.</summary>
/// <param name="problem">Why.</param>
public sealed class AccountProblemException(AccountProblem problem) : Exception($"Refused: {problem}.")
{
    /// <summary>Gets why.</summary>
    public AccountProblem Problem { get; } = problem;
}

/// <summary>
/// Creates, links and enables Jellyfin accounts. Everything that changes an account or a link goes
/// through one gate, one at a time, so two requests can never act on the same half-finished state.
/// </summary>
/// <param name="store">The stored state.</param>
/// <param name="server">Jellyfin.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">The logger.</param>
public sealed partial class AccountService(
    StateStore store, IJellyfinServer server, TimeProvider time, ILogger<AccountService> logger) : IDisposable
{
    private const string SetupPrefix = "pocketid-setup-";

    /// <summary>How long Jellyfin may take to check a password. Less than <see cref="MarkLifetime"/> has to spare.</summary>
    private static readonly TimeSpan PasswordTime = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly EndedSessions _ended = new(server, time, logger);

    /// <summary>Finds or creates the account of someone who has just proved who they are.</summary>
    /// <param name="identity">The person.</param>
    /// <returns>The Jellyfin user ID.</returns>
    /// <exception cref="AccountProblemException">The person cannot use an account now.</exception>
    public Task<Guid> PrepareSignInAsync(PocketIdIdentity identity) => LockedAsync(async () =>
    {
        RequireNotSignedOut(identity);
        var person = identity.Person;
        var link = FindLink(person);
        if (link is { Access: AccessState.Removed or AccessState.Disabled } && link.AccessChangedAt >= identity.AskedAt)
        {
            throw new AccountProblemException(AccountProblem.AccessChanged);
        }

        if (link is null || store.Current.IsUnfinished(person))
        {
            return await CreateAsync(person, identity.Username, AccessState.Granted, s => s.WithConfirmedAccess(person))
                .ConfigureAwait(false);
        }

        if (server.Find(link.UserId)!.IsDisabled && !link.DisabledByPlugin)
        {
            throw new AccountProblemException(AccountProblem.AccountDisabled);
        }

        await OpenAsync(link, identity.Username, s => s.WithConfirmedAccess(person)).ConfigureAwait(false);
        return link.UserId;
    });

    /// <summary>Starts a session for someone whose account is ready, after making Jellyfin's own checks.</summary>
    /// <param name="identity">The person.</param>
    /// <param name="userId">The Jellyfin user that <see cref="PrepareSignInAsync"/> returned.</param>
    /// <param name="device">The browser.</param>
    /// <returns>The session.</returns>
    /// <exception cref="AccountProblemException">The link or access has changed.</exception>
    /// <exception cref="SignInRefusedException">Jellyfin does not let the user in.</exception>
    public Task<NewSession> StartSessionAsync(PocketIdIdentity identity, Guid userId, ClientDevice device) => LockedAsync(async () =>
    {
        RequireNotSignedOut(identity);
        if (store.Current.LinkOf(identity.Person) is not { Access: AccessState.Granted } link || link.UserId != userId)
        {
            throw new AccountProblemException(AccountProblem.AccessChanged);
        }

        if (server.CheckSignIn(userId, device.Address) is { } refusal)
        {
            throw new SignInRefusedException(refusal);
        }

        var session = await server.StartSessionAsync(userId, device).ConfigureAwait(false);
        var hash = Secrets.Hash(session.AccessToken);
        try
        {
            store.Update(s => s with
            {
                Sessions = RemoveDead(s).Add(new LinkedSession
                {
                    Person = identity.Person,
                    PocketIdSessionId = identity.SessionId,
                    UserId = userId,
                    DeviceId = device.DeviceId,
                    TokenHash = hash,
                    StartedAt = time.GetUtcNow(),
                }),
            });
        }
        catch
        {
            // A session that is not recorded could not be ended from Pocket ID.
            await EndSessionAsync(userId, hash).ConfigureAwait(false);
            throw;
        }

        return session;
    });

    /// <summary>Checks that a Jellyfin user may link their own account, which takes a password that Jellyfin can check.</summary>
    /// <param name="userId">The Jellyfin user ID.</param>
    /// <returns>The user.</returns>
    /// <exception cref="AccountProblemException">The user may not be linked, or only by an administrator.</exception>
    public JellyfinUser RequireLinkableByOwner(Guid userId)
    {
        var user = RequireLinkable(userId);
        var provider = user.PasswordProviderId;

        // Jellyfin accepts an empty password for an account without one, and counts every try with a missing provider as a wrong
        // password. Other providers keep their passwords elsewhere.
        var isUsable = IsJellyfinProvider(provider) ? user.HasPassword
            : provider != RefusingAuthenticationProvider.Id && server.HasPasswordProvider(provider);
        return isUsable && !store.Current.RefusesPasswordOf(userId)
            ? user
            : throw new AccountProblemException(AccountProblem.PasswordNotUsable);
    }

    /// <summary>Checks that a Jellyfin user can be linked.</summary>
    /// <param name="userId">The Jellyfin user ID.</param>
    /// <returns>The user.</returns>
    /// <exception cref="AccountProblemException">The user may not be linked.</exception>
    private JellyfinUser RequireLinkable(Guid userId)
    {
        var state = store.Current;
        var user = server.Find(userId) ?? throw new AccountProblemException(AccountProblem.UserNotFound);
        if (state.Settings?.RecoveryAdminId == userId)
        {
            throw new AccountProblemException(AccountProblem.RecoveryAdmin);
        }

        // An unfinished account belongs to someone already.
        return state.LinkOf(userId) is not null || state.Setups.Any(s => s.UserId == userId || s.SetupName == user.Name)
            ? throw new AccountProblemException(AccountProblem.UserAlreadyLinked)
            : user;
    }

    /// <summary>Links an existing Jellyfin account for an administrator. Nothing about the account itself changes.</summary>
    /// <param name="person">The person.</param>
    /// <param name="userId">The Jellyfin user ID.</param>
    /// <returns>A task.</returns>
    /// <exception cref="AccountProblemException">The two cannot be linked.</exception>
    public Task LinkAsync(PersonKey person, Guid userId) => LockedAsync(async () =>
    {
        await EndSessionsLeftAsync(userId).ConfigureAwait(false);
        Link(person, null, userId, AccessState.Unknown);
    });

    /// <summary>
    /// Links the account of someone who is signed in to it, has just signed in to Pocket ID too and knows the account's password.
    /// The session alone is not enough, because it can be stolen.
    /// </summary>
    /// <param name="identity">The person.</param>
    /// <param name="userId">The Jellyfin user ID.</param>
    /// <param name="proof">The hash of the token of their Jellyfin session, which must still exist.</param>
    /// <param name="password">The password of the Jellyfin account.</param>
    /// <param name="device">The browser.</param>
    /// <returns>A task.</returns>
    /// <exception cref="AccountProblemException">The two cannot be linked, or the password is missing or wrong.</exception>
    /// <exception cref="SignInRefusedException">Jellyfin does not let the user in.</exception>
    public async Task LinkOwnAsync(PocketIdIdentity identity, Guid userId, string proof, string? password, ClientDevice device)
    {
        // As before every password that Jellyfin checks, see UserEditFilter.
        await ApplyPasswordsAsync().ConfigureAwait(false);

        // First everything else, so that nobody can try passwords here who could not link anyway.
        await LockedAsync(() => RequireOwnLinkPossibleAsync(identity, userId, proof)).ConfigureAwait(false);
        if (string.IsNullOrEmpty(password))
        {
            throw new AccountProblemException(AccountProblem.PasswordNeeded);
        }

        // Not while everybody else waits: hashing takes time, and another plugin's provider may ask a server far away.
        if (!await server.CheckPasswordAsync(userId, password, device).WaitAsync(PasswordTime, time).ConfigureAwait(false))
        {
            throw new AccountProblemException(AccountProblem.WrongPassword);
        }

        // So all of it is looked at again.
        await LockedAsync(async () =>
        {
            await RequireOwnLinkPossibleAsync(identity, userId, proof).ConfigureAwait(false);
            Link(identity.Person, identity.Username, userId, AccessState.Granted);
        }).ConfigureAwait(false);
    }

    private async Task RequireOwnLinkPossibleAsync(PocketIdIdentity identity, Guid userId, string proof)
    {
        await EndSessionsLeftAsync(userId).ConfigureAwait(false);
        RequireNotSignedOut(identity);
        RequireUnlinked(identity.Person);
        if (RequireLinkableByOwner(userId).IsDisabled || !server.SessionExists(userId, proof))
        {
            throw new AccountProblemException(AccountProblem.AccessChanged);
        }
    }

    /// <summary>Checks that a person has no account yet.</summary>
    /// <param name="person">The person.</param>
    /// <exception cref="AccountProblemException">They have one.</exception>
    public void RequireUnlinked(PersonKey person)
    {
        if (store.Current.LinkOf(person) is not null)
        {
            throw new AccountProblemException(AccountProblem.PersonAlreadyLinked);
        }
    }

    private void Link(PersonKey person, string? username, Guid userId, AccessState access)
    {
        RequireLinkable(userId);
        RequireUnlinked(person);
        var setup = store.Current.Setups.FirstOrDefault(s => s.Person == person);
        store.Update(s => (access == AccessState.Granted ? s.WithConfirmedAccess(person) : s).WithoutWaiting(person).WithoutSetup(person).WithLink(new AccountLink
        {
            Person = person,
            UserId = userId,
            Username = username ?? s.Waiting.FirstOrDefault(w => w.Person == person)?.Username,
            LinkedAt = time.GetUtcNow(),
            Access = access,
            AccessChangedAt = time.GetUtcNow(),
        }));
        Log.Linked(logger, userId);
        if (setup?.UserId is { } abandoned)
        {
            Log.SetupAbandoned(logger, abandoned);
        }
    }

    /// <summary>
    /// Removes a link and ends every session of the account, however it began. The account itself stays as it is. If the
    /// sessions do not end, the plugin goes on trying, see <see cref="PocketIdState.Ending"/>, and so does a second call.
    /// </summary>
    /// <param name="userId">The Jellyfin user ID.</param>
    /// <returns>Whether every session has ended.</returns>
    /// <exception cref="AccountProblemException">The user is not linked.</exception>
    public Task<bool> UnlinkAsync(Guid userId) => LockedAsync(async () =>
    {
        if (store.Current.LinkOf(userId) is { } link)
        {
            if (link.Closing && !store.Current.IsUnfinished(link.Person) && server.Find(userId) is not null)
            {
                // Pocket ID took the access away, and that was cut off. Without the link nobody would finish it.
                await FinishClosingAsync(link, s => s).ConfigureAwait(false);
            }

            // Also stops a sign-in that is under way, even if the account is linked again at once. Without room for the mark,
            // a ticket still finds no link.
            _endedPeople.TryAdd(link.Person, time.GetUtcNow() + MarkLifetime);
            store.Update(s => s.WithoutLink(link.Person).WithoutSetup(link.Person));
            Log.Unlinked(logger, userId);
        }
        else if (!store.Current.Ending.Contains(userId))
        {
            throw new AccountProblemException(AccountProblem.NotFound);
        }

        return await TryEndSessionsLeftAsync(userId).ConfigureAwait(false);
    });

    /// <summary>
    /// Creates the account of a waiting person under a name an administrator chose. It stays disabled until
    /// Pocket ID confirms the person's access, at their next sign-in or in the next sync.
    /// </summary>
    /// <param name="person">The person.</param>
    /// <param name="username">The Jellyfin username.</param>
    /// <returns>The Jellyfin user ID.</returns>
    /// <exception cref="AccountProblemException">The person is not waiting, or the name cannot be used.</exception>
    public Task<Guid> CreateForWaitingAsync(PersonKey person, string username) => LockedAsync(async () =>
    {
        var waiting = store.Current.Waiting.FirstOrDefault(w => w.Person == person)
            ?? throw new AccountProblemException(AccountProblem.NotFound);
        try
        {
            return await CreateAsync(person, username, AccessState.Unknown, s => s).ConfigureAwait(false);
        }
        catch (AccountProblemException exception) when (exception.Problem == AccountProblem.Waiting)
        {
            store.Update(s => s.WithWaiting(waiting));
            throw new AccountProblemException(AccountProblem.UsernameNotUsable);
        }
    });

    /// <summary>Forgets a waiting person. They wait again if they sign in again.</summary>
    /// <param name="person">The person.</param>
    /// <returns>A task.</returns>
    /// <exception cref="AccountProblemException">The person is not waiting.</exception>
    public Task DismissWaitingAsync(PersonKey person) => LockedAsync(() =>
    {
        if (store.Current.Waiting.All(w => w.Person != person))
        {
            throw new AccountProblemException(AccountProblem.NotFound);
        }

        store.Update(s => s.WithoutWaiting(person));
        return Task.CompletedTask;
    });

    /// <summary>
    /// Finds accounts that the plugin began to create and does not need any more. They are disabled. The plugin never deletes a
    /// user, so an administrator has to.
    /// </summary>
    /// <returns>The Jellyfin user IDs.</returns>
    public IReadOnlyList<Guid> FindLeftOverSetups()
    {
        var state = store.Current;
        return [.. server.GetUsers()
            .Where(u => u.Name.StartsWith(SetupPrefix, StringComparison.Ordinal) && state.LinkOf(u.Id) is null
                && !state.Setups.Any(s => s.UserId == u.Id || s.SetupName == u.Name))
            .Select(u => u.Id)];
    }

    /// <summary>Saves settings, if the recovery administrator is suitable.</summary>
    /// <param name="create">Makes the settings from the stored ones.</param>
    /// <returns>A task.</returns>
    /// <exception cref="AccountProblemException">The user cannot be the recovery administrator.</exception>
    public async Task SaveSettingsAsync(Func<PocketIdSettings?, PocketIdSettings> create)
    {
        await LockedAsync(async () =>
        {
            var settings = create(store.Current.Settings);
            if (settings.RecoveryAdminId is { } id)
            {
                if (!IsUsableForRecovery(id))
                {
                    throw new AccountProblemException(AccountProblem.NotSuitableForRecovery);
                }

                // Before the old one's password is refused, so that there is always one that works.
                await RestorePasswordAsync(id).ConfigureAwait(false);
            }

            store.Update(s => s with
            {
                Settings = settings,
                // The token was given to the other Pocket ID, and what that one sent says nothing about this one.
                Scim = s.Settings?.IssuerUrl == settings.IssuerUrl ? s.Scim : ScimState.Empty,
            });
        }).ConfigureAwait(false);
        await ApplyPasswordsAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// After a restart, finishes taking access away and refusing or allowing passwords, closes accounts whose creation was
    /// cut off and forgets sessions that ended.
    /// </summary>
    /// <returns>A task.</returns>
    public async Task RecoverAsync()
    {
        await ApplyPasswordsAsync().ConfigureAwait(false);
        await LockedAsync(TidyUpAsync).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _ended.Dispose();
        _gate.Dispose();
    }

    private async Task TidyUpAsync()
    {
        await EnforceAllAsync().ConfigureAwait(false);
        foreach (var setup in store.Current.Setups)
        {
            var user = FindUnfinished(setup);
            if (user is null)
            {
                store.Update(s => s.WithoutSetup(setup.Person));
            }
            else if (store.Current.LinkOf(setup.Person) is null)
            {
                await SecureAsync(user.Id).ConfigureAwait(false);
                store.Update(s => s.WithSetup(setup with { UserId = user.Id }));
            }
            else if (!user.IsDisabled && user.Name != setup.SetupName)
            {
                // Only the last write was missing.
                store.Update(s => s.WithoutSetup(setup.Person));
            }
        }

        if (RemoveDead(store.Current).Length != store.Current.Sessions.Length)
        {
            store.Update(s => s with { Sessions = RemoveDead(s) });
        }
    }

    private ImmutableArray<LinkedSession> RemoveDead(PocketIdState state) =>
        state.Sessions.RemoveAll(s => !server.SessionExists(s.UserId, s.TokenHash));

    private JellyfinUser? FindUnfinished(AccountSetup setup) =>
        setup.UserId is { } id ? server.Find(id) : server.FindByName(setup.SetupName);

    /// <summary>
    /// Creates an account, or finishes one that was cut off. It is made disabled, with a random password and under a
    /// random name. It gets its real name and is enabled only after the link is saved, and only if access is
    /// granted. Until then nobody may sign in to it, see <see cref="IsUnfinished"/>, and whatever session it
    /// has all the same ends before it is enabled.
    /// </summary>
    private async Task<Guid> CreateAsync(
        PersonKey person, string? username, AccessState access, Func<PocketIdState, PocketIdState> also)
    {
        var setup = store.Current.Setups.FirstOrDefault(s => s.Person == person);
        var user = setup is null ? null : FindUnfinished(setup);
        var needsName = user is null || user.Name == setup!.SetupName;
        if (needsName && !IsAllowedUsername(username))
        {
            throw Wait(person, username, WaitingReason.UsernameNotAllowed);
        }

        if (needsName && server.FindByName(username!) is not null)
        {
            throw Wait(person, username, WaitingReason.UsernameTaken);
        }

        if (user is null)
        {
            setup = new AccountSetup { Person = person, SetupName = SetupPrefix + Secrets.New() };
            store.Update(s => s.WithSetup(setup));
            user = server.Find(await server.CreateAsync(setup.SetupName).ConfigureAwait(false))!;
        }

        if (store.Current.LinkOf(person) is null)
        {
            await SecureAsync(user.Id).ConfigureAwait(false);
            store.Update(s => s.WithSetup(setup! with { UserId = user.Id }).WithLink(new AccountLink
            {
                Person = person,
                UserId = user.Id,
                Username = username,
                LinkedAt = time.GetUtcNow(),
                CreatedByPlugin = true,
                Access = access,
            }));
        }

        if (needsName)
        {
            try
            {
                await server.RenameAsync(user, username!).ConfigureAwait(false);
            }
            catch (Exception) when (server.FindByName(username!) is { } other && other.Id != user.Id)
            {
                // Someone else took the name a moment ago. The account stays disabled under its setup name.
                store.Update(s => s.WithoutLink(person));
                await TryEndSessionsLeftAsync(user.Id).ConfigureAwait(false);
                throw Wait(person, username, WaitingReason.UsernameTaken);
            }
        }

        // While it is still disabled. It has a password, but nobody may use one.
        await ApplyPasswordAsync(user.Id).ConfigureAwait(false);
        var enable = access == AccessState.Granted;
        if (enable)
        {
            await EnableAsync(user.Id).ConfigureAwait(false);
        }

        try
        {
            store.Update(s => also(s).WithoutSetup(person).WithoutWaiting(person).WithLink(s.LinkOf(person)! with
            {
                Username = username,
                Access = access,
                AccessChangedAt = time.GetUtcNow(),
                DisabledByPlugin = !enable,
                DisabledVersion = enable ? null : server.GetDisabledVersion(user.Id),
            }));
        }
        catch
        {
            await DisableAsync(user.Id).ConfigureAwait(false);
            throw;
        }

        Log.Created(logger, user.Id);
        return user.Id;
    }

    /// <summary>
    /// Says whether an account is still being set up. Its name begins in a way that no other account's does, and it has an
    /// entry in the stored state until it is finished.
    /// </summary>
    /// <param name="user">The Jellyfin user ID or name.</param>
    /// <returns>Whether nobody may sign in to it.</returns>
    internal bool IsUnfinished(object? user)
    {
        // First without the stored state, which may be damaged, and by the name that was sent, compared as Jellyfin does.
        if (user is string name && IsSetupName(name))
        {
            return true;
        }

        var found = Find(user);
        return found is not null && (IsSetupName(found.Name)
            || (store.Condition == StoreCondition.Ready && store.Current.Setups.Any(s => s.UserId == found.Id)));
    }

    private static bool IsSetupName(string name) =>
        name.ToUpperInvariant().StartsWith(SetupPrefix.ToUpperInvariant(), StringComparison.Ordinal);

    private JellyfinUser? Find(object? user) =>
        user is Guid id ? server.Find(id) : user is string name && !string.IsNullOrWhiteSpace(name) ? server.FindByName(name) : null;

    private async Task SecureAsync(Guid id)
    {
        await server.SecureNewAccountAsync(id).ConfigureAwait(false);
        await EndAllSessionsAsync(id).ConfigureAwait(false);
    }

    /// <summary>
    /// Enables an account. Jellyfin refuses the sessions of a disabled account but keeps them. It also checks a sign-in first
    /// and makes its session later, which can be after the account was closed. So none may be left now.
    /// </summary>
    private async Task EnableAsync(Guid id)
    {
        await EndAllSessionsAsync(id).ConfigureAwait(false);
        await server.SetDisabledAsync(id, false).ConfigureAwait(false);
    }

    /// <summary>Takes back what <see cref="EnableAsync"/> did, because it could not be saved.</summary>
    private async Task DisableAsync(Guid id)
    {
        await server.SetDisabledAsync(id, true).ConfigureAwait(false);
        await EndAllSessionsAsync(id).ConfigureAwait(false);
    }

    private AccountProblemException Wait(PersonKey person, string? username, WaitingReason reason)
    {
        var since = store.Current.Waiting.FirstOrDefault(w => w.Person == person)?.Since ?? time.GetUtcNow();
        // A name that is not allowed may be anything at all, so only its beginning is kept.
        var shown = username is { Length: > 255 } ? username[..255] : username;
        store.Update(s => s.WithWaiting(new WaitingAccount { Person = person, Username = shown, Reason = reason, Since = since }));
        Log.Waiting(logger, reason);
        return new AccountProblemException(AccountProblem.Waiting);
    }

    /// <summary>
    /// Jellyfin's rule from UserManager.ThrowIfInvalidUsername, with a length limit and without the names of unfinished
    /// accounts, to which nobody can sign in with a password. A name that breaks it
    /// is not changed into an allowed one, because the result could be another person's name.
    /// </summary>
    private static bool IsAllowedUsername(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 255 && name is not ("." or "..")
        && !char.IsWhiteSpace(name[0]) && !char.IsWhiteSpace(name[^1])
        && UsernamePattern().IsMatch(name) && !IsSetupName(name);

    [GeneratedRegex(@"\A[\w \-'._@+]+\z")]
    private static partial Regex UsernamePattern();

    private Task<bool> LockedAsync(Func<Task> action) => LockedAsync(async () =>
    {
        await action().ConfigureAwait(false);
        return true;
    });

    private async Task<T> LockedAsync<T>(Func<Task<T>> action)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }
}
