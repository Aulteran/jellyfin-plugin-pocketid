using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.State;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;

namespace Jellyfin.Plugin.PocketId.SignIn;

/// <summary>A signed-in Jellyfin user who asked to link their account.</summary>
/// <param name="UserId">The Jellyfin user ID.</param>
/// <param name="TokenHash">The hash of the access token they asked with. That session must still exist at the end.</param>
public sealed record LinkIntent(Guid UserId, string TokenHash);

/// <summary>A sign-in that is under way at Pocket ID. The browser keeps it and cannot read it.</summary>
/// <param name="Attempt">The OIDC request.</param>
/// <param name="ReturnUrl">Where to go afterwards.</param>
/// <param name="Link">Set when it is for linking and not for signing in.</param>
/// <param name="HandOver">Set when the browser signs in for an app: the ID of the app's request.</param>
public sealed record PendingSignIn(AuthorizationAttempt Attempt, string ReturnUrl, LinkIntent? Link, string? HandOver = null);

/// <summary>A sign-in that Pocket ID has confirmed and the browser has not completed yet.</summary>
/// <param name="Identity">The person.</param>
/// <param name="UserId">The Jellyfin user.</param>
/// <param name="Browser">The hash of the cookie of the browser that finished it.</param>
/// <param name="ReturnUrl">Where to go afterwards.</param>
/// <param name="Link">Set when it is for linking and not for signing in.</param>
public sealed record Ticket(PocketIdIdentity Identity, Guid UserId, string Browser, string ReturnUrl, LinkIntent? Link)
{
    /// <summary>Gets when the ticket expires. For a link, whose ticket is put back after a wrong password.</summary>
    public DateTimeOffset Expires { get; init; }

    /// <summary>Gets how many wrong passwords came with it.</summary>
    public int WrongPasswords { get; init; }
}

/// <summary>
/// The sign-ins that are under way. A restart forgets them, and people start again. Anybody can start one, so until Pocket
/// ID has said who it is, only the browser keeps it: it costs the server no memory, and nobody can push out others. The one
/// exception is an app that waits for a browser, see <see cref="SignInRequests.HandOvers"/>.
/// </summary>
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

    /// <summary>The most sign-ins one browser keeps, so that its cookies never get too large for a proxy.</summary>
    private const int PerBrowser = 3;

    /// <summary>How many wrong passwords one confirmation takes. Jellyfin's own limit for the account counts them too.</summary>
    private const int PasswordTries = 5;

    private const int Capacity = 10_000;
    private const int PerOwner = 20;

    // It is encrypted and never on a page, so characters of an address need no escaping, which would make them six times as long.
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // The key is only in memory.
    private readonly IDataProtector _protector = new EphemeralDataProtectionProvider().CreateProtector("Jellyfin.Plugin.PocketId.SignIn");
    private readonly Lock _lock = new();
    private readonly Dictionary<string, (PersonKey Person, DateTimeOffset Until)> _used = [];

    /// <summary>Gets the sign-in tickets.</summary>
    public PendingStore<Ticket> Tickets { get; } = new(time, TicketLifetime, Capacity, PerOwner);

    /// <summary>Gets the tickets that wait for a person to confirm a link.</summary>
    public PendingStore<Ticket> LinkTickets { get; } = new(time, LinkTicketLifetime, Capacity, PerOwner);

    /// <summary>Gets the apps that wait for somebody to sign in in a browser.</summary>
    public HandOvers HandOvers { get; } = new(time, Capacity, PerOwner);

    /// <summary>Gets the tickets of the pages that ask whether an app may sign in.</summary>
    public PendingStore<Confirmation> Confirmations { get; } = new(time, HandOver.Lifetime, Capacity, PerOwner);

    /// <summary>Keeps a ticket for a link.</summary>
    /// <param name="ticket">The ticket.</param>
    /// <param name="value">What it stands for.</param>
    public void AddLinkTicket(string ticket, Ticket value) =>
        LinkTickets.Add(ticket, value.Identity.Person, value with { Expires = time.GetUtcNow() + LinkTicketLifetime });

    /// <summary>
    /// Lets the person try again after a wrong password. The ticket was out while it was checked, so one ticket never tries two
    /// passwords at once.
    /// </summary>
    /// <param name="ticket">The ticket.</param>
    /// <param name="value">What it stands for.</param>
    /// <param name="isWrong">Whether a wrong password came with it, and not none.</param>
    /// <returns>Whether there is another try.</returns>
    public bool TryAgain(string ticket, Ticket value, bool isWrong)
    {
        var next = value with { WrongPasswords = value.WrongPasswords + (isWrong ? 1 : 0) };
        if (next.WrongPasswords >= PasswordTries || next.Expires <= time.GetUtcNow())
        {
            return false;
        }

        LinkTickets.PutBack(ticket, next.Identity.Person, next, next.Expires);
        return true;
    }

    /// <summary>Gets the requests to link, by cookie.</summary>
    public PendingStore<LinkIntent> Intents { get; } = new(time, IntentLifetime, Capacity, PerOwner);

    /// <summary>Leaves a sign-in in the browser, in a cookie of its own, so that several tabs can sign in.</summary>
    /// <param name="context">The request and its response.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="signIn">The sign-in.</param>
    public void Keep(HttpContext context, PocketIdSettings settings, PendingSignIn signIn)
    {
        var old = BrowserCookies.GetSignIns(context.Request, settings)
            .OrderByDescending(c => Read(c.Value, settings)?.Attempt.StartedAt ?? DateTimeOffset.MinValue);
        foreach (var (name, _) in old.Skip(PerBrowser - 1))
        {
            BrowserCookies.Delete(context.Response, settings, name);
        }

        var content = JsonSerializer.SerializeToUtf8Bytes(new Kept(signIn, Fingerprint(settings)), Json);
        BrowserCookies.Set(
            context.Response,
            settings,
            BrowserCookies.ForState(signIn.Attempt.State),
            WebEncoders.Base64UrlEncode(_protector.Protect(content)),
            SameSiteMode.Lax,
            SignInLifetime);
    }

    /// <summary>Takes the sign-in with this state out of the browser.</summary>
    /// <param name="context">The request and its response.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="state">The state that Pocket ID sent back.</param>
    /// <returns>
    /// The sign-in, or null if this browser has none, it is too old, or the settings are different now. It can come again,
    /// from a copy of the cookie: see <see cref="TryUse"/>.
    /// </returns>
    public PendingSignIn? Take(HttpContext context, PocketIdSettings settings, string? state)
    {
        if (string.IsNullOrEmpty(state) || BrowserCookies.Get(context.Request, settings, BrowserCookies.ForState(state)) is not { } value)
        {
            return null;
        }

        BrowserCookies.Delete(context.Response, settings, BrowserCookies.ForState(state));
        return Read(value, settings) is { } signIn && signIn.Attempt.State == state ? signIn : null;
    }

    /// <summary>Uses a sign-in up, after Pocket ID has confirmed the person. Only then does it cost memory.</summary>
    /// <param name="signIn">The sign-in.</param>
    /// <param name="person">The person.</param>
    /// <returns>Whether this was the first time. Also false if the person or everybody together had far too many.</returns>
    public bool TryUse(PendingSignIn signIn, PersonKey person)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            foreach (var old in _used.Where(u => u.Value.Until <= now).Select(u => u.Key).ToList())
            {
                _used.Remove(old);
            }

            // Forgetting one early would let it be used again, so there is no new one instead.
            return _used.Count < Capacity && _used.Count(u => u.Value.Person == person) < Capacity / 50
                && _used.TryAdd(signIn.Attempt.State, (person, signIn.Attempt.StartedAt + SignInLifetime));
        }
    }

    /// <summary>
    /// The settings a sign-in depends on, which is all but these two. The group is among them, so a change of it ends the sign-ins
    /// under way.
    /// </summary>
    private static string Fingerprint(PocketIdSettings settings) =>
        Secrets.Hash(JsonSerializer.Serialize(settings with { RecoveryAdminId = null, ScimGroupId = null }));

    private PendingSignIn? Read(string cookie, PocketIdSettings settings)
    {
        try
        {
            var kept = JsonSerializer.Deserialize<Kept>(_protector.Unprotect(WebEncoders.Base64UrlDecode(cookie)))!;
            return kept.Settings == Fingerprint(settings) && kept.SignIn.Attempt.StartedAt + SignInLifetime > time.GetUtcNow()
                ? kept.SignIn
                : null;
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException)
        {
            return null;
        }
    }

    private sealed record Kept(PendingSignIn SignIn, string Settings);
}
