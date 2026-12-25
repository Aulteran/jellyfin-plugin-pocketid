using Jellyfin.Plugin.PocketId.State;

namespace Jellyfin.Plugin.PocketId.Accounts;

/// <summary>A person to show to Pocket ID.</summary>
/// <param name="Person">The person.</param>
/// <param name="User">What Pocket ID sent, or null if they only signed in so far.</param>
public sealed record ListedPerson(PersonKey Person, ScimUser? User);

/// <summary>What happens to an account when Pocket ID says that someone has or does not have access.</summary>
/// <remarks>
/// Two rules keep this right after a crash at any point. Before anything is closed, the intention is saved,
/// and the start of the plugin finishes it. And what Pocket ID sent is saved last: until then Pocket ID
/// sees the old data in the list and sends the change again.
/// </remarks>
public sealed partial class AccountService
{
    private static readonly TimeSpan SettleTime = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Takes in what Pocket ID sent about a person. It can take access away. It gives access back only to someone who
    /// was in the group all the time: whether anyone else is, only the group says, and that comes later.
    /// </summary>
    /// <param name="received">The person.</param>
    /// <returns>Whether Pocket ID had sent the person before.</returns>
    public Task<bool> ReceiveUserAsync(ScimUser received) => LockedAsync(async () =>
    {
        var person = received.Person;
        var link = FindFinishedLink(person);
        var known = store.Current.ScimUserOf(person);
        var inGroup = link is { Access: AccessState.Granted }
            || (link is { Access: AccessState.Disabled } && known is { InGroup: true });
        var updated = received with { InGroup = inGroup };
        Func<PocketIdState, PocketIdState> save = s => s.WithScimUser(updated);
        if (!received.Active && link is { Access: AccessState.Granted or AccessState.Unknown })
        {
            await CloseAsync(link, AccessState.Disabled, save).ConfigureAwait(false);
        }
        else if (received.Active && inGroup)
        {
            await OpenAsync(link!, received.Username, save).ConfigureAwait(false);
        }
        else if (updated != known)
        {
            store.Update(save);
        }

        return known is not null;
    });

    /// <summary>Takes in that a person is in the configured group. Creates or enables the account.</summary>
    /// <param name="person">The person.</param>
    /// <returns>Whether Pocket ID has sent the person before; otherwise nothing is done.</returns>
    /// <exception cref="AccountProblemException">The person has to wait for an administrator.</exception>
    public Task<bool> ReceiveMemberAsync(PersonKey person) => LockedAsync(async () =>
    {
        if (store.Current.ScimUserOf(person) is not { } user)
        {
            return false;
        }

        var link = FindFinishedLink(person);
        if (user is { Active: true, InGroup: true } && link is { Access: AccessState.Granted, DisabledByPlugin: false })
        {
            // Most members of a group do not change, and saving takes time.
            return true;
        }

        var access = user.Active ? AccessState.Granted : AccessState.Disabled;
        Func<PocketIdState, PocketIdState> save = s =>
            user.InGroup ? s : s.WithScimUser(user with { InGroup = true });
        if (link is null)
        {
            // Someone disabled in Pocket ID gets a disabled account, so that there is something to list.
            await CreateAsync(person, user.Username, access, save).ConfigureAwait(false);
        }
        else if (user.Active)
        {
            await OpenAsync(link, user.Username, save).ConfigureAwait(false);
        }
        else if (link.Access is AccessState.Granted or AccessState.Unknown)
        {
            await CloseAsync(link, AccessState.Disabled, save).ConfigureAwait(false);
        }
        else if (link.Access != access || !user.InGroup)
        {
            store.Update(s => save(s).WithLink(link with { Access = access }));
        }

        return true;
    });

    /// <summary>Takes in that a person is not in the configured group any more.</summary>
    /// <param name="person">The person.</param>
    /// <returns>A task.</returns>
    public Task ReceiveLeaverAsync(PersonKey person) => LockedAsync(() => RemoveAccessAsync(
        person, s => (s.ScimUserOf(person) is { } user ? s.WithScimUser(user with { InGroup = false }) : s).WithoutWaiting(person)));

    /// <summary>Takes in that Pocket ID deleted a person: from the group, or altogether.</summary>
    /// <param name="person">The person.</param>
    /// <returns>A task.</returns>
    public Task ReceiveDeletionAsync(PersonKey person) => LockedAsync(() => RemoveAccessAsync(
        person, s => s.WithoutScimUser(person).WithoutWaiting(person)));

    /// <summary>
    /// Finishes what was cut off, and disables accounts again that somebody enabled although Pocket ID says that
    /// the person has no access. Pocket ID would not say so again by itself.
    /// </summary>
    /// <returns>Whether everything worked.</returns>
    public Task<bool> EnforceAsync() => LockedAsync(EnforceAllAsync);

    /// <summary>
    /// Looks at the accounts the plugin disabled after somebody changed a user in Jellyfin. If someone enabled one,
    /// it is theirs from then on: when they disable it later, the plugin must not enable it.
    /// </summary>
    /// <returns>A task.</returns>
    public async Task ObserveAsync()
    {
        if (store.Condition != StoreCondition.Ready || !store.Current.Links.Any(l => l.DisabledByPlugin))
        {
            return;
        }

        await LockedAsync(() =>
        {
            foreach (var link in store.Current.Links)
            {
                if (link is { Closing: true, DisabledByPlugin: true } && server.Find(link.UserId) is { IsDisabled: true })
                {
                    // Closing failed, and now somebody has saved a user. If the account is disabled, they most likely
                    // did it. Only here: after a restart it is more likely the plugin's own work.
                    store.Update(s => s.WithLink(link with { DisabledByPlugin = false }));
                }

                Observe(link);
            }

            return Task.CompletedTask;
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Finds the people to show to Pocket ID. Whoever is in the list and unknown to Pocket ID is deleted by it, so
    /// this leaves out everyone it has not confirmed, and everyone who has no access any more.
    /// </summary>
    /// <returns>The people, in a fixed order.</returns>
    public IReadOnlyList<ListedPerson> FindListed()
    {
        var state = store.Current;
        var users = state.Scim.Users.ToDictionary(u => u.Person);
        return [.. state.Links
            .Select(l => Describe(state, l, users.GetValueOrDefault(l.Person)))
            .OfType<ListedPerson>()
            .OrderBy(x => x.Person.Subject, StringComparer.Ordinal)];
    }

    /// <summary>Finds one of the people in <see cref="FindListed()"/>.</summary>
    /// <param name="person">The person.</param>
    /// <returns>The person, or null if they are not listed.</returns>
    public ListedPerson? FindListed(PersonKey person)
    {
        var state = store.Current;
        return state.LinkOf(person) is { } link ? Describe(state, link, state.ScimUserOf(person)) : null;
    }

    private ListedPerson? Describe(PocketIdState state, AccountLink link, ScimUser? user)
    {
        // Someone who signed in but was not sent yet is listed too. Otherwise nobody would tell the plugin if
        // they lost access before the first sync. A sync that began before they got access does not know
        // them, so they are listed only after a moment.
        var isListed = user is not null
            ? link.Access is AccessState.Granted or AccessState.Disabled
            : link.Access == AccessState.Granted && (link.AccessChangedAt ?? link.LinkedAt) <= time.GetUtcNow() - SettleTime
                && SettingsRules.IsResourceId(link.Person.Subject);
        return isListed && link.Person.Issuer == state.Settings?.IssuerUrl && !state.IsUnfinished(link.Person)
            && server.Find(link.UserId) is not null
            // What was done, not what was sent: if that was cut off, Pocket ID sees the difference and sends it again.
            ? new ListedPerson(link.Person, user is null ? null : user with { Active = link.Access == AccessState.Granted })
            : null;
    }

    /// <summary>Gets a person's link, unless an administrator deleted the account in Jellyfin.</summary>
    private AccountLink? FindLink(PersonKey person)
    {
        if (store.Current.LinkOf(person) is not { } link)
        {
            return null;
        }

        if (server.Find(link.UserId) is not null)
        {
            return Observe(link);
        }

        // If the person still has access, they start again.
        Log.LinkedUserGone(logger, link.UserId);
        store.Update(s => s.WithoutLink(person).WithoutSetup(person));
        return null;
    }

    private AccountLink? FindFinishedLink(PersonKey person) =>
        FindLink(person) is { } link && !store.Current.IsUnfinished(person) ? link : null;

    /// <summary>Finds out whether an account the plugin disabled has been in somebody else's hands.</summary>
    private AccountLink Observe(AccountLink link)
    {
        if (!link.DisabledByPlugin || link.Closing || store.Current.IsUnfinished(link.Person)
            || server.Find(link.UserId) is not { } user)
        {
            return link;
        }

        var version = server.GetDisabledVersion(link.UserId);
        var changes = version - (link.DisabledVersion ?? version);
        // Enabling and disabling takes two changes. Whoever makes more unseen may have done just that. This
        // happens only while the plugin is not running, see UserEditFilter, and then it is better not to enable it.
        var mine = user.IsDisabled && changes <= 1;
        var updated = link with { DisabledByPlugin = mine, DisabledVersion = mine ? version : null };
        if (updated == link)
        {
            return link;
        }

        if (user.IsDisabled && !mine)
        {
            Log.MaybeDisabledByHand(logger, link.UserId);
        }

        store.Update(s => s.WithLink(updated));
        return updated;
    }

    /// <summary>Grants access. An account that a person disabled stays disabled.</summary>
    private async Task OpenAsync(AccountLink link, string? username, Func<PocketIdState, PocketIdState> also)
    {
        var enable = link.DisabledByPlugin && server.Find(link.UserId) is { IsDisabled: true };
        var updated = link with { Username = username ?? link.Username };
        if (enable || link.Access != AccessState.Granted || link.Closing || link.AdminKeptSince is not null)
        {
            updated = updated with
            {
                Access = AccessState.Granted,
                AccessChangedAt = time.GetUtcNow(),
                DisabledByPlugin = false,
                DisabledVersion = null,
                Closing = false,
                AdminKeptSince = null,
            };
        }

        if (enable)
        {
            // If saving fails below, the account is disabled again. Those two changes are not somebody else's.
            store.Update(s => s.WithLink(link with { DisabledVersion = null }));
            await EnableAsync(link.UserId).ConfigureAwait(false);
        }

        try
        {
            store.Update(s => also(s).WithLink(updated));
        }
        catch when (enable)
        {
            await DisableAsync(link.UserId).ConfigureAwait(false);
            throw;
        }

        if (enable)
        {
            Log.EnabledAgain(logger, link.UserId);
        }
    }

    private async Task RemoveAccessAsync(PersonKey person, Func<PocketIdState, PocketIdState> save)
    {
        var link = FindFinishedLink(person);
        if (link is { Access: AccessState.Granted or AccessState.Unknown })
        {
            await CloseAsync(link, AccessState.Removed, save).ConfigureAwait(false);
        }
        else
        {
            store.Update(s => link is { Access: AccessState.Disabled }
                ? save(s).WithLink(link with { Access = AccessState.Removed })
                : save(s));
        }
    }

    /// <summary>
    /// Takes access away: ends every session and disables the account. An administrator's account stays
    /// enabled, with a warning, so that nobody can lock everyone out of Jellyfin from Pocket ID.
    /// The recovery administrator never gets here: the store refuses to save a link to them.
    /// </summary>
    private async Task CloseAsync(AccountLink link, AccessState access, Func<PocketIdState, PocketIdState> also)
    {
        var user = server.Find(link.UserId)!;
        var closing = link with
        {
            Access = access,
            AccessChangedAt = time.GetUtcNow(),
            Closing = true,
            // Saved before it is true. If it was disabled already, whoever did that is still the one.
            DisabledByPlugin = link.DisabledByPlugin || !(user.IsAdministrator || user.IsDisabled),
            DisabledVersion = user.IsDisabled ? link.DisabledVersion : null,
            AdminKeptSince = user is { IsAdministrator: true, IsDisabled: false } ? link.AdminKeptSince ?? time.GetUtcNow() : null,
        };
        store.Update(s => s.WithLink(closing));
        await FinishClosingAsync(closing, also).ConfigureAwait(false);
    }

    private async Task FinishClosingAsync(AccountLink link, Func<PocketIdState, PocketIdState> also)
    {
        var id = link.UserId;
        var disabledByPlugin = link.DisabledByPlugin;
        uint? version = null;
        await server.EndAllSessionsAsync(id).ConfigureAwait(false);
        if (server.Find(id) is { IsAdministrator: false })
        {
            // Again after disabling, for someone who signed in with a password just before. And Jellyfin saves the
            // user when it notes their last activity: a request under way can undo the change, so look again.
            for (var attempt = 0; server.Find(id) is { IsDisabled: false }; attempt++)
            {
                if (attempt == 3)
                {
                    throw new InvalidOperationException("The Jellyfin account did not stay disabled.");
                }

                // Without a version, somebody else disabled it a moment earlier, and it is theirs.
                version = await server.SetDisabledAsync(id, true).ConfigureAwait(false);
                disabledByPlugin = version is not null;
                await server.EndAllSessionsAsync(id).ConfigureAwait(false);
            }

            Log.Closed(logger, id, link.Access);
        }
        else
        {
            Log.AdminKept(logger, id);
        }

        store.Update(s => (also(s) with { Sessions = s.Sessions.RemoveAll(x => x.UserId == id) }).WithLink(link with
        {
            Closing = false,
            DisabledByPlugin = disabledByPlugin,
            // Not read again if it is known: a change since then is somebody else's.
            DisabledVersion = disabledByPlugin ? version ?? server.GetDisabledVersion(id) : null,
        }));
    }

    private async Task<bool> EnforceAllAsync()
    {
        var worked = true;
        foreach (var person in store.Current.Links.Select(l => l.Person))
        {
            try
            {
                await EnforceAsync(person).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not StoreUnavailableException)
            {
                worked = false;
                Log.EnforceFailed(logger, exception);
            }
        }

        foreach (var id in store.Current.Ending)
        {
            worked &= await TryEndSessionsLeftAsync(id).ConfigureAwait(false);
        }

        return worked;
    }

    private async Task EnforceAsync(PersonKey person)
    {
        if (store.Current.LinkOf(person) is not { } link || store.Current.IsUnfinished(person)
            || server.Find(link.UserId) is not { } user)
        {
            return;
        }

        link = Observe(link);
        if (link.Closing)
        {
            await FinishClosingAsync(link, s => s).ConfigureAwait(false);
            return;
        }

        // Only what the Pocket ID in use says, and only while it can also say the opposite.
        var state = store.Current;
        if (link.Access is not (AccessState.Removed or AccessState.Disabled)
            || state.Scim.TokenHash is null || person.Issuer != state.Settings?.IssuerUrl)
        {
            return;
        }

        var isKept = user.IsAdministrator && link.AdminKeptSince is not null;
        if (!user.IsDisabled && !isKept)
        {
            await CloseAsync(link, link.Access, s => s).ConfigureAwait(false);
        }
        else if (link.AdminKeptSince is not null && !isKept)
        {
            store.Update(s => s.WithLink(link with { AdminKeptSince = null }));
        }
    }
}
