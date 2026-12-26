using System.Security.Claims;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.Admin;
using Jellyfin.Plugin.PocketId.Pictures;
using Jellyfin.Plugin.PocketId.State;
using MediaBrowser.Common.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PocketId.SignIn;

/// <summary>Signs people in with Pocket ID, and lets signed-in people link their own account.</summary>
/// <param name="store">The stored state.</param>
/// <param name="requests">The sign-ins under way.</param>
/// <param name="pocketId">Pocket ID.</param>
/// <param name="accounts">The accounts.</param>
/// <param name="pictures">The pictures to copy.</param>
/// <param name="log">Limits what refused requests write to the log.</param>
/// <param name="logger">The logger.</param>
[Route("PocketId")]
[SecureResponse]
public sealed partial class SignInController(
    StateStore store,
    SignInRequests requests,
    PocketIdClient pocketId,
    AccountService accounts,
    PictureCopier pictures,
    SignInLogLimit log,
    ILogger<SignInController> logger) : ControllerBase
{
    // A refusal in a browser that signs in for an app offers no way to sign in the browser itself.
    private bool _forApp;

    /// <summary>Returns the optional login styles only while the global password restriction is active.</summary>
    /// <returns>A stylesheet, or an empty stylesheet when the restriction is inactive.</returns>
    [HttpGet("login.css")]
    [AllowAnonymous]
    [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Styles() => Content(
        store.Condition == StoreCondition.Ready && store.Current.Passwords.Mode == PasswordMode.RefuseEveryone
            ? LoginButton.PresentationStyles
            : string.Empty,
        "text/css");

    /// <summary>Sends the browser to Pocket ID. An app's own view first gets a page that leads to the phone's browser.</summary>
    /// <param name="returnUrl">Where to go afterwards, below the public URL. Only the web client is possible.</param>
    /// <param name="link">Whether to link the account that asked for it just before, instead of signing in.</param>
    /// <param name="direct">Whether to sign in here, even in an app's view.</param>
    /// <param name="handOver">The ID of an app's request, in the link that the app shows.</param>
    /// <returns>A redirect, the page for an app, or a page that says what is wrong.</returns>
    [HttpGet("start")]
    [AllowAnonymous]
    public Task<IActionResult> Start(
        [FromQuery] string? returnUrl, [FromQuery] bool link, [FromQuery] bool direct, [FromQuery(Name = "handover")] string? handOver)
    {
        if (handOver is not null)
        {
            // As in the callback: the ID is in the address, and Jellyfin's log must not get it.
            Request.QueryString = QueryString.Empty;
            _forApp = true;
        }

        return PageAsync(async settings =>
        {
            LinkIntent? intent = null;
            if (handOver is not null)
            {
                if (requests.HandOvers.Find(handOver) is not { IsWaiting: true })
                {
                    return Pages.Refused(Response, Refusal.AppExpired, settings, actions: false);
                }
            }
            else if (link)
            {
                intent = requests.Intents.Take(BrowserCookies.Get(Request, settings, BrowserCookies.Link));
                BrowserCookies.Delete(Response, settings, BrowserCookies.Link);
                if (intent is null)
                {
                    return Pages.Refused(Response, Refusal.Expired, settings);
                }
            }
            else if (!direct && (IsAndroidWebView() || IsAppleView()))
            {
                return WaitForBrowser(settings, ReturnUrl.Create(settings, returnUrl), IsAppleView());
            }

            var (address, attempt) = await pocketId.StartAsync(settings).ConfigureAwait(false);
            requests.Keep(HttpContext, settings, new PendingSignIn(attempt, ReturnUrl.Create(settings, returnUrl), intent, handOver));
            return Redirect(address);
        });
    }

    /// <summary>Receives the browser back from Pocket ID.</summary>
    /// <returns>A page that completes the sign-in, or one that says what is wrong.</returns>
    [HttpGet("callback")]
    [AllowAnonymous]
    public Task<IActionResult> Callback()
    {
        var query = Request.QueryString.Value ?? string.Empty;
        var (state, error, issuer) = (Single("state"), Single("error"), Single("iss"));
        // Jellyfin can log the address of slow requests. From here on it has no code in it.
        Request.QueryString = QueryString.Empty;

        return PageAsync(async settings =>
        {
            if (query.Length > 4096 || requests.Take(HttpContext, settings, state) is not { } pending)
            {
                return Pages.Refused(Response, Refusal.Expired, settings);
            }

            _forApp = pending.HandOver is not null;
            if (issuer is not null && issuer.TrimEnd('/') != settings.IssuerUrl)
            {
                throw new PocketIdSignInException(SignInFailure.NotTrusted, "callback_wrong_issuer");
            }

            if (error is not null)
            {
                return Pages.Refused(Response, Refusal.Declined, settings, !_forApp);
            }

            var identity = await pocketId.FinishAsync(settings, pending.Attempt, query, HttpContext.RequestAborted).ConfigureAwait(false);
            if (!requests.TryUse(pending, identity.Person))
            {
                return Pages.Refused(Response, Refusal.Expired, settings, !_forApp);
            }

            if (pending.HandOver is { } handOver)
            {
                return await ConfirmHandOverAsync(settings, identity, handOver).ConfigureAwait(false);
            }

            return pending.Link is { } link
                ? ConfirmLink(settings, identity, pending, link)
                : await IssueTicketAsync(settings, identity, pending).ConfigureAwait(false);
        });
    }

    /// <summary>Exchanges a ticket for a Jellyfin session, or makes the link the person confirmed.</summary>
    /// <param name="body">The ticket, the browser's device ID and, for a link, the Jellyfin password.</param>
    /// <returns>The session, or where to go next.</returns>
    [HttpPost("complete")]
    [AllowAnonymous]
    [Consumes("application/json")]
    [RequestSizeLimit(4096)]
    public Task<IActionResult> Complete([FromBody] CompleteRequest? body) => JsonAsync(async settings =>
    {
        var ticket = requests.Tickets.Take(body?.Ticket) ?? requests.LinkTickets.Take(body?.Ticket);
        if (ticket is null || !IsBrowser(settings, ticket.Browser))
        {
            return Refuse(Refusal.Expired);
        }

        if (!IsPrintable(body!.DeviceId, 256) || !IsPrintable(body.DeviceName, 64))
        {
            BrowserCookies.Delete(Response, settings, BrowserCookies.Ticket);
            return Refuse(Refusal.BadRequest);
        }

        var device = new ClientDevice(body.DeviceId!, body.DeviceName!, HttpContext.GetNormalizedRemoteIP());
        if (ticket.Link is { } link)
        {
            return await ConfirmLinkAsync(settings, body, ticket, link, device).ConfigureAwait(false);
        }

        BrowserCookies.Delete(Response, settings, BrowserCookies.Ticket);
        var session = await accounts.StartSessionAsync(ticket.Identity, ticket.UserId, device).ConfigureAwait(false);
        Log.SignedIn(logger, ticket.UserId);
        pictures.Add(ticket.Identity, ticket.UserId);
        return Ok(new CompleteResponse
        {
            ReturnUrl = ticket.ReturnUrl,
            ServerId = session.ServerId,
            UserId = ticket.UserId.ToString("N"),
            AccessToken = session.AccessToken,
        });
    });

    /// <summary>
    /// Begins linking the caller's own account. A browser cannot send Jellyfin's access token while it
    /// navigates, so this leaves a single-use cookie and says where to go next.
    /// </summary>
    /// <returns>The address to open.</returns>
    [HttpPost("link")]
    [Authorize]
    [Consumes("application/json")]
    [RequestSizeLimit(1024)]
    public Task<IActionResult> Link() => JsonAsync(settings =>
    {
        // Jellyfin's claim types; Jellyfin.Api, where their names are, is not a package.
        var token = User.FindFirstValue("Jellyfin-Token");
        if (!Guid.TryParse(User.FindFirstValue("Jellyfin-UserId"), out var userId) || userId == Guid.Empty || string.IsNullOrEmpty(token))
        {
            return Task.FromResult<IActionResult>(Refuse(Refusal.NeedsUser));
        }

        accounts.RequireLinkableByOwner(userId);
        var cookie = BrowserCookies.Set(
            Response, settings, BrowserCookies.Link, SameSiteMode.Strict, SignInRequests.IntentLifetime);
        requests.Intents.Add(cookie, userId, new LinkIntent(userId, Secrets.Hash(token)));
        return Task.FromResult<IActionResult>(
            Ok(new LinkResponse { StartUrl = settings.PublicUrl + "/PocketId/start?link=true" }));
    });

    private static bool IsPrintable(string? text, int limit) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= limit && text.All(c => c is >= ' ' and <= '~');

    private static ObjectResult Refuse(Refusal refusal) => new(new RefusalResponse
    {
        Error = refusal.Code,
        Title = refusal.Title,
        Message = refusal.Message,
    }) { StatusCode = refusal.Status };

    private string? Single(string name) => Request.Query[name] is [{ Length: > 0 } value] ? value : null;

    private bool IsBrowser(PocketIdSettings settings, string expected) =>
        BrowserCookies.Get(Request, settings, BrowserCookies.Ticket) is { Length: > 0 and <= 256 } cookie
        && Secrets.Hash(cookie) == expected;

    private async Task<IActionResult> IssueTicketAsync(PocketIdSettings settings, PocketIdIdentity identity, PendingSignIn pending)
    {
        var userId = await accounts.PrepareSignInAsync(identity).ConfigureAwait(false);
        var ticket = Secrets.New();
        requests.Tickets.Add(
            ticket, identity.Person, new Ticket(identity, userId, NewBrowser(settings, SignInRequests.TicketLifetime), pending.ReturnUrl, null));
        return Pages.SigningIn(Response, settings, ticket);
    }

    private ContentResult ConfirmLink(PocketIdSettings settings, PocketIdIdentity identity, PendingSignIn pending, LinkIntent link)
    {
        var user = accounts.RequireLinkableByOwner(link.UserId);
        accounts.RequireUnlinked(identity.Person);
        var ticket = Secrets.New();
        requests.AddLinkTicket(
            ticket, new Ticket(identity, user.Id, NewBrowser(settings, SignInRequests.LinkTicketLifetime), pending.ReturnUrl, link));
        return Pages.ConfirmLink(Response, settings, ticket, identity.Username ?? identity.Person.Subject, user.Name);
    }

    private async Task<IActionResult> ConfirmLinkAsync(
        PocketIdSettings settings, CompleteRequest body, Ticket ticket, LinkIntent link, ClientDevice device)
    {
        try
        {
            await accounts.LinkOwnAsync(ticket.Identity, link.UserId, link.TokenHash, body.Password, device).ConfigureAwait(false);
        }
        catch (AccountProblemException exception) when (exception.Problem is AccountProblem.PasswordNeeded or AccountProblem.WrongPassword)
        {
            // Whoever mistypes keeps the page. After anything else, the person starts again.
            if (requests.TryAgain(body.Ticket!, ticket, exception.Problem == AccountProblem.WrongPassword))
            {
                throw;
            }

            BrowserCookies.Delete(Response, settings, BrowserCookies.Ticket);
            return Refuse(Refusal.TooManyTries);
        }
        catch
        {
            BrowserCookies.Delete(Response, settings, BrowserCookies.Ticket);
            throw;
        }

        BrowserCookies.Delete(Response, settings, BrowserCookies.Ticket);
        return Ok(new CompleteResponse { ReturnUrl = ticket.ReturnUrl });
    }

    private string NewBrowser(PocketIdSettings settings, TimeSpan lifetime) => Secrets.Hash(
        BrowserCookies.Set(Response, settings, BrowserCookies.Ticket, SameSiteMode.Strict, lifetime));

    private async Task<IActionResult> PageAsync(Func<PocketIdSettings, Task<IActionResult>> action)
    {
        PocketIdSettings? settings = null;
        try
        {
            settings = store.Current.Settings;
            return settings is null
                ? Pages.Refused(Response, Refusal.NotSetUp, null)
                : await action(settings).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            return Pages.Refused(Response, Explain(exception), settings, !_forApp);
        }
    }

    private async Task<IActionResult> JsonAsync(Func<PocketIdSettings, Task<IActionResult>> action)
    {
        try
        {
            if (store.Current.Settings is not { } settings)
            {
                return Refuse(Refusal.NotSetUp);
            }

            // Browsers always send Origin with a POST, so another site cannot use a person's browser for this.
            return Request.Headers.Origin == settings.PublicOrigin
                ? await action(settings).ConfigureAwait(false)
                : Refuse(Refusal.WrongOrigin);
        }
        catch (Exception exception)
        {
            return Refuse(Explain(exception));
        }
    }

    private Refusal Explain(Exception exception)
    {
        if (Refusal.From(exception) is { } refusal)
        {
            // The messages of these exceptions are fixed words of ours.
            if (log.IsFirst(exception.Message))
            {
                Log.Refused(logger, exception.Message);
            }

            return refusal;
        }

        if (log.IsFirst(exception.GetType().FullName!))
        {
            Log.Failed(logger, exception);
        }

        return Refusal.Failed;
    }
}

/// <summary>
/// Anyone can send wrong requests, so each reason is written to the log at most once a minute. The reasons are counted one by one,
/// so nobody can hide another one.
/// </summary>
/// <param name="time">The clock.</param>
public sealed class SignInLogLimit(TimeProvider time)
{
    private static readonly TimeSpan QuietTime = TimeSpan.FromMinutes(1);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, DateTimeOffset> _loggedAt = [];

    /// <summary>Says whether to write a line now.</summary>
    /// <param name="reason">A fixed word, never text from a request. There are only a few, so they need no limit.</param>
    /// <returns>Whether there was none for this reason in the last minute.</returns>
    internal bool IsFirst(string reason)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            if (_loggedAt.TryGetValue(reason, out var last) && last + QuietTime > now)
            {
                return false;
            }

            _loggedAt[reason] = now;
            return true;
        }
    }
}

/// <summary>What the sign-in page sends. Not a record: the text of one would show the password.</summary>
public sealed class CompleteRequest
{
    /// <summary>Gets the ticket.</summary>
    [JsonPropertyName("ticket")]
    public string? Ticket { get; init; }

    /// <summary>Gets the web client's device ID.</summary>
    [JsonPropertyName("deviceId")]
    public string? DeviceId { get; init; }

    /// <summary>Gets the browser's name.</summary>
    [JsonPropertyName("deviceName")]
    public string? DeviceName { get; init; }

    /// <summary>Gets the password of the Jellyfin account that is to be linked.</summary>
    [JsonPropertyName("password")]
    public string? Password { get; init; }
}

/// <summary>What the sign-in page gets.</summary>
public sealed class CompleteResponse
{
    /// <summary>Gets where to go next.</summary>
    [JsonPropertyName("returnUrl")]
    public required string ReturnUrl { get; init; }

    /// <summary>Gets Jellyfin's server ID.</summary>
    [JsonPropertyName("serverId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ServerId { get; init; }

    /// <summary>Gets the Jellyfin user ID.</summary>
    [JsonPropertyName("userId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UserId { get; init; }

    /// <summary>Gets the access token of the new session.</summary>
    [JsonPropertyName("accessToken")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AccessToken { get; init; }
}

/// <summary>Where to go to link an account.</summary>
public sealed class LinkResponse
{
    /// <summary>Gets the address to open in the same browser.</summary>
    [JsonPropertyName("startUrl")]
    public required string StartUrl { get; init; }
}

/// <summary>Why something was refused.</summary>
public sealed class RefusalResponse
{
    /// <summary>Gets a fixed word for scripts.</summary>
    [JsonPropertyName("error")]
    public required string Error { get; init; }

    /// <summary>Gets a heading.</summary>
    [JsonPropertyName("title")]
    public required string Title { get; init; }

    /// <summary>Gets an explanation.</summary>
    [JsonPropertyName("message")]
    public required string Message { get; init; }
}
