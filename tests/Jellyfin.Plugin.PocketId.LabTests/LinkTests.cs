using System.Net;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Jellyfin.Plugin.PocketId.LabTests;

/// <summary>
/// Linking one's own account with Jellyfin's password, and what ends when a link is removed. For the first, the attacker is in
/// the Pocket ID group and holds the token of somebody else's open Jellyfin session.
/// </summary>
[Trait("Lab", "Passwords")]
public class LinkTests(ITestOutputHelper output) : PasswordTest(output), IAsyncLifetime
{
    async Task IAsyncLifetime.DisposeAsync()
    {
        await SetModeAsync("Allow");
        await DisposeAsync();
    }

    [Fact]
    public async Task A_stolen_session_without_the_password_links_nothing_and_guesses_count_as_at_the_login_page()
    {
        var victim = await CreateUserAsync();
        await SetPolicyAsync(victim.Id, "LoginAttemptsBeforeLockout", 4);
        var (_, stolen) = await PasswordAsync(victim.Name, victim.Password);
        using var attacker = await OpenBrowserAsync((await CreatePersonAsync()).Id);
        await attacker.BeginLinkAsync(stolen!);
        var (_, page) = await attacker.GoAsync("?link=true");

        Assert.Equal((HttpStatusCode.BadRequest, "password_needed"), await ConfirmAsync(attacker, page, null));
        Assert.Equal((HttpStatusCode.BadRequest, "password_needed"), await ConfirmAsync(attacker, page, string.Empty));
        Assert.Equal(0, await WrongPasswordsAsync(victim.Id));

        // Here and at the login page in turn: one count, and one entry each in the activity log of the dashboard.
        Assert.Equal((HttpStatusCode.Unauthorized, "wrong_password"), await ConfirmAsync(attacker, page, Guid.NewGuid().ToString()));
        Assert.Equal(1, await WrongPasswordsAsync(victim.Id));
        Assert.Equal(1, await FailedLoginsAsync(victim.Name));
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordAsync(victim.Name, Guid.NewGuid().ToString())).Status);
        Assert.Equal(2, await WrongPasswordsAsync(victim.Id));
        Assert.Equal((HttpStatusCode.Unauthorized, "wrong_password"), await ConfirmAsync(attacker, page, Guid.NewGuid().ToString()));
        Assert.False(await IsDisabledAsync(victim.Id));
        Assert.Equal((HttpStatusCode.Unauthorized, "wrong_password"), await ConfirmAsync(attacker, page, Guid.NewGuid().ToString()));
        Assert.Equal(4, await FailedLoginsAsync(victim.Name));
        Assert.True(await IsDisabledAsync(victim.Id));
        Assert.Equal((HttpStatusCode.Conflict, "access_changed"), await ConfirmAsync(attacker, page, victim.Password));
        Assert.Equal(4, await FailedLoginsAsync(victim.Name));
        await AssertNotLinkedAsync(victim.Id);
        Evidence("stolen token: refused without, with an empty and with a wrong password; 3 wrong ones here and 1 at the login page are one count of 4, which locks the account, and 4 entries in the activity log; then the right one is refused too");
    }

    [Fact]
    public async Task The_right_password_links_once_and_changes_nothing_else()
    {
        var user = await CreateUserAsync();
        var (_, token) = await PasswordAsync(user.Name, user.Password);
        using var browser = await OpenBrowserAsync((await CreatePersonAsync()).Id);
        await browser.BeginLinkAsync(token!);
        var (_, page) = await browser.GoAsync("?link=true");
        Assert.Equal((HttpStatusCode.Unauthorized, "wrong_password"), await ConfirmAsync(browser, page, Guid.NewGuid().ToString()));
        await SetPolicyAsync(user.Id, "EnableContentDownloading", false);
        var before = await DescribeAsync(user.Id);
        var sessions = await CountSessionsAsync(user.Id);

        Assert.Equal((HttpStatusCode.OK, null), await ConfirmAsync(browser, page, user.Password));
        Assert.Equal(before, await DescribeAsync(user.Id));
        Assert.Equal(sessions, await CountSessionsAsync(user.Id));
        Assert.Equal(0, await WrongPasswordsAsync(user.Id));
        Assert.Equal((HttpStatusCode.BadRequest, "expired"), await ConfirmAsync(browser, page, user.Password));
        Assert.Equal(user.Id, (await browser.SignInAsync()).UserId);
        Evidence("the right password after a wrong one: linked, the count of wrong passwords is 0 again, no session was made, the user including the last login is unchanged; the same request again is refused");
    }

    [Fact]
    public async Task Two_people_who_link_one_account_at_the_same_moment_get_one_link()
    {
        var user = await CreateUserAsync();
        for (var round = 0; round < 5; round++)
        {
            var (_, token) = await PasswordAsync(user.Name, user.Password);
            using var one = await OpenBrowserAsync((await CreatePersonAsync()).Id);
            using var two = await OpenBrowserAsync((await CreatePersonAsync()).Id);
            await one.BeginLinkAsync(token!);
            await two.BeginLinkAsync(token!);
            var (first, second) = ((await one.GoAsync("?link=true")).Body, (await two.GoAsync("?link=true")).Body);
            var answers = await Task.WhenAll(ConfirmAsync(one, first, user.Password), ConfirmAsync(two, second, user.Password));
            Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], answers.Select(a => a.Status).Order());
            await AdminAsync(HttpMethod.Delete, $"links/{user.Id}");
        }

        Evidence("two people, one account, both with the right password at once: 5 of 5 times one link and one refusal");
    }

    [Fact]
    public async Task An_account_whose_password_is_not_used_needs_an_administrator()
    {
        var admin = await AdminTokenAsync();
        var empty = Text((await Lab.JellyfinAsync(HttpMethod.Post, "/Users/New", new { Name = NewName("lab-empty") }, admin))!["Id"]);
        var emptyName = Text((await GetUserAsync(empty))["Name"]);
        Assert.Equal(HttpStatusCode.Forbidden, await BeginStatusAsync((await PasswordAsync(emptyName, string.Empty)).Token!));

        // Refused at the start, and also if it was allowed until just now.
        List<string> modes = [];
        foreach (var mode in new[] { "RefuseSelected", "RefuseEveryone" })
        {
            var user = await CreateUserAsync();
            var (_, token) = await PasswordAsync(user.Name, user.Password);
            using var browser = await OpenBrowserAsync((await CreatePersonAsync()).Id);
            await browser.BeginLinkAsync(token!);
            var (_, page) = await browser.GoAsync("?link=true");
            await SetModeAsync(mode, mode == "RefuseSelected" ? [user.Id] : []);
            Assert.Equal((HttpStatusCode.Forbidden, "password_not_usable"), await ConfirmAsync(browser, page, user.Password));
            Assert.Equal(HttpStatusCode.Forbidden, await BeginStatusAsync(token!));
            Assert.Equal(0, await WrongPasswordsAsync(user.Id));
            await SetModeAsync("Allow");
            await AssertNotLinkedAsync(user.Id);
            modes.Add(mode);
        }

        // Its provider is gone: Jellyfin would count every try as a wrong password.
        var lost = await CreateUserAsync();
        var (_, open) = await PasswordAsync(lost.Name, lost.Password);
        await SetPolicyAsync(lost.Id, "AuthenticationProviderId", "A.Plugin.That.Is.Gone");
        Assert.Equal(HttpStatusCode.Forbidden, await BeginStatusAsync(open!));
        Evidence($"no password, {string.Join(", ", modes)} and a missing provider: 403, ask an administrator, nothing counted");
    }

    [Fact]
    public async Task Jellyfins_own_rules_about_when_and_from_where_count_too()
    {
        foreach (var (name, value) in new (string, JsonNode)[]
        {
            ("EnableRemoteAccess", false),
            ("AccessSchedules", new JsonArray(new JsonObject
            {
                ["DayOfWeek"] = DateTime.Now.AddDays(3).DayOfWeek.ToString(), ["StartHour"] = 1, ["EndHour"] = 2,
            })),
        })
        {
            var user = await CreateUserAsync();
            var (_, token) = await PasswordAsync(user.Name, user.Password);
            using var browser = await OpenBrowserAsync((await CreatePersonAsync()).Id, Outside);
            await browser.BeginLinkAsync(token!);
            var (_, page) = await browser.GoAsync("?link=true");
            await SetPolicyAsync(user.Id, name, value);
            var (status, error) = await ConfirmAsync(browser, page, user.Password);
            Assert.True(status == HttpStatusCode.Forbidden, $"{name}: {status} {error}");
            await AssertNotLinkedAsync(user.Id);
        }

        Evidence("the right password from outside without remote access, or outside the schedule: 403, not linked");
    }

    [Fact]
    public async Task Removing_a_link_ends_every_session_and_leaves_the_account_alone()
    {
        var admin = await AdminTokenAsync();
        var person = await CreatePersonAsync();
        var user = await CreateUserAsync();
        await SetPolicyAsync(user.Id, "EnableContentDownloading", false);
        var (_, before) = await PasswordAsync(user.Name, user.Password);
        await AdminAsync(HttpMethod.Put, $"links/{user.Id}", new { subject = person.Id });
        using var browser = await OpenBrowserAsync(person.Id);
        var (_, web) = await browser.SignInAsync();
        var (_, app) = await PasswordAsync(user.Name, user.Password);
        var television = await QuickConnectAsync(web);
        var closed = await OpenSocketAsync(web, browser.DeviceId);
        var closedApp = await OpenSocketAsync(app!, NewName("lab-other"));

        // A sign-in that is almost done, and a TV whose code is confirmed and that has not asked for its token yet.
        using var second = await OpenBrowserAsync(person.Id);
        var (_, page) = await second.GoAsync();
        var account = await DescribeAsync(user.Id);
        var waiting = await QuickConnectAsync(web, async () =>
        {
            Assert.False(closed.IsCompleted || closedApp.IsCompleted);
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Delete, $"/PocketId/admin/links/{user.Id}", null, admin));
        });
        foreach (var token in new[] { before!, web, app!, television, waiting })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await TokenStatusAsync(token));
        }

        await Task.WhenAll(closed, closedApp).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((HttpStatusCode.Conflict, "access_changed"), await ConfirmAsync(second, page, null));
        Assert.Equal(0, await CountSessionsAsync(user.Id));
        Assert.Equal(account, await DescribeAsync(user.Id));
        Assert.Equal(HttpStatusCode.OK, (await PasswordAsync(user.Name, user.Password)).Status);
        Evidence("link removed: 401 for a password session from before the link, the browser, an app with a password, a TV and a TV that was confirmed and had no token yet; both web sockets closed, also the one that names another device than its token; the ticket of a sign-in under way refused; the account unchanged, and its password signs in again");
    }

    [Fact]
    public async Task An_administrator_who_removes_their_own_link_is_signed_out_too()
    {
        var person = await CreatePersonAsync();
        var user = await CreateUserAsync();
        await SetPolicyAsync(user.Id, "IsAdministrator", true);
        await AdminAsync(HttpMethod.Put, $"links/{user.Id}", new { subject = person.Id });
        using var browser = await OpenBrowserAsync(person.Id);
        var (_, own) = await browser.SignInAsync();
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Delete, $"/PocketId/admin/links/{user.Id}", null, own));
        Assert.Equal(HttpStatusCode.Unauthorized, await TokenStatusAsync(own));
        await DeleteJellyfinUserAsync(await AdminTokenAsync(), user.Id);
        Evidence("an administrator removes their own link: the request succeeds and their own session is over");
    }

    private static async Task<(HttpStatusCode Status, string? Error)> ConfirmAsync(JellyfinBrowser browser, string page, string? password)
    {
        var (status, body) = await browser.CompleteAsync(page, password: password);
        return (status, (string?)body["error"]);
    }

    private async Task<HttpStatusCode> BeginStatusAsync(string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Lab.JellyfinUrl}/PocketId/link")
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Origin", Lab.JellyfinUrl);
        request.Headers.TryAddWithoutValidation("Authorization", $"MediaBrowser Token=\"{token}\"");
        using var response = await Lab.Http.SendAsync(request);
        return response.StatusCode;
    }

    private async Task AssertNotLinkedAsync(string userId) => Assert.DoesNotContain(
        (await AdminAsync(HttpMethod.Get, "links"))!.AsArray(), l => Guid.Parse(Text(l!["userId"])) == Guid.Parse(userId));

    private async Task<int> WrongPasswordsAsync(string userId) =>
        (int)(await GetUserAsync(userId))["Policy"]!["InvalidLoginAttemptCount"]!;

    private async Task<int> FailedLoginsAsync(string name) =>
        (await Lab.JellyfinAsync(HttpMethod.Get, "/System/ActivityLog/Entries?limit=100", null, await Lab.JellyfinAdminTokenAsync()))!["Items"]!
            .AsArray().Count(e => Text(e!["Type"]) == "AuthenticationFailed" && Text(e["Name"]).Contains(name, StringComparison.Ordinal));

    private async Task<int> CountSessionsAsync(string userId) =>
        (await Lab.JellyfinAsync(HttpMethod.Get, "/Devices", null, await Lab.JellyfinAdminTokenAsync()))!["Items"]!
            .AsArray().Count(d => Guid.Parse(Text(d!["LastUserId"])) == Guid.Parse(userId));

    /// <summary>Everything about a user except when they were last active, which every request changes.</summary>
    private async Task<string> DescribeAsync(string userId)
    {
        var user = (await GetUserAsync(userId)).DeepClone().AsObject();
        user.Remove("LastActivityDate");
        user["Policy"]!.AsObject().Remove("InvalidLoginAttemptCount");
        return user.ToJsonString();
    }
}
