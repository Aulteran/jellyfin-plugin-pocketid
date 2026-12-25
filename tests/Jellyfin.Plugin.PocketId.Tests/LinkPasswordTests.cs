using System.Net;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.Passwords;
using Jellyfin.Plugin.PocketId.State;
using Jellyfin.Plugin.PocketId.Tests.Support;

namespace Jellyfin.Plugin.PocketId.Tests;

/// <summary>
/// Somebody in the Pocket ID group holds the open Jellyfin session of a person who is not linked, and does everything else that
/// linking needs. Without the account's password they get nothing.
/// </summary>
public sealed class LinkPasswordTests : HostTest
{
    private JellyfinUser _user = null!;
    private string _token = null!;

    private string Password => FakeJellyfin.PasswordOf(_user.Name);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task A_session_without_the_password_links_nothing(string? password)
    {
        SignInToJellyfin("victim");
        await AssertRefusedAsync(await ConfirmAsync(await GetTicketAsync(), password), HttpStatusCode.BadRequest, "password_needed");
        AssertNothingHappened();
        Assert.Equal(0, Host.Jellyfin.PasswordChecks);
    }

    [Fact]
    public async Task A_wrong_password_counts_as_at_the_login_page_and_locks_the_account()
    {
        Host.Jellyfin.WrongPasswordLimit = 3;
        SignInToJellyfin("victim");
        var ticket = await GetTicketAsync();
        for (var i = 1; i <= 3; i++)
        {
            Assert.False(Host.Jellyfin.Find(_user.Id)!.IsDisabled);
            await AssertRefusedAsync(await ConfirmAsync(ticket, "guess"), HttpStatusCode.Unauthorized, "wrong_password");
            Assert.Equal(i, Host.Jellyfin.WrongPasswordsOf(_user.Id));
        }

        // Now even the right one is no use, and is not looked at.
        Assert.True(Host.Jellyfin.Find(_user.Id)!.IsDisabled);
        await AssertRefusedAsync(await ConfirmAsync(ticket, Password), HttpStatusCode.Conflict, "access_changed");
        Assert.Equal(3, Host.Jellyfin.PasswordChecks);
        AssertNothingHappened();
    }

    [Fact]
    public async Task Whoever_mistypes_can_try_again_on_the_same_page_but_gets_no_more_time()
    {
        SignInToJellyfin("alice");
        var ticket = await GetTicketAsync();
        await AssertRefusedAsync(await ConfirmAsync(ticket, "typo"), HttpStatusCode.Unauthorized, "wrong_password");
        Host.Clock.Advance(TimeSpan.FromMinutes(4));
        await AssertRefusedAsync(await ConfirmAsync(ticket, "typo"), HttpStatusCode.Unauthorized, "wrong_password");
        await AssertRefusedAsync(await ConfirmAsync(ticket, string.Empty), HttpStatusCode.BadRequest, "password_needed");
        Host.Clock.Advance(TimeSpan.FromMinutes(1));
        await AssertRefusedAsync(await ConfirmAsync(ticket, Password), HttpStatusCode.BadRequest, "expired");

        ticket = await GetTicketAsync();
        await AssertRefusedAsync(await ConfirmAsync(ticket, "typo"), HttpStatusCode.Unauthorized, "wrong_password");
        using var response = await ConfirmAsync(ticket, Password);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(_user.Id, Assert.Single(Host.Store.Current.Links).UserId);
        Assert.Equal(0, Host.Jellyfin.WrongPasswordsOf(_user.Id));
        await AssertRefusedAsync(await ConfirmAsync(ticket, Password), HttpStatusCode.BadRequest, "expired");
    }

    [Fact]
    public async Task One_confirmation_takes_five_wrong_passwords_also_at_once()
    {
        SignInToJellyfin("victim");
        var ticket = await GetTicketAsync();
        for (var i = 1; i <= 4; i++)
        {
            await AssertRefusedAsync(await ConfirmAsync(ticket, "guess"), HttpStatusCode.Unauthorized, "wrong_password");
        }

        await AssertRefusedAsync(await ConfirmAsync(ticket, "guess"), HttpStatusCode.Unauthorized, "too_many_tries");
        await AssertRefusedAsync(await ConfirmAsync(ticket, Password), HttpStatusCode.BadRequest, "expired");

        ticket = await GetTicketAsync();
        var (before, running, most) = (Host.Jellyfin.PasswordChecks, 0, 0);
        Host.Jellyfin.WhileChecking = async () =>
        {
            most = Math.Max(most, Interlocked.Increment(ref running));
            await Task.Delay(5);
            Interlocked.Decrement(ref running);
        };
        await Task.WhenAll(Enumerable.Range(0, 40).Select(async _ => (await ConfirmAsync(ticket, "guess")).Dispose()));
        Assert.InRange(Host.Jellyfin.PasswordChecks - before, 1, 5);
        Assert.Equal(1, most);
        AssertNothingHappened();
    }

    public enum Without
    {
        Password,
        Provider,
        Setting,
        Everyone,
        Selected,

        /// <summary>Jellyfin could not change the account yet, so it still has a provider that would accept the password.</summary>
        SelectedAndPending,
    }

    [Theory]
    [InlineData(Without.Password)]
    [InlineData(Without.Provider)]
    [InlineData(Without.Setting)]
    [InlineData(Without.Everyone)]
    [InlineData(Without.Selected)]
    [InlineData(Without.SelectedAndPending)]
    public async Task An_account_without_a_usable_password_is_for_the_administrator(Without what)
    {
        // First when it becomes so at the last moment, then at Pocket ID, then before.
        SignInToJellyfin("victim");
        var ticket = await GetTicketAsync();
        var callback = await AuthorizeAsync();
        await TakePasswordAwayAsync(what);
        await AssertRefusedAsync(await ConfirmAsync(ticket, Password), HttpStatusCode.Forbidden, "password_not_usable");
        await AssertRefusedAsync(await ConfirmAsync(ticket, string.Empty), HttpStatusCode.BadRequest, "expired");
        await AssertRefusedAsync(await Browser.GetAsync(callback), HttpStatusCode.Forbidden, "An administrator has to help");
        using var begin = await Browser.PostAsync("/PocketId/link", new { }, _token, Host.PublicUrl);
        Assert.Contains("Ask the administrator", await begin.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, begin.StatusCode);
        Assert.Equal(0, Host.Jellyfin.PasswordChecks);
        AssertNothingHappened();

        // They can.
        using var link = await Browser.SendAsync(
            HttpMethod.Put, $"/PocketId/admin/links/{_user.Id}", new { subject = Host.Issuer.Subject }, PluginHost.ApiKey);
        Assert.Equal(HttpStatusCode.NoContent, link.StatusCode);
    }

    [Fact]
    public async Task A_password_that_another_plugin_checks_is_as_good()
    {
        Host.Jellyfin.OtherProviders.Add("Ldap.Provider");
        SignInToJellyfin("alice");
        Host.Jellyfin.Change(_user.Id, u => u with { PasswordProviderId = "Ldap.Provider", HasPassword = false });
        var ticket = await GetTicketAsync();
        await AssertRefusedAsync(await ConfirmAsync(ticket, "typo"), HttpStatusCode.Unauthorized, "wrong_password");
        using var response = await ConfirmAsync(ticket, Password);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(SignInRefusal.RemoteAccess)]
    [InlineData(SignInRefusal.Schedule)]
    public async Task Whoever_may_not_sign_in_now_may_not_link_now(SignInRefusal refusal)
    {
        SignInToJellyfin("alice");
        var ticket = await GetTicketAsync();
        Host.Jellyfin.Refusal = refusal;
        using var response = await ConfirmAsync(ticket, Password);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        AssertNothingHappened();
    }

    [Fact]
    public async Task Two_people_who_link_one_account_at_once_get_one_link()
    {
        SignInToJellyfin("shared");
        for (var round = 0; round < 10; round++)
        {
            Host.Issuer.Subject = $"one-{round}";
            var first = await GetTicketAsync();
            using var second = Host.NewBrowser();
            Host.Issuer.Subject = $"two-{round}";
            var other = await GetTicketAsync(second);
            Host.Jellyfin.WhileChecking = () => Task.Delay(5);
            var answers = await Task.WhenAll(ConfirmAsync(first, Password), second.CompleteAsync(other, password: Password));
            Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], answers.Select(a => a.StatusCode).Order());
            Host.Store.Update(s => s with { Links = [Assert.Single(s.Links) with { UserId = Guid.NewGuid() }] });
            Host.Store.Update(s => s with { Links = [] });
        }
    }

    public enum Meanwhile
    {
        SessionEnds,
        PocketIdLogout,
        AccountDisabled,
        PasswordRefused,
        LinkedToSomebodyElse,
        PersonGetsAnotherAccount,
        BecomesRecoveryAdministrator,
    }

    /// <summary>The check takes time, and nothing is locked for so long. So everything is looked at again after it.</summary>
    [Theory]
    [InlineData(Meanwhile.SessionEnds)]
    [InlineData(Meanwhile.PocketIdLogout)]
    [InlineData(Meanwhile.AccountDisabled)]
    [InlineData(Meanwhile.PasswordRefused)]
    [InlineData(Meanwhile.LinkedToSomebodyElse)]
    [InlineData(Meanwhile.PersonGetsAnotherAccount)]
    [InlineData(Meanwhile.BecomesRecoveryAdministrator)]
    public async Task What_changes_while_the_password_is_checked_still_counts(Meanwhile what)
    {
        SignInToJellyfin("alice");
        var ticket = await GetTicketAsync();
        var links = 0;
        Host.Jellyfin.WhileChecking = async () =>
        {
            switch (what)
            {
                case Meanwhile.SessionEnds:
                    await Host.Jellyfin.EndSessionAsync(_user.Id, Secrets.Hash(_token));
                    break;
                case Meanwhile.PocketIdLogout:
                    using (var form = new FormUrlEncodedContent([new("logout_token", Host.Issuer.CreateLogoutToken())]))
                    using (var logout = await Browser.PostAsync("/PocketId/backchannel-logout", form, null, null))
                    {
                        Assert.Equal(HttpStatusCode.OK, logout.StatusCode);
                    }

                    break;
                case Meanwhile.AccountDisabled:
                    Host.Jellyfin.Change(_user.Id, u => u with { IsDisabled = true });
                    break;
                case Meanwhile.PasswordRefused:
                    await TakePasswordAwayAsync(Without.Setting);
                    break;
                case Meanwhile.LinkedToSomebodyElse:
                    await Host.Accounts.LinkAsync(new PersonKey(Host.Issuer.Issuer, "somebody"), _user.Id);
                    links = 1;
                    break;
                case Meanwhile.PersonGetsAnotherAccount:
                    await Host.Accounts.LinkAsync(new PersonKey(Host.Issuer.Issuer, Host.Issuer.Subject), Host.Jellyfin.Add("another").Id);
                    links = 1;
                    break;
                default:
                    Host.Configure(s => s with { RecoveryAdminId = _user.Id });
                    break;
            }
        };
        using var response = await ConfirmAsync(ticket, Password);
        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(links, Host.Store.Current.Links.Length);
        Assert.DoesNotContain(Host.Store.Current.Links, l => l.UserId == _user.Id && l.Person.Subject == Host.Issuer.Subject);
    }

    [Fact]
    public async Task A_slow_check_holds_up_nobody_else_and_ends()
    {
        SignInToJellyfin("slow");
        var ticket = await GetTicketAsync();
        var (begun, forever) = (new TaskCompletionSource(), new TaskCompletionSource());
        Host.Jellyfin.WhileChecking = () =>
        {
            begun.TrySetResult();
            return forever.Task;
        };
        var confirm = ConfirmAsync(ticket, Password);
        await begun.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Host.Jellyfin.WhileChecking = null;
        Host.Issuer.Subject = "somebody-else";
        using var other = Host.NewBrowser();
        await other.SignInAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(confirm.IsCompleted);

        Host.Clock.Advance(TimeSpan.FromMinutes(1));
        using var response = await confirm.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Null(Host.Store.Current.LinkOf(_user.Id));
        forever.SetResult();
    }

    [Fact]
    public async Task The_password_is_kept_and_repeated_nowhere()
    {
        SignInToJellyfin("alice");
        var ticket = await GetTicketAsync();
        const string Wrong = "a-wrong-password-<&>";
        using var refused = await ConfirmAsync(ticket, Wrong);
        using var linked = await ConfirmAsync(ticket, Password);
        Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
        var state = System.Text.Json.JsonSerializer.Serialize(Host.Store.Current);
        var seen = string.Join('\n', Host.Log.Text, state, Browser.Cookies.GetCookieHeader(new Uri(Host.PublicUrl)),
            await refused.Content.ReadAsStringAsync(), refused.Headers, await linked.Content.ReadAsStringAsync(), linked.Headers);
        Assert.Contains("WrongPassword", Host.Log.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("a-wrong-password", seen, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, seen, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_page_asks_for_the_password_in_a_form_that_password_managers_know()
    {
        SignInToJellyfin("alice \"&'");
        using var response = await Browser.GetAsync(await AuthorizeAsync());
        var page = await response.Content.ReadAsStringAsync();
        var fields = page.Split("<input ")[1..].Select(f => f.Split('>')[0]).ToList();
        Assert.Equal(2, fields.Count);
        Assert.Contains("autocomplete=\"username\"", fields[0], StringComparison.Ordinal);
        Assert.Contains("readonly", fields[0], StringComparison.Ordinal);
        Assert.Contains("value=\"alice &quot;&amp;&#x27;\"", fields[0], StringComparison.Ordinal);
        Assert.Contains("type=\"password\" autocomplete=\"current-password\" required", fields[1], StringComparison.Ordinal);

        // A field with a name could end up in an address if the script did not run.
        Assert.All(fields, f => Assert.DoesNotContain(" name=", f, StringComparison.Ordinal));
        Assert.Contains("<form method=\"post\">", page, StringComparison.Ordinal);
        Assert.Contains("<label for=\"username\">", page, StringComparison.Ordinal);
        Assert.Contains("<label for=\"password\">", page, StringComparison.Ordinal);
        Assert.Contains("role=\"alert\"", page, StringComparison.Ordinal);
        Assert.Matches(
            "^default-src 'none'; script-src 'nonce-[0-9a-f]{64}'; style-src 'nonce-[0-9a-f]{64}'; connect-src 'self'; "
            + "base-uri 'none'; form-action 'none'; frame-ancestors 'none'$",
            response.Headers.GetValues("Content-Security-Policy").Single());
    }

    private async Task TakePasswordAwayAsync(Without what)
    {
        switch (what)
        {
            case Without.Password:
                Host.Jellyfin.Set(_user.Id, u => u with { HasPassword = false });
                break;
            case Without.Provider:
                Host.Jellyfin.Set(_user.Id, u => u with { PasswordProviderId = "A.Plugin.That.Is.Gone" });
                break;
            case Without.Setting:
                Host.Jellyfin.Set(_user.Id, u => u with { PasswordProviderId = RefusingAuthenticationProvider.Id });
                break;
            default:
                var recovery = Host.Jellyfin.Add("recovery", admin: true);
                Host.Configure(s => s with { RecoveryAdminId = recovery.Id });
                Host.Jellyfin.Before = step => _ = what == Without.SelectedAndPending
                    && step.StartsWith(nameof(IJellyfinServer.SetPasswordProviderAsync), StringComparison.Ordinal) ? throw new IOException("crash") : 0;
                await (what == Without.Everyone
                    ? Host.Accounts.SetPasswordsAsync(PasswordMode.RefuseEveryone, null)
                    : Host.Accounts.SetPasswordsAsync(PasswordMode.RefuseSelected, [_user.Id]));
                break;
        }
    }

    private void AssertNothingHappened()
    {
        Assert.Empty(Host.Store.Current.Links);
        Assert.Equal(_user.Id, Host.Jellyfin.UserOfToken(_token));
    }

    private void SignInToJellyfin(string name)
    {
        Host.Clock.HoldsTimers = true;
        _user = Host.Jellyfin.Add(name);
        _token = Host.Jellyfin.NewToken(_user.Id);
    }

    private Task<HttpResponseMessage> ConfirmAsync(string ticket, string? password) => Browser.CompleteAsync(ticket, password: password);

    private async Task<string> AuthorizeAsync(TestBrowser? browser = null)
    {
        browser ??= Browser;
        using var response = await browser.PostAsync("/PocketId/link", new { }, _token, Host.PublicUrl);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await browser.AuthorizeAsync("?link=true");
    }

    private async Task<string> GetTicketAsync(TestBrowser? browser = null) =>
        await (browser ?? Browser).GetTicketAsync(await AuthorizeAsync(browser));
}
