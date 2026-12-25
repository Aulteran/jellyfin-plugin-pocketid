using System.Collections.Immutable;
using Jellyfin.Plugin.PocketId.Passwords;
using Jellyfin.Plugin.PocketId.State;

namespace Jellyfin.Plugin.PocketId.Accounts;

/// <summary>Whose password is refused, and how that is undone.</summary>
/// <remarks>
/// The setting is saved first, with everything needed to undo it. Then one account after the other is changed until it
/// fits the setting. So after a crash, or if one account fails, the same work simply goes on: after a restart, at a sync,
/// after somebody changes a user, and before a password is checked.
/// </remarks>
public sealed partial class AccountService
{
    /// <summary>Changes whose password is refused.</summary>
    /// <param name="mode">The mode.</param>
    /// <param name="selected">The Jellyfin users for <see cref="PasswordMode.RefuseSelected"/>, or null to keep the stored ones.</param>
    /// <returns>A task. Accounts that could not be changed yet are in <see cref="FindPasswordsPending"/>.</returns>
    /// <exception cref="AccountProblemException">There is no usable recovery administrator, or a user does not exist.</exception>
    public async Task SetPasswordsAsync(PasswordMode mode, IReadOnlyCollection<Guid>? selected)
    {
        await LockedAsync(async () =>
        {
            var state = store.Current;
            var chosen = selected?.Distinct().ToImmutableArray() ?? state.Passwords.Selected;
            if (chosen.Except(state.Passwords.Selected).Any(id => server.Find(id) is null))
            {
                throw new AccountProblemException(AccountProblem.UserNotFound);
            }

            var recovery = state.Settings?.RecoveryAdminId;
            if (mode != PasswordMode.Allow && recovery is null)
            {
                throw new AccountProblemException(AccountProblem.NoRecoveryAdmin);
            }

            if (mode != PasswordMode.Allow && !IsUsableForRecovery(recovery!.Value))
            {
                throw new AccountProblemException(AccountProblem.NotSuitableForRecovery);
            }

            if (recovery is { } always)
            {
                await RestorePasswordAsync(always).ConfigureAwait(false);
            }

            state = store.Current;
            var next = state with { Passwords = state.Passwords with { Mode = mode, Selected = chosen } };
            foreach (var user in server.GetUsers().Where(u => next.Passwords.RecordOf(u.Id) is null))
            {
                if (user.PasswordProviderId == RefusingAuthenticationProvider.Id)
                {
                    // Nobody knows what it had. The administrator has just decided about every account.
                    next = next.WithRefused(Unknown(user.Id));
                }
                else if (next.RefusesPasswordOf(user.Id))
                {
                    next = next.WithRefused(new RefusedAccount
                    {
                        UserId = user.Id,
                        PreviousProviderId = user.PasswordProviderId,
                        HadNoPassword = !user.HasPassword,
                    });
                }
            }

            store.Update(_ => next);
            Log.PasswordModeChanged(logger, mode);
        }).ConfigureAwait(false);
        await ApplyPasswordsAsync().ConfigureAwait(false);
    }

    /// <summary>Makes every account fit the setting. One that fails does not stop the others.</summary>
    /// <returns>Whether everything worked.</returns>
    public async Task<bool> ApplyPasswordsAsync()
    {
        var worked = true;
        foreach (var id in FindPasswordsPending())
        {
            try
            {
                // One at a time, so that a logout from Pocket ID need not wait for all of them.
                await LockedAsync(() => ApplyPasswordAsync(id)).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not StoreUnavailableException)
            {
                worked = false;
                Log.PasswordFailed(logger, id, exception);
            }
        }

        return worked;
    }

    /// <summary>Finds the accounts that do not fit the setting yet.</summary>
    /// <returns>The Jellyfin user IDs.</returns>
    public IReadOnlyList<Guid> FindPasswordsPending()
    {
        if (store.Condition != StoreCondition.Ready)
        {
            return [];
        }

        var state = store.Current;
        if (state.Passwords is { Mode: PasswordMode.Allow, Refused.IsEmpty: true })
        {
            return [];
        }

        var users = server.GetUsers().ToDictionary(u => u.Id);
        return [.. users.Keys.Union(state.Passwords.Refused.Select(r => r.UserId))
            .Where(id => IsPasswordPending(state, id, users.GetValueOrDefault(id)))];
    }

    /// <summary>
    /// Finds accounts with this plugin's provider although the setting does not refuse them: somebody chose it on the
    /// user's page in Jellyfin, or the plugin's data was lost. They stay refused until the setting is saved again.
    /// </summary>
    /// <returns>The Jellyfin user IDs.</returns>
    public IReadOnlyList<Guid> FindPasswordsRefusedElsewhere()
    {
        var state = store.Current;
        return [.. server.GetUsers()
            .Where(u => u.PasswordProviderId == RefusingAuthenticationProvider.Id
                && !state.RefusesPasswordOf(u.Id) && state.Passwords.RecordOf(u.Id) is null)
            .Select(u => u.Id)];
    }

    /// <summary>Checks whether a user can sign in with a password whatever happens to Pocket ID and this plugin.</summary>
    /// <param name="id">The Jellyfin user ID.</param>
    /// <returns>Whether they can, or could if their password were not refused.</returns>
    public bool IsUsableForRecovery(Guid id)
    {
        var state = store.Current;
        return server.Find(id) is { IsAdministrator: true, IsDisabled: false, HasPassword: true } user
            && state.LinkOf(id) is null
            && IsJellyfinProvider(user.PasswordProviderId == RefusingAuthenticationProvider.Id
                ? (state.Passwords.RecordOf(id) ?? Unknown(id)).PreviousProviderId
                : user.PasswordProviderId);
    }

    /// <summary>
    /// Says whether a change would leave nobody who can use a password, while passwords are refused.
    /// </summary>
    /// <param name="id">The user who is to be changed.</param>
    /// <param name="policy">What they are to become, or null if they are to be deleted.</param>
    /// <returns>Whether to stop the change.</returns>
    internal bool WouldLoseRecovery(Guid id, (bool IsAdministrator, bool IsDisabled, string? PasswordProviderId)? policy) =>
        store.Condition == StoreCondition.Ready && store.Current.Passwords.Mode != PasswordMode.Allow
        && store.Current.Settings?.RecoveryAdminId == id
        && !(policy is { IsAdministrator: true, IsDisabled: false } p && IsJellyfinProvider(p.PasswordProviderId));

    /// <summary>Says whether somebody's password should be refused and is not, because the account cannot be changed.</summary>
    /// <param name="user">The Jellyfin user ID or name.</param>
    /// <returns>Whether to refuse the password in another way.</returns>
    internal bool IsPasswordStillOpen(object? user) =>
        (user is Guid id ? server.Find(id) : user is string { Length: > 0 } name ? server.FindByName(name) : null) is { } found
        && store.Current.RefusesPasswordOf(found.Id) && found.PasswordProviderId != RefusingAuthenticationProvider.Id;

    /// <summary>Without a provider, Jellyfin tries all of them, also its own.</summary>
    private static bool IsJellyfinProvider(string? id) => id is "" or RefusingAuthenticationProvider.JellyfinId;

    private static RefusedAccount Unknown(Guid id) => new()
    {
        UserId = id,
        PreviousProviderId = RefusingAuthenticationProvider.JellyfinId,
        HadNoPassword = false,
    };

    private static bool IsPasswordPending(PocketIdState state, Guid id, JellyfinUser? user) =>
        user is not null && state.RefusesPasswordOf(id)
            ? user.PasswordProviderId != RefusingAuthenticationProvider.Id || state.Passwords.RecordOf(id) is null
            : state.Passwords.RecordOf(id) is not null;

    private async Task ApplyPasswordAsync(Guid id)
    {
        var (state, user) = (store.Current, server.Find(id));
        if (!IsPasswordPending(state, id, user))
        {
            return;
        }

        if (user is not null && state.RefusesPasswordOf(id))
        {
            await RefusePasswordAsync(user, state.Passwords.RecordOf(id)).ConfigureAwait(false);
        }
        else
        {
            await RestorePasswordAsync(id).ConfigureAwait(false);
        }
    }

    private async Task RefusePasswordAsync(JellyfinUser user, RefusedAccount? record)
    {
        // Without a record, the account is newer than the setting. If it has no password, an empty one was never good for
        // it, and must not become so.
        var updated = user.PasswordProviderId == RefusingAuthenticationProvider.Id
            ? record ?? Unknown(user.Id)
            : (record ?? Unknown(user.Id)) with { PreviousProviderId = user.PasswordProviderId };
        if (updated != record)
        {
            store.Update(s => s.WithRefused(updated));
        }

        await SetProviderAsync(user.Id, RefusingAuthenticationProvider.Id, needsPassword: false).ConfigureAwait(false);
    }

    /// <summary>Gives an account back what it had. An account that needed a password never comes back without one.</summary>
    private async Task RestorePasswordAsync(Guid id)
    {
        if (server.Find(id) is { PasswordProviderId: RefusingAuthenticationProvider.Id })
        {
            var record = store.Current.Passwords.RecordOf(id) ?? Unknown(id);
            await SetProviderAsync(id, record.PreviousProviderId, needsPassword: !record.HadNoPassword).ConfigureAwait(false);
        }

        if (store.Current.Passwords.RecordOf(id) is not null)
        {
            store.Update(s => s.WithoutRefused(id));
        }
    }

    private async Task SetProviderAsync(Guid id, string providerId, bool needsPassword)
    {
        // As when disabling: Jellyfin can save an older copy of the user at the same moment, so look again.
        for (var attempt = 0; server.Find(id) is { } user && user.PasswordProviderId != providerId; attempt++)
        {
            if (attempt == 3)
            {
                throw new InvalidOperationException("The Jellyfin account did not keep its authentication provider.");
            }

            await server.SetPasswordProviderAsync(id, providerId, needsPassword).ConfigureAwait(false);
        }
    }
}
