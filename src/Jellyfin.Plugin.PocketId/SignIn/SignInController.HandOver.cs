using System.Text.Json.Serialization;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.State;
using MediaBrowser.Common.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.PocketId.SignIn;

/// <content>
/// The hand-over to an app whose view cannot use passkeys: Jellyfin's Android app, and its app for iPhone and iPad. The app
/// shows a link, the person signs in in their browser and approves there, and the app gets a ticket like any other.
/// </content>
public sealed partial class SignInController
{
    /// <summary>Takes the answer of the person who signed in in the browser.</summary>
    /// <param name="body">The ticket of the page and what they chose.</param>
    /// <returns>What to show.</returns>
    [HttpPost("handover/approve")]
    [AllowAnonymous]
    [Consumes("application/json")]
    [RequestSizeLimit(1024)]
    public Task<IActionResult> Approve([FromBody] ApproveRequest? body) => JsonAsync(settings =>
    {
        var confirmation = requests.Confirmations.Take(body?.Ticket);
        if (confirmation is null || !IsBrowser(settings, confirmation.Browser))
        {
            return Task.FromResult<IActionResult>(Refuse(Refusal.AppExpired));
        }

        BrowserCookies.Delete(Response, settings, BrowserCookies.Ticket);
        var (answer, title, message) = body!.Cancel
            ? (HandOverState.Cancelled, "Cancelled", "Nothing was signed in.")
            : confirmation.NeedsNumber && body.Number != confirmation.Request.Number
                ? (HandOverState.WrongNumber, "Wrong number", "Nothing was signed in. Start again in the Jellyfin app if it was you.")
                : (HandOverState.Approved, "You can go back to the Jellyfin app", confirmation.Request.IsForApple
                    ? "Tap Done to close this window. Jellyfin then signs you in."
                    : "Switch to it with your phone's recent apps button or gesture. Do not use the Back button here.");
        var approval = answer == HandOverState.Approved ? confirmation.Approval : null;
        return Task.FromResult<IActionResult>(confirmation.Request.TryAnswer(answer, approval)
            ? Ok(new HandOverResponse { State = approval is null ? "ended" : "approved", Title = title, Message = message })
            : Refuse(Refusal.AppExpired));
    });

    /// <summary>
    /// Tells the app whether somebody has answered. Only the app has the cookie for this. After an approval it gets,
    /// once, a ticket for <see cref="Complete"/>, where everything is checked as for every sign-in.
    /// </summary>
    /// <returns>Waiting, ended, or approved with the ticket.</returns>
    [HttpPost("handover/wait")]
    [AllowAnonymous]
    [Consumes("application/json")]
    [RequestSizeLimit(1024)]
    public Task<IActionResult> Wait() => JsonAsync(settings =>
    {
        var request = requests.HandOvers.FindByWaiter(BrowserCookies.Get(Request, settings, BrowserCookies.Wait));
        var (state, approval) = request?.Collect() ?? (HandOverState.Over, null);
        HandOverResponse answer;
        if (approval is not null)
        {
            var ticket = Secrets.New();
            requests.Tickets.Add(ticket, approval.Identity.Person, new Ticket(
                approval.Identity, approval.UserId, NewBrowser(settings, SignInRequests.TicketLifetime), request!.ReturnUrl, null));
            BrowserCookies.Delete(Response, settings, BrowserCookies.Wait);
            answer = new HandOverResponse { State = "approved", Ticket = ticket };
        }
        else
        {
            answer = state switch
            {
                HandOverState.Waiting => new HandOverResponse { State = "waiting" },
                HandOverState.Cancelled => new HandOverResponse
                {
                    State = "ended", Title = "Sign-in cancelled", Message = "It was cancelled in your browser.",
                },
                HandOverState.WrongNumber => new HandOverResponse
                {
                    State = "ended", Title = "Wrong number", Message = "The wrong number was chosen in your browser.",
                },
                _ => new HandOverResponse
                {
                    State = "ended", Title = "Please start again", Message = "This request has expired or was already used.",
                },
            };
        }

        return Task.FromResult<IActionResult>(Ok(answer));
    });

    // What the Android system WebView says of itself. Apps that are built on it show pages this way.
    private bool IsAndroidWebView() => Request.Headers.UserAgent.ToString().Contains("; wv)", StringComparison.Ordinal);

    // A view inside an app on an Apple device. Unlike Safari and the other browsers there, it does not say "Safari/". An
    // iPad may call itself a Macintosh.
    private bool IsAppleView()
    {
        var agent = Request.Headers.UserAgent.ToString();
        return agent.Contains("AppleWebKit/", StringComparison.Ordinal)
            && !agent.Contains("Safari/", StringComparison.Ordinal)
            && (agent.Contains("iPhone", StringComparison.Ordinal) || agent.Contains("iPad", StringComparison.Ordinal)
                || agent.Contains("Macintosh", StringComparison.Ordinal));
    }

    private ContentResult WaitForBrowser(PocketIdSettings settings, string returnUrl, bool apple)
    {
        var id = Secrets.New();
        var waiter = BrowserCookies.Set(Response, settings, BrowserCookies.Wait, SameSiteMode.Strict, HandOver.Lifetime);
        var request = requests.HandOvers.Add(id, waiter, HttpContext.GetNormalizedRemoteIP(), returnUrl, apple);
        return Pages.WaitForBrowser(Response, settings, id, request.Number, returnUrl, apple);
    }

    /// <summary>Asks the person in the browser whether the app may sign in as them. The browser gets no session.</summary>
    private async Task<IActionResult> ConfirmHandOverAsync(PocketIdSettings settings, PocketIdIdentity identity, string id)
    {
        if (requests.HandOvers.Find(id) is not { IsWaiting: true } request)
        {
            return Pages.Refused(Response, Refusal.AppExpired, settings, actions: false);
        }

        var userId = await accounts.PrepareSignInAsync(identity).ConfigureAwait(false);
        var needsNumber = !request.IsOnNetworkOf(HttpContext.GetNormalizedRemoteIP());
        var numbers = new SortedSet<int> { request.Number };
        while (needsNumber && numbers.Count < 3)
        {
            numbers.Add(HandOver.NewNumber());
        }

        var ticket = Secrets.New();
        requests.Confirmations.Add(ticket, identity.Person, new Confirmation(
            request, new Approval(identity, userId), NewBrowser(settings, HandOver.Lifetime), needsNumber));
        return Pages.ConfirmHandOver(Response, settings, ticket, identity.Username ?? identity.Person.Subject, numbers);
    }
}

/// <summary>What the person chose on the page that asks whether an app may sign in.</summary>
public sealed class ApproveRequest
{
    /// <summary>Gets the ticket of the page.</summary>
    [JsonPropertyName("ticket")]
    public string? Ticket { get; init; }

    /// <summary>Gets the chosen number, if the page asked for one.</summary>
    [JsonPropertyName("number")]
    public int? Number { get; init; }

    /// <summary>Gets a value indicating whether they cancelled.</summary>
    [JsonPropertyName("cancel")]
    public bool Cancel { get; init; }
}

/// <summary>How far a hand-over to an app has come.</summary>
public sealed class HandOverResponse
{
    /// <summary>Gets <c>waiting</c>, <c>ended</c> or <c>approved</c>.</summary>
    [JsonPropertyName("state")]
    public required string State { get; init; }

    /// <summary>Gets the ticket for the app, once.</summary>
    [JsonPropertyName("ticket")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Ticket { get; init; }

    /// <summary>Gets a heading.</summary>
    [JsonPropertyName("title")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init; }

    /// <summary>Gets an explanation.</summary>
    [JsonPropertyName("message")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Message { get; init; }
}
