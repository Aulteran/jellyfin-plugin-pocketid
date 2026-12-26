using System.Net;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Jellyfin.Plugin.PocketId.LabTests;

/// <summary>Real logouts from the real Pocket ID.</summary>
[Trait("Lab", "SignOut")]
public class SignOutTests(ITestOutputHelper output) : ScimTest(output)
{
    [Theory]
    [InlineData("removed from the group")]
    [InlineData("disabled")]
    [InlineData("deleted")]
    public async Task Losing_access_ends_every_session_within_seconds(string how)
    {
        // Straight from Pocket ID to the plugin, with nothing in between.
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        var (userId, web) = await browser.SignInAsync();
        var password = Guid.NewGuid().ToString();
        await Lab.JellyfinAsync(HttpMethod.Post, $"/Users/Password?userId={userId}", new { NewPw = password }, await Lab.JellyfinAdminTokenAsync());
        // An administrator who sets a password ends the sessions there are.
        (_, web) = await browser.SignInAsync();
        var television = await QuickConnectAsync(web);
        var app = (await PasswordAsync(person.Name, password)).Token!;
        await SyncTwiceAsync();
        foreach (var token in new[] { web, television, app })
        {
            Assert.Equal(HttpStatusCode.OK, await TokenStatusAsync(token));
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        await (how switch
        {
            "disabled" => ChangePersonAsync(person.Id, "disabled", true),
            "deleted" => Lab.PocketIdAsync(HttpMethod.Delete, $"/admin/users/{person.Id}"),
            _ => SetGroupAsync(person.Id, member: false),
        });
        await WaitForEndAsync(web);
        await WaitForEndAsync(television);
        await WaitForEndAsync(app);
        var took = watch.Elapsed;
        Assert.True(took < TimeSpan.FromSeconds(10), $"It took {took}.");
        var disabledBefore = await IsDisabledAsync(userId);

        await SyncTwiceAsync();
        Assert.True(await IsDisabledAsync(userId));
        Assert.Equal(HttpStatusCode.Forbidden, (await PasswordAsync(person.Name, password)).Status);
        Evidence($"{how}: browser, app with a password and TV with Quick Connect signed out after {took.TotalSeconds:F1} s "
            + $"(disabled then: {disabledBefore}); disabled after the sync");
    }

    [Fact]
    public async Task Signing_out_one_browser_leaves_the_TV_and_the_other_browser_alone()
    {
        var person = await CreatePersonAsync();
        using var first = await OpenBrowserAsync(person.Id);
        using var second = await OpenBrowserAsync(person.Id);
        var (_, one) = await first.SignInAsync();
        var (_, two) = await second.SignInAsync();
        var television = await QuickConnectAsync(one);
        // This is the first browser's own session at Pocket ID, and not the second's.
        await first.PocketId.SignOutAsync();
        var took = await WaitForEndAsync(one);
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.Equal(HttpStatusCode.OK, await TokenStatusAsync(two));
        Assert.Equal(HttpStatusCode.OK, await TokenStatusAsync(television));
        Evidence($"signed out in one browser: its session ended after {took.TotalSeconds:F1} s; 3 s later the TV and the second browser still work");
    }

    [Fact]
    public async Task A_session_in_heavy_use_is_gone_for_good_after_a_sign_out()
    {
        // Jellyfin writes a session down again when a request of it names another device or version. A request that does
        // this while the session ends can bring it back, so here many do.
        const int Rounds = 5;
        var person = await CreatePersonAsync();
        var survived = 0;
        for (var round = 0; round < Rounds; round++)
        {
            using var browser = await OpenBrowserAsync(person.Id);
            var (_, token) = await browser.SignInAsync();
            using var stop = new CancellationTokenSource();
            var workers = Enumerable.Range(0, 24).Select(n => HammerAsync(token, n, stop.Token)).ToArray();
            await Task.Delay(TimeSpan.FromMilliseconds(300));
            await browser.PocketId.SignOutAsync();
            await Task.Delay(TimeSpan.FromSeconds(2));
            await stop.CancelAsync();
            await Task.WhenAll(workers);

            // Long enough for the plugin to have looked again.
            await Task.Delay(TimeSpan.FromSeconds(6));
            survived += await TokenStatusAsync(token) == HttpStatusCode.Unauthorized ? 0 : 1;
        }

        Evidence($"{Rounds} sign-outs during 24 requests at a time: {survived} sessions still there 6 s later");
        Assert.Equal(0, survived);
    }

    /// <summary>Sends one request after another with a token, each as from another version of the app.</summary>
    private async Task HammerAsync(string token, int worker, CancellationToken stop)
    {
        for (var request = 0; !stop.IsCancellationRequested; request++)
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, $"{Lab.JellyfinUrl}/Users/Me");
            message.Headers.TryAddWithoutValidation(
                "Authorization",
                $"MediaBrowser Client=\"Lab\", Device=\"Lab {worker}\", DeviceId=\"lab-hammer\", Version=\"{request}\", Token=\"{token}\"");

            // Whatever the answer is. Only what is left afterwards counts.
            using var response = await Lab.Http.SendAsync(message, CancellationToken.None);
        }
    }

    [Fact]
    public async Task Which_token_Pocket_ID_sends_in_which_case()
    {
        await using var recorder = await LogoutRecorder.StartAsync(Lab);
        await CaseAsync("signed out at Pocket ID", (b, _) => b.PocketId.SignOutAsync(), session: true, everywhere: false, access: true);
        await CaseAsync("consent taken back by the person", (b, _) => b.PocketId.RevokeAppAsync(), null, everywhere: true, access: true);
        await CaseAsync("removed from the group", (_, id) => SetGroupAsync(id, member: false), null, everywhere: true, access: false);
        await CaseAsync("disabled", (_, id) => ChangePersonAsync(id, "disabled", true), null, everywhere: true, access: false);
        await CaseAsync("deleted", (_, id) => Lab.PocketIdAsync(HttpMethod.Delete, $"/admin/users/{id}"), null, everywhere: true, access: false);

        // This concerns everyone who ever signed in. Pocket ID does not send all tokens when they are many: see ASSUMPTIONS.md.
        await DeletePeopleAsync();
        await CaseAsync("client disabled and enabled again", async (_, _) =>
        {
            await ChangeClientAsync("disabled", true);
            await recorder.WaitAsync();
            await ChangeClientAsync("disabled", false);
        }, null, everywhere: true, access: true);

        async Task CaseAsync(string name, Func<JellyfinBrowser, string, Task> act, bool? session, bool everywhere, bool access)
        {
            var person = await CreatePersonAsync();
            using var browser = await OpenBrowserAsync(person.Id);
            var (userId, web) = await browser.SignInAsync();
            var television = await QuickConnectAsync(web);
            await SyncTwiceAsync();
            recorder.Person = person.Id;
            await act(browser, person.Id);
            await WaitForEndAsync(web);
            if (everywhere)
            {
                await WaitForEndAsync(television);
            }

            var seen = await recorder.TakeAsync();
            Assert.NotEmpty(seen);
            Assert.All(seen, e => Assert.Equal(200, e.Status));
            Assert.All(seen, CheckShape);
            Assert.Equal(everywhere, seen.Any(e => !e.HasSession));
            Assert.True(session is null || seen.All(e => e.HasSession == session));
            Assert.Equal(everywhere ? HttpStatusCode.Unauthorized : HttpStatusCode.OK, await TokenStatusAsync(television));

            // What the token did not say, the sync does.
            Assert.Equal("Granted", Text((await LinkOfAsync(userId))["access"]));
            Assert.False(await IsDisabledAsync(userId));
            await SyncTwiceAsync();
            Assert.Equal(!access, await IsDisabledAsync(userId));
            Evidence($"{name}: {string.Join(", then ", seen.Select(e => e.HasSession ? "with sid" : "without sid"))}; "
                + $"TV {(everywhere ? "signed out" : "still signed in")}; account {(access ? "enabled" : "disabled")} after the next sync");
        }

        static void CheckShape(LogoutExchange exchange)
        {
            var token = exchange.Token;
            Assert.Equal(("logout+jwt", 120), (token.Typ, (int)(token.ValidTo - token.IssuedAt).TotalSeconds));
            Assert.NotEmpty(token.Kid);
            Assert.False(token.TryGetClaim("nonce", out _));
            Assert.True(Guid.TryParse(token.Id, out _));
        }
    }

    [Fact]
    public async Task Someone_who_took_back_their_consent_signs_in_again_at_once()
    {
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        var (userId, web) = await browser.SignInAsync();
        var television = await QuickConnectAsync(web);
        await browser.PocketId.RevokeAppAsync();
        // The TV ends with the second of the two tokens, which has no session ID.
        await WaitForEndAsync(web);
        await WaitForEndAsync(television);
        Assert.Equal(userId, (await browser.SignInAsync()).UserId);
        Evidence("consent taken back: signed out; the same account at the next sign-in, without a sync in between");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_logout_between_the_ticket_and_the_session_leaves_no_session(bool signOut)
    {
        await using var recorder = await LogoutRecorder.StartAsync(Lab);
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        var (status, page) = await browser.GoAsync();
        Assert.Equal(HttpStatusCode.OK, status);
        recorder.Person = person.Id;
        await (signOut ? browser.PocketId.SignOutAsync() : SetGroupAsync(person.Id, member: false));
        Assert.All(await recorder.TakeAsync(), e => Assert.Equal(200, e.Status));
        var (completed, body) = await browser.CompleteAsync(page);
        Assert.Equal((HttpStatusCode.Conflict, "access_changed"), (completed, Text(body["error"])));
        Evidence($"{(signOut ? "signed out" : "removed from the group")} while the page still had its ticket: no session, 409 access_changed");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_TV_that_was_confirmed_before_and_asks_after_the_loss_of_access_gets_nothing(bool afterSync)
    {
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        var (_, web) = await browser.SignInAsync();
        await SyncTwiceAsync();
        var television = await QuickConnectAsync(web, async () =>
        {
            await SetGroupAsync(person.Id, member: false);
            await WaitForEndAsync(web);
            if (afterSync)
            {
                await SyncTwiceAsync();
            }
        });

        // Jellyfin starts the session when it is confirmed, so it has ended with the others. The TV gets a dead token.
        await WaitForEndAsync(television);
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(HttpMethod.Post, "/QuickConnect/Authorize?code=000000", null, web));
        Evidence($"Quick Connect confirmed, then removed from the group{(afterSync ? " and synced" : string.Empty)}, then the TV asks: its token does not work");
    }

    [Fact]
    public async Task Pocket_ID_tries_again_when_the_plugin_could_not_answer()
    {
        await using var recorder = await LogoutRecorder.StartAsync(Lab);
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        var (_, web) = await browser.SignInAsync();
        recorder.Person = person.Id;
        recorder.FailNext = 2;
        await browser.PocketId.SignOutAsync();
        List<LogoutExchange> seen = [];
        for (var i = 0; seen.Count < 3 && i < 12; i++)
        {
            seen.AddRange(await recorder.TakeAsync());
        }

        Assert.Equal([503, 503, 200], seen.Select(e => e.Status));
        Assert.Equal(3, seen.Select(e => e.Token.Id).Distinct().Count());
        await WaitForEndAsync(web);
        Evidence("503, 503, 200: three tokens with different IDs, "
            + string.Join(" and ", seen.Zip(seen.Skip(1), (a, b) => $"{(b.At - a.At).TotalSeconds:F1} s")) + " apart; the session ended");
    }

    [Fact]
    public async Task Used_changed_and_other_tokens_are_refused()
    {
        await using var recorder = await LogoutRecorder.StartAsync(Lab);
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        await browser.SignInAsync();
        recorder.Person = person.Id;
        await browser.PocketId.RevokeAppAsync();
        var used = Assert.Single(await recorder.TakeAsync(), e => !e.HasSession).Raw;
        var (_, web) = await browser.SignInAsync();
        var parts = used.Split('.');
        foreach (var token in new[] { used, $"{parts[0]}.{parts[1]}.{new string('A', parts[2].Length)}", $"{parts[0]}.{parts[1]}.", "x" })
        {
            using var content = new FormUrlEncodedContent([new("logout_token", token)]);
            using var response = await Lab.Http.PostAsync(new Uri($"{Lab.JellyfinUrl}/PocketId/backchannel-logout"), content);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, await TokenStatusAsync(web));
        Evidence("a real token sent again, with another signature, without one, and nonsense: 400, and the new session stays");
    }

    /// <summary>Deletes the people of earlier tests from Pocket ID.</summary>
    private async Task DeletePeopleAsync()
    {
        while (true)
        {
            var found = await Lab.PocketIdAsync(HttpMethod.Get, "/admin/users?search=lab-person&pagination[limit]=100");
            var people = found!["data"]!.AsArray().Where(u => Text(u!["username"]).StartsWith("lab-person", StringComparison.Ordinal)).ToList();
            if (people.Count == 0)
            {
                return;
            }

            foreach (var person in people)
            {
                await Lab.PocketIdAsync(HttpMethod.Delete, $"/admin/users/{Text(person!["id"])}");
            }
        }
    }

    private async Task ChangeClientAsync(string name, JsonNode value)
    {
        var client = (await Lab.PocketIdAsync(HttpMethod.Get, $"/admin/clients/{Lab.ClientId}"))!.DeepClone();
        client[name] = value;
        await Lab.PocketIdAsync(HttpMethod.Put, $"/admin/clients/{Lab.ClientId}", client);
    }
}
