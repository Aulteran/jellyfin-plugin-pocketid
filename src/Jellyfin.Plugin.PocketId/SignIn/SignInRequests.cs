using Jellyfin.Plugin.PocketId.Accounts;

namespace Jellyfin.Plugin.PocketId.SignIn;

/// <summary>A signed-in Jellyfin user who asked to link their account.</summary>
/// <param name="UserId">The Jellyfin user ID.</param>
/// <param name="TokenHash">The hash of the access token they asked with. That session must still exist at the end.</param>
public sealed record LinkIntent(Guid UserId, string TokenHash);

/// <summary>A sign-in that is under way at Pocket ID.</summary>
/// <param name="Attempt">The OIDC request.</param>
/// <param name="Browser">The hash of the cookie of the browser that started it.</param>
/// <param name="ReturnUrl">Where to go afterwards.</param>
/// <param name="Link">Set when it is for linking and not for signing in.</param>
public sealed record PendingSignIn(AuthorizationAttempt Attempt, string Browser, string ReturnUrl, LinkIntent? Link);

/// <summary>A sign-in that Pocket ID has confirmed and the browser has not completed yet.</summary>
/// <param name="Identity">The person.</param>
/// <param name="UserId">The Jellyfin user.</param>
/// <param name="Browser">The hash of the cookie of the browser that finished it.</param>
/// <param name="ReturnUrl">Where to go afterwards.</param>
/// <param name="Link">Set when it is for linking and not for signing in.</param>
public sealed record Ticket(PocketIdIdentity Identity, Guid UserId, string Browser, string ReturnUrl, LinkIntent? Link);

/// <summary>The sign-ins that are under way. A restart forgets them, and people start again.</summary>
/// <param name="time">The clock.</param>
public sealed class SignInRequests(TimeProvider time)
{
    /// <summary>How long a person has to sign in at Pocket ID.</summary>
    public static readonly TimeSpan SignInLifetime = TimeSpan.FromMinutes(10);

    /// <summary>How long a ticket works. The page uses it at once.</summary>
    public static readonly TimeSpan TicketLifetime = TimeSpan.FromMinutes(1);

    /// <summary>How long the person has to read and confirm a link.</summary>
    public static readonly TimeSpan LinkTicketLifetime = TimeSpan.FromMinutes(5);

    /// <summary>How long a request to link works before the browser goes on to Pocket ID.</summary>
    public static readonly TimeSpan IntentLifetime = TimeSpan.FromMinutes(2);

    /// <summary>Gets the sign-ins by OAuth state.</summary>
    public PendingStore<PendingSignIn> SignIns { get; } = new(time, SignInLifetime, 5000);

    /// <summary>Gets the sign-in tickets.</summary>
    public PendingStore<Ticket> Tickets { get; } = new(time, TicketLifetime, 1000);

    /// <summary>Gets the tickets that wait for a person to confirm a link.</summary>
    public PendingStore<Ticket> LinkTickets { get; } = new(time, LinkTicketLifetime, 1000);

    /// <summary>Gets the requests to link, by cookie.</summary>
    public PendingStore<LinkIntent> Intents { get; } = new(time, IntentLifetime, 1000);
}
