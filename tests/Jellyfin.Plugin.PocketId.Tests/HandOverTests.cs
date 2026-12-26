using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.SignIn;
using Jellyfin.Plugin.PocketId.SignOut;
using Jellyfin.Plugin.PocketId.Tests.Support;

namespace Jellyfin.Plugin.PocketId.Tests;

/// <summary>
/// The hand-over to the Android app. The app and the phone's browser are two clients with their own cookies, and the
/// browser never gets a session.
/// </summary>
public sealed partial class HandOverTests : HostTest
{
    private const string WebView =
        "Mozilla/5.0 (Linux; Android 14; Pixel 8; wv) AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/131.0 Mobile Safari/537.36";

    private const string Chrome =
        "Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36";

    // Jellyfin's app for iPhone and iPad sets no User-Agent of its own, so it has WebKit's: without "Safari/". An iPad
    // may call itself a Macintosh.
    private const string IPhoneApp =
        "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Mobile/15E148";

    private const string IPadApp =
        "Mozilla/5.0 (iPad; CPU OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Mobile/15E148";

    private const string IPadAsMacApp =
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Mobile/15E148";

    private const string IPhoneSafari =
        "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1";

    private const string IPadSafari =
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15";

    private const string MacChrome =
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private const string IPhoneChrome =
        "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) CriOS/131.0.6778.73 Mobile/15E148 Safari/604.1";

    private const string IPhoneFirefox =
        "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) FxiOS/133.0 Mobile/15E148 Safari/605.1.15";

    [Theory]
    [InlineData(IPhoneApp)]
    [InlineData(IPadApp)]
    [InlineData(IPadAsMacApp)]
    public async Task The_app_on_an_Apple_device_signs_in_after_an_approval_in_the_browser(string agent)
    {
        using var app = Host.NewBrowser();
        app.Headers.TryAddWithoutValidation("User-Agent", agent);
        var request = await StartAsync(app, "?returnUrl=%2Fweb%2F%23%2Fmovies");
        Assert.Contains(
            $"data-direct=\"{Host.PublicUrl}/PocketId/start?direct=true&amp;returnUrl=%2Fweb%2F%23%2Fmovies\" data-apple>",
            request.Page, StringComparison.Ordinal);
        Assert.Contains("come back to this app", request.Page, StringComparison.Ordinal);
        Assert.Contains("Back to Jellyfin</a>", request.Page, StringComparison.Ordinal);
        Assert.Equal("waiting", await StateAsync(app));

        // The window on top of the app has its own cookies, as every other client here.
        var page = await ConfirmationAsync(Browser, request.Link);
        var approved = await JsonAsync(await ApproveAsync(Browser, page.Ticket));
        Assert.Equal(("approved", "You can go back to the Jellyfin app"), (Text(approved["state"]), Text(approved["title"])));
        Assert.Equal("Tap Done to close this window. Jellyfin then signs you in.", Text(approved["message"]));
        Assert.Null(approved["ticket"]);
        Assert.Empty(Host.Jellyfin.Devices);

        var answer = await WaitAsync(app);
        Assert.Equal("approved", Text(answer["state"]));
        var session = await JsonAsync(await app.CompleteAsync(Text(answer["ticket"]), deviceId: "the-app"));
        Assert.Equal($"{Host.PublicUrl}/web/#/movies", Text(session["returnUrl"]));
        Assert.Equal("the-app", Assert.Single(Host.Jellyfin.Devices).DeviceId);
    }

    [Fact]
    public async Task The_page_for_an_Android_app_is_not_marked_as_one_for_Apple()
    {
        using var app = NewApp();
        Assert.DoesNotContain("data-apple>", (await StartAsync(app)).Page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_app_signs_in_after_an_approval_in_the_browser()
    {
        using var app = NewApp();
        var request = await StartAsync(app, "?returnUrl=%2Fweb%2F%23%2Fmovies");
        Assert.StartsWith(Host.PublicUrl + "/PocketId/start?handover=", request.Link, StringComparison.Ordinal);
        Assert.InRange(request.Number, 10, 99);
        // The direct way is only for the script. The way out is there also after the request has ended, because it is not in
        // the part that the script removes, and it is never hidden.
        Assert.Contains(
            $"data-direct=\"{Host.PublicUrl}/PocketId/start?direct=true&amp;returnUrl=%2Fweb%2F%23%2Fmovies\"", request.Page, StringComparison.Ordinal);
        Assert.DoesNotMatch("href=\"[^\"]*direct=true", request.Page);
        Assert.DoesNotContain("Sign in here instead", request.Page, StringComparison.Ordinal);
        Assert.Contains("come back to this app", request.Page, StringComparison.Ordinal);
        Assert.Matches(
            $"</div><a id=\"next\" hidden [^>]*>Try again</a><a class=\"quiet\" href=\"{Regex.Escape(Host.PublicUrl)}/web/\">Back to Jellyfin</a></main>",
            request.Page);
        Assert.Contains("target=\"_blank\"", request.Page, StringComparison.Ordinal);
        Assert.Equal("waiting", await StateAsync(app));

        var page = await ConfirmationAsync(Browser, request.Link);
        Assert.Contains("alice", page.Body, StringComparison.Ordinal);
        Assert.Contains($"<p class=\"number\">{request.Number}</p>", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("data-number", page.Body, StringComparison.Ordinal);
        Assert.Contains("data-cancel", page.Body, StringComparison.Ordinal);
        Assert.Empty(Host.Jellyfin.Devices);
        Assert.Equal("waiting", await StateAsync(app));

        // The browser cannot turn its page into a session.
        await AssertRefusedAsync(await Browser.CompleteAsync(page.Ticket), HttpStatusCode.BadRequest, "expired");

        var approved = await JsonAsync(await ApproveAsync(Browser, page.Ticket));
        Assert.Equal(("approved", "You can go back to the Jellyfin app"), (Text(approved["state"]), Text(approved["title"])));
        Assert.Contains("recent apps", Text(approved["message"]), StringComparison.Ordinal);
        Assert.Contains("Do not use the Back button", Text(approved["message"]), StringComparison.Ordinal);
        Assert.Null(approved["ticket"]);
        Assert.Null(approved["accessToken"]);
        Assert.Empty(Host.Jellyfin.Devices);

        var answer = await WaitAsync(app);
        Assert.Equal("approved", Text(answer["state"]));
        var ticket = Text(answer["ticket"]);
        var session = await JsonAsync(await app.CompleteAsync(ticket, deviceId: "the-app"));
        Assert.Equal($"{Host.PublicUrl}/web/#/movies", Text(session["returnUrl"]));
        Assert.Equal(Assert.Single(Host.Jellyfin.Users).Id, Host.Jellyfin.UserOfToken(Text(session["accessToken"])));
        Assert.Equal("the-app", Assert.Single(Host.Jellyfin.Devices).DeviceId);
    }

    [Fact]
    public async Task The_browser_needs_the_right_cookie_and_origin_at_every_step()
    {
        using var app = NewApp();
        var request = await StartAsync(app);
        var page = await ConfirmationAsync(Browser, request.Link);
        foreach (var origin in new[] { "https://example.org", "null", "" })
        {
            await AssertRefusedAsync(await ApproveAsync(Browser, page.Ticket, origin: origin), HttpStatusCode.Forbidden, "wrong_address");
            await AssertRefusedAsync(await PollAsync(app, origin), HttpStatusCode.Forbidden, "wrong_address");
        }

        // A wrong origin used nothing up. Another browser with the ticket does.
        using var other = Host.NewBrowser();
        await AssertRefusedAsync(await ApproveAsync(other, page.Ticket), HttpStatusCode.BadRequest, "expired");
        await AssertRefusedAsync(await ApproveAsync(Browser, page.Ticket), HttpStatusCode.BadRequest, "expired");
        Assert.Equal("waiting", await StateAsync(app));
    }

    [Fact]
    public async Task Without_the_apps_cookie_nothing_is_learned_and_the_link_alone_gets_nothing()
    {
        using var app = NewApp();
        var request = await StartAsync(app);
        var id = Handover().Match(request.Page).Groups[1].Value;
        var waiter = WaitCookie(app);
        using var stranger = NewApp();

        async Task AssertNothingAsync()
        {
            // No cookie, the ID as cookie, and the cookie of another request.
            Assert.Equal("ended", await StateAsync(stranger));
            stranger.Cookies.Add(new Uri(Host.PublicUrl), new Cookie(BrowserCookies.Wait, id, "/"));
            Assert.Equal("ended", await StateAsync(stranger));
            await AssertRefusedAsync(await stranger.CompleteAsync(id), HttpStatusCode.BadRequest, "expired");
            await AssertRefusedAsync(await ApproveAsync(stranger, id), HttpStatusCode.BadRequest, "expired");
            using var third = NewApp();
            await StartAsync(third);
            Assert.Equal("waiting", await StateAsync(third));
        }

        await AssertNothingAsync();
        await ApproveFromBrowserAsync(request.Link);
        await AssertNothingAsync();
        Assert.Equal(waiter, WaitCookie(app));
        Assert.Equal("approved", await StateAsync(app));
    }

    [Fact]
    public async Task Every_step_works_once()
    {
        using var app = NewApp();
        var request = await StartAsync(app);

        // The link can be started again until it is approved.
        var (callback, first) = await CallbackAsync(Browser, request.Link);
        first.Dispose();
        await AssertRefusedAsync(await Browser.GetAsync(callback), HttpStatusCode.BadRequest, "Please start again");
        var page = await ConfirmationAsync(Browser, request.Link);
        Assert.Equal("approved", Text((await JsonAsync(await ApproveAsync(Browser, page.Ticket)))["state"]));
        await AssertRefusedAsync(await ApproveAsync(Browser, page.Ticket), HttpStatusCode.BadRequest, "expired");
        await AssertEndedPageAsync(await Browser.GetAsync(request.Link));

        var waiter = WaitCookie(app);
        var answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => WaitAsync(app)));
        var answer = Assert.Single(answers, a => Text(a["state"]) == "approved");
        app.Cookies.Add(new Uri(Host.PublicUrl), new Cookie(BrowserCookies.Wait, waiter, "/"));
        Assert.Equal("ended", await StateAsync(app));

        // Every poll sets no new ticket cookie, so the ticket stays with the one that got it.
        var ticket = Text(answer["ticket"]);
        using (var completed = await app.CompleteAsync(ticket))
        {
            Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        }

        await AssertRefusedAsync(await app.CompleteAsync(ticket), HttpStatusCode.BadRequest, "expired");
        Assert.Single(Host.Jellyfin.Devices);
    }

    [Fact]
    public async Task The_ticket_is_the_apps_alone()
    {
        using var app = NewApp();
        await ApproveFromBrowserAsync((await StartAsync(app)).Link);
        var ticket = Text((await WaitAsync(app))["ticket"]);
        await AssertRefusedAsync(await Browser.CompleteAsync(ticket), HttpStatusCode.BadRequest, "expired");
        Assert.Empty(Host.Jellyfin.Devices);
    }

    [Fact]
    public async Task Only_one_approval_counts()
    {
        using var app = NewApp();
        var request = await StartAsync(app);
        using var second = Host.NewBrowser();
        var one = await ConfirmationAsync(Browser, request.Link);
        var two = await ConfirmationAsync(second, request.Link);
        Assert.Equal("approved", Text((await JsonAsync(await ApproveAsync(Browser, one.Ticket)))["state"]));
        await AssertRefusedAsync(await ApproveAsync(second, two.Ticket), HttpStatusCode.BadRequest, "expired");
        Assert.Equal("approved", await StateAsync(app));
        Assert.Equal("ended", await StateAsync(app));
    }

    [Theory]
    [InlineData("before the link is opened")]
    [InlineData("before the callback")]
    [InlineData("before the approval")]
    [InlineData("before the app asks")]
    public async Task After_five_minutes_the_request_is_gone(string when)
    {
        using var app = NewApp();
        var request = await StartAsync(app);
        if (when == "before the link is opened")
        {
            Host.Clock.Advance(HandOver.Lifetime);
            await AssertEndedPageAsync(await Browser.GetAsync(request.Link));
        }
        else if (when == "before the callback")
        {
            using var start = await Browser.GetAsync(request.Link);
            using var authorized = await Browser.GetAsync(start.Headers.Location!.AbsoluteUri);
            Host.Clock.Advance(HandOver.Lifetime);
            await AssertEndedPageAsync(await Browser.GetAsync(authorized.Headers.Location!.AbsoluteUri));
        }
        else
        {
            var page = await ConfirmationAsync(Browser, request.Link);
            if (when == "before the approval")
            {
                Host.Clock.Advance(HandOver.Lifetime);
                await AssertRefusedAsync(await ApproveAsync(Browser, page.Ticket), HttpStatusCode.BadRequest, "expired");
            }
            else
            {
                (await ApproveAsync(Browser, page.Ticket)).Dispose();
                Host.Clock.Advance(HandOver.Lifetime);
            }
        }

        Assert.Equal("ended", await StateAsync(app));
        Assert.Empty(Host.Jellyfin.Devices);
    }

    [Fact]
    public async Task Cancel_ends_the_request()
    {
        using var app = NewApp();
        var request = await StartAsync(app);
        var page = await ConfirmationAsync(Browser, request.Link);
        var answer = await JsonAsync(await ApproveAsync(Browser, page.Ticket, cancel: true));
        Assert.Equal(("ended", "Cancelled"), (Text(answer["state"]), Text(answer["title"])));
        var told = await WaitAsync(app);
        Assert.Equal(("ended", "Sign-in cancelled"), (Text(told["state"]), Text(told["title"])));
        Assert.Null(told["ticket"]);
        await AssertEndedPageAsync(await Browser.GetAsync(request.Link));
    }

    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7", false)]
    [InlineData("203.0.113.7", "203.0.113.8", true)]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2:ffff::9", false)]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:3::1", true)]
    [InlineData("203.0.113.7", "2001:db8::1", true)]
    [InlineData("2001:db8::1", "203.0.113.7", true)]
    public async Task From_another_network_the_number_has_to_be_chosen(string appAddress, string browserAddress, bool mustChoose)
    {
        using var app = NewApp(appAddress);
        var request = await StartAsync(app);
        Browser.Headers.Add("X-Forwarded-For", browserAddress);
        var page = await ConfirmationAsync(Browser, request.Link);
        var numbers = Choice().Matches(page.Body).Select(m => int.Parse(m.Groups[1].Value)).ToList();
        if (mustChoose)
        {
            Assert.Equal(3, numbers.Distinct().Count());
            Assert.Contains(request.Number, numbers);
            Assert.DoesNotContain("class=\"number\"", page.Body, StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(numbers);
        }

        var answer = await JsonAsync(await ApproveAsync(Browser, page.Ticket, mustChoose ? request.Number : null));
        Assert.Equal("approved", Text(answer["state"]));
        Assert.Equal("approved", await StateAsync(app));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_wrong_number_or_none_ends_the_request(bool wrong)
    {
        using var app = NewApp("203.0.113.7");
        var request = await StartAsync(app);
        using var second = Host.NewBrowser();
        var page = await ConfirmationAsync(Browser, request.Link);
        var other = await ConfirmationAsync(second, request.Link);
        var number = wrong ? Choice().Matches(page.Body).Select(m => int.Parse(m.Groups[1].Value)).First(n => n != request.Number) : (int?)null;
        var answer = await JsonAsync(await ApproveAsync(Browser, page.Ticket, number));
        Assert.Equal(("ended", "Wrong number"), (Text(answer["state"]), Text(answer["title"])));

        // Not even the right one helps after that.
        await AssertRefusedAsync(await ApproveAsync(Browser, page.Ticket, request.Number), HttpStatusCode.BadRequest, "expired");
        await AssertRefusedAsync(await ApproveAsync(second, other.Ticket, request.Number), HttpStatusCode.BadRequest, "expired");
        Assert.Equal("Wrong number", Text((await WaitAsync(app))["title"]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_sign_out_before_completion_stops_the_app(bool hasTicket)
    {
        using var app = NewApp();
        await ApproveFromBrowserAsync((await StartAsync(app)).Link);
        var ticket = hasTicket ? Text((await WaitAsync(app))["ticket"]) : null;
        await Host.Accounts.SignOutAsync(new PocketIdLogout(
            Host.Issuer.Issuer, Host.Issuer.Subject, "sid-1", "logout-1", Host.Clock.GetUtcNow().AddMinutes(2)));
        ticket ??= Text((await WaitAsync(app))["ticket"]);
        await AssertRefusedAsync(await app.CompleteAsync(ticket), HttpStatusCode.Conflict, "access_changed");
        Assert.Empty(Host.Jellyfin.Devices);
    }

    [Fact]
    public async Task Lost_access_before_completion_stops_the_app()
    {
        using var app = NewApp();
        await ApproveFromBrowserAsync((await StartAsync(app)).Link);
        await Host.Accounts.UnlinkAsync(Host.Jellyfin.Users[0].Id);
        var ticket = Text((await WaitAsync(app))["ticket"]);
        await AssertRefusedAsync(await app.CompleteAsync(ticket), HttpStatusCode.Conflict, "access_changed");
        Assert.Empty(Host.Jellyfin.Devices);
    }

    [Fact]
    public async Task A_disabled_account_stays_out()
    {
        using var app = NewApp();
        var request = await StartAsync(app);
        await ApproveFromBrowserAsync(request.Link);
        var user = Host.Jellyfin.Users[0].Id;
        Host.Jellyfin.Change(user, u => u with { IsDisabled = true });
        var ticket = Text((await WaitAsync(app))["ticket"]);
        await AssertRefusedAsync(await app.CompleteAsync(ticket), HttpStatusCode.Forbidden, "account_disabled");

        // In the browser too, and without an offer to sign in the browser itself.
        using var again = NewApp();
        var (_, refused) = await CallbackAsync(Browser, (await StartAsync(again)).Link);
        var body = await refused.Content.ReadAsStringAsync();
        Assert.DoesNotContain("<a ", body, StringComparison.Ordinal);
        await AssertRefusedAsync(refused, HttpStatusCode.Forbidden, "Account disabled");
        Assert.Equal("waiting", await StateAsync(again));
        Assert.Empty(Host.Jellyfin.Devices);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData(Chrome, "")]
    [InlineData(WebView, "?direct=true")]
    [InlineData(IPhoneApp, "?direct=true")]
    [InlineData(IPadAsMacApp, "?direct=true")]
    [InlineData(IPhoneSafari, "")]
    [InlineData(IPadSafari, "")]
    [InlineData(MacChrome, "")]
    [InlineData(IPhoneChrome, "")]
    [InlineData(IPhoneFirefox, "")]
    public async Task Other_browsers_and_the_direct_way_go_to_the_issuer_as_before(string? agent, string query)
    {
        if (agent is not null)
        {
            Browser.Headers.TryAddWithoutValidation("User-Agent", agent);
        }

        using var response = await Browser.GetAsync($"{Host.PublicUrl}/PocketId/start{query}");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(Host.Issuer.Issuer, response.Headers.Location!.AbsoluteUri, StringComparison.Ordinal);
        Assert.DoesNotContain(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith(BrowserCookies.Wait, StringComparison.Ordinal));
        using var session = await Browser.CompleteAsync(await Browser.GetTicketAsync(await Browser.AuthorizeAsync(query)));
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
    }

    [Theory]
    [InlineData(WebView)]
    [InlineData(IPhoneApp)]
    public async Task Linking_in_a_WebView_is_as_before(string agent)
    {
        var user = Host.Jellyfin.Add("bob");
        using var app = Host.NewBrowser();
        app.Headers.TryAddWithoutValidation("User-Agent", agent);
        var token = Host.Jellyfin.NewToken(user.Id);
        (await app.PostAsync("/PocketId/link", new { }, token, Host.PublicUrl)).Dispose();
        using var response = await app.GetAsync($"{Host.PublicUrl}/PocketId/start?link=true");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    [Fact]
    public async Task The_pages_and_cookie_are_strict_and_the_log_has_no_secret()
    {
        using var app = NewApp();
        using var start = await app.GetAsync($"{Host.PublicUrl}/PocketId/start");
        var cookie = Assert.Single(start.Headers.GetValues("Set-Cookie")).ToLowerInvariant();
        Assert.Contains("httponly", cookie, StringComparison.Ordinal);
        Assert.Contains("samesite=strict", cookie, StringComparison.Ordinal);
        var request = await ReadRequestAsync(start);
        var waiter = WaitCookie(app);
        var (_, confirmation) = await CallbackAsync(Browser, request.Link);
        using var poll = await PollAsync(app);
        foreach (var response in new[] { start, confirmation, poll })
        {
            Assert.True(response.Headers.CacheControl!.NoStore);
            Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        }

        foreach (var response in new[] { start, confirmation })
        {
            var policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
            Assert.Contains("frame-ancestors 'none'", policy, StringComparison.Ordinal);
            Assert.DoesNotContain("unsafe", policy, StringComparison.Ordinal);
        }

        var page = Ticket().Match(await confirmation.Content.ReadAsStringAsync()).Groups[1].Value;
        confirmation.Dispose();
        (await ApproveAsync(Browser, page)).Dispose();
        var ticket = Text((await WaitAsync(app))["ticket"]);
        var token = Text((await JsonAsync(await app.CompleteAsync(ticket)))["accessToken"]);
        var id = Handover().Match(request.Page).Groups[1].Value;
        Assert.All([id, waiter, page, ticket, token], s => Assert.DoesNotContain(s, Host.Log.Text, StringComparison.Ordinal));

        using var large = await ApproveAsync(Browser, new string('a', 2000));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, large.StatusCode);
    }

    [Fact]
    public void Each_network_keeps_only_so_many_requests_and_they_are_the_same_both_ways()
    {
        var requests = new HandOvers(Host.Clock, capacity: 4, perNetwork: 2);
        var here = IPAddress.Parse("203.0.113.7");
        for (var i = 1; i <= 3; i++)
        {
            requests.Add($"id-{i}", $"waiter-{i}", here, "/");
        }

        requests.Add("id-v6", "waiter-v6", IPAddress.Parse("2001:db8:1:2::1"), "/");
        requests.Add("id-v6b", "waiter-v6b", IPAddress.Parse("2001:db8:1:2::2"), "/");
        requests.Add("id-v6c", "waiter-v6c", IPAddress.Parse("2001:db8:1:2::3"), "/");
        foreach (var (name, kept) in new[] { ("1", false), ("2", true), ("3", true), ("v6", false), ("v6b", true), ("v6c", true) })
        {
            Assert.Equal((kept, kept), (requests.Find("id-" + name) is not null, requests.FindByWaiter("waiter-" + name) is not null));
        }

        Assert.Null(requests.FindByWaiter("id-2"));
        Assert.Null(requests.Find("waiter-2"));
        Assert.Equal(HandOver.Network(here), HandOver.Network(IPAddress.Parse("::ffff:203.0.113.7")));
    }

    private static string Text(JsonNode? node) => node!.GetValue<string>();

    private static async Task<JsonNode> JsonAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, body);
            return JsonNode.Parse(body)!;
        }
    }

    private TestBrowser NewApp(string? address = null)
    {
        var app = Host.NewBrowser();
        app.Headers.TryAddWithoutValidation("User-Agent", WebView);
        if (address is not null)
        {
            app.Headers.Add("X-Forwarded-For", address);
        }

        return app;
    }

    private async Task<(string Link, int Number, string Page)> StartAsync(TestBrowser app, string query = "")
    {
        using var response = await app.GetAsync($"{Host.PublicUrl}/PocketId/start{query}");
        return await ReadRequestAsync(response);
    }

    private static async Task<(string Link, int Number, string Page)> ReadRequestAsync(HttpResponseMessage response)
    {
        var page = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, page);
        return (LinkPattern().Match(page).Groups[1].Value, int.Parse(Number().Match(page).Groups[1].Value), page);
    }

    private static async Task<(string Callback, HttpResponseMessage Page)> CallbackAsync(TestBrowser browser, string link)
    {
        using var start = await browser.GetAsync(link);
        Assert.True(start.StatusCode == HttpStatusCode.Redirect, await start.Content.ReadAsStringAsync());
        using var authorized = await browser.GetAsync(start.Headers.Location!.AbsoluteUri);
        var callback = authorized.Headers.Location!.AbsoluteUri;
        return (callback, await browser.GetAsync(callback));
    }

    private static async Task<(string Ticket, string Body)> ConfirmationAsync(TestBrowser browser, string link)
    {
        var (_, response) = await CallbackAsync(browser, link);
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, body);
            return (Ticket().Match(body).Groups[1].Value, body);
        }
    }

    private Task<HttpResponseMessage> ApproveAsync(
        TestBrowser browser, string ticket, int? number = null, bool cancel = false, string? origin = null) =>
        browser.PostAsync("/PocketId/handover/approve", new { ticket, number, cancel }, null, origin ?? Host.PublicUrl);

    private async Task ApproveFromBrowserAsync(string link)
    {
        var page = await ConfirmationAsync(Browser, link);
        Assert.Equal("approved", Text((await JsonAsync(await ApproveAsync(Browser, page.Ticket)))["state"]));
    }

    private Task<HttpResponseMessage> PollAsync(TestBrowser app, string? origin = null) =>
        app.PostAsync("/PocketId/handover/wait", new { }, null, origin ?? Host.PublicUrl);

    private async Task<JsonNode> WaitAsync(TestBrowser app) => await JsonAsync(await PollAsync(app));

    private async Task<string> StateAsync(TestBrowser app) => Text((await WaitAsync(app))["state"]);

    private string WaitCookie(TestBrowser app) => app.Cookies.GetCookies(new Uri(Host.PublicUrl))[BrowserCookies.Wait]!.Value;

    private static async Task AssertEndedPageAsync(HttpResponseMessage response)
    {
        Assert.DoesNotContain("<a ", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await AssertRefusedAsync(response, HttpStatusCode.BadRequest, "Please start again");
    }

    [GeneratedRegex("href=\"([^\"]+\\?handover=[0-9a-f]{64})\"")]
    private static partial Regex LinkPattern();

    [GeneratedRegex("handover=([0-9a-f]{64})")]
    private static partial Regex Handover();

    [GeneratedRegex("<p class=\"number\">([0-9]{2})</p>")]
    private static partial Regex Number();

    [GeneratedRegex("data-number=\"([0-9]{2})\"")]
    private static partial Regex Choice();

    [GeneratedRegex("data-ticket=\"([0-9a-f]{64})\"")]
    private static partial Regex Ticket();
}
