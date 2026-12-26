using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit.Abstractions;

namespace Jellyfin.Plugin.PocketId.LabTests;

/// <summary>
/// The hand-over to the Android app, with the real Pocket ID and the real Jellyfin. One client is the app's WebView and
/// another the phone's browser. Expiry is tested with a test clock in the unit tests, not here.
/// </summary>
[Trait("Lab", "Plugin")]
public partial class HandOverTests(ITestOutputHelper output) : SignInTest(output)
{
    internal static string Link(string page) => LinkPattern().Match(page).Groups[1].Value;

    internal static string Ticket(string page) => TicketPattern().Match(page).Groups[1].Value;

    [Fact]
    public async Task The_app_gets_a_session_and_the_browser_none_and_every_step_works_once()
    {
        var person = await CreatePersonAsync();
        using var app = NewApp();
        using var browser = await OpenBrowserAsync(person.Id);
        using var second = await OpenBrowserAsync(person.Id);
        var (_, waiting) = await app.OpenAsync($"{Lab.JellyfinUrl}/PocketId/start");
        Assert.Contains($"<a class=\"quiet\" href=\"{Lab.JellyfinUrl}/web/\">Back to Jellyfin</a>", waiting, StringComparison.Ordinal);
        Assert.DoesNotContain("Sign in here instead", waiting, StringComparison.Ordinal);
        var (link, number) = await StartAsync(app, "?returnUrl=%2Fweb%2F%23%2Fhome");
        Assert.Equal("waiting", await StateAsync(app));

        var (status, page) = await browser.GoToAsync(link);
        Assert.True(status == HttpStatusCode.OK, page);
        Assert.Contains($"<p class=\"number\">{number}</p>", page, StringComparison.Ordinal);
        Assert.Contains(person.Name, page, StringComparison.Ordinal);
        var (_, other) = await second.GoToAsync(link);
        Assert.Equal((HttpStatusCode.BadRequest, "expired"), await RefusalAsync(browser.CompleteAsync(page)));

        foreach (var origin in new[] { "https://example.com", "null" })
        {
            Assert.Equal((HttpStatusCode.Forbidden, "wrong_address"), await RefusalAsync(ApproveAsync(browser, page, origin: origin)));
            Assert.Equal(
                (HttpStatusCode.Forbidden, "wrong_address"), await RefusalAsync(app.PostAsync("/PocketId/handover/wait", new { }, origin)));
        }

        var approved = (await ApproveAsync(browser, page)).Body;
        Assert.Equal("approved", Text(approved["state"]));
        Assert.Contains("recent apps", Text(approved["message"]), StringComparison.Ordinal);
        Assert.Null(approved["ticket"]);
        Assert.Null(approved["accessToken"]);
        Assert.Equal((HttpStatusCode.BadRequest, "expired"), await RefusalAsync(ApproveAsync(browser, page)));
        Assert.Equal((HttpStatusCode.BadRequest, "expired"), await RefusalAsync(ApproveAsync(second, other)));
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.OpenAsync(link)).Status);

        // No cookie, and the link alone.
        using var stranger = NewApp();
        Assert.Equal("ended", await StateAsync(stranger));
        Assert.Equal(HttpStatusCode.BadRequest, (await stranger.OpenAsync(link)).Status);
        using var another = NewApp();
        await StartAsync(another);
        Assert.Equal("waiting", await StateAsync(another));
        var userId = Text((await Lab.JellyfinAsync(HttpMethod.Get, "/Users", null, await Lab.JellyfinAdminTokenAsync()))!
            .AsArray().Single(u => Text(u!["Name"]) == person.Name)!["Id"]);
        Assert.Equal(0, await SessionsAsync(userId));

        var answer = (await app.PostAsync("/PocketId/handover/wait", new { })).Body;
        Assert.Equal("approved", Text(answer["state"]));
        Assert.Equal("ended", await StateAsync(app));
        var (completed, session) = await app.CompleteTicketAsync(Text(answer["ticket"]));
        Assert.True(completed == HttpStatusCode.OK, session.ToJsonString());
        Assert.Equal(userId, Text(session["userId"]));
        Assert.Equal(Lab.JellyfinUrl + "/web/#/home", Text(session["returnUrl"]));
        Assert.Equal(HttpStatusCode.OK, await TokenStatusAsync(Text(session["accessToken"])));
        Assert.Equal(1, await SessionsAsync(userId));
        Assert.Equal((HttpStatusCode.BadRequest, "expired"), await RefusalAsync(app.CompleteTicketAsync(Text(answer["ticket"]))));
        Evidence("app and browser apart: the app got one session after the approval, the browser none; second approval, reuse, other origins and the link without the cookie refused");
    }

    [Fact]
    public async Task The_app_on_an_iPhone_gets_a_session_and_is_told_to_tap_Done()
    {
        var person = await CreatePersonAsync();
        using var app = NewBrowser();
        app.BeAppleApp();
        using var browser = await OpenBrowserAsync(person.Id);
        var (_, waiting) = await app.OpenAsync($"{Lab.JellyfinUrl}/PocketId/start");
        Assert.Contains(" data-apple>", waiting, StringComparison.Ordinal);
        var (link, _) = await StartAsync(app, "?returnUrl=%2Fweb%2F%23%2Fhome");

        var (status, page) = await browser.GoToAsync(link);
        Assert.True(status == HttpStatusCode.OK, page);
        var approved = (await ApproveAsync(browser, page)).Body;
        Assert.Equal("Tap Done to close this window. Jellyfin then signs you in.", Text(approved["message"]));

        var answer = (await app.PostAsync("/PocketId/handover/wait", new { })).Body;
        var (completed, session) = await app.CompleteTicketAsync(Text(answer["ticket"]));
        Assert.True(completed == HttpStatusCode.OK, session.ToJsonString());
        Assert.Equal(Lab.JellyfinUrl + "/web/#/home", Text(session["returnUrl"]));
        Assert.Equal(HttpStatusCode.OK, await TokenStatusAsync(Text(session["accessToken"])));
        Evidence("iPhone app and browser apart: the app got one session after the approval, and the browser said to tap Done");
    }

    [Fact]
    public async Task Cancel_and_a_wrong_number_end_the_request_and_another_network_has_to_choose()
    {
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        using var app = NewApp(Outside);

        var (link, _) = await StartAsync(app);
        var (_, page) = await browser.GoToAsync(link);
        Assert.Equal(3, ChoicePattern().Count(page));
        Assert.Equal("ended", Text((await ApproveAsync(browser, page, cancel: true)).Body["state"]));
        Assert.Equal("Sign-in cancelled", Text((await app.PostAsync("/PocketId/handover/wait", new { })).Body["title"]));

        var (next, number) = await StartAsync(app);
        (_, page) = await browser.GoToAsync(next);
        var wrong = ChoicePattern().Matches(page).Select(m => int.Parse(m.Groups[1].Value)).First(n => n != number);
        Assert.Equal("Wrong number", Text((await ApproveAsync(browser, page, wrong)).Body["title"]));
        Assert.Equal((HttpStatusCode.BadRequest, "expired"), await RefusalAsync(ApproveAsync(browser, page, number)));
        Assert.Equal("Wrong number", Text((await app.PostAsync("/PocketId/handover/wait", new { })).Body["title"]));

        var (last, right) = await StartAsync(app);
        (_, page) = await browser.GoToAsync(last);
        Assert.Equal("approved", Text((await ApproveAsync(browser, page, right)).Body["state"]));
        var answer = (await app.PostAsync("/PocketId/handover/wait", new { })).Body;
        var (completed, session) = await app.CompleteTicketAsync(Text(answer["ticket"]));
        Assert.True(completed == HttpStatusCode.OK, session.ToJsonString());
        Evidence($"app at {Outside}, browser at localhost: three numbers; cancel and a wrong one ended the request, the right one signed in");
    }

    [Fact]
    public async Task A_sign_out_and_a_disabled_account_stop_the_app()
    {
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        var (userId, web) = await browser.SignInAsync();

        using var app = NewApp();
        await ApproveFromAsync(browser, app);
        var ticket = Text((await app.PostAsync("/PocketId/handover/wait", new { })).Body["ticket"]);
        await browser.PocketId.SignOutAsync();
        await WaitForEndAsync(web);
        Assert.Equal((HttpStatusCode.Conflict, "access_changed"), await RefusalAsync(app.CompleteTicketAsync(ticket)));

        using var again = await OpenBrowserAsync(person.Id);
        await ApproveFromAsync(again, app);
        ticket = Text((await app.PostAsync("/PocketId/handover/wait", new { })).Body["ticket"]);
        await SetPolicyAsync(userId, "IsDisabled", true);
        Assert.Equal((HttpStatusCode.Forbidden, "account_disabled"), await RefusalAsync(app.CompleteTicketAsync(ticket)));
        Evidence("after the approval: signed out at Pocket ID gave 409, disabled in Jellyfin gave 403, and no session");
    }

    [Fact]
    public async Task Other_browsers_and_linking_are_as_before()
    {
        using var browser = NewBrowser();
        Assert.Equal(HttpStatusCode.Redirect, (await browser.OpenAsync(Lab.JellyfinUrl + "/PocketId/start")).Status);
        foreach (var agent in new[]
        {
            "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1",
            "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15",
            "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) CriOS/131.0.6778.73 Mobile/15E148 Safari/604.1",
        })
        {
            using var other = NewBrowser();
            other.BeAgent(agent);
            Assert.Equal(HttpStatusCode.Redirect, (await other.OpenAsync(Lab.JellyfinUrl + "/PocketId/start")).Status);
        }

        using var iPhone = NewBrowser();
        iPhone.BeAppleApp();
        Assert.Equal(HttpStatusCode.Redirect, (await iPhone.OpenAsync(Lab.JellyfinUrl + "/PocketId/start?direct=true")).Status);
        using var app = NewApp();
        Assert.Equal(HttpStatusCode.Redirect, (await app.OpenAsync(Lab.JellyfinUrl + "/PocketId/start?direct=true")).Status);
        var user = await CreateJellyfinUserAsync(await Lab.JellyfinAdminTokenAsync(), null);
        using var login = await Lab.JellyfinLoginAsync(user.Name, user.Password);
        await app.BeginLinkAsync(Text(JsonNode.Parse(await login.Content.ReadAsStringAsync())!["AccessToken"]));
        Assert.Equal(HttpStatusCode.Redirect, (await app.OpenAsync(Lab.JellyfinUrl + "/PocketId/start?link=true")).Status);
    }

    private JellyfinBrowser NewBrowser(string? address = null) => new(Lab, address);

    private JellyfinBrowser NewApp(string? address = null)
    {
        var app = NewBrowser(address);
        app.BeAndroidApp();
        return app;
    }

    private async Task<(string Link, int Number)> StartAsync(JellyfinBrowser app, string query = "")
    {
        var (status, page) = await app.OpenAsync($"{Lab.JellyfinUrl}/PocketId/start{query}");
        Assert.True(status == HttpStatusCode.OK, page);
        var link = Link(page);
        app.Remember(link[(link.IndexOf('=', StringComparison.Ordinal) + 1)..]);
        return (link, int.Parse(NumberPattern().Match(page).Groups[1].Value));
    }

    private static Task<(HttpStatusCode Status, JsonNode Body)> ApproveAsync(
        JellyfinBrowser browser, string page, int? number = null, bool cancel = false, string? origin = null)
    {
        browser.Remember(Ticket(page));
        return browser.PostAsync("/PocketId/handover/approve", new { ticket = Ticket(page), number, cancel }, origin);
    }

    private async Task ApproveFromAsync(JellyfinBrowser browser, JellyfinBrowser app)
    {
        var (link, _) = await StartAsync(app);
        var (_, page) = await browser.GoToAsync(link);
        Assert.Equal("approved", Text((await ApproveAsync(browser, page)).Body["state"]));
    }

    private async Task<string> StateAsync(JellyfinBrowser app) => Text((await app.PostAsync("/PocketId/handover/wait", new { })).Body["state"]);

    private static async Task<(HttpStatusCode Status, string Error)> RefusalAsync(Task<(HttpStatusCode Status, JsonNode Body)> request)
    {
        var (status, body) = await request;
        return (status, Text(body["error"]));
    }

    private async Task<int> SessionsAsync(string userId) => (await Lab.JellyfinAsync(
        HttpMethod.Get, "/Sessions", null, await Lab.JellyfinAdminTokenAsync()))!.AsArray()
        .Count(s => Text(s!["UserId"]).Replace("-", string.Empty, StringComparison.Ordinal) == userId.Replace("-", string.Empty, StringComparison.Ordinal));

    [GeneratedRegex("href=\"([^\"]+\\?handover=[0-9a-f]{64})\"")]
    private static partial Regex LinkPattern();

    [GeneratedRegex("data-ticket=\"([0-9a-f]{64})\"")]
    private static partial Regex TicketPattern();

    [GeneratedRegex("<p class=\"number\">([0-9]{2})</p>")]
    private static partial Regex NumberPattern();

    [GeneratedRegex("data-number=\"([0-9]{2})\"")]
    private static partial Regex ChoicePattern();
}
