using Jellyfin.Plugin.PocketId.SignIn;
using Jellyfin.Plugin.PocketId.SignOut;
using Jellyfin.Plugin.PocketId.State;

namespace Jellyfin.Plugin.PocketId.Accounts;

/// <summary>What a checked logout token says. At least one of the subject and the session is there.</summary>
/// <param name="Issuer">Pocket ID's address.</param>
/// <param name="Subject">The person, if named.</param>
/// <param name="SessionId">The Pocket ID session that ended, or null for all of the person's.</param>
/// <param name="TokenId">The token's own ID. It counts once.</param>
/// <param name="Expires">When the token stops working.</param>
public sealed record PocketIdLogout(string Issuer, string? Subject, string? SessionId, string TokenId, DateTimeOffset Expires)
{
    /// <summary>Leaves the claims out.</summary>
    /// <returns>The type name.</returns>
    public override string ToString() => nameof(PocketIdLogout);
}

/// <summary>What happens when Pocket ID says that someone has signed out there.</summary>
public sealed partial class AccountService
{
    private const int MarkCapacity = 10_000;

    /// <summary>
    /// As long as a sign-in under way can take: 10 minutes until the callback, 5 to confirm a link, and some for the
    /// requests between. After a restart no sign-in is under way, so the marks need not be stored.
    /// </summary>
    private static readonly TimeSpan MarkLifetime =
        SignInRequests.SignInLifetime + SignInRequests.LinkTicketLifetime + TimeSpan.FromMinutes(5);

    private readonly RecentMarks<string> _usedLogouts = new(time, MarkCapacity);
    private readonly RecentMarks<PersonKey> _endedPeople = new(time, MarkCapacity);
    private readonly RecentMarks<(string Issuer, string SessionId)> _endedSessions = new(time, MarkCapacity);

    /// <summary>
    /// Ends the Jellyfin sessions that came from one Pocket ID session, or every session of a person. It never changes
    /// whether the person has access: Pocket ID sends the same token when somebody only takes back their consent.
    /// </summary>
    /// <param name="logout">What Pocket ID said.</param>
    /// <returns>A task. A person or session that is not known is no error: there is nothing to end.</returns>
    /// <exception cref="LogoutRefusedException">The token was used before.</exception>
    /// <exception cref="LogoutUnavailableException">There were too many logouts to remember this one.</exception>
    public Task SignOutAsync(PocketIdLogout logout) => LockedAsync(async () =>
    {
        if (_usedLogouts.Find(logout.TokenId) is not null)
        {
            throw new LogoutRefusedException("used_before");
        }

        // First, and also for someone unknown: their first sign-in may be under way.
        var until = time.GetUtcNow() + MarkLifetime;
        var isRemembered = logout.SessionId is { } ended
            ? _endedSessions.TryAdd((logout.Issuer, ended), until)
            : _endedPeople.TryAdd(new PersonKey(logout.Issuer, logout.Subject!), until);
        if (logout.SessionId is { } id)
        {
            await EndSessionsOfAsync(s => s.PocketIdSessionId == id && s.Person.Issuer == logout.Issuer
                && (logout.Subject is null || s.Person.Subject == logout.Subject)).ConfigureAwait(false);
        }
        else if (store.Current.LinkOf(new PersonKey(logout.Issuer, logout.Subject!)) is { } link)
        {
            await EndAllSessionsAsync(link.UserId).ConfigureAwait(false);
            if (store.Current.Sessions.Any(s => s.UserId == link.UserId))
            {
                store.Update(s => s with { Sessions = s.Sessions.RemoveAll(x => x.UserId == link.UserId) });
            }

            Log.SignedOutEverywhere(logger, link.UserId);
        }

        // Last, so that Pocket ID can send the same token again if anything above failed.
        if (!isRemembered || !_usedLogouts.TryAdd(logout.TokenId, logout.Expires))
        {
            throw new LogoutUnavailableException("too_many");
        }
    });

    /// <summary>Finds the accounts whose link was removed and that may still have sessions.</summary>
    /// <returns>The Jellyfin user IDs.</returns>
    public IReadOnlyList<Guid> FindEnding() => [.. store.Current.Ending.Where(id => server.Find(id) is not null)];

    private async Task<bool> TryEndSessionsLeftAsync(Guid userId)
    {
        try
        {
            await EndSessionsLeftAsync(userId).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (exception is not StoreUnavailableException)
        {
            Log.EndingFailed(logger, userId, exception);
            return false;
        }
    }

    /// <summary>Ends the sessions that an account still has although its link was removed. Without such an account it does nothing.</summary>
    private async Task EndSessionsLeftAsync(Guid userId)
    {
        if (!store.Current.Ending.Contains(userId))
        {
            return;
        }

        if (server.Find(userId) is not null)
        {
            // A session can come back, see EndedSessions. One that is back at once is ended here, and told if it stays.
            for (var attempt = 0; attempt == 0 || server.HasSessions(userId); attempt++)
            {
                if (attempt == 3)
                {
                    throw new InvalidOperationException("The Jellyfin sessions did not stay ended.");
                }

                await EndAllSessionsAsync(userId).ConfigureAwait(false);
            }

            Log.UnlinkedSignedOut(logger, userId);
        }

        store.Update(s => s with { Ending = s.Ending.Remove(userId) });
    }

    /// <summary>Ends a session, and later once more if it came back.</summary>
    private async Task EndSessionAsync(Guid userId, string tokenHash)
    {
        await server.EndSessionAsync(userId, tokenHash).ConfigureAwait(false);
        _ended.CheckLater(userId, [tokenHash]);
    }

    /// <summary>Ends all sessions of a user, and later once more those of them that came back. Not one that began since.</summary>
    private async Task EndAllSessionsAsync(Guid userId)
    {
        var sessions = server.GetSessions(userId);
        await server.EndAllSessionsAsync(userId).ConfigureAwait(false);
        _ended.CheckLater(userId, sessions);
    }

    private async Task EndSessionsOfAsync(Func<LinkedSession, bool> isMeant)
    {
        var sessions = store.Current.Sessions.Where(isMeant).ToList();
        foreach (var session in sessions)
        {
            await EndSessionAsync(session.UserId, session.TokenHash).ConfigureAwait(false);
        }

        if (sessions.Count > 0)
        {
            store.Update(s => s with { Sessions = s.Sessions.RemoveAll(sessions.Contains) });
            Log.SignedOutSession(logger, sessions[0].UserId, sessions.Count);
        }
    }

    /// <summary>
    /// A logout can arrive while the person is still signing in, before there is a session to end. Then the sign-in
    /// must not start one. A sign-in that began after the logout is another matter, also with the same session ID: when
    /// somebody takes back their consent, their session at Pocket ID goes on.
    /// </summary>
    private void RequireNotSignedOut(PocketIdIdentity identity)
    {
        if (_endedPeople.Find(identity.Person) >= identity.StartedAt
            || (identity.SessionId is { } session
                && _endedSessions.Find((identity.Person.Issuer, session)) >= identity.StartedAt))
        {
            throw new AccountProblemException(AccountProblem.AccessChanged);
        }
    }
}
