using System.Net;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.Tests.Support;

namespace Jellyfin.Plugin.PocketId.Tests;

/// <summary>Linking one's own account: it needs proof of both identities, in one browser.</summary>
public sealed class LinkTests : HostTest
{
    private const string StartAgain = "Please start again";

    private JellyfinUser _user = null!;
    private string _token = null!;

    private string Password => FakeJellyfin.PasswordOf(_user.Name);

    [Fact]
    public async Task A_signed_in_user_links_their_own_account()
    {
        SignInToJellyfin("alice");
        var callback = await AuthorizeLinkAsync(Browser);
        using var response = await Browser.GetAsync(callback);
        var page = await response.Content.ReadAsStringAsync();
        Assert.Contains("“alice” will be able to sign in as Jellyfin user “alice”", WebUtility.HtmlDecode(page), StringComparison.Ordinal);
        // Nothing is linked before the person confirms.
        Assert.Empty(Host.Store.Current.Links);

        var ticket = page.Split("data-ticket=\"")[1].Split('"')[0];
        using var complete = await Browser.CompleteAsync(ticket, password: Password);
        Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
        Assert.Null(JsonNode.Parse(await complete.Content.ReadAsStringAsync())!["accessToken"]);
        var link = Assert.Single(Host.Store.Current.Links);
        Assert.Equal((_user.Id, Host.Issuer.Subject, false), (link.UserId, link.Person.Subject, link.CreatedByPlugin));
        Assert.Equal(_user, Assert.Single(Host.Jellyfin.Users));

        Assert.Equal(_user.Id.ToString("N"), (await Browser.SignInAsync())["userId"]!.GetValue<string>());
    }

    [Fact]
    public async Task Linking_ends_a_wait_after_a_username_clash()
    {
        SignInToJellyfin("alice");
        (await Browser.GetAsync(await Browser.AuthorizeAsync())).Dispose();
        Assert.Single(Host.Store.Current.Waiting);
        await LinkAsync();
        Assert.Empty(Host.Store.Current.Waiting);
    }

    [Fact]
    public async Task Linking_begins_only_with_a_users_own_token_from_this_site()
    {
        SignInToJellyfin("alice");
        using var anonymous = await Browser.PostAsync("/PocketId/link", new { }, null, Host.PublicUrl);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        await AssertRefusedAsync(
            await Browser.PostAsync("/PocketId/link", new { }, PluginHost.ApiKey, Host.PublicUrl), HttpStatusCode.Forbidden, "needs_user");
        await AssertRefusedAsync(
            await Browser.PostAsync("/PocketId/link", new { }, _token, "https://example.org"), HttpStatusCode.Forbidden, "wrong_address");
        await AssertRefusedAsync(
            await Browser.PostAsync("/PocketId/link", new { }, _token, null), HttpStatusCode.Forbidden, "wrong_address");
    }

    [Fact]
    public async Task A_link_cannot_be_started_without_asking_first_or_twice()
    {
        SignInToJellyfin("alice");
        var start = $"{Host.PublicUrl}/PocketId/start?link=true";
        await AssertRefusedAsync(await Browser.GetAsync(start), HttpStatusCode.BadRequest, StartAgain);

        await BeginAsync(Browser);
        var cookies = Browser.Cookies.GetCookieHeader(new Uri(Host.PublicUrl));
        using (var first = await Browser.GetAsync(start))
        {
            Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        }

        // Also when someone kept the cookie.
        using var thief = Host.NewBrowser();
        thief.Cookies.SetCookies(new Uri(Host.PublicUrl), cookies);
        await AssertRefusedAsync(await thief.GetAsync(start), HttpStatusCode.BadRequest, StartAgain);

        await BeginAsync(Browser);
        Host.Clock.Advance(TimeSpan.FromMinutes(2));
        await AssertRefusedAsync(await Browser.GetAsync(start), HttpStatusCode.BadRequest, StartAgain);
    }

    [Fact]
    public async Task One_users_many_requests_to_link_leave_those_of_others_alone()
    {
        SignInToJellyfin("alice");
        await BeginAsync(Browser);
        SignInToJellyfin("other");
        using var other = Host.NewBrowser();
        for (var i = 0; i < 1100; i++)
        {
            await BeginAsync(other);
        }

        await Browser.StartAsync("?link=true");
    }

    [Fact]
    public async Task An_attacker_cannot_attach_their_identity_to_a_victims_account()
    {
        // The victim asked to link and has the cookie; the attacker sends the end of their own sign-in.
        SignInToJellyfin("victim");
        await BeginAsync(Browser);
        using var attacker = Host.NewBrowser();
        await AssertRefusedAsync(
            await Browser.GetAsync(await attacker.AuthorizeAsync()), HttpStatusCode.BadRequest, StartAgain);

        // The attacker's own link request, finished in the victim's browser.
        var victim = (_user, _token);
        SignInToJellyfin("attacker");
        var callback = await AuthorizeLinkAsync(attacker);
        await AssertRefusedAsync(await Browser.GetAsync(callback), HttpStatusCode.BadRequest, StartAgain);

        // The attacker's confirmation, sent from the victim's browser.
        var ticket = await attacker.GetTicketAsync(await AuthorizeLinkAsync(attacker));
        await AssertRefusedAsync(await Browser.CompleteAsync(ticket, password: Password), HttpStatusCode.BadRequest, "expired");

        // An ordinary sign-in in the victim's browser is never turned into a link.
        (_user, _token) = victim;
        await BeginAsync(Browser);
        await Browser.SignInAsync();
        Assert.Null(Host.Store.Current.LinkOf(_user.Id));
    }

    [Fact]
    public async Task Signing_out_before_confirming_stops_the_link()
    {
        SignInToJellyfin("alice");
        var ticket = await Browser.GetTicketAsync(await AuthorizeLinkAsync(Browser));
        await Host.Jellyfin.EndSessionAsync(_user.Id, Secrets.Hash(_token));
        await AssertRefusedAsync(await Browser.CompleteAsync(ticket, password: Password), HttpStatusCode.Conflict, "access_changed");
        Assert.Empty(Host.Store.Current.Links);
    }

    [Fact]
    public async Task A_confirmation_expires_and_works_once()
    {
        SignInToJellyfin("alice");
        var ticket = await Browser.GetTicketAsync(await AuthorizeLinkAsync(Browser));
        Host.Clock.Advance(TimeSpan.FromMinutes(5));
        await AssertRefusedAsync(await Browser.CompleteAsync(ticket, password: Password), HttpStatusCode.BadRequest, "expired");

        ticket = await Browser.GetTicketAsync(await AuthorizeLinkAsync(Browser));
        (await Browser.CompleteAsync(ticket, password: Password)).Dispose();
        await AssertRefusedAsync(await Browser.CompleteAsync(ticket, password: Password), HttpStatusCode.BadRequest, "expired");
    }

    [Fact]
    public async Task Someone_outside_the_group_cannot_link()
    {
        SignInToJellyfin("alice");
        Host.Issuer.Groups = Array.Empty<string>();
        await AssertRefusedAsync(await Browser.GetAsync(await AuthorizeLinkAsync(Browser)), HttpStatusCode.Forbidden, "No access");
        Assert.Empty(Host.Store.Current.Links);
    }

    [Fact]
    public async Task Linked_accounts_linked_people_and_the_recovery_administrator_are_refused()
    {
        SignInToJellyfin("alice");
        await LinkAsync();
        await AssertRefusedAsync(
            await Browser.PostAsync("/PocketId/link", new { }, _token, Host.PublicUrl), HttpStatusCode.Conflict, "user_already_linked");

        SignInToJellyfin("second");
        await AssertRefusedAsync(await Browser.GetAsync(await AuthorizeLinkAsync(Browser)), HttpStatusCode.Conflict, "Already linked");

        SignInToJellyfin("recovery");
        Host.Issuer.Subject = "someone-else";
        var ticket = await Browser.GetTicketAsync(await AuthorizeLinkAsync(Browser));
        Host.Store.Update(s => s with { Settings = s.Settings! with { RecoveryAdminId = _user.Id } });
        await AssertRefusedAsync(await Browser.CompleteAsync(ticket, password: Password), HttpStatusCode.Conflict, "recovery_admin");
        await AssertRefusedAsync(
            await Browser.PostAsync("/PocketId/link", new { }, _token, Host.PublicUrl), HttpStatusCode.Conflict, "recovery_admin");
        Assert.Single(Host.Store.Current.Links);
    }

    private void SignInToJellyfin(string name)
    {
        _user = Host.Jellyfin.Add(name);
        _token = Host.Jellyfin.NewToken(_user.Id);
    }

    private async Task BeginAsync(TestBrowser browser)
    {
        using var response = await browser.PostAsync("/PocketId/link", new { }, _token, Host.PublicUrl);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        Assert.Equal($"{Host.PublicUrl}/PocketId/start?link=true", JsonNode.Parse(body)!["startUrl"]!.GetValue<string>());
    }

    private async Task<string> AuthorizeLinkAsync(TestBrowser browser)
    {
        await BeginAsync(browser);
        return await browser.AuthorizeAsync("?link=true");
    }

    private async Task LinkAsync()
    {
        using var response = await Browser.CompleteAsync(
            await Browser.GetTicketAsync(await AuthorizeLinkAsync(Browser)), password: Password);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
